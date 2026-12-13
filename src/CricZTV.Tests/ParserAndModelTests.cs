using CricZTV.Core.Models;
using CricZTV.Core.Parsers;

namespace CricZTV.Tests;

public class ParserAndModelTests
{
    [Fact]
    public void StreamHeaderParser_ParsesPipeHeadersIncludingEqualsInCookie()
    {
        var raw = "https://cdn.example.com/live/master.m3u8|cookie=session=abc123==;path=/&referer=https://site.example/&origin=https://site.example&user-agent=CustomUA/1.0";
        var parsed = StreamHeaderParser.ParsePipeUrl(raw);

        Assert.Equal("https://cdn.example.com/live/master.m3u8", parsed.BaseUrl);
        Assert.Equal("session=abc123==;path=/", parsed.Cookie);
        Assert.Equal("https://site.example/", parsed.Referer);
        Assert.Equal("https://site.example", parsed.Origin);
        Assert.Equal("CustomUA/1.0", parsed.UserAgent);
    }

    [Fact]
    public void StreamHeaderParser_BuildPipeUrlRoundTrip()
    {
        var built = StreamHeaderParser.BuildPipeUrl("https://stream.test/a.m3u8", "VLC/3.0", "c=1", "https://ref.test", "https://org.test");
        var parsed = StreamHeaderParser.ParsePipeUrl(built);

        Assert.Equal("https://stream.test/a.m3u8", parsed.BaseUrl);
        Assert.Equal("VLC/3.0", parsed.UserAgent);
        Assert.Equal("c=1", parsed.Cookie);
        Assert.Equal("https://ref.test", parsed.Referer);
        Assert.Equal("https://org.test", parsed.Origin);
    }

    [Fact]
    public void StreamHeaderParser_BuildPipeUrlPreservesEmbeddedHeadersWhenFormInputsBlank()
    {
        var raw = "https://cdn.example.com/index.m3u8?|Cookie=tok=1&Referer=https://ref.site/&User-Agent=CustomUA/2.0";
        var built = StreamHeaderParser.BuildPipeUrl(raw, null, null, null, null);
        var parsed = StreamHeaderParser.ParsePipeUrl(built);

        Assert.Equal("https://cdn.example.com/index.m3u8", parsed.BaseUrl);
        Assert.Equal("tok=1", parsed.Cookie);
        Assert.Equal("https://ref.site/", parsed.Referer);
        Assert.Equal("CustomUA/2.0", parsed.UserAgent);
    }

    [Theory]
    [InlineData("https://host/stream.m3u8", "application/x-mpegURL")]
    [InlineData("https://host/manifest.mpd", "application/dash+xml")]
    [InlineData("https://host/live/123.ts", "video/mp2t")]
    [InlineData("https://host/live/video.mp4", null)]
    public void StreamHeaderParser_DetectsMimeHints(string url, string? expected)
    {
        Assert.Equal(expected, StreamHeaderParser.DetectMimeHint(url));
    }

    [Fact]
    public void M3uParser_ParsesChannelsGroupsAndVlcOpts()
    {
        const string m3u = """
            #EXTM3U
            #EXTINF:-1 tvg-logo="https://img/a.png" group-title="Sports",Cricket HD
            #EXTVLCOPT:http-user-agent=TestAgent/2.0
            #EXTVLCOPT:http-referrer=https://ref.example
            https://example.com/cricket.m3u8
            #EXTINF:-1 tvg-logo="https://img/b.png",News One
            #EXTGRP:News
            https://example.com/news.ts
            """;

        var result = M3uParser.Parse(m3u, "SportsPack");
        Assert.Equal(2, result.Channels.Count);
        Assert.Equal(2, result.Groups.Count);
        Assert.Contains("Sports", result.Groups);
        Assert.Contains("News", result.Groups);

        var ch1 = result.Channels[0];
        Assert.Equal("Cricket HD", ch1.Name);
        Assert.Equal("Sports", ch1.GroupTitle);
        Assert.Equal("https://img/a.png", ch1.LogoUrl);
        var ch1Parsed = StreamHeaderParser.ParsePipeUrl(ch1.StreamUrl);
        Assert.Equal("https://example.com/cricket.m3u8", ch1Parsed.BaseUrl);
        Assert.Equal("TestAgent/2.0", ch1Parsed.UserAgent);
        Assert.Equal("https://ref.example", ch1Parsed.Referer);

        var ch2 = result.Channels[1];
        Assert.Equal("News One", ch2.Name);
        Assert.Equal("News", ch2.GroupTitle);
    }

