using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrutalForge.Runtime.Documents;
using Google.FlatBuffers;
using Bin = BrutalForge.Runtime.Documents.Binary;

namespace BrutalForge.Runtime.Documents;

/// <summary>Asset Document.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Documents.AssetDocument.html">Open in Script Reference</seealso>.</remarks>
public static class AssetDocument
{
    // Keep private snapshots for source and compiled reads. Content hashes also detect
    // edits that preserve file timestamps. Bound retained records across scene switches.
    private sealed record CachedDocument(AssetNode Node, string Hash, int Records, LinkedListNode<string> Position);
    private static readonly Dictionary<string, CachedDocument> DocumentCache = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static readonly LinkedList<string> CacheOrder = [];
    private static readonly object CacheLock = new();
    private static int cachedRecords;
    private const int MaxCachedRecords = 100_000;
    public static string CompilerVersion { get; } = CompilerIdentity();
    private static string CompilerIdentity()
    {
        using var schema = typeof(AssetDocument).Assembly.GetManifestResourceStream("BrutalForge.Runtime.Documents.Schemas.asset.fbs") ?? throw new InvalidOperationException("The asset schema is missing.");
        return "asset-v1.cooker-3.json-nodes.flatbuffers-25.2.10." + Convert.ToHexString(SHA256.HashData(schema));
    }
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 256, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    public static bool IsSource(string path) => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    public static bool IsNativeJson(byte[] bytes)
    {
        var payload = bytes.AsSpan();
        if (payload.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            payload = payload[3..];
        var reader = new Utf8JsonReader(payload);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            return false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                return false;
            var format = reader.ValueTextEquals("format"u8);
            if (!reader.Read())
                return false;
            if (format)
                return reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("brutalforge.asset"u8);
            reader.Skip();
        }
        return false;
    }
    public static string ResolvePath(string path)
    {
        path = Path.GetFullPath(path);
        if (File.Exists(path))
            return path;
        if (File.Exists(path + ".bfbin"))
            return path + ".bfbin";
        return path;
    }
    public static AssetNode Read(string path)
    {
        path = ResolvePath(path);
        var fullPath = Path.GetFullPath(path);
        CachedDocument? existing;
        lock (CacheLock)
            DocumentCache.TryGetValue(fullPath, out existing);
        AssetNode? snapshot = null;
        string hash;
        byte[] bytes = [];
        using (var stream = File.OpenRead(fullPath))
        {
            if (stream.Length > 512 * 1024 * 1024)
                throw new InvalidDataException("Asset exceeds the size limit.");
            if (existing == null)
            {
                bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                hash = Convert.ToHexString(SHA256.HashData(bytes));
            }
            else
            {
                hash = Convert.ToHexString(SHA256.HashData(stream));
                lock (CacheLock)
                if (DocumentCache.TryGetValue(fullPath, out var cached) && cached.Hash == hash)
                {
                    CacheOrder.Remove(cached.Position);
                    CacheOrder.AddLast(cached.Position);
                    snapshot = cached.Node;
                }
                if (snapshot == null)
                {
                    stream.Position = 0;
                    bytes = new byte[(int)stream.Length];
                    stream.ReadExactly(bytes);
                }
            }
        }
        if (snapshot != null)
            return new AssetNode(snapshot);
        var document = ReadUncached(path, bytes, hash);
        var records = document.DescendantsAndSelf().Count();
        if (records > MaxCachedRecords)
            return document;
        lock (CacheLock)
        {
            if (DocumentCache.Remove(fullPath, out var previous))
            {
                cachedRecords -= previous.Records;
                CacheOrder.Remove(previous.Position);
            }
            while (cachedRecords + records > MaxCachedRecords && CacheOrder.First is { } oldest)
            {
                cachedRecords -= DocumentCache[oldest.Value].Records;
                DocumentCache.Remove(oldest.Value);
                CacheOrder.RemoveFirst();
            }
            DocumentCache.Add(fullPath, new(document, hash, records, CacheOrder.AddLast(fullPath)));
            cachedRecords += records;
        }
        return new AssetNode(document);
    }
    private static AssetNode ReadUncached(string path, byte[] bytes, string hash)
    {
        if (path.EndsWith(".bfbin", StringComparison.OrdinalIgnoreCase))
            return ReadBinary(bytes, null);
        var cache = CachePath(path);
        if (File.Exists(cache))
            try
            {
                return ReadBinary(File.ReadAllBytes(cache), hash);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException or UnauthorizedAccessException)
            {
            }
        var xml = ParseJson(bytes);
        try
        {
            AtomicWrite(cache, Compile(xml, hash));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* A read-only source checkout can still be edited in memory. */ }
        return xml;
    }
    public static AssetNode ParseJson(byte[] bytes)
    {
        var payload = bytes.AsSpan();
        if (payload.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            payload = payload[3..];
        try
        {
            using var json = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = 256 });
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("format"u8, out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != "brutalforge.asset")
                throw new InvalidDataException("This JSON file is not a BrutalForge asset.");
            FlatAsset.CheckDuplicateProperties(json.RootElement);
            return (json.RootElement.Deserialize<FlatAsset>(JsonOptions) ?? throw new InvalidDataException("Empty asset source.")).ToNode();
        }
        catch (JsonException error) { throw new InvalidDataException("Malformed JSON asset: " + error.Message, error); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NullReferenceException) { throw new InvalidDataException("Invalid asset source structure: " + error.Message, error); }
    }
    public static byte[] Serialize(AssetNode xml) => Serialize(xml, null);
    public static byte[] Serialize(AssetNode xml, byte[]? previousSource)
    {
        var model = FlatAsset.FromNode(xml);
        if (previousSource != null && IsNativeJson(previousSource))
        {
            // The previous file only supplies ordering; deserializing it validates it without a second full parse into nodes.
            var previousBytes = previousSource.AsSpan();
            if (previousBytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
                previousBytes = previousBytes[3..];
            FlatAsset previous;
            try { previous = JsonSerializer.Deserialize<FlatAsset>(previousBytes, JsonOptions) ?? throw new InvalidDataException("Empty asset source."); }
            catch (JsonException error) { throw new InvalidDataException("Malformed JSON asset: " + error.Message, error); }
            model.PreserveOrder(previous);
        }
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(model, JsonOptions) + "\n");
    }
    public static void Save(string path, AssetNode xml)
    {
        path = Path.GetFullPath(path);
        if (path.EndsWith(".bfbin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Compiled assets are read-only. Edit the JSON source instead.");
        var old = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var bytes = Serialize(xml, old);
        _ = ParseJson(bytes);
        AtomicWrite(path, bytes);
        try
        {
            AtomicWrite(CachePath(path), Compile(xml, Convert.ToHexString(SHA256.HashData(bytes))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string CachePath(string path)
    {
        path = Path.GetFullPath(path);
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        var root = directory.FullName;
        for (var current = directory; current != null; current = current.Parent)
        if (File.Exists(Path.Combine(current.FullName, "game.project.json")) || File.Exists(Path.Combine(current.FullName, "game.project.json")))
        {
            root = current.FullName;
            break;
        }
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path)));
        return Path.Combine(EnginePaths.CacheDirectory(root), "assets", key + ".bfbin");
    }
    public static byte[] Compile(AssetNode root, string sourceHash)
    {
        var nodes = root.DescendantsAndSelf().ToArray();
        var indices = nodes.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);
        var builder = new FlatBufferBuilder(4096);
        var offsets = new Offset<Bin.Element>[nodes.Length];
        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            var attrs = node.Properties().OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => Bin.Attribute.CreateAttribute(builder, builder.CreateSharedString(a.Name), builder.CreateSharedString(a.Value))).ToArray();
            var attributes = Bin.Element.CreateAttributesVector(builder, attrs);
            var name = builder.CreateSharedString(node.Name);
            var value = node.HasChildren || node.Value.Length == 0 ? default : builder.CreateSharedString(node.Value);
            offsets[i] = Bin.Element.CreateElement(builder, name, node.Parent != null && indices.TryGetValue(node.Parent, out var parent) ? parent : -1, attributes, value);
        }
        var elements = Bin.Asset.CreateElementsVector(builder, offsets);
        var hash = builder.CreateString(sourceHash);
        var compiler = builder.CreateString(CompilerVersion);
        var asset = Bin.Asset.CreateAsset(builder, 1, hash, compiler, elements);
        Bin.Asset.FinishAssetBuffer(builder, asset);
        return builder.SizedByteArray();
    }
    public static AssetNode ReadBinary(byte[] bytes, string? expectedHash)
    {
        return new AssetBinaryReader(bytes).Read(expectedHash);
    }
    internal static void AtomicWrite(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
