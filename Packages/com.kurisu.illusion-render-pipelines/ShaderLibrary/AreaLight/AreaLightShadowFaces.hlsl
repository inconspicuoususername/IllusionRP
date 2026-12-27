#ifndef ILLUSION_AREA_LIGHT_SHADOW_FACES_INCLUDED
#define ILLUSION_AREA_LIGHT_SHADOW_FACES_INCLUDED

// Number of shadow maps of a light that covers its whole front side, see AreaLightShadowFaces.cs.
#define AREA_LIGHT_SHADOW_FACE_COUNT 5

// Which of the light's five shadow maps shows a point: the one facing the axis the point is farthest along.
// lightToPoint starts at the center of the light. Points behind the light get a side face, but receive no light anyway.
// Keep the order in sync with AreaLightShadowFaces.cs.
int SelectAreaLightShadowFace(float3 lightToPoint, float3 lightRight, float3 lightUp, float3 lightForward)
{
    float alongRight = dot(lightToPoint, lightRight);
    float alongUp = dot(lightToPoint, lightUp);
    float alongForward = dot(lightToPoint, lightForward);

    if (alongForward >= max(abs(alongRight), abs(alongUp)))
        return 0;
    if (abs(alongRight) >= abs(alongUp))
        return alongRight >= 0 ? 1 : 2;
    return alongUp >= 0 ? 3 : 4;
}

#endif
