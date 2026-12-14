use std::fs::File;
use std::io::{self, Read, Seek, SeekFrom};
use std::path::Path;
use sevenz_rust::{Password, SevenZReader};

pub const PAYLOAD_MAGIC: &[u8; 8] = b"CRIC7Z01";
pub const FOOTER_LEN: u64 = 16;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct PayloadDescriptor {
    pub offset: u64,
    pub len: u64,
    pub exe_total_len: u64,
}

/// Bounded Seek+Read window over a trailing .7z blob embedded inside the installer EXE.
pub struct PayloadSlice<R> {
    inner: R,
    start: u64,
    len: u64,
    pos: u64,
}

impl<R: Read + Seek> PayloadSlice<R> {
    pub fn new(mut inner: R, start: u64, len: u64) -> io::Result<Self> {
        inner.seek(SeekFrom::Start(start))?;
        Ok(Self {
            inner,
            start,
            len,
            pos: 0,
        })
    }
}

impl<R: Read + Seek> Read for PayloadSlice<R> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        if self.pos >= self.len {
            return Ok(0);
        }
        let remaining = (self.len - self.pos) as usize;
        let to_read = buf.len().min(remaining);
        let n = self.inner.read(&mut buf[..to_read])?;
        self.pos += n as u64;
        Ok(n)
    }
}

impl<R: Read + Seek> Seek for PayloadSlice<R> {
    fn seek(&mut self, style: SeekFrom) -> io::Result<u64> {
        let new_pos: i128 = match style {
            SeekFrom::Start(n) => n as i128,
            SeekFrom::End(n) => self.len as i128 + n as i128,
            SeekFrom::Current(n) => self.pos as i128 + n as i128,
        };
        if new_pos < 0 {
            return Err(io::Error::new(
                io::ErrorKind::InvalidInput,
                "invalid seek to negative position in payload slice",
            ));
        }
        let clamped = new_pos as u64;
        self.inner.seek(SeekFrom::Start(self.start + clamped))?;
        self.pos = clamped;
        Ok(self.pos)
    }
}

pub fn inspect_embedded_payload(exe_path: &Path) -> io::Result<PayloadDescriptor> {
    let mut file = File::open(exe_path)?;
    let total_len = file.metadata()?.len();
    if total_len < FOOTER_LEN + 32 {
        return Err(io::Error::new(
            io::ErrorKind::UnexpectedEof,
            "Installer executable has no embedded payload footer.",
        ));
    }

    file.seek(SeekFrom::End(-(FOOTER_LEN as i64)))?;
    let mut footer = [0u8; 16];
    file.read_exact(&mut footer)?;

    if &footer[8..16] != PAYLOAD_MAGIC {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "Installer payload magic mismatch (corrupt or incomplete Setup.exe).",
        ));
    }

    let len = u64::from_le_bytes(footer[0..8].try_into().unwrap());
    if len == 0 || len + FOOTER_LEN >= total_len {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "Installer payload length header is out of bounds.",
        ));
    }

    let offset = total_len - FOOTER_LEN - len;
    Ok(PayloadDescriptor {
        offset,
        len,
        exe_total_len: total_len,
    })
}

pub fn verify_embedded_7z(exe_path: &Path) -> io::Result<(usize, u64)> {
    let desc = inspect_embedded_payload(exe_path)?;
    let file = File::open(exe_path)?;
    let slice = PayloadSlice::new(file, desc.offset, desc.len)?;
    let reader = SevenZReader::new(slice, desc.len, Password::empty())
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, format!("7z header error: {e}")))?;

    let mut file_count = 0usize;
    let mut total_uncompressed = 0u64;
    for entry in &reader.archive().files {
        if !entry.is_directory {
            file_count += 1;
            total_uncompressed += entry.size;
        }
    }
    Ok((file_count, total_uncompressed))
}