    [Fact]
    public void JsonFeedParser_ParsesCategoriesAndUnwrapsNestedJsonStrings()
    {
        const string json = """
            [
              { "cat": "{\"name\":\"psp_Cricket\",\"image\":\"https://img/cric.png\",\"url\":\"https://feed/cric.m3u\",\"visible\":true}" },
              { "name": "Hidden", "image": "x", "url": "y", "visible": false }
            ]
            """;

        var cats = JsonFeedParser.ParseCategories(json);
        Assert.Single(cats);
        Assert.Equal("Cricket", cats[0].Name);
        Assert.Equal("https://img/cric.png", cats[0].ImageUrl);
    }

    [Fact]
    public void LiveEventItem_LifecycleAndFormattingWork()
    {
        var utc = TimeSpan.Zero;
        var now = new DateTimeOffset(2026, 12, 13, 15, 0, 0, utc);

        var liveEvent = new LiveEventItem
        {
            StartDate = "13/12/2026",
            StartTime = "14:00:00",
            EndDate = "13/12/2026",
            EndTime = "18:00:00"
        };
        Assert.Equal(EventLifecycleStatus.Live, liveEvent.ComputeStatus(now, utc));
        Assert.Equal("01:00:00", liveEvent.FormatStatusText(now, utc));

        var upcomingEvent = new LiveEventItem
        {
            StartDate = "13/12/2026",
            StartTime = "17:30:00"
        };
        Assert.Equal(EventLifecycleStatus.Upcoming, upcomingEvent.ComputeStatus(now, utc));
        Assert.Equal("Starts in 2 hours", upcomingEvent.FormatStatusText(now, utc));

        var finishedEvent = new LiveEventItem
        {
            StartDate = "13/12/2026",
            StartTime = "10:00:00",
            EndDate = "13/12/2026",
            EndTime = "13:00:00"
        };
        Assert.Equal(EventLifecycleStatus.Finished, finishedEvent.ComputeStatus(now, utc));
        Assert.Equal("Event Finished", finishedEvent.FormatStatusText(now, utc));

        var istZone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
        var (localDate, localTime) = liveEvent.FormatLocalStart(istZone, utc);
        Assert.Equal("13/12/2026", localDate);
        Assert.Equal("07:30 PM", localTime);
    }

    [Fact]
    public void CricZPayloadCrypto_RoundTripAndPlaintextSkipWork()
    {
        const string sampleJson = "[{\"id\":1,\"sports_slug\":\"channels/test.txt\",\"message\":\"Hello CricZ\"}]";
        var encoded = CricZPayloadCrypto.EncryptEnvelope(sampleJson);
        Assert.DoesNotContain("sports_slug", encoded, StringComparison.Ordinal);

        Assert.True(CricZPayloadCrypto.TryDecryptEnvelope(encoded, out var decoded));
        Assert.Equal(sampleJson, decoded);

        Assert.False(CricZPayloadCrypto.TryDecryptEnvelope(sampleJson, out _));
        Assert.False(CricZPayloadCrypto.TryDecryptEnvelope("#EXTM3U\n#EXTINF:-1,Ch\nhttps://a.m3u8", out _));
    }

    [Fact]
    public void StreamHeaderParser_TrimsTrailingQuestionMarkBeforePipe()
    {
        var raw = "https://cdn.example.com/index.mpd?|Cookie=hdntl=123&User-Agent=CustomPlayer/1.0";
        var parsed = StreamHeaderParser.ParsePipeUrl(raw);
        Assert.Equal("https://cdn.example.com/index.mpd", parsed.BaseUrl);
        Assert.Equal("hdntl=123", parsed.Cookie);
        Assert.Equal("CustomPlayer/1.0", parsed.UserAgent);
    }

