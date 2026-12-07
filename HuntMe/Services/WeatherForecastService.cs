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

/// <summary>
/// Purely local, deterministic FFXIV Eorzean Time, Moon Phase, and Weather Forecast engine
/// backed by Lumina's TerritoryType, WeatherRate, and Weather sheets.
/// </summary>
public sealed class WeatherForecastService
{
    private const double EorzeaSecondsPerRealSecond = 1440.0 / 70.0; // 20.57142857...
    private const long RealSecondsPerEorzeanHour = 175;
    private const long RealSecondsPerEorzeanDay = 4200;
    private const long RealSecondsPerWeatherWindow = 1400; // 8 Eorzean hours = 23m 20s

    private readonly IDataManager dataManager;

    public WeatherForecastService(IDataManager dataManager)
    {
        this.dataManager = dataManager;
    }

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

    public IReadOnlyList<WeatherWindow> GetZoneForecast(uint territoryId, DateTimeOffset utcNow, int windowCount = 6)
    {
        var terrSheet = dataManager.GetExcelSheet<TerritoryType>();
        var rateSheet = dataManager.GetExcelSheet<WeatherRate>();
        var weatherSheet = dataManager.GetExcelSheet<Weather>();

        if (terrSheet == null || rateSheet == null || weatherSheet == null)
            return Array.Empty<WeatherWindow>();

        if (!terrSheet.TryGetRow(territoryId, out var terr))
            return Array.Empty<WeatherWindow>();

        var rateRowId = terr.WeatherRate.RowId;
        if (rateRowId == 0 || !rateSheet.TryGetRow(rateRowId, out var weatherRate))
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
