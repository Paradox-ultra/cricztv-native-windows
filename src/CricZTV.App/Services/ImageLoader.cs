using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CricZTV.App.Services;

/// <summary>
/// Asynchronous image loader with in-memory caching and icon.jpg fallback (mirroring IGlideModule).
/// </summary>
public static class ImageLoader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<ImageSource> FallbackIcon = new(() =>
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri("pack://application:,,,/Assets/icon.jpg", UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    });

    public static ImageSource DefaultIcon => FallbackIcon.Value;

    public static async Task<ImageSource> LoadAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return FallbackIcon.Value;

        lock (Cache)
        {
            if (Cache.TryGetValue(url, out var cached))
                return cached;
        }

        try
        {
            byte[] bytes;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
            }
            else if (File.Exists(url))
            {
                bytes = await File.ReadAllBytesAsync(url).ConfigureAwait(false);
            }
            else
            {
                return FallbackIcon.Value;
            }

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 160;
            bmp.EndInit();
            bmp.Freeze();

            lock (Cache)
            {
                if (Cache.Count > 400) Cache.Clear();
                Cache[url] = bmp;
            }
            return bmp;
        }
        catch
        {
            return FallbackIcon.Value;
        }
    }
}
