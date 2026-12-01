#stage compute
#version 430 core
layout(local_size_x=64) in;
struct Spawn {
    vec4 positionStart;
    vec4 velocityLifetime;
    vec4 gravityRotation;
    vec4 sizeSeed;
    vec4 color;
    vec4 timing;
};
struct State {
    vec4 positionAge;
    vec4 velocityLifetime;
    vec4 gravityRotation;
    vec4 sizeSeed;
    vec4 color;
};
layout(std430,binding=0) readonly buffer Births { Spawn births[]; };
layout(std430,binding=1) writeonly buffer Instances { State instances[]; };
uniform uint uCount;
uniform float uTime;
uniform float uStepSquares;
void main() {
    uint i=gl_GlobalInvocationID.x;
    if(i>=uCount)return;
    Spawn birth=births[i];
    float elapsed=max(0.0,uTime-birth.positionStart.w);
    float age=birth.timing.y+elapsed;
    float lifetime=birth.velocityLifetime.w;
    float squareSteps=max(0.0,uStepSquares-birth.timing.x);
    // The sum of squared step lengths preserves semi-implicit CPU integration,
    // including skipped render frames and variable simulation step durations.
    vec3 position=birth.positionStart.xyz+birth.velocityLifetime.xyz*elapsed
        +birth.gravityRotation.xyz*(0.5*(elapsed*elapsed+squareSteps));
    bool alive=birth.timing.z>0.5 && age<lifetime && lifetime>0.0;
    float size=birth.sizeSeed.x;
    if(birth.sizeSeed.w>0.5)size*=max(0.0,1.0-age/max(lifetime,0.000001));
    instances[i].positionAge=vec4(position,age);
    instances[i].velocityLifetime=vec4(birth.velocityLifetime.xyz+birth.gravityRotation.xyz*elapsed,lifetime);
    instances[i].gravityRotation=vec4(birth.gravityRotation.xyz,birth.gravityRotation.w+birth.sizeSeed.z*elapsed);
    instances[i].sizeSeed=vec4(alive ? size : 0.0,birth.sizeSeed.yzw);
    instances[i].color=alive ? birth.color : vec4(0.0);
}
