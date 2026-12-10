using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace HuntMe.Services;

public sealed record WeatherWindow(
    string WeatherName,
    uint WeatherId,
    int EorzeanStartHour,
    DateTimeOffset RealStartUtc,
    DateTimeOffset RealEndUtc,
    bool IsCurrent
);

public sealed record EorzeanClockInfo(
    int EorzeanHour,
    int EorzeanMinute,
    int MoonDay, // 1..32 (1..4 = New Moon, 17..20 = Full Moon)
    string MoonPhaseName,
    bool IsNewMoon,
    bool IsFullMoon,
    TimeSpan TimeUntilNextNewMoon,
    TimeSpan TimeUntilNextFullMoon
);

public sealed record SpawnConditionWindow(
    bool IsActive,
    DateTimeOffset ActiveStartUtc,
    DateTimeOffset ActiveEndUtc,
    string ConditionLabel
);

/// <summary>
/// Purely local, deterministic FFXIV Eorzean Time, Moon Phase, Weather Forecast,
/// and S-Rank weather/moon spawn condition engine backed by Lumina sheets.
/// </summary>
public sealed class WeatherForecastService
{
    public const uint MobLaideronnette = 2953;
    public const uint MobMindflayer = 2955;
    public const uint MobThousandCastTheda = 2956;
    public const uint MobZonaSeeker = 2957;
    public const uint MobCroqueMitaine = 2962;
    public const uint MobCroakadile = 2963;
    public const uint MobTheGarlok = 2964;
    public const uint MobBonnacon = 2965;
    public const uint MobOkina = 5984;
    public const uint MobGamma = 5985;
    public const uint MobBurfurlur = 10617;
    public const uint MobKirlirger = 13360;

    private const uint WeatherClearSkies = 1;
    private const uint WeatherFairSkies = 2;
    private const uint WeatherFog = 4;
    private const uint WeatherRain = 7;
    private const uint WeatherShowers = 8;

    private const double EorzeaSecondsPerRealSecond = 1440.0 / 70.0; // 20.57142857...
    private const long RealSecondsPerEorzeanHour = 175;
    private const long RealSecondsPerEorzeanDay = 4200;
    private const long RealSecondsPerWeatherWindow = 1400; // 8 Eorzean hours = 23m 20s

    private readonly IDataManager dataManager;
    private readonly Dictionary<uint, (long ComputedAtUnix, SpawnConditionWindow? Window)> conditionCache = new();

    public WeatherForecastService(IDataManager dataManager)
    {
        this.dataManager = dataManager;
    }

    public static bool HasTrackedCondition(uint mobId) => mobId is
        MobLaideronnette or MobTheGarlok or MobMindflayer or MobCroakadile or MobKirlirger
        or MobThousandCastTheda or MobZonaSeeker
        or MobOkina or MobGamma or MobCroqueMitaine or MobBonnacon or MobBurfurlur;

    public static bool NeedsWeatherTable(uint mobId) => mobId is
        MobLaideronnette or MobTheGarlok or MobKirlirger or MobZonaSeeker or MobBurfurlur;

    public static bool NeedsMoonInfo(uint mobId) => mobId is
        MobMindflayer or MobCroakadile or MobKirlirger or MobOkina;

    public static bool NeedsEorzeanTimeInfo(uint mobId) => mobId is
        MobMindflayer or MobCroakadile or MobKirlirger or MobOkina or MobGamma
        or MobThousandCastTheda or MobCroqueMitaine or MobBonnacon or MobBurfurlur;

    public static bool IsWeatherMatchingMob(uint mobId, uint weatherId) => mobId switch
    {
        MobLaideronnette => weatherId == WeatherRain,
        MobTheGarlok => weatherId != WeatherRain && weatherId != WeatherShowers,
        MobKirlirger => weatherId == WeatherFog,
        MobZonaSeeker or MobBurfurlur => weatherId is WeatherClearSkies or WeatherFairSkies,
        _ => false,
    };

