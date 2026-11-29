using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using BrutalForge.Runtime.Player;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Ui Context.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.UiContext.html">Open in Script Reference</seealso>.</remarks>
public sealed class UiContext : IDisposable
{
    private readonly ImGuiContextPtr context;
    private readonly GlfwBackend platform;
    private readonly OpenGlBackend graphics;
    private readonly UiDrawRenderer renderer = new();
    private readonly GlfwWindow window;
    private long forwardedTextSequence;
    public unsafe UiContext(GlfwWindow window, bool docking = false)
    {
        this.window = window;
        if (!Brutal.OpenGlApi.Glad.Initialize(name => Glfw.GetProcAddress(System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name))))
            throw new InvalidOperationException("OpenGL entry points are unavailable.");
        context = ImGui.CreateContext();
        ImGui.StyleColorsDark();
        ImGui.GetIO().IniFilename = default;
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        if (docking)
            ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.DockingEnable | ImGuiConfigFlags.ViewportsEnable;
        if (!docking)
            window.OnMouseButton += UiWindowInput.OnMouseButton;
        platform = new(window, GlfwBackend.ClientApi.OpenGL);
        graphics = new();
    }
    public void Begin(PlayerInputSnapshot? forwardedInput = null, bool suppressMouseInput = false)
    {
        graphics.NewFrame();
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
        renderer.Render(graphics, ImGui.GetDrawData());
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
        renderer.Dispose();
        graphics.Dispose();
        platform.Dispose();
        ImGui.DestroyContext(context);
    }
}
