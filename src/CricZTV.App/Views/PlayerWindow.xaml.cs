using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CricZTV.App.Services;
using CricZTV.App.Views.Dialogs;
using CricZTV.Core.Models;
using LibVLCSharp.Shared;

namespace CricZTV.App.Views;

public sealed record LinkSwitchItem(string Label, string Url, string? DrmLicense = null);

public partial class PlayerWindow : Window
{
    private string _title;
    private string _currentUrl;
    private string? _currentDrmLicense;
    private readonly LiveEventItem? _eventContext;
    private readonly IReadOnlyList<ChannelItem>? _relatedChannels;

    private LibVLCSharp.Shared.MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;
    private readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _hideControlsTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    private bool _isFullscreen;
    private WindowStyle _savedStyle;
    private WindowState _savedState;
    private ResizeMode _savedResize;
    private bool _isLocked;
    private bool _isDraggingSeek;
    private int _retryCount;
    private DateTime _lastClickTime = DateTime.MinValue;
    private VideoResizeMode _resizeMode;

    public PlayerWindow(
        string title,
        string streamUrl,
        IReadOnlyList<string>? linkNames = null,
        LiveEventItem? eventContext = null,
        IReadOnlyList<ChannelItem>? relatedChannels = null,
        IReadOnlyList<StreamLinkItem>? linkItems = null)
    {
        InitializeComponent();
        _title = title;
        _currentUrl = streamUrl;
        _eventContext = eventContext;
        _relatedChannels = relatedChannels;
        _resizeMode = App.CurrentApp.Settings.ResizeMode;

        Title = $"CricZ TV - {title}";
        PlayerTitleText.Text = title;
        WatermarkText.Text = App.CurrentApp.Config.PlayerText;
        VolumeSlider.Value = App.CurrentApp.Settings.Volume;

        if (linkItems != null)
        {
            var matched = linkItems.FirstOrDefault(l => string.Equals(l.Url, streamUrl, StringComparison.Ordinal));
            _currentDrmLicense = matched?.DrmLicense;
        }

        SetupDetails(linkNames, linkItems);

        _uiTimer.Tick += UiTimer_Tick;
        _hideControlsTimer.Tick += (_, _) =>
        {
            _hideControlsTimer.Stop();
            if (_mediaPlayer?.IsPlaying == true && !_isLocked)
                ControllerOverlay.Visibility = Visibility.Collapsed;
        };

        Loaded += PlayerWindow_Loaded;
        Closed += PlayerWindow_Closed;
    }

    private async void SetupDetails(IReadOnlyList<string>? linkNames, IReadOnlyList<StreamLinkItem>? linkItems)
    {
        if (linkItems != null && linkItems.Count > 1)
        {
            var items = linkItems.Select(l => new LinkSwitchItem(l.DisplayLabel, l.Url, l.DrmLicense)).ToList();
            LinksControl.ItemsSource = items;
            LinksControl.Visibility = Visibility.Visible;
        }
        else if (linkNames != null && linkNames.Count > 1)
        {
            var items = new List<LinkSwitchItem>();
            for (var i = 0; i < linkNames.Count; i++)
            {
                items.Add(new LinkSwitchItem(linkNames[i], _currentUrl));
            }
            LinksControl.ItemsSource = items;
            LinksControl.Visibility = Visibility.Visible;
        }

        if (_eventContext != null)
        {
            TeamAText.Text = _eventContext.TeamAName;
            TeamBText.Text = string.IsNullOrWhiteSpace(_eventContext.TeamBName) ? _eventContext.Title : _eventContext.TeamBName;
            var status = _eventContext.ComputeStatus(DateTimeOffset.UtcNow);
            VsOrLiveText.Text = status == EventLifecycleStatus.Live ? "LIVE" : "VS";
            TeamAFlagImg.Source = await ImageLoader.LoadAsync(_eventContext.TeamAFlagUrl);
            if (!string.IsNullOrWhiteSpace(_eventContext.TeamBFlagUrl))
                TeamBFlagImg.Source = await ImageLoader.LoadAsync(_eventContext.TeamBFlagUrl);
            else
                TeamBFlagBorder.Visibility = Visibility.Collapsed;
        }
        else
        {
            TeamAText.Text = _title;
            TeamBText.Text = string.Empty;
            VsOrLiveText.Text = "LIVE";
            TeamAFlagImg.Source = ImageLoader.DefaultIcon;
            TeamBFlagBorder.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(App.CurrentApp.Config.MessageBanner))
            BannerMessageText.Text = App.CurrentApp.Config.MessageBanner;
        else
            BannerMessageText.Text = $"Playing: {_title}";

        if (_relatedChannels != null && _relatedChannels.Count > 0)
        {
            var filtered = _relatedChannels
                .Where(c => !string.Equals(c.Name, _title, StringComparison.OrdinalIgnoreCase))
                .Take(20)
                .ToList();
            if (filtered.Count > 0)
            {
                RelatedList.ItemsSource = filtered;
                NoRelatedText.Visibility = Visibility.Collapsed;
            }
        }

        UpdateResizeStatusText();
    }

