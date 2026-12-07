using System.Text.Json.Serialization;

namespace HuntMe.Models;

public sealed record DataCenterDto(
    [property: JsonPropertyName("dcId")] ushort DcId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("region")] string Region
);

public sealed record WorldDto(
    [property: JsonPropertyName("worldId")] ushort WorldId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("dcId")] ushort DcId,
    [property: JsonPropertyName("region")] string Region
);

public sealed record ZoneDto(
    [property: JsonPropertyName("territoryId")] uint TerritoryId,
    [property: JsonPropertyName("mapId")] uint MapId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("expansion")] byte Expansion,
    [property: JsonPropertyName("sizeFactor")] ushort SizeFactor,
    [property: JsonPropertyName("offsetX")] short OffsetX,
    [property: JsonPropertyName("offsetY")] short OffsetY,
    [property: JsonPropertyName("mapPath")] string MapPath,
    [property: JsonPropertyName("weatherRateId")] uint WeatherRateId
);

public sealed record HuntMobDto(
    [property: JsonPropertyName("mobId")] uint MobId,
    [property: JsonPropertyName("notoriousMonsterId")] uint NotoriousMonsterId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("rank")] string Rank,
    [property: JsonPropertyName("expansion")] byte Expansion,
    [property: JsonPropertyName("territoryId")] uint TerritoryId,
    [property: JsonPropertyName("mapId")] uint MapId,
    [property: JsonPropertyName("normalMinSec")] long NormalMinSec,
    [property: JsonPropertyName("normalMaxSec")] long NormalMaxSec,
    [property: JsonPropertyName("maintMinSec")] long MaintMinSec,
    [property: JsonPropertyName("maintMaxSec")] long MaintMaxSec,
    [property: JsonPropertyName("spawnConditionSummary")] string SpawnConditionSummary,
    [property: JsonPropertyName("spawnTips")] List<string>? SpawnTips,
    [property: JsonPropertyName("triggerType")] string TriggerType
);

public sealed record SpawnPointDto(
    [property: JsonPropertyName("pointId")] uint PointId,
    [property: JsonPropertyName("territoryId")] uint TerritoryId,
    [property: JsonPropertyName("mapId")] uint MapId,
    [property: JsonPropertyName("worldX")] double WorldX,
    [property: JsonPropertyName("worldY")] double WorldY,
    [property: JsonPropertyName("mapX")] double MapX,
    [property: JsonPropertyName("mapY")] double MapY,
    [property: JsonPropertyName("allowedRanks")] byte AllowedRanks,
    [property: JsonPropertyName("isNonBPoint")] bool IsNonBPoint
);

public sealed record StaticBundleDto(
    [property: JsonPropertyName("datacenters")] List<DataCenterDto> DataCenters,
    [property: JsonPropertyName("worlds")] List<WorldDto> Worlds,
    [property: JsonPropertyName("zones")] List<ZoneDto> Zones,
    [property: JsonPropertyName("mobs")] List<HuntMobDto> Mobs,
    [property: JsonPropertyName("spawnPoints")] List<SpawnPointDto> SpawnPoints
);

public sealed record MobCycleStateDto(
    [property: JsonPropertyName("worldId")] ushort WorldId,
    [property: JsonPropertyName("mobId")] uint MobId,
    [property: JsonPropertyName("instanceId")] byte InstanceId,
    [property: JsonPropertyName("territoryId")] uint TerritoryId,
    [property: JsonPropertyName("rank")] string Rank,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("currentHp")] long CurrentHp,
    [property: JsonPropertyName("maxHp")] long MaxHp,
    [property: JsonPropertyName("players")] int Players,
    [property: JsonPropertyName("lastPointId")] uint LastPointId,
    [property: JsonPropertyName("lastWorldX")] double LastWorldX,
    [property: JsonPropertyName("lastWorldY")] double LastWorldY,
    [property: JsonPropertyName("lastSpawnedAt")] DateTimeOffset? LastSpawnedAt,
    [property: JsonPropertyName("lastKilledAt")] DateTimeOffset? LastKilledAt,
    [property: JsonPropertyName("lastSeenAt")] DateTimeOffset LastSeenAt
);

public sealed record MappingNodeStateDto(
    [property: JsonPropertyName("worldId")] ushort WorldId,
    [property: JsonPropertyName("territoryId")] uint TerritoryId,
    [property: JsonPropertyName("instanceId")] byte InstanceId,
    [property: JsonPropertyName("pointId")] uint PointId,
    [property: JsonPropertyName("cycleStartedAt")] DateTimeOffset CycleStartedAt,
    [property: JsonPropertyName("eliminatedAt")] DateTimeOffset EliminatedAt,
    [property: JsonPropertyName("eliminatedByRank")] string EliminatedByRank,
    [property: JsonPropertyName("eliminatedByMobId")] uint EliminatedByMobId,
    [property: JsonPropertyName("isARankAlive")] bool IsARankAlive
);

public sealed record CycleResetDto(
    [property: JsonPropertyName("worldId")] ushort WorldId,
    [property: JsonPropertyName("territoryId")] uint TerritoryId,
    [property: JsonPropertyName("instanceId")] byte InstanceId,
    [property: JsonPropertyName("resetAt")] DateTimeOffset ResetAt,
    [property: JsonPropertyName("reason")] string Reason
);

public sealed record MaintenanceDto(
    [property: JsonPropertyName("region")] string? Region,
    [property: JsonPropertyName("dcId")] ushort DcId,
    [property: JsonPropertyName("worldId")] ushort WorldId,
    [property: JsonPropertyName("endedAtUtc")] DateTimeOffset EndedAtUtc,
    [property: JsonPropertyName("note")] string? Note
);

public sealed record ZoneInstanceConfigDto(
    [property: JsonPropertyName("region")] string Region,
    [property: JsonPropertyName("territoryId")] uint TerritoryId,
    [property: JsonPropertyName("instanceCount")] byte InstanceCount
);

public sealed record SnapshotDto(
    [property: JsonPropertyName("generatedAt")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("maintenanceAt")] DateTimeOffset? MaintenanceAt,
    [property: JsonPropertyName("worldMaintenance")] Dictionary<string, DateTimeOffset>? WorldMaintenance,
    [property: JsonPropertyName("zoneInstances")] List<ZoneInstanceConfigDto>? ZoneInstances,
    [property: JsonPropertyName("mobs")] List<MobCycleStateDto> Mobs,
    [property: JsonPropertyName("mappingNodes")] List<MappingNodeStateDto> MappingNodes
);

public readonly record struct MobStateKey(ushort WorldId, uint MobId, byte InstanceId);
public readonly record struct MappingNodeKey(ushort WorldId, uint TerritoryId, byte InstanceId, uint PointId);
