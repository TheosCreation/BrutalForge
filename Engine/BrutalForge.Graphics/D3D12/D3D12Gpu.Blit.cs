using System.Runtime.Versioning;
using Vortice;
using Vortice.Direct3D12;
using Vortice.Mathematics;
using Vortice.DXGI;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// Copies that Direct3D has no command for, drawn as one textured triangle: scaled or format-converting colour blits,
/// mipmap generation, and the copy of a window's image into its swapchain.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    private const string BlitSource = """
        cbuffer Rect : register(b0) { float4 source; float filtered; };
        Texture2DArray<float4> picture : register(t0);
        SamplerState nearest : register(s0);
        SamplerState bilinear : register(s1);
        struct Varyings { float4 position : SV_Position; float2 uv : TEXCOORD0; };
        Varyings vs(uint id : SV_VertexID)
        {
            float2 corner = float2((id << 1) & 2, id & 2);
            Varyings result;
            // Corner 0 is the viewport's first row: Direct3D puts clip-space +1 there.
            result.position = float4(corner.x * 2 - 1, 1 - corner.y * 2, 0, 1);
            result.uv = source.xy + corner * source.zw;
            return result;
        }
        float4 ps(Varyings input) : SV_Target
        {
            float3 at = float3(input.uv, 0);
            return filtered > 0.5 ? picture.SampleLevel(bilinear, at, 0) : picture.SampleLevel(nearest, at, 0);
        }
        """;

    private ID3D12RootSignature? blitSignature;
    private byte[] blitVertex = [], blitPixel = [];
    private readonly Dictionary<Format, ID3D12PipelineState> blitPipelines = [];

    private void EnsureBlitShared()
    {
        if (blitSignature != null)
            return;
        var table = new RootDescriptorTable1([new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 0, 0, 0, DescriptorRangeFlags.DescriptorsVolatile | DescriptorRangeFlags.DataVolatile)]);
        StaticSamplerDescription Sampler(Filter filter, uint register) => new(ShaderVisibility.Pixel, register, 0)
        {
            Filter = filter, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaxLOD = 0
        };
        var description = new RootSignatureDescription1(RootSignatureFlags.None,
            [new RootParameter1(new RootConstants(0, 0, 5), ShaderVisibility.All), new RootParameter1(table, ShaderVisibility.Pixel)],
            [Sampler(Filter.MinMagMipPoint, 0), Sampler(Filter.MinMagLinearMipPoint, 1)]);
        blitSignature = Device.CreateRootSignature(in description);
        blitVertex = HlslCompiler.CompileSource(BlitSource.Replace("Varyings vs(", "Varyings main("), "vs_6_0");
        blitPixel = HlslCompiler.CompileSource(BlitSource.Replace("float4 ps(", "float4 main("), "ps_6_0");
    }

    private ID3D12PipelineState BlitPipeline(Format format)
    {
        if (blitPipelines.TryGetValue(format, out var pipeline))
            return pipeline;
        EnsureBlitShared();
        var description = new GraphicsPipelineStateDescription
        {
            RootSignature = blitSignature,
            VertexShader = blitVertex,
            PixelShader = blitPixel,
            BlendState = BlendDescription.Opaque,
            SampleMask = uint.MaxValue,
            RasterizerState = RasterizerDescription.CullNone,
            DepthStencilState = DepthStencilDescription.None,
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [format],
            SampleDescription = new SampleDescription(1, 0)
        };
        return blitPipelines[format] = Device.CreateGraphicsPipelineState(description);
    }

    /// <summary>Formats a blit draw cannot read as floats or write.</summary>
    private static bool IntegerFormat(Format format) => format is Format.R32_UInt or Format.R32_SInt or Format.R32G32_UInt or Format.R8G8B8A8_UInt
        or Format.R32G32B32A32_UInt;

    /// <summary>Draws level and layer of <paramref name="source"/> into a level and layer of <paramref name="destination"/>,
    /// mapping the source rectangle onto the destination's (both in OpenGL's row order).</summary>
    internal void DrawBlit(D3D12Texture source, int sourceLevel, int sourceLayer, D3D12Texture destination, int level, int layer,
        int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, bool linear)
    {
        if (source.Resource == null || destination.Resource == null || source.IsDepth || destination.IsDepth || source.Info.Compressed
            || IntegerFormat(source.Info.View) || IntegerFormat(destination.Info.Target)
            || ReferenceEquals(source, destination) && sourceLevel == level && sourceLayer == layer)
            return;
        // A mirrored destination becomes a mirrored source, as viewports cannot be.
        if (dstX1 < dstX0)
            (dstX0, dstX1, srcX0, srcX1) = (dstX1, dstX0, srcX1, srcX0);
        if (dstY1 < dstY0)
            (dstY0, dstY1, srcY0, srcY1) = (dstY1, dstY0, srcY1, srcY0);
        if (dstX1 == dstX0 || dstY1 == dstY0)
            return;
        var view = AllocateDescriptors(viewRing, 1);
        var description = new ShaderResourceViewDescription
        {
            Format = source.Info.View, ViewDimension = ShaderResourceViewDimension.Texture2DArray, Shader4ComponentMapping = IdentityMapping
        };
        description.Texture2DArray.MostDetailedMip = (uint)sourceLevel;
        description.Texture2DArray.MipLevels = 1;
        description.Texture2DArray.FirstArraySlice = (uint)sourceLayer;
        description.Texture2DArray.ArraySize = 1;
        Device.CreateShaderResourceView(source.Resource, description, viewRing.Cpu(view));
        var pipeline = BlitPipeline(destination.Info.Target);
        Require(source, ResourceStates.AllShaderResource, sourceLevel, sourceLayer);
        Require(destination, ResourceStates.RenderTarget, level, layer);
        FlushBarriers();
        var commands = Commands;
        // The draw target is set here; the next draw binds its own again.
        activeTarget = null;
        commands.OMSetRenderTargets(TargetView(destination, level, layer));
        BindGraphicsSignature(blitSignature!);
        commands.SetPipelineState(pipeline);
        boundPipeline = pipeline;
        commands.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
        boundTopology = Vortice.Direct3D.PrimitiveTopology.TriangleList;
        float width = Math.Max(1, source.Width >> sourceLevel), height = Math.Max(1, source.Height >> sourceLevel);
        var constants = stackalloc float[5] { srcX0 / width, srcY0 / height, (srcX1 - srcX0) / width, (srcY1 - srcY0) / height, linear ? 1 : 0 };
        commands.SetGraphicsRoot32BitConstants(0, 5, constants, 0);
        commands.SetGraphicsRootDescriptorTable(1, viewRing.Gpu(view));
        // The blit's root arguments are set directly: the next blit sets them again.
        graphicsRoot[0] = graphicsRoot[1] = Unset;
        commands.RSSetViewport(dstX0, dstY0, dstX1 - dstX0, dstY1 - dstY0, 0, 1);
        commands.RSSetScissorRect(new Vortice.RawRect(0, 0, Math.Max(1, destination.Width >> level), Math.Max(1, destination.Height >> level)));
        boundViewport = boundScissor = (-1, -1, -1, -1);
        commands.DrawInstanced(3, 1, 0, 0);
        StatDraws++;
        source.LastUse = destination.LastUse = RecordingSerial;
    }

    /// <summary>Fills every level after the first by filtering the level before it (each layer; 3D textures are left alone).</summary>
    private void DownsampleLevels(D3D12Texture texture)
    {
        if (texture.Target == TextureTarget.Texture3D || texture.IsDepth || texture.Info.Compressed || IntegerFormat(texture.Info.Resource))
            return;
        for (var level = 1; level < texture.Levels; level++)
            for (var layer = 0; layer < texture.Layers; layer++)
            {
                int width = Math.Max(1, texture.Width >> (level - 1)), height = Math.Max(1, texture.Height >> (level - 1));
                DrawBlit(texture, level - 1, layer, texture, level, layer, 0, 0, width, height, 0, 0, Math.Max(1, width >> 1), Math.Max(1, height >> 1), true);
            }
    }

    private void DisposeBlits()
    {
        foreach (var pipeline in blitPipelines.Values)
            pipeline.Dispose();
        blitPipelines.Clear();
        blitSignature?.Dispose();
        blitSignature = null;
    }
}
