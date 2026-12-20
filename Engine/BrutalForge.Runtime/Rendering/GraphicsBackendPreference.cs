using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrutalForge.Graphics;
using Brutal.GlfwApi;
using BrutalForge.Runtime.Logging;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// The graphics backend the player chose in a settings menu. It is saved per user and read when the player's window is
/// made (<see cref="GraphicsWindow.Create"/>). <see cref="Switch"/> changes it while the game runs: the player restarts its
/// session on a new window (<see cref="Player.PlayerApplication.RequestRestart"/>). <c>BRUTALFORGE_GRAPHICS</c> overrides
/// the saved choice until the player switches.
/// </summary>
public static class GraphicsBackendPreference
{
    private static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrutalForge", "graphics-settings.json");

    private static bool switched;

    /// <summary>The backend the player's window was made with (OpenGL until a window exists).</summary>
    public static GraphicsBackend Active { get; internal set; } = GraphicsBackend.OpenGl;

    /// <summary>
    /// Saves <paramref name="backend"/> and, when the window uses another one, asks the player to restart its session with
    /// <paramref name="restartArgs"/> (the game's launch arguments for where to come back). False when nothing changes.
    /// </summary>
    public static bool Switch(GraphicsBackend backend, string[] restartArgs)
    {
        if (backend == GraphicsBackend.Vulkan && !VulkanAvailable || backend == GraphicsBackend.Direct3D12 && !Direct3D12Available)
            return false;
        Saved = backend;
        switched = true;
        if (backend == Active)
            return false;
        Player.PlayerApplication.RequestRestart(restartArgs);
        return true;
    }

    private static bool? vulkanAvailable;

    /// <summary>True when this system has a Vulkan driver that can draw into windows (initializes GLFW to ask).</summary>
    public static bool VulkanAvailable
    {
        get
        {
            if (vulkanAvailable is { } known)
                return known;
            try
            {
                return (vulkanAvailable = ShaderTranslatorAvailable && Glfw.Init() && Glfw.VulkanSupported()).Value;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return (vulkanAvailable = false).Value; }
        }
    }

    private static bool? direct3D12Available;

    /// <summary>True when this system can draw with Direct3D 12 (Windows with a Direct3D 12 GPU; asked once).</summary>
    public static bool Direct3D12Available => direct3D12Available ??= ShaderTranslatorAvailable && GraphicsDevice.IsAvailable(GraphicsBackend.Direct3D12);

    private static bool? shaderTranslatorAvailable;

    /// <summary>
    /// True when the native shader translator (shadertranslator) loads. Vulkan and Direct3D 12 compile their shaders with it,
    /// so a build without it for this platform can only draw with OpenGL.
    /// </summary>
    public static bool ShaderTranslatorAvailable
        => shaderTranslatorAvailable ??= NativeLibrary.TryLoad("shadertranslator", typeof(GraphicsDevice).Assembly, null, out _);

    /// <summary>The backends this system can draw with, OpenGL first.</summary>
    public static IReadOnlyList<GraphicsBackend> AvailableBackends
    {
        get
        {
            var backends = new List<GraphicsBackend> { GraphicsBackend.OpenGl };
            if (VulkanAvailable)
                backends.Add(GraphicsBackend.Vulkan);
            if (Direct3D12Available)
                backends.Add(GraphicsBackend.Direct3D12);
            return backends;
        }
    }

    /// <summary>The saved choice: used from the next start. OpenGL when nothing was saved.</summary>
    public static GraphicsBackend Saved
    {
        get
        {
            try
            {
                return File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath))?["Backend"]?.GetValue<string>() is { } name
                    ? name.ToLowerInvariant() switch
                    {
                        "vulkan" => GraphicsBackend.Vulkan,
                        "d3d12" => GraphicsBackend.Direct3D12,
                        _ => GraphicsBackend.OpenGl
                    }
                    : GraphicsBackend.OpenGl;
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
            {
                return GraphicsBackend.OpenGl;
            }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                var pending = SettingsPath + ".pending-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(pending, new JsonObject { ["Backend"] = value switch { GraphicsBackend.Vulkan => "vulkan", GraphicsBackend.Direct3D12 => "d3d12", _ => "opengl" } }.ToJsonString());
                    File.Move(pending, SettingsPath, true);
                }
                finally
                {
                    if (File.Exists(pending))
                        File.Delete(pending);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                DebugConsole.Renderer.Warning($"Could not save the graphics backend: {error.Message}");
            }
        }
    }

    /// <summary>
    /// The backend to make the player's window with: <c>BRUTALFORGE_GRAPHICS</c> if set, else <see cref="Saved"/>; OpenGL when
    /// that backend cannot draw on this system (for example a saved Vulkan choice in a build without the shader translator).
    /// </summary>
    public static GraphicsBackend Requested
    {
        get
        {
            var backend = switched ? Saved : GraphicsDevice.PreferredBackend(Saved);
            return backend == GraphicsBackend.Vulkan && !VulkanAvailable || backend == GraphicsBackend.Direct3D12 && !Direct3D12Available
                ? GraphicsBackend.OpenGl : backend;
        }
    }
}
