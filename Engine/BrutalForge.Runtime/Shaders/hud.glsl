#stage vertex
#version 330 core
layout(location=0) in vec4 aPosition;
layout(location=1) in vec3 aColor;
layout(location=2) in float aAlpha;
out vec3 tint;
out float opacity;
void main() { gl_Position = aPosition; tint = aColor; opacity = aAlpha; }

#stage fragment
#version 330 core
in vec3 tint;
in float opacity;
out vec4 pixel;
void main() { pixel = vec4(tint, opacity); }
