using Brutal.Numerics;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Editor.Contracts;

public sealed record AssetPreviewImage(int Width, int Height, byte[] Pixels, bool FlipY = false);
// Optional renderer supplied by the project; the editor stays independent of game code.
public interface IAssetPreviewSource
{
    AssetPreviewImage? RenderAssetPreview(GameProject project, string path, string type, string? assetId, int size, int2 framebuffer);
    void InvalidateAssetPreviews()
    {
    }
    bool DrawUiAssetPreview(GameProject project, string path, float2 origin, float2 size) => false;
}

// Preparation runs on a bounded worker pool. Rendering is called on the GL thread.
public interface IPreparedAssetPreviewSource
{
    object? PrepareAssetPreview(GameProject project, string path, string type, string? assetId);
    AssetPreviewImage? RenderPreparedAssetPreview(GameProject project, object prepared, int size, int2 framebuffer);
}
