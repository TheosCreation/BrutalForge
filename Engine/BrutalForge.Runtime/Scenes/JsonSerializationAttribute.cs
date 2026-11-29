namespace BrutalForge.Runtime.Scenes;

/// <summary>Declares a component setting loaded and saved by <see cref="ComponentDocument"/>.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class JsonSerializationAttribute : Attribute
{
    private bool? reference;
    public JsonSerializationAttribute()
    {
    }
    /// <summary>Chooses identity references (true) or owned embedded values (false). Omit to infer from the type.</summary>
    public JsonSerializationAttribute(bool reference) => this.reference = reference;
    internal bool? ReferenceOverride => reference;
    /// <summary>Optional document field name. Defaults to the field name with a lowercase first letter.</summary>
    public string? Name
    {
        get; set;
    }
    /// <summary>Optional document type. Defaults to a type inferred from the field's C# type.</summary>
    public string? Type
    {
        get; set;
    }
    /// <summary>Optional enum options (pipe-separated). Only needed for enum fields.</summary>
    public string? Options
    {
        get; set;
    }
    /// <summary>Stores nested settings beside their owner, preserving existing flat document layouts.</summary>
    public bool Flatten
    {
        get; set;
    }
    /// <summary>Overrides inferred storage: true stores an identity; false embeds the value.</summary>
    public bool Reference
    {
        get => reference ?? false; set => reference = value;
    }
}
