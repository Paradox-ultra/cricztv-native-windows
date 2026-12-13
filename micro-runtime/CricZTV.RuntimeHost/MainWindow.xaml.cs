using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CricZTV.RuntimeCore.Models;
using CricZTV.RuntimeCore.Services;
using CricZTV.RuntimeHost.Services;

namespace CricZTV.RuntimeHost;

public partial class MainWindow : Window
{
    private readonly RuntimeConfig _config;
    private readonly AdbClient _adb;
    private readonly SystemProvisioner _systemProvisioner;
    private readonly ProfileProvisioner _profileProvisioner;
    private readonly ApkManager _apkManager;
    private readonly RuntimeManager _runtimeManager;
    private readonly PlayerKeyboardBridge _keyboardBridge;
    private readonly DispatcherTimer _telemetryTimer;

    private Win32WindowHost? _viewportHost;
    private ForegroundKeyboardHook? _keyboardHook;
    private CancellationTokenSource? _bootCts;
    private OfficialSystemPackage? _pendingOfficialPackage;
    private string? _detectedLocalSdkDir;
    private bool _isFullscreen;
    private WindowState _savedWindowState;
    private WindowStyle _savedWindowStyle;
    private Rect _savedBounds;
    private bool _isShuttingDown;
    private int _crashRestartCount;

    public MainWindow()
    {
        InitializeComponent();

        _config = RuntimeConfig.LoadOrCreate();
        _adb = new AdbClient(_config);
        _systemProvisioner = new SystemProvisioner(_config);
        _profileProvisioner = new ProfileProvisioner(_config, _adb);
        _apkManager = new ApkManager(_config, _adb);
        _runtimeManager = new RuntimeManager(_config, _adb, _profileProvisioner, _apkManager);
        _keyboardBridge = new PlayerKeyboardBridge(_config, _adb);

        _runtimeManager.StatusChanged += OnRuntimeStatusChanged;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _telemetryTimer.Tick += TelemetryTimer_Tick;

        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        App.WriteHostLog("MainWindow_Loaded start");
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32WindowHost.EnableDarkTitleBar(hwnd);

        _keyboardHook = new ForegroundKeyboardHook(hwnd, HandleHostKeyDown);
        _telemetryTimer.Start();

        await InitializeAndLaunchAsync();
    }

    private async Task InitializeAndLaunchAsync()
    {
        _bootCts?.Cancel();
        _bootCts = new CancellationTokenSource();
        var ct = _bootCts.Token;

        ShowBootOverlay("Checking Windows Hypervisor Platform (WHPX)...", indeterminate: true);
        ErrorOverlay.Visibility = Visibility.Collapsed;
        ProvisionOverlay.Visibility = Visibility.Collapsed;

        // 1. Verify WHPX readiness
        var emuCheck = Path.Combine(_config.EngineDir, "emulator-check.exe");
        App.WriteHostLog($"Inspecting WHPX ({emuCheck})...");
        var whpx = await Task.Run(() => WhpxDetector.Inspect(emuCheck), ct);
        App.WriteHostLog($"WHPX: 64bit={whpx.IsWindows64Bit}, hv={whpx.HypervisorPresent}, dll={whpx.WhpxDllPresent}, emuCheck={whpx.EmulatorCheckOk}");
        if (!whpx.IsWindows64Bit || (!whpx.WhpxDllPresent && !whpx.EmulatorCheckOk))
        {
            App.WriteHostLog($"WHPX blocked: {whpx.Summary}");
            ShowError("Windows Hypervisor Platform Required", $"{whpx.Summary}\n\n{whpx.Guidance}");
            return;
        }

        // 2. Verify APK integrity before booting
        if (!_apkManager.VerifyApkIntegrity(out _, out var apkErr))
        {
            App.WriteHostLog($"APK check failed: {apkErr}");
            ShowError("Original CricZ TV APK Missing or Modified", apkErr);
            return;
        }

        // 3. Verify System Runtime provisioning (official repo or local SDK import)
        var sysReady = _systemProvisioner.IsSystemProvisioned();
        App.WriteHostLog($"SystemProvisioned={sysReady} ({_config.SystemDir})");
        if (!sysReady)
        {
            await ShowProvisioningPromptAsync(ct);
            return;
        }

        // 4. Boot VM, strip unnecessary packages, launch APK, embed viewport
        await StartRuntimeAndAttachViewportAsync(ct);
    }

