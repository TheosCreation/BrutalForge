using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Billboard level of detail (<see cref="RenderPipelineAsset.LodDistance"/>): blended billboards are grouped into cells and
/// each cell is drawn as one merged mesh per material in the main view and as shadow casters, its billboards posed facing
/// the camera and written back to front for that eye (so they blend in order). A posed cell re-faces the camera once the
/// direction one of its billboards is seen from has turned: about a degree within the LOD distance, a few degrees beyond
/// it, so near billboards keep turning smoothly and far ones are rarely rebuilt. Views into textures (portals, mirrors, reflection probes) draw billboards one by one.
/// Shadow maps (which only need depth, in any order) draw every static blended billboard through
/// <see cref="billboardShadowGroups"/>: one mesh per material, posed and re-faced the same way, whatever the distance.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>Side of a billboard LOD cell in world units.</summary>
    internal const float BillboardLodCellSize = 48;
    /// <summary>Cosine of the change in the direction a billboard is seen from (about 4 degrees) that makes a far cell face the camera again.</summary>
    internal const float BillboardLodRefreeze = .9976f;
    /// <summary>The same within the LOD distance (about 1 degree), where turning is easier to see.</summary>
    internal const float BillboardNearRefreeze = .99985f;

    internal sealed class BillboardLodCell(SceneRenderer renderer, GpuMesh mesh, GpuMesh[] members, int[] offsets, SceneVertex[] rest, float3 min, float3 max, bool facesScreen)
    {
        // One posed mesh per view slot (main or Game, Scene), made when that view first draws the cell.
        private readonly GpuMesh?[] meshes = [mesh, null];
        private readonly bool[] frozen = new bool[ViewSlots];
        private readonly float3[] frozenEye = new float3[ViewSlots], frozenForward = new float3[ViewSlots];
        /// <summary>The merged mesh posed for the view being drawn.</summary>
        public GpuMesh Mesh => meshes[renderer.viewSlot] ??= new GpuMesh(renderer, Rest, mesh.Material, false) { Clockwise = mesh.Clockwise, DoubleSided = mesh.DoubleSided };
        public GpuMesh[] Members { get; } = members;
        /// <summary>Where each member's vertices start in <see cref="Rest"/>.</summary>
        public int[] Offsets { get; } = offsets;
        public SceneVertex[] Rest { get; } = rest;
        public SceneVertex[] Posed { get; } = new SceneVertex[rest.Length];
        public string[] Entities { get; } = members.Select(m => m.Entity!).ToArray();
        public float3[] Centers { get; } = members.Select(m => m.Center).ToArray();
        /// <summary>The order members are written in (back to front from the last eye, for blended cells).</summary>
        public int[] Order { get; } = Enumerable.Range(0, members.Length).ToArray();
        /// <summary>Bounds of every orientation of the members.</summary>
        public float3 Min { get; } = min;
        public float3 Max { get; } = max;
        /// <summary>A member faces the screen plane, so the facing depends on where the camera looks, not only where it is.</summary>
        public bool FacesScreen { get; } = facesScreen;
        /// <summary>Drawn merged in the current scene draw (a LOD cell beyond the LOD distance, or an active shadow group).</summary>
        public bool Far;
        /// <summary>The view's mesh is posed for <see cref="FrozenEye"/> and <see cref="FrozenForward"/>.</summary>
        public bool Frozen { get => frozen[renderer.viewSlot]; set => frozen[renderer.viewSlot] = value; }
        public float3 FrozenEye { get => frozenEye[renderer.viewSlot]; set => frozenEye[renderer.viewSlot] = value; }
        public float3 FrozenForward { get => frozenForward[renderer.viewSlot]; set => frozenForward[renderer.viewSlot] = value; }

        public void Dispose()
        {
            foreach (var posed in meshes)
                posed?.Dispose();
        }
    }

    internal readonly List<BillboardLodCell> billboardLodCells = [];
    /// <summary>Every static blended billboard per material, merged for shadow maps (see the class summary).</summary>
    internal readonly List<BillboardLodCell> billboardShadowGroups = [];

    private void BuildBillboardLodCells()
    {
        DisposeBillboardLodCells();
        if (selectionMap is not { } scene)
            return;
        static bool Billboard(GpuMesh mesh) => mesh is { Billboard: not null, Entity: not null, MorphDeltas: null, Source: null, BatchEntities: null, VertexOpacity: false };
        var cells = transparentMapMeshes.Where(Billboard).GroupBy(mesh =>
        {
            var center = mesh.Center;
            return (mesh.Material, mesh.Clockwise, mesh.DoubleSided, (int)MathF.Floor(center.X / BillboardLodCellSize),
                (int)MathF.Floor(center.Y / BillboardLodCellSize), (int)MathF.Floor(center.Z / BillboardLodCellSize));
        }).Select(group => group.ToList()).Where(group => group.Count >= 2).ToList();
        var shadowGroups = blendedShadowCasters.Where(Billboard).GroupBy(mesh => (mesh.Material, mesh.Clockwise, mesh.DoubleSided))
            .Select(group => group.ToList()).Where(group => group.Count >= 2).ToList();
        if (cells.Count == 0 && shadowGroups.Count == 0)
            return;
        var surfaces = new Dictionary<string, List<MapSurface>>(StringComparer.Ordinal);
        foreach (var surface in scene.Surfaces)
            if (surface.Chunks == null && surface.Entity is { } entity)
            {
                if (!surfaces.TryGetValue(entity, out var list))
                    surfaces.Add(entity, list = []);
                list.Add(surface);
            }
        foreach (var members in cells)
            if (MergedBillboards(members, surfaces) is { } cell)
            {
                foreach (var member in members)
                    member.LodCell = cell;
                billboardLodCells.Add(cell);
            }
        foreach (var members in shadowGroups)
            if (MergedBillboards(members, surfaces) is { } group)
            {
                foreach (var member in members)
                    member.ShadowGroup = group;
                billboardShadowGroups.Add(group);
            }
    }

    /// <summary>One mesh holding <paramref name="members"/> (same material and winding), or null when their surfaces do not match what they draw.</summary>
    private BillboardLodCell? MergedBillboards(List<GpuMesh> members, Dictionary<string, List<MapSurface>> surfaces)
    {
        var first = members[0];
        var rest = new List<SceneVertex>();
        var offsets = new int[members.Count];
        float3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            offsets[i] = rest.Count;
            var vertices = Flatten((surfaces.GetValueOrDefault(member.Entity!) ?? [])
                .Where(s => s.Material.Equals(first.Material, StringComparison.OrdinalIgnoreCase) && s.Clockwise == first.Clockwise && s.DoubleSided == first.DoubleSided));
            if (vertices.Length != member.InputVertexCount)
                return null;
            rest.AddRange(vertices);
            // A billboard turns around a pivot inside its rest bounds: every orientation stays within one diagonal of their centre.
            var reach = (member.boundsMax - member.boundsMin).Length();
            min = float3.Min(min, member.Center - new float3(reach));
            max = float3.Max(max, member.Center + new float3(reach));
        }
        var restArray = rest.ToArray();
        var facesScreen = members.Any(m => m.Billboard!.Data.Boolean("faceScreenInsteadOfCamera"));
        var mesh = new GpuMesh(this, restArray, first.Material, false) { Clockwise = first.Clockwise, DoubleSided = first.DoubleSided };
        return new BillboardLodCell(this, mesh, members.ToArray(), offsets, restArray, min, max, facesScreen);
    }

    private static bool StillFacing(BillboardLodCell cell, float3 eye, float3 forward, float threshold)
    {
        if (cell.FacesScreen && float3.Dot(forward, cell.FrozenForward) <= threshold)
            return false;
        foreach (var center in cell.Centers)
            if (float3.Dot(float3.Normalize(center - eye), float3.Normalize(center - cell.FrozenEye)) <= threshold)
                return false;
        return true;
    }

    internal void DisposeBillboardLodCells()
    {
        foreach (var cell in billboardLodCells)
        {
            foreach (var member in cell.Members)
                if (ReferenceEquals(member.LodCell, cell))
                    member.LodCell = null;
            cell.Dispose();
        }
        billboardLodCells.Clear();
        foreach (var group in billboardShadowGroups)
        {
            foreach (var member in group.Members)
                if (ReferenceEquals(member.ShadowGroup, group))
                    member.ShadowGroup = null;
            group.Dispose();
        }
        billboardShadowGroups.Clear();
    }

    /// <summary>
    /// Decides which cells and shadow groups draw merged in this scene draw and re-faces the frozen ones the camera has moved
    /// around. <paramref name="enabled"/> is false for views into textures: they draw every billboard on its own and leave
    /// the main view's frozen poses alone.
    /// </summary>
    internal void UpdateBillboardLod(IRenderWorld world, float alpha, float3 eye, float3 forward, bool enabled)
    {
        var distance = Math.Max(0, Pipeline.LodDistance);
        foreach (var cell in billboardLodCells)
        {
            if (!enabled)
            {
                cell.Far = false;
                continue;
            }
            // LOD off: every billboard is drawn on its own, facing the camera exactly.
            cell.Far = distance > 0 && MembersUnchanged(cell.Entities, world);
            if (!cell.Far)
            {
                cell.Frozen = false;
                continue;
            }
            var nearest = float3.Clamp(eye, cell.Min, cell.Max);
            Face(cell, world, alpha, eye, forward, float3.DistanceSquared(nearest, eye) > distance * distance ? BillboardLodRefreeze : BillboardNearRefreeze, sort: true);
        }
        foreach (var group in billboardShadowGroups)
        {
            group.Far = enabled && MembersUnchanged(group.Entities, world);
            if (group.Far)
                Face(group, world, alpha, eye, forward, BillboardLodRefreeze, sort: false);
        }
    }

    /// <summary>
    /// Poses a merged mesh's billboards towards the camera, unless their posed facing is still within
    /// <paramref name="threshold"/>. <paramref name="sort"/> writes them back to front from <paramref name="eye"/>, for blending.
    /// </summary>
    private void Face(BillboardLodCell cell, IRenderWorld world, float alpha, float3 eye, float3 forward, float threshold, bool sort)
    {
        if (cell.Frozen && StillFacing(cell, eye, forward, threshold))
            return;
        var order = cell.Order;
        if (sort)
            Array.Sort(order, (a, b) => float3.DistanceSquared(cell.Centers[b], eye).CompareTo(float3.DistanceSquared(cell.Centers[a], eye)));
        var write = 0;
        foreach (var i in order)
        {
            var pose = CameraFacingMeshTransform(cell.Members[i], world, alpha, eye, forward);
            var end = i + 1 < cell.Offsets.Length ? cell.Offsets[i + 1] : cell.Rest.Length;
            for (var v = cell.Offsets[i]; v < end; v++)
            {
                var vertex = cell.Rest[v];
                cell.Posed[write++] = vertex with
                {
                    Position = float3.Transform(vertex.Position, pose),
                    Normal = float3.Normalize(float3.TransformNormal(vertex.Normal, pose))
                };
            }
        }
        cell.Mesh.UpdatePose(cell.Posed);
        cell.Frozen = true;
        cell.FrozenEye = eye;
        cell.FrozenForward = forward;
    }
}
