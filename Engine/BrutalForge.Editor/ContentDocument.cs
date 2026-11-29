using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Editor;

internal sealed class ContentDocument
{
    public string Path
    {
        get;
    }
    public AssetNode Root
    {
        get; private set;
    }
    public bool Dirty
    {
        get; private set;
    }
    public int Revision
    {
        get; private set;
    }
    public DateTime ChangedAt
    {
        get; private set;
    }
    private readonly Stack<AssetNode> undo = [], redo = [];
    private bool gesture;
    private DateTime diskWrite;
    private readonly HashSet<string> initialMaterialProperties;
    public ContentDocument(string path)
    {
        Path = BrutalForge.Runtime.Documents.AssetDocument.ResolvePath(path);
        Root = GameProject.ReadDocument(Path);
        initialMaterialProperties=Root.Name=="material"?Root.Children("property").Select(p=>(string?)p.Property("name")).OfType<string>().ToHashSet(StringComparer.Ordinal):[];
        diskWrite = File.GetLastWriteTimeUtc(Path);
    }
    /// <summary>Lets a save drop properties a shader layout upgrade removed on purpose; any other loss still blocks it.</summary>
    internal void AcceptRemovedMaterialProperties(IEnumerable<string> names) => initialMaterialProperties.ExceptWith(names);
    public void Change(Action edit, bool dragging = false)
    {
        if (!dragging || !gesture)
        {
            undo.Push(new(Root));
            redo.Clear();
        }
        gesture = dragging;
        edit();
        Dirty = true;
        Revision++;
        ChangedAt = DateTime.UtcNow;
    }
    internal void ValidateMaterialProperties()
    {
        if(Root.Name!="material") return;
        var current=Root.Children("property").Select(p=>(string?)p.Property("name")).ToHashSet(StringComparer.Ordinal);
        if(initialMaterialProperties.Any(name=>!current.Contains(name)))
            throw new InvalidDataException("Material properties were removed unexpectedly. Revert this material before saving: "+Path);
    }
    internal bool ChangedOnDisk=>File.GetLastWriteTimeUtc(Path)!=diskWrite;
    internal void EnsureUnchangedOnDisk()
    {
        if(ChangedOnDisk) throw new IOException("This asset changed outside the editor. Revert it before saving: "+Path);
    }
    internal void MarkBatchChanged() {Dirty=true;Revision++;ChangedAt=DateTime.UtcNow;}
    internal void RestoreBatchSnapshot(AssetNode snapshot) {Root=new(snapshot);MarkBatchChanged();gesture=false;}
    public void EndGesture() => gesture = false;
    public void Undo()
    {
        if (!undo.TryPop(out var value))
            return;
        redo.Push(new(Root));
        Root = value;
        Dirty = true;
        Revision++;
        ChangedAt = DateTime.UtcNow;
        gesture = false;
    }
    public void Redo()
    {
        if (!redo.TryPop(out var value))
            return;
        undo.Push(new(Root));
        Root = value;
        Dirty = true;
        Revision++;
        ChangedAt = DateTime.UtcNow;
        gesture = false;
    }
    public void AcceptExternalChange() => diskWrite = File.GetLastWriteTimeUtc(Path);
    public void Save()
    {
        if (!Dirty)
            return;
        ValidateMaterialProperties();
        var stateAsset = BrutalForge.Runtime.StateMachines.StateMachineAsset.IsState(Root) || ((string?)Root.Property("type"))?.EndsWith("ConditionSO", StringComparison.Ordinal) == true;
        if ((Root.Name is "prefab" or "material" || stateAsset || BrutalForge.Runtime.StateMachines.CodeStateControllerAsset.IsAsset(Root)) && File.GetLastWriteTimeUtc(Path) != diskWrite)
            throw new IOException("This asset changed in another window. Revert it to reload its current contents before editing.");
        if (Root.Name == "prefab")
            BrutalForge.Runtime.Scenes.PrefabRendering.Synchronize(Root);
        BrutalForge.Runtime.Documents.AssetDocument.Save(Path, Root);
        diskWrite = File.GetLastWriteTimeUtc(Path);
        Dirty = false;
    }
}
