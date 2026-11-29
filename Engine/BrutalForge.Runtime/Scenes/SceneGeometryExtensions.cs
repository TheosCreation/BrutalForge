using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>A planar boundary supplied by a procedural geometry provider.</summary>
public sealed record ScenePolygon(float3[] Vertices, float3 PlaneNormal, float PlaneD);
public readonly record struct SceneTriangle(float3 A, float3 B, float3 C, float3 Normal);
public interface ISceneBoundary
{
    IReadOnlyList<ScenePolygon> Polygons { get; }
    IEnumerable<SceneTriangle> Triangulate();
}
public sealed record SceneGeometryPart(string MaterialId, bool Collider, ISceneBoundary Solid);
/// <summary>Scene contributions from an optional runtime plugin.</summary>
public interface ISceneGeometryProvider
{
    string Id { get; }
    bool Supports(AssetNode component);
    SceneGeometryPart[] GetParts(SceneDocument scene);
    void Append(SceneGeometry scene, AssetNode document, GameAssetCatalog? catalog);
    void TransferCache(AssetNode source, AssetNode target);
    IEnumerable<AcousticTriangle> AcousticGeometry(SceneDocument scene, GameAssetCatalog? catalog, IReadOnlyDictionary<string,int> materials);
    Func<AssetNode,IEnumerable<SceneTriangle>> PreparePicking(AssetNode scene);
    (float3 Min,float3 Max)? Bounds(AssetNode component);
    bool CreateObject(string kind, SceneDocument scene, AssetNode entity) => false;
    /// <summary>Discards geometry cached for <paramref name="root"/> so the next query rebuilds it, e.g. after an editor moves a contributing object.</summary>
    void ClearCache(AssetNode root) { }
}
public static class SceneGeometryExtensions
{
    private static readonly List<ISceneGeometryProvider> providers = [];
    public static IReadOnlyList<ISceneGeometryProvider> Providers => providers;
    public static void Register(ISceneGeometryProvider provider)
    {
        if (providers.Any(p => p.Id == provider.Id)) return;
        providers.Add(provider);
    }
    public static bool Supports(AssetNode component) => providers.Any(p => p.Supports(component));
    public static SceneGeometryPart[] GetParts(SceneDocument scene) => providers.SelectMany(p => p.GetParts(scene)).ToArray();
    public static void Append(SceneGeometry scene, AssetNode document, GameAssetCatalog? catalog)
    { foreach (var provider in providers) provider.Append(scene,document,catalog); }
    public static void TransferCache(AssetNode source, AssetNode target)
    { foreach (var provider in providers) provider.TransferCache(source,target); }
    public static bool CreateObject(string kind, SceneDocument scene, AssetNode entity) => providers.Any(p => p.CreateObject(kind,scene,entity));
    public static void ClearCache(AssetNode root)
    { foreach (var provider in providers) provider.ClearCache(root); }
}
