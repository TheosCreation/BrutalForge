using Brutal.Numerics;

namespace BrutalForge.Runtime.Navigation;

/// <summary>
/// Steers along a <see cref="NavPath"/>: flies to air points and walks (horizontal velocity only)
/// to ground points. <see cref="Layer"/> says which movement the agent should use this step,
/// so a hybrid agent switches between gravity and flight at take-off and landing points.
/// </summary>
public sealed class NavPathFollower
{
    private NavPathPoint[] path = [];
    private int index;
    public float3 Velocity { get; private set; }
    public float Speed { get; set; } = 10;
    public float Acceleration { get; set; } = 30;
    public float StoppingDistance { get; set; } = .75f;
    /// <summary>Height of the agent's centre above its feet; ground points are on the surface.</summary>
    public float GroundOffset { get; set; } = 1;
    public bool HasPath => index < path.Length;
    /// <summary>The layer of the point being approached; the last layer once the path ends.</summary>
    public NavLayer Layer { get; private set; } = NavLayer.Ground;
    public IReadOnlyList<NavPathPoint> Points => path;
    public int Index => index;

    public void SetPath(NavPath result, NavLayer idle = NavLayer.Ground)
    {
        path = result.ReachedDestination ? result.Points : [];
        index = 0;
        Layer = path.Length > 0 ? path[Math.Min(1, path.Length - 1)].Layer : idle;
    }

    public float3 Step(float3 position, float dt)
    {
        if (dt <= 0)
            return Velocity;
        while (index < path.Length && Reached(position, index))
            index++;
        if (index < path.Length)
            Layer = path[index].Layer;
        if (index >= path.Length)
        {
            // Arrived: brake.
            Velocity = Approach(float3.Zero, dt);
            return Velocity;
        }
        var point = path[index];
        float3 target = Target(index);
        float3 delta = target - position;
        if (point.Layer == NavLayer.Ground)
            delta.Y = 0;
        var distance = delta.Length();
        // Flight brakes into every waypoint so fast flyers cannot orbit or overshoot one;
        // walking keeps speed through corners and brakes only for the last point.
        var remaining = point.Layer == NavLayer.Air || index == path.Length - 1 ? distance : float.PositiveInfinity;
        var speed = Math.Min(Speed, MathF.Sqrt(2 * Acceleration * remaining));
        float3 desired = distance > 1e-5f ? delta / distance * speed : float3.Zero;
        Velocity = Approach(desired, dt);
        if (point.Layer == NavLayer.Ground)
            Velocity = new(Velocity.X, 0, Velocity.Z);
        return Velocity;
    }

    private float3 Target(int i)
    {
        var point = path[i];
        // A landing point sits on the surface: fly to the agent's centre height above it.
        return Landing(i) ? point.Position + float3.UnitY * GroundOffset : point.Position;
    }

    private bool Landing(int i) => path[i].Layer == NavLayer.Air && i + 1 < path.Length && path[i + 1].Layer == NavLayer.Ground;

    private bool Reached(float3 position, int i)
    {
        var point = path[i];
        float3 delta = Target(i) - position;
        if (point.Layer == NavLayer.Ground || Landing(i))
        {
            // Ground points: plan distance, within a body height vertically.
            if (Math.Abs(delta.Y) > GroundOffset * 2 + 1)
                return false;
            delta.Y = 0;
        }
        return delta.LengthSquared() < StoppingDistance * StoppingDistance;
    }

    private float3 Approach(float3 desired, float dt)
    {
        var change = desired - Velocity;
        var maxChange = Acceleration * dt;
        return Velocity + (change.LengthSquared() > maxChange * maxChange ? float3.Normalize(change) * maxChange : change);
    }

    public void Reset()
    {
        path = [];
        index = 0;
        Velocity = float3.Zero;
    }

    public void Reset(float3 velocity)
    {
        Reset();
        Velocity = velocity;
    }
}
