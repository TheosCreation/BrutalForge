#stage Vertex
#version 410 core
layout(location=0) in vec3 position;
layout(location=1) in vec3 normal;
layout(location=2) in vec3 color;
layout(location=3) in float alpha;
layout(location=4) in vec3 emission;
layout(location=5) in float surface;
layout(location=6) in float ambientVisibility;
layout(location=7) in vec3 occlusionTint;
layout(location=8) in vec2 occlusionControl;
layout(location=9) in vec3 illumination;
layout(location=10) in vec2 uv;
layout(location=11) in float textured;
out vec3 vertexLighting;
flat out vec2 aoControl;
flat out vec3 aoTint;
uniform mat4 uViewProjection;
out float vertexVisibility;
out vec3 worldPosition;
flat out vec3 faceNormal;
flat out vec3 baseColor;
flat out float baseAlpha;
flat out vec3 emissive;
flat out int material;
out vec2 textureUv;
flat out float useTexture;
void main() {
    gl_Position=uViewProjection*vec4(position,1);
    vertexLighting=illumination;
    vertexVisibility=ambientVisibility;aoTint=occlusionTint;aoControl=occlusionControl;
    worldPosition=position;faceNormal=normal;baseColor=color;baseAlpha=alpha;emissive=emission;material=int(surface);textureUv=uv;useTexture=textured;
}
#stage Fragment
#version 410 core
in float vertexVisibility;
in vec3 vertexLighting;
uniform vec3 uAmbient;
flat in vec3 aoTint;
flat in vec2 aoControl;
in vec3 worldPosition;
flat in vec3 faceNormal;
flat in vec3 baseColor;
flat in float baseAlpha;
flat in vec3 emissive;
flat in int material;
in vec2 textureUv;
flat in float useTexture;
uniform sampler2D uTexture;
// Editor view mode (SceneViewMode): 0 lit, 1 unlit, 2 wireframe.
uniform int uViewMode;
out vec4 result;
float noise(vec3 p) {return fract(sin(dot(p,vec3(127.1,311.7,74.7)))*43758.5453);}
void main() {
    vec3 p=worldPosition;
    float tint=1.0;
    if(material==1) {
        float n=noise(floor(p*22.0));
        float cloud=noise(floor(p*3.0));
        tint=.87+n*.13+cloud*.12;
    } else if(material==2) {
        vec3 pixel=floor(p*12.0)/12.0;
        float u=abs(faceNormal.x)>.5?pixel.z:pixel.x;
        vec2 motif=fract(vec2(u*.95,pixel.y*1.9));
        bool mark=abs(motif.x-.5)<.13 && (abs(motif.y-.35)<.22 || abs(motif.y-.66)<.12);
        tint=(mark?.80:1.0)*(.95+noise(floor(p*16.0))*.08);
    } else if(material==3) {
        vec2 cell=fract(p.xz/1.2);
        tint=(cell.x<.025 || cell.y<.025)?.68:.97+noise(floor(p*15.0))*.035;
    } else if(material==4) {
        tint=.67+noise(floor(p*vec3(22,5,22)))*.32;
    }
    // Emission bypasses directional shading, keeping fluorescent blocks bright from every angle.
    float visibility=vertexVisibility;
    // Keep the material's brightness bands after interpolation; AO itself comes from geometry vertices.
    if(aoControl.y>1 && aoControl.x>0) {
        float amount=clamp((1-visibility)/aoControl.x,0,1);
        amount=floor(amount*(aoControl.y-1)+.5)/(aoControl.y-1);
        visibility=1-aoControl.x*amount;
    }
    if(uViewMode==2) {result=vec4(.72,.78,.88,1);return;}
    vec4 albedo=useTexture>.5?texture(uTexture,textureUv):vec4(1);
    // A transparent texel must not write depth or hide geometry behind the cutout.
    if(baseAlpha*albedo.a<=.001) discard;
    if(uViewMode==1) {result=vec4(baseColor*albedo.rgb*tint+emissive,baseAlpha*albedo.a);return;}
    result=vec4(baseColor*albedo.rgb*(vertexLighting+max(uAmbient,vec3(0)))*tint*mix(aoTint,vec3(1),visibility)+emissive,baseAlpha*albedo.a);
}
