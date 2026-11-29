#stage vertex
#version 410 core
layout(location=0) in vec2 Position;
layout(location=1) in vec2 UV;
layout(location=2) in vec4 Color;
uniform vec2 uDisplayPos;
uniform vec2 uDisplaySize;
out vec2 FragUV;
out vec4 FragColor;
void main() {
    vec2 p=(Position-uDisplayPos)/uDisplaySize;
    gl_Position=vec4(p.x*2.0-1.0,1.0-p.y*2.0,0.0,1.0);
    FragUV=UV;
    FragColor=Color;
}

#stage fragment
#version 410 core
// Native equivalent of ChromaticSDF's three phase-shifted orbiting channels.
// ImGui supplies coverage glyphs, so retain their alpha rather than applying an SDF threshold.
uniform sampler2D Texture;
uniform float uTime;
in vec2 FragUV;
in vec4 FragColor;
out vec4 OutColor;
void main() {
    vec2 texel=1.0/vec2(textureSize(Texture,0));
    float t=uTime*2.0;
    float spread=0.65+0.35*sin(t*0.7);
    vec3 a=vec3(
        texture(Texture,FragUV+vec2(sin(t),cos(t))*texel*spread).a,
        texture(Texture,FragUV+vec2(sin(t+2.094),cos(t+2.094))*texel*spread).a,
        texture(Texture,FragUV+vec2(sin(t+4.188),cos(t+4.188))*texel*spread).a);
    float center=texture(Texture,FragUV).a;
    float alpha=max(center,max(a.r,max(a.g,a.b)));
    vec3 rgb=max(a,vec3(center*0.8))/max(alpha,0.0001);
    OutColor=vec4(rgb*FragColor.rgb,alpha*FragColor.a);
}
