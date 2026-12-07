// Hooks for a game's own surface modes in the world shader's fragment stage. This default adds none; a game overrides
// the file by putting one of the same name in its shader folder. Hooks returning true have written pixel themselves.
// SURFACE_EFFECT_UNIFORMS names the game's shader inputs that switch its hooks on besides uSurfaceMode: the renderer compiles
// the hooks out of surfaces that have none of them set (SceneRenderer.ShaderVariants). An override without the line
// always keeps them.
#define SURFACE_EFFECT_UNIFORMS
// Before any built-in mode: a surface that replaces the whole shading (true: pixel is written).
bool surfaceOverride() { return false; }
// The texture coordinate about to be sampled.
void surfaceTextureUV(inout vec2 uv) {}
// The sampled texel, before the material colour.
void surfaceTexel(inout vec4 texel, vec2 uv) {}
// The texel with the material colour, before trails (true: pixel is written).
bool surfaceTextured(vec4 texel) { return false; }
// After trails, before alpha testing and lighting (true: pixel is written).
bool surfaceFinal(vec4 texel) { return false; }
// First in main: skip the fragment entirely (e.g. a depth-only query pass).
bool surfaceSkip() { return false; }
