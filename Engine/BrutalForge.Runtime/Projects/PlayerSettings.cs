using System.Globalization;
using Brutal.Numerics;
using System.Security.Cryptography;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Projects;

/// <summary>Custom Splash.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Projects.CustomSplash.html">Open in Script Reference</seealso>.</remarks>
public sealed class CustomSplash
{
    public string Name = "Custom splash", Image = "";
    public float3 Background = new(.04f);
    public float Seconds = 3;
}

/// <summary>Interaction states that can use a project-specific player cursor image.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Projects.PlayerCursorKind.html">Open in Script Reference</seealso>.</remarks>
public enum PlayerCursorKind
{
    /// <summary>The default pointer arrow.</summary>
    Arrow,
    /// <summary>Text-entry I-beam.</summary>
    TextInput,
    /// <summary>Move or scroll-all pointer.</summary>
    ResizeAll,
    /// <summary>Vertical resize pointer.</summary>
    ResizeNS,
    /// <summary>Horizontal resize pointer.</summary>
    ResizeEW,
    /// <summary>Diagonal resize pointer from north-east to south-west.</summary>
    ResizeNESW,
    /// <summary>Diagonal resize pointer from north-west to south-east.</summary>
    ResizeNWSE,
    /// <summary>Clickable hand pointer.</summary>
    Hand,
    /// <summary>Busy wait pointer.</summary>
    Wait,
    /// <summary>Background progress pointer.</summary>
    Progress,
    /// <summary>Unavailable-action pointer.</summary>
    NotAllowed
}

/// <summary>Image and hotspot settings for one player cursor shape.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Projects.PlayerCursorSettings.html">Open in Script Reference</seealso>.</remarks>
public sealed class PlayerCursorSettings
{
    /// <summary>The cursor interaction state this entry customizes.</summary>
    public PlayerCursorKind Kind;
    /// <summary>Project-relative image path; an empty path uses the operating-system cursor.</summary>
    public string Image = "";
    /// <summary>Image scale, clamped to the supported cursor dimensions.</summary>
    public float Scale = 1;
    /// <summary>Normalized horizontal hotspot coordinate, from 0 to 1.</summary>
    public float HotspotX;
    /// <summary>Normalized vertical hotspot coordinate, from 0 to 1.</summary>
    public float HotspotY;
}

