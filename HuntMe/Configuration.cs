using Dalamud.Configuration;
using Dalamud.Plugin;

namespace HuntMe;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 4;

    /// <summary>When true, automatically subscribe to the logged-in character's current Data Center.</summary>
    public bool AutoDetectPlayerScope { get; set; } = true;

    /// <summary>Custom set of Data Center IDs to display when AutoDetectPlayerScope is false (default: [7] = Light).</summary>
    public List<ushort> SelectedDataCenterIds { get; set; } = [7];

    /// <summary>Fallback World ID when not logged into a character (66 = Odin).</summary>
    public ushort DefaultWorldId { get; set; } = 66;

    /// <summary>Automatically switch Spawn Guide & Map to the player's current World and Hunt Zone.</summary>
    public bool FollowCurrentZone { get; set; } = true;

    /// <summary>Keep counting visible kill-trigger mob deaths even while the counter window is closed.</summary>
    public bool CountKillsInBackground { get; set; } = true;

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi)
    {
        pluginInterface = pi;
        if (SelectedDataCenterIds == null || SelectedDataCenterIds.Count == 0)
        {
            SelectedDataCenterIds = [7];
        }
    }

    public void Save()
    {
        pluginInterface?.SavePluginConfig(this);
    }
}
