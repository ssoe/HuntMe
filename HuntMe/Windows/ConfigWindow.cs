using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using HuntMe.Services;

namespace HuntMe.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Configuration config;
    private readonly HuntMeClient client;

    private bool autoDetectScope;
    private HashSet<ushort> selectedDcIds;

    private static readonly (string Code, string Title)[] RegionColumns =
    [
        ("EU", "Europe (EU)"),
        ("NA", "North America (NA)"),
        ("JP", "Japan (JP)"),
        ("OCE", "Oceania (OCE)"),
    ];

    public ConfigWindow(Configuration config, HuntMeClient client)
        : base("HuntMe — Settings##HuntMeConfig", ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.config = config;
        this.client = client;

        autoDetectScope = config.AutoDetectPlayerScope;
        selectedDcIds = new HashSet<ushort>(config.SelectedDataCenterIds ?? [7]);
    }

    public override void Draw()
    {
        ImGui.TextColored(new Vector4(0.95f, 0.82f, 0.35f, 1f), "Data Centers");
        ImGui.Checkbox("Auto-select my logged-in character's Data Center", ref autoDetectScope);

        if (autoDetectScope)
        {
            var (wid, activeDc, activeReg) = client.GetActiveScope();
            ImGui.TextDisabled($"Detected: {client.GetWorldName(wid)} — {client.GetDataCenterName(activeDc)} ({activeReg})");
        }
        else
        {
            ImGui.TextDisabled("Select which Data Centers to show in HuntMe:");
            ImGui.Spacing();

            var allDcs = client.GetAvailableDataCenters();
            var byRegion = allDcs
                .GroupBy(d => d.Region, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key.ToUpperInvariant(), g => g.OrderBy(d => d.Name).ToList());

            if (ImGui.BeginTable("##DcRegionGrid", RegionColumns.Length, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchSame, new Vector2(560, 0)))
            {
                foreach (var (code, title) in RegionColumns)
                {
                    ImGui.TableSetupColumn(title);
                }
                ImGui.TableHeadersRow();
                ImGui.TableNextRow();

                foreach (var (code, _) in RegionColumns)
                {
                    ImGui.TableNextColumn();
                    if (!byRegion.TryGetValue(code, out var regionDcs) || regionDcs.Count == 0)
                    {
                        ImGui.TextDisabled("None");
                        continue;
                    }

                    bool allChecked = regionDcs.All(d => selectedDcIds.Contains(d.DcId));
                    if (ImGui.SmallButton(allChecked ? $"None##{code}" : $"All##{code}"))
                    {
                        if (allChecked)
                        {
                            foreach (var d in regionDcs) selectedDcIds.Remove(d.DcId);
                        }
                        else
                        {
                            foreach (var d in regionDcs) selectedDcIds.Add(d.DcId);
                        }
                    }

                    ImGui.Spacing();
                    foreach (var dc in regionDcs)
                    {
                        bool isChecked = selectedDcIds.Contains(dc.DcId);
                        if (ImGui.Checkbox($"{dc.Name}##dc_{dc.DcId}", ref isChecked))
                        {
                            if (isChecked) selectedDcIds.Add(dc.DcId);
                            else selectedDcIds.Remove(dc.DcId);
                        }
                    }
                }

                ImGui.EndTable();
            }

            if (selectedDcIds.Count == 0)
            {
                ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.35f, 1f), "Select at least one Data Center (defaults to Light if empty).");
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.Button("Save & Apply", new Vector2(140, 0)))
        {
            config.AutoDetectPlayerScope = autoDetectScope;
            config.SelectedDataCenterIds = selectedDcIds.Count > 0
                ? selectedDcIds.OrderBy(id => id).ToList()
                : [7];
            config.Save();
            client.StartOrRestart();
        }
    }
}
