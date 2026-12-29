#include "../ScenePayload.hlsl"
RaytracingAccelerationStructure _WTScene;

[shader("miss")]
void WTMiss(inout WTHit hit)
{
    hit.distance = -1;
    hit.normal = 0;
    hit.tint = 0;
    hit.motionKey = 0;
    hit.receiver = 0;
    hit.roughness = 1;
    hit.emission = 0;
}

WTHit TraceInterval(float3 p, float3 v, float nearT, float farT, uint mask, uint request)
{
    RayDesc ray;
    ray.Origin = p;
    ray.Direction = v;
    ray.TMin = nearT;
    ray.TMax = farT;
    WTHit hit = (WTHit)0;
    hit.motionKey=request;
    TraceRay(_WTScene, RAY_FLAG_NONE, mask, 0, 1, 0, ray, hit);
    return hit;
}

WTHit TraceInterval(float3 p, float3 v, float nearT, float farT, uint mask)
{
    return TraceInterval(p,v,nearT,farT,mask,0);
}

WTHit TraceScene(float3 p,float3 v,float radius,uint mask)
{
    return TraceInterval(p,v,0.05,radius,mask);
}

float3 Albedo(uint tint)
{
    float3 rgb=tint==0 ? 0.48 : float3((tint>>14)&127,(tint>>7)&127,tint&127)/127.0;
    return pow(rgb,2.2);
}

float NonMetal(uint tint) { return 1.0-(tint>>24)/255.0; }
