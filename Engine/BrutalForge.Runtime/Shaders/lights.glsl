// Real-time lights and the active shading model, shared by the vertex stage (per-vertex models) and the fragment stage.
#include "BrutalForge/3d/lighting.glsl"

// The scene's directional light (see GameRenderer.Sun). Off: no sun; the scene is lit by ambient and local lights only.
uniform bool uHasSun;
uniform vec3 uSunDirection;
uniform vec3 uSunColor;
// The scene's SceneLighting ambient colour. Off: the renderer's grey uAmbient.
uniform bool uAmbientOverride;
uniform vec3 uAmbientColor;
// Point and spot lights (GameRenderer.Lights), three vec4 each:
//   position, range | colour * intensity, spot outer cosine (-2 for point lights) | shine direction, spot inner cosine
const int MAX_LIGHTS = 32;
uniform int uLightCount;
uniform vec4 uLights[MAX_LIGHTS * 3];
// Lights from uApertureLightStart on shine only through a rectangular opening (e.g. a game's portal: copies of lights
// beside its pair, placed behind the opening). Three vec4 each: the lit side's plane (normal, offset) | opening centre, half width | opening
// width axis, half height. They only reach points on the lit side whose line to the light passes through the opening.
const int MAX_APERTURE_LIGHTS = 8;
uniform int uApertureLightStart;
uniform vec4 uApertureLights[MAX_APERTURE_LIGHTS * 3];

// How much of an aperture light reaches `position` through its opening (soft at the opening's edges).
float apertureLightReach(int aperture, vec3 position, vec3 lightPosition) {
    vec4 plane = uApertureLights[aperture * 3];
    vec4 opening = uApertureLights[aperture * 3 + 1];
    vec4 across = uApertureLights[aperture * 3 + 2];
    float pointSide = dot(plane.xyz, position) + plane.w;
    float lightSide = dot(plane.xyz, lightPosition) + plane.w;
    if (pointSide <= 0.0 || lightSide >= 0.0) return 0.0;
    vec3 crossing = position + (lightPosition - position) * (pointSide / (pointSide - lightSide)) - opening.xyz;
    vec3 up = normalize(cross(plane.xyz, across.xyz));
    vec2 offset = abs(vec2(dot(crossing, across.xyz), dot(crossing, up)));
    vec2 halfSize = vec2(opening.w, across.w);
    vec2 edge = clamp((halfSize - offset) / max(halfSize * 0.08, vec2(0.05)), 0.0, 1.0);
    return edge.x * edge.y;
}
// The shading model asset's specular settings.
uniform float uShininess;
uniform float uSpecularStrength;

#include "shading-model.glsl"

#ifdef SHADING_PER_VERTEX
const bool shadingPerVertex = true;
#else
const bool shadingPerVertex = false;
#endif

// Direct light reaching a surface point: the sun and the real-time lights kept apart, because baked surfaces already hold
// the sun but still take real-time lights.
struct DirectLight {
    vec3 sun;
    vec3 sunSpecular;
    vec3 local;
    vec3 localSpecular;
};

DirectLight directLighting(vec3 position, vec3 normal, vec3 toEye) {
    DirectLight light;
    light.sun = vec3(0.0);
    light.sunSpecular = vec3(0.0);
    if (uHasSun) {
        vec2 sun = shadingDirect(normal, toEye, normalize(uSunDirection));
        light.sun = uSunColor * sun.x;
        light.sunSpecular = uSunColor * sun.y;
    }
    light.local = vec3(0.0);
    light.localSpecular = vec3(0.0);
    for (int i = 0; i < uLightCount && i < MAX_LIGHTS; i++) {
        vec4 placement = uLights[i * 3];
        vec4 colour = uLights[i * 3 + 1];
        vec4 spot = uLights[i * 3 + 2];
        vec3 toLight = placement.xyz - position;
        float distanceSquared = dot(toLight, toLight);
        float range = max(placement.w, 0.0001);
        float ratio = distanceSquared / (range * range);
        if (ratio >= 1.0) continue;
        toLight *= inversesqrt(max(distanceSquared, 1e-8));
        // Smooth falloff that reaches exactly zero at the light's range.
        float window = clamp(1.0 - ratio * ratio, 0.0, 1.0);
        float attenuation = window * window / (1.0 + 25.0 * ratio);
        if (colour.w > -1.5)
            attenuation *= smoothstep(colour.w, spot.w, dot(-toLight, spot.xyz));
        if (i >= uApertureLightStart && attenuation > 0.0)
            attenuation *= apertureLightReach(min(i - uApertureLightStart, MAX_APERTURE_LIGHTS - 1), position, placement.xyz);
        if (attenuation <= 0.0) continue;
        vec2 response = shadingDirect(normal, toEye, toLight);
        light.local += colour.rgb * response.x * attenuation;
        light.localSpecular += colour.rgb * response.y * attenuation;
    }
    return light;
}
