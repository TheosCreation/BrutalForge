using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

/// <summary>
/// Per-frame editor lookups over a scene's objects (entities and UI rects): id lookup, document order and the objects
/// that draw Scene view icons. Built once and rebuilt only after the tracked tree changes, instead of walking every
/// record of a large level several times per frame.
/// </summary>
internal sealed class SceneObjectIndex
{
    internal sealed record IconSource(AssetNode Entity, AssetNode? Light, AssetNode? AudioSource, AssetNode? AudioListener, AssetNode? Camera, AssetNode? Particles);
    private readonly Dictionary<string, (AssetNode Node, int Order)> objects = new(StringComparer.Ordinal);
    private readonly List<IconSource> icons = [];
    private AssetNode? root;
    private bool dirty = true;

    /// <summary>Follows <paramref name="current"/>; edits anywhere in it mark the index for rebuilding.</summary>
    public void Track(AssetNode current)
    {
        if (ReferenceEquals(root, current))
            return;
        if (root != null)
            root.Changed -= OnChanged;
        root = current;
        root.Changed += OnChanged;
        dirty = true;
    }

    public AssetNode? Find(string id)
    {
        Update();
        return objects.TryGetValue(id, out var entry) ? entry.Node : null;
    }

    /// <summary>The objects with these ids, in document order.</summary>
    public AssetNode[] InOrder(IEnumerable<string> ids)
    {
        Update();
        var found = new List<(AssetNode Node, int Order)>();
        foreach (var id in ids)
            if (objects.TryGetValue(id, out var entry))
                found.Add(entry);
        found.Sort((left, right) => left.Order.CompareTo(right.Order));
        return found.Select(entry => entry.Node).ToArray();
    }

    /// <summary>Entities active in the hierarchy that carry an enabled light, audio source/listener, camera or particle system.</summary>
    public IReadOnlyList<IconSource> Icons
    {
        get
        {
            Update();
            return icons;
        }
    }

    private void OnChanged(object? sender, EventArgs args) => dirty = true;

    private void Update()
    {
        if (!dirty || root == null)
            return;
        dirty = false;
        objects.Clear();
        icons.Clear();
        var order = 0;
        foreach (var node in root.Descendants())
        {
            if (node.Name is not ("entity" or "rect") || node.Property("id") is not { } id)
                continue;
            objects.TryAdd(id.Value, (node, order++));
            if (node.Name != "entity" || node.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            AssetNode? light = null, audioSource = null, listener = null, camera = null, particles = null;
            foreach (var component in node.Children("component"))
            {
                if ((bool?)component.Property("enabled") == false || component.Children("field").Any(f => (string?)f.Property("name") == "m_Enabled" && f.Value == "false"))
                    continue;
                switch ((string?)component.Property("type"))
                {
                    case "Engine.Light": light ??= component; break;
                    case "Engine.AudioSource": audioSource ??= component; break;
                    case "Engine.AudioListener": listener ??= component; break;
                    case "Engine.Camera": camera ??= component; break;
                    case "Engine.ParticleSystem": particles ??= component; break;
                }
            }
            if (light != null || audioSource != null || listener != null || camera != null || particles != null)
                icons.Add(new(node, light, audioSource, listener, camera, particles));
        }
    }
}
