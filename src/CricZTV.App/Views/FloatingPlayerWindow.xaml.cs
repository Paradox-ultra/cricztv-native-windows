using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CricZTV.App.Services;
using CricZTV.Core.Models;
using LibVLCSharp.Shared;

namespace CricZTV.App.Views;

public partial class FloatingPlayerWindow : Window
{
    private readonly PlayerEngineService _engine;
    private readonly string _title;
    private readonly string _streamUrl;
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<ChannelItem>? _related;
    private LibVLCSharp.Shared.MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;

    public FloatingPlayerWindow(
        PlayerEngineService engine,
        string title,
        string streamUrl,
        AppSettings settings,
        IReadOnlyList<ChannelItem>? related = null)
    {
        InitializeComponent();
        _engine = engine;
        _title = title;
        _streamUrl = streamUrl;
        _settings = settings;
        _related = related;
        TitleText.Text = title;
        Title = $"CricZ TV - {title}";

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var libVlc = _engine.EnsureLibVlc();
            _mediaPlayer = new LibVLCSharp.Shared.MediaPlayer(libVlc)
            {
                Volume = _settings.Volume
            };
            VideoView.MediaPlayer = _mediaPlayer;

            _mediaPlayer.Playing += (_, _) => Dispatcher.Invoke(() =>
            {
                BufferingBar.Visibility = Visibility.Collapsed;
                ErrorOverlay.Visibility = Visibility.Collapsed;
                PlayPauseGeo.Data = (Geometry)FindResource("GeoPause");
            });
            _mediaPlayer.Paused += (_, _) => Dispatcher.Invoke(() =>
                PlayPauseGeo.Data = (Geometry)FindResource("GeoPlay"));
            _mediaPlayer.Buffering += (_, args) => Dispatcher.Invoke(() =>
                BufferingBar.Visibility = args.Cache < 100f ? Visibility.Visible : Visibility.Collapsed);
            _mediaPlayer.EncounteredError += (_, _) => Dispatcher.Invoke(() =>
            {
                BufferingBar.Visibility = Visibility.Collapsed;
                ErrorOverlay.Text = "Stream unavailable or failed to load.";
                ErrorOverlay.Visibility = Visibility.Visible;
            });

            _currentMedia = _engine.CreateMedia(_streamUrl, _settings.ForceLowQuality);
            _mediaPlayer.Play(_currentMedia);
        }
        catch (Exception ex)
        {
            BufferingBar.Visibility = Visibility.Collapsed;
            ErrorOverlay.Text = $"Player initialization failed: {ex.Message}";
            ErrorOverlay.Visibility = Visibility.Visible;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try
        {
            _mediaPlayer?.Stop();
            VideoView.MediaPlayer = null;
            _currentMedia?.Dispose();
            _mediaPlayer?.Dispose();
        }
        catch { }
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Root_MouseEnter(object sender, MouseEventArgs e) => OverlayControls.Visibility = Visibility.Visible;
    private void Root_MouseLeave(object sender, MouseEventArgs e) => OverlayControls.Visibility = Visibility.Collapsed;

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null) return;
        if (_mediaPlayer.IsPlaying) _mediaPlayer.Pause();
        else _mediaPlayer.Play();
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null) return;
        _mediaPlayer.Mute = !_mediaPlayer.Mute;
        MuteGeo.Data = (Geometry)FindResource(_mediaPlayer.Mute ? "GeoVolumeOff" : "GeoVolumeUp");
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        var player = new PlayerWindow(_title, _streamUrl, relatedChannels: _related);
        player.Show();
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