    public EorzeanClockInfo GetEorzeanClock(DateTimeOffset utcNow)
    {
        long unixSec = utcNow.ToUnixTimeSeconds();
        long eorzeaTotalSec = (long)(unixSec * EorzeaSecondsPerRealSecond);

        int etHour = (int)((eorzeaTotalSec / 3600) % 24);
        int etMin = (int)((eorzeaTotalSec / 60) % 60);

        long totalEorzeaDays = unixSec / RealSecondsPerEorzeanDay;
        int moonDay = (int)(totalEorzeaDays % 32) + 1; // 1..32
        double secIntoDay = unixSec % RealSecondsPerEorzeanDay;

        bool isNewMoon = moonDay is >= 1 and <= 4;
        bool isFullMoon = moonDay is >= 17 and <= 20;

        string moonName = moonDay switch
        {
            >= 1 and <= 4 => "New Moon",
            >= 5 and <= 16 => "Waxing",
            >= 17 and <= 20 => "Full Moon",
            _ => "Waning",
        };

        var toNewMoon = isNewMoon
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(((32 - moonDay + 1) * RealSecondsPerEorzeanDay) - secIntoDay);

        int daysToFull = moonDay < 17 ? (17 - moonDay) : (32 - moonDay + 17);
        var toFullMoon = isFullMoon
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds((daysToFull * RealSecondsPerEorzeanDay) - secIntoDay);

        return new EorzeanClockInfo(etHour, etMin, moonDay, moonName, isNewMoon, isFullMoon, toNewMoon, toFullMoon);
    }

    /// <summary>
    /// Computes the active or next upcoming spawn condition window for weather/moon-gated S-Ranks
    /// (Laideronnette, The Garlok, Mindflayer, Croakadile, Kirlirger the Abhorrent).
    /// Results are cached briefly to keep per-frame UI rendering allocation-free.
    /// </summary>
    public SpawnConditionWindow? GetSpawnConditionWindow(uint mobId, uint territoryId, DateTimeOffset utcNow)
    {
        if (!HasTrackedCondition(mobId)) return null;

        long nowUnix = utcNow.ToUnixTimeSeconds();
        if (conditionCache.TryGetValue(mobId, out var cached))
        {
            bool stillFresh = (nowUnix - cached.ComputedAtUnix) < 15;
            if (stillFresh && cached.Window != null)
            {
                bool crossedStart = !cached.Window.IsActive && nowUnix >= cached.Window.ActiveStartUtc.ToUnixTimeSeconds();
                bool crossedEnd = nowUnix >= cached.Window.ActiveEndUtc.ToUnixTimeSeconds();
                if (!crossedStart && !crossedEnd)
                {
                    return cached.Window;
                }
            }
            else if (stillFresh && cached.Window == null)
            {
                return null;
            }
        }

        SpawnConditionWindow? result = mobId switch
        {
            MobLaideronnette => ComputeWeatherStreakCondition(
                territoryId, nowUnix,
                isMatching: wid => wid == WeatherRain,
                requiredDurationSec: 30 * 60,
                maxLookbackWindows: 20,
                label: "30m continuous Rain"),

            MobTheGarlok => ComputeWeatherStreakCondition(
                territoryId, nowUnix,
                isMatching: wid => wid != WeatherRain && wid != WeatherShowers,
                requiredDurationSec: 200 * 60,
                maxLookbackWindows: 30,
                label: "200m dry (no Rain/Showers)"),

            MobMindflayer => ComputeMindflayerCondition(nowUnix),
            MobCroakadile => ComputeCroakadileCondition(nowUnix),
            MobKirlirger => ComputeKirlirgerCondition(territoryId, nowUnix),
            MobThousandCastTheda => ComputeDailyEorzeanHourCondition(
                nowUnix, startEtHour: 17, endEtHour: 21,
                label: "Judgeray (ET 17:00–21:00)"),
            MobZonaSeeker => ComputeWeatherStreakCondition(
                territoryId, nowUnix,
                isMatching: wid => wid is WeatherClearSkies or WeatherFairSkies,
                requiredDurationSec: 0,
                maxLookbackWindows: 20,
                label: "Glimmerscale (Clear / Fair Skies)"),
            MobOkina => ComputeOkinaCondition(nowUnix),
            MobGamma => ComputeDailyEorzeanHourCondition(
                nowUnix, startEtHour: 17, endEtHour: 8,
                label: "Night (ET 17:00–08:00)"),
            MobCroqueMitaine => ComputeDailyEorzeanHourCondition(
                nowUnix, startEtHour: 19, endEtHour: 22,
                label: "Grade 3 La Noscean Topsoil (ET 19:00–22:00)"),
            MobBonnacon => ComputeDailyEorzeanHourCondition(
                nowUnix, startEtHour: 8, endEtHour: 11,
                label: "La Noscean Leeks (ET 08:00–11:00)"),
            MobBurfurlur => ComputeBurfurlurCondition(territoryId, nowUnix),
            _ => null,
        };

        conditionCache[mobId] = (nowUnix, result);
        return result;
    }

