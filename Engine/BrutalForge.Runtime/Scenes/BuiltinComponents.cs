using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.UI;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Navigation;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Connects a built-in serialized component ID to its C# class and authoring defaults.</summary>
public sealed record BuiltinComponent(string Type, Type Class, Func<AssetNode> CreateTemplate);

/// <summary>The engine's built-in component classes. The editor creates components from these same definitions.</summary>
public static class BuiltinComponents
{
    /// <summary>Resolves a legacy ID, full C# name or unambiguous short C# name.</summary>
    public static BuiltinComponent? Resolve(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        return extensions.GetValueOrDefault(name) ?? Lookup.Aliases.GetValueOrDefault(name);
    }
    private static readonly Dictionary<string,BuiltinComponent> extensions = new(StringComparer.Ordinal);
    private static readonly List<BuiltinComponent> extensionEntries = [];
    /// <summary>Registers a plugin component before documents load, retaining any legacy storage IDs.</summary>
    public static void Register<T>(string id, params string[] aliases) where T : ComponentDocument, new()
    {
        var entry = Generated<T>(id);
        if (extensions.TryGetValue(id,out var existing))
        {
            if (existing.Class != typeof(T)) throw new InvalidOperationException("Component ID already registered: " + id);
            return;
        }
        foreach (var name in aliases.Concat(new[] { id,typeof(T).FullName!,typeof(T).Name }))
        {
            if (Lookup.Aliases.ContainsKey(name) || extensions.ContainsKey(name))
                throw new InvalidOperationException("Component alias already registered: " + name);
        }
        extensionEntries.Add(entry);
        registered = Array.AsReadOnly(core.Concat(extensionEntries).ToArray());
        foreach (var name in aliases.Concat(new[] { id,typeof(T).FullName!,typeof(T).Name }).Distinct()) extensions[name] = entry;
    }
    private static readonly (string Legacy, string Current)[] LegacyIds = [("OctNav.OctVolume", "Engine.NavigationVolume"), ("OctVolume", "Engine.NavigationVolume")];
    private static class Lookup
    {
        internal static readonly Dictionary<string, BuiltinComponent> Aliases = Build();
        private static Dictionary<string, BuiltinComponent> Build()
        {
            var result = new Dictionary<string, BuiltinComponent>(StringComparer.Ordinal);
            foreach (var entry in All)
                foreach (var name in new[] { entry.Type, entry.Class.FullName, entry.Class.Name })
                if (name != null)
                    result[name] = entry;
            // Renamed components keep reading under their stored IDs.
            foreach (var (legacy, current) in LegacyIds)
                if (result.TryGetValue(current, out var entry))
                    result.TryAdd(legacy, entry);
            return result;
        }
    }
    /// <summary>Maps C# component names to the IDs understood by existing scene readers.</summary>
    public static string Normalize(string name) => Resolve(name)?.Type ?? name;
    /// <summary>Normalizes component names on a loaded working document without changing identities or fields.</summary>
    public static void NormalizeDocument(AssetNode root)
    {
        foreach (var component in root.DescendantsAndSelf("component"))
            if (component.Property("type") is { } type)
                type.Value = Normalize(type.Value);
    }
    /// <summary>The compatibility ID for a registered built-in C# type.</summary>
    public static string TypeId<T>() => Resolve(typeof(T).FullName)?.Type ?? typeof(T).FullName ?? typeof(T).Name;
    /// <summary>Creates a built-in document from current C# values using the compatibility catalog identity.</summary>
    public static AssetNode Create(ComponentDocument settings)
    {
        var result = settings.Document;
        result.SetProperty("type", Normalize(settings.GetType().FullName ?? settings.GetType().Name));
        return result;
    }
    private static BuiltinComponent Generated<T>(string legacyName) where T : ComponentDocument, new() => new(legacyName, typeof(T), () =>
    {
        var result = ComponentDocument.CreateTemplate<T>();
        result.SetProperty("type", legacyName);
        if (typeof(T) == typeof(NavigationVolume))
            result.SetProperty("menu", "Navigation / Navigation Volume");
        return result;
    });
    private static BuiltinComponent Generated(Type type, string name) => new(name, type, () =>
    {
        var createTemplate = typeof(ComponentDocument).GetMethod(nameof(ComponentDocument.CreateTemplate))!.MakeGenericMethod(type);
        var result = (AssetNode)createTemplate.Invoke(null, null)!;
        result.SetProperty("type", name);
        return result;
    });
    private static BuiltinComponent[] DiscoverUiComponents(BuiltinComponent[] core)
    {
        var entries = core.ToList();
        var known = entries.Select(entry => entry.Class).ToHashSet();
        foreach (var type in typeof(UiComponent).Assembly.GetTypes()
                    .Where(type => !type.IsAbstract && typeof(UiComponent).IsAssignableFrom(type)
                        && type.GetConstructor(Type.EmptyTypes) != null && !known.Contains(type)))
        {
            var name = type == typeof(Canvas) ? "Engine.Canvas" : "Engine.UI." + type.Name;
            entries.Add(Generated(type, name));
        }
        return entries.ToArray();
    }
    public static IReadOnlyList<BuiltinComponent> All => registered ?? core;
    private static IReadOnlyList<BuiltinComponent>? registered;
    private static readonly IReadOnlyList<BuiltinComponent> core = Array.AsReadOnly(DiscoverUiComponents([
        Generated<Transform>("Engine.Transform"),
        Generated<RectTransform>("Engine.RectTransform"),
        Generated<Canvas>("Engine.Canvas"),
        Generated<UI.EventSystem>("Engine.EventSystems.EventSystem"),
        Generated<PageSelection>("Engine.UI.PageSelection"),
        Generated<CanvasGroup>("Engine.UI.CanvasGroup"),
        Generated<Camera>("Engine.Camera"),
        Generated<AnimationPose>("Engine.AnimationPose"),
        Generated<PrimitiveMesh>("Engine.PrimitiveMesh"),
        Generated<SevenSegmentDisplay>("Engine.SevenSegmentDisplay"),
        Generated<Light>("Engine.Light"),
        Generated<SceneLighting>("Engine.SceneLighting"),
        Generated<AudioSource>("Engine.AudioSource"),
        Generated<AudioListener>("Engine.AudioListener"),
        Generated<AcousticWorld>("Engine.AcousticWorld"),
        Generated<AcousticGeometry>("Engine.AcousticGeometry"),
        Generated<AcousticProbeVolume>("Engine.AcousticProbeVolume"),
        Generated<NavigationVolume>("Engine.NavigationVolume"),
        Generated<RendererComponent>("Engine.Renderer"),
        Generated<UI.Text>("Engine.UI.Text"),
        Generated<Button>("Engine.UI.Button"),
        Generated<Image>("Engine.UI.Image"),
        Generated<AnimatedImage>("Engine.UI.AnimatedImage"),
        Generated<Panel>("Engine.UI.Panel"),
        Generated<Outline>("Engine.UI.Outline"),
        Generated<Toggle>("Engine.UI.Toggle"),
        Generated<Dropdown>("Engine.UI.Dropdown"),
        Generated<Slider>("Engine.UI.Slider"),
        Generated<ProgressBar>("Engine.UI.ProgressBar"),
        Generated<Line>("Engine.UI.Line"),
        Generated<RichText>("Engine.UI.RichText"),
        Generated<Scanlines>("Engine.UI.Scanlines"),
        Generated<SteamAvatarView>("Engine.UI.SteamAvatar"),
        Generated<ScrollBar>("Engine.UI.ScrollBar"),
        Generated<VerticalLayoutGroup>("Engine.UI.VerticalLayoutGroup"),
        Generated<HorizontalLayoutGroup>("Engine.UI.HorizontalLayoutGroup"),
        Generated<Binding>("Engine.UI.Binding"),
        Generated<Repeater>("Engine.UI.Repeater"),
        Generated<ScrollView>("Engine.UI.ScrollView")
    ]));
}
