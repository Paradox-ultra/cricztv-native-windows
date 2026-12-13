using System.Text.Json;
using CricZTV.Core.Models;
using Microsoft.Data.Sqlite;

namespace CricZTV.Core.Storage;

/// <summary>
/// Local SQLite storage mirroring Android Room AppDatabase (fav_channels, ns_data) + playlists + app_settings.
/// </summary>
public sealed class CricZDatabase
{
    private readonly string _dbPath;

    public CricZDatabase(string? dbPath = null)
    {
        if (!string.IsNullOrWhiteSpace(dbPath))
        {
            _dbPath = dbPath;
        }
        else
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CricZTV");
            Directory.CreateDirectory(dir);
            _dbPath = Path.Combine(dir, "cricztv.db");
        }

        EnsureSchema();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath}");
        conn.Open();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS fav_channels (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                logo_url TEXT NOT NULL DEFAULT '',
                stream_url TEXT NOT NULL UNIQUE,
                category_name TEXT NOT NULL DEFAULT '',
                group_title TEXT NOT NULL DEFAULT 'All',
                link_names_json TEXT NOT NULL DEFAULT '[]',
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ns_data (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                title TEXT NOT NULL,
                stream_url TEXT NOT NULL,
                cookie TEXT NOT NULL DEFAULT '',
                referer TEXT NOT NULL DEFAULT '',
                origin TEXT NOT NULL DEFAULT '',
                user_agent TEXT NOT NULL DEFAULT '',
                user_agent_preset TEXT NOT NULL DEFAULT 'Default',
                drm_type INTEGER NOT NULL DEFAULT 0,
                drm_license TEXT NOT NULL DEFAULT '',
                saved_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS playlists (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                title TEXT NOT NULL,
                url_or_path TEXT NOT NULL,
                username TEXT NOT NULL DEFAULT '',
                password TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    // --- Favourites (fav_channels) ---

    public List<ChannelItem> GetFavorites()
    {
        var list = new List<ChannelItem>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, logo_url, stream_url, category_name, group_title, link_names_json FROM fav_channels ORDER BY id DESC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var linksJson = reader.GetString(5);
            var links = JsonSerializer.Deserialize<List<string>>(linksJson) ?? new List<string>();
            list.Add(new ChannelItem
            {
                Name = reader.GetString(0),
                LogoUrl = reader.GetString(1),
                StreamUrl = reader.GetString(2),
                CategoryName = reader.GetString(3),
                GroupTitle = reader.GetString(4),
                LinkNames = links,
                IsFavorite = true
            });
        }
        return list;
    }

    public bool IsFavorite(string streamUrl)
    {
        if (string.IsNullOrWhiteSpace(streamUrl)) return false;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM fav_channels WHERE stream_url = $url;";
        cmd.Parameters.AddWithValue("$url", streamUrl);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    public bool ToggleFavorite(ChannelItem channel)
    {
        var keyUrl = !string.IsNullOrWhiteSpace(channel.StreamUrl) ? channel.StreamUrl : channel.LinksEndpoint;
        if (string.IsNullOrWhiteSpace(keyUrl)) return false;
        if (IsFavorite(keyUrl))
        {
            RemoveFavorite(keyUrl);
            channel.IsFavorite = false;
            return false;
        }

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO fav_channels (name, logo_url, stream_url, category_name, group_title, link_names_json, created_at)
            VALUES ($name, $logo, $url, $cat, $grp, $links, $ts);
            """;
        cmd.Parameters.AddWithValue("$name", channel.Name);
        cmd.Parameters.AddWithValue("$logo", channel.LogoUrl ?? string.Empty);
        cmd.Parameters.AddWithValue("$url", keyUrl);
        cmd.Parameters.AddWithValue("$cat", channel.CategoryName ?? string.Empty);
        cmd.Parameters.AddWithValue("$grp", channel.GroupTitle ?? "All");
        cmd.Parameters.AddWithValue("$links", JsonSerializer.Serialize(channel.LinkNames ?? new List<string>()));
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
        channel.IsFavorite = true;
        return true;
    }

    public void RemoveFavorite(string streamUrl)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM fav_channels WHERE stream_url = $url;";
        cmd.Parameters.AddWithValue("$url", streamUrl);
        cmd.ExecuteNonQuery();
    }

    // --- Playlists ---

    public List<PlaylistEntry> GetPlaylists()
    {
        var list = new List<PlaylistEntry>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, title, url_or_path, username, password FROM playlists ORDER BY id DESC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new PlaylistEntry
            {
                Id = reader.GetInt64(0),
                Title = reader.GetString(1),
                UrlOrPath = reader.GetString(2),
                Username = reader.GetString(3),
                Password = reader.GetString(4)
            });
        }
        return list;
    }

    public long AddPlaylist(PlaylistEntry entry)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO playlists (title, url_or_path, username, password, created_at)
            VALUES ($title, $url, $user, $pass, $ts);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$title", entry.Title.Trim());
        cmd.Parameters.AddWithValue("$url", entry.UrlOrPath.Trim());
        cmd.Parameters.AddWithValue("$user", entry.Username.Trim());
        cmd.Parameters.AddWithValue("$pass", entry.Password.Trim());
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
        var id = Convert.ToInt64(cmd.ExecuteScalar());
        entry.Id = id;
        return id;
    }

    public void UpdatePlaylist(PlaylistEntry entry)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE playlists
            SET title = $title, url_or_path = $url, username = $user, password = $pass
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.Parameters.AddWithValue("$title", entry.Title.Trim());
        cmd.Parameters.AddWithValue("$url", entry.UrlOrPath.Trim());
        cmd.Parameters.AddWithValue("$user", entry.Username.Trim());
        cmd.Parameters.AddWithValue("$pass", entry.Password.Trim());
        cmd.ExecuteNonQuery();
    }

    public void DeletePlaylist(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM playlists WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    // --- Network Stream History (ns_data) ---

    public List<NetworkStreamRequest> GetNetworkStreamHistory(int limit = 25)
    {
        var list = new List<NetworkStreamRequest>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, stream_url, cookie, referer, origin, user_agent, user_agent_preset, drm_type, drm_license, saved_at
            FROM ns_data
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new NetworkStreamRequest
            {
                Id = reader.GetInt64(0),
                Title = reader.GetString(1),
                StreamUrl = reader.GetString(2),
                Cookie = reader.GetString(3),
                Referer = reader.GetString(4),
                Origin = reader.GetString(5),
                UserAgent = reader.GetString(6),
                UserAgentPreset = reader.GetString(7),
                DrmType = reader.GetInt32(8),
                DrmLicense = reader.GetString(9),
                SavedAt = DateTimeOffset.TryParse(reader.GetString(10), out var dt) ? dt : DateTimeOffset.UtcNow
            });
        }
        return list;
    }

    public long SaveNetworkStream(NetworkStreamRequest req)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM ns_data WHERE stream_url = $url;
            INSERT INTO ns_data (title, stream_url, cookie, referer, origin, user_agent, user_agent_preset, drm_type, drm_license, saved_at)
            VALUES ($title, $url, $cookie, $referer, $origin, $ua, $preset, $drmType, $drmLic, $ts);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(req.Title) ? "Network Stream" : req.Title.Trim());
        cmd.Parameters.AddWithValue("$url", req.StreamUrl.Trim());
        cmd.Parameters.AddWithValue("$cookie", req.Cookie ?? string.Empty);
        cmd.Parameters.AddWithValue("$referer", req.Referer ?? string.Empty);
        cmd.Parameters.AddWithValue("$origin", req.Origin ?? string.Empty);
        cmd.Parameters.AddWithValue("$ua", req.UserAgent ?? string.Empty);
        cmd.Parameters.AddWithValue("$preset", req.UserAgentPreset ?? "Default");
        cmd.Parameters.AddWithValue("$drmType", req.DrmType);
        cmd.Parameters.AddWithValue("$drmLic", req.DrmLicense ?? string.Empty);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
        var id = Convert.ToInt64(cmd.ExecuteScalar());
        req.Id = id;
        return id;
    }

    public void DeleteNetworkStream(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ns_data WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    // --- App Settings ---

    public AppSettings LoadSettings()
    {
        var settings = new AppSettings();
        var migrateLegacyHost = false;
        using var conn = Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT key, value FROM app_settings;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var k = reader.GetString(0);
                var v = reader.GetString(1);
                switch (k)
                {
                    case "api_host":
                        if (!string.IsNullOrWhiteSpace(v))
                        {
                            var normalized = v.TrimEnd('/') + "/";
                            if (string.Equals(normalized, AppConfig.LegacyFallbackApiHost, StringComparison.OrdinalIgnoreCase))
                            {
                                settings.ApiHost = AppConfig.DefaultApiHost;
                                migrateLegacyHost = true;
                            }
                            else
                            {
                                settings.ApiHost = v;
                            }
                        }
                        break;
                    case "force_low_quality":
                        settings.ForceLowQuality = bool.TryParse(v, out var flq) && flq;
                        break;
                    case "floating_player_enabled":
                        settings.FloatingPlayerEnabled = bool.TryParse(v, out var fpe) && fpe;
                        break;
                    case "multi_floating_max":
                        if (int.TryParse(v, out var mfm)) settings.MultiFloatingMax = Math.Clamp(mfm, 1, 5);
                        break;
                    case "tv_navigation_mode":
                        settings.TvNavigationMode = bool.TryParse(v, out var tv) && tv;
                        break;
                    case "volume":
                        if (int.TryParse(v, out var vol)) settings.Volume = Math.Clamp(vol, 0, 100);
                        break;
                    case "resize_mode":
                        if (Enum.TryParse<VideoResizeMode>(v, out var rm)) settings.ResizeMode = rm;
                        break;
                    case "custom_feed_url":
                        settings.CustomFeedUrl = v;
                        break;
                }
            }
        }

        if (migrateLegacyHost)
        {
            using var updateCmd = conn.CreateCommand();
            updateCmd.CommandText = "INSERT OR REPLACE INTO app_settings (key, value) VALUES ('api_host', $v);";
            updateCmd.Parameters.AddWithValue("$v", AppConfig.DefaultApiHost);
            updateCmd.ExecuteNonQuery();
        }

        return settings;
    }

    public void SaveSettings(AppSettings settings)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        var pairs = new Dictionary<string, string>
        {
            ["api_host"] = settings.ApiHost ?? AppConfig.DefaultApiHost,
            ["force_low_quality"] = settings.ForceLowQuality.ToString(),
            ["floating_player_enabled"] = settings.FloatingPlayerEnabled.ToString(),
            ["multi_floating_max"] = Math.Clamp(settings.MultiFloatingMax, 1, 5).ToString(),
            ["tv_navigation_mode"] = settings.TvNavigationMode.ToString(),
            ["volume"] = Math.Clamp(settings.Volume, 0, 100).ToString(),
            ["resize_mode"] = settings.ResizeMode.ToString(),
            ["custom_feed_url"] = settings.CustomFeedUrl ?? string.Empty
        };

        foreach (var kv in pairs)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO app_settings (key, value) VALUES ($k, $v);";
            cmd.Parameters.AddWithValue("$k", kv.Key);
            cmd.Parameters.AddWithValue("$v", kv.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