pub fn extract_embedded_payload<F>(
    exe_path: &Path,
    dest_dir: &Path,
    mut on_progress: F,
) -> io::Result<usize>
where
    F: FnMut(&str, u32),
{
    let desc = inspect_embedded_payload(exe_path)?;
    let file = File::open(exe_path)?;
    let slice = PayloadSlice::new(file, desc.offset, desc.len)?;
    let mut reader = SevenZReader::new(slice, desc.len, Password::empty())
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, format!("7z reader error: {e}")))?;

    let total_entries = reader
        .archive()
        .files
        .iter()
        .filter(|f| !f.is_directory)
        .count()
        .max(1);
    let mut extracted = 0usize;

    let canonical_root = dest_dir
        .canonicalize()
        .unwrap_or_else(|_| dest_dir.to_path_buf());

    reader
        .for_each_entries(|entry, reader| {
            let rel = entry.name().replace('\\', "/");
            if rel.contains("..") || rel.starts_with('/') {
                return Ok(true);
            }

            let target = dest_dir.join(rel.replace('/', "\\"));
            if entry.is_directory() {
                std::fs::create_dir_all(&target)?;
                return Ok(true);
            }

            if let Some(parent) = target.parent() {
                std::fs::create_dir_all(parent)?;
                let parent_canon = parent.canonicalize().unwrap_or_else(|_| parent.to_path_buf());
                if !parent_canon
                    .to_string_lossy()
                    .to_lowercase()
                    .starts_with(&canonical_root.to_string_lossy().to_lowercase())
                {
                    return Err(sevenz_rust::Error::other("Zip slip path rejected"));
                }
            }

            let mut out = create_file_with_retry(&target)?;
            io::copy(reader, &mut out)?;
            extracted += 1;
            if extracted % 4 == 0 || extracted == total_entries {
                let pct = 12 + ((extracted as f64 / total_entries as f64) * 60.0) as u32;
                let short_name = entry.name().rsplit(['/', '\\']).next().unwrap_or("runtime");
                on_progress(&format!("Extracting {short_name} ({extracted}/{total_entries})..."), pct.min(72));
            }
            Ok(true)
        })
        .map_err(|e| io::Error::new(io::ErrorKind::Other, format!("Extraction error: {e}")))?;

    Ok(extracted)
}

fn create_file_with_retry(target: &Path) -> io::Result<File> {
    for attempt in 0..10 {
        match File::create(target) {
            Ok(f) => return Ok(f),
            Err(e) if attempt < 9 && e.raw_os_error() == Some(32) => {
                std::thread::sleep(std::time::Duration::from_millis(150));
            }
            Err(e) => return Err(e),
        }
    }
    File::create(target)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    #[test]
    fn rejects_exe_without_magic_footer() {
        let dir = std::env::temp_dir().join(format!("cric_setup_t_{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let p = dir.join("bad.exe");
        let mut f = File::create(&p).unwrap();
        f.write_all(&[0u8; 64]).unwrap();
        drop(f);

        let err = inspect_embedded_payload(&p).unwrap_err();
        assert_eq!(err.kind(), io::ErrorKind::InvalidData);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn reads_valid_payload_slice_from_appended_footer() {
        let dir = std::env::temp_dir().join(format!("cric_setup_ok_{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let p = dir.join("good.exe");
        let stub = vec![0x4Du8; 100];
        let body = b"hello-7z-payload-bytes";
        let mut f = File::create(&p).unwrap();
        f.write_all(&stub).unwrap();
        f.write_all(body).unwrap();
        f.write_all(&(body.len() as u64).to_le_bytes()).unwrap();
        f.write_all(PAYLOAD_MAGIC).unwrap();
        drop(f);

        let desc = inspect_embedded_payload(&p).unwrap();
        assert_eq!(desc.offset, 100);
        assert_eq!(desc.len, body.len() as u64);

        let f2 = File::open(&p).unwrap();
        let mut slice = PayloadSlice::new(f2, desc.offset, desc.len).unwrap();
        let mut out = Vec::new();
        slice.read_to_end(&mut out).unwrap();
        assert_eq!(out, body);

        let _ = std::fs::remove_dir_all(&dir);
    }
}
