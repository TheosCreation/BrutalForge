using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Scenes;

namespace TemplatePlugin;

/// <summary>
/// Editor entry point, loaded from <c>editorAssembly</c> in plugin.json. Add menus,
/// scene tools, windows and settings sections here.
/// </summary>
public sealed class PluginClassEditorPlugin : IEditorPlugin
{
    public string Name => "PluginClass";

    public void Initialize(EditorPluginContext context)
    {
        PluginClassRuntimePlugin.Register();
        context.RegisterMenu("PluginClass / New PluginClass Object", () => context.Change(() =>
        {
            var entity = context.Scene().CreateEntity("PluginClass");
            entity.Add(BuiltinComponents.Create(new PluginClassComponent()));
            context.Select(entity);
        }));
    }
}