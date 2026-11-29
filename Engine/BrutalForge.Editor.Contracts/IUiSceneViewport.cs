using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace BrutalForge.Editor.Contracts;

// Optional project presentation for editable UI. The player owns its rendering;
// the editor adds selection and anchor handles over the same presentation.
public interface IUiSceneViewport
{
    bool HasUiPreview
    {
        get;
    }
    void ConfigureUi(ImFontPtr font);
    uint RenderUiBackground(int width, int height, int2 framebuffer, double seconds);
    void DrawUi(AssetNode layout, float2 origin, float2 size, double seconds);
    bool IsUiScrollHovered(float2 position, bool scrollbarOnly = false) => false;
    float2 UiPreviewScrollOffset(AssetNode entity) => float2.Zero;
    bool IsUiPreviewPointVisible(AssetNode entity, float2 position) => true;
}