/// <summary>Player Settings.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Projects.PlayerSettings.html">Open in Script Reference</seealso>.</remarks>
public sealed class PlayerSettings
{
    public const float MinimumBrutalSeconds = 3;
    public string ProductName = "", CompanyName = "", Icon = "";
    /// <summary>Email address used by in-game feedback reports.</summary>
    public string FeedbackEmail = "";
    /// <summary>HTTPS endpoint used to send in-game feedback reports.</summary>
    public string FeedbackEndpoint = "";
    /// <summary>Audio backend selected for this project.</summary>
    public string AudioBackendId = "openal";
    /// <summary>3D physics backend selected for this project.</summary>
    public string PhysicsBackend3DId = "jolt";
    /// <summary>2D physics backend selected for this project.</summary>
    public string PhysicsBackend2DId = "box2d";
    /// <summary>The project's render pipeline asset id (rendering path, shading model, lights); empty uses the built-in forward Lambert pipeline.</summary>
    public string RenderPipeline = "";
    /// <summary>
    /// Render pipelines that replace <see cref="RenderPipeline"/> on one platform, keyed by a <see cref="RenderPlatforms"/>
    /// name (for example a forward pipeline for phones, whose tile-based GPUs pay heavily for a deferred G-buffer).
    /// </summary>
    public Dictionary<string, string> PlatformRenderPipelines { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Platform names a render pipeline override can name, as <see cref="CurrentPlatform"/> reports them.</summary>
    public static readonly string[] RenderPlatforms = ["windows", "linux", "macos", "android", "ios"];
    /// <summary>The platform this process runs on, as a <see cref="RenderPlatforms"/> name.</summary>
    public static string CurrentPlatform => OperatingSystem.IsAndroid() ? "android" : OperatingSystem.IsIOS() ? "ios"
        : OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
    /// <summary>The render pipeline asset id <paramref name="platform"/> uses: its override, otherwise <see cref="RenderPipeline"/>.</summary>
    public string RenderPipelineFor(string platform)
        => PlatformRenderPipelines.TryGetValue(platform, out var pipeline) && pipeline.Length > 0 ? pipeline : RenderPipeline;
    /// <summary>Every render pipeline asset id the settings name: the default and each platform's (builds include them all).</summary>
    public IEnumerable<string> AllRenderPipelines => PlatformRenderPipelines.Values.Prepend(RenderPipeline).Where(id => id.Length > 0).Distinct();
    /// <summary>The Input Actions asset (catalog ID or asset-root path) the engine binds when a player starts; empty: none.</summary>
    public string InputActions = "";
    /// <summary>Control-scheme groups players may rebind, separated by ';' (e.g. Keyboard&amp;Mouse). Other groups' bindings are fixed. Empty: all rebindable.</summary>
    public string RebindableInputGroups = "";
    public int Width = 1280, Height = 720;
    /// <summary>Per-shape cursor images and hotspots.</summary>
    public List<PlayerCursorSettings> Cursors { get; } = [];
    /// <summary>Backward-compatible image setting for the Arrow cursor.</summary>
    public string CursorImage
    {
        get => GetCursor(PlayerCursorKind.Arrow).Image; set => GetCursor(PlayerCursorKind.Arrow).Image = value;
    }
    /// <summary>Backward-compatible scale setting for the Arrow cursor.</summary>
    public float CursorScale
    {
        get => GetCursor(PlayerCursorKind.Arrow).Scale; set => GetCursor(PlayerCursorKind.Arrow).Scale = value;
    }
    /// <summary>Backward-compatible horizontal hotspot setting for the Arrow cursor.</summary>
    public float CursorHotspotX
    {
        get => GetCursor(PlayerCursorKind.Arrow).HotspotX; set => GetCursor(PlayerCursorKind.Arrow).HotspotX = value;
    }
    /// <summary>Backward-compatible vertical hotspot setting for the Arrow cursor.</summary>
    public float CursorHotspotY
    {
        get => GetCursor(PlayerCursorKind.Arrow).HotspotY; set => GetCursor(PlayerCursorKind.Arrow).HotspotY = value;
    }
    public Platform.DiscordPresenceSettings Discord { get; } = new();
    public float3 BrutalBackground = new(.04f);
    public float BrutalSeconds = MinimumBrutalSeconds;
    public List<CustomSplash> Splashes { get; } = [];
    public PlayerSettings()
    {
        foreach (var kind in Enum.GetValues<PlayerCursorKind>())
            Cursors.Add(new()
            {
                Kind = kind
            });
    }
    /// <summary>Gets the project settings for a cursor shape, creating its default entry if needed.</summary>
    /// <param name="kind">The cursor interaction state.</param>
    /// <returns>The mutable settings entry for the requested shape.</returns>
    public PlayerCursorSettings GetCursor(PlayerCursorKind kind)
    {
        var cursor = Cursors.FirstOrDefault(setting => setting.Kind == kind);
        if (cursor != null)
            return cursor;
        cursor = new()
        {
            Kind = kind
        };
        Cursors.Add(cursor);
        return cursor;
    }
    public static string PathFor(GameProject project) => Path.Combine(project.Root, "ProjectSettings", "Player.json");
    /// <summary>
    /// Only the render pipeline id, for renderers that follow the project setting while it is edited (game and scene view).
    /// Unlike <see cref="Load"/> it has no side effects.
    /// </summary>
    public static string ReadRenderPipeline(string projectRoot)
    {
        var path = Documents.AssetDocument.ResolvePath(Path.Combine(projectRoot, "ProjectSettings", "Player.json"));
        return File.Exists(path) ? RenderPipelineFor(GameProject.ReadDocument(path).Child("rendering"), CurrentPlatform) : "";
    }

    private static string RenderPipelineFor(AssetNode? rendering, string platform)
    {
        var platformPipeline = rendering?.Children("platform")
            .FirstOrDefault(node => string.Equals((string?)node.Property("name"), platform, StringComparison.OrdinalIgnoreCase));
        return (string?)platformPipeline?.Property("pipeline") is { Length: > 0 } id ? id : (string?)rendering?.Property("pipeline") ?? "";
    }
    /// <summary>
    /// Saves only the render pipeline selection into existing Player Settings, leaving every other saved value as it is, so
    /// choosing a pipeline applies at once (editor views watch this file). Returns false when there is no settings file yet.
    /// </summary>
    /// <param name="platform">A <see cref="RenderPlatforms"/> name to set that platform's override (empty removes it); null sets the default pipeline.</param>
    public static bool WriteRenderPipeline(GameProject project, string pipeline, string? platform = null)
    {
        var path = Documents.AssetDocument.ResolvePath(PathFor(project));
        if (!File.Exists(path))
            return false;
        var xml = GameProject.ReadDocument(path);
        if (xml.Name != "player-settings" || (int?)xml.Property("version") != 1)
            return false;
        if (xml.Child("rendering") is not { } rendering)
            xml.Add(rendering = new AssetNode("rendering", new AssetProperty("pipeline", "")));
        if (platform == null)
            rendering.SetProperty("pipeline", pipeline);
        else
        {
            foreach (var node in rendering.Children("platform")
                         .Where(node => string.Equals((string?)node.Property("name"), platform, StringComparison.OrdinalIgnoreCase)).ToArray())
                node.Remove();
            if (pipeline.Length > 0)
                rendering.Add(new AssetNode("platform", new AssetProperty("name", platform), new AssetProperty("pipeline", pipeline)));
        }
        Documents.AssetDocument.Save(path, xml);
        return true;
    }
    public static PlayerSettings Load(GameProject project)
    {
        // Every player and editor loads player settings first, so the project's physics layers apply before any world exists.
        Physics.PhysicsLayerSettings.Current = Physics.PhysicsLayerSettings.Load(project);
        var path = Documents.AssetDocument.ResolvePath(PathFor(project));
        if (!File.Exists(path))
            path = Documents.AssetDocument.ResolvePath(Path.Combine(project.Root, "ProjectSettings", "Player.json"));
        var settings = new PlayerSettings { ProductName = project.Name };
        if (!File.Exists(path))
        {
            settings.FeedbackEmail = LegacyFeedbackEmail(project);
            return settings;
        }
        var xml = GameProject.ReadDocument(path);
        if (xml.Name != "player-settings" || (int?)xml.Property("version") != 1)
            throw new InvalidDataException("Unsupported player settings.");
        settings.ProductName = (string?)xml.Property("productName") ?? project.Name;
        settings.CompanyName = (string?)xml.Property("companyName") ?? "";
        settings.Icon = (string?)xml.Property("icon") ?? "";
        settings.FeedbackEmail = (string?)xml.Property("feedbackEmail") ?? LegacyFeedbackEmail(project);
        settings.FeedbackEndpoint = (string?)xml.Property("feedbackEndpoint") ?? "";
        if (xml.Child("subsystems") is { } subsystems)
        {
            settings.AudioBackendId = (string?)subsystems.Property("audioBackend") ?? "openal";
            settings.PhysicsBackend3DId = (string?)subsystems.Property("physicsBackend3D") ?? "jolt";
            settings.PhysicsBackend2DId = (string?)subsystems.Property("physicsBackend2D") ?? "box2d";
        }
        if (xml.Child("cursor") is { } cursor)
        {
            settings.CursorImage = (string?)cursor.Property("image") ?? "";
            settings.CursorScale = (float?)cursor.Property("scale") ?? 1;
            settings.CursorHotspotX = (float?)cursor.Property("hotspotX") ?? 0;
            settings.CursorHotspotY = (float?)cursor.Property("hotspotY") ?? 0;
            foreach (var shape in cursor.Children("shape"))
            {
                if (!Enum.TryParse<PlayerCursorKind>((string?)shape.Property("kind"), true, out var kind) || !Enum.IsDefined(kind))
                    throw new InvalidDataException("Player settings contain an unknown cursor shape.");
                var setting = settings.GetCursor(kind);
                setting.Image = (string?)shape.Property("image") ?? "";
                setting.Scale = (float?)shape.Property("scale") ?? 1;
                setting.HotspotX = (float?)shape.Property("hotspotX") ?? 0;
                setting.HotspotY = (float?)shape.Property("hotspotY") ?? 0;
            }
        }
        settings.RenderPipeline = (string?)xml.Child("rendering")?.Property("pipeline") ?? "";
        foreach (var platform in xml.Child("rendering")?.Children("platform") ?? [])
            if ((string?)platform.Property("name") is { Length: > 0 } name && (string?)platform.Property("pipeline") is { Length: > 0 } pipeline)
                settings.PlatformRenderPipelines[name] = pipeline;
        if (xml.Child("input") is { } input)
        {
            settings.InputActions = (string?)input.Property("actions") ?? "";
            settings.RebindableInputGroups = (string?)input.Property("rebindableGroups") ?? "";
        }
        if (xml.Child("window") is { } window)
        {
            settings.Width = (int?)window.Property("width") ?? 1280;
            settings.Height = (int?)window.Property("height") ?? 720;
        }
        if (xml.Child("discord") is { } discord)
        {
            settings.Discord.Enabled = (bool?)discord.Property("enabled") ?? false;
            settings.Discord.ApplicationId = (string?)discord.Property("applicationId") ?? "";
            settings.Discord.Details = (string?)discord.Property("details") ?? "Playing";
            settings.Discord.LargeImage = (string?)discord.Property("largeImage") ?? "";
            settings.Discord.LargeImageText = (string?)discord.Property("largeImageText") ?? "";
        }
        if (xml.Child("startup") is { } startup)
        {
            settings.BrutalBackground = SceneDocument.Vector((string?)startup.Property("brutalBackground"), new(.04f));
            settings.BrutalSeconds = (float?)startup.Property("brutalSeconds") ?? MinimumBrutalSeconds;
            foreach (var splash in startup.Children("splash"))
                settings.Splashes.Add(new()
                {
                    Name = (string?)splash.Property("name") ?? "Splash",
                    Image = (string?)splash.Property("image") ?? "",
                    Background = SceneDocument.Vector((string?)splash.Property("background")),
                    Seconds = (float?)splash.Property("seconds") ?? 3
                });
        }
        settings.Validate(project.Root);
        return settings;
    }
    private static string LegacyFeedbackEmail(GameProject project)
        => (string?)GameProject.ReadDocument(project.FilePath).Property("feedbackEmail") ?? "";
    public void Validate(string root)
    {
        if (string.IsNullOrWhiteSpace(ProductName))
            throw new InvalidDataException("Product name is required.");
        if (!BackendId(AudioBackendId) || !BackendId(PhysicsBackend3DId) || !BackendId(PhysicsBackend2DId))
            throw new InvalidDataException("Project subsystem backend IDs must be valid package identifiers.");
        if (FeedbackEndpoint.Length > 0 && (!Uri.TryCreate(FeedbackEndpoint, UriKind.Absolute, out var feedbackEndpoint) || feedbackEndpoint.Scheme != Uri.UriSchemeHttps))
            throw new InvalidDataException("The feedback endpoint must be an absolute HTTPS URL.");
        if (Discord.Enabled && !Platform.DiscordPresenceSettings.ValidApplicationId(Discord.ApplicationId))
            throw new InvalidDataException("Discord presence requires a numeric Application ID.");
        if (Width is < 320 or > 7680 || Height is < 200 or > 4320)
            throw new InvalidDataException("Window resolution is outside the supported range.");
        if (Icon.Length > 0)
            _ = ResolveImage(root, Icon);
        if (Cursors.Any(cursor => !Enum.IsDefined(cursor.Kind)))
            throw new InvalidDataException("Player settings contain an unknown cursor shape.");
        foreach (var cursor in Cursors)
        {
            if (cursor.Image.Length > 0)
                _ = ResolveImage(root, cursor.Image);
            if (!float.IsFinite(cursor.Scale) || cursor.Scale is < .25f or > 4 ||
               !float.IsFinite(cursor.HotspotX) || cursor.HotspotX is < 0 or > 1 ||
               !float.IsFinite(cursor.HotspotY) || cursor.HotspotY is < 0 or > 1)
                throw new InvalidDataException("Cursor scale must be 0.25–4 and cursor hotspot coordinates must be between 0 and 1.");
        }
        if (!Color(BrutalBackground) || !float.IsFinite(BrutalSeconds) || BrutalSeconds < MinimumBrutalSeconds || BrutalSeconds > 30)
            throw new InvalidDataException("BRUTAL needs an opaque RGB background and a duration of 3–30 seconds.");
        if (Splashes.Count > 32)
            throw new InvalidDataException("A startup sequence supports up to 32 custom splashes.");
        foreach (var splash in Splashes)
        {
            if (!Color(splash.Background) || !float.IsFinite(splash.Seconds) || splash.Seconds is < .5f or > 30)
                throw new InvalidDataException("Splash duration must be 0.5–30 seconds, with an RGB background.");
            _ = ResolveImage(root, splash.Image);
        }
    }
    private static bool Color(float3 value) => float.IsFinite(value.LengthSquared()) && value.X >= 0 && value.Y >= 0 && value.Z >= 0 && value.X <= 1 && value.Y <= 1 && value.Z <= 1;
    private static bool BackendId(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 80 && value == value.ToLowerInvariant() && char.IsAsciiLetterOrDigit(value[0]) && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-');
    public static string ResolveImage(string root, string image)
    {
        var full = Path.GetFullPath(Path.Combine(root, image));
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (string.IsNullOrWhiteSpace(image) || Path.IsPathRooted(image) || !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Player images must be inside the game project.");
        return full;
    }
    public static string ImportImage(GameProject project, string source)
        => ImportImage(project, source, "SplashImages");
    public static string ImportIcon(GameProject project, string source)
        => ImportImage(project, source, "Icons");
    public static string ImportCursorImage(GameProject project, string source)
        => ImportImage(project, source, "Cursors");
    public static string WriteWindowsIcon(GameProject project, string icon, string? fallbackImagePath = null)
    {
        var path = icon.Length > 0 ? ResolveImage(project.Root, icon) : fallbackImagePath ?? throw new InvalidDataException("A game icon or fallback image is required.");
        var image = TextureImage.Decode(File.ReadAllBytes(path));
        if (image.IsCompressed)
            throw new InvalidDataException("The configured game icon must be an uncompressed PNG, JPEG, BMP or TGA image.");
        var frames = new[] { 16, 24, 32, 48, 64, 128, 256 }.Select(size => (Size: size, Data: IconFrame(image, size))).ToArray();
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)frames.Length);
            var offset = 6 + frames.Length * 16;
            foreach (var frame in frames)
            {
                writer.Write((byte)(frame.Size == 256 ? 0 : frame.Size));
                writer.Write((byte)(frame.Size == 256 ? 0 : frame.Size));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write((uint)frame.Data.Length);
                writer.Write((uint)offset);
                offset += frame.Data.Length;
            }
            foreach (var frame in frames)
                writer.Write(frame.Data);
        }
        var destination = Path.Combine(project.BuildRoot ?? Path.Combine(project.Root, ".build"), "obj", Path.GetFileNameWithoutExtension(project.PlayerProject), "player-settings.ico");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // The icon is a compiler input of the player executable: rewriting identical bytes would relink it every build.
        var bytes = output.ToArray();
        if (!File.Exists(destination) || !File.ReadAllBytes(destination).AsSpan().SequenceEqual(bytes))
            File.WriteAllBytes(destination, bytes);
        return destination;
    }
    private static string ImportImage(GameProject project, string source, string folder)
    {
        var bytes = File.ReadAllBytes(source);
        var decoded = TextureImage.Decode(bytes);
        if (decoded.IsCompressed)
            throw new InvalidDataException("Use a PNG, JPEG, BMP or TGA image.");
        var name = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16] + Path.GetExtension(source).ToLowerInvariant();
        var relative = "ProjectSettings/" + folder + "/" + name;
        var target = ResolveImage(project.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target))
            File.WriteAllBytes(target, bytes);
        return relative;
    }
    public void Save(GameProject project)
    {
        Validate(project.Root);
        var path = PathFor(project);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var cursorNode = new AssetNode("cursor", new AssetProperty("image", CursorImage), new AssetProperty("scale", CursorScale.ToString("R", CultureInfo.InvariantCulture)),
            new AssetProperty("hotspotX", CursorHotspotX.ToString("R", CultureInfo.InvariantCulture)), new AssetProperty("hotspotY", CursorHotspotY.ToString("R", CultureInfo.InvariantCulture)));
        foreach (var cursor in Cursors.Where(cursor => cursor.Kind != PlayerCursorKind.Arrow && cursor.Image.Length > 0).OrderBy(cursor => cursor.Kind))
            cursorNode.Add(new AssetNode("shape", new AssetProperty("kind", cursor.Kind.ToString()), new AssetProperty("image", cursor.Image),
                new AssetProperty("scale", cursor.Scale.ToString("R", CultureInfo.InvariantCulture)),
                new AssetProperty("hotspotX", cursor.HotspotX.ToString("R", CultureInfo.InvariantCulture)),
                new AssetProperty("hotspotY", cursor.HotspotY.ToString("R", CultureInfo.InvariantCulture))));
        var xml = new AssetNode("player-settings", new AssetProperty("version", 1), new AssetProperty("productName", ProductName), new AssetProperty("companyName", CompanyName), new AssetProperty("icon", Icon), new AssetProperty("feedbackEmail", FeedbackEmail), new AssetProperty("feedbackEndpoint", FeedbackEndpoint),
            cursorNode,
            new AssetNode("subsystems", new AssetProperty("audioBackend", AudioBackendId), new AssetProperty("physicsBackend3D", PhysicsBackend3DId), new AssetProperty("physicsBackend2D", PhysicsBackend2DId)),
            new AssetNode("rendering", new AssetProperty("pipeline", RenderPipeline),
                PlatformRenderPipelines.Where(pair => pair.Value.Length > 0).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new AssetNode("platform", new AssetProperty("name", pair.Key), new AssetProperty("pipeline", pair.Value)))),
            new AssetNode("input", new AssetProperty("actions", InputActions), new AssetProperty("rebindableGroups", RebindableInputGroups)),
            new AssetNode("window", new AssetProperty("width", Width), new AssetProperty("height", Height)),
            new AssetNode("discord", new AssetProperty("enabled", Discord.Enabled), new AssetProperty("applicationId", Discord.ApplicationId), new AssetProperty("details", Discord.Details), new AssetProperty("largeImage", Discord.LargeImage), new AssetProperty("largeImageText", Discord.LargeImageText)),
            new AssetNode("startup", new AssetProperty("brutalBackground", SceneDocument.Text(BrutalBackground)), new AssetProperty("brutalSeconds", BrutalSeconds.ToString("R", CultureInfo.InvariantCulture)),
                Splashes.Select(s => new AssetNode("splash", new AssetProperty("name", s.Name), new AssetProperty("image", s.Image), new AssetProperty("background", SceneDocument.Text(s.Background)), new AssetProperty("seconds", s.Seconds.ToString("R", CultureInfo.InvariantCulture))))));
        Documents.AssetDocument.Save(path, xml);
    }
    /// <summary>
    /// Writes the game icon (or <paramref name="fallbackImagePath"/>) as Android launcher icons,
    /// <c>mipmap-&lt;density&gt;/ic_launcher.png</c>, into <paramref name="resourcesDirectory"/> (an Android project's
    /// Resources folder). The same image as the Windows icon, at each launcher density.
    /// </summary>
    public static void WriteAndroidIcons(GameProject project, string icon, string resourcesDirectory, string? fallbackImagePath = null)
    {
        var path = icon.Length > 0 ? ResolveImage(project.Root, icon) : fallbackImagePath ?? throw new InvalidDataException("A game icon or fallback image is required.");
        var image = TextureImage.Decode(File.ReadAllBytes(path));
        if (image.IsCompressed)
            throw new InvalidDataException("The configured game icon must be an uncompressed PNG, JPEG, BMP or TGA image.");
        foreach (var (density, size) in new[] { ("mdpi", 48), ("hdpi", 72), ("xhdpi", 96), ("xxhdpi", 144), ("xxxhdpi", 192) })
        {
            var destination = Path.Combine(resourcesDirectory, "mipmap-" + density, "ic_launcher.png");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var bytes = Png(SquareRgba(image, size), size, size);
            if (!File.Exists(destination) || !File.ReadAllBytes(destination).AsSpan().SequenceEqual(bytes))
                File.WriteAllBytes(destination, bytes);
        }
    }

    /// <summary>Encodes 8-bit RGBA pixels as a PNG.</summary>
    internal static byte[] Png(byte[] rgba, int width, int height)
    {
        using var raw = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.Optimal, true))
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(0); // filter: none
                zlib.Write(rgba, y * width * 4, width * 4);
            }
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bit depth
        header[9] = 6; // colour type: RGBA
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();

        static void Chunk(Stream output, string type, byte[] data)
        {
            Span<byte> length = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            output.Write(length);
            var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
            output.Write(typeBytes);
            output.Write(data);
            var crc = Crc32(Crc32(0xFFFFFFFFu, typeBytes), data) ^ 0xFFFFFFFFu;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(length, crc);
            output.Write(length);
        }

        static uint Crc32(uint crc, byte[] data)
        {
            foreach (var value in data)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
            return crc;
        }
    }

    private static byte[] IconFrame(TextureImage image, int size)
    {
        var rgba = SquareRgba(image, size);
        var maskStride = ((size + 31) / 32) * 4;
        var pixelBytes = size * size * 4;
        return IconFrameData(rgba, size, maskStride, pixelBytes);
    }

    /// <summary>The image scaled to fit a transparent <paramref name="size"/>-pixel square, centred (RGBA).</summary>
    private static byte[] SquareRgba(TextureImage image, int size)
    {
        var scale = Math.Min((double)size / image.Width, (double)size / image.Height);
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));
        var xOffset = (size - width) / 2;
        var yOffset = (size - height) / 2;
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < height; y++)
        {
            var sourceY = (y + .5) * image.Height / height - .5;
            var y0 = Math.Clamp((int)Math.Floor(sourceY), 0, image.Height - 1);
            var y1 = Math.Min(y0 + 1, image.Height - 1);
            var fy = Math.Clamp(sourceY - y0, 0, 1);
            for (var x = 0; x < width; x++)
            {
                var sourceX = (x + .5) * image.Width / width - .5;
                var x0 = Math.Clamp((int)Math.Floor(sourceX), 0, image.Width - 1);
                var x1 = Math.Min(x0 + 1, image.Width - 1);
                var fx = Math.Clamp(sourceX - x0, 0, 1);
                var target = ((y + yOffset) * size + x + xOffset) * 4;
                var a = (y0 * image.Width + x0) * 4;
                var b = (y0 * image.Width + x1) * 4;
                var c = (y1 * image.Width + x0) * 4;
                var d = (y1 * image.Width + x1) * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    var top = image.Pixels[a + channel] + (image.Pixels[b + channel] - image.Pixels[a + channel]) * fx;
                    var bottom = image.Pixels[c + channel] + (image.Pixels[d + channel] - image.Pixels[c + channel]) * fx;
                    rgba[target + channel] = (byte)Math.Clamp((int)Math.Round(top + (bottom - top) * fy), 0, 255);
                }
            }
        }
        return rgba;
    }

    private static byte[] IconFrameData(byte[] rgba, int size, int maskStride, int pixelBytes)
    {
        using var frame = new MemoryStream(40 + pixelBytes + maskStride * size);
        using (var writer = new BinaryWriter(frame, System.Text.Encoding.UTF8, true))
        {
            writer.Write(40);
            writer.Write(size);
            writer.Write(size * 2);
            writer.Write((short)1);
            writer.Write((short)32);
            writer.Write(0);
            writer.Write(pixelBytes);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            for (var y = size - 1; y >= 0; y--)
            for (var x = 0; x < size; x++)
            {
                var offset = (y * size + x) * 4;
                writer.Write(rgba[offset + 2]);
                writer.Write(rgba[offset + 1]);
                writer.Write(rgba[offset]);
                writer.Write(rgba[offset + 3]);
            }
            var mask = new byte[maskStride * size];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            if (rgba[(y * size + x) * 4 + 3] < 128)
            {
                var row = (size - 1 - y) * maskStride;
                mask[row + x / 8] |= (byte)(0x80 >> (x % 8));
            }
            writer.Write(mask);
        }
        return frame.ToArray();
    }
}
