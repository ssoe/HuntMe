using HuntMe.Models;

namespace HuntMe.Services;

public enum CyclePhase
{
    Alive = 0,
    Capped = 1,
    Open = 2,
    Cooldown = 3,
    Unknown = 4,
}

public sealed record ComputedCycle(
    CyclePhase Phase,
    bool IsPostMaint,
    float Progress01,
    double RawPercent, // 0..100 for Closed/Open, >100 for Capped (e.g. 627%)
    string BarLabel,
    string EtaText,
    double SortScore,
    DateTimeOffset? CycleStartAt,
    DateTimeOffset? MinOpenAt,
    DateTimeOffset? MaxOpenAt
);

public static class RespawnCalculator
{
    public static ComputedCycle Compute(
        HuntMobDto mob,
        MobCycleStateDto? state,
        DateTimeOffset? maintAt,
        DateTimeOffset nowUtc)
    {
        if (state != null && state.Status.Equals("alive", StringComparison.OrdinalIgnoreCase))
        {
            var hp01 = state.MaxHp > 0 ? Math.Clamp((float)state.CurrentHp / state.MaxHp, 0f, 1f) : 1f;
            var label = state.MaxHp > 0 ? $"ALIVE {hp01 * 100f:F1}% ({state.Players}p)" : "ALIVE";
            var ago = FormatShortSpan(nowUtc - (state.LastSpawnedAt ?? state.LastSeenAt));
            return new ComputedCycle(
                CyclePhase.Alive, false, hp01, hp01 * 100.0, label, $"Up {ago}",
                -1000.0 - hp01, state.LastKilledAt, null, null);
        }

        DateTimeOffset? startAt = state?.LastKilledAt;
        bool isPostMaint = false;

        if (maintAt.HasValue && (!startAt.HasValue || maintAt.Value > startAt.Value))
        {
            startAt = maintAt.Value;
            isPostMaint = true;
        }

        if (!startAt.HasValue)
        {
            return new ComputedCycle(
                CyclePhase.Unknown, false, 0f, 0.0, "UNKNOWN", "No kill recorded",
                999999.0, null, null, null);
        }

        long minSec = isPostMaint ? mob.MaintMinSec : mob.NormalMinSec;
        long maxSec = isPostMaint ? mob.MaintMaxSec : mob.NormalMaxSec;
        if (minSec <= 0 || maxSec < minSec)
        {
            return new ComputedCycle(
                CyclePhase.Unknown, isPostMaint, 0f, 0.0, "UNKNOWN", "No timer data",
                999999.0, startAt, null, null);
        }

        var elapsedSec = (nowUtc - startAt.Value).TotalSeconds;
        var minOpenAt = startAt.Value.AddSeconds(minSec);
        var maxOpenAt = startAt.Value.AddSeconds(maxSec);
        var maintTag = isPostMaint ? " [M]" : string.Empty;

        if (elapsedSec < minSec)
        {
            var pct = Math.Clamp((elapsedSec / minSec) * 100.0, 0.0, 100.0);
            var rem = minOpenAt - nowUtc;
            return new ComputedCycle(
                CyclePhase.Cooldown,
                isPostMaint,
                (float)(pct / 100.0),
                pct,
                $"CLOSED {pct:F0}%{maintTag}",
                $"Opens in {FormatShortSpan(rem)} ({minOpenAt.ToLocalTime():HH:mm})",
                1000.0 + rem.TotalSeconds,
                startAt,
                minOpenAt,
                maxOpenAt);
        }

        var openSpanSec = (double)(maxSec - minSec);
        var openPct = openSpanSec > 0
            ? Math.Max(0.0, ((elapsedSec - minSec) / openSpanSec) * 100.0)
            : 100.0;

        if (elapsedSec < maxSec)
        {
            var rem = maxOpenAt - nowUtc;
            return new ComputedCycle(
                CyclePhase.Open,
                isPostMaint,
                (float)Math.Clamp(openPct / 100.0, 0.0, 1.0),
                openPct,
                $"OPEN {openPct:F0}%{maintTag}",
                $"Max in {FormatShortSpan(rem)} ({maxOpenAt.ToLocalTime():HH:mm})",
                100.0 - openPct,
                startAt,
                minOpenAt,
                maxOpenAt);
        }

        var over = nowUtc - maxOpenAt;
        return new ComputedCycle(
            CyclePhase.Capped,
            isPostMaint,
            1f,
            openPct,
            $"CAPPED {openPct:F0}%{maintTag}",
            $"Maxed +{FormatShortSpan(over)}",
            -100.0 - over.TotalHours,
            startAt,
            minOpenAt,
            maxOpenAt);
    }

    public static (float MapX, float MapY) WorldToMap(double worldX, double worldY, ZoneDto zone)
    {
        double c = zone.SizeFactor / 100.0;
        double mx = (41.0 / c) * (((worldX + zone.OffsetX) * c + 1024.0) / 2048.0) + 1.0;
        double my = (41.0 / c) * (((worldY + zone.OffsetY) * c + 1024.0) / 2048.0) + 1.0;
        return ((float)mx, (float)my);
    }

    public static string ExpansionShortName(byte expansion) => expansion switch
    {
        2 => "ARR",
        3 => "HW",
        4 => "StB",
        5 => "ShB",
        6 => "EW",
        7 => "DT",
        _ => $"Ex{expansion}",
    };

    public static string FormatShortSpan(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalDays >= 1) return $"{(int)span.TotalDays}d {span.Hours}h";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours}h {span.Minutes}m";
        if (span.TotalMinutes >= 1) return $"{(int)span.TotalMinutes}m";
        return $"{span.Seconds}s";
    }

    public static string FormatRelativeDate(DateTimeOffset targetUtc, DateTimeOffset nowUtc)
    {
        var localTarget = targetUtc.ToLocalTime();
        var localNow = nowUtc.ToLocalTime();
        var dayDiff = (localTarget.Date - localNow.Date).Days;

        string dayLabel = dayDiff switch
        {
            0 => "today",
            -1 => "yesterday",
            1 => "tomorrow",
            < -1 => $"{-dayDiff} days ago",
            > 1 => $"in {dayDiff} days",
        };

        return $"{dayLabel}, {localTarget:yyyy-MM-dd @ HH:mm}";
    }
}
