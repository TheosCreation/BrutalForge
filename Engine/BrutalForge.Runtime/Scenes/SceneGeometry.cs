using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Physics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Scene Geometry.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.SceneGeometry.html">Open in Script Reference</seealso>.</remarks>
public class SceneGeometry
{
    public string Name { get; set; } = "";
    public AssetNode? GameData
    {
        get; init;
    }
    public GameAssetCatalog? GameAssets
    {
        get; init;
    }
    public Dictionary<string, GameMaterial> Materials { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<CollisionTriangle>> EntityCollision { get; } = [];
    public HashSet<string> HiddenEntities { get; } = [];
    public bool BakedLighting
    {
        get; set;
    }
    public LightmapAtlas? Lightmaps
    {
        get; set;
    }
    /// <summary>The last <see cref="StaticLighting.Bake"/> of this scene, until <see cref="StaticLighting.Save"/> writes it.</summary>
    internal StaticLighting.BakeData? LightingBake
    {
        get; set;
    }
    public List<MapSurface> Surfaces { get; } = [];
    private (int Count, bool Value) legacyLightmaps = (-1, false);
    /// <summary>
    /// Lightmaps that light every surface (imported levels' own lightmaps), rather than a <see cref="StaticLighting"/> bake
    /// that marks the surfaces it covers (<see cref="MapSurface.BakedLight"/>).
    /// </summary>
    internal bool LegacyBakedLighting
    {
        get
        {
            if (!BakedLighting)
                return false;
            if (legacyLightmaps.Count != Surfaces.Count)
                legacyLightmaps = (Surfaces.Count, !Surfaces.Exists(surface => surface.BakedLight));
            return legacyLightmaps.Value;
        }
    }
    /// <summary>Whether <paramref name="surface"/> is lit by this scene's lightmaps.</summary>
    internal bool LightmapLit(MapSurface surface) => BakedLighting && (surface.BakedLight || LegacyBakedLighting);
    public List<CollisionTriangle> Collision { get; } = [];
    /// <summary>Range of static collision emitted by the combined brush geometry.</summary>
    public (int Start, int Count)? BrushCollision { get; set; }
    internal bool ReplaceableBrushPreview { get; set; }
    public List<DynamicColliderGeometry> DynamicColliders { get; } = [];
    public List<(string Entity, string? Owner, CollisionTriangle Triangle)> CollisionOrigins { get; } = [];
    public List<string> Warnings { get; } = [];
    public float3 Spawn { get; set; } = new(0, 1, 7);
    public float SpawnYaw
    {
        get; set;
    }
    public float3 Min { get; set; } = new(float.MaxValue);
    public float3 Max { get; set; } = new(float.MinValue);
    public virtual IEnumerable<MapSurface> AllSurfaces => Surfaces;
    /// <summary>Skinned parts an editor preview poses, by surface index.</summary>
    internal Dictionary<int, Rendering.GameModel.SkinPart> PreviewSkinParts { get; } = [];
    /// <summary>The scene file it was loaded from, when it came from one.</summary>
    public string? SourcePath
    {
        get; init;
    }
    /// <summary>Where its entities are now and which are shown, once the scene is running.</summary>
    public SceneRuntimeState? RuntimeState
    {
        get; set;
    }
}

public sealed record DynamicColliderGeometry(string Owner, string Entity, CollisionTriangle[] Triangles);
