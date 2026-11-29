using BrutalForge.Runtime.Physics;

namespace BrutalForge.Runtime.Player;

/// <summary>Says whether the simulation may advance this frame (menus, loading, a stopped clock). Every registered gate must agree.</summary>
public interface IPlayerSimulationGate
{
    bool CanSimulate(PlayerFrame frame);
}

/// <summary>
/// Runs the scene: its scripts' frame phase once per frame, after the game's own services, and a whole simulation step
/// (scripts, physics, after-physics) per fixed step. Games register their <see cref="SceneSimulation"/>; they do not step it.
/// </summary>
public sealed class PlayerWorldService(PlayerSession session, SceneSimulation world, IEnumerable<IPlayerSimulationGate> gates) : IPlayerFrameService, IPlayerFixedService
{
    private readonly IPlayerSimulationGate[] gates = [.. gates];

    public void UpdateFrame(PlayerFrame frame)
    {
        world.UpdateFrame(frame.DeltaSeconds);
        var allowed = true;
        foreach (var gate in gates)
            allowed &= gate.CanSimulate(frame);
        session.SimulationEnabled = allowed;
    }

    public void FixedUpdate(float dt) => world.Step();
}
