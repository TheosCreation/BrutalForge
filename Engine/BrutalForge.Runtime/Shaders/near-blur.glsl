#stage Vertex
#version 410 core
out vec2 uv;
void main(){ vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);uv=p;gl_Position=vec4(p*2.0-1.0,0,1); }

#stage Fragment
#version 410 core
// Near depth of field for the primitive presenter (Camera.NearBlur). Each pixel's
// blur radius grows as its depth falls below uDistance. Gathering a sample only
// when that sample's own radius reaches this pixel lets near edges spill softly
// over the sharp background behind them.
in vec2 uv;
out vec4 pixel;
uniform sampler2D uColor,uDepth;
uniform vec2 uTexel;
uniform float uNear,uFar,uDistance,uRadius;
float radiusAt(vec2 at){
    float d=texture(uDepth,at).r*2.0-1.0;
    float z=2.0*uNear*uFar/(uFar+uNear-d*(uFar-uNear));
    return clamp(1.0-z/uDistance,0.0,1.0)*uRadius;
}
void main(){
    const int taps=24;
    vec4 sum=texture(uColor,uv);
    float weight=1.0;
    for(int i=0;i<taps;i++){
        // Golden-angle spiral covers the disc evenly.
        float r=sqrt((float(i)+.5)/float(taps))*uRadius;
        float a=float(i)*2.39996;
        vec2 offset=vec2(cos(a),sin(a))*r;
        vec2 at=uv+offset*uTexel;
        float w=step(r,radiusAt(at));
        sum+=texture(uColor,at)*w;
        weight+=w;
    }
    pixel=sum/weight;
}
