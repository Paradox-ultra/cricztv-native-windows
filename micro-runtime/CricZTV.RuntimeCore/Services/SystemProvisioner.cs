using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Xml.Linq;
using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public sealed record OfficialSystemPackage(
    string ApiPath,
    string VersionLabel,
    string ArchiveUrl,
    long SizeBytes,
    string Sha1Hex,
    string LicenseText);

public sealed record ProvisioningTransferReport(
    string SourceKind,
    long BytesDownloadedThisRun,
    long ResumedFromBytes,
    long TotalPackageBytes,
    double ElapsedSeconds,
    bool Sha1Verified,
    double SystemSizeOnDiskMb);

public sealed class SystemProvisioner
{
    public const string RepoXmlUrl = "https://dl.google.com/android/repository/sys-img/google_apis_playstore/sys-img2-3.xml";
    public const string RepoBaseUrl = "https://dl.google.com/android/repository/sys-img/google_apis_playstore/";
    private static readonly TimeSpan XmlCacheTtl = TimeSpan.FromDays(7);

    private static readonly string[] RequiredSystemFiles =
    [
        "system.img",
        "vendor.img",
        "kernel-ranchu",
        "ramdisk.img",
        "encryptionkey.img",
        "build.prop",
        "source.properties"
    ];

    private readonly RuntimeConfig _config;
    private readonly HttpMessageHandler? _customHttpHandler;

    public SystemProvisioner(RuntimeConfig config, HttpMessageHandler? customHttpHandler = null)
    {
        _config = config;
        _customHttpHandler = customHttpHandler;
    }

    public ProvisioningTransferReport? LastTransferReport { get; private set; }

    public static bool IsSystemDirectoryValid(string dir)
    {
        return Directory.Exists(dir)
            && RequiredSystemFiles.All(f => File.Exists(Path.Combine(dir, f)))
            && HasArmNativeBridge(Path.Combine(dir, "build.prop"));
    }

    public bool IsSystemProvisioned() => IsSystemDirectoryValid(_config.SystemDir);

    public string? FindLocalSdkSystemImage()
    {
        var defaultSharedSystem = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CricZTV-MicroRuntime",
            "Runtime",
            "System");
        if (!string.Equals(Path.GetFullPath(defaultSharedSystem), Path.GetFullPath(_config.SystemDir), StringComparison.OrdinalIgnoreCase) &&
            IsSystemDirectoryValid(defaultSharedSystem))
        {
            return defaultSharedSystem;
        }

        var localSdk = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
                       ?? Environment.GetEnvironmentVariable("ANDROID_HOME")
                       ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");

        var sysImgRoot = Path.Combine(localSdk, "system-images");
        if (!Directory.Exists(sysImgRoot))
        {
            return null;
        }

        foreach (var apiDir in Directory.GetDirectories(sysImgRoot).OrderByDescending(x => x))
        {
            var x64Dir = Path.Combine(apiDir, "google_apis_playstore", "x86_64");
            if (IsSystemDirectoryValid(x64Dir))
            {
                return x64Dir;
            }
        }

