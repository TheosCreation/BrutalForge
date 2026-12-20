#stage Vertex
#version 410 core
// PixelOutline for the primitive presenter: outline.glsl's inverted hull over the
// presenter's world-space vertices (no model matrix, vertex snapping or fog).
// Every vertex moves along its normal in clip space by a fixed number of pixels:
//   offset = normalize(clipNormal.xy) * 2 * width / screenSize * clipPosition.w
layout(location=0) in vec3 aPosition;
layout(location=1) in vec3 aNormal;
// Normals averaged over coincident positions, so hard edges stay closed.
layout(location=12) in vec3 aOutlineNormal;
uniform mat4 uViewProjection;
uniform bool uSmoothNormals;
uniform vec2 uPixelScale;
out vec3 vPosition;
out vec3 vNormal;
void main() {
    vPosition = aPosition;
    vNormal = aNormal;
    vec4 clipPosition = uViewProjection * vec4(aPosition, 1.0);
    vec3 normal = uSmoothNormals ? aOutlineNormal : aNormal;
    vec3 clipNormal = mat3(uViewProjection) * normal;
    if (dot(clipNormal.xy, clipNormal.xy) > 1e-12)
        clipPosition.xy += normalize(clipNormal.xy) * uPixelScale * clipPosition.w;
    gl_Position = clipPosition;
}

#stage Fragment
#version 410 core
in vec3 vPosition;
in vec3 vNormal;
uniform vec3 uColor;
uniform vec3 uEye;
layout(location=0) out vec4 pixel;
void main() {
    // "Cull Front" per fragment, as outline.glsl: the triangle's own plane says
    // whether it faces the camera; the interpolated normal only orients it.
    vec3 face = cross(dFdx(vPosition), dFdy(vPosition));
    if (dot(face, face) < 1e-20) face = vNormal;
    else if (dot(face, vNormal) < 0.0) face = -face;
    if (dot(face, uEye - vPosition) > 0.0) discard;
    pixel = vec4(uColor, 1.0);
}
