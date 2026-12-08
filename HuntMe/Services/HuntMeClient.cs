using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Dalamud.Plugin.Services;
using HuntMe.Models;

namespace HuntMe.Services;

public enum ConnectionStatus
{
    Disconnected,
    Connecting,
    Connected,
    Error,
}

/// <summary>
/// Strictly read-only background HTTP/SSE client receiving state pushed from huntme-server.
/// Never sends gameplay data or write requests to the server.
/// </summary>
public sealed class HuntMeClient : IDisposable
{
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly HttpClient http;
    private readonly object stateLock = new();

    private CancellationTokenSource? loopCts;
    private Task? loopTask;

    private string? staticEtag;
    private string? lastEventId;
    private ConnectionStatus status = ConnectionStatus.Disconnected;
    private string statusDetail = "Not connected";
    private DateTimeOffset? lastMaintenanceAt;
    private Dictionary<ushort, DateTimeOffset> worldMaintenanceAt = new();
    private Dictionary<(string Region, uint TerritoryId), byte> zoneInstanceCounts = new();

    // Active resolved character context (read locally from IPlayerState)
    private ushort activeWorldId;
    private ushort activeDcId = 7;
    private string activeRegion = "EU";
    private string activeScopeQuery = "dcIds=7";

    private Dictionary<ushort, DataCenterDto> dataCenters = new();
    private Dictionary<ushort, WorldDto> worlds = new();
    private Dictionary<uint, ZoneDto> zones = new();
    private Dictionary<uint, HuntMobDto> mobs = new();
    private Dictionary<uint, List<SpawnPointDto>> pointsByZone = new();
    private Dictionary<MobStateKey, MobCycleStateDto> mobStates = new();
    private Dictionary<MappingNodeKey, MappingNodeStateDto> mappingStates = new();

    public HuntMeClient(Configuration config, IPluginLog log)
    {
        this.config = config;
        this.log = log;
        this.http = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        activeWorldId = config.DefaultWorldId;
        activeScopeQuery = BuildScopeQueryLocked();
    }

    public (ConnectionStatus Status, string Detail, DateTimeOffset? MaintAt) GetStatus()
    {
        lock (stateLock)
        {
            return (status, statusDetail, lastMaintenanceAt);
        }
    }

    public DateTimeOffset? GetEffectiveMaintenanceAt(ushort worldId)
    {
        lock (stateLock)
        {
            DateTimeOffset? best = lastMaintenanceAt;
            if (worldId != 0 && worldMaintenanceAt.TryGetValue(worldId, out var wm))
            {
                if (!best.HasValue || wm > best.Value)
                {
                    best = wm;
                }
            }
            return best;
        }
    }

    public (ushort WorldId, ushort DcId, string Region) GetActiveScope()
    {
        lock (stateLock)
        {
            return (activeWorldId, activeDcId, activeRegion);
        }
    }

    /// <summary>
    /// Returns all real public Data Centers (EU, NA, JP, OCE) that contain playable worlds.
    /// Falls back to the standard 11 global Data Centers before the first server bundle arrives.
    /// </summary>
    public IReadOnlyList<DataCenterDto> GetAvailableDataCenters()
    {
        lock (stateLock)
        {
            var populatedDcIds = worlds.Values.Select(w => w.DcId).ToHashSet();
            var list = dataCenters.Values
                .Where(dc => populatedDcIds.Contains(dc.DcId) && dc.Region is "EU" or "NA" or "JP" or "OCE")
                .OrderBy(dc => dc.Name)
                .ToList();

            if (list.Count > 0) return list;

            return
            [
                new DataCenterDto(6, "Chaos", "EU"),
                new DataCenterDto(7, "Light", "EU"),
                new DataCenterDto(4, "Aether", "NA"),
                new DataCenterDto(8, "Crystal", "NA"),
                new DataCenterDto(11, "Dynamis", "NA"),
                new DataCenterDto(5, "Primal", "NA"),
                new DataCenterDto(1, "Elemental", "JP"),
                new DataCenterDto(2, "Gaia", "JP"),
                new DataCenterDto(3, "Mana", "JP"),
                new DataCenterDto(10, "Meteor", "JP"),
                new DataCenterDto(9, "Materia", "OCE"),
            ];
        }
    }

