using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using CricZTV.RuntimeCore.Models;
using CricZTV.RuntimeCore.Services;
using Microsoft.Win32;

namespace CricZTV.Installer.Services;

public static class InstallerEngine
{
    public const string ExpectedApkSha256 = "c758e76ad24c8ffd0e324457cc64a449340d7864ebfcc080a957c531928acd4b";
    public const string DefaultReleaseApkUrl = "https://github.com/Paradox-ultra/cricztv-native-windows/releases/latest/download/base.apk";
    private const string UninstallRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CricZTVMicroRuntime";

    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CricZTV-MicroRuntime");

    public static string? LocateLocalApk(string? explicitPath = null)
    {
        var candidates = new List<string?>
        {
            explicitPath,
            Path.Combine(AppContext.BaseDirectory, "base.apk"),
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory)!, "base.apk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "base.apk")
        };

        foreach (var path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try
                {
                    if (ApkManager.ComputeSha256(path).Equals(ExpectedApkSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return path;
                    }
                }
                catch { }
            }
        }
        return null;
    }

    public static async Task InstallAsync(
        string installDir,
        string? apkSourcePath,
        IProgress<(string Message, double Percent)>? progress,
        CancellationToken ct = default)
    {
        installDir = Path.GetFullPath(installDir);
        Directory.CreateDirectory(installDir);

        progress?.Report(("Extracting CricZ TV MicroRuntime engine and host...", 10));
        await Task.Run(() => ExtractPayload(installDir, progress, ct), ct);

        var config = RuntimeConfig.LoadOrCreate(installDir);
        config.EnsureDirectories();

        // Provision Application/base.apk (verified by SHA-256)
        var resolvedApk = LocateLocalApk(apkSourcePath);
        if (resolvedApk is not null)
        {
            progress?.Report(("Verifying and installing original base.apk...", 72));
            File.Copy(resolvedApk, config.ApkPath, overwrite: true);
        }
        else if (!File.Exists(config.ApkPath))
        {
            progress?.Report(("Downloading original base.apk from GitHub Release...", 72));
            await DownloadVerifiedApkAsync(config.ApkPath, ct);
        }

        if (!File.Exists(config.ApkPath) ||
            !ApkManager.ComputeSha256(config.ApkPath).Equals(ExpectedApkSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("base.apk verification failed. Expected unmodified CricZ TV v7.0 APK.");
        }

        // Register Windows Uninstall entry using CricZTV.exe --uninstall (avoids duplicating 300MB installer binary)
        progress?.Report(("Registering Windows shortcuts and uninstaller...", 88));
        var hostExe = Path.Combine(installDir, "CricZTV.exe");
        RegisterUninstallEntry(installDir, hostExe);
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CricZ TV", "CricZ TV.lnk"),
            hostExe,
            installDir,
            "Launch CricZ TV MicroRuntime");
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CricZ TV.lnk"),
            hostExe,
            installDir,
            "Launch CricZ TV MicroRuntime");

        config.Save();
        progress?.Report(("Installation complete.", 100));
    }

    public static void Uninstall(string installDir)
    {
        installDir = Path.GetFullPath(installDir);

        // Terminate running CricZTV / isolated runtime processes before file cleanup
        foreach (var procName in new[] { "CricZTV", "scrcpy" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
            }
        }

        var engineNorm = Path.Combine(installDir, "Runtime", "Engine");
        foreach (var p in Process.GetProcessesByName("qemu-system-x86_64-headless"))
        {
            try
            {
                if (p.MainModule?.FileName?.StartsWith(engineNorm, StringComparison.OrdinalIgnoreCase) == true)
                {
                    p.Kill(entireProcessTree: true);
                }
            }
            catch { }
        }

        var startMenuFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CricZ TV");
        if (Directory.Exists(startMenuFolder))
        {
            Directory.Delete(startMenuFolder, true);
        }

        var desktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CricZ TV.lnk");
        if (File.Exists(desktopShortcut))
        {
            File.Delete(desktopShortcut);
        }

        Registry.CurrentUser.DeleteSubKeyTree(UninstallRegistryKey, throwOnMissingSubKey: false);

        if (Directory.Exists(installDir))
        {
            // If running from Uninstall.exe inside installDir, schedule self-deletion after exit
            var selfExe = Environment.ProcessPath ?? string.Empty;
            if (selfExe.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
            {
                var cmd = $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{installDir}\"";
                Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            else
            {
                Directory.Delete(installDir, true);
            }
        }
    }

    private static void ExtractPayload(
        string installDir,
        IProgress<(string Message, double Percent)>? progress,
        CancellationToken ct)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("CricZTV.Installer.payload.zip")
            ?? throw new InvalidOperationException("Embedded MicroRuntime payload.zip missing from installer executable.");

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        int total = Math.Max(1, archive.Entries.Count);
        int index = 0;

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            index++;

            var destPath = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
            if (!destPath.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            entry.ExtractToFile(destPath, overwrite: true);

            if (index % 10 == 0 || index == total)
            {
                var pct = 10.0 + (double)index / total * 60.0;
                progress?.Report(($"Extracting {entry.Name} ({index}/{total})...", pct));
            }
        }
    }

    private static async Task DownloadVerifiedApkAsync(string destinationApk, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var bytes = await http.GetByteArrayAsync(DefaultReleaseApkUrl, ct);
        await File.WriteAllBytesAsync(destinationApk, bytes, ct);
    }

    private static void RegisterUninstallEntry(string installDir, string hostExe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegistryKey);
        key.SetValue("DisplayName", "CricZ TV MicroRuntime");
        key.SetValue("Publisher", "Paradox-ultra");
        key.SetValue("DisplayVersion", "8.0.0");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", hostExe);
        key.SetValue("UninstallString", $"\"{hostExe}\" --uninstall --install-dir \"{installDir}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        var wshType = Type.GetTypeFromProgID("WScript.Shell");
        if (wshType is null) return;

        dynamic shell = Activator.CreateInstance(wshType)!;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetPath;
        shortcut.WorkingDirectory = workingDir;
        shortcut.IconLocation = targetPath;
        shortcut.Description = description;
        shortcut.Save();
    }
}
