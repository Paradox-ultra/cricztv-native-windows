use sha2::{Digest, Sha256};
use std::ffi::OsStr;
use std::fs::File;
use std::io::{self, Read};
use std::os::windows::ffi::OsStrExt;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::Command;
use windows_sys::Win32::Foundation::{CloseHandle, MAX_PATH};
use windows_sys::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;
use windows_sys::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, Process32FirstW, Process32NextW, PROCESSENTRY32W, TH32CS_SNAPPROCESS,
};
use windows_sys::Win32::System::Registry::{
    RegCloseKey, RegCreateKeyW, RegSetValueExW, HKEY, HKEY_CURRENT_USER, REG_SZ,
};
use windows_sys::Win32::System::Threading::{
    OpenProcess, QueryFullProcessImageNameW, TerminateProcess, WaitForSingleObject,
    PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE, PROCESS_TERMINATE,
};

pub const EXPECTED_APK_SHA256: &str =
    "c758e76ad24c8ffd0e324457cc64a449340d7864ebfcc080a957c531928acd4b";

const APK_URLS: &[&str] = &[
    "https://github.com/Paradox-ultra/cricztv-native-windows/releases/latest/download/base.apk",
    "https://github.com/Paradox-ultra/cricztv-native-windows/releases/download/v8.0.0/base.apk",
];

const CREATE_NO_WINDOW: u32 = 0x0800_0000;

pub fn to_wide(s: &str) -> Vec<u16> {
    OsStr::new(s).encode_wide().chain(std::iter::once(0)).collect()
}

pub fn default_install_dir() -> PathBuf {
    let base = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from(r"C:\Users\Public"));
    base.join("CricZTV-MicroRuntime")
}

pub fn free_disk_space_mb(path: &Path) -> io::Result<u64> {
    let mut probe = path.to_path_buf();
    while !probe.exists() {
        if let Some(parent) = probe.parent() {
            probe = parent.to_path_buf();
        } else {
            break;
        }
    }
    let wide = to_wide(&probe.to_string_lossy());
    let mut avail: u64 = 0;
    let ok = unsafe {
        GetDiskFreeSpaceExW(
            wide.as_ptr(),
            &mut avail as *mut u64,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
        )
    };
    if ok == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(avail / (1024 * 1024))
}

pub fn normalize_win_prefix(s: String) -> String {
    let lower = s.to_lowercase();
    if let Some(stripped) = lower.strip_prefix(r"\\?\") {
        stripped.to_string()
    } else {
        lower
    }
}

pub fn stop_processes_in_dir(install_dir: &Path) {
    let norm_root = normalize_win_prefix(
        install_dir
            .canonicalize()
            .unwrap_or_else(|_| install_dir.to_path_buf())
            .to_string_lossy()
            .into_owned(),
    );
    let self_pid = std::process::id();

    unsafe {
        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == windows_sys::Win32::Foundation::INVALID_HANDLE_VALUE {
            return;
        }
        let mut entry: PROCESSENTRY32W = std::mem::zeroed();
        entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;

        if Process32FirstW(snap, &mut entry) != 0 {
            loop {
                let pid = entry.th32ProcessID;
                if pid != 0 && pid != self_pid {
                    let h = OpenProcess(
                        PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_TERMINATE | PROCESS_SYNCHRONIZE,
                        0,
                        pid,
                    );
                    if !h.is_null() {
                        let mut buf = [0u16; MAX_PATH as usize * 2];
                        let mut len = buf.len() as u32;
                        if QueryFullProcessImageNameW(h, 0, buf.as_mut_ptr(), &mut len) != 0 {
                            let proc_path =
                                String::from_utf16_lossy(&buf[..len as usize]).to_lowercase();
                            if proc_path.starts_with(&norm_root) {
                                TerminateProcess(h, 1);
                                WaitForSingleObject(h, 3000);
                            }
                        }
                        CloseHandle(h);
                    }
                }
                if Process32NextW(snap, &mut entry) == 0 {
                    break;
                }
            }
        }
        CloseHandle(snap);
    }
}

pub fn compute_sha256_hex(path: &Path) -> io::Result<String> {
    let mut file = File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = file.read(&mut buf)?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    let digest = hasher.finalize();
    Ok(digest.iter().map(|b| format!("{b:02x}")).collect())
}

pub fn is_valid_apk(path: &Path) -> bool {
    if !path.is_file() {
        return false;
    }
    compute_sha256_hex(path)
        .map(|h| h.eq_ignore_ascii_case(EXPECTED_APK_SHA256))
        .unwrap_or(false)
}