    /// <summary>
    /// Updates the player's current WorldId (read locally from IPlayerState).
    /// If AutoDetectPlayerScope is enabled and the character's Data Center changed,
    /// transparently restarts the read-only SSE subscription.
    /// </summary>
    public void NotifyPlayerWorld(ushort currentWorldId)
    {
        if (currentWorldId == 0) return;

        bool needsRestart = false;
        lock (stateLock)
        {
            activeWorldId = currentWorldId;
            if (worlds.TryGetValue(currentWorldId, out var w))
            {
                activeDcId = w.DcId;
                activeRegion = w.Region;
            }

            if (config.AutoDetectPlayerScope)
            {
                var nextQuery = BuildScopeQueryLocked();
                if (!string.Equals(nextQuery, activeScopeQuery, StringComparison.Ordinal))
                {
                    activeScopeQuery = nextQuery;
                    lastEventId = null;
                    needsRestart = loopCts != null;
                }
            }
        }

        if (needsRestart)
        {
            log.Info("HuntMe detected DC change to {Scope}; reconnecting read-only stream", activeScopeQuery);
            StartOrRestart();
        }
    }

    public IReadOnlyList<WorldDto> GetScopedWorlds()
    {
        lock (stateLock)
        {
            var dcSet = ResolveTargetDcIdsLocked();
            return worlds.Values
                .Where(w => dcSet.Contains(w.DcId))
                .OrderBy(w => w.DcId)
                .ThenBy(w => w.Name)
                .ToArray();
        }
    }

