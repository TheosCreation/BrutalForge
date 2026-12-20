#stage vertex
#version 330 core
#include "gpu-tier.glsl"
layout(location=0) in vec3 aPosition;
layout(location=1) in vec3 aNormal;
layout(location=2) in vec2 aUV;
layout(location=3) in vec3 aColor;
layout(location=4) in vec2 aLightUV;
layout(location=5) in vec4 aParticle0;
layout(location=6) in vec4 aParticle1;
layout(location=7) in vec4 aParticle2;
layout(location=8) in vec4 aParticle3;
layout(location=9) in vec4 aParticleColor;
layout(location=10) in vec4 aParticleMetadata;
layout(location=11) in float aRigidPart;
layout(location=12) in float aTransparency;
layout(location=13) in float aOcclusion;
out float vOcclusion;
uniform bool uRigidPartBatch;
uniform mat4 uRigidPartMatrices[32];
uniform int uParticleMode;
uniform bool uRigidInstances;
uniform vec3 uParticleForward;
out vec4 vParticleColor;
flat out float vParticleTrail;
uniform mat4 uViewProjection;
uniform mat4 uModel;
uniform vec3 uEye;
// An orthographic view looks along uForward everywhere: the eye point gives no view direction.
uniform vec3 uForward;
uniform bool uOrthographic;
uniform float uVertexResolution;
out vec3 vPosition;
out vec3 vLocalPosition;
out vec3 vNormal;
out vec2 vUV;
noperspective out vec2 vAffineUV;
out vec3 vColor;
out vec2 vLightUV;
out float vOpacity;
uniform int uSurfaceMode;
uniform float uTime;
// Deferred shading's lighting pass: a full-screen triangle that shades the G-buffer (see GameRenderer.Deferred).
uniform bool uDeferredResolve;
#include "BrutalForge/3d/transforms.glsl"
// A game's own surface modes (vertex stage): its shader folder overrides this include.
#include "surface-effects-vertex.glsl"
// Lights and the shading model, for models evaluated per vertex (Gouraud). Screen-space derivatives do not exist in
// the vertex stage; models that use them (Flat) are never evaluated here, so they compile against zero stand-ins.
#define dFdx(value) ((value) * 0.0)
#define dFdy(value) ((value) * 0.0)
#define fwidth(value) ((value) * 0.0)
#include "lights.glsl"
#undef dFdx
#undef dFdy
#undef fwidth
#ifdef SHADING_PER_VERTEX
out vec3 vSunLight;
out vec3 vSunSpecular;
out vec3 vLocalLight;
out vec3 vLocalSpecular;
#endif
// Foliage wind (Native/Foliage materials, SceneRenderer.Wind): the material's sway (0 = still); the level's wind as
// direction on the ground (x, z), tip bend in metres and gust speed; gust size in metres and flutter.
uniform float uWindSway;
uniform vec4 uWind;
uniform vec2 uWindShape;
// How far wind moves a world point whose bend weight is `bend` (0 rooted, 1 tip). Rolling gust fronts travel along the
// wind, warped across it so they are not straight lines; a faster flutter rides on top. Both vary smoothly with position,
// so nearby vertices of one blade move together and never tear apart.
vec3 windOffset(vec3 p, float bend) {
    vec2 dir = uWind.xy;
    float along = dot(p.xz, dir), across = dot(p.xz, vec2(-dir.y, dir.x));
    float k = 6.2831853 / max(uWindShape.x, 0.1);
    float gust = 0.5 + 0.5 * sin((along - uTime * uWind.w) * k + sin(across * k * 0.37) * 1.7);
    gust *= gust;
    float flutter = sin(uTime * (uWind.w * 1.7 + 4.0) + p.x * 2.3 + p.z * 1.7) * uWindShape.y;
    float amount = uWind.z * uWindSway * bend * (0.2 + 0.8 * gust + flutter);
    // The tip swings on an arc, dipping a little as it leans.
    return vec3(dir.x * amount, -0.3 * abs(amount), dir.y * amount);
}

