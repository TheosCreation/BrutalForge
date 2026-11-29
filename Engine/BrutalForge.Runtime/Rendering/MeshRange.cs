namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// The changed part of a mesh whose topology is unchanged: a contiguous vertex range and the contiguous
/// index range that reads it. Lets editors re-upload only what a brush touched.
/// </summary>
public readonly record struct MeshRange(int FirstVertex, int VertexCount, int FirstIndex, int IndexCount);
