#ifndef DAVUD_AREA_LIGHT_FADE_INCLUDED
#define DAVUD_AREA_LIGHT_FADE_INCLUDED


// Assuming uvs = [0..1]
float AreaLightShadowFade(float2 uvs)
{
    const float FADE_START = 0.5;
    // not 1 because the latter edge of the EVSM texels are not sampled anyways due to blur, 
    // so going up to 1 would end the shadow at like 0.95 or something
    // meaning still gonna end sharply
    const float FADE_END = 0.9; 
    
    //move it to NDC
    uvs = uvs * 2 - 1.0;
    const float centerDistance = sqrt(dot(uvs, uvs));
    
    return 1 - smoothstep(FADE_START, FADE_END, abs(centerDistance));
}

float AreaLightShadowFadeAtlas(float2 atlasUV, float2 tileOffset, float2 tileSize)
{
    // [0.45, 0.1] - [0.25, 0] / [0.25, 0.25]
    float2 offset = (atlasUV.xy - tileOffset.xy) / (tileSize.xy);
    return AreaLightShadowFade(offset);
}

#endif

