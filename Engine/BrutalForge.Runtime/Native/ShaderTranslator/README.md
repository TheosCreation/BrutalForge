# Shader translator

`libshadertranslator` turns the desktop GLSL the engine and games write into OpenGL ES GLSL (ESSL 3.00–3.20), so
shaders run unchanged on Android. Nobody writes or maintains a separate ES copy of a shader.

- `GlesShaderTranslator` (Rendering) calls it. `ShaderSourceLoader` uses it for every shader on an OpenGL ES context.
  `GlesCompatibility` also translates desktop GLSL that reaches `glShaderSource` directly (ImGui's backend, game code).
- glslang compiles the GLSL to SPIR-V with OpenGL semantics. SPIRV-Cross writes that SPIR-V back out as ESSL, handling
  what ESSL is stricter about: implicit conversions, precision qualifiers and built-ins.
- glslang has to give every input, output and plain uniform a location. Desktop GL matches those by name, so the
  translator keeps only the `layout(location/binding)` qualifiers the source wrote itself. The managed side finds them
  and passes their names in.
- Translations are cached in `%LocalAppData%/BrutalForge/ShaderCache/essl`. That cache is the device-independent
  text. Device fix-ups, such as dropping `noperspective` without `GL_NV_shader_noperspective_interpolation`, are
  applied each time a cached translation is loaded.

`tools/Build-Natives.ps1` builds it for every RID. `win-x64` exists so it can be tested on desktop: run a player with
`BRUTALFORGE_GLES=1` to get an OpenGL ES context, which takes the same path as Android.

On Windows it also writes SPIR-V as HLSL for the Direct3D 12 backend (`bf_shader_spirv_to_hlsl`, used by
`HlslCompiler`); the SPIRV-Cross HLSL backend is only linked there.
