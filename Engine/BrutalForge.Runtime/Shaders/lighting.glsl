#include "lights.glsl"

// Distance fog (Fog component), Unity built-in render pipeline formulas on the depth along the view.
// Mode 0 off, 1 linear, 2 exponential, 3 exponential squared.
uniform int uFogMode;
uniform vec3 uFogParams;   // linear start, linear end, density
uniform vec3 uFogColor;    // the colour on screen, for output that is not post-processed
uniform vec3 uFogColorHdr; // the value post-processing's tone mapping turns into that colour

// 1 = clear, 0 = fully fogged.
float fogVisibility(vec3 position) {
    if (uFogMode == 0) return 1.0;
    float z = max(dot(position - uEye, uForward), 0.0);
    if (uFogMode == 1) return clamp((uFogParams.y - z) / max(uFogParams.y - uFogParams.x, 1e-4), 0.0, 1.0);
    float d = uFogParams.z * z;
    return uFogMode == 2 ? exp(-d) : exp(-d * d);
}

// Blends a surface's output colour (post-processed or not, as uPostProcessHdr says) towards the fog.
vec3 applyFog(vec3 color, vec3 position) {
    if (uFogMode == 0) return color;
    return mix(uPostProcessHdr ? uFogColorHdr : uFogColor, color, fogVisibility(position));
}

// Cascaded sun shadow maps (GameRenderer.Shadows, https://learnopengl.com/Advanced-Lighting/Shadows/Shadow-Mapping,
// https://learnopengl.com/Guest-Articles/2021/CSM): one map per cascade in a 2x2 atlas, sharpest first.
const int MAX_SHADOW_CASCADES = 4;
// Width of the band (in a cascade's uv) where it blends into the next cascade.
const float SHADOW_CASCADE_BLEND = 0.08;
uniform bool uShadows;
uniform sampler2D uShadowMap;
uniform int uShadowCascades;
uniform mat4 uLightSpace[MAX_SHADOW_CASCADES];
uniform vec4 uShadowCascadeParams[MAX_SHADOW_CASCADES]; // normal offset (world units), depth bias, edge margin (uv), atlas tiles per side
uniform vec4 uShadowParams; // PCF radius (texels), atlas texel size (uv), fade start, shadow distance (world units)
uniform float uShadowStrength;
// The pipeline's shadow strength, set whether or not real-time shadows are on: lightmapped shadows follow it.
uniform float uBakedShadowStrength;

// One cascade's lit fraction at this point. `inside` is how far the point is inside the cascade's usable area (in its
// uv), negative when the cascade does not contain it.
float cascadeShadow(int cascade, vec3 position, vec3 normal, float grazing, out float inside) {
    vec4 params = uShadowCascadeParams[cascade];
    vec4 light = uLightSpace[cascade] * vec4(position + normal * params.x * grazing, 1.0);
    vec3 coord = light.xyz / light.w * 0.5 + 0.5;
    vec2 edge = min(coord.xy, 1.0 - coord.xy);
    inside = min(edge.x, edge.y) - params.z;
    if (inside < 0.0 || coord.z > 1.0) {
        inside = -1.0;
        return 1.0;
    }
    // The atlas layout, not this view's cascade count: views drawn into textures draw fewer cascades into the same atlas.
    float tiles = params.w;
    vec2 uv = (coord.xy + vec2(cascade % 2, cascade / 2)) / tiles;
    float depth = coord.z - params.y;
#ifdef LOW_END_GPU
    return depth > texture(uShadowMap, uv).r ? 0.0 : 1.0;
#else
    int radius = int(uShadowParams.x + 0.5);
    float lit = 0.0;
    float taps = 0.0;
    // Percentage-closer filtering: the fraction of nearby map texels that do not block this point. The edge margin
    // keeps every tap inside this cascade's tile.
    for (int x = -2; x <= 2; x++)
    for (int y = -2; y <= 2; y++) {
        if (abs(x) > radius || abs(y) > radius) continue;
        float closest = texture(uShadowMap, uv + vec2(x, y) * uShadowParams.y).r;
        lit += depth > closest ? 0.0 : 1.0;
        taps += 1.0;
    }
    return lit / max(taps, 1.0);
#endif
}

