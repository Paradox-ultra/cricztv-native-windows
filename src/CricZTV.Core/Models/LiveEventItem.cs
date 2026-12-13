using System.Globalization;

namespace CricZTV.Core.Models;

public enum EventLifecycleStatus
{
    Live,
    Upcoming,
    Finished
}

/// <summary>
/// Live / Upcoming / Finished sports event model mirroring wb.e and cc.a/cc.b timing rules.
/// </summary>
public sealed class LiveEventItem
{
    public string Sport { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string EventLogoUrl { get; set; } = string.Empty;
    public string TeamAName { get; set; } = string.Empty;
    public string TeamBName { get; set; } = string.Empty;
    public string TeamAFlagUrl { get; set; } = string.Empty;
    public string TeamBFlagUrl { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public string LinksEndpoint { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty; // dd/MM/yyyy (UTC in live backend)
    public string StartTime { get; set; } = string.Empty; // HH:mm:ss (UTC in live backend)
    public string? EndDate { get; set; }
    public string? EndTime { get; set; }
    public int HotFlag { get; set; } = -1; // 1 = HOT ribbon visible
    public List<string> LinkNames { get; set; } = new();

    public bool IsHot => HotFlag == 1;

    /// <summary>
    /// Computes event lifecycle status against UTC (cc.a.f/p/q/r timezone in the APK).
    /// </summary>
    public EventLifecycleStatus ComputeStatus(DateTimeOffset now, TimeSpan? sourceOffset = null)
    {
        var offset = sourceOffset ?? TimeSpan.Zero; // CricZ backend feed dates/times are UTC
        var nowInSource = now.ToOffset(offset).DateTime;

        if (TryParseDateTime(EndDate, EndTime, out var endDt) && nowInSource > endDt)
        {
            return EventLifecycleStatus.Finished;
        }

        if (TryParseDateTime(StartDate, StartTime, out var startDt))
        {
            return nowInSource >= startDt
                ? EventLifecycleStatus.Live
                : EventLifecycleStatus.Upcoming;
        }

        return EventLifecycleStatus.Upcoming;
    }

    public bool IsWithinNext24Hours(DateTimeOffset now, TimeSpan? sourceOffset = null)
    {
        var offset = sourceOffset ?? TimeSpan.Zero;
        var nowInSource = now.ToOffset(offset).DateTime;
        if (!TryParseDateTime(StartDate, StartTime, out var startDt)) return false;
        var delta = startDt - nowInSource;
        return delta >= TimeSpan.Zero && delta <= TimeSpan.FromHours(24);
    }

    public DateTime? GetStartUtc(TimeSpan? sourceOffset = null)
    {
        if (!TryParseDateTime(StartDate, StartTime, out var startDt)) return null;
        var offset = sourceOffset ?? TimeSpan.Zero;
        return new DateTimeOffset(startDt, offset).UtcDateTime;
    }

    public (string LocalDate, string LocalTime) FormatLocalStart(TimeZoneInfo? targetTimeZone = null, TimeSpan? sourceOffset = null)
    {
        if (!TryParseDateTime(StartDate, StartTime, out var startDt))
            return (StartDate, StartTime);

        var offset = sourceOffset ?? TimeSpan.Zero;
        var dto = new DateTimeOffset(startDt, offset);
        var local = TimeZoneInfo.ConvertTime(dto, targetTimeZone ?? TimeZoneInfo.Local);
        return (local.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                local.ToString("hh:mm tt", CultureInfo.InvariantCulture));
    }

    public string FormatStatusText(DateTimeOffset now, TimeSpan? sourceOffset = null)
    {
        var offset = sourceOffset ?? TimeSpan.Zero;
        var nowInSource = now.ToOffset(offset).DateTime;
        var status = ComputeStatus(now, sourceOffset);

        if (status == EventLifecycleStatus.Finished)
        {
            return "Event Finished";
        }

        if (!TryParseDateTime(StartDate, StartTime, out var startDt))
        {
            return string.Empty;
        }

        if (status == EventLifecycleStatus.Live)
        {
            var elapsed = nowInSource - startDt;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            return $"{(int)elapsed.TotalHours % 24:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        }

        var remaining = startDt - nowInSource;
        if (remaining.TotalDays >= 1)
        {
            return $"Starts in {(int)remaining.TotalDays} days";
        }
        if (remaining.TotalHours >= 1)
        {
            return $"Starts in {(int)remaining.TotalHours} hours";
        }
        if (remaining.TotalMinutes >= 1)
        {
            return $"{remaining.Minutes:D2}:{remaining.Seconds:D2}";
        }
        return $"00:{Math.Max(0, remaining.Seconds):D2}";
    }

    public static bool TryParseDateTime(string? dateStr, string? timeStr, out DateTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(dateStr) || string.IsNullOrWhiteSpace(timeStr))
        {
            return false;
        }

        var combined = $"{dateStr.Trim()} {timeStr.Trim()}";
        string[] formats =
        [
            "dd/MM/yyyy HH:mm:ss",
            "dd/MM/yyyy HH:mm",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm"
        ];
        return DateTime.TryParseExact(combined, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }
}
