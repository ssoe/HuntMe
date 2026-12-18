using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace HuntMe.Services;

public sealed class KillTargetEntry
{
    public string EnglishName { get; }
    public string DisplayName { get; internal set; }
    public int Quota { get; }
    public int Count { get; internal set; }

    public KillTargetEntry(string englishName, int quota)
    {
        EnglishName = englishName;
        DisplayName = englishName;
        Quota = quota;
    }
}

public sealed class SRankKillCounter
{
    public uint MobId { get; }
    public uint TerritoryId { get; }
    public byte Expansion { get; }
    public string SRankName { get; }
    public string ZoneName { get; }
    public IReadOnlyList<KillTargetEntry> Targets { get; }

    internal Dictionary<uint, KillTargetEntry> TargetsByNameId { get; } = new();

    public SRankKillCounter(
        uint mobId,
        uint territoryId,
        byte expansion,
        string sRankName,
        string zoneName,
        params KillTargetEntry[] targets)
    {
        MobId = mobId;
        TerritoryId = territoryId;
        Expansion = expansion;
        SRankName = sRankName;
        ZoneName = zoneName;
        Targets = targets;
    }

    public void Reset()
    {
        foreach (var t in Targets)
        {
            t.Count = 0;
        }
    }
}

/// <summary>
/// Tracks visible deaths of S-Rank kill-trigger mobs locally by polling IObjectTable on IFramework.Update
/// and matching IBattleNpc.NameId against Lumina BNpcName IDs (100% client-side, language-independent,
/// and catches kills by any nearby player regardless of chat log filters).
/// </summary>
public sealed class KillCounterService : IDisposable
{
    private const long PollIntervalMs = 100;

    private readonly Configuration config;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IFramework framework;
    private readonly IPluginLog log;

    private readonly List<SRankKillCounter> counters;
    private readonly Dictionary<uint, SRankKillCounter> counterByMobId;
    private readonly Dictionary<uint, SRankKillCounter> counterByTerritoryId;

    private readonly HashSet<uint> countedDeadEntityIds = new();
    private uint trackedTerritoryId;
    private bool seedInitialCorpses = true;
    private long lastPollMs;
    private long lastUiVisibleMs;

    public KillCounterService(
        Configuration config,
        IClientState clientState,
        IObjectTable objectTable,
        IDataManager dataManager,
        IFramework framework,
        IPluginLog log)
    {
        this.config = config;
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.framework = framework;
        this.log = log;

        counters =
        [
            new SRankKillCounter(
                mobId: 10618, territoryId: 957, expansion: 6, sRankName: "Sphatika", zoneName: "Thavnair",
                new KillTargetEntry("Asvattha", 100),
                new KillTargetEntry("Pisaca", 100),
                new KillTargetEntry("Vajralangula", 100)),
            new SRankKillCounter(
                mobId: 10620, territoryId: 959, expansion: 6, sRankName: "Ruminator", zoneName: "Mare Lamentorum",
                new KillTargetEntry("Thinker", 100),
                new KillTargetEntry("Wanderer", 100),
                new KillTargetEntry("Weeper", 100)),
            new SRankKillCounter(
                mobId: 8890, territoryId: 817, expansion: 5, sRankName: "Ixtab", zoneName: "The Rak'tika Greatwood",
                new KillTargetEntry("Cracked Ronkan Doll", 100),
                new KillTargetEntry("Cracked Ronkan Thorn", 100),
                new KillTargetEntry("Cracked Ronkan Vessel", 100)),
            new SRankKillCounter(
                mobId: 5984, territoryId: 613, expansion: 4, sRankName: "Okina", zoneName: "The Ruby Sea",
                new KillTargetEntry("Yumemi", 100),
                new KillTargetEntry("Naked Yumemi", 100)),
            new SRankKillCounter(
                mobId: 5987, territoryId: 612, expansion: 4, sRankName: "Udumbara", zoneName: "The Fringes",
                new KillTargetEntry("Leshy", 100),
                new KillTargetEntry("Diakka", 100)),
            new SRankKillCounter(
                mobId: 4380, territoryId: 402, expansion: 3, sRankName: "Leucrotta", zoneName: "Azys Lla",
                new KillTargetEntry("Allagan Chimera", 50),
                new KillTargetEntry("Lesser Hydra", 50),
                new KillTargetEntry("Meracydian Vouivre", 50)),
            new SRankKillCounter(
                mobId: 2961, territoryId: 147, expansion: 2, sRankName: "Minhocao", zoneName: "Northern Thanalan",
                new KillTargetEntry("Earth Sprite", 100)),
        ];

        counterByMobId = counters.ToDictionary(c => c.MobId);
        counterByTerritoryId = counters.ToDictionary(c => c.TerritoryId);

        ResolveBNpcNameIds(dataManager);

        trackedTerritoryId = clientState.TerritoryType;
        clientState.TerritoryChanged += OnTerritoryChanged;
        clientState.Login += OnSessionBoundary;
        framework.Update += OnFrameworkUpdate;
    }

