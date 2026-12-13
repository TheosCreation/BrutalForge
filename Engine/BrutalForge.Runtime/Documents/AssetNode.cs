using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BrutalForge.Runtime.Documents;

/// <summary>A mutable value in an asset document. Edits notify the owning document hierarchy.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Documents.AssetValue.html">Open in Script Reference</seealso>.</remarks>
public abstract class AssetValue
{
    public AssetNode? Parent
    {
        get; internal set;
    }
    public abstract string Value
    {
        get; set;
    }
    public abstract void Remove();
    internal static string Text(object value) => value switch
    {
        bool boolean => boolean ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
    public static explicit operator string?(AssetValue? value) => value?.Value;
    public static explicit operator int(AssetValue value) => int.Parse(value.Value, CultureInfo.InvariantCulture);
    public static explicit operator int?(AssetValue? value) => value == null ? null : (int)value;
    public static explicit operator long(AssetValue value) => long.Parse(value.Value, CultureInfo.InvariantCulture);
    public static explicit operator long?(AssetValue? value) => value == null ? null : (long)value;
    public static explicit operator float(AssetValue value) => float.Parse(value.Value, CultureInfo.InvariantCulture);
    public static explicit operator float?(AssetValue? value) => value == null ? null : (float)value;
    public static explicit operator double(AssetValue value) => double.Parse(value.Value, CultureInfo.InvariantCulture);
    public static explicit operator double?(AssetValue? value) => value == null ? null : (double)value;
    public static explicit operator bool(AssetValue value) => value.Value switch { "1" => true, "0" => false, _ => bool.Parse(value.Value) };
    public static explicit operator bool?(AssetValue? value) => value == null ? null : (bool)value;
}

/// <summary>A named scalar property in an observable asset record.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Documents.AssetProperty.html">Open in Script Reference</seealso>.</remarks>
public class AssetProperty : AssetValue
{
    private string value;
    public string Name
    {
        get;
    }
    public AssetProperty(string name, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        this.value = Text(value);
    }
    public AssetProperty(AssetProperty source) : this(source.Name, source.Value) { }
    public override string Value
    {
        get => value;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (this.value == value)
                return;
            this.value = value;
            Parent?.PropertyChanged(this);
        }
    }
    public override void Remove() => Parent?.RemoveProperty(this);
    public override string ToString() => Value;
}

