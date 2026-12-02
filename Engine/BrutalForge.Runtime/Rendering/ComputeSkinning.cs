using System.Runtime.InteropServices;
using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

// Rest geometry stays resident. Only bone palettes cross the CPU/GPU boundary during playback.
internal sealed unsafe class ComputeSkinning : IDisposable
{
    private const uint Storage = 0x90D2;
    private readonly GlProgram program;
    internal int Dispatches
    {
        get; private set;
    }
    /// <summary>Floats the compute shader writes per vertex; it must match <see cref="SceneVertex"/>'s layout.</summary>
    private const int OutputFloats = 15;
    internal static ComputeSkinning? TryCreate()
    {
        // A SceneVertex layout change without a matching shader would draw every skinned mesh as garbage; fall back
        // to CPU skinning instead.
        if (Marshal.SizeOf<SceneVertex>() != OutputFloats * sizeof(float))
        {
            Logging.DebugConsole.Renderer.Warning($"GPU skinning disabled: SceneVertex is {Marshal.SizeOf<SceneVertex>()} bytes but the compute shader writes {OutputFloats * sizeof(float)}. Skinned meshes use slower CPU skinning until ComputeSkinning's shader matches the vertex layout.");
            return null;
        }
        Span<int> version = stackalloc int[2];
        GetIntegerv((GlEnum)0x821B, version[..1]);
        GetIntegerv((GlEnum)0x821C, version[1..]);
        if (version[0] < 4 || version[0] == 4 && version[1] < 3 || Native.glDispatchCompute == null
            || Native.glMemoryBarrier == null || Native.glBindBufferBase == null)
        {
            Logging.DebugConsole.Renderer.Warning($"GPU skinning unavailable on OpenGL {version[0]}.{version[1]} (needs 4.3 compute shaders); skinned meshes use slower CPU skinning.");
            return null;
        }
        return new();
    }
    private ComputeSkinning()
    {
        using var shader = CreateShader(GlShaderType.Compute);
        shader.SetSource(System.Text.Encoding.UTF8.GetBytes(Source)).Compile();
        program = CreateProgram();
        try
        {
            program.Attach(shader).Link();
        }
        catch { program.Dispose(); throw; }
    }
    public sealed class StorageBuffers : IDisposable
    {
        internal readonly GlBuffer Rest = GenBuffer(), Palette = GenBuffer();
        internal readonly GameModel.SkinMatrix[] LastMatrices;
        internal long LastPoseRevision = -1;
        internal SceneMeshBuffer? LastDestination;
        internal StorageBuffers(GameModel.SkinPart part)
        {
            LastMatrices = new GameModel.SkinMatrix[part.Matrices.Length];
            Native.glBindBuffer((GlEnum)Storage, Rest);
            fixed (GameModel.SkinVertex* data = part.Vertices)
                Native.glBufferData((GlEnum)Storage, part.Vertices.Length * Marshal.SizeOf<GameModel.SkinVertex>(), data, (GlEnum)0x88E4);
            Native.glBindBuffer((GlEnum)Storage, Palette);
            Native.glBufferData((GlEnum)Storage, part.Matrices.Length * Marshal.SizeOf<GameModel.SkinMatrix>(), null, (GlEnum)0x88E8);
            Native.glBindBuffer((GlEnum)Storage, default);
        }
        /// <summary>Rest vertices with normals averaged over coincident vertices, and their skinned output (see
        /// <see cref="DispatchOutlineNormals"/>); created when the part is first outlined.</summary>
        internal GlBuffer OutlineRest, OutlineOutput;
        public void Dispose()
        {
            DeleteBuffers([Rest, Palette]);
            if (OutlineRest.Id != 0)
                DeleteBuffers([OutlineRest, OutlineOutput]);
        }
    }
    /// <summary>Skins <paramref name="part"/> into <paramref name="destination"/>, then makes <paramref name="restore"/> current (when given; otherwise the compute program stays in use).</summary>
    internal void Dispatch(GameModel.SkinPart part, StorageBuffers storage, SceneMeshBuffer destination, GlProgram restore = default)
    {
        // Shared visuals can reuse the exact GPU result until a palette or CPU pose upload changes it.
        if (ReferenceEquals(storage.LastDestination, destination) && storage.LastPoseRevision == destination.PoseRevision
            && part.Matrices.AsSpan().SequenceEqual(storage.LastMatrices))
            return;
        Native.glBindBuffer((GlEnum)Storage, storage.Palette);
        fixed (GameModel.SkinMatrix* data = part.Matrices)
            Native.glBufferSubData((GlEnum)Storage, 0, part.Matrices.Length * Marshal.SizeOf<GameModel.SkinMatrix>(), data);
        program.Use();
        program.Uniform("uCount"u8, (uint)part.Vertices.Length);
        Native.glBindBufferBase((GlEnum)Storage, 0, storage.Rest);
        Native.glBindBufferBase((GlEnum)Storage, 1, storage.Palette);
        Native.glBindBufferBase((GlEnum)Storage, 2, destination.VertexBuffer);
        Native.glDispatchCompute((uint)((part.Vertices.Length + 63) / 64), 1, 1);
        Native.glMemoryBarrier((GlBitfield)0x2001);
        for (uint i = 0; i < 3; i++)
            Native.glBindBufferBase((GlEnum)Storage, i, default);
        Native.glBindBuffer((GlEnum)Storage, default);
        if (restore.Id != 0)
            restore.Use();
        Dispatches++;
        part.Matrices.CopyTo(storage.LastMatrices, 0);
        storage.LastPoseRevision = destination.PoseRevision;
        storage.LastDestination = destination;
    }
    /// <summary>
    /// Skins <paramref name="part"/> again, with each rest normal replaced by the average over vertices at the same rest
    /// position, into a buffer laid out like <see cref="SceneVertex"/> (normal at byte 12). Coincident vertices share their
    /// bone weights, so this equals averaging the posed normals: outline hulls extrude along it and stay closed at hard
    /// edges. Call after <see cref="Dispatch"/> for the same pose, which leaves the bone palette uploaded.
    /// </summary>
    internal GlBuffer DispatchOutlineNormals(GameModel.SkinPart part, StorageBuffers storage)
    {
        var length = part.Vertices.Length;
        if (storage.OutlineRest.Id == 0)
        {
            var positions = new Brutal.Numerics.float3[length];
            var normals = new Brutal.Numerics.float3[length];
            for (var i = 0; i < length; i++)
            {
                var vertex = part.Vertices[i];
                positions[i] = new(vertex.Position.X, vertex.Position.Y, vertex.Position.Z);
                normals[i] = new(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z);
            }
            SceneMeshBuffer.AverageByGroup(SceneMeshBuffer.CoincidentGroups(positions, out var groups), groups, normals, normals);
            var rest = new GameModel.SkinVertex[length];
            for (var i = 0; i < length; i++)
                rest[i] = part.Vertices[i] with { Normal = new(normals[i].X, normals[i].Y, normals[i].Z, 0) };
            storage.OutlineRest = GenBuffer();
            storage.OutlineOutput = GenBuffer();
            Native.glBindBuffer((GlEnum)Storage, storage.OutlineRest);
            fixed (GameModel.SkinVertex* data = rest)
                Native.glBufferData((GlEnum)Storage, length * Marshal.SizeOf<GameModel.SkinVertex>(), data, (GlEnum)0x88E4);
            Native.glBindBuffer((GlEnum)Storage, storage.OutlineOutput);
            Native.glBufferData((GlEnum)Storage, length * OutputFloats * sizeof(float), null, (GlEnum)0x88EA);
            Native.glBindBuffer((GlEnum)Storage, default);
        }
        // Leaves the compute program in use: the caller draws the outline with its own program next.
        program.Use();
        program.Uniform("uCount"u8, (uint)length);
        Native.glBindBufferBase((GlEnum)Storage, 0, storage.OutlineRest);
        Native.glBindBufferBase((GlEnum)Storage, 1, storage.Palette);
        Native.glBindBufferBase((GlEnum)Storage, 2, storage.OutlineOutput);
        Native.glDispatchCompute((uint)((length + 63) / 64), 1, 1);
        Native.glMemoryBarrier((GlBitfield)0x2001);
        for (uint i = 0; i < 3; i++)
            Native.glBindBufferBase((GlEnum)Storage, i, default);
        Dispatches++;
        return storage.OutlineOutput;
    }
    /// <summary>Bytes per vertex in <see cref="DispatchOutlineNormals"/>' output.</summary>
    internal const int OutputStride = OutputFloats * sizeof(float);
    public void Dispose() => program.Dispose();
    private const string Source = """
        #version 430 core
        layout(local_size_x=64) in;
        struct Vertex {vec4 position;vec4 normal;vec4 uvLight;vec4 color;vec4 bones;vec4 weights;};
        struct Palette {mat4 position;mat4 normal;};
        layout(std430,binding=0) readonly buffer Rest {Vertex rest[];};
        layout(std430,binding=1) readonly buffer Matrices {Palette palette[];};
        layout(std430,binding=2) writeonly buffer Output {float outputValues[];};
        uniform uint uCount;
        void main() {
            uint id=gl_GlobalInvocationID.x;if(id>=uCount)return;
            Vertex v=rest[id];vec3 p=vec3(0),n=vec3(0);
            for(int i=0;i<4;i++) {
                float weight=v.weights[i];if(weight<=0)continue;
                Palette bone=palette[int(v.bones[i])];
                p+=(bone.position*vec4(v.position.xyz,1)).xyz*weight;
                n+=(bone.normal*vec4(v.normal.xyz,0)).xyz*weight;
            }
            n=dot(n,n)>1e-12 ? normalize(n) : vec3(0,1,0);
            // One SceneVertex per vertex: position, normal, uv, color, lightUV, transparency, occlusion (15 floats).
            uint at=id*15;
            outputValues[at]=p.x;outputValues[at+1]=p.y;outputValues[at+2]=p.z;
            outputValues[at+3]=n.x;outputValues[at+4]=n.y;outputValues[at+5]=n.z;
            outputValues[at+6]=v.uvLight.x;outputValues[at+7]=v.uvLight.y;
            outputValues[at+8]=v.color.x;outputValues[at+9]=v.color.y;outputValues[at+10]=v.color.z;
            outputValues[at+11]=v.uvLight.z;outputValues[at+12]=v.uvLight.w;
            outputValues[at+13]=0.0;outputValues[at+14]=0.0;
        }
        """;
}
