using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using Brutal.TextureApi;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Editor;

internal sealed class ContentTexturePreview : IDisposable
{
    private GpuTexture texture;
    private string path = "";
    private int width, height;
    private unsafe void Load(string imagePath)
    {
        if (path == imagePath)
            return;
        Dispose();
        var image = TextureImage.Decode(File.ReadAllBytes(imagePath));
        width = image.Width;
        height = image.Height;
        Span<GpuTexture> created = stackalloc GpuTexture[1];
        GenTextures(created);
        texture = created[0];
        BindTexture(TextureTarget.Texture2D, texture.Id);
        fixed (byte* pixels = image.Pixels)
        {
            if (image.IsCompressed)
            {
                var format = image.Format switch
                {
                    TextureFormat.BC1Rgb_UNorm_Block => 0x83F0u,
                    TextureFormat.BC1Rgba_UNorm_Block => 0x83F1u,
                    TextureFormat.BC2_UNorm_Block => 0x83F2u,
                    _ => 0x83F3u
                };
                CompressedTexImage2D(TextureTarget.Texture2D, 0, (GpuFormat)format, width, height, 0, image.Pixels.Length, pixels);
            }
            else
                TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, width, height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, pixels);
        }
        TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Nearest);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Nearest);
        path = imagePath;
    }
    public void Draw(string imagePath, float available)
    {
        Load(imagePath);
        ImGui.Text(BrutalForge.Runtime.Text.U8.Get($"{width} × {height}"));
        var scale = Math.Min(Math.Max(1, available) / width, 280f / height);
        var size = new float2(width * scale, height * scale);
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        for (var y = 0f; y < size.Y; y += 12)
        for (var x = 0f; x < size.X; x += 12)
            draw.AddRectFilled(origin + new float2(x, y), origin + new float2(Math.Min(size.X, x + 12), Math.Min(size.Y, y + 12)), ((int)(x / 12) + (int)(y / 12)) % 2 == 0 ? new ImColor8(65, 65, 65) : new ImColor8(95, 95, 95));
        draw.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)texture.Id) }, origin, origin + size);
        ImGui.Dummy(size);
    }
    public void DrawCursor(string imagePath, float available, float cursorScale, float hotspotX, float hotspotY)
    {
        Load(imagePath);
        var cursorSize = BrutalForge.Runtime.Player.PlayerWindowCursor.Dimensions(width, height, cursorScale);
        ImGui.Text(BrutalForge.Runtime.Text.U8.Get($"{width} × {height} source; cursor {cursorSize.X} × {cursorSize.Y} px"));
        var scale = Math.Min(4f, Math.Min(Math.Max(1, available) / cursorSize.X, 220f / cursorSize.Y));
        var size = new float2(cursorSize.X * scale, cursorSize.Y * scale);
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        for (var y = 0f; y < size.Y; y += 12)
        for (var x = 0f; x < size.X; x += 12)
            draw.AddRectFilled(origin + new float2(x, y), origin + new float2(Math.Min(size.X, x + 12), Math.Min(size.Y, y + 12)), ((int)(x / 12) + (int)(y / 12)) % 2 == 0 ? new ImColor8(65, 65, 65) : new ImColor8(95, 95, 95));
        draw.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)texture.Id) }, origin, origin + size);
        var point = origin + size * new float2(hotspotX, hotspotY);
        draw.AddLine(point - new float2(9, 0), point + new float2(9, 0), new ImColor8(0, 0, 0), 3);
        draw.AddLine(point - new float2(0, 9), point + new float2(0, 9), new ImColor8(0, 0, 0), 3);
        draw.AddLine(point - new float2(9, 0), point + new float2(9, 0), new ImColor8(255, 70, 200), 1);
        draw.AddLine(point - new float2(0, 9), point + new float2(0, 9), new ImColor8(255, 70, 200), 1);
        ImGui.Dummy(size);
    }

    internal void LoadInternal(string imagePath) => Load(imagePath);
    internal GpuTexture Texture => texture;
    internal int Width => width;
    internal int Height => height;
    public void DrawIconSizes(string imagePath)
    {
        Load(imagePath);
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var labelHeight = ImGui.GetTextLineHeight();
        var gap = 8f;
        var x = origin.X;
        foreach (var size in new[] { 512, 128, 64, 32 })
        {
            draw.AddText(new float2(x, origin.Y), new ImColor8(205, 210, 218), BrutalForge.Runtime.Text.U8.Get($"{size} × {size}"));
            var boxOrigin = new float2(x, origin.Y + labelHeight + 4);
            var boxSize = new float2(size);
            for (var y = 0f; y < size; y += 32)
            for (var column = 0f; column < size; column += 32)
                draw.AddRectFilled(boxOrigin + new float2(column, y), boxOrigin + new float2(Math.Min(size, column + 32), Math.Min(size, y + 32)), ((int)(column / 32) + (int)(y / 32)) % 2 == 0 ? new ImColor8(65, 65, 65) : new ImColor8(95, 95, 95));
            var scale = Math.Min(size / (float)width, size / (float)height);
            var imageSize = new float2(width * scale, height * scale);
            var imageOrigin = boxOrigin + (boxSize - imageSize) * .5f;
            draw.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)texture.Id) }, imageOrigin, imageOrigin + imageSize);
            draw.AddRect(boxOrigin, boxOrigin + boxSize, new ImColor8(130, 136, 146));
            x += size + gap;
        }
        ImGui.Dummy(new float2(x - origin.X - gap, labelHeight + 4 + 512));
    }
    public void Dispose()
    {
        if (texture.Id != 0)
            DeleteTextures([texture]);
        texture = default;
        path = "";
    }
}
