using CricZTV.RuntimeCore.Models;

namespace CricZTV.RuntimeCore.Services;

public sealed record TabletDisplayTier(
    string Id,
    string Label,
    int WidthPx,
    int HeightPx,
    int DensityDpi)
{
    public double SmallestWidthDp => TabletDisplayManager.ComputeSmallestWidthDp(WidthPx, HeightPx, DensityDpi);
}

public static class TabletDisplayManager
{
    public static readonly IReadOnlyList<TabletDisplayTier> SupportedTiers =
    [
        new TabletDisplayTier("1280x800@160", "Compact Tablet (1280x800 @ 160 dpi)", 1280, 800, 160),
        new TabletDisplayTier("1600x900@180", "Laptop Balanced Tablet (1600x900 @ 180 dpi)", 1600, 900, 180),
        new TabletDisplayTier("1920x1080@200", "Full HD Tablet (1920x1080 @ 200 dpi)", 1920, 1080, 200)
    ];

    public static double ComputeSmallestWidthDp(int widthPx, int heightPx, int densityDpi)
    {
        if (widthPx <= 0 || heightPx <= 0 || densityDpi <= 0)
        {
            return 0;
        }
        return Math.Round(Math.Min(widthPx, heightPx) * 160.0 / densityDpi, 1);
    }

    public static bool MeetsTabletSmallestWidth(int widthPx, int heightPx, int densityDpi)
        => ComputeSmallestWidthDp(widthPx, heightPx, densityDpi) >= 600.0;

    public static TabletDisplayTier ResolveTier(string? tierIdOrNull)
    {
        if (!string.IsNullOrWhiteSpace(tierIdOrNull))
        {
            var match = SupportedTiers.FirstOrDefault(t =>
                t.Id.Equals(tierIdOrNull.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }
        return SupportedTiers[1]; // Default: 1600x900@180 (sw=800dp)
    }

    public static TabletDisplayTier SelectTierForHostViewport(double viewportWidthDip, double viewportHeightDip, double dpiScale = 1.0)
    {
        var physicalWidth = Math.Max(1, viewportWidthDip) * Math.Max(1.0, dpiScale);
        var physicalHeight = Math.Max(1, viewportHeightDip) * Math.Max(1.0, dpiScale);

        if (physicalWidth < 1380 || physicalHeight < 780)
        {
            return SupportedTiers[0]; // 1280x800@160 (sw800dp)
        }
        if (physicalWidth >= 1840 && physicalHeight >= 1000)
        {
            return SupportedTiers[2]; // 1920x1080@200 (sw864dp)
        }
        return SupportedTiers[1]; // 1600x900@180 (sw800dp)
    }

    public static string BuildWmCommands(int widthPx, int heightPx, int densityDpi)
    {
        var safeDpi = densityDpi;
        if (!MeetsTabletSmallestWidth(widthPx, heightPx, safeDpi))
        {
            safeDpi = Math.Clamp((int)Math.Floor(Math.Min(widthPx, heightPx) * 160.0 / 600.0), 120, 240);
        }
        return $"wm size {widthPx}x{heightPx}; wm density {safeDpi}";
    }

    public static void ApplyTierToConfig(RuntimeConfig config, TabletDisplayTier tier)
    {
        config.TabletResolutionTier = tier.Id;
        config.DisplayWidth = tier.WidthPx;
        config.DisplayHeight = tier.HeightPx;
        config.DisplayDpi = tier.DensityDpi;
    }
}
