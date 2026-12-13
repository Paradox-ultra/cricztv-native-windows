using System.Text.Json;
using CricZTV.Core.Models;
using CricZTV.Core.Parsers;

namespace CricZTV.Core.Services;

/// <summary>
/// Xtream Codes IPTV API client supporting player_api.php (live categories + live streams) with M3U fallback.
/// </summary>
public sealed class XtreamClient
{
    private readonly FeedClient _feedClient;

    public XtreamClient(FeedClient feedClient)
    {
        _feedClient = feedClient;
    }

    public static string NormalizeBaseUrl(string serverUrl)
    {
        var trimmed = serverUrl.Trim().TrimEnd('/');
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "http://" + trimmed;
        }
        return trimmed;
    }

    public static string BuildApiUrl(string serverUrl, string username, string password, string action)
    {
        var baseUrl = NormalizeBaseUrl(serverUrl);
        var u = Uri.EscapeDataString(username.Trim());
        var p = Uri.EscapeDataString(password.Trim());
        return $"{baseUrl}/player_api.php?username={u}&password={p}&action={Uri.EscapeDataString(action)}";
    }

    public static string BuildM3uFallbackUrl(string serverUrl, string username, string password)
    {
        var baseUrl = NormalizeBaseUrl(serverUrl);
        var u = Uri.EscapeDataString(username.Trim());
        var p = Uri.EscapeDataString(password.Trim());
        return $"{baseUrl}/get.php?username={u}&password={p}&type=m3u_plus&output=ts";
    }

    public async Task<FeedResult<M3uParseResult>> FetchLiveChannelsAsync(
        PlaylistEntry playlist,
        CancellationToken ct = default)
    {
        var baseUrl = NormalizeBaseUrl(playlist.UrlOrPath);
        var catUrl = BuildApiUrl(baseUrl, playlist.Username, playlist.Password, "get_live_categories");
        var streamUrl = BuildApiUrl(baseUrl, playlist.Username, playlist.Password, "get_live_streams");

        var catResp = await _feedClient.GetTextAsync(catUrl, ct).ConfigureAwait(false);
        var catMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (catResp.IsSuccess && !string.IsNullOrWhiteSpace(catResp.Data))
        {
            try
            {
                using var doc = JsonDocument.Parse(catResp.Data);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var id = el.TryGetProperty("category_id", out var idEl) ? idEl.ToString() : string.Empty;
                        var name = el.TryGetProperty("category_name", out var nEl) ? nEl.GetString() ?? "Live" : "Live";
                        if (!string.IsNullOrWhiteSpace(id)) catMap[id] = name;
                    }
                }
            }
            catch (JsonException) { /* fallback below */ }
        }

        var streamsResp = await _feedClient.GetTextAsync(streamUrl, ct).ConfigureAwait(false);
        if (streamsResp.IsSuccess && !string.IsNullOrWhiteSpace(streamsResp.Data))
        {
            try
            {
                using var doc = JsonDocument.Parse(streamsResp.Data);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var channels = new List<ChannelItem>();
                    var groups = new List<string>();
                    var seenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var u = Uri.EscapeDataString(playlist.Username.Trim());
                    var p = Uri.EscapeDataString(playlist.Password.Trim());

                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var name = el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "Channel" : "Channel";
                        var icon = el.TryGetProperty("stream_icon", out var iEl) ? iEl.GetString() ?? string.Empty : string.Empty;
                        var streamId = el.TryGetProperty("stream_id", out var sEl) ? sEl.ToString() : string.Empty;
                        var catId = el.TryGetProperty("category_id", out var cEl) ? cEl.ToString() : string.Empty;
                        if (string.IsNullOrWhiteSpace(streamId)) continue;

                        var group = catMap.TryGetValue(catId, out var grp) ? grp : "Live";
                        if (seenGroups.Add(group)) groups.Add(group);

                        channels.Add(new ChannelItem
                        {
                            Name = name,
                            LogoUrl = icon,
                            StreamUrl = $"{baseUrl}/live/{u}/{p}/{streamId}.ts",
                            CategoryName = playlist.Title,
                            GroupTitle = group
                        });
                    }
                    return FeedResult<M3uParseResult>.Ok(new M3uParseResult(channels, groups));
                }
            }
            catch (JsonException) { /* try M3U fallback */ }
        }

        // Fallback to get.php?type=m3u_plus
        var m3uUrl = BuildM3uFallbackUrl(baseUrl, playlist.Username, playlist.Password);
        var m3uResp = await _feedClient.GetTextAsync(m3uUrl, ct).ConfigureAwait(false);
        if (!m3uResp.IsSuccess || string.IsNullOrWhiteSpace(m3uResp.Data))
        {
            return FeedResult<M3uParseResult>.Fail(
                streamsResp.ErrorMessage ?? m3uResp.ErrorMessage ?? "Failed to load Xtream Codes playlist.",
                streamsResp.StatusCode ?? m3uResp.StatusCode);
        }

        return FeedResult<M3uParseResult>.Ok(M3uParser.Parse(m3uResp.Data, playlist.Title));
    }
}
