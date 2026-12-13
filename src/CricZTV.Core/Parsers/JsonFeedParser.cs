using System.Text.Json;
using CricZTV.Core.Models;

namespace CricZTV.Core.Parsers;

/// <summary>
/// Parses CricZ-compatible JSON feeds (config, categories, event_cats, events, channels, highlights, links).
/// Supports both direct JSON objects and the Android APK's nested stringified JSON field pattern.
/// </summary>
public static class JsonFeedParser
{
    public static AppConfig ParseAppConfig(string json, string apiHost)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
            ? doc.RootElement[0]
            : doc.RootElement;

        var cfg = new AppConfig
        {
            ApiHost = apiHost,
            SportsSlug = GetString(root, "sports_slug"),
            RemoteAppVersion = GetInt(root, "app_version", AppConfig.AppVersionCode),
            SupportedVersionsCsv = GetString(root, "app_versions", "7"),
            DownloadUrl = GetString(root, "download_url"),
            TelegramUrl = GetString(root, "telegram_url", AppConfig.DefaultTelegramUrl),
            DownloadTelegramUrl = GetString(root, "download_tg", AppConfig.DefaultTelegramUrl),
            WebUrl = GetString(root, "web_url", AppConfig.DefaultWebUrl),
            MessageBanner = GetString(root, "message_text"),
            MessageUrl = GetString(root, "message_url", AppConfig.DefaultTelegramUrl),
            PlayerText = GetString(root, "player_text", AppConfig.DefaultPlayerWatermark),
            FootballLiveUrl = GetString(root, "foot_live_url"),
            CricketLiveUrl = GetString(root, "cric_live_url"),
            BannerAdImageUrl = GetString(root, "banner_ad"),
            BannerAdActionUrl = GetString(root, "banner_ad_action"),
            IsBackendConnected = true
        };
        return cfg;
    }

    public static List<CategoryItem> ParseCategories(string json)
    {
        var items = new List<CategoryItem>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return items;

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (!TryUnwrapObject(element, out var obj)) continue;
            if (!GetBool(obj, "visible", true) || !GetBool(obj, "status", true)) continue;

            var name = GetString(obj, "name", GetString(obj, "title"));
            if (name.StartsWith("psp_", StringComparison.Ordinal))
                name = name[4..];

            items.Add(new CategoryItem
            {
                Name = name,
                ImageUrl = GetString(obj, "image", GetString(obj, "logo")),
                EndpointOrUrl = GetString(obj, "url", GetString(obj, "slug")),
                SourceType = GetString(obj, "type", "json")
            });
        }
        return items;
    }

    public static Dictionary<string, string> ParseEventCategoryIcons(string json)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return dict;

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                dict[prop.Name.Trim()] = prop.Value.GetString() ?? string.Empty;
            }
        }
        return dict;
    }

    public static List<LiveEventItem> ParseEvents(string json)
    {
        var items = new List<LiveEventItem>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return items;

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (!TryUnwrapObject(element, out var obj)) continue;
            if (!GetBool(obj, "visible", true) || !GetBool(obj, "status", true)) continue;

            items.Add(new LiveEventItem
            {
                Sport = GetString(obj, "sport", GetString(obj, "category")),
                Title = GetString(obj, "title", GetString(obj, "event_name")).Trim(),
                EventLogoUrl = GetString(obj, "event_logo", GetString(obj, "logo")),
                TeamAName = GetString(obj, "teamA", GetString(obj, "team_a")),
                TeamBName = GetString(obj, "teamB", GetString(obj, "team_b")),
                TeamAFlagUrl = GetString(obj, "teamAFlag", GetString(obj, "team_a_flag")),
                TeamBFlagUrl = GetString(obj, "teamBFlag", GetString(obj, "team_b_flag")),
                StreamUrl = GetString(obj, "link", GetString(obj, "url")),
                StartDate = GetString(obj, "date", GetString(obj, "start_date")),
                StartTime = GetString(obj, "time", GetString(obj, "start_time")),
                EndDate = GetNullableString(obj, "end_date"),
                EndTime = GetNullableString(obj, "end_time"),
                HotFlag = GetInt(obj, "hot", -1),
                LinkNames = ParseStringArray(obj, "link_names")
            });
        }
        return items;
    }

    public static List<ChannelItem> ParseChannels(string json, string categoryName = "")
    {
        var items = new List<ChannelItem>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return items;

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (!TryUnwrapObject(element, out var obj)) continue;
            if (!GetBool(obj, "visible", true) || !GetBool(obj, "status", true)) continue;

            items.Add(new ChannelItem
            {
                Name = GetString(obj, "name", GetString(obj, "title")),
                LogoUrl = GetString(obj, "image", GetString(obj, "logo")),
                StreamUrl = GetString(obj, "link", GetString(obj, "url")),
                CategoryName = categoryName,
                GroupTitle = GetString(obj, "group", "All"),
                LinkNames = ParseStringArray(obj, "link_names")
            });
        }
        return items;
    }

    public static List<HighlightItem> ParseHighlights(string json)
    {
        var items = new List<HighlightItem>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return items;

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (!TryUnwrapObject(element, out var obj)) continue;
            if (!GetBool(obj, "visible", true) || !GetBool(obj, "status", true)) continue;

            items.Add(new HighlightItem
            {
                Sport = GetString(obj, "sport", GetString(obj, "category")),
                Title = GetString(obj, "title", GetString(obj, "event_name")).Trim(),
                EventLogoUrl = GetString(obj, "event_logo", GetString(obj, "logo")),
                TeamAName = GetString(obj, "teamA", GetString(obj, "team_a")),
                TeamBName = GetString(obj, "teamB", GetString(obj, "team_b")),
                TeamAFlagUrl = GetString(obj, "teamAFlag", GetString(obj, "team_a_flag")),
                TeamBFlagUrl = GetString(obj, "teamBFlag", GetString(obj, "team_b_flag")),
                StreamUrl = GetString(obj, "link", GetString(obj, "url")),
                Date = GetString(obj, "date"),
                LinkNames = ParseStringArray(obj, "link_names")
            });
        }
        return items;
    }

    public static List<StreamLinkItem> ParseStreamLinks(string json)
    {
        var items = new List<StreamLinkItem>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return items;

        var idx = 1;
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (!TryUnwrapObject(element, out var obj)) continue;
            if (!GetBool(obj, "visible", true)) continue;

            items.Add(new StreamLinkItem
            {
                Label = GetString(obj, "name", $"Link {idx}"),
                Url = GetString(obj, "link", GetString(obj, "url")).Replace("\\", "").Replace("]", "").Replace("\"", ""),
                UserAgent = GetNullableString(obj, "user_agent"),
                DrmLicense = GetNullableString(obj, "drm_license"),
                DrmType = GetInt(obj, "drm_type", 0),
                UseHeaders = GetBool(obj, "use_headers", false)
            });
            idx++;
        }
        return items;
    }

    private static bool TryUnwrapObject(JsonElement element, out JsonElement obj)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            // Check if it wraps a JSON string inside a single field like "data"/"cat"/"event"/"channel"
            foreach (var key in new[] { "data", "cat", "event", "channel", "highlight", "item" })
            {
                if (element.TryGetProperty(key, out var inner) && inner.ValueKind == JsonValueKind.String)
                {
                    var raw = inner.GetString();
                    if (!string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('{'))
                    {
                        using var subDoc = JsonDocument.Parse(raw);
                        obj = subDoc.RootElement.Clone();
                        return true;
                    }
                }
            }
            obj = element;
            return true;
        }
        obj = default;
        return false;
    }

    private static List<string> ParseStringArray(JsonElement obj, string propName)
    {
        var list = new List<string>();
        if (obj.TryGetProperty(propName, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                var val = el.ToString();
                if (!string.IsNullOrWhiteSpace(val)) list.Add(val);
            }
        }
        return list;
    }

    private static string GetString(JsonElement obj, string propName, string fallback = "")
    {
        if (obj.TryGetProperty(propName, out var val))
        {
            return val.ValueKind switch
            {
                JsonValueKind.String => val.GetString() ?? fallback,
                JsonValueKind.Number => val.GetRawText(),
                _ => fallback
            };
        }
        return fallback;
    }

    private static string? GetNullableString(JsonElement obj, string propName)
    {
        if (obj.TryGetProperty(propName, out var val) && val.ValueKind == JsonValueKind.String)
        {
            var s = val.GetString();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        return null;
    }

    private static int GetInt(JsonElement obj, string propName, int fallback)
    {
        if (obj.TryGetProperty(propName, out var val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var n)) return n;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out var parsed)) return parsed;
        }
        return fallback;
    }

    private static bool GetBool(JsonElement obj, string propName, bool fallback)
    {
        if (obj.TryGetProperty(propName, out var val))
        {
            if (val.ValueKind == JsonValueKind.True) return true;
            if (val.ValueKind == JsonValueKind.False) return false;
            if (val.ValueKind == JsonValueKind.String && bool.TryParse(val.GetString(), out var b)) return b;
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var n)) return n != 0;
        }
        return fallback;
    }
}
