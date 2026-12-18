using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using HuntMe.Services;

namespace HuntMe.Windows;

/// <summary>
/// Standalone pop-out Kill Counter window (toggled via '/hcount' or the 'Pop Out' button in Spawn Guide)
/// and shared renderer for the embedded Kill Counter panel inside Spawn Guide.
/// </summary>
public sealed class KillCounterWindow : Window
{
    private readonly Configuration config;
    private readonly KillCounterService killCounter;

    private uint focusedMobId;
    private bool followZoneInPopout = true;

    public KillCounterWindow(Configuration config, KillCounterService killCounter)
        : base("HuntMe — Kill Counter##HuntMeKillCounter", ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.config = config;
        this.killCounter = killCounter;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(280, 120),
            MaximumSize = new Vector2(520, 420),
        };
    }

    public void FocusMob(uint mobId, bool openWindow = true)
    {
        if (killCounter.HasCounterForMob(mobId))
        {
            focusedMobId = mobId;
            followZoneInPopout = false;
        }
        if (openWindow)
        {
            IsOpen = true;
        }
    }

    /// <summary>Draws the embedded Kill Counter panel inside Spawn Guide for kill-based S-Ranks.</summary>
    public void DrawEmbedded(uint mobId)
    {
        var counter = killCounter.GetCounterForMob(mobId);
        if (counter == null) return;

        killCounter.NotifyUiVisible();

        ImGui.TextColored(new Vector4(0.55f, 0.85f, 0.98f, 1f), "Kill Counter");
        ImGui.SameLine();
        if (ImGui.SmallButton("Pop Out##KillCounterPopOut"))
        {
            FocusMob(counter.MobId, openWindow: true);
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Open standalone Kill Counter window (/hcount)");
        }

        DrawCounterBody(counter, "embedded");
    }

    public override void Draw()
    {
        killCounter.NotifyUiVisible();

        var counters = killCounter.Counters;
        if (counters.Count == 0)
        {
            ImGui.TextDisabled("Kill counter unavailable.");
            return;
        }

        // Auto-follow current zone when enabled and player enters a kill-count zone
        if (followZoneInPopout)
        {
            var zoneCounter = counters.FirstOrDefault(c => killCounter.IsInCounterZone(c));
            if (zoneCounter != null)
            {
                focusedMobId = zoneCounter.MobId;
            }
        }

        var active = killCounter.GetCounterForMob(focusedMobId) ?? counters[0];
        focusedMobId = active.MobId;

        ImGui.Checkbox("Current Zone##PopCounterFollow", ref followZoneInPopout);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Automatically switch to the kill counter for your current zone.");
        }

        ImGui.SameLine(0, 8);
        ImGui.SetNextItemWidth(190);
        var preview = $"[{RespawnCalculator.ExpansionShortName(active.Expansion)}] {active.SRankName}";
        if (ImGui.BeginCombo("##PopCounterSelect", preview))
        {
            foreach (var c in counters)
            {
                bool isSel = c.MobId == active.MobId;
                if (ImGui.Selectable($"##kc_{c.MobId}", isSel))
                {
                    focusedMobId = c.MobId;
                    followZoneInPopout = false;
                }
                ImGui.SameLine();
                ImGui.TextUnformatted($"[{RespawnCalculator.ExpansionShortName(c.Expansion)}] {c.SRankName}");
                ImGui.SameLine();
                ImGui.TextDisabled($"[{c.ZoneName}]");
            }
            ImGui.EndCombo();
        }

        ImGui.Separator();
        DrawCounterBody(active, "popout");
    }

    private void DrawCounterBody(SRankKillCounter counter, string idSuffix)
    {
        bool inZone = killCounter.IsInCounterZone(counter);

        float tableWidth = idSuffix == "embedded"
            ? Math.Min(380f, Math.Max(260f, ImGui.GetContentRegionAvail().X))
            : Math.Max(265f, ImGui.GetContentRegionAvail().X);

        if (ImGui.BeginTable($"##KillCounterTable_{idSuffix}", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg, new Vector2(tableWidth, 0)))
        {
            ImGui.TableSetupColumn("Target Mob", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Kills", ImGuiTableColumnFlags.WidthFixed, 92f);

            foreach (var target in counter.Targets)
            {
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(target.DisplayName);

                ImGui.TableNextColumn();
                var countText = $"{target.Count} / {target.Quota}";
                if (target.Count >= target.Quota)
                {
                    ImGui.TextColored(new Vector4(0.35f, 0.92f, 0.48f, 1f), countText);
                }
                else
                {
                    ImGui.TextUnformatted(countText);
                }
            }

            ImGui.EndTable();
        }

        bool bg = config.CountKillsInBackground;
        if (ImGui.Checkbox($"Count in background##kc_bg_{idSuffix}", ref bg))
        {
            config.CountKillsInBackground = bg;
            config.Save();
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Keep counting visible mob deaths even while the counter window is closed.");
        }

        ImGui.SameLine(0, 12);
        if (ImGui.SmallButton($"Reset##kc_reset_{idSuffix}"))
        {
            counter.Reset();
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"Reset kill counts for {counter.SRankName} to 0");
        }

        if (inZone)
        {
            ImGui.TextColored(new Vector4(0.35f, 0.90f, 0.50f, 1f), $"● Counting visible kills in {counter.ZoneName}");
        }
        else
        {
            ImGui.TextDisabled($"Go to {counter.ZoneName} to count visible kills automatically.");
        }
    }
}
