using System.Text.Json.Serialization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Assets;

/// <summary>A catalog asset loaded as its C# type. Identity is retained when references are saved.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.AssetObject.html">Open in Script Reference</seealso>.</remarks>
public abstract class AssetObject
{
    [JsonIgnore] public string Id { get; internal set; } = "";
    [JsonIgnore] public string Name { get; internal set; } = "";
}

/// <summary>A reusable prefab asset. Each instance has its own editable scene document.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.GameObject.html">Open in Script Reference</seealso>.</remarks>
public sealed class GameObject : AssetObject
{
    private readonly AssetNode document;
    internal GameObject(AssetNode document) => this.document = new(document);
    public SceneDocument Instantiate() => new(document);
    public AssetNode Instantiate(SceneDocument scene, AssetNode? parent = null, string? name = null)
        => scene.Instantiate(document.Child("entity") ?? throw new InvalidDataException("Prefab has no root entity."), parent, name);
    internal AssetNode ToDocument() => new(document);
}

/// <summary>A typed mesh asset. Geometry is loaded only when a consumer requests its data.</summary>
public sealed class MeshAsset : AssetObject
{
    private readonly string? path;
    private readonly EmbeddedAssetResource? embedded;
    [JsonIgnore] public string Path => path ?? embedded!.Path;
    internal MeshAsset(string path) => this.path = path;
    internal MeshAsset(EmbeddedAssetResource resource) => embedded = resource;
    internal byte[] ResourceBytes() => embedded?.Bytes ?? File.ReadAllBytes(path!);
    internal string ResourceExtension => embedded?.Extension ?? System.IO.Path.GetExtension(path!);
    public GameMesh Load() => GameMesh.Load(Path);
}

/// <summary>An audio clip asset ready for playback by an audio service.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.AudioClip.html">Open in Script Reference</seealso>.</remarks>
public sealed class AudioClip : AssetObject
{
    private readonly string? path;
    private readonly EmbeddedAssetResource? embedded;
    [JsonIgnore]
    public GameAsset Asset
    {
        get;
    }
    [JsonIgnore] public string Path => path ?? embedded!.Path;
    [JsonIgnore] public float Duration => Asset.Duration;
    [JsonIgnore] public float Volume => Asset.Volume;
    internal AudioClip(GameAsset asset, string path)
    {
        Asset = asset;
        this.path = path;
    }
    internal AudioClip(GameAsset asset, EmbeddedAssetResource resource)
    {
        Asset = asset;
        embedded = resource;
    }
    internal byte[] ResourceBytes() => embedded?.Bytes ?? File.ReadAllBytes(path!);
    internal string ResourceExtension => embedded?.Extension ?? System.IO.Path.GetExtension(path!);
}

/// <summary>An authored sprite asset, including its texture and geometry references.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.Sprite.html">Open in Script Reference</seealso>.</remarks>
public sealed class Sprite : CodeAsset
{
    public override string AssetType => "Engine.Sprite";

    [JsonSerialization] public string Texture = "";
    [JsonSerialization] public int RectX = 0;
    [JsonSerialization] public int RectY = 0;
    [JsonSerialization] public int Width = 1;
    [JsonSerialization] public int Height = 1;
    [JsonSerialization] public int TextureWidth = 1;
    [JsonSerialization] public int TextureHeight = 1;
    [JsonSerialization] public float PixelsPerUnit = 100;
    [JsonSerialization] public float2 Pivot = new(.5f, .5f);
    [JsonSerialization] public int BorderLeft = 0;
    [JsonSerialization] public int BorderRight = 0;
    [JsonSerialization] public int BorderTop = 0;
    [JsonSerialization] public int BorderBottom = 0;
    [JsonSerialization] public float2[] MeshPositions = [];
    [JsonSerialization] public float2[] MeshUvs = [];
    [JsonSerialization] public int[] MeshIndices = [];

    public float2 TextureSize => new(TextureWidth, TextureHeight);
    public float2 RectPosition => new(RectX, RectY);

    public (float2[] Positions, float2[] Uvs, uint[] Indices) GenerateGeometry()
    {
        if (MeshPositions.Length > 0 && MeshPositions.Length == MeshUvs.Length && MeshIndices.Length > 0
            && MeshIndices.All(index => index >= 0 && index < MeshPositions.Length))
            return (MeshPositions, MeshUvs, MeshIndices.Select(index => (uint)index).ToArray());
        var ppu = PixelsPerUnit <= 0 ? Math.Max(Width, Height) : PixelsPerUnit;
        if (ppu < 1)
            ppu = 1;
        var left = -Width * Pivot.X / ppu;
        var bottom = -Height * Pivot.Y / ppu;
        var right = left + Width / ppu;
        var top = bottom + Height / ppu;
        var positions = new float2[] { new(left, bottom), new(right, bottom), new(right, top), new(left, top) };
        var textureWidth = Math.Max(1, TextureWidth);
        var textureHeight = Math.Max(1, TextureHeight);
        var u0 = RectX / (float)textureWidth;
        var u1 = (RectX + Width) / (float)textureWidth;
        var v0 = 1 - (RectY + Height) / (float)textureHeight;
        var v1 = 1 - RectY / (float)textureHeight;
        var uvs = new float2[] { new(u0, v0), new(u1, v0), new(u1, v1), new(u0, v1) };
        var indices = new uint[] { 0, 1, 2, 0, 2, 3 };
        return (positions, uvs, indices);
    }
}

/// <summary>A shared controller asset that creates independent states when applied to an actor.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.StateController.html">Open in Script Reference</seealso>.</remarks>
public sealed class StateController : AssetObject
{
    private readonly GameAssetCatalog? assets;
    private readonly AssetNode? embedded;
    private readonly Func<string, Type, object?>? resolve;
    internal StateController(GameAssetCatalog assets) => this.assets = assets;
    internal StateController(AssetNode document, Func<string, Type, object?>? resolve)
    {
        embedded = new(document);
        this.resolve = resolve;
    }
    internal AssetNode ToDocument() => embedded == null ? GameAssetCatalog.ReadDocument(assets!.PathFor(Id)) : new(embedded);
    public void ApplyTo(StateMachines.ICodeStateController controller)
    {
        if (embedded == null)
        {
            StateMachines.CodeStateControllerAsset.Apply(controller, assets!, Id);
            return;
        }
        if (!StateMachines.CodeStateControllerAsset.IsAsset(embedded) || (int?)embedded.Property("version") != 1
            || (string?)embedded.Property("implementation") != controller.GetType().Name || embedded.Child("code-states") == null)
            throw new InvalidDataException("Invalid embedded controller definition for " + controller.GetType().Name + ".");
        StateMachines.CodeStateAuthoring.ApplyResolved(controller, embedded, resolve ?? ((id, type) => throw new InvalidDataException($"Embedded controller reference '{id}' requires a resolver for {type.Name}.")));
    }
}
