using Brutal.Numerics;
using BrutalForge.Graphics;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal bool ReuseWorldUniforms { get; set; } = true;
    internal int UniformUploads
    {
        get; set;
    }

    private enum UniformKind : byte { None, Int, Float, Float2, Float3, Float4, Matrix }

    /// <summary>
    /// The last value set for one world shader uniform. World shader variants (see ShaderVariants) are separate programs,
    /// so a value is kept here and given to each variant when it is next used, if it has not seen it yet.
    /// </summary>
    private struct UniformSlot
    {
        public UniformKind Kind;
        /// <summary>False after <see cref="ClearWorldUniforms"/>: the next set uploads even when the value is unchanged.</summary>
        public bool Fresh;
        public int Version;
        public int Int;
        public float4 Vector;
        public float4x4 Matrix;
    }

    private UniformSlot[] uniformSlots = new UniformSlot[256];
    private readonly List<string> uniformSlotNames = [];

    /// <summary>The world shader uniform <paramref name="name"/>, as the handle <c>WorldUniform</c> takes.</summary>
    internal int Uniform(string name)
    {
        // Most names are literals (interned): found by reference without hashing the text, several dozen times per draw.
        if (literalUniformLocations.TryGetValue(name, out var slot))
            return slot;
        if (!uniformLocations.TryGetValue(name, out slot))
        {
            uniformLocations[name] = slot = uniformSlotNames.Count;
            uniformSlotNames.Add(name);
            if (slot >= uniformSlots.Length)
                Array.Resize(ref uniformSlots, uniformSlots.Length * 2);
        }
        if (ReferenceEquals(string.IsInterned(name), name))
            literalUniformLocations[name] = slot;
        return slot;
    }
    internal readonly Dictionary<string, int> uniformLocations = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, int> literalUniformLocations = new(ReferenceEqualityComparer.Instance);

    /// <summary>Makes the next set of every uniform reach the driver, even when its value is unchanged.</summary>
    internal void ClearWorldUniforms()
    {
        for (var i = 0; i < uniformSlotNames.Count; i++)
            uniformSlots[i].Fresh = false;
    }

    private ref UniformSlot ChangedSlot(int slot, UniformKind kind)
    {
        ref var value = ref uniformSlots[slot];
        value.Kind = kind;
        value.Fresh = true;
        value.Version++;
        UniformUploads++;
        return ref value;
    }

    internal void WorldUniform(int slot, int value)
    {
        if (slot < 0)
            return;
        ref var current = ref uniformSlots[slot];
        if (ReuseWorldUniforms && current.Fresh && current.Kind == UniformKind.Int && current.Int == value)
            return;
        ChangedSlot(slot, UniformKind.Int).Int = value;
        activeVariant?.Upload(this, slot);
    }
    internal void WorldUniform(int slot, float value)
    {
        if (slot < 0)
            return;
        ref var current = ref uniformSlots[slot];
        if (ReuseWorldUniforms && current.Fresh && current.Kind == UniformKind.Float && current.Vector.X.Equals(value))
            return;
        ChangedSlot(slot, UniformKind.Float).Vector = new(value, 0, 0, 0);
        activeVariant?.Upload(this, slot);
    }
    internal void WorldUniform(int slot, float2 value)
    {
        if (slot < 0)
            return;
        ref var current = ref uniformSlots[slot];
        if (ReuseWorldUniforms && current.Fresh && current.Kind == UniformKind.Float2 && current.Vector.XY.Equals(value))
            return;
        ChangedSlot(slot, UniformKind.Float2).Vector = new(value.X, value.Y, 0, 0);
        activeVariant?.Upload(this, slot);
    }
    internal void WorldUniform(int slot, float3 value)
    {
        if (slot < 0)
            return;
        ref var current = ref uniformSlots[slot];
        if (ReuseWorldUniforms && current.Fresh && current.Kind == UniformKind.Float3 && current.Vector.XYZ.Equals(value))
            return;
        ChangedSlot(slot, UniformKind.Float3).Vector = new(value, 0);
        activeVariant?.Upload(this, slot);
    }
    internal void WorldUniform(int slot, float4 value)
    {
        if (slot < 0)
            return;
        ref var current = ref uniformSlots[slot];
        if (ReuseWorldUniforms && current.Fresh && current.Kind == UniformKind.Float4 && current.Vector.Equals(value))
            return;
        ChangedSlot(slot, UniformKind.Float4).Vector = value;
        activeVariant?.Upload(this, slot);
    }
    internal void WorldUniform(int slot, float4x4 value)
    {
        if (slot < 0)
            return;
        ref var current = ref uniformSlots[slot];
        if (ReuseWorldUniforms && current.Fresh && current.Kind == UniformKind.Matrix && current.Matrix.Equals(value))
            return;
        ChangedSlot(slot, UniformKind.Matrix).Matrix = value;
        activeVariant?.Upload(this, slot);
    }

    /// <summary>A uniform's current value read as a number: ints and the first float component (0 when never set).</summary>
    private float UniformNumber(int slot)
    {
        ref readonly var value = ref uniformSlots[slot];
        return value.Kind switch
        {
            UniformKind.Int => value.Int,
            UniformKind.None => 0,
            UniformKind.Matrix => 1,
            _ => value.Vector.X
        };
    }

    /// <summary>Gives <paramref name="program"/> the uniform's value at its <paramref name="location"/>.</summary>
    private void UploadSlot(GpuProgram program, int location, int slot)
    {
        ref readonly var value = ref uniformSlots[slot];
        switch (value.Kind)
        {
            case UniformKind.Int: program.Uniform(location, value.Int); break;
            case UniformKind.Float: program.Uniform(location, value.Vector.X); break;
            case UniformKind.Float2: program.Uniform(location, value.Vector.XY); break;
            case UniformKind.Float3: program.Uniform(location, value.Vector.XYZ); break;
            case UniformKind.Float4: program.Uniform(location, value.Vector); break;
            case UniformKind.Matrix: program.Uniform(location, value.Matrix); break;
        }
    }
}
