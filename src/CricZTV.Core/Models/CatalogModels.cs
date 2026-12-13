namespace CricZTV.Core.Models;

/// <summary>
/// Category card model mirroring wb.b from the Android APK.
/// </summary>
public sealed class CategoryItem
{
    public string Name { get; set; } = string.Empty;
    public string ImageUrl { get; set; } = string.Empty;
    public string EndpointOrUrl { get; set; } = string.Empty;
    public string SourceType { get; set; } = "m3u";
}

/// <summary>
/// Channel card model mirroring wb.c from the Android APK.
/// </summary>
public sealed class ChannelItem
{
    public string Name { get; set; } = string.Empty;
    public string LogoUrl { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public string LinksEndpoint { get; set; } = string.Empty;
    public bool IsPlaylist { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string GroupTitle { get; set; } = "All";
    public List<string> LinkNames { get; set; } = new();
    public List<StreamLinkItem> LinkObjects { get; set; } = new();
    public bool IsFavorite { get; set; }
}

/// <summary>
/// Sport badge summary chip model mirroring wb.d in the Live Events header strip.
/// </summary>
public sealed class SportBadgeItem
{
    public string SportName { get; set; } = "All";
    public string IconUrl { get; set; } = string.Empty;
    public int TotalCount { get; set; }
    public int LiveCount { get; set; }
    public int UpcomingCount { get; set; }
    public int FinishedCount { get; set; }
}

/// <summary>
/// Highlight card model mirroring wb.f in fragment_highlights.
/// </summary>
public sealed class HighlightItem
{
    public string Sport { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string EventLogoUrl { get; set; } = string.Empty;
    public string TeamAName { get; set; } = string.Empty;
    public string TeamBName { get; set; } = string.Empty;
    public string TeamAFlagUrl { get; set; } = string.Empty;
    public string TeamBFlagUrl { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public string LinksEndpoint { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Time { get; set; } = string.Empty;
    public List<string> LinkNames { get; set; } = new();

    public string MatchSummary => string.IsNullOrWhiteSpace(TeamAName)
        ? Title
        : string.IsNullOrWhiteSpace(TeamBName)
            ? $"{Title} • {TeamAName}"
            : $"{Title} • {TeamAName} vs {TeamBName}";
}

/// <summary>
/// Individual stream link option model mirroring wb.g.
/// </summary>
public sealed class StreamLinkItem
{
    public string Label { get; set; } = "Server 1";
    public string Url { get; set; } = string.Empty;
    public string? UserAgent { get; set; }
    public string? Cookie { get; set; }
    public string? Referer { get; set; }
    public string? Origin { get; set; }
    public int DrmType { get; set; } // 0 = ClearKey, 1 = Widevine, 2 = PlayReady
    public string? DrmLicense { get; set; }
    public string? TokenApi { get; set; }
    public string LinkTag { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#08C7D6";
    public bool UseHeaders { get; set; }

    public string DisplayLabel => string.IsNullOrWhiteSpace(LinkTag)
        ? Label
        : $"{Label} [{LinkTag}]";

    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Saved IPTV playlist entry mirroring wb.i.
/// </summary>
public sealed class PlaylistEntry
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string UrlOrPath { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool IsXtream => !string.IsNullOrWhiteSpace(Username) || !string.IsNullOrWhiteSpace(Password);
    public bool IsLocalFile => !string.IsNullOrWhiteSpace(UrlOrPath) &&
                               !UrlOrPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                               !UrlOrPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
