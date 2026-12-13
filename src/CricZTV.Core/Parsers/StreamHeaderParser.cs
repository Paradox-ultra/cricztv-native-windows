using System.Text;

namespace CricZTV.Core.Parsers;

public sealed record ParsedStreamUrl(
    string BaseUrl,
    string? UserAgent,
    string? Cookie,
    string? Referer,
    string? Origin,
    IReadOnlyDictionary<string, string> ExtraHeaders);

/// <summary>
/// Parses and builds CricZ TV pipe-delimited stream header URLs (mirroring cc.a.g, cc.a.u, cc.a.i, cc.a.C).
/// </summary>
public static class StreamHeaderParser
{
    public static readonly IReadOnlyDictionary<string, string> UserAgentPresets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Default"] = string.Empty,
        ["Chrome(PC)"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
        ["IE(PC)"] = "Mozilla/5.0 (Windows NT 10.0; WOW64; Trident/7.0; rv:11.0) like Gecko",
        ["Firefox(PC)"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:133.0) Gecko/20100101 Firefox/133.0",
        ["Chrome(Android)"] = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36",
        ["Dalvik"] = "Dalvik/2.1.0 (Linux; U; Android 14; CricZTV Build/UP1A)",
        ["VLC"] = "VLC/3.0.21 LibVLC/3.0.21",
        ["Custom"] = string.Empty
    };

    public static ParsedStreamUrl ParsePipeUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return new ParsedStreamUrl(string.Empty, null, null, null, null, new Dictionary<string, string>());
        }

        var trimmed = rawUrl.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            return new ParsedStreamUrl(trimmed, null, null, null, null, new Dictionary<string, string>());
        }

        var baseUrl = trimmed[..pipeIdx].Trim();
        var query = trimmed[(pipeIdx + 1)..];
        string? ua = null;
        string? cookie = null;
        string? referer = null;
        string? origin = null;
        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eqIdx = pair.IndexOf('=');
            if (eqIdx <= 0) continue;

            var key = Uri.UnescapeDataString(pair[..eqIdx].Trim());
            var val = pair[(eqIdx + 1)..].Trim();
            if (val.Contains('%'))
            {
                try { val = Uri.UnescapeDataString(val); } catch { /* keep raw if invalid % escape */ }
            }

            switch (key.ToLowerInvariant())
            {
                case "user-agent":
                case "useragent":
                    ua = val;
                    break;
                case "cookie":
                    cookie = val;
                    break;
                case "referer":
                case "referrer":
                    referer = val;
                    break;
                case "origin":
                    origin = val;
                    break;
                default:
                    extra[key] = val;
                    break;
            }
        }

        return new ParsedStreamUrl(baseUrl, ua, cookie, referer, origin, extra);
    }

    public static string BuildPipeUrl(string baseUrl, string? userAgent, string? cookie, string? referer, string? origin)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return string.Empty;

        var cleanBase = baseUrl.Split('|')[0].Trim();
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(cookie)) parts.Add($"cookie={cookie.Trim()}");
        if (!string.IsNullOrWhiteSpace(origin)) parts.Add($"origin={origin.Trim()}");
        if (!string.IsNullOrWhiteSpace(referer)) parts.Add($"referer={referer.Trim()}");
        if (!string.IsNullOrWhiteSpace(userAgent)) parts.Add($"user-agent={userAgent.Trim()}");

        return parts.Count == 0
            ? cleanBase
            : $"{cleanBase}|{string.Join('&', parts)}";
    }

    public static string? DetectMimeHint(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var lower = url.ToLowerInvariant();
        if (lower.Contains(".m3u8") || lower.Contains("=m3u8")) return "application/x-mpegURL";
        if (lower.Contains(".mpd")) return "application/dash+xml";
        if (lower.Contains(".ts") || lower.Contains("=ts")) return "video/mp2t";
        return null;
    }

    public static string BuildClearKeyJson(string kid, string key)
    {
        var cleanKid = kid.Trim().Replace("\n", "").Replace("\r", "");
        var cleanKey = key.Trim().Replace("\n", "").Replace("\r", "");
        return $"{{\"kty\":\"oct\",\"k\":\"{cleanKey}\",\"kid\":\"{cleanKid}\"}}";
    }
}
