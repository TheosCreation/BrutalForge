using Brutal.Numerics;
using System.Runtime.InteropServices;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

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
    private readonly GlProgram program;
    private readonly GlBuffer spawns, states;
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
        Span<int> version = stackalloc int[2];
        GetIntegerv((GlEnum)0x821B, version[..1]);
        GetIntegerv((GlEnum)0x821C, version[1..]);
        if (version[0] < 4 || version[0] == 4 && version[1] < 3 || Native.glDispatchCompute == null
            || Native.glMemoryBarrier == null || Native.glBindBufferBase == null)
        {
            status = "Compute particles require OpenGL 4.3; using CPU simulation.";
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
        using var shader = CreateShader(GlShaderType.Compute);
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
        Native.glBindBuffer((GlEnum)StorageTarget, spawns);
        fixed (GpuParticleSpawn* data = spawnData)
            Native.glBufferData((GlEnum)StorageTarget, spawnData.Length * SpawnStride, data, (GlEnum)0x88E8);
        Native.glBindBuffer((GlEnum)StorageTarget, states);
        Native.glBufferData((GlEnum)StorageTarget, spawnData.Length * StateStride, null, (GlEnum)0x88E8);
        Native.glBindBuffer((GlEnum)StorageTarget, default);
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
        Native.glBindBuffer((GlEnum)StorageTarget, spawns);
        fixed (GpuParticleSpawn* data = &spawnData[slot])
            Native.glBufferSubData((GlEnum)StorageTarget, slot * SpawnStride, SpawnStride, data);
        SpawnUploads++;
    }
    /// <summary>Uploads this frame's spawns, runs the simulation, then makes <paramref name="restore"/> (the caller's draw program) current when given.</summary>
    internal void EndFrame(GlProgram restore = default)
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
            Native.glBindBuffer((GlEnum)StorageTarget, default);
            return;
        }
        program.Use();
        program.Uniform("uCount"u8, (uint)highWater);
        program.Uniform("uTime"u8, time);
        program.Uniform("uStepSquares"u8, stepSquares);
        Native.glBindBufferBase((GlEnum)StorageTarget, 0, spawns);
        Native.glBindBufferBase((GlEnum)StorageTarget, 1, states);
        Native.glDispatchCompute((uint)((highWater + 63) / 64), 1, 1);
        Native.glMemoryBarrier((GlBitfield)0x2001); // SSBO writes become visible to instanced vertex fetches.
        DispatchCount++;
        Native.glBindBufferBase((GlEnum)StorageTarget, 0, default);
        Native.glBindBufferBase((GlEnum)StorageTarget, 1, default);
        Native.glBindBuffer((GlEnum)StorageTarget, default);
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
        Native.glMemoryBarrier((GlBitfield)0x2201);
        Native.glBindBuffer((GlEnum)StorageTarget, states);
        fixed (GpuParticleState* data = result)
            Native.glGetBufferSubData((GlEnum)StorageTarget, 0, result.Length * StateStride, data);
        Native.glBindBuffer((GlEnum)StorageTarget, default);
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
