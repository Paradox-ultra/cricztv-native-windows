using CricZTV.RuntimeCore.Models;
using CricZTV.RuntimeCore.Services;
using Xunit;

namespace CricZTV.RuntimeTests;

public class RuntimeCoreTests
{
    [Fact]
    public void RuntimeConfig_CreatesIsolatedDirectoryLayout()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-test-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);
            cfg.Save();

            Assert.True(Directory.Exists(cfg.EngineDir));
            Assert.True(Directory.Exists(cfg.SystemDir));
            Assert.True(Directory.Exists(cfg.ProfileDir));
            Assert.True(Directory.Exists(cfg.ApplicationDir));
            Assert.True(Directory.Exists(cfg.DataDir));
            Assert.True(Directory.Exists(cfg.LogsDir));
            Assert.True(File.Exists(cfg.ConfigFilePath));
            Assert.Equal(1920, cfg.DisplayWidth);
            Assert.Equal(1080, cfg.DisplayHeight);
            Assert.Equal(200, cfg.DisplayDpi);
            Assert.Equal(5564, cfg.VmConsolePort);
            Assert.Equal(5039, cfg.AdbServerPort);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void ProfileProvisioner_GeneratesTabletLandscapeConfigWithoutCamerasOrSensors()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-prof-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);
            File.WriteAllText(Path.Combine(cfg.SystemDir, "build.prop"), "ro.build.version.sdk=37\nro.dalvik.vm.native.bridge=libndk_translation.so\n");
            var adb = new AdbClient(cfg);
            var provisioner = new ProfileProvisioner(cfg, adb);

            provisioner.EnsureProfileFiles();

            var ini = File.ReadAllText(provisioner.IniFilePath);
            var avdCfg = File.ReadAllText(provisioner.ConfigIniPath);

            Assert.Contains("target=android-37", ini);
            Assert.Contains("hw.lcd.width=1920", avdCfg);
            Assert.Contains("hw.lcd.height=1080", avdCfg);
            Assert.Contains("hw.lcd.density=200", avdCfg);
            Assert.Contains("hw.gpu.mode=host", avdCfg);
            Assert.Contains("hw.camera.back=none", avdCfg);
            Assert.Contains("hw.audioInput=no", avdCfg);
            Assert.Contains("showDeviceFrame=no", avdCfg);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void PlayerKeyboardBridge_MapsVideoPlayerKeysAndMenuKeysDifferently()
    {
        var cfg = new RuntimeConfig { DisplayWidth = 1920, DisplayHeight = 1080 };
        var bridge = new PlayerKeyboardBridge(cfg, new AdbClient(cfg));

        // Space in PlayerActivity -> TogglePlayPause; outside PlayerActivity -> not intercepted (pass-through for search typing)
        Assert.True(bridge.TryMapVirtualKey(0x20, isPlayerForeground: true, out var playAction, out var fs1));
        Assert.Equal(PlayerKeyAction.TogglePlayPause, playAction);
        Assert.False(fs1);
        Assert.False(bridge.TryMapVirtualKey(0x20, isPlayerForeground: false, out _, out _));

        // Left / Right in PlayerActivity -> Seek 10s; in menus -> DPAD
        Assert.True(bridge.TryMapVirtualKey(0x25, isPlayerForeground: true, out var rewAction, out _));
        Assert.Equal(PlayerKeyAction.Rewind10s, rewAction);
        Assert.True(bridge.TryMapVirtualKey(0x27, isPlayerForeground: true, out var ffAction, out _));
        Assert.Equal(PlayerKeyAction.FastForward10s, ffAction);

        Assert.True(bridge.TryMapVirtualKey(0x25, isPlayerForeground: false, out var dpadLeft, out _));
        Assert.Equal(PlayerKeyAction.DpadLeft, dpadLeft);

        // F / F11 -> Fullscreen toggle (never Android orientation flip)
        Assert.True(bridge.TryMapVirtualKey(0x46, isPlayerForeground: true, out _, out var fFullscreen));
        Assert.True(fFullscreen);
        Assert.True(bridge.TryMapVirtualKey(0x7A, isPlayerForeground: false, out _, out var f11Fullscreen));
        Assert.True(f11Fullscreen);

        // Verify wake + tap command generated on first control action
        var cmd = bridge.BuildAndroidCommand(PlayerKeyAction.FastForward10s);
        Assert.Contains("input tap 960 540", cmd);
        Assert.Contains("input tap 1063 972", cmd);

        // Immediate second tap should skip redundant center wake tap
        var secondCmd = bridge.BuildAndroidCommand(PlayerKeyAction.FastForward10s);
        Assert.Equal("input tap 1063 972", secondCmd);
    }

    [Fact]
    public void ApkManager_RejectsTamperedOrMissingApk()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-apk-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);
            var mgr = new ApkManager(cfg, new AdbClient(cfg));

            Assert.False(mgr.VerifyApkIntegrity(out _, out var missingErr));
            Assert.Contains("not found", missingErr, StringComparison.OrdinalIgnoreCase);

            File.WriteAllText(cfg.ApkPath, "not-a-valid-apk");
            Assert.False(mgr.VerifyApkIntegrity(out _, out var mismatchErr));
            Assert.Contains("mismatch", mismatchErr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void WhpxDetector_Detects64BitHost()
    {
        var status = WhpxDetector.Inspect();
        Assert.True(status.IsWindows64Bit);
    }

    [Fact]
    public void SystemProvisioner_DetectsNativeBridgeInBuildProp()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-sys-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var propPath = Path.Combine(tempRoot, "build.prop");
            File.WriteAllText(propPath, "ro.product.cpu.abi=x86_64\n");
            Assert.False(SystemProvisioner.HasArmNativeBridge(propPath));

            File.AppendAllText(propPath, "ro.dalvik.vm.native.bridge=libndk_translation.so\n");
            Assert.True(SystemProvisioner.HasArmNativeBridge(propPath));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }
}
