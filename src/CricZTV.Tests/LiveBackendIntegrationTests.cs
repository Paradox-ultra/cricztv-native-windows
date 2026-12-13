using CricZTV.App.Services;
using CricZTV.Core.Models;
using CricZTV.Core.Parsers;
using CricZTV.Core.Services;
using LibVLCSharp.Shared;
using Xunit.Abstractions;

namespace CricZTV.Tests;

[Trait("Category", "Live")]
public class LiveBackendIntegrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task LiveBackend_FetchesDecryptsAndParsesAllEndpoints()
    {
        using var feed = new FeedClient(timeout: TimeSpan.FromSeconds(15));
        var apiHost = AppConfig.DefaultApiHost;

        var appRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "app.txt"));
        Assert.True(appRes.IsSuccess, appRes.ErrorMessage);
        var cfg = JsonFeedParser.ParseAppConfig(appRes.Data!, apiHost);
        Assert.True(cfg.IsBackendConnected);
        Assert.False(string.IsNullOrWhiteSpace(cfg.SportsSlug));
        output.WriteLine($"app.txt OK | SportsSlug={cfg.SportsSlug} | Web={cfg.WebUrl} | Banner={cfg.MessageBanner}");

        var evCatsRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "event_cats.txt"));
        Assert.True(evCatsRes.IsSuccess, evCatsRes.ErrorMessage);
        var icons = JsonFeedParser.ParseEventCategoryIcons(evCatsRes.Data!);
        Assert.NotEmpty(icons);
        output.WriteLine($"event_cats.txt OK | icons={icons.Count}");

        var evRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "events.txt"));
        Assert.True(evRes.IsSuccess, evRes.ErrorMessage);
        var events = JsonFeedParser.ParseEvents(evRes.Data!);
        Assert.NotEmpty(events);
        output.WriteLine($"events.txt OK | count={events.Count} | [0]={events[0].Sport}: {events[0].TeamAName} vs {events[0].TeamBName}");

        var catsRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "categories.txt"));
        Assert.True(catsRes.IsSuccess, catsRes.ErrorMessage);
        var cats = JsonFeedParser.ParseCategories(catsRes.Data!);
        Assert.NotEmpty(cats);
        output.WriteLine($"categories.txt OK | visible={cats.Count}");

        var sportsRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, cfg.SportsSlug));
        Assert.True(sportsRes.IsSuccess, sportsRes.ErrorMessage);
        var sportsChannels = JsonFeedParser.ParseChannels(sportsRes.Data!, "Sports");
        Assert.NotEmpty(sportsChannels);
        output.WriteLine($"sports_slug OK | channels={sportsChannels.Count} | [0]={sportsChannels[0].Name}");

        var hlRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "highlights.txt"));
        Assert.True(hlRes.IsSuccess, hlRes.ErrorMessage);
        var highlights = JsonFeedParser.ParseHighlights(hlRes.Data!);
        Assert.NotEmpty(highlights);
        output.WriteLine($"highlights.txt OK | count={highlights.Count} | [0]={highlights[0].MatchSummary}");

        // Verify a pro/...txt link resolution for the first event with a links endpoint
        var evWithLinks = events.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.LinksEndpoint));
        Assert.NotNull(evWithLinks);
        var proRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, evWithLinks!.LinksEndpoint));
        Assert.True(proRes.IsSuccess, proRes.ErrorMessage);
        var links = JsonFeedParser.ParseStreamLinks(proRes.Data!);
        Assert.NotEmpty(links);
        output.WriteLine($"pro links OK | {evWithLinks.TeamAName} vs {evWithLinks.TeamBName} -> {links.Count} links (e.g. {links[0].DisplayLabel})");

        // Verify M3U categories (including header-protected sports categories) load real channels
        var m3uCats = cats
            .Where(c => string.Equals(c.SourceType, "m3u", StringComparison.OrdinalIgnoreCase))
            .Where(c => c.Name.Contains("FANCODE", StringComparison.OrdinalIgnoreCase) ||
                        c.Name.Contains("SONYLIV", StringComparison.OrdinalIgnoreCase) ||
                        c.Name.Contains("SANDBRIX", StringComparison.OrdinalIgnoreCase) ||
                        c.Name.Contains("DISTRO", StringComparison.OrdinalIgnoreCase) ||
                        c.Name.Contains("IPL", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var loadedM3uChannels = new List<ChannelItem>();
        foreach (var cat in m3uCats)
        {
            var m3uRes = await feed.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, cat.EndpointOrUrl));
            if (m3uRes.IsSuccess && !string.IsNullOrWhiteSpace(m3uRes.Data) && m3uRes.Data.TrimStart().StartsWith('#'))
            {
                var parsed = M3uParser.Parse(m3uRes.Data, cat.Name);
                output.WriteLine($"M3U '{cat.Name}' -> {parsed.Channels.Count} channels");
                loadedM3uChannels.AddRange(parsed.Channels.Take(3));
            }
        }
        Assert.NotEmpty(loadedM3uChannels);

        // Try LibVLC playback on verified non-DRM M3U8 candidates (event links + M3U channels)
        var candidates = links
            .Where(l => !l.Url.Contains("cenc.mpd", StringComparison.OrdinalIgnoreCase) &&
                        !l.Url.Contains("drmScheme=", StringComparison.OrdinalIgnoreCase) &&
                        string.IsNullOrWhiteSpace(l.DrmLicense) &&
                        l.Url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Url)
            .Concat(loadedM3uChannels
                .Select(c => c.StreamUrl)
                .Where(u => !u.Contains("cenc.mpd", StringComparison.OrdinalIgnoreCase) &&
                            !u.Contains("drmScheme=", StringComparison.OrdinalIgnoreCase)))
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct()
            .Take(8)
            .ToList();

        output.WriteLine($"Testing LibVLC playback across {candidates.Count} live non-DRM HLS/M3U stream candidates...");
        using var engine = new PlayerEngineService();
        var libVlc = engine.EnsureLibVlc();
        var anyPlayed = false;
        foreach (var candidate in candidates)
        {
            using var player = new MediaPlayer(libVlc) { Mute = true };
            var playingTcs = new TaskCompletionSource<bool>();
            var errTcs = new TaskCompletionSource<bool>();
            player.Playing += (_, _) => playingTcs.TrySetResult(true);
            player.EncounteredError += (_, _) => errTcs.TrySetResult(true);

            using var media = engine.CreateMedia(candidate, forceLowQuality: true);
            player.Play(media);
            await Task.WhenAny(playingTcs.Task, errTcs.Task, Task.Delay(7000));
            if (playingTcs.Task.IsCompletedSuccessfully)
            {
                await Task.Delay(1200);
            }
            var state = player.State;
            var timeMs = player.Time;
            player.Stop();

            if (playingTcs.Task.IsCompletedSuccessfully && state == VLCState.Playing)
            {
                output.WriteLine($"PLAYBACK SUCCESS (State={state}, Time={timeMs}ms) on: {candidate[..Math.Min(80, candidate.Length)]}");
                anyPlayed = true;
                break;
            }
            output.WriteLine($"Candidate unavailable/errored (State={state}): {candidate[..Math.Min(70, candidate.Length)]}");
        }
        Assert.True(anyPlayed, "Expected at least one live non-DRM channel or event stream to sustain LibVLC Playing state.");
    }
}
