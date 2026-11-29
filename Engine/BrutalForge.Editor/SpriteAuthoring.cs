using System.Globalization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal static class SpriteAuthoring
{
    internal static AssetNode Create(string texture, int width, int height, float pixelsPerUnit, float2 pivot)
    {
        if (string.IsNullOrWhiteSpace(texture) || width < 1 || height < 1 || !float.IsFinite(pixelsPerUnit) || pixelsPerUnit <= 0
            || !float.IsFinite(pivot.X) || !float.IsFinite(pivot.Y) || pivot.X < 0 || pivot.X > 1 || pivot.Y < 0 || pivot.Y > 1)
            throw new ArgumentException("Choose a texture, positive pixels per unit, and a pivot between 0 and 1.");
        var sprite = new Sprite { Texture = texture, Width = width, Height = height, TextureWidth = width, TextureHeight = height, PixelsPerUnit = pixelsPerUnit, Pivot = pivot };
        return sprite.ToDocument();
    }
}

public sealed partial class EditorApp
{
    private bool openSpriteCreation;
    private string spriteTexture = "", spriteFolder = "";
    private readonly ImInputString spriteName = new(256), spriteTextureSearch = new(256);
    private float spritePixelsPerUnit = 0; // 0 = auto (max texture dimension)
    private float2 spritePivot = new(.5f);

    private static bool IsSpriteTexture(ContentEntry entry) => entry.Type is "Texture" or "Engine.Texture2D";

    private void RequestCreateSprite(ContentEntry? texture = null)
    {
        spriteTexture = texture?.Id ?? texture?.Path ?? "";
        spriteTextureSearch.Clear();
        spriteFolder = texture == null ? contentFolder : Path.GetDirectoryName(texture.PackagePath)?.Replace('\\', '/') ?? "";
        spriteName.SetValue((texture == null ? "New Sprite" : Path.GetFileNameWithoutExtension(texture.Name) + " Sprite").AsSpan());
        spritePixelsPerUnit = 0;
        spritePivot = new(.5f);
        openSpriteCreation = true;
    }

