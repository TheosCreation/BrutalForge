using System.Runtime.InteropServices;
using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Render Target.</summary>
/// <remarks>Full reference: <seealso href="https://theoscreation.github.io/BrutalForge/BrutalForge.Runtime.Rendering.RenderTarget.html">Open in Script Reference</seealso>.</remarks>
public sealed class RenderTarget : IDisposable
{
    public GlFramebuffer Framebuffer
    {
        get; private set;
    }
    private GlRenderbuffer depth;
    public bool Hdr
    {
        get; init;
    }
    public bool SampleDepth
    {
        get; init;
    }
    public GlTexture DepthTexture
    {
        get; private set;
    }
    public GlTexture Texture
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
            Span<GlFramebuffer> f = stackalloc GlFramebuffer[1];
            GenFramebuffers(f);
            Framebuffer = f[0];
        }
        if (depth.Id == 0)
        {
            Span<GlRenderbuffer> d = stackalloc GlRenderbuffer[1];
            GenRenderbuffers(d);
            depth = d[0];
        }
        if (Texture.Id == 0)
        {
            Span<GlTexture> t = stackalloc GlTexture[1];
            GenTextures(t);
            Texture = t[0];
        }
        try
        {
            ActiveTexture(GL_TEXTURE0);
            BindTexture(GL_TEXTURE_2D, Texture.Id);
            TexImage2D(GL_TEXTURE_2D, 0, (int)(Hdr ? GL_RGBA16F : GL_RGBA8), newWidth, newHeight, 0, GL_RGBA, GL_UNSIGNED_BYTE, null);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_LINEAR);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_LINEAR);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
            BindFramebuffer(GL_FRAMEBUFFER, Framebuffer);
            FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, Texture.Id, 0);
            BindRenderbuffer(GL_RENDERBUFFER, depth);
            RenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH_COMPONENT24, newWidth, newHeight);
            if (SampleDepth)
            {
                if (DepthTexture.Id == 0)
                {
                    Span<GlTexture> t = stackalloc GlTexture[1];
                    GenTextures(t);
                    DepthTexture = t[0];
                }
                BindTexture(GL_TEXTURE_2D, DepthTexture.Id);
                TexImage2D(GL_TEXTURE_2D, 0, (int)GL_DEPTH_COMPONENT24, newWidth, newHeight, 0, GL_DEPTH_COMPONENT, GL_FLOAT, null);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
                FramebufferTexture2D(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT, GL_TEXTURE_2D, DepthTexture.Id, 0);
            }
            else
                FramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT, GL_RENDERBUFFER, depth);
            if (CheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
                throw new InvalidOperationException("Render target framebuffer is incomplete.");
            width = newWidth;
            height = newHeight;
        }
        finally { BindFramebuffer(GL_FRAMEBUFFER, default); }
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
