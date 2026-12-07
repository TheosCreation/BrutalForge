using Brutal.ImGuiApi;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// ImGui's own textures (fonts) as graphics-layer textures, created, updated and destroyed as ImGui asks
/// (<see cref="ImGuiBackendFlags.RendererHasTextures"/>). Their ImGui texture id is the <see cref="GpuTexture"/> id.
/// </summary>
internal static unsafe class ImGuiTextures
{
    /// <summary>Tells ImGui the renderer manages its textures and draws with vertex offsets.</summary>
    public static void Enable() => ImGui.GetIO().BackendFlags |= ImGuiBackendFlags.RendererHasTextures | ImGuiBackendFlags.RendererHasVtxOffset;

    /// <summary>Applies ImGui's texture requests; <paramref name="owned"/> holds the textures made here.</summary>
    public static void Update(ImDrawDataPtr data, HashSet<uint> owned)
    {
        var list = data.Textures;
        if (list.IsNull())
            return;
        var vector = list.Value;
        for (var i = 0; i < vector.Count; i++)
        {
            var texture = vector.Data[i];
            switch (texture.Status)
            {
                case ImTextureStatus.WantCreate:
                case ImTextureStatus.WantUpdates:
                {
                    var id = (uint)texture.TexID.Value;
                    if (texture.Status == ImTextureStatus.WantCreate || !owned.Contains(id))
                    {
                        id = GenTexture().Id;
                        owned.Add(id);
                        texture.TexID = new ImTextureID((nint)id);
                    }
                    // Rows as ImGui stores them (top first), sampled with ImGui's own coordinates.
                    var pixels = new byte[texture.Width * texture.Height * 4];
                    var source = (byte*)texture.Pixels.Pointer;
                    for (var y = 0; y < texture.Height; y++)
                    {
                        var row = source + (long)y * texture.Width * texture.BytesPerPixel;
                        var target = pixels.AsSpan(y * texture.Width * 4, texture.Width * 4);
                        if (texture.Format == ImTextureFormat.Alpha8)
                            for (var x = 0; x < texture.Width; x++)
                            {
                                target[x * 4] = target[x * 4 + 1] = target[x * 4 + 2] = 255;
                                target[x * 4 + 3] = row[x];
                            }
                        else
                            new ReadOnlySpan<byte>(row, texture.Width * 4).CopyTo(target);
                    }
                    var active = GetInteger(StateQuery.ActiveTexture);
                    ActiveTexture(0);
                    var bound = GetInteger(StateQuery.TextureBinding2D);
                    BindTexture(TextureTarget.Texture2D, id);
                    PixelStorei(PixelStore.UnpackAlignment, 1);
                    fixed (byte* pointer = pixels)
                        TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, texture.Width, texture.Height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, pointer);
                    PixelStorei(PixelStore.UnpackAlignment, 4);
                    TexSampling(TextureTarget.Texture2D, TextureFilterMode.Linear, TextureFilterMode.Linear, TextureWrap.ClampToEdge);
                    BindTexture(TextureTarget.Texture2D, (uint)bound);
                    ActiveTexture(active - 0x84C0);
                    texture.Status = ImTextureStatus.OK;
                    break;
                }
                case ImTextureStatus.WantDestroy when texture.UnusedFrames > 0:
                    var destroyed = (uint)texture.TexID.Value;
                    if (owned.Remove(destroyed))
                        DeleteTexture(new GpuTexture(destroyed));
                    texture.TexID = ImTextureID.Invalid;
                    texture.Status = ImTextureStatus.Destroyed;
                    break;
            }
        }
    }

    public static void Destroy(HashSet<uint> owned)
    {
        foreach (var texture in owned)
            DeleteTexture(new GpuTexture(texture));
        owned.Clear();
    }
}
