using System.Text.Json;
using System.Text.Json.Serialization;

namespace CricZTV.RuntimeCore.Models;

public sealed class WindowBoundsConfig
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1360;
    public double Height { get; set; } = 820;
    public bool IsMaximized { get; set; }
}

public sealed class RuntimeConfig
{
    public const int CurrentSchemaVersion = 2;
    public const int TargetProfileProvisionVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string InstallRoot { get; set; } = AppContext.BaseDirectory.TrimEnd('\\', '/');
    public int AdbServerPort { get; set; } = 5039;
    public int VmConsolePort { get; set; } = 5564;
    public ResourcePreset ResourcePreset { get; set; } = ResourcePreset.Auto;
    public string TabletResolutionTier { get; set; } = "1600x900@180";
    public int DisplayWidth { get; set; } = 1600;
    public int DisplayHeight { get; set; } = 900;
    public int DisplayDpi { get; set; } = 180;
    public int RamMb { get; set; } = 1536;
    public int VmHeapMb { get; set; } = 256;
    public int CpuCores { get; set; } = 3;
    public string GpuMode { get; set; } = "host";
    public string SnapshotName { get; set; } = "cricztv_ready";
    public bool UseFastSnapshot { get; set; }
    public bool EnableGms { get; set; }
    public string PackageName { get; set; } = "com.pro.cricztv";
    public string LaunchActivity { get; set; } = "com.pro.cricztv/.activities.SplashActivity";
    public string ExpectedApkSha256 { get; set; } = "c758e76ad24c8ffd0e324457cc64a449340d7864ebfcc080a957c531928acd4b";
    public string AudioBitrate { get; set; } = "128K";
    public int VideoMaxFps { get; set; } = 60;
    public int VideoBitrateMbps { get; set; } = 12;
    public bool SdkLicenseAccepted { get; set; }
    public string ProvisionedSystemSource { get; set; } = string.Empty;
    public string ProvisionedApkSha256 { get; set; } = string.Empty;
    public bool RuntimeStripped { get; set; }
    public int ProfileProvisionVersion { get; set; }
    public WindowBoundsConfig WindowBounds { get; set; } = new();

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
    public string SharedSystemCacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CricZTV-MicroRuntime",
        "SystemCache");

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
        Directory.CreateDirectory(SharedSystemCacheDir);
    }

    public void ApplyPreset(ResourcePreset preset, HostHardwareInfo? host = null)
    {
        var profile = Services.TabletDisplayManager.ResolveTier(TabletResolutionTier);
        var resolved = HostHardwareDetector.ResolvePresetProfile(preset, host);
        ResourcePreset = preset;
        RamMb = resolved.RamMb;
        CpuCores = resolved.CpuCores;
        VmHeapMb = resolved.VmHeapMb;
        VideoBitrateMbps = resolved.VideoBitrateMbps;
        VideoMaxFps = resolved.VideoMaxFps;

        // Apply tier matching the preset when using Auto or when switching presets explicitly
        var presetTier = Services.TabletDisplayManager.ResolveTier(resolved.ResolutionTier);
        Services.TabletDisplayManager.ApplyTierToConfig(this, presetTier ?? profile);
    }

    public bool MigrateFromV8IfNeeded(bool existedOnDisk, int parsedSchemaVersion, HostHardwareInfo? host = null)
    {
        bool migrated = false;

        if (!existedOnDisk)
        {
            ApplyPreset(ResourcePreset, host);
            SchemaVersion = CurrentSchemaVersion;
            return false;
        }

        if (parsedSchemaVersion < CurrentSchemaVersion)
        {
            migrated = true;
            SchemaVersion = CurrentSchemaVersion;

            // Legacy v8.0 hardcoded 3072 MB / 4 cores / 1920x1080 / 16 Mbps -> move to Balanced/Auto
            if (RamMb >= 3072 || RamMb <= 0)
            {
                ApplyPreset(ResourcePreset.Auto, host);
            }
            else if (string.IsNullOrWhiteSpace(TabletResolutionTier))
            {
                var tier = Services.TabletDisplayManager.SelectTierForHostViewport(DisplayWidth, DisplayHeight, 1.0);
                Services.TabletDisplayManager.ApplyTierToConfig(this, tier);
            }

            // Force one-time v8.1 profile policy re-strip (Bluetooth removal, animation off, GMS off)
            ProfileProvisionVersion = 0;
            RuntimeStripped = false;
        }

        if (WindowBounds is null)
        {
            WindowBounds = new WindowBoundsConfig();
            migrated = true;
        }

        if (VmHeapMb <= 0)
        {
            VmHeapMb = 256;
            migrated = true;
        }

        if (!Services.TabletDisplayManager.MeetsTabletSmallestWidth(DisplayWidth, DisplayHeight, DisplayDpi))
        {
            var safeTier = Services.TabletDisplayManager.ResolveTier(TabletResolutionTier);
            Services.TabletDisplayManager.ApplyTierToConfig(this, safeTier);
            migrated = true;
        }

        return migrated;
    }

    public static RuntimeConfig LoadOrCreate(string? installRoot = null)
    {
        var root = string.IsNullOrWhiteSpace(installRoot)
            ? ResolveDefaultRoot()
            : Path.GetFullPath(installRoot);

        var configPath = Path.Combine(root, "Config", "runtime.json");
        RuntimeConfig cfg;
        bool existedOnDisk = File.Exists(configPath);
        int parsedSchemaVersion = 0;

        if (existedOnDisk)
        {
            try
            {
                var json = File.ReadAllText(configPath);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(nameof(SchemaVersion), out var svProp) && svProp.TryGetInt32(out var sv))
                {
                    parsedSchemaVersion = sv;
                }
                cfg = JsonSerializer.Deserialize<RuntimeConfig>(json) ?? new RuntimeConfig();
            }
            catch
            {
                cfg = new RuntimeConfig();
                existedOnDisk = false;
            }
        }
        else
        {
            cfg = new RuntimeConfig();
        }

        cfg.InstallRoot = root;
        cfg.EnsureDirectories();
        var migrated = cfg.MigrateFromV8IfNeeded(existedOnDisk, parsedSchemaVersion);
        if (migrated || !existedOnDisk)
        {
            cfg.Save();
        }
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
