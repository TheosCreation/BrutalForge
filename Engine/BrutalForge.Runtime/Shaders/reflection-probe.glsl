#stage vertex
#version 330 core
out vec2 uv;
void main(){ vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);uv=p;gl_Position=vec4(p*2.0-1.0,0,1); }

#stage fragment
#version 330 core
// Packs a baked reflection probe cubemap into one octahedral atlas tile (GameRenderer.Reflections). The tile's outer
// texel ring repeats the edge so bilinear lookups never read the next tile; reflectionOctahedronUV matches this layout.
in vec2 uv;
out vec4 pixel;
uniform samplerCube uCapture;
uniform float uLod;
const float TILE = 128.0;
vec3 octDecode(vec2 p){
 vec3 d=vec3(p.x,1.0-abs(p.x)-abs(p.y),p.y);
 if(d.y<0.0) d.xz=(1.0-abs(d.zx))*vec2(d.x>=0.0?1.0:-1.0,d.z>=0.0?1.0:-1.0);
 return normalize(d);
}
void main(){
 vec2 p=clamp((uv*TILE-1.0)/(TILE-2.0),0.0,1.0)*2.0-1.0;
 pixel=vec4(textureLod(uCapture,octDecode(p),uLod).rgb,1.0);
}
