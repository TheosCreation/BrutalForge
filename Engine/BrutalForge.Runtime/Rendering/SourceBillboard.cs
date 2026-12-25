using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Source Billboard.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Rendering.SourceBillboard.html">Open in Script Reference</seealso>.</remarks>
public sealed record SourceBillboard(float4x4 Frame, GameComponentData Data)
{
    public static SourceBillboard? From(AssetNode entity)
    {
        var owner = entity.AncestorsAndSelf("entity").FirstOrDefault(e => GameComponentData.Find(e, "AlwaysLookAtCamera") is { } c && c.Boolean("m_Enabled", true));
        if (owner == null)
            return null;
        float4x4 reflect = float4x4.CreateScale(1, 1, -1);
        var transform = owner.Child("transform");
        // A native transform's world is already render space; imported (source space) worlds are mirrored on Z. Mirroring a
        // native world put the billboard on the far side of Z = 0 (a Workshop Shelliot's prompt floated away from him).
        if ((bool?)transform?.Property("native") == true)
            return new(SceneDocument.World(owner), GameComponentData.Find(owner, "AlwaysLookAtCamera")!);
        var world = transform?.Property("world") == null
            ? SceneDocument.World(owner)
            : GameAssetCatalog.Matrix((string?)transform.Property("world"));
        return new(reflect * world * reflect, GameComponentData.Find(owner, "AlwaysLookAtCamera")!);
    }
    public float4x4 Transform(float3 eye, float3 forward)
        => Transform(eye, forward, float4x4.Identity);

    public float4x4 Transform(float3 eye, float3 forward, float4x4 worldTransform)
    {
        var frame = Frame * worldTransform;
        if (!float4x4.Invert(frame, out float4x4 inverse) || !float4x4.Decompose(frame, out float3 scale, out _, out float3 at))
            return float4x4.Identity;
        float3 target = eye;
        if (!Data.Boolean("useXAxis", true))
            target.X = at.X;
        if (!Data.Boolean("useYAxis", true) || Data.Boolean("preferCameraOverHead"))
            target.Y = at.Y;
        if (!Data.Boolean("useZAxis", true))
            target.Z = at.Z;
        float3 direction = Data.Boolean("faceScreenInsteadOfCamera") ? -forward : target - at;
        if (direction.LengthSquared() < .00001f)
            return float4x4.Identity;
        direction = float3.Normalize(direction);
        var euler = Data.Vector("rotationOffsetEuler", float3.Zero) * MathF.PI / 180;
        float4x4 offset = float4x4.CreateFromYawPitchRoll(-euler.Y, -euler.X, euler.Z);
        return inverse * float4x4.CreateScale(scale) * offset * float4x4.CreateWorld(at, direction, Math.Abs(direction.Y) > .999f ? float3.UnitZ : float3.UnitY);
    }
}
