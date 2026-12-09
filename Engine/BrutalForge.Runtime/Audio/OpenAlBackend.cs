using Brutal.Numerics;
using System.Runtime.InteropServices;
using Brutal.OpenAlApi;
using BrutalForge.Runtime.Curves;

namespace BrutalForge.Runtime.Audio;

public sealed class OpenAlBackendFactory : IAudioBackendFactory
{
    public string Id => "openal";
    public string Name => "OpenAL Soft";
    public bool Available => true;
    public IAudioBackend Create(bool noSoundOutput) => new OpenAlBackend(noSoundOutput);
}
internal sealed unsafe class OpenAlBackend : IAudioBackend, IAudioPcmBackend, IAudioStreamBackend, IAudioStreamingBackend, IAudioEnvironmentBackend
{
    private Device? device;
    private Context? context;
    private LoopbackDevice? loopback;
    private readonly List<Voice> voices = [];
    private readonly List<StreamOutput> streams = [];
    private readonly short[] output = new short[1024];
    internal ReadOnlySpan<short> LoopbackOutput => output;
    private float master = 1, effects = 1, music = 1;
    private bool paused;
    private float3 listenerPosition;
    // EFX objects shared by every world source; null when the device lacks ALC_EXT_EFX.
    private LowpassFilter lowpass;
    private ReverbEffect reverb;
    private AlAuxiliaryEffectSlot reverbSlot;
    private bool efx;
    private AudioEnvironment environment;
    // Sources copy filter parameters when assigned, so each change bumps this and sources reapply.
    private int environmentVersion;
    public string Name => "OpenAL Soft";

    // Devices that play to speakers, paused together by SetOutputSuspended (any thread, so guarded by the list's lock).
    private static readonly List<OpenAlBackend> outputs = [];
    private static bool outputSuspended;

    /// <summary>Pauses or resumes every OpenAL output device (ALC_SOFT_pause_device). Safe from any thread.</summary>
    internal static void SetOutputSuspended(bool suspended)
    {
        lock (outputs)
        {
            if (outputSuspended == suspended)
                return;
            outputSuspended = suspended;
            foreach (var backend in outputs)
                backend.ApplySuspended();
        }
    }

    private void ApplySuspended()
    {
        if (device == null)
            return;
        try
        {
            if (outputSuspended)
                Alc.PInvoke.DevicePauseSOFT(device.Handle);
            else
                Alc.PInvoke.DeviceResumeSOFT(device.Handle);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or NullReferenceException)
        {
            Logging.DebugConsole.Runtime.Warning($"OpenAL cannot pause the output device: {error.Message}");
        }
    }

