using Brutal.ImGuiApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool DrawEmbeddedAsset(AssetNode field, string key, Action? edited = null)
    {
        if (field.Property("embeddedAssetType") is not { } metadata)
            return false;
        var pushedId = false;
        var pushedTree = false;
        try
        {
            var declared = ResolveMemberType(metadata.Value);
            ImGui.PushID(U8.Get(key));
            pushedId = true;
            var expanded = ImGui.TreeNode(U8.Get(FieldName((string?)field.Property("name") ?? "Asset")));
            InspectorFieldContextMenu(field, edited);
            if (expanded)
            {
                pushedTree = true;
                var envelope = field.Child("embedded-asset");
                void Store(AssetObject? value)
                {
                    var snapshot = value == null ? null : AssetInlineSerialization.Write(value);
                    field.ClearChildren();
                    field.Value = "";
                    field.SetProperty("null", value == null ? "true" : null);
                    if (snapshot != null)
                        field.Add(snapshot);
                    edited?.Invoke();
                }
                if (envelope == null && typeof(CodeAsset).IsAssignableFrom(declared) && !declared.IsAbstract && declared.GetConstructor(Type.EmptyTypes) != null)
                {
                    if (ImGui.Button("Create"u8))
                        Change(() => Store(AssetInlineSerialization.CreateDefault(declared)));
                    ImGui.SameLine();
                }
                if (envelope != null)
                {
                    if (ImGui.Button("Clear"u8))
                        Change(() => Store(null));
                    ImGui.SameLine();
                }
                ImGui.Text("Copy from asset"u8);
                ReferenceControl("", id =>
                {
                    if (id.Length == 0)
                        return;
                    try
                    {
                        stateAuthoringAssets ??= new(project.AssetRoot);
                        var source = stateAuthoringAssets.ResolveAsset(id, declared) as AssetObject
                            ?? throw new InvalidDataException("The selected asset does not match " + declared.Name + ".");
                        Change(() => Store(source));
                    }
                    catch (Exception error) { status = "Could not embed asset: " + error.Message; }
                }, new AssetReferenceAttribute().TypeFor(declared));
                if (envelope != null)
                {
                    var concrete = AssetInlineSerialization.ConcreteType(declared, envelope);
                    if (typeof(CodeAsset).IsAssignableFrom(concrete) && envelope.FirstChild is { } settings)
                        DrawCodeAsset(settings, edited);
                    else if (concrete == typeof(AudioClip) || concrete == typeof(MeshAsset))
                        ImGui.TextWrapped("Resource data is stored inside this owner. Copy another asset to replace it."u8);
                    else if (concrete == typeof(Material) && envelope.Child("settings") is { } materialSettings)
                        StateJsonValue("Settings", System.Text.Json.Nodes.JsonNode.Parse(materialSettings.Value), typeof(GameMaterial), key + "/settings", node => Change(() => { materialSettings.Value = node?.ToJsonString() ?? "null"; edited?.Invoke(); }));
                    else if (envelope.FirstChild is { } data)
                        DrawXmlFields(data, key + "/embedded", edited);
                }
                ImGui.TreePop();
                pushedTree = false;
            }
            ImGui.PopID();
            pushedId = false;
        }
        catch (Exception error) { ImGui.TextWrapped(U8.Get("Invalid embedded asset: " + error.Message)); }
        finally { if (pushedTree) ImGui.TreePop(); if (pushedId) ImGui.PopID(); }
        return true;
    }
}
