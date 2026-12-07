using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using HuntMe.Models;
using HuntMe.Services;

namespace HuntMe.Windows;

public sealed class MainWindow : Window
{
    private readonly Configuration config;
    private readonly HuntMeClient client;
    private readonly WeatherForecastService weatherService;
    private readonly MapRenderer mapRenderer;
    private readonly IClientState clientState;
    private readonly IGameGui gameGui;
    private readonly Action openConfig;
    private readonly Action openMapPopout;

    // Multi-select Tracker filter state (when *FilterActive is false, all items are included)
    private bool expFilterActive;
    private readonly HashSet<byte> selectedExpansions = new();
    private bool worldFilterActive;
    private readonly HashSet<ushort> selectedWorlds = new();
    private bool phaseFilterActive;
    private readonly HashSet<CyclePhase> selectedPhases = new();
    private string searchQuery = string.Empty;

    // Spawn Guide & Map tab jump state
    private uint selectedGuideMobId;
    private ushort selectedGuideWorldId;
    private byte selectedGuideInstanceId;
    private bool requestGuideTabFocus;
    private bool requestMapTabFocus;

    // Clicked status bar "WINDOW" detail popup state
    private (ushort WorldId, uint MobId, byte InstanceId)? activePopupKey;
    private bool openWindowPopup;

    private static readonly (byte Value, string Label)[] ExpansionOptions =
    [
        (7, "DT"),
        (6, "EW"),
        (5, "ShB"),
        (4, "StB"),
        (3, "HW"),
        (2, "ARR"),
    ];

    private static readonly (CyclePhase Phase, string Label)[] PhaseOptions =
    [
        (CyclePhase.Capped, "Capped"),
        (CyclePhase.Open, "Open"),
        (CyclePhase.Cooldown, "Closed"),
    ];