pub fn provision_apk<F>(
    install_dir: &Path,
    explicit_apk: Option<&Path>,
    mut on_status: F,
) -> io::Result<PathBuf>
where
    F: FnMut(&str),
{
    let app_dir = install_dir.join("Application");
    std::fs::create_dir_all(&app_dir)?;
    let target_apk = app_dir.join("base.apk");

    let exe_dir = std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(Path::to_path_buf));
    let downloads_apk = std::env::var_os("USERPROFILE")
        .map(|p| PathBuf::from(p).join("Downloads").join("base.apk"));

    let mut candidates: Vec<PathBuf> = Vec::new();
    if let Some(p) = explicit_apk {
        candidates.push(p.to_path_buf());
    }
    if let Some(d) = exe_dir {
        candidates.push(d.join("base.apk"));
    }
    if let Some(dl) = downloads_apk {
        candidates.push(dl);
    }
    candidates.push(target_apk.clone());

    for cand in candidates {
        if is_valid_apk(&cand) {
            if cand != target_apk {
                on_status("Copying & verifying original CricZ TV base.apk...");
                std::fs::copy(&cand, &target_apk)?;
            } else {
                on_status("Verified existing CricZ TV base.apk.");
            }
            return Ok(target_apk);
        }
    }

    on_status("Downloading original base.apk (13.7 MB) from GitHub Release...");
    let part_path = app_dir.join("base.apk.part");
    let mut downloaded = false;

    for url in APK_URLS {
        let status = Command::new("curl.exe")
            .args(["-fL", "--retry", "3", "-o"])
            .arg(&part_path)
            .arg(url)
            .creation_flags(CREATE_NO_WINDOW)
            .status();
        if let Ok(s) = status {
            if s.success() && is_valid_apk(&part_path) {
                downloaded = true;
                break;
            }
        }
    }

    if !downloaded {
        let _ = std::fs::remove_file(&part_path);
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "Failed to locate or download valid unmodified CricZ TV base.apk (SHA-256 mismatch or network failure).",
        ));
    }

    std::fs::rename(&part_path, &target_apk)?;
    Ok(target_apk)
}

pub fn register_uninstall_entry(install_dir: &Path, host_exe: &Path) -> io::Result<()> {
    let subkey = to_wide(r"Software\Microsoft\Windows\CurrentVersion\Uninstall\CricZTVMicroRuntime");
    let mut hkey: HKEY = std::ptr::null_mut();
    let res = unsafe { RegCreateKeyW(HKEY_CURRENT_USER, subkey.as_ptr(), &mut hkey) };
    if res != 0 {
        return Err(io::Error::from_raw_os_error(res as i32));
    }

    let host_str = host_exe.to_string_lossy().to_string();
    let uninstall_str = format!("\"{}\" --uninstall", host_str);
    let pairs = [
        ("DisplayName", "CricZ TV MicroRuntime"),
        ("DisplayVersion", "8.1.0"),
        ("Publisher", "Paradox-ultra"),
        ("InstallLocation", &install_dir.to_string_lossy()),
        ("DisplayIcon", &host_str),
        ("UninstallString", &uninstall_str),
    ];

    for (name, val) in pairs {
        let wname = to_wide(name);
        let wval = to_wide(val);
        let byte_len = (wval.len() * 2) as u32;
        unsafe {
            RegSetValueExW(
                hkey,
                wname.as_ptr(),
                0,
                REG_SZ,
                wval.as_ptr() as *const u8,
                byte_len,
            );
        }
    }

    unsafe {
        RegCloseKey(hkey);
    }
    Ok(())
}

pub fn create_shortcuts(
    install_dir: &Path,
    host_exe: &Path,
    create_desktop: bool,
) -> io::Result<()> {
    let h = host_exe.to_string_lossy().replace('\'', "''");
    let wd = install_dir.to_string_lossy().replace('\'', "''");
    let desktop_flag = if create_desktop { "$true" } else { "$false" };

    let script = format!(
        "$ws = New-Object -ComObject WScript.Shell\n\
         $targets = @()\n\
         $progDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'CricZ TV'\n\
         New-Item -ItemType Directory -Force -Path $progDir | Out-Null\n\
         $targets += (Join-Path $progDir 'CricZ TV.lnk')\n\
         if ({desktop_flag}) {{ $targets += (Join-Path ([Environment]::GetFolderPath('Desktop')) 'CricZ TV.lnk') }}\n\
         foreach ($t in $targets) {{\n\
           $s = $ws.CreateShortcut($t)\n\
           $s.TargetPath = '{h}'\n\
           $s.WorkingDirectory = '{wd}'\n\
           $s.IconLocation = '{h},0'\n\
           $s.Description = 'Launch CricZ TV MicroRuntime'\n\
           $s.Save()\n\
         }}"
    );

    let _ = Command::new("powershell.exe")
        .args(["-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", &script])
        .creation_flags(CREATE_NO_WINDOW)
        .status();

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn strips_windows_unc_prefix_for_process_path_matching() {
        assert_eq!(
            normalize_win_prefix(r"\\?\C:\Users\Test\CricZTV-MicroRuntime".to_string()),
            r"c:\users\test\cricztv-microruntime"
        );
    }
}
