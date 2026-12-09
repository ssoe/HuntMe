using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntMe.Models;
using HuntMe.Services;

namespace HuntMe.Windows;

/// <summary>
/// Reusable read-only ImGui map canvas rendering native Lumina zone maps with zoom/pan,
/// local player arrow, Sonar-driven server eliminations (Red), local-only manual left-click
/// marks (Yellow), right-click map flags, and automatic Green highlight on the final spot.
/// </summary>
public sealed class MapRenderer
{
    private readonly Configuration config;
    private readonly HuntMeClient client;
    private readonly MapTextureService mapTextures;
    private readonly AetheryteMapService aetherytes;
    private readonly TeleporterIpcService teleporter;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IGameGui gameGui;

    // Local-only manual eliminations (never sent to server)
    private readonly HashSet<MappingNodeKey> manualMarkedPoints = new();

    // Teleport confirmation modal state
    private ZoneAetheryte? pendingTeleportAetheryte;
    private string pendingTeleportZoneName = string.Empty;
    private string? pendingTeleportError;
    private bool openTeleportModal;

    private uint selectedTerritoryId;
    private ushort selectedWorldId;
    private byte selectedInstanceId;
    private bool hideCleared;

    // Zoom & pan state (normalized UV center [0..1])
    private float zoom = 1.0f;
    private Vector2 panCenterUv = new(0.5f, 0.5f);
    private bool isDragging;
    private bool wasDragMotion;
    private Vector2 dragStartMouse;
    private Vector2 dragStartCenterUv;

    public MapRenderer(
        Configuration config,
        HuntMeClient client,
        MapTextureService mapTextures,
        AetheryteMapService aetherytes,
        TeleporterIpcService teleporter,
        IClientState clientState,
        IObjectTable objectTable,
        IGameGui gameGui)
    {
        this.config = config;
        this.client = client;
        this.mapTextures = mapTextures;
        this.aetherytes = aetherytes;
        this.teleporter = teleporter;
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.gameGui = gameGui;
    }

    public void FocusZone(uint territoryId, ushort worldId, byte instanceId = 0)
    {
        if (territoryId != 0)
        {
            selectedTerritoryId = territoryId;
            config.FollowCurrentZone = false;
        }
        if (worldId != 0)
        {
            selectedWorldId = worldId;
        }
        selectedInstanceId = instanceId;
        ResetView();
    }

    public void ResetView()
    {
        zoom = 1.0f;
        panCenterUv = new Vector2(0.5f, 0.5f);
    }

