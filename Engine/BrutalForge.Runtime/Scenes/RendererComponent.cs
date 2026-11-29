using Brutal.Numerics;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

/// <summary>The renderer implementation selected for an authored scene object.</summary>
public enum RendererKind
{
    Mesh, SkinnedMesh, Sprite, Line, Trail, Particle
}
/// <summary>How a mesh contributes to shadow rendering.</summary>
public enum RendererShadowCasting
{
    Off, On, TwoSided, ShadowsOnly
}
/// <summary>How a line or trail distributes its material texture.</summary>
public enum RendererTextureMode
{
    Stretch, Tile, DistributePerSegment, RepeatPerSegment
}
/// <summary>The native particle presentation mode.</summary>
public enum ParticleRenderMode
{
    Billboard, StretchedBillboard, HorizontalBillboard, VerticalBillboard, Mesh, None
}
/// <summary>How a sprite fills its authored size.</summary>
public enum SpriteDrawMode
{
    Simple, Sliced, Tiled
}

/// <summary>Editable renderer settings. Portable render records are derived from these values.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.RendererComponent.html">Open in Script Reference</seealso>.</remarks>
public sealed partial class RendererComponent : ComponentDocument
{
    [JsonSerialization(Name = "RendererType")]
    public RendererKind RendererType = RendererKind.Mesh;
    [JsonSerialization(Name = "m_Materials")]
    public Material?[] Materials = [null];
    [JsonSerialization(Name = "m_Mesh")]
    public MeshAsset? Mesh = null;
    [JsonSerialization(Name = "m_CastShadows")]
    public RendererShadowCasting CastShadows = RendererShadowCasting.On;
    [JsonSerialization(Name = "m_ReceiveShadows")]
    public bool ReceiveShadows = true;
    [JsonSerialization(Name = "m_RootBone", Reference = true)]
    public string RootBone = "";
    [JsonSerialization(Name = "m_Bones", Reference = true)]
    public string[] Bones = [];
    [JsonSerialization(Name = "m_BlendShapeWeights")]
    public float[] BlendShapeWeights = [];
    [JsonSerialization(Name = "m_UpdateWhenOffscreen")]
    public bool UpdateWhenOffscreen = false;
    [JsonSerialization(Name = "m_Sprite")]
    public Sprite? Sprite = null;
    [JsonSerialization(Name = "m_Color")]
    public Color Color = Color.White;
    [JsonSerialization(Name = "m_FlipX")]
    public bool FlipX = false;
    [JsonSerialization(Name = "m_FlipY")]
    public bool FlipY = false;
    [JsonSerialization(Name = "m_SortingOrder")]
    public int SortingOrder = 0;
    [JsonSerialization(Name = "m_SortingLayerID")]
    public int SortingLayerId = 0;
    [JsonSerialization(Name = "m_DrawMode")]
    public SpriteDrawMode DrawMode = SpriteDrawMode.Simple;
    [JsonSerialization(Name = "m_Size")]
    public float2 Size = new(1);
    [JsonSerialization(Name = "m_Positions")]
    public float3[] Positions = [new(0), new(0, 0, 1)];
    [JsonSerialization(Name = "m_UseWorldSpace")]
    public bool UseWorldSpace = true;
    [JsonSerialization(Name = "m_Loop")]
    public bool Loop = false;
    [JsonSerialization(Name = "m_Parameters.widthMultiplier")]
    public float WidthMultiplier = 1;
    [JsonSerialization(Name = "m_Parameters.textureMode")]
    public RendererTextureMode TextureMode = RendererTextureMode.Stretch;
    [JsonSerialization(Name = "m_Time")]
    public float Time = 1;
    [JsonSerialization(Name = "m_MinVertexDistance")]
    public float MinVertexDistance = .1f;
    [JsonSerialization(Name = "m_Emitting")]
    public bool Emitting = true;
    [JsonSerialization(Name = "m_Autodestruct")]
    public bool Autodestruct = false;
    [JsonSerialization(Name = "m_RenderMode")]
    public ParticleRenderMode RenderMode = ParticleRenderMode.Billboard;
    [JsonSerialization(Name = "m_MinParticleSize")]
    public float MinParticleSize = 0;
    [JsonSerialization(Name = "m_MaxParticleSize")]
    public float MaxParticleSize = .5f;
    [JsonSerialization(Name = "m_SortingFudge")]
    public float SortingFudge = 0;
    [JsonSerialization(Name = "m_CameraVelocityScale")]
    public float CameraVelocityScale = 0;
}