    public IReadOnlyList<WeatherWindow> GetZoneForecast(uint territoryId, DateTimeOffset utcNow, int windowCount = 6)
    {
        if (!TryGetWeatherRate(territoryId, out var weatherRate))
            return Array.Empty<WeatherWindow>();

        var weatherSheet = dataManager.GetExcelSheet<Weather>();
        if (weatherSheet == null)
            return Array.Empty<WeatherWindow>();

        long unixSec = utcNow.ToUnixTimeSeconds();
        long currentWindowStartUnix = (unixSec / RealSecondsPerWeatherWindow) * RealSecondsPerWeatherWindow;

        var list = new List<WeatherWindow>(windowCount);
        for (int i = 0; i < windowCount; i++)
        {
            long winStartUnix = currentWindowStartUnix + (i * RealSecondsPerWeatherWindow);
            long winEndUnix = winStartUnix + RealSecondsPerWeatherWindow;

            int target = CalculateWeatherTarget(winStartUnix);
            uint weatherId = ResolveWeatherId(weatherRate, target);
            string weatherName = weatherSheet.TryGetRow(weatherId, out var w)
                ? w.Name.ExtractText().Trim()
                : $"Weather #{weatherId}";

            int etStartHour = (int)(((winStartUnix / RealSecondsPerEorzeanHour) % 24));
            list.Add(new WeatherWindow(
                WeatherName: weatherName,
                WeatherId: weatherId,
                EorzeanStartHour: etStartHour,
                RealStartUtc: DateTimeOffset.FromUnixTimeSeconds(winStartUnix),
                RealEndUtc: DateTimeOffset.FromUnixTimeSeconds(winEndUnix),
                IsCurrent: i == 0
            ));
        }
        return list;
    }

    private SpawnConditionWindow? ComputeWeatherStreakCondition(
        uint territoryId,
        long nowUnix,
        Func<uint, bool> isMatching,
        long requiredDurationSec,
        int maxLookbackWindows,
        string label)
    {
        if (!TryGetWeatherRate(territoryId, out var weatherRate))
            return null;

        long curWinStart = (nowUnix / RealSecondsPerWeatherWindow) * RealSecondsPerWeatherWindow;

        // Walk backward to locate the beginning of any currently active streak
        long scanStart = curWinStart;
        for (int back = 0; back < maxLookbackWindows; back++)
        {
            long prevWin = scanStart - RealSecondsPerWeatherWindow;
            uint prevWid = ResolveWeatherId(weatherRate, CalculateWeatherTarget(prevWin));
            if (!isMatching(prevWid)) break;
            scanStart = prevWin;
        }

        const int maxForwardWindows = 900; // ~14.5 real-time days
        long? streakStart = null;
        long win = scanStart;

        for (int i = 0; i < maxForwardWindows; i++, win += RealSecondsPerWeatherWindow)
        {
            uint wid = ResolveWeatherId(weatherRate, CalculateWeatherTarget(win));
            if (isMatching(wid))
            {
                streakStart ??= win;
            }
            else if (streakStart.HasValue)
            {
                long activeStart = streakStart.Value + requiredDurationSec;
                long activeEnd = win;
                if (activeStart < activeEnd && activeEnd > nowUnix)
                {
                    return new SpawnConditionWindow(
                        IsActive: nowUnix >= activeStart,
                        ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(activeStart),
                        ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(activeEnd),
                        ConditionLabel: label);
                }
                streakStart = null;
            }
        }

        if (streakStart.HasValue)
        {
            long activeStart = streakStart.Value + requiredDurationSec;
            if (activeStart < win && win > nowUnix)
            {
                return new SpawnConditionWindow(
                    IsActive: nowUnix >= activeStart,
                    ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(activeStart),
                    ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(win),
                    ConditionLabel: label);
            }
        }

        return null;
    }