    private void DrawSpriteCreationDialog()
    {
        if (openSpriteCreation)
        {
            ImGui.OpenPopup("Create Sprite"u8);
            openSpriteCreation = false;
        }
        if (!ImGui.BeginPopupModal("Create Sprite"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            return;
        ImGui.TextWrapped("Create a sprite from a texture in the Content Browser. Import an image by dropping it into the Content Browser first."u8);
        ImGui.SetNextItemWidth(320);
        ImGui.InputText("Name"u8, spriteName);
        FieldLabel("Texture");
        if (ImGui.BeginCombo("##sprite-texture"u8, U8.Get(FindContentReference(spriteTexture)?.Name ?? "Choose texture...")))
        {
            ImGui.InputTextWithHint("##sprite-texture-search"u8, "Search textures..."u8, spriteTextureSearch);
            var search = spriteTextureSearch.ToString();
            foreach (var entry in contentEntries.Where(IsSpriteTexture).Where(e => e.Path.Contains(search, StringComparison.OrdinalIgnoreCase)))
            {
                var key = entry.Id ?? entry.Path;
                if (ImGui.Selectable(U8.Get(entry.Path + "##" + key), key == spriteTexture))
                    spriteTexture = key;
            }
            ImGui.EndCombo();
        }
        ImGui.InputFloat("Pixels Per Unit"u8, ref spritePixelsPerUnit);
        ImGui.DragFloat2("Pivot (0-1)"u8, ref spritePivot, .01f, 0, 1);
        ImGui.TextDisabled("Pivot: 0,0 = bottom left; 0.5,0.5 = center."u8);
        ImGui.BeginDisabled(spriteTexture.Length == 0 || spriteName.ToString().Trim().Length == 0);
        if (ImGui.Button("Create"u8))
            Try(() => { CreateSpriteAsset(); ImGui.CloseCurrentPopup(); });
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void CreateSpriteAsset()
    {
        if (ContentAssetDeletionRunning || !contentIndexReady)
            throw new InvalidOperationException("Wait for the Content Browser to finish its current operation.");
        var texture = FindContentReference(spriteTexture) ?? throw new InvalidDataException("Choose a texture asset.");
        if (!IsSpriteTexture(texture))
            throw new InvalidDataException("The sprite source must be a texture asset.");
        var image = TextureImage.Decode(File.ReadAllBytes(ContentFullPath(texture)));
        var textureId = texture.Id ?? Guid.NewGuid().ToString("N");
        var pixelsPerUnit = spritePixelsPerUnit <= 0 ? Math.Max(image.Width, image.Height) : spritePixelsPerUnit;
        if (pixelsPerUnit < 1)
            pixelsPerUnit = 1;
        var sprite = new Sprite { Texture = textureId, Width = image.Width, Height = image.Height, TextureWidth = image.Width, TextureHeight = image.Height, PixelsPerUnit = pixelsPerUnit, Pivot = spritePivot };
        var xml = sprite.ToDocument();
        var directory = Path.GetFullPath(Path.Combine(project.AssetRoot, spriteFolder));
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar);
        if (directory != root && !directory.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Sprite path leaves the project.");
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("The sprite destination folder no longer exists.");
        var name = SafeCustomAssetName(spriteName.ToString());
        var path = Path.Combine(directory, name + ".sprite.json");
        var suffix = 1;
        while (File.Exists(path) || Directory.Exists(path))
            path = Path.Combine(directory, name + " " + (suffix++) + ".sprite.json");
        var id = Guid.NewGuid().ToString("N");
        xml.SetProperty("id", id);
        var catalogPath = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        if (catalog.Name != "assets" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("Unsupported asset catalog format.");
        if (texture.Id == null)
            catalog.Add(new AssetNode("asset", new AssetProperty("id", textureId), new AssetProperty("name", Path.GetFileNameWithoutExtension(texture.Name)), new AssetProperty("type", "Engine.Texture2D"), new AssetProperty("path", texture.PackagePath)));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", Path.GetFileName(path)[..^12]), new AssetProperty("type", "Engine.Sprite"), new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        FlushContentAsset();
        SaveContentXml(path, xml);
        try
        {
            SaveContentXml(catalogPath, catalog);
        }
        catch { File.Delete(path); throw; }
        RefreshContentIndex();
        referenceNamesLoaded = false;
        contentThumbnails?.Refresh(viewport as BrutalForge.Editor.Contracts.IAssetPreviewSource);
        pendingContentReveal = id;
        status = "Created sprite: " + Path.GetFileName(path);
    }
}

public sealed partial class EditorApp
{
    private bool spriteEditorOpen;
    private bool spriteEditorRestoreAttempted;
    private string? spriteEditorPath;
    private AssetNode? spriteEditorXml;
    private bool spriteEditorDirty;
    private readonly ContentTexturePreview spriteEditorPreview = new();

    private void OpenSpriteEditor(string path)
    {
        RequireWritable(path);
        if (spriteEditorDirty)
            SaveSpriteEditor();
        FlushContentAsset();
        var fullPath = Path.GetFullPath(path);
        var xml = GameProject.ReadDocument(fullPath);
        if (xml.Name != "sprite" && xml.Name != "data")
            throw new InvalidDataException("The selected asset is not a sprite.");
        if (xml.Name == "data" && (string?)xml.Property("type") != "BrutalForge.Runtime.Assets.Sprite")
            throw new InvalidDataException("The selected asset is not a sprite.");
        spriteEditorPath = fullPath;
        spriteEditorXml = xml;
        spriteEditorDirty = false;
        spriteEditorOpen = true;
        buffers.Clear();
    }

    private void SaveSpriteEditor()
    {
        if (spriteEditorXml == null || spriteEditorPath == null || !spriteEditorDirty)
            return;
        BrutalForge.Runtime.Documents.AssetDocument.Save(spriteEditorPath, spriteEditorXml);
        spriteEditorDirty = false;
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        RefreshContentIndex();
    }

    private void DrawSpriteEditor()
    {
        if (!spriteEditorOpen)
            spriteEditorRestoreAttempted = false;
        else if (!spriteEditorRestoreAttempted && spriteEditorXml == null && spriteEditorPath is { } path)
        {
            spriteEditorRestoreAttempted = true;
            Try(() => OpenSpriteEditor(path));
        }
        if (!spriteEditorOpen)
            return;
        ImGui.SetNextWindowSize(new float2(900, 650), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Sprite Editor"u8, ref spriteEditorOpen))
        {
            ImGui.End();
            if (!spriteEditorOpen && spriteEditorDirty)
                Try(SaveSpriteEditor);
            return;
        }
        if (spriteEditorXml == null)
        {
            ImGui.TextDisabled("No sprite loaded"u8);
            ImGui.End();
            return;
        }
        var node = spriteEditorXml;
        if (ImGui.Button(U8.Get(spriteEditorDirty ? "Save *" : "Save")))
            Try(SaveSpriteEditor);
        ImGui.SameLine();
        if (ImGui.Button("Revert"u8))
            Try(() => { if (spriteEditorPath != null) { spriteEditorXml = GameProject.ReadDocument(spriteEditorPath); spriteEditorDirty = false; buffers.Clear(); } });
        ImGui.Separator();
        var textureId = (string?)node.Property("texture") ?? (GetSpriteProperty(node, "Texture")?.Value.Trim('"') ?? "");
        string? texturePath = null;
        if (FindContentReference(textureId) is { } texEntry)
            texturePath = ContentFullPath(texEntry);
        if (texturePath != null && File.Exists(texturePath))
        {
            var avail = ImGui.GetContentRegionAvail().X;
            DrawSpritePreviewWithSlices(texturePath, avail, node);
        }
        ImGui.Separator();
        DrawSpriteBorderFields(node);
        ImGui.End();
        if (!spriteEditorOpen && spriteEditorDirty)
            Try(SaveSpriteEditor);
    }

    private void DrawSpritePreviewWithSlices(string imagePath, float available, AssetNode node)
    {
        spriteEditorPreview.LoadInternal(imagePath);
        var tex = spriteEditorPreview.Texture;
        var width = spriteEditorPreview.Width;
        var height = spriteEditorPreview.Height;
        if (width == 0 || height == 0)
        {
            spriteEditorPreview.Draw(imagePath, available);
            return;
        }
        ImGui.Text(BrutalForge.Runtime.Text.U8.Get($"{width} × {height}"));
        var scale = Math.Min(Math.Max(1, available) / width, 520f / height);
        var size = new float2(width * scale, height * scale);
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        for (var y = 0f; y < size.Y; y += 12)
        for (var x = 0f; x < size.X; x += 12)
            draw.AddRectFilled(origin + new float2(x, y), origin + new float2(Math.Min(size.X, x + 12), Math.Min(size.Y, y + 12)), ((int)(x / 12) + (int)(y / 12)) % 2 == 0 ? new ImColor8(65, 65, 65) : new ImColor8(95, 95, 95));
        if (tex.Id != 0)
            draw.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)tex.Id) }, origin, origin + size);
        var l = GetInt((GetSpriteProperty(node, "BorderLeft")?.Value.Trim('"')), 0);
        var r = GetInt((GetSpriteProperty(node, "BorderRight")?.Value.Trim('"')), 0);
        var t = GetInt((GetSpriteProperty(node, "BorderTop")?.Value.Trim('"')), 0);
        var b = GetInt((GetSpriteProperty(node, "BorderBottom")?.Value.Trim('"')), 0);
        var green = new ImColor8(0, 255, 0);
        if (l > 0)
            draw.AddLine(origin + new float2(l * scale, 0), origin + new float2(l * scale, size.Y), green, 1);
        if (r > 0)
            draw.AddLine(origin + new float2(size.X - r * scale, 0), origin + new float2(size.X - r * scale, size.Y), green, 1);
        if (t > 0)
            draw.AddLine(origin + new float2(0, t * scale), origin + new float2(size.X, t * scale), green, 1);
        if (b > 0)
            draw.AddLine(origin + new float2(0, size.Y - b * scale), origin + new float2(size.X, size.Y - b * scale), green, 1);
        ImGui.Dummy(size);
    }

    private AssetNode? GetSpriteProperty(AssetNode node, string name) => node.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);

