#stage vertex
#version 330 core
out vec3 vDirection;
uniform mat4 uInverseViewProjection;
void main() {
 vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2)*2.0-1.0;
 // A finite point in the frustum avoids the far-plane inverse/divide
 // cancellation that made slow camera rotation tremble.
 vec4 direction=uInverseViewProjection*vec4(p,0.0,1.0);
 vDirection=direction.xyz/direction.w;
 gl_Position=vec4(p,0.0,1.0);
}

#stage fragment
#version 330 core
in vec3 vDirection;
uniform samplerCube uAtlas;
uniform sampler2D uPanorama;
uniform bool uUsePanorama;
uniform float uRotation;
uniform vec3 uTint;
uniform bool uRoofSky;
uniform bool uHasSky;
uniform float uRoofOpacity;
uniform vec3 uRoofColor;
uniform vec3 uRoofBackground;
uniform vec4 uRoofSettings; // scale, world height, animation time, brightness
uniform vec3 uRoofEye;
uniform vec3 uWeatherShade;
uniform vec3 uWeatherFlash;
// Fog component: colour (in the space the sky is drawn in) and how much of the sky it covers (0 = none, Unity built-in).
uniform vec4 uFogSky;
out vec4 pixel;
vec3 cubeAtlas(vec3 d) { return texture(uAtlas,d).rgb; }
float roofHash(vec2 p) {
 vec3 q=fract(vec3(p.xyx)*0.1031);
 q+=dot(q,q.yzx+33.33);
 return fract((q.x+q.y)*q.z);
}
float roofNoise(vec2 p) {
 vec2 cell=floor(p),f=fract(p);
 f=f*f*(3.0-2.0*f);
 return mix(mix(roofHash(cell),roofHash(cell+vec2(1,0)),f.x),
            mix(roofHash(cell+vec2(0,1)),roofHash(cell+vec2(1)),f.x),f.y);
}
vec4 roofSky(vec3 d) {
 // Intersect a fixed world-space layer. It remains below the camera after crossing it.
 if(abs(d.y)<0.00001) return vec4(0.0);
 float distance=(uRoofSettings.y-uRoofEye.y)/d.y;
 if(distance<=0.0) return vec4(0.0);
 vec2 p=(uRoofEye.xz+d.xz*distance)*0.04/uRoofSettings.x;
 float time=uRoofSettings.z;
 vec2 uv=floor((p+vec2(time,time*0.35))*32.0)/32.0;
 vec2 warp=vec2(roofNoise(uv*0.55+time*0.17),roofNoise(uv*0.55+vec2(9.2,3.7)-time*0.13));
 vec2 q=uv+warp*1.5;
 float cloud=roofNoise(q)*0.58+roofNoise(q*2.03+vec2(17.2,9.4))*0.28
             +roofNoise(q*4.11-time*0.2)*0.14;
 float under=roofNoise(floor((p*0.7-vec2(time*0.55,time*0.2))*24.0)/24.0+vec2(5.2,13.7));
 float mass=smoothstep(0.34,0.67,cloud*0.85+under*0.15);
 // Restricted shades and texture-space grain, with no realistic scattering.
 mass=clamp(floor((mass+(roofHash(uv*32.0)-0.5)*0.09)*15.0+0.5)/15.0,0.0,1.0);
 vec3 color=mix(uRoofBackground,uRoofColor,mass)*uRoofSettings.w;
 float ceiling=smoothstep(0.0,0.12,abs(d.y));
 float opacity=mass*ceiling*uRoofOpacity*clamp(uRoofSettings.w,0.0,1.0);
 return vec4(color,opacity);
}
void main() {
 vec3 direction=normalize(vDirection);
 vec4 roof=uRoofSky ? roofSky(direction) : vec4(0.0);
 vec3 d=direction*vec3(1,1,-1);
 float c=cos(uRotation),s=sin(uRotation);d.xz=mat2(c,-s,s,c)*d.xz;
 vec2 uv=vec2(atan(d.x,d.z)/6.28318530718+.5,acos(clamp(d.y,-1.0,1.0))/3.14159265359);
 // u wraps 1->0 where atan flips sign; the derivative spike there selects the
 // smallest mip and draws a seam column. Take each derivative from whichever of
 // u or its half-turn copy is continuous at this pixel.
 vec2 uvDx=dFdx(uv),uvDy=dFdy(uv);
 float shifted=fract(uv.x+0.5);
 float shiftedDx=dFdx(shifted),shiftedDy=dFdy(shifted);
 if(abs(shiftedDx)<abs(uvDx.x)) uvDx.x=shiftedDx;
 if(abs(shiftedDy)<abs(uvDy.x)) uvDy.x=shiftedDy;
 vec3 sky=uHasSky ? (uUsePanorama ? textureGrad(uPanorama,uv,uvDx,uvDy).rgb : cubeAtlas(d))*uTint
                  : uRoofBackground*uRoofSettings.w;
 vec3 color=mix(sky,roof.rgb,roof.a);
 color=color*(vec3(1.0)-uWeatherShade)+uWeatherFlash*(0.25+color);
 pixel=vec4(mix(color,uFogSky.rgb,clamp(uFogSky.a,0.0,1.0)),1.0);
}
