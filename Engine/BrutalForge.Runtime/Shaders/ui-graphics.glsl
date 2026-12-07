#stage vertex
#version 330 core
// Dear ImGui drawn through the graphics layer (UiGraphicsRenderer), on OpenGL and Vulkan. UI_TEXT: the chromatic text
// effect (TextShader, as ui-text.glsl); UI_SCANLINES: the scanline panel (ScanlineShader, as ui-scanlines.frag); neither:
// plain texture times vertex colour (ui-plain.frag).
layout(location = 0) in vec2 aPosition;
layout(location = 1) in vec2 aUv;
layout(location = 2) in vec4 aColor;
uniform vec4 uDisplay;    // position xy, size zw
out vec2 vUv;
out vec4 vColor;
void main() {
    vec2 p = (aPosition - uDisplay.xy) / uDisplay.zw;
    gl_Position = vec4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
    vUv = aUv;
    vColor = aColor;
}

#stage fragment
#version 330 core
in vec2 vUv;
in vec4 vColor;
uniform vec4 uTiming;     // x time
uniform vec4 uBackground;
uniform vec4 uLineColor;
uniform vec4 uLines;      // line count, band width, scroll speed, flicker amount
uniform vec4 uNoise;      // amount, scale, speed xy
uniform vec4 uMisc;       // x opacity
uniform sampler2D uTexture;
layout(location = 0) out vec4 pixel;

#if defined(UI_SCANLINES)
float randomValue(vec2 p) {
    return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453);
}
float simpleNoise(vec2 uv) {
    vec2 cell = floor(uv);
    vec2 blend = fract(uv);
    blend = blend * blend * (3.0 - 2.0 * blend);
    float lower = mix(randomValue(cell), randomValue(cell + vec2(1, 0)), blend.x);
    float upper = mix(randomValue(cell + vec2(0, 1)), randomValue(cell + vec2(1, 1)), blend.x);
    return mix(lower, upper, blend.y);
}
#endif

void main() {
#if defined(UI_TEXT)
    // ChromaticSDF's three phase-shifted orbiting channels over ImGui's coverage glyphs.
    vec2 texel = 1.0 / vec2(textureSize(uTexture, 0));
    float t = uTiming.x * 2.0;
    float spread = 0.65 + 0.35 * sin(t * 0.7);
    vec3 a = vec3(
        texture(uTexture, vUv + vec2(sin(t), cos(t)) * texel * spread).a,
        texture(uTexture, vUv + vec2(sin(t + 2.094), cos(t + 2.094)) * texel * spread).a,
        texture(uTexture, vUv + vec2(sin(t + 4.188), cos(t + 4.188)) * texel * spread).a);
    float center = texture(uTexture, vUv).a;
    float alpha = max(center, max(a.r, max(a.g, a.b)));
    vec3 rgb = max(a, vec3(center * 0.8)) / max(alpha, 0.0001);
    pixel = vec4(rgb * vColor.rgb, alpha * vColor.a);
#elif defined(UI_SCANLINES)
    float time = uTiming.x;
    float phase = fract(vUv.y * uLines.x - time * uLines.z);
    float pulse = 0.6 + 0.4 * sin(sin(time) * uLines.z);
    pulse = mix(1.0, pulse, clamp(uLines.w, 0.0, 1.0));
    float scanline = step(phase, uLines.y) * pulse;
    float grain = simpleNoise(time * uNoise.zw * uNoise.y);
    float strength = mix(scanline, grain, clamp(uNoise.x, 0.0, 1.0));
    float lineAlpha = clamp(uLineColor.a * strength, 0.0, 1.0);
    float backgroundAlpha = clamp(uBackground.a, 0.0, 1.0);
    float alpha = lineAlpha + backgroundAlpha * (1.0 - lineAlpha);
    vec3 premultiplied = uLineColor.rgb * lineAlpha + uBackground.rgb * backgroundAlpha * (1.0 - lineAlpha);
    vec3 color = premultiplied / max(alpha, 0.00001);
    pixel = vec4(color * vColor.rgb, alpha * vColor.a * uMisc.x);
#else
    pixel = vColor * texture(uTexture, vUv);
#endif
}