    [Fact]
    public void JsonFeedParser_ParsesLiveBackendSchemas()
    {
        const string appJson = """
            [{"id":1,"telegram_url":"https://t.me/cricztvapp","web_url":"https://cricztv.site","message":"Update v7.4","sports_slug":"channels/sports.txt","app_version":11}]
            """;
        var cfg = JsonFeedParser.ParseAppConfig(appJson, AppConfig.DefaultApiHost);
        Assert.Equal("channels/sports.txt", cfg.SportsSlug);
        Assert.Equal("Update v7.4", cfg.MessageBanner);
        Assert.Equal("https://t.me/cricztvapp", cfg.TelegramUrl);

        const string catJson = """
            [{"cat":"{\"visible\":false,\"name\":\"SPORTS\",\"logo\":\"x\",\"type\":\"custom\",\"api\":\"channels/s.txt\"}"},
             {"cat":"{\"visible\":true,\"name\":\"LIVE SD\",\"logo\":\"https://img/sd.png\",\"type\":\"m3u\",\"api\":\"https://cdn/list.m3u\"}"}]
            """;
        var cats = JsonFeedParser.ParseCategories(catJson);
        Assert.Single(cats);
        Assert.Equal("LIVE SD", cats[0].Name);
        Assert.Equal("https://cdn/list.m3u", cats[0].EndpointOrUrl);
        Assert.Equal("m3u", cats[0].SourceType);

        const string evJson = """
            [{"event":"{\"category\":\"Cricket\",\"eventName\":\"ODI\",\"eventLogo\":\"https://l\",\"teamAName\":\"IND\",\"teamBName\":\"SL\",\"links\":\"pro/ind.txt\",\"time\":\"08:30:00\",\"date\":\"13/12/2026\",\"visible\":true,\"priority\":1,\"link_names\":[{\"name\":\"WILLOW\",\"tag\":\"FHD\",\"colorCode\":\"#08C7D6\"}]}"}]
            """;
        var events = JsonFeedParser.ParseEvents(evJson);
        Assert.Single(events);
        Assert.Equal("Cricket", events[0].Sport);
        Assert.Equal("ODI", events[0].Title);
        Assert.Equal("IND", events[0].TeamAName);
        Assert.Equal("SL", events[0].TeamBName);
        Assert.Equal("pro/ind.txt", events[0].LinksEndpoint);
        Assert.True(events[0].IsHot);
        Assert.Equal(new[] { "WILLOW [FHD]" }, events[0].LinkNames);

        const string chJson = """
            [{"channel":"{\"name\":\"TNT Sports\",\"logo\":\"https://l\",\"visible\":true,\"links\":\"pro/tnt.txt\",\"is_playlist\":false}"}]
            """;
        var channels = JsonFeedParser.ParseChannels(chJson, "Sports");
        Assert.Single(channels);
        Assert.Equal("TNT Sports", channels[0].Name);
        Assert.Equal("pro/tnt.txt", channels[0].LinksEndpoint);
        Assert.False(channels[0].IsPlaylist);

        const string linksJson = """
            [{"name":"Server 1","link":"https:\/\/cdn.test\/live.m3u8|user-agent=TestUA","scheme":0,"api":"kid:key","linkTag":"HD","colorHex":"#08C7D6"}]
            """;
        var links = JsonFeedParser.ParseStreamLinks(linksJson);
        Assert.Single(links);
        Assert.Equal("Server 1 [HD]", links[0].DisplayLabel);
        Assert.Equal("https://cdn.test/live.m3u8|user-agent=TestUA", links[0].Url);
        Assert.Equal("kid:key", links[0].DrmLicense);
    }

    [Fact]
    public void AppConfig_ResolveEndpointUrlHandlesRelativeAndAbsolute()
    {
        Assert.Equal("https://sueugeuisjetegejeid.shop/channels/a.txt",
            AppConfig.ResolveEndpointUrl("https://sueugeuisjetegejeid.shop/", "channels/a.txt"));
        Assert.Equal("https://external.cdn/live.m3u",
            AppConfig.ResolveEndpointUrl("https://sueugeuisjetegejeid.shop/", "https://external.cdn/live.m3u"));
    }
}
