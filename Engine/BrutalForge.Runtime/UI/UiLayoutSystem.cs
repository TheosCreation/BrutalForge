using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Ui Layout System.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.UI.UiLayoutSystem.html">Open in Script Reference</seealso>.</remarks>
public static class UiLayoutSystem
{
    private static readonly ConditionalWeakTable<AssetNode, ResolvedLayout> resolvedLayouts = new();
    private sealed class ResolvedLayout
    {
        private IReadOnlyDictionary<AssetNode, Rect>? referenceBounds;
        private IReadOnlyDictionary<AssetNode, Rect>? viewportBounds;
        private float2? viewportSize;
        public ResolvedLayout(AssetNode root) => root.Changed += (_, _) => { referenceBounds = null; viewportBounds = null; viewportSize = null; };
        public IReadOnlyDictionary<AssetNode, Rect> Get(AssetNode root, float2? canvasSize)
        {
            if (canvasSize is null || canvasSize.Value == new float2(1920, 1080))
                return referenceBounds ??= Calculate(root);
            if (viewportBounds != null && viewportSize == canvasSize)
                return viewportBounds;
            viewportSize = canvasSize;
            return viewportBounds = Calculate(root, canvasSize);
        }
    }
    private readonly record struct Measure(float2 Min, float2 Preferred, float2 Flexible);
    private sealed record Group(AssetNode Component, bool Vertical, bool Grid = false);

    public static IReadOnlyDictionary<AssetNode, Rect> Calculate(AssetNode document, float2? canvasSize = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var result = new Dictionary<AssetNode, Rect>();
        var rootBounds = new Rect(float2.Zero, canvasSize ?? new float2(1920, 1080));
        var reference = CanvasSettings.From(document).ReferenceResolution;
        var spacingScale = new float2(rootBounds.Size.X / reference.X, rootBounds.Size.Y / reference.Y);
        foreach (var root in document.Children("entity"))
            Layout(root, rootBounds);
        return result;

        void Layout(AssetNode entity, Rect parent, Rect? assigned = null, bool repeated = false)
        {
            repeated |= entity.Children("component").Any(c => BuiltinComponents.Normalize((string?)c.Property("type") ?? "") == "Engine.UI.Repeater");
            var authored = SceneObjects.RectData(entity) is { } data ? RectTransform.From(data) : null;
            if (repeated && authored != null)
            {
                authored.Position *= spacingScale;
                authored.SizeDelta *= spacingScale;
            }
            var rect = assigned ?? authored?.Resolve(parent) ?? parent;
            if (ContentFitter(entity) is { } fitter)
            {
                var content = ContentSizes(entity, rect, spacingScale);
                float2 size = rect.Size;
                var horizontalFit = Fit(fitter, "m_HorizontalFit");
                var verticalFit = Fit(fitter, "m_VerticalFit");
                if (horizontalFit != 0)
                    size.X = Axis(horizontalFit == 1 ? content.Min : content.Preferred, true);
                if (verticalFit != 0)
                    size.Y = Axis(verticalFit == 1 ? content.Min : content.Preferred, false);
                rect = Resize(rect, size, entity);
            }
            result[entity] = rect;
            var children = entity.Children("entity").ToArray();
            var group = GetGroup(entity);
            var arranged = group == null ? null : Arrange(entity, rect, children, group, spacingScale);
            for (var i = 0; i < children.Length; i++)
                Layout(children[i], rect, arranged != null && arranged.TryGetValue(children[i], out var bounds) ? bounds : null, repeated);
        }
    }

    /// <summary>Returns the cached layout bounds for a document at the specified canvas size.</summary>
    /// <param name="document">The scene document root.</param>
    /// <param name="canvasSize">The logical canvas size, or <see langword="null"/> for the reference size.</param>
    /// <returns>The resolved bounds for each laid-out entity.</returns>
    public static IReadOnlyDictionary<AssetNode, Rect> ResolveAll(AssetNode document, float2? canvasSize = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return resolvedLayouts.GetValue(document, static key => new ResolvedLayout(key)).Get(document, canvasSize);
    }

    public static Rect Resolve(AssetNode entity)
    {
        var root = entity.Root;
        var layout = ResolveAll(root);
        return layout.TryGetValue(entity, out var rect) ? rect : SceneObjects.ResolveRectWithoutLayout(entity);
    }

