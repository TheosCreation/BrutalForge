using static BrutalForge.Import.AssimpNumerics;
using System.Globalization;
using Brutal.Numerics;
using System.Security.Cryptography;
using System.Text;
using BrutalForge.Runtime.Documents;
using Assimp;
using BrutalForge.Runtime.Assets;
using File = System.IO.File;

namespace BrutalForge.Import;

public sealed record ModelImportOptions(float Scale = 1, bool StaticCollider = false);
public sealed record ModelImportResult(string PrefabId, string Folder, bool Cached, int Meshes, int Bones, int Animations, string[] Warnings);

// Assimp lives at the import boundary. Runtime data uses the existing native
// mesh/prefab/animation formats; no source program is needed to load the cache.
public sealed partial class ModelImporter
{
    public const string Version = "assimpnetter-6.0.5-native-7-local-material-identities";
    private readonly List<string> warnings = [];
    private readonly Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
    private readonly List<(string Id, string Name, string Type, string File)> entries = [];
    private readonly Dictionary<string, (AssetNode Entity, string Path)> nodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> ambiguousNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(AssetNode Entity, string Path)>> candidates = [];
    private readonly Dictionary<Bone, (AssetNode Entity, string Path)> boneBindings = [];
    private readonly HashSet<string> meshNodes = [];
    private readonly Dictionary<string, byte[]> textures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> textureSources = new(StringComparer.Ordinal);
    private string prefix = "", source = "";
    private int boneCount;
    private int nodeSerial;
    private ModelImportOptions options = new();
    private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string V(float3 v) => $"{F(v.X)} {F(v.Y)} {F(v.Z)}";
    private static string V4(float4 v) => $"{F(v.X)} {F(v.Y)} {F(v.Z)} {F(v.W)}";
    private static string MatrixText(float4x4 m) => string.Join(" ", new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(F));
    private static string Hash(byte[] bytes) => System.Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
    private string Id(string local) => prefix + "-" + local;
    private string Add(string local, string name, string type, string file) => AddBytes(local, name, type, file, null);
    private string AddBytes(string local, string name, string type, string file, byte[]? bytes)
    {
        var id = Id(local);
        entries.Add((id, name, type, file));
        if (bytes != null)
            files[file] = bytes;
        return id;
    }
    private void Xml(string file, AssetNode xml) => files[file] = file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? BrutalForge.Runtime.Documents.AssetDocument.Serialize(xml) : Encoding.UTF8.GetBytes(xml.ToString());
    public static ModelImportResult Import(GameAssetCatalog catalog, string path, ModelImportOptions? settings = null) => new ModelImporter().Convert(catalog, path, settings ?? new());
    private ModelImportResult Convert(GameAssetCatalog catalog, string path, ModelImportOptions settings)
    {
        source = Path.GetFullPath(path);
        options = settings;
        if (!File.Exists(source))
            throw new FileNotFoundException("Model file not found.", source);
        if (!float.IsFinite(options.Scale) || options.Scale <= 0 || options.Scale > 10000)
            throw new InvalidDataException("Model scale must be greater than zero and at most 10000.");
        using var importer = new AssimpContext();
        var flags = PostProcessSteps.Triangulate | PostProcessSteps.GenerateSmoothNormals | PostProcessSteps.LimitBoneWeights | PostProcessSteps.ValidateDataStructure | PostProcessSteps.MakeLeftHanded | PostProcessSteps.FlipWindingOrder;
        Scene scene;
        try
        {
            scene = importer.ImportFile(source, flags);
        }
        catch (AssimpException error) { throw new InvalidDataException("AssimpNetter could not import the model: " + error.Message, error); }
        if (scene == null || scene.RootNode == null || scene.MeshCount == 0 || (scene.SceneFlags & SceneFlags.Incomplete) != 0)
            throw new InvalidDataException("The model contains no complete mesh scene.");
        if (scene.MeshCount > 4096)
            throw new InvalidDataException("Model exceeds 4096 meshes.");
        var materialTextures = new string?[scene.MaterialCount];
        for (var i = 0; i < scene.MaterialCount; i++)
            materialTextures[i] = ReadMaterialTexture(scene, scene.Materials[i]);
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        fingerprint.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(catalog.Root, source).Replace('\\', '/')));
        fingerprint.AppendData(Encoding.UTF8.GetBytes(Version + "|" + F(options.Scale) + "|" + options.StaticCollider + "|" + Path.GetFileName(source)));
        fingerprint.AppendData(File.ReadAllBytes(source));
        // glTF buffers affect geometry independently of the JSON source file.
        foreach (var buffer in GltfBuffers(source))
            fingerprint.AppendData(File.ReadAllBytes(buffer));
        foreach (var pair in textures.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            fingerprint.AppendData(Encoding.UTF8.GetBytes(pair.Key));
            fingerprint.AppendData(pair.Value);
        }
        var digest = System.Convert.ToHexStringLower(fingerprint.GetHashAndReset());
        prefix = "assimp-" + digest;
        var sourceRelative = Path.GetRelativePath(catalog.Root, source).Replace('\\', '/');
        var localSource = !Path.IsPathRooted(sourceRelative) && !sourceRelative.Split('/').Any(part => part is "." or "..");
        var importRoot = (localSource ? sourceRelative : Path.GetFileName(source)) + ".assets";
        var relative = importRoot + "/" + digest[..16];
        var folder = catalog.Resolve(relative);
        var manifestPath = BrutalForge.Runtime.Documents.AssetDocument.ResolvePath(Path.Combine(folder, "import.json"));
        if (File.Exists(manifestPath) && File.Exists(GameAssetCatalog.CatalogFilePath(folder)))
        {
            var cachedManifest = GameAssetCatalog.ReadDocument(manifestPath);
            if ((string?)cachedManifest.Property("fingerprint") == digest && cachedManifest.Children("file").All(e =>
                {
                    var target = catalog.Resolve(relative + "/" + (string)e.Property("path")!);
                    return File.Exists(target) && Hash(File.ReadAllBytes(target)) == (string?)e.Property("sha256");
                }))
            {
                catalog.ReloadImports();
                SourceModelCatalog.Register(catalog, source, Id("prefab"), digest);
                return new(Id("prefab"), folder, true, (int)cachedManifest.Property("meshes")!, (int)cachedManifest.Property("bones")!, (int)cachedManifest.Property("animations")!, cachedManifest.Children("warning").Select(e => e.Value).ToArray());
            }
            throw new InvalidDataException("The imported model cache is damaged: " + folder);
        }
        var materialIds = new string[scene.MaterialCount];
        var materialKeys = new string[scene.MaterialCount];
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < materialIds.Length; i++)
        {
            var name = string.IsNullOrWhiteSpace(scene.Materials[i].Name) ? "Material " + i : scene.Materials[i].Name;
            names.TryGetValue(name, out var ordinal); names[name] = ordinal + 1;
            materialKeys[i] = name + "#" + ordinal;
            materialIds[i] = WriteMaterial(scene.Materials[i], i, materialTextures[i]);
        }
        PreserveLegacyMaterialRemaps(catalog, sourceRelative, materialKeys);
        var root = Entity("root", Path.GetFileNameWithoutExtension(source), float4x4.CreateScale(options.Scale), float4x4.Identity);
        var collapseRoot = CanCollapseRoot(scene);
        if (collapseRoot)
        {
            var rootTransform = float4x4.Transpose(Native(scene.RootNode.Transform));
            for (var i = 0; i < scene.RootNode.ChildCount; i++)
                Walk(scene.RootNode.Children[i], root, "", float4x4.CreateScale(options.Scale), 0, rootTransform);
        }
        else
            Walk(scene.RootNode, root, "", float4x4.CreateScale(options.Scale), 0, float4x4.Identity);
        var meshIds = new string[scene.MeshCount];
        for (var i = 0; i < meshIds.Length; i++)
            meshIds[i] = WriteMesh(scene.Meshes[i], i);
        if (collapseRoot)
        {
            var children = root.Children("entity").ToArray();
            for (var i = 0; i < scene.RootNode.ChildCount; i++)
                Attach(scene.RootNode.Children[i], children[i], scene, meshIds, materialIds);
        }
        else
            Attach(scene.RootNode, root.Children("entity").Single(), scene, meshIds, materialIds);
        if (scene.AnimationCount == 0 && scene.Meshes.All(mesh => mesh.BoneCount == 0))
            PromoteMatchingRoot(root, Path.GetFileNameWithoutExtension(source));
        var clipCount = WriteAnimations(scene, root);
        var prefab = Add("prefab", Path.GetFileNameWithoutExtension(source), "Engine.GameObject", "model.prefab.json");
        Xml("model.prefab.json", new AssetNode("prefab", new AssetProperty("version", 1), root));
        var assets = new AssetNode("assets", new AssetProperty("version", 1), entries.Select(a => new AssetNode("asset", new AssetProperty("id", a.Id), new AssetProperty("name", a.Name), new AssetProperty("type", a.Type), new AssetProperty("path", relative + "/" + a.File), new AssetProperty("source", "Assimp/" + Path.GetFileName(source)))));
        for (var i = 0; i < materialIds.Length; i++)
        {
            var asset = assets.Children("asset").Single(node => (string?)node.Property("id") == materialIds[i]);
            asset.SetProperty("sourceModel", sourceRelative); asset.SetProperty("materialKey", materialKeys[i]);
        }
        var manifest = new AssetNode("import", new AssetProperty("version", Version), new AssetProperty("fingerprint", digest), new AssetProperty("source", source), new AssetProperty("meshes", meshIds.Length), new AssetProperty("bones", boneCount), new AssetProperty("animations", clipCount), warnings.Select(w => new AssetNode("warning", w)),
            files.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new AssetNode("file", new AssetProperty("path", p.Key), new AssetProperty("sha256", Hash(p.Value)))));
        var stage = catalog.Resolve(importRoot + "/.staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var file in files)
            {
                var destination = Path.Combine(stage, file.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllBytes(destination, file.Value);
            }
            BrutalForge.Runtime.Documents.AssetDocument.Save(Path.Combine(stage, "assets.json"), assets);
            BrutalForge.Runtime.Documents.AssetDocument.Save(Path.Combine(stage, "import.json"), manifest);
            Directory.Move(stage, folder);
        }
        finally
        {
            if (Directory.Exists(stage) && Path.GetFullPath(stage).StartsWith(catalog.Resolve(importRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(stage, true);
        }
        catalog.ReloadImports();
        SourceModelCatalog.Register(catalog, source, prefab, digest);
        return new(prefab, folder, false, meshIds.Length, boneCount, clipCount, warnings.ToArray());
    }
    private AssetNode Entity(string local, string name, float4x4 localMatrix, float4x4 parent)
    {
        if (!float4x4.Decompose(localMatrix, out float3 scale, out floatQuat rotation, out float3 position) || !float.IsFinite(position.LengthSquared()) || !float.IsFinite(scale.LengthSquared()))
            throw new InvalidDataException("Unsupported/singular model transform: " + name);
        return new("entity", new AssetProperty("id", Id(local)), new AssetProperty("name", name), new AssetProperty("active", true), new AssetProperty("activeInHierarchy", true),
            new AssetNode("transform", new AssetProperty("id", Id(local) + "-transform"), new AssetProperty("position", V(position)), new AssetProperty("rotation", V4(new(rotation.X, rotation.Y, rotation.Z, rotation.W))), new AssetProperty("scale", V(scale)), new AssetProperty("world", MatrixText(localMatrix * parent))));
    }
    private static bool CanCollapseRoot(Scene scene)
    {
        var root = scene.RootNode;
        if (root.MeshCount != 0 || root.ChildCount == 0)
            return false;
        if (scene.Meshes.SelectMany(mesh => mesh.Bones).Any(bone => bone.Name == root.Name))
            return false;
        return !scene.Animations.SelectMany(animation => animation.NodeAnimationChannels).Any(channel => channel.NodeName == root.Name);
    }
    private void Walk(Node node, AssetNode parent, string parentPath, float4x4 parentMatrix, int depth, float4x4 prefix)
    {
        if (depth > 256)
            throw new InvalidDataException("Model hierarchy exceeds 256 levels.");
        var original = node.Name;
        var name = original.Replace('/', '_');
        if (name.Length == 0)
            name = "Node";
        var stem = name;
        for (var suffix = 1; parent.Children("entity").Any(e => (string?)e.Property("name") == name); suffix++)
            name = stem + "_" + suffix;
        float4x4 local = float4x4.Transpose(Native(node.Transform)) * prefix;
        var entity = Entity("node-" + nodeSerial++, name, local, parentMatrix);
        parent.Add(entity);
        var path = parentPath.Length == 0 ? name : parentPath + "/" + name;
        (candidates.TryGetValue(original, out var alternatives) ? alternatives : candidates[original] = []).Add((entity, path));
        if (node.MeshCount > 0)
            meshNodes.Add((string)entity.Property("id")!);
        if (!nodes.TryAdd(original, (entity, path)))
            ambiguousNodes.Add(original);
        for (var i = 0; i < node.ChildCount; i++)
            Walk(node.Children[i], entity, path, local * parentMatrix, depth + 1, float4x4.Identity);
    }
    private (AssetNode Entity, string Path) ResolveNode(string name)
    {
        if (ambiguousNodes.Contains(name))
        {
            var bones = candidates[name].Where(n => !meshNodes.Contains((string)n.Entity.Property("id")!)).ToArray();
            if (bones.Length == 1)
                return bones[0];
            // FBX often gives the scene/armature wrapper the root bone's name.
            // The actual skeleton binding is the unique deepest matching node.
            var deepest = bones.OrderByDescending(n => n.Path.Count(c => c == '/')).ToArray();
            if (deepest.Length > 1 && deepest[0].Path.Count(c => c == '/') > deepest[1].Path.Count(c => c == '/'))
                return deepest[0];
            throw new InvalidDataException("Bone/animation node is ambiguous: " + name);
        }
        if (!nodes.TryGetValue(name, out var node))
            throw new InvalidDataException("Bone/animation node is missing: " + name);
        return node;
    }
    private (AssetNode Entity, string Path) ResolveBone(Bone bone) => boneBindings.TryGetValue(bone, out var node) ? node : boneBindings[bone] = ResolveNode(bone.Name);
    private static void PromoteMatchingRoot(AssetNode root, string name)
    {
        var matches = root.Children("entity").Where(entity => string.Equals((string?)entity.Property("name"), name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].Children("render").Any() == false)
            return;
        // A prefab needs one root object. Keep a wrapper when the source scene has
        // multiple roots, otherwise promoting the matching mesh reparents its siblings.
        if (root.Children("entity").Skip(1).Any())
        {
            root.SetProperty("name", name + " Model");
            return;
        }
        var primary = matches[0];
        var primaryWorld = GameAssetCatalog.Matrix((string?)primary.Child("transform")?.Property("world"));
        if (!float4x4.Invert(primaryWorld, out var inverse))
            return;
        foreach (var sibling in root.Children("entity").Where(entity => entity != primary).ToArray())
        {
            var siblingWorld = GameAssetCatalog.Matrix((string?)sibling.Child("transform")?.Property("world"));
            WriteLocalTransform(sibling.Child("transform")!, siblingWorld * inverse);
        }
        WriteLocalTransform(root.Child("transform")!, primaryWorld);
        root.Child("transform")!.SetProperty("world", MatrixText(primaryWorld));
        foreach (var child in primary.Children().Where(child => child.Name != "transform").ToArray())
        {
            child.Remove();
            root.Add(child);
        }
        primary.Remove();
    }
    private static void WriteLocalTransform(AssetNode transform, float4x4 matrix)
    {
        if (!float4x4.Decompose(matrix, out float3 scale, out floatQuat rotation, out float3 position))
            throw new InvalidDataException("A promoted model root has a singular transform.");
        transform.SetProperty("position", V(position));
        transform.SetProperty("rotation", V4(new(rotation.X, rotation.Y, rotation.Z, rotation.W)));
        transform.SetProperty("scale", V(scale));
    }
    private void Attach(Node node, AssetNode entity, Scene scene, string[] meshIds, string[] materials)
    {
        float4x4 world = GameAssetCatalog.Matrix((string?)entity.Child("transform")?.Property("world"));
        var children = entity.Children("entity").ToArray();
        for (var i = 0; i < node.MeshCount; i++)
        {
            var index = node.MeshIndices[i];
            var mesh = scene.Meshes[index];
            var render = new AssetNode("render", new AssetProperty("mesh", meshIds[index]), new AssetProperty("enabled", true), new AssetProperty("world", MatrixText(world)), new AssetNode("material", new AssetProperty("ref", materials[mesh.MaterialIndex])));
            if (mesh.BoneCount > 0)
                render.Add(new AssetNode("skin", Enumerable.Range(0, (int)mesh.BoneCount).Select(b => new AssetNode("bone", new AssetProperty("ref", (string)ResolveBone(mesh.Bones[b]).Entity.Child("transform")!.Property("id")!)))));
            entity.Add(render);
            if (options.StaticCollider && mesh.BoneCount == 0)
                entity.Add(new AssetNode("collider", new AssetProperty("type", "MeshCollider"), new AssetProperty("mesh", meshIds[index]), new AssetProperty("enabled", true), new AssetProperty("trigger", false), new AssetProperty("world", MatrixText(world))));
        }
        for (var i = 0; i < node.ChildCount; i++)
            Attach(node.Children[i], children[i], scene, meshIds, materials);
    }
    private string WriteMesh(Mesh mesh, int index)
    {
        if (mesh.VertexCount > 4_000_000 || mesh.BoneCount > 2048)
            throw new InvalidDataException("Model mesh exceeds native vertex/bone limits.");
        if (mesh.MeshAnimationAttachmentCount > 0)
            warnings.Add("Mesh " + index + ": morph targets are not imported yet.");
        var weights = new List<(int Bone, float Weight)>[mesh.VertexCount];
        for (var b = 0; b < mesh.BoneCount; b++)
        {
            var bone = mesh.Bones[b];
            ResolveBone(bone);
            for (var w = 0; w < bone.VertexWeightCount; w++)
            {
                var influence = bone.VertexWeights[w];
                if (influence.VertexID < 0 || influence.VertexID >= weights.Length || !float.IsFinite(influence.Weight) || influence.Weight < 0)
                    throw new InvalidDataException("Invalid model skin influence.");
                (weights[influence.VertexID] ??= []).Add((b, influence.Weight));
            }
        }
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory, Encoding.UTF8, true))
        {
            writer.Write("BGM1"u8);
            writer.Write((int)mesh.VertexCount);
            writer.Write(1);
            void Write(float3 v)
            {
                if (!float.IsFinite(v.LengthSquared()))
                    throw new InvalidDataException("Nonfinite imported vertex.");
                writer.Write(v.X);
                writer.Write(v.Y);
                writer.Write(v.Z);
            }
            for (var v = 0; v < mesh.VertexCount; v++)
            {
                Write(Native(mesh.Vertices[v]));
                Write(!mesh.HasNormals ? float3.UnitY : Native(mesh.Normals[v]));
                float3 uv = !mesh.HasTextureCoords(0) ? float3.Zero : Native(mesh.TextureCoordinateChannels[0][v]);
                writer.Write(uv.X);
                writer.Write(uv.Y);
                float4 color = !mesh.HasVertexColors(0) ? float4.One : Native(mesh.VertexColorChannels[0][v]);
                Write(new(color.X, color.Y, color.Z));
                writer.Write(-1f);
                writer.Write(-1f);
            }
            var triangles = new List<uint>();
            for (var f = 0; f < mesh.FaceCount; f++)
            {
                var face = mesh.Faces[f];
                if (face.IndexCount != 3)
                    continue;
                for (var j = 0; j < 3; j++)
                {
                    var vertex = face.Indices[j];
                    if (vertex < 0 || vertex >= mesh.VertexCount)
                        throw new InvalidDataException("Invalid model triangle index.");
                    triangles.Add((uint)vertex);
                }
            }
            if (triangles.Count == 0)
                throw new InvalidDataException("Imported mesh has no triangles.");
            writer.Write(0);
            writer.Write(triangles.Count);
            foreach (var i in triangles)
                writer.Write(i);
            writer.Write((int)mesh.BoneCount);
            boneCount += (int)mesh.BoneCount;
            for (var b = 0; b < mesh.BoneCount; b++)
            foreach (var value in MatrixText(float4x4.Transpose(Native(mesh.Bones[b].OffsetMatrix))).Split(' '))
                writer.Write(float.Parse(value, CultureInfo.InvariantCulture));
            writer.Write(mesh.BoneCount == 0 ? 0 : (int)mesh.VertexCount);
            if (mesh.BoneCount > 0)
            foreach (var influences in weights)
            {
                var top = (influences ?? []).OrderByDescending(w => w.Weight).Take(4).ToArray();
                var total = top.Sum(w => w.Weight);
                for (var w = 0; w < 4; w++)
                {
                    writer.Write(w < top.Length ? top[w].Bone : 0);
                    writer.Write(w < top.Length && total > 0 ? top[w].Weight / total : 0);
                }
            }
            writer.Write(0);
        }
        return AddBytes("mesh-" + index, mesh.Name, "Engine.Mesh", index + ".mesh", memory.ToArray());
    }
    private static IEnumerable<string> GltfBuffers(string path)
    {
        if (!Path.GetExtension(path).Equals(".gltf", StringComparison.OrdinalIgnoreCase))
            yield break;
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
        if (document.RootElement.TryGetProperty("buffers"u8, out var buffers))
        foreach (var buffer in buffers.EnumerateArray())
            if (buffer.TryGetProperty("uri"u8, out var uri) && uri.GetString() is { } value && !value.StartsWith("data:", StringComparison.Ordinal))
                yield return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, Uri.UnescapeDataString(value)));
    }
}
