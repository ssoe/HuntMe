using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using HuntMe.Models;
using Lumina.Excel.Sheets;

namespace HuntMe.Services;

public sealed record ZoneAetheryte(
    uint AetheryteId,
    string Name,
    float TextureU, // 0..1 on the 2048x2048 map texture
    float TextureV, // 0..1 on the 2048x2048 map texture
    float MapX,
    float MapY,
    uint IconId
);

/// <summary>
/// Reads Aetheryte positions and localized names directly from Lumina's Map, MapMarker,
/// and Aetheryte sheets, plus caches the native game Aetheryte crystal icon via ITextureProvider.
/// </summary>
public sealed class AetheryteMapService
{
    private const uint DefaultAetheryteIconId = 60453;

    private readonly IDataManager dataManager;
    private readonly ITextureProvider textureProvider;
    private readonly Dictionary<uint, IReadOnlyList<ZoneAetheryte>> cacheByMapId = new();
    private readonly Dictionary<uint, ISharedImmediateTexture> iconCache = new();

    public AetheryteMapService(IDataManager dataManager, ITextureProvider textureProvider)
    {
        this.dataManager = dataManager;
        this.textureProvider = textureProvider;
    }

    public IReadOnlyList<ZoneAetheryte> GetAetherytesForZone(ZoneDto zone)
    {
        if (cacheByMapId.TryGetValue(zone.MapId, out var cached))
            return cached;

        var list = LoadAetherytes(zone);
        cacheByMapId[zone.MapId] = list;
        return list;
    }

    public IDalamudTextureWrap? GetIcon(uint iconId)
    {
        if (iconId == 0) iconId = DefaultAetheryteIconId;
        if (!iconCache.TryGetValue(iconId, out var shared))
        {
            shared = textureProvider.GetFromGameIcon(new GameIconLookup(iconId));
            iconCache[iconId] = shared;
        }
        return shared.GetWrapOrDefault();
    }

    private IReadOnlyList<ZoneAetheryte> LoadAetherytes(ZoneDto zone)
    {
        var mapSheet = dataManager.GetExcelSheet<Map>();
        var markerSheet = dataManager.GetSubrowExcelSheet<MapMarker>();
        var aethSheet = dataManager.GetExcelSheet<Aetheryte>();

        if (mapSheet == null || markerSheet == null || aethSheet == null)
            return Array.Empty<ZoneAetheryte>();

        if (!mapSheet.TryGetRow(zone.MapId, out var mapRow))
            return Array.Empty<ZoneAetheryte>();

        var rangeId = mapRow.MapMarkerRange;
        if (rangeId == 0 || !markerSheet.TryGetRow(rangeId, out var markers))
            return Array.Empty<ZoneAetheryte>();

        double c = zone.SizeFactor / 100.0;
        var results = new List<ZoneAetheryte>();

        foreach (var marker in markers)
        {
            // DataType == 3 -> Main Aetheryte crystal on the map
            if (marker.DataType != 3) continue;

            uint aethId = marker.DataKey.RowId;
            if (aethId == 0 || !aethSheet.TryGetRow(aethId, out var aeth)) continue;

            var name = aeth.PlaceName.ValueNullable?.Name.ExtractText().Trim();
            if (string.IsNullOrEmpty(name))
            {
                name = marker.PlaceNameSubtext.ValueNullable?.Name.ExtractText().Trim();
            }
            if (string.IsNullOrEmpty(name))
            {
                name = $"Aetheryte #{aethId}";
            }

            float u = marker.X / 2048.0f;
            float v = marker.Y / 2048.0f;
            float mapX = (float)((41.0 / c) * u + 1.0);
            float mapY = (float)((41.0 / c) * v + 1.0);
            uint iconId = marker.Icon != 0 ? marker.Icon : DefaultAetheryteIconId;

            results.Add(new ZoneAetheryte(aethId, name, u, v, mapX, mapY, iconId));
        }

        return results;
    }
}
