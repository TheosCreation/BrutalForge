#ifndef BRUTALFORGE_3D_TRANSFORMS_GLSL
#define BRUTALFORGE_3D_TRANSFORMS_GLSL

vec3 brutalTransformNormal(mat4 model,vec3 normal) {
    return normalize(transpose(inverse(mat3(model)))*normal);
}

#endif
