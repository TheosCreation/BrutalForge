using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Wind from the level's first visible, enabled <see cref="Wind"/> component, read from the scene each frame (so it shows in
/// the editor's Scene view and follows edits). The world shader bends <c>Native/Foliage</c> surfaces with it
/// (<see cref="Assets.GameMaterial.WindSway"/>).
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>Active wind for this frame: direction (unit, on the ground plane), tip bend in metres, gust speed, gust size and flutter.</summary>
    internal readonly record struct WindSettings(float2 Direction, float Strength, float Speed, float GustSize, float Flutter)
    {
        public static WindSettings None => new(new(0, 1), 0, 0, 1, 0);
    }

    internal WindSettings wind = WindSettings.None;
    internal SceneGeometry? windMap;
    internal (string Id, AssetNode Component)[] windCandidates = [];
    internal long nextWindScan;

    internal static bool IsWindComponent(AssetNode component) => (string?)component.Property("type") is { } type
        && (type == nameof(Wind) || type == typeof(Wind).FullName);

    /// <summary>The level's active wind, or <see cref="WindSettings.None"/>.</summary>
    internal WindSettings Wind(IRenderWorld world)
    {
        var map = world.Scene;
        // Rescan for a new map, for edited (replaced) nodes, and a few times a second for components added in place.
        if (!ReferenceEquals(map, windMap) || Environment.TickCount64 >= nextWindScan
            || windCandidates.Any(candidate => Detached(candidate.Component, map?.GameData)))
        {
            windMap = map;
            nextWindScan = Environment.TickCount64 + 250;
            windCandidates = map?.GameData == null ? [] : map.GameData.Descendants("entity")
                .SelectMany(e => e.Children("component").Where(IsWindComponent).Select(c => ((string)e.Property("id")!, c))).ToArray();
        }
        var state = map?.RuntimeState;
        foreach (var (id, component) in windCandidates)
        {
            if ((bool?)component.Property("enabled") == false)
                continue;
            if (state != null ? !state.Visible(id) : !AuthoredActive(component.Parent))
                continue;
            var settings = new Wind();
            try
            {
                ComponentAuthoring.Apply(settings, component, static (_, _) => null);
            }
            catch (System.Text.Json.JsonException)
            {
                continue; // A half-typed value in the inspector; keep the scene drawing.
            }
            static float Finite(float value, float fallback) => float.IsFinite(value) ? value : fallback;
            var angle = Finite(settings.Direction, 0) * MathF.PI / 180;
            return new(new(MathF.Sin(angle), MathF.Cos(angle)), Math.Max(0, Finite(settings.Strength, 0)), Finite(settings.Speed, 0),
                Math.Max(.1f, Finite(settings.GustSize, 9)), Math.Max(0, Finite(settings.Flutter, 0)));
        }
        return WindSettings.None;
    }

    /// <summary>Sets the world shader's wind for this view (call with the world program in use).</summary>
    internal void ApplyWind()
    {
        WorldUniform(Uniform("uWind"), new float4(wind.Direction.X, wind.Direction.Y, wind.Strength, wind.Speed));
        WorldUniform(Uniform("uWindShape"), new float2(wind.GustSize, wind.Flutter));
    }
}
