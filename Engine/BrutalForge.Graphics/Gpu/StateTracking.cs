namespace BrutalForge.Graphics;

// State tracking shared by the backends that turn the immediate API into an explicit one (Vulkan, Direct3D 12).

/// <summary>Objects by name, as OpenGL names them (0 is none).</summary>
internal sealed class ObjectTable<T> where T : class
{
    private readonly List<T?> items = [null];
    private readonly Stack<uint> free = new();
    public uint Add(T item)
    {
        if (free.TryPop(out var id))
        {
            items[(int)id] = item;
            return id;
        }
        items.Add(item);
        return (uint)(items.Count - 1);
    }
    public T? this[uint id] => id < items.Count ? items[(int)id] : null;
    public void Remove(uint id)
    {
        if (id == 0 || id >= items.Count || items[(int)id] == null)
            return;
        items[(int)id] = null;
        free.Push(id);
    }
    public IEnumerable<T> All => items.Where(item => item != null)!;
}

/// <summary>OpenGL's render state, as last set.</summary>
internal struct RenderState
{
    public bool Blend, DepthTest, CullFace, ScissorTest, PolygonOffsetFill, PrimitiveRestart, RasterizerDiscard, DepthClamp;
    public BlendFactor SrcColor, DstColor, SrcAlpha, DstAlpha;
    public BlendOp ColorOp, AlphaOp;
    public bool DepthWrite;
    public CompareFunc DepthFunc;
    public byte ColorMask; // RGBA bits
    public PolygonFace CullFaceMode;
    public FrontFaceMode FrontFace;
    public PolygonFill PolygonMode;
    public float OffsetFactor, OffsetUnits;
}