/// <summary>A JSON asset record with ordered child records and observable edits. JSON is produced when serialized.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Documents.AssetNode.html">Open in Script Reference</seealso>.</remarks>
public sealed class AssetNode : AssetValue
{
    private string name;
    private string? text;
    private AssetProperty[] values = [];
    private int valueCount;
    private List<AssetNode>? childRecords;
    private List<AssetNode> children => childRecords ??= [];
    public event EventHandler? Changed;
    public string Name
    {
        get => name;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (name == value)
                return;
            name = value;
            Notify();
        }
    }
    public bool HasChildren => childRecords is { Count: > 0 };
    public AssetNode? FirstChild => HasChildren ? childRecords![0] : null;
    public AssetNode? NextSibling
    {
        get; private set;
    }
    public AssetNode? PreviousSibling
    {
        get; private set;
    }
    public AssetNode Root
    {
        get
        {
            var root = this;
            while (root.Parent is { } parent)
                root = parent;
            return root;
        }
    }
    public override string Value
    {
        get => HasChildren ? string.Concat(children.Select(c => c.Value)) : text ?? "";
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!HasChildren && Value == value)
                return;
            ClearChildren();
            text = value;
            Notify();
        }
    }
    public AssetNode(string name, params object?[] content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        this.name = name;
        Add(content);
    }
    public AssetNode(AssetNode source) : this(source.Name)
    {
        values = new AssetProperty[source.valueCount];
        valueCount = values.Length;
        for (var i = 0; i < valueCount; i++)
            values[i] = new AssetProperty(source.values[i]) { Parent = this };
        if (source.HasChildren)
        {
            children.EnsureCapacity(source.children.Count);
            foreach (var child in source.children)
                AppendLoaded(new AssetNode(child));
        }
        else
            text = source.text;
    }
    // Private document construction: detached, validated records have no observers yet.
    internal void AppendLoaded(AssetNode child)
    {
        text = null;
        child.Parent = this;
        child.PreviousSibling = children.Count > 0 ? children[^1] : null;
        if (child.PreviousSibling != null)
            child.PreviousSibling.NextSibling = child;
        children.Add(child);
    }
    internal void AddLoadedProperty(string key, string value)
        => AddLoadedProperty(new AssetProperty(key, value));

    internal void AddLoadedProperty(AssetProperty property)
    {
        if (Property(property.Name) != null)
            throw new InvalidDataException("Duplicate record property: " + property.Name);
        if (valueCount == values.Length)
            Array.Resize(ref values, Math.Max(4, valueCount * 2));
        values[valueCount++] = property;
        property.Parent = this;
    }
    private void Notify()
    {
        for (var node = this; node != null; node = node.Parent)
            node.Changed?.Invoke(this, EventArgs.Empty);
    }
    internal void PropertyChanged(AssetProperty property) => Notify();
    internal void RemoveProperty(AssetProperty property)
    {
        var index = Array.IndexOf(values, property, 0, valueCount);
        if (index < 0)
            return;
        Array.Copy(values, index + 1, values, index, --valueCount - index);
        values[valueCount] = null!;
        property.Parent = null;
        Notify();
    }
    public AssetProperty? Property(string name)
    {
        for (var i = 0; i < valueCount; i++)
        if (values[i].Name == name)
            return values[i];
        return null;
    }
    public IEnumerable<AssetProperty> Properties()
    {
        for (var i = 0; i < valueCount; i++)
            yield return values[i];
    }
    internal ReadOnlySpan<AssetProperty> PropertySpan => values.AsSpan(0, valueCount);
    public IEnumerable<AssetProperty> Properties(string name) => Property(name) is { } value ? [value] : [];
    public void SetProperty(string name, object? value)
    {
        if (value == null)
        {
            Property(name)?.Remove();
            return;
        }
        if (Property(name) is { } property)
            property.Value = Text(value);
        else
        {
            AddLoadedProperty(name, Text(value));
            Notify();
        }
    }
    public void ReplaceProperties(IEnumerable<AssetProperty> source)
    {
        var copy = source.Select(p => new AssetProperty(p)).ToArray();
        ClearProperties();
        Add(copy);
    }
    public void ClearProperties()
    {
        for (var i = 0; i < valueCount; i++)
            values[i].Parent = null;
        Array.Clear(values);
        valueCount = 0;
        Notify();
    }
    public AssetNode? Child(string name)
    {
        if (childRecords != null)
        foreach (var child in childRecords)
        if (child.Name == name)
            return child;
        return null;
    }
    public IEnumerable<AssetNode> Children() => childRecords ?? (IEnumerable<AssetNode>)Array.Empty<AssetNode>();
    public IEnumerable<AssetNode> Children(string name)
    {
        if (childRecords != null)
        foreach (var child in childRecords)
        if (child.Name == name)
            yield return child;
    }
    public IEnumerable<AssetNode> Descendants() => Traverse(false, null);
    public IEnumerable<AssetNode> Descendants(string name) => Traverse(false, name);
    public IEnumerable<AssetNode> DescendantsAndSelf() => Traverse(true, null);
    public IEnumerable<AssetNode> DescendantsAndSelf(string name) => Traverse(true, name);
    private IEnumerable<AssetNode> Traverse(bool includeSelf, string? name)
    {
        for (var node = includeSelf ? this : FirstChild; node != null; node = node.NextInSubtree(this))
            if (name == null || node.Name == name)
                yield return node;
    }
    internal AssetNode? NextInSubtree(AssetNode root)
    {
        if (FirstChild is { } child)
            return child;
        var node = this;
        while (node != root && node.NextSibling == null)
            node = node.Parent!;
        return node == root ? null : node.NextSibling;
    }
    public IEnumerable<AssetNode> Ancestors()
    {
        for (var node = Parent; node != null; node = node.Parent)
            yield return node;
    }
    public IEnumerable<AssetNode> Ancestors(string name)
    {
        for (var node = Parent; node != null; node = node.Parent)
        if (node.Name == name)
            yield return node;
    }
    public IEnumerable<AssetNode> AncestorsAndSelf()
    {
        for (var node = this; node != null; node = node.Parent)
            yield return node;
    }
    public IEnumerable<AssetNode> AncestorsAndSelf(string name)
    {
        for (var node = this; node != null; node = node.Parent)
        if (node.Name == name)
            yield return node;
    }
    public IEnumerable<AssetNode> SiblingsBefore(string? name = null) => Parent?.Children().TakeWhile(n => n != this).Where(n => name == null || n.Name == name) ?? [];
    public IEnumerable<AssetNode> SiblingsAfter(string? name = null) => Parent?.Children().SkipWhile(n => n != this).Skip(1).Where(n => name == null || n.Name == name) ?? [];
    private void Insert(int index, AssetNode child)
    {
        if (ReferenceEquals(child, this))
            throw new InvalidOperationException("A record cannot own itself.");
        var copy = child.Parent != null;
        if (!copy)
        for (var ancestor = Parent; ancestor != null; ancestor = ancestor.Parent)
        if (ancestor == child)
        {
            copy = true;
            break;
        }
        if (copy)
            child = new(child);
        text = null;
        child.PreviousSibling = index > 0 ? children[index - 1] : null;
        child.NextSibling = index < children.Count ? children[index] : null;
        if (child.PreviousSibling != null)
            child.PreviousSibling.NextSibling = child;
        if (child.NextSibling != null)
            child.NextSibling.PreviousSibling = child;
        child.Parent = this;
        children.Insert(index, child);
        Notify();
    }
    internal void Append(AssetNode child) => Insert(children.Count, child);
    public void Add(params object?[] content)
    {
        foreach (var item in content)
        {
            if (item == null)
                continue;
            if (item is AssetProperty property)
            {
                if (Property(property.Name) != null)
                    throw new InvalidDataException("Duplicate record property: " + property.Name);
                if (property.Parent != null)
                    property = new(property);
                if (valueCount == values.Length)
                    Array.Resize(ref values, Math.Max(4, valueCount * 2));
                property.Parent = this;
                values[valueCount++] = property;
                Notify();
            }
            else if (item is AssetNode node)
                Append(node);
            else if (item is string text)
            {
                if (HasChildren)
                    throw new InvalidDataException("A record cannot contain both text and child records.");
                this.text = (this.text ?? "") + text;
                Notify();
            }
            else if (item is IEnumerable sequence)
            foreach (var value in sequence.Cast<object?>().ToArray())
                Add(value);
            else
                Add(Text(item));
        }
    }
    public void ClearChildren()
    {
        foreach (var child in Children())
        {
            child.Parent = null;
            child.PreviousSibling = null;
            child.NextSibling = null;
        }
        childRecords?.Clear();
        text = null;
        Notify();
    }
    public void ReplaceChildren(object? content)
    {
        var snapshot = new AssetNode("snapshot", content);
        ClearChildren();
        if (snapshot.HasChildren)
            Add(snapshot.Children());
        else
            Value = snapshot.Value;
    }
    public void InsertAfter(AssetNode node)
    {
        var parent = Parent ?? throw new InvalidOperationException("Detached record has no siblings.");
        parent.Insert(parent.children.IndexOf(this) + 1, node);
    }
    public void AddFirst(AssetNode node) => Insert(0, node);
    public void AddFirst(IEnumerable<AssetNode> nodes)
    {
        var index = 0;
        foreach (var node in nodes.ToArray())
            Insert(index++, node);
    }
    public void InsertBefore(AssetNode node)
    {
        var parent = Parent ?? throw new InvalidOperationException("Detached record has no siblings.");
        parent.Insert(parent.children.IndexOf(this), node);
    }
    public override void Remove()
    {
        if (Parent is not { } parent)
            return;
        var index = parent.children.IndexOf(this);
        if (PreviousSibling != null)
            PreviousSibling.NextSibling = NextSibling;
        if (NextSibling != null)
            NextSibling.PreviousSibling = PreviousSibling;
        parent.children.RemoveAt(index);
        Parent = null;
        PreviousSibling = null;
        NextSibling = null;
        parent.Notify();
    }
    public void ReplaceWith(AssetNode replacement)
    {
        var parent = Parent ?? throw new InvalidOperationException("Cannot replace a detached record.");
        var index = parent.children.IndexOf(this);
        Remove();
        parent.Insert(index, replacement);
    }
    public void ReplaceWith(IEnumerable<AssetNode> replacements)
    {
        var snapshot = replacements.ToArray();
        var parent = Parent ?? throw new InvalidOperationException("Cannot replace a detached record.");
        var index = parent.children.IndexOf(this);
        Remove();
        foreach (var node in snapshot)
            parent.Insert(index++, node);
    }
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { MaxDepth = 512 }))
            WriteJson(writer);
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }
    private void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("kind"u8, Name);
        writer.WriteStartObject("properties"u8);
        foreach (var property in Properties())
            writer.WriteString(property.Name, property.Value);
        writer.WriteEndObject();
        writer.WriteStartArray("children"u8);
        foreach (var child in Children())
            child.WriteJson(writer);
        writer.WriteEndArray();
        if (!string.IsNullOrEmpty(text))
            writer.WriteString("value"u8, text);
        writer.WriteEndObject();
    }
    public override string ToString() => ToJson();
    public static bool DeepEquals(AssetNode? left, AssetNode? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left == null || right == null || left.Name != right.Name || left.valueCount != right.valueCount || (left.childRecords?.Count ?? 0) != (right.childRecords?.Count ?? 0))
            return false;
        for (var i = 0; i < left.valueCount; i++)
        if (right.Property(left.values[i].Name)?.Value != left.values[i].Value)
            return false;
        if (!left.HasChildren && left.Value != right.Value)
            return false;
        if (left.childRecords != null)
        for (var i = 0; i < left.childRecords.Count; i++)
        if (!DeepEquals(left.childRecords[i], right.childRecords![i]))
            return false;
        return true;
    }
    public static AssetNode Parse(string json)
    {
        if (json.Length > 32 * 1024 * 1024)
            throw new InvalidDataException("Record message exceeds the size limit.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
        FlatAsset.CheckDuplicateProperties(document.RootElement);
        if (document.RootElement.TryGetProperty("format"u8, out _))
            return AssetDocument.ParseJson(Encoding.UTF8.GetBytes(json));
        AssetNode Read(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("kind"u8, out var kind) || kind.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Expected a JSON asset record.");
            var node = new AssetNode(kind.GetString()!);
            foreach (var item in value.EnumerateObject())
            if (item.Name is not ("kind" or "properties" or "children" or "value"))
                throw new InvalidDataException("Unknown record member: " + item.Name);
            if (value.TryGetProperty("properties"u8, out var props))
            foreach (var property in props.EnumerateObject())
                node.Add(new AssetProperty(property.Name, property.Value.GetString()!));
            if (value.TryGetProperty("value"u8, out var text))
                node.Value = text.GetString()!;
            if (value.TryGetProperty("children"u8, out var records))
            foreach (var child in records.EnumerateArray())
            {
                if (value.TryGetProperty("value"u8, out _))
                    throw new InvalidDataException("A record cannot contain both a value and children.");
                node.Add(Read(child));
            }
            return node;
        }
        return Read(document.RootElement);
    }
    public static AssetNode Load(string path) => AssetDocument.Read(path);
    public void Save(string path) => AssetDocument.Save(path, this);
}

/// <summary>Asset Node Collections.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Documents.AssetNodeCollections.html">Open in Script Reference</seealso>.</remarks>
public static class AssetNodeCollections
{
    public static IEnumerable<AssetNode> Children(this IEnumerable<AssetNode> nodes) => nodes.SelectMany(n => n.Children());
    public static IEnumerable<AssetNode> Children(this IEnumerable<AssetNode> nodes, string name) => nodes.SelectMany(n => n.Children(name));
    public static IEnumerable<AssetProperty> Properties(this IEnumerable<AssetNode> nodes) => nodes.SelectMany(n => n.Properties());
    public static IEnumerable<AssetProperty> Properties(this IEnumerable<AssetNode> nodes, string name) => nodes.SelectMany(n => n.Properties(name));
    public static void Remove<T>(this IEnumerable<T> values) where T : AssetValue
    {
        foreach (var value in values.ToArray())
            value.Remove();
    }
}
