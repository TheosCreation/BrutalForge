using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.OpenGlApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using static Brutal.OpenGlApi.OpenGl;
using BrutalForge.Runtime.Text;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Real-time sun: the first visible, enabled directional <c>Engine.Light</c> in the level lights the world with its
/// rotation, colour and intensity. Levels without one (or with it disabled or hidden) have no sun.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>Scales intensity so a white light at intensity 1 matches the former built-in sun's strength.</summary>
    internal const float SunScale = .5f;
    internal SceneGeometry? sunMap;
    internal (string Id, AssetNode Entity, AssetNode Light)[] sunCandidates = [];
    internal AssetNode? sceneLighting;

    internal void ApplySun(IRenderWorld world)
    {
        if (Sun(world) is { } sun)
        {
            WorldUniform(Uniform("uHasSun"), 1);
            WorldUniform(Uniform("uSunDirection"), sun.Direction);
            WorldUniform(Uniform("uSunColor"), sun.Color);
        }
        else
            WorldUniform(Uniform("uHasSun"), 0);
        // A SceneLighting component replaces the renderer's fixed ambient; read each frame so edits show at once.
        if (sceneLighting is { } component && (bool?)component.Property("enabled") != false)
        {
            var ambient = SceneLighting.ReadSettings(component).AmbientColor;
            WorldUniform(Uniform("uAmbientOverride"), 1);
            WorldUniform(Uniform("uAmbientColor"), new float3(Math.Max(0, ambient.R), Math.Max(0, ambient.G), Math.Max(0, ambient.B)));
        }
        else
            WorldUniform(Uniform("uAmbientOverride"), 0);
    }

    /// <summary>Direction towards the light (render space) and its colour times intensity, or null when the level has no sun.</summary>
    // The sun is asked for by every scene draw (main view, each portal view, each probe face) and their shadow passes; the
    // light component is read once per frame, which still shows editor edits at once.
    internal (int Frame, SceneGeometry? Map, (float3 Direction, float3 Color)? Sun) sunThisFrame = (-1, null, null);
    internal (float3 Direction, float3 Color)? Sun(IRenderWorld world)
    {
        if (sunThisFrame.Frame == portalFrame && ReferenceEquals(sunThisFrame.Map, world.Scene))
            return sunThisFrame.Sun;
        var sun = ReadSun(world);
        sunThisFrame = (portalFrame, world.Scene, sun);
        return sun;
    }
    internal (float3 Direction, float3 Color)? ReadSun(IRenderWorld world)
    {
        var map = world.Scene;
        if (!ReferenceEquals(map, sunMap) || sunCandidates.Any(candidate => Detached(candidate.Light, map?.GameData))
            || sceneLighting != null && Detached(sceneLighting, map?.GameData))
        {
            sunMap = map;
            sceneLighting = map?.GameData == null ? null : SceneLighting.Find(map.GameData);
            sunCandidates = map?.GameData == null ? [] : map.GameData.Descendants("entity")
                .SelectMany(e => e.Children("component").Where(c => (string?)c.Property("type") == "Engine.Light" && (bool?)c.Property("enabled") != false)
                    .Select(c => ((string)e.Property("id")!, e, c))).ToArray();
        }
        var state = map?.RuntimeState;
        foreach (var (id, entity, component) in sunCandidates)
        {
            // Read each frame so editing the light's colour, intensity or type shows immediately.
            var light = ComponentDocument.Load<Light>(component);
            if (light.Kind != LightKind.Directional) continue;
            // Authored inactive objects and objects hidden at runtime (e.g. a weather's own light) do not shine.
            if (state != null ? !state.Visible(id) : (bool?)entity.Property("activeInHierarchy") == false) continue;
            if (state == null && entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false)) continue;
            // Same convention as the editor's light gizmo: the hierarchy's world matrix (not the cached "world" text, which
            // load paths store differently), mirrored on Z for imported transforms; the light shines along its -Z.
            var transform = SceneDocument.World(entity);
            if ((bool?)entity.Child("transform")?.Property("native") != true)
            {
                var reflect = float4x4.CreateScale(1, 1, -1);
                transform = reflect * transform * reflect;
            }
            // A live transform (the editor's gizmo drag or Animate posing) replaces the saved one: RuntimeWorld is the full
            // render-space world it set, not a change to stack on top.
            if (state != null && state.RenderTransform(id) != float4x4.Identity)
                transform = state.RuntimeWorld(id);
            var towards = float3.TransformNormal(float3.UnitZ, transform);
            if (towards.LengthSquared() < 1e-10f) continue;
            return (float3.Normalize(towards), new float3(light.Color.R, light.Color.G, light.Color.B) * Math.Max(0, light.Intensity) * SunScale);
        }
        return null;
    }
}