    public void Draw(string idSuffix, Action? onPopOut = null)
    {
        var zones = client.GetZones();
        if (zones.Count == 0)
        {
            ImGui.TextDisabled("Loading hunt data...");
            return;
        }

        // Resolve target zone, world & live instance
        var follow = config.FollowCurrentZone;
        if (ImGui.Checkbox($"Current Zone##{idSuffix}", ref follow))
        {
            config.FollowCurrentZone = follow;
            config.Save();
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Automatically follow your current World, Hunt Zone, and Zone Instance when you teleport or switch instances.");
        }

        var (activeWorldId, _, _) = client.GetActiveScope();
        var scopedWorlds = client.GetScopedWorlds();

        if (config.FollowCurrentZone)
        {
            var curZone = client.GetZone(clientState.TerritoryType);
            if (curZone != null)
            {
                if (curZone.TerritoryId != selectedTerritoryId)
                {
                    selectedTerritoryId = curZone.TerritoryId;
                    ResetView();
                }
                selectedInstanceId = CurrentInstanceHelper.GetCurrentInstanceId();
            }
            if (activeWorldId != 0 && scopedWorlds.Any(w => w.WorldId == activeWorldId))
            {
                selectedWorldId = activeWorldId;
            }
        }

        var selectedZone = client.GetZone(selectedTerritoryId) ?? zones[0];
        selectedTerritoryId = selectedZone.TerritoryId;

        var selectedZoneSRank = client.GetSRankForZone(selectedZone.TerritoryId);
        var expTag = RespawnCalculator.ExpansionShortName(selectedZone.Expansion);
        var zonePreview = selectedZoneSRank != null
            ? $"[{expTag}] {selectedZoneSRank.Name} [{selectedZone.Name}]"
            : $"[{expTag}] {selectedZone.Name}";

        ImGui.SameLine(0, 10);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("S-Rank:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(275);
        if (ImGui.BeginCombo($"##MapZone_{idSuffix}", zonePreview, ImGuiComboFlags.HeightLarge))
        {
            var sortedEntries = zones
                .Select(z => (Zone: z, SRank: client.GetSRankForZone(z.TerritoryId)))
                .OrderByDescending(e => e.Zone.Expansion)
                .ThenBy(e => e.SRank?.Name ?? e.Zone.Name, StringComparer.Ordinal);

            foreach (var (z, zSRank) in sortedEntries)
            {
                bool isSel = z.TerritoryId == selectedZone.TerritoryId;
                if (ImGui.Selectable($"##z_{z.TerritoryId}", isSel))
                {
                    selectedTerritoryId = z.TerritoryId;
                    config.FollowCurrentZone = false;
                    ResetView();
                }
                ImGui.SameLine();
                var zExp = RespawnCalculator.ExpansionShortName(z.Expansion);
                if (zSRank != null)
                {
                    ImGui.TextUnformatted($"[{zExp}] {zSRank.Name}");
                    ImGui.SameLine();
                    ImGui.TextDisabled($"[{z.Name}]");
                }
                else
                {
                    ImGui.TextUnformatted($"[{zExp}] {z.Name}");
                }
            }
            ImGui.EndCombo();
        }

        // World selector
        if (selectedWorldId == 0 || (scopedWorlds.Count > 0 && !scopedWorlds.Any(w => w.WorldId == selectedWorldId)))
        {
            selectedWorldId = scopedWorlds.Any(w => w.WorldId == activeWorldId)
                ? activeWorldId
                : (scopedWorlds.FirstOrDefault()?.WorldId ?? config.DefaultWorldId);
        }

        bool multiDc = scopedWorlds.Select(w => w.DcId).Distinct().Count() > 1;
        ImGui.SameLine(0, 10);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("World:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(multiDc ? 155 : 115);
        var mapWorldPreview = multiDc
            ? $"{client.GetWorldName(selectedWorldId)} ({client.GetDataCenterName(scopedWorlds.FirstOrDefault(w => w.WorldId == selectedWorldId)?.DcId ?? 0)})"
            : client.GetWorldName(selectedWorldId);
        if (ImGui.BeginCombo($"##MapWorld_{idSuffix}", mapWorldPreview, ImGuiComboFlags.HeightLarge))
        {
            if (multiDc)
            {
                var groups = scopedWorlds
                    .GroupBy(w => w.DcId)
                    .OrderBy(g => g.First().Region, StringComparer.Ordinal)
                    .ThenBy(g => client.GetDataCenterName(g.Key), StringComparer.Ordinal)
                    .ToList();

                for (int gi = 0; gi < groups.Count; gi++)
                {
                    var grp = groups[gi];
                    if (gi > 0) ImGui.Separator();
                    ImGui.TextColored(new Vector4(0.95f, 0.82f, 0.35f, 1f), $"{client.GetDataCenterName(grp.Key)} ({grp.First().Region})");
                    ImGui.Indent(10f);
                    foreach (var w in grp.OrderBy(x => x.Name, StringComparer.Ordinal))
                    {
                        if (ImGui.Selectable($"{w.Name}##mw_{w.WorldId}", w.WorldId == selectedWorldId))
                        {
                            selectedWorldId = w.WorldId;
                            config.FollowCurrentZone = false;
                        }
                    }
                    ImGui.Unindent(10f);
                }
            }
            else
            {
                foreach (var w in scopedWorlds)
                {
                    if (ImGui.Selectable(w.Name, w.WorldId == selectedWorldId))
                    {
                        selectedWorldId = w.WorldId;
                        config.FollowCurrentZone = false;
                    }
                }
            }
            ImGui.EndCombo();
        }

        // Instance selector (adapts to configured region instance count: 1 = uninstanced [0], 2..6 = instances 1..N)
        byte zoneInstCount = client.GetZoneInstanceCountForWorld(selectedWorldId, selectedZone.TerritoryId);
        if (zoneInstCount <= 1)
        {
            selectedInstanceId = 0;
        }
        else if (selectedInstanceId < 1 || selectedInstanceId > zoneInstCount)
        {
            selectedInstanceId = 1;
        }

        if (zoneInstCount > 1)
        {
            ImGui.SameLine(0, 10);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Inst:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(56);
            if (ImGui.BeginCombo($"##MapInst_{idSuffix}", selectedInstanceId.ToString()))
            {
                for (byte i = 1; i <= zoneInstCount; i++)
                {
                    if (ImGui.Selectable($"Instance {i}", selectedInstanceId == i))
                    {
                        selectedInstanceId = i;
                        config.FollowCurrentZone = false;
                    }
                }
                ImGui.EndCombo();
            }
        }

        ImGui.SameLine();
        ImGui.Checkbox($"Hide Cleared##{idSuffix}", ref hideCleared);

        ImGui.SameLine();
        if (ImGui.SmallButton($"Clear Local##{idSuffix}"))
        {
            manualMarkedPoints.RemoveWhere(k =>
                k.WorldId == selectedWorldId &&
                k.TerritoryId == selectedZone.TerritoryId &&
                k.InstanceId == selectedInstanceId);
        }

        ImGui.SameLine();
        if (ImGui.SmallButton($"Reset View##{idSuffix}"))
        {
            ResetView();
        }

        if (onPopOut != null)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"Pop Out##{idSuffix}"))
            {
                onPopOut();
            }
        }