    public MainWindow(
        Configuration config,
        HuntMeClient client,
        WeatherForecastService weatherService,
        MapRenderer mapRenderer,
        IClientState clientState,
        IGameGui gameGui,
        Action openConfig,
        Action openMapPopout)
        : base("HuntMe — S-Rank Tracker##HuntMeMain", ImGuiWindowFlags.None)
    {
        this.config = config;
        this.client = client;
        this.weatherService = weatherService;
        this.mapRenderer = mapRenderer;
        this.clientState = clientState;
        this.gameGui = gameGui;
        this.openConfig = openConfig;
        this.openMapPopout = openMapPopout;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(760, 440),
            MaximumSize = new Vector2(1920, 1200),
        };
    }

    public override void Draw()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var clock = weatherService.GetEorzeanClock(nowUtc);

        DrawHeader(clock);
        ImGui.Separator();

        if (ImGui.BeginTabBar("##HuntMeTabs"))
        {
            if (ImGui.BeginTabItem("Respawn Tracker"))
            {
                DrawTrackerTab(nowUtc);
                ImGui.EndTabItem();
            }

            var guideFlags = requestGuideTabFocus ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            requestGuideTabFocus = false;
            if (ImGui.BeginTabItem("Spawn Guide", guideFlags))
            {
                DrawSpawnGuideTab(nowUtc, clock);
                ImGui.EndTabItem();
            }

            var mapFlags = requestMapTabFocus ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            requestMapTabFocus = false;
            if (ImGui.BeginTabItem("S-Rank Map", mapFlags))
            {
                mapRenderer.Draw("embedded", openMapPopout);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        DrawWindowDetailPopup(nowUtc);
    }

    private void DrawHeader(EorzeanClockInfo clock)
    {
        var (status, detail, maintAt) = client.GetStatus();
        var statusColor = status switch
        {
            ConnectionStatus.Connected => new Vector4(0.30f, 0.85f, 0.45f, 1f),
            ConnectionStatus.Connecting => new Vector4(0.95f, 0.80f, 0.25f, 1f),
            ConnectionStatus.Error => new Vector4(0.95f, 0.35f, 0.35f, 1f),
            _ => new Vector4(0.65f, 0.65f, 0.65f, 1f),
        };

        ImGui.TextColored(statusColor, $"● {status}");
        ImGui.SameLine();
        ImGui.TextDisabled($"— {detail}");

        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();
        var moonColor = (clock.IsNewMoon || clock.IsFullMoon)
            ? new Vector4(0.98f, 0.84f, 0.30f, 1f)
            : new Vector4(0.80f, 0.84f, 0.90f, 1f);
        ImGui.TextColored(moonColor, $"ET {clock.EorzeanHour:D2}:{clock.EorzeanMinute:D2} ({clock.MoonPhaseName})");

        if (maintAt.HasValue)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"| Maint: {maintAt.Value.ToLocalTime():MM-dd HH:mm}");
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("Settings"))
        {
            openConfig();
        }
    }

    private void DrawTrackerTab(DateTimeOffset nowUtc)
    {
        var scopedWorlds = client.GetScopedWorlds();
        var sRanks = client.GetSRankMobs();

        // Remove any previously selected worlds that are no longer in the subscribed DCs
        var validWorldIds = scopedWorlds.Select(w => w.WorldId).ToHashSet();
        selectedWorlds.RemoveWhere(id => !validWorldIds.Contains(id));

        bool multiDc = scopedWorlds.Select(w => w.DcId).Distinct().Count() > 1;

        // 1. Multi-select Expansion dropdown
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Exp:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(105);
        var expPreview = BuildMultiPreview(
            expFilterActive,
            selectedExpansions.Count,
            ExpansionOptions.Length,
            "All",
            () => ExpansionOptions.Where(o => selectedExpansions.Contains(o.Value)).Select(o => o.Label));
        if (ImGui.BeginCombo("##ExpFilter", expPreview))
        {
            if (ImGui.SmallButton("All##ExpAll"))
            {
                expFilterActive = false;
                selectedExpansions.Clear();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("None##ExpNone"))
            {
                expFilterActive = true;
                selectedExpansions.Clear();
            }
            ImGui.Separator();
            foreach (var (val, label) in ExpansionOptions)
            {
                bool isSelected = !expFilterActive || selectedExpansions.Contains(val);
                if (ImGui.Checkbox($"{label}##exp_{val}", ref isSelected))
                {
                    ToggleFilterCheckbox(ref expFilterActive, selectedExpansions, ExpansionOptions.Select(o => o.Value), val, isSelected);
                }
            }
            ImGui.EndCombo();
        }

        // 2. Multi-select World dropdown (grouped by Data Center when multiple DCs are active)
        ImGui.SameLine(0, 12);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("World:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(multiDc ? 165 : 135);
        var worldPreview = BuildMultiPreview(
            worldFilterActive,
            selectedWorlds.Count,
            scopedWorlds.Count,
            "All Worlds",
            () => scopedWorlds.Where(w => selectedWorlds.Contains(w.WorldId)).Select(w => w.Name));
        if (ImGui.BeginCombo("##WorldFilter", worldPreview, ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.SmallButton("All##WorldAll"))
            {
                worldFilterActive = false;
                selectedWorlds.Clear();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("None##WorldNone"))
            {
                worldFilterActive = true;
                selectedWorlds.Clear();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Current##WorldCur"))
            {
                var (curWid, _, _) = client.GetActiveScope();
                selectedWorlds.Clear();
                if (validWorldIds.Contains(curWid))
                {
                    worldFilterActive = true;
                    selectedWorlds.Add(curWid);
                }
            }
            ImGui.Separator();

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
                    var dcId = grp.Key;
                    var dcName = client.GetDataCenterName(dcId);
                    var dcWorlds = grp.OrderBy(w => w.Name, StringComparer.Ordinal).ToList();
                    var dcRegion = dcWorlds[0].Region;

                    if (gi > 0) ImGui.Separator();

                    ImGui.TextColored(new Vector4(0.95f, 0.82f, 0.35f, 1f), $"{dcName} ({dcRegion})");
                    ImGui.SameLine();
                    bool allInDcChecked = dcWorlds.All(w => !worldFilterActive || selectedWorlds.Contains(w.WorldId));
                    if (ImGui.SmallButton(allInDcChecked ? $"None##dc_none_{dcId}" : $"All##dc_all_{dcId}"))
                    {
                        if (!worldFilterActive)
                        {
                            // Switching from All -> uncheck this DC's worlds
                            worldFilterActive = true;
                            selectedWorlds.Clear();
                            foreach (var w in scopedWorlds)
                            {
                                if (w.DcId != dcId) selectedWorlds.Add(w.WorldId);
                            }
                        }
                        else if (allInDcChecked)
                        {
                            foreach (var w in dcWorlds) selectedWorlds.Remove(w.WorldId);
                        }
                        else
                        {
                            foreach (var w in dcWorlds) selectedWorlds.Add(w.WorldId);
                            if (selectedWorlds.Count >= scopedWorlds.Count)
                            {
                                worldFilterActive = false;
                                selectedWorlds.Clear();
                            }
                        }
                    }

                    ImGui.Indent(12f);
                    foreach (var w in dcWorlds)
                    {
                        bool isSelected = !worldFilterActive || selectedWorlds.Contains(w.WorldId);
                        if (ImGui.Checkbox($"{w.Name}##w_{w.WorldId}", ref isSelected))
                        {
                            ToggleFilterCheckbox(ref worldFilterActive, selectedWorlds, scopedWorlds.Select(x => x.WorldId), w.WorldId, isSelected);
                        }
                    }
                    ImGui.Unindent(12f);
                }
            }
            else
            {
                foreach (var w in scopedWorlds)
                {
                    bool isSelected = !worldFilterActive || selectedWorlds.Contains(w.WorldId);
                    if (ImGui.Checkbox($"{w.Name}##w_{w.WorldId}", ref isSelected))
                    {
                        ToggleFilterCheckbox(ref worldFilterActive, selectedWorlds, scopedWorlds.Select(x => x.WorldId), w.WorldId, isSelected);
                    }
                }
            }
            ImGui.EndCombo();
        }

        // 3. Multi-select Status dropdown (Capped, Open, Closed only)
        ImGui.SameLine(0, 12);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Status:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(145);
        var statusPreview = BuildMultiPreview(
            phaseFilterActive,
            selectedPhases.Count,
            PhaseOptions.Length,
            "All",
            () => PhaseOptions.Where(p => selectedPhases.Contains(p.Phase)).Select(p => p.Label));
        if (ImGui.BeginCombo("##StatusFilter", statusPreview))
        {
            if (ImGui.SmallButton("All##PhaseAll"))
            {
                phaseFilterActive = false;
                selectedPhases.Clear();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("None##PhaseNone"))
            {
                phaseFilterActive = true;
                selectedPhases.Clear();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Open/Cap##PhaseActive"))
            {
                phaseFilterActive = true;
                selectedPhases.Clear();
                selectedPhases.Add(CyclePhase.Capped);
                selectedPhases.Add(CyclePhase.Open);
            }
            ImGui.Separator();
            foreach (var (phase, label) in PhaseOptions)
            {
                bool isSelected = !phaseFilterActive || selectedPhases.Contains(phase);
                if (ImGui.Checkbox($"{label}##ph_{(int)phase}", ref isSelected))
                {
                    ToggleFilterCheckbox(ref phaseFilterActive, selectedPhases, PhaseOptions.Select(p => p.Phase), phase, isSelected);
                }
            }
            ImGui.EndCombo();
        }

        ImGui.SameLine(0, 12);
        ImGui.SetNextItemWidth(175);
        ImGui.InputTextWithHint("##SearchFilter", "Search mob or zone...", ref searchQuery, 64);

        ImGui.Spacing();

        if (sRanks.Count == 0)
        {
            ImGui.TextDisabled("Loading hunt data...");
            return;
        }

        var targetWorlds = worldFilterActive
            ? scopedWorlds.Where(w => selectedWorlds.Contains(w.WorldId)).ToList()
            : scopedWorlds.ToList();

        var allStates = client.GetMobStatesSnapshot();
        var stateLookup = allStates.ToDictionary(s => new MobStateKey(s.WorldId, s.MobId, s.InstanceId));

        var query = searchQuery.Trim();

        var rows = new List<(WorldDto World, HuntMobDto Mob, byte InstanceId, MobCycleStateDto? State, ComputedCycle Cycle, string ZoneName)>();

        foreach (var mob in sRanks)
        {
            if (expFilterActive && !selectedExpansions.Contains(mob.Expansion)) continue;

            var zoneName = client.GetZoneName(mob.TerritoryId);
            if (!string.IsNullOrEmpty(query) &&
                !mob.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !zoneName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var world in targetWorlds)
            {
                var worldMaintAt = client.GetEffectiveMaintenanceAt(world.WorldId);
                byte instCount = client.GetZoneInstanceCount(world.Region, mob.TerritoryId);

                if (instCount <= 1)
                {
                    // Uninstanced zone: only track Instance 0 (hides old historical i1/i2/i3 rows)
                    stateLookup.TryGetValue(new MobStateKey(world.WorldId, mob.MobId, 0), out var st);
                    var cycle = RespawnCalculator.Compute(mob, st, worldMaintAt, nowUtc);
                    if (!phaseFilterActive || selectedPhases.Contains(cycle.Phase))
                    {
                        rows.Add((world, mob, 0, st, cycle, zoneName));
                    }
                }
                else
                {
                    // Instanced zone: show active Instances 1..instCount
                    for (byte inst = 1; inst <= instCount; inst++)
                    {
                        stateLookup.TryGetValue(new MobStateKey(world.WorldId, mob.MobId, inst), out var st);
                        var cycle = RespawnCalculator.Compute(mob, st, worldMaintAt, nowUtc);
                        if (!phaseFilterActive || selectedPhases.Contains(cycle.Phase))
                        {
                            rows.Add((world, mob, inst, st, cycle, zoneName));
                        }
                    }
                }
            }
        }

        rows.Sort((a, b) =>
        {
            int cmp = a.Cycle.SortScore.CompareTo(b.Cycle.SortScore);
            if (cmp != 0) return cmp;
            cmp = b.Mob.Expansion.CompareTo(a.Mob.Expansion);
            if (cmp != 0) return cmp;
            return string.Compare(a.Mob.Name, b.Mob.Name, StringComparison.Ordinal);
        });

        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY;

        int colCount = multiDc ? 7 : 6;
        if (!ImGui.BeginTable("##HuntMeSRankTable", colCount, flags, new Vector2(0, 0))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        if (multiDc)
        {
            ImGui.TableSetupColumn("DC", ImGuiTableColumnFlags.WidthFixed, 72);
        }
        ImGui.TableSetupColumn("World", ImGuiTableColumnFlags.WidthFixed, 95);
        ImGui.TableSetupColumn("S-Rank", ImGuiTableColumnFlags.WidthStretch, 1.15f);
        ImGui.TableSetupColumn("Zone", ImGuiTableColumnFlags.WidthStretch, 1.10f);
        ImGui.TableSetupColumn("Respawn Cycle (Click)", ImGuiTableColumnFlags.WidthFixed, 175);
        ImGui.TableSetupColumn("ETA / Status", ImGuiTableColumnFlags.WidthStretch, 1.0f);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 130);
        ImGui.TableHeadersRow();

        foreach (var (world, mob, inst, st, cycle, zoneName) in rows)
        {
            ImGui.TableNextRow();
            ImGui.PushID($"{world.WorldId}_{mob.MobId}_{inst}");

            if (multiDc)
            {
                ImGui.TableNextColumn();
                ImGui.TextColored(new Vector4(0.82f, 0.78f, 0.56f, 1f), client.GetDataCenterName(world.DcId));
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(world.Name);

            ImGui.TableNextColumn();
            ImGui.TextDisabled($"[{RespawnCalculator.ExpansionShortName(mob.Expansion)}]");
            ImGui.SameLine();
            ImGui.TextUnformatted(mob.Name);

            ImGui.TableNextColumn();
            var zoneText = inst > 0 ? $"{zoneName} (i{inst})" : zoneName;
            ImGui.TextUnformatted(zoneText);

            ImGui.TableNextColumn();
            if (DrawClickableCycleBar(cycle))
            {
                activePopupKey = (world.WorldId, mob.MobId, inst);
                openWindowPopup = true;
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Click for full respawn window details");
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(cycle.EtaText);

            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Guide"))
            {
                selectedGuideMobId = mob.MobId;
                selectedGuideWorldId = world.WorldId;
                selectedGuideInstanceId = inst;
                config.FollowCurrentZone = false;
                requestGuideTabFocus = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Map"))
            {
                mapRenderer.FocusZone(mob.TerritoryId, world.WorldId, inst);
                requestMapTabFocus = true;
            }
            if (cycle.Phase == CyclePhase.Alive && st != null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Flag"))
                {
                    OpenFlagForMob(mob, st);
                }
            }
            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void DrawWindowDetailPopup(DateTimeOffset nowUtc)
    {
        if (openWindowPopup)
        {
            ImGui.OpenPopup("WINDOW##HuntMeWindowDetail");
            openWindowPopup = false;
        }

        ImGui.SetNextWindowSizeConstraints(new Vector2(480, 0), new Vector2(480, 600));
        if (!ImGui.BeginPopup("WINDOW##HuntMeWindowDetail", ImGuiWindowFlags.AlwaysAutoResize))
            return;

        if (activePopupKey is not { } key)
        {
            ImGui.EndPopup();
            return;
        }

        var mob = client.GetMobDefinition(key.MobId);
        if (mob == null)
        {
            ImGui.TextDisabled("Mob data unavailable.");
            ImGui.EndPopup();
            return;
        }

        var worldMaintAt = client.GetEffectiveMaintenanceAt(key.WorldId);
        var st = client.GetMobState(key.WorldId, key.MobId, key.InstanceId);
        var cycle = RespawnCalculator.Compute(mob, st, worldMaintAt, nowUtc);
        var worldName = client.GetWorldName(key.WorldId);
        var zoneName = client.GetZoneName(mob.TerritoryId);

        // Header strip
        ImGui.TextDisabled($"WINDOW  •  {worldName}  •  {zoneName}{(key.InstanceId > 0 ? $" (Instance {key.InstanceId})" : "")}");
        ImGui.Spacing();

        // Full-width colored progress bar matching the reference screenshots
        var barColor = GetPhaseBarColor(cycle.Phase);
        var barPctText = cycle.Phase switch
        {
            CyclePhase.Capped => $"{cycle.RawPercent:F0}%",
            CyclePhase.Open => $"{cycle.RawPercent:F0}%",
            CyclePhase.Cooldown => $"{cycle.RawPercent:F0}%",
            CyclePhase.Alive => $"ALIVE {cycle.RawPercent:F1}%",
            _ => "UNKNOWN",
        };
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, barColor);
        ImGui.ProgressBar(cycle.Progress01, new Vector2(464, 22), barPctText);
        ImGui.PopStyleColor();

        ImGui.Spacing();

        // Colored headline sentence
        switch (cycle.Phase)
        {
            case CyclePhase.Open:
                ImGui.TextColored(GetPhaseTextColor(CyclePhase.Open), "Window is open.");
                ImGui.SameLine();
                ImGui.TextUnformatted($"{mob.Name} can spawn.");
                break;
            case CyclePhase.Capped:
                ImGui.TextColored(GetPhaseTextColor(CyclePhase.Capped), "Window has capped.");
                ImGui.SameLine();
                ImGui.TextUnformatted($"{mob.Name} can spawn.");
                break;
            case CyclePhase.Cooldown:
                ImGui.TextColored(GetPhaseTextColor(CyclePhase.Cooldown), "Window is currently closed.");
                ImGui.SameLine();
                ImGui.TextUnformatted($"{mob.Name} cannot spawn yet.");
                break;
            case CyclePhase.Alive:
                ImGui.TextColored(GetPhaseTextColor(CyclePhase.Alive), $"{mob.Name} is currently ALIVE!");
                if (st != null)
                {
                    ImGui.SameLine();
                    ImGui.TextUnformatted($"({cycle.RawPercent:F1}% HP • {st.Players} players)");
                }
                break;
            default:
                ImGui.TextDisabled($"No recent kill or maintenance reset recorded for {mob.Name}.");
                break;
        }

        ImGui.Spacing();

        // Timestamp timeline rows
        if (cycle.CycleStartAt.HasValue)
        {
            var startPrefix = cycle.IsPostMaint ? "Maintenance reset" : "Last killed";
            ImGui.BulletText($"{startPrefix} {RespawnCalculator.FormatRelativeDate(cycle.CycleStartAt.Value, nowUtc)}.");
        }
        if (cycle.MinOpenAt.HasValue)
        {
            var openPrefix = nowUtc >= cycle.MinOpenAt.Value ? "Opened" : "Opens";
            ImGui.BulletText($"{openPrefix} {RespawnCalculator.FormatRelativeDate(cycle.MinOpenAt.Value, nowUtc)}.");
        }
        if (cycle.MaxOpenAt.HasValue)
        {
            var capPrefix = nowUtc >= cycle.MaxOpenAt.Value ? "Reached cap" : "Will reach cap";
            ImGui.BulletText($"{capPrefix} {RespawnCalculator.FormatRelativeDate(cycle.MaxOpenAt.Value, nowUtc)}.");
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // Regular vs Post-Maintenance reference table
        if (ImGui.BeginTable("##WindowTimersTable", 3, ImGuiTableFlags.SizingStretchProp, new Vector2(464, 0)))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("Regular:");
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"Min: {mob.NormalMinSec / 3600.0:0.##}h");
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"Cap: {mob.NormalMaxSec / 3600.0:0.##}h");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("Post-Maintenance:");
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"Min: {mob.MaintMinSec / 3600.0:0.##}h");
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"Cap: {mob.MaintMaxSec / 3600.0:0.##}h");

            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.Button("Spawn Guide"))
        {
            selectedGuideMobId = mob.MobId;
            selectedGuideWorldId = key.WorldId;
            selectedGuideInstanceId = key.InstanceId;
            config.FollowCurrentZone = false;
            requestGuideTabFocus = true;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Zone Map"))
        {
            mapRenderer.FocusZone(mob.TerritoryId, key.WorldId, key.InstanceId);
            requestMapTabFocus = true;
            ImGui.CloseCurrentPopup();
        }
        if (cycle.Phase == CyclePhase.Alive && st != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Open Flag"))
            {
                OpenFlagForMob(mob, st);
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Close"))
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawSpawnGuideTab(DateTimeOffset nowUtc, EorzeanClockInfo clock)
    {
        var sRanks = client.GetSRankMobs();
        if (sRanks.Count == 0)
        {
            ImGui.TextDisabled("Loading hunt data...");
            return;
        }

        var follow = config.FollowCurrentZone;
        if (ImGui.Checkbox("Current Zone", ref follow))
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
            var zoneMob = client.GetSRankForZone(clientState.TerritoryType);
            if (zoneMob != null)
            {
                selectedGuideMobId = zoneMob.MobId;
                selectedGuideInstanceId = CurrentInstanceHelper.GetCurrentInstanceId();
            }
            if (activeWorldId != 0 && scopedWorlds.Any(w => w.WorldId == activeWorldId))
            {
                selectedGuideWorldId = activeWorldId;
            }
        }

        var selectedMob = sRanks.FirstOrDefault(m => m.MobId == selectedGuideMobId) ?? sRanks[0];
        selectedGuideMobId = selectedMob.MobId;

        ImGui.SameLine(0, 12);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("S-Rank:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(270);
        var mobPreview = $"[{RespawnCalculator.ExpansionShortName(selectedMob.Expansion)}] {selectedMob.Name} — {client.GetZoneName(selectedMob.TerritoryId)}";
        if (ImGui.BeginCombo("##GuideMobSelect", mobPreview))
        {
            foreach (var m in sRanks)
            {
                var label = $"[{RespawnCalculator.ExpansionShortName(m.Expansion)}] {m.Name} — {client.GetZoneName(m.TerritoryId)}";
                if (ImGui.Selectable(label, m.MobId == selectedMob.MobId))
                {
                    selectedGuideMobId = m.MobId;
                    config.FollowCurrentZone = false;
                }
            }
            ImGui.EndCombo();
        }

        if (selectedGuideWorldId == 0 || (scopedWorlds.Count > 0 && !scopedWorlds.Any(w => w.WorldId == selectedGuideWorldId)))
        {
            selectedGuideWorldId = scopedWorlds.Any(w => w.WorldId == activeWorldId)
                ? activeWorldId
                : (scopedWorlds.FirstOrDefault()?.WorldId ?? config.DefaultWorldId);
        }

        // Clamp guide instance to valid instances for this (world, zone)
        byte guideInstCount = client.GetZoneInstanceCountForWorld(selectedGuideWorldId, selectedMob.TerritoryId);
        if (guideInstCount <= 1)
        {
            selectedGuideInstanceId = 0;
        }
        else if (selectedGuideInstanceId < 1 || selectedGuideInstanceId > guideInstCount)
        {
            selectedGuideInstanceId = 1;
        }

        bool multiDc = scopedWorlds.Select(w => w.DcId).Distinct().Count() > 1;
        ImGui.SameLine(0, 12);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("World:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(multiDc ? 160 : 125);
        var guideWorldPreview = multiDc
            ? $"{client.GetWorldName(selectedGuideWorldId)} ({client.GetDataCenterName(scopedWorlds.FirstOrDefault(w => w.WorldId == selectedGuideWorldId)?.DcId ?? 0)})"
            : client.GetWorldName(selectedGuideWorldId);
        if (ImGui.BeginCombo("##GuideWorld", guideWorldPreview, ImGuiComboFlags.HeightLarge))
        {
            if (DrawGroupedWorldSelectables(scopedWorlds, multiDc, ref selectedGuideWorldId))
            {
                config.FollowCurrentZone = false;
            }
            ImGui.EndCombo();
        }

        if (guideInstCount > 1)
        {
            ImGui.SameLine(0, 10);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Inst:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(56);
            if (ImGui.BeginCombo("##GuideInst", selectedGuideInstanceId.ToString()))
            {
                for (byte i = 1; i <= guideInstCount; i++)
                {
                    if (ImGui.Selectable($"Instance {i}", selectedGuideInstanceId == i))
                    {
                        selectedGuideInstanceId = i;
                        config.FollowCurrentZone = false;
                    }
                }
                ImGui.EndCombo();
            }
        }

        ImGui.Separator();

        // Top summary row
        var guideMaintAt = client.GetEffectiveMaintenanceAt(selectedGuideWorldId);
        var mobState = client.GetMobState(selectedGuideWorldId, selectedMob.MobId, selectedGuideInstanceId);
        var cycle = RespawnCalculator.Compute(selectedMob, mobState, guideMaintAt, nowUtc);

        ImGui.TextUnformatted($"{selectedMob.Name}");
        ImGui.SameLine();
        var instSuffix = selectedGuideInstanceId > 0 ? $" • Inst {selectedGuideInstanceId}" : "";
        ImGui.TextDisabled($"({client.GetZoneName(selectedMob.TerritoryId)}{instSuffix} • Trigger: {selectedMob.TriggerType.ToUpperInvariant()})");

        ImGui.SetNextItemWidth(220);
        if (DrawClickableCycleBar(cycle))
        {
            activePopupKey = (selectedGuideWorldId, selectedMob.MobId, selectedGuideInstanceId);
            openWindowPopup = true;
        }
        ImGui.SameLine();
        ImGui.TextUnformatted($"{cycle.EtaText}");

        ImGui.SameLine();
        if (ImGui.SmallButton("View Zone Map"))
        {
            mapRenderer.FocusZone(selectedMob.TerritoryId, selectedGuideWorldId, selectedGuideInstanceId);
            requestMapTabFocus = true;
        }

        if (cycle.Phase == CyclePhase.Alive && mobState != null)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Open Map Flag"))
            {
                OpenFlagForMob(selectedMob, mobState);
            }
        }

        ImGui.Spacing();

        // Spawn Condition card + detailed tips
        ImGui.TextColored(new Vector4(0.95f, 0.82f, 0.35f, 1f), "How to Spawn");
        var tips = selectedMob.SpawnTips;
        float boxHeight = (tips != null && tips.Count > 0) ? 145f : 64f;
        ImGui.BeginChild("##SpawnCondBox", new Vector2(0, boxHeight), true);
        var condText = string.IsNullOrWhiteSpace(selectedMob.SpawnConditionSummary)
            ? "No spawn condition notes recorded yet."
            : selectedMob.SpawnConditionSummary;
        ImGui.TextWrapped(condText);

        if (tips != null && tips.Count > 0)
        {
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            foreach (var tip in tips)
            {
                ImGui.Bullet();
                ImGui.SameLine();
                ImGui.TextWrapped(tip);
                ImGui.Spacing();
            }
        }
        ImGui.EndChild();

        ImGui.TextDisabled(
            $"Regular Window: {selectedMob.NormalMinSec / 3600.0:0.##}h – {selectedMob.NormalMaxSec / 3600.0:0.##}h   |   " +
            $"Post-Maint Window: {selectedMob.MaintMinSec / 3600.0:0.##}h – {selectedMob.MaintMaxSec / 3600.0:0.##}h");

        var zonePoints = client.GetSpawnPointsForZone(selectedMob.TerritoryId);
        var eliminated = client.GetMappingNodesForZone(selectedGuideWorldId, selectedMob.TerritoryId, selectedGuideInstanceId);
        int nonBCount = zonePoints.Count(p => p.IsNonBPoint);
        int sharedTotal = zonePoints.Count - nonBCount;
        ImGui.TextDisabled(
            $"Sonar Mapping ({client.GetWorldName(selectedGuideWorldId)}): " +
            $"{eliminated.Count} / {sharedTotal} shared points eliminated   |   {nonBCount} Non-B / S-exclusive points");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // Live Eorzean Clock & Moon Phase
        ImGui.TextColored(new Vector4(0.55f, 0.85f, 0.98f, 1f), "Eorzean Time, Moon Phase & Zone Weather Forecast");
        var newMoonText = clock.IsNewMoon ? "ACTIVE NOW" : $"in {RespawnCalculator.FormatShortSpan(clock.TimeUntilNextNewMoon)}";
        var fullMoonText = clock.IsFullMoon ? "ACTIVE NOW" : $"in {RespawnCalculator.FormatShortSpan(clock.TimeUntilNextFullMoon)}";
        ImGui.TextUnformatted(
            $"ET {clock.EorzeanHour:D2}:{clock.EorzeanMinute:D2}  |  Moon Day {clock.MoonDay}/32 ({clock.MoonPhaseName})  |  " +
            $"New Moon: {newMoonText}  |  Full Moon: {fullMoonText}");

        ImGui.Spacing();

        var forecast = weatherService.GetZoneForecast(selectedMob.TerritoryId, nowUtc, 6);
        if (forecast.Count == 0)
        {
            ImGui.TextDisabled("Weather forecast unavailable for this territory.");
            return;
        }

        if (ImGui.BeginTable("##WeatherForecastTable", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
        {
            ImGui.TableSetupColumn("Window", ImGuiTableColumnFlags.WidthFixed, 95);
            ImGui.TableSetupColumn("ET Start", ImGuiTableColumnFlags.WidthFixed, 80);
            ImGui.TableSetupColumn("Local Time", ImGuiTableColumnFlags.WidthFixed, 130);
            ImGui.TableSetupColumn("Weather", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();

            foreach (var w in forecast)
            {
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                if (w.IsCurrent)
                {
                    ImGui.TextColored(new Vector4(0.35f, 0.90f, 0.50f, 1f), "NOW");
                }
                else
                {
                    ImGui.TextDisabled($"+{RespawnCalculator.FormatShortSpan(w.RealStartUtc - nowUtc)}");
                }

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{w.EorzeanStartHour:D2}:00 ET");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{w.RealStartUtc.ToLocalTime():HH:mm} – {w.RealEndUtc.ToLocalTime():HH:mm}");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(w.WeatherName);
            }

            ImGui.EndTable();
        }
    }

    private static bool DrawClickableCycleBar(ComputedCycle cycle)
    {
        var barColor = GetPhaseBarColor(cycle.Phase);
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, barColor);
        ImGui.ProgressBar(cycle.Progress01, new Vector2(-1, 0), cycle.BarLabel);
        ImGui.PopStyleColor();
        return ImGui.IsItemClicked(ImGuiMouseButton.Left);
    }

    private static Vector4 GetPhaseBarColor(CyclePhase phase) => phase switch
    {
        CyclePhase.Open => new Vector4(0.32f, 0.78f, 0.36f, 1f),     // Green when open
        CyclePhase.Capped => new Vector4(0.26f, 0.70f, 0.88f, 1f),   // Blue when capped
        CyclePhase.Cooldown => new Vector4(0.45f, 0.48f, 0.52f, 1f), // Grey when dead / closed
        CyclePhase.Alive => new Vector4(0.95f, 0.70f, 0.16f, 1f),    // Gold when currently alive
        _ => new Vector4(0.24f, 0.25f, 0.28f, 1f),                   // Dark grey when unknown
    };

    private static Vector4 GetPhaseTextColor(CyclePhase phase) => phase switch
    {
        CyclePhase.Open => new Vector4(0.42f, 0.92f, 0.46f, 1f),
        CyclePhase.Capped => new Vector4(0.38f, 0.82f, 0.98f, 1f),
        CyclePhase.Cooldown => new Vector4(0.75f, 0.78f, 0.82f, 1f),
        CyclePhase.Alive => new Vector4(1.00f, 0.82f, 0.25f, 1f),
        _ => new Vector4(0.60f, 0.60f, 0.64f, 1f),
    };

    private static void ToggleFilterCheckbox<T>(ref bool filterActive, HashSet<T> selected, IEnumerable<T> allItems, T clickedItem, bool nowChecked)
    {
        var allList = allItems.ToList();
        if (!filterActive)
        {
            // Currently "All" — unchecking one item switches to explicit selection of all other items.
            if (!nowChecked)
            {
                filterActive = true;
                selected.Clear();
                foreach (var item in allList)
                {
                    if (!EqualityComparer<T>.Default.Equals(item, clickedItem))
                        selected.Add(item);
                }
            }
            return;
        }

        if (nowChecked) selected.Add(clickedItem);
        else selected.Remove(clickedItem);

        if (selected.Count >= allList.Count && allList.Count > 0)
        {
            filterActive = false;
            selected.Clear();
        }
    }

    private static string BuildMultiPreview(bool filterActive, int selectedCount, int totalCount, string allLabel, Func<IEnumerable<string>> getNames)
    {
        if (!filterActive || (selectedCount >= totalCount && totalCount > 0))
            return allLabel;
        if (selectedCount == 0)
            return "None";
        if (selectedCount <= 2)
            return string.Join(", ", getNames());
        return $"{selectedCount} selected";
    }

    private bool DrawGroupedWorldSelectables(IReadOnlyList<WorldDto> scopedWorlds, bool multiDc, ref ushort currentWorldId)
    {
        bool changed = false;
        if (!multiDc)
        {
            foreach (var w in scopedWorlds)
            {
                if (ImGui.Selectable(w.Name, w.WorldId == currentWorldId))
                {
                    currentWorldId = w.WorldId;
                    changed = true;
                }
            }
            return changed;
        }

        var groups = scopedWorlds
            .GroupBy(w => w.DcId)
            .OrderBy(g => g.First().Region, StringComparer.Ordinal)
            .ThenBy(g => client.GetDataCenterName(g.Key), StringComparer.Ordinal)
            .ToList();

        for (int i = 0; i < groups.Count; i++)
        {
            var grp = groups[i];
            if (i > 0) ImGui.Separator();
            ImGui.TextColored(new Vector4(0.95f, 0.82f, 0.35f, 1f), $"{client.GetDataCenterName(grp.Key)} ({grp.First().Region})");
            ImGui.Indent(10f);
            foreach (var w in grp.OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                if (ImGui.Selectable($"{w.Name}##gw_{w.WorldId}", w.WorldId == currentWorldId))
                {
                    currentWorldId = w.WorldId;
                    changed = true;
                }
            }
            ImGui.Unindent(10f);
        }
        return changed;
    }

    private void OpenFlagForMob(HuntMobDto mob, MobCycleStateDto st)
    {
        var zone = client.GetZone(mob.TerritoryId);
        if (zone == null) return;

        var (mx, my) = RespawnCalculator.WorldToMap(st.LastWorldX, st.LastWorldY, zone);
        var payload = new MapLinkPayload(zone.TerritoryId, zone.MapId, mx, my);
        gameGui.OpenMapWithMapLink(payload);
    }
}
