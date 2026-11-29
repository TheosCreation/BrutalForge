using Brutal.NativeFileDialogApi;

namespace BrutalForge.Editor;

internal sealed class AssetDialogs : IDisposable
{
    public AssetDialogs() => NativeFileDialog.Initialize();

    public string? PickFile(string current, bool texture)
    {
        var folder = Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? "";
        var path = NativeFileDialog.OpenDialog(new FileDialogInfo
        {
            DefaultPath = Directory.Exists(folder) ? folder : "",
            FilterList = [new FilterItem
            {
                Name = texture ? "Texture image" : "Scene / UI layout",
                Spec = texture ? "png,jpg,jpeg,tga,bmp,dds" : "json,xml"
            }]
        }, out var result);
        return Selected(path, result);
    }

    public string? PickFolder(string current)
    {
        var path = NativeFileDialog.OpenDialog(new FolderDialogInfo
        {
            DefaultPath = Directory.Exists(current) ? current : ""
        }, out var result);
        return Selected(path, result);
    }
    public string? PickModel(string current)
    {
        var folder = Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? "";
        var path = NativeFileDialog.OpenDialog(new FileDialogInfo
        {
            DefaultPath = Directory.Exists(folder) ? folder : "",
            FilterList = [new FilterItem { Name = "3D model (Assimp)", Spec = "fbx,gltf,glb,obj,dae,3ds,ply,stl" }]
        }, out var result);
        return Selected(path, result);
    }

    public string? PickFont(string current)
    {
        var folder = Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? "";
        var path = NativeFileDialog.OpenDialog(new FileDialogInfo
        {
            DefaultPath = Directory.Exists(folder) ? folder : "",
            FilterList = [new FilterItem { Name = "Font file", Spec = "ttf,otf" }]
        }, out var result);
        return Selected(path, result);
    }

    public string? PickCustomAssetFile(string current, string displayName, IReadOnlyCollection<string> extensions)
    {
        var folder = Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? "";
        var spec = string.Join(',', extensions.Select(extension => extension.TrimStart('.')));
        var path = NativeFileDialog.OpenDialog(new FileDialogInfo
        {
            DefaultPath = Directory.Exists(folder) ? folder : "",
            FilterList = [new FilterItem { Name = displayName, Spec = spec }]
        }, out var result);
        return Selected(path, result);
    }

    private static string? Selected(string path, NativeFileDialog.Result result) => result switch
    {
        NativeFileDialog.Result.Okay => path,
        NativeFileDialog.Result.Cancel => null,
        _ => throw new IOException("The native file picker could not open. You can still enter the path directly.")
    };

    public void Dispose() => NativeFileDialog.Shutdown();
}
