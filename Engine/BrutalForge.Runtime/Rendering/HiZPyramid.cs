using Brutal.Numerics;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Hierarchical depth (Hi-Z) pyramid for occlusion culling: a mip chain where each texel holds the farthest depth of the
/// depth-buffer region it covers, so "nearer than this" is a conservative visibility test at any footprint. Level 0 is half
/// the depth buffer's size; each region is rounded outwards, so odd sizes never drop a depth texel.
/// </summary>
internal sealed unsafe class HiZPyramid : IDisposable
{
    private readonly GpuProgram program;
    private readonly GpuProgram depthProgram;
    private readonly int sourceSize, targetSize, depthSourceSize, depthTargetSize, source;
    private int2 size;
    internal uint Texture { get; private set; }
    internal int Levels { get; private set; }

    internal HiZPyramid()
    {
        program = Compile("");
        try { depthProgram = Compile("#define FROM_DEPTH\n"); }
        catch { program.Dispose(); throw; }
        sourceSize = program.GetUniformLocation("uSourceSize"u8);
        targetSize = program.GetUniformLocation("uTargetSize"u8);
        depthSourceSize = depthProgram.GetUniformLocation("uSourceSize"u8);
        depthTargetSize = depthProgram.GetUniformLocation("uTargetSize"u8);
        source = depthProgram.GetUniformLocation("uSource"u8);
    }

    private static GpuProgram Compile(string defines)
    {
        using var shader = CreateShader(ShaderType.Compute);
        ShaderSourceLoader.CompileSource(shader, "#version 430\n" + defines + Source, ShaderStage.Compute);
        var program = CreateProgram();
        try
        {
            program.Attach(shader).Link();
        }
        catch { program.Dispose(); throw; }
        return program;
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
            value[0] = GetFramebufferAttachmentParameter(FramebufferTarget.Draw, Attachment.Depth, FramebufferAttachmentParameter.ObjectType);
            if (value[0] == 0x1702)
            {
                value[0] = GetFramebufferAttachmentParameter(FramebufferTarget.Draw, Attachment.Depth, FramebufferAttachmentParameter.ObjectName);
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
        depthProgram.Use();
        ActiveTexture(0);
        BindTexture(TextureTarget.Texture2D, depthTexture);
        depthProgram.Uniform(source, 0);
        depthProgram.Uniform(depthSourceSize, depthSize);
        depthProgram.Uniform(depthTargetSize, baseSize);
        BindImageTexture(1, Texture, 0, false, 0, ImageAccess.WriteOnly, GpuFormat.R32F);
        DispatchCompute((uint)((baseSize.X + 7) / 8), (uint)((baseSize.Y + 7) / 8), 1);
        MemoryBarrier((MemoryBarrierMask)(0x20 | 0x8));
        program.Use();
        var from = baseSize;
        for (var level = 1; level < Levels; level++)
        {
            // Match the allocated mip dimensions. The shader's footprint still includes odd edge texels.
            var to = new int2(Math.Max(1, from.X / 2), Math.Max(1, from.Y / 2));
            program.Uniform(sourceSize, from);
            program.Uniform(targetSize, to);
            BindImageTexture(0, Texture, level - 1, false, 0, ImageAccess.ReadOnly, GpuFormat.R32F);
            BindImageTexture(1, Texture, level, false, 0, ImageAccess.WriteOnly, GpuFormat.R32F);
            DispatchCompute((uint)((to.X + 7) / 8), (uint)((to.Y + 7) / 8), 1);
            // The next level reads this one as an image; the culler samples the finished pyramid as a texture.
            MemoryBarrier((MemoryBarrierMask)(0x20 | 0x8));
            from = to;
        }
        BindImageTexture(0, 0u, 0, false, 0, ImageAccess.ReadOnly, GpuFormat.R32F);
        BindImageTexture(1, 0u, 0, false, 0, ImageAccess.WriteOnly, GpuFormat.R32F);
        BindTexture(TextureTarget.Texture2D, 0);
    }

    private void Ensure(int2 baseSize)
    {
        if (Texture != 0 && size.X == baseSize.X && size.Y == baseSize.Y)
            return;
        if (Texture != 0)
            DeleteTextures([new GpuTexture(Texture)]);
        size = baseSize;
        Levels = 1 + (int)MathF.Floor(MathF.Log2(Math.Max(baseSize.X, baseSize.Y)));
        Span<GpuTexture> ids = stackalloc GpuTexture[1];
        GenTextures(ids);
        Texture = ids[0].Id;
        BindTexture(TextureTarget.Texture2D, Texture);
        TexStorage2D(TextureTarget.Texture2D, Levels, GpuFormat.R32F, baseSize.X, baseSize.Y);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.NearestMipmapNearest);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Nearest);
        BindTexture(TextureTarget.Texture2D, 0);
    }

    public void Dispose()
    {
        if (Texture != 0)
            DeleteTextures([new GpuTexture(Texture)]);
        program.Dispose();
        depthProgram.Dispose();
    }

    private const string Source = """
        layout(local_size_x = 8, local_size_y = 8) in;
        #ifdef FROM_DEPTH
        uniform sampler2D uSource;
        #else
        layout(r32f, binding = 0) uniform readonly image2D uPrevious;
        #endif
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
                for (int x = first.x; x <= last.x; x++) {
                    #ifdef FROM_DEPTH
                    farthest = max(farthest, texelFetch(uSource, ivec2(x, y), 0).r);
                    #else
                    farthest = max(farthest, imageLoad(uPrevious, ivec2(x, y)).r);
                    #endif
                }
            imageStore(uTarget, p, vec4(farthest));
        }
        """;
}
