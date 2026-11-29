using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Animation;

namespace BrutalForge.Editor;

internal static class AnimationPreviewData
{
    internal static void Sample(GameAnimationClip? clip, AssetNode root, float time)
    {
        if (clip == null)
            return;
        time = clip.Loop && clip.Duration > 0 ? time % clip.Duration : Math.Clamp(time, 0, Math.Max(0, clip.Duration));
        var eulers = new Dictionary<AssetNode, float3>();
        var rotations = new Dictionary<AssetNode, floatQuat>();
        foreach (var curve in clip.Curves)
        {
            var entity = AnimationTimelineData.Resolve(root, curve.Path);
            if (entity?.Child("transform") is not { } transform)
                continue;
            if (curve.Property.StartsWith("localEulerAngles", StringComparison.Ordinal))
            {
                var axis = "xyz".IndexOf(curve.Property[^1]);
                if (axis < 0)
                    continue;
                var euler = eulers.GetValueOrDefault(transform);
                euler[axis] = curve.Sample(time);
                eulers[transform] = euler;
                continue;
            }
            foreach (var (attribute, prefix, fallback) in AnimationTimelineData.Transforms)
            {
                if (!curve.Property.StartsWith(prefix + ".", StringComparison.Ordinal))
                    continue;
                var values = ((string?)transform.Property(attribute) ?? fallback).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                var index = "xyzw".IndexOf(curve.Property[^1]);
                if (index < 0 || index >= values.Length)
                    continue;
                if (attribute == "rotation")
                    rotations.TryAdd(transform, new floatQuat(values[0], values[1], values[2], values[3]));
                values[index] = curve.Sample(time);
                transform.SetProperty(attribute, string.Join(' ', values.Select(AnimationTimelineData.Text)));
            }
        }
        // Euler channels use the same axis order and precedence as GameModel playback.
        foreach (var (transform, euler) in eulers)
        {
            floatQuat q = floatQuat.CreateFromYawPitchRoll(euler.Y * MathF.PI / 180, euler.X * MathF.PI / 180, euler.Z * MathF.PI / 180);
            WriteRotation(transform, q);
        }
        foreach (var (transform, rest) in rotations)
        {
            var values = ((string)transform.Property("rotation")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            floatQuat q = new floatQuat(values[0], values[1], values[2], values[3]);
            WriteRotation(transform, q.LengthSquared() > 1e-12f ? floatQuat.Normalize(q) : rest);
        }
        foreach (var transform in root.DescendantsAndSelf("entity").Children("transform"))
            transform.Property("world")?.Remove();
    }

    private static void WriteRotation(AssetNode transform, floatQuat rotation)
        => transform.SetProperty("rotation", string.Join(' ', new[] { rotation.X, rotation.Y, rotation.Z, rotation.W }.Select(AnimationTimelineData.Text)));

    internal static void ApplyController(AnimatorPlayback playback, AssetNode root)
    {
        var destination = new AssetNode(root);
        Sample(playback.State.Clip, destination, playback.Time);
        if (playback.PreviousStateId is { } previous)
        {
            Sample(playback.Controller.States[previous].Clip, root, playback.PreviousTime);
            var targets = destination.DescendantsAndSelf("entity").ToDictionary(e => (string)e.Property("id")!);
            foreach (var entity in root.DescendantsAndSelf("entity"))
            {
                if (entity.Child("transform") is not { } transform || targets[(string)entity.Property("id")!].Child("transform") is not { } target)
                    continue;
                foreach (var (attribute, _, fallback) in AnimationTimelineData.Transforms)
                {
                    float[] Read(AssetNode t) => ((string?)t.Property(attribute) ?? fallback).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    var a = Read(transform);
                    var b = Read(target);
                    if (attribute == "rotation")
                    {
                        floatQuat Rotation(float[] q)
                        {
                            floatQuat value = new floatQuat(q[0], q[1], q[2], q[3]);
                            return value.LengthSquared() > 1e-10f ? floatQuat.Normalize(value) : floatQuat.Identity;
                        }
                        floatQuat q = floatQuat.Slerp(Rotation(a), Rotation(b), playback.Blend);
                        a = [q.X, q.Y, q.Z, q.W];
                    }
                    else
                    for (var i = 0; i < a.Length; i++)
                        a[i] += (b[i] - a[i]) * playback.Blend;
                    transform.SetProperty(attribute, string.Join(' ', a.Select(AnimationTimelineData.Text)));
                }
                transform.Property("world")?.Remove();
            }
        }
        else
        {
            var targets = destination.DescendantsAndSelf("entity").ToDictionary(e => (string)e.Property("id")!);
            foreach (var entity in root.DescendantsAndSelf("entity"))
            if (entity.Child("transform") is { } transform && targets[(string)entity.Property("id")!].Child("transform") is { } target)
                transform.ReplaceProperties(target.Properties());
        }
    }
}