    public IReadOnlyList<HuntMobDto> GetSRankMobs()
    {
        lock (stateLock)
        {
            return mobs.Values
                .Where(m => m.Rank.Equals("S", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.Expansion)
                .ThenBy(m => m.Name)
                .ToArray();
        }
    }

    public HuntMobDto? GetSRankForZone(uint territoryId)
    {
        lock (stateLock)
        {
            return mobs.Values.FirstOrDefault(m =>
                m.TerritoryId == territoryId && m.Rank.Equals("S", StringComparison.OrdinalIgnoreCase));
        }
    }

    public IReadOnlyList<ZoneDto> GetZones()
    {
        lock (stateLock)
        {
            return zones.Values.OrderByDescending(z => z.Expansion).ThenBy(z => z.Name).ToArray();
        }
    }

    public ZoneDto? GetZone(uint territoryId)
    {
        lock (stateLock)
        {
            return zones.TryGetValue(territoryId, out var z) ? z : null;
        }
    }

    public IReadOnlyList<SpawnPointDto> GetSpawnPointsForZone(uint territoryId)
    {
        lock (stateLock)
        {
            return pointsByZone.TryGetValue(territoryId, out var list) ? list.ToArray() : Array.Empty<SpawnPointDto>();
        }
    }

    public IReadOnlyList<MobCycleStateDto> GetMobStatesSnapshot()
    {
        lock (stateLock)
        {
            return mobStates.Values.ToArray();
        }
    }

    public byte GetZoneInstanceCount(string region, uint territoryId)
    {
        if (string.IsNullOrEmpty(region) || territoryId == 0) return 1;
        lock (stateLock)
        {
            return zoneInstanceCounts.TryGetValue((region.ToUpperInvariant(), territoryId), out var cnt) && cnt > 1
                ? cnt
                : (byte)1;
        }
    }

    public byte GetZoneInstanceCountForWorld(ushort worldId, uint territoryId)
    {
        lock (stateLock)
        {
            if (!worlds.TryGetValue(worldId, out var w)) return 1;
            return zoneInstanceCounts.TryGetValue((w.Region.ToUpperInvariant(), territoryId), out var cnt) && cnt > 1
                ? cnt
                : (byte)1;
        }
    }

    public MobCycleStateDto? GetMobState(ushort worldId, uint mobId, byte instanceId = 0)
    {
        lock (stateLock)
        {
            return mobStates.TryGetValue(new MobStateKey(worldId, mobId, instanceId), out var st) ? st : null;
        }
    }

    public IReadOnlyList<MappingNodeStateDto> GetMappingNodesForZone(ushort worldId, uint territoryId, byte instanceId = 0)
    {
        lock (stateLock)
        {
            return mappingStates.Values
                .Where(n => n.WorldId == worldId && n.TerritoryId == territoryId && n.InstanceId == instanceId)
                .ToArray();
        }
    }

    public string GetWorldName(ushort worldId)
    {
        lock (stateLock)
        {
            return worlds.TryGetValue(worldId, out var w) ? w.Name : $"World #{worldId}";
        }
    }

    public string GetDataCenterName(ushort dcId)
    {
        lock (stateLock)
        {
            return dataCenters.TryGetValue(dcId, out var dc) ? dc.Name : $"DC #{dcId}";
        }
    }

    public string GetZoneName(uint territoryId)
    {
        lock (stateLock)
        {
            return zones.TryGetValue(territoryId, out var z) ? z.Name : $"Zone #{territoryId}";
        }
    }

    public HuntMobDto? GetMobDefinition(uint mobId)
    {
        lock (stateLock)
        {
            return mobs.TryGetValue(mobId, out var m) ? m : null;
        }
    }

    public void StartOrRestart()
    {
        Stop();
        lock (stateLock)
        {
            lastEventId = null;
            activeScopeQuery = BuildScopeQueryLocked();
        }
        loopCts = new CancellationTokenSource();
        var token = loopCts.Token;
        loopTask = Task.Run(() => RunLoopAsync(token), token);
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref loopCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
            cts.Dispose();
        }
        SetStatus(ConnectionStatus.Disconnected, "Disconnected");
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(2);
        var maxBackoff = TimeSpan.FromSeconds(60);

        while (!ct.IsCancellationRequested)
        {
            var baseUrl = BuildConfig.ServerUrl.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(baseUrl))
            {
                SetStatus(ConnectionStatus.Disconnected, "Unavailable");
                await DelayQuietly(TimeSpan.FromSeconds(5), ct);
                continue;
            }

            try
            {
                SetStatus(ConnectionStatus.Connecting, "Connecting...");
                await FetchStaticBundleAsync(baseUrl, ct);

                string scopeQuery;
                string scopeLabel;
                lock (stateLock)
                {
                    if (activeWorldId != 0 && worlds.TryGetValue(activeWorldId, out var w))
                    {
                        activeDcId = w.DcId;
                        activeRegion = w.Region;
                    }
                    activeScopeQuery = BuildScopeQueryLocked();
                    scopeQuery = activeScopeQuery;
                    scopeLabel = BuildScopeLabelLocked();
                }

                await FetchSnapshotAsync(baseUrl, scopeQuery, ct);

                backoff = TimeSpan.FromSeconds(2);
                SetStatus(ConnectionStatus.Connected, $"Live ({scopeLabel})");
                await StreamSseAsync(baseUrl, scopeQuery, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.Warning(ex, "HuntMe stream interrupted; retrying in {Seconds}s", backoff.TotalSeconds);
                SetStatus(ConnectionStatus.Error, $"Connection lost (retrying in {(int)backoff.TotalSeconds}s)");
                await DelayQuietly(backoff, ct);
                backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, maxBackoff.TotalSeconds));
            }
        }
    }

    private HttpRequestMessage CreateGet(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(BuildConfig.ReadApiToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BuildConfig.ReadApiToken.Trim());
        }
        return req;
    }

    private HashSet<ushort> ResolveTargetDcIdsLocked()
    {
        if (config.AutoDetectPlayerScope)
        {
            return [activeDcId != 0 ? activeDcId : (ushort)7];
        }

        var selected = (config.SelectedDataCenterIds ?? []).Where(id => id > 0).ToHashSet();
        if (selected.Count == 0)
        {
            selected.Add(activeDcId != 0 ? activeDcId : (ushort)7);
        }
        return selected;
    }

    private string BuildScopeQueryLocked()
    {
        var dcIds = ResolveTargetDcIdsLocked().OrderBy(id => id).ToList();
        return $"dcIds={string.Join(",", dcIds)}";
    }

    private string BuildScopeLabelLocked()
    {
        var dcIds = ResolveTargetDcIdsLocked().OrderBy(id => id).ToList();
        if (dcIds.Count == 1)
        {
            var id = dcIds[0];
            return dataCenters.TryGetValue(id, out var dc) ? $"{dc.Name} DC" : $"DC {id}";
        }
        if (dcIds.Count <= 3)
        {
            var names = dcIds.Select(id => dataCenters.TryGetValue(id, out var dc) ? dc.Name : $"DC{id}");
            return string.Join(", ", names);
        }
        return $"{dcIds.Count} DCs";
    }

    private async Task FetchStaticBundleAsync(string baseUrl, CancellationToken ct)
    {
        using var req = CreateGet($"{baseUrl}/api/v1/static/bundle");
        if (!string.IsNullOrEmpty(staticEtag))
        {
            req.Headers.TryAddWithoutValidation("If-None-Match", staticEtag);
        }

        using var resp = await http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotModified)
        {
            return;
        }
        resp.EnsureSuccessStatusCode();

        if (resp.Headers.ETag != null)
        {
            staticEtag = resp.Headers.ETag.Tag;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        var bundle = await JsonSerializer.DeserializeAsync<StaticBundleDto>(stream, cancellationToken: ct);
        if (bundle == null) return;

        lock (stateLock)
        {
            dataCenters = (bundle.DataCenters ?? []).ToDictionary(d => d.DcId);
            worlds = (bundle.Worlds ?? []).ToDictionary(w => w.WorldId);
            zones = (bundle.Zones ?? []).ToDictionary(z => z.TerritoryId);
            mobs = (bundle.Mobs ?? []).ToDictionary(m => m.MobId);
            pointsByZone = (bundle.SpawnPoints ?? [])
                .GroupBy(p => p.TerritoryId)
                .ToDictionary(g => g.Key, g => g.ToList());
        }
    }

    private async Task FetchSnapshotAsync(string baseUrl, string scopeQuery, CancellationToken ct)
    {
        using var req = CreateGet($"{baseUrl}/api/v1/snapshot?{scopeQuery}");
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        var snap = await JsonSerializer.DeserializeAsync<SnapshotDto>(stream, cancellationToken: ct);
        if (snap == null) return;

        lock (stateLock)
        {
            lastMaintenanceAt = snap.MaintenanceAt;
            worldMaintenanceAt = new Dictionary<ushort, DateTimeOffset>();
            if (snap.WorldMaintenance != null)
            {
                foreach (var kv in snap.WorldMaintenance)
                {
                    if (ushort.TryParse(kv.Key, out var wid))
                    {
                        worldMaintenanceAt[wid] = kv.Value;
                    }
                }
            }
            zoneInstanceCounts = new Dictionary<(string Region, uint TerritoryId), byte>();
            if (snap.ZoneInstances != null)
            {
                foreach (var zi in snap.ZoneInstances)
                {
                    if (zi.InstanceCount > 1 && !string.IsNullOrWhiteSpace(zi.Region))
                    {
                        zoneInstanceCounts[(zi.Region.Trim().ToUpperInvariant(), zi.TerritoryId)] = zi.InstanceCount;
                    }
                }
            }
            mobStates = (snap.Mobs ?? []).ToDictionary(m => new MobStateKey(m.WorldId, m.MobId, m.InstanceId));
            mappingStates = (snap.MappingNodes ?? []).ToDictionary(n => new MappingNodeKey(n.WorldId, n.TerritoryId, n.InstanceId, n.PointId));
        }
    }

    private async Task StreamSseAsync(string baseUrl, string scopeQuery, CancellationToken ct)
    {
        using var req = CreateGet($"{baseUrl}/api/v1/stream?{scopeQuery}");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrEmpty(lastEventId))
        {
            req.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);
        }

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        string? currentEvent = null;
        string? currentId = null;
        var dataLines = new List<string>();

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line == null) break;

            if (line.Length == 0)
            {
                if (dataLines.Count > 0 && !string.IsNullOrEmpty(currentEvent))
                {
                    if (!string.IsNullOrEmpty(currentId))
                    {
                        lastEventId = currentId;
                    }
                    ApplySseEvent(currentEvent, string.Join("\n", dataLines));
                }
                currentEvent = null;
                currentId = null;
                dataLines.Clear();
                continue;
            }

            if (line.StartsWith(':')) continue;

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                currentEvent = line[6..].Trim();
            }
            else if (line.StartsWith("id:", StringComparison.Ordinal))
            {
                currentId = line[3..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                dataLines.Add(line[5..].TrimStart());
            }
        }
    }

    private void ApplySseEvent(string eventType, string json)
    {
        try
        {
            switch (eventType)
            {
                case "mob_update":
                    var mob = JsonSerializer.Deserialize<MobCycleStateDto>(json);
                    if (mob != null)
                    {
                        lock (stateLock)
                        {
                            mobStates[new MobStateKey(mob.WorldId, mob.MobId, mob.InstanceId)] = mob;
                        }
                    }
                    break;

                case "mapping_update":
                    var node = JsonSerializer.Deserialize<MappingNodeStateDto>(json);
                    if (node != null)
                    {
                        lock (stateLock)
                        {
                            mappingStates[new MappingNodeKey(node.WorldId, node.TerritoryId, node.InstanceId, node.PointId)] = node;
                        }
                    }
                    break;

                case "cycle_reset":
                    var reset = JsonSerializer.Deserialize<CycleResetDto>(json);
                    if (reset != null)
                    {
                        lock (stateLock)
                        {
                            var toRemove = mappingStates.Keys
                                .Where(k => k.WorldId == reset.WorldId && k.TerritoryId == reset.TerritoryId && k.InstanceId == reset.InstanceId)
                                .ToList();
                            foreach (var k in toRemove)
                            {
                                mappingStates.Remove(k);
                            }
                        }
                    }
                    break;

                case "zone_instances_update":
                    var zi = JsonSerializer.Deserialize<ZoneInstanceConfigDto>(json);
                    if (zi != null && !string.IsNullOrWhiteSpace(zi.Region))
                    {
                        var key = (zi.Region.Trim().ToUpperInvariant(), zi.TerritoryId);
                        lock (stateLock)
                        {
                            if (zi.InstanceCount <= 1) zoneInstanceCounts.Remove(key);
                            else zoneInstanceCounts[key] = zi.InstanceCount;
                        }
                    }
                    break;

                case "maintenance_update":
                    var maint = JsonSerializer.Deserialize<MaintenanceDto>(json);
                    if (maint != null)
                    {
                        lock (stateLock)
                        {
                            if (maint.WorldId != 0)
                            {
                                worldMaintenanceAt[maint.WorldId] = maint.EndedAtUtc;
                                RemoveMappingBeforeLocked(w => w == maint.WorldId, maint.EndedAtUtc);
                            }
                            else if (maint.DcId != 0)
                            {
                                var dcWorlds = worlds.Values.Where(w => w.DcId == maint.DcId).Select(w => w.WorldId).ToHashSet();
                                foreach (var wid in dcWorlds) worldMaintenanceAt[wid] = maint.EndedAtUtc;
                                RemoveMappingBeforeLocked(w => dcWorlds.Contains(w), maint.EndedAtUtc);
                            }
                            else if (!string.IsNullOrEmpty(maint.Region))
                            {
                                var regWorlds = worlds.Values
                                    .Where(w => w.Region.Equals(maint.Region, StringComparison.OrdinalIgnoreCase))
                                    .Select(w => w.WorldId)
                                    .ToHashSet();
                                foreach (var wid in regWorlds) worldMaintenanceAt[wid] = maint.EndedAtUtc;
                                RemoveMappingBeforeLocked(w => regWorlds.Contains(w), maint.EndedAtUtc);
                            }
                            else
                            {
                                lastMaintenanceAt = maint.EndedAtUtc;
                                RemoveMappingBeforeLocked(_ => true, maint.EndedAtUtc);
                            }
                        }
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Failed to decode SSE event {EventType}", eventType);
        }
    }

    private void RemoveMappingBeforeLocked(Func<ushort, bool> predicate, DateTimeOffset cutoffUtc)
    {
        var toRemove = mappingStates
            .Where(kv => predicate(kv.Key.WorldId) && kv.Value.EliminatedAt < cutoffUtc)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in toRemove)
        {
            mappingStates.Remove(k);
        }
    }

    private void SetStatus(ConnectionStatus next, string detail)
    {
        lock (stateLock)
        {
            status = next;
            statusDetail = detail;
        }
    }

    private static async Task DelayQuietly(TimeSpan delay, CancellationToken ct)
    {
        try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        Stop();
        http.Dispose();
    }
}
