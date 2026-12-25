using System.Globalization;
using System.Text;
using Brutal.Numerics;
using Brutal.ImGuiApi;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Accessibility;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Input;
using BrutalForge.Runtime.Navigation;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.UI;

/// <summary>Determines whether a canvas keeps its reference dimensions or expands to the viewport.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.UI.CanvasScreenFit.html">Open in Script Reference</seealso>.</remarks>
public enum CanvasScreenFit
{
    Fit, Expand
}

/// <summary>The authored scene canvas, its drawing backend, and generic UI component tree renderer.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.UI.Canvas.html">Open in Script Reference</seealso>.</remarks>
public sealed class Canvas : UiComponent, IDisposable
{
    [JsonSerialization]
    public float2 ReferenceResolution = new(1920, 1080);
    [JsonSerialization]
    public CanvasScreenFit ScreenFit = CanvasScreenFit.Fit;
    private GameAssetCatalog assets = null!;
    private GameLocalization localization = null!;
    private readonly Dictionary<string, (uint Texture, int Width, int Height)> images = [];
    /// <summary>
    /// Asset paths already resolved to files (<see cref="GameAssetCatalog.Resolve"/> checks the disk on every call, and
    /// images are drawn every frame). Cleared when the canvas is given another catalog.
    /// </summary>
    private readonly Dictionary<string, string> resolvedPaths = new(StringComparer.Ordinal);
    private GameAssetCatalog? resolvedPathsCatalog;
    private string ResolvedPath(string relative)
    {
        if (!ReferenceEquals(resolvedPathsCatalog, assets))
        {
            resolvedPaths.Clear();
            resolvedPathsCatalog = assets;
        }
        if (!resolvedPaths.TryGetValue(relative, out var path))
            resolvedPaths.Add(relative, path = assets.Resolve(relative));
        return path;
    }
    private string ResolvedAssetPath(string id)
    {
        if (!ReferenceEquals(resolvedPathsCatalog, assets))
        {
            resolvedPaths.Clear();
            resolvedPathsCatalog = assets;
        }
        var key = "id:" + id;
        if (!resolvedPaths.TryGetValue(key, out var path))
            resolvedPaths.Add(key, path = assets.PathFor(id));
        return path;
    }
    private readonly Dictionary<ulong, (uint Texture, byte[] Pixels)> avatars = [];
    private readonly Dictionary<string, ImInputString> inputBuffers = [];
    private readonly Dictionary<(string, float), float> widths = [];
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetNode, CachedUi> uiComponents = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetNode, CachedRect> rectTransforms = new();
    private sealed class CachedRect
    {
        internal RectTransform? Value;
        internal CachedRect(AssetNode node) => node.Changed += (_, _) => Value = null;
    }
    private RectTransform CachedRectTransform(AssetNode node)
    {
        var cached = rectTransforms.GetValue(node, static key => new CachedRect(key));
        return cached.Value ??= RectTransform.From(node);
    }
    private sealed class CachedUi
    {
        internal UiComponent? Component;
        internal GameAssetCatalog? Assets;
        internal CanvasViewState? ViewState;
        internal readonly UiDrawContext Context = new();
        internal CachedUi(AssetNode node)
        {
            node.Changed += (_, _) => Component = null;
            Context.RegisterScrollbar = (target, rect) => ViewState!.ScrollbarRects[target] = rect;
            Context.ReadScrollState = target => { var range = ViewState!.ScrollRanges.GetValueOrDefault(target, (View: Context.Rect.Height, Content: Context.Rect.Height)); return (range.View, range.Content, ViewState.Scroll.GetValueOrDefault(target)); };
            Context.WriteScroll = (target, offset) => ViewState!.Scroll[target] = offset;
        }
    }
    private UiComponent CachedUiComponent(Type type, AssetNode node)
    {
        var cached = uiComponents.GetValue(node, static key => new CachedUi(key));
        if (cached.Component == null || cached.Component.GetType() != type || !ReferenceEquals(cached.Assets, assets))
        {
            cached.Component = (UiComponent)ComponentDocument.Load(type, node, Assets, null, allowMissingAssetReferences: true);
            cached.Assets = assets;
        }
        return cached.Component;
    }
    private readonly TextShader textShader = new();
    private readonly Dictionary<string, string> shortComponentNames = new(StringComparer.Ordinal);
    private readonly ScanlineShader scanlineShader = new();
    private InputSprites? inputSprites;
    private float2? viewportOrigin, viewportSize;
    private CanvasSettings canvasSettings = new(new float2(1920, 1080), false);
    private float3x2 visual = float3x2.Identity;
    private string? transformedPressed;
    // True while a drag is scrolling a scroll view (and on its release frame), so the drag never clicks the button under it.
    private bool suppressClicks;
    private readonly ButtonHoverTracker buttonHoverTracker = new();
    public static readonly ImColor8 ButtonHighlightColor = new(140, 215, 255);
    private static int widgetScopeFrame = -1;
    private static int nextWidgetTreeScope;
    private bool initialized;
    private bool cjkFallbackMerged;
    private readonly HashSet<string> scriptFallbacksMerged = new(StringComparer.OrdinalIgnoreCase);
    [JsonSerialization]
    public bool AutoDraw = true;
    public Action? DrawCallback
    {
        get; set;
    }
    public Canvas()
    {
        TryRegister();
    }
    public Canvas(GameAssetCatalog assets) => Configure(assets);
    internal Canvas(GameAssetCatalog assets, bool initializeImmediately)
    {
        this.assets = assets;
        localization = new(assets);
        TryRegister();
        if (initializeImmediately)
            Initialize();
    }
    public void Configure(GameAssetCatalog assets)
    {
        this.assets = assets;
        localization = new(assets);
        TryRegister();
        Initialize();
    }
    private void TryRegister()
    {
        try
        {
            UiCanvasRenderer.Register(this, DrawCanvas);
        }
        catch { }
    }
    public void EnsureInitialized()
    {
        if (!initialized && assets != null)
            Initialize();
    }
    internal GameAssetCatalog Assets => assets ?? throw new InvalidOperationException("Canvas has no asset catalog.");
    public bool PointerOverButton
    {
        get; private set;
    }
    public void BeginInteractionFrame()
    {
        PointerOverButton = false;
        buttonHoverTracker.BeginFrame(ImGui.GetFrameCount());
    }
    public void Transformed(float3x2 matrix, Action draw)
    {
        float3x2 previous = visual;
        visual = matrix;
        var first = DrawList.VtxBuffer.Count;
        try
        {
            draw();
        }
        finally { UiDrawTransform.Apply(DrawList, first, UiDrawTransform.ScreenMatrix(matrix, Offset, Scale)); visual = previous; }
    }
    public double? PresentationTime
    {
        get => textShader.PresentationTime; set => textShader.PresentationTime = value;
    }
    /// <summary>Which device's button prompts rich text shows. <see cref="InputFamily.Touch"/> shows none.</summary>
    public InputFamily InputFamily
    {
        get; set;
    }
    public ImFontPtr Font
    {
        get; private set;
    }
    public GameLocalization Localization => localization;
    /// <summary>Translates English source text into the selected language; text passes through unchanged without localization.</summary>
    public string Translate(string text) => localization?.Translate(text) ?? text;

    /// <summary>Text for <see cref="Narrator"/>: the translation in reading order (displayed right-to-left text is drawn reversed).</summary>
    public string SpeechText(string text) => localization?.SpeechText(text) ?? text;

    private string? narratedSelectable;
    private string? narratedValue;
    // Reads a focused toggle, slider, dropdown or text field: its row label once, then its value whenever it changes.
    private void NarrateSelectable(string id, UiComponent ui, UiDrawContext context, AssetNode entity)
    {
        if (!Narrator.Enabled)
            return;
        var value = ui.Narration(context) ?? "";
        if (id == narratedSelectable)
        {
            if (value != narratedValue)
                Narrator.Speak(value);
            narratedValue = value;
            return;
        }
        narratedSelectable = id;
        narratedValue = value;
        var label = RowLabel(entity);
        Narrator.Speak(label.Length > 0 ? label + ", " + value : value);
    }

