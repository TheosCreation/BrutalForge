// Hooks for a game's own surface modes in the world shader's vertex stage. This default adds none; a game overrides
// the file by putting one of the same name in its shader folder.
void surfaceVertexBefore(inout vec3 position, vec2 uv) {}
// Ordinary meshes only (not particles), after particle placement.
void surfaceVertexAfter(inout vec3 position, vec3 normal) {}
