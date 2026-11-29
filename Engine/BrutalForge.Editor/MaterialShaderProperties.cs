using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

/// <summary>Editable native shader inputs, using the renderer's property names and fallback values.</summary>
internal static class MaterialShaderProperties
{
    private static readonly (string Name, string Kind, string Value)[] Common =
        [("_Color", "Color", "1 1 1 1"), ("_MainTex", "Texture", ""), ("_EmissionColor", "Color", "0 0 0 1"), ("_EmissionMap", "Texture", "")];
    private static readonly Dictionary<string, (string Name, string Kind, string Value)[]> Specific = new()
    {
        ["Native/Retro"] = [("_EnablePS1Lighting","Boolean","true"), ("_EnableVertexSnapping","Boolean","true"), ("_VertexResolution","Float","200"), ("_EnableAffine","Boolean","true"), ("_AffineBlendSharpness","Float","5"), ("_LightingPixelation","Float","32"), ("_EnableTextureResolution","Boolean","false"), ("_TextureResolution","Float","256"), ("_EnableTriplanar","Boolean","false"), ("_TriplanarTiling","Float","1"), ("_EnableTransparency","Boolean","false"), ("_AlphaCutoff","Float","0.5"), ("_EnableEmissionMap","Boolean","false"), ("_RetroEmissionColor","Color","0 0 0 1"), ("_RetroEmissionMap","Texture","")],
        ["Native/Face"] = [("_WiggleSpeed","Float","10"), ("_Darkness","Float","4"), ("_FrontStrength","Float","2"), ("_SideStrength","Float","2"), ("_Center","Vector4","20 20 0 0")],
        ["Native/Parallax"] = [("_RoomInterior","Cubemap",""), ("_Tiling","Vector4","1 1 1 1")],
        ["Native/SH_RiftEdge"] = [("_PortalColor","Color","1 1 1 1")],
        ["Native/SH_RiftOpening"] = [("_PortalColor","Color","1 1 1 1")],
        ["Native/StaticShader"] = [("_Speed","Float","25"), ("_Scale","Float","100"), ("_UseUVs","Boolean","false")],
        ["Native/StaticCrackedShader"] = [("_Speed","Float","25"), ("_Scale","Float","100"), ("_UseUVs","Boolean","false"), ("_CrackIntensity","Float","0"), ("_RimWidthFrac","Float","0"), ("_RimNoiseAmp","Float","0"), ("_RimNoiseScale","Float","8"), ("_SphereRadiusOS","Float","0.5")],
        ["Native/ForgottenShader"] = [("_NoiseScale","Float","20"), ("_Spikes","Float","0.3"), ("_TextureIntensity","Float","0")],
        ["Native/ForgottenShaderGrey"] = [],
        ["Native/ForgottenShaderPink"] = []
    };
    private static IEnumerable<(string Name, string Kind, string Value)> Inputs(string shader)
        => Common.Concat(Specific.GetValueOrDefault(MaterialShaderNames.Normalize(shader)) ?? []);
    /// <summary>Non-input material properties that runtime code still reads by name (renderer fallbacks, sky, fake
    /// shadow, chainsaw teeth, vertex occlusion). Every other unknown property is dead imported data.</summary>
    private static readonly HashSet<string> ReadByRuntime = new(StringComparer.Ordinal)
    {
        "_BaseColor", "_TintColor", "_BaseMap", "_NoiseTexture", "_NoiseTex", "_Texture", "_CrackTexture", "_Tex",
        "_CullMode", "_Cull", "_DstBlend", "_Surface", "_AlphaClip", "_Cutoff", "_Tint", "_Exposure", "_Rotation",
        "_PrimitiveSurface", "_ToothSpeed", "Base_Map", "_Alpha", "_Smoothness",
        "_SampleTexture2D_8f580e306c5a448683316b6fdb1765b0_Texture_1_Texture2D", "_SampleTexture2D_feba19c000654dceba9558d28b3eb0b2_Texture_1_Texture2D"
    };
    private static readonly HashSet<string> AnyShaderInput = Common.Concat(Specific.Values.SelectMany(inputs => inputs)).Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
    /// <summary>Whether the material already has every input of <paramref name="shader"/> with its current kind, no
    /// older property is waiting to be carried into one, and no unused property is left over.</summary>
    internal static bool Complete(AssetNode material, string shader)
    {
        shader = MaterialShaderNames.Normalize(shader);
        return Inputs(shader).All(input => Find(material, input.Name) is { } property && !NeedsKind(property, input.Kind))
            && !Aliases(shader, shader).Any(alias => Fillable(Find(material, alias.Target)) && HasValue(Find(material, alias.Source)))
            && !material.Children("property").Any(property => Unused(material, property, shader));
    }
    /// <summary>Brings a material up to <paramref name="shader"/>'s inputs without changing how it renders: values the
    /// renderer read from older or other-shader property names are carried across, legacy numeric toggles become
    /// Boolean, inputs still missing get their defaults, and properties nothing reads any more are removed.</summary>
    /// <returns>The names of the removed properties.</returns>
    internal static string[] Ensure(AssetNode material, string shader) => Migrate(material, (string?)material.Property("shader") ?? "", shader);
    internal static string[] Migrate(AssetNode material, string fromShader, string shader)
    {
        fromShader = MaterialShaderNames.Normalize(fromShader);
        shader = MaterialShaderNames.Normalize(shader);
        foreach (var (targetName, sourceName) in Aliases(fromShader, shader))
        {
            var source = Find(material, sourceName);
            var target = Find(material, targetName);
            if (!HasValue(source) || !Fillable(target))
                continue;
            // Retro ignored a disabled emission map; other shaders would start drawing it.
            if (targetName == "_EmissionMap" && ToBoolean(Find(material, "_EnableEmissionMap")?.Value ?? "") != true)
                continue;
            if (target == null)
            {
                target = new AssetNode(source!);
                target.SetProperty("name", targetName);
                material.Add(target);
            }
            else
            {
                // An empty texture slot: take the source texture and its tiling.
                foreach (var attribute in new[] { "ref", "scale", "offset", "assetType" })
                    if (source!.Property(attribute) is { } value)
                        target.SetProperty(attribute, value.Value);
            }
            // Lit and other shaders always sampled their emission map; Retro only samples it when enabled.
            if (targetName == "_RetroEmissionMap")
                SetBoolean(material, "_EnableEmissionMap", true);
        }
        foreach (var input in Inputs(shader))
        {
            if (Find(material, input.Name) is { } existing)
            {
                if (NeedsKind(existing, input.Kind))
                    ConvertKind(existing, input.Kind);
                continue;
            }
            var property = new AssetNode("property", new AssetProperty("name", input.Name), new AssetProperty("kind", input.Kind)) { Value = input.Value };
            if (input.Kind is "Texture" or "Cubemap")
            {
                property.SetProperty("ref", "");
                property.SetProperty("assetType", input.Kind == "Texture" ? "Engine.Texture2D" : "Engine.Cubemap");
                property.SetProperty("scale", "1 1"); property.SetProperty("offset", "0 0");
            }
            material.Add(property);
        }
        var unused = material.Children("property").Where(property => Unused(material, property, shader)).ToArray();
        foreach (var property in unused)
            property.Remove();
        return unused.Select(property => (string?)property.Property("name") ?? "").ToArray();
    }
    /// <summary>A property no code reads for this shader: unknown imported data, or an older name whose value now
    /// lives in the input the renderer prefers.</summary>
    private static bool Unused(AssetNode material, AssetNode property, string shader)
    {
        var name = (string?)property.Property("name") ?? "";
        if (name.Length == 0 || AnyShaderInput.Contains(name) || name.StartsWith("_AO", StringComparison.Ordinal))
            return false;
        if (!ReadByRuntime.Contains(name))
            return true;
        return name switch
        {
            "_BaseColor" or "_TintColor" => HasValue(Find(material, "_Color")),
            "_BaseMap" => HasValue(Find(material, "_MainTex")),
            "_Cull" => Find(material, "_CullMode") != null,
            // Only particle shaders read their blend mode.
            "_DstBlend" => !shader.StartsWith("Native/Particles/", StringComparison.Ordinal),
            _ => false
        };
    }
    /// <summary>Property renames the renderer resolves through fallbacks, as (target input, older source) pairs in
    /// priority order, plus the emission inputs that differ between Retro and every other shader.</summary>
    private static IEnumerable<(string Target, string Source)> Aliases(string fromShader, string shader)
    {
        yield return ("_Color", "_BaseColor");
        yield return ("_Color", "_TintColor");
        yield return ("_MainTex", "_BaseMap");
        yield return ("_CullMode", "_Cull");
        if (shader is "Native/SH_RiftEdge" or "Native/SH_RiftOpening")
            yield return ("_PortalColor", "_Color");
        if (shader == "Native/Retro")
        {
            yield return ("_RetroEmissionColor", "_EmissionColor");
            if (fromShader != "Native/Retro")
                yield return ("_RetroEmissionMap", "_EmissionMap");
        }
        else if (fromShader == "Native/Retro")
            yield return ("_EmissionMap", "_RetroEmissionMap");
    }
    private static AssetNode? Find(AssetNode material, string name)
        => material.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);
    private static bool IsTexture(AssetNode property)
        => property.Property("ref") != null || ((string?)property.Property("kind") ?? "") is "Texture" or "Cubemap";
    private static bool HasValue(AssetNode? property)
        => property != null && (IsTexture(property) ? !string.IsNullOrEmpty((string?)property.Property("ref")) : property.Value.Length > 0);
    /// <summary>Missing, or an unassigned texture slot. Authored values are never overwritten.</summary>
    private static bool Fillable(AssetNode? property)
        => property == null || IsTexture(property) && string.IsNullOrEmpty((string?)property.Property("ref"));
    private static bool NeedsKind(AssetNode property, string kind)
    {
        var current = (string?)property.Property("kind") ?? "";
        return kind switch
        {
            "Boolean" => current != "Boolean" && ToBoolean(property.Value) != null,
            "Float" => current is "Range" or "Int" or "Integer" && float.TryParse(property.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _),
            _ => false
        };
    }
    private static void ConvertKind(AssetNode property, string kind)
    {
        if (kind == "Boolean")
            property.Value = ToBoolean(property.Value) == true ? "true" : "false";
        property.SetProperty("kind", kind);
    }
    /// <summary>Reads a toggle the way the renderer does: true/false, or a number above 0.5.</summary>
    private static bool? ToBoolean(string value)
        => bool.TryParse(value, out var flag) ? flag
            : float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number > .5f : null;
    private static void SetBoolean(AssetNode material, string name, bool value)
    {
        if (Find(material, name) is { } property)
        {
            property.Value = value ? "true" : "false";
            property.SetProperty("kind", "Boolean");
        }
        else
            material.Add(new AssetNode("property", new AssetProperty("name", name), new AssetProperty("kind", "Boolean")) { Value = value ? "true" : "false" });
    }
    /// <summary>The declared kind of a shader input, for material properties saved without a "kind" (for example
    /// extracted materials' _Color and _EmissionColor); empty when the property is not a known input.</summary>
    internal static string Kind(string property)
        => Common.Concat(Specific.Values.SelectMany(inputs => inputs)).FirstOrDefault(input => input.Name == property).Kind ?? "";
    internal static bool Visible(string shader, string property)
    {
        // Retro draws _RetroEmissionColor/_RetroEmissionMap instead; the common emission slots stay saved for shader switches.
        if (property is "_EmissionColor" or "_EmissionMap" && MaterialShaderNames.Normalize(shader) == "Native/Retro")
            return false;
        return !Specific.Values.SelectMany(inputs => inputs).Any(input => input.Name == property)
            || Inputs(shader).Any(input => input.Name == property);
    }
}