    // The first text in the selectable's row (its parent entity), such as "Captions" beside a toggle.
    private string RowLabel(AssetNode entity)
    {
        var row = entity.Parent;
        if (row == null || row.Name != "entity")
            return "";
        for (var node = row.FirstChild; node != null; node = node.NextInSubtree(row))
            if (node.Name == "component" && (string?)node.Property("type") is "Engine.UI.Text" or "Text" &&
                Value(node, "content", Value(node, "text")) is { Length: > 0 } text && !text.Contains('{'))
                return SpeechText(text);
        return "";
    }
    public float Scale
    {
        get
        {
            var size = viewportSize ?? ImGui.GetIO().DisplaySize;
            return Math.Min(size.X / canvasSettings.ReferenceResolution.X, size.Y / canvasSettings.ReferenceResolution.Y);
        }
    }
    public float2 Offset
    {
        get
        {
            var size = viewportSize ?? ImGui.GetIO().DisplaySize;
            return (viewportOrigin ?? new float2(0)) + (canvasSettings.ExpandToScreen ? new float2(0) : (size - new float2(canvasSettings.ReferenceResolution.X, canvasSettings.ReferenceResolution.Y) * Scale) * .5f);
        }
    }
    public ImDrawListPtr DrawList => ImGui.GetWindowDrawList();
    public void SetViewport(float2 origin, float2 size)
    {
        viewportOrigin = origin;
        viewportSize = size;
    }
    public void ResetViewport()
    {
        viewportOrigin = viewportSize = null;
    }
    public float2 LogicalSize => canvasSettings.LogicalSize(new float2((viewportSize ?? ImGui.GetIO().DisplaySize).X, (viewportSize ?? ImGui.GetIO().DisplaySize).Y));
    public void SetCanvas(CanvasSettings settings) => canvasSettings = settings;
    public void ResetCanvas() => canvasSettings = new(new float2(1920, 1080), false);
    public void Initialize()
    {
        if (initialized)
            return;
        if (assets != null)
        {
            var font = assets.Assets.Values.FirstOrDefault(a => a.Type == "Engine.Font" && a.Name == "ROBOTO-REGULAR");
            if (font != null)
                Font = ImGui.GetIO().Fonts.AddFontFromFileTTF(U8.Get(assets.Resolve(font.Path)), 32);
            textShader.Initialize();
            scanlineShader.Initialize();
            inputSprites = new(assets);
            EnsureCjkFallback();
            initialized = true;
        }
        UiCanvasRenderer.Register(this, DrawCanvas);
    }

