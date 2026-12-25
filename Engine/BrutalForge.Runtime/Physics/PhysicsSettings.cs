using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Physics;

/// <summary>
/// The project's simulation settings: gravity and the fixed timestep. Edited in the editor's Physics settings, saved with the
/// physics layers in <c>ProjectSettings/Physics.json</c>.
/// </summary>
public sealed record PhysicsSettings
{
    public const float MinimumTimestep = 1f / 1000, MaximumTimestep = 1f / 10;

    /// <summary>Acceleration of bodies and characters in 3D worlds, in metres per second squared.</summary>
    public float3 Gravity { get; init; } = new(0, -9.81f, 0);
    /// <summary>Acceleration of bodies in 2D worlds.</summary>
    public float2 Gravity2D { get; init; } = new(0, -9.81f);
    /// <summary>Seconds simulated by each fixed step.</summary>
    public float FixedTimestep { get; init; } = 1f / 60;

    /// <summary>
    /// Seconds each fixed step simulates when the game runs: <see cref="FixedTimestep"/>, but at most 60 steps a second on a
    /// <see cref="Rendering.DeviceTier.Low"/> phone or tablet, whose CPU cannot afford more (movement integrates slightly
    /// differently). A desktop's tier only reflects its GPU, so its physics never change.
    /// </summary>
    public float RuntimeTimestep => Rendering.DeviceClass.Mobile && Rendering.DeviceClass.Tier == Rendering.DeviceTier.Low
        ? Math.Max(FixedTimestep, 1f / 60) : FixedTimestep;

    /// <summary>The open project's settings. Worlds take their gravity when they are created.</summary>
    public static PhysicsSettings Current => PhysicsLayerSettings.Current.Simulation;

    public void Validate()
    {
        if (!float.IsFinite(Gravity.LengthSquared()) || !float.IsFinite(Gravity2D.LengthSquared()))
            throw new InvalidDataException("Gravity must be finite.");
        if (!float.IsFinite(FixedTimestep) || FixedTimestep is < MinimumTimestep or > MaximumTimestep)
            throw new InvalidDataException("The fixed timestep must be between 0.001 and 0.1 seconds.");
    }

    internal static PhysicsSettings Read(AssetNode node)
    {
        var settings = new PhysicsSettings();
        if (node.Property("gravity") is { } gravity)
            settings = settings with { Gravity = SceneDocument.Vector(gravity.Value) };
        if (node.Property("gravity2D") is { } flat)
        {
            var value = SceneDocument.Vector(flat.Value + " 0");
            settings = settings with { Gravity2D = new(value.X, value.Y) };
        }
        if ((float?)node.Property("fixedTimestep") is { } timestep)
            settings = settings with { FixedTimestep = timestep };
        settings.Validate();
        return settings;
    }

    internal void Write(AssetNode node)
    {
        Validate();
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        node.SetProperty("gravity", SceneDocument.Text(Gravity));
        node.SetProperty("gravity2D", Gravity2D.X.ToString("R", culture) + " " + Gravity2D.Y.ToString("R", culture));
        node.SetProperty("fixedTimestep", FixedTimestep.ToString("R", culture));
    }
}
