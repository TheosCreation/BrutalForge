using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Runtime.Text;
using System.Runtime.InteropServices;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal bool CacheEnemySkinPoses { get; set; } = true;

    // At most four eligible parts per visual, sharing a 16 MiB output-geometry budget.
    // Allocate on demand; retain at most 128 exact poses and recycle the least recently used output.
    // Palettes compare exactly after hashing; independent attack times and aim remain independent.
    internal sealed class SkinMeshCache(SceneRenderer renderer, GameModel.Part source, GameModel.SkinPart skin, int capacity) : IDisposable
    {
        internal sealed class Entry(GpuMesh mesh, int matrices)
        {
            internal readonly GpuMesh Mesh = mesh;
            internal readonly GameModel.SkinMatrix[] Matrices = new GameModel.SkinMatrix[matrices];
            internal ulong Hash;
            internal long Used;
        }
        internal readonly Dictionary<ulong, Entry> entries = [];
        internal long clock;

        internal GpuMesh Resolve(GameModel.SkinPart part, BrutalForge.Runtime.Rendering.ComputeSkinning.StorageBuffers storage,
            BrutalForge.Runtime.Rendering.ComputeSkinning kernel)
        {
            var hash = 14695981039346656037UL;
            foreach (var value in MemoryMarshal.Cast<GameModel.SkinMatrix, uint>(part.Matrices.AsSpan()))
                hash = unchecked((hash ^ value) * 1099511628211UL);
            if (entries.TryGetValue(hash, out var entry) && part.Matrices.AsSpan().SequenceEqual(entry.Matrices))
            {
                entry.Used = ++clock;
                return entry.Mesh;
            }
            if (entry == null && entries.Count < capacity)
            {
                // The dispatch below overwrites every vertex: upload once, in input order, without re-indexing the rest mesh.
                var mesh = new GpuMesh(renderer, source.Vertices, source.Material, SceneMeshBuffer.InputOrder.Posed);
                entry = new(mesh, skin.Matrices.Length);
            }
            else if (entry == null)
            {
                foreach (var candidate in entries.Values)
                if (entry == null || candidate.Used < entry.Used)
                    entry = candidate;
                entries.Remove(entry!.Hash);
            }
            entry!.Hash = hash;
            entry.Used = ++clock;
            kernel.Dispatch(part, storage, entry.Mesh, renderer.worldProgram);
            part.Matrices.CopyTo(entry.Matrices, 0);
            entries[hash] = entry;
            return entry.Mesh;
        }
        public void Dispose()
        {
            foreach (var entry in entries.Values)
                entry.Mesh.Dispose();
            entries.Clear();
        }
    }
}
