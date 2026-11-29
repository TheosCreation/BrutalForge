using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Assets;

/// <summary>Resolves shared primitive materials, refreshing saved files and optional unsaved editor previews.</summary>
public sealed class PrimitiveMaterialLibrary
{
    private GameAssetCatalog catalog;
    private (DateTime Time,long Length) catalogStamp;
    private readonly Dictionary<string,((DateTime Time,long Length) Stamp,GameMaterial Material)> materials=new(StringComparer.Ordinal);
    public Func<string,AssetNode?>? PreviewDocument { get; set; }
    public GameAssetCatalog Catalog=>catalog;
    public PrimitiveMaterialLibrary(string root) : this(new GameAssetCatalog(root)) { }
    public PrimitiveMaterialLibrary(GameAssetCatalog assets)
    {
        catalog=assets;catalogStamp=Stamp(GameAssetCatalog.CatalogFilePath(assets.Root));
    }
    private static (DateTime,long) Stamp(string path)
    {
        var file=new FileInfo(AssetDocument.ResolvePath(path));return(file.LastWriteTimeUtc,file.Length);
    }
    public GameMaterial Load(string id)
    {
        var stamp=Stamp(GameAssetCatalog.CatalogFilePath(catalog.Root));
        if(stamp!=catalogStamp) {catalog.ReloadImports();catalogStamp=stamp;materials.Clear();}
        // Texture-only geometry (e.g. CSG roads) names a texture: draw it with a plain Retro material.
        if(catalog.Assets.TryGetValue(id,out var asset)&&asset.Type=="Engine.Texture2D") return new GameMaterial { Shader="Native/Retro",Diffuse=asset.Path };
        var path=catalog.PathFor(id);
        if(PreviewDocument?.Invoke(path) is { } preview) return GameMaterial.Load(catalog,id,preview);
        var fileStamp=Stamp(path);
        if(materials.TryGetValue(id,out var cached)&&cached.Stamp==fileStamp) return cached.Material;
        var result=GameMaterial.Load(catalog,id);materials[id]=(fileStamp,result);return result;
    }
    internal static PrimitiveMaterialLibrary? Find(string path)
    {
        for(var directory=new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!);directory!=null;directory=directory.Parent)
        {
            if(File.Exists(AssetDocument.ResolvePath(GameAssetCatalog.CatalogFilePath(directory.FullName)))) return new(directory.FullName);
        }
        return null;
    }
}
