# Shared authoring host

`BrutalForge.Authoring` compiles the original editor implementation from `../BrutalForge.Editor/*.cs`. `BrutalForge.Editor` is a launcher referencing this library. There is one implementation of the hierarchy, inspectors, content browser, asset imports, document history, scene controls, ImGuizmo, animation tools, prefab editing and navigation baking.

`BrutalForge.Importing` similarly compiles the reusable importer code; `tools/BrutalForge.Import` remains its command-line launcher. A player can reference authoring and importing libraries without referencing either executable.

## Embedding

The runtime's `EmbeddedAuthoring` factory and `IEmbeddedAuthoring` contract have no editor dependency. A player launcher opts in by registering its authoring bridge. Open an `EditorApp(projectPath, scenePath, EditorHostOptions)` and call `Draw(existingWindow, deltaTime)` between the host's `UiContext.Begin()` and `Render()` calls. The editor reuses that window, graphics context, input backend and ImGui context. It does not start another application or a gameplay scene runtime.

`Draw` returns `Play`, `Close`, `CancelClose` or `None`. The host controls gameplay transitions; `PlayPath` identifies the snapshot created by its `PreparePlay` callback. `RequestClose()` offers Save and exit / Discard / Cancel for dirty documents. The host must clear pending exit actions on `CancelClose`. Dispose the session while its graphics context is still available.

`EditorHostOptions` defines the product profile:

- `WritableRoot` permits content edits only inside the creation's content folder. Built-in assets remain readable and can be copied into local content.
- `HierarchyRoot` exposes descendants of the named level root. Prefab mode exposes that prefab's hierarchy.
- `PreviewFactory` supplies the game's existing scene viewport. `Module` supplies the trusted game component registry, including generated authoring schemas.
- `PreparePlay`, `ValidatePlay` and `ValidateAddition` implement game validation and snapshot preparation.
- `PlacePrefab`, `Inspector`, `Gizmos`, `Settings`, `CreateObjects` and `ContentPath` add game-specific authoring behavior through the shared editor.

`EditorAuthoringContext.Change` and `RecordChange` use the original document history. Specialized inspectors must record actual edits rather than opening a history transaction every frame. `PreviewTransform` updates the existing viewport during gestures. Neither transform gestures nor selection write the scene to disk. Imported assets and derived bake outputs still write their own files explicitly.

## Assets and packaging

A workspace catalog composes over a trusted game catalog using `GameAssetCatalog.ForProject`. Inherited paths appear under read-only `BuiltIn/`; local asset IDs cannot replace built-in IDs. `AssetMounts.Mount(catalog)` mounts both catalogs for previews and gameplay. Playtest snapshots load with the same catalog composition.

Embedded profiles inject the viewport and component factories directly. They do not require `Assembly.Location`, loading arbitrary DLLs, a C# compiler or a source project. The shared tools can run in a single-file player. Shipped scripts are available as authored components; community packages contain data, not new executable scripts.

`YoureHereAgain.Authoring` is the game bridge and reuses the original `Games/YoureHereAgain/Editor` viewport and preview renderer. Other games can provide different profiles and viewports without copying the editor implementation. Standalone editor launchers retain project/plugin management and code workflows; embedded profiles hide those operations.

Regression checks: `--embedded-creator-test`, `--creator-preview-bake-test`, `--workshop-browser-test`, `--workshop-content-test`, `--thumbnail-gpu-test`, and `--component-discovery-test`. The embedded check also runs from a published single-file test executable.

## Scene templates

The shared editor supports scene templates for every game. Right-click a Content Browser folder or its empty space and choose **New Scene**. **Blank Scene** appears first, followed by the available templates. The new scene is saved in that folder, registered in the project/catalog, and selected in the browser without replacing the open scene. Repeated creation uses unique names. **File > Scene Templates** saves the current scene under a template name and chooses the default used by **File > New Scene**; the embedded toolbar exposes the same template-management menu.

Templates are editable scene/level documents in `Assets/SceneTemplates/*.template.json` (relative to the project's configured asset root). `SceneTemplates/default.txt` stores the default filename. Embedded projects list both their local templates and inherited game templates. An explicit local default setting takes precedence over inherited defaults. New scenes clone all object/component IDs and remap internal references; asset references remain shared. Each new level bakes its own navigation data. Saving a new scene never changes its template.

In an embedded workshop draft, creating from a template replaces the in-memory scene after the existing unsaved-change prompt. Save keeps the draft's existing level path. Standalone creation writes and registers a separate scene in the project. Template checks: `--scene-template-test` and `--scene-template-editor-test`.
