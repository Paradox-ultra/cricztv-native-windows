namespace CricZTV.Core.Models;

/// <summary>
/// Remote and local application configuration mirroring wb.a and res/xml/remote_config_defaults.xml.
/// </summary>
public sealed class AppConfig
{
    public const string DefaultApiHost = "https://hshshebegge.store/";
    public const string DefaultTelegramUrl = "https://t.me/abbasitvteam";
    public const string DefaultWebUrl = "https://cricztv.live";
    public const string DefaultPlayerWatermark = "GetApp_cricztv.com";
    public const string AppVersionName = "7.0";
    public const int AppVersionCode = 7;

    public string ApiHost { get; set; } = DefaultApiHost;
    public string SportsSlug { get; set; } = string.Empty;
    public int RemoteAppVersion { get; set; } = AppVersionCode;
    public string SupportedVersionsCsv { get; set; } = "7";
    public string DownloadUrl { get; set; } = string.Empty;
    public string TelegramUrl { get; set; } = DefaultTelegramUrl;
    public string DownloadTelegramUrl { get; set; } = DefaultTelegramUrl;
    public string WebUrl { get; set; } = DefaultWebUrl;
    public string MessageBanner { get; set; } = string.Empty;
    public string MessageUrl { get; set; } = DefaultTelegramUrl;
    public string PlayerText { get; set; } = DefaultPlayerWatermark;
    public string FootballLiveUrl { get; set; } = string.Empty;
    public string CricketLiveUrl { get; set; } = string.Empty;
    public string BannerAdImageUrl { get; set; } = string.Empty;
    public string BannerAdActionUrl { get; set; } = string.Empty;
    public bool IsBackendConnected { get; set; }
    public string? BackendStatusMessage { get; set; }
}