    public IReadOnlyList<SRankKillCounter> Counters => counters;

    public bool HasCounterForMob(uint mobId) => counterByMobId.ContainsKey(mobId);

    public SRankKillCounter? GetCounterForMob(uint mobId) =>
        counterByMobId.TryGetValue(mobId, out var c) ? c : null;

    public SRankKillCounter? GetCounterForTerritory(uint territoryId) =>
        counterByTerritoryId.TryGetValue(territoryId, out var c) ? c : null;

    public bool IsInCounterZone(SRankKillCounter counter) =>
        clientState.TerritoryType == counter.TerritoryId;

    /// <summary>Called by embedded/pop-out counter UI while visible on screen.</summary>
    public void NotifyUiVisible()
    {
        lastUiVisibleMs = Environment.TickCount64;
    }

    private void ResolveBNpcNameIds(IDataManager dataManager)
    {
        var enSheet = dataManager.GetExcelSheet<BNpcName>(ClientLanguage.English)
                      ?? dataManager.GetExcelSheet<BNpcName>();
        var localSheet = dataManager.GetExcelSheet<BNpcName>();
        if (enSheet == null)
        {
            log.Warning("KillCounterService: BNpcName sheet unavailable; kill counter disabled.");
            return;
        }

        // Index target entries by lowercase English singular name for a single fast pass over BNpcName.
        var byLowerName = new Dictionary<string, List<(SRankKillCounter Counter, KillTargetEntry Target)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var counter in counters)
        {
            foreach (var target in counter.Targets)
            {
                if (!byLowerName.TryGetValue(target.EnglishName, out var list))
                {
                    list = [];
                    byLowerName[target.EnglishName] = list;
                }
                list.Add((counter, target));
            }
        }

        int resolvedLinks = 0;
        foreach (var row in enSheet)
        {
            if (row.RowId == 0) continue;
            var singular = row.Singular.ExtractText().Trim();
            if (string.IsNullOrEmpty(singular)) continue;

            if (!byLowerName.TryGetValue(singular, out var matches)) continue;

            string? localized = null;
            if (localSheet != null && localSheet.TryGetRow(row.RowId, out var localRow))
            {
                var locText = localRow.Singular.ExtractText().Trim();
                if (!string.IsNullOrEmpty(locText))
                {
                    // Capitalize first letter nicely (FFXIV BNpcName singulars are often lowercase).
                    localized = char.ToUpper(locText[0]) + locText[1..];
                }
            }

            foreach (var (counter, target) in matches)
            {
                counter.TargetsByNameId[row.RowId] = target;
                resolvedLinks++;
                if (!string.IsNullOrEmpty(localized) && target.DisplayName == target.EnglishName)
                {
                    target.DisplayName = localized;
                }
            }
        }

        log.Debug("KillCounterService resolved {Links} BNpcName IDs across {Count} S-Rank kill counters", resolvedLinks, counters.Count);
    }

    private void OnTerritoryChanged(uint newTerritoryId)
    {
        trackedTerritoryId = newTerritoryId;
        countedDeadEntityIds.Clear();
        seedInitialCorpses = true;
    }

    private void OnSessionBoundary()
    {
        trackedTerritoryId = clientState.TerritoryType;
        countedDeadEntityIds.Clear();
        seedInitialCorpses = true;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        long nowMs = Environment.TickCount64;
        if (nowMs - lastPollMs < PollIntervalMs) return;
        lastPollMs = nowMs;

        uint territoryId = clientState.TerritoryType;
        if (territoryId != trackedTerritoryId)
        {
            trackedTerritoryId = territoryId;
            countedDeadEntityIds.Clear();
            seedInitialCorpses = true;
        }

        if (!counterByTerritoryId.TryGetValue(territoryId, out var counter) || counter.TargetsByNameId.Count == 0)
        {
            return;
        }

        bool uiRecentlyVisible = (nowMs - lastUiVisibleMs) < 1000;
        bool shouldCount = config.CountKillsInBackground || uiRecentlyVisible;

        foreach (var obj in objectTable)
        {
            if (obj is not IBattleNpc npc) continue;
            uint entityId = npc.EntityId;
            if (entityId == 0) continue;

            if (!counter.TargetsByNameId.TryGetValue(npc.NameId, out var target)) continue;

            if (!npc.IsDead && npc.CurrentHp > 0)
            {
                // Mob is alive -> allow counting again if an EntityId is ever reused on respawn.
                countedDeadEntityIds.Remove(entityId);
            }
            else if (countedDeadEntityIds.Add(entityId))
            {
                if (!seedInitialCorpses && shouldCount)
                {
                    target.Count++;
                }
            }
        }

        seedInitialCorpses = false;
    }

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        clientState.Login -= OnSessionBoundary;
    }
}
