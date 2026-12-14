using System.Diagnostics;
using System.Text;
using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public sealed class AdbClient
{
    private readonly RuntimeConfig _config;

    public AdbClient(RuntimeConfig config)
    {
        _config = config;
    }

    public async Task<ProcessResult> RunAsync(string arguments, int timeoutMs = 15000, CancellationToken ct = default)
    {
        return await ExecuteRawAsync(arguments, includeSerial: false, timeoutMs, ct);
    }

    public async Task<ProcessResult> RunForDeviceAsync(string arguments, int timeoutMs = 15000, CancellationToken ct = default)
    {
        return await ExecuteRawAsync(arguments, includeSerial: true, timeoutMs, ct);
    }

    public Task<ProcessResult> ShellAsync(string shellCommand, int timeoutMs = 15000, CancellationToken ct = default)
    {
        var escaped = shellCommand.Replace("\"", "\\\"");
        return RunForDeviceAsync($"shell \"{escaped}\"", timeoutMs, ct);
    }

    public async Task<bool> IsDeviceReadyAsync(CancellationToken ct = default)
    {
        var state = await RunForDeviceAsync("get-state", 3000, ct);
        if (state.ExitCode != 0 || !state.StdOut.Trim().Equals("device", StringComparison.Ordinal))
        {
            return false;
        }
        var boot = await ShellAsync("getprop sys.boot_completed", 3000, ct);
        return boot.ExitCode == 0 && boot.StdOut.Trim() == "1";
    }

    public async Task<string> GetForegroundActivityAsync(CancellationToken ct = default)
    {
        // Never use shell pipe `| grep` on Android 14 sh (can segfault intermittently); filter in managed code.
        var res = await ShellAsync("dumpsys activity activities", 3000, ct);
        if (res.ExitCode != 0 || string.IsNullOrEmpty(res.StdOut))
        {
            return string.Empty;
        }

        foreach (var line in res.StdOut.Split('\n'))
        {
            if (line.Contains("topResumedActivity", StringComparison.Ordinal) ||
                line.Contains("mResumedActivity", StringComparison.Ordinal))
            {
                return line.Trim();
            }
        }
        return string.Empty;
    }

    public async Task<(double TotalMb, double UsedMb, double SwapUsedMb)> GetGuestMemoryMbAsync(CancellationToken ct = default)
    {
        var res = await ShellAsync("cat /proc/meminfo", 3000, ct);
        if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
        {
            return (0, 0, 0);
        }

        long memTotalKb = 0, memAvailableKb = 0, swapTotalKb = 0, swapFreeKb = 0;
        foreach (var rawLine in res.StdOut.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) memTotalKb = ParseKb(line);
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) memAvailableKb = ParseKb(line);
            else if (line.StartsWith("SwapTotal:", StringComparison.Ordinal)) swapTotalKb = ParseKb(line);
            else if (line.StartsWith("SwapFree:", StringComparison.Ordinal)) swapFreeKb = ParseKb(line);
        }

        if (memTotalKb <= 0)
        {
            return (0, 0, 0);
        }

        double totalMb = Math.Round(memTotalKb / 1024.0, 1);
        double usedMb = Math.Round(Math.Max(0, memTotalKb - memAvailableKb) / 1024.0, 1);
        double swapUsedMb = Math.Round(Math.Max(0, swapTotalKb - swapFreeKb) / 1024.0, 1);
        return (totalMb, usedMb, swapUsedMb);

        static long ParseKb(string line)
        {
            var colonIdx = line.IndexOf(':');
            if (colonIdx < 0) return 0;
            var rest = line[(colonIdx + 1)..].Trim();
            var spaceIdx = rest.IndexOf(' ');
            var numStr = spaceIdx > 0 ? rest[..spaceIdx] : rest;
            return long.TryParse(numStr, out var kb) ? kb : 0;
        }
    }

    private async Task<ProcessResult> ExecuteRawAsync(string arguments, bool includeSerial, int timeoutMs, CancellationToken ct)
    {
        if (!File.Exists(_config.AdbExePath))
        {
            return new ProcessResult(-1, string.Empty, $"ADB not found at {_config.AdbExePath}");
        }

        var fullArgs = includeSerial ? $"-s {_config.AvdSerial} {arguments}" : arguments;
        var psi = new ProcessStartInfo(_config.AdbExePath, fullArgs)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["ANDROID_ADB_SERVER_PORT"] = _config.AdbServerPort.ToString();
        psi.Environment["ANDROID_SDK_ROOT"] = _config.EngineDir;
        psi.Environment["ANDROID_USER_HOME"] = _config.ProfileDir;
        psi.Environment["ADB_VENDOR_KEYS"] = Path.Combine(_config.ProfileDir, "adbkey");

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return new ProcessResult(-1, string.Empty, "Failed to start adb.exe");
        }

        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return new ProcessResult(-2, string.Empty, $"ADB command timed out: {fullArgs}");
        }

        var stdout = await outTask;
        var stderr = await errTask;
        return new ProcessResult(proc.ExitCode, stdout, stderr);
    }

    public async Task KillIsolatedServerAsync()
    {
        try
        {
            await RunAsync("kill-server", 3000);
        }
        catch { }

        // Only terminate adb.exe if its binary resides strictly inside our isolated EngineDir
        try
        {
            var expectedAdbPath = Path.GetFullPath(_config.AdbExePath);
            foreach (var proc in Process.GetProcessesByName("adb"))
            {
                try
                {
                    var modulePath = proc.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(modulePath) &&
                        string.Equals(Path.GetFullPath(modulePath), expectedAdbPath, StringComparison.OrdinalIgnoreCase))
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch { }
    }
}
