using Brutal.Numerics;

namespace BrutalForge.Runtime.Spatial;

/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Spatial.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct SpatialBounds(float3 Center, float3 Size)
{
    public float3 Min => Center - Size * .5f;
    public float3 Max => Center + Size * .5f;
    public bool Contains(float3 p) => float3.Min(p, Min) == Min && float3.Max(p, Max) == Max;
    public float3 Closest(float3 p) => float3.Clamp(p, Min, Max);
}
/// <summary>One octree cell.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Spatial.SpatialOctreeNode.html">Open in Script Reference</seealso>.</remarks>
public sealed class SpatialOctreeNode(int id, SpatialBounds bounds, bool leaf, bool collision, bool outside, int depth)
{
    public int Id { get; } = id;
    public SpatialBounds Bounds { get; } = bounds;
    public bool Leaf { get; } = leaf;
    public bool Collision { get; } = collision;
    public bool Outside { get; } = outside;
    public int Depth { get; } = depth;
    public int[] Faces { get; } = new int[6];
    public List<SpatialOctreeNode> Children { get; } = [];
    public bool Walkable => Leaf && !Collision && !Outside;
}

// Reads the original OctNav OCVF/OCTV binary files. Every load owns its ID map;
// concurrent level loads cannot corrupt one another through static dictionaries.
/// <summary>An octree of a 3D region: leaves classified as free, colliding or outside, with face links between free leaves. Generic spatial data; AI flight is one user.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Spatial.SpatialOctree.html">Open in Script Reference</seealso>.</remarks>
public sealed class SpatialOctree
{
    public SpatialBounds Bounds
    {
        get;
    }
    public SpatialOctreeNode Root
    {
        get;
    }
    public IReadOnlyDictionary<int, SpatialOctreeNode> Nodes
    {
        get;
    }
    public SpatialOctreeNode[] EmptyLeaves
    {
        get;
    }
    /// <summary>The leaf containing <paramref name="point"/>, or null outside the tree.</summary>
    public SpatialOctreeNode? LeafAt(float3 point)
    {
        var node = Root;
        if (!node.Bounds.Contains(point))
            return null;
        while (!node.Leaf)
        {
            var next = node.Children.FirstOrDefault(child => child.Bounds.Contains(point));
            if (next == null)
                return null;
            node = next;
        }
        return node;
    }
    /// <summary>True when <paramref name="point"/> lies in a free (not colliding, not outside) leaf.</summary>
    public bool IsFree(float3 point) => LeafAt(point)?.Walkable == true;

