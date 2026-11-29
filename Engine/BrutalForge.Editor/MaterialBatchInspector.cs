using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void ConfigureMaterialBatch()
    {
        materialBatch=null;materialEditField=null;
        if(contentAssetSelection.Count<2 || contentDocument?.Root.Name!="material") return;
        var entries=contentEntries.Where(e=>contentAssetSelection.Contains(e.Id??e.Path)).ToArray();
        if(entries.Length!=contentAssetSelection.Count || entries.Any(e=>e.Type!="Engine.Material")) return;
        if(entries.Any(entry=>!AssetDocument.IsSource(ContentFullPath(entry)))) {contentReadError="Batch editing requires material source files.";return;}
        try
        {
            var primary=contentDocument;
            materialBatch=new(entries.Select(entry=>string.Equals(ContentFullPath(entry),primary.Path,StringComparison.OrdinalIgnoreCase)?primary:new ContentDocument(ContentFullPath(entry))),primary);
        }
        catch(Exception error) when(error is IOException or InvalidDataException or System.Text.Json.JsonException)
        {contentReadError=error.Message;}
    }
    private string BatchMaterialField(string label)
    {
        var key=label switch
        {
            "Shader"=>"@shader","Style"=>"_AOStyle","Strength"=>"_AOStrength","Reach"=>"_AORadius","Cell Size"=>"_AOCellSize",
            "Contrast"=>"_AOContrast","Brightness Steps"=>"_AOLevels","Shadow Tint"=>"_AOTint",_=>label
        };
        if(materialBatch is { } batch && !key.StartsWith('@'))
            key=(string?)batch.Primary.Root.Children("property").FirstOrDefault(p=>FieldName((string?)p.Property("name")??"")==FieldName(key))?.Property("name")??key;
        materialEditField=key.StartsWith("_AO",StringComparison.Ordinal) || key.StartsWith('@') || materialBatch?.Primary.Root.Children("property").Any(p=>(string?)p.Property("name")==key)==true ? key : null;
        return materialBatch?.Mixed(key)==true?label+" (mixed)":label;
    }
}