    private void DrawSpriteBorderFields(AssetNode node)
    {
        ImGui.Text("Border (9-Slice)"u8);
        var lp = GetSpriteProperty(node, "BorderLeft");
        var l = GetInt(lp?.Value.Trim('"'), 0);
        var rp = GetSpriteProperty(node, "BorderRight");
        var r = GetInt(rp?.Value.Trim('"'), 0);
        var tp = GetSpriteProperty(node, "BorderTop");
        var t = GetInt(tp?.Value.Trim('"'), 0);
        var bp = GetSpriteProperty(node, "BorderBottom");
        var b = GetInt(bp?.Value.Trim('"'), 0);
        if (ImGui.DragInt("Left"u8, ref l, 1, 0, 10000))
            SetSpriteBorder(node, "BorderLeft", l);
        if (ImGui.DragInt("Right"u8, ref r, 1, 0, 10000))
            SetSpriteBorder(node, "BorderRight", r);
        if (ImGui.DragInt("Top"u8, ref t, 1, 0, 10000))
            SetSpriteBorder(node, "BorderTop", t);
        if (ImGui.DragInt("Bottom"u8, ref b, 1, 0, 10000))
            SetSpriteBorder(node, "BorderBottom", b);
    }

    private static int GetInt(string? s, int def) => int.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : def;

    private void SetSpriteBorder(AssetNode node, string name, int value)
    {
        var prop = GetSpriteProperty(node, name);
        if (prop == null)
        {
            prop = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "json"), new AssetProperty("memberType", "int"), new AssetProperty("authoring", "json"));
            node.Add(prop);
        }
        prop.Value = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        spriteEditorDirty = true;
    }
}