    /// <summary>Writes the tree in the .ocv format; with <paramref name="reverseZCoordinates"/> Z is stored mirrored (imported Unity data).</summary>
    public void Save(string path, bool reverseZCoordinates = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var writer = new BinaryWriter(File.Create(path + ".pending")))
        {
            writer.Write(0x4F435646);
            writer.Write(1);
            void Bounds(SpatialBounds b)
            {
                writer.Write(b.Center.X);
                writer.Write(b.Center.Y);
                writer.Write(reverseZCoordinates ? -b.Center.Z : b.Center.Z);
                writer.Write(b.Size.X);
                writer.Write(b.Size.Y);
                writer.Write(b.Size.Z);
            }
            void Write(SpatialOctreeNode node)
            {
                writer.Write(node.Id);
                Bounds(node.Bounds);
                writer.Write(node.Leaf);
                writer.Write(node.Collision);
                writer.Write(node.Outside);
                writer.Write(node.Depth);
                for (var face = 0; face < 6; face++)
                    writer.Write(node.Faces[face < 4 || !reverseZCoordinates ? face : face == 4 ? 5 : 4]);
                for (var i = 0; i < 8; i++)
                    writer.Write(node.Children.Count == 8);
                if (node.Children.Count == 8)
                for (var i = 0; i < 8; i++)
                    Write(node.Children[reverseZCoordinates ? i ^ 4 : i]);
            }
            Bounds(this.Bounds);
            Write(Root);
            var nodes = Nodes.Values.OrderBy(node => node.Id).ToArray();
            foreach (var group in new[] { nodes, nodes.Where(n => n.Walkable).ToArray(), nodes.Where(n => n.Leaf && n.Collision).ToArray() })
            {
                writer.Write(group.Length);
                foreach (var node in group)
                    writer.Write(node.Id);
            }
        }
        File.Move(path + ".pending", path, true);
    }

    internal SpatialOctree(SpatialBounds bounds, SpatialOctreeNode root, Dictionary<int, SpatialOctreeNode> nodes)
    {
        Bounds = bounds;
        Root = root;
        Nodes = nodes;
        EmptyLeaves = nodes.Values.Where(n => n.Walkable).ToArray();
    }
    public static SpatialOctree Load(string path, bool reverseZCoordinates = false)
    {
        try
        {
            return Read(path, true, reverseZCoordinates);
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
        {
            // RuntimeLevel.ocv predates the separate volume-bounds header, despite
            // using the same version tag. Its root already contains those bounds.
            return Read(path, false, reverseZCoordinates);
        }
    }
    private static SpatialOctree Read(string path, bool boundsHeader, bool reverseZCoordinates)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        var magic = r.ReadInt32();
        var version = r.ReadInt32();
        if (magic is not (0x4F435646 or 0x4F435456) || version != 1)
            throw new InvalidDataException("Unsupported OctNav volume.");
        float3 Vector(bool position)
        {
            float3 v = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (!float.IsFinite(v.LengthSquared()) || !position && (v.X < 0 || v.Y < 0 || v.Z < 0))
                throw new InvalidDataException("Invalid OctNav bounds.");
            if (position && reverseZCoordinates)
                v.Z = -v.Z;
            return v;
        }
        SpatialBounds ReadBounds() => new(Vector(true), Vector(false));
        var bounds = magic == 0x4F435646 && boundsHeader ? ReadBounds() : default;
        var nodes = new Dictionary<int, SpatialOctreeNode>();
        SpatialOctreeNode ReadNode(int recursion)
        {
            if (recursion > 32 || nodes.Count >= 2_000_000)
                throw new InvalidDataException("OctNav tree exceeds supported bounds.");
            var id = r.ReadInt32();
            var b = ReadBounds();
            var node = new SpatialOctreeNode(id, b, r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean(), r.ReadInt32());
            if (!nodes.TryAdd(id, node))
                throw new InvalidDataException("Duplicate OctNav node ID.");
            for (var i = 0; i < 6; i++)
                node.Faces[i] = r.ReadInt32();
            var mask = r.ReadBytes(8);
            if (mask.Length != 8 || mask.Any(v => v > 1))
                throw new InvalidDataException("Invalid OctNav child mask.");
            foreach (var flag in mask)
            if (flag != 0)
                node.Children.Add(ReadNode(recursion + 1));
            if (node.Leaf && node.Children.Count > 0)
                throw new InvalidDataException("Leaf has children.");
            return node;
        }
        var root = ReadNode(0);
        if (magic == 0x4F435646)
        {
            for (var list = 0; list < 3; list++)
            {
                var size = r.ReadInt32();
                if (size < 0 || size > nodes.Count)
                    throw new InvalidDataException("Invalid OctNav node list.");
                for (var i = 0; i < size; i++)
                if (!nodes.ContainsKey(r.ReadInt32()))
                    throw new InvalidDataException("Unknown OctNav node in volume list.");
            }
        }
        foreach (var node in nodes.Values)
        foreach (var face in node.Faces)
            if (face != -1 && !nodes.ContainsKey(face))
                throw new InvalidDataException("Unknown OctNav face link.");
        if (r.BaseStream.Position != r.BaseStream.Length)
            throw new InvalidDataException("Unexpected OctNav trailing data.");
        return new(magic == 0x4F435646 && boundsHeader ? bounds : root.Bounds, root, nodes);
    }
}
