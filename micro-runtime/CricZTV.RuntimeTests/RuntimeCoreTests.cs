using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CricZTV.RuntimeCore.Models;
using CricZTV.RuntimeCore.Services;
using Xunit;

namespace CricZTV.RuntimeTests;

public class RuntimeCoreTests
{
    [Fact]
    public void RuntimeConfig_CreatesIsolatedDirectoryLayout_WithV2Schema()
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
            Assert.Equal(RuntimeConfig.CurrentSchemaVersion, cfg.SchemaVersion);
            Assert.True(TabletDisplayManager.MeetsTabletSmallestWidth(cfg.DisplayWidth, cfg.DisplayHeight, cfg.DisplayDpi));
            Assert.InRange(cfg.RamMb, 1024, 4096);
            Assert.Equal(5564, cfg.VmConsolePort);
            Assert.Equal(5039, cfg.AdbServerPort);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void RuntimeConfig_MigratesV8ToV81_WithoutLosingProvisioningMetadata()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-mig-{Guid.NewGuid():N}");
        try
        {
            var cfgDir = Path.Combine(tempRoot, "Config");
            Directory.CreateDirectory(cfgDir);

            // Legacy v8.0 runtime.json (no SchemaVersion field, 3072 MB RAM, RuntimeStripped = true)
            File.WriteAllText(Path.Combine(cfgDir, "runtime.json"), """
            {
              "InstallRoot": "C:\\Temp\\Old",
              "RamMb": 3072,
              "CpuCores": 4,
              "DisplayWidth": 1920,
              "DisplayHeight": 1080,
              "DisplayDpi": 200,
              "SdkLicenseAccepted": true,
              "ProvisionedSystemSource": "https://dl.google.com/android/repository/sys-img/test.zip",
              "ProvisionedApkSha256": "c758e76ad24c8ffd0e324457cc64a449340d7864ebfcc080a957c531928acd4b",
              "RuntimeStripped": true
            }
            """);

            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);

            Assert.Equal(RuntimeConfig.CurrentSchemaVersion, cfg.SchemaVersion);
            Assert.True(cfg.SdkLicenseAccepted);
            Assert.Equal("c758e76ad24c8ffd0e324457cc64a449340d7864ebfcc080a957c531928acd4b", cfg.ProvisionedApkSha256);
            // Force v8.1 Bluetooth/policy re-strip on migrated v8.0 profile
            Assert.Equal(0, cfg.ProfileProvisionVersion);
            Assert.False(cfg.RuntimeStripped);
            Assert.True(cfg.RamMb <= 2048);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void HostHardwareDetector_RecommendsExpectedPresets()
    {
        Assert.Equal(ResourcePreset.Low, HostHardwareDetector.RecommendPreset(8192, 4));
        Assert.Equal(ResourcePreset.Balanced, HostHardwareDetector.RecommendPreset(16384, 8));
        Assert.Equal(ResourcePreset.Performance, HostHardwareDetector.RecommendPreset(32768, 12));

        var low = HostHardwareDetector.ResolvePresetProfile(ResourcePreset.Low);
        var bal = HostHardwareDetector.ResolvePresetProfile(ResourcePreset.Balanced);
        var perf = HostHardwareDetector.ResolvePresetProfile(ResourcePreset.Performance);

        Assert.Equal(1280, low.RamMb);
        Assert.Equal(1536, bal.RamMb);
        Assert.Equal(2048, perf.RamMb);
    }

