using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public enum PlayerKeyAction
{
    TogglePlayPause,
    Rewind10s,
    FastForward10s,
    VolumeUp,
    VolumeDown,
    ToggleMute,
    ToggleLockControls,
    CycleResizeMode,
    TogglePip,
    OpenTrackSettings,
    Back,
    DpadUp,
    DpadDown,
    DpadLeft,
    DpadRight,
    DpadCenter
}

/// <summary>
/// Maintains a persistent interactive ADB shell pipe to dispatch sub-30ms keyboard actions
/// directly to CricZTV's Media3 PlayerActivity controls and Android navigation.
/// </summary>
public sealed class PlayerKeyboardBridge : IAsyncDisposable
{
    private readonly RuntimeConfig _config;
    private readonly AdbClient _adb;
    private readonly Channel<string> _commandChannel = Channel.CreateBounded<string>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });

    private Process? _shellProcess;
    private StreamWriter? _shellWriter;
    private CancellationTokenSource? _cts;
    private Task? _dispatchTask;
    private Task? _focusPollTask;
    private volatile bool _isPlayerForeground;
    private DateTime _lastControllerWakeUtc = DateTime.MinValue;

    public PlayerKeyboardBridge(RuntimeConfig config, AdbClient adb)
    {
        _config = config;
        _adb = adb;
    }

    public bool IsPlayerForeground => _isPlayerForeground;

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _dispatchTask = Task.Run(() => DispatchLoopAsync(_cts.Token));
        _focusPollTask = Task.Run(() => FocusPollLoopAsync(_cts.Token));
    }

    public bool TryMapVirtualKey(int vkCode, bool isPlayerForeground, out PlayerKeyAction action, out bool toggleHostFullscreen)
    {
        toggleHostFullscreen = false;
        action = default;

        // F11 or F toggles Windows host fullscreen in any screen (and never flips PlayerActivity to portrait)
        if (vkCode == 0x7A /* VK_F11 */ || (isPlayerForeground && vkCode == 0x46 /* F */))
        {
            toggleHostFullscreen = true;
            return true;
        }

        if (vkCode == 0x1B /* VK_ESCAPE */)
        {
            action = PlayerKeyAction.Back;
            return true;
        }

        if (!isPlayerForeground)
        {
            switch (vkCode)
            {
                case 0x26: action = PlayerKeyAction.DpadUp; return true;
                case 0x28: action = PlayerKeyAction.DpadDown; return true;
                case 0x25: action = PlayerKeyAction.DpadLeft; return true;
                case 0x27: action = PlayerKeyAction.DpadRight; return true;
                case 0x0D: action = PlayerKeyAction.DpadCenter; return true;
                default: return false;
            }
        }

        switch (vkCode)
        {
            case 0x20: // Space
            case 0x4B: // K
            case 0xB3: // Media Play/Pause
                action = PlayerKeyAction.TogglePlayPause;
                return true;
            case 0x25: // Left Arrow
            case 0x4A: // J
                action = PlayerKeyAction.Rewind10s;
                return true;
            case 0x27: // Right Arrow
            case 0x4C: // L
                action = PlayerKeyAction.FastForward10s;
                return true;
            case 0x26: // Up Arrow
                action = PlayerKeyAction.VolumeUp;
                return true;
            case 0x28: // Down Arrow
                action = PlayerKeyAction.VolumeDown;
                return true;
            case 0x4D: // M
                action = PlayerKeyAction.ToggleMute;
                return true;
            case 0x58: // X
                action = PlayerKeyAction.ToggleLockControls;
                return true;
            case 0x52: // R
                action = PlayerKeyAction.CycleResizeMode;
                return true;
            case 0x50: // P
                action = PlayerKeyAction.TogglePip;
                return true;
            case 0x53: // S
                action = PlayerKeyAction.OpenTrackSettings;
                return true;
            case 0x08: // Backspace
                action = PlayerKeyAction.Back;
                return true;
            default:
                return false;
        }
    }

    public void SendAction(PlayerKeyAction action)
    {
        var cmd = BuildAndroidCommand(action);
        if (!string.IsNullOrEmpty(cmd))
        {
            _commandChannel.Writer.TryWrite(cmd);
        }
    }

    public string BuildAndroidCommand(PlayerKeyAction action)
    {
        // Scaled against the 1920x1080 @ 200dpi tablet-landscape PlayerActivity layout bounds
        double sx = _config.DisplayWidth / 1920.0;
        double sy = _config.DisplayHeight / 1080.0;
        int Px(int x) => (int)Math.Round(x * sx);
        int Py(int y) => (int)Math.Round(y * sy);

        string TapOverlayButton(int x1920, int y1080)
        {
            var now = DateTime.UtcNow;
            var needWake = (now - _lastControllerWakeUtc).TotalSeconds > 2.4;
            _lastControllerWakeUtc = now;

            var tx = Px(x1920);
            var ty = Py(y1080);
            if (needWake)
            {
                return $"input tap {Px(960)} {Py(540)}; usleep 70000; input tap {tx} {ty}";
            }
            return $"input tap {tx} {ty}";
        }

        return action switch
        {
            PlayerKeyAction.TogglePlayPause => TapOverlayButton(922, 972),
            PlayerKeyAction.Rewind10s => TapOverlayButton(781, 972),
            PlayerKeyAction.FastForward10s => TapOverlayButton(1063, 972),
            PlayerKeyAction.ToggleMute => TapOverlayButton(1726, 52),
            PlayerKeyAction.ToggleLockControls => TapOverlayButton(1849, 52),
            PlayerKeyAction.CycleResizeMode => TapOverlayButton(537, 972),
            PlayerKeyAction.TogglePip => TapOverlayButton(640, 972),
            PlayerKeyAction.OpenTrackSettings => TapOverlayButton(1204, 972),
            PlayerKeyAction.VolumeUp => "input keyevent 24",
            PlayerKeyAction.VolumeDown => "input keyevent 25",
            PlayerKeyAction.Back => "input keyevent 4",
            PlayerKeyAction.DpadUp => "input keyevent 19",
            PlayerKeyAction.DpadDown => "input keyevent 20",
            PlayerKeyAction.DpadLeft => "input keyevent 21",
            PlayerKeyAction.DpadRight => "input keyevent 22",
            PlayerKeyAction.DpadCenter => "input keyevent 23",
            _ => string.Empty
        };
    }

    private async Task FocusPollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var fg = await _adb.GetForegroundActivityAsync(ct);
                _isPlayerForeground = fg.Contains("PlayerActivity", StringComparison.Ordinal);
            }
            catch
            {
                // Keep last state on transient ADB poll failure.
            }

            try
            {
                await Task.Delay(750, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task DispatchLoopAsync(CancellationToken ct)
    {
        await foreach (var cmd in _commandChannel.Reader.ReadAllAsync(ct))
        {
            try
            {
                EnsurePersistentShell();
                if (_shellWriter is not null)
                {
                    await _shellWriter.WriteLineAsync(cmd);
                    await _shellWriter.FlushAsync(ct);
                }
            }
            catch
            {
                ClosePersistentShell();
            }
        }
    }

    private void EnsurePersistentShell()
    {
        if (_shellProcess is { HasExited: false } && _shellWriter is not null)
        {
            return;
        }

        ClosePersistentShell();
        if (!File.Exists(_config.AdbExePath)) return;

        var psi = new ProcessStartInfo(_config.AdbExePath, $"-s {_config.AvdSerial} shell")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };
        psi.Environment["ANDROID_ADB_SERVER_PORT"] = _config.AdbServerPort.ToString();
        psi.Environment["ANDROID_SDK_ROOT"] = _config.EngineDir;
        psi.Environment["ANDROID_USER_HOME"] = _config.ProfileDir;
        psi.Environment["ADB_VENDOR_KEYS"] = Path.Combine(_config.ProfileDir, "adbkey");

        _shellProcess = Process.Start(psi);
        _shellWriter = _shellProcess?.StandardInput;
    }

    private void ClosePersistentShell()
    {
        try { _shellWriter?.Dispose(); } catch { }
        _shellWriter = null;
        if (_shellProcess is not null)
        {
            try { if (!_shellProcess.HasExited) _shellProcess.Kill(true); } catch { }
            _shellProcess.Dispose();
            _shellProcess = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            _commandChannel.Writer.TryComplete();
            try { if (_dispatchTask is not null) await _dispatchTask; } catch { }
            try { if (_focusPollTask is not null) await _focusPollTask; } catch { }
            _cts.Dispose();
            _cts = null;
        }
        ClosePersistentShell();
    }
}
