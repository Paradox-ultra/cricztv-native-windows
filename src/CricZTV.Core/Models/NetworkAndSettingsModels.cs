namespace CricZTV.Core.Models;

public enum VideoResizeMode
{
    Fill,
    Fit,
    Crop
}

/// <summary>
/// Network Stream form input and saved history record mirroring fragment_ns and ns_data table.
/// </summary>
public sealed class NetworkStreamRequest
{
    public long Id { get; set; }
    public string Title { get; set; } = "Network Stream";
    public string StreamUrl { get; set; } = string.Empty;
    public string Cookie { get; set; } = string.Empty;
    public string Referer { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string UserAgent { get; set; } = string.Empty;
    public string UserAgentPreset { get; set; } = "Default";
    public int DrmType { get; set; } // 0 = ClearKey, 1 = Widevine, 2 = PlayReady
    public string DrmLicense { get; set; } = string.Empty;
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Persistent desktop settings mirroring Android SharedPreferences keys.
/// </summary>
public sealed class AppSettings
{
    public string ApiHost { get; set; } = AppConfig.DefaultApiHost;
    public bool ForceLowQuality { get; set; }
    public bool FloatingPlayerEnabled { get; set; }
    public int MultiFloatingMax { get; set; } = 1; // 1 = single, 2..5 = multi-floating
    public bool TvNavigationMode { get; set; }
    public int Volume { get; set; } = 100;
    public VideoResizeMode ResizeMode { get; set; } = VideoResizeMode.Fit;
    public string? CustomFeedUrl { get; set; }
}
