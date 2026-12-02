using Brutal.Numerics;
using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Hierarchical depth (Hi-Z) pyramid for occlusion culling: a mip chain where each texel holds the farthest depth of the
/// depth-buffer region it covers, so "nearer than this" is a conservative visibility test at any footprint. Level 0 is half
/// the depth buffer's size; each region is rounded outwards, so odd sizes never drop a depth texel.
/// </summary>
internal sealed unsafe class HiZPyramid : IDisposable
{
    private readonly GlProgram program;
    private readonly int fromDepth, sourceSize, targetSize, source;
    private int2 size;
    internal uint Texture { get; private set; }
    internal int Levels { get; private set; }

    internal HiZPyramid()
    {
        using var shader = CreateShader(GlShaderType.Compute);
        shader.SetSource(System.Text.Encoding.UTF8.GetBytes(Source)).Compile();
        program = CreateProgram();
        try
        {
            program.Attach(shader).Link();
        }
        catch { program.Dispose(); throw; }
        fromDepth = program.GetUniformLocation("uFromDepth"u8);
        sourceSize = program.GetUniformLocation("uSourceSize"u8);
        targetSize = program.GetUniformLocation("uTargetSize"u8);
        source = program.GetUniformLocation("uSource"u8);
    }

    private static (int Framebuffer, int2 Size, uint Texture) boundDepth = (-1, default, 0);

    /// <summary>Drops the cached depth attachment: a render target was disposed, so its framebuffer and texture ids may be reused.</summary>
    internal static void ForgetBoundDepth() => boundDepth = (-1, default, 0);

    /// <summary>
    /// The depth texture attached to <paramref name="drawFramebuffer"/> (which must be bound for drawing), or 0 (renderbuffer
    /// or default framebuffer). The attachment query stalls threaded drivers, so the answer is kept per framebuffer and size.
    /// </summary>
    internal static uint BoundDepthTexture(uint drawFramebuffer, int2 size)
    {
        Span<int> value = stackalloc int[1];
        var framebuffer = (int)drawFramebuffer;
        if (boundDepth.Framebuffer == framebuffer && boundDepth.Size.X == size.X && boundDepth.Size.Y == size.Y)
            return boundDepth.Texture;
        var texture = 0u;
        fixed (int* data = value)
        {
            Native.glGetFramebufferAttachmentParameteriv((GlEnum)0x8CA9, (GlEnum)0x8D00, (GlEnum)0x8CD0, data);
            if (value[0] == 0x1702)
            {
                Native.glGetFramebufferAttachmentParameteriv((GlEnum)0x8CA9, (GlEnum)0x8D00, (GlEnum)0x8CD1, data);
                texture = (uint)value[0];
            }
        }
        boundDepth = (framebuffer, size, texture);
        return texture;
    }

    /// <summary>Rebuilds the pyramid from <paramref name="depthTexture"/> (<paramref name="depthSize"/> texels). Leaves no program in use: the caller uses its own next.</summary>
    internal void Build(uint depthTexture, int2 depthSize)
    {
        var baseSize = new int2(Math.Max(1, (depthSize.X + 1) / 2), Math.Max(1, (depthSize.Y + 1) / 2));
        Ensure(baseSize);
        program.Use();
        ActiveTexture(GL_TEXTURE0);
        BindTexture(GL_TEXTURE_2D, depthTexture);
        program.Uniform(source, 0);
        var from = depthSize;
        var to = baseSize;
        for (var level = 0; level < Levels; level++)
        {
            program.Uniform(fromDepth, level == 0 ? 1 : 0);
            Native.glUniform2i(sourceSize, from.X, from.Y);
            Native.glUniform2i(targetSize, to.X, to.Y);
            if (level > 0)
                Native.glBindImageTexture(0, Texture, level - 1, false, 0, (GlEnum)0x88B8, (GlEnum)0x822E);
            Native.glBindImageTexture(1, Texture, level, false, 0, (GlEnum)0x88B9, (GlEnum)0x822E);
            Native.glDispatchCompute((uint)((to.X + 7) / 8), (uint)((to.Y + 7) / 8), 1);
            // The next level reads this one as an image; the culler samples the finished pyramid as a texture.
            Native.glMemoryBarrier((GlBitfield)(0x20 | 0x8));
            from = to;
            to = new(Math.Max(1, (to.X + 1) / 2), Math.Max(1, (to.Y + 1) / 2));
        }
        Native.glBindImageTexture(0, 0u, 0, false, 0, (GlEnum)0x88B8, (GlEnum)0x822E);
        Native.glBindImageTexture(1, 0u, 0, false, 0, (GlEnum)0x88B9, (GlEnum)0x822E);
        BindTexture(GL_TEXTURE_2D, 0);
    }

    private void Ensure(int2 baseSize)
    {
        if (Texture != 0 && size.X == baseSize.X && size.Y == baseSize.Y)
            return;
        if (Texture != 0)
            DeleteTextures([new GlTexture(Texture)]);
        size = baseSize;
        Levels = 1 + (int)MathF.Floor(MathF.Log2(Math.Max(baseSize.X, baseSize.Y)));
        Span<GlTexture> ids = stackalloc GlTexture[1];
        GenTextures(ids);
        Texture = ids[0].Id;
        BindTexture(GL_TEXTURE_2D, Texture);
        Native.glTexStorage2D((GlEnum)GL_TEXTURE_2D, Levels, (GlEnum)0x822E, baseSize.X, baseSize.Y);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST_MIPMAP_NEAREST);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
        BindTexture(GL_TEXTURE_2D, 0);
    }

    public void Dispose()
    {
        if (Texture != 0)
            DeleteTextures([new GlTexture(Texture)]);
        program.Dispose();
    }

    private const string Source = """
        #version 430
        layout(local_size_x = 8, local_size_y = 8) in;
        uniform bool uFromDepth;
        uniform sampler2D uSource;
        layout(r32f, binding = 0) uniform readonly image2D uPrevious;
        layout(r32f, binding = 1) uniform writeonly image2D uTarget;
        uniform ivec2 uSourceSize;
        uniform ivec2 uTargetSize;
        void main() {
            ivec2 p = ivec2(gl_GlobalInvocationID.xy);
            if (any(greaterThanEqual(p, uTargetSize))) return;
            // Every source texel this one overlaps, rounded outwards.
            ivec2 first = (p * uSourceSize) / uTargetSize;
            ivec2 last = min(((p + 1) * uSourceSize + uTargetSize - 1) / uTargetSize - 1, uSourceSize - 1);
            float farthest = 0.0;
            for (int y = first.y; y <= last.y; y++)
                for (int x = first.x; x <= last.x; x++)
                    farthest = max(farthest, uFromDepth ? texelFetch(uSource, ivec2(x, y), 0).r : imageLoad(uPrevious, ivec2(x, y)).r);
            imageStore(uTarget, p, vec4(farthest));
        }
        """;
}
