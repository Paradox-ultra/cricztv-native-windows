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
        var res = await ShellAsync("dumpsys activity activities | grep -E 'topResumedActivity|mResumedActivity'", 2500, ct);
        return res.ExitCode == 0 ? res.StdOut : string.Empty;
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
}