    private static SpawnConditionWindow ComputeMindflayerCondition(long nowUnix)
    {
        // New Moon (Moon Days 1..4): Day 1 00:00–03:00 ET, then 17:00–03:00 ET across nights of the 4-day New Moon
        long curDay = nowUnix / RealSecondsPerEorzeanDay;
        long cycleBase = (curDay / 32) * 32;

        for (int c = 0; c <= 1; c++)
        {
            long baseDay = cycleBase + (c * 32);
            ReadOnlySpan<(long Start, long End)> windows =
            [
                (baseDay * RealSecondsPerEorzeanDay, baseDay * RealSecondsPerEorzeanDay + 3 * RealSecondsPerEorzeanHour),
                (baseDay * RealSecondsPerEorzeanDay + 17 * RealSecondsPerEorzeanHour, (baseDay + 1) * RealSecondsPerEorzeanDay + 3 * RealSecondsPerEorzeanHour),
                ((baseDay + 1) * RealSecondsPerEorzeanDay + 17 * RealSecondsPerEorzeanHour, (baseDay + 2) * RealSecondsPerEorzeanDay + 3 * RealSecondsPerEorzeanHour),
                ((baseDay + 2) * RealSecondsPerEorzeanDay + 17 * RealSecondsPerEorzeanHour, (baseDay + 3) * RealSecondsPerEorzeanDay + 3 * RealSecondsPerEorzeanHour),
                ((baseDay + 3) * RealSecondsPerEorzeanDay + 17 * RealSecondsPerEorzeanHour, (baseDay + 4) * RealSecondsPerEorzeanDay),
            ];

            foreach (var (s, e) in windows)
            {
                if (e > nowUnix)
                {
                    return new SpawnConditionWindow(
                        IsActive: nowUnix >= s,
                        ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(s),
                        ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(e),
                        ConditionLabel: "New Moon Night (ET 17:00–03:00)");
                }
            }
        }

        long fallback = (cycleBase + 32) * RealSecondsPerEorzeanDay;
        return new SpawnConditionWindow(
            false,
            DateTimeOffset.FromUnixTimeSeconds(fallback),
            DateTimeOffset.FromUnixTimeSeconds(fallback + 3 * RealSecondsPerEorzeanHour),
            "New Moon Night (ET 17:00–03:00)");
    }

    private static SpawnConditionWindow ComputeCroakadileCondition(long nowUnix)
    {
        // Full Moon (Moon Days 17..20): 17:00–03:00 ET on all four nights
        long curDay = nowUnix / RealSecondsPerEorzeanDay;
        long cycleBase = (curDay / 32) * 32;

        for (int c = 0; c <= 1; c++)
        {
            long fmDay = cycleBase + (c * 32) + 16; // Day 17 (0-indexed 16)
            for (int n = 0; n < 4; n++)
            {
                long s = (fmDay + n) * RealSecondsPerEorzeanDay + 17 * RealSecondsPerEorzeanHour;
                long e = (fmDay + n + 1) * RealSecondsPerEorzeanDay + 3 * RealSecondsPerEorzeanHour;
                if (e > nowUnix)
                {
                    return new SpawnConditionWindow(
                        IsActive: nowUnix >= s,
                        ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(s),
                        ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(e),
                        ConditionLabel: "Full Moon Night (ET 17:00–03:00)");
                }
            }
        }

        long fallback = (cycleBase + 32 + 16) * RealSecondsPerEorzeanDay + 17 * RealSecondsPerEorzeanHour;
        return new SpawnConditionWindow(
            false,
            DateTimeOffset.FromUnixTimeSeconds(fallback),
            DateTimeOffset.FromUnixTimeSeconds(fallback + 10 * RealSecondsPerEorzeanHour),
            "Full Moon Night (ET 17:00–03:00)");
    }