#ifdef DIAG_PROBE
flat out vec3 vDiagProbe;
#endif
void main() {
#ifdef DIAG_PROBE
    vDiagProbe=vec3(0.0);
#endif
#ifndef WORLD_NO_DEFERRED
    if(uDeferredResolve) {
        vec2 corner=vec2((gl_VertexID<<1)&2,gl_VertexID&2);
        gl_Position=vec4(corner*2.0-1.0,0.0,1.0);
        return;
    }
#endif
    vec3 position=aPosition;
#ifndef WORLD_NO_SURFACE_EFFECTS
    surfaceVertexBefore(position, aUV);
#endif
    mat4 model=uModel;
#ifndef WORLD_NO_RIGID
    if(uRigidPartBatch) {
        model=uRigidPartMatrices[int(aRigidPart)];
        if(model[3][3]==0.0) {gl_Position=vec4(2,2,2,1);return;}
    }
    if(uRigidInstances) model=mat4(aParticle0,aParticle1,aParticle2,aParticle3);
#endif
    vec2 uv=aUV;
    vec3 normal=aNormal;
    vParticleColor=vec4(1.0);vParticleTrail=0.0;
#ifndef WORLD_NO_PARTICLES
    if(uParticleMode==1) {
        vParticleColor=aParticleColor;vParticleTrail=aParticleMetadata.x;
        if(aParticleMetadata.y>0.5) {
            vec4 corner=aPosition.x<0.0 ? (aPosition.y<0.0 ? aParticle0 : aParticle3) : (aPosition.y<0.0 ? aParticle1 : aParticle2);
            position=corner.xyz;model=mat4(1.0);uv=vec2(corner.w,1.0-aUV.y);normal=vec3(0,1,0);
        }else model=mat4(aParticle0,aParticle1,aParticle2,aParticle3);
    }else if(uParticleMode==2 || uParticleMode==3) {
        float angle=aParticle2.w,c=cos(angle),s=sin(angle),size=aParticle3.x;
        vec3 p=vec3(c*aPosition.x-s*aPosition.y,s*aPosition.x+c*aPosition.y,aPosition.z)*size;
        normal=vec3(c*aNormal.x-s*aNormal.y,s*aNormal.x+c*aNormal.y,aNormal.z);
        if(uParticleMode==2) {
            vec3 forward=-normalize(uParticleForward);
            vec3 up=abs(forward.y)>.999 ? vec3(0,0,1) : vec3(0,1,0);
            vec3 right=normalize(cross(up,forward));up=cross(forward,right);
            p=right*p.x+up*p.y+forward*p.z;
            normal=right*normal.x+up*normal.y+forward*normal.z;
        }
        position=p+aParticle0.xyz;model=mat4(1.0);vParticleColor=aParticleColor;
    }
#endif
#ifndef WORLD_NO_SURFACE_EFFECTS
    if(uParticleMode==0) surfaceVertexAfter(position, normal);
#endif
    vec4 world = model * vec4(position, 1.0);
    if (uWindSway > 0.0 && uParticleMode == 0) {
        float bend = clamp(aUV.y, 0.0, 1.0);
        world.xyz += windOffset(world.xyz, bend * bend);
    }
    // Preserve the original shader's camera-relative world-space snap grid.
    if (uVertexResolution > 0.0) {
        vec3 jitter = fract(uEye * uVertexResolution) / uVertexResolution;
        world.xyz = floor((world.xyz + jitter) * uVertexResolution + 0.5) / uVertexResolution - jitter;
    }
    vPosition = world.xyz;
    vLocalPosition = position;
    vNormal = brutalTransformNormal(model,normal);
    vUV = uv;
    vAffineUV = uv;
    vColor = aColor;
    vLightUV = aLightUV;
    // A negative transparency marks a modelled outline hull (SceneVertex.OutlineHullTransparency): opaque, and pushed a
    // constant number of depth-buffer steps back so its far side never z-fights through the body it rims. Up close that
    // is micrometres; far away, where the few centimetres between the shells are below depth precision, it decides.
    bool outlineHull = aTransparency < -0.5;
    vOpacity = outlineHull ? 1.0 : 1.0 - aTransparency;
    vOcclusion = aOcclusion;
    gl_Position = uViewProjection * world;
    if (outlineHull)
        gl_Position.z += 4e-6 * gl_Position.w;
#ifdef SHADING_PER_VERTEX
    lightingBakedSurface = uBakedLighting;
    vec3 lightNormal = shadingNormal(normalize(vNormal), vPosition);
    vec3 toEye = uOrthographic ? -uForward : normalize(uEye - vPosition);
    if (dot(lightNormal, toEye) < 0.0) lightNormal = -lightNormal;
    DirectLight direct = directLighting(vPosition, lightNormal, toEye);
    vSunLight = direct.sun;
    vSunSpecular = direct.sunSpecular;
    vLocalLight = direct.local;
    vLocalSpecular = direct.localSpecular;
#endif
#ifdef DIAG_PROBE
    // Device diagnostics (BRUTALFORGE_DIAG_PROBE, see SceneRenderer.Diagnostics): records whether the position attribute
    // is non-zero, w is positive and the vertex lies inside the view, then scatters the vertex over the screen from
    // gl_VertexID, so the triangle rasterises (at depth 0.5) whatever the attributes and matrices hold.
    vDiagProbe=vec3(dot(aPosition,aPosition)>0.0?1.0:0.0,gl_Position.w>0.0?1.0:0.0,
        all(lessThanEqual(abs(gl_Position.xyz),vec3(gl_Position.w)))?1.0:0.0);
    gl_Position=vec4(float(gl_VertexID%7)/3.0-1.0,float((gl_VertexID/7)%5)/2.0-1.0,0.0,1.0);
#endif
}

