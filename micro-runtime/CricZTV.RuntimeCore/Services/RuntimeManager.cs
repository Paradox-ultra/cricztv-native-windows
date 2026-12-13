using System.Diagnostics;
using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public sealed record RuntimeMetrics(
    bool IsRunning,
    int? QemuPid,
    double WorkingSetMb,
    TimeSpan CpuTime,
    string StateLabel);

public sealed class RuntimeManager : IAsyncDisposable
{
    private readonly RuntimeConfig _config;
    private readonly AdbClient _adb;
    private readonly ProfileProvisioner _profileProvisioner;
    private readonly ApkManager _apkManager;
    private readonly JobObjectGuard _jobGuard = new();

    private Process? _emulatorProcess;
    private Process? _scrcpyProcess;
    private string _lastLogPath = string.Empty;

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

    public Process? ScrcpyProcess => _scrcpyProcess;
    public bool IsVmRunning => FindRunningQemuProcess() is not null || (_emulatorProcess is { HasExited: false });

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
            File.AppendAllText(_lastLogPath, line + Environment.NewLine);
        }
        catch
        {
            // Ignore logging IO failure.
        }
        StatusChanged?.Invoke(message);
    }

    public async Task StartAndProvisionAsync(CancellationToken ct = default)
    {
        _config.EnsureDirectories();
        _profileProvisioner.EnsureProfileFiles();

        if (!File.Exists(_config.EmulatorExePath))
        {
            throw new FileNotFoundException($"Runtime engine missing: {_config.EmulatorExePath}");
        }

        // Start dedicated isolated ADB server on port 5039
        await _adb.RunAsync("start-server", 10000, ct);

        if (!await _adb.IsDeviceReadyAsync(ct))
        {
            Log("Starting isolated headless CricZTV Android micro-VM...");
            var hasUserdata = File.Exists(Path.Combine(_profileProvisioner.AvdDirectory, "userdata-qemu.img"));
            var bootModeArgs = hasUserdata
                ? "-no-snapshot-load -no-snapshot-save"
                : "-wipe-data -no-snapshot-load -no-snapshot-save";

            var args =
                $"-avd CricZTV " +
                $"-sysdir \"{_config.SystemDir}\" " +
                $"-port {_config.VmConsolePort} " +
                $"-no-window -no-boot-anim -no-audio -no-metrics " +
                $"-gpu {_config.GpuMode} " +
                $"{bootModeArgs}";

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

            _emulatorProcess = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch Android micro-VM.");
            _jobGuard.AssignProcess(_emulatorProcess);

            var outLog = Path.Combine(_config.LogsDir, "vm-stdout.log");
            var errLog = Path.Combine(_config.LogsDir, "vm-stderr.log");
            _ = PumpStreamToFileAsync(_emulatorProcess.StandardOutput, outLog, ct);
            _ = PumpStreamToFileAsync(_emulatorProcess.StandardError, errLog, ct);

            var sw = Stopwatch.StartNew();
            var timeoutSeconds = hasUserdata ? 150 : 240;
            var ready = false;
            for (int i = 0; i < timeoutSeconds; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (_emulatorProcess.HasExited)
                {
                    throw new InvalidOperationException($"Android micro-VM exited unexpectedly (code {_emulatorProcess.ExitCode}). Check Logs/vm-stderr.log.");
                }

                if (await _adb.IsDeviceReadyAsync(ct))
                {
                    ready = true;
                    break;
                }

                if (i % 5 == 0)
                {
                    Log($"Booting Android micro-VM ({i}s)...");
                }
                await Task.Delay(1000, ct);
            }

            if (!ready)
            {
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
        }

        Log("Applying tablet-landscape runtime policy and stripping unused services...");
        await _profileProvisioner.ApplyRuntimeStrippingAndTabletPolicyAsync(ct);

        Log("Verifying and installing original CricZTV APK...");
        await _apkManager.EnsureInstalledAndConfiguredAsync(ct);

        Log("Launching CricZ TV...");
        await _apkManager.LaunchCricZAsync(ct);
    }

    public Process StartEmbeddedDisplayClient(IntPtr? parentWindowHandle = null)
    {
        if (!File.Exists(_config.ScrcpyExePath))
        {
            throw new FileNotFoundException($"scrcpy viewport client missing: {_config.ScrcpyExePath}");
        }

        StopDisplayClient();

        var args =
            $"--serial={_config.AvdSerial} " +
            $"--window-title=\"CricZ TV Viewport\" " +
            $"--window-borderless " +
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

        _ = PumpStreamToFileAsync(_scrcpyProcess.StandardOutput, Path.Combine(_config.LogsDir, "display-stdout.log"), CancellationToken.None);
        _ = PumpStreamToFileAsync(_scrcpyProcess.StandardError, Path.Combine(_config.LogsDir, "display-stderr.log"), CancellationToken.None);

        Log($"Display/audio stream connected (PID {_scrcpyProcess.Id}).");
        return _scrcpyProcess;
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

    public RuntimeMetrics GetMetrics()
    {
        var qemu = FindRunningQemuProcess();
        if (qemu is null)
        {
            return new RuntimeMetrics(false, null, 0, TimeSpan.Zero, "Stopped");
        }
        try
        {
            qemu.Refresh();
            return new RuntimeMetrics(
                true,
                qemu.Id,
                Math.Round(qemu.WorkingSet64 / 1024.0 / 1024.0, 1),
                qemu.TotalProcessorTime,
                "Running (WHPX + gfxstream)");
        }
        catch
        {
            return new RuntimeMetrics(false, null, 0, TimeSpan.Zero, "Stopped");
        }
    }

    public async Task ShutdownRuntimeAsync()
    {
        Log("Shutting down CricZTV MicroRuntime...");
        StopDisplayClient();

        try
        {
            await _adb.RunForDeviceAsync("emu kill", 5000);
        }
        catch { }

        if (_emulatorProcess is not null && !_emulatorProcess.HasExited)
        {
            try
            {
                _emulatorProcess.WaitForExit(4000);
                if (!_emulatorProcess.HasExited)
                {
                    _emulatorProcess.Kill(entireProcessTree: true);
                }
            }
            catch { }
        }

        var qemu = FindRunningQemuProcess();
        if (qemu is not null)
        {
            try { qemu.Kill(entireProcessTree: true); } catch { }
        }

        try
        {
            await _adb.RunAsync("kill-server", 3000);
        }
        catch { }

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
        }
        return null;
    }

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