    private static SpawnConditionWindow ComputeDailyEorzeanHourCondition(
        long nowUnix,
        int startEtHour,
        int endEtHour,
        string label)
    {
        bool wrapsMidnight = endEtHour <= startEtHour;
        long curDay = nowUnix / RealSecondsPerEorzeanDay;
        int minOffset = wrapsMidnight ? -1 : 0;

        for (int offset = minOffset; offset <= 1; offset++)
        {
            long dayBase = (curDay + offset) * RealSecondsPerEorzeanDay;
            long s = dayBase + startEtHour * RealSecondsPerEorzeanHour;
            long e = (wrapsMidnight ? dayBase + RealSecondsPerEorzeanDay : dayBase) + endEtHour * RealSecondsPerEorzeanHour;
            if (e > nowUnix)
            {
                return new SpawnConditionWindow(
                    IsActive: nowUnix >= s,
                    ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(s),
                    ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(e),
                    ConditionLabel: label);
            }
        }

        long fallbackDay = (curDay + 1) * RealSecondsPerEorzeanDay;
        long fs = fallbackDay + startEtHour * RealSecondsPerEorzeanHour;
        long fe = (wrapsMidnight ? fallbackDay + RealSecondsPerEorzeanDay : fallbackDay) + endEtHour * RealSecondsPerEorzeanHour;
        return new SpawnConditionWindow(
            false,
            DateTimeOffset.FromUnixTimeSeconds(fs),
            DateTimeOffset.FromUnixTimeSeconds(fe),
            label);
    }

    private static SpawnConditionWindow ComputeOkinaCondition(long nowUnix)
    {
        // Full Moon (Moon Days 17..20): active continuously for all 4 Eorzean days
        long curDay = nowUnix / RealSecondsPerEorzeanDay;
        long cycleBase = (curDay / 32) * 32;

        for (int c = 0; c <= 1; c++)
        {
            long fmStartDay = cycleBase + (c * 32) + 16; // Day 17 (0-indexed 16)
            long s = fmStartDay * RealSecondsPerEorzeanDay;
            long e = (fmStartDay + 4) * RealSecondsPerEorzeanDay;
            if (e > nowUnix)
            {
                return new SpawnConditionWindow(
                    IsActive: nowUnix >= s,
                    ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(s),
                    ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(e),
                    ConditionLabel: "Full Moon (Moon Days 17–20)");
            }
        }

        long fallback = (cycleBase + 32 + 16) * RealSecondsPerEorzeanDay;
        return new SpawnConditionWindow(
            false,
            DateTimeOffset.FromUnixTimeSeconds(fallback),
            DateTimeOffset.FromUnixTimeSeconds(fallback + 4 * RealSecondsPerEorzeanDay),
            "Full Moon (Moon Days 17–20)");
    }

    private SpawnConditionWindow? ComputeBurfurlurCondition(uint territoryId, long nowUnix)
    {
        // Daytime (09:00–17:00 ET) + Clear or Fair Skies in Labyrinthos.
        // Spans two weather windows: 08:00–16:00 ET (covers 09:00–16:00) and 16:00–24:00 ET (covers 16:00–17:00).
        if (!TryGetWeatherRate(territoryId, out var weatherRate))
            return null;

        long curDay = nowUnix / RealSecondsPerEorzeanDay;
        const int maxSearchDays = 200; // ~9.7 real-time days

        for (int offset = 0; offset < maxSearchDays; offset++)
        {
            long dayBase = (curDay + offset) * RealSecondsPerEorzeanDay;
            long t08 = dayBase + 8 * RealSecondsPerEorzeanHour;
            long t09 = dayBase + 9 * RealSecondsPerEorzeanHour;
            long t16 = dayBase + 16 * RealSecondsPerEorzeanHour;
            long t17 = dayBase + 17 * RealSecondsPerEorzeanHour;
            if (t17 <= nowUnix) continue;

            uint w08 = ResolveWeatherId(weatherRate, CalculateWeatherTarget(t08));
            uint w16 = ResolveWeatherId(weatherRate, CalculateWeatherTarget(t16));
            bool ok08 = w08 is WeatherClearSkies or WeatherFairSkies;
            bool ok16 = w16 is WeatherClearSkies or WeatherFairSkies;

            if (ok08 && ok16)
            {
                return new SpawnConditionWindow(
                    IsActive: nowUnix >= t09,
                    ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(t09),
                    ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(t17),
                    ConditionLabel: "Clear/Fair Skies + Day (ET 09:00–17:00)");
            }
            if (ok08 && t16 > nowUnix)
            {
                return new SpawnConditionWindow(
                    IsActive: nowUnix >= t09,
                    ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(t09),
                    ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(t16),
                    ConditionLabel: "Clear/Fair Skies + Day (ET 09:00–17:00)");
            }
            if (ok16 && t17 > nowUnix)
            {
                return new SpawnConditionWindow(
                    IsActive: nowUnix >= t16,
                    ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(t16),
                    ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(t17),
                    ConditionLabel: "Clear/Fair Skies + Day (ET 09:00–17:00)");
            }
        }

        return null;
    }