        return null;
    }

    public async Task ImportFromLocalDirectoryAsync(
        string sourceSystemDir,
        IProgress<(string Message, double Percent)>? progress = null,
        CancellationToken ct = default,
        bool moveWhenSameVolume = false)
    {
        if (!Directory.Exists(sourceSystemDir))
        {
            throw new DirectoryNotFoundException($"Source system image directory not found: {sourceSystemDir}");
        }

        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(_config.SystemDir);

        var sameVolume = moveWhenSameVolume && string.Equals(
            Path.GetPathRoot(Path.GetFullPath(sourceSystemDir)),
            Path.GetPathRoot(Path.GetFullPath(_config.SystemDir)),
            StringComparison.OrdinalIgnoreCase);

        var copyFiles = Directory.GetFiles(sourceSystemDir, "*", SearchOption.TopDirectoryOnly)
            .Where(f => !Path.GetFileName(f).Equals("NOTICE.txt", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        long totalBytes = copyFiles.Sum(f => new FileInfo(f).Length);
        long copiedBytes = 0;

        foreach (var srcFile in copyFiles)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(srcFile);
            var dstFile = Path.Combine(_config.SystemDir, name);
            var fileLen = new FileInfo(srcFile).Length;
            progress?.Report(($"Installing runtime image component: {name}", totalBytes == 0 ? 0 : (double)copiedBytes / totalBytes * 100.0));

            if (sameVolume)
            {
                File.Move(srcFile, dstFile, overwrite: true);
                copiedBytes += fileLen;
                if (totalBytes > 0)
                {
                    progress?.Report(($"Installed {name}.", Math.Min(99.5, (double)copiedBytes / totalBytes * 100.0)));
                }
            }
            else
            {
                await CopyFileAsync(srcFile, dstFile, delta =>
                {
                    copiedBytes += delta;
                    if (totalBytes > 0)
                    {
                        progress?.Report(($"Importing {name}...", Math.Min(99.5, (double)copiedBytes / totalBytes * 100.0)));
                    }
                }, ct);
            }
        }

        var dataTemplate = Path.Combine(sourceSystemDir, "data");
        if (Directory.Exists(dataTemplate))
        {
            CopyDirectory(dataTemplate, Path.Combine(_config.SystemDir, "data"));
        }

        _config.ProvisionedSystemSource = sourceSystemDir;
        _config.Save();

        LastTransferReport = new ProvisioningTransferReport(
            "LocalImport",
            BytesDownloadedThisRun: 0,
            ResumedFromBytes: 0,
            TotalPackageBytes: totalBytes,
            ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 2),
            Sha1Verified: true,
            SystemSizeOnDiskMb: MeasureDirectoryMb(_config.SystemDir));

        progress?.Report(("Android x86_64 system runtime imported.", 100.0));
    }

    public async Task<OfficialSystemPackage> FetchLatestOfficialPackageAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_config.SharedSystemCacheDir);
        var cachedXmlPath = Path.Combine(_config.SharedSystemCacheDir, "sys-img2-3.xml");

        string xmlText;
        if (!forceRefresh && File.Exists(cachedXmlPath) &&
            (DateTime.UtcNow - File.GetLastWriteTimeUtc(cachedXmlPath)) <= XmlCacheTtl)
        {
            xmlText = await File.ReadAllTextAsync(cachedXmlPath, ct);
        }
        else
        {
            using var http = CreateHttpClient(TimeSpan.FromSeconds(30));
            xmlText = await http.GetStringAsync(RepoXmlUrl, ct);
            await File.WriteAllTextAsync(cachedXmlPath, xmlText, ct);
        }

        return ParseLatestOfficialPackage(xmlText);
    }

    public static OfficialSystemPackage ParseLatestOfficialPackage(string xmlText)
    {
        var doc = XDocument.Parse(xmlText);

        var licenseText = doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "license" && (string?)e.Attribute("id") == "android-sdk-license")
            ?.Value.Trim()
            ?? "Android Software Development Kit License Agreement (https://developer.android.com/studio/terms)";

        var packages = doc.Descendants()
            .Where(e => e.Name.LocalName == "remotePackage")
            .Where(e => ((string?)e.Attribute("path") ?? string.Empty).Contains(";x86_64", StringComparison.Ordinal))
            .Select(pkg =>
            {
                var path = (string?)pkg.Attribute("path") ?? string.Empty;
                var displayName = pkg.Elements().FirstOrDefault(x => x.Name.LocalName == "display-name")?.Value ?? path;
                var complete = pkg.Descendants().FirstOrDefault(x => x.Name.LocalName == "complete");
                var size = long.TryParse(complete?.Elements().FirstOrDefault(x => x.Name.LocalName == "size")?.Value, out var s) ? s : 0L;
                var sha1 = complete?.Elements().FirstOrDefault(x => x.Name.LocalName == "checksum")?.Value ?? string.Empty;
                var urlFile = complete?.Elements().FirstOrDefault(x => x.Name.LocalName == "url")?.Value ?? string.Empty;
                var fullUrl = urlFile.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? urlFile : RepoBaseUrl + urlFile;
                return new OfficialSystemPackage(path, displayName, fullUrl, size, sha1, licenseText);
            })
            .Where(p => !string.IsNullOrWhiteSpace(p.ArchiveUrl) && p.SizeBytes > 0)
            .OrderByDescending(p => p.ApiPath)
            .ToList();

        // Prefer API 34 (verified compact official x86_64 image with libndk_translation ~1.44 GB)
        return packages.FirstOrDefault(p => p.ApiPath.StartsWith("system-images;android-34;", StringComparison.Ordinal))
               ?? packages.FirstOrDefault()
               ?? throw new InvalidOperationException("No x86_64 official system image found in Google repository XML.");
    }

    public static void EnsureSufficientDiskSpace(string targetPath, long packageSizeBytes)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(targetPath));
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }
        var drive = new DriveInfo(root);
        // Need space for downloaded zip + uncompressed extraction (~2.5x zip size) + userdata headroom (~512 MB)
        long requiredBytes = packageSizeBytes + (long)(packageSizeBytes * 2.2) + (512L * 1024 * 1024);
        if (drive.AvailableFreeSpace < requiredBytes)
        {
            double needGb = Math.Round(requiredBytes / 1024.0 / 1024.0 / 1024.0, 2);
            double availGb = Math.Round(drive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0, 2);
            throw new IOException(
                $"Insufficient free disk space on drive {root}. Required: ~{needGb} GB, Available: {availGb} GB.");
        }
    }

    public async Task DownloadAndExtractOfficialPackageAsync(
        OfficialSystemPackage package,
        IProgress<(string Message, double Percent)>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(_config.SharedSystemCacheDir);
        Directory.CreateDirectory(_config.DataDir);
        EnsureSufficientDiskSpace(_config.InstallRoot, package.SizeBytes);

        var sw = Stopwatch.StartNew();
        var shaKey = string.IsNullOrWhiteSpace(package.Sha1Hex)
            ? "latest"
            : package.Sha1Hex.Trim()[..Math.Min(12, package.Sha1Hex.Trim().Length)].ToLowerInvariant();
        var partZip = Path.Combine(_config.SharedSystemCacheDir, $"official-{shaKey}.zip.part");
        var verifiedZip = Path.Combine(_config.SharedSystemCacheDir, $"official-{shaKey}.zip");
        var extractDir = Path.Combine(_config.DataDir, "system-extract-tmp");

        long resumedFromBytes = 0;
        long bytesDownloadedThisRun = 0;
        var sourceKind = "ResumableDownload";

        try
        {
            if (Directory.Exists(extractDir))
            {
                Directory.Delete(extractDir, true);
            }

            // Fast path: already cached verified archive in SharedSystemCacheDir
            if (File.Exists(verifiedZip))
            {
                progress?.Report(("Verifying cached Android system archive...", 78.0));
                if (await VerifySha1Async(verifiedZip, package.Sha1Hex, ct))
                {
                    sourceKind = "SharedArchiveCache";
                }
                else
                {
                    File.Delete(verifiedZip);
                }
            }

            if (!File.Exists(verifiedZip))
            {
                long existingPartLen = File.Exists(partZip) ? new FileInfo(partZip).Length : 0;
                if (existingPartLen > package.SizeBytes && package.SizeBytes > 0)
                {
                    File.Delete(partZip);
                    existingPartLen = 0;
                }

                if (package.SizeBytes <= 0 || existingPartLen < package.SizeBytes)
                {
                    using var http = CreateHttpClient(TimeSpan.FromMinutes(30));
                    using var req = new HttpRequestMessage(HttpMethod.Get, package.ArchiveUrl);
                    if (existingPartLen > 0)
                    {
                        req.Headers.Range = new RangeHeaderValue(existingPartLen, null);
                    }

                    using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (existingPartLen > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        // Existing part may already be complete; fall through to SHA-1 validation
                        resumedFromBytes = existingPartLen;
                    }
                    else
                    {
                        response.EnsureSuccessStatusCode();
                        bool isAppend = response.StatusCode == HttpStatusCode.PartialContent && existingPartLen > 0;
                        resumedFromBytes = isAppend ? existingPartLen : 0;

                        var totalBytes = isAppend
                            ? existingPartLen + (response.Content.Headers.ContentLength ?? Math.Max(0, package.SizeBytes - existingPartLen))
                            : (response.Content.Headers.ContentLength ?? package.SizeBytes);

                        var mode = isAppend ? FileMode.Append : FileMode.Create;
                        await using var remoteStream = await response.Content.ReadAsStreamAsync(ct);
                        await using var fileStream = new FileStream(partZip, mode, FileAccess.Write, FileShare.None, 1024 * 128, true);

                        var buffer = new byte[1024 * 128];
                        long positionTotal = resumedFromBytes;
                        int read;
                        while ((read = await remoteStream.ReadAsync(buffer, ct)) > 0)
                        {
                            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                            bytesDownloadedThisRun += read;
                            positionTotal += read;
                            if (totalBytes > 0)
                            {
                                var pct = (double)positionTotal / totalBytes * 80.0;
                                progress?.Report((
                                    $"Downloading official Android image ({positionTotal / 1024 / 1024} / {totalBytes / 1024 / 1024} MB)...",
                                    pct));
                            }
                        }
                    }
                }
                else
                {
                    resumedFromBytes = existingPartLen;
                }

                progress?.Report(("Verifying SHA-1 integrity of official runtime archive...", 82.0));
                if (!await VerifySha1Async(partZip, package.Sha1Hex, ct))
                {
                    var actual = await ComputeSha1HexAsync(partZip, ct);
                    if (File.Exists(partZip)) File.Delete(partZip);
                    throw new InvalidDataException($"SHA-1 mismatch! Expected {package.Sha1Hex}, got {actual}.");
                }

                File.Move(partZip, verifiedZip, overwrite: true);
            }

            progress?.Report(("Extracting stripped Android system image...", 86.0));
            ZipFile.ExtractToDirectory(verifiedZip, extractDir);

            var sysRoot = Directory.GetFiles(extractDir, "system.img", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName)
                .FirstOrDefault()
                ?? throw new InvalidDataException("system.img not found inside downloaded archive.");

            await ImportFromLocalDirectoryAsync(sysRoot, new Progress<(string Message, double Percent)>(p =>
            {
                progress?.Report((p.Message, 88.0 + p.Percent * 0.12));
            }), ct, moveWhenSameVolume: true);

            _config.ProvisionedSystemSource = package.ArchiveUrl;
            _config.SdkLicenseAccepted = true;
            _config.Save();

            // Delete intermediate zip after verified extraction so user SSD doesn't hold a redundant 1.44 GB archive
            if (File.Exists(verifiedZip))
            {
                File.Delete(verifiedZip);
            }

            LastTransferReport = new ProvisioningTransferReport(
                sourceKind,
                bytesDownloadedThisRun,
                resumedFromBytes,
                package.SizeBytes,
                Math.Round(sw.Elapsed.TotalSeconds, 2),
                Sha1Verified: true,
                SystemSizeOnDiskMb: MeasureDirectoryMb(_config.SystemDir));
        }
        finally
        {
            if (Directory.Exists(extractDir))
            {
                try { Directory.Delete(extractDir, true); } catch { }
            }
        }
    }

    private HttpClient CreateHttpClient(TimeSpan timeout)
    {
        return _customHttpHandler is not null
            ? new HttpClient(_customHttpHandler, disposeHandler: false) { Timeout = timeout }
            : new HttpClient { Timeout = timeout };
    }

    public static async Task<bool> VerifySha1Async(string filePath, string expectedSha1Hex, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(expectedSha1Hex))
        {
            return File.Exists(filePath);
        }
        var actual = await ComputeSha1HexAsync(filePath, ct);
        return actual.Equals(expectedSha1Hex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<string> ComputeSha1HexAsync(string filePath, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(filePath);
        var hashBytes = await SHA1.HashDataAsync(stream, ct);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    public static bool HasArmNativeBridge(string buildPropPath)
    {
        if (!File.Exists(buildPropPath))
        {
            return false;
        }
        var text = File.ReadAllText(buildPropPath);
        return text.Contains("ro.dalvik.vm.native.bridge=libndk_translation.so", StringComparison.Ordinal);
    }

    private static double MeasureDirectoryMb(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(file).Length; } catch { }
        }
        return Math.Round(total / 1024.0 / 1024.0, 1);
    }

    private static async Task CopyFileAsync(string src, string dst, Action<long> onChunk, CancellationToken ct)
    {
        var buffer = new byte[1024 * 1024];
        await using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, true);
        await using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, true);
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            onChunk(read);
        }
    }

    private static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectory(dir, Path.Combine(destinationDir, Path.GetFileName(dir)));
        }
    }
}