#stage fragment
#version 330 core
#include "gpu-tier.glsl"
#ifdef DIAG_PROBE
flat in vec3 vDiagProbe;
#endif
uniform bool uPostProcessHdr;
in vec3 vPosition;
in vec3 vLocalPosition;
in vec3 vNormal;
in vec2 vUV;
noperspective in vec2 vAffineUV;
in vec3 vColor;
in vec2 vLightUV;
in float vOpacity;
in float vOcclusion;
// Baked vertex ambient occlusion (GameRenderer.AmbientOcclusion) with the material's Vertex Ambient Occlusion settings:
// strength, contrast, brightness steps (0 = smooth), and the colour fully occluded surfaces fade to.
uniform vec3 uOcclusion;
uniform vec3 uOcclusionTint;
uniform bool uShadowCaster;
in vec4 vParticleColor;
flat in float vParticleTrail;
uniform bool uParticlePairedTextures;
uniform sampler2D uParticleTrailAlbedo;
uniform bool uParticleTrailHasTexture;
uniform vec4 uParticleTrailTextureST;
uniform sampler2D uLightmap;
uniform bool uHasLightmap;
uniform sampler2D uAlbedo;
uniform bool uHasTexture;
uniform int uBlendMode;
uniform float uAlphaCutoff;
uniform bool uLighting;
uniform bool uViewmodel;
uniform bool uHeadlamp;
uniform vec3 uTint;
// Greys the surface (0 = full colour, 1 = greyscale): owned pickups and other ghosted entities.
uniform float uDesaturate;
uniform vec3 uEye;
uniform vec3 uForward;
uniform bool uOrthographic;
uniform float uAmbient;
uniform float uExposure;
uniform bool uRetroLighting;
uniform float uAffineSharpness;
uniform float uTextureResolution;
// RenderPipelineAsset.LodDistance; 0 = off.
uniform float uLodDistance;
uniform float uLightingSteps;
uniform float uTriplanarTiling;
uniform vec4 uMaterialColor;
uniform vec4 uTextureST;
uniform vec3 uEmission;
uniform sampler2D uEmissionMap;
uniform bool uHasEmissionMap;
uniform vec4 uEmissionTextureST;
uniform bool uUnlit;
uniform bool uTrail;
uniform bool uRandomTrailColor;
uniform vec3 uTrailColor;
uniform sampler2D uTrailGradient;
uniform int uSurfaceMode;
uniform samplerCube uCube;
uniform vec2 uRoomTiling;
uniform mat4 uCubeWorldToLocal;
// Screen pixel of this image's lower left corner when it is a view drawn into a texture (0 on screen).
uniform vec2 uViewOrigin;
uniform vec2 uViewport;
uniform vec4 uClipPlane;
uniform float uTime;
uniform float uRevealProgress;
uniform float uHologram;
uniform mat4 uRevealSpace;
layout(location=0) out vec4 pixel;
// Deferred shading G-buffer. gNormal.w: 0 empty, 1 to 1.49 shade in the lighting pass (with the lightmap's sun
// visibility), 2 already shaded (pixel is final).
layout(location=1) out vec4 gNormal;
layout(location=2) out vec4 gEmission; // rgb emission, a flags: 1 retro lighting, 2 baked lighting
layout(location=3) out vec4 gPosition; // world position
layout(location=4) out vec4 gBaked;    // rgb lightmap or vertex light, a retro lighting steps
uniform bool uGBuffer;
uniform bool uDeferredResolve;
uniform sampler2D uGBase;
uniform sampler2D uGNormal;
uniform sampler2D uGEmission;
uniform sampler2D uGPosition;
uniform sampler2D uGBaked;
// This fragment's plain lit surface is shaded later, in the lighting pass.
bool deferLighting = false;