    private async Task ShowProvisioningPromptAsync(CancellationToken ct)
    {
        BootOverlay.Visibility = Visibility.Collapsed;
        ProvisionOverlay.Visibility = Visibility.Visible;
        LicenseTextBox.Text = "Loading official Google Android SDK License Agreement...";

        _detectedLocalSdkDir = await Task.Run(() => _systemProvisioner.FindLocalSdkSystemImage(), ct);
        if (!string.IsNullOrEmpty(_detectedLocalSdkDir))
        {
            ImportLocalSdkButton.Visibility = Visibility.Visible;
            ProvisionDescriptionText.Text =
                $"Detected an existing official x86_64 Android system image with ARM64 NativeBridge at:\n{_detectedLocalSdkDir}\n\n" +
                "You can import only the required runtime image components locally (instant), or accept Google's Android SDK License below to download a fresh official runtime image.";
        }

        try
        {
            _pendingOfficialPackage = await _systemProvisioner.FetchLatestOfficialPackageAsync(ct);
            LicenseTextBox.Text = _pendingOfficialPackage.LicenseText;
        }
        catch (Exception ex)
        {
            LicenseTextBox.Text =
                $"Could not fetch repository metadata ({ex.Message}).\n" +
                (!string.IsNullOrEmpty(_detectedLocalSdkDir)
                    ? "You can click 'Import Existing Local SDK Image' to provision offline."
                    : "Please check your internet connection and click Retry.");
            AcceptProvisionButton.IsEnabled = false;
        }
    }

