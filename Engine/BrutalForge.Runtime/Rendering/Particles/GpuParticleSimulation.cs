using Brutal.Numerics;
using System.Runtime.InteropServices;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

// std430 records use only vec4 fields so their CPU/GPU layouts agree without packing rules.
[StructLayout(LayoutKind.Sequential)]
internal struct GpuParticleSpawn
{
    internal float4 PositionStart;     // xyz handoff position, w simulation time at handoff
    internal float4 VelocityLifetime; // xyz handoff velocity, w total lifetime
    internal float4 GravityRotation;  // xyz constant acceleration, w handoff rotation
    internal float4 SizeSeed;         // x initial size, y random seed, z angular speed, w shrink with age
    internal float4 Color;
    internal float4 Timing;           // x cumulative step squares at handoff, y handoff age, z enabled
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuParticleState
{
    internal float4 PositionAge;
    internal float4 VelocityLifetime;
    internal float4 GravityRotation;
    internal float4 SizeSeed;
    internal float4 Color;
}

/// <summary>Persistent GPU particle storage. Only births/deaths upload; simulation and drawing share GPU buffers.</summary>
internal sealed unsafe class GpuParticleSimulation : IDisposable
{
    private const uint StorageTarget = 0x90D2;
    private const int SpawnStride = 96, StateStride = 80;
    private readonly GpuProgram program;
    private readonly GpuBuffer spawns, states;
    private GpuParticleSpawn[] spawnData = new GpuParticleSpawn[256];
    private readonly Dictionary<object, (int Slot, int Frame)> slots = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<int> available = [];
    private readonly List<object> expired = [];
    private int frame, highWater;
    private float time, stepSquares;
    private bool disposed;

    internal uint InstanceBuffer => states.Id;
    internal int SlotCount => highWater;
    internal int ActiveCount => slots.Count;
    internal int DispatchCount
    {
        get; private set;
    }
    internal int SpawnUploads
    {
        get; private set;
    }
    internal int Readbacks
    {
        get; private set;
    }

    internal static GpuParticleSimulation? TryCreate() => TryCreate(out _);
    internal static GpuParticleSimulation? TryCreate(out string status)
    {
        if (!GpuCompute.Available(out var version))
        {
            status = $"Compute particles require OpenGL 4.3 or OpenGL ES 3.1 ({version}); using CPU simulation.";
            return null;
        }
        try
        {
            var result = new GpuParticleSimulation();
            status = "GPU compute particles active.";
            return result;
        }
        catch (Exception error) { status = "Compute particles unavailable: " + error.Message; return null; }
    }
    private GpuParticleSimulation()
    {
        using var shader = CreateShader(ShaderType.Compute);
        ShaderSourceLoader.Compile(shader, SceneRenderer.ShaderFile("particle-simulation.glsl"), ShaderStage.Compute, SceneRenderer.GameShaderIncludes(null));
        program = CreateProgram();
        try
        {
            program.Attach(shader).Link();
            spawns = GenBuffer();
            states = GenBuffer();
            Allocate();
        }
        catch { if (spawns.Id != 0) DeleteBuffers([spawns]); if (states.Id != 0) DeleteBuffers([states]); program.Dispose(); throw; }
    }
    private void Allocate()
    {
        BindBuffer((BufferTarget)StorageTarget, spawns);
        fixed (GpuParticleSpawn* data = spawnData)
            BufferData((BufferTarget)StorageTarget, spawnData.Length * SpawnStride, data, (BufferUsageHint)0x88E8);
        BindBuffer((BufferTarget)StorageTarget, states);
        BufferData((BufferTarget)StorageTarget, spawnData.Length * StateStride, null, (BufferUsageHint)0x88E8);
        BindBuffer((BufferTarget)StorageTarget, default);
    }
    internal void BeginFrame(float simulationTime, float cumulativeStepSquares)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        time = simulationTime;
        stepSquares = cumulativeStepSquares;
        frame++;
    }
    /// <summary>Registers a live particle. The initial state is uploaded only on its first registration.</summary>
    internal int Touch(object particle, in GpuParticleSpawn initial)
    {
        if (slots.TryGetValue(particle, out var entry))
        {
            slots[particle] = (entry.Slot, frame);
            return entry.Slot;
        }
        var slot = available.Count > 0 ? available.Pop() : highWater++;
        if (slot >= spawnData.Length)
        {
            Array.Resize(ref spawnData, spawnData.Length * 2);
            Allocate();
        }
        slots.Add(particle, (slot, frame));
        spawnData[slot] = initial;
        Upload(slot);
        return slot;
    }
    private void Upload(int slot)
    {
        BindBuffer((BufferTarget)StorageTarget, spawns);
        fixed (GpuParticleSpawn* data = &spawnData[slot])
            BufferSubData((BufferTarget)StorageTarget, slot * SpawnStride, SpawnStride, data);
        SpawnUploads++;
    }
    /// <summary>Uploads this frame's spawns, runs the simulation, then makes <paramref name="restore"/> (the caller's draw program) current when given.</summary>
    internal void EndFrame(GpuProgram restore = default)
    {
        expired.Clear();
        foreach (var pair in slots)
        if (pair.Value.Frame != frame)
            expired.Add(pair.Key);
        foreach (var key in expired)
        {
            var slot = slots[key].Slot;
            slots.Remove(key);
            available.Push(slot);
            spawnData[slot].Timing.Z = 0;
            Upload(slot);
        }
        if (slots.Count == 0)
        {
            BindBuffer((BufferTarget)StorageTarget, default);
            return;
        }
        program.Use();
        program.Uniform("uCount"u8, (uint)highWater);
        program.Uniform("uTime"u8, time);
        program.Uniform("uStepSquares"u8, stepSquares);
        BindBufferBase((BufferTarget)StorageTarget, 0, spawns);
        BindBufferBase((BufferTarget)StorageTarget, 1, states);
        DispatchCompute((uint)((highWater + 63) / 64), 1, 1);
        MemoryBarrier((MemoryBarrierMask)0x2001); // SSBO writes become visible to instanced vertex fetches.
        DispatchCount++;
        BindBufferBase((BufferTarget)StorageTarget, 0, default);
        BindBufferBase((BufferTarget)StorageTarget, 1, default);
        BindBuffer((BufferTarget)StorageTarget, default);
        if (restore.Id != 0)
            restore.Use();
    }
    internal void Clear()
    {
        slots.Clear();
        available.Clear();
        expired.Clear();
        highWater = 0;
        frame = 0;
    }
    /// <summary>Explicit regression-test readback; rendering never calls this or waits for CPU particle results.</summary>
    internal GpuParticleState[] ReadStatesForTest()
    {
        var result = new GpuParticleState[highWater];
        if (result.Length == 0)
            return result;
        MemoryBarrier((MemoryBarrierMask)0x2201);
        BindBuffer((BufferTarget)StorageTarget, states);
        fixed (GpuParticleState* data = result)
            GetBufferSubData((BufferTarget)StorageTarget, 0, result.Length * StateStride, data);
        BindBuffer((BufferTarget)StorageTarget, default);
        Readbacks++;
        return result;
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Clear();
        DeleteBuffers([spawns, states]);
        program.Dispose();
    }
}
