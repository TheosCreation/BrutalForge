using Brutal.Numerics;

namespace BrutalForge.Runtime.Audio;

/// <summary>A continuous 48 kHz mono source. Read must fill the buffer, using silence on underrun.</summary>
public interface IAudioMonoStream
{
    void Read(Span<float> mono);
}

/// <summary>Optional positional live-input support, processed by the same mixer as authored sources.</summary>
public interface IAudioStreamingBackend
{
    IAudioVoice PlayStream(IAudioMonoStream stream, float3 position, float range, float volume);
}

/// <summary>A continuously rendered stereo float stream, clocked by the output backend.</summary>
public interface IAudioStream
{
    int SampleRate { get; }
    void Read(Span<float> interleavedStereo);
}

/// <summary>Backend-owned output for processed audio. The stream must not call backend APIs from Read.</summary>
public interface IAudioStreamBackend
{
    IDisposable OpenStream(IAudioStream stream);
}

public interface IAudioAcousticsFactory
{
    string Id { get; }
    IAudioBackend Attach(IAudioBackend output, bool noSoundOutput);
    void Bake(AcousticBakeInput input, string destination, CancellationToken cancellation = default);
}

public interface IAudioAcousticsBackend
{
    void LoadAcoustics(string path);
    void ClearAcoustics();
    void UpdateDynamicGeometry(AcousticTriangle[] triangles, AcousticMaterial[] materials) { }
}

public readonly record struct AcousticTriangle(float3 A, float3 B, float3 C, int Material);
public readonly record struct AcousticMaterial(float3 Absorption, float Scattering, float3 Transmission);
public sealed record AcousticBakeInput(AcousticTriangle[] Triangles, AcousticMaterial[] Materials,
    float3[] Probes, float ProbeRadius = 6, int Rays = 1024, int Bounces = 8, float Duration = 1);

/// <summary>Acoustics is independent of device selection. Enabling a plugin affects newly created backends.</summary>
public static class AudioAcoustics
{
    private static IAudioAcousticsFactory? factory;
    public static IAudioAcousticsFactory? Factory => Volatile.Read(ref factory);
    public static void Register(IAudioAcousticsFactory value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Interlocked.CompareExchange(ref factory, value, null) != null)
            throw new InvalidOperationException("An acoustics provider is already registered.");
    }
    public static IAudioBackend Attach(IAudioBackend backend, bool noSoundOutput)
    {
        try { return Factory?.Attach(backend, noSoundOutput) ?? backend; }
        catch { backend.Dispose(); throw; }
    }
}
