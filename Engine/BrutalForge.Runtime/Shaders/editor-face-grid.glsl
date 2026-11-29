#stage Vertex
#version 410 core
// The editor's grid on brush faces (SceneRenderer.FaceGrid), after TrenchBroom's face shader: the grid plane is the one
// across the face normal's largest axis, lines keep a constant width on screen through derivatives, major lines are wider and
// stronger, lines too dense to read fade out, and the grid fades with distance. Like TrenchBroom's adaptive grid colour, a
// line is dark on bright surfaces and light on dark ones, judged from a copy of the view drawn so far (uScene).
layout(location=0) in vec3 position;
layout(location=1) in vec3 normal;
uniform mat4 uViewProjection;
out vec3 worldPosition;
flat out vec3 faceNormal;
void main() {
    worldPosition=position;
    faceNormal=normal;
    gl_Position=uViewProjection*vec4(position,1);
}

#stage Fragment
#version 410 core
in vec3 worldPosition;
flat in vec3 faceNormal;
uniform float uGridSize;
uniform float uMajorSize;
uniform vec3 uEye;
uniform float uOpacity;
uniform sampler2D uScene;
uniform vec2 uViewSize;
out vec4 fragColor;

// Coverage of lines spaced `spacing` apart, `width` pixels wide (plus one pixel of antialiasing). Lines closer than a few
// pixels apart fade out instead of turning the face into noise.
float lines(vec2 coords, float spacing, float width)
{
    vec2 cell=coords/spacing;
    vec2 pixel=max(fwidth(cell),vec2(1e-6));
    vec2 away=abs(fract(cell-0.5)-0.5);
    vec2 line=1.0-smoothstep(pixel*(width*0.5),pixel*(width*0.5+1.0),away);
    line*=1.0-smoothstep(vec2(0.12),vec2(0.3),pixel);
    return max(line.x,line.y);
}

void main() {
    vec3 n=abs(faceNormal);
    vec2 coords=n.x>=n.y && n.x>=n.z ? worldPosition.yz : n.y>=n.z ? worldPosition.xz : worldPosition.xy;
    float coverage=max(lines(coords,uGridSize,1.0)*0.65,lines(coords,uMajorSize,1.5));
    float fade=mix(1.0,0.5,smoothstep(16.0,32.0,distance(uEye,worldPosition)));
    float alpha=coverage*fade*pow(uOpacity,0.7);
    if(alpha<0.004) discard;
    vec3 surface=texture(uScene,gl_FragCoord.xy/uViewSize).rgb;
    float luma=dot(surface,vec3(0.299,0.587,0.114));
    fragColor=vec4(vec3(luma>0.45 ? 0.1 : 0.9),alpha);
}
