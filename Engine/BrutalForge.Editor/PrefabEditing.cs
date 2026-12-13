using System.Diagnostics;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool prefabMode;
    private bool IsPrefabRoot(AssetNode node) => prefabMode && node.Name == "entity" && node.Parent == document.Scene.Root;
    private void PrefabRootNameInspector(AssetNode node)
    {
        EnsureContentIndex();
        if (!buffers.TryGetValue("prefab-root-name", out var buffer))
        {
            buffer = new(1024);
            buffer.SetValue(HierarchyName(node).AsSpan());
            buffers["prefab-root-name"] = buffer;
        }
        FieldLabel("Name", contentIndexReady ? InspectorFieldCopy.ValueField("name", "string", HierarchyName(node)) : null,
            paste: copy => Try(() => RenameHierarchyObject(node, copy.Data.Value)));
        ImGui.BeginDisabled(!contentIndexReady);
        if (ImGui.InputText("##prefab-root-name"u8, buffer, ImGuiInputTextFlags.EnterReturnsTrue) || ImGui.IsItemDeactivatedAfterEdit())
            Try(() => RenameHierarchyObject(node, buffer.ToString()));
        ImGui.EndDisabled();
    }
    private void RenameHierarchyObject(AssetNode node, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == HierarchyName(node))
            return;
        if (!IsPrefabRoot(node))
        {
            Change(() => node.SetProperty("name", name));
            return;
        }
        EnsureContentIndex();
        if (!contentIndexReady)
            throw new InvalidOperationException("Prefab renaming is available when asset indexing finishes.");
        var entry = contentEntries.FirstOrDefault(e => string.Equals(Path.GetFullPath(ContentFullPath(e)), Path.GetFullPath(document.Path), StringComparison.OrdinalIgnoreCase))
            ?? new ContentEntry(document.Path, HierarchyName(node), "Prefab", null, "", Path.GetRelativePath(project.AssetRoot, document.Path).Replace('\\', '/'));
        if (document.Dirty)
            document.Save();
        RenameContentAsset(entry, name);
        document.Change(() => { node.SetProperty("name", name); document.Scene.Root.SetProperty("name", name); });
        document.Save();
        buffers.Remove("prefab-root-name");
        if (window != null)
            window.Title = "BrutalForge Prefab | " + name;
        status = "Renamed prefab to " + name + ".";
    }
    private readonly Dictionary<string, Process> prefabWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ContentEntry> prefabAssetsBySourceId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ContentEntry> prefabAssetsByGuid = new(StringComparer.Ordinal);
    private readonly HashSet<string> prefabSourceIdsScanned = new(StringComparer.Ordinal);
    private sealed record PrefabOverride(string Property, string Value, Action Revert);
    private readonly Dictionary<string, (DateTime Stamp, AssetNode Xml)> prefabSourceDocuments = new(StringComparer.OrdinalIgnoreCase);
    private string? prefabOverridePath, prefabOverrideSelection, prefabOverrideSource;
    private DateTime prefabOverrideStamp;
    private int prefabOverrideRevision = -1;
    private IReadOnlyList<PrefabOverride> prefabOverrideCache = [];

    private static bool IsPrefabAsset(ContentEntry asset) => asset.Type == "Engine.GameObject"
        || asset.PackagePath.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) || asset.PackagePath.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) || asset.Type == "Prefab";

    private ContentEntry? FindPrefabAsset(string sourceReference)
    {
        if (!contentIndexReady)
            return null;
        if (prefabAssetsBySourceId.TryGetValue(sourceReference, out var cached))
            return cached;
        var guid = GlobalGuid(sourceReference);
        if (guid != null && prefabAssetsByGuid.TryGetValue(guid, out cached))
        {
            prefabAssetsBySourceId[sourceReference] = cached;
            return cached;
        }
        ContentEntry Remember(ContentEntry asset)
        {
            prefabAssetsBySourceId[sourceReference] = asset;
            if (guid != null)
                prefabAssetsByGuid[guid] = asset;
            return asset;
        }
        var entry = FindContentReference(sourceReference);
        if (entry?.Source.Length > 0)
        {
            var prefabName = Path.GetFileNameWithoutExtension(entry.Source);
            var result = contentEntries.FirstOrDefault(candidate => candidate.Source.Equals(entry.Source, StringComparison.OrdinalIgnoreCase)
                && candidate.Type == "Engine.GameObject" && candidate.Name.Equals(prefabName, StringComparison.OrdinalIgnoreCase)) ?? entry;
            return Remember(result);
        }
        if (entry != null)
            return Remember(entry);
        if (prefabSourceIdsScanned.Contains(sourceReference))
            return null;
        foreach (var candidate in contentEntries.Where(IsPrefabAsset))
        {
            var path = ContentFullPath(candidate);
            if (!File.Exists(path))
                continue;
            var source = LoadPrefabSource(path);
            foreach (var entity in source.DescendantsAndSelf("entity"))
            {
                if ((string?)entity.Property("id") != sourceReference)
                    continue;
                return Remember(candidate);
            }
        }
        prefabSourceIdsScanned.Add(sourceReference);
        return null;
    }
    private void OpenPrefabSource(string sourceReference)
    {
        var asset = FindPrefabAsset(sourceReference) ?? throw new FileNotFoundException("The source prefab asset could not be found.");
        OpenPrefab(ContentFullPath(asset));
    }
    private AssetNode InstantiatePrefabAsset(ContentEntry asset, AssetNode? parent, float3? scenePosition = null)
    {
        if (!prefabMode && embeddedOptions?.PlacePrefab is { } placement && asset.Id != null)
        {
            embeddedAssets = GameAssetCatalog.ForProject(project);
            AssetNode added = null!;
            document.Change(() => added = placement(document.Scene, embeddedAssets!, asset.Id, parent, scenePosition));
            Select(added); Rebuild(added); viewportDirty = true; lastEdit = DateTime.UtcNow; return added;
        }
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before placing a prefab.");
        if (play != null)
            throw new InvalidOperationException("Prefabs can only be placed while editing.");
        FlushContentAsset();
        if (!IsPrefabAsset(asset))
            throw new InvalidOperationException("Only prefab assets can be placed in a scene.");
        var path = ContentFullPath(asset);
        if (prefabMode && string.Equals(path, document.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A prefab cannot contain an instance of itself.");
        if (prefabMode && parent == null)
            parent = document.Scene.Root.Children("entity").FirstOrDefault();
        var prefab = SceneDocument.Load(path);
        if (prefab.Root.Name != "prefab")
            throw new InvalidDataException("The selected asset is not a prefab.");
        var sourceRoot = prefab.Root.Children("entity").FirstOrDefault() ?? throw new InvalidDataException("The prefab has no root object.");
        var instance = SceneObjects.ClonePrefab(sourceRoot);
        ApplyModelMaterialRemaps(instance, GameAssetCatalog.ForProject(project));
        if (scenePosition is { } position && instance.Child("transform") is { } rootTransform)
        {
            // The preview uses native coordinates; imported prefab transforms retain authored Z.
            if ((bool?)rootTransform.Property("native") != true)
                position.Z = -position.Z;
            if (parent != null)
            {
                if (!float4x4.Invert(SceneDocument.World(parent), out float4x4 inverse))
                    throw new InvalidOperationException("The prefab root transform cannot be inverted for scene placement.");
                position = float3.Transform(position, inverse);
            }
            rootTransform.SetProperty("position", SceneDocument.Text(position));
        }
        document.Change(() =>
        {
            (parent ?? document.Scene.Root).Add(instance);
            PrefabRendering.Synchronize(instance);
            Rebuild(instance);
            Select(instance);
        });
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        return instance;
    }
    private void RepairPrefabInstanceTransforms()
    {
        if (document.Scene.Root.Name != "level")
            return;
        var invalid = document.Scene.Root.Descendants("entity").Where(entity => entity.Property("prefabSource") != null
            && entity.Child("transform") is { } transform && transform.Property("world") == null
            && (bool?)transform.Property("native") != true).ToHashSet();
        var roots = invalid.Where(entity => !entity.Ancestors("entity").Any(invalid.Contains)).ToArray();
        if (roots.Length == 0)
            return;
        document.Change(() =>
        {
            foreach (var root in roots)
            {
                foreach (var transform in root.DescendantsAndSelf("entity").Select(entity => entity.Child("transform")).Where(transform => transform?.Property("world") == null))
                    transform!.SetProperty("native", true);
                PrefabRendering.Synchronize(root);
                Rebuild(root);
            }
        });
    }
    private AssetNode LoadPrefabSource(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (prefabSourceDocuments.TryGetValue(path, out var cached) && cached.Stamp == stamp)
            return cached.Xml;
        var scene = SceneDocument.Load(path);
        if (scene.Root.Name != "prefab")
            throw new InvalidDataException("The source asset is not a prefab.");
        prefabSourceDocuments[path] = (stamp, scene.Root);
        return scene.Root;
    }
    private IReadOnlyList<PrefabOverride> GetPrefabOverrides(AssetNode instance, string sourceReference, ContentEntry asset)
    {
        var path = ContentFullPath(asset);
        var stamp = File.GetLastWriteTimeUtc(path);
        var selection = (string?)instance.Property("id") ?? "";
        if (path == prefabOverridePath && selection == prefabOverrideSelection && sourceReference == prefabOverrideSource && stamp == prefabOverrideStamp && document.Revision == prefabOverrideRevision)
            return prefabOverrideCache;
        var sourceRoot = LoadPrefabSource(path);
        var sourceEntity = sourceRoot.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == sourceReference)
            ?? throw new InvalidDataException("The selected object is not present in its source prefab.");
        // The source copy gets the schema sync on every component; give the instance's parts the same (non-authored) sync,
        // not only the selected object's, or each schema field of a child reads as removed and re-added.
        foreach (var component in instance.Descendants("component").ToArray())
            SynchronizeAuthoredFields(component);
        prefabOverrideCache = CollectPrefabOverrides(instance, NormalizedPrefabSource(sourceEntity));
        prefabOverridePath = path;
        prefabOverrideSelection = selection;
        prefabOverrideSource = sourceReference;
        prefabOverrideStamp = stamp;
        prefabOverrideRevision = document.Revision;
        return prefabOverrideCache;
    }
    // Marks fields the schema sync added to the comparison copy of a prefab source; they are not authored data.
    private const string PrefabTemplateFieldMarker = "prefabTemplateField";
    /// <summary>
    /// Selecting an object makes the inspector add schema fields and metadata to its components (SynchronizeAuthoredFields).
    /// The prefab file never gets that pass, so compare against a copy that has had the same sync.
    /// </summary>
    private AssetNode NormalizedPrefabSource(AssetNode sourceEntity)
    {
        var copy = new AssetNode(sourceEntity);
        foreach (var component in copy.DescendantsAndSelf("component").ToArray())
        {
            if (AuthoredFieldTemplate((string?)component.Property("type")) is not { } template)
                continue;
            var missing = ComponentValueSchema.MissingFields(component, template);
            ComponentValueSchema.RefreshMetadata(component, template);
            ComponentValueSchema.MarkRemovedFieldsHidden(component, template);
            foreach (var field in missing)
                field.SetProperty(PrefabTemplateFieldMarker, true);
            component.Add(missing);
        }
        return copy;
    }
    private static IReadOnlyList<PrefabOverride> CollectPrefabOverrides(AssetNode instance, AssetNode sourceEntity)
    {
        var results = new List<PrefabOverride>();
        var mappedEntities = MapPrefabEntities(instance, sourceEntity);
        var instanceToSourceIds = BuildInstanceSourceIdMap(mappedEntities);
        var sourceToInstanceIds = ReversePrefabIdMap(instanceToSourceIds);
        var instanceGuid = GlobalGuid((string?)instance.Property("id"));
        var sourceGuid = GlobalGuid((string?)sourceEntity.Property("id"));
        foreach (var (current, source) in mappedEntities)
            ComparePrefabElement(current, source, HierarchyName(current), results, instanceGuid, sourceGuid, instanceToSourceIds, sourceToInstanceIds, current == instance);
        var mappedInstances = mappedEntities.Keys.ToHashSet();
        foreach (var added in instance.Descendants("entity").Where(entity => !mappedInstances.Contains(entity)
                     && entity.Parent?.Name == "entity" && mappedInstances.Contains(entity.Parent)).ToArray())
            results.Add(new(HierarchyName(added) + " was added", "Added", added.Remove));
        var mappedSources = mappedEntities.Values.ToHashSet();
        foreach (var removed in sourceEntity.DescendantsAndSelf("entity"))
        {
            if (mappedSources.Contains(removed))
                continue;
            var parent = removed.Parent?.Name == "entity" ? removed.Parent : null;
            if (parent != null && !mappedSources.Contains(parent))
                continue;
            var currentParent = parent == null ? instance.Parent : mappedEntities.FirstOrDefault(pair => pair.Value == parent).Key;
            if (currentParent != null)
                results.Add(new(HierarchyName(removed) + " was removed", "Removed", () => currentParent.Add(ClonePrefabNode(removed, sourceToInstanceIds))));
        }
        return results;
    }
    private static Dictionary<AssetNode, AssetNode> MapPrefabEntities(AssetNode instance, AssetNode sourceEntity)
    {
        var allowed = sourceEntity.DescendantsAndSelf("entity").ToHashSet();
        var sourceById = allowed.Where(e => e.Property("id") != null).ToDictionary(e => (string)e.Property("id")!, StringComparer.Ordinal);
        var sourceByLink = allowed.Where(e => e.Property("prefabSource") != null).GroupBy(e => (string)e.Property("prefabSource")!)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var sourceByFileId = allowed.Where(e => GlobalFileId((string?)e.Property("id")) != null)
            .GroupBy(e => GlobalFileId((string?)e.Property("id"))!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var candidates = new List<(AssetNode Current, AssetNode Source)>();
        foreach (var current in instance.DescendantsAndSelf("entity"))
        {
            AssetNode? source = null;
            if ((string?)current.Property("prefabSource") is { } reference)
            {
                sourceById.TryGetValue(reference, out source);
                if (source == null)
                    sourceByLink.TryGetValue(reference, out source);
            }
            if (source == null && GlobalFileId((string?)current.Property("id")) is { } fileId)
                sourceByFileId.TryGetValue(fileId, out source);
            if (source != null)
                candidates.Add((current, source));
        }
        var mapped = new Dictionary<AssetNode, AssetNode>();
        foreach (var group in candidates.GroupBy(candidate => candidate.Source))
        {
            var match = group.OrderByDescending(candidate => (string?)candidate.Current.Property("name") == (string?)candidate.Source.Property("name"))
                .ThenBy(candidate => candidate.Current.Ancestors("entity").Count()).First();
            mapped[match.Current] = match.Source;
        }
        return mapped;
    }
    private static Dictionary<string, string> ReversePrefabIdMap(Dictionary<string, string> instanceToSourceIds)
        => instanceToSourceIds.GroupBy(pair => pair.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.Ordinal);
    private static Dictionary<string, string> BuildInstanceSourceIdMap(Dictionary<AssetNode, AssetNode> mappedEntities)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (current, source) in mappedEntities)
        {
            if (current.Property("id") is { } currentId && source.Property("id") is { } sourceId)
                result[currentId.Value] = sourceId.Value;
            var sourceChildren = source.Children().Where(e => e.Name != "entity").ToArray();
            var used = new HashSet<AssetNode>();
            foreach (var child in current.Children().Where(e => e.Name != "entity"))
            {
                var match = MatchPrefabChild(child, sourceChildren.Where(candidate => !used.Contains(candidate)));
                if (match == null)
                    continue;
                used.Add(match);
                // Imported objects share one ID between the transform and its Engine.Transform component; a component
                // pair that maps the ID to itself must not hide the transform's real mapping.
                if (child.Property("id") is { } childId && match.Property("id") is { } matchId
                    && (childId.Value != matchId.Value || !result.ContainsKey(childId.Value)))
                    result[childId.Value] = matchId.Value;
            }
        }
        return result;
    }
    private static void ComparePrefabElement(AssetNode current, AssetNode source, string path, List<PrefabOverride> results, string? instanceGuid, string? sourceGuid, Dictionary<string, string> instanceToSourceIds, Dictionary<string, string> sourceToInstanceIds, bool instanceRoot = false)
    {
        var schemaField = current.Name is "field" or "property";
        bool Ignore(string name) => IgnoredPrefabAttribute(name) || instanceRoot && name == "name" || schemaField && SchemaMetadataAttribute(name);
        foreach (var attribute in current.Properties().Where(a => !Ignore(a.Name)))
        {
            var original = source.Property(attribute.Name);
            if (original == null || !EquivalentPrefabValue(attribute.Name, attribute.Value, original.Value, instanceGuid, sourceGuid, instanceToSourceIds))
                results.Add(new(path + " / " + FieldName(attribute.Name), attribute.Value,
                    () => current.SetProperty(attribute.Name, MapReference(original?.Value, sourceToInstanceIds))));
        }
        foreach (var attribute in source.Properties().Where(a => !Ignore(a.Name) && current.Property(a.Name) == null))
            results.Add(new(path + " / " + FieldName(attribute.Name), "Removed",
                () => current.SetProperty(attribute.Name, MapReference(attribute.Value, sourceToInstanceIds))));
        if (!current.HasChildren && !source.HasChildren)
        {
            if (!string.Equals(current.Value, source.Value, StringComparison.Ordinal))
                results.Add(new(path, current.Value, () => current.Value = source.Value));
            return;
        }
        var currentChildren = current.Children().Where(e => e.Name != "entity" && !IsDerivedTransformComponent(e) && !(instanceRoot && e.Name == "transform")).ToArray();
        var sourceChildren = source.Children().Where(e => e.Name != "entity" && !IsDerivedTransformComponent(e) && !(instanceRoot && e.Name == "transform")).ToArray();
        var used = new HashSet<AssetNode>();
        foreach (var child in currentChildren)
        {
            var original = MatchPrefabChild(child, sourceChildren.Where(candidate => !used.Contains(candidate)));
            var childPath = path + " / " + PrefabElementName(child);
            if (original == null)
                results.Add(new(childPath, "Added", child.Remove));
            else
            {
                used.Add(original);
                ComparePrefabElement(child, original, childPath, results, instanceGuid, sourceGuid, instanceToSourceIds, sourceToInstanceIds);
            }
        }
        foreach (var child in sourceChildren.Where(child => !used.Contains(child) && child.Property(PrefabTemplateFieldMarker) == null))
            results.Add(new(path + " / " + PrefabElementName(child), "Removed",
            () => current.Add(ClonePrefabNode(child, sourceToInstanceIds))));
    }
    private static bool IgnoredPrefabAttribute(string name) => name is "id" or "prefabSource" or "prefabPath" or "authored" or "activeInHierarchy" or "world" or "native" or PrefabTemplateFieldMarker;
    // Editor schema refreshed from the component template (ComponentValueSchema.RefreshMetadata), not authored values.
    private static bool SchemaMetadataAttribute(string name) => name is "editorHidden" or "type" or "kind" or "options" or "assetType" or "componentType"
        or "authoring" or "memberType" or "referenceOverride" or "elementType" or "keyType" or "valueType";
    // Also the copy's record of its prefab (SceneObjects.PrefabBaseline): bookkeeping, never an override or prefab content.
    private static bool IsDerivedTransformComponent(AssetNode node) => node.Name is "prefab-defaults" or SceneObjects.PrefabBaseline || (string?)node.Property("type") == "Engine.Transform";
    private static string PrefabElementName(AssetNode node) => FieldName((string?)node.Property("name") ?? (string?)node.Property("type") ?? node.Name);
    private static AssetNode? MatchPrefabChild(AssetNode current, IEnumerable<AssetNode> sourceCandidates)
    {
        var candidates = sourceCandidates.ToArray();
        var fileId = GlobalFileId((string?)current.Property("id"));
        if (fileId != null && candidates.FirstOrDefault(candidate => GlobalFileId((string?)candidate.Property("id")) == fileId && SamePrefabChildShape(current, candidate)) is { } identityMatch)
            return identityMatch;
        return candidates.FirstOrDefault(candidate => SamePrefabChildShape(current, candidate));
    }
    private static bool SamePrefabChildShape(AssetNode current, AssetNode source)
    {
        if (current.Name != source.Name)
            return false;
        foreach (var key in new[] { "name", "type" })
        {
            var currentValue = (string?)current.Property(key);
            var sourceValue = (string?)source.Property(key);
            if (currentValue != null || sourceValue != null)
            if (!string.Equals(currentValue, sourceValue, StringComparison.Ordinal))
                return false;
        }
        return true;
    }
    private static bool EquivalentPrefabValue(string name, string current, string source, string? instanceGuid, string? sourceGuid, Dictionary<string, string>? instanceToSourceIds = null)
    {
        // Any attribute naming an object inside the copy (a reference, a skin root) matches the prefab's own object.
        if (instanceToSourceIds?.TryGetValue(current, out var mappedSource) == true && mappedSource == source)
            return true;
        if (name == "ref" && TryGlobalObjectId(current, out var currentGuid, out var currentFileId) && TryGlobalObjectId(source, out var sourceObjectGuid, out var sourceFileId))
            return currentGuid == instanceGuid && sourceObjectGuid == sourceGuid && currentFileId == sourceFileId || current == source;
        return current == source;
    }
    private static bool TryGlobalObjectId(string? value, out string guid, out string fileId)
    {
        var parts = value?.Split('-');
        if (parts is { Length: >= 5 } && parts[0] == "GlobalObjectId_V1" && parts[2].Length == 32)
        {
            guid = parts[2];
            fileId = parts[3];
            return true;
        }
        guid = fileId = "";
        return false;
    }
    private static string? GlobalGuid(string? value) => TryGlobalObjectId(value, out var guid, out _) ? guid : null;
    private static string? GlobalFileId(string? value) => TryGlobalObjectId(value, out _, out var fileId) ? fileId : null;
    private void DrawPrefabInstanceInspector(AssetNode instance)
    {
        if (embeddedOptions != null)
            return;
        if (instance.Property("prefabSource") is not { Value.Length: > 0 } source)
            return;
        EnsureContentIndex();
        ContentEntry? asset = null;
        IReadOnlyList<PrefabOverride> overrides = [];
        string? readError = null;
        try
        {
            asset = FindPrefabAsset(source.Value);
            if (asset != null)
                overrides = GetPrefabOverrides(instance, source.Value, asset);
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { readError = error.Message; }
        ImGui.PushStyleColor(ImGuiCol.Text, new float4(.45f, .68f, 1, 1));
        ImGui.Text("Prefab Instance"u8);
        ImGui.PopStyleColor();
        ImGui.SameLine();
        ImGui.Text(U8.Get(asset?.Name ?? "Missing Source"));
        ImGui.SameLine();
        ImGui.BeginDisabled(asset == null);
        if (ImGui.SmallButton("Ping"u8))
            RevealContentReference(asset?.Id ?? asset?.Path ?? source.Value);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Highlight the prefab asset in the Content window."u8);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(asset == null || overrides.Count == 0 || readError != null);
        if (ImGui.SmallButton("Apply to Prefab"u8) && asset != null && overrides.Count > 0)
            Try(() => ApplyPrefabOverrides(instance, source.Value, asset));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Apply the shown local changes to the source prefab."u8);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(asset == null || overrides.Count == 0 || readError != null);
        if (ImGui.SmallButton("Clear Overrides"u8))
            Try(() => RevertPrefabOverrides(instance, overrides));
        ImGui.EndDisabled();
        ImGui.Separator();
        if (readError != null)
        {
            ImGui.TextWrapped(U8.Get("Could not read prefab overrides: " + readError));
            return;
        }
        if (asset == null)
        {
            ImGui.Text("The source prefab could not be found."u8);
            return;
        }
        ImGui.Text(U8.Get($"Overrides ({overrides.Count})"));
        if (overrides.Count == 0)
            ImGui.Text("No local changes."u8);
        else
        for (var i = 0; i < overrides.Count; i++)
        {
            var item = overrides[i];
            ImGui.PushID(i);
            ImGui.TextWrapped(U8.Get(item.Property + ": " + item.Value));
            if (ImGui.BeginPopupContextItem("##override"u8))
            {
                if (ImGui.MenuItem("Revert"u8))
                    Try(() => RevertPrefabOverrides(instance, [item]));
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }
        ImGui.Separator();
    }
    private void RevertPrefabOverrides(AssetNode instance, IReadOnlyList<PrefabOverride> overrides)
    {
        if (overrides.Count == 0)
            return;
        document.Change(() =>
        {
            foreach (var item in overrides)
                item.Revert();
            PrefabRendering.Synchronize(instance);
            Rebuild(instance);
        });
        prefabOverridePath = null;
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        status = $"Reverted {overrides.Count} prefab override(s).";
    }
    private void ApplyPrefabOverrides(AssetNode instance, string sourceReference, ContentEntry asset)
    {
        var path = ContentFullPath(asset);
        RequireWritable(path);
        var prefab = SceneDocument.Load(path);
        if (prefab.Root.Name != "prefab")
            throw new InvalidDataException("The source asset is not a prefab.");
        var sourceEntity = prefab.Root.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == sourceReference)
            ?? throw new InvalidDataException("The selected object is not present in its source prefab.");
        var overrides = CollectPrefabOverrides(instance, sourceEntity);
        if (overrides.Count == 0)
        {
            status = "There are no local prefab changes to apply.";
            return;
        }
        var before = new AssetNode(prefab.Root);
        var sourceObjectsByFileId = prefab.Root.DescendantsAndSelf().Properties("id").Where(a => GlobalFileId(a.Value) != null)
            .GroupBy(a => GlobalFileId(a.Value)!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Parent!, StringComparer.Ordinal);
        var instanceGuid = GlobalGuid((string?)instance.Property("id"));
        var mappedEntities = MapPrefabEntities(instance, sourceEntity);
        var instanceToSourceIds = BuildInstanceSourceIdMap(mappedEntities);
        foreach (var (current, target) in mappedEntities)
        {
            ApplyPrefabElement(current, target, instanceGuid, sourceObjectsByFileId, instanceToSourceIds, current == instance);
            SynchronizeTransformComponent(target);
        }
        var mappedInstances = mappedEntities.Keys.ToHashSet();
        var addedEntityIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var added in instance.Descendants("entity").Where(entity => !mappedInstances.Contains(entity)
                     && entity.Parent?.Name == "entity" && mappedInstances.Contains(entity.Parent)).ToArray())
        {
            var targetParent = mappedEntities[added.Parent!];
            targetParent.Add(CloneAddedPrefabEntity(added, addedEntityIds));
        }
        var mappedSources = mappedEntities.Values.ToHashSet();
        foreach (var removed in sourceEntity.Descendants("entity").Where(e => !mappedSources.Contains(e)).ToArray())
        {
            var parent = removed.Parent?.Name == "entity" ? removed.Parent : null;
            if (parent != null && !mappedSources.Contains(parent))
                continue;
            removed.Remove();
        }
        var activeState = prefab.Root.Descendants("entity").Select(e => (Node: e, Value: (string?)e.Property("activeInHierarchy"))).ToArray();
        prefab.Root.Descendants(SceneObjects.PrefabBaseline).Remove();
        foreach (var root in prefab.Root.Children("entity"))
            Rebuild(root);
        foreach (var (node, value) in activeState)
            node.SetProperty("activeInHierarchy", value);
        prefab.Save(path);
        prefabSourceDocuments.Remove(path);
        prefabOverridePath = null;
        status = $"Applied {overrides.Count} local change(s) to {asset.Name}.";
        AddConsoleMessage(status, ConsoleSeverity.Info);
        PropagatePrefabChange(path, before);
    }
    private static AssetNode CloneAddedPrefabEntity(AssetNode instance, Dictionary<string, string> idMap)
    {
        var clone = new AssetNode(instance);
        foreach (var node in clone.DescendantsAndSelf())
        {
            if (node.Property("id") is { } id)
            {
                var sourceId = id.Value;
                if (!idMap.TryGetValue(sourceId, out var mapped))
                    idMap[sourceId] = mapped = Guid.NewGuid().ToString("N");
                id.Value = mapped;
            }
            node.Property("prefabSource")?.Remove();
            node.Property("prefabPath")?.Remove();
            node.Property("activeInHierarchy")?.Remove();
            node.Property("world")?.Remove();
        }
        foreach (var reference in clone.DescendantsAndSelf().Properties("ref"))
            if (idMap.TryGetValue(reference.Value, out var mapped))
                reference.Value = mapped;
        return clone;
    }
    private static void ApplyPrefabEntity(AssetNode instance, AssetNode source, string? instanceGuid, Dictionary<string, AssetNode> sourceObjectsByFileId, Dictionary<string, string> instanceToSourceIds)
        => ApplyPrefabElement(instance, source, instanceGuid, sourceObjectsByFileId, instanceToSourceIds, true);
    private static void ApplyPrefabElement(AssetNode instance, AssetNode source, string? instanceGuid, Dictionary<string, AssetNode> sourceObjectsByFileId, Dictionary<string, string> instanceToSourceIds, bool instanceRoot)
    {
        bool Ignore(string name) => IgnoredPrefabAttribute(name) || instanceRoot && name == "name";
        foreach (var attribute in source.Properties().Where(a => !Ignore(a.Name)).ToArray())
            if (instance.Property(attribute.Name) == null)
                attribute.Remove();
        foreach (var attribute in instance.Properties().Where(a => !Ignore(a.Name)))
        {
            var original = source.Property(attribute.Name);
            if (original == null || !EquivalentPrefabValue(attribute.Name, attribute.Value, original.Value, instanceGuid, GlobalGuid((string?)source.Property("id")), instanceToSourceIds))
                source.SetProperty(attribute.Name, RemapPrefabReference(attribute.Value, instanceGuid, sourceObjectsByFileId, instanceToSourceIds));
        }
        if (!instance.HasChildren && !source.HasChildren)
        {
            if (instance.Value != source.Value)
                source.Value = instance.Value;
            return;
        }
        var originalChildren = source.Children().Where(e => e.Name != "entity" && !IsDerivedTransformComponent(e) && !(instanceRoot && e.Name == "transform")).ToArray();
        var used = new HashSet<AssetNode>();
        foreach (var child in instance.Children().Where(e => e.Name != "entity" && !IsDerivedTransformComponent(e) && !(instanceRoot && e.Name == "transform")))
        {
            var original = MatchPrefabChild(child, originalChildren.Where(candidate => !used.Contains(candidate)));
            if (original != null)
            {
                used.Add(original);
                ApplyPrefabElement(child, original, instanceGuid, sourceObjectsByFileId, instanceToSourceIds, false);
            }
            else
            {
                var clone = new AssetNode(child);
                if (clone.Property("id") != null)
                    clone.SetProperty("id", Guid.NewGuid().ToString("N"));
                RemapPrefabReferences(clone, instanceGuid, sourceObjectsByFileId, instanceToSourceIds);
                source.Add(clone);
            }
        }
        foreach (var child in originalChildren.Where(child => !used.Contains(child)))
            child.Remove();
    }
    private static void SynchronizeTransformComponent(AssetNode entity)
    {
        if (entity.Child("transform") is not { } transform || entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.Transform") is not { } component)
            return;
        foreach (var (attribute, fieldName) in new[] { ("position", "m_LocalPosition"), ("rotation", "m_LocalRotation"), ("scale", "m_LocalScale") })
            if (transform.Property(attribute) is { } value && component.Children().FirstOrDefault(f => (string?)f.Property("name") == fieldName) is { } field)
                field.Value = value.Value;
    }
    private static void RemapPrefabReferences(AssetNode node, string? instanceGuid, Dictionary<string, AssetNode> sourceObjectsByFileId, Dictionary<string, string> instanceToSourceIds)
    {
        foreach (var reference in node.DescendantsAndSelf().Properties("ref"))
        {
            reference.Value = RemapPrefabReference(reference.Value, instanceGuid, sourceObjectsByFileId, instanceToSourceIds);
        }
    }
    private static string RemapPrefabReference(string value, string? instanceGuid, Dictionary<string, AssetNode> sourceObjectsByFileId, Dictionary<string, string> instanceToSourceIds)
    {
        if (instanceToSourceIds.TryGetValue(value, out var sourceId))
            return sourceId;
        return instanceGuid != null && TryGlobalObjectId(value, out var guid, out var fileId) && guid == instanceGuid && sourceObjectsByFileId.TryGetValue(fileId, out var source)
            ? (string)source.Property("id")! : value;
    }
    public void OpenPrefab(string path)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before opening a prefab.");
        path = BrutalForge.Runtime.Documents.AssetDocument.ResolvePath(path);
        FlushContentAsset();
        if (PrefabWindowSession.FocusExisting(path))
            return;
        BeginDocumentLoad(path, true);
    }
    private void StartPrefabEditor(string path)
    {
        if (embeddedOptions != null)
        {
            if (embeddedOptions.Sandbox) throw new InvalidOperationException("Prefabs can't be edited in the sandbox.");
            RequireWritable(path);
            if (document.Dirty) throw new InvalidOperationException("Save the current document before opening a prefab.");
            embeddedCameras[document] = camera;
            embeddedParents.Push(document); document = new(path, SceneDocument.Load(path, GameAssetCatalog.ForProject(project))); prefabMode = true; docked = false;
            Select(document.Scene.Entities.FirstOrDefault()); viewportDirty = true; return;
        }
        if (PrefabWindowSession.FocusExisting(path))
            return;
        if (prefabWindows.Remove(path, out var existing))
            existing.Dispose();
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(project.FilePath)! };
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
#pragma warning disable IL3000
            start.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
