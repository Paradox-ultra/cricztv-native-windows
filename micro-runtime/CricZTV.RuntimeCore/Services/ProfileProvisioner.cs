using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public sealed class ProfileProvisioner
{
    public static readonly string[] BluetoothPackages =
    [
        "com.android.bluetooth",
        "com.google.android.bluetooth",
        "com.android.bluetoothmidiservice"
    ];

    public static readonly string[] OptionalGmsPackages =
    [
        "com.google.android.gms",
        "com.google.android.gsf"
    ];

    public static readonly string[] StrippablePackages =
    [
        "com.android.bluetooth",
        "com.google.android.bluetooth",
        "com.android.bluetoothmidiservice",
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

        if (!_config.UseFastSnapshot)
        {
            CleanupSnapshotArtifacts();
        }

        var apiLevel = ReadApiLevelFromBuildProp(Path.Combine(_config.SystemDir, "build.prop"));
        var iniContent =
            $"avd.ini.encoding=UTF-8\n" +
            $"path={AvdDirectory}\n" +
            $"path.rel=CricZTV.avd\n" +
            $"target=android-{apiLevel}\n";
        File.WriteAllText(IniFilePath, iniContent);

        var sysDirNorm = _config.SystemDir.TrimEnd('\\', '/') + "\\";
        var forceCold = _config.UseFastSnapshot ? "no" : "yes";
        var forceFast = _config.UseFastSnapshot ? "yes" : "no";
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
            $"vm.heapSize={_config.VmHeapMb}\n" +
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
            $"fastboot.forceColdBoot={forceCold}\n" +
            $"fastboot.forceFastBoot={forceFast}\n" +
            $"runtime.network.latency=none\n" +
            $"runtime.network.speed=full\n" +
            $"showDeviceFrame=no\n" +
            $"image.sysdir.1={sysDirNorm}\n";
        File.WriteAllText(ConfigIniPath, configContent);
    }

    public async Task ApplyRuntimeStrippingAndTabletPolicyAsync(CancellationToken ct = default)
    {
        if (_config.ProfileProvisionVersion < RuntimeConfig.TargetProfileProvisionVersion || !_config.RuntimeStripped)
        {
            foreach (var pkg in StrippablePackages)
            {
                ct.ThrowIfCancellationRequested();
                await _adb.ShellAsync($"pm disable-user --user 0 {pkg}; am force-stop {pkg}", 6000, ct);
            }

            if (!_config.EnableGms)
            {
                foreach (var gmsPkg in OptionalGmsPackages)
                {
                    ct.ThrowIfCancellationRequested();
                    await _adb.ShellAsync($"pm disable-user --user 0 {gmsPkg}; am force-stop {gmsPkg}", 6000, ct);
                }
            }

            _config.RuntimeStripped = true;
            _config.ProfileProvisionVersion = RuntimeConfig.TargetProfileProvisionVersion;
            _config.Save();
        }
        else if (_config.EnableGms)
        {
            foreach (var gmsPkg in OptionalGmsPackages)
            {
                await _adb.ShellAsync($"pm enable {gmsPkg}", 5000, ct);
            }
        }

        await EnsureBluetoothSuppressedAsync(ct);

        // Enforce tablet landscape immersive display, disable costly animations, stay awake
        var wmCmds = TabletDisplayManager.BuildWmCommands(_config.DisplayWidth, _config.DisplayHeight, _config.DisplayDpi);
        await _adb.ShellAsync(
            $"settings put global bluetooth_on 0;" +
            $"settings put global policy_control immersive.full=*;" +
            $"settings put secure immersive_mode_confirmations confirmed;" +
            $"settings put global window_animation_scale 0;" +
            $"settings put global transition_animation_scale 0;" +
            $"settings put global animator_duration_scale 0;" +
            $"settings put system accelerometer_rotation 0;" +
            $"settings put system user_rotation 0;" +
            $"settings put system screen_off_timeout 2147483647;" +
            $"svc power stayon true;" +
            $"wm dismiss-keyguard;" +
            $"{wmCmds}",
            12000,
            ct);
    }

    public async Task<bool> VerifyBluetoothDisabledAsync(CancellationToken ct = default)
    {
        var btSetting = await _adb.ShellAsync("settings get global bluetooth_on", 4000, ct);
        var btServices = await _adb.ShellAsync("dumpsys activity services bluetooth", 5000, ct);
        var settingZero = btSetting.ExitCode == 0 && btSetting.StdOut.Trim() == "0";
        if (!settingZero || btServices.ExitCode != 0)
        {
            return false;
        }

        // ConnectionRecord entries for disabled packages remain marked DEAD; only fail if a live ServiceRecord exists.
        var hasLiveBtService = btServices.StdOut.Split('\n').Any(line =>
            !line.Contains("DEAD", StringComparison.OrdinalIgnoreCase) &&
            (line.Contains("ServiceRecord", StringComparison.OrdinalIgnoreCase) ||
             line.Contains("ProcessRecord", StringComparison.OrdinalIgnoreCase)) &&
            (line.Contains("AdapterService", StringComparison.OrdinalIgnoreCase) ||
             line.Contains("GattService", StringComparison.OrdinalIgnoreCase)));

        return !hasLiveBtService;
    }

    public async Task EnsureBluetoothSuppressedAsync(CancellationToken ct = default)
    {
        if (await VerifyBluetoothDisabledAsync(ct))
        {
            return;
        }

        foreach (var btPkg in BluetoothPackages)
        {
            ct.ThrowIfCancellationRequested();
            await _adb.ShellAsync($"pm disable-user --user 0 {btPkg}; am force-stop {btPkg}", 6000, ct);
        }
        await _adb.ShellAsync("settings put global bluetooth_on 0", 4000, ct);
    }

    private void CleanupSnapshotArtifacts()
    {
        try
        {
            var ramImg = Path.Combine(AvdDirectory, "ram.img");
            if (File.Exists(ramImg)) File.Delete(ramImg);

            var snapshotsDir = Path.Combine(AvdDirectory, "snapshots");
            if (Directory.Exists(snapshotsDir)) Directory.Delete(snapshotsDir, true);
        }
        catch
        {
            // Best-effort cleanup of stale snapshot artifacts.
        }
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
