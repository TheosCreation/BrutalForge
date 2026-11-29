using Brutal.ImGuiApi;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

/// <summary>Project physics layers: names, the collision matrix, query-ignored layers, and the shared layer dropdown.</summary>
public sealed partial class EditorApp
{
    private PhysicsLayerSettings? physicsLayersEdit;
    private bool physicsLayersDirty;

    /// <summary>True when an inspector integer field holds a physics layer (named "layer" or ending in "Layer").</summary>
    internal static bool IsPhysicsLayerField(string name) => name == "layer" || name.EndsWith("Layer", StringComparison.Ordinal);

    /// <summary>
    /// Dropdown of the project's named layers. With <paramref name="allowInherit"/>, -1 shows "From Colliders".
    /// Returns true when the user picked a different layer.
    /// </summary>
    internal static bool PhysicsLayerCombo(string id, ref int layer, bool allowInherit = false)
    {
        var settings = PhysicsLayerSettings.Current;
        var label = allowInherit && layer < 0 ? "From Colliders" : layer + ": " + settings.Label(layer);
        var changed = false;
        if (ImGui.BeginCombo(U8.Get(id), U8.Get(label)))
        {
            if (allowInherit && ImGui.Selectable("From Colliders"u8, layer < 0))
            {
                changed = layer >= 0;
                layer = -1;
            }
            for (var index = 0; index < PhysicsLayerSettings.Count; index++)
            {
                if (string.IsNullOrWhiteSpace(settings.Names[index]) && index != layer)
                    continue;
                if (ImGui.Selectable(U8.Get(index + ": " + settings.Label(index)), index == layer))
                {
                    changed = index != layer;
                    layer = index;
                }
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    private void PhysicsSimulationFields(PhysicsLayerSettings edit)
    {
        var simulation = edit.Simulation;
        var gravity = simulation.Gravity;
        if (ImGui.InputFloat3("Gravity"u8, ref gravity) && float.IsFinite(gravity.LengthSquared()))
            simulation = simulation with { Gravity = gravity };
        var gravity2D = simulation.Gravity2D;
        if (ImGui.InputFloat2("2D gravity"u8, ref gravity2D) && float.IsFinite(gravity2D.LengthSquared()))
            simulation = simulation with { Gravity2D = gravity2D };
        var timestep = simulation.FixedTimestep;
        if (ImGui.InputFloat("Fixed timestep (seconds)"u8, ref timestep, 0, 0, "%.6f"u8)
            && timestep is >= PhysicsSettings.MinimumTimestep and <= PhysicsSettings.MaximumTimestep)
            simulation = simulation with { FixedTimestep = timestep };
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Seconds simulated per physics step. Smaller is more precise and costs more."u8);
        if (simulation == edit.Simulation)
            return;
        edit.Simulation = simulation;
        physicsLayersDirty = true;
    }

    private void PhysicsLayersPanel()
    {
        var edit = physicsLayersEdit ??= PhysicsLayerSettings.Current.Clone();
        ImGui.TextWrapped("Every collider, rigidbody, CSG brush and character has one physics layer. The matrix decides which layers collide; queries skip layers marked 'Hidden from queries' unless they ask for them."u8);
        ImGui.SeparatorText("Simulation"u8);
        PhysicsSimulationFields(edit);
        ImGui.SeparatorText("Layers"u8);
        if (ImGui.BeginTable("physics-layer-names"u8, 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("#"u8, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Name"u8);
            ImGui.TableSetupColumn("Hidden from queries"u8, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();
            for (var index = 0; index < PhysicsLayerSettings.Count; index++)
            {
                ImGui.PushID(index);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Text(U8.Get(index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                ImGui.TableNextColumn();
                var key = "physics-layer-" + index;
                if (!settingsBuffers.TryGetValue(key, out var buffer))
                {
                    buffer = new(128);
                    buffer.SetValue((edit.Names[index] ?? "").AsSpan());
                    settingsBuffers[key] = buffer;
                }
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##name"u8, buffer))
                {
                    edit.Names[index] = buffer.ToString().Trim();
                    physicsLayersDirty = true;
                }
                ImGui.TableNextColumn();
                var ignored = (edit.QueryIgnored & PhysicsLayerSettings.Bit(index)) != 0;
                if (ImGui.Checkbox("##ignored"u8, ref ignored))
                {
                    edit.QueryIgnored = ignored ? edit.QueryIgnored | PhysicsLayerSettings.Bit(index) : edit.QueryIgnored & ~PhysicsLayerSettings.Bit(index);
                    physicsLayersDirty = true;
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        ImGui.SeparatorText("Collision Matrix"u8);
        ImGui.TextWrapped("Checked pairs collide. Hover a box to see its layer pair. Unnamed layers are hidden."u8);
        var named = Enumerable.Range(0, PhysicsLayerSettings.Count).Where(index => !string.IsNullOrWhiteSpace(edit.Names[index])).ToArray();
        if (ImGui.BeginTable("physics-layer-matrix"u8, named.Length + 1, ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollX | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn(""u8);
            foreach (var column in named)
                ImGui.TableSetupColumn(U8.Get(column.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            ImGui.TableHeadersRow();
            foreach (var row in named)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Text(U8.Get(row + ": " + edit.Names[row]));
                foreach (var column in named)
                {
                    ImGui.TableNextColumn();
                    // Lower triangle only: the matrix is symmetric.
                    if (column > row)
                        continue;
                    ImGui.PushID(row * PhysicsLayerSettings.Count + column);
                    var collides = edit.Collides(row, column);
                    if (ImGui.Checkbox("##pair"u8, ref collides))
                    {
                        edit.SetCollides(row, column, collides);
                        physicsLayersDirty = true;
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(U8.Get(edit.Names[row] + " / " + edit.Names[column]));
                    ImGui.PopID();
                }
            }
            ImGui.EndTable();
        }
        ImGui.Separator();
        if (ImGui.Button(U8.Get(physicsLayersDirty ? "Save Physics Settings *" : "Save Physics Settings")))
            Try(() =>
            {
                edit.Save(project);
                PhysicsLayerSettings.Current = edit.Clone();
                physicsLayersDirty = false;
                viewportDirty = true;
                status = "Physics settings saved. Restart Play to apply them to the running game.";
            });
        ImGui.SameLine();
        if (ImGui.Button("Revert"u8))
            Try(() =>
            {
                physicsLayersEdit = PhysicsLayerSettings.Load(project);
                physicsLayersDirty = false;
                foreach (var key in settingsBuffers.Keys.Where(key => key.StartsWith("physics-layer-", StringComparison.Ordinal)).ToArray())
                    settingsBuffers.Remove(key);
            });
        ImGui.TextWrapped(U8.Get("Saved with the project: " + Path.GetRelativePath(project.Root, PhysicsLayerSettings.PathFor(project))));
    }
}