// Weather: scene light reduction (0 = unchanged) and lightning flash (see WeatherState), snow cover on level geometry.
uniform vec3 uWeatherShade;
uniform vec3 uWeatherFlash;
uniform bool uWeatherParticles;
uniform float uSnowCover;
uniform vec3 uSnowColor;
uniform int uFootprintCount;
uniform vec4 uFootprints[48];
uniform vec2 uFootprintDirections[48];
vec3 applySnow(vec3 base) {
    float up = smoothstep(0.35, 0.8, normalize(vNormal).y);
    if (up <= 0.0) return base;
    // Patchy edges while the cover is still thin: per-cell noise thins the snow, then it fills in.
    float grain = fract(sin(dot(floor(vPosition.xz * 6.0), vec2(12.9898, 78.233))) * 43758.5453);
    float cover = clamp(uSnowCover * 1.3 - grain * 0.3, 0.0, 1.0) * up;
    float pressed = 0.0;
    for (int i = 0; i < uFootprintCount; i++) {
        vec3 d = vPosition - uFootprints[i].xyz;
        if (abs(d.y) > 0.5) continue;
        vec2 forward = uFootprintDirections[i];
        vec2 local = vec2(dot(d.xz, vec2(forward.y, -forward.x)), dot(d.xz, forward));
        float shape = length(local / vec2(0.075, 0.15));
        pressed = max(pressed, (1.0 - smoothstep(0.7, 1.0, shape)) * uFootprints[i].w);
    }
    // A footprint is compacted snow: darker and bluer, with a little ground showing through.
    vec3 imprint = mix(uSnowColor * vec3(0.6, 0.66, 0.8), base, 0.3);
    return mix(base, mix(uSnowColor, imprint, pressed), cover);
}
#include "lighting.glsl"

