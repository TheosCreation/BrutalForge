using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal void SetRuntimeScenePreview(AssetNode? hierarchy)
    {
        runtimePreviewWeapon = null;
        hasRuntimePreviewCamera = false;
        if (hierarchy == null)
        {
            runtimePreviewVisuals = [];
            return;
        }
        if (hierarchy.Property("runtimeCameraEye") is { } cameraEye && hierarchy.Property("runtimeCameraForward") is { } cameraForward)
        {
            runtimePreviewCameraEye = SceneDocument.Vector(cameraEye.Value);
            runtimePreviewCameraForward = SceneDocument.Vector(cameraForward.Value);
            hasRuntimePreviewCamera = true;
        }
        var visuals = new List<RuntimePreviewVisual>();
        foreach (var entity in hierarchy.Descendants("entity"))
        {
            string? Value(string name) => (string?)entity.Property(name);
            float Number(string name, float fallback = 0) => float.TryParse(Value(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : fallback;
            if (Value("runtimeVisualWeaponPrefab") is { Length: > 0 } weaponPrefab && Value("runtimeVisualWeaponTransform") is { } weaponTransform)
                runtimePreviewWeapon = new(weaponPrefab, GameAssetCatalog.Matrix(weaponTransform), Value("runtimeVisualWeaponAnimation"), Number("runtimeVisualWeaponAnimationTime"));
            var component = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") is "Runtime.Enemy" or "Runtime.Projectile");
            if (component == null)
                continue;
            bool enemy = (string?)component.Property("type") == "Runtime.Enemy";
            bool Flag(string name, bool fallback = false) => bool.TryParse(Value(name), out var flag) ? flag : fallback;
            float3 Vector(string name, float3 fallback) => Value(name) is { } text ? SceneDocument.Vector(text) : fallback;
            var position = Vector("runtimeWorldPosition", float3.Zero);
            visuals.Add(new(enemy, (bool?)entity.Property("active") != false, Value("runtimeVisualPrefab"), position,
                Vector("runtimeVisualDirection", float3.Zero), Number("runtimeVisualYaw"), Value("runtimeVisualRotation"), Vector("runtimeVisualScale", float3.One),
                Vector("runtimeVisualCenterOffset", float3.Zero), Value("runtimeVisualAnimation"), Number("runtimeVisualAnimationTime"),
                Number("runtimeVisualAge"), Vector("runtimeVisualColor", float3.One), Flag("runtimeVisualHitFlash"), Flag("runtimeVisualBoss"), Flag("runtimeVisualDead"),
                Value("runtimeVisualEyeAimBonePath"), Vector("runtimeVisualAimDirection", float3.Zero)));
        }
        runtimePreviewVisuals = visuals.ToArray();
    }
}
