using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using HuntMe.Models;

namespace HuntMe.Services;

/// <summary>
/// Loads native FFXIV zone map textures (2048x2048) directly from game files via Dalamud's
/// ITextureProvider. Textures are asynchronously loaded and managed by Dalamud with zero manual leaks.
/// </summary>
public sealed class MapTextureService
{
    private readonly ITextureProvider textureProvider;
    private readonly Dictionary<string, ISharedImmediateTexture> cache = new(StringComparer.OrdinalIgnoreCase);

    public MapTextureService(ITextureProvider textureProvider)
    {
        this.textureProvider = textureProvider;
    }

    public IDalamudTextureWrap? GetZoneMapTexture(ZoneDto zone)
    {
        if (string.IsNullOrWhiteSpace(zone.MapPath)) return null;

        if (!cache.TryGetValue(zone.MapPath, out var shared))
        {
            var gamePath = BuildMapTexPath(zone.MapPath);
            if (gamePath == null) return null;
            shared = textureProvider.GetFromGame(gamePath);
            cache[zone.MapPath] = shared;
        }

        return shared.GetWrapOrDefault();
    }

    /// <summary>
    /// Converts Lumina Map.Id (e.g. "s1f6/00") into its composite map texture path
    /// ("ui/map/s1f6/00/s1f600_m.tex").
    /// </summary>
    public static string? BuildMapTexPath(string mapPath)
    {
        var parts = mapPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return null;
        return $"ui/map/{parts[0]}/{parts[1]}/{parts[0]}{parts[1]}_m.tex";
    }
}
