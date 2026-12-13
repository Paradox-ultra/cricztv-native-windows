using System.Text.Json;
using CricZTV.Core.Models;

namespace CricZTV.Core.Parsers;

/// <summary>
/// Parses CricZ-compatible JSON feeds (app.txt, categories.txt, event_cats.txt, events.txt, channels/*.txt, highlights.txt, pro/*.txt).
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

        var telegramUrl = GetString(root, "telegram_url", AppConfig.DefaultTelegramUrl);
        var message = GetString(root, "message", GetString(root, "message_text"));

        var cfg = new AppConfig
        {
            ApiHost = apiHost,
            SportsSlug = GetString(root, "sports_slug"),
            RemoteAppVersion = GetInt(root, "app_version", AppConfig.AppVersionCode),
            SupportedVersionsCsv = GetString(root, "app_versions", "7"),
            DownloadUrl = GetString(root, "download_url"),
            TelegramUrl = telegramUrl,
            DownloadTelegramUrl = GetString(root, "download_tg", telegramUrl),
            WebUrl = GetString(root, "web_url", AppConfig.DefaultWebUrl),
            MessageBanner = message,
            MessageUrl = GetString(root, "message_url", telegramUrl),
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

            var name = GetString(obj, "name", GetString(obj, "title")).Trim();
            if (name.StartsWith("psp_", StringComparison.Ordinal))
                name = name[4..];

            items.Add(new CategoryItem
            {
                Name = name,
                ImageUrl = GetString(obj, "logo", GetString(obj, "image")),
                EndpointOrUrl = GetString(obj, "api", GetString(obj, "url", GetString(obj, "slug"))),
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
                Sport = GetString(obj, "category", GetString(obj, "sport")).Trim(),
                Title = GetString(obj, "eventName", GetString(obj, "event_name", GetString(obj, "title"))).Trim(),
                EventLogoUrl = GetString(obj, "eventLogo", GetString(obj, "event_logo", GetString(obj, "logo"))),
                TeamAName = GetString(obj, "teamAName", GetString(obj, "teamA", GetString(obj, "team_a"))).Trim(),
                TeamBName = GetString(obj, "teamBName", GetString(obj, "teamB", GetString(obj, "team_b"))).Trim(),
                TeamAFlagUrl = GetString(obj, "teamAFlag", GetString(obj, "team_a_flag")),
                TeamBFlagUrl = GetString(obj, "teamBFlag", GetString(obj, "team_b_flag")),
                StreamUrl = GetString(obj, "link", GetString(obj, "url")),
                LinksEndpoint = GetString(obj, "links"),
                StartDate = GetString(obj, "date", GetString(obj, "start_date")),
                StartTime = GetString(obj, "time", GetString(obj, "start_time")),
                EndDate = GetNullableString(obj, "end_date"),
                EndTime = GetNullableString(obj, "end_time"),
                HotFlag = GetInt(obj, "priority", GetInt(obj, "hot", -1)),
                LinkNames = ParseLinkNamesArray(obj, "link_names")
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

            var ch = new ChannelItem
            {
                Name = GetString(obj, "name", GetString(obj, "title")).Trim(),
                LogoUrl = GetString(obj, "logo", GetString(obj, "image")),
                StreamUrl = GetString(obj, "link", GetString(obj, "url")),
                LinksEndpoint = GetString(obj, "links"),
                IsPlaylist = GetBool(obj, "is_playlist", false),
                CategoryName = categoryName,
                GroupTitle = GetString(obj, "group", string.IsNullOrWhiteSpace(categoryName) ? "All" : categoryName),
                LinkNames = ParseLinkNamesArray(obj, "link_names")
            };

            if (obj.TryGetProperty("links", out var linksProp) && linksProp.ValueKind == JsonValueKind.Array)
            {
                ch.LinkObjects = ParseStreamLinksElement(linksProp);
                if (string.IsNullOrWhiteSpace(ch.StreamUrl) && ch.LinkObjects.Count > 0)
                    ch.StreamUrl = ch.LinkObjects[0].Url;
                if (ch.LinkNames.Count == 0)
                    ch.LinkNames = ch.LinkObjects.Select(l => l.DisplayLabel).ToList();
            }

            items.Add(ch);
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
                Sport = GetString(obj, "category", GetString(obj, "sport")).Trim(),
                Title = GetString(obj, "eventName", GetString(obj, "event_name", GetString(obj, "title"))).Trim(),
                EventLogoUrl = GetString(obj, "eventLogo", GetString(obj, "event_logo", GetString(obj, "logo"))),
                TeamAName = GetString(obj, "teamAName", GetString(obj, "teamA", GetString(obj, "team_a"))).Trim(),
                TeamBName = GetString(obj, "teamBName", GetString(obj, "teamB", GetString(obj, "team_b"))).Trim(),
                TeamAFlagUrl = GetString(obj, "teamAFlag", GetString(obj, "team_a_flag")),
                TeamBFlagUrl = GetString(obj, "teamBFlag", GetString(obj, "team_b_flag")),
                StreamUrl = GetString(obj, "link", GetString(obj, "url")),
                LinksEndpoint = GetString(obj, "links"),
                Date = GetString(obj, "date"),
                Time = GetString(obj, "time"),
                LinkNames = ParseLinkNamesArray(obj, "link_names")
            });
        }
        return items;
    }

    public static List<StreamLinkItem> ParseStreamLinks(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return new List<StreamLinkItem>();
        return ParseStreamLinksElement(doc.RootElement);
    }

    private static List<StreamLinkItem> ParseStreamLinksElement(JsonElement array)
    {
        var items = new List<StreamLinkItem>();
        var idx = 1;
        foreach (var element in array.EnumerateArray())
        {
            if (!TryUnwrapObject(element, out var obj)) continue;
            if (!GetBool(obj, "visible", true)) continue;

            var url = GetString(obj, "link", GetString(obj, "url"))
                .Replace("\\/", "/")
                .Replace("\"", string.Empty);

            var license = GetNullableString(obj, "api") ?? GetNullableString(obj, "drm_license");
            var drmType = GetInt(obj, "scheme", GetInt(obj, "drm_type", 0));

            items.Add(new StreamLinkItem
            {
                Label = GetString(obj, "name", $"Link {idx}").Trim(),
                Url = url,
                UserAgent = GetNullableString(obj, "user_agent"),
                DrmLicense = license,
                DrmType = drmType,
                TokenApi = GetNullableString(obj, "tokenApi"),
                LinkTag = GetString(obj, "linkTag"),
                ColorHex = GetString(obj, "colorHex", "#08C7D6"),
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
            foreach (var key in new[] { "data", "cat", "event", "channel", "highlight", "item" })
            {
                if (element.TryGetProperty(key, out var inner))
                {
                    if (inner.ValueKind == JsonValueKind.String)
                    {
                        var raw = inner.GetString();
                        if (!string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('{'))
                        {
                            using var subDoc = JsonDocument.Parse(raw);
                            obj = subDoc.RootElement.Clone();
                            return true;
                        }
                    }
                    else if (inner.ValueKind == JsonValueKind.Object)
                    {
                        obj = inner;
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

    private static List<string> ParseLinkNamesArray(JsonElement obj, string propName)
    {
        var list = new List<string>();
        if (!obj.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var val = el.GetString();
                if (!string.IsNullOrWhiteSpace(val)) list.Add(val.Trim());
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                var name = GetString(el, "name", GetString(el, "title")).Trim();
                var tag = GetString(el, "tag").Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(string.IsNullOrWhiteSpace(tag) ? name : $"{name} [{tag}]");
                }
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