#pragma warning restore IL3000
        }
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(project.FilePath);
        start.ArgumentList.Add("--prefab");
        start.ArgumentList.Add(path);
        if (mainEditorContentChannel is { } channel)
        {
            start.ArgumentList.Add("--main-editor-content");
            start.ArgumentList.Add(channel);
        }
        if (window != null)
        {
            var p = window.Position;
            var size = window.Size;
            start.ArgumentList.Add("--window-bounds");
            start.ArgumentList.Add($"{p.X},{p.Y},{size.X},{size.Y}");
        }
        prefabWindows[path] = Process.Start(start) ?? throw new InvalidOperationException("Could not open the prefab editor.");
    }
    private void PrefabWorkspace()
    {
        var v = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(v.Pos);
        ImGui.SetNextWindowSize(v.Size);
        ImGui.SetNextWindowViewport(v.ID);
        ImGui.Begin("Prefab Workspace"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBringToFrontOnFocus);
        if (status != "Ready")
        {
            ImGui.TextWrapped(U8.Get(status));
            ImGui.Separator();
        }
        var id = ImGui.GetID("Prefab Dock"u8);
        var size = ImGui.GetContentRegionAvail();
        if (!docked)
        {
            var root = ImGui.Internal.DockBuilderAddNode(id, (ImGuiDockNodeFlags)(1 << 10));
            ImGui.Internal.DockBuilderSetNodeSize(root, size);
            ImGui.Internal.DockBuilderSplitNode(root, ImGuiDir.Left, .2f, out var left, out var center);
            ImGui.Internal.DockBuilderSplitNode(center, ImGuiDir.Right, .32f, out var right, out center);
            ImGui.Internal.DockBuilderDockWindow("Hierarchy"u8, left);
            ImGui.Internal.DockBuilderDockWindow("Inspector"u8, right);
            ImGui.Internal.DockBuilderDockWindow("Scene"u8, center);
            ImGui.Internal.DockBuilderFinish(root);
            docked = true;
        }
        ImGui.DockSpace(id, size, ImGuiDockNodeFlags.None);
        ImGui.End();
    }
    private int2? initialWindowPosition, initialWindowSize;
    public void SetInitialWindowBounds(string text)
    {
        var values = text.Split(',').Select(v => int.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (values.Length != 4 || values[2] < 320 || values[3] < 240 || values[2] > 32768 || values[3] > 32768)
            throw new ArgumentException("Window bounds require x,y,width,height.");
        initialWindowPosition = new(values[0], values[1]);
        initialWindowSize = new(values[2], values[3]);
    }
    private void CreatePrefabAsset() => CreatePrefabKind("Empty");
    private void CreatePrefabKind(string kind)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before creating a prefab.");
        var folder = Path.Combine(project.AssetRoot, contentFolder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(folder))
            folder = Path.Combine(project.AssetRoot, "Prefabs");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "New-" + kind + "-" + Guid.NewGuid().ToString("N")[..8] + ".prefab.json");
        var scene = new SceneDocument(new AssetNode("prefab", new AssetProperty("version", 1), new AssetProperty("name", "New " + kind + " Prefab")));
        var root = scene.CreateEntity(kind == "Empty" ? "GameObject" : kind);
        if (kind == "Canvas")
            EditorComponents.Add(root, EditorComponents.Builtins().First(c => (string?)c.Property("type") == "Engine.Canvas"));
        if (kind is "Cube" or "Sphere" or "Cylinder" or "Capsule" or "Plane" or "Quad") AddPrimitiveGeometry(kind, scene, root);
        if (kind == "Sprite")
            EditorComponents.Add(root, BuiltinComponents.Create(new RendererComponent { RendererType = RendererKind.Sprite }));
        if (kind == "Camera")
            EditorComponents.Add(root, EditorComponents.Builtins().First(c => (string?)c.Property("type") == "Engine.Camera"));
        scene.Save(path);
        var catalogPath = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? GameAssetCatalog.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", (string)root.Property("id")!), new AssetProperty("name", scene.Name),
            new AssetProperty("type", "Engine.GameObject"), new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        catalog.Save(catalogPath);
        RefreshContentIndex();
        OpenPrefab(path);
    }
    private void SaveObjectAsPrefab(AssetNode node) => SaveHierarchyPrefab(node, "Prefabs", true);
    private static void AddPrimitiveGeometry(string kind, SceneDocument scene, AssetNode entity)
    {
        if (SceneGeometryExtensions.CreateObject(kind, scene, entity)) return;
        entity.Add(BuiltinComponents.Create(new PrimitiveMesh()));
        if (kind is "Plane" or "Quad") entity.Child("transform")!.SetProperty("scale", kind == "Plane" ? "10 .01 10" : "1 1 .01");
    }
}
