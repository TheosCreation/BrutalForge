using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Runtime.Physics;

/// <summary>
/// Project-wide physics layers: 32 named layers, a symmetric collision matrix and the layers ordinary
/// queries skip. Colliders, rigidbodies, CSG brushes and character controllers each pick one layer;
/// the matrix decides which pairs collide and query <c>layerMask</c> arguments filter raycasts and casts.
/// </summary>
/// <remarks>Stored in <c>ProjectSettings/Physics.json</c>. Backends read <see cref="Current"/> when a world is created.</remarks>
public sealed class PhysicsLayerSettings
{
    public const int Count = 32;
    public const int Default = 0;
    /// <summary>Real stair geometry: drawn, hit by queries and rigidbodies, walked through by characters.</summary>
    public const int StairSteps = 24;
    /// <summary>Smooth stair ramp: walked by characters only, invisible to ordinary queries.</summary>
    public const int StairSlope = 25;
    public const int Enemies = 8, Player = 9;
    public const uint AllLayers = uint.MaxValue;

    public string[] Names { get; } = new string[Count];
    /// <summary>Bit <c>j</c> of row <c>i</c> is set when layers i and j collide. Always symmetric.</summary>
    public uint[] Matrix { get; } = new uint[Count];
    /// <summary>Layers that queries skip unless a caller passes an explicit mask containing them.</summary>
    public uint QueryIgnored
    {
        get; set;
    }

    /// <summary>Gravity and the fixed timestep, saved in the same file.</summary>
    public PhysicsSettings Simulation { get; set; } = new();

    /// <summary>Settings worlds use when they are created; replaced when a project loads.</summary>
    public static PhysicsLayerSettings Current { get; set; } = CreateDefault();

    /// <summary>Mask ordinary queries use: every layer except <see cref="QueryIgnored"/>.</summary>
    public uint DefaultQueryMask => ~QueryIgnored;

    public static uint Bit(int layer) => (uint)1 << Clamp(layer);
    public static int Clamp(int layer) => layer is >= 0 and < Count ? layer : Default;

    public bool Collides(int a, int b) => (Matrix[Clamp(a)] & Bit(b)) != 0;
    /// <summary>Layers that collide with <paramref name="layer"/>.</summary>
    public uint CollisionMask(int layer) => Matrix[Clamp(layer)];

    public void SetCollides(int a, int b, bool collides)
    {
        a = Clamp(a);
        b = Clamp(b);
        if (collides)
        {
            Matrix[a] |= Bit(b);
            Matrix[b] |= Bit(a);
        }
        else
        {
            Matrix[a] &= ~Bit(b);
            Matrix[b] &= ~Bit(a);
        }
    }

    /// <summary>Index of a named layer, or -1.</summary>
    public int IndexOf(string name)
    {
        for (var i = 0; i < Count; i++)
        if (string.Equals(Names[i], name, StringComparison.OrdinalIgnoreCase))
            return i;
        return -1;
    }

    /// <summary>Display label for a layer: its name, or "Layer n" when unnamed.</summary>
    public string Label(int layer) => string.IsNullOrWhiteSpace(Names[Clamp(layer)]) ? "Layer " + Clamp(layer) : Names[Clamp(layer)];

    public PhysicsLayerSettings Clone()
    {
        var copy = new PhysicsLayerSettings { QueryIgnored = QueryIgnored, Simulation = Simulation };
        Array.Copy(Names, copy.Names, Count);
        Array.Copy(Matrix, copy.Matrix, Count);
        return copy;
    }

    /// <summary>Unity-compatible names plus the two stair layers; everything collides except characters with steps and non-characters with slopes.</summary>
    public static PhysicsLayerSettings CreateDefault()
    {
        var settings = new PhysicsLayerSettings();
        string[] names = ["Default", "TransparentFX", "Ignore Raycast", "", "Water", "UI", "Environment", "Gib", "Enemies", "Player", "GroundCheck", "Weapons",
            "Hookable", "Explosion", "Projectile", "CloudKiller", "ForcedUI", "WeaponPickups", "Destructable", "Face", "HiddenFromPlayer", "Arrows",
            "CollisionWithWeaponsButNoWallRun", "CollisionWithWeaponsButNoWallRunNoBakeAi", "StairSteps", "StairSlope", "", "", "", "", "", "PreviewLayer"];
        Array.Copy(names, settings.Names, Count);
        Array.Fill(settings.Matrix, AllLayers);
        for (var layer = 0; layer < Count; layer++)
        {
            var character = layer is Player or Enemies;
            settings.SetCollides(StairSteps, layer, !character);
            settings.SetCollides(StairSlope, layer, character);
        }
        settings.QueryIgnored = Bit(StairSlope);
        return settings;
    }

    public static string PathFor(GameProject project) => Path.Combine(project.Root, "ProjectSettings", "Physics.json");

    public static PhysicsLayerSettings Load(GameProject project)
    {
        var path = AssetDocument.ResolvePath(PathFor(project));
        if (!File.Exists(path))
            return CreateDefault();
        var xml = GameProject.ReadDocument(path);
        if (xml.Name != "physics-settings" || (int?)xml.Property("version") != 1)
            throw new InvalidDataException("Unsupported physics settings.");
        var settings = new PhysicsLayerSettings { Simulation = PhysicsSettings.Read(xml) };
        Array.Fill(settings.Matrix, AllLayers);
        foreach (var layer in xml.Children("layer"))
        {
            var index = (int?)layer.Property("index") ?? -1;
            if (index is < 0 or >= Count)
                throw new InvalidDataException("Physics layer index must be 0-31.");
            settings.Names[index] = (string?)layer.Property("name") ?? "";
            if (layer.Property("collides") is { } collides)
                settings.Matrix[index] = uint.Parse(collides.Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        }
        // Keep the matrix symmetric even if the file was hand-edited.
        for (var a = 0; a < Count; a++)
        for (var b = 0; b < Count; b++)
        if (!settings.Collides(a, b) || !settings.Collides(b, a))
            settings.SetCollides(a, b, false);
        settings.QueryIgnored = xml.Property("queryIgnored") is { } ignored
            ? uint.Parse(ignored.Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) : 0;
        for (var i = 0; i < Count; i++)
            settings.Names[i] ??= "";
        return settings;
    }

    public AssetNode ToDocument()
    {
        var root = new AssetNode("physics-settings", new AssetProperty("version", 1),
            new AssetProperty("queryIgnored", QueryIgnored.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
        Simulation.Write(root);
        for (var i = 0; i < Count; i++)
            root.Add(new AssetNode("layer", new AssetProperty("index", i), new AssetProperty("name", Names[i] ?? ""),
                new AssetProperty("collides", Matrix[i].ToString("X8", System.Globalization.CultureInfo.InvariantCulture))));
        return root;
    }

    public void Save(GameProject project)
    {
        var path = PathFor(project);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AssetDocument.Save(path, ToDocument());
    }
}
