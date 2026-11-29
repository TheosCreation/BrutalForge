using static BrutalForge.Import.AssimpNumerics;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using Assimp;
using BrutalForge.Runtime.Animation;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Import;

public sealed partial class ModelImporter
{
    private int WriteAnimations(Scene scene, AssetNode root)
    {
        var references = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var a = 0; a < scene.AnimationCount; a++)
        {
            var animation = scene.Animations[a];
            var name = animation.Name;
            if (name.Length == 0)
                name = "Animation " + a;
            var stem = name;
            for (var suffix = 1; !names.Add(name); suffix++)
                name = stem + " " + suffix;
            var ticks = animation.TicksPerSecond > 0 ? animation.TicksPerSecond : 25;
            var duration = animation.DurationInTicks / ticks;
            if (!double.IsFinite(duration) || duration < 0 || duration > 600)
                throw new InvalidDataException("Imported clip duration must be between 0 and 600 seconds.");
            if (animation.MeshAnimationChannelCount > 0 || animation.MeshMorphAnimationChannelCount > 0)
                warnings.Add(name + ": mesh/morph animation channels are not imported yet.");
            var xml = new AssetNode("animation", new AssetProperty("name", name), new AssetProperty("duration", duration), new AssetProperty("fps", 60), new AssetProperty("loop", true), new AssetProperty("humanoid", false));
            for (var c = 0; c < animation.NodeAnimationChannelCount; c++)
            {
                var channel = animation.NodeAnimationChannels[c];
                var node = ResolveNode(channel.NodeName);
                var transform = node.Entity.Child("transform")!;
                float3 restPosition = GameAssetCatalog.Vector((string?)transform.Property("position"));
                float3 restScale = GameAssetCatalog.Vector((string?)transform.Property("scale"));
                var q = GameAssetCatalog.Numbers((string?)transform.Property("rotation"), 4);
                floatQuat restRotation = new floatQuat(q[0], q[1], q[2], q[3]);
                var samples = Math.Max(1, (int)Math.Ceiling(duration * 60));
                var times = new float[samples + 1];
                var poses = new JointTransform[samples + 1];
                floatQuat? previous = null;
                for (var s = 0; s <= samples; s++)
                {
                    times[s] = (float)Math.Min(duration, s / 60.0);
                    var t = times[s] * ticks;
                    floatQuat rotation = Rotation(channel.RotationKeys, t, restRotation);
                    if (previous is { } p && floatQuat.Dot(p, rotation) < 0)
                        rotation = new(-rotation.X, -rotation.Y, -rotation.Z, -rotation.W);
                    previous = rotation;
                    poses[s] = new(Vector(channel.PositionKeys, t, restPosition), rotation, Vector(channel.ScalingKeys, t, restScale));
                }
                for (var axis = 0; axis < 3; axis++)
                {
                    var component = axis;
                    Curve("m_LocalPosition." + "xyz"[axis], p => p.Position[component]);
                    Curve("m_LocalScale." + "xyz"[axis], p => p.Scale[component]);
                }
                for (var axis = 0; axis < 4; axis++)
                {
                    var component = axis;
                    Curve("m_LocalRotation." + "xyzw"[axis], p => component switch { 0 => p.Rotation.X, 1 => p.Rotation.Y, 2 => p.Rotation.Z, _ => p.Rotation.W });
                }
                void Curve(string property, Func<JointTransform, float> value)
                {
                    var curve = new AssetNode("curve", new AssetProperty("path", node.Path), new AssetProperty("type", "Engine.Transform"), new AssetProperty("property", property));
                    for (var s = 0; s < times.Length; s++)
                    {
                        var v = value(poses[s]);
                        if (!float.IsFinite(v))
                            throw new InvalidDataException("Nonfinite imported animation key.");
                        float Slope(int from, int to) => (value(poses[to]) - value(poses[from])) / Math.Max(.000001f, times[to] - times[from]);
                        curve.Add(new AssetNode("key", new AssetProperty("time", F(times[s])), new AssetProperty("value", F(v)), new AssetProperty("in", F(s > 0 ? Slope(s - 1, s) : 0)), new AssetProperty("out", F(s + 1 < times.Length ? Slope(s, s + 1) : 0))));
                    }
                    xml.Add(curve);
                }
            }
            var file = "animations/" + a + ".json";
            Xml(file, xml);
            references.Add(Add("clip-" + a, name, "Engine.AnimationClip", file));
        }
        if (references.Count > 0)
        {
            var id = Add("controller", "Imported animations", "UnityEditor.Animations.AnimatorController", "animations/controller.json");
            Xml("animations/controller.json", new AssetNode("data", references.Select((r, i) => new AssetNode("field", new AssetProperty("name", "clips[" + i + "]"), new AssetProperty("ref", r)))));
            root.Add(new AssetNode("component", new AssetProperty("id", Id("animator")), new AssetProperty("type", "Engine.Animator"), new AssetNode("field", new AssetProperty("name", "m_Controller"), new AssetProperty("ref", id))));
        }
        return references.Count;
    }
    private static float3 Vector(IReadOnlyList<VectorKey> keys, double time, float3 fallback)
    {
        var count = keys.Count;
        if (count == 0)
            return fallback;
        if (time <= keys[0].Time)
            return Native(keys[0].Value);
        var hi = 1;
        while (hi < count && keys[hi].Time < time)
            hi++;
        if (hi >= count)
            return Native(keys[count - 1].Value);
        var a = keys[hi - 1];
        var b = keys[hi];
        if (a.Interpolation == AnimationInterpolation.Step)
            return Native(a.Value);
        return float3.Lerp(Native(a.Value), Native(b.Value), (float)((time - a.Time) / Math.Max(1e-12, b.Time - a.Time)));
    }
    private static floatQuat Rotation(IReadOnlyList<QuaternionKey> keys, double time, floatQuat fallback)
    {
        static floatQuat Q(floatQuat q)
        {
            floatQuat result = new floatQuat(q.X, q.Y, q.Z, q.W);
            return result.LengthSquared() > 1e-12f ? floatQuat.Normalize(result) : floatQuat.Identity;
        }
        var count = keys.Count;
        if (count == 0)
            return fallback;
        if (time <= keys[0].Time)
            return Q(Native(keys[0].Value));
        var hi = 1;
        while (hi < count && keys[hi].Time < time)
            hi++;
        if (hi >= count)
            return Q(Native(keys[count - 1].Value));
        var a = keys[hi - 1];
        var b = keys[hi];
        if (a.Interpolation == AnimationInterpolation.Step)
            return Q(Native(a.Value));
        return floatQuat.Slerp(Q(Native(a.Value)), Q(Native(b.Value)), (float)((time - a.Time) / Math.Max(1e-12, b.Time - a.Time)));
    }
}
