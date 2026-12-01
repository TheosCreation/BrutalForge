using Brutal.Numerics;
using System.Runtime.InteropServices;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal readonly record struct SelectionPoint(int X, int Y, int Z) : IComparable<SelectionPoint>
    {
        public int CompareTo(SelectionPoint other)
        {
            var x = X.CompareTo(other.X);
            if (x != 0)
                return x;
            var y = Y.CompareTo(other.Y);
            return y != 0 ? y : Z.CompareTo(other.Z);
        }
    }
    internal readonly record struct SelectionEdgeKey(SelectionPoint A, SelectionPoint B);

    private static readonly HashSet<string> selfOutlinedComponents = new(StringComparer.Ordinal);
    /// <summary>
    /// Leaves objects holding a component of <paramref name="componentType"/> out of the selection outline, for components
    /// whose editor tool draws its own (e.g. sculpted terrain, whose silhouette would rebuild over every triangle each
    /// sculpted frame). Plugins call this when they register the component.
    /// </summary>
    public static void ExcludeFromSelectionOutline(string componentType) => selfOutlinedComponents.Add(componentType);

    internal List<SelectionEdge> EdgesForSelection(string entityId)
    {
        if (selectionEdges.TryGetValue(entityId, out var cached))
            return cached;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var root = selectionMap?.GameData?.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == entityId);
        if (root == null || !OwnOutline(root))
            ids.Add(entityId);
        if (root != null)
        foreach (var child in root.Descendants("entity"))
            if (!OwnOutline(child) && child.AncestorsAndSelf("entity").All(e => (bool?)e.Property("active") != false) && child.Property("id") is { } id)
                ids.Add(id.Value);
        static bool OwnOutline(BrutalForge.Runtime.Documents.AssetNode entity)
            => selfOutlinedComponents.Count > 0 && entity.Children("component").Any(c => (string?)c.Property("type") is { } type && selfOutlinedComponents.Contains(type));
        var edges = new Dictionary<SelectionEdgeKey, SelectionEdge>();
        static SelectionPoint Point(float3 p) => new((int)MathF.Round(p.X * 1000), (int)MathF.Round(p.Y * 1000), (int)MathF.Round(p.Z * 1000));
        void Add(float3 a, float3 b, float3 normal)
        {
            var pa = Point(a);
            var pb = Point(b);
            if (pa == pb)
                return;
            var key = pa.CompareTo(pb) < 0 ? new SelectionEdgeKey(pa, pb) : new SelectionEdgeKey(pb, pa);
            if (edges.TryGetValue(key, out var edge))
                edge.Normals.Add(normal);
            else
                edges.Add(key, new(a, b, [normal]));
        }
        if (selectionMap != null)
        foreach (var surface in selectionMap.AllSurfaces.Where(s => s.Entity != null && ids.Contains(s.Entity) && s.Billboard == null))
        {
            for (var i = 0; i + 2 < surface.Indices.Length; i += 3)
            {
                var a = surface.Vertices[surface.Indices[i]].Position;
                var b = surface.Vertices[surface.Indices[i + 1]].Position;
                var c = surface.Vertices[surface.Indices[i + 2]].Position;
                float3 normal = float3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f)
                    continue;
                Add(a, b, normal);
                Add(b, c, normal);
                Add(c, a, normal);
            }
        }
        cached = edges.Values.ToList();
        selectionEdges[entityId] = cached;
        return cached;
    }

    internal void DrawSelectedMeshOutline(IRenderWorld world, string entityId, RenderCamera camera, float4x4 projection)
    {
        var entity = world.Scene?.GameData?.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == entityId);
        if (entity == null || entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
            return;
        var edges = EdgesForSelection(entityId);
        if (edges.Count == 0)
            return;
        float4x4 vp = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up) * projection;
        float4x4 preview = world.Scene?.RuntimeState?.RenderTransform(entityId) ?? float4x4.Identity;
        var vertices = new List<HudVertex>(Math.Min(edges.Count * 2, 16384));
        float3 color = new float3(.95f, .98f, 1);
        foreach (var edge in edges)
        {
            float3 pointA = float3.Transform(edge.A, preview);
            float3 pointB = float3.Transform(edge.B, preview);
            bool FacesCamera(float3 normal) => float3.Dot(float3.TransformNormal(normal, preview), camera.Eye - pointA) > 0;
            var first = FacesCamera(edge.Normals[0]);
            if (edge.Normals.Count > 1 && edge.Normals.Skip(1).All(n => FacesCamera(n) == first))
                continue;
            float4 a = float4.Transform(new float4(pointA, 1), vp);
            float4 b = float4.Transform(new float4(pointB, 1), vp);
            if (a.W <= 0 || b.W <= 0)
                continue;
            // Pull the line slightly toward the camera so it survives the selected surface's depth test.
            a.Z -= a.W * .002f;
            b.Z -= b.W * .002f;
            vertices.Add(new(a, color));
            vertices.Add(new(b, color));
        }
        if (vertices.Count == 0)
            return;
        Disable(GlCapability.Blend);
        Enable(GlCapability.DepthTest);
        DepthMask(false);
        hudProgram.Use();
        hudVao.Bind();
        hudBuffer.Bind(GlBindTarget.ArrayBuffer);
        BufferData<HudVertex>(GlBindTarget.ArrayBuffer, CollectionsMarshal.AsSpan(vertices), GlBufferUsage.StreamDraw);
        DrawArrays(GlTopology.Lines, vertices.Count);
        DepthMask(true);
    }
}