vec3 cubeAtlas(vec3 d) { return texture(uCube,d).rgb; }
// Mip selection follows the longer UV derivative, so surfaces seen at a grazing angle (roads, floors) drop to their
// smallest mips a short distance away. Shortening the longer derivative to at most this many times the shorter keeps
// them sharp, like a bounded anisotropic filter; point sampling then aliases at most this much along the long axis.
const float maxMipAnisotropy = 4.0;
void limitMipAnisotropy(inout vec2 dx, inout vec2 dy) {
    float lx = length(dx), ly = length(dy);
    if (lx > ly * maxMipAnisotropy) dx *= ly * maxMipAnisotropy / lx;
    else if (ly > lx * maxMipAnisotropy) dy *= lx * maxMipAnisotropy / ly;
}
vec4 sampleAlbedo(vec2 uv) {
    // Mip selection uses the unsnapped UV: floor() snapping has zero/huge derivatives at texel
    // edges, which would pick the smallest mip along every snapped texel boundary.
    vec2 uvDx = dFdx(uv), uvDy = dFdy(uv);
    limitMipAnisotropy(uvDx, uvDy);
    if (uTextureResolution > 0.0) uv = (floor(uv * uTextureResolution) + 0.5) / uTextureResolution;
    // Point sampling is deterministic without changing texture state shared by other materials.
#ifndef WORLD_NO_PARTICLES
    if(uParticlePairedTextures && vParticleTrail>0.5) {
        if(uRetroLighting) {
            ivec2 dimensions=textureSize(uParticleTrailAlbedo,0);
            ivec2 cell=ivec2(floor(fract(uv)*vec2(dimensions)));
            return texelFetch(uParticleTrailAlbedo,clamp(cell,ivec2(0),dimensions-1),0);
        }
        return textureGrad(uParticleTrailAlbedo,uv,uvDx,uvDy);
    }
#endif
#ifndef WORLD_NO_RETRO
    if (uRetroLighting) {
        // Beyond the LOD distance: point-sample the mip level matching the texel footprint (fewer texels fetched, no
        // shimmering). Textures without mips have a non-mipmapped filter, so they keep sampling level 0.
        if (uLodDistance > 0.0 && distance(vPosition, uEye) > uLodDistance) {
            vec2 texels = vec2(textureSize(uAlbedo, 0));
            vec2 dx = uvDx * texels, dy = uvDy * texels;
            return textureLod(uAlbedo, uv, max(0.0, 0.5 * log2(max(dot(dx, dx), dot(dy, dy)))));
        }
        ivec2 dimensions = textureSize(uAlbedo, 0);
        ivec2 cell = ivec2(floor(fract(uv) * vec2(dimensions)));
        return texelFetch(uAlbedo, clamp(cell, ivec2(0), dimensions-1), 0);
    }
#endif
    return textureGrad(uAlbedo, uv, uvDx, uvDy);
}
// A game's own surface modes (fragment stage): its shader folder overrides this include.
#include "surface-effects.glsl"
void shadeMaterial() {
    if(dot(uClipPlane.xyz,uClipPlane.xyz)>0.0 && dot(vec4(vPosition,1.0),uClipPlane)<0.0) discard;
#ifdef WORLD_DEPTH_ONLY
    // Opaque shadow casters without alpha testing: depth alone (see SceneRenderer.ShaderVariants).
    return;
#endif
    if(uShadowCaster && uSurfaceMode==0 && uBlendMode==0 && (!uHasTexture || uAlphaCutoff<0.0)) return;
#ifndef WORLD_NO_SURFACE_EFFECTS
    if(surfaceOverride()) return;
    if(uSurfaceMode==4) {
        // Enclosures map the cubemap around the object origin, independent of
        // face UVs and camera position. Convert native Z to the source cube axes.
        vec3 direction=(uCubeWorldToLocal*vec4(vPosition,1.0)).xyz;
        pixel=vec4(cubeAtlas(direction*vec3(1,1,-1)),1.0);return;
    }
    if(uSurfaceMode==1) {
        // Interior mapping from the source graph: intersect a unit room with
        // the view ray in the surface UV frame, then sample its baked cubemap.
        vec2 sourceUV=vec2(vUV.x,1.0-vUV.y);
        vec2 roomUV=sourceUV*round(uRoomTiling);
        vec3 n=normalize(vNormal),dp1=dFdx(vPosition),dp2=dFdy(vPosition);
        // The graph uses the mesh's tangent frame, independent of room tiling.
        // Recover both UV axes so mirrored faces retain their handedness.
        vec2 duv1=dFdx(sourceUV),duv2=dFdy(sourceUV);
        float det=duv1.x*duv2.y-duv1.y*duv2.x;
        vec3 tangent=abs(det)>.0000001 ? normalize((dp1*duv2.y-dp2*duv1.y)/det) : normalize(cross(abs(n.y)>.99 ? vec3(1,0,0) : vec3(0,1,0),n));
        vec3 bitangent=normalize(cross(n,tangent));
        if(abs(det)>.0000001 && dot(bitangent,(dp2*duv1.x-dp1*duv2.x)/det)<0.0) bitangent=-bitangent;
        vec3 view=normalize(vPosition-uEye);
        vec3 ray=vec3(dot(view,tangent),dot(view,bitangent),dot(view,n));
        ray=sign(ray+vec3(.000001))*max(abs(ray),vec3(.00001));
        vec3 origin=vec3(fract(roomUV)*2.0-1.0,1.0);
        vec3 inv=1.0/ray;vec3 k=abs(inv)-origin*inv;
        vec3 intersection=origin+min(min(k.x,k.y),k.z)*ray;
        // The source graph's final "Flip Back the Axis" node is (-1,-1,1).
        pixel=vec4(cubeAtlas(intersection*vec3(-1,-1,1)),1.0);return;
    }
#endif
    vec2 uv = vUV;
    if (uAffineSharpness >= 0.0) {
        vec3 view = uEye - vPosition;
        float facing = dot(normalize(vNormal), normalize(view));
        float blend = clamp(pow(abs(1.0-facing), uAffineSharpness),0.0,1.0) * mix(0.15,1.0,clamp(length(view)/35.0,0.0,1.0));
        uv = mix(vUV, vAffineUV, blend);
    }
    vec2 emissionUV=vec2(uv.x,1.0-uv.y)*uEmissionTextureST.xy+uEmissionTextureST.zw;
    emissionUV.y=1.0-emissionUV.y;
    if(uTextureResolution>0.0) emissionUV=(floor(emissionUV*uTextureResolution)+0.5)/uTextureResolution;
    vec3 emission=uEmission*(uHasEmissionMap ? texture(uEmissionMap,emissionUV).rgb : vec3(1.0));
    // Native image uploads use top-left image origins; Unity UVs use bottom-left.
#ifdef WORLD_NO_PARTICLES
    vec4 textureST=uTextureST;
    bool hasTexture=uHasTexture;
#else
    vec4 textureST=uParticlePairedTextures && vParticleTrail>0.5 ? uParticleTrailTextureST : uTextureST;
    bool hasTexture=uParticlePairedTextures && vParticleTrail>0.5 ? uParticleTrailHasTexture : uHasTexture;
#endif
    uv = vec2(uv.x,1.0-uv.y) * textureST.xy + textureST.zw;
    uv.y = 1.0-uv.y;
#ifndef WORLD_NO_SURFACE_EFFECTS
    surfaceTextureUV(uv);
#endif
    vec4 texel;
#ifdef LOW_END_GPU
    // Low-end GPUs: triplanar surfaces project from the dominant axis only (hard seams where axes meet), so every surface
    // reads its texture once and the large sampling code is compiled once.
    vec2 sampleUV = uv;
    bool sampled = hasTexture;
    if (uHasTexture && uTriplanarTiling > 0.0) {
        vec3 weights = abs(vNormal);
        vec3 p = vPosition * uTriplanarTiling;
        vec2 planar = weights.x >= weights.y && weights.x >= weights.z ? p.zy : weights.y >= weights.z ? p.xz : p.xy;
        sampleUV = planar*textureST.xy+textureST.zw;
        sampled = true;
    }
    texel = sampled ? sampleAlbedo(sampleUV) : vec4(vColor, 1.0);
#else
#ifndef WORLD_NO_TRIPLANAR
    if (uHasTexture && uTriplanarTiling > 0.0) {
        vec3 weights = abs(normalize(vNormal)); weights /= max(dot(weights,vec3(1.0)),0.0001);
        vec3 p = vPosition * uTriplanarTiling;
        // The texture's tiling and offset apply on top of the world-space projection.
        texel = sampleAlbedo(p.zy*textureST.xy+textureST.zw)*weights.x + sampleAlbedo(p.xz*textureST.xy+textureST.zw)*weights.y
            + sampleAlbedo(p.xy*textureST.xy+textureST.zw)*weights.z;
    }
    else
#endif
        texel = hasTexture ? sampleAlbedo(uv) : vec4(vColor, 1.0);
#endif
#ifndef WORLD_NO_SURFACE_EFFECTS
    surfaceTexel(texel, uv);
#endif
#ifndef WORLD_NO_PARTICLES
    // Weather particles carry their fade in the vertex colour's red channel.
    if(uWeatherParticles) texel.a *= vColor.r;
#endif
    texel *= uMaterialColor*vParticleColor;
#ifndef WORLD_NO_SURFACE_EFFECTS
    if(surfaceTextured(texel)) return;
#endif
#ifndef WORLD_NO_PARTICLES
    if(uTrail || vParticleTrail>0.5) {
        vec4 gradient=texture(uTrailGradient,vec2(clamp(vUV.x,0.0,1.0),0.5));
        if(uRandomTrailColor) texel=vec4(uTrailColor,texel.a*gradient.a);
        else texel *= gradient;
    }
#endif
#ifndef WORLD_NO_SURFACE_EFFECTS
    if(surfaceFinal(texel)) return;
#endif
    // Alpha channels on opaque Doom materials are often auxiliary data, not holes.
    if (uHasTexture && uAlphaCutoff >= 0.0 && texel.a < uAlphaCutoff) discard;
    // Per-vertex opacity of blended overlays (painted terrain layers); 1 everywhere else.
    texel.a *= vOpacity;
    // Sun shadow map pass (GameRenderer.Shadows): only depth matters. Alpha-blended surfaces cast where mostly opaque.
    if (uShadowCaster) {
        if (uBlendMode == 2 || uBlendMode == 1 && texel.a < 0.5) discard;
        return;
    }
    // Additive stages (uBlendMode 2) supply blend factors directly, without lighting or tone mapping.
    // Preserve authored emission for them, including glowing pickups. Alpha-blended surfaces (1) are lit below.
    // Fog fades additive glows to nothing, as Unity's built-in fog does.
    if (uBlendMode == 2) { pixel = vec4((texel.rgb + emission) * fogVisibility(vPosition), texel.a); return; }
    vec3 base = texel.rgb * uTint;
    base = mix(base, vec3(dot(base, vec3(0.299, 0.587, 0.114))), uDesaturate);
    if (uOcclusion.x > 0.0 && vOcclusion > 0.0) {
        float amount = pow(clamp(vOcclusion, 0.0, 1.0), uOcclusion.y);
        // Blocky style keeps stepped brightness bands after interpolation, as WalkingSim's primitive shader does.
        if (uOcclusion.z > 1.0) amount = floor(amount * (uOcclusion.z - 1.0) + 0.5) / (uOcclusion.z - 1.0);
        base *= mix(vec3(1.0), uOcclusionTint, amount * uOcclusion.x);
    }
#if !defined(LOW_END_GPU) && !defined(WORLD_NO_SNOW)
    if (uSnowCover > 0.0) base = applySnow(base);
#endif
    if(uUnlit) {pixel=vec4(applyFog(base+emission,vPosition),texel.a);return;}
#ifndef WORLD_NO_DEFERRED
    // Blended surfaces cannot enter the G-buffer; they are lit forward.
    if(deferLighting && uBlendMode == 0) {
        pixel=vec4(base,texel.a);
        vec4 bakedLight=surfaceBakedLight();
        // w: 1 to 1.49, shade in the lighting pass; the fraction is the lightmap's sun visibility.
        gNormal=vec4(shadingNormal(normalize(vNormal),vPosition),1.0+0.49*bakedLight.a);
        gEmission=vec4(emission,(uRetroLighting?1.0:0.0)+(uBakedLighting?2.0:0.0));
        gPosition=vec4(vPosition,uSmoothness); // w: smoothness for reflections
        gBaked=vec4(bakedLight.rgb,uLightingSteps);
        return;
    }
#endif
    pixel=applyWorldLighting(base,emission,texel);
}
// Deferred shading's lighting pass: the same shadeWorld as forward shading, fed from the G-buffer.
void resolveDeferred() {
    ivec2 at=ivec2(gl_FragCoord.xy);
    vec4 normal=texelFetch(uGNormal,at,0);
    if(normal.w<0.5) discard;
    vec4 base=texelFetch(uGBase,at,0);
    if(normal.w>1.5) {pixel=base;return;}
    vec4 emission=texelFetch(uGEmission,at,0);
    vec4 baked=texelFetch(uGBaked,at,0);
    vec4 gPositionSmoothness=texelFetch(uGPosition,at,0);
    surfaceSmoothness=gPositionSmoothness.w;
    pixel=shadeWorld(base.rgb,emission.rgb,base.a,gPositionSmoothness.xyz,normal.xyz,
        mod(emission.a,2.0)>0.5,emission.a>1.5,baked.rgb,clamp((normal.w-1.0)/0.49,0.0,1.0),baked.a);
}
float revealNoise(vec3 cell) {
    return fract(sin(dot(cell,vec3(127.1,311.7,74.7)))*43758.5453);
}
void main() {
#ifdef DIAG_PROBE
    // Device diagnostics (BRUTALFORGE_DIAG_PROBE): the vertex stage's findings as colour, no discard.
#ifndef LOW_END_GPU
    if(uDeferredResolve) {resolveDeferred();return;}
#endif
    pixel=vec4(vDiagProbe,1.0);gNormal=vec4(0.0,0.0,0.0,2.0);gEmission=vec4(0.0);gPosition=vec4(vPosition,1.0);gBaked=vec4(0.0);
    return;
#endif
#ifdef DIAG_FLAT
    // Device diagnostics (BRUTALFORGE_DIAG_FLAT, see SceneRenderer.Diagnostics): plain magenta, no discard.
#ifndef LOW_END_GPU
    if(uDeferredResolve) {resolveDeferred();return;}
#endif
    pixel=vec4(1.0,0.0,1.0,1.0);gNormal=vec4(0.0,0.0,0.0,2.0);gEmission=vec4(0.0);gPosition=vec4(vPosition,1.0);gBaked=vec4(0.0);
    return;
#endif
#ifndef WORLD_NO_SURFACE_EFFECTS
    if(surfaceSkip()) return;
#endif
#if defined(LOW_END_GPU) && defined(WORLD_NO_REVEAL)
    // Low-end GPUs end with the material: any code after it (the reveal and hologram colours below) made the whole shader
    // about half as fast again on an Adreno 504, even for surfaces without the effect. Only the variant for draws with a
    // reveal or hologram (spawning enemies, a recharging heart) has that code (see SceneRenderer.ShaderVariants).
    gNormal=vec4(0.0,0.0,0.0,2.0);
    gEmission=vec4(0.0);
    gPosition=vec4(vPosition,1.0);
    gBaked=vec4(0.0);
    shadeMaterial();
#else
#if !defined(WORLD_NO_DEFERRED) && !defined(LOW_END_GPU)
    if(uDeferredResolve) {resolveDeferred();return;}
#endif
#ifdef WORLD_NO_REVEAL
    // Fully revealed, not a hologram (see SceneRenderer.ShaderVariants).
    gNormal=vec4(0.0,0.0,0.0,2.0);
    gEmission=vec4(0.0);
    gPosition=vec4(vPosition,1.0);
    gBaked=vec4(0.0);
#ifndef WORLD_NO_DEFERRED
    deferLighting=uGBuffer && !uViewmodel && !shadingPerVertex && uHologram<0.5;
#endif
    shadeMaterial();
    return;
#endif
    float progress=clamp(uRevealProgress,0.0,1.0);
    // Everything not deferred below is finished in this pass (G-buffer flag 2).
    gNormal=vec4(0.0,0.0,0.0,2.0);
    gEmission=vec4(0.0);
    gPosition=vec4(vPosition,1.0);
    gBaked=vec4(0.0);
    // Effects that change the colour after lighting (reveal, holograms) and the viewmodel stay forward.
    // Per-vertex shading models are already lit by the vertex stage, so they finish here too.
    deferLighting=uGBuffer && !uViewmodel && !shadingPerVertex && uHologram<0.5 && progress>=1.0;
    bool hologram=uHologram>0.5 && progress<1.0;
    if(!hologram && progress<=0.0) discard;
    // Every renderer uses the same model-relative space, including skinned parts.
    vec3 local=vec3(0.0);
    float reveal=1.0,height=0.0,cells=0.0,field=0.0;
    if(progress<1.0) {
        local=(uRevealSpace*vec4(vPosition,1.0)).xyz;
        reveal=clamp(progress/0.72,0.0,1.0);
        height=clamp(local.y*0.5+0.5,0.0,1.0);
        cells=revealNoise(floor(local*12.0));
        field=height*0.65+cells*0.35;
        if(!hologram && progress<0.72 && field>=reveal) discard;
    }
    // The material is shaded once and the hologram or reveal colours go over it: a copy of the (large) material code per
    // effect made the shader several times slower on mobile GPUs.
    shadeMaterial();
    if(progress>=1.0) return;
    // Powers as multiplications: pow() is an exp and a log on mobile GPUs.
    if(hologram) {
        float scan=0.5+0.5*sin(local.y*90.0-uTime*5.0);
        scan*=scan;scan*=scan;scan*=scan;
        float rim=1.0-abs(dot(normalize(vNormal),normalize(uEye-vPosition)));
        rim*=rim;
        float pulse=0.5+0.5*sin(uTime*7.0);
        float finalPhase=smoothstep(0.75,1.0,progress);
        // The whole silhouette exists immediately. A rising fill tracks the cooldown,
        // while the cyan shell stays visibly unfinished until it is fully revealed.
        float filled=1.0-smoothstep(progress-0.025,progress+0.025,height);
        vec3 shell=vec3(0.025,0.32,0.55)+vec3(0.1,0.65,0.85)*(rim*0.6+scan*0.45);
        vec3 filling=mix(vec3(0.05,0.65,0.85),pixel.rgb,0.35+0.25*progress);
        pixel.rgb=mix(shell,filling,filled*0.8);
        pixel.rgb+=vec3(0.1,0.6,0.7)*finalPhase*(0.25+0.6*pulse+0.4*scan);
        return;
    }
    float edge=1.0-smoothstep(0.0,0.065,abs(reveal-field));
    float scan=0.5+0.5*sin(local.y*90.0-progress*35.0);
    scan*=scan;scan*=scan;scan*=scan;
    vec3 energy=mix(vec3(0.06,0.55,0.95),vec3(0.75,1.0,1.0),cells*0.4+edge*0.6);
    energy+=vec3(0.2,0.55,0.65)*(edge+scan*0.3);
    float materialBlend=smoothstep(0.35,1.0,progress);
    pixel.rgb=mix(energy,pixel.rgb,materialBlend);
#endif
}