// 1 = the sun reaches this point, 0 = fully shadowed. Points past the shadow distance count as lit.
float sunShadow(vec3 position, vec3 normal) {
#ifdef WORLD_NO_SHADOWS
    return 1.0;
#endif
    if (!uShadows) return 1.0;
    float distanceToEye = length(position - uEye);
    if (distanceToEye >= uShadowParams.w) return 1.0;
    float facing = dot(normal, normalize(uSunDirection));
    // Normal offset grows on surfaces at grazing angles to the sun, where acne is worst.
    float grazing = 1.0 + 2.0 * (1.0 - clamp(abs(facing), 0.0, 1.0));
    float lit = 1.0;
    for (int i = 0; i < uShadowCascades; i++) {
        float inside;
        float shadow = cascadeShadow(i, position, normal, grazing, inside);
        if (inside < 0.0) continue;
        // Near this cascade's edge, blend into the next (coarser) one so the change in detail has no seam; the last
        // one fades to lit.
        float blend = clamp(inside / SHADOW_CASCADE_BLEND, 0.0, 1.0);
#ifndef LOW_END_GPU
        if (blend < 1.0) {
            float nextInside = -1.0;
            float next = i + 1 < uShadowCascades ? cascadeShadow(i + 1, position, normal, grazing, nextInside) : 1.0;
            shadow = mix(nextInside < 0.0 && i + 1 < uShadowCascades ? shadow : next, shadow, blend);
        }
#endif
        lit = shadow;
        break;
    }
    // Fade out before the shadow distance so shadows have no hard end.
    lit = mix(lit, 1.0, smoothstep(uShadowParams.z, uShadowParams.w, distanceToEye));
    return mix(1.0, lit, uShadowStrength);
}

// Baked reflection probes (GameRenderer.Reflections): octahedral maps in one atlas, ProbesPerRow probes per row, each
// probe three tiles wide (sharp to blurred). Added on top of the shading model by the surface's smoothness.
const int MAX_REFLECTION_PROBES = 64;
const float PROBE_TILE = 128.0;
uniform int uReflectionProbeCount;
uniform vec4 uReflectionProbes[MAX_REFLECTION_PROBES];
uniform sampler2D uReflectionAtlas;
uniform float uReflectionIntensity;
// 0 (below High reflections): reflect only the nearest probe, skipping the hand-over blend's extra texture reads.
uniform int uReflectionBlend;
uniform float uSmoothness;
// Set by the caller before shadeWorld: the material's smoothness (forward) or the G-buffer's (deferred).
float surfaceSmoothness = 0.0;

vec2 octEncode(vec3 d) {
    d /= abs(d.x) + abs(d.y) + abs(d.z);
    vec2 p = d.xz;
    if (d.y < 0.0) p = (1.0 - abs(p.yx)) * vec2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
    return p;
}

vec3 sampleProbe(int probe, int level, vec3 direction) {
    vec2 atlas = vec2(textureSize(uReflectionAtlas, 0));
    vec2 tile = vec2(float((probe % 8) * 3 + level), float(probe / 8)) * PROBE_TILE;
    vec2 inTile = 1.0 + (octEncode(direction) * 0.5 + 0.5) * (PROBE_TILE - 2.0);
    return texture(uReflectionAtlas, (tile + inTile) / atlas).rgb;
}

// The surroundings reflected along this view, from the nearest probes in front of the surface. The two nearest blend
// where they are about equally near, so a large smooth surface (water, polished floors) shows no straight seams where
// one probe hands over to the next.
vec3 probeReflection(vec3 position, vec3 normal, vec3 direction, float smoothness) {
    int nearest = -1, second = -1;
    float best = 1e30, next = 1e30;
    for (int i = 0; i < uReflectionProbeCount && i < MAX_REFLECTION_PROBES; i++) {
        vec3 offset = uReflectionProbes[i].xyz - position;
        // Probes behind the surface are usually in the next room.
        float score = dot(offset, offset) * (dot(offset, normal) < 0.0 ? 16.0 : 1.0);
        if (score < best) { next = best; second = nearest; best = score; nearest = i; }
        else if (score < next) { next = score; second = i; }
    }
    if (nearest < 0) return vec3(0.0);
    float level = (1.0 - smoothness) * 2.0;
    int low = int(floor(level));
    int high = min(low + 1, 2);
    vec3 reflection = mix(sampleProbe(nearest, low, direction), sampleProbe(nearest, high, direction), level - float(low));
    if (second < 0 || uReflectionBlend == 0) return reflection;
    // 0 on the boundary between the two (equal distance), 1 well inside the nearest one's area.
    float d1 = sqrt(best), d2 = sqrt(next);
    float handover = smoothstep(0.0, 0.35, (d2 - d1) / max(d1 + d2, 1e-4));
    if (handover >= 1.0) return reflection;
    vec3 other = mix(sampleProbe(second, low, direction), sampleProbe(second, high, direction), level - float(low));
    return mix(other, reflection, 0.5 + 0.5 * handover);
}

