namespace BrutalForge.Runtime.Animation;

[AttributeUsage(AttributeTargets.Method, Inherited = true)]
/// <summary>Animation Event Attribute.</summary>
/// <remarks>Full reference: <seealso href="https://theoscreation.github.io/BrutalForge/BrutalForge.Runtime.Animation.AnimationEventAttribute.html">Open in Script Reference</seealso>.</remarks>
public sealed class AnimationEventAttribute(string? function = null) : Attribute
{
    public string? Function { get; } = function;
}
