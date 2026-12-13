using System.Text.Json;
using System.Text.Json.Serialization;

namespace CricZTV.RuntimeCore.Models;

public sealed class RuntimeConfig
{
    public string InstallRoot { get; set; } = AppContext.BaseDirectory.TrimEnd('\\', '/');
    public int AdbServerPort { get; set; } = 5039;
    public int VmConsolePort { get; set; } = 5564;
    public int DisplayWidth { get; set; } = 1920;
    public int DisplayHeight { get; set; } = 1080;
    public int DisplayDpi { get; set; } = 200;
    public int RamMb { get; set; } = 3072;
    public int CpuCores { get; set; } = 4;
    public string GpuMode { get; set; } = "host";
    public string SnapshotName { get; set; } = "cricztv_ready";
    public string PackageName { get; set; } = "com.pro.cricztv";
    public string LaunchActivity { get; set; } = "com.pro.cricztv/.activities.SplashActivity";
    public string ExpectedApkSha256 { get; set; } = "c758e76ad24c8ffd0e324457cc64a449340d7864ebfcc080a957c531928acd4b";
    public string AudioBitrate { get; set; } = "128K";
    public int VideoMaxFps { get; set; } = 60;
    public int VideoBitrateMbps { get; set; } = 16;
    public bool SdkLicenseAccepted { get; set; }
    public string ProvisionedSystemSource { get; set; } = string.Empty;
    public string ProvisionedApkSha256 { get; set; } = string.Empty;
    public bool RuntimeStripped { get; set; }

    [JsonIgnore]
    public string RuntimeDir => Path.Combine(InstallRoot, "Runtime");

    [JsonIgnore]
    public string EngineDir => Path.Combine(RuntimeDir, "Engine");

    [JsonIgnore]
    public string SystemDir => Path.Combine(RuntimeDir, "System");

    [JsonIgnore]
    public string ProfileDir => Path.Combine(RuntimeDir, "Profile");

    [JsonIgnore]
    public string ApplicationDir => Path.Combine(InstallRoot, "Application");

    [JsonIgnore]
    public string ApkPath => Path.Combine(ApplicationDir, "base.apk");

    [JsonIgnore]
    public string DataDir => Path.Combine(InstallRoot, "Data");

    [JsonIgnore]
    public string LogsDir => Path.Combine(InstallRoot, "Logs");

    [JsonIgnore]
    public string ConfigDir => Path.Combine(InstallRoot, "Config");

    [JsonIgnore]
    public string ConfigFilePath => Path.Combine(ConfigDir, "runtime.json");

    [JsonIgnore]
    public string EmulatorExePath => Path.Combine(EngineDir, "emulator.exe");

    [JsonIgnore]
    public string AdbExePath => Path.Combine(EngineDir, "platform-tools", "adb.exe");

    [JsonIgnore]
    public string ScrcpyExePath => Path.Combine(EngineDir, "scrcpy", "scrcpy.exe");

    [JsonIgnore]
    public string AvdSerial => $"emulator-{VmConsolePort}";

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(RuntimeDir);
        Directory.CreateDirectory(EngineDir);
        Directory.CreateDirectory(SystemDir);
        Directory.CreateDirectory(ProfileDir);
        Directory.CreateDirectory(ApplicationDir);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(ConfigDir);
    }

    public static RuntimeConfig LoadOrCreate(string? installRoot = null)
    {
        var root = string.IsNullOrWhiteSpace(installRoot)
            ? ResolveDefaultRoot()
            : Path.GetFullPath(installRoot);

        var configPath = Path.Combine(root, "Config", "runtime.json");
        RuntimeConfig cfg;
        if (File.Exists(configPath))
        {
            try
            {
                var json = File.ReadAllText(configPath);
                cfg = JsonSerializer.Deserialize<RuntimeConfig>(json) ?? new RuntimeConfig();
            }
            catch
            {
                cfg = new RuntimeConfig();
            }
        }
        else
        {
            cfg = new RuntimeConfig();
        }

        cfg.InstallRoot = root;
        cfg.EnsureDirectories();
        return cfg;
    }

    public void Save()
    {
        EnsureDirectories();
        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(this, options));
    }

    public static string ResolveDefaultRoot()
    {
        var procDir = Path.GetDirectoryName(Environment.ProcessPath);
        foreach (var candidate in new[] { procDir, AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var trimmed = candidate.TrimEnd('\\', '/');
            if (Directory.Exists(Path.Combine(trimmed, "Runtime", "Engine")) ||
                File.Exists(Path.Combine(trimmed, "Config", "runtime.json")))
            {
                return trimmed;
            }
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CricZTV-MicroRuntime");
    }
}