float dither4x4() {
    // The 4x4 Bayer matrix (0,8,2,10 / 12,4,14,6 / 3,11,1,9 / 15,7,13,5) from bit operations: a local array indexed
    // per pixel lands in slow scratch memory on mobile GPUs.
    ivec2 cell = ivec2(gl_FragCoord.xy) & 3;
    ivec2 high = cell >> 1;
    int b = 4 * (2 * ((cell.x ^ cell.y) & 1) + (cell.y & 1)) + 2 * ((high.x ^ high.y) & 1) + (high.y & 1);
    return (float(b) / 16.0 - 0.5) / 31.0;
}

#ifdef SHADING_PER_VERTEX
// Gouraud-style models: direct light evaluated per vertex (world.glsl vertex stage) and interpolated.
in vec3 vSunLight;
in vec3 vSunSpecular;
in vec3 vLocalLight;
in vec3 vLocalSpecular;
#endif

// Lights one surface point. Forward shading calls it per fragment; deferred shading calls it from the G-buffer with the
// same inputs, so both paths produce the same colour. surfaceNormal is the shading model's normal; bakedLight is the
// lightmap or vertex light (already doubled).
// bakedSun: the lightmap's sun visibility (StaticLighting), 1 lit to 0 shadowed in the bake.
vec4 shadeWorld(vec3 base,vec3 emission,float alpha,vec3 position,vec3 surfaceNormal,bool retro,bool baked,vec3 bakedLight,float bakedSun,float steps) {
#ifdef WORLD_NO_RETRO
    retro = false;
#endif
#ifdef LOW_END_GPU
    // Low-end GPUs: the per-vertex sun and lights with ambient (or the baked light), retro banding and fog. No real-time
    // shadows, specular, headlamp, weather or reflections: their code alone slows the whole shader on these GPUs.
    vec3 ambient = uAmbientOverride ? uAmbientColor : vec3(uAmbient);
    vec3 lit = !uLighting ? base : baked ? base * (bakedLight + vLocalLight + (uSunBaked ? vec3(0.0) : vSunLight))
        : base * (ambient + vSunLight + vLocalLight);
    if (uViewmodel) lit = uLighting ? base * 0.85 : base;
    if (retro) {
        lit = floor(max(lit, vec3(0.0)) * steps) / steps;
        vec3 color = applyFog(clamp(lit + emission, 0.0, 1.0), position);
        return vec4(floor(clamp(color + dither4x4(), 0.0, 1.0) * 31.0 + 0.5) / 31.0, alpha);
    }
    return vec4(applyFog(uPostProcessHdr ? lit + emission : vec3(1.0) - exp(-(lit + emission) * uExposure), position), alpha);
#else
    vec3 toEye = uEye - position;
    // The direction the surface is seen from: an orthographic view sees every point along -uForward, whatever the eye.
    vec3 viewDirection = uOrthographic ? -uForward : toEye;
    vec3 normal = normalize(surfaceNormal);
    if (dot(normal, viewDirection) < 0.0) normal = -normal;
    if (retro) {
        vec3 quantized = floor(normal * 16.0) / 16.0;
        if (dot(quantized,quantized)>0.0001) normal = normalize(quantized);
    }
    if (uViewmodel) {
        // The first-person model uses soft camera-space lights. World headlamp falloff
        // and exposure would overlight geometry only centimetres from the camera.
        float key = brutalLambertDiffuse(normal,vec3(-0.45,0.8,0.55));
        float fill = brutalLambertDiffuse(normal,vec3(0.7,0.25,0.4));
        float light = uLighting ? 0.62 + key * 0.30 + fill * 0.10 : 1.0;
        return vec4(base * light + emission, alpha);
    }
    float distanceToEye = max(length(toEye), 0.001);
    lightingBakedSurface = baked;
#ifdef SHADING_PER_VERTEX
    DirectLight direct = DirectLight(vSunLight, vSunSpecular, vLocalLight, vLocalSpecular);
#else
    DirectLight direct = directLighting(position, normal, uOrthographic ? -uForward : toEye / distanceToEye);
#endif
    // Lightmapped surfaces hold a Mixed sun and its shadows already: no shadow maps for them.
    bool realtimeSun = !baked || !uSunBaked;
    if (uLighting && realtimeSun) {
        float shadow = sunShadow(position, normal);
        direct.sun *= shadow;
        direct.sunSpecular *= shadow;
    }
#ifdef WORLD_NO_HEADLAMP
    float lamp = 0.0;
#else
    float cone = brutalSpotFalloff(-toEye/distanceToEye,uForward,0.65,0.95);
    float lamp = uHeadlamp ? cone*brutalLambertDiffuse(normal,toEye/distanceToEye)*2.0*brutalQuadraticFalloff(distanceToEye,0.025) : 0.0;
#endif
    vec3 ambient = uAmbientOverride ? uAmbientColor : vec3(uAmbient);
    vec3 lit = uLighting ? base * (ambient + direct.sun + direct.local + vec3(lamp)) + direct.sunSpecular + direct.localSpecular : base;
    // Lightmapped surfaces already hold ambient and the baked lights; Realtime lights (and a Realtime sun) still add.
    if (baked && uLighting) {
        // Shadowmask: where the shadow map shades a texel the bake saw in sunlight, something the bake left out (a moving
        // object) is in the way, so its share of the baked sun is taken back out. Texels shaded in the bake skip the map.
        // The bake holds sun * bakedSun at full shadow strength: lighten it to the pipeline's strength.
        vec3 sunChange = vec3(0.0);
        if (!realtimeSun) {
            float target = 1.0 - uBakedShadowStrength * (1.0 - bakedSun);
            if (bakedSun > 0.004)
                target = min(target, sunShadow(position, normal));
            sunChange = direct.sun * (target - bakedSun);
        }
        lit = base * (max(bakedLight + sunChange, vec3(0.0)) + direct.local + vec3(lamp * 0.25) + (realtimeSun ? direct.sun : vec3(0.0)))
            + direct.localSpecular + (realtimeSun ? direct.sunSpecular : vec3(0.0));
    }
    // Weather darkens or tints the scene and lightning flashes it, baked or not.
    if (uLighting) lit = lit * (vec3(1.0) - uWeatherShade) + base * uWeatherFlash;
#if !defined(LOW_END_GPU) && !defined(WORLD_NO_REFLECTIONS)
    if (uLighting && uReflectionProbeCount > 0 && surfaceSmoothness > 0.001) {
        // Not physically based: the shading model's light stays, and the reflection is mixed in by smoothness, rising
        // towards grazing angles (Schlick's Fresnel curve).
        vec3 view = uOrthographic ? uForward : -toEye / distanceToEye;
        float fresnel = pow(1.0 - clamp(dot(normal, -view), 0.0, 1.0), 5.0);
        float amount = surfaceSmoothness * mix(0.3, 1.0, fresnel) * uReflectionIntensity;
        vec3 reflection = probeReflection(position, normal, reflect(view, normal), surfaceSmoothness);
        lit = lit * (1.0 - 0.5 * amount) + reflection * amount;
    }
#endif
    if (retro) {
        lit = floor(max(lit,vec3(0.0)) * steps) / steps;
        vec3 color = clamp(lit + emission,0.0,1.0);
        color = applyFog(color, position);
        color = floor(clamp(color + dither4x4(),0.0,1.0)*31.0 + 0.5) / 31.0;
        return vec4(color,alpha);
    }
    return vec4(applyFog(uPostProcessHdr ? lit + emission : vec3(1.0) - exp(-(lit + emission) * uExposure), position),alpha);
#endif
}

// This fragment's lightmap or vertex light, as shadeWorld expects it.
// Alpha: the baked sun's visibility (1 without a lightmap).
vec4 surfaceBakedLight() {
    return uHasLightmap && vLightUV.x >= 0.0 ? texture(uLightmap, vLightUV) * vec4(2.0, 2.0, 2.0, 1.0) : vec4(vColor * 2.0, 1.0);
}

vec4 applyWorldLighting(vec3 base,vec3 emission,vec4 texel) {
    surfaceSmoothness = uSmoothness;
    vec4 bakedLight = surfaceBakedLight();
    return shadeWorld(base,emission,texel.a,vPosition,shadingNormal(normalize(vNormal),vPosition),uRetroLighting,uBakedLighting,bakedLight.rgb,bakedLight.a,uLightingSteps);
}
