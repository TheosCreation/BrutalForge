using System.Diagnostics;
using System.Collections.Concurrent;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Editor;

// Only visible assets request work. GPU textures are bounded and never evicted
// while an ImGui draw command from this frame still references them.
internal sealed class ContentThumbnails : IDisposable
{
    private sealed class Entry(DateTime stamp, uint texture, int width, int height, bool flip)
    {
        public DateTime Stamp = stamp;
        public uint Texture = texture;
        public int Width = width, Height = height, Used;
        public bool Flip = flip, Failed;
        public Task<PreparedThumbnail>? Pending;
        public ThumbnailDiskCache.Dependency[] Dependencies = [];
    }
    private sealed record PreparedThumbnail(AssetPreviewImage? Image, object? Prepared, ThumbnailDiskCache.Dependency[] Dependencies, Exception? Error = null, bool FromDisk = false);
    private readonly Dictionary<string, Entry> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly GameProject project;
    private readonly GameAssetCatalog? catalog;
    private readonly FileSystemWatcher watcher;
    private readonly ThumbnailDiskCache diskCache;
    private readonly ConcurrentQueue<string> changes = [];
    private int invalidated, generated, running;
    internal int Count => cache.Count;
    internal Action<string>? PreviewError;
    internal ContentThumbnails(GameProject project)
    {
        this.project = project;
        if (File.Exists(GameAssetCatalog.CatalogFilePath(project.AssetRoot)))
            catalog = GameAssetCatalog.ForProject(project);
        diskCache = new(project, catalog);
        watcher = new(project.AssetRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName
        };
        watcher.Changed += Changed;
        watcher.Created += Changed;
        watcher.Deleted += Changed;
        watcher.Renamed += Changed;
        watcher.EnableRaisingEvents = true;
        watcher.Error += (_, _) => Interlocked.Exchange(ref invalidated, 1);
    }
    private void Changed(object sender, FileSystemEventArgs args)
    {
        if (Path.GetRelativePath(project.AssetRoot, args.FullPath).Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.')))
            return;
        changes.Enqueue(Path.GetFullPath(args.FullPath));
        if (args is RenamedEventArgs renamed)
            changes.Enqueue(Path.GetFullPath(renamed.OldFullPath));
    }
    internal void BeginFrame(IAssetPreviewSource? source)
    {
        if (Interlocked.Exchange(ref invalidated, 0) != 0)
        {
            Clear();
            source?.InvalidateAssetPreviews();
        }
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (changes.TryDequeue(out var path))
            changed.Add(path);
        if (changed.Count > 0)
        {
            foreach (var path in cache.Where(pair => changed.Contains(pair.Key) || pair.Value.Pending != null
                || pair.Value.Dependencies.Any(d => changed.Contains(d.Path))).Select(pair => pair.Key).ToArray())
                Remove(path);
            source?.InvalidateAssetPreviews();
        }
        generated = 0;
    }
    internal void Refresh(IAssetPreviewSource? source)
    {
        Clear();
        source?.InvalidateAssetPreviews();
    }
    internal bool Draw(string path, string type, string? assetId, float2 origin, float2 size, int2 framebuffer, IAssetPreviewSource? source)
    {
        if (!File.Exists(path))
            return false;
        var stamp = File.GetLastWriteTimeUtc(path);
        if (cache.TryGetValue(path, out var entry) && entry.Stamp != stamp)
        {
            if (entry.Used == ImGui.GetFrameCount())
                return false;
            Remove(path);
            entry = null;
        }
        if (entry == null)
        {
            if (Volatile.Read(ref running) >= 2 || cache.Values.Count(value => value.Pending != null) >= 4)
                return false;
            if (cache.Count >= 256)
            {
                var candidate = cache.Where(p => p.Value.Used != ImGui.GetFrameCount()).MinBy(p => p.Value.Used);
                if (candidate.Key == null)
                    return false;
                Remove(candidate.Key);
            }
            entry = new(stamp, 0, 1, 1, false);
            cache[path] = entry;
            Interlocked.Increment(ref running);
            entry.Pending = Task.Run(() =>
            {
                ThumbnailDiskCache.Dependency[] dependencies = [];
                try
                {
                    if (diskCache.Read(path, type, assetId) is { } saved)
                        return new PreparedThumbnail(saved.Image, null, saved.Dependencies, FromDisk: true);
                    dependencies = diskCache.Dependencies(path);
                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    var image = Waveform(path) ?? (type == "Engine.AnimationClip" || extension is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" ? Texture(path, type) : null);
                    if (image != null)
                        return new PreparedThumbnail(image, null, dependencies);
                    var prepared = (source as IPreparedAssetPreviewSource)?.PrepareAssetPreview(project, path, type, assetId);
                    return new PreparedThumbnail(null, prepared, dependencies);
                }
                catch (Exception error) { return new PreparedThumbnail(null, null, dependencies, error); }
                finally { Interlocked.Decrement(ref running); }
            });
        }
        entry.Used = ImGui.GetFrameCount();
        if (entry.Pending is { } pending)
        {
            if (!pending.IsCompleted || generated >= 1)
                return false;
            generated++;
            try
            {
                var prepared = pending.GetAwaiter().GetResult();
                entry.Pending = null;
                entry.Dependencies = prepared.Dependencies;
                if (prepared.Error != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(prepared.Error).Throw();
                if (prepared.Dependencies.Any(d => !d.Current))
                {
                    Remove(path);
                    return false;
                }
                var image = prepared.Image ?? Texture(path, type) ?? Waveform(path) ?? (prepared.Prepared != null && source is IPreparedAssetPreviewSource concurrent
                    ? concurrent.RenderPreparedAssetPreview(project, prepared.Prepared, 128, framebuffer)
                    : source?.RenderAssetPreview(project, path, type, assetId, 128, framebuffer));
                if (image != null)
                {
                    entry.Texture = Upload(image);
                    entry.Width = image.Width;
                    entry.Height = image.Height;
                    entry.Flip = image.FlipY;
                    if (!prepared.FromDisk)
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                diskCache.Write(path, type, assetId, image, prepared.Dependencies);
                            }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Debug.WriteLine(error); }
                        });
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or FormatException or System.Text.Json.JsonException or ArgumentException or KeyNotFoundException) { entry.Pending = null; entry.Failed = true; PreviewError?.Invoke("Preview unavailable for " + Path.GetFileName(path) + ": " + error); }
        }
        if (entry.Failed)
            return false;
        if (entry.Texture == 0)
        {
            try
            {
                if ((type.Contains("GameObject", StringComparison.Ordinal) || type == "Prefab") && source?.DrawUiAssetPreview(project, path, origin, size) == true)
                    return true;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or FormatException or System.Text.Json.JsonException or ArgumentException or KeyNotFoundException) { entry.Failed = true; }
            return false;
        }
        var scale = Math.Min(size.X / entry.Width, size.Y / entry.Height);
        var extent = new float2(entry.Width * scale, entry.Height * scale);
        var start = origin + (size - extent) * .5f;
        ImGui.GetWindowDrawList().AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)entry.Texture) }, start, start + extent, entry.Flip ? new float2(0, 1) : new float2(0, 0), entry.Flip ? new float2(1, 0) : new float2(1, 1));
        return true;
    }
    private AssetPreviewImage? Texture(string path, string type)
    {
        if (type == "Engine.AnimationClip")
            path = Path.Combine(AppContext.BaseDirectory, "Branding", "AnimationClip.png");
        float[]? crop = null;
        if (type.Contains("Sprite", StringComparison.Ordinal)
            && (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            && catalog != null)
        {
            var spriteEntry = catalog.Assets.Values.FirstOrDefault(asset => asset.Type == "Engine.Sprite"
                && Path.GetFullPath(catalog.Resolve(asset.Path)).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            var sprite = spriteEntry == null ? null : catalog.Load<Sprite>(spriteEntry.Id);
            if (sprite == null)
                return null;
            crop = [sprite.RectX, sprite.RectY, sprite.Width, sprite.Height];
            path = catalog.Assets.TryGetValue(sprite.Texture, out var texture) ? catalog.PathFor(texture.Id) : sprite.Texture;
        }
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".dds"))
            return null;
        var image = TextureImage.Decode(File.ReadAllBytes(path));
        if (image.IsCompressed)
            return Uncompress(image);
        var x = 0;
        var y = 0;
        var width = image.Width;
        var height = image.Height;
        if (crop != null)
        {
            x = (int)crop[0];
            y = image.Height - (int)(crop[1] + crop[3]);
            width = (int)crop[2];
            height = (int)crop[3];
        }
        if (width < 1 || height < 1 || x < 0 || y < 0 || x + width > image.Width || y + height > image.Height)
            return null;
        var scale = Math.Min(1, 128f / Math.Max(width, height));
        var w = Math.Max(1, (int)(width * scale));
        var h = Math.Max(1, (int)(height * scale));
        var pixels = new byte[w * h * 4];
        for (var row = 0; row < h; row++)
        for (var col = 0; col < w; col++)
            image.Pixels.AsSpan(((y + row * height / h) * image.Width + x + col * width / w) * 4, 4).CopyTo(pixels.AsSpan((row * w + col) * 4));
        return new(w, h, pixels);
    }
    private static unsafe AssetPreviewImage Uncompress(TextureImage image)
    {
        Span<GpuTexture> created = stackalloc GpuTexture[1];
        GenTextures(created);
        try
        {
            BindTexture(TextureTarget.Texture2D, created[0].Id);
            var format = image.Format switch
            {
                Brutal.TextureApi.TextureFormat.BC1Rgb_UNorm_Block => 0x83F0u,
                Brutal.TextureApi.TextureFormat.BC1Rgba_UNorm_Block => 0x83F1u,
                Brutal.TextureApi.TextureFormat.BC2_UNorm_Block => 0x83F2u,
                _ => 0x83F3u
            };
            fixed (byte* p = image.Pixels)
                CompressedTexImage2D(TextureTarget.Texture2D, 0, (GpuFormat)format, image.Width, image.Height, 0, image.Pixels.Length, p);
            GenerateMipmap(TextureTarget.Texture2D);
            var level = 0;
            var w = image.Width;
            var h = image.Height;
            while (Math.Max(w, h) > 128)
            {
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
                level++;
            }
            var pixels = new byte[w * h * 4];
            fixed (byte* p = pixels)
                GetTexImage(TextureTarget.Texture2D, level, PixelLayout.Rgba, PixelType.UnsignedByte, p);
            return new(w, h, pixels);
        }
        finally { DeleteTextures(created); }
    }
    internal static AssetPreviewImage? Waveform(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".wav" or ".ogg" or ".mp3"))
            return null;
        var audio = AudioDecoder.Decode(File.ReadAllBytes(path));
        var frames = audio.Samples.Length / audio.Channels;
        if (frames == 0)
            return null;
        var pixels = new byte[128 * 128 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 24;
            pixels[i + 1] = 29;
            pixels[i + 2] = 35;
            pixels[i + 3] = 255;
        }
        for (var x = 0; x < 128; x++)
        {
            var peak = 0f;
            var start = (int)((long)x * frames / 128);
            var end = (int)((long)(x + 1) * frames / 128);
            if (end <= start)
                end = Math.Min(frames, start + 1);
            var step = Math.Max(1, (end - start) / 128);
            for (var frame = start; frame < end; frame += step)
            for (var channel = 0; channel < audio.Channels; channel++)
                peak = Math.Max(peak, Math.Abs(audio.Samples[frame * audio.Channels + channel] / 32768f));
            var amplitude = Math.Max(1, (int)(peak * 54));
            for (var y = 64 - amplitude; y <= 64 + amplitude; y++)
            {
                var offset = (y * 128 + x) * 4;
                pixels[offset] = 85;
                pixels[offset + 1] = 192;
                pixels[offset + 2] = 222;
            }
        }
        return new(128, 128, pixels);
    }
    private static unsafe uint Upload(AssetPreviewImage image)
    {
        Span<GpuTexture> created = stackalloc GpuTexture[1];
        GenTextures(created);
        BindTexture(TextureTarget.Texture2D, created[0].Id);
        fixed (byte* p = image.Pixels)
            TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, image.Width, image.Height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, p);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
        return created[0].Id;
    }
    private void Remove(string path)
    {
        if (cache.Remove(path, out var entry) && entry.Texture != 0)
            DeleteTextures([new GpuTexture(entry.Texture)]);
    }
    private void Clear()
    {
        foreach (var entry in cache.Values)
        if (entry.Texture != 0)
            DeleteTextures([new GpuTexture(entry.Texture)]);
        cache.Clear();
    }
    public void Dispose()
    {
        watcher.Dispose();
        Clear();
    }
}