    private void PlayerWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var libVlc = App.CurrentApp.PlayerEngine.EnsureLibVlc();
            _mediaPlayer = new LibVLCSharp.Shared.MediaPlayer(libVlc)
            {
                Volume = App.CurrentApp.Settings.Volume
            };
            VideoView.MediaPlayer = _mediaPlayer;

            _mediaPlayer.Playing += (_, _) => Dispatcher.Invoke(() =>
            {
                _retryCount = 0;
                BufferingPanel.Visibility = Visibility.Collapsed;
                ErrorPanel.Visibility = Visibility.Collapsed;
                PlayPausePath.Data = (Geometry)FindResource("GeoPause");
                ApplyAspectRatio();
                _hideControlsTimer.Start();
            });

            _mediaPlayer.Paused += (_, _) => Dispatcher.Invoke(() =>
                PlayPausePath.Data = (Geometry)FindResource("GeoPlay"));

            _mediaPlayer.Stopped += (_, _) => Dispatcher.Invoke(() =>
                PlayPausePath.Data = (Geometry)FindResource("GeoPlay"));

            _mediaPlayer.Buffering += (_, args) => Dispatcher.Invoke(() =>
                BufferingPanel.Visibility = args.Cache < 100f ? Visibility.Visible : Visibility.Collapsed);

            _mediaPlayer.EncounteredError += (_, _) => Dispatcher.Invoke(() =>
            {
                if (_retryCount < 2)
                {
                    _retryCount++;
                    LoadAndPlay(_currentUrl);
                    return;
                }

                BufferingPanel.Visibility = Visibility.Collapsed;
                var isCencDrm = !string.IsNullOrWhiteSpace(_currentDrmLicense) ||
                                _currentUrl.Contains("drmScheme=", StringComparison.OrdinalIgnoreCase) ||
                                _currentUrl.Contains("drmLicense=", StringComparison.OrdinalIgnoreCase) ||
                                _currentUrl.Contains("cenc.mpd", StringComparison.OrdinalIgnoreCase);

                ErrorReasonText.Text = isCencDrm
                    ? "Unable to decrypt MPEG-DASH CENC DRM stream (ClearKey/Widevine) in LibVLC 3.x.\nTry selecting another non-DRM link above (e.g. HLS .m3u8) or an M3U category channel."
                    : $"Unable to play stream:\n{_currentUrl}\n\nVerify the URL, HTTP headers, or network connection.";
                ErrorPanel.Visibility = Visibility.Visible;
            });

