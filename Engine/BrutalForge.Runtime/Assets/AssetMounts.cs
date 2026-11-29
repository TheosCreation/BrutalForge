namespace BrutalForge.Runtime.Assets
{
    /// <summary>Asset Mounts.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.AssetMounts.html">Open in Script Reference</seealso>.</remarks>
    public sealed class AssetMounts : IDisposable
    {
        private readonly Dictionary<string, Func<byte[]>> files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> diffuseMaps = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MaterialBlend> blends = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> alphaCutoffs = new(StringComparer.OrdinalIgnoreCase);
        public void RegisterGameMaterials(IReadOnlyDictionary<string, GameMaterial> materials)
        {
            foreach (var (name, material) in materials)
            {
                if (material.Diffuse is { } texture)
                    diffuseMaps[Normalize(name)] = Normalize(texture);
                alphaCutoffs[Normalize(name)] = material.AlphaCutoff;
                blends[Normalize(name)] = material.Transparent ? MaterialBlend.Alpha : MaterialBlend.Opaque;
            }
        }
        public void Mount(string path)
        {
            if (!Directory.Exists(path))
                throw new DirectoryNotFoundException($"Game asset mount must be a directory: {path}");
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                var key = Normalize(Path.GetRelativePath(path, file));
                files[key] = () => File.ReadAllBytes(file);
            }
        }
        public MaterialBlend BlendFor(string material) => blends.GetValueOrDefault(Normalize(material));
        public void Mount(GameAssetCatalog catalog)
        {
            Mount(catalog.Root);
            foreach (var (key, path) in catalog.ExternalFiles)
                files[Normalize(key)] = () => File.ReadAllBytes(path);
        }
        public float AlphaCutoffFor(string material) => alphaCutoffs.GetValueOrDefault(Normalize(material), -1);
        public (string Path, byte[] Bytes)? Diffuse(string material)
        {
            material = Normalize(material);
            var candidates = new List<string>();
            if (diffuseMaps.TryGetValue(material, out var diffuse))
                candidates.Add(diffuse);
            candidates.Add(material);
            candidates.Add(material + "_d");
            foreach (var candidate in candidates)
            {
                var stem = Path.HasExtension(candidate) ? candidate[..^Path.GetExtension(candidate).Length] : candidate;
                foreach (var file in new[] { candidate, stem + ".tga", stem + ".png", stem + ".jpg", stem + ".dds", "dds/" + stem + ".dds" })
                    if (files.TryGetValue(file, out var read))
                        return (file, read());
            }
            return null;
        }
        private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
        public void Dispose()
        {
            files.Clear();
            diffuseMaps.Clear();
            blends.Clear();
            alphaCutoffs.Clear();
        }
    }

    /// <summary>Material Blend.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.MaterialBlend.html">Open in Script Reference</seealso>.</remarks>
    public enum MaterialBlend
    {
        Opaque, Alpha
    }
}
