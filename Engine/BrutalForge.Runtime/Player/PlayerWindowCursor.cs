using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Player;

internal sealed class PlayerWindowCursor : IDisposable
{
    internal const int MaximumDimension = 256;
    private readonly GlfwWindow window;
    private readonly Dictionary<PlayerCursorKind, GlfwCursor> cursors = [];
    private PlayerCursorKind? currentKind;
    private bool disposed;

    private PlayerWindowCursor(GlfwWindow window) => this.window = window;
    internal PlayerCursorKind? CurrentKind => currentKind;

    internal static int2 Dimensions(int imageWidth, int imageHeight, float scale)
    {
        var effectiveScale = Math.Min(scale, MaximumDimension / (float)Math.Max(imageWidth, imageHeight));
        return new(
            Math.Max(1, (int)Math.Round(imageWidth * effectiveScale)),
            Math.Max(1, (int)Math.Round(imageHeight * effectiveScale)));
    }

    internal static PlayerWindowCursor Apply(GlfwWindow window, StartupConfiguration configuration)
    {
        var result = new PlayerWindowCursor(window);
        try
        {
            foreach (var setting in configuration.Settings.Cursors)
            {
                if (setting.Image.Length > 0)
                    result.cursors[setting.Kind] = CreateImageCursor(configuration.Root, setting);
                else if (setting.Kind != PlayerCursorKind.Arrow && StandardCursor(setting.Kind) is { } standard)
                {
                    var cursor = Glfw.CreateCursor(standard);
                    if (!cursor.IsNull())
                        result.cursors[setting.Kind] = cursor;
                }
            }
            result.Update(PlayerCursorKind.Arrow);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal void UpdateFromImGui()
    {
        var shape = ImGui.GetMouseCursor();
        var context = ImGui.GetCurrentContext();
        if (shape == ImGuiMouseCursor.Arrow && !ImGui.Internal.IsDragDropActive()
            && context.HoveredId != 0 && !context.HoveredIdIsDisabled)
            shape = ImGuiMouseCursor.Hand;
        Update(shape);
    }

    internal void Update(ImGuiMouseCursor shape)
    {
        var kind = shape switch
        {
            ImGuiMouseCursor.Arrow => PlayerCursorKind.Arrow,
            ImGuiMouseCursor.TextInput => PlayerCursorKind.TextInput,
            ImGuiMouseCursor.ResizeAll => PlayerCursorKind.ResizeAll,
            ImGuiMouseCursor.ResizeNS => PlayerCursorKind.ResizeNS,
            ImGuiMouseCursor.ResizeEW => PlayerCursorKind.ResizeEW,
            ImGuiMouseCursor.ResizeNESW => PlayerCursorKind.ResizeNESW,
            ImGuiMouseCursor.ResizeNWSE => PlayerCursorKind.ResizeNWSE,
            ImGuiMouseCursor.Hand => PlayerCursorKind.Hand,
            ImGuiMouseCursor.Wait => PlayerCursorKind.Wait,
            ImGuiMouseCursor.Progress => PlayerCursorKind.Progress,
            ImGuiMouseCursor.NotAllowed => PlayerCursorKind.NotAllowed,
            _ => (PlayerCursorKind?)null
        };
        if (kind is { } value)
            Update(value);
    }

    internal void Update(PlayerCursorKind kind)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (currentKind == kind)
            return;
        window.SetCursor(cursors.TryGetValue(kind, out var cursor) ? cursor : default);
        currentKind = kind;
    }

    private static GlfwStandardCursor? StandardCursor(PlayerCursorKind kind) => kind switch
    {
        PlayerCursorKind.TextInput => GlfwStandardCursor.IBeam,
        PlayerCursorKind.ResizeAll => GlfwStandardCursor.ResizeAll,
        PlayerCursorKind.ResizeNS => GlfwStandardCursor.ResizeNs,
        PlayerCursorKind.ResizeEW => GlfwStandardCursor.ResizeEw,
        PlayerCursorKind.ResizeNESW => GlfwStandardCursor.ResizeNesw,
        PlayerCursorKind.ResizeNWSE => GlfwStandardCursor.ResizeNwse,
        PlayerCursorKind.Hand => GlfwStandardCursor.PointingHand,
        PlayerCursorKind.NotAllowed => GlfwStandardCursor.NotAllowed,
        _ => null
    };

    private static unsafe GlfwCursor CreateImageCursor(string root, PlayerCursorSettings settings)
    {
        var path = PlayerSettings.ResolveImage(root, settings.Image);
        if (!File.Exists(path))
            throw new FileNotFoundException("The configured player cursor image could not be found.", path);
        var image = TextureImage.Decode(File.ReadAllBytes(path));
        if (image.IsCompressed)
            throw new InvalidDataException("The configured player cursor image must be an uncompressed PNG, JPEG, BMP or TGA image.");

        var dimensions = Dimensions(image.Width, image.Height, settings.Scale);
        var width = dimensions.X;
        var height = dimensions.Y;
        var pixels = Resize(image, width, height);
        var hotspot = new int2(
            (int)Math.Round(settings.HotspotX * (width - 1)),
            (int)Math.Round(settings.HotspotY * (height - 1)));

        fixed (byte* data = pixels)
        {
            var cursor = Glfw.CreateCursor(new GlfwCursor.CreateInfo
            {
                Image = new GlfwImage { Width = width, Height = height, Pixels = data },
                Hot = hotspot
            });
            if (cursor.IsNull())
                throw new InvalidOperationException($"GLFW could not create the configured {settings.Kind} cursor.");
            return cursor;
        }
    }

    private static byte[] Resize(TextureImage image, int width, int height)
    {
        if (image.Width == width && image.Height == height)
            return image.Pixels;
        var pixels = new byte[width * height * 4];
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
                var target = (y * width + x) * 4;
                var topLeft = (y0 * image.Width + x0) * 4;
                var topRight = (y0 * image.Width + x1) * 4;
                var bottomLeft = (y1 * image.Width + x0) * 4;
                var bottomRight = (y1 * image.Width + x1) * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    var top = image.Pixels[topLeft + channel] + (image.Pixels[topRight + channel] - image.Pixels[topLeft + channel]) * fx;
                    var bottom = image.Pixels[bottomLeft + channel] + (image.Pixels[bottomRight + channel] - image.Pixels[bottomLeft + channel]) * fx;
                    pixels[target + channel] = (byte)Math.Clamp((int)Math.Round(top + (bottom - top) * fy), 0, 255);
                }
            }
        }
        return pixels;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        foreach (var cursor in cursors.Values)
        if (!cursor.IsNull())
            cursor.Dispose();
        cursors.Clear();
    }
}
