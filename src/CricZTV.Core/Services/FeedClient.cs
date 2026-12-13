using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using CricZTV.Core.Parsers;

namespace CricZTV.Core.Services;

public sealed record FeedResult<T>(
    bool IsSuccess,
    T? Data,
    int? StatusCode,
    string? ErrorMessage)
{
    public static FeedResult<T> Ok(T data, int? statusCode = 200) => new(true, data, statusCode, null);
    public static FeedResult<T> Fail(string error, int? statusCode = null) => new(false, default, statusCode, error);
}

/// <summary>
/// HTTP client for fetching M3U playlists, JSON feeds, and remote config with clean error reporting.
/// </summary>
public sealed class FeedClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public FeedClient(HttpClient? httpClient = null, TimeSpan? timeout = null)
    {
        if (httpClient != null)
        {
            _http = httpClient;
            _ownsClient = false;
        }
        else
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                AllowAutoRedirect = true
            };
            _http = new HttpClient(handler)
            {
                Timeout = timeout ?? TimeSpan.FromSeconds(10)
            };
            _ownsClient = true;
        }
    }

    public async Task<FeedResult<string>> GetTextAsync(string rawUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return FeedResult<string>.Fail("URL is empty.");
        }

        // Local file path support
        if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(rawUrl))
                {
                    return FeedResult<string>.Fail($"File not found: {rawUrl}");
                }
                var text = await File.ReadAllTextAsync(rawUrl, ct).ConfigureAwait(false);
                return FeedResult<string>.Ok(text, 200);
            }
            catch (Exception ex)
            {
                return FeedResult<string>.Fail($"Failed to read file: {ex.Message}");
            }
        }

        var isManualGzip = rawUrl.Contains("*gzip", StringComparison.Ordinal);
        var cleanRawUrl = isManualGzip ? rawUrl.Replace("*gzip", string.Empty, StringComparison.Ordinal) : rawUrl;
        var parsed = StreamHeaderParser.ParsePipeUrl(cleanRawUrl);

        if (!Uri.TryCreate(parsed.BaseUrl, UriKind.Absolute, out var uri))
        {
            return FeedResult<string>.Fail($"Invalid URL: {parsed.BaseUrl}");
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrWhiteSpace(parsed.UserAgent))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", parsed.UserAgent);
            }
            else
            {
                req.Headers.UserAgent.ParseAdd("CricZTV-Windows/7.0");
            }
            if (!string.IsNullOrWhiteSpace(parsed.Cookie))
                req.Headers.TryAddWithoutValidation("Cookie", parsed.Cookie);
            if (!string.IsNullOrWhiteSpace(parsed.Referer))
                req.Headers.TryAddWithoutValidation("Referer", parsed.Referer);
            if (!string.IsNullOrWhiteSpace(parsed.Origin))
                req.Headers.TryAddWithoutValidation("Origin", parsed.Origin);
            foreach (var kv in parsed.ExtraHeaders)
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)resp.StatusCode;
            if (!resp.IsSuccessStatusCode)
            {
                return FeedResult<string>.Fail($"HTTP {status} ({resp.ReasonPhrase})", status);
            }

            if (isManualGzip)
            {
                await using var rawStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var gz = new GZipStream(rawStream, CompressionMode.Decompress);
                using var reader = new StreamReader(gz);
                var decompressed = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                if (CricZPayloadCrypto.TryDecryptEnvelope(decompressed, out var gzPlain))
                {
                    decompressed = gzPlain;
                }
                return FeedResult<string>.Ok(decompressed, status);
            }

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (CricZPayloadCrypto.TryDecryptEnvelope(body, out var plain))
            {
                body = plain;
            }
            return FeedResult<string>.Ok(body, status);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return FeedResult<string>.Fail("Request timed out.");
        }
        catch (HttpRequestException ex)
        {
            return FeedResult<string>.Fail($"Network error: {ex.Message}");
        }
        catch (Exception ex)
        {
            return FeedResult<string>.Fail($"Request failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }
}
