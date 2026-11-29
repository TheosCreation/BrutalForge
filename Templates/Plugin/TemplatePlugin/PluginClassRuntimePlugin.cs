using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Scenes;

namespace TemplatePlugin;

/// <summary>
/// Runtime entry point, named by <c>entryType</c> in plugin.json. Players call
/// <see cref="Initialize"/> once on launch for every enabled project plugin.
/// </summary>
public sealed class PluginClassRuntimePlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => Register();

    /// <summary>Registrations shared by the player and the editor plugin.</summary>
    public static void Register()
    {
        BuiltinComponents.Register<PluginClassComponent>(PluginClassComponent.TypeId);
        // Other hooks: context.RegisterAudioBackend, RegisterPhysicsBackend3D/2D,
        // RegisterPlatformServices, SceneGeometryExtensions.Register.
    }
}