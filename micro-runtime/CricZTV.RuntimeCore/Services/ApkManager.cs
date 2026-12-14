using System.Security.Cryptography;
using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public sealed class ApkManager
{
    private readonly RuntimeConfig _config;
    private readonly AdbClient _adb;

    public ApkManager(RuntimeConfig config, AdbClient adb)
    {
        _config = config;
        _adb = adb;
    }

    public static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public bool VerifyApkIntegrity(out string actualSha256, out string error)
    {
        actualSha256 = string.Empty;
        error = string.Empty;

        if (!File.Exists(_config.ApkPath))
        {
            error = $"Original APK not found at {_config.ApkPath}. Place base.apk in Application/base.apk.";
            return false;
        }

        actualSha256 = ComputeSha256(_config.ApkPath);
        if (!string.IsNullOrWhiteSpace(_config.ExpectedApkSha256)
            && !actualSha256.Equals(_config.ExpectedApkSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            error = $"APK SHA-256 mismatch! Expected {_config.ExpectedApkSha256}, actual {actualSha256}. Refusing modified APK.";
            return false;
        }

        return true;
    }

    public async Task EnsureInstalledAndConfiguredAsync(CancellationToken ct = default)
    {
        if (!VerifyApkIntegrity(out var actualSha256, out var error))
        {
            throw new InvalidOperationException(error);
        }

        var pmPath = await _adb.ShellAsync($"pm path {_config.PackageName}", 5000, ct);
        var isInstalled = pmPath.ExitCode == 0 && pmPath.StdOut.Contains("package:", StringComparison.Ordinal);
        var needsReinstall = !isInstalled ||
                             !actualSha256.Equals(_config.ProvisionedApkSha256, StringComparison.OrdinalIgnoreCase);

        if (needsReinstall)
        {
            var installRes = await _adb.RunForDeviceAsync($"install -r -d \"{_config.ApkPath}\"", 90000, ct);
            if (installRes.ExitCode != 0 ||
                (!installRes.StdOut.Contains("Success", StringComparison.OrdinalIgnoreCase)
                 && !installRes.StdErr.Contains("Success", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"APK installation failed: {installRes.StdOut} {installRes.StdErr}");
            }

            _config.ProvisionedApkSha256 = actualSha256;
            _config.Save();
        }

        await _adb.ShellAsync(
            $"pm grant {_config.PackageName} android.permission.POST_NOTIFICATIONS 2>/dev/null; " +
            $"appops set {_config.PackageName} SYSTEM_ALERT_WINDOW allow",
            6000,
            ct);
    }

    public async Task LaunchCricZAsync(bool forceRestart = false, CancellationToken ct = default)
    {
        var restartFlag = forceRestart ? "-S " : string.Empty;
        await _adb.ShellAsync($"am start -W {restartFlag}-n {_config.LaunchActivity}", 15000, ct);
    }
}
