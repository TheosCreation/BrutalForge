using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using BrutalForge.Runtime.Player;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Ui Context.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Rendering.UiContext.html">Open in Script Reference</seealso>.</remarks>
public sealed class UiContext : IDisposable
{
    private readonly ImGuiContextPtr context;
    private readonly GlfwBackend platform;
    // Without a graphics device (or with ImGui's own windows, which need its OpenGL backend): ImGui's OpenGL backend and
    // the engine's OpenGL draw loop. With one: the graphics layer, on OpenGL or Vulkan (see GRAPHICS.md).
    private readonly OpenGlBackend? graphics;
    private readonly UiDrawRenderer? renderer;
    private readonly BrutalForge.Graphics.GraphicsDevice? device;
    private readonly UiGraphicsRenderer? layerRenderer;
    private readonly GlfwWindow window;
    private long forwardedTextSequence;
    public unsafe UiContext(GlfwWindow window, bool docking = false)
    {
        this.window = window;
        // BRUTALFORGE_LAYER_UI=0 keeps ImGui's OpenGL backend on OpenGL windows, to compare.
        device = docking ? null : BrutalForge.Graphics.GraphicsDevice.For(window);
        if (device?.Backend == BrutalForge.Graphics.GraphicsBackend.OpenGl && Environment.GetEnvironmentVariable("BRUTALFORGE_LAYER_UI") == "0")
            device = null;
        if ((device == null || device.Backend == BrutalForge.Graphics.GraphicsBackend.OpenGl) && !GlesCompatibility.Load())
            throw new InvalidOperationException("OpenGL entry points are unavailable.");
        context = ImGui.CreateContext();
        ImGui.StyleColorsDark();
        ImGui.GetIO().IniFilename = default;
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        if (docking)
            ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.DockingEnable | ImGuiConfigFlags.ViewportsEnable;
        if (!docking)
            window.OnMouseButton += UiWindowInput.OnMouseButton;
        // Windows without an OpenGL context (Vulkan, Direct3D 12): the platform backend must not touch one.
        platform = new(window, device != null && device.Backend != BrutalForge.Graphics.GraphicsBackend.OpenGl ? GlfwBackend.ClientApi.Vulkan : GlfwBackend.ClientApi.OpenGL);
        if (device != null)
        {
            layerRenderer = new UiGraphicsRenderer();
            ImGui.GetIO().BackendFlags |= ImGuiBackendFlags.RendererHasTextures | ImGuiBackendFlags.RendererHasVtxOffset;
        }
        else
        {
            graphics = new();
            renderer = new();
        }
    }
    public void Begin(PlayerInputSnapshot? forwardedInput = null, bool suppressMouseInput = false)
    {
        graphics?.NewFrame();
        platform.NewFrame();
        if (forwardedInput != null || (ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) == 0)
            UiWindowInput.Update(window, forwardedInput);
        UiWindowInput.UpdateText(forwardedInput, ref forwardedTextSequence);
        if (suppressMouseInput)
            ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NoMouse;
        else
            ImGui.GetIO().ConfigFlags &= ~ImGuiConfigFlags.NoMouse;
        ImGui.NewFrame();
    }
    public void Render()
    {
        BrutalForge.Runtime.UI.UiCanvasRenderer.DrawAll();
        ImGui.Render();
        if (layerRenderer != null)
        {
            layerRenderer.Render(ImGui.GetDrawData());
        }
        else
            renderer!.Render(graphics!, ImGui.GetDrawData());
        if ((ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) != 0)
        {
            ImGui.UpdatePlatformWindows();
            ImGui.RenderPlatformWindowsDefault();
            window.MakeContextCurrent();
        }
    }
    public void Dispose()
    {
        window.OnMouseButton -= UiWindowInput.OnMouseButton;
        BrutalForge.Runtime.Scenes.PrimitiveScenePresentation.Release(context);
        renderer?.Dispose();
        graphics?.Dispose();
        layerRenderer?.Dispose();
        platform.Dispose();
        ImGui.DestroyContext(context);
    }
}
