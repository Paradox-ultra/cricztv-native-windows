using System.Diagnostics;
using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public enum RuntimeBootStage
{
    Idle = 0,
    CheckingPrerequisites = 1,
    StartingAdb = 2,
    StartingVm = 3,
    ApplyingPolicy = 4,
    VerifyingApk = 5,
    LaunchingApp = 6,
    AttachingDisplay = 7,
    Running = 8,
    Faulted = 9
}

public sealed record RuntimeMetrics(
    bool IsRunning,
    int? QemuPid,
    double HostPrivateMb,
    double HostWorkingSetMb,
    double QemuPrivateMb,
    double HostUiPrivateMb,
    double ScrcpyPrivateMb,
    double AdbPrivateMb,
    double GuestTotalMb,
    double GuestUsedMb,
    double GuestSwapUsedMb,
    TimeSpan CpuTime,
    string StateLabel);

public sealed class RuntimeManager : IAsyncDisposable
{
    private readonly RuntimeConfig _config;
    private readonly AdbClient _adb;
    private readonly ProfileProvisioner _profileProvisioner;
    private readonly ApkManager _apkManager;
    private readonly JobObjectGuard _jobGuard = new();
    private readonly object _logLock = new();

    private Process? _emulatorProcess;
    private Process? _scrcpyProcess;
    private CancellationTokenSource? _streamPumpCts;
    private string _lastLogPath = string.Empty;
    private (double TotalMb, double UsedMb, double SwapUsedMb) _cachedGuestMem;

    public RuntimeManager(
        RuntimeConfig config,
        AdbClient adb,
        ProfileProvisioner profileProvisioner,
        ApkManager apkManager)
    {
        _config = config;
        _adb = adb;
        _profileProvisioner = profileProvisioner;
        _apkManager = apkManager;
    }

    public event Action<string>? StatusChanged;
    public event Action<RuntimeBootStage, string>? StageChanged;

    public Process? ScrcpyProcess => _scrcpyProcess;
    public RuntimeBootStage CurrentStage { get; private set; } = RuntimeBootStage.Idle;
    public bool IsVmRunning => FindRunningQemuProcess() is not null || (_emulatorProcess is { HasExited: false });

    private void SetStage(RuntimeBootStage stage, string message)
    {
        CurrentStage = stage;
        Log(message);
        StageChanged?.Invoke(stage, message);
    }

