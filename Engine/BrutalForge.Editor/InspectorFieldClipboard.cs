using System.Globalization;
using System.Text;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal sealed record InspectorFieldCopy(string Type, AssetNode Data)
{
    private const string Prefix = "BRUTAL_FIELD_V1\n";
    internal string Encode() => Prefix + Type + "\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes(Data.ToJson()));
    internal bool Matches(AssetNode field) => CanonicalType(Type) == TypeOf(field);
    internal static AssetNode ValueField(string name, string kind, string value) =>
        new("field", new AssetProperty("name", name), new AssetProperty("kind", kind), value);
    internal static AssetNode ReferenceField(string name, string kind, string? reference)
    {
        var field = ValueField(name, kind, "");
        if (reference != null)
            field.SetProperty("ref", reference);
        return field;
    }
    internal static string Format(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    internal static string Format(float2 value) => FormattableString.Invariant($"{value.X:R} {value.Y:R}");
    internal static string Format(float3 value) => FormattableString.Invariant($"{value.X:R} {value.Y:R} {value.Z:R}");
    internal static float ReadFloat(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !float.IsFinite(value))
            throw new InvalidDataException("Copied field does not contain a finite number.");
        return value;
    }
    internal static float2 ReadVector2(string text)
    {
        var values = ReadVector(text, 2);
        return new(values[0], values[1]);
    }
    internal static float3 ReadVector3(string text)
    {
        var values = ReadVector(text, 3);
        return new(values[0], values[1], values[2]);
    }
    private static float[] ReadVector(string text, int count)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != count)
            throw new InvalidDataException($"Copied field needs {count} coordinates.");
        return parts.Select(ReadFloat).ToArray();
    }

    internal static InspectorFieldCopy? Parse(string text)
    {
        if (text.Length > 32 * 1024 * 1024 || !text.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var separator = text.IndexOf('\n', Prefix.Length);
        if (separator < 0)
            return null;
        var type = text[Prefix.Length..separator];
        if (type.Length == 0 || type.Contains('\r') || type.Contains('\n'))
            return null;
        try
        {
            var data = AssetNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(text[(separator + 1)..])));
            var copy = new InspectorFieldCopy(type, data);
            return copy.Matches(data) ? copy : null;
        }
        catch (Exception error) when (error is FormatException or InvalidDataException or System.Text.Json.JsonException or ArgumentException)
        {
            return null;
        }
    }

    internal static string? TypeOf(AssetNode field)
    {
        if (field.Property("assetType") is { } asset)
            return "asset:" + asset.Value;
        if (field.Property("componentType") is { } component)
            return "component:" + component.Value;
        if (field.Property("embeddedAssetType") is { } embedded)
            return "embedded:" + embedded.Value;
        if (field.Property("memberType") is { } member)
            return "member:" + member.Value + "|" + ((string?)field.Property("referenceOverride") ?? "") + "|" + ((string?)field.Property("assetType") ?? "") + "|" + ((string?)field.Property("componentType") ?? "");
        var kind = (string?)field.Property("kind") ?? (string?)field.Property("type");
        if (string.IsNullOrWhiteSpace(kind) || kind.Equals("ObjectReference", StringComparison.OrdinalIgnoreCase))
            return null;
        if (kind.Equals("enum", StringComparison.OrdinalIgnoreCase))
        {
            var choices = InspectorEnums.Choices(field).Select(choice => choice.Value).ToArray();
            return choices.Length > 0 ? "enum:" + string.Join('|', choices) : null;
        }
        var normalized = NativeNumericsSerialization.CanonicalKind(kind);
        var type = normalized switch
        {
            "boolean" => "bool",
            "integer" => "int",
            "single" or "range" => "float",
            "object" => null,
            _ => normalized
        };
        return type == null ? null : "value:" + type;
    }
    private static string CanonicalType(string type) => type.StartsWith("value:", StringComparison.Ordinal)
        ? "value:" + NativeNumericsSerialization.CanonicalKind(type["value:".Length..]) : type;

    internal void ApplyTo(AssetNode target)
    {
        if (!Matches(target))
            throw new InvalidOperationException("Paste only works between fields of the same type.");
        target.SetProperty("ref", Data.Property("ref")?.Value);
        target.SetProperty("null", Data.Property("null")?.Value);
        target.ClearChildren();
        if (Data.HasChildren)
            target.Add(Data.Children().Select(child => new AssetNode(child)));
        else
            target.Value = Data.Value;
    }
}

public sealed partial class EditorApp
{
    private static InspectorFieldCopy? ReadFieldClipboard() => InspectorFieldCopy.Parse(Encoding.UTF8.GetString(ImGui.GetClipboardText()));

    private void InspectorFieldContextMenu(AssetNode field, Action? edited = null, Action<InspectorFieldCopy>? paste = null)
    {
        if (InspectorFieldCopy.TypeOf(field) == null || !ImGui.BeginPopupContextItem("##field-clipboard"u8, ImGuiPopupFlags.MouseButtonRight))
            return;
        if (ImGui.MenuItem("Copy Field"u8))
            ImGui.SetClipboardText(U8.Get(new InspectorFieldCopy(InspectorFieldCopy.TypeOf(field)!, new AssetNode(field)).Encode()));
        var copy = ReadFieldClipboard();
        ImGui.BeginDisabled(copy == null || !copy.Matches(field));
        if (ImGui.MenuItem("Paste Field Value"u8) && copy != null)
        {
            if (paste != null)
                paste(copy);
            else
                Change(() => { copy.ApplyTo(field); edited?.Invoke(); });
        }
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }
}
