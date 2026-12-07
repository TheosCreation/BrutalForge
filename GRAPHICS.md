# Graphics and Renderer

BrutalForge splits drawing into two layers:

| Layer | Project | Knows about | Never knows about |
| --- | --- | --- | --- |
| **Renderer** | `BrutalForge.Runtime` (`Rendering/`) | Scenes, materials, lights, cameras, passes (shadows, deferred, post), what to draw and in which order | OpenGL, Vulkan |
| **Graphics** | `BrutalForge.Graphics` | Buffers, textures, samplers, shaders, programs, framebuffers, queries, render state, presenting | Scenes, materials, assets |

The renderer, editor, games and plugins draw through **`Gpu`** (`Engine/BrutalForge.Graphics/Gpu/`), an immediate API
with OpenGL's model (objects named by handles, state set by calls, draws in order) and neutral types (`GpuTexture`,
`GpuProgram`, `Capability`, `TextureTarget`, `GpuFormat`, ...). Only `BrutalForge.Graphics/OpenGl` and the OpenGL ES
helpers (`GlesCompatibility`, `GlesShaderTranslator`) call OpenGL.

## Backends

`Gpu.Api` is the current device's backend, chosen per window by `GraphicsDevice`:

- **OpenGL** (`OpenGl/OpenGlApi.cs`): every call goes straight to the driver; enum values are OpenGL's, so nothing is
  translated. Desktop OpenGL 3.3+ and OpenGL ES 3.x (shaders translated to ESSL by `GlesShaderTranslator`).
- **Vulkan** (`Vulkan/VulkanGpu*.cs`), Vulkan 1.1 on Windows, Linux and Android: a state tracker.
  - Shaders stay desktop GLSL. Programs compile at link time with the native shader translator (glslang, Vulkan's relaxed
    GLSL rules) to SPIR-V; `SpirvReflection` reads what each stage binds and rewrites bindings into one descriptor set.
    Loose uniforms become one dynamic uniform block per stage, set by location as on OpenGL; sampler uniforms pick
    texture units; stage inputs are matched to outputs by name. Compiled SPIR-V is cached in
    `%LocalAppData%/BrutalForge/ShaderCache/spirv`, pipelines in `vulkan-pipelines.bin`.
  - Render state at a draw becomes a pipeline (cached by state); binding a framebuffer and drawing begins a render pass
    (ended when work must run outside one); full-area clears become load operations.
  - OpenGL's conventions are kept: images store rows bottom first, so viewports are not flipped and front faces swap;
    vertex shaders map depth -1..1 to 0..1. Framebuffer 0 is an image per window, blitted upside down into the swapchain
    at present.
  - Synchronisation is coarse: images stay in the general layout and full barriers separate passes, copies and compute.
  - Buffer updates never touch data the GPU may still read: idle memory is written in place, small or streaming buffers
    are renamed, others get an ordered GPU copy. Memory is sub-allocated from large blocks; readbacks use cached memory.

## Choosing a backend

- Players pick it in a settings menu (You're Here Again: Graphics > Renderer). `GraphicsBackendPreference.Switch` saves the
  choice (`%LocalAppData%/BrutalForge/graphics-settings.json`) and asks `PlayerApplication.RequestRestart` for a restart:
  the session ends after the frame, `PlayerHost` closes the window and device but keeps GLFW, Steam and the editor
  connection, and the game's launcher (`PlayerApplication.TakeRestart`) runs again with arguments that bring the player
  back (same level, same menu pages). A new window is needed because GLFW cannot add a Vulkan surface to an OpenGL
  window; every GPU object belongs to one backend, so the session is rebuilt rather than migrated.
- `BRUTALFORGE_GRAPHICS=vulkan` (or `opengl`) overrides the saved choice until the player switches: players (`GraphicsWindow.Create`, `PlayerHost`) and tests that run inside
  the player host make their window for that backend. OpenGL stays the default.
- Android: debuggable builds take it as a launch extra
  (`adb shell am start -n <package>/<activity> --es BRUTALFORGE_GRAPHICS vulkan`). The engine's Android GLFW
  (`Native/AndroidPlatform/glfw_android.c`) makes no-API windows and Vulkan surfaces (`vkCreateAndroidSurfaceKHR`); the
  device recreates its surface when the activity's surface changes. `surfaceDestroyed` waits (up to 2 s) until the game
  thread has stopped drawing into the old surface, as Android requires.
- The native shader translator ships beside the engine (`.build/natives/<rid>`, built by `tools/Build-Natives.ps1`).

## Checks and switches

- `BrutalForge.Tests --graphics-smoke-test [opengl] [vulkan] [geometry] [ui]`: geometry (textures, depth, culling,
  blending), uniforms (array elements, int, bool, matrices, texture buffers, stage interfaces) and the ImGui renderer,
  compared pixel for pixel between backends.
- GPU tests that run inside the player host (`--render-test`, `--fog-gpu-test`, `--level-render-compare`, ...) run on
  Vulkan with `BRUTALFORGE_GRAPHICS=vulkan`.
- `BRUTALFORGE_VULKAN_TRACE=1` logs passes, draws and dispatches with their bindings and the centre pixel of each pass's
  targets; `BRUTALFORGE_VULKAN_STATS=1` logs per-frame counts (pipelines made, descriptor sets, passes, submissions);
  `BRUTALFORGE_VULKAN_VALIDATION=1` turns on the Khronos validation layer when the Vulkan SDK is installed.
- `BRUTALFORGE_NO_GPU_DRIVEN=1` draws static geometry batch by batch (A/B for the compute-culled path).

## Not done yet

- Each player session leaves about 45 MB of native (non-.NET) memory behind on Windows and the A05, so repeated renderer
  switches grow the process. Level reloads within a session do not; `BrutalForge.Tests --renderer-switch-test` with
  `BRUTALFORGE_SWITCH_BACKEND=opengl BRUTALFORGE_SWITCH_COUNT=16`, `--scene-session-memory` and `--host-session-memory`
  measure it.

- The editor's docked UI (ImGui's own windows) still uses ImGui's OpenGL backend: editors run on OpenGL.
- Vulkan device-tier choice on Android (which phones should default to Vulkan) and performance tuning (device-local
  static buffers, finer barriers, layouts other than general, render-pass store operations).
