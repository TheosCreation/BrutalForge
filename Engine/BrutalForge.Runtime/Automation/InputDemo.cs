using System.Text;
using Brutal.Numerics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Player;

namespace BrutalForge.Runtime.Automation;

/// <summary>
/// Input demos: a recording of exactly what the player's input layer saw each frame (keys, mouse buttons, mouse movement,
/// wheel) and how long each frame lasted, plus game state checkpoints. Replaying one from the first frame of the same
/// level reproduces the run, so a person's play can be re-rendered as a smooth, fixed-rate video with sound.
/// Record with <c>--record-demo file.bfdemo</c>; replay with <c>--automation --play-demo file.bfdemo [--record-video out.mp4]</c>.
/// </summary>
/// <remarks>Gamepad input and typed text are not recorded. See AUTOMATION.md.</remarks>
public static class InputDemo
{
    private const string Magic = "BFDEMO";
    private const int Version = 1;
    private const int ControlCount = PlayerConnection.InputControlCount;

    /// <summary>One frame of input.</summary>
    public sealed record Frame(float Seconds, bool Focused, float2 MousePosition, float2 MouseDelta, float Scroll, bool[] Controls, string? Checkpoint);

    /// <summary>A loaded demo: the command line it was recorded with, and its frames.</summary>
    public sealed record Demo(string Arguments, IReadOnlyList<Frame> Frames)
    {
        /// <summary>Length in seconds.</summary>
        public double Seconds => Frames.Sum(frame => (double)frame.Seconds);
    }

    /// <summary>Game hook: the player's state as text, stored every <see cref="CheckpointSeconds"/> while recording.</summary>
    public static Func<string?>? CaptureCheckpoint { get; set; }

    /// <summary>
    /// Game hook: called on replay with a recorded checkpoint at the same moment of the run; corrects the player if it
    /// drifted and returns how far it was off (metres).
    /// </summary>
    public static Func<string, float>? ApplyCheckpoint { get; set; }

    /// <summary>Seconds between checkpoints.</summary>
    public static double CheckpointSeconds { get; set; } = .5;

    /// <summary>Reads a demo file.</summary>
    public static Demo Load(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
        if (reader.ReadString() != Magic)
            throw new InvalidDataException($"{path} is not an input demo.");
        var version = reader.ReadInt32();
        if (version != Version)
            throw new InvalidDataException($"{path} is demo version {version}; this build reads version {Version}.");
        var arguments = reader.ReadString();
        var frames = new List<Frame>();
        var bits = new byte[(ControlCount + 7) / 8];
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            try
            {
                var seconds = reader.ReadSingle();
                var focused = reader.ReadBoolean();
                var position = new float2(reader.ReadSingle(), reader.ReadSingle());
                var delta = new float2(reader.ReadSingle(), reader.ReadSingle());
                var scroll = reader.ReadSingle();
                if (reader.Read(bits, 0, bits.Length) != bits.Length)
                    break;
                var controls = new bool[ControlCount];
                for (var index = 0; index < ControlCount; index++)
                    controls[index] = (bits[index >> 3] & (1 << (index & 7))) != 0;
                var checkpointLength = reader.ReadInt32();
                var checkpoint = checkpointLength > 0 ? Encoding.UTF8.GetString(reader.ReadBytes(checkpointLength)) : null;
                frames.Add(new(seconds, focused, position, delta, scroll, controls, checkpoint));
            }
            catch (EndOfStreamException)
            {
                // A demo cut short (the game closed mid-write) keeps every whole frame.
                break;
            }
        }
        return new(arguments, frames);
    }

    /// <summary>Writes a demo as it is played. Dispose to finish the file.</summary>
    public sealed class Writer : IDisposable
    {
        private readonly BinaryWriter writer;
        private readonly byte[] bits = new byte[(ControlCount + 7) / 8];
        private double sinceCheckpoint = double.PositiveInfinity;
        private double sinceFlush;

        /// <summary>Starts <paramref name="path"/>, noting the command line so the replay can load the same level.</summary>
        public Writer(string path, string arguments)
        {
            Path = System.IO.Path.GetFullPath(path);
            if (System.IO.Path.GetDirectoryName(Path) is { } directory)
                Directory.CreateDirectory(directory);
            writer = new BinaryWriter(new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16), Encoding.UTF8);
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(arguments);
            DebugConsole.Runtime.Info($"Recording input demo to {Path}.");
        }

        /// <summary>The demo file.</summary>
        public string Path
        {
            get;
        }

        /// <summary>Frames written.</summary>
        public int Frames
        {
            get; private set;
        }

        /// <summary>Appends a frame: its duration and the input it read (<paramref name="controlDown"/> as in <see cref="PlayerInputSnapshot"/>).</summary>
        public void Write(float seconds, bool focused, float2 mousePosition, float2 mouseDelta, float scroll, Func<int, bool> controlDown)
        {
            Array.Clear(bits);
            for (var key = 0; key < 349; key++)
                if (controlDown(key))
                    bits[key >> 3] |= (byte)(1 << (key & 7));
            for (var button = 0; button < 8; button++)
                if (controlDown(-button - 1))
                    bits[(349 + button) >> 3] |= (byte)(1 << ((349 + button) & 7));
            writer.Write(seconds);
            writer.Write(focused);
            writer.Write(mousePosition.X);
            writer.Write(mousePosition.Y);
            writer.Write(mouseDelta.X);
            writer.Write(mouseDelta.Y);
            writer.Write(scroll);
            writer.Write(bits);
            sinceCheckpoint += seconds;
            string? checkpoint = null;
            if (sinceCheckpoint >= CheckpointSeconds && CaptureCheckpoint?.Invoke() is { } state)
            {
                checkpoint = state;
                sinceCheckpoint = 0;
            }
            if (checkpoint == null)
                writer.Write(0);
            else
            {
                var bytes = Encoding.UTF8.GetBytes(checkpoint);
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
            Frames++;
            // Keep the file usable if the game is closed abruptly.
            sinceFlush += seconds;
            if (sinceFlush > 1)
            {
                writer.Flush();
                sinceFlush = 0;
            }
        }

        /// <summary>Finishes the file.</summary>
        public void Dispose()
        {
            writer.Dispose();
            DebugConsole.Runtime.Info($"Saved input demo ({Frames} frames) to {Path}.");
        }
    }
}
