using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace HuntMe.Services;

public sealed record AetheryteTeleportInfo(
    bool IsAttuned,
    byte SubIndex,
    uint GilCost
);

/// <summary>
/// Triggers FFXIV's native built-in Teleport action directly via FFXIVClientStructs (Telepo)
/// and reads live attunement + Gil costs from Dalamud's IAetheryteList.
/// </summary>
public sealed class TeleporterService
{
    private const uint TeleportActionId = 5;

    private readonly IAetheryteList aetheryteList;
    private readonly IPluginLog log;

    public TeleporterService(
        IAetheryteList aetheryteList,
        IPluginLog log)
    {
        this.aetheryteList = aetheryteList;
        this.log = log;
    }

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

    public unsafe bool TryTeleport(uint aetheryteId, byte subIndex, out string? error)
    {
        error = null;
        try
        {
            var info = GetTeleportInfo(aetheryteId);
            if (!info.IsAttuned)
            {
                error = "Aetheryte is not attuned.";
                return false;
            }

            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                error = "Teleport unavailable.";
                return false;
            }

            var actionStatus = actionManager->GetActionStatus(ActionType.Action, TeleportActionId);
            if (actionStatus != 0)
            {
                error = "Cannot teleport right now (in combat, moving, or busy).";
                return false;
            }

            var telepo = Telepo.Instance();
            if (telepo == null)
            {
                error = "Teleport unavailable.";
                return false;
            }

            if (telepo->TeleportList.Count == 0)
            {
                telepo->UpdateAetheryteList();
            }

            var ok = telepo->Teleport(aetheryteId, subIndex);
            if (!ok)
            {
                error = "Teleport rejected by game.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Native teleport failed for aetheryte {AetheryteId}", aetheryteId);
            error = $"Teleport failed: {ex.Message}";
            return false;
        }
    }
}
