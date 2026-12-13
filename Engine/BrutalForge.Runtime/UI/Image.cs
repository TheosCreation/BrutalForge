using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A sprite image with authored tint, model value binding, and aspect preservation.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.UI.Image.html">Open in Script Reference</seealso>.</remarks>
public sealed class Image : UiComponent
{
    [JsonSerialization(Name = "sprite")]
    public Sprite? Sprite = null;
    [JsonSerialization]
    public Color Color = Color.White;
    [JsonSerialization]
    public string Binding = "";
    /// <summary>Model value holding a <see cref="BrutalForge.Runtime.Color"/> that replaces <see cref="Color"/>, such as a
    /// grey tint for something not unlocked yet. Empty uses <see cref="Color"/>.</summary>
    [JsonSerialization]
    public string ColorBinding = "";
    /// <summary>Model value holding a bool; true draws the image desaturated, such as an item not collected yet.
    /// Empty draws it in color.</summary>
    [JsonSerialization]
    public string GrayscaleBinding = "";
    [JsonSerialization]
    public bool PreserveAspect = false;

    /// <summary>Model key containing a local image path, such as a downloaded thumbnail.</summary>
    [JsonSerialization]
    public string FileBinding = "";

    public override void Draw(UiDrawContext context)
    {
        if (FileBinding.Length > 0)
        {
            if (context.Model.Get(FileBinding) is string path && path.Length > 0 && (context.Canvas.FileImageLoaded(path) || File.Exists(path)))
                try { context.Canvas.FileImage(path, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height); }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException) { }
            return;
        }
        var color = ColorBinding.Length > 0 && context.Model.Get(ColorBinding) is BrutalForge.Runtime.Color boundColor ? boundColor : Color;
        var grayscale = GrayscaleBinding.Length > 0 && context.Model.Get(GrayscaleBinding) is true;
        var tint = context.ParentHighlighted ? Canvas.ButtonHighlightColor : UiDrawHelpers.Tint(color, context.Opacity);
        if (Binding.Length > 0 && context.Model.Get(Binding) is { } bound)
        {
            if (bound is Sprite boundSprite)
                context.Canvas.Image(boundSprite, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, tint, PreserveAspect, grayscale);
            else if (bound is string spriteId && spriteId.Length > 0)
                context.Canvas.Image(spriteId, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, tint, PreserveAspect, grayscale);
            return;
        }
        if (Sprite != null)
        {
            context.Canvas.Image(Sprite, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, tint, PreserveAspect, grayscale);
            return;
        }
        var legacyId = UiDrawHelpers.Value(context.Component, "m_Sprite", UiDrawHelpers.Value(context.Component, "sprite"));
        if (legacyId.Length > 0)
            context.Canvas.Image(legacyId, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, tint, PreserveAspect, grayscale);
    }
}