    [Fact]
    public void ProfileProvisioner_GeneratesTabletLandscapeConfig_WithoutBluetoothSensorsOrSnapshots()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-prof-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);
            TabletDisplayManager.ApplyTierToConfig(cfg, TabletDisplayManager.ResolveTier("1600x900@180"));
            cfg.RamMb = 1536;
            cfg.CpuCores = 3;
            cfg.VmHeapMb = 256;
            cfg.UseFastSnapshot = false;

            File.WriteAllText(Path.Combine(cfg.SystemDir, "build.prop"), "ro.build.version.sdk=34\nro.dalvik.vm.native.bridge=libndk_translation.so\n");
            var adb = new AdbClient(cfg);
            var provisioner = new ProfileProvisioner(cfg, adb);

            // Seed stale snapshot artifacts that must be purged when UseFastSnapshot == false
            Directory.CreateDirectory(provisioner.AvdDirectory);
            var staleRamImg = Path.Combine(provisioner.AvdDirectory, "ram.img");
            File.WriteAllText(staleRamImg, "stale");

            provisioner.EnsureProfileFiles();

            var ini = File.ReadAllText(provisioner.IniFilePath);
            var avdCfg = File.ReadAllText(provisioner.ConfigIniPath);

            Assert.False(File.Exists(staleRamImg));
            Assert.Contains("target=android-34", ini);
            Assert.Contains("hw.ramSize=1536", avdCfg);
            Assert.Contains("vm.heapSize=256", avdCfg);
            Assert.Contains("hw.cpu.ncore=3", avdCfg);
            Assert.Contains("hw.lcd.width=1600", avdCfg);
            Assert.Contains("hw.lcd.height=900", avdCfg);
            Assert.Contains("hw.lcd.density=180", avdCfg);
            Assert.Contains("hw.camera.back=none", avdCfg);
            Assert.Contains("hw.audioInput=no", avdCfg);
            Assert.Contains("fastboot.forceColdBoot=yes", avdCfg);
            Assert.Contains("showDeviceFrame=no", avdCfg);

            Assert.Contains("com.android.bluetooth", ProfileProvisioner.BluetoothPackages);
            Assert.Contains("com.google.android.bluetooth", ProfileProvisioner.BluetoothPackages);
            Assert.Contains("com.android.bluetoothmidiservice", ProfileProvisioner.BluetoothPackages);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void TabletDisplayManager_SelectsResponsiveLandscapeTiers_KeepingSmallestWidthAtLeast600dp()
    {
        foreach (var tier in TabletDisplayManager.SupportedTiers)
        {
            Assert.True(tier.SmallestWidthDp >= 600.0, $"{tier.Id} had sw={tier.SmallestWidthDp}");
            Assert.True(tier.WidthPx > tier.HeightPx);
        }

        var compact = TabletDisplayManager.SelectTierForHostViewport(1200, 720, 1.0);
        Assert.Equal("1280x800@160", compact.Id);

        var balanced = TabletDisplayManager.SelectTierForHostViewport(1520, 860, 1.0);
        Assert.Equal("1600x900@180", balanced.Id);

        var fullHd = TabletDisplayManager.SelectTierForHostViewport(1920, 1080, 1.0);
        Assert.Equal("1920x1080@200", fullHd.Id);

        var wmCmds = TabletDisplayManager.BuildWmCommands(1600, 900, 180);
        Assert.Equal("wm size 1600x900; wm density 180", wmCmds);
    }

    [Fact]
    public void RuntimeManager_DetectsQcow2Userdata_AndBuildsExplicitResourceArgs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-rm-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);
            cfg.RamMb = 1536;
            cfg.CpuCores = 3;
            cfg.UseFastSnapshot = false;

            var adb = new AdbClient(cfg);
            var provisioner = new ProfileProvisioner(cfg, adb);
            var apkMgr = new ApkManager(cfg, adb);
            var rm = new RuntimeManager(cfg, adb, provisioner, apkMgr);

            Assert.False(rm.HasUserdataImage());
            var coldArgs = rm.BuildEmulatorArgs(hasUserdata: false);
            Assert.Contains("-wipe-data", coldArgs);
            Assert.Contains("-no-snapshot-load -no-snapshot-save", coldArgs);
            Assert.Contains("-memory 1536", coldArgs);
            Assert.Contains("-qemu -m 1536", coldArgs);
            Assert.Contains("-cores 3", coldArgs);

            Directory.CreateDirectory(provisioner.AvdDirectory);
            File.WriteAllText(Path.Combine(provisioner.AvdDirectory, "userdata-qemu.img.qcow2"), "qcow2");

            Assert.True(rm.HasUserdataImage());
            var warmArgs = rm.BuildEmulatorArgs(hasUserdata: true);
            Assert.DoesNotContain("-wipe-data", warmArgs);
            Assert.Contains("-no-snapshot-load -no-snapshot-save", warmArgs);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void RuntimeManager_MetricsReportHostUiWithoutDoubleCounting()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-met-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);
            var adb = new AdbClient(cfg);
            var rm = new RuntimeManager(cfg, adb, new ProfileProvisioner(cfg, adb), new ApkManager(cfg, adb));

            var metrics = rm.GetMetrics();
            Assert.False(metrics.IsRunning);
            Assert.True(metrics.HostUiPrivateMb > 0);
            Assert.Equal(metrics.HostUiPrivateMb + metrics.ScrcpyPrivateMb + metrics.AdbPrivateMb, metrics.HostPrivateMb, precision: 1);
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

    [Fact]
    public async Task SystemProvisioner_ResumesPartialZipDownload_AndVerifiesSha1()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-res-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);

            // Create a minimal valid synthetic Android x86_64 zip archive in memory
            byte[] zipBytes;
            var stageDir = Path.Combine(tempRoot, "synth-zip-src", "x86_64");
            Directory.CreateDirectory(stageDir);
            File.WriteAllText(Path.Combine(stageDir, "system.img"), "sys");
            File.WriteAllText(Path.Combine(stageDir, "vendor.img"), "ven");
            File.WriteAllText(Path.Combine(stageDir, "kernel-ranchu"), "krn");
            File.WriteAllText(Path.Combine(stageDir, "ramdisk.img"), "ram");
            File.WriteAllText(Path.Combine(stageDir, "encryptionkey.img"), "enc");
            File.WriteAllText(Path.Combine(stageDir, "source.properties"), "Pkg.Revision=1\n");
            File.WriteAllText(Path.Combine(stageDir, "build.prop"), "ro.build.version.sdk=34\nro.dalvik.vm.native.bridge=libndk_translation.so\n");

            var memZipPath = Path.Combine(tempRoot, "synth.zip");
            ZipFile.CreateFromDirectory(Path.Combine(tempRoot, "synth-zip-src"), memZipPath);
            zipBytes = await File.ReadAllBytesAsync(memZipPath);
            var expectedSha1 = Convert.ToHexString(SHA1.HashData(zipBytes)).ToLowerInvariant();

            // Pre-seed first 40% of zip into .part file to test HTTP Range resume!
            int splitOffset = zipBytes.Length / 2;
            var shaKey = expectedSha1[..12];
            var partPath = Path.Combine(cfg.SharedSystemCacheDir, $"official-{shaKey}.zip.part");
            await File.WriteAllBytesAsync(partPath, zipBytes[..splitOffset]);

            var stubHandler = new RangeStubHandler(zipBytes);
            var provisioner = new SystemProvisioner(cfg, stubHandler);
            var pkg = new OfficialSystemPackage(
                "system-images;android-34;google_apis_playstore;x86_64",
                "Android 14 Test",
                "https://example.invalid/sys.zip",
                zipBytes.Length,
                expectedSha1,
                "Test License");

            await provisioner.DownloadAndExtractOfficialPackageAsync(pkg);

            Assert.True(stubHandler.SawRangeHeader);
            Assert.Equal(splitOffset, stubHandler.RequestedRangeStart);
            Assert.True(provisioner.IsSystemProvisioned());
            Assert.NotNull(provisioner.LastTransferReport);
            Assert.Equal("ResumableDownload", provisioner.LastTransferReport!.SourceKind);
            Assert.Equal(splitOffset, provisioner.LastTransferReport.ResumedFromBytes);
            Assert.Equal(zipBytes.Length - splitOffset, provisioner.LastTransferReport.BytesDownloadedThisRun);
            Assert.True(provisioner.LastTransferReport.Sha1Verified);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task SystemProvisioner_RejectsCorruptSha1Archive()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cricztv-badsha-{Guid.NewGuid():N}");
        try
        {
            var cfg = RuntimeConfig.LoadOrCreate(tempRoot);
            var payload = Encoding.UTF8.GetBytes("corrupt-archive-bytes");
            var stubHandler = new RangeStubHandler(payload);
            var provisioner = new SystemProvisioner(cfg, stubHandler);
            var pkg = new OfficialSystemPackage(
                "system-images;android-34;google_apis_playstore;x86_64",
                "Bad Checksum",
                "https://example.invalid/bad.zip",
                payload.Length,
                "0000000000000000000000000000000000000000",
                "License");

            await Assert.ThrowsAsync<InvalidDataException>(() => provisioner.DownloadAndExtractOfficialPackageAsync(pkg));
            Assert.False(provisioner.IsSystemProvisioned());
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    private sealed class RangeStubHandler(byte[] fullPayload) : HttpMessageHandler
    {
        public bool SawRangeHeader { get; private set; }
        public long RequestedRangeStart { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Range is { Ranges.Count: > 0 })
            {
                var r = request.Headers.Range.Ranges.First();
                if (r.From is long start && start >= 0 && start < fullPayload.Length)
                {
                    SawRangeHeader = true;
                    RequestedRangeStart = start;
                    var slice = fullPayload[(int)start..];
                    var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new ByteArrayContent(slice)
                    };
                    resp.Content.Headers.ContentLength = slice.Length;
                    resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, fullPayload.Length - 1, fullPayload.Length);
                    return Task.FromResult(resp);
                }
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fullPayload)
            };
            ok.Content.Headers.ContentLength = fullPayload.Length;
            return Task.FromResult(ok);
        }
    }
}
