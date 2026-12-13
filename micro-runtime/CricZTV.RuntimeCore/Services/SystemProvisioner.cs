using System.IO.Compression;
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

public sealed class SystemProvisioner
{
    private const string RepoXmlUrl = "https://dl.google.com/android/repository/sys-img/google_apis_playstore/sys-img2-3.xml";
    private const string RepoBaseUrl = "https://dl.google.com/android/repository/sys-img/google_apis_playstore/";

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

    public SystemProvisioner(RuntimeConfig config)
    {
        _config = config;
    }

    public bool IsSystemProvisioned()
    {
        return RequiredSystemFiles.All(f => File.Exists(Path.Combine(_config.SystemDir, f)))
            && HasArmNativeBridge(Path.Combine(_config.SystemDir, "build.prop"));
    }

    public string? FindLocalSdkSystemImage()
    {
        var candidates = new List<string>();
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
            if (Directory.Exists(x64Dir)
                && RequiredSystemFiles.All(f => File.Exists(Path.Combine(x64Dir, f)))
                && HasArmNativeBridge(Path.Combine(x64Dir, "build.prop")))
            {
                candidates.Add(x64Dir);
            }
        }

        return candidates.FirstOrDefault();
    }

    public async Task ImportFromLocalDirectoryAsync(
        string sourceSystemDir,
        IProgress<(string Message, double Percent)>? progress = null,
        CancellationToken ct = default)
    {
        if (!Directory.Exists(sourceSystemDir))
        {
            throw new DirectoryNotFoundException($"Source system image directory not found: {sourceSystemDir}");
        }

        Directory.CreateDirectory(_config.SystemDir);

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
            progress?.Report(($"Importing runtime image component: {name}", totalBytes == 0 ? 0 : (double)copiedBytes / totalBytes * 100.0));

            await CopyFileAsync(srcFile, dstFile, delta =>
            {
                copiedBytes += delta;
                if (totalBytes > 0)
                {
                    progress?.Report(($"Importing {name}...", Math.Min(99.5, (double)copiedBytes / totalBytes * 100.0)));
                }
            }, ct);
        }

        var dataTemplate = Path.Combine(sourceSystemDir, "data");
        if (Directory.Exists(dataTemplate))
        {
            CopyDirectory(dataTemplate, Path.Combine(_config.SystemDir, "data"));
        }

        _config.ProvisionedSystemSource = sourceSystemDir;
        _config.Save();
        progress?.Report(("Android x86_64 system runtime imported.", 100.0));
    }

    public async Task<OfficialSystemPackage> FetchLatestOfficialPackageAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var xmlText = await http.GetStringAsync(RepoXmlUrl, ct);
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

        // Prefer API 34 (smallest official x86_64 image with libndk_translation ~1.44 GB) or latest available
        return packages.FirstOrDefault(p => p.ApiPath.StartsWith("system-images;android-34;", StringComparison.Ordinal))
               ?? packages.FirstOrDefault()
               ?? throw new InvalidOperationException("No x86_64 official system image found in Google repository XML.");
    }

    public async Task DownloadAndExtractOfficialPackageAsync(
        OfficialSystemPackage package,
        IProgress<(string Message, double Percent)>? progress = null,
        CancellationToken ct = default)
    {
        var tempZip = Path.Combine(_config.DataDir, "official-system-image.zip.tmp");
        var extractDir = Path.Combine(_config.DataDir, "system-extract-tmp");

        try
        {
            if (Directory.Exists(extractDir))
            {
                Directory.Delete(extractDir, true);
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            using var response = await http.GetAsync(package.ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? package.SizeBytes;
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct))
            await using (var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 128, true))
            {
                var buffer = new byte[1024 * 128];
                long readTotal = 0;
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (totalBytes > 0)
                    {
                        var pct = (double)readTotal / totalBytes * 80.0;
                        progress?.Report(($"Downloading official runtime image ({readTotal / 1024 / 1024} / {totalBytes / 1024 / 1024} MB)...", pct));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(package.Sha1Hex))
            {
                progress?.Report(("Verifying SHA-1 checksum of official runtime archive...", 82.0));
                await using var verifyStream = File.OpenRead(tempZip);
                var hashBytes = await SHA1.HashDataAsync(verifyStream, ct);
                var actualSha1 = Convert.ToHexString(hashBytes).ToLowerInvariant();
                if (!actualSha1.Equals(package.Sha1Hex.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"SHA-1 mismatch! Expected {package.Sha1Hex}, got {actualSha1}.");
                }
            }

            progress?.Report(("Extracting stripped Android system image...", 86.0));
            ZipFile.ExtractToDirectory(tempZip, extractDir);

            // Official archive typically contains a single root folder (e.g. x86_64/)
            var sysRoot = Directory.GetFiles(extractDir, "system.img", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName)
                .FirstOrDefault()
                ?? throw new InvalidDataException("system.img not found inside downloaded archive.");

            await ImportFromLocalDirectoryAsync(sysRoot, new Progress<(string Message, double Percent)>(p =>
            {
                progress?.Report((p.Message, 88.0 + p.Percent * 0.12));
            }), ct);

            _config.ProvisionedSystemSource = package.ArchiveUrl;
            _config.SdkLicenseAccepted = true;
            _config.Save();
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        }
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
