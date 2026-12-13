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
        var ist = TimeSpan.FromHours(5.5);
        var now = new DateTimeOffset(2026, 12, 13, 15, 0, 0, ist);

        var liveEvent = new LiveEventItem
        {
            StartDate = "13/12/2026",
            StartTime = "14:00:00",
            EndDate = "13/12/2026",
            EndTime = "18:00:00"
        };
        Assert.Equal(EventLifecycleStatus.Live, liveEvent.ComputeStatus(now, ist));
        Assert.Equal("01:00:00", liveEvent.FormatStatusText(now, ist));

        var upcomingEvent = new LiveEventItem
        {
            StartDate = "13/12/2026",
            StartTime = "17:30:00"
        };
        Assert.Equal(EventLifecycleStatus.Upcoming, upcomingEvent.ComputeStatus(now, ist));
        Assert.Equal("Starts in 2 hours", upcomingEvent.FormatStatusText(now, ist));

        var finishedEvent = new LiveEventItem
        {
            StartDate = "13/12/2026",
            StartTime = "10:00:00",
            EndDate = "13/12/2026",
            EndTime = "13:00:00"
        };
        Assert.Equal(EventLifecycleStatus.Finished, finishedEvent.ComputeStatus(now, ist));
        Assert.Equal("Event Finished", finishedEvent.FormatStatusText(now, ist));
    }
}
