using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.OpenGlApi;

namespace BrutalForge.Graphics.OpenGl;

/// <summary>A window's OpenGL context: <see cref="Gpu"/> calls go straight to it; presenting swaps its buffers.</summary>
internal sealed class OpenGlGraphicsDevice : GraphicsDevice
{
    // Per context: it caches the context's version and extensions.
    private readonly OpenGlApi Api = new();
    private bool vsync = true;

    public OpenGlGraphicsDevice(GlfwWindow window)
    {
        window.MakeContextCurrent();
        // The context's functions, unless the engine has loaded them already (its OpenGL ES layer installs wrappers that
        // loading again would drop).
        unsafe
        {
            if (Brutal.OpenGlApi.OpenGl.Native.glGetString == null
                && !Glad.Initialize(name => Glfw.GetProcAddress(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name))))
                throw new PlatformNotSupportedException("OpenGL could not be loaded for the window.");
        }
        Gpu.Api = Api;
        Api.ForgetCurrentProgram();
        DeviceName = Gpu.GetString(StringName.Renderer) is { Length: > 0 } name ? name : "OpenGL";
    }

    public override GraphicsBackend Backend => GraphicsBackend.OpenGl;
    public override string DeviceName { get; }

    public override void MakeCurrent()
    {
        if (Window != null && Glfw.GetCurrentContext() != Window.NativeHandle)
            Window?.MakeContextCurrent();
        Gpu.Api = Api;
        base.MakeCurrent();
    }

    public override void EndFrame()
    {
        if (Window == null)
            return;
        // Overlays that hook the swap (Epic, Steam, Discord) draw with whatever state the frame left bound. A leftover
        // scissor rectangle, sampler object or program can clip their panels or blank their text, so present from
        // default state.
        Api.Disable(Capability.ScissorTest);
        Api.ColorMask(true, true, true, true);
        Api.BindFramebuffer(FramebufferTarget.Framebuffer, default);
        Api.UseProgram(default);
        Api.BindVertexArray(default);
        Api.ActiveTexture(0);
        Api.BindSampler(0, default);
        Window.SwapBuffers();
    }

    public override bool VSync
    {
        get => vsync;
        set
        {
            vsync = value;
            Glfw.SwapInterval(value ? 1 : 0);
        }
    }

    public override void Dispose() => Unregister();
}