            _uiTimer.Start();
            LoadAndPlay(_currentUrl);
        }
        catch (Exception ex)
        {
            BufferingPanel.Visibility = Visibility.Collapsed;
            ErrorReasonText.Text = $"LibVLC initialization error: {ex.Message}";
            ErrorPanel.Visibility = Visibility.Visible;
        }
    }

    private void LoadAndPlay(string url)
    {
        if (_mediaPlayer == null || string.IsNullOrWhiteSpace(url))
        {
            BufferingPanel.Visibility = Visibility.Collapsed;
            ErrorReasonText.Text = "Stream URL is empty or unavailable.";
            ErrorPanel.Visibility = Visibility.Visible;
            return;
        }

        _currentUrl = url;
        ErrorPanel.Visibility = Visibility.Collapsed;
        BufferingPanel.Visibility = Visibility.Visible;

        _currentMedia?.Dispose();
        _currentMedia = App.CurrentApp.PlayerEngine.CreateMedia(url, App.CurrentApp.Settings.ForceLowQuality);
        _mediaPlayer.Play(_currentMedia);
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        if (_mediaPlayer == null || _isDraggingSeek) return;

        var length = _mediaPlayer.Length;
        var time = _mediaPlayer.Time;
        if (length > 0)
        {
            SeekSlider.IsEnabled = true;
            SeekSlider.Value = Math.Clamp((double)time / length * 1000.0, 0, 1000);
            PositionText.Text = FormatMs(time);
            DurationText.Text = FormatMs(length);
        }
        else
        {
            SeekSlider.IsEnabled = false;
            SeekSlider.Value = 1000;
            PositionText.Text = time > 0 ? FormatMs(time) : "00:00";
            DurationText.Text = "LIVE";
        }
    }

    private static string FormatMs(long ms)
    {
        if (ms < 0) return "00:00";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private void ApplyAspectRatio()
    {
        if (_mediaPlayer == null) return;
        _mediaPlayer.AspectRatio = _resizeMode switch
        {
            VideoResizeMode.Fill => "16:9",
            VideoResizeMode.Crop => "21:9",
            _ => null
        };
        UpdateResizeStatusText();
    }

    private void UpdateResizeStatusText()
    {
        ModeStatusText.Text = $"Resize: {_resizeMode}  |  Space=Play/Pause  F=Fullscreen  M=Mute  L=Lock  P=PiP";
    }

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            WindowStyle = _savedStyle;
            WindowState = _savedState;
            ResizeMode = _savedResize;
            DetailsRow.Height = new GridLength(1, GridUnitType.Star);
            VideoRow.Height = new GridLength(440);
            DetailsContainer.Visibility = Visibility.Visible;
            FullscreenPath.Data = (Geometry)FindResource("GeoFullscreen");
            _isFullscreen = false;
        }
        else
        {
            _savedStyle = WindowStyle;
            _savedState = WindowState;
            _savedResize = ResizeMode;

            DetailsContainer.Visibility = Visibility.Collapsed;
            DetailsRow.Height = new GridLength(0);
            VideoRow.Height = new GridLength(1, GridUnitType.Star);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            FullscreenPath.Data = (Geometry)FindResource("GeoFullscreenExit");
            _isFullscreen = true;
        }
    }

    private void OverlayRoot_MouseMove(object sender, MouseEventArgs e)
    {
        ControllerOverlay.Visibility = Visibility.Visible;
        _hideControlsTimer.Stop();
        _hideControlsTimer.Start();
    }

    private void OverlayRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastClickTime).TotalMilliseconds < 320)
        {
            ToggleFullscreen();
            _lastClickTime = DateTime.MinValue;
            return;
        }
        _lastClickTime = now;

        ControllerOverlay.Visibility = ControllerOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (ControllerOverlay.Visibility == Visibility.Visible)
        {
            _hideControlsTimer.Stop();
            _hideControlsTimer.Start();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isLocked && e.Key != Key.L) return;

        switch (e.Key)
        {
            case Key.Space:
                PlayPause_Click(sender, e);
                e.Handled = true;
                break;
            case Key.F:
            case Key.F11:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.Escape:
                if (_isFullscreen) ToggleFullscreen();
                else Close();
                e.Handled = true;
                break;
            case Key.M:
                Mute_Click(sender, e);
                e.Handled = true;
                break;
            case Key.L:
                Lock_Click(sender, e);
                e.Handled = true;
                break;
            case Key.P:
                Pip_Click(sender, e);
                e.Handled = true;
                break;
            case Key.Left:
                Rewind_Click(sender, e);
                e.Handled = true;
                break;
            case Key.Right:
                Forward_Click(sender, e);
                e.Handled = true;
                break;
            case Key.Up:
                VolumeSlider.Value = Math.Min(100, VolumeSlider.Value + 5);
                e.Handled = true;
                break;
            case Key.Down:
                VolumeSlider.Value = Math.Max(0, VolumeSlider.Value - 5);
                e.Handled = true;
                break;
        }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null) return;
        if (_mediaPlayer.IsPlaying) _mediaPlayer.Pause();
        else _mediaPlayer.Play();
    }

    private void Rewind_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null || _mediaPlayer.Length <= 0) return;
        _mediaPlayer.Time = Math.Max(0, _mediaPlayer.Time - 10_000);
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null || _mediaPlayer.Length <= 0) return;
        _mediaPlayer.Time = Math.Min(_mediaPlayer.Length, _mediaPlayer.Time + 10_000);
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null) return;
        _mediaPlayer.Mute = !_mediaPlayer.Mute;
        MutePath.Data = (Geometry)FindResource(_mediaPlayer.Mute ? "GeoVolumeOff" : "GeoVolumeUp");
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var vol = (int)e.NewValue;
        App.CurrentApp.Settings.Volume = vol;
        if (_mediaPlayer != null) _mediaPlayer.Volume = vol;
    }

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        _isLocked = !_isLocked;
        var vis = _isLocked ? Visibility.Collapsed : Visibility.Visible;
        BottomButtonsBar.Visibility = vis;
        TimerBar.Visibility = vis;
        BackBtn.Visibility = vis;
        MuteBtn.Visibility = vis;
        VolumeSlider.Visibility = vis;
        LockPath.Data = (Geometry)FindResource(_isLocked ? "GeoLock" : "GeoUnlock");
    }

    private void ResizeMode_Click(object sender, RoutedEventArgs e)
    {
        _resizeMode = _resizeMode switch
        {
            VideoResizeMode.Fit => VideoResizeMode.Fill,
            VideoResizeMode.Fill => VideoResizeMode.Crop,
            _ => VideoResizeMode.Fit
        };
        App.CurrentApp.Settings.ResizeMode = _resizeMode;
        ApplyAspectRatio();
    }

    private void Pip_Click(object sender, RoutedEventArgs e)
    {
        App.CurrentApp.PlayerEngine.OpenFloatingPlayer(_title, _currentUrl, App.CurrentApp.Settings, _relatedChannels);
        Close();
    }

    private void TrackSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null) return;
        var dlg = new TrackSelectionDialog(
            _mediaPlayer.AudioTrackDescription,
            _mediaPlayer.AudioTrack,
            _mediaPlayer.SpuDescription,
            _mediaPlayer.Spu,
            _mediaPlayer.Rate,
            App.CurrentApp.Settings.ForceLowQuality)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true)
        {
            if (dlg.SelectedAudioTrackId >= 0) _mediaPlayer.SetAudioTrack(dlg.SelectedAudioTrackId);
            if (dlg.SelectedSubtitleTrackId >= -1) _mediaPlayer.SetSpu(dlg.SelectedSubtitleTrackId);
            _mediaPlayer.SetRate(dlg.SelectedSpeed);

            if (dlg.ForceLowQuality != App.CurrentApp.Settings.ForceLowQuality)
            {
                App.CurrentApp.Settings.ForceLowQuality = dlg.ForceLowQuality;
                App.CurrentApp.Database.SaveSettings(App.CurrentApp.Settings);
                LoadAndPlay(_currentUrl);
            }
        }
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_isFullscreen) ToggleFullscreen();
        else Close();
    }

    private void SeekSlider_DragStart(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

    private void SeekSlider_DragEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = false;
        if (_mediaPlayer != null && _mediaPlayer.Length > 0)
        {
            _mediaPlayer.Time = (long)(SeekSlider.Value / 1000.0 * _mediaPlayer.Length);
        }
    }

    private void RetryStream_Click(object sender, RoutedEventArgs e)
    {
        _retryCount = 0;
        LoadAndPlay(_currentUrl);
    }

    private void ShareCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_currentUrl); } catch { }
        BannerMessageText.Text = "Stream URL copied to clipboard.";
    }

    private void LinkChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is LinkSwitchItem item)
        {
            _retryCount = 0;
            _currentDrmLicense = item.DrmLicense;
            LoadAndPlay(item.Url);
        }
    }

    private async void RelatedList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RelatedList.SelectedItem is ChannelItem ch)
        {
            _title = ch.Name;
            PlayerTitleText.Text = ch.Name;
            TeamAText.Text = ch.Name;
            _retryCount = 0;
            _currentDrmLicense = null;

            var url = ch.StreamUrl;
            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(ch.LinksEndpoint))
            {
                var endpoint = CricZTV.Core.Models.AppConfig.ResolveEndpointUrl(App.CurrentApp.Settings.ApiHost, ch.LinksEndpoint);
                var resp = await App.CurrentApp.FeedClient.GetTextAsync(endpoint);
                if (resp.IsSuccess && !string.IsNullOrWhiteSpace(resp.Data))
                {
                    var links = CricZTV.Core.Parsers.JsonFeedParser.ParseStreamLinks(resp.Data);
                    if (links.Count > 0)
                    {
                        url = links[0].Url;
                        _currentDrmLicense = links[0].DrmLicense;
                        if (links.Count > 1)
                        {
                            LinksControl.ItemsSource = links.Select(l => new LinkSwitchItem(l.DisplayLabel, l.Url, l.DrmLicense)).ToList();
                            LinksControl.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            LinksControl.Visibility = Visibility.Collapsed;
                        }
                    }
                }
            }

            LoadAndPlay(url);
        }
    }

    private void PlayerWindow_Closed(object? sender, EventArgs e)
    {
        _uiTimer.Stop();
        _hideControlsTimer.Stop();
        try
        {
            _mediaPlayer?.Stop();
            VideoView.MediaPlayer = null;
            _currentMedia?.Dispose();
            _mediaPlayer?.Dispose();
        }
        catch { }
    }
}