    public OpenAlBackend(bool noSoundOutput)
    {
        try
        {
            if (noSoundOutput)
            {
                loopback = LoopbackDevice.Open();
                context = loopback.CreateContext(new()
                {
                    Attributes = [(AlcContextAttribute.Frequency, 48000), (AlcContextAttribute.FormatChannels, (int)AlcChannelLayout.Stereo), (AlcContextAttribute.FormatType, (int)AlcSampleType.Short)]
                });
            }
            else
            {
                device = Alc.OpenDevice();
                context = device.CreateContext();
            }
            context.MakeCurrent();
            if (device != null)
                lock (outputs)
                {
                    outputs.Add(this);
                    if (outputSuspended)
                        ApplySuspended();
                }
            Al.DistanceModel = AlDistanceModel.InverseDistanceClamped;
            Al.DopplerFactor = 0;
            Check();
            CreateEnvironmentEffects();
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    private void CreateEnvironmentEffects()
    {
        // The loopback (no output) device has no EFX entry points; environments are then a no-op.
        if (device?.Efx is not { } efxApi)
            return;
        try
        {
            lowpass = efxApi.CreateLowpass();
            reverb = efxApi.CreateReverb();
            // EFX underwater preset.
            reverb.Density = .3645f;
            reverb.Diffusion = 1;
            reverb.Gain = .3162f;
            reverb.GainHf = .01f;
            reverb.DecayTime = 1.49f;
            reverb.DecayHfRatio = .1f;
            reverb.ReflectionsGain = .5963f;
            reverb.ReflectionsDelay = .007f;
            reverb.LateReverbGain = 7.0795f;
            reverb.LateReverbDelay = .011f;
            reverb.AirAbsorptionGainHf = .9943f;
            reverb.RoomRolloffFactor = 0;
            reverb.DecayHfLimit = true;
            reverbSlot = efxApi.CreateAuxiliaryEffectSlot();
            const int EffectSlotEffect = 0x0001; // AL_EFFECTSLOT_EFFECT
            Al.PInvoke.AuxiliaryEffectSloti(reverbSlot.Name, EffectSlotEffect, (int)reverb.Effect.Name);
            reverbSlot.Gain = 0;
            Check();
            efx = true;
        }
        catch (Exception error) when (error is AudioBackendException or EntryPointNotFoundException or InvalidOperationException)
        {
            DisposeEnvironmentEffects();
            Al.GetError();
        }
    }
    private void DisposeEnvironmentEffects()
    {
        efx = false;
        if (!reverbSlot.IsNull()) { reverbSlot.Delete(); reverbSlot = default; }
        if (!reverb.Effect.IsNull()) { reverb.Delete(); reverb = default; }
        if (!lowpass.Filter.IsNull()) { lowpass.Delete(); lowpass = default; }
    }
    public void SetEnvironment(AudioEnvironment value)
    {
        value = new(Math.Clamp(float.IsFinite(value.LowPass) ? value.LowPass : 0, 0, 1), Math.Clamp(float.IsFinite(value.Reverb) ? value.Reverb : 0, 0, 1));
        if (!efx || value == environment)
            return;
        Current();
        environment = value;
        environmentVersion++;
        // GainHf is linear gain at 5 kHz; the curve keeps light settings subtle and 1 near-silent up top.
        lowpass.GainHf = Math.Max(.005f, MathF.Pow(1 - value.LowPass, 1.5f));
        lowpass.Gain = 1 - .2f * value.LowPass;
        reverbSlot.Gain = value.Reverb;
        Check();
    }
    /// <summary>Routes a world source through the current environment's filter and reverb send.</summary>
    private void ApplyEnvironment(AlSource source, ref int appliedVersion)
    {
        if (!efx || appliedVersion == environmentVersion || source.IsNull())
            return;
        appliedVersion = environmentVersion;
        var filter = environment.LowPass > 0 ? lowpass.Filter : AlFilter.Null;
        source.DirectFilter = filter;
        source.SetAuxiliarySend(environment.Reverb > 0 ? reverbSlot : AlAuxiliaryEffectSlot.Null, 0, filter);
    }
    private void Current()
    {
        if (context == null || !context.TryMakeCurrent())
            throw new AudioBackendException("OpenAL context is unavailable.");
    }
    private static void Check()
    {
        var error = Al.GetError();
        if (error != AlError.NoError)
            throw new AudioBackendException($"OpenAL error 0x{(int)error:X}.");
    }
    public IAudioSample CreateSample(byte[] encoded) => CreateSample(AudioDecoder.Decode(encoded));
    public IAudioSample CreateSample(AudioPcm pcm)
    {
        Current();
        if (pcm.Samples.Length == 0)
            pcm = pcm with
            {
                Samples = new short[pcm.Channels]
            };
        return new Sample(this, pcm);
    }
    public IAudioVoice Play(IAudioSample sample, AudioBus bus, bool loop, float3? position, float range, float volume, float pitch)
    {
        Current();
        var voice = new Voice(this, (Sample)sample, bus, loop, position, range, volume, pitch);
        voices.Add(voice);
        return voice;
    }
    public void Update(float3 position, float3 forward, float3 up, float masterVolume, float effectsVolume, float musicVolume, bool effectsPaused)
    {
        Current();
        master = masterVolume;
        effects = effectsVolume;
        music = musicVolume;
        paused = effectsPaused;
        listenerPosition = position;
        Al.Listener.Position = new(position.X, position.Y, position.Z);
        Al.Listener.Orientation = (new(forward.X, forward.Y, forward.Z), new(up.X, up.Y, up.Z));
        Al.Listener.Gain = master;
        foreach (var voice in voices.ToArray())
        {
            if (voice.Playing)
                voice.Apply();
            else
            {
                voice.Dispose();
                voices.Remove(voice);
            }
        }
        foreach (var stream in streams) stream.Apply();
        if (loopback != null)
        {
            if (AudioCapture.Enabled)
            {
                // Mix exactly the time that passed (a recording's fixed frame) and pass it on.
                for (var frames = AudioCapture.TakeFrames(); frames > 0;)
                {
                    var block = Math.Min(frames, output.Length / AudioCapture.Channels);
                    loopback.Render(MemoryMarshal.AsBytes(output.AsSpan(0, block * AudioCapture.Channels)), block);
                    AudioCapture.Sink?.Invoke(output.AsSpan(0, block * AudioCapture.Channels));
                    frames -= block;
                }
            }
            else
                loopback.Render(MemoryMarshal.AsBytes(output.AsSpan()), 512);
        }
        Check();
    }
    public IDisposable OpenStream(IAudioStream stream)
    {
        Current();
        var output = new StreamOutput(this, stream);
        streams.Add(output);
        return output;
    }
    public IAudioVoice PlayStream(IAudioMonoStream stream, float3 position, float range, float volume)
    {
        Current();
        var voice = new StreamOutput(this, stream, position, range, volume);
        streams.Add(voice);
        return voice;
    }
    private sealed class StreamOutput : IAudioVoice, IAudioSpatialVoice
    {
        private readonly OpenAlBackend owner;
        private AlBuffer buffer;
        private AlSource source;
        private readonly IAudioStream? stream;
        private readonly IAudioMonoStream? mono;
        private float3 position;
        private float range, volume = 1, pitch = 1;
        private int environmentVersion;
        public bool Playing => !source.IsNull();
        public float Volume { set { volume = value; Apply(); } }
        public float Pitch { set { pitch = value; Apply(); } }
        public void SetPosition(float3 value) { position = value; Apply(); }
        public StreamOutput(OpenAlBackend owner, IAudioStream stream) : this(owner, stream, null, default, 0, 1) { }
        public StreamOutput(OpenAlBackend owner, IAudioMonoStream mono, float3 position, float range, float volume)
            : this(owner, null, mono, position, range, volume) { }
        private StreamOutput(OpenAlBackend owner, IAudioStream? stream, IAudioMonoStream? mono, float3 position, float range, float volume)
        {
            this.owner = owner;
            this.stream = stream; this.mono = mono; this.position = position; this.range = range; this.volume = volume;
            try
            {
                buffer = Al.GenBuffer();
                buffer.SetCallback((AlFormat)(mono == null ? 0x10011 : 0x10010), stream?.SampleRate ?? 48000, Read);
                Check();
                source = Al.GenSource();
                source.SourceRelative = mono == null;
                source.RolloffFactor = mono == null ? 0 : .5f;
                source.ReferenceDistance = 6;
                source.MaxDistance = Math.Max(1.5f, range);
                source.Buffer = buffer;
                Apply();
                source.Play();
                Check();
            }
            catch { Dispose(); throw; }
        }
        private int Read(Span<byte> data)
        {
            var samples = MemoryMarshal.Cast<byte, float>(data);
            try { if (mono != null) mono.Read(samples); else stream!.Read(samples); }
            catch { samples.Clear(); } // Never unwind through a native mixer callback.
            return data.Length;
        }
        internal void Apply()
        {
            if (source.IsNull()) return;
            owner.Current();
            owner.ApplyEnvironment(source, ref environmentVersion);
            if (mono == null) return;
            source.Position = new(position.X, position.Y, position.Z);
            source.Gain = owner.paused || float3.DistanceSquared(position, owner.listenerPosition) > range * range
                ? 0 : Math.Max(0, volume) * owner.effects;
            source.Pitch = Math.Clamp(pitch, .01f, 4);
        }
        public void Dispose()
        {
            owner.Current();
            if (!source.IsNull()) { source.Stop(); source.Delete(); source = default; }
            if (!buffer.IsNull()) { buffer.Delete(); buffer = default; }
            owner.streams.Remove(this);
        }
    }
    private sealed class Sample : IAudioSample
    {
        private readonly OpenAlBackend owner;
        internal AlBuffer Stereo, Mono;
        public Sample(OpenAlBackend owner, AudioPcm pcm)
        {
            this.owner = owner;
            try
            {
                Stereo = Upload(pcm.Samples, pcm.Channels, pcm.SampleRate);
                if (pcm.Channels == 1)
                    Mono = Stereo;
                else
                {
                    var mono = new short[pcm.Samples.Length / 2];
                    for (var i = 0; i < mono.Length; i++)
                        mono[i] = (short)(((int)pcm.Samples[i * 2] + pcm.Samples[i * 2 + 1]) / 2);
                    Mono = Upload(mono, 1, pcm.SampleRate);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        private static AlBuffer Upload(short[] samples, int channels, int rate)
        {
            var buffer = Al.GenBuffer();
            try
            {
                buffer.SetData(channels == 1 ? AlFormat.Mono16 : AlFormat.Stereo16, MemoryMarshal.AsBytes(samples.AsSpan()), rate);
                Check();
                return buffer;
            }
            catch { buffer.Delete(); throw; }
        }
        public void Dispose()
        {
            owner.Current();
            if (!Mono.IsNull() && Mono.Name != Stereo.Name)
                Mono.Delete();
            if (!Stereo.IsNull())
                Stereo.Delete();
            Mono = Stereo = default;
        }
    }
    private sealed class Voice : IAudioVoice, IAudioSpatialVoice, IAudioFalloffVoice
    {
        private const float SpatialReferenceDistance = 6f;
        private const float SpatialRolloffFactor = .5f;
        private readonly OpenAlBackend owner;
        private readonly AudioBus bus;
        private AlSource source;
        private float volume, pitch;
        private float3? spatialPosition;
        private readonly float maxDistance;
        private Curve? falloff;
        private bool wasPaused;
        private int environmentVersion;
        public bool Playing
        {
            get
            {
                if (source.IsNull())
                    return false;
                owner.Current();
                return source.State is AlSourceState.Playing or AlSourceState.Paused;
            }
        }
        public float Volume
        {
            set
            {
                volume = value;
                Apply();
            }
        }
        public float Pitch
        {
            set
            {
                pitch = value;
                Apply();
            }
        }
        public void SetPosition(float3 position)
        {
            if (source.IsNull())
                return;
            owner.Current();
            spatialPosition = position;
            source.Position = new(position.X, position.Y, position.Z);
            Apply();
        }
        public void SetFalloff(Curve? curve)
        {
            falloff = curve;
            if (source.IsNull())
                return;
            owner.Current();
            source.RolloffFactor = curve == null && spatialPosition.HasValue ? SpatialRolloffFactor : 0;
            Apply();
        }
        public Voice(OpenAlBackend owner, Sample sample, AudioBus bus, bool loop, float3? position, float range, float volume, float pitch)
        {
            this.owner = owner;
            this.bus = bus;
            this.volume = volume;
            this.pitch = pitch;
            spatialPosition = position;
            maxDistance = Math.Max(1.5f, range);
            source = Al.GenSource();
            try
            {
                source.Buffer = position.HasValue ? sample.Mono : sample.Stereo;
                source.Looping = loop;
                source.SourceRelative = !position.HasValue;
                float3 p = position ?? float3.Zero;
                source.Position = new(p.X, p.Y, p.Z);
                source.ReferenceDistance = SpatialReferenceDistance;
                source.MaxDistance = Math.Max(1.5f, range);
                source.RolloffFactor = position.HasValue ? SpatialRolloffFactor : 0;
                Apply();
                source.Play();
                if (owner.paused && bus == AudioBus.Effects)
                {
                    source.Pause();
                    wasPaused = true;
                }
                Check();
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        internal void Apply()
        {
            if (source.IsNull())
                return;
            owner.Current();
            source.Gain = Math.Max(0, volume) * Attenuation() * (bus == AudioBus.Music ? owner.music : owner.effects);
            source.Pitch = Math.Clamp(pitch, .01f, 4);
            if (bus == AudioBus.Effects)
                owner.ApplyEnvironment(source, ref environmentVersion);
            var pause = owner.paused && bus == AudioBus.Effects;
            if (pause != wasPaused)
            {
                if (pause)
                    source.Pause();
                else
                    source.Play();
                wasPaused = pause;
            }
        }
        private float Attenuation()
        {
            if (spatialPosition is not { } point)
                return 1;
            var distance = MathF.Sqrt(float3.DistanceSquared(point, owner.listenerPosition));
            // A curve fully controls falloff; otherwise OpenAL's distance model handles the
            // in-range rolloff and the source cuts off exactly at max distance.
            if (falloff != null)
                return falloff.Evaluate(distance / maxDistance);
            return distance <= maxDistance ? 1 : 0;
        }
        public void Dispose()
        {
            if (source.IsNull())
                return;
            owner.Current();
            source.Stop();
            source.Delete();
            source = default;
        }
    }
    public void Dispose()
    {
        lock (outputs)
            outputs.Remove(this);
        if (context != null)
        {
            context.MakeCurrent();
            foreach (var voice in voices)
                voice.Dispose();
            voices.Clear();
            foreach (var stream in streams.ToArray()) stream.Dispose();
            streams.Clear();
            DisposeEnvironmentEffects();
            context.Dispose();
            context = null;
        }
        loopback?.Dispose();
        loopback = null;
        device?.Dispose();
        device = null;
    }
}
