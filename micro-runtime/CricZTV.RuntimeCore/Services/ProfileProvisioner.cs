using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public sealed class ProfileProvisioner
{
    public static readonly string[] StrippablePackages =
    [
        "com.android.vending",
        "com.android.chrome",
        "com.google.android.youtube",
        "com.google.android.apps.maps",
        "com.google.android.apps.photos",
        "com.google.android.gm",
        "com.google.android.calendar",
        "com.google.android.contacts",
        "com.google.android.apps.messaging",
        "com.google.android.dialer",
        "com.google.android.googlequicksearchbox",
        "com.google.android.apps.wellbeing",
        "com.google.android.setupwizard",
        "com.google.android.videos",
        "com.google.android.apps.docs",
        "com.google.android.apps.youtube.music",
        "com.google.android.apps.tachyon",
        "com.google.android.apps.nexuslauncher",
        "com.google.android.feedback",
        "com.google.android.partnersetup",
        "com.google.android.printservice.recommendation",
        "com.google.android.gms.location.history",
        "com.android.camera2",
        "com.google.android.PixelMigratorPrebuilt"
    ];

    private readonly RuntimeConfig _config;
    private readonly AdbClient _adb;

    public ProfileProvisioner(RuntimeConfig config, AdbClient adb)
    {
        _config = config;
        _adb = adb;
    }

    public string AvdDirectory => Path.Combine(_config.ProfileDir, "CricZTV.avd");
    public string IniFilePath => Path.Combine(_config.ProfileDir, "CricZTV.ini");
    public string ConfigIniPath => Path.Combine(AvdDirectory, "config.ini");

    public void EnsureProfileFiles()
    {
        Directory.CreateDirectory(_config.ProfileDir);
        Directory.CreateDirectory(AvdDirectory);

        var apiLevel = ReadApiLevelFromBuildProp(Path.Combine(_config.SystemDir, "build.prop"));
        var iniContent =
            $"avd.ini.encoding=UTF-8\n" +
            $"path={AvdDirectory}\n" +
            $"path.rel=CricZTV.avd\n" +
            $"target=android-{apiLevel}\n";
        File.WriteAllText(IniFilePath, iniContent);

        var sysDirNorm = _config.SystemDir.TrimEnd('\\', '/') + "\\";
        var configContent =
            $"AvdId=CricZTV\n" +
            $"avd.ini.displayname=CricZTV MicroRuntime\n" +
            $"avd.ini.encoding=UTF-8\n" +
            $"abi.type=x86_64\n" +
            $"tag.id=google_apis_playstore\n" +
            $"tag.display=Google Play Store\n" +
            $"PlayStore.enabled=true\n" +
            $"hw.cpu.arch=x86_64\n" +
            $"hw.cpu.ncore={_config.CpuCores}\n" +
            $"hw.ramSize={_config.RamMb}\n" +
            $"vm.heapSize=512\n" +
            $"disk.dataPartition.size=2048M\n" +
            $"hw.lcd.width={_config.DisplayWidth}\n" +
            $"hw.lcd.height={_config.DisplayHeight}\n" +
            $"hw.lcd.density={_config.DisplayDpi}\n" +
            $"hw.gpu.enabled=yes\n" +
            $"hw.gpu.mode={_config.GpuMode}\n" +
            $"hw.audioInput=no\n" +
            $"hw.audioOutput=yes\n" +
            $"hw.camera.back=none\n" +
            $"hw.camera.front=none\n" +
            $"hw.gps=no\n" +
            $"hw.accelerometer=no\n" +
            $"hw.gyroscope=no\n" +
            $"hw.sensors.proximity=no\n" +
            $"hw.sensors.magnetic_field=no\n" +
            $"hw.sensors.orientation=no\n" +
            $"hw.sensors.temperature=no\n" +
            $"hw.sensors.light=no\n" +
            $"hw.sensors.pressure=no\n" +
            $"hw.sensors.humidity=no\n" +
            $"hw.keyboard=yes\n" +
            $"hw.dPad=yes\n" +
            $"hw.mainKeys=no\n" +
            $"hw.trackBall=no\n" +
            $"hw.sdCard=no\n" +
            $"fastboot.forceColdBoot=no\n" +
            $"fastboot.forceFastBoot=yes\n" +
            $"runtime.network.latency=none\n" +
            $"runtime.network.speed=full\n" +
            $"showDeviceFrame=no\n" +
            $"image.sysdir.1={sysDirNorm}\n";
        File.WriteAllText(ConfigIniPath, configContent);
    }

    public async Task ApplyRuntimeStrippingAndTabletPolicyAsync(CancellationToken ct = default)
    {
        if (!_config.RuntimeStripped)
        {
            foreach (var pkg in StrippablePackages)
            {
                ct.ThrowIfCancellationRequested();
                await _adb.ShellAsync($"pm disable-user --user 0 {pkg}", 6000, ct);
            }
            _config.RuntimeStripped = true;
            _config.Save();
        }

        // Enforce tablet landscape immersive display (no Android status/nav bar, no cling dialog, stay awake)
        await _adb.ShellAsync(
            "settings put global policy_control immersive.full=*;" +
            "settings put secure immersive_mode_confirmations confirmed;" +
            "settings put system accelerometer_rotation 0;" +
            "settings put system user_rotation 0;" +
            "settings put system screen_off_timeout 2147483647;" +
            "svc power stayon true;" +
            "wm dismiss-keyguard",
            10000,
            ct);
    }

    private static string ReadApiLevelFromBuildProp(string buildPropPath)
    {
        if (!File.Exists(buildPropPath))
        {
            return "34";
        }
        foreach (var line in File.ReadLines(buildPropPath))
        {
            if (line.StartsWith("ro.build.version.sdk=", StringComparison.Ordinal))
            {
                return line["ro.build.version.sdk=".Length..].Trim();
            }
        }
        return "34";
    }
}
