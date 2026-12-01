#stage vertex
#version 330 core
out vec2 uv;
void main(){ vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);uv=p;gl_Position=vec4(p*2.0-1.0,0,1); }

#stage fragment
#version 330 core
// Bloom (https://learnopengl.com/Advanced-Lighting/Bloom): uMode 0 keeps only the HDR colour above the
// threshold; uMode 1 is one direction of the separable Gaussian blur, run alternately horizontal and vertical.
in vec2 uv;
out vec4 pixel;
uniform sampler2D uSource;
uniform int uMode;
uniform vec2 uDirection; // texel offset between taps (blur only)
uniform float uThreshold, uKnee;
const float weights[5]=float[](0.227027,0.1945946,0.1216216,0.054054,0.016216);
void main(){
 if(uMode==0){
  // Average 4 taps so single bright texels do not flicker when the half-size target moves.
  vec2 t=uDirection*.5;
  vec3 c=(texture(uSource,uv+vec2(-t.x,-t.y)).rgb+texture(uSource,uv+vec2(t.x,-t.y)).rgb
   +texture(uSource,uv+vec2(-t.x,t.y)).rgb+texture(uSource,uv+vec2(t.x,t.y)).rgb)*.25;
  c=max(c,vec3(0));
  float brightness=max(c.r,max(c.g,c.b));
  // Soft knee: fades in over uKnee below the threshold instead of a hard cut-off.
  float soft=clamp(brightness-uThreshold+uKnee,0.0,2.0*uKnee);
  soft=soft*soft/(4.0*uKnee+.00001);
  float contribution=max(soft,brightness-uThreshold)/max(brightness,.00001);
  pixel=vec4(c*contribution,1);
  return;
 }
 vec3 result=texture(uSource,uv).rgb*weights[0];
 for(int i=1;i<5;i++){
  result+=texture(uSource,uv+uDirection*float(i)).rgb*weights[i];
  result+=texture(uSource,uv-uDirection*float(i)).rgb*weights[i];
 }
 pixel=vec4(result,1);
}
