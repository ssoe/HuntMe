using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace HuntMe.Services;

/// <summary>
/// Reads the player's live public zone instance ID from FFXIVClientStructs UIState
/// </summary>
public static class CurrentInstanceHelper
{
    public static unsafe byte GetCurrentInstanceId()
    {
        var uiState = UIState.Instance();
        if (uiState == null) return 0;
        var id = uiState->PublicInstance.InstanceId;
        return id > 255 ? (byte)0 : (byte)id;
    }
}