        // Filter to S-rank-eligible spawn points (bit 4 = S-rank) so "last remaining spot" is accurate
        var allZonePoints = client.GetSpawnPointsForZone(selectedZone.TerritoryId);
        var points = allZonePoints.Where(p => (p.AllowedRanks & 4) != 0).ToList();
        if (points.Count == 0) points = allZonePoints.ToList();

        var mappedNodes = client.GetMappingNodesForZone(selectedWorldId, selectedZone.TerritoryId, selectedInstanceId);
        var mappedByPointId = mappedNodes.ToDictionary(n => n.PointId);

        var sRankDef = client.GetSRankForZone(selectedZone.TerritoryId);
        var sRankState = sRankDef != null ? client.GetMobState(selectedWorldId, sRankDef.MobId, selectedInstanceId) : null;
        bool isSRankAlive = sRankState != null && sRankState.Status.Equals("alive", StringComparison.OrdinalIgnoreCase);

        // Identify remaining open spots (neither server-cleared Red nor local-manual Yellow)
        var remainingCandidates = new List<SpawnPointDto>();
        int serverClearedCount = 0;
        int localMarkedCount = 0;

        foreach (var pt in points)
        {
            bool isServerRed = mappedByPointId.ContainsKey(pt.PointId);
            bool isLocalYellow = manualMarkedPoints.Contains(
                new MappingNodeKey(selectedWorldId, selectedZone.TerritoryId, selectedInstanceId, pt.PointId));

            if (isServerRed) serverClearedCount++;
            else if (isLocalYellow) localMarkedCount++;
            else remainingCandidates.Add(pt);
        }

        // When all spots except 1 are either Red (server) or Yellow (local manual), the last spot turns GREEN!
        uint? finalGreenPointId = remainingCandidates.Count == 1 ? remainingCandidates[0].PointId : null;

        // Summary bar
        if (isSRankAlive && sRankDef != null && sRankState != null)
        {
            var hpPct = sRankState.MaxHp > 0 ? Math.Clamp((double)sRankState.CurrentHp / sRankState.MaxHp * 100.0, 0, 100) : 100;
            ImGui.TextColored(new Vector4(0.30f, 0.95f, 0.45f, 1f),
                $"● {sRankDef.Name} IS ALIVE ({hpPct:F1}%, {sRankState.Players}p)");
            ImGui.SameLine();
        }
        else if (finalGreenPointId.HasValue)
        {
            var lastPt = remainingCandidates[0];
            ImGui.TextColored(new Vector4(0.28f, 0.92f, 0.42f, 1f),
                $"★ Mapping full: ({lastPt.MapX.ToString("F1", CultureInfo.InvariantCulture)}, {lastPt.MapY.ToString("F1", CultureInfo.InvariantCulture)})");
            ImGui.SameLine();
        }
        else if (sRankDef != null)
        {
            var worldMaintAt = client.GetEffectiveMaintenanceAt(selectedWorldId);
            var cycle = RespawnCalculator.Compute(sRankDef, sRankState, worldMaintAt, DateTimeOffset.UtcNow);
            ImGui.TextUnformatted($"{sRankDef.Name}: {cycle.BarLabel}");
            ImGui.SameLine();
        }

        ImGui.TextDisabled($"| Remaining: {remainingCandidates.Count}/{points.Count} (Server: {serverClearedCount}, Local: {localMarkedCount}) | Left-Click=Mark, Right-Click=Flag");

        ImGui.Separator();

        // Compute square canvas fitting available region
        var avail = ImGui.GetContentRegionAvail();
        float canvasW = Math.Max(220f, avail.X);
        float canvasH = Math.Max(220f, avail.Y - 22f);
        float side = Math.Min(canvasW, canvasH);

