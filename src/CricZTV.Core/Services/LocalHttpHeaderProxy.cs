using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using CricZTV.Core.Parsers;

namespace CricZTV.Core.Services;

/// <summary>
/// Loopback HTTP proxy (127.0.0.1 only) that injects custom HTTP headers (Cookie, Referer, Origin, User-Agent)
/// for LibVLC media playback, including rewriting HLS (.m3u8) playlist segment/variant URIs.
/// </summary>
public sealed class LocalHttpHeaderProxy : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, ProxyTarget> _routes = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;

    public int Port { get; }

    private sealed record ProxyTarget(
        Uri TargetUri,
        string? UserAgent,
        string? Cookie,
        string? Referer,
        string? Origin,
        IReadOnlyDictionary<string, string>? ExtraHeaders = null);

    public LocalHttpHeaderProxy()
    {
        Port = GetAvailablePort();
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    public void Start()
    {
        if (_listener.IsListening) return;
        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public string RegisterStream(ParsedStreamUrl parsed)
    {
        if (!Uri.TryCreate(parsed.BaseUrl, UriKind.Absolute, out var uri))
        {
            return parsed.BaseUrl;
        }

        // Only proxy if Cookie/Origin/Referer/UserAgent/ExtraHeaders are supplied and scheme is http(s)
        var hasExtraHeaders = parsed.ExtraHeaders.Any(kv =>
            !kv.Key.Equals("drmScheme", StringComparison.OrdinalIgnoreCase) &&
            !kv.Key.Equals("drmLicense", StringComparison.OrdinalIgnoreCase));
        var needsProxy = (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                         (!string.IsNullOrWhiteSpace(parsed.Cookie) ||
                          !string.IsNullOrWhiteSpace(parsed.Origin) ||
                          !string.IsNullOrWhiteSpace(parsed.Referer) ||
                          !string.IsNullOrWhiteSpace(parsed.UserAgent) ||
                          hasExtraHeaders);
        if (!needsProxy)
        {
            return parsed.BaseUrl;
        }

        Start();
        var token = Guid.NewGuid().ToString("N");
        _routes[token] = new ProxyTarget(uri, parsed.UserAgent, parsed.Cookie, parsed.Referer, parsed.Origin, parsed.ExtraHeaders);
        var suffix = uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)
            ? "/manifest.mpd"
            : uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                ? "/playlist.m3u8"
                : string.Empty;
        return $"http://127.0.0.1:{Port}/stream/{token}{suffix}";
    }

    private string RegisterChildUri(Uri childUri, ProxyTarget parent)
    {
        var token = Guid.NewGuid().ToString("N");
        _routes[token] = parent with { TargetUri = childUri };
        return $"http://127.0.0.1:{Port}/stream/{token}";
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleRequestAsync(ctx, ct), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            var path = ctx.Request.Url?.AbsolutePath ?? string.Empty;
            const string prefix = "/stream/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }

            var remainder = path[prefix.Length..].TrimEnd('/');
            var slashIdx = remainder.IndexOf('/');
            var token = slashIdx >= 0 ? remainder[..slashIdx] : remainder;
            var subPath = slashIdx >= 0 ? remainder[(slashIdx + 1)..] : string.Empty;
            if (!_routes.TryGetValue(token, out var target))
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }

            var requestUri = target.TargetUri;
            if (!string.IsNullOrEmpty(subPath) &&
                !string.Equals(subPath, "manifest.mpd", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(subPath, "playlist.m3u8", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(target.TargetUri, subPath + ctx.Request.Url?.Query, out var childUri))
                {
                    requestUri = childUri;
                }
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, requestUri);
            if (!string.IsNullOrWhiteSpace(target.UserAgent))
                req.Headers.TryAddWithoutValidation("User-Agent", target.UserAgent);
            if (!string.IsNullOrWhiteSpace(target.Cookie))
                req.Headers.TryAddWithoutValidation("Cookie", target.Cookie);
            if (!string.IsNullOrWhiteSpace(target.Referer))
                req.Headers.TryAddWithoutValidation("Referer", target.Referer);
            if (!string.IsNullOrWhiteSpace(target.Origin))
                req.Headers.TryAddWithoutValidation("Origin", target.Origin);
            if (target.ExtraHeaders != null)
            {
                foreach (var kv in target.ExtraHeaders)
                {
                    if (!kv.Key.Equals("drmScheme", StringComparison.OrdinalIgnoreCase) &&
                        !kv.Key.Equals("drmLicense", StringComparison.OrdinalIgnoreCase))
                    {
                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(ctx.Request.Headers["Range"]))
                req.Headers.TryAddWithoutValidation("Range", ctx.Request.Headers["Range"]);

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            ctx.Response.StatusCode = (int)resp.StatusCode;

            var contentType = resp.Content.Headers.ContentType?.ToString() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(contentType))
                ctx.Response.ContentType = contentType;

            var mayBeM3u8 = contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
                            requestUri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                            (resp.Content.Headers.ContentLength.HasValue &&
                             resp.Content.Headers.ContentLength.Value <= 2_097_152 &&
                             contentType.Contains("text/", StringComparison.OrdinalIgnoreCase));

            if (mayBeM3u8 && resp.IsSuccessStatusCode)
            {
                var rawBytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                var preview = Encoding.UTF8.GetString(rawBytes, 0, Math.Min(32, rawBytes.Length)).TrimStart();
                if (preview.StartsWith("#EXTM3U", StringComparison.Ordinal))
                {
                    var text = Encoding.UTF8.GetString(rawBytes);
                    var effectiveBase = resp.RequestMessage?.RequestUri ?? requestUri;
                    var rewritten = RewriteM3u8(text, effectiveBase, target);
                    var outBytes = Encoding.UTF8.GetBytes(rewritten);
                    ctx.Response.ContentType = "application/vnd.apple.mpegurl";
                    ctx.Response.ContentLength64 = outBytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(outBytes, ct).ConfigureAwait(false);
                }
                else
                {
                    ctx.Response.ContentLength64 = rawBytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(rawBytes, ct).ConfigureAwait(false);
                }
            }
            else if (resp.IsSuccessStatusCode && string.IsNullOrEmpty(subPath) && !contentType.Contains("video/", StringComparison.OrdinalIgnoreCase))
            {
                // Stream-peek first 64 bytes so extensionless M3U8s rewrite while infinite binary .ts streams never buffer infinitely
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var head = new byte[64];
                var readHead = 0;
                while (readHead < head.Length)
                {
                    var n = await stream.ReadAsync(head.AsMemory(readHead, head.Length - readHead), ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    readHead += n;
                }

                var headStr = Encoding.UTF8.GetString(head, 0, readHead).TrimStart();
                if (headStr.StartsWith("#EXTM3U", StringComparison.Ordinal))
                {
                    using var ms = new MemoryStream();
                    ms.Write(head, 0, readHead);
                    await stream.CopyToAsync(ms, 16384, ct).ConfigureAwait(false);
                    var text = Encoding.UTF8.GetString(ms.ToArray());
                    var effectiveBase = resp.RequestMessage?.RequestUri ?? requestUri;
                    var rewritten = RewriteM3u8(text, effectiveBase, target);
                    var outBytes = Encoding.UTF8.GetBytes(rewritten);
                    ctx.Response.ContentType = "application/vnd.apple.mpegurl";
                    ctx.Response.ContentLength64 = outBytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(outBytes, ct).ConfigureAwait(false);
                }
                else
                {
                    if (resp.Content.Headers.ContentLength.HasValue)
                        ctx.Response.ContentLength64 = resp.Content.Headers.ContentLength.Value;
                    if (readHead > 0)
                        await ctx.Response.OutputStream.WriteAsync(head.AsMemory(0, readHead), ct).ConfigureAwait(false);
                    await stream.CopyToAsync(ctx.Response.OutputStream, 65536, ct).ConfigureAwait(false);
                }
            }
            else
            {
                if (resp.Content.Headers.ContentLength.HasValue)
                    ctx.Response.ContentLength64 = resp.Content.Headers.ContentLength.Value;

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await stream.CopyToAsync(ctx.Response.OutputStream, 65536, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            try { ctx.Response.StatusCode = 502; } catch { }
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private string RewriteM3u8(string content, Uri baseUri, ProxyTarget target)
    {
        var sb = new StringBuilder();
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                sb.AppendLine();
                continue;
            }

            if (trimmed.StartsWith('#'))
            {
                // Rewrite URI="..." inside #EXT-X-KEY / #EXT-X-MAP / #EXT-X-MEDIA
                var rewrittenTag = Regex.Replace(trimmed, @"URI=""([^""]+)""", m =>
                {
                    var rawUri = m.Groups[1].Value;
                    if (Uri.TryCreate(baseUri, rawUri, out var abs))
                    {
                        return $"URI=\"{RegisterChildUri(abs, target)}\"";
                    }
                    return m.Value;
                });
                sb.AppendLine(rewrittenTag);
                continue;
            }

            if (Uri.TryCreate(baseUri, trimmed, out var segmentUri))
            {
                sb.AppendLine(RegisterChildUri(segmentUri, target));
            }
            else
            {
                sb.AppendLine(trimmed);
            }
        }
        return sb.ToString();
    }

    private static int GetAvailablePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        _http.Dispose();
        _cts.Dispose();
    }
}