    private void DrawCanvas()
    {
        if (!AutoDraw)
            return;
        if (DrawCallback is not { } draw)
            return;
        EnsureInitialized();
        draw();
    }
    public void InitializePreview(ImFontPtr font)
    {
        Font = font;
        EnsureCjkFallback();
        if (initialized)
            return;
        textShader.Initialize();
        scanlineShader.Initialize();
        inputSprites = new(assets);
        initialized = true;
    }
    public void SetLanguage(string locale)
    {
        localization.SetLocale(locale);
        if (initialized)
            EnsureCjkFallback();
    }
    public string CycleLanguage()
    {
        var locale = localization.CycleLocale();
        if (initialized)
            EnsureCjkFallback();
        return locale;
    }
    private void EnsureCjkFallback()
    {
        // Every available locale's script is merged: language pickers show each language in its own script.
        if (assets == null)
            return;
        if (!cjkFallbackMerged && localization.Locales.Any(locale => GameLocalization.IsCjk(locale) && !locale.StartsWith("ko", StringComparison.OrdinalIgnoreCase)))
            cjkFallbackMerged = ImGuiFontSupport.MergeCjkFallback(ImGui.GetIO().Fonts, ImGuiFontSupport.FindCjkFont(assets), 32);
        ImGuiFontSupport.MergeScriptFallbacks(ImGui.GetIO().Fonts, assets, localization.Locales, 32, scriptFallbacksMerged);
    }
    public float2 Point(float x, float y) => Offset + new float2(x, y) * Scale;
    public void Rect(float x, float y, float width, float height, ImColor8 color, float rounding = 0) => DrawList.AddRectFilled(Point(x, y), Point(x + width, y + height), color, rounding * Scale);
    internal void ScanlineImage(UiRect rect, Color background, Color lineColor, float spacing, float thickness, float scrollSpeed,
        float flickerAmount, float noiseAmount, float noiseScale, float2 noiseSpeed, float opacity)
    {
        if (UiAccessibility.HighContrast)
        {
            // Moving scanlines and noise make text behind them harder to read.
            Rect(rect.X, rect.Y, rect.Width, rect.Height, new ImColor8(0, 0, 0, (byte)(Math.Clamp(opacity, 0, 1) * 250)));
            return;
        }
        var time = PresentationTime ?? ImGui.GetTime();
        if (!double.IsFinite(time))
            time = ImGui.GetTime();
        scanlineShader.Draw(DrawList, Point(rect.X, rect.Y), Point(rect.X + rect.Width, rect.Y + rect.Height), rect.Height, time,
            background, lineColor, spacing, thickness, scrollSpeed, flickerAmount, noiseAmount, noiseScale, noiseSpeed, opacity);
    }
    public void Outline(float x, float y, float width, float height, ImColor8 color, float thickness = 2, float rounding = 0) => DrawList.AddRect(Point(x, y), Point(x + width, y + height), color, rounding * Scale, ImDrawFlags.None, thickness * Scale);
    public float TextWidth(string text, float size)
    {
        text = localization.Translate(text);
        var key = (text, size * Scale);
        if (widths.TryGetValue(key, out var w))
            return w / Scale;

        if (widths.Count > 2000)
            widths.Clear();

        ImGui.PushFont(Font, size * Scale);
        w = ImGui.CalcTextSize(U8.Get(text)).X;
        ImGui.PopFont();
        widths[key] = w;
        return w / Scale;
    }
    public float TextHeight(string text, float size)
    {
        text = localization.Translate(text);
        ImGui.PushFont(Font, size * Scale);
        var height = ImGui.CalcTextSize(U8.Get(text)).Y / Scale;
        ImGui.PopFont();
        return height;
    }
    public void Text(string text, float x, float y, float size, ImColor8? color = null, bool center = false, bool chromatic = true)
    {
        text = localization.Translate(text);
        if (center)
            x -= TextWidth(text, size) * .5f;
        var point = Point(x, y);
        if (UiAccessibility.HighContrast)
        {
            // High contrast: a solid dark outline keeps text readable over any background; no colour fringing.
            chromatic = false;
            var outline = MathF.Max(1.5f, size * Scale * .06f);
            ReadOnlySpan<float2> offsets = [new(-1, 0), new(1, 0), new(0, -1), new(0, 1), new(-.7f, -.7f), new(.7f, .7f), new(-.7f, .7f), new(.7f, -.7f)];
            foreach (var offset in offsets)
                DrawList.AddText(Font, size * Scale, point + offset * outline, new ImColor8(0, 0, 0), U8.Get(text)[..^1]);
        }
        if (chromatic)
            textShader.Push(DrawList);
        // AddText draws every byte of the span: leave out the null terminator, which fonts without a NUL glyph show as '?'.
        DrawList.AddText(Font, size * Scale, point, color ?? new ImColor8(255, 255, 255), U8.Get(text)[..^1]);
        if (chromatic)
            textShader.Pop(DrawList);
    }
    public unsafe void RotatedText(string text, float x, float y, float size, float angle, float2 pivot)
    {
        var first = DrawList.VtxBuffer.Count;
        Text(text, x, y, size, null, true);
        var origin = Point(pivot.X, pivot.Y);
        var c = MathF.Cos(angle);
        var s = MathF.Sin(angle);
        for (var i = first; i < DrawList.VtxBuffer.Count; i++)
        {
            ref var vertex = ref DrawList.VtxBuffer.Data[i];
            var p = vertex.pos - origin;
            vertex.pos = origin + new float2(p.X * c - p.Y * s, p.X * s + p.Y * c);
        }
    }
    public float RichTextWidth(string text, float size)
    {
        text = localization.Translate(text);
        if (!text.Contains("<sprite name=", StringComparison.Ordinal))
            return TextWidth(text, size);
        var width = 0f;
        foreach (var run in InputSprites.Runs(text, InputFamily != InputFamily.Touch))
            width += run.Sprite ? size * 1.25f : TextWidth(run.Text, size);
        return width;
    }
    public float RichTextHeight(string text, float size)
    {
        text = localization.Translate(text);
        if (!text.Contains("<sprite name=", StringComparison.Ordinal))
            return TextHeight(text, size);
        var height = size;
        var any = false;
        foreach (var run in InputSprites.Runs(text, InputFamily != InputFamily.Touch))
        {
            var next = run.Sprite ? size * 1.15f : TextHeight(run.Text, size);
            height = any ? Math.Max(height, next) : next;
            any = true;
        }
        return height;
    }
    public void RichText(string text, float x, float y, float size, bool center = false, ImColor8? tint = null, bool chromatic = false)
    {
        text = localization.Translate(text);
        if (!text.Contains("<sprite name=", StringComparison.Ordinal))
        {
            if (center)
                x -= TextWidth(text, size) * .5f;
            Text(text, x, y, size, tint, chromatic: chromatic);
            return;
        }
        var runs = InputSprites.Runs(text, InputFamily != InputFamily.Touch);
        if (center)
            x -= RichTextWidth(text, size) * .5f;
        foreach (var run in runs)
        {
            if (run.Sprite && inputSprites?.TryGet(InputFamily, run.Text, out var sprite) == true)
            {
                var image = Texture(ResolvedAssetPath(sprite.Texture));
                var uv0 = new float2(sprite.X / image.Width, 1 - (sprite.Y + sprite.Height) / image.Height);
                var uv1 = new float2((sprite.X + sprite.Width) / image.Width, 1 - sprite.Y / image.Height);
                DrawList.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)image.Texture) }, Point(x, y - size * .12f), Point(x + size * 1.15f, y + size * 1.03f), uv0, uv1, tint ?? new ImColor8(255, 255, 255));
            }
            else
                Text(run.Sprite ? "?" : run.Text, x, y, size, tint, chromatic: chromatic);
            x += Width(run);
        }
        float Width((string Text, bool Sprite) run) => run.Sprite ? size * 1.25f : TextWidth(run.Text, size);
    }
    public bool Button(string id, string label, float x, float y, float width, float height, float size = 66, bool border = false, float textOffset = 0, bool richText = false, bool chromatic = true, ImColor8? textColor = null, string alignment = "center")
        => Button(id, label, x, y, width, height, out _, size, border, textOffset, richText, chromatic, textColor, alignment);
    public bool Button(string id, string label, float x, float y, float width, float height, out bool selected, float size = 66, bool border = false, float textOffset = 0, bool richText = false, bool chromatic = true, ImColor8? textColor = null, string alignment = "center", float highlightAlpha = 1, ImColor8? hoverTextColor = null, ImColor8? pressedTextColor = null)
        => Button(id, label, x, y, width, height, out selected, out _, size, border, textOffset, richText, chromatic, textColor, alignment, highlightAlpha, hoverTextColor, pressedTextColor);
    internal bool Button(string id, string label, float x, float y, float width, float height, out bool selected, out bool hoverStarted, float size = 66, bool border = false, float textOffset = 0, bool richText = false, bool chromatic = true, ImColor8? textColor = null, string alignment = "center", float highlightAlpha = 1, ImColor8? hoverTextColor = null, ImColor8? pressedTextColor = null, ImColor8? pressedFillColor = null, bool allowOverlap = false)
    {
        if (allowOverlap)
            return OverlapButton(id, x, y, width, height, out selected, out hoverStarted);
        ImGui.SetCursorScreenPos(Point(x, y));
        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0));
        ImGui.PushStyleColor(ImGuiCol.NavCursor, new float4(0));
        var clicked = ImGui.Button(U8.Get("##" + id), new float2(width, height) * Scale);
        var hovered = ImGui.IsItemHovered();
        var pressed = ImGui.IsItemActive() || hovered && ImGui.IsMouseDown(ImGuiMouseButton.Left);
        selected = hovered || ImGui.IsItemFocused();
        if (visual != float3x2.Identity)
        {
            var pointer = (ImGui.GetIO().MousePos - Offset) / Scale;
            hovered = false;
            if (float3x2.Invert(visual, out float3x2 inverse))
            {
                float2 local = float2.Transform(new(pointer.X, pointer.Y), inverse);
                hovered = local.X >= x && local.Y >= y && local.X < x + width && local.Y < y + height && ImGui.IsWindowHovered();
            }
            if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                transformedPressed = id;
            selected = hovered || ImGui.IsItemFocused();
            clicked = clicked && ImGui.IsItemFocused() || hovered && transformedPressed == id && ImGui.IsMouseReleased(ImGuiMouseButton.Left);
            pressed = transformedPressed == id && ImGui.IsMouseDown(ImGuiMouseButton.Left);
            if (transformedPressed == id && (ImGui.IsMouseReleased(ImGuiMouseButton.Left) || !ImGui.IsMouseDown(ImGuiMouseButton.Left)))
                transformedPressed = null;
        }
        if (suppressClicks)
            clicked = false;
        hoverStarted = buttonHoverTracker.Update(ImGui.GetFrameCount(), id, selected);
        if (hoverStarted)
            Narrator.Speak(SpeechText(label));
        PointerOverButton |= hovered;
        ImGui.PopStyleColor(4);
        if (UiAccessibility.HighContrast && selected)
        {
            hoverTextColor = pressedTextColor = new ImColor8(255, 220, 0);
            Outline(x, y, width, height, new ImColor8(255, 220, 0), 4, 3);
        }
        var color = pressed ? pressedTextColor ?? new ImColor8(140, 215, 255, (byte)(Math.Clamp(highlightAlpha, 0, 1) * 255))
            : selected ? hoverTextColor ?? new ImColor8(140, 215, 255, (byte)(Math.Clamp(highlightAlpha, 0, 1) * 255))
            : textColor ?? new ImColor8(255, 255, 255);
        if ((pressed || clicked) && pressedFillColor is { } fill)
            Rect(x, y, width, height, fill, 3);
        if (border)
            Outline(x, y, width, height, color, 2, 3);
        var textWidth = richText ? RichTextWidth(label, size) : TextWidth(label, size);
        var labelX = alignment switch
        {
            "left" => x + 8 + textOffset,
            "right" => x + width - 8 - textWidth + textOffset,
            _ => x + width * .5f + textOffset
        };
        var labelY = y + (height - (richText ? RichTextHeight(label, size) : TextHeight(label, size))) * .5f;
        if (richText)
            RichText(label, labelX, labelY + size * .12f, size, alignment == "center", color, chromatic);
        else
            Text(label, labelX, labelY, size, color, alignment == "center", chromatic);
        return clicked;
    }
    private string? overlapPressed;
    /// <summary>
    /// A button under other controls (a clickable card): it is not an ImGui item, so the controls drawn over it keep the
    /// pointer. It clicks when a press and release both land inside it while no other control is hovered or active, and is
    /// for the pointer only: gamepad and keyboard navigation use the controls inside it.
    /// </summary>
    private bool OverlapButton(string id, float x, float y, float width, float height, out bool selected, out bool hoverStarted)
    {
        var inside = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(Point(x, y), Point(x + width, y + height), true);
        // Hovered and active items are last frame's here: the controls over this one draw after it.
        var free = inside && !ImGui.IsAnyItemHovered() && !ImGui.IsAnyItemActive();
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            overlapPressed = inside ? id : overlapPressed == id ? null : overlapPressed;
        var released = ImGui.IsMouseReleased(ImGuiMouseButton.Left);
        var clicked = overlapPressed == id && released && free && !suppressClicks;
        if (overlapPressed == id && (released || !ImGui.IsMouseDown(ImGuiMouseButton.Left)))
            overlapPressed = null;
        selected = free;
        hoverStarted = buttonHoverTracker.Update(ImGui.GetFrameCount(), id, selected);
        PointerOverButton |= inside;
        return clicked;
    }

    /// <summary>
    /// Touch and mouse drag scrolling: a press inside a scroll view that then moves vertically further than a small threshold
    /// (and more than sideways, so sliders still drag) scrolls that view with the pointer. Clicks are suppressed for the rest
    /// of that press, so letting go over a button does not press it.
    /// </summary>
    private void DragScroll(CanvasViewState state, string? target)
    {
        var pointer = ImGui.GetIO().MousePos;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            state.DragTarget = target;
            state.DragStart = state.DragLast = pointer;
            state.DragScrolling = false;
            return;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            state.DragTarget = null;
            state.DragScrolling = false;
            return;
        }
        if (state.DragTarget is not { } id || !state.ScrollRanges.TryGetValue(id, out var range))
            return;
        var moved = pointer - state.DragStart;
        if (!state.DragScrolling && Math.Abs(moved.Y) > 12 * Scale && Math.Abs(moved.Y) > Math.Abs(moved.X))
            state.DragScrolling = true;
        if (state.DragScrolling)
            state.Scroll[id] = Math.Clamp(state.Scroll.GetValueOrDefault(id) + (state.DragLast.Y - pointer.Y) / Scale, 0, Math.Max(0, range.Content - range.View));
        state.DragLast = pointer;
    }
    internal sealed class ButtonHoverTracker
    {
        private int frame = -1;
        private HashSet<string> previous = [];
        private HashSet<string> current = [];
        public void BeginFrame(int currentFrame)
        {
            if (frame == currentFrame)
                return;
            (previous, current) = (current, previous);
            current.Clear();
            frame = currentFrame;
        }
        public bool Update(int currentFrame, string id, bool hovered)
        {
            BeginFrame(currentFrame);
            if (!hovered)
                return false;
            var entered = current.Add(id);
            return entered && !previous.Contains(id);
        }
    }
    public void Scanlines()
    {
        Rect(0, 0, 1920, 1080, new ImColor8(5, 18, 30, 85));
        var draw = DrawList;
        for (float y = 0; y < 1080; y += 22)
            draw.AddLine(Point(0, y), Point(1920, y), new ImColor8(210, 230, 255, 28), 4 * Scale);
    }
    public bool Slider(string id, string label, float y, ref float value, float min, float max, float reset, bool percent = true)
    {
        Rect(42, y, 1755, 100, new ImColor8(0, 0, 0, 235));
        Text(label, 55, y + 20, 57);
        var x = 600f;
        var width = 575f;
        var before = value;
        Rect(x, y + 30, width, 42, new ImColor8(50, 50, 50), 3);
        Rect(x, y + 30, width * Math.Clamp((value - min) / (max - min), 0, 1), 42, new ImColor8(255, 255, 255), 3);
        ImGui.SetCursorScreenPos(Point(x, y + 30));
        ImGui.SetNextItemWidth(width * Scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new float4(0));
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, new float4(1));
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, new float4(1));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0, 4) * Scale);
        ImGui.PushFont(Font, 32 * Scale);
        ImGui.SliderFloat(U8.Get("##" + id), ref value, min, max, ""u8);
        ImGui.PopFont();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(3);
        Text(percent ? $"{value * 100:0}%" : $"{value:0}", 1380, y + 31, 44, null, true, false);
        if (ResetButton("reset-" + id, 1620, y + 24))
            value = reset;
        return value != before;
    }
    public bool Toggle(string id, string label, float y, ref bool value, bool reset)
    {
        Rect(42, y, 1755, 100, new ImColor8(0, 0, 0, 235));
        Text(label, 55, y + 20, 57);
        Rect(1540, y + 26, 50, 50, new ImColor8(50, 50, 50));
        if (Button(id, value ? "X" : "", 1537, y + 20, 58, 62, 48))
            value = !value;
        if (ResetButton("reset-" + id, 1620, y + 24))
            value = reset;
        return value;
    }
    public bool ResetButton(string id, float x, float y)
    {
        var click = Button(id, "", x, y, 48, 48, 32, true);
        var c = new ImColor8(255, 255, 255);
        DrawList.AddLine(Point(x + 15, y + 13), Point(x + 33, y + 13), c, 3 * Scale);
        DrawList.AddLine(Point(x + 33, y + 13), Point(x + 33, y + 33), c, 3 * Scale);
        DrawList.AddLine(Point(x + 33, y + 33), Point(x + 15, y + 33), c, 3 * Scale);
        DrawList.AddLine(Point(x + 15, y + 13), Point(x + 22, y + 6), c, 3 * Scale);
        DrawList.AddLine(Point(x + 15, y + 13), Point(x + 22, y + 20), c, 3 * Scale);
        return click;
    }
    public void Image9Slice(string assetId, float x, float y, float width, float height, ImColor8? tint = null)
    {
        if (!assets.Assets.TryGetValue(assetId, out var asset))
            return;
        if (asset.Type == "Engine.Sprite")
        {
            if (assets.Load<Sprite>(assetId) is { } sprite)
                Image9Slice(sprite, x, y, width, height, tint);
            return;
        }
        Image(assetId, x, y, width, height, tint);
    }

    public void Image9Slice(Sprite sprite, float x, float y, float width, float height, ImColor8? tint = null)
    {
        if (width <= 0 || height <= 0 || sprite.Width <= 0 || sprite.Height <= 0)
            return;
        if (!assets.Assets.TryGetValue(sprite.Texture, out var textureAsset))
            return;
        var image = Texture(ResolvedPath(textureAsset.Path));
        var textureWidth = sprite.TextureWidth > 0 ? sprite.TextureWidth : image.Width;
        var textureHeight = sprite.TextureHeight > 0 ? sprite.TextureHeight : image.Height;
        var rectX = sprite.RectX;
        var rectY = sprite.RectY;
        var rectWidth = Math.Min(sprite.Width, textureWidth - rectX);
        var rectHeight = Math.Min(sprite.Height, textureHeight - rectY);
        if (rectX < 0 || rectY < 0 || rectWidth <= 0 || rectHeight <= 0)
            return;

        var left = Math.Clamp((float)sprite.BorderLeft, 0, rectWidth);
        var right = Math.Clamp((float)sprite.BorderRight, 0, rectWidth);
        var top = Math.Clamp((float)sprite.BorderTop, 0, rectHeight);
        var bottom = Math.Clamp((float)sprite.BorderBottom, 0, rectHeight);
        if (left + right > rectWidth)
        {
            var scale = rectWidth / (left + right);
            left *= scale;
            right *= scale;
        }
        if (top + bottom > rectHeight)
        {
            var scale = rectHeight / (top + bottom);
            top *= scale;
            bottom *= scale;
        }

        var u0 = rectX / (float)textureWidth;
        var u3 = (rectX + rectWidth) / (float)textureWidth;
        var v0 = 1 - (rectY + rectHeight) / (float)textureHeight;
        var v3 = 1 - rectY / (float)textureHeight;
        var u1 = u0 + left / textureWidth;
        var u2 = u3 - right / textureWidth;
        var v1 = v0 + top / textureHeight;
        var v2 = v3 - bottom / textureHeight;
        var leftWidth = left;
        var rightWidth = right;
        var topHeight = top;
        var bottomHeight = bottom;
        if (leftWidth + rightWidth > width)
        {
            var scale = width / (leftWidth + rightWidth);
            leftWidth *= scale;
            rightWidth *= scale;
        }
        if (topHeight + bottomHeight > height)
        {
            var scale = height / (topHeight + bottomHeight);
            topHeight *= scale;
            bottomHeight *= scale;
        }
        var middleWidth = width - leftWidth - rightWidth;
        var middleHeight = height - topHeight - bottomHeight;
        var tintColor = tint ?? new ImColor8(255, 255, 255);
        var tex = new ImTextureRef { _TexID = new ImTextureID((nint)image.Texture) };
        void Quad(float qx, float qy, float qw, float qh, float ux0, float uy0, float ux1, float uy1)
        {
            if (qw <= 0 || qh <= 0)
                return;
            DrawList.AddImage(tex, Point(qx, qy), Point(qx + qw, qy + qh), new float2(ux0, uy0), new float2(ux1, uy1), tintColor);
        }
        Quad(x, y, leftWidth, topHeight, u0, v0, u1, v1);
        Quad(x + leftWidth, y, middleWidth, topHeight, u1, v0, u2, v1);
        Quad(x + leftWidth + middleWidth, y, rightWidth, topHeight, u2, v0, u3, v1);
        Quad(x, y + topHeight, leftWidth, middleHeight, u0, v1, u1, v2);
        Quad(x + leftWidth, y + topHeight, middleWidth, middleHeight, u1, v1, u2, v2);
        Quad(x + leftWidth + middleWidth, y + topHeight, rightWidth, middleHeight, u2, v1, u3, v2);
        Quad(x, y + height - bottomHeight, leftWidth, bottomHeight, u0, v2, u1, v3);
        Quad(x + leftWidth, y + height - bottomHeight, middleWidth, bottomHeight, u1, v2, u2, v3);
        Quad(x + leftWidth + middleWidth, y + height - bottomHeight, rightWidth, bottomHeight, u2, v2, u3, v3);
    }
    /// <param name="grayscale">Draws the image desaturated, such as an item not collected yet.</param>
    public void Image(string assetId, float x, float y, float width, float height, ImColor8? tint = null, bool preserveAspect = false, bool grayscale = false)
    {
        if (!assets.Assets.TryGetValue(assetId, out var asset))
            return;
        if (asset.Type == "Engine.Sprite")
        {
            var spriteAsset = assets.Load<Sprite>(assetId);
            if (spriteAsset != null)
                Image(spriteAsset, x, y, width, height, tint, preserveAspect, grayscale);
            return;
        }
        var image = Texture(ResolvedPath(asset.Path), grayscale);
        DrawImage(image, new(0), new(1), image.Height > 0 ? (float)image.Width / image.Height : null, x, y, width, height, tint, preserveAspect);
    }
    /// <param name="grayscale">Draws the image desaturated, such as an item not collected yet.</param>
    public void Image(Sprite sprite, float x, float y, float width, float height, ImColor8? tint = null, bool preserveAspect = false, bool grayscale = false)
    {
        if (sprite.Width <= 0 || sprite.Height <= 0 || sprite.TextureWidth <= 0 || sprite.TextureHeight <= 0)
            return;
        if (!assets.Assets.TryGetValue(sprite.Texture, out var textureAsset))
            return;
        var image = Texture(ResolvedPath(textureAsset.Path), grayscale);
        var uv0 = new float2(sprite.RectX / (float)sprite.TextureWidth, 1 - (sprite.RectY + sprite.Height) / (float)sprite.TextureHeight);
        var uv1 = new float2((sprite.RectX + sprite.Width) / (float)sprite.TextureWidth, 1 - sprite.RectY / (float)sprite.TextureHeight);
        DrawImage(image, uv0, uv1, sprite.Width / (float)sprite.Height, x, y, width, height, tint, preserveAspect);
    }
    private void DrawImage((uint Texture, int Width, int Height) image, float2 uv0, float2 uv1, float? aspect,
        float x, float y, float width, float height, ImColor8? tint, bool preserveAspect)
    {
        aspect ??= image.Height > 0 ? (float)image.Width / image.Height : null;
        if (preserveAspect && aspect is > 0 && float.IsFinite(aspect.Value))
        {
            var fittedWidth = width;
            var fittedHeight = width / aspect.Value;
            if (fittedHeight > height)
            {
                fittedHeight = height;
                fittedWidth = height * aspect.Value;
            }
            x += (width - fittedWidth) * .5f;
            y += (height - fittedHeight) * .5f;
            width = fittedWidth;
            height = fittedHeight;
        }
        DrawList.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)image.Texture) }, Point(x, y), Point(x + width, y + height), uv0, uv1, tint ?? new ImColor8(255, 255, 255));
    }
    /// <summary>
    /// Draws a texture or sprite asset rotated by <paramref name="radians"/> (clockwise on screen) about its centre, which is
    /// placed at (<paramref name="centerX"/>, <paramref name="centerY"/>); e.g. a gauge needle whose pivot is the image centre.
    /// </summary>
    public void ImageRotated(string assetId, float centerX, float centerY, float width, float height, float radians, ImColor8? tint = null)
    {
        if (!assets.Assets.TryGetValue(assetId, out var asset))
            return;
        float2 uv0 = new(0), uv1 = new(1);
        (uint Texture, int Width, int Height) image;
        if (asset.Type == "Engine.Sprite")
        {
            if (assets.Load<Sprite>(assetId) is not { Width: > 0, Height: > 0, TextureWidth: > 0, TextureHeight: > 0 } sprite
                || !assets.Assets.TryGetValue(sprite.Texture, out var textureAsset))
                return;
            image = Texture(ResolvedPath(textureAsset.Path));
            uv0 = new(sprite.RectX / (float)sprite.TextureWidth, 1 - (sprite.RectY + sprite.Height) / (float)sprite.TextureHeight);
            uv1 = new((sprite.RectX + sprite.Width) / (float)sprite.TextureWidth, 1 - sprite.RectY / (float)sprite.TextureHeight);
        }
        else
            image = Texture(ResolvedPath(asset.Path));
        float cos = MathF.Cos(radians), sin = MathF.Sin(radians);
        float2 Corner(float dx, float dy) => Point(centerX + dx * cos - dy * sin, centerY + dx * sin + dy * cos);
        float hw = width * .5f, hh = height * .5f;
        DrawList.AddImageQuad(new ImTextureRef { _TexID = new ImTextureID((nint)image.Texture) },
            Corner(-hw, -hh), Corner(hw, -hh), Corner(hw, hh), Corner(-hw, hh),
            uv0, new float2(uv1.X, uv0.Y), uv1, new float2(uv0.X, uv1.Y), tint ?? new ImColor8(255, 255, 255));
    }
    /// <summary>Whether a local image file is already loaded by <see cref="FileImage"/> (so drawing it again reads no file).</summary>
    public bool FileImageLoaded(string path) => images.ContainsKey(path);
    public void FileImage(string path, float x, float y, float width, float height, ImColor8? tint = null)
    {
        var image = Texture(path);
        DrawList.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)image.Texture) }, Point(x, y), Point(x + width, y + height), new float2(0), new float2(1), tint ?? new ImColor8(255, 255, 255));
    }
    /// <summary>Drops the cached texture of a local image file drawn by <see cref="FileImage"/>, so a file rewritten in place is read again.</summary>
    public void ForgetImage(string path)
    {
        if (images.Remove(path, out var image))
            DeleteTextures([new GpuTexture(image.Texture)]);
    }
    private unsafe (uint Texture, int Width, int Height) Texture(string path, bool grayscale = false)
    {
        var key = grayscale ? path + "|grayscale" : path;
        if (images.TryGetValue(key, out var image))
            return image;
        var source = TextureImage.Decode(File.ReadAllBytes(path));
        if (grayscale)
            for (var index = 0; index + 3 < source.Pixels.Length; index += 4)
                source.Pixels[index] = source.Pixels[index + 1] = source.Pixels[index + 2] =
                    (byte)((source.Pixels[index] * 77 + source.Pixels[index + 1] * 150 + source.Pixels[index + 2] * 29) >> 8);
        Span<GpuTexture> ids = stackalloc GpuTexture[1];
        GenTextures(ids);
        var texture = ids[0].Id;
        BindTexture(TextureTarget.Texture2D, texture);
        fixed (byte* pixels = source.Pixels)
            TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, source.Width, source.Height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, pixels);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
        TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
        TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
        return images[key] = (texture, source.Width, source.Height);
    }
    public unsafe void Avatar(ulong userId, BrutalForge.Runtime.Plugins.PlatformAvatar? avatar, float x, float y, float width, float height)
    {
        if (avatar == null || avatar.Width is < 1 or > 256 || avatar.Height is < 1 or > 256 || avatar.Rgba.Length != avatar.Width * avatar.Height * 4)
        {
            Rect(x, y, width, height, new ImColor8(55, 61, 70));
            Text("?", x + width * .5f, y + height * .12f, height * .7f, new ImColor8(175, 185, 200), true, false);
            return;
        }
        if (!avatars.TryGetValue(userId, out var cached))
        {
            Span<GpuTexture> ids = stackalloc GpuTexture[1];
            GenTextures(ids);
            cached = (ids[0].Id, []);
        }
        if (!ReferenceEquals(cached.Pixels, avatar.Rgba))
        {
            BindTexture(TextureTarget.Texture2D, cached.Texture);
            fixed (byte* pixels = avatar.Rgba)
                TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, avatar.Width, avatar.Height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, pixels);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
            avatars[userId] = (cached.Texture, avatar.Rgba);
        }
        DrawList.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)cached.Texture) }, Point(x, y), Point(x + width, y + height), new float2(0), new float2(1), new ImColor8(255, 255, 255));
    }
    public void Dispose()
    {
        UiCanvasRenderer.Unregister(this);
        textShader.Dispose();
        scanlineShader.Dispose();
        foreach (var image in images.Values)
            DeleteTextures([new GpuTexture(image.Texture)]);
        images.Clear();
        foreach (var avatar in avatars.Values)
            DeleteTextures([new GpuTexture(avatar.Texture)]);
        avatars.Clear();
        inputBuffers.Clear();
    }

    public static string Value(AssetNode? component, string key, string fallback = "")
    {
        for (var node = component?.FirstChild; node != null; node = node.NextSibling)
            if (node is AssetNode field && (string?)field.Property("name") == key)
                return (string?)field.Property("ref") ?? field.Value;
        return fallback;
    }
    public static AssetNode? Component(AssetNode entity, string type)
    {
        for (var node = entity.FirstChild; node != null; node = node.NextSibling)
        {
            if (node is not AssetNode component || component.Name != "component" || (bool?)component.Property("enabled") == false)
                continue;
            var name = ((string?)component.Property("type")).AsSpan();
            if (name.StartsWith("Engine.UI.") && name[10..].SequenceEqual(type))
                return component;
        }
        return null;
    }
    internal ImInputString InputBuffer(string id, string value, int maxUtf8Bytes)
    {
        var capacity = Math.Clamp(maxUtf8Bytes, 64, 65535) + 1;
        if (!inputBuffers.TryGetValue(id, out var buffer) || buffer.Capacity != capacity)
            inputBuffers[id] = buffer = new(capacity);
        var safeValue = TruncateUtf8(value, capacity - 1);
        if (buffer.ToString() != safeValue)
            buffer.SetValue(safeValue.AsSpan());
        return buffer;
    }
    private static string TruncateUtf8(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
            return text;
        var builder = new StringBuilder(text.Length);
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > maxBytes)
                break;
            builder.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return builder.ToString();
    }

    public List<string> DrawTree(AssetNode document, UiModel model, CanvasViewState state, bool interactive = true, bool expandCanvasToScreen = true, bool previewScrolling = false)
    {
        var frame = ImGui.GetFrameCount();
        if (widgetScopeFrame != frame)
        {
            widgetScopeFrame = frame;
            nextWidgetTreeScope = 0;
        }
        var treeScope = nextWidgetTreeScope++;
        state.ScrollRects.Clear();
        state.ScrollbarRects.Clear();
        var settings = CanvasSettings.From(document);
        if (!expandCanvasToScreen)
            settings = settings with
            {
                ExpandToScreen = false
            };
        SetCanvas(settings);
        float2 logicalSize = LogicalSize;
        var actions = new List<string>();
        var preview = model.Preview;
        var layout = UiLayoutSystem.ResolveAll(document, logicalSize);
        var spacingScale = logicalSize / settings.ReferenceResolution;
        var scrollInteractive = interactive || previewScrolling && !ImGui.GetIO().KeyCtrl;
        var visibleSelectables = new HashSet<string>();
        string? focusedSelectable = null;
        string? preferredSelectable = null;
        var selectionApplied = false;
        var firstSelected = "";
        for (var node = document.FirstChild; node != null; node = node.NextInSubtree(document))
            if (node.Name == "component" && (string?)node.Property("type") == "Engine.EventSystems.EventSystem" && (bool?)node.Property("enabled") != false)
            {
                firstSelected = Value(node, "m_FirstSelected", Value(node, "firstSelected"));
                break;
            }
        string? wheelTarget = null;
        string? dragTarget = null;
        float wheelSpeed = 0;
        var wheelSpeeds = new Dictionary<string, float>();
        ImGui.PushID(treeScope);
        var suppressedBefore = suppressClicks;
        suppressClicks = state.DragScrolling;
        try
        {
            for (var root = document.FirstChild; root != null; root = root.NextSibling)
                if (root.Name == "entity")
                    DrawNode(root, new(float2.Zero, logicalSize), float3x2.Identity, model, "");
            // A scroll bar belongs to its target view even when it sits outside that view (often inside an outer one):
            // the wheel over it scrolls its target, and pressing it drags the handle instead of drag-scrolling the view under it.
            foreach (var (target, bar) in state.ScrollbarRects)
                if (scrollInteractive && state.ScrollRanges.ContainsKey(target) && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(bar.Min, bar.Max, true))
                {
                    wheelTarget = target;
                    wheelSpeed = wheelSpeeds.GetValueOrDefault(target, 100);
                    dragTarget = null;
                }
            if (wheelTarget != null)
            {
                var range = state.ScrollRanges[wheelTarget];
                state.Scroll[wheelTarget] = Math.Clamp(state.Scroll[wheelTarget] - ImGui.GetIO().MouseWheel * wheelSpeed, 0, Math.Max(0, range.Content - range.View));
            }
            DragScroll(state, scrollInteractive ? dragTarget : null);
        }
        finally { suppressClicks = suppressedBefore; ResetCanvas(); ImGui.PopID(); }
        state.FocusRequested = !selectionApplied && (state.FocusRequested || state.FocusedSelectable != null && !visibleSelectables.Contains(state.FocusedSelectable));
        if (state.FocusRequested) state.FocusTarget = preferredSelectable ?? visibleSelectables.FirstOrDefault();
        state.FocusedSelectable = focusedSelectable;
        return actions;
        void DrawNode(AssetNode entity, Rect parent, float3x2 inherited, UiModel data, string instance, bool parentEnabled = true, bool parentHighlighted = false)
        {
            if ((bool?)entity.Property("active") == false)
                return;
            var binding = Component(entity, "Binding");
            bool Flag(string key, bool fallback = true)
            {
                var value = Value(binding, key);
                return value.Length == 0 ? fallback : data.Get(value) is bool b ? b : preview ? fallback : false;
            }
            if (!Flag("visible"))
                return;
            for (var child = entity.FirstChild; child != null; child = child.NextSibling)
                if (child.Name == "component" && (string?)child.Property("type") is "Engine.Canvas" or "Engine.UI.Canvas" && (bool?)child.Property("enabled") == false)
                    return;
            var enabled = parentEnabled && Flag("enabled") && Opacity(entity, data) > .001f;
            var rect = SceneObjects.RectData(entity) is { } xml ? CachedRectTransform(xml) : new RectTransform { AnchorMax = float2.One, SizeDelta = float2.Zero };
            var authoredScale = rect.Scale;
            if (data.Scales.TryGetValue((string)entity.Property("id")!, out var animatedScale))
                rect.Scale *= animatedScale;
            var bounds = layout.TryGetValue(entity, out var resolved) ? resolved : rect.Resolve(parent);
            if (entity.Parent?.Name == "entity" && layout.TryGetValue(entity.Parent, out var authoredParent))
                bounds = new(bounds.Min + parent.Min - authoredParent.Min, bounds.Size);
            var r = new UiRect(bounds.Min.X, logicalSize.Y - bounds.Max.Y, bounds.Size.X, bounds.Size.Y);
            float3x2 flip = new float3x2(1, 0, 0, -1, 0, logicalSize.Y);
            float3x2 visual = rect.VisualMatrix(bounds) * inherited;
            var entityId = (string)entity.Property("id")!;
            if (data.TryGetRotation(entityId, out var rotation))
                visual = float3x2.CreateRotation(rotation, bounds.Min + bounds.Size * .5f) * visual;
            if (data.TryGetOffset(entityId, out var offset2))
                visual = float3x2.CreateTranslation(offset2.X, -offset2.Y) * visual;
            rect.Scale = authoredScale;
            var id = instance + (string)entity.Property("id")!;
            var scrollKey = Value(Component(entity, "ScrollView"), "scrollKey");
            if (scrollKey.Length > 0)
                id += ":" + data.Get(scrollKey);
            if (Component(entity, "ScrollView") is { } scroller)
            {
                var height = Value(scroller, "contentHeight") == "auto" ? Extent(entity, bounds, data, layout, state, spacingScale) : Number(scroller, "contentHeight", bounds.Size.Y, data);
                var max = Math.Max(0, height - bounds.Size.Y);
                var offset = Math.Clamp(state.Scroll.GetValueOrDefault(id), 0, max);
                var mouse = ImGui.GetIO().MousePos;
                var min = this.Point(r.X, r.Y);
                var maxPoint = this.Point(r.X + r.Width, r.Y + r.Height);
                state.ScrollRects[id] = (min, maxPoint);
                wheelSpeeds[id] = Number(scroller, "wheelSpeed", 100, data);
                if (scrollInteractive && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(min, maxPoint, true))
                {
                    wheelTarget = id;
                    wheelSpeed = wheelSpeeds[id];
                    // Dragging scrolls the innermost view under the pointer that has something to scroll.
                    if (max > 0)
                        dragTarget = id;
                }
                state.Scroll[id] = offset;
                state.ScrollRanges[id] = (bounds.Size.Y, height);
                ImGui.PushClipRect(min, maxPoint, true);
                foreach (var child in entity.Children("entity"))
                    DrawNode(child, new(bounds.Min + new float2(0, offset), bounds.Size), visual, data, instance, enabled, parentHighlighted);
                ImGui.PopClipRect();
                var loadMore = Value(scroller, "loadMore");
                if (scrollInteractive && loadMore.Length > 0 && max - offset <= bounds.Size.Y * .5f)
                    data.ScrollEnd?.Invoke(loadMore);
                return;
            }
            if (Component(entity, "Repeater") is { } repeat)
            {
                var source = Value(repeat, "items", Value(repeat, "source"));
                var rows = data.Lists.GetValueOrDefault(source) ?? (preview ? Enumerable.Range(0, (int)Number(repeat, "previewCount", 1, data)).Select(_ => new UiModel { Preview = true }).ToList() : []);
                var columns = Math.Max(1, (int)Number(repeat, "columns", 1, data));
                var stepX = Number(repeat, "stepX", bounds.Size.X / spacingScale.X, data) * spacingScale.X;
                var stepY = Number(repeat, "stepY", bounds.Size.Y / spacingScale.Y, data) * spacingScale.Y;
                var accumulated = 0f;
                for (var i = 0; i < rows.Count; i++)
                {
                    if (Value(repeat, "virtualized") == "true")
                    {
                        var top = logicalSize.Y - bounds.Max.Y + i / columns * stepY;
                        var left = bounds.Min.X + i % columns * stepX;
                        if (!ImGui.IsRectVisible(this.Point(left, top), this.Point(left + bounds.Size.X, top + stepY)))
                            continue;
                    }
                    var row = rows[i];
                    row.Parent = data;
                    row.Preview = preview;
                    row.PrepareForDraw?.Invoke();
                    foreach (var child in entity.Children("entity"))
                        DrawNode(child, new(bounds.Min + new float2(i % columns * stepX, Value(repeat, "variableHeight") == "true" ? -accumulated : -i / columns * stepY), bounds.Size), visual, row, id + "/" + i + "/", enabled, parentHighlighted);
                    if (Value(repeat, "variableHeight") == "true")
                        accumulated += ChildExtent(entity, bounds, row, layout, state, spacingScale);
                }
                return;
            }
            ImGui.BeginDisabled(!enabled);
            var childHighlighted = parentHighlighted;
            var matrix = flip * visual * flip;
            var previous = this.visual;
            this.visual = matrix;
            var firstVertex = DrawList.VtxBuffer.Count;
            try
            {
                var componentIndex = -1;
                for (var child = entity.FirstChild; child != null; child = child.NextSibling)
                {
                    if (child is not AssetNode component || component.Name != "component")
                        continue;
                    componentIndex++;
                    if ((bool?)component.Property("enabled") == false)
                        continue;
                    var fullType = (string?)component.Property("type") ?? "";
                    if (!shortComponentNames.TryGetValue(fullType, out var type))
                        shortComponentNames[fullType] = type = fullType.Replace("Engine.UI.", "");
                    AssetNode? labelComponent = null;
                    if (type == "Button")
                        for (var field = component.FirstChild; field != null; field = field.NextSibling)
                            if ((string?)field.Property("name") == "label")
                            {
                                labelComponent = field;
                                break;
                            }
                    var textSettings = labelComponent ?? component;
                    var color = Color(textSettings, data);
                    var font = Number(component, "fontSize", 40, data);
                    var textComponent = Component(entity, "Text");
                    var preserveAspect = Value(component, "preserveAspect", Value(component, "m_PreserveAspect")) == "true";
                    var componentText = Value(textSettings, "content", Value(textSettings, "text"));
                    var text = data.Expand(Translate(type == "Text" ? ((Text)CachedUiComponent(typeof(Text), component)).Content : type == "Button" && componentText.Length == 0 ? Value(textComponent, "text") : Value(textSettings, "content", Value(textSettings, "text", Value(textComponent, "text")))), localization);
                    if (type == "Button")
                        font = Number(textSettings, "fontSize", Number(textComponent ?? component, "fontSize", 40, data), data);
                    if (type == "Text" && Component(entity, "Button") != null)
                        continue;
                    var richText = type == "RichText" || Value(textSettings, "richText", type == "Button" ? Value(textComponent, "richText", "false") : "false") == "true";
                    var autoSize = Value(textSettings, "autoSize", type == "Button" ? Value(textComponent, "autoSize", "false") : "false") == "true";
                    var autoSizeMax = Math.Max(0, Number(textSettings, "maxSize", Number(textComponent ?? component, "maxSize", font, data), data));
                    var autoSizeMin = Math.Max(0, Number(textSettings, "minSize", Number(textComponent ?? component, "minSize", 1, data), data));
                    var definition = BuiltinComponents.Resolve(fullType) ?? BuiltinComponents.Resolve(type);
                    if (definition?.Class is { } componentType && typeof(UiComponent).IsAssignableFrom(componentType))
                    {
                        if (componentType == typeof(Canvas))
                            continue; // Scene canvases draw through UiCanvasRenderer; nested canvas components carry settings only.
                        UiComponent ui;
                        try
                        {
                            ui = CachedUiComponent(componentType, component);
                        }
                        catch (InvalidDataException) { continue; }
                        var cached = uiComponents.GetValue(component, static key => new CachedUi(key));
                        cached.ViewState = state;
                        var drawContext = cached.Context;
                        drawContext.Canvas = this;
                        drawContext.Rect = r;
                        drawContext.Model = data;
                        drawContext.Entity = entity;
                        drawContext.Id = id;
                        drawContext.Component = component;
                        drawContext.Instance = instance;
                        drawContext.Interactive = interactive;
                        drawContext.Enabled = enabled;
                        drawContext.ParentHighlighted = parentHighlighted;
                        drawContext.ChildHighlighted = childHighlighted;
                        drawContext.Opacity = Opacity(entity, data);
                        drawContext.Color = color;
                        drawContext.Font = font;
                        drawContext.AutoSizeMin = autoSizeMin;
                        drawContext.AutoSizeMax = autoSizeMax;
                        drawContext.Text = text;
                        drawContext.TextSettings = textSettings;
                        drawContext.PreserveAspect = preserveAspect;
                        drawContext.RichText = richText;
                        drawContext.AutoSize = autoSize;
                        drawContext.Actions = actions;
                        drawContext.LogicalHeight = logicalSize.Y;
                        drawContext.Preview = preview;
                        drawContext.ReadScroll = null;
                        // Keep IDs stable when virtualization changes which earlier rows are drawn.
                        ImGui.PushID(componentIndex);
                        try
                        {
                            var selectable = ui is UI.Button { AllowOverlap: false } or UI.Toggle or UI.Slider or Dropdown or InputField or InputRebindingActionUi;
                            var visible = enabled && interactive && selectable && ImGui.IsRectVisible(Point(r.X, r.Y), Point(r.X + r.Width, r.Y + r.Height));
                            if (visible)
                            {
                                var preferred = firstSelected;
                                for (var ancestor = entity; ancestor != null; ancestor = ancestor.Parent)
                                    if (ancestor.Name == "entity" && Value(Component(ancestor, "PageSelection"), "firstSelected",
                                            (string?)ancestor.Property("firstSelected") ?? "") is { Length: > 0 } selection)
                                    {
                                        preferred = selection;
                                        break;
                                    }
                                if (state.FocusRequested && preferred.Length > 0)
                                    for (var target = document.FirstChild; target != null; target = target.NextInSubtree(document))
                                        if (target.Name == "component" && (string?)target.Property("id") == preferred)
                                        {
                                            preferred = (string?)target.Parent?.Property("id") ?? preferred;
                                            break;
                                        }
                                visibleSelectables.Add(id);
                                if (id == preferred) preferredSelectable = id;
                                if (state.FocusRequested && !selectionApplied && state.FocusTarget == id)
                                {
                                    ImGui.SetNavCursorVisible(true);
                                    ImGui.SetKeyboardFocusHere();
                                    selectionApplied = true;
                                }
                            }
                            if (!selectable || !enabled || !interactive || visible || preview)
                                ui.Draw(drawContext);
                            if (visible && ImGui.IsItemFocused()) focusedSelectable = id;
                            if (visible && (ImGui.IsItemFocused() || ImGui.IsItemHovered()) && ui is not UI.Button)
                            {
                                NarrateSelectable(id, ui, drawContext, entity);
                                if (UiAccessibility.HighContrast)
                                    Outline(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6, new ImColor8(255, 220, 0), 4, 3);
                            }
                            childHighlighted = drawContext.ChildHighlighted;
                        }
                        finally { ImGui.PopID(); }
                    }
                }
            }
            finally
            {
                UiDrawTransform.Apply(DrawList, firstVertex, UiDrawTransform.ScreenMatrix(matrix, Offset, Scale));
                this.visual = previous;
                ImGui.EndDisabled();
            }
            for (var child = entity.FirstChild; child != null; child = child.NextSibling)
                if (child.Name == "entity")
                    DrawNode(child, bounds, visual, data, instance, enabled, childHighlighted);
        }
    }

    private static float ChildExtent(AssetNode entity, Rect bounds, UiModel data,
        IReadOnlyDictionary<AssetNode, Rect> layout, CanvasViewState state, float2 spacingScale)
    {
        var height = 0f;
        foreach (var child in entity.Children("entity"))
        {
            if ((bool?)child.Property("active") == false)
                continue;
            var childBounds = layout.TryGetValue(child, out var resolved) && layout.TryGetValue(entity, out var authoredParent)
                ? new Rect(resolved.Min + bounds.Min - authoredParent.Min, resolved.Size)
                : SceneObjects.RectData(child) is { } rect ? RectTransform.From(rect).Resolve(bounds) : bounds;
            height = Math.Max(height, bounds.Max.Y - childBounds.Max.Y + Extent(child, childBounds, data, layout, state, spacingScale));
        }
        if (Component(entity, "VerticalLayoutGroup") is { } group)
            height += Number(group, "m_Padding.m_Bottom", 0, data);
        return height;
    }
    private static float Extent(AssetNode entity, Rect bounds, UiModel data, IReadOnlyDictionary<AssetNode, Rect> layout, CanvasViewState state, float2 spacingScale)
    {
        if (Component(entity, "Repeater") is { } repeat)
        {
            var source = Value(repeat, "items", Value(repeat, "source"));
            var rows = data.Lists.GetValueOrDefault(source) ?? (data.Preview ? Enumerable.Range(0, (int)Number(repeat, "previewCount", 1, data)).Select(_ => new UiModel { Parent = data, Preview = true }).ToList() : []);
            if (Value(repeat, "variableHeight") == "true")
                return rows.Sum(row => { row.Parent = data; return ChildExtent(entity, bounds, row, layout, state, spacingScale); });
            var columns = Math.Max(1, (int)Number(repeat, "columns", 1, data));
            return MathF.Ceiling(rows.Count / (float)columns) * Number(repeat, "stepY", bounds.Size.Y / spacingScale.Y, data) * spacingScale.Y;
        }
        return Math.Max(bounds.Size.Y, ChildExtent(entity, bounds, data, layout, state, spacingScale));
    }
    private static float Number(AssetNode c, string key, float fallback, UiModel model) => float.TryParse(model.Expand(Value(c, key)), CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : fallback;
    private static float Opacity(AssetNode entity, UiModel model)
    {
        var alpha = 1f;
        for (var node = entity; node != null; node = node.Parent)
        {
            if (node.Name != "entity")
                continue;
            if (Component(node, "CanvasGroup") is { } group)
                alpha *= Math.Clamp(Number(group, "alpha", 1, model), 0, 1);
            alpha *= Math.Clamp(model.Opacities.GetValueOrDefault((string?)node.Property("id") ?? "", 1), 0, 1);
        }
        return alpha;
    }
    private static ImColor8 Color(AssetNode c, UiModel model)
    {
        var value = Value(c, "color", "1 1 1 1");
        var binding = Value(c, "colorBinding");
        if (binding.Length > 0 && model.Get(binding) is string tint)
            value = tint;
        Span<float> n = stackalloc float[4];
        GameAssetCatalog.ReadNumbers(value, n);
        var opacity = c.Parent?.Name == "entity" ? Opacity(c.Parent, model) : 1;
        return new((byte)(Math.Clamp(n[0], 0, 1) * 255), (byte)(Math.Clamp(n[1], 0, 1) * 255), (byte)(Math.Clamp(n[2], 0, 1) * 255), (byte)(Math.Clamp(n[3], 0, 1) * opacity * 255));
    }
}

public sealed class CanvasViewState
{
    public bool FocusRequested { get; set; } = true;
    public string? FocusTarget { get; set; }
    internal string? FocusedSelectable;
    internal readonly Dictionary<string, float> Scroll = [];
    internal readonly Dictionary<string, (float View, float Content)> ScrollRanges = [];
    internal readonly Dictionary<string, (float2 Min, float2 Max)> ScrollRects = [], ScrollbarRects = [];
    internal string? DragTarget;
    internal float2 DragStart, DragLast;
    internal bool DragScrolling;
}
