# Project and scene data

A game project is an XML file, independent of the editor executable:

```xml
<game-project version="1" id="my-game" name="My Game">
  <assets root="Assets" />
  <player project="Player/MyGame.Player.csproj" sceneArgument="--scene" />
  <scenes>
    <scene id="main" name="Main" path="Assets/Scenes/Main.scene.json" format="scene" enabled="true" />
  </scenes>
</game-project>
```

Paths are relative to the project file. The first enabled scene is the startup scene.
The optional editor element can declare previewProject, previewAssembly, previewType and
previewFont; these are used only by the editor. New scenes created in the editor are added
to this manifest. Existing scenes can also be opened directly without changing their IDs.

Scenes and prefabs are saved as flat JSON, with separate ID-keyed entity/component
maps and explicit parent links. See [asset storage](ASSET-STORAGE.md) for the source
layout, generated FlatBuffers caches, Git policy and publish workflow. The XML below
illustrates the existing in-memory/import representation used by scene behaviours;
it is not the current native save format.

```xml
<scene version="1" id="main" name="Main">
  <entity id="title" name="Title" active="true">
    <transform position="0 0 0" rotation="0 0 0 1" scale="1 1 1" />
    <rect-transform anchorMin="0.5 1" anchorMax="0.5 1" pivot="0.5 1"
                    position="0 -30" sizeDelta="800 80" />
    <component type="Engine.UI.Text" enabled="true">
      <property name="text" type="string">Hello &amp; welcome</property>
      <property name="fontSize" type="float">48</property>
    </component>
  </entity>
</scene>
```

In this in-memory representation, entity nesting defines parents. JSON uses `parentId`.
IDs are stable across renames. Native 3D scenes use
right-handed, Y-up coordinates; quaternion rotation is x/y/z/w. UI uses a 1920x1080 reference
canvas with bottom-left origin. Imported version-1 level/UILayout files retain their cache
coordinate convention; the editor adapts existing top-left layouts without moving them.

For each UI axis:

```
size = parentSize * (anchorMax - anchorMin) + sizeDelta
min = parentMin + parentSize * lerp(anchorMin, anchorMax, pivot) + position - size * pivot
```

For stretch axes, the inspector exposes Left/Right/Top/Bottom rather than Width/Height.
Right and Top are inward-positive. Ordinary anchor/pivot changes preserve the resolved
rectangle. Raw Edit changes the values directly. Presets preserve the rectangle unless Alt
requests repositioning; Shift also updates the pivot. Both modifiers on full stretch fill
the parent. The legacy UI adapter round-trips the same geometry through positive-up fields.

Anchors to Rect, beside Anchor Presets, places the anchors on the current rect borders
and clears position/size offsets without moving or resizing it. Pivot, rotation and scale
are preserved. Rects outside the parent keep anchors outside 0..1 rather than being clamped.
A parent with zero width or height cannot provide normalized anchors.

The root Canvas Inspector exposes Reference Resolution and Screen Fit. Fit Reference
keeps a fixed logical canvas centered in the viewport; Expand to Screen keeps a uniform
scale while increasing the logical canvas on wider or taller screens, so stretched rects
reach the viewport edges. Nested canvases inherit the root canvas setting.

The Hierarchy supports Ctrl-click to add/remove objects, Shift-click for a visible range,
Ctrl+Shift-click to add a range, and Ctrl+A for all visible rows. A plain left click on a
selected member selects only that object; right-clicking or dragging keeps the group.
The multi-selection Inspector shows components present on every selected object. Editing
a shared field, transform, collection, or event connection applies the value to each
matching component in one undo step; differing values are marked mixed. Delete, Ctrl+D, Ctrl+Shift+P (unparent), active-state
changes and drag/drop parenting operate on the selection in one undo step. Selected
descendants travel with their selected parent rather than being processed twice. Duplicate
groups receive new IDs with internal references remapped across all copied subtrees.
Prefab roots remain protected, and invalid parenting rejects the entire batch.

Right-click a component header to Copy Component. Paste Component Values replaces the
variables on a component of the same type while retaining its ID and prefab ownership.
Right-click empty Inspector space and choose Paste Component as New to add the copied
component to the selected object(s). References, nested data and enabled state are copied;
self references follow the destination and new component IDs are unique. Paste is one
undo step and the system clipboard works between editor/prefab windows. Singleton
components already present on an object use Paste Component Values instead.

Enum fields use dropdowns in scene, asset and live inspectors. Native Text Alignment
offers Left, Center and Right while keeping existing string values. Custom enum fields
can declare `options="draft|published"`, or `enumNames="Off|Low|High"` together with
`enumValues="-1|4|128"` for numeric storage. `enumLabels` optionally provides display names.
Stored values are separate from dropdown indexes; unknown values remain unchanged until
the user chooses a declared option. Imported enum fields without option metadata show
their current value and require enum metadata to offer additional named choices.

IGameModule.Register supplies factories under stable component identifiers. SceneWorld
clones the authored scene, starts active behaviours, updates enabled components, and stops
behaviours when their object or component is disabled or removed. No game-specific player
or camera is injected into an empty scene. Registering a component is an explicit code
operation; XML component strings are not reflected into arbitrary CLR constructors.

The inspector edits properties as data and preserves unknown fields. The current native
rendering subset supports Engine.Camera, basic Engine.Mesh cube presentation and
Engine.UI.Text. A project's registered behaviours supply its own gameplay. Imported
You're Here Again scenes use its game-owned compatibility renderer, not the basic native
mesh presentation. This does not imply that every imported component has native behaviour.
