#stage Vertex
#version 410 core
// The editor's grid on brush faces (SceneRenderer.FaceGrid), after TrenchBroom's face shader: the grid plane is the one
// across the face normal's largest axis, lines keep a constant width on screen through derivatives, major lines are wider and
// stronger, lines too dense to read fade out, and the grid fades with distance. Lines are a translucent tint of the surface:
// they darken it, and lighten it only where the view is dark. Like TrenchBroom, which picks one grid colour per face from
// its texture's average colour, the choice comes from a blurred copy of the view drawn so far (uScene, a coarse mip level),
// so lines keep one colour across a face instead of flipping between texels.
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
    line*=1.0-smoothstep(vec2(0.08),vec2(0.25),pixel);
    return max(line.x,line.y);
}

void main() {
    vec3 n=abs(faceNormal);
    vec2 coords=n.x>=n.y && n.x>=n.z ? worldPosition.yz : n.y>=n.z ? worldPosition.xz : worldPosition.xy;
    float coverage=max(lines(coords,uGridSize,0.75)*0.55,lines(coords,uMajorSize,1.25));
    float fade=mix(1.0,0.5,smoothstep(16.0,32.0,distance(uEye,worldPosition)));
    float alpha=coverage*fade*uOpacity;
    if(alpha<0.004) discard;
    float luma=dot(textureLod(uScene,gl_FragCoord.xy/uViewSize,5.0).rgb,vec3(0.299,0.587,0.114));
    // 0 on lit surfaces (dark lines), 1 in dark areas (light lines, which need less alpha to read).
    float light=1.0-smoothstep(0.06,0.16,luma);
    fragColor=vec4(vec3(light),alpha*mix(1.0,0.6,light));
}
