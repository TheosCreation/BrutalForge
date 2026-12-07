
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using BrutalForge.Graphics;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Runtime.Text;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Distance fog from the level's first visible, enabled <see cref="Components.World.Weather.Fog"/> component, read from the
/// scene each frame (so it shows in the editor's Scene view and follows edits). The world shader blends surfaces towards
/// the fog colour with Unity's built-in formulas; the sky takes <see cref="Components.World.Weather.Fog.SkyFog"/>.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>Active fog for this frame: shader mode (0 off), start, end, density, display colour, sky amount.</summary>
    internal readonly record struct FogSettings(int Mode, float Start, float End, float Density, float3 Color, float SkyFog)
    {
        public static FogSettings None => new(0, 0, 0, 0, float3.Zero, 0);
    }

    internal SceneGeometry? fogMap;
    internal readonly List<(string Id, AssetNode Component)> fogCandidates = [];
    private static readonly ConditionalWeakTable<AssetNode, LightingValues<FogSettings?>> fogValues = new();
    internal FogSettings fog = FogSettings.None;
    internal long nextFogScan;
    /// <summary>The scene document changed since the last scan (Fog objects may have been added in place).</summary>
    private bool fogSceneEdited = true;
    private AssetNode? fogWatchedRoot;
    private void FogSceneEdited(object? sender, EventArgs e) => fogSceneEdited = true;


    internal static bool IsFogComponent(AssetNode component) => (string?)component.Property("type") is { } type
        && (type == nameof(Fog) || type == typeof(Fog).FullName);

    /// <summary>The level's active fog, or <see cref="FogSettings.None"/>.</summary>
    internal FogSettings Fog(IRenderWorld world)
    {
        var map = world.Scene;
        // Rescan for a new map, for edited (replaced) Fog nodes, and, at most a few times a second, after the scene document
        // changed (Fog objects added in place). An unedited scene is never scanned again.
        var root = map?.GameData;
        if (!ReferenceEquals(root, fogWatchedRoot))
        {
            if (fogWatchedRoot != null)
                fogWatchedRoot.Changed -= FogSceneEdited;
            fogWatchedRoot = root;
            if (root != null)
                root.Changed += FogSceneEdited;
            fogSceneEdited = true;
        }
        if (!ReferenceEquals(map, fogMap) || fogSceneEdited && Environment.TickCount64 >= nextFogScan || FogDetached(root))
        {
            fogMap = map;
            fogSceneEdited = false;
            nextFogScan = Environment.TickCount64 + 250;
            fogCandidates.Clear();
            for (var node = root?.FirstChild; node != null; node = node.NextInSubtree(root!))
                if (node.Name == "component" && node.Parent is { Name: "entity" } entity && IsFogComponent(node))
                    fogCandidates.Add(((string)entity.Property("id")!, node));
        }
        var state = map?.RuntimeState;
        foreach (var (id, component) in fogCandidates)
        {
            if ((bool?)component.Property("enabled") == false)
                continue;
            if (state != null ? !state.Visible(id) : !AuthoredActive(component.Parent))
                continue;
            if (fogValues.GetValue(component, static node => LightingValues<FogSettings?>.Watch(node, ReadFog)).Value is { } settings)
                return settings;
        }
        return FogSettings.None;
    }

    private bool FogDetached(AssetNode? root)
    {
        foreach (var candidate in fogCandidates)
            if (Detached(candidate.Component, root))
                return true;
        return false;
    }

    private static FogSettings? ReadFog(AssetNode component)
    {
        var settings = new Fog();
        try
        {
            ComponentAuthoring.Apply(settings, component, static (_, _) => null);
        }
        catch (System.Text.Json.JsonException)
        {
            return null; // A half-typed value in the inspector; keep the scene drawing.
        }
        static float Finite(float value, float fallback) => float.IsFinite(value) ? value : fallback;
        var color = float3.Clamp(new(Finite(settings.Color.R, .5f), Finite(settings.Color.G, .5f), Finite(settings.Color.B, .5f)), float3.Zero, float3.One);
        return new((int)settings.Mode + 1, Math.Max(0, Finite(settings.Start, 0)), Math.Max(0, Finite(settings.End, 300)),
            Math.Max(0, Finite(settings.Density, .01f)), color, Math.Clamp(Finite(settings.SkyFog, 1), 0, 1));
    }

    /// <summary>
    /// The value to write before post-processing so its tone mapping shows <paramref name="display"/> on screen; the fog
    /// colour is what the player sees, whatever the exposure and tone mapper.
    /// </summary>
    internal float3 PostProcessInput(float3 display)
    {
        var settings = PostProcessing;
        var tone = settings.ToneMapping;
        var exposure = Math.Max(1e-4f, tone == 0 ? Exposure * settings.Exposure / 1.25f : settings.Exposure);
        float Invert(float x)
        {
            x = Math.Clamp(x, 0, .996f);
            if (tone == 0)
                return RetroEffects ? x * 1.25f / exposure : -MathF.Log(1 - x) / exposure;
            if (tone == 1)
                return x / exposure;
            if (tone == 2)
                return x / (1 - x) / exposure;
            // ACES (post.glsl): increasing, so bisect for the input that maps to x.
            static float Aces(float c) => Math.Clamp(c * (2.51f * c + .03f) / (c * (2.43f * c + .59f) + .14f), 0, 1);
            float low = 0, high = 64;
            for (var i = 0; i < 40; i++)
            {
                var middle = (low + high) * .5f;
                if (Aces(middle) < x) low = middle; else high = middle;
            }
            return (low + high) * .5f / exposure;
        }
        return new(Invert(display.X), Invert(display.Y), Invert(display.Z));
    }

    /// <summary>Sets the world shader's fog for this view (call with the world program in use).</summary>
    internal void ApplyFog()
    {
        WorldUniform(Uniform("uFogMode"), fog.Mode);
        if (fog.Mode == 0)
            return;
        WorldUniform(Uniform("uFogParams"), new float3(fog.Start, fog.End, fog.Density));
        WorldUniform(Uniform("uFogColor"), (fog.Color));
        WorldUniform(Uniform("uFogColorHdr"), (PostProcessInput(fog.Color)));
    }

    /// <summary>The sky's fog colour (in the space the sky is drawn in) and amount; amount 0 when there is no sky fog.</summary>
    internal float4 SkyFog() => fog.Mode == 0 || fog.SkyFog <= 0 ? float4.Zero
        : new((renderingPostWorld ? PostProcessInput(fog.Color) : fog.Color), fog.SkyFog);
}
