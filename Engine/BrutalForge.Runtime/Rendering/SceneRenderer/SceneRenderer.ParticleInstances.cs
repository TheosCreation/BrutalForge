using BrutalForge.Runtime.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.GlfwApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using Brutal.Numerics;
using System.Runtime.InteropServices;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct ParticleDrawInstance(float4x4 Pose, float4 Color, float4 Metadata);

    internal sealed class ParticleInstanceBuffer : IDisposable
    {
        internal readonly GlVertexArray vao;
        internal readonly GlBuffer vertices, instances;
        internal readonly int vertexCount;
        internal readonly GlBuffer? rigidPartIndices;
        internal readonly GlBuffer? triangleIndices;

        internal ParticleInstanceBuffer(SceneVertex[] geometry, float[]? partIndices = null, bool indexedGeometry = false)
        {
            if (indexedGeometry && partIndices != null)
                throw new ArgumentException("Indexed instance geometry requires part identities in the vertex remap.", nameof(partIndices));
            vertexCount = geometry.Length;
            // Preserve transparent primitive order while sharing coincident vertices within each instance.
            var indexed = indexedGeometry ? IndexedMesh.Build(geometry, reorderTriangles: false) : null;
            vao = GenVertexArray().Bind();
            vertices = GenBuffer().Bind(GlBindTarget.ArrayBuffer);
            BufferData<SceneVertex>(GlBindTarget.ArrayBuffer, indexed?.Vertices ?? geometry, GlBufferUsage.StaticDraw);
            if (indexed != null)
            {
                triangleIndices = GenBuffer().Bind(GlBindTarget.ElementArrayBuffer);
                BufferData<int>(GlBindTarget.ElementArrayBuffer, indexed.Indices, GlBufferUsage.StaticDraw);
            }
            var stride = Marshal.SizeOf<SceneVertex>();
            VertexAttribute(new(0, 3, (GlEnum)GL_FLOAT, GlScaling.Float, stride, 0));
            VertexAttribute(new(1, 3, (GlEnum)GL_FLOAT, GlScaling.Float, stride, 12));
            VertexAttribute(new(2, 2, (GlEnum)GL_FLOAT, GlScaling.Float, stride, 24));
            VertexAttribute(new(3, 3, (GlEnum)GL_FLOAT, GlScaling.Float, stride, 32));
            VertexAttribute(new(4, 2, (GlEnum)GL_FLOAT, GlScaling.Float, stride, 44));
            for (uint i = 0; i < 5; i++)
                EnableVertexAttribArray(i);
            if (partIndices != null)
            {
                rigidPartIndices = GenBuffer().Bind(GlBindTarget.ArrayBuffer);
                BufferData<float>(GlBindTarget.ArrayBuffer, partIndices, GlBufferUsage.StaticDraw);
                VertexAttribute(new(11, 1, (GlEnum)GL_FLOAT, GlScaling.Float, 4, 0));
                EnableVertexAttribArray(11);
            }
            instances = GenBuffer();
        }
        internal void DrawRigidParts()
        {
            vao.Bind();
            DrawInstances(1);
        }

        internal static unsafe void InstanceAttributes(int stride, bool metadata)
        {
            for (uint i = 5; i < 10; i++)
            {
                VertexAttribute(new(i, 4, (GlEnum)GL_FLOAT, GlScaling.Float, stride, (int)(i - 5) * 16));
                EnableVertexAttribArray(i);
                Native.glVertexAttribDivisor(i, 1);
            }
            if (metadata)
            {
                VertexAttribute(new(10, 4, (GlEnum)GL_FLOAT, GlScaling.Float, stride, 80));
                EnableVertexAttribArray(10);
                Native.glVertexAttribDivisor(10, 1);
            }
            else
                DisableVertexAttribArray(10);
        }
        internal void Draw(ReadOnlySpan<ParticleDrawInstance> data)
        {
            if (data.Length == 0)
                return;
            vao.Bind();
            instances.Bind(GlBindTarget.ArrayBuffer);
            BufferData<ParticleDrawInstance>(GlBindTarget.ArrayBuffer, data, GlBufferUsage.StreamDraw);
            InstanceAttributes(Marshal.SizeOf<ParticleDrawInstance>(), true);
            DrawInstances(data.Length);
        }
        internal void DrawGpu(uint buffer, int count)
        {
            if (count == 0)
                return;
            vao.Bind();
            new GlBuffer(buffer).Bind(GlBindTarget.ArrayBuffer);
            InstanceAttributes(80, false);
            DrawInstances(count);
        }
        internal void DrawInstances(int count)
        {
            if (triangleIndices != null)
                OpenGl.DrawIndexed(GlTopology.Triangles, GlIndexType.UInt, vertexCount, count, 0, 0, 0);
            else
                OpenGl.Draw(GlTopology.Triangles, vertexCount, count, 0, 0);
        }
        public void Dispose()
        {
            DeleteVertexArrays([vao]);
            DeleteBuffers([vertices, instances]);
            if (rigidPartIndices is { } indices)
                DeleteBuffers([indices]);
            if (triangleIndices is { } triangles)
                DeleteBuffers([triangles]);
        }
    }
    internal ParticleInstanceBuffer? particleQuadInstances, particleCubeInstances;
    internal readonly List<ParticleDrawInstance> particleInstances = [];
    internal bool BatchParticles { get; set; } = true;
    internal int ParticleInstanceDrawCalls
    {
        get; set;
    }
    internal int ParticleInstanceCount
    {
        get; set;
    }

    internal ParticleInstanceBuffer QuadParticleInstances()
    {
        SceneVertex V(float x, float y, float u, float v) => new(new(x, y, 0), float3.UnitZ, new(u, v), float3.One);
        return particleQuadInstances ??= new([V(-.5f, -.5f, 0, 1), V(.5f, -.5f, 1, 1), V(.5f, .5f, 1, 0), V(-.5f, -.5f, 0, 1), V(.5f, .5f, 1, 0), V(-.5f, .5f, 0, 0)]);
    }
    internal void DrawParticleInstances(ParticleInstanceBuffer buffer)
    {
        if (particleInstances.Count == 0)
            return;
        buffer.Draw(CollectionsMarshal.AsSpan(particleInstances));
        drawCalls++;
        ParticleInstanceDrawCalls++;
        ParticleInstanceCount += particleInstances.Count;
        particleInstances.Clear();
    }
    internal void ClearParticleInstances()
    {
        particleQuadInstances?.Dispose();
        particleQuadInstances = null;
        particleCubeInstances?.Dispose();
        particleCubeInstances = null;
        particleInstances.Clear();
    }
}
