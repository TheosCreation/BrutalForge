#ifndef BRUTALFORGE_3D_LIGHTING_GLSL
#define BRUTALFORGE_3D_LIGHTING_GLSL

float brutalLambertDiffuse(vec3 unitNormal,vec3 lightDirection) {
    return max(dot(unitNormal,normalize(lightDirection)),0.0);
}

float brutalSpotFalloff(vec3 unitRayDirection,vec3 unitSpotDirection,float outerCosine,float innerCosine) {
    return smoothstep(outerCosine,innerCosine,dot(unitRayDirection,unitSpotDirection));
}

float brutalQuadraticFalloff(float distanceToLight,float quadraticAttenuation) {
    return 1.0/(1.0+distanceToLight*distanceToLight*quadraticAttenuation);
}

#endif