    private async void ImportLocalSdkButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_detectedLocalSdkDir)) return;

        ProvisionOverlay.Visibility = Visibility.Collapsed;
        ShowBootOverlay("Importing Android x86_64 system runtime...", indeterminate: false, progress: 0);

        var progress = new Progress<(string Message, double Percent)>(p =>
        {
            BootStatusText.Text = p.Message;
            BootProgressBar.Value = p.Percent;
        });

        try
        {
            await _systemProvisioner.ImportFromLocalDirectoryAsync(_detectedLocalSdkDir, progress, _bootCts?.Token ?? CancellationToken.None);
            _config.SdkLicenseAccepted = true;
            _config.Save();
            await StartRuntimeAndAttachViewportAsync(_bootCts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            ShowError("System Import Failed", ex.Message);
        }
    }

    private async void AcceptProvisionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingOfficialPackage is null) return;

        ProvisionOverlay.Visibility = Visibility.Collapsed;
        ShowBootOverlay("Downloading official Android x86_64 runtime image...", indeterminate: false, progress: 0);

        var progress = new Progress<(string Message, double Percent)>(p =>
        {
            BootStatusText.Text = p.Message;
            BootProgressBar.Value = p.Percent;
        });

        try
        {
            await _systemProvisioner.DownloadAndExtractOfficialPackageAsync(
                _pendingOfficialPackage,
                progress,
                _bootCts?.Token ?? CancellationToken.None);
            await StartRuntimeAndAttachViewportAsync(_bootCts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            ShowError("Runtime Provisioning Failed", ex.Message);
        }
    }

    private async Task StartRuntimeAndAttachViewportAsync(CancellationToken ct)
    {
        ShowBootOverlay("Starting CricZ TV Android MicroRuntime...", indeterminate: true);

        try
        {
            await _runtimeManager.StartAndProvisionAsync(ct);

            BootStatusText.Text = "Connecting low-latency tablet viewport & Windows audio...";
            var scrcpyProc = _runtimeManager.StartEmbeddedDisplayClient();
            scrcpyProc.EnableRaisingEvents = true;
            scrcpyProc.Exited += ScrcpyProcess_Exited;

            _viewportHost = new Win32WindowHost();
            VideoViewportContainer.Content = _viewportHost;
            VideoViewportContainer.UpdateLayout();

            var attached = await _viewportHost.AttachProcessWindowAsync(scrcpyProc, "CricZ TV Viewport", ct);
            if (!attached)
            {
                throw new InvalidOperationException("Display bridge started, but viewport window failed to attach. Check Logs/display-stderr.log.");
            }

            _keyboardBridge.Start();
            App.WriteHostLog($"Viewport attached={attached}");
            BootOverlay.Visibility = Visibility.Collapsed;
            _viewportHost.FocusEmbeddedChild();
            _crashRestartCount = 0;
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown or retry cancellation.
        }
        catch (Exception ex)
        {
            ShowError("MicroRuntime Startup Error", ex.Message);
        }
    }

    private async void ScrcpyProcess_Exited(object? sender, EventArgs e)
    {
        if (_isShuttingDown) return;

        await Dispatcher.InvokeAsync(async () =>
        {
            if (_isShuttingDown) return;

            if (_crashRestartCount >= 2)
            {
                ShowError("Display Bridge Disconnected", "The CricZ TV viewport exited unexpectedly. Click Retry to restart the runtime.");
                return;
            }

            _crashRestartCount++;
            ShowBootOverlay($"Reconnecting CricZ TV viewport (attempt {_crashRestartCount}/2)...", indeterminate: true);
            await StartRuntimeAndAttachViewportAsync(_bootCts?.Token ?? CancellationToken.None);
        });
    }

    private bool HandleHostKeyDown(int vkCode)
    {
        if (ShortcutsOverlay.Visibility == Visibility.Visible && vkCode == 0x1B)
        {
            Dispatcher.Invoke(() => ShortcutsOverlay.Visibility = Visibility.Collapsed);
            return true;
        }

        // Escape exits desktop Fullscreen first before sending Back to Android
        if (vkCode == 0x1B && _isFullscreen)
        {
            Dispatcher.Invoke(ToggleFullscreen);
            return true;
        }

        if (_keyboardBridge.TryMapVirtualKey(vkCode, _keyboardBridge.IsPlayerForeground, out var action, out var toggleFullscreen))
        {
            if (toggleFullscreen)
            {
                Dispatcher.Invoke(ToggleFullscreen);
                return true;
            }

            _keyboardBridge.SendAction(action);
            return true;
        }

        return false;
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _savedWindowState = WindowState;
            _savedWindowStyle = WindowStyle;
            _savedBounds = new Rect(Left, Top, Width, Height);

            ToolbarRow.Height = new GridLength(0);
            TopToolbar.Visibility = Visibility.Collapsed;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;
        }
        else
        {
            ToolbarRow.Height = new GridLength(38);
            TopToolbar.Visibility = Visibility.Visible;
            WindowState = WindowState.Normal;
            WindowStyle = _savedWindowStyle;
            Left = _savedBounds.Left;
            Top = _savedBounds.Top;
            Width = _savedBounds.Width;
            Height = _savedBounds.Height;
            WindowState = _savedWindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            _isFullscreen = false;
        }

        _viewportHost?.ResizeEmbeddedChild();
        _viewportHost?.FocusEmbeddedChild();
    }

    private void TelemetryTimer_Tick(object? sender, EventArgs e)
    {
        var metrics = _runtimeManager.GetMetrics();
        if (metrics.IsRunning)
        {
            var mode = _keyboardBridge.IsPlayerForeground ? "Player Keys Active" : "Tablet Mode";
            TelemetryText.Text = $"{metrics.StateLabel} • {metrics.WorkingSetMb:N0} MB RAM • {mode}";
        }
        else
        {
            TelemetryText.Text = "Runtime stopped";
        }
    }

    private void OnRuntimeStatusChanged(string status)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (BootOverlay.Visibility == Visibility.Visible)
            {
                BootStatusText.Text = status;
            }
        });
    }

    private void ShowBootOverlay(string status, bool indeterminate, double progress = 0)
    {
        BootOverlay.Visibility = Visibility.Visible;
        BootStatusText.Text = status;
        BootProgressBar.IsIndeterminate = indeterminate;
        if (!indeterminate)
        {
            BootProgressBar.Value = progress;
        }
    }

    private void ShowError(string title, string details)
    {
        App.WriteHostLog($"ShowError: {title} -> {details}");
        BootOverlay.Visibility = Visibility.Collapsed;
        ProvisionOverlay.Visibility = Visibility.Collapsed;
        ErrorTitleText.Text = title;
        ErrorDetailsText.Text = details;
        ErrorOverlay.Visibility = Visibility.Visible;
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void KeyboardHelpButton_Click(object sender, RoutedEventArgs e)
    {
        ShortcutsOverlay.Visibility = ShortcutsOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void CloseShortcutsButton_Click(object sender, RoutedEventArgs e) => ShortcutsOverlay.Visibility = Visibility.Collapsed;

    private void ShortcutsOverlay_MouseDown(object sender, MouseButtonEventArgs e) => ShortcutsOverlay.Visibility = Visibility.Collapsed;

    private async void RestartRuntimeButton_Click(object sender, RoutedEventArgs e)
    {
        _bootCts?.Cancel();
        ShowBootOverlay("Restarting CricZ TV MicroRuntime...", indeterminate: true);
        await _runtimeManager.ShutdownRuntimeAsync();
        await InitializeAndLaunchAsync();
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        await InitializeAndLaunchAsync();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewportHost?.ResizeEmbeddedChild();
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        e.Cancel = true;
        App.WriteHostLog("Window_Closing triggered");

        _telemetryTimer.Stop();
        _keyboardHook?.Dispose();
        _keyboardHook = null;
        _bootCts?.Cancel();

        try
        {
            await _keyboardBridge.DisposeAsync();
            await _runtimeManager.DisposeAsync();
        }
        catch { }

        Dispatcher.Invoke(Close);
    }
}
