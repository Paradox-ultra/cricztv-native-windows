using CricZTV.Core.Models;
using CricZTV.Core.Parsers;
using CricZTV.Core.Services;
using LibVLCSharp.Shared;

namespace CricZTV.App.Services;

/// <summary>
/// Manages LibVLC initialization, proxy-wrapped HTTP header playback, and active floating mini-player windows.
/// </summary>
public sealed class PlayerEngineService : IDisposable
{
    private readonly LocalHttpHeaderProxy _proxy = new();
    private readonly List<Views.FloatingPlayerWindow> _floatingWindows = new();
    private LibVLC? _libVlc;

    public bool IsInitialized => _libVlc != null;
    public string? InitializationError { get; private set; }

    public LibVLC EnsureLibVlc()
    {
        if (_libVlc != null) return _libVlc;

        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            _libVlc = new LibVLC(
                "--no-video-title-show",
                "--network-caching=1500",
                "--live-caching=1500",
                "--http-reconnect");
            return _libVlc;
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            throw;
        }
    }

    public Media CreateMedia(string rawStreamUrl, bool forceLowQuality, string? customUserAgent = null)
    {
        var libVlc = EnsureLibVlc();
        var parsed = StreamHeaderParser.ParsePipeUrl(rawStreamUrl);
        if (!string.IsNullOrWhiteSpace(customUserAgent) && string.IsNullOrWhiteSpace(parsed.UserAgent))
        {
            parsed = parsed with { UserAgent = customUserAgent };
        }

        // Route via local loopback proxy when custom Cookie/Origin/Referer/UA headers are present
        var effectiveUrl = _proxy.RegisterStream(parsed);
        var media = Uri.TryCreate(effectiveUrl, UriKind.Absolute, out var uri) && !uri.IsFile
            ? new Media(libVlc, uri)
            : new Media(libVlc, effectiveUrl, FromType.FromPath);

        if (!string.IsNullOrWhiteSpace(parsed.UserAgent))
            media.AddOption($":http-user-agent={parsed.UserAgent}");
        if (!string.IsNullOrWhiteSpace(parsed.Referer))
            media.AddOption($":http-referrer={parsed.Referer}");
        if (forceLowQuality)
            media.AddOption(":preferred-resolution=480");

        return media;
    }

    public void OpenFloatingPlayer(
        string title,
        string streamUrl,
        AppSettings settings,
        IReadOnlyList<ChannelItem>? relatedChannels = null)
    {
        var maxAllowed = Math.Clamp(settings.MultiFloatingMax, 1, 5);
        while (_floatingWindows.Count >= maxAllowed)
        {
            var oldest = _floatingWindows[0];
            _floatingWindows.RemoveAt(0);
            oldest.Close();
        }

        var win = new Views.FloatingPlayerWindow(this, title, streamUrl, settings, relatedChannels);
        var offset = _floatingWindows.Count * 28;
        win.Left = System.Windows.SystemParameters.WorkArea.Right - win.Width - 24 - offset;
        win.Top = System.Windows.SystemParameters.WorkArea.Bottom - win.Height - 24 - offset;
        win.Closed += (_, _) => _floatingWindows.Remove(win);
        _floatingWindows.Add(win);
        win.Show();
    }

    public void CloseAllFloating()
    {
        foreach (var w in _floatingWindows.ToArray())
        {
            w.Close();
        }
        _floatingWindows.Clear();
    }

    public void Dispose()
    {
        CloseAllFloating();
        _proxy.Dispose();
        _libVlc?.Dispose();
        _libVlc = null;
    }
}
