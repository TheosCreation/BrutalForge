namespace BrutalForge.Runtime.Assets;

/// <summary>
/// A material shader a game or plugin adds next to the engine's (<see cref="MaterialShaderNames.Register"/>). Its look
/// lives in the game's world shader, which selects it by <see cref="SurfaceMode"/>.
/// </summary>
/// <param name="Name">Full name, e.g. <c>Native/MyGlow</c>. Older names ending in the part after the last '/' normalize to it.</param>
public sealed record MaterialShader(string Name)
{
    /// <summary>The world shader's <c>uSurfaceMode</c> for this shader.</summary>
    public int SurfaceMode { get; init; }
    /// <summary>Drawn without scene lighting.</summary>
    public bool Unlit { get; init; }
    /// <summary>Material property read for the colour before <c>_Color</c>, if any.</summary>
    public string? ColorProperty { get; init; }
    /// <summary>Pixel outlines draw around surfaces with this shader (off for surfaces showing e.g. another view).</summary>
    public bool Outlined { get; init; } = true;
    /// <summary>Particle batches may share one simplified material for this shader (off when its look depends on its own inputs).</summary>
    public bool ParticleBatching { get; init; } = true;
    /// <summary>Rigid model parts with this shader may be drawn instanced together.</summary>
    public bool RigidPartBatching { get; init; }
    /// <summary>Inputs the material inspector edits, as (property, kind, default value).</summary>
    public IReadOnlyList<(string Name, string Kind, string Value)> Inputs { get; init; } = [];
}

public static class MaterialShaderNames
{
    private static readonly string[] Builtin = [
        "Native/Lit","Native/Unlit","Native/Retro",
        "Native/Particles/Unlit","Native/Particles/Additive","Native/Sprites/Unlit","Native/Sprites/Lit",
        "Native/Parallax","Native/Foliage"];
    private static readonly Dictionary<string, MaterialShader> registered = new(StringComparer.Ordinal);
    private static readonly List<MaterialReader> readers = [];
    /// <summary>Readers games and plugins registered, applied in order to every material loaded.</summary>
    public static IReadOnlyList<MaterialReader> Readers => readers;
    /// <summary>
    /// Adds a step to material loading that reads more of a material's properties, e.g. into
    /// <see cref="GameMaterial.Extensions"/> for a registered shader. Register before materials load.
    /// </summary>
    public static void RegisterReader(MaterialReader reader)
    {
        lock (readers)
            if (!readers.Contains(reader))
                readers.Add(reader);
    }
    private static IReadOnlyList<string> supported = Array.AsReadOnly(Builtin);

    /// <summary>The shaders materials may use: the engine's and every registered one.</summary>
    public static IReadOnlyList<string> Supported => supported;
    /// <summary>Shaders games and plugins registered.</summary>
    public static IReadOnlyCollection<MaterialShader> Registered => registered.Values;

    /// <summary>Adds a game's or plugin's material shader, before its materials load (e.g. from a module initializer).</summary>
    public static void Register(MaterialShader shader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shader.Name);
        lock (registered)
        {
            registered[shader.Name] = shader;
            supported = Array.AsReadOnly(Builtin.Concat(registered.Keys.Where(name => !Builtin.Contains(name, StringComparer.Ordinal))).ToArray());
        }
    }

    /// <summary>The registered shader a material's shader name selects, or null for the engine's own shaders.</summary>
    public static MaterialShader? Find(string? name)
    {
        if (string.IsNullOrEmpty(name) || registered.Count == 0)
            return null;
        if (registered.TryGetValue(name, out var exact))
            return exact;
        // Older names keep their effect after the last '/' (e.g. "Shader Graphs/StaticShader").
        var effect = name[(name.LastIndexOf('/') + 1)..];
        foreach (var shader in registered.Values)
            if (effect == Effect(shader.Name))
                return shader;
        return null;
    }
    private static string Effect(string name) => name[(name.LastIndexOf('/') + 1)..];

    public static string Normalize(string name)
    {
        if (Supported.Contains(name, StringComparer.Ordinal))
            return name;
        // Preserve the surface selectors games registered for older imported materials.
        if (Find(name) is { } custom)
            return custom.Name;
        if (name.Contains("Parallax", StringComparison.Ordinal))
            return "Native/Parallax";
        if (name.StartsWith("Sprites/", StringComparison.Ordinal) || name.Contains("/Sprite-", StringComparison.Ordinal))
            return "Native/Sprites/Unlit";
        if (name.Contains("/Particles/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Particles/", StringComparison.OrdinalIgnoreCase))
            return name.Contains("Additive", StringComparison.OrdinalIgnoreCase) ? "Native/Particles/Additive" : "Native/Particles/Unlit";
        if (name.Contains("Retro", StringComparison.OrdinalIgnoreCase))
            return "Native/Retro";
        if (name.Contains("Unlit", StringComparison.Ordinal) || name == "Unlit/FakeShadow")
            return "Native/Unlit";
        return "Native/Lit";
    }
}

/// <summary>Reads more of a material's <paramref name="properties"/> into <paramref name="material"/> (see <see cref="MaterialShaderNames.RegisterReader"/>).</summary>
public delegate GameMaterial MaterialReader(GameMaterial material, MaterialProperties properties);