        if (canvasW > side)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (canvasW - side) * 0.5f);
        }

        var canvasTopLeft = ImGui.GetCursorScreenPos();
        var canvasBottomRight = new Vector2(canvasTopLeft.X + side, canvasTopLeft.Y + side);

        ImGui.InvisibleButton($"##MapCanvas_{idSuffix}", new Vector2(side, side));
        bool isHovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        var mousePos = io.MousePos;

        bool clickReleasedWithoutDrag = HandleZoomAndPan(isHovered, mousePos, canvasTopLeft, side, io.MouseWheel);

        var drawList = ImGui.GetWindowDrawList();
        drawList.PushClipRect(canvasTopLeft, canvasBottomRight, true);

        drawList.AddRectFilled(canvasTopLeft, canvasBottomRight, ImGui.GetColorU32(new Vector4(0.08f, 0.09f, 0.11f, 1f)));

        float halfSpan = 0.5f / zoom;
        panCenterUv = new Vector2(
            Math.Clamp(panCenterUv.X, halfSpan, 1f - halfSpan),
            Math.Clamp(panCenterUv.Y, halfSpan, 1f - halfSpan));

        var uv0 = new Vector2(panCenterUv.X - halfSpan, panCenterUv.Y - halfSpan);
        var uv1 = new Vector2(panCenterUv.X + halfSpan, panCenterUv.Y + halfSpan);

        var texWrap = mapTextures.GetZoneMapTexture(selectedZone);
        if (texWrap != null)
        {
            drawList.AddImage(texWrap.Handle, canvasTopLeft, canvasBottomRight, uv0, uv1);
        }
        else
        {
            drawList.AddText(canvasTopLeft + new Vector2(12, 12), 0xFFCCCCCC, $"Loading Lumina map texture ({selectedZone.MapPath})...");
        }

        Vector2 UvToScreen(float u, float v)
        {
            float sx = canvasTopLeft.X + ((u - uv0.X) / (uv1.X - uv0.X)) * side;
            float sy = canvasTopLeft.Y + ((v - uv0.Y) / (uv1.Y - uv0.Y)) * side;
            return new Vector2(sx, sy);
        }

        Vector2 WorldToScreen(double worldX, double worldY)
        {
            double c = selectedZone.SizeFactor / 100.0;
            float u = (float)(((worldX + selectedZone.OffsetX) * c + 1024.0) / 2048.0);
            float v = (float)(((worldY + selectedZone.OffsetY) * c + 1024.0) / 2048.0);
            return UvToScreen(u, v);
        }

        // Draw zone Aetherytes underneath spawn points (native FFXIV crystal icon)
        var zoneAetherytes = aetherytes.GetAetherytesForZone(selectedZone);
        float aethHalfSize = Math.Clamp(11.0f * MathF.Sqrt(zoom), 10.0f, 18.0f);
        ZoneAetheryte? hoveredAetheryte = null;
        float bestAethDist = Math.Max(14f, aethHalfSize + 3f);

        foreach (var aeth in zoneAetherytes)
        {
            var aPos = UvToScreen(aeth.TextureU, aeth.TextureV);
            if (aPos.X < canvasTopLeft.X - 24 || aPos.X > canvasBottomRight.X + 24 ||
                aPos.Y < canvasTopLeft.Y - 24 || aPos.Y > canvasBottomRight.Y + 24)
            {
                continue;
            }

            var iconWrap = aetherytes.GetIcon(aeth.IconId);
            if (iconWrap != null)
            {
                var pMin = aPos - new Vector2(aethHalfSize, aethHalfSize);
                var pMax = aPos + new Vector2(aethHalfSize, aethHalfSize);
                drawList.AddImage(iconWrap.Handle, pMin, pMax);
            }
            else
            {
                // Crisp blue crystal diamond fallback while icon loads
                float d = aethHalfSize * 0.7f;
                drawList.AddQuadFilled(
                    new Vector2(aPos.X, aPos.Y - d),
                    new Vector2(aPos.X + d * 0.7f, aPos.Y),
                    new Vector2(aPos.X, aPos.Y + d),
                    new Vector2(aPos.X - d * 0.7f, aPos.Y),
                    0xFFFFCC44);
                drawList.AddQuad(
                    new Vector2(aPos.X, aPos.Y - d),
                    new Vector2(aPos.X + d * 0.7f, aPos.Y),
                    new Vector2(aPos.X, aPos.Y + d),
                    new Vector2(aPos.X - d * 0.7f, aPos.Y),
                    0xFF000000, 1.5f);
            }

            if (isHovered)
            {
                float d = Vector2.Distance(mousePos, aPos);
                if (d < bestAethDist)
                {
                    bestAethDist = d;
                    hoveredAetheryte = aeth;
                }
            }
        }

        // Draw mob render radius around the local player
        var localPlayer = clientState.TerritoryType == selectedZone.TerritoryId ? objectTable.LocalPlayer : null;
        if (localPlayer != null)
        {
            const double mobRenderRadiusYalms = 100.0;
            var pPos = WorldToScreen(localPlayer.Position.X, localPlayer.Position.Z);
            var pEdge = WorldToScreen(localPlayer.Position.X + mobRenderRadiusYalms, localPlayer.Position.Z);
            float renderRadiusPx = MathF.Abs(pEdge.X - pPos.X);
            DrawDottedCircle(drawList, pPos, renderRadiusPx, 0xCCFFEE55, 0x68000000);
        }

        // Points ~20% bigger than before for clear readability
        float baseRadius = Math.Clamp(6.2f * MathF.Sqrt(zoom), 5.6f, 11.5f);
        float hoverThreshold = Math.Max(14f, baseRadius + 5.5f);

        SpawnPointDto? hoveredPoint = null;
        MappingNodeStateDto? hoveredNode = null;
        bool hoveredIsLocal = false;
        float bestHoverDist = hoverThreshold;

        // Draw order: server Red & manual Yellow first, then unchecked candidates, then final Green spot on top
        var orderedPoints = points.OrderBy(p =>
        {
            if (finalGreenPointId == p.PointId) return 4;
            bool isServer = mappedByPointId.ContainsKey(p.PointId);
            bool isLocal = manualMarkedPoints.Contains(new MappingNodeKey(selectedWorldId, selectedZone.TerritoryId, selectedInstanceId, p.PointId));
            if (isServer) return 0;
            if (isLocal) return 1;
            return p.IsNonBPoint ? 3 : 2;
        });

        foreach (var pt in orderedPoints)
        {
            mappedByPointId.TryGetValue(pt.PointId, out var node);
            var manualKey = new MappingNodeKey(selectedWorldId, selectedZone.TerritoryId, selectedInstanceId, pt.PointId);
            bool isLocalYellow = manualMarkedPoints.Contains(manualKey);
            bool isServerRed = node != null;
            bool isFinalGreen = finalGreenPointId == pt.PointId;

            if (hideCleared && (isServerRed || isLocalYellow)) continue;

            var pos = WorldToScreen(pt.WorldX, pt.WorldY);
            if (pos.X < canvasTopLeft.X - 20 || pos.X > canvasBottomRight.X + 20 ||
                pos.Y < canvasTopLeft.Y - 20 || pos.Y > canvasBottomRight.Y + 20)
            {
                continue;
            }

            DrawSpawnNode(drawList, pos, baseRadius, pt, node, isLocalYellow, isFinalGreen);

            if (isHovered)
            {
                float d = Vector2.Distance(mousePos, pos);
                if (d < bestHoverDist)
                {
                    bestHoverDist = d;
                    hoveredPoint = pt;
                    hoveredNode = node;
                    hoveredIsLocal = isLocalYellow;
                }
            }
        }

        // Draw active S-rank live marker
        bool hoveredSRank = false;
        if (isSRankAlive && sRankState != null)
        {
            var sPos = WorldToScreen(sRankState.LastWorldX, sRankState.LastWorldY);
            float pulse = (MathF.Sin((float)ImGui.GetTime() * 5.0f) + 1f) * 0.5f;
            float ringR = baseRadius * (1.8f + pulse * 0.9f);
            drawList.AddCircle(sPos, ringR, 0xCC44FF66, 24, 2.5f);
            drawList.AddCircleFilled(sPos, baseRadius * 1.15f, 0xFF2EE85C, 20);
            drawList.AddCircle(sPos, baseRadius * 1.15f, 0xFF000000, 20, 2.0f);

            if (isHovered && Vector2.Distance(mousePos, sPos) < Math.Max(16f, baseRadius + 6f))
            {
                hoveredSRank = true;
            }
        }

        // Draw local player arrow if physically in the displayed zone
        if (localPlayer != null)
        {
            var pPos = WorldToScreen(localPlayer.Position.X, localPlayer.Position.Z);
            DrawPlayerArrow(drawList, pPos, localPlayer.Rotation, Math.Clamp(9.0f * MathF.Sqrt(zoom), 8f, 13.5f));
        }

        drawList.AddRect(canvasTopLeft, canvasBottomRight, 0xAAFFFFFF, 0f, ImDrawFlags.None, 1.0f);
        drawList.PopClipRect();

        // Handle Left-Click (without drag):
        //   - On a spawn point -> toggle local-only Yellow mark
        //   - On an Aetheryte  -> open Teleport confirmation dialog (via Teleporter plugin IPC)
        if (clickReleasedWithoutDrag && !hoveredSRank)
        {
            if (hoveredPoint != null && hoveredNode == null)
            {
                var mk = new MappingNodeKey(selectedWorldId, selectedZone.TerritoryId, selectedInstanceId, hoveredPoint.PointId);
                if (!manualMarkedPoints.Add(mk))
                {
                    manualMarkedPoints.Remove(mk);
                }
            }
            else if (hoveredPoint == null && hoveredAetheryte != null)
            {
                pendingTeleportAetheryte = hoveredAetheryte;
                pendingTeleportZoneName = selectedZone.Name;
                pendingTeleportError = null;
                openTeleportModal = true;
            }
        }

        // Hover tooltip & Right-Click -> Place in-game map flag
        if (hoveredSRank && sRankDef != null && sRankState != null)
        {
            var (mx, my) = RespawnCalculator.WorldToMap(sRankState.LastWorldX, sRankState.LastWorldY, selectedZone);
            var hpPct = sRankState.MaxHp > 0 ? Math.Clamp((double)sRankState.CurrentHp / sRankState.MaxHp * 100.0, 0, 100) : 100;

            ImGui.BeginTooltip();
            ImGui.TextColored(new Vector4(0.30f, 0.95f, 0.45f, 1f), $"[S-RANK ALIVE] {sRankDef.Name}");
            ImGui.TextUnformatted($"HP: {hpPct:F1}%  |  Players: {sRankState.Players}");
            ImGui.TextUnformatted($"Map Coords: ({mx.ToString("F1", CultureInfo.InvariantCulture)}, {my.ToString("F1", CultureInfo.InvariantCulture)})");
            ImGui.TextDisabled("Right-click to place in-game map flag");
            ImGui.EndTooltip();

            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                gameGui.OpenMapWithMapLink(new MapLinkPayload(selectedZone.TerritoryId, selectedZone.MapId, mx, my));
            }
        }
        else if (hoveredPoint != null)
        {
            bool isFinalGreen = finalGreenPointId == hoveredPoint.PointId;

            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"Point #{hoveredPoint.PointId}  —  ({hoveredPoint.MapX.ToString("F1", CultureInfo.InvariantCulture)}, {hoveredPoint.MapY.ToString("F1", CultureInfo.InvariantCulture)})");
            ImGui.TextDisabled(hoveredPoint.IsNonBPoint ? "Type: Non-B / S-Rank Exclusive" : "Type: Shared B/A/S Pool");

            if (hoveredNode != null)
            {
                var mobName = client.GetMobDefinition(hoveredNode.EliminatedByMobId)?.Name ?? $"Mob #{hoveredNode.EliminatedByMobId}";
                var ago = RespawnCalculator.FormatShortSpan(DateTimeOffset.UtcNow - hoveredNode.EliminatedAt);
                if (hoveredNode.IsARankAlive)
                {
                    ImGui.TextColored(new Vector4(0.96f, 0.30f, 0.30f, 1f), $"Server Data (Alive A-Rank): {mobName} ({ago} ago)");
                }
                else if (hoveredNode.EliminatedByRank == "S")
                {
                    ImGui.TextColored(new Vector4(0.96f, 0.32f, 0.32f, 1f), $"Previous S-Rank Spawn: {mobName} ({ago} ago)");
                }
                else
                {
                    ImGui.TextColored(new Vector4(0.96f, 0.32f, 0.32f, 1f), $"Server Data (Cleared): {mobName} [{hoveredNode.EliminatedByRank}] ({ago} ago)");
                }
            }
            else if (hoveredIsLocal)
            {
                ImGui.TextColored(new Vector4(1.0f, 0.88f, 0.22f, 1f), "Manual Local Mark (Yellow)");
                ImGui.TextDisabled("Left-click to unmark  |  Right-click to place flag");
            }
            else if (isFinalGreen)
            {
                ImGui.TextColored(new Vector4(0.28f, 0.94f, 0.44f, 1f), "S-Rank will spawn here");
                ImGui.TextDisabled("Left-click to mark manually  |  Right-click to place flag");
            }
            else
            {
                ImGui.TextUnformatted("Status: Open Candidate");
                ImGui.TextDisabled("Left-click to mark locally (Yellow)  |  Right-click to place flag");
            }

            if (hoveredNode != null)
            {
                ImGui.TextDisabled("Right-click to place in-game map flag");
            }
            ImGui.EndTooltip();

            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                gameGui.OpenMapWithMapLink(new MapLinkPayload(
                    selectedZone.TerritoryId,
                    selectedZone.MapId,
                    (float)hoveredPoint.MapX,
                    (float)hoveredPoint.MapY));
            }
        }
        else if (hoveredAetheryte != null)
        {
            var tpInfo = teleporter.GetTeleportInfo(hoveredAetheryte.AetheryteId);
            ImGui.BeginTooltip();
            ImGui.TextColored(new Vector4(0.45f, 0.85f, 1.0f, 1f), hoveredAetheryte.Name);
            ImGui.TextDisabled($"Aetheryte  —  ({hoveredAetheryte.MapX.ToString("F1", CultureInfo.InvariantCulture)}, {hoveredAetheryte.MapY.ToString("F1", CultureInfo.InvariantCulture)})");
            if (tpInfo.IsAttuned)
            {
                var costStr = tpInfo.GilCost == 0 ? "Free" : $"{tpInfo.GilCost:N0} gil";
                ImGui.TextUnformatted($"Teleport Cost: {costStr}");
            }
            ImGui.TextDisabled("Left-click to teleport  |  Right-click to place flag");
            ImGui.EndTooltip();

            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                gameGui.OpenMapWithMapLink(new MapLinkPayload(
                    selectedZone.TerritoryId,
                    selectedZone.MapId,
                    hoveredAetheryte.MapX,
                    hoveredAetheryte.MapY));
            }
        }

        DrawLegendRow();
        DrawTeleportConfirmModal(idSuffix);
    }

    private void DrawTeleportConfirmModal(string idSuffix)
    {
        var modalId = $"Teleport##HuntMeTeleportConfirm_{idSuffix}";
        if (openTeleportModal)
        {
            ImGui.OpenPopup(modalId);
            openTeleportModal = false;
        }

        var center = ImGui.GetMainViewport().GetCenter();
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(340, 0), new Vector2(420, 300));

        if (!ImGui.BeginPopupModal(modalId, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        if (pendingTeleportAetheryte is not { } aeth)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        bool ipcReady = teleporter.IsTeleporterAvailable();
        var tpInfo = teleporter.GetTeleportInfo(aeth.AetheryteId);

        ImGui.TextUnformatted($"Teleport to {aeth.Name}?");
        ImGui.TextDisabled($"{pendingTeleportZoneName}  ({aeth.MapX.ToString("F1", CultureInfo.InvariantCulture)}, {aeth.MapY.ToString("F1", CultureInfo.InvariantCulture)})");
        ImGui.Spacing();

        if (tpInfo.IsAttuned)
        {
            var costLabel = tpInfo.GilCost == 0 ? "Cost: Free" : $"Cost: {tpInfo.GilCost:N0} gil";
            ImGui.TextColored(new Vector4(0.95f, 0.85f, 0.35f, 1f), costLabel);
        }
        else
        {
            ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.35f, 1f), "This aetheryte is not currently available/attuned.");
        }

        if (!ipcReady)
        {
            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.35f, 1f), "Requires the 'Teleporter' plugin to be installed & enabled.");
        }

        if (!string.IsNullOrEmpty(pendingTeleportError))
        {
            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.95f, 0.40f, 0.35f, 1f), pendingTeleportError);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        bool canTeleport = ipcReady && tpInfo.IsAttuned;
        if (!canTeleport) ImGui.BeginDisabled();
        if (ImGui.Button("Yes", new Vector2(110, 0)))
        {
            if (teleporter.TryTeleport(aeth.AetheryteId, tpInfo.SubIndex, out var err))
            {
                pendingTeleportError = null;
                ImGui.CloseCurrentPopup();
            }
            else
            {
                pendingTeleportError = err;
            }
        }
        if (!canTeleport) ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("No", new Vector2(110, 0)) || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            pendingTeleportError = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private bool HandleZoomAndPan(bool isHovered, Vector2 mousePos, Vector2 topLeft, float side, float wheel)
    {
        if (isHovered && MathF.Abs(wheel) > 0.01f)
        {
            float oldZoom = zoom;
            float nextZoom = Math.Clamp(zoom * (wheel > 0 ? 1.2f : 1f / 1.2f), 1.0f, 5.0f);
            if (MathF.Abs(nextZoom - oldZoom) > 0.001f)
            {
                float relX = Math.Clamp((mousePos.X - topLeft.X) / side, 0f, 1f);
                float relY = Math.Clamp((mousePos.Y - topLeft.Y) / side, 0f, 1f);
                float oldHalf = 0.5f / oldZoom;
                float cursorU = (panCenterUv.X - oldHalf) + relX * (oldHalf * 2f);
                float cursorV = (panCenterUv.Y - oldHalf) + relY * (oldHalf * 2f);

                zoom = nextZoom;
                float newHalf = 0.5f / zoom;
                panCenterUv = new Vector2(
                    cursorU - (relX - 0.5f) * (newHalf * 2f),
                    cursorV - (relY - 0.5f) * (newHalf * 2f));
            }
        }

        bool clickedWithoutDrag = false;

        if (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            isDragging = true;
            wasDragMotion = false;
            dragStartMouse = mousePos;
            dragStartCenterUv = panCenterUv;
        }

        if (isDragging)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                var delta = mousePos - dragStartMouse;
                if (delta.Length() > 4.0f)
                {
                    wasDragMotion = true;
                }
                if (wasDragMotion)
                {
                    float uvPerPx = (1.0f / zoom) / side;
                    panCenterUv = dragStartCenterUv - delta * uvPerPx;
                }
            }
            else
            {
                if (!wasDragMotion && isHovered)
                {
                    clickedWithoutDrag = true;
                }
                isDragging = false;
                wasDragMotion = false;
            }
        }

        return clickedWithoutDrag;
    }

    private static void DrawSpawnNode(
        ImDrawListPtr dl,
        Vector2 pos,
        float r,
        SpawnPointDto pt,
        MappingNodeStateDto? serverNode,
        bool isLocalYellow,
        bool isFinalGreen)
    {
        // 1. Server Data -> RED (square if an A-rank is currently alive there, circle if cleared)
        if (serverNode != null)
        {
            if (serverNode.IsARankAlive)
            {
                var a = pos - new Vector2(r, r);
                var b = pos + new Vector2(r, r);
                dl.AddRectFilled(a, b, 0xFF2E2EE8); // ABGR -> Red
                dl.AddRect(a, b, 0xFF000000, 0f, ImDrawFlags.None, 2.0f);
            }
            else
            {
                dl.AddCircleFilled(pos, r, 0xFF3333E6, 18); // ABGR -> Red
                dl.AddCircle(pos, r, 0xFF000000, 18, 1.8f);
            }
            return;
        }

        // 2. Local Manual Mark -> YELLOW
        if (isLocalYellow)
        {
            dl.AddCircleFilled(pos, r, 0xFF28E0FF, 18); // ABGR -> Bright Yellow
            dl.AddCircle(pos, r, 0xFF000000, 18, 1.8f);
            return;
        }

        // 3. Last remaining spot (all others are Red or Yellow) -> GREEN with pulse ring!
        if (isFinalGreen)
        {
            float pulse = (MathF.Sin((float)ImGui.GetTime() * 4.5f) + 1f) * 0.5f;
            dl.AddCircle(pos, r * (1.55f + pulse * 0.55f), 0xDD44FF66, 24, 2.4f);
            dl.AddCircleFilled(pos, r * 1.15f, 0xFF3CE855, 20); // ABGR -> Vivid Green
            dl.AddCircle(pos, r * 1.15f, 0xFF000000, 20, 2.0f);
            return;
        }

        // 4. Unchecked Non-B / S-Exclusive candidate -> Purple Diamond
        if (pt.IsNonBPoint)
        {
            float d = r * 1.2f;
            var p1 = new Vector2(pos.X, pos.Y - d);
            var p2 = new Vector2(pos.X + d, pos.Y);
            var p3 = new Vector2(pos.X, pos.Y + d);
            var p4 = new Vector2(pos.X - d, pos.Y);
            dl.AddQuadFilled(p1, p2, p3, p4, 0xFFEE55CC);
            dl.AddQuad(p1, p2, p3, p4, 0xFFFFFFFF, 1.8f);
            return;
        }

        // 5. Unchecked Open Candidate -> Crisp White circle with dark outline
        dl.AddCircleFilled(pos, r, 0xFFF2F2F5, 18);
        dl.AddCircle(pos, r, 0xFF000000, 18, 1.8f);
    }

    private static void DrawDottedCircle(ImDrawListPtr dl, Vector2 center, float radius, uint dotColor, uint shadowColor)
    {
        if (radius < 8f) return;

        float circumference = 2f * MathF.PI * radius;
        int dotCount = Math.Clamp((int)MathF.Round(circumference / 7.5f), 16, 128);
        float step = (2f * MathF.PI) / dotCount;

        for (int i = 0; i < dotCount; i++)
        {
            float angle = i * step;
            var pt = new Vector2(
                center.X + MathF.Cos(angle) * radius,
                center.Y + MathF.Sin(angle) * radius);

            dl.AddCircleFilled(pt, 2.05f, shadowColor, 8);
            dl.AddCircleFilled(pt, 1.35f, dotColor, 8);
        }
    }

    private static void DrawPlayerArrow(ImDrawListPtr dl, Vector2 pos, float rotation, float size)
    {
        var fwd = new Vector2(MathF.Sin(rotation), MathF.Cos(rotation));
        var right = new Vector2(-fwd.Y, fwd.X);

        var tip = pos + fwd * (size * 1.35f);
        var leftWing = pos - fwd * (size * 0.75f) - right * (size * 0.85f);
        var rightWing = pos - fwd * (size * 0.75f) + right * (size * 0.85f);

        dl.AddTriangleFilled(tip, leftWing, rightWing, 0xFFFFEE33); // ABGR -> Cyan
        dl.AddTriangle(tip, leftWing, rightWing, 0xFF000000, 1.8f);
    }

    private static void DrawLegendRow()
    {
        ImGui.TextColored(new Vector4(0.95f, 0.95f, 0.96f, 1f), "● Open");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0.80f, 0.35f, 0.95f, 1f), "◆ Non-B");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0.92f, 0.22f, 0.22f, 1f), "● Server");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(1.0f, 0.88f, 0.16f, 1f), "● Manual (Local)");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0.28f, 0.92f, 0.42f, 1f), "◎ Last Spot / Alive S");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0.20f, 0.93f, 1.0f, 1f), "▲ You");
    }
}
