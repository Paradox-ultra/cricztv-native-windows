using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using CricZTV.Core.Models;
using CricZTV.Core.Parsers;
using CricZTV.Core.Services;
using CricZTV.Core.Storage;

namespace CricZTV.Tests;

public class StorageAndNetworkTests
{
    [Fact]
    public void Database_PersistsFavoritesPlaylistsNetworkStreamsAndSettings()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"cricztv_test_{Guid.NewGuid():N}.db");
        try
        {
            var db1 = new CricZDatabase(dbPath);

            // Favorites
            var ch = new ChannelItem
            {
                Name = "Test Sports",
                LogoUrl = "https://img/logo.png",
                StreamUrl = "https://example.com/live.m3u8",
                CategoryName = "Sports",
                GroupTitle = "HD"
            };
            Assert.True(db1.ToggleFavorite(ch));
            Assert.True(db1.IsFavorite(ch.StreamUrl));

            // Playlists
            var pl = new PlaylistEntry
            {
                Title = "My IPTV",
                UrlOrPath = "https://example.com/list.m3u",
                Username = "u1",
                Password = "p1"
            };
            var id = db1.AddPlaylist(pl);
            Assert.True(id > 0);
            pl.Title = "My IPTV Updated";
            db1.UpdatePlaylist(pl);

            // Network Stream history
            db1.SaveNetworkStream(new NetworkStreamRequest
            {
                Title = "Test Stream",
                StreamUrl = "https://example.com/ns.m3u8",
                Cookie = "sid=42",
                Referer = "https://ref.local",
                UserAgent = "Chrome(PC)"
            });

            // Settings
            var settings = new AppSettings
            {
                ApiHost = "https://custom.local/",
                ForceLowQuality = true,
                FloatingPlayerEnabled = true,
                MultiFloatingMax = 4,
                TvNavigationMode = true,
                Volume = 72,
                ResizeMode = VideoResizeMode.Crop,
                CustomFeedUrl = "https://custom.local/feed.json"
            };
            db1.SaveSettings(settings);

            // Re-open database in a fresh instance to verify persistence
            var db2 = new CricZDatabase(dbPath);
            var favs = db2.GetFavorites();
            Assert.Single(favs);
            Assert.Equal("Test Sports", favs[0].Name);

            var playlists = db2.GetPlaylists();
            Assert.Single(playlists);
            Assert.Equal("My IPTV Updated", playlists[0].Title);

            var history = db2.GetNetworkStreamHistory();
            Assert.Single(history);
            Assert.Equal("sid=42", history[0].Cookie);

            var loadedSettings = db2.LoadSettings();
            Assert.Equal("https://custom.local/", loadedSettings.ApiHost);
            Assert.True(loadedSettings.ForceLowQuality);
            Assert.True(loadedSettings.FloatingPlayerEnabled);
            Assert.Equal(4, loadedSettings.MultiFloatingMax);
            Assert.True(loadedSettings.TvNavigationMode);
            Assert.Equal(72, loadedSettings.Volume);
            Assert.Equal(VideoResizeMode.Crop, loadedSettings.ResizeMode);
            Assert.Equal("https://custom.local/feed.json", loadedSettings.CustomFeedUrl);

            // Delete checks
            db2.ToggleFavorite(ch);
            Assert.Empty(db2.GetFavorites());
            db2.DeletePlaylist(id);
            Assert.Empty(db2.GetPlaylists());
        }
        finally
        {
            if (File.Exists(dbPath))
                try { File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public async Task FeedClient_HandlesInvalidAndMissingInputsGracefully()
    {
        using var client = new FeedClient(timeout: TimeSpan.FromSeconds(2));

        var missingFile = await client.GetTextAsync(Path.Combine(Path.GetTempPath(), "nonexistent_playlist_xyz.m3u"));
        Assert.False(missingFile.IsSuccess);
        Assert.Contains("not found", missingFile.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var deadPort = await client.GetTextAsync("http://127.0.0.1:59997/feed.json");
        Assert.False(deadPort.IsSuccess);
        Assert.NotNull(deadPort.ErrorMessage);
    }

    [Fact]
    public async Task LocalHttpHeaderProxy_ForwardsHeadersAndRewritesM3u8()
    {
        // Start an ephemeral local upstream HTTP server
        using var upstream = new HttpListener();
        var port = GetFreePort();
        upstream.Prefixes.Add($"http://127.0.0.1:{port}/");
        upstream.Start();

        string? receivedCookie = null;
        string? receivedReferer = null;
        string? receivedOrigin = null;
        string? receivedUa = null;

        var serverTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                var ctx = await upstream.GetContextAsync();
                receivedCookie = ctx.Request.Headers["Cookie"];
                receivedReferer = ctx.Request.Headers["Referer"];
                receivedOrigin = ctx.Request.Headers["Origin"];
                receivedUa = ctx.Request.Headers["User-Agent"];

                if (ctx.Request.Url!.AbsolutePath.EndsWith(".m3u8"))
                {
                    var body = "#EXTM3U\n#EXTINF:5,\nseg1.ts\n";
                    var bytes = Encoding.UTF8.GetBytes(body);
                    ctx.Response.ContentType = "application/vnd.apple.mpegurl";
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                }
                else
                {
                    var bytes = Encoding.UTF8.GetBytes("TS_SEGMENT_OK");
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                }
                ctx.Response.Close();
            }
        });

        using var proxy = new LocalHttpHeaderProxy();
        var parsed = StreamHeaderParser.ParsePipeUrl(
            $"http://127.0.0.1:{port}/live.m3u8|cookie=auth=xyz&referer=https://ref.test/&origin=https://org.test&user-agent=ProxyTest/1.0");
        var proxiedM3u8Url = proxy.RegisterStream(parsed);

        using var http = new HttpClient();
        var m3u8Text = await http.GetStringAsync(proxiedM3u8Url);
        Assert.Contains($"http://127.0.0.1:{proxy.Port}/stream/", m3u8Text);

        var segLine = m3u8Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last().Trim();
        var segText = await http.GetStringAsync(segLine);
        Assert.Equal("TS_SEGMENT_OK", segText);

        await serverTask;
        Assert.Equal("auth=xyz", receivedCookie);
        Assert.Equal("https://ref.test/", receivedReferer);
        Assert.Equal("https://org.test", receivedOrigin);
        Assert.Equal("ProxyTest/1.0", receivedUa);
    }

    [Fact]
    public async Task LocalHttpHeaderProxy_RewritesExtensionlessExtm3uPlaylist()
    {
        using var upstream = new HttpListener();
        var port = GetFreePort();
        upstream.Prefixes.Add($"http://127.0.0.1:{port}/");
        upstream.Start();

        var serverTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                var ctx = await upstream.GetContextAsync();
                if (ctx.Request.Url!.AbsolutePath == "/worker-feed")
                {
                    var bytes = Encoding.UTF8.GetBytes("#EXTM3U\n#EXTINF:4,\nchunk_1.ts\n");
                    ctx.Response.ContentType = "application/octet-stream";
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                }
                else
                {
                    var bytes = Encoding.UTF8.GetBytes("CHUNK1_DATA");
                    ctx.Response.ContentType = "video/mp2t";
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                }
                ctx.Response.Close();
            }
        });

        using var proxy = new LocalHttpHeaderProxy();
        var parsed = StreamHeaderParser.ParsePipeUrl($"http://127.0.0.1:{port}/worker-feed|user-agent=WorkerAgent/1.0");
        var proxiedUrl = proxy.RegisterStream(parsed);

        using var http = new HttpClient();
        var m3u8Text = await http.GetStringAsync(proxiedUrl);
        Assert.Contains($"http://127.0.0.1:{proxy.Port}/stream/", m3u8Text);

        var chunkUrl = m3u8Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last().Trim();
        Assert.Equal("CHUNK1_DATA", await http.GetStringAsync(chunkUrl));
        await serverTask;
    }

    [Fact]
    public async Task XtreamClient_ParsesCategoriesAndLiveStreamsFromServer()
    {
        using var server = new HttpListener();
        var port = GetFreePort();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();

        var serveTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                var ctx = await server.GetContextAsync();
                var action = ctx.Request.QueryString["action"];
                var json = action == "get_live_categories"
                    ? "[{\"category_id\":\"10\",\"category_name\":\"Cricket\"}]"
                    : "[{\"name\":\"Willow HD\",\"stream_icon\":\"https://img/w.png\",\"stream_id\":555,\"category_id\":\"10\"}]";
                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        using var feed = new FeedClient();
        var xtream = new XtreamClient(feed);
        var res = await xtream.FetchLiveChannelsAsync(new PlaylistEntry
        {
            Title = "Demo Xtream",
            UrlOrPath = $"http://127.0.0.1:{port}",
            Username = "demo",
            Password = "secret"
        });

        await serveTask;
        Assert.True(res.IsSuccess);
        Assert.NotNull(res.Data);
        Assert.Single(res.Data.Channels);
        Assert.Equal("Willow HD", res.Data.Channels[0].Name);
        Assert.Equal("Cricket", res.Data.Channels[0].GroupTitle);
        Assert.Equal($"http://127.0.0.1:{port}/live/demo/secret/555.ts", res.Data.Channels[0].StreamUrl);
    }

    [Fact]
    public void Database_MigratesLegacyOfflineApiHostOnLoad()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"cricztv_mig_{Guid.NewGuid():N}.db");
        try
        {
            var db1 = new CricZDatabase(dbPath);
            db1.SaveSettings(new AppSettings { ApiHost = AppConfig.LegacyFallbackApiHost });

            var db2 = new CricZDatabase(dbPath);
            var migrated = db2.LoadSettings();
            Assert.Equal(AppConfig.DefaultApiHost, migrated.ApiHost);

            var db3 = new CricZDatabase(dbPath);
            Assert.Equal(AppConfig.DefaultApiHost, db3.LoadSettings().ApiHost);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void Database_TogglesFavoriteUsingLinksEndpointFallback()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"cricztv_fav_{Guid.NewGuid():N}.db");
        try
        {
            var db = new CricZDatabase(dbPath);
            var sportsCh = new ChannelItem
            {
                Name = "TNT Sports",
                LinksEndpoint = "pro/tnt.txt",
                CategoryName = "Sports"
            };
            Assert.True(db.ToggleFavorite(sportsCh));
            Assert.True(db.IsFavorite("pro/tnt.txt"));
            var favs = db.GetFavorites();
            Assert.Single(favs);
            Assert.Equal("pro/tnt.txt", favs[0].StreamUrl);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    private static int GetFreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }
}
