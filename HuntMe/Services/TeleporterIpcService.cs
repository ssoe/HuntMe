using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;

namespace HuntMe.Services;

public sealed record AetheryteTeleportInfo(
    bool IsAttuned,
    byte SubIndex,
    uint GilCost
);

/// <summary>
/// Wraps the 'Teleporter' plugin IPC ("Teleport": (uint aetheryteId, byte subIndex) -> bool)
/// and reads live attunement + Gil costs from Dalamud's IAetheryteList.
/// </summary>
public sealed class TeleporterIpcService
{
    private readonly ICallGateSubscriber<uint, byte, bool> teleportSubscriber;
    private readonly IAetheryteList aetheryteList;
    private readonly IPluginLog log;

    public TeleporterIpcService(
        IDalamudPluginInterface pluginInterface,
        IAetheryteList aetheryteList,
        IPluginLog log)
    {
        this.teleportSubscriber = pluginInterface.GetIpcSubscriber<uint, byte, bool>("Teleport");
        this.aetheryteList = aetheryteList;
        this.log = log;
    }

    public bool IsTeleporterAvailable() => teleportSubscriber.HasFunction;

    public AetheryteTeleportInfo GetTeleportInfo(uint aetheryteId)
    {
        foreach (var entry in aetheryteList)
        {
            if (entry.AetheryteId == aetheryteId && entry.SubIndex == 0)
            {
                return new AetheryteTeleportInfo(
                    IsAttuned: true,
                    SubIndex: entry.SubIndex,
                    GilCost: entry.GilCost);
            }
        }
        return new AetheryteTeleportInfo(false, 0, 0);
    }

    public bool TryTeleport(uint aetheryteId, byte subIndex, out string? error)
    {
        error = null;
        try
        {
            var ok = teleportSubscriber.InvokeFunc(aetheryteId, subIndex);
            if (!ok)
            {
                error = "Teleport rejected by game (in combat, moving, or unavailable).";
                return false;
            }
            return true;
        }
        catch (IpcNotReadyError)
        {
            error = "Teleporter plugin is not installed or enabled.";
            return false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Teleporter IPC call failed for aetheryte {AetheryteId}", aetheryteId);
            error = $"Teleport failed: {ex.Message}";
            return false;
        }
    }
}