    public static bool ControlsChildAxis(AssetNode entity, bool horizontal)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (IsIgnored(entity))
            return false;
        var parent = entity.Parent;
        if (parent == null || parent.Name != "entity" || GetGroup(parent) is not { } group)
            return false;
        if (group.Grid)
            return true;
        return Bool(group.Component, horizontal ? "m_ChildControlWidth" : "m_ChildControlHeight", true)
            || Bool(group.Component, horizontal ? "m_ChildForceExpandWidth" : "m_ChildForceExpandHeight", true);
    }

    private static Rect AuthoredRect(AssetNode entity, Rect parent)
        => SceneObjects.RectData(entity) is { } data ? RectTransform.From(data).Resolve(parent) : parent;

    private static Rect Resize(Rect rect, float2 size, AssetNode entity)
    {
        float2 pivot = SceneObjects.RectData(entity) is { } data ? RectTransform.From(data).Pivot : new float2(.5f);
        return new(rect.Min + (rect.Size - size) * pivot, size);
    }

    private static Measure ContentSizes(AssetNode entity, Rect bounds, float2 spacingScale)
    {
        if (GetGroup(entity) is { } group)
            return GroupSizes(entity, bounds, group, spacingScale);
        float2 min = float2.Zero;
        float2 preferred = float2.Zero;
        foreach (var child in entity.Children("entity"))
        {
            if (IsIgnored(child))
                continue;
            var childBounds = AuthoredRect(child, bounds);
            var childMeasure = MeasureChild(child, bounds, spacingScale);
            preferred = float2.Max(preferred, childMeasure.Preferred);
            min = float2.Max(min, childMeasure.Min);
            preferred = float2.Max(preferred, new float2(Math.Max(0, childBounds.Max.X - bounds.Min.X), Math.Max(0, childBounds.Max.Y - bounds.Min.Y)));
        }
        return new(min, preferred, float2.Zero);
    }

    private static Measure GroupSizes(AssetNode entity, Rect bounds, Group group, float2 spacingScale)
    {
        if (group.Grid)
            return GridSizes(entity, bounds, group);
        var children = entity.Children("entity").Where(c => !IsIgnored(c)).ToArray();
        var padding = Padding(group.Component);
        var horizontal = !group.Vertical;
        var mainMin = 0f;
        var mainPreferred = 0f;
        var crossMin = 0f;
        var crossPreferred = 0f;
        for (var i = 0; i < children.Length; i++)
        {
            var measure = MeasureChild(children[i], bounds, spacingScale);
            var controlMain = Bool(group.Component, horizontal ? "m_ChildControlWidth" : "m_ChildControlHeight", true);
            var controlCross = Bool(group.Component, horizontal ? "m_ChildControlHeight" : "m_ChildControlWidth", true);
            float2 authored = AuthoredRect(children[i], bounds).Size;
            var mainMinValue = controlMain ? Axis(measure.Min, horizontal) : Axis(authored, horizontal);
            var mainPreferredValue = controlMain ? Axis(measure.Preferred, horizontal) : Axis(authored, horizontal);
            var crossMinValue = controlCross ? Axis(measure.Min, !horizontal) : Axis(authored, !horizontal);
            var crossPreferredValue = controlCross ? Axis(measure.Preferred, !horizontal) : Axis(authored, !horizontal);
            mainMin += mainMinValue;
            mainPreferred += mainPreferredValue;
            crossMin = Math.Max(crossMin, crossMinValue);
            crossPreferred = Math.Max(crossPreferred, crossPreferredValue);
        }
        var spacing = children.Length > 1 ? Spacing(group.Component, group.Vertical, spacingScale) * (children.Length - 1) : 0;
        mainMin += spacing;
        mainPreferred += spacing;
        float2 min = group.Vertical
            ? new float2(padding.Left + padding.Right + crossMin, padding.Top + padding.Bottom + mainMin)
            : new float2(padding.Left + padding.Right + mainMin, padding.Top + padding.Bottom + crossMin);
        float2 preferred = group.Vertical
            ? new float2(padding.Left + padding.Right + crossPreferred, padding.Top + padding.Bottom + mainPreferred)
            : new float2(padding.Left + padding.Right + mainPreferred, padding.Top + padding.Bottom + crossPreferred);
        var own = Element(entity);
        if (own.Min.X >= 0)
            min.X = Math.Max(min.X, own.Min.X);
        if (own.Min.Y >= 0)
            min.Y = Math.Max(min.Y, own.Min.Y);
        if (own.Preferred.X >= 0)
            preferred.X = Math.Max(min.X, own.Preferred.X);
        if (own.Preferred.Y >= 0)
            preferred.Y = Math.Max(min.Y, own.Preferred.Y);
        return new(min, preferred, float2.Zero);
    }

    private static Measure GridSizes(AssetNode entity, Rect bounds, Group group)
    {
        var children = entity.Children("entity").Count(c => !IsIgnored(c));
        var padding = Padding(group.Component);
        float2 cell = GridCellSize(group.Component);
        float2 spacing = GridSpacing(group.Component);
        var (columns, rows) = GridDimensions(group.Component, children, bounds, padding, cell, spacing);
        float2 size = new float2(
            padding.Left + padding.Right + columns * cell.X + Math.Max(0, columns - 1) * spacing.X,
            padding.Top + padding.Bottom + rows * cell.Y + Math.Max(0, rows - 1) * spacing.Y);
        var own = Element(entity);
        return new(float2.Max(size, new(Math.Max(0, own.Min.X), Math.Max(0, own.Min.Y))),
            new(Math.Max(size.X, own.Preferred.X), Math.Max(size.Y, own.Preferred.Y)), float2.Zero);
    }

    private static Measure MeasureChild(AssetNode entity, Rect parent, float2 spacingScale)
    {
        var bounds = AuthoredRect(entity, parent);
        float2 size = bounds.Size;
        if (ContentFitter(entity) is { } fitter)
        {
            var content = ContentSizes(entity, bounds, spacingScale);
            var horizontalFit = Fit(fitter, "m_HorizontalFit");
            var verticalFit = Fit(fitter, "m_VerticalFit");
            if (horizontalFit != 0)
                size.X = Axis(horizontalFit == 1 ? content.Min : content.Preferred, true);
            if (verticalFit != 0)
                size.Y = Axis(verticalFit == 1 ? content.Min : content.Preferred, false);
        }
        else if (GetGroup(entity) is { } group)
        {
            size = GroupSizes(entity, bounds, group, spacingScale).Preferred;
        }
        var element = Element(entity);
        float2 preferredSize = new float2(element.Preferred.X >= 0 ? element.Preferred.X : size.X, element.Preferred.Y >= 0 ? element.Preferred.Y : size.Y);
        float2 min = new float2(element.Min.X >= 0 ? element.Min.X : preferredSize.X, element.Min.Y >= 0 ? element.Min.Y : preferredSize.Y);
        min = float2.Max(float2.Zero, min);
        preferredSize = float2.Max(preferredSize, min);
        return new(min, preferredSize, new(Math.Max(0, element.Flexible.X), Math.Max(0, element.Flexible.Y)));
    }

    private static Dictionary<AssetNode, Rect> Arrange(AssetNode entity, Rect bounds, AssetNode[] allChildren, Group group, float2 spacingScale)
    {
        if (group.Grid)
            return ArrangeGrid(bounds, allChildren, group);
        var children = allChildren.Where(c => !IsIgnored(c)).ToArray();
        var arranged = new Dictionary<AssetNode, Rect>();
        if (children.Length == 0)
            return arranged;
        if (Bool(group.Component, "m_ReverseArrangement", false))
            Array.Reverse(children);
        var vertical = group.Vertical;
        var padding = Padding(group.Component);
        var horizontalAlignment = Alignment(group.Component) % 3;
        var verticalAlignment = Alignment(group.Component) / 3;
        var left = bounds.Min.X + padding.Left;
        var right = bounds.Max.X - padding.Right;
        var bottom = bounds.Min.Y + padding.Bottom;
        var top = bounds.Max.Y - padding.Top;
        var availableMain = vertical ? Math.Max(0, top - bottom) : Math.Max(0, right - left);
        var availableCross = vertical ? Math.Max(0, right - left) : Math.Max(0, top - bottom);
        var spacing = Spacing(group.Component, vertical, spacingScale);
        var controlMain = Bool(group.Component, vertical ? "m_ChildControlHeight" : "m_ChildControlWidth", true);
        var controlCross = Bool(group.Component, vertical ? "m_ChildControlWidth" : "m_ChildControlHeight", true);
        var expandMain = Bool(group.Component, vertical ? "m_ChildForceExpandHeight" : "m_ChildForceExpandWidth", true);
        var expandCross = Bool(group.Component, vertical ? "m_ChildForceExpandWidth" : "m_ChildForceExpandHeight", true);
        var sizes = new float[children.Length];
        var minimums = new float[children.Length];
        var flexible = new float[children.Length];
        var total = 0f;
        var totalFlexible = 0f;
        for (var i = 0; i < children.Length; i++)
        {
            var measure = MeasureChild(children[i], bounds, spacingScale);
            float2 authored = AuthoredRect(children[i], bounds).Size;
            minimums[i] = controlMain ? Axis(measure.Min, !vertical) : Axis(authored, !vertical);
            var preferred = controlMain ? Axis(measure.Preferred, !vertical) : Axis(authored, !vertical);
            sizes[i] = Math.Max(minimums[i], preferred);
            flexible[i] = controlMain ? Axis(measure.Flexible, !vertical) : 0;
            if (expandMain)
                flexible[i] = Math.Max(1, flexible[i]);
            total += sizes[i];
            totalFlexible += flexible[i];
        }
        // Fixed-size scroll rows deliberately overflow. Controlled/expanded
        // boxes instead reserve child minimums before accepting a large gap.
        var constrained = controlMain || expandMain;
        if (constrained && children.Length > 1 && spacing > 0)
            spacing = Math.Min(spacing, Math.Max(0, availableMain - minimums.Sum()) / (children.Length - 1));
        var mainAvailable = Math.Max(0, availableMain - spacing * (children.Length - 1));
        var extra = mainAvailable - total;
        if (extra > 0 && totalFlexible > 0)
            for (var i = 0; i < sizes.Length; i++)
                sizes[i] += extra * flexible[i] / totalFlexible;
        else if (extra < 0)
        {
            var shrinkable = sizes.Select((size, index) => Math.Max(0, size - minimums[index])).Sum();
            if (shrinkable > 0)
            {
                var deficit = Math.Min(-extra, shrinkable);
                for (var i = 0; i < sizes.Length; i++)
                    sizes[i] -= deficit * Math.Max(0, sizes[i] - minimums[i]) / shrinkable;
            }
        }
        if (constrained && sizes.Sum() is var occupied && occupied > mainAvailable && occupied > 0)
            for (var i = 0; i < sizes.Length; i++)
                sizes[i] *= mainAvailable / occupied;
        var used = sizes.Sum() + spacing * (children.Length - 1);
        var mainFree = Math.Max(0, availableMain - used);
        var mainAlignment = vertical ? verticalAlignment / 2f : horizontalAlignment / 2f;
        var cursor = vertical ? top - mainFree * mainAlignment : left + mainFree * mainAlignment;
        for (var i = 0; i < children.Length; i++)
        {
            var child = children[i];
            var measure = MeasureChild(child, bounds, spacingScale);
            var authored = AuthoredRect(child, bounds);
            var crossMin = Axis(measure.Min, vertical);
            var crossPreferred = Axis(measure.Preferred, vertical);
            var crossSize = controlCross ? Math.Max(crossMin, crossPreferred) : Axis(authored.Size, vertical);
            var crossFlexible = controlCross ? Axis(measure.Flexible, vertical) : 0;
            if (expandCross)
                crossFlexible = Math.Max(1, crossFlexible);
            if (crossFlexible > 0)
                crossSize += Math.Max(0, availableCross - crossSize) * crossFlexible / Math.Max(1, crossFlexible);
            if (crossSize > availableCross && crossMin < crossSize)
                crossSize = Math.Max(crossMin, availableCross);
            if (controlCross || expandCross)
                crossSize = Math.Min(crossSize, availableCross);
            var crossFree = availableCross - crossSize;
            var crossAlignment = vertical ? horizontalAlignment / 2f : verticalAlignment / 2f;
            Rect childBounds;
            if (vertical)
            {
                var x = left + crossFree * crossAlignment;
                var y = cursor - sizes[i];
                childBounds = new(new(x, y), new(crossSize, sizes[i]));
                cursor = y - spacing;
            }
            else
            {
                var y = top - crossFree * crossAlignment - crossSize;
                childBounds = new(new(cursor, y), new(sizes[i], crossSize));
                cursor += sizes[i] + spacing;
            }
            arranged[child] = childBounds;
        }
        return arranged;
    }

    private static Dictionary<AssetNode, Rect> ArrangeGrid(Rect bounds, AssetNode[] allChildren, Group group)
    {
        var children = allChildren.Where(c => !IsIgnored(c)).ToArray();
        var arranged = new Dictionary<AssetNode, Rect>();
        if (children.Length == 0)
            return arranged;
        var component = group.Component;
        var padding = Padding(component);
        float2 cell = GridCellSize(component);
        float2 spacing = GridSpacing(component);
        var (columns, rows) = GridDimensions(component, children.Length, bounds, padding, cell, spacing);
        var gridWidth = columns * cell.X + Math.Max(0, columns - 1) * spacing.X;
        var gridHeight = rows * cell.Y + Math.Max(0, rows - 1) * spacing.Y;
        var availableWidth = Math.Max(0, bounds.Size.X - padding.Left - padding.Right);
        var availableHeight = Math.Max(0, bounds.Size.Y - padding.Top - padding.Bottom);
        var align = Alignment(component);
        var offsetX = Math.Max(0, availableWidth - gridWidth) * (align % 3) / 2f;
        var offsetY = Math.Max(0, availableHeight - gridHeight) * (align / 3) / 2f;
        var startAxis = (int)Number(component, "m_StartAxis", 0);
        if (startAxis is not (0 or 1))
            throw new InvalidDataException("Invalid UI grid start axis.");
        var corner = (int)Number(component, "m_StartCorner", 0);
        if (corner is < 0 or > 3)
            throw new InvalidDataException("Invalid UI grid start corner.");
        var fromRight = corner is 1 or 3;
        var fromBottom = corner is 2 or 3;
        var left = bounds.Min.X + padding.Left + offsetX;
        var top = bounds.Max.Y - padding.Top - offsetY;
        var bottom = bounds.Min.Y + padding.Bottom + offsetY;
        for (var i = 0; i < children.Length; i++)
        {
            var column = startAxis == 0 ? i % columns : i / rows;
            var row = startAxis == 0 ? i / columns : i % rows;
            if (fromRight)
                column = columns - 1 - column;
            if (fromBottom)
                row = rows - 1 - row;
            var x = left + column * (cell.X + spacing.X);
            var y = fromBottom ? bottom + row * (cell.Y + spacing.Y) : top - (row + 1) * cell.Y - row * spacing.Y;
            arranged[children[i]] = new(new(x, y), cell);
        }
        return arranged;
    }

    private static (int Columns, int Rows) GridDimensions(AssetNode component, int count, Rect bounds, (float Left, float Right, float Top, float Bottom) padding, float2 cell, float2 spacing)
    {
        if (count == 0)
            return (0, 0);
        var constraint = (int)Number(component, "m_Constraint", 0);
        var constraintCount = Math.Max(1, (int)Number(component, "m_ConstraintCount", 2));
        var axis = (int)Number(component, "m_StartAxis", 0);
        int FitCount(float available, float size, float gap)
            => size + gap <= 0 ? 1 : Math.Clamp((int)MathF.Floor((available + gap) / (size + gap)), 1, count);
        if (constraint == 1)
        {
            var columns = constraintCount;
            return (columns, (count + columns - 1) / columns);
        }
        if (constraint == 2)
        {
            var rows = constraintCount;
            return ((count + rows - 1) / rows, rows);
        }
        if (constraint != 0 || axis is not (0 or 1))
            throw new InvalidDataException("Invalid UI grid constraint.");
        if (axis == 0)
        {
            var columns = FitCount(bounds.Size.X - padding.Left - padding.Right, cell.X, spacing.X);
            return (columns, (count + columns - 1) / columns);
        }
        else
        {
            var rows = FitCount(bounds.Size.Y - padding.Top - padding.Bottom, cell.Y, spacing.Y);
            return ((count + rows - 1) / rows, rows);
        }
    }

    private static float2 GridCellSize(AssetNode component) => RectTransform.Read(Field(component, "m_CellSize"), float2.Zero);
    private static float2 GridSpacing(AssetNode component) => RectTransform.Read(Field(component, "m_Spacing"), float2.Zero);
    private static string? Field(AssetNode component, string name) => component.Children("field").FirstOrDefault(f => (string?)f.Property("name") == name)?.Value;

    private static Group? GetGroup(AssetNode entity)
    {
        var component = entity.Children("component").FirstOrDefault(c => Enabled(c) && ((string?)c.Property("type") is "Engine.UI.VerticalLayoutGroup" or "Engine.UI.HorizontalLayoutGroup" or "Engine.UI.GridLayoutGroup"));
        if (component == null)
            return null;
        var type = (string?)component.Property("type");
        return new(component, type == "Engine.UI.VerticalLayoutGroup", type == "Engine.UI.GridLayoutGroup");
    }

    private static AssetNode? ContentFitter(AssetNode entity)
        => entity.Children("component").FirstOrDefault(c => Enabled(c) && (string?)c.Property("type") == "Engine.UI.ContentSizeFitter");

    // Inactive children take no room, as in Unity: a layout group closes up around rows that are switched off.
    private static bool IsIgnored(AssetNode entity) => (bool?)entity.Property("active") == false
        || Bool(EntityComponent(entity, "Engine.UI.LayoutElement"), "m_IgnoreLayout", false);

    private static Measure Element(AssetNode entity)
    {
        var component = EntityComponent(entity, "Engine.UI.LayoutElement");
        return new(
            new(Number(component, "m_MinWidth", -1), Number(component, "m_MinHeight", -1)),
            new(Number(component, "m_PreferredWidth", -1), Number(component, "m_PreferredHeight", -1)),
            new(Number(component, "m_FlexibleWidth", -1), Number(component, "m_FlexibleHeight", -1)));
    }

    private static AssetNode? EntityComponent(AssetNode entity, string type)
        => entity.Children("component").FirstOrDefault(c => Enabled(c) && (string?)c.Property("type") == type);

    private static bool Enabled(AssetNode component)
    {
        if ((bool?)component.Property("enabled") == false)
            return false;
        var value = FieldValue(component, "m_Enabled");
        return value == null ? true : bool.TryParse(value, out var enabled) ? enabled : throw new InvalidDataException("Invalid UI component enabled state.");
    }

    private static (float Left, float Right, float Top, float Bottom) Padding(AssetNode component)
        => (Number(component, "m_Padding.m_Left", 0), Number(component, "m_Padding.m_Right", 0), Number(component, "m_Padding.m_Top", 0), Number(component, "m_Padding.m_Bottom", 0));

    private static float Spacing(AssetNode component, bool vertical, float2 scale)
        => Number(component, "m_Spacing", 0) * (vertical ? scale.Y : scale.X);
    private static int Alignment(AssetNode component)
    {
        var text = FieldValue(component, "m_ChildAlignment");
        var value = text != null && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric)
            ? numeric
            : text != null && Enum.TryParse<UiChildAlignment>(text, true, out var alignment) ? (int)alignment
            : text == null ? 0 : throw new InvalidDataException("Invalid UI layout alignment.");
        return value is >= 0 and <= 8 ? value : throw new InvalidDataException("Invalid UI layout alignment.");
    }
    private static int Fit(AssetNode component, string field)
    {
        var value = (int)Number(component, field, 0);
        return value is 0 or 1 or 2 ? value : throw new InvalidDataException($"Invalid UI content size fit for '{field}'.");
    }
    private static bool Bool(AssetNode? component, string field, bool fallback)
    {
        var value = component == null ? null : FieldValue(component, field);
        return value == null ? fallback : bool.TryParse(value, out var parsed) ? parsed : throw new InvalidDataException($"Invalid UI layout value for '{field}'.");
    }

    private static float Number(AssetNode? component, string field, float fallback)
    {
        var value = component == null ? null : FieldValue(component, field);
        if (value == null || !float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !float.IsFinite(parsed))
            return value == null ? fallback : throw new InvalidDataException($"Invalid UI layout value for '{field}'.");
        return parsed;
    }

    private static string? FieldValue(AssetNode component, string name)
        => component.Children().FirstOrDefault(node => node.Name is "field" or "property" && (string?)node.Property("name") == name)?.Value;

    private static float Axis(float2 value, bool horizontal) => horizontal ? value.X : value.Y;
}
