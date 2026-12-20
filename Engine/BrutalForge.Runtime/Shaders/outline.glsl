#stage vertex
#version 330 core
// Pixel-perfect outlines (PixelOutline component), after Doug Valenta's "Pixel-Perfect Outline Shaders for Unity"
// (Video Poetics, 2018, CC BY 4.0). The renderer draws each opaque mesh again; front faces are culled and this vertex
// stage pushes every vertex along its normal in clip space, by a fixed number of screen pixels:
//   offset = normalize(clipNormal.xy) / screenSize * width * clipPosition.w * 2
// Multiplying by w undoes the perspective divide, so the border keeps the same pixel width at every distance.
layout(location=0) in vec3 aPosition;
layout(location=1) in vec3 aNormal;
// Normals averaged over coincident vertices (SceneMeshBuffer.BindOutlineNormals), so hard edges stay closed.
layout(location=14) in vec3 aOutlineNormal;
uniform mat4 uViewProjection;
uniform mat4 uModel;
uniform vec3 uEye;
uniform vec3 uForward;
uniform bool uOrthographic;
// The material's camera-relative vertex snap (world.glsl), so the hull follows the snapped surface.
uniform float uVertexResolution;
uniform bool uSmoothNormals;
// The mesh is inside out (its normals point inwards, SceneMeshBuffer.IsOutlineShell): use them reversed.
uniform bool uFlipNormals;
// 2 * width / screen size, precomputed on the CPU.
uniform vec2 uPixelScale;
// The object's world centre and bounding radius (w 0: unknown). A fixed-width border around something only a few pixels
// across buries it (a distant grapple point turned into a black blob), so the border thins once the object's on-screen
// radius falls below OutlineFullWidthRadius widths and vanishes as the object shrinks to a point.
uniform vec4 uOutlineBounds;
const float OutlineFullWidthRadius = 4.0;
out vec3 vPosition;
// The surface normal (not the extrusion direction), to tell which side of each triangle faces the camera.
out vec3 vNormal;
#include "BrutalForge/3d/transforms.glsl"

void main() {
    vec4 world = uModel * vec4(aPosition, 1.0);
    if (uVertexResolution > 0.0) {
        vec3 jitter = fract(uEye * uVertexResolution) / uVertexResolution;
        world.xyz = floor((world.xyz + jitter) * uVertexResolution + 0.5) / uVertexResolution - jitter;
    }
    vPosition = world.xyz;
    float flip = uFlipNormals ? -1.0 : 1.0;
    vNormal = brutalTransformNormal(uModel, aNormal) * flip;
    vec4 clipPosition = uViewProjection * world;
    vec3 normal = (uSmoothNormals ? aOutlineNormal : aNormal) * flip;
    vec3 clipNormal = mat3(uViewProjection) * (mat3(uModel) * normal);
    float widthScale = 1.0;
    if (uOutlineBounds.w > 0.0) {
        vec4 centre = uViewProjection * vec4(uOutlineBounds.xyz, 1.0);
        // The first row's length is the projection's horizontal scale (the view part is a rotation).
        float horizontal = length(vec3(uViewProjection[0][0], uViewProjection[1][0], uViewProjection[2][0]));
        float radius = uOutlineBounds.w * horizontal / max(centre.w, 1e-4);
        widthScale = clamp(radius / (uPixelScale.x * OutlineFullWidthRadius), 0.0, 1.0);
    }
    if (dot(clipNormal.xy, clipNormal.xy) > 1e-12)
        clipPosition.xy += normalize(clipNormal.xy) * uPixelScale * widthScale * clipPosition.w;
    gl_Position = clipPosition;
}

#stage fragment
#version 330 core
in vec3 vPosition;
in vec3 vNormal;
uniform vec4 uClipPlane;
uniform vec3 uColor;
uniform vec3 uEye;
uniform vec3 uForward;
uniform bool uOrthographic;
// The level's fog, as lighting.glsl applies it to every surface: mode (0 off), start, end, density and colour.
uniform int uFogMode;
uniform vec3 uFogParams;
uniform vec3 uFogColor;
layout(location=0) out vec4 pixel;

void main() {
    // "Cull Front", decided per fragment rather than by triangle winding: level surfaces are drawn double-sided, so
    // their winding is not reliable. The triangle's own plane (from screen derivatives of the un-extruded position)
    // says exactly whether it faces the camera; the interpolated normal only orients it. Testing smooth vertex normals
    // directly would discard silhouette triangles whose vertices lean towards the camera.
    vec3 toEye = uOrthographic ? -uForward : uEye - vPosition;
    vec3 face = cross(dFdx(vPosition), dFdy(vPosition));
    if (dot(face, face) < 1e-20) face = vNormal;
    else if (dot(face, vNormal) < 0.0) face = -face;
    if (dot(face, toEye) > 0.0) discard;
    if (dot(uClipPlane.xyz, uClipPlane.xyz) > 0.0 && dot(vec4(vPosition, 1.0), uClipPlane) < 0.0) discard;
    float visibility = 1.0;
    if (uFogMode != 0) {
        float z = max(dot(vPosition - uEye, uForward), 0.0);
        float d = uFogParams.z * z;
        visibility = uFogMode == 1 ? clamp((uFogParams.y - z) / max(uFogParams.y - uFogParams.x, 1e-4), 0.0, 1.0)
            : uFogMode == 2 ? exp(-d) : exp(-d * d);
    }
    pixel = vec4(mix(uFogColor, uColor, visibility), 1.0);
}
