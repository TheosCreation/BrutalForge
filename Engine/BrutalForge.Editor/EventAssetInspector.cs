using Brutal.ImGuiApi;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private string CreateContentEventAsset()
    {
        var id = CreateEventAsset();
        pendingContentReveal = id;
        pendingCreatedAssetInspection = id;
        return id;
    }

    private bool DrawEventAsset(AssetNode asset)
    {
        if (asset.Name != "eventAsset")
            return false;
        var id = (string?)asset.Property("id") ?? "";
        ImGui.SeparatorText("Event Signal"u8);
        ImGui.TextWrapped("An Event asset is a reusable named signal. Raising it calls the listeners registered with that runtime dispatcher."u8);
        ImGui.TextWrapped("Create one with New Asset > Event. On a Button, choose On Click > Connection > Event Asset, then select or drop this asset. Add a listener in code to give the signal its behavior."u8);
        FieldLabel("Signal ID");
        ImGui.TextWrapped(U8.Get(id));
        if (ImGui.SmallButton("Copy Signal ID"u8))
            ImGui.SetClipboardText(U8.Get(id));
        ImGui.TextDisabled("Rename this asset in the Content Browser."u8);
        ImGui.TextWrapped("The asset stores its identity, not a list of receiver methods. The publisher and listener must use the same EventDispatcher. A signal with no listeners reports a runtime diagnostic."u8);
        if (ImGui.TreeNode("Listener example (scene script)"u8))
        {
            var example = "using System;\nusing BrutalForge.Runtime.Events;\nusing BrutalForge.Runtime.Scenes;\n\npublic sealed class SignalReceiver : SceneBehaviour\n{\n    // Paste the Signal ID from this inspector.\n    public string EventId = \"" + id + "\";\n    private IDisposable? listener;\n\n    public override void Start()\n        => listener = World.Events.Subscribe(EventId, OnSignal);\n\n    public override void Stop()\n    {\n        listener?.Dispose();\n        listener = null;\n    }\n\n    private void OnSignal(EventContext context)\n    {\n        // Perform the response here.\n    }\n}";
            ImGui.TextWrapped(U8.Get(example));
            if (ImGui.SmallButton("Copy Listener Example"u8))
                ImGui.SetClipboardText(U8.Get(example));
            ImGui.TextWrapped("Register this component with your game SceneModule and add it to the scene. EventId is a string setting; paste this asset's stable ID. See Events and button connections in the engine README for publishing, button connections and typed event buses."u8);
            ImGui.TreePop();
        }
        return true;
    }
}
