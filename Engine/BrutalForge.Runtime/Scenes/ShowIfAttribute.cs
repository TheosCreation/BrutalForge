namespace BrutalForge.Runtime.Scenes;

/// <summary>Shows an authored member in the Inspector only while another member of the same component
/// holds one of the given values. Editor-only presentation; the member is still loaded and saved.</summary>
/// <example><code>[ShowIf(nameof(Kind), LightKind.Spot, LightKind.Point)] public float Range = 10;</code></example>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true)]
public sealed class ShowIfAttribute(string member, params object[] values) : Attribute
{
    /// <summary>C# name of the controlling member (use <c>nameof</c>).</summary>
    public string Member { get; } = member;
    /// <summary>Values of <see cref="Member"/> that show this member. Empty means "when true".</summary>
    public object[] Values { get; } = values;
}
