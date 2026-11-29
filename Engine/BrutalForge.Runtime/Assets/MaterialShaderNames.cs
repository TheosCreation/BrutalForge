namespace BrutalForge.Runtime.Assets;

public static class MaterialShaderNames
{
    private static readonly string[] SurfaceEffects = ["StaticCrackedShader", "StaticShader", "ForgottenShaderGrey", "ForgottenShaderPink", "ForgottenShader", "SH_RiftEdge", "SH_RiftOpening"];
    public static IReadOnlyList<string> Supported
    {
        get;
    } = Array.AsReadOnly(new[]{
        "Native/Lit","Native/Unlit","Native/Retro","Native/Face",
        "Native/Particles/Unlit","Native/Particles/Additive","Native/Sprites/Unlit","Native/Sprites/Lit",
        "Native/Parallax","Native/SH_RiftEdge","Native/SH_RiftOpening",
        "Native/StaticShader","Native/StaticCrackedShader",
        "Native/ForgottenShader","Native/ForgottenShaderGrey","Native/ForgottenShaderPink"});

    public static string Normalize(string name)
    {
        if (Supported.Contains(name, StringComparer.Ordinal))
            return name;
        // Preserve the native surface selectors used by older imported materials.
        foreach (var effect in SurfaceEffects)
            if (name.EndsWith(effect, StringComparison.Ordinal))
                return "Native/" + effect;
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
