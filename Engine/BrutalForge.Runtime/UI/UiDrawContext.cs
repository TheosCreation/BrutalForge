using Brutal.Numerics;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.UI;

/// <summary>Borrowed state for one UI draw call. Components must not retain this context after Draw returns.</summary>
public class UiDrawContext
{
    public Canvas Canvas { get; set; } = null!;
    /// <summary>Translates English source text into the canvas language; authored text is translated before its values are expanded.</summary>
    public string Localize(string text) => Canvas?.Translate(text) ?? text;
    /// <summary>Translates English source text for narration, in reading order.</summary>
    public string Speech(string text) => Canvas?.SpeechText(text) ?? text;
    public UiRect Rect
    {
        get; set;
    }
    public UiModel Model { get; set; } = null!;
    public AssetNode Entity { get; set; } = null!;
    public string Id { get; set; } = "";
    public AssetNode Component { get; set; } = null!;
    public string Instance { get; set; } = "";
    public bool Interactive
    {
        get; set;
    }
    public bool Enabled
    {
        get; set;
    }
    public bool ParentHighlighted
    {
        get; set;
    }
    public bool ChildHighlighted
    {
        get; set;
    }
    public float Opacity { get; set; } = 1;
    public ImColor8 Color
    {
        get; set;
    }
    public float Font
    {
        get; set;
    }
    public float AutoSizeMin { get; set; } = 1;
    public float AutoSizeMax
    {
        get; set;
    }
    public string Text { get; set; } = "";
    public AssetNode TextSettings { get; set; } = null!;
    public bool PreserveAspect
    {
        get; set;
    }
    public bool RichText
    {
        get; set;
    }
    public bool AutoSize
    {
        get; set;
    }
    public List<string> Actions { get; set; } = new();
    public float LogicalHeight
    {
        get; set;
    }
    public bool Preview
    {
        get; set;
    }
    public Func<string, (float View, float Content, float Offset)>? ReadScroll
    {
        get; set;
    }
    public Action<string, float>? WriteScroll
    {
        get; set;
    }
    public Action<string, (float2 Min, float2 Max)>? RegisterScrollbar
    {
        get; set;
    }
    public Func<string, (float View, float Content, float Offset)>? ReadScrollState
    {
        get; set;
    }
}
