#version 410 core
in vec2 FragUV;
in vec4 FragColor;
out vec4 OutColor;
uniform float uTime;
uniform vec2 uDisplayPos;
uniform vec2 uDisplaySize;
uniform vec4 uBackground;
uniform vec4 uLineColor;
uniform float uLineCount;
uniform float uBandWidth;
uniform float uScrollSpeed;
uniform float uFlickerAmount;
uniform float uNoiseAmount;
uniform float uNoiseScale;
uniform vec2 uNoiseSpeed;
uniform float uOpacity;

float randomValue(vec2 p) {
    return fract(sin(dot(p,vec2(12.9898,78.233)))*43758.5453);
}

float simpleNoise(vec2 uv) {
    vec2 cell=floor(uv);
    vec2 blend=fract(uv);
    blend=blend*blend*(3.0-2.0*blend);
    float lower=mix(randomValue(cell),randomValue(cell+vec2(1,0)),blend.x);
    float upper=mix(randomValue(cell+vec2(0,1)),randomValue(cell+vec2(1,1)),blend.x);
    return mix(lower,upper,blend.y);
}

void main() {
    float phase=fract(FragUV.y*uLineCount-uTime*uScrollSpeed);
    float pulse=0.6+0.4*sin(sin(uTime)*uScrollSpeed);
    pulse=mix(1.0,pulse,clamp(uFlickerAmount,0.0,1.0));
    float scanline=step(phase,uBandWidth)*pulse;
    float noise=simpleNoise(uTime*uNoiseSpeed*uNoiseScale);
    float strength=mix(scanline,noise,clamp(uNoiseAmount,0.0,1.0));

    float lineAlpha=clamp(uLineColor.a*strength,0.0,1.0);
    float backgroundAlpha=clamp(uBackground.a,0.0,1.0);
    float alpha=lineAlpha+backgroundAlpha*(1.0-lineAlpha);
    vec3 premultiplied=uLineColor.rgb*lineAlpha+uBackground.rgb*backgroundAlpha*(1.0-lineAlpha);
    vec3 color=premultiplied/max(alpha,0.00001);
    OutColor=vec4(color*FragColor.rgb,alpha*FragColor.a*uOpacity);
}
