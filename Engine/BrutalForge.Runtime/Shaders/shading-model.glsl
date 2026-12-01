// Shading model contract (see BrutalForge.Runtime.Rendering.ShadingModelAsset). A render pipeline's shading model file
// replaces this one; this built-in model is Lambert, the default when a scene has no pipeline or no shading model.
//
//   vec3 shadingNormal(vec3 normal, vec3 position)
//       The normal lighting uses at a surface point (unit length). Flat shading returns the face normal here.
//   vec2 shadingDirect(vec3 normal, vec3 toEye, vec3 toLight)
//       Diffuse (x) and specular (y) response to one light; all vectors are unit length, normal faces the viewer.
//   #define SHADING_PER_VERTEX
//       Optional: evaluate shadingDirect per vertex and interpolate (Gouraud) instead of per pixel.
//
// uShininess and uSpecularStrength hold the shading model asset's values; BrutalForge/3d/lighting.glsl helpers are available.

vec3 shadingNormal(vec3 normal, vec3 position) {
    return normal;
}

vec2 shadingDirect(vec3 normal, vec3 toEye, vec3 toLight) {
    return vec2(brutalLambertDiffuse(normal, toLight), 0.0);
}
