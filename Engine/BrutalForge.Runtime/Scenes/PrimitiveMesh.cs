using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Editable box geometry. Shared material assets own appearance and vertex occlusion settings.</summary>
public sealed class PrimitiveMesh : ComponentDocument
{
    [JsonSerialization(Name = "material")]
    public Material? Material = null;
    [JsonSerialization(Name = "solid")]
    public bool Solid = true;
}
