using System.Runtime.InteropServices;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>Render Target.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Rendering.RenderTarget.html">Open in Script Reference</seealso>.</remarks>
public sealed class RenderTarget : IDisposable
{
    public GpuFramebuffer Framebuffer
    {
        get; private set;
    }
    private GpuRenderbuffer depth;
    public bool Hdr
    {
        get; init;
    }
    public bool SampleDepth
    {
        get; init;
    }
    public GpuTexture DepthTexture
    {
        get; private set;
    }
    public GpuTexture Texture
    {
        get; private set;
    }
    private int width, height;
    public unsafe void Resize(int newWidth, int newHeight)
    {
        if (width == newWidth && height == newHeight)
            return;
        if (Framebuffer.Id == 0)
        {
            Span<GpuFramebuffer> f = stackalloc GpuFramebuffer[1];
            GenFramebuffers(f);
            Framebuffer = f[0];
        }
        if (depth.Id == 0)
        {
            Span<GpuRenderbuffer> d = stackalloc GpuRenderbuffer[1];
            GenRenderbuffers(d);
            depth = d[0];
        }
        if (Texture.Id == 0)
        {
            Span<GpuTexture> t = stackalloc GpuTexture[1];
            GenTextures(t);
            Texture = t[0];
        }
        try
        {
            ActiveTexture(0);
            BindTexture(TextureTarget.Texture2D, Texture.Id);
            TexImage2D(TextureTarget.Texture2D, 0, (int)(Hdr ? GpuFormat.Rgba16F : GpuFormat.Rgba8), newWidth, newHeight, 0, PixelLayout.Rgba, PixelType.UnsignedByte, null);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
            BindFramebuffer(FramebufferTarget.Framebuffer, Framebuffer);
            FramebufferTexture2D(FramebufferTarget.Framebuffer, Attachment.Color0, TextureTarget.Texture2D, Texture.Id, 0);
            BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
            RenderbufferStorage(RenderbufferTarget.Renderbuffer, GpuFormat.Depth24, newWidth, newHeight);
            if (SampleDepth)
            {
                if (DepthTexture.Id == 0)
                {
                    Span<GpuTexture> t = stackalloc GpuTexture[1];
                    GenTextures(t);
                    DepthTexture = t[0];
                }
                BindTexture(TextureTarget.Texture2D, DepthTexture.Id);
                TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Depth24, newWidth, newHeight, 0, PixelLayout.Depth, PixelType.Float, null);
                TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Nearest);
                TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Nearest);
                TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
                TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
                FramebufferTexture2D(FramebufferTarget.Framebuffer, Attachment.Depth, TextureTarget.Texture2D, DepthTexture.Id, 0);
            }
            else
                FramebufferRenderbuffer(FramebufferTarget.Framebuffer, Attachment.Depth, RenderbufferTarget.Renderbuffer, depth);
            if (CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferStatus.Complete)
                throw new InvalidOperationException("Render target framebuffer is incomplete.");
            width = newWidth;
            height = newHeight;
        }
        finally { BindFramebuffer(FramebufferTarget.Framebuffer, default); }
    }
    public void Dispose()
    {
        HiZPyramid.ForgetBoundDepth();
        if (Framebuffer.Id != 0)
            DeleteFramebuffers([Framebuffer]);
        if (depth.Id != 0)
            DeleteRenderbuffers([depth]);
        if (Texture.Id != 0)
            DeleteTextures([Texture]);
        if (DepthTexture.Id != 0)
            DeleteTextures([DepthTexture]);
    }
}
