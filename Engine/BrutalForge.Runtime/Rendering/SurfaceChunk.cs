namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// One independently culled piece of a <see cref="MapSurface"/>. Chunk <paramref name="X"/>/<paramref name="Z"/> are grid
/// coordinates; chunks one step apart are neighbours. Vertices <paramref name="FirstVertex"/>.. and indices
/// <paramref name="FirstIndex"/>.. of the surface belong to this chunk alone (shared border vertices are duplicated).
/// </summary>
/// <remarks>
/// With <paramref name="Columns"/> and <paramref name="Rows"/> set, the chunk is a regular heightfield grid that the renderer may
/// draw at reduced detail: its vertices are (Columns + 1) x (Rows + 1) samples, row by row, and its full-detail indices split each
/// cell (x,z) into (x,z)-(x,z+1)-(x+1,z) and (x+1,z)-(x,z+1)-(x+1,z+1). Neighbouring grid chunks must share border positions and
/// start on multiples of 32 cells so that coarser levels line up. Without them the chunk is only culled.
/// </remarks>
public readonly record struct SurfaceChunk(int X, int Z, int FirstVertex, int VertexCount, int FirstIndex, int IndexCount, int Columns = 0, int Rows = 0)
{
    public bool Grid => Columns > 0 && Rows > 0;
}
