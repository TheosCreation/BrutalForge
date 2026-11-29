namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// Put on a rift that several other rifts lead into. Whenever the player comes out of this rift, it leads back to the
/// rift they went in through, so walking back through it returns them where they came from (the illusion of one
/// space). Level reset and checkpoint restore put its authored pair back. The rift's own Pair Portal is the
/// starting destination.
/// </summary>
public sealed class PortalReturnToEntry : SceneBehaviour
{
}
