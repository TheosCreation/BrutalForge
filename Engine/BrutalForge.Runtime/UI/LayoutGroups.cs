using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Unity-compatible nine-way child alignment for automatic UI layout groups.</summary>
public enum UiChildAlignment
{
    UpperLeft, UpperCenter, UpperRight,
    MiddleLeft, MiddleCenter, MiddleRight,
    LowerLeft, LowerCenter, LowerRight
}

/// <summary>Padding around the children of a layout group, authored in reference-resolution units.</summary>
public sealed class LayoutPadding
{
    [JsonSerialization(Name = "m_Padding.m_Left")] public int Left;
    [JsonSerialization(Name = "m_Padding.m_Right")] public int Right;
    [JsonSerialization(Name = "m_Padding.m_Top")] public int Top;
    [JsonSerialization(Name = "m_Padding.m_Bottom")] public int Bottom;
}

/// <summary>Shared authored controls for automatic one-dimensional layout groups.</summary>
public abstract class LayoutGroup : UiComponent
{
    [JsonSerialization(Name = "m_ChildAlignment")] public UiChildAlignment ChildAlignment = UiChildAlignment.UpperLeft;
    [JsonSerialization(Name = "m_ReverseArrangement")] public bool ReverseArrangement;
    [JsonSerialization(Name = "m_ChildControlWidth")] public bool ChildControlWidth = true;
    [JsonSerialization(Name = "m_ChildControlHeight")] public bool ChildControlHeight = true;
    [JsonSerialization(Name = "m_ChildForceExpandWidth")] public bool ChildForceExpandWidth = true;
    [JsonSerialization(Name = "m_ChildForceExpandHeight")] public bool ChildForceExpandHeight = true;
    [JsonSerialization(Flatten = true)] public LayoutPadding Padding = new();
    [JsonSerialization(Name = "m_Spacing")] public float Spacing;
}

/// <summary>Automatically stacks children from top to bottom and controls their vertical sizing.</summary>
public sealed class VerticalLayoutGroup : LayoutGroup;

/// <summary>Automatically stacks children from left to right and controls their horizontal sizing.</summary>
public sealed class HorizontalLayoutGroup : LayoutGroup;
