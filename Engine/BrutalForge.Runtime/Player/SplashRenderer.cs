using Brutal.Numerics;
using Brutal.ImGuiApi;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Player;

/// <summary>Splash Renderer.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Player.SplashRenderer.html">Open in Script Reference</seealso>.</remarks>
public sealed class SplashRenderer : IDisposable
{
    private readonly Dictionary<string, (uint Texture, int Width, int Height)> images = [];
    public unsafe void Draw(SplashSlide slide, float2 origin, float2 size)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + size, new ImColor8((byte)(slide.Background.X * 255), (byte)(slide.Background.Y * 255), (byte)(slide.Background.Z * 255)));
        if (!images.TryGetValue(slide.Image, out var image))
        {
            var decoded = TextureImage.Decode(slide.Brutal ? RuntimeContent.Read(slide.Image) : File.ReadAllBytes(slide.Image));
            if (decoded.IsCompressed)
                throw new InvalidDataException("Startup logos require PNG, JPEG, BMP or TGA images.");
            Span<GlTexture> created = stackalloc GlTexture[1];
            GenTextures(created);
            var texture = created[0];
            BindTexture(GL_TEXTURE_2D, texture.Id);
            fixed (byte* pixels = decoded.Pixels)
                TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA8, decoded.Width, decoded.Height, 0, GL_RGBA, GL_UNSIGNED_BYTE, pixels);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_LINEAR);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_LINEAR);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
            image = (texture.Id, decoded.Width, decoded.Height);
            images[slide.Image] = image;
        }
        float2 fitted = SplashSequence.Fit(image.Width, image.Height, new float2(size.X, size.Y));
        var extent = new float2(fitted.X, fitted.Y);
        var point = origin + (size - extent) * .5f;
        draw.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)image.Texture) }, point, point + extent);
    }
    public void Dispose()
    {
        foreach (var image in images.Values)
            DeleteTextures([new GlTexture(image.Texture)]);
        images.Clear();
    }
}
