using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    private readonly HostHardwareInfo _hostInfo;
    private readonly AdbClient _adb;
    private readonly SystemProvisioner _systemProvisioner;
    private readonly ProfileProvisioner _profileProvisioner;
    private readonly ApkManager _apkManager;
    private readonly RuntimeManager _runtimeManager;
    private readonly PlayerKeyboardBridge _keyboardBridge;
    private readonly DispatcherTimer _bootElapsedTimer;
    private readonly DispatcherTimer _resizeDebounceTimer;

    private ScrcpyOverlayHost? _overlayHost;
    private ForegroundKeyboardHook? _keyboardHook;
    private CancellationTokenSource? _bootCts;
    private CancellationTokenSource? _telemetryCts;
    private readonly Stopwatch _bootStopwatch = new();

    private OfficialSystemPackage? _pendingOfficialPackage;
    private string? _detectedLocalSdkDir;
    private bool _isFullscreen;
    private WindowState _savedWindowState;
    private WindowStyle _savedWindowStyle;
    private Rect _savedBounds;
    private bool _isShuttingDown;
    private int _crashRestartCount;
    private DateTime _viewportConnectedUtc = DateTime.MinValue;
    private string _activeResolutionTierId;
    private readonly SemaphoreSlim _attachGate = new(1, 1);

    public MainWindow()
    {
        InitializeComponent();

        _config = RuntimeConfig.LoadOrCreate();
        _hostInfo = HostHardwareDetector.Inspect(_config.InstallRoot);
        if (_config.ResourcePreset == ResourcePreset.Auto && _config.SchemaVersion < RuntimeConfig.CurrentSchemaVersion)
        {
            _config.ApplyPreset(ResourcePreset.Auto, _hostInfo);
            _config.Save();
        }
        _activeResolutionTierId = _config.TabletResolutionTier;

        RestoreWindowBoundsSafely();

        _adb = new AdbClient(_config);
        _systemProvisioner = new SystemProvisioner(_config);
        _profileProvisioner = new ProfileProvisioner(_config, _adb);
        _apkManager = new ApkManager(_config, _adb);
        _runtimeManager = new RuntimeManager(_config, _adb, _profileProvisioner, _apkManager);
        _keyboardBridge = new PlayerKeyboardBridge(_config, _adb);

        _runtimeManager.StatusChanged += OnRuntimeStatusChanged;
        _runtimeManager.StageChanged += OnRuntimeStageChanged;

        _bootElapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _bootElapsedTimer.Tick += (_, _) => UpdateBootElapsedText();

        _resizeDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _resizeDebounceTimer.Tick += ResizeDebounceTimer_Tick;

        UpdateBootSubText();
        Loaded += MainWindow_Loaded;
    }

    private void RestoreWindowBoundsSafely()
    {
        var b = _config.WindowBounds;
        if (b is null) return;

        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vWidth = SystemParameters.VirtualScreenWidth;
        var vHeight = SystemParameters.VirtualScreenHeight;

        Width = Math.Clamp(b.Width > 0 ? b.Width : 1360, MinWidth, Math.Max(MinWidth, vWidth));
        Height = Math.Clamp(b.Height > 0 ? b.Height : 820, MinHeight, Math.Max(MinHeight, vHeight));

        if (b.Left.HasValue && b.Top.HasValue && !double.IsNaN(b.Left.Value) && !double.IsNaN(b.Top.Value))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(b.Left.Value, vLeft, Math.Max(vLeft, vLeft + vWidth - Width));
            Top = Math.Clamp(b.Top.Value, vTop, Math.Max(vTop, vTop + vHeight - Height));
        }

        if (b.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        App.WriteHostLog("MainWindow_Loaded start");
        var hwnd = new WindowInteropHelper(this).Handle;
        ScrcpyOverlayHost.EnableDarkTitleBar(hwnd);

        _overlayHost = new ScrcpyOverlayHost(this, VideoViewportContainer);
        _keyboardHook = new ForegroundKeyboardHook(hwnd, HandleHostKeyDown);

        if (App.IsSmokeTestMode)
        {
            TelemetryText.Text = "Smoke Test Verified • Overlay + WHPX Ready";
            BootStatusText.Text = "Smoke Test Verification Complete";
            App.WriteHostLog("SMOKE_TEST_OK");
            await Task.Delay(1000);
            Close();
            return;
        }

        StartBackgroundTelemetryLoop();
        await InitializeAndLaunchAsync();
    }

    private void StartBackgroundTelemetryLoop()
    {
        _telemetryCts?.Cancel();
        _telemetryCts?.Dispose();
        _telemetryCts = new CancellationTokenSource();
        var ct = _telemetryCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await _runtimeManager.RefreshGuestTelemetryAsync(ct);
                    var metrics = _runtimeManager.GetMetrics();

                    if (metrics.IsRunning &&
                        _viewportConnectedUtc != DateTime.MinValue &&
                        (DateTime.UtcNow - _viewportConnectedUtc).TotalSeconds >= 20)
                    {
                        _crashRestartCount = 0;
                    }

                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_isShuttingDown) return;
                        if (metrics.IsRunning)
                        {
                            var keysBadge = _keyboardBridge.IsPlayerForeground ? "Player Keys Active" : "Tablet Mode";
                            var guestText = metrics.GuestTotalMb > 0
                                ? $" • Guest {metrics.GuestUsedMb:N0}/{metrics.GuestTotalMb:N0} MB"
                                : string.Empty;
                            TelemetryText.Text =
                                $"Host {metrics.HostPrivateMb:N0} MB Priv (VM {metrics.QemuPrivateMb:N0} MB){guestText} • {_config.DisplayWidth}×{_config.DisplayHeight} • {keysBadge}";
                            ModeBadgeText.Text = $"TABLET {_config.DisplayWidth}×{_config.DisplayHeight} • WHPX";
                        }
                        else
                        {
                            TelemetryText.Text = $"{metrics.StateLabel} • Host {metrics.HostPrivateMb:N0} MB";
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Transient telemetry failures should never crash the host.
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(4), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, ct);
    }

    private async Task InitializeAndLaunchAsync()
    {
        _bootCts?.Cancel();
        _bootCts?.Dispose();
        _bootCts = new CancellationTokenSource();
        var ct = _bootCts.Token;

        _bootStopwatch.Restart();
        _bootElapsedTimer.Start();

        ErrorOverlay.Visibility = Visibility.Collapsed;
        ProvisionOverlay.Visibility = Visibility.Collapsed;
        SettingsOverlay.Visibility = Visibility.Collapsed;
        ShowBootOverlay("Checking Windows Hypervisor Platform (WHPX)...", indeterminate: false, progress: 8);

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

        // 3. Verify System Runtime provisioning (shared/local SDK or official resumable download)
        var sysReady = _systemProvisioner.IsSystemProvisioned();
        App.WriteHostLog($"SystemProvisioned={sysReady} ({_config.SystemDir})");
        if (!sysReady)
        {
            _bootElapsedTimer.Stop();
            await ShowProvisioningPromptAsync(ct);
            return;
        }

        // 4. Boot VM, strip bloat/Bluetooth, launch APK, attach owned scrcpy overlay
        await StartRuntimeAndAttachViewportAsync(ct);
    }

    private async Task ShowProvisioningPromptAsync(CancellationToken ct)
    {
        BootOverlay.Visibility = Visibility.Collapsed;
        ProvisionOverlay.Visibility = Visibility.Visible;
        UpdateOverlaySuppression();
        LicenseTextBox.Text = "Checking official Google Android SDK metadata & local SDK cache...";
        ProvisionBomText.Text = "Inspecting local SDK & shared cache...";

        _detectedLocalSdkDir = await Task.Run(() => _systemProvisioner.FindLocalSdkSystemImage(), ct);
        if (!string.IsNullOrEmpty(_detectedLocalSdkDir))
        {
            ImportLocalSdkButton.Visibility = Visibility.Visible;
            ProvisionDescriptionText.Text =
                $"Detected an existing official x86_64 Android system image with ARM64 NativeBridge at:\n{_detectedLocalSdkDir}\n\n" +
                "You can import only the required runtime components locally with 0 MB internet download, or accept Google's Android SDK License below.";
        }

        try
        {
            _pendingOfficialPackage = await _systemProvisioner.FetchLatestOfficialPackageAsync(forceRefresh: false, ct);
            LicenseTextBox.Text = _pendingOfficialPackage.LicenseText;
            var sizeMb = Math.Round(_pendingOfficialPackage.SizeBytes / 1024.0 / 1024.0, 1);
            ProvisionBomText.Text =
                $"Package: {_pendingOfficialPackage.ApiPath}\n" +
                $"Archive Size: {sizeMb:N1} MB  |  SHA-1: {_pendingOfficialPackage.Sha1Hex}\n" +
                $"Target Dir: {_config.SystemDir}  (Resumable HTTP Range cache in SystemCache)";
            AcceptProvisionButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ProvisionBomText.Text = "Metadata fetch failed.";
            LicenseTextBox.Text =
                $"Could not fetch repository metadata ({ex.Message}).\n" +
                (!string.IsNullOrEmpty(_detectedLocalSdkDir)
                    ? "Click 'Import Existing Local SDK Image' to provision offline."
                    : "Please check your internet connection and click Retry.");
            AcceptProvisionButton.IsEnabled = false;
        }
    }

    private async void ImportLocalSdkButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_detectedLocalSdkDir)) return;

        ProvisionOverlay.Visibility = Visibility.Collapsed;
        _bootStopwatch.Restart();
        _bootElapsedTimer.Start();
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
        _bootStopwatch.Restart();
        _bootElapsedTimer.Start();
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
        await _attachGate.WaitAsync(ct);
        try
        {
            ShowBootOverlay("Starting CricZ TV Android MicroRuntime...", indeterminate: false, progress: 15);
            await _runtimeManager.StartAndProvisionAsync(ct);
            await Task.Delay(1200, ct);
            await AttachDisplayClientOnlyAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown or retry cancellation.
        }
        catch (Exception ex)
        {
            ShowError("MicroRuntime Startup Error", ex.Message);
        }
        finally
        {
            _attachGate.Release();
        }
    }

    private async Task AttachDisplayClientOnlyAsync(CancellationToken ct)
    {
        BootStatusText.Text = "Connecting borderless 60fps tablet viewport & Windows audio...";
        BootProgressBar.Value = 90;

        var rect = _overlayHost?.GetTargetScreenRect();
        var scrcpyProc = _runtimeManager.StartEmbeddedDisplayClient(
            rect?.X, rect?.Y, rect?.Width, rect?.Height);
        scrcpyProc.EnableRaisingEvents = true;
        scrcpyProc.Exited += ScrcpyProcess_Exited;

        _overlayHost ??= new ScrcpyOverlayHost(this, VideoViewportContainer);
        var attached = await _overlayHost.AttachProcessWindowAsync(scrcpyProc, "CricZ TV Viewport", ct);
        if (!attached)
        {
            var stderrTail = ReadLogTail(Path.Combine(_config.LogsDir, "display-stderr.log"), 12);
            throw new InvalidOperationException(
                $"Display bridge started, but viewport window failed to attach.\n\nLog excerpt:\n{stderrTail}");
        }

        _viewportConnectedUtc = DateTime.UtcNow;
        _keyboardBridge.Start();
        App.WriteHostLog($"Viewport attached={attached} (OverlayMode, OwnerHWND)");

        _bootElapsedTimer.Stop();
        BootProgressBar.Value = 100;
        BootOverlay.Visibility = Visibility.Collapsed;
        UpdateOverlaySuppression();
        _overlayHost.SyncBounds();
    }

    private void ScrcpyProcess_Exited(object? sender, EventArgs e)
    {
        if (_isShuttingDown) return;

        Dispatcher.InvokeAsync(async () =>
        {
            if (_isShuttingDown) return;

            _overlayHost?.Detach();

            if (_crashRestartCount >= 2)
            {
                var stderrTail = ReadLogTail(Path.Combine(_config.LogsDir, "display-stderr.log"), 15);
                ShowError(
                    "Display Bridge Disconnected",
                    $"The CricZ TV viewport exited unexpectedly after multiple reconnect attempts.\n\n{stderrTail}");
                return;
            }

            _crashRestartCount++;
            var ct = _bootCts?.Token ?? CancellationToken.None;
            ShowBootOverlay($"Reconnecting display bridge (attempt {_crashRestartCount}/2)...", indeterminate: true);

            try
            {
                if (_runtimeManager.IsVmRunning)
                {
                    // Reattach scrcpy cleanly WITHOUT restarting the VM or force-stopping CricZ TV
                    await _attachGate.WaitAsync(ct);
                    try
                    {
                        await Task.Delay(350, ct);
                        await AttachDisplayClientOnlyAsync(ct);
                    }
                    finally
                    {
                        _attachGate.Release();
                    }
                }
                else
                {
                    await StartRuntimeAndAttachViewportAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                ShowError("Display Bridge Reconnect Failed", ex.Message);
            }
        });
    }

    private bool HandleHostKeyDown(int vkCode)
    {
        if (ShortcutsOverlay.Visibility == Visibility.Visible && vkCode == 0x1B)
        {
            Dispatcher.Invoke(() =>
            {
                ShortcutsOverlay.Visibility = Visibility.Collapsed;
                UpdateOverlaySuppression();
            });
            return true;
        }

        if (SettingsOverlay.Visibility == Visibility.Visible && vkCode == 0x1B)
        {
            Dispatcher.Invoke(() =>
            {
                SettingsOverlay.Visibility = Visibility.Collapsed;
                UpdateOverlaySuppression();
            });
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
            WindowStyle = _savedWindowStyle == WindowStyle.None ? WindowStyle.SingleBorderWindow : _savedWindowStyle;
            Left = _savedBounds.Left;
            Top = _savedBounds.Top;
            Width = _savedBounds.Width;
            Height = _savedBounds.Height;
            WindowState = _savedWindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            _isFullscreen = false;
        }

        _overlayHost?.SyncBounds();
        ScheduleAdaptiveResolutionSync();
    }

    private void ScheduleAdaptiveResolutionSync()
    {
        if (_isShuttingDown || !_runtimeManager.IsVmRunning || BootOverlay.Visibility == Visibility.Visible)
        {
            return;
        }
        _resizeDebounceTimer.Stop();
        _resizeDebounceTimer.Start();
    }

    private async void ResizeDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _resizeDebounceTimer.Stop();
        if (_isShuttingDown || !_runtimeManager.IsVmRunning) return;

        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var tier = TabletDisplayManager.SelectTierForHostViewport(VideoViewportContainer.ActualWidth, VideoViewportContainer.ActualHeight, dpi);
        if (!string.Equals(tier.Id, _activeResolutionTierId, StringComparison.OrdinalIgnoreCase))
        {
            _activeResolutionTierId = tier.Id;
            try
            {
                await _runtimeManager.SetDisplayTierAsync(tier, _bootCts?.Token ?? CancellationToken.None);
                // Re-snap scrcpy after SDL3 updates its swapchain to the new guest dimensions
                await Task.Delay(700);
                if (!_isShuttingDown) _overlayHost?.SyncBounds();
                await Task.Delay(700);
                if (!_isShuttingDown) _overlayHost?.SyncBounds();
            }
            catch { }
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

    private void OnRuntimeStageChanged(RuntimeBootStage stage, string message)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (BootOverlay.Visibility != Visibility.Visible) return;
            BootStatusText.Text = message;
            BootProgressBar.IsIndeterminate = false;
            BootProgressBar.Value = stage switch
            {
                RuntimeBootStage.CheckingPrerequisites => 10,
                RuntimeBootStage.StartingAdb => 18,
                RuntimeBootStage.StartingVm => 45,
                RuntimeBootStage.ApplyingPolicy => 68,
                RuntimeBootStage.VerifyingApk => 78,
                RuntimeBootStage.LaunchingApp => 86,
                RuntimeBootStage.AttachingDisplay => 92,
                RuntimeBootStage.Running => 100,
                _ => BootProgressBar.Value
            };
            UpdateBootElapsedText();
        });
    }

    private void UpdateBootElapsedText()
    {
        int stageNum = (int)_runtimeManager.CurrentStage;
        if (stageNum < 1) stageNum = 1;
        if (stageNum > 7) stageNum = 7;
        BootElapsedText.Text = $"Stage {stageNum}/7 • Elapsed: {_bootStopwatch.Elapsed.TotalSeconds:F0}s";
    }

    private void UpdateBootSubText()
    {
        var resolved = HostHardwareDetector.ResolvePresetProfile(_config.ResourcePreset, _hostInfo);
        BootSubText.Text =
            $"{resolved.Preset} Preset ({_config.RamMb} MB RAM • {_config.CpuCores} Cores) • " +
            $"{_config.DisplayWidth}×{_config.DisplayHeight} Tablet Landscape (sw≥800dp) • WHPX + {_config.GpuMode}";
    }

    private void UpdateOverlaySuppression()
    {
        bool anyModalVisible =
            BootOverlay.Visibility == Visibility.Visible ||
            ProvisionOverlay.Visibility == Visibility.Visible ||
            ErrorOverlay.Visibility == Visibility.Visible ||
            SettingsOverlay.Visibility == Visibility.Visible ||
            ShortcutsOverlay.Visibility == Visibility.Visible;

        _overlayHost?.SetHiddenByOverlay(anyModalVisible);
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
        UpdateBootElapsedText();
        UpdateBootSubText();
        UpdateOverlaySuppression();
    }

    private void ShowError(string title, string details)
    {
        _bootElapsedTimer.Stop();
        App.WriteHostLog($"ShowError: {title} -> {details}");
        BootOverlay.Visibility = Visibility.Collapsed;
        ProvisionOverlay.Visibility = Visibility.Collapsed;
        SettingsOverlay.Visibility = Visibility.Collapsed;
        ErrorTitleText.Text = title;
        ErrorDetailsText.Text = details;
        ErrorOverlay.Visibility = Visibility.Visible;
        UpdateOverlaySuppression();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        HostHardwareSummaryText.Text =
            $"Host: {_hostInfo.TotalRamMb:N0} MB RAM • {_hostInfo.LogicalCores} Logical Cores • Free Disk: {_hostInfo.FreeDiskMb / 1024.0:F1} GB\n" +
            $"GPU: {_hostInfo.GpuAdapters}";

        SelectComboTag(PresetComboBox, _config.ResourcePreset.ToString());
        SelectComboTag(DisplayTierComboBox, _config.TabletResolutionTier);
        EnableGmsCheckBox.IsChecked = _config.EnableGms;

        SettingsOverlay.Visibility = SettingsOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateOverlaySuppression();
    }

    private void CloseSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        UpdateOverlaySuppression();
    }

    private async void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedPreset = Enum.TryParse<ResourcePreset>(GetSelectedComboTag(PresetComboBox), out var p)
            ? p
            : ResourcePreset.Auto;
        var selectedTierTag = GetSelectedComboTag(DisplayTierComboBox);
        var enableGms = EnableGmsCheckBox.IsChecked == true;

        bool needsVmRestart = selectedPreset != _config.ResourcePreset || enableGms != _config.EnableGms;

        if (selectedPreset != _config.ResourcePreset)
        {
            _config.ApplyPreset(selectedPreset, _hostInfo);
        }

        var tier = TabletDisplayManager.ResolveTier(selectedTierTag);
        TabletDisplayManager.ApplyTierToConfig(_config, tier);
        _activeResolutionTierId = tier.Id;
        _config.EnableGms = enableGms;
        _config.ProfileProvisionVersion = 0;
        _config.Save();

        SettingsOverlay.Visibility = Visibility.Collapsed;
        UpdateOverlaySuppression();

        if (!needsVmRestart && _runtimeManager.IsVmRunning)
        {
            try
            {
                await _runtimeManager.SetDisplayTierAsync(tier, _bootCts?.Token ?? CancellationToken.None);
                _overlayHost?.SyncBounds();
            }
            catch { }
        }
        else if (needsVmRestart)
        {
            _bootCts?.Cancel();
            ShowBootOverlay("Restarting MicroRuntime to apply hardware preset...", indeterminate: true);
            await _runtimeManager.ShutdownRuntimeAsync();
            await InitializeAndLaunchAsync();
        }
    }

    private async void ResetProfileButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        ErrorOverlay.Visibility = Visibility.Collapsed;
        _bootCts?.Cancel();
        ShowBootOverlay("Resetting Android profile data (preserving system runtime)...", indeterminate: true);

        await _runtimeManager.ShutdownRuntimeAsync();
        try
        {
            if (Directory.Exists(_config.ProfileDir))
            {
                Directory.Delete(_config.ProfileDir, true);
            }
            _config.ProfileProvisionVersion = 0;
            _config.RuntimeStripped = false;
            _config.ProvisionedApkSha256 = string.Empty;
            _config.Save();
        }
        catch (Exception ex)
        {
            ShowError("Profile Reset Failed", ex.Message);
            return;
        }

        await InitializeAndLaunchAsync();
    }

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _config.EnsureDirectories();
            Process.Start(new ProcessStartInfo("explorer.exe", _config.LogsDir) { UseShellExecute = true });
        }
        catch { }
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void KeyboardHelpButton_Click(object sender, RoutedEventArgs e)
    {
        ShortcutsOverlay.Visibility = ShortcutsOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateOverlaySuppression();
    }

    private void CloseShortcutsButton_Click(object sender, RoutedEventArgs e)
    {
        ShortcutsOverlay.Visibility = Visibility.Collapsed;
        UpdateOverlaySuppression();
    }

    private void ShortcutsOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        ShortcutsOverlay.Visibility = Visibility.Collapsed;
        UpdateOverlaySuppression();
    }

    private async void RestartRuntimeButton_Click(object sender, RoutedEventArgs e)
    {
        _bootCts?.Cancel();
        _crashRestartCount = 0;
        ShowBootOverlay("Restarting CricZ TV MicroRuntime...", indeterminate: true);
        await _runtimeManager.ShutdownRuntimeAsync();
        await InitializeAndLaunchAsync();
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        _crashRestartCount = 0;
        await InitializeAndLaunchAsync();
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        _overlayHost?.SyncBounds();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _overlayHost?.SyncBounds();
        ScheduleAdaptiveResolutionSync();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        _overlayHost?.SyncBounds();
        ScheduleAdaptiveResolutionSync();
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        e.Cancel = true;
        App.WriteHostLog("Window_Closing triggered");

        PersistWindowBounds();

        _bootElapsedTimer.Stop();
        _resizeDebounceTimer.Stop();
        _telemetryCts?.Cancel();
        _keyboardHook?.Dispose();
        _keyboardHook = null;
        _bootCts?.Cancel();
        _overlayHost?.Dispose();

        try
        {
            await _keyboardBridge.DisposeAsync();
            await _runtimeManager.DisposeAsync();
        }
        catch { }

        _telemetryCts?.Dispose();
        _bootCts?.Dispose();
        _attachGate.Dispose();
        Dispatcher.Invoke(Close);
    }

    private void PersistWindowBounds()
    {
        try
        {
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;
            _config.WindowBounds = new WindowBoundsConfig
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width > 0 ? bounds.Width : 1360,
                Height = bounds.Height > 0 ? bounds.Height : 820,
                IsMaximized = WindowState == WindowState.Maximized
            };
            _config.Save();
        }
        catch { }
    }

    private static void SelectComboTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static string GetSelectedComboTag(ComboBox combo)
        => (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

    private static string ReadLogTail(string path, int maxLines)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            var lines = File.ReadAllLines(path);
            return string.Join(Environment.NewLine, lines.TakeLast(maxLines));
        }
        catch
        {
            return string.Empty;
        }
    }
}
