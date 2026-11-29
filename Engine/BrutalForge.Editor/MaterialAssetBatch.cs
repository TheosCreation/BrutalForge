using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Editor;

/// <summary>Edits selected material documents together while preserving each material's unrelated properties.</summary>
internal sealed class MaterialAssetBatch
{
    internal ContentDocument[] Documents { get; private set; }
    private readonly string primaryPath;
    private readonly Stack<AssetNode[]> undo=[],redo=[];
    private bool gesture;
    internal ContentDocument Primary=>Documents.Single(d=>d.Path==primaryPath);
    internal bool Dirty=>Documents.Any(d=>d.Dirty);
    internal DateTime ChangedAt=>Documents.Max(d=>d.ChangedAt);
    internal MaterialAssetBatch(IEnumerable<ContentDocument> documents,ContentDocument primary)
    {
        Documents=documents.DistinctBy(d=>d.Path,StringComparer.OrdinalIgnoreCase).ToArray();primaryPath=primary.Path;
        if(Documents.Any(d=>d.Root.Name!="material" || !AssetDocument.IsSource(d.Path)) || !Documents.Contains(primary)) throw new InvalidDataException("Batch editing requires material assets.");
    }
    internal ContentDocument? Find(string path)=>Documents.FirstOrDefault(d=>string.Equals(d.Path,path,StringComparison.OrdinalIgnoreCase));
    internal bool Mixed(string field)
    {
        if(field.StartsWith('@')) return Documents.Select(d=>(string?)d.Root.Property(field[1..])).Distinct(StringComparer.Ordinal).Skip(1).Any();
        object? Effective(ContentDocument document)
        {
            var settings=VertexOcclusionSettings.Read(document.Root);
            return field switch {"_AOStyle"=>settings.Style,"_AOStrength"=>settings.Strength,"_AORadius"=>settings.Radius,"_AOCellSize"=>settings.CellSize,
                "_AOContrast"=>settings.Contrast,"_AOLevels"=>settings.Levels,"_AOTint"=>settings.Tint,_=>null};
        }
        if(field.StartsWith("_AO",StringComparison.Ordinal)) return Documents.Select(Effective).Distinct().Skip(1).Any();
        var first=Property(Primary.Root,field);
        return Documents.Any(d=>Property(d.Root,field) is { } other ? first==null || !AssetNode.DeepEquals(first,other) : first!=null);
    }
    internal void Change(Action edit,bool dragging,string? forceField=null,Action<AssetNode>? afterPatch=null)
    {
        var before=Documents.Select(d=>new AssetNode(d.Root)).ToArray();
        var previous=new AssetNode(Primary.Root);
        try
        {
            edit();
            foreach(var document in Documents.Where(d=>d!=Primary))
            {
                Patch(previous,Primary.Root,document.Root,true);
                if(forceField is { } field && AssetNode.DeepEquals(previous,Primary.Root))
                {
                    if(field.StartsWith('@')) document.Root.SetProperty(field[1..],(string?)Primary.Root.Property(field[1..]));
                    else if(Property(Primary.Root,field) is { } value)
                    {
                        var target=Property(document.Root,field);
                        if(target==null) document.Root.Add(new AssetNode(value));
                        else {target.Value=value.Value;if(value.Property("ref") is { } reference) target.SetProperty("ref",reference.Value);}
                    }
                }
            }
            foreach(var document in Documents) afterPatch?.Invoke(document.Root);
        }
        catch {for(var i=0;i<Documents.Length;i++) Documents[i].RestoreBatchSnapshot(before[i]);throw;}
        var changed=Documents.Select((document,index)=>!AssetNode.DeepEquals(before[index],document.Root)).ToArray();
        if(!changed.Any(c=>c)) return;
        if(!dragging || !gesture) {undo.Push(before);redo.Clear();}
        gesture=dragging;
        for(var i=0;i<Documents.Length;i++) if(changed[i]) Documents[i].MarkBatchChanged();
    }
    internal void EndGesture()=>gesture=false;
    internal void Undo(bool reverse=false)
    {
        var source=reverse?redo:undo;var destination=reverse?undo:redo;
        if(!source.TryPop(out var state)) return;
        destination.Push(Documents.Select(d=>new AssetNode(d.Root)).ToArray());
        for(var i=0;i<Documents.Length;i++) Documents[i].RestoreBatchSnapshot(state[i]);
        gesture=false;
    }
    internal void Save()
    {
        foreach(var document in Documents.Where(d=>d.Dirty)) {document.ValidateMaterialProperties();document.EnsureUnchangedOnDisk();}
        foreach(var document in Documents) document.Save();
    }
    internal void Reload()
    {
        Documents=Documents.Select(d=>new ContentDocument(d.Path)).ToArray();undo.Clear();redo.Clear();gesture=false;
    }
    internal void RefreshClean()
    {
        if(!Documents.Any(d=>!d.Dirty&&d.ChangedOnDisk)) return;
        Documents=Documents.Select(d=>!d.Dirty&&d.ChangedOnDisk?new ContentDocument(d.Path):d).ToArray();undo.Clear();redo.Clear();gesture=false;
    }
    private static AssetNode? Property(AssetNode material,string name)=>material.Children("property").FirstOrDefault(p=>(string?)p.Property("name")==name);
    private static string Key(AssetNode child,int index)=>child.Name+":"+((string?)child.Property("name")??index.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static void Patch(AssetNode before,AssetNode after,AssetNode target,bool root=false)
    {
        foreach(var property in after.Properties())
            if(!(root && property.Name is "name" or "id") && (string?)before.Property(property.Name)!=property.Value) target.SetProperty(property.Name,property.Value);
        foreach(var property in before.Properties())
            if(!(root && property.Name is "name" or "id") && after.Property(property.Name)==null) target.Property(property.Name)?.Remove();
        if(!before.HasChildren && !after.HasChildren && before.Value!=after.Value) target.Value=after.Value;
        var old=before.Children().Select((node,index)=>(Key:Key(node,index),Node:node)).ToDictionary(x=>x.Key,x=>x.Node);
        var current=after.Children().Select((node,index)=>(Key:Key(node,index),Node:node)).ToDictionary(x=>x.Key,x=>x.Node);
        var targets=target.Children().Select((node,index)=>(Key:Key(node,index),Node:node)).ToDictionary(x=>x.Key,x=>x.Node);
        foreach(var (key,node) in current)
        {
            if(old.TryGetValue(key,out var prior) && AssetNode.DeepEquals(prior,node)) continue;
            if(!targets.TryGetValue(key,out var existing)) target.Add(new AssetNode(node));
            else Patch(old.GetValueOrDefault(key)??new AssetNode(node.Name),node,existing);
        }
        foreach(var key in old.Keys.Except(current.Keys)) if(targets.TryGetValue(key,out var deleted)) deleted.Remove();
    }
}
