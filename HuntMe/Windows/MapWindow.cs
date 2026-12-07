using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace HuntMe.Windows;

/// <summary>
/// Standalone pop-out S-Rank Mapping window toggled via '/hm map' or the 'Pop Out' button.
/// </summary>
public sealed class MapWindow : Window
{
    private readonly MapRenderer renderer;

    public MapWindow(MapRenderer renderer)
        : base("HuntMe — S-Rank Map##HuntMeMapPopout", ImGuiWindowFlags.None)
    {
        this.renderer = renderer;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 500),
            MaximumSize = new Vector2(1800, 1400),
        };
    }

    public void FocusZone(uint territoryId, ushort worldId, byte instanceId = 0)
    {
        renderer.FocusZone(territoryId, worldId, instanceId);
        IsOpen = true;
    }

    public override void Draw()
    {
        renderer.Draw("popout");
    }
}
