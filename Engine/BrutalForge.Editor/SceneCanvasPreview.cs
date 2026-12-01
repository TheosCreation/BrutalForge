using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.UI;

namespace BrutalForge.Editor;

// The Scene view's 2D mode draws the scene's canvases (images, panels, text and widgets) with the runtime UI renderer,
// so any game's 2D content is visible without running it or shipping a game-specific preview.
public sealed partial class EditorApp
{
    private Canvas? canvasPreview;
    private DateTime canvasPreviewCatalogTime;
    private bool canvasPreviewFailed;
    private string? canvasPreviewError;
    private readonly CanvasViewState canvasPreviewState = new();
    private readonly UiModel canvasPreviewModel = new() { Preview = true };

    /// <summary>Draws the edited scene's canvases into <paramref name="origin"/>/<paramref name="size"/>; false when it cannot.</summary>
    private bool DrawCanvasPreview(float2 origin, float2 size, double seconds)
    {
        // Recreate the canvas when the asset catalog changes, so new sprites and textures resolve.
        var catalogTime = File.GetLastWriteTimeUtc(GameAssetCatalog.CatalogFilePath(project.AssetRoot));
        if (canvasPreview == null || catalogTime != canvasPreviewCatalogTime)
        {
            DisposeCanvasPreview();
            canvasPreviewCatalogTime = catalogTime;
            canvasPreviewFailed = false;
            try
            {
                canvasPreview = new Canvas(GameAssetCatalog.ForProject(project));
                canvasPreview.InitializePreview(hasPreviewFont ? previewFont : ImGui.GetFont());
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
            {
                DisposeCanvasPreview();
                canvasPreviewFailed = true;
                AddConsoleMessage("The 2D view cannot load the project's assets: " + error.Message, ConsoleSeverity.Warning);
            }
        }
        if (canvasPreview == null || canvasPreviewFailed)
            return false;
        canvasPreview.SetViewport(origin, size);
        canvasPreview.PresentationTime = seconds;
        try
        {
            canvasPreview.DrawTree(document.Scene.Root, canvasPreviewModel, canvasPreviewState, interactive: false, expandCanvasToScreen: false);
            canvasPreviewError = null;
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            // Retried every frame, so fixing the scene recovers; each distinct failure is reported once.
            if (error.Message != canvasPreviewError)
                AddConsoleMessage("The 2D view cannot draw this scene's canvas: " + error.Message, ConsoleSeverity.Warning);
            canvasPreviewError = error.Message;
            return false;
        }
    }

    private void DisposeCanvasPreview()
    {
        canvasPreview?.Dispose();
        canvasPreview = null;
    }
}