    private SpawnConditionWindow? ComputeKirlirgerCondition(uint territoryId, long nowUnix)
    {
        // New Moon (Moon Days 1..4) + Fog during 00:00–06:00 ET
        if (!TryGetWeatherRate(territoryId, out var weatherRate))
            return null;

        long curDay = nowUnix / RealSecondsPerEorzeanDay;
        const int maxSearchDays = 500; // ~24 real-time days

        for (int offset = 0; offset < maxSearchDays; offset++)
        {
            long day = curDay + offset;
            long dayInMoon = day % 32;
            if (dayInMoon > 3) continue; // Only Moon Days 1..4 (New Moon)

            long s = day * RealSecondsPerEorzeanDay; // 00:00 ET
            long e = s + 6 * RealSecondsPerEorzeanHour; // 06:00 ET
            if (e <= nowUnix) continue;

            uint wid = ResolveWeatherId(weatherRate, CalculateWeatherTarget(s));
            if (wid == WeatherFog)
            {
                return new SpawnConditionWindow(
                    IsActive: nowUnix >= s,
                    ActiveStartUtc: DateTimeOffset.FromUnixTimeSeconds(s),
                    ActiveEndUtc: DateTimeOffset.FromUnixTimeSeconds(e),
                    ConditionLabel: "New Moon + Fog (ET 00:00–06:00)");
            }
        }

        return null;
    }

    private bool TryGetWeatherRate(uint territoryId, out WeatherRate weatherRate)
    {
        weatherRate = default;
        var terrSheet = dataManager.GetExcelSheet<TerritoryType>();
        var rateSheet = dataManager.GetExcelSheet<WeatherRate>();
        if (terrSheet == null || rateSheet == null) return false;
        if (!terrSheet.TryGetRow(territoryId, out var terr)) return false;

        var rateRowId = terr.WeatherRate.RowId;
        return rateRowId != 0 && rateSheet.TryGetRow(rateRowId, out weatherRate);
    }

    /// <summary>
    /// Standard deterministic FFXIV weather hash (0..99) for a given Unix timestamp.
    /// </summary>
    public static int CalculateWeatherTarget(long unixSeconds)
    {
        long bell = unixSeconds / RealSecondsPerEorzeanHour;
        uint increment = (uint)((bell + 8 - (bell % 8)) % 24);
        uint totalDays = (uint)(unixSeconds / RealSecondsPerEorzeanDay);

        uint calcBase = totalDays * 100 + increment;
        uint step1 = (calcBase << 11) ^ calcBase;
        uint step2 = (step1 >> 8) ^ step1;
        return (int)(step2 % 100);
    }

    private static uint ResolveWeatherId(WeatherRate rate, int target)
    {
        int cumulative = 0;
        for (int i = 0; i < rate.Rate.Count && i < rate.Weather.Count; i++)
        {
            byte chance = rate.Rate[i];
            uint weatherId = rate.Weather[i].RowId;
            if (chance == 0) continue;

            cumulative += chance;
            if (target < cumulative)
            {
                return weatherId;
            }
        }
        return rate.Weather.Count > 0 ? rate.Weather[0].RowId : 0;
    }
}
