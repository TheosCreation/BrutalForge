# Player settings, startup screens, and credits

Open **Project > Player Settings** in the editor workspace. Set the product name,
company name, initial window size, and startup splash sequence, then click
**Save Player Settings**. **Preview Sequence** previews the current values.
Restart Play to use saved changes in the running player.

Set **Feedback Email** in the **Feedback Reports** section to choose the
recipient for in-game bug reports. It is saved with the other player settings.
The `--feedback-email` launch option and `BRUTALFORGE_FEEDBACK_EMAIL`
environment variable override this project value.

The **Cursor Shapes** table configures the Arrow, clickable Hand, Text Input,
resize/move, Wait, Progress, and Not Allowed cursors independently. Assign an
image and adjust its scale and hotspot for each shape; a blank image uses the
operating-system cursor where GLFW provides a matching shape, otherwise its
default arrow. Imported cursor images are stored under `ProjectSettings/Cursors`.
While playing, buttons, text fields, and scrollbars
automatically select the matching cursor shape. Pointer capture hides the cursor
until gameplay releases it.

BRUTAL always appears first, before the first scene loads. Its supplied artwork
is scaled without recoloring or animation. The background is configurable; the
black or white wordmark is selected automatically for contrast. BRUTAL appears
for at least three visible seconds, and at least as long as any custom splash.
Minimizing or hiding the player pauses that timer.

Use **Add Custom Splash** to import PNG, JPEG, BMP, or TGA images. Each splash has
a background and duration; **Up**, **Down**, and **Remove** control the sequence.
Imported images are copied into `ProjectSettings/SplashImages`, so projects and
published players do not depend on the original image's location. Custom images
preserve their aspect ratio and occupy no more display area than BRUTAL.

Settings are stored as editable JSON in the game project's `ProjectSettings/Player.json`:

```json
{
  "format": "brutalforge.asset",
  "version": 1,
  "kind": "player-settings",
  "attributes": {
    "version": "1",
    "productName": "My Game",
    "companyName": "My Studio",
    "feedbackEmail": "support@example.com"
  },
  "entities": {},
  "components": {},
  "data": {
    "window": {
      "tag": "window",
      "order": 0,
      "attributes": { "width": "1280", "height": "720" },
      "value": "",
      "children": {}
    },
    "startup": {
      "tag": "startup",
      "order": 1,
      "attributes": { "brutalBackground": "0.04 0.04 0.04", "brutalSeconds": "3" },
      "children": {
        "splash:My Studio": {
          "tag": "splash",
          "order": 0,
          "attributes": {
            "name": "My Studio",
            "image": "ProjectSettings/SplashImages/studio.png",
            "background": "0 0 0",
            "seconds": "3"
          },
          "value": "",
          "children": {}
        }
      }
    }
  }
}
```

The EmptyGame template includes these settings and copies settings/images when
building or publishing a player. Existing projects without this file use defaults.
Cursor overrides are stored as `shape` children of the `cursor` record. The
legacy image/scale/hotspot attributes on that record remain the Arrow override,
so existing projects keep their configured cursor.

The editor uses its own compact BrutalForge loading window with project/scene
progress and a small BRUTAL logo. It has no timed player splash sequence; saved
startup splash settings apply to players launched with Play or standalone.

## Editor preferences

Open **Edit > Preferences** for theme, UI scale, editor font, scene navigation
speed, grid visibility, reopening the last scene, and console options. Font
changes apply after reopening the editor. Appearance and scene preferences live
under `%LOCALAPPDATA%/BrutalForge/Editor/user-preferences.json`; console and layout
options use the existing project editor preferences.

## Adding components

All scenes use ordinary nested objects. A Canvas is a component in that hierarchy,
not a special scene type. The main menu has been migrated to this model, retaining
its IDs, text, fonts, anchors, and rendering. Legacy flat UI files are imported
automatically; saving writes the shared scene format. The CLI also supports
`upgrade-scene path/to/scene.json` for explicit conversion.

The hierarchy's **+** menu and an object's **Create Child** menu offer Empty,
Cube, Camera, Canvas, and Text. Empty objects use Transform; children created
under a Canvas default to Rect Transform. Explicit Cube/Camera creation uses
Transform even under a Canvas. Right-click the transform header to convert
between Transform and Rect Transform, or choose that type in Add Component.
The Inspector's Parent field can move an object anywhere in the hierarchy;
existing objects keep the chosen transform type. Components can be removed
from their header context menu.

Use **Add Component** at the Inspector's bottom in Edit mode. Its searchable
catalog includes built-ins, all project scenes/prefabs, explicit script templates,
and the component types registered by the game's module. The menu uses the same
catalog as other scenes (currently 293 types in You're Here Again). Indexing runs
in the background; **Refresh** rebuilds it after adding scripts/assets. Existing
components are disabled in the picker. Creation, conversion, reparenting, and
component changes support Undo/Redo and scene saving. Play mode supports value
inspection; stop Play to change a saved object's component list.

The optional `runtime` entry in `game.project.json`
identifies the compiled `IGameModule` used for code-only component discovery.
The template supplies it. Build the game assembly after adding new registrations,
then refresh the component catalog. Discovery reads registration identifiers
without constructing behaviours or starting a game.

The type identifier must match a component supported by the game's runtime;
adding a custom identifier stores scene data and does not generate script code.
Scene presets copy values with references cleared, so assign the new component's
object and asset references afterward. Color fields use an ImGui color picker,
including alpha for RGBA fields, in both Edit and Play inspection.

## Content inspection and ping

Click an asset or folder in **Content** to show it in the Inspector. JSON assets,
including materials and prefabs, expose editable values and references; material
colors use the color picker. Images display a preview and their dimensions.
Assets retain their other serialized data when saved. **Save Asset**, Ctrl+S, Undo, and
Redo target the selected asset. Completed edits also save after editing or when
switching selection; they do not mark the open scene dirty.

**Ping** reveals the referenced asset, opens its folder, and scrolls to its
highlighted row in Content. It preserves the current Inspector target. Click
that row separately to inspect it. Double-clicking a scene still opens the scene
for editing. Asset references inside prefab inspectors resolve against that
prefab as well as the project catalog.

## Credits and distribution

Open **Help > Credits and Licenses** in the editor for the library list and full
notices, including BRUTAL, OpenAL Soft, NVorbis, NLayer, AssimpNetter/Assimp, ImGui, and ImGuizmo. The game
main menu also has **Credits**, and standalone players expose credits with F12.
Player credits show libraries used by that player; import tools and editor-only
libraries remain in editor credits.

The runtime embeds and copies the supplied BRUTAL branding and license files.
Published output includes `NOTICE.txt` alongside the executable and the full
`ThirdParty` license/notice directory. Keep these files with distributed builds.
The original BRUTAL license and notice are retained verbatim under
`Engine/BrutalForge.Runtime/ThirdParty/BRUTAL`.