    public void Log(string message)
    {
        try
        {
            _config.EnsureDirectories();
            if (string.IsNullOrEmpty(_lastLogPath))
            {
                _lastLogPath = Path.Combine(_config.LogsDir, $"runtime-{DateTime.Now:yyyyMMdd}.log");
            }
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
            lock (_logLock)
            {
                File.AppendAllText(_lastLogPath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Ignore logging IO failure.
        }
        StatusChanged?.Invoke(message);
    }

    public bool HasUserdataImage()
    {
        var avdDir = _profileProvisioner.AvdDirectory;
        return File.Exists(Path.Combine(avdDir, "userdata-qemu.img.qcow2"))
            || File.Exists(Path.Combine(avdDir, "userdata-qemu.img"));
    }

    public string BuildEmulatorArgs(bool hasUserdata)
    {
        var bootModeArgs = hasUserdata
            ? (_config.UseFastSnapshot
                ? $"-snapshot {_config.SnapshotName}"
                : "-no-snapshot-load -no-snapshot-save")
            : (_config.UseFastSnapshot
                ? $"-wipe-data -snapshot {_config.SnapshotName}"
                : "-wipe-data -no-snapshot-load -no-snapshot-save");

        return $"-avd CricZTV " +
               $"-sysdir \"{_config.SystemDir}\" " +
               $"-port {_config.VmConsolePort} " +
               $"-memory {_config.RamMb} " +
               $"-cores {_config.CpuCores} " +
               $"-no-window -no-boot-anim -no-audio -no-metrics " +
               $"-gpu {_config.GpuMode} " +
               $"{bootModeArgs} " +
               $"-qemu -m {_config.RamMb}";
    }

    public async Task StartAndProvisionAsync(CancellationToken ct = default)
    {
        _config.EnsureDirectories();
        _profileProvisioner.EnsureProfileFiles();

        SetStage(RuntimeBootStage.CheckingPrerequisites, "Checking isolated runtime engine and system image...");
        if (!File.Exists(_config.EmulatorExePath))
        {
            SetStage(RuntimeBootStage.Faulted, $"Runtime engine missing: {_config.EmulatorExePath}");
            throw new FileNotFoundException($"Runtime engine missing: {_config.EmulatorExePath}");
        }

        SetStage(RuntimeBootStage.StartingAdb, $"Starting isolated ADB daemon on port {_config.AdbServerPort}...");
        await _adb.RunAsync("start-server", 10000, ct);

        if (!await _adb.IsDeviceReadyAsync(ct))
        {
            var hasUserdata = HasUserdataImage();
            var modeText = hasUserdata ? "warm userdata" : "first-boot initialization";
            SetStage(RuntimeBootStage.StartingVm, $"Booting CricZTV Android micro-VM ({_config.RamMb} MB RAM, {_config.CpuCores} cores, {modeText})...");

            var args = BuildEmulatorArgs(hasUserdata);
            var psi = new ProcessStartInfo(_config.EmulatorExePath, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = _config.EngineDir
            };
            psi.Environment["ANDROID_AVD_HOME"] = _config.ProfileDir;
            psi.Environment["ANDROID_EMULATOR_HOME"] = _config.ProfileDir;
            psi.Environment["ANDROID_USER_HOME"] = _config.ProfileDir;
            psi.Environment["ADB_VENDOR_KEYS"] = Path.Combine(_config.ProfileDir, "adbkey");
            psi.Environment["ANDROID_SDK_ROOT"] = _config.EngineDir;
            psi.Environment["ANDROID_HOME"] = _config.EngineDir;
            psi.Environment["ANDROID_ADB_SERVER_PORT"] = _config.AdbServerPort.ToString();

            _streamPumpCts?.Cancel();
            _streamPumpCts?.Dispose();
            _streamPumpCts = new CancellationTokenSource();

            _emulatorProcess = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch Android micro-VM.");
            _jobGuard.AssignProcess(_emulatorProcess);

            var outLog = Path.Combine(_config.LogsDir, "vm-stdout.log");
            var errLog = Path.Combine(_config.LogsDir, "vm-stderr.log");
            _ = PumpStreamToFileAsync(_emulatorProcess.StandardOutput, outLog, _streamPumpCts.Token);
            _ = PumpStreamToFileAsync(_emulatorProcess.StandardError, errLog, _streamPumpCts.Token);

            var sw = Stopwatch.StartNew();
            var timeoutSeconds = hasUserdata ? 140 : 210;
            var ready = false;
            for (int i = 0; i < timeoutSeconds; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (_emulatorProcess.HasExited)
                {
                    var exitCode = _emulatorProcess.ExitCode;
                    SetStage(RuntimeBootStage.Faulted, $"Android micro-VM exited unexpectedly (code {exitCode}).");
                    throw new InvalidOperationException($"Android micro-VM exited unexpectedly (code {exitCode}). Check Logs/vm-stderr.log.");
                }

                if (await _adb.IsDeviceReadyAsync(ct))
                {
                    ready = true;
                    break;
                }

                if (i % 4 == 0 && i > 0)
                {
                    Log($"Booting Android micro-VM ({i}s elapsed)...");
                }
                await Task.Delay(1000, ct);
            }

            if (!ready)
            {
                SetStage(RuntimeBootStage.Faulted, $"Timed out after {timeoutSeconds}s waiting for Android micro-VM boot.");
                throw new TimeoutException($"Timed out after {timeoutSeconds}s waiting for Android micro-VM boot.");
            }
            Log($"Android micro-VM ready in {sw.Elapsed.TotalSeconds:F1}s.");
        }
        else
        {
            Log("Connected to running CricZTV micro-VM.");
        }

        // Attach JobObject to child QEMU process if spawned by emulator.exe
        var qemu = FindRunningQemuProcess();
        if (qemu is not null)
        {
            _jobGuard.AssignProcess(qemu);
            qemu.Dispose();
        }

        SetStage(RuntimeBootStage.ApplyingPolicy, "Applying tablet-landscape display policy and suppressing Bluetooth services...");
        await _profileProvisioner.ApplyRuntimeStrippingAndTabletPolicyAsync(ct);

        SetStage(RuntimeBootStage.VerifyingApk, "Verifying and checking CricZTV APK integrity...");
        await _apkManager.EnsureInstalledAndConfiguredAsync(ct);

        SetStage(RuntimeBootStage.LaunchingApp, "Launching CricZ TV inside isolated Android surface...");
        await _apkManager.LaunchCricZAsync(forceRestart: false, ct);
    }

    public Process StartEmbeddedDisplayClient(int? x = null, int? y = null, int? width = null, int? height = null)
    {
        if (!File.Exists(_config.ScrcpyExePath))
        {
            throw new FileNotFoundException($"scrcpy viewport client missing: {_config.ScrcpyExePath}");
        }

        StopDisplayClient();
        SetStage(RuntimeBootStage.AttachingDisplay, "Connecting borderless 60fps tablet video/audio stream...");

        var windowGeom = (width is > 0 && height is > 0 && x is not null && y is not null)
            ? $"--window-x={x.Value} --window-y={y.Value} --window-width={width.Value} --window-height={height.Value} "
            : string.Empty;

        var args =
            $"--serial={_config.AvdSerial} " +
            $"--window-title=\"CricZ TV Viewport\" " +
            $"--window-borderless " +
            windowGeom +
            $"--stay-awake " +
            $"--audio-source=output " +
            $"--audio-bit-rate={_config.AudioBitrate} " +
            $"--max-fps={_config.VideoMaxFps} " +
            $"--video-bit-rate={_config.VideoBitrateMbps}M " +
            $"--shortcut-mod=lctrl,rctrl";

        var psi = new ProcessStartInfo(_config.ScrcpyExePath, args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_config.ScrcpyExePath)!
        };
        psi.Environment["ANDROID_ADB_SERVER_PORT"] = _config.AdbServerPort.ToString();
        psi.Environment["ANDROID_USER_HOME"] = _config.ProfileDir;
        psi.Environment["ADB_VENDOR_KEYS"] = Path.Combine(_config.ProfileDir, "adbkey");
        psi.Environment["ADB"] = _config.AdbExePath;

        _scrcpyProcess = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch display/audio bridge.");
        _jobGuard.AssignProcess(_scrcpyProcess);

        var pumpToken = _streamPumpCts?.Token ?? CancellationToken.None;
        _ = PumpStreamToFileAsync(_scrcpyProcess.StandardOutput, Path.Combine(_config.LogsDir, "display-stdout.log"), pumpToken);
        _ = PumpStreamToFileAsync(_scrcpyProcess.StandardError, Path.Combine(_config.LogsDir, "display-stderr.log"), pumpToken);

        Log($"Display/audio stream connected (PID {_scrcpyProcess.Id}).");
        CurrentStage = RuntimeBootStage.Running;
        return _scrcpyProcess;
    }

    public async Task SetDisplayTierAsync(TabletDisplayTier tier, CancellationToken ct = default)
    {
        TabletDisplayManager.ApplyTierToConfig(_config, tier);
        _config.Save();

        if (!IsVmRunning)
        {
            return;
        }

        var wmCmds = TabletDisplayManager.BuildWmCommands(tier.WidthPx, tier.HeightPx, tier.DensityDpi);
        await _adb.ShellAsync(wmCmds, 5000, ct);
        Log($"Updated tablet display tier to {tier.Id} (sw={tier.SmallestWidthDp:F0}dp).");
    }

    public void StopDisplayClient()
    {
        if (_scrcpyProcess is not null)
        {
            try
            {
                if (!_scrcpyProcess.HasExited)
                {
                    _scrcpyProcess.Kill(entireProcessTree: true);
                    _scrcpyProcess.WaitForExit(3000);
                }
            }
            catch { }
            _scrcpyProcess.Dispose();
            _scrcpyProcess = null;
        }
    }

    public async Task RefreshGuestTelemetryAsync(CancellationToken ct = default)
    {
        if (!IsVmRunning)
        {
            _cachedGuestMem = (0, 0, 0);
            return;
        }

        try
        {
            _cachedGuestMem = await _adb.GetGuestMemoryMbAsync(ct);
        }
        catch
        {
            // Keep cached guest metrics on transient ADB stall.
        }
    }

    public RuntimeMetrics GetMetrics()
    {
        var seenPids = new HashSet<int>();
        var qemu = FindRunningQemuProcess();

        double hostUiPriv = 0, hostUiWs = 0;
        try
        {
            using var current = Process.GetCurrentProcess();
            if (seenPids.Add(current.Id))
            {
                hostUiPriv = ToMb(current.PrivateMemorySize64);
                hostUiWs = ToMb(current.WorkingSet64);
            }
        }
        catch { }

        double scrcpyPriv = 0, scrcpyWs = 0;
        try
        {
            if (_scrcpyProcess is { HasExited: false })
            {
                _scrcpyProcess.Refresh();
                if (seenPids.Add(_scrcpyProcess.Id))
                {
                    scrcpyPriv = ToMb(_scrcpyProcess.PrivateMemorySize64);
                    scrcpyWs = ToMb(_scrcpyProcess.WorkingSet64);
                }
            }
        }
        catch { }

        double adbPriv = 0, adbWs = 0;
        var expectedAdbPath = Path.GetFullPath(_config.AdbExePath);
        foreach (var proc in Process.GetProcessesByName("adb"))
        {
            try
            {
                var modulePath = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(modulePath) &&
                    string.Equals(Path.GetFullPath(modulePath), expectedAdbPath, StringComparison.OrdinalIgnoreCase) &&
                    seenPids.Add(proc.Id))
                {
                    adbPriv += ToMb(proc.PrivateMemorySize64);
                    adbWs += ToMb(proc.WorkingSet64);
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }

        if (qemu is null)
        {
            var totalPrivIdle = Math.Round(hostUiPriv + scrcpyPriv + adbPriv, 1);
            var totalWsIdle = Math.Round(hostUiWs + scrcpyWs + adbWs, 1);
            return new RuntimeMetrics(
                false,
                null,
                totalPrivIdle,
                totalWsIdle,
                0,
                hostUiPriv,
                scrcpyPriv,
                Math.Round(adbPriv, 1),
                0,
                0,
                0,
                TimeSpan.Zero,
                CurrentStage == RuntimeBootStage.Faulted ? "Faulted" : "Stopped");
        }

        using (qemu)
        {
            try
            {
                qemu.Refresh();
                double qemuPriv = seenPids.Add(qemu.Id) ? ToMb(qemu.PrivateMemorySize64) : 0;
                double qemuWs = qemu.WorkingSet64 / 1024.0 / 1024.0;
                var totalPriv = Math.Round(hostUiPriv + qemuPriv + scrcpyPriv + adbPriv, 1);
                var totalWs = Math.Round(hostUiWs + qemuWs + scrcpyWs + adbWs, 1);

                return new RuntimeMetrics(
                    true,
                    qemu.Id,
                    totalPriv,
                    totalWs,
                    qemuPriv,
                    hostUiPriv,
                    scrcpyPriv,
                    Math.Round(adbPriv, 1),
                    _cachedGuestMem.TotalMb,
                    _cachedGuestMem.UsedMb,
                    _cachedGuestMem.SwapUsedMb,
                    qemu.TotalProcessorTime,
                    $"Running (WHPX + gfxstream, {_config.DisplayWidth}x{_config.DisplayHeight})");
            }
            catch
            {
                return new RuntimeMetrics(false, null, hostUiPriv, hostUiWs, 0, hostUiPriv, 0, 0, 0, 0, 0, TimeSpan.Zero, "Stopped");
            }
        }
    }

    public async Task ShutdownRuntimeAsync()
    {
        Log("Shutting down CricZTV MicroRuntime...");
        CurrentStage = RuntimeBootStage.Idle;
        StopDisplayClient();

        try
        {
            await _adb.RunForDeviceAsync("emu kill", 5000);
        }
        catch { }

        if (_emulatorProcess is not null)
        {
            try
            {
                if (!_emulatorProcess.HasExited)
                {
                    _emulatorProcess.WaitForExit(4000);
                    if (!_emulatorProcess.HasExited)
                    {
                        _emulatorProcess.Kill(entireProcessTree: true);
                    }
                }
            }
            catch { }
            _emulatorProcess.Dispose();
            _emulatorProcess = null;
        }

        var qemu = FindRunningQemuProcess();
        if (qemu is not null)
        {
            using (qemu)
            {
                try { qemu.Kill(entireProcessTree: true); } catch { }
            }
        }

        await _adb.KillIsolatedServerAsync();

        _streamPumpCts?.Cancel();
        _streamPumpCts?.Dispose();
        _streamPumpCts = null;

        Log("Runtime stopped cleanly.");
    }

    private Process? FindRunningQemuProcess()
    {
        var engineNorm = Path.GetFullPath(_config.EngineDir);
        foreach (var proc in Process.GetProcessesByName("qemu-system-x86_64-headless"))
        {
            try
            {
                var path = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(path) && path.StartsWith(engineNorm, StringComparison.OrdinalIgnoreCase))
                {
                    return proc;
                }
            }
            catch { }
            proc.Dispose();
        }
        return null;
    }

    private static double ToMb(long bytes) => Math.Round(bytes / 1024.0 / 1024.0, 1);

    private static async Task PumpStreamToFileAsync(StreamReader reader, string path, CancellationToken ct)
    {
        try
        {
            await using var writer = new StreamWriter(path, append: false);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                await writer.WriteLineAsync(line);
                await writer.FlushAsync(ct);
            }
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownRuntimeAsync();
        _jobGuard.Dispose();
    }
}
