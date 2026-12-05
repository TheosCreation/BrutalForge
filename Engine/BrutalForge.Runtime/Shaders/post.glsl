#stage vertex
#version 330 core
out vec2 uv;
void main(){ vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);uv=p;gl_Position=vec4(p*2.0-1.0,0,1); }

#stage fragment
#version 330 core
in vec2 uv;
out vec4 pixel;
uniform sampler2D uColor,uDepth;
uniform mat4 uInverse,uPrevious;
uniform vec2 uTexel;
uniform float uMotion,uChromatic,uBlur,uStart,uEnd,uRadius,uExposure;
uniform int uTone,uRetro;
uniform sampler2D uBloom;
uniform float uBloomIntensity;
// A game's own full-screen effects after tone mapping: its shader folder overrides this include.
#include "post-effects.glsl"
vec3 mapped(vec3 c){
 c=max(c,vec3(0));
 if(uTone==0) return uRetro!=0 ? c*uExposure/1.25 : 1.0-exp(-c*uExposure);
 c*=uExposure;
 if(uTone==1) return clamp(c,0.0,1.0);
 if(uTone==2) return c/(1.0+c);
 return clamp((c*(2.51*c+.03))/(c*(2.43*c+.59)+.14),0.0,1.0);
}
vec3 sampleColor(vec2 p){
 // Without chromatic aberration the three taps would read the same texel: one is enough (weak mobile GPUs feel each read).
 if(uChromatic<=0.0) return texture(uColor,p).rgb;
 vec2 offset=(p-.5)*uChromatic*.015;
 return vec3(texture(uColor,clamp(p+offset,0.0,1.0)).r,texture(uColor,p).g,texture(uColor,clamp(p-offset,0.0,1.0)).b);
}
vec3 blurredColor(vec2 p,float radius){
 vec3 c=sampleColor(p);
 if(radius>.01){
  c*=.25;
  c+=sampleColor(clamp(p+vec2(1,0)*uTexel*radius,0.0,1.0))*.1875;
  c+=sampleColor(clamp(p-vec2(1,0)*uTexel*radius,0.0,1.0))*.1875;
  c+=sampleColor(clamp(p+vec2(0,1)*uTexel*radius,0.0,1.0))*.1875;
  c+=sampleColor(clamp(p-vec2(0,1)*uTexel*radius,0.0,1.0))*.1875;
 }
 return c;
}
void main(){
 float d=texture(uDepth,uv).r;
 vec4 world=uInverse*vec4(uv*2.0-1.0,d*2.0-1.0,1);
 world/=world.w;
 vec2 velocity=vec2(0);
 if(uMotion>0.0){
  vec4 old=uPrevious*world;
  velocity=old.w>0.0001 ? (uv-(old.xy/old.w*.5+.5))*uMotion : vec2(0);
  float len=length(velocity);if(len<.00001)velocity=vec2(0);velocity*=min(1.0,.06/max(len,.00001));
 }
 float radius=uBlur;
 if(uRadius>0.0){
  float distance=.04*3000.0/(3000.0-d*(3000.0-.04));
  radius+=uRadius*smoothstep(uStart,max(uStart+.01,uEnd),distance);
 }
 vec3 color;
 if(length(velocity)<.00001)
  color=blurredColor(uv,radius);
 else{
  color=vec3(0);float weight=0.0;
  for(int i=0;i<9;i++){
   float t=float(i)/8.0-.5;
   vec2 p=clamp(uv+velocity*t,0.0,1.0);
   // Reject motion samples across foreground silhouettes.
   float sd=texture(uDepth,p).r;
   float w=abs(sd-d)<.015 ? 1.0 : .05;
   color+=blurredColor(p,radius)*w;weight+=w;
  }
  color/=weight;
 }
 // Bloom is added in HDR, before tone mapping, as in learnopengl.com/Advanced-Lighting/Bloom.
 if(uBloomIntensity>0.0) color+=texture(uBloom,uv).rgb*uBloomIntensity;
 vec3 result=mapped(color);
 result=postEffects(result,d,world.xyz);
 pixel=vec4(result,1);
}
