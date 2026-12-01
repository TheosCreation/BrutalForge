// Hook for a game's full-screen effects, after bloom and tone mapping. This default adds none; a game overrides the
// file by putting one of the same name in its shader folder. depth: the depth buffer value (1 = sky); world: the
// pixel's world position.
vec3 postEffects(vec3 color, float depth, vec3 world) { return color; }
