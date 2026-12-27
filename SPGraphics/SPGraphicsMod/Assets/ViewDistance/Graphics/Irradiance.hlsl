#include "Reconstruction/SceneTrace.hlsl"

Texture2D<float4> _WTLight;
float4 _WTMap; // diameter, max distance, ray count, atlas width
float3 _WTLightDir;
int _WTGamma;
float4 _WTEye;
// -1 = sun only, 0 = occlusion, 1 or 2 = diffuse path length.
int _WTDiffuseSteps;

// Palette and ordinary material hits both carry albedo and metalness.
// The uniform fallback (bit 21) has no diffuse response measurement.
bool SurfaceHit(WTHit h) { return (h.tint & ((1u<<22)|(1u<<23)))!=0; }

float3 Response(WTHit h) { return Albedo(h.tint)*NonMetal(h.tint); }

float3 Radiance(WTHit contact, float3 p, float sunVisibility=1)
{
    float2 at=p.xz/_WTMap.x+0.5-contact.normal.xz*(0.65/_WTMap.w);
    if (contact.tint==0 && all(at>=0) && all(at<1))
    {
        float4 c=_WTLight.Load(int3(int2(at*_WTMap.w),0));
        if (c.a>0.01 || any(c.rgb>0.001)) return _WTGamma!=0 ? pow(max(c.rgb,0),2.2) : c.rgb;
    }
    return Albedo(contact.tint)*(0.025+_WTEye.w*(0.36+0.64*sunVisibility*saturate(dot(_WTLightDir,contact.normal))));
}

float3 DiffuseSource(WTHit h, float3 p)
{
    // A lit metal can emit light but does not diffuse incident sunlight.
    return Radiance(h,p)*NonMetal(h.tint)+h.emission;
}

// A miss sets distance to -1. An accepted blocker leaves it at zero.
// Run the cutout test but skip material evaluation on opaque blockers.
float SunVisibility(float3 origin,float nearT,uint mask)
{
    RayDesc ray;
    ray.Origin=origin;
    ray.Direction=_WTLightDir;
    ray.TMin=nearT;
    ray.TMax=_WTMap.y;
    WTHit h=(WTHit)0;
    TraceRay(_WTScene,RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH|RAY_FLAG_SKIP_CLOSEST_HIT_SHADER,mask,0,1,0,ray,h);
    return h.distance<0 ? 1 : 0;
}

// Open sky is not a constant source on the underside of an object.
// Apply the correction only within a few metres of a ground contact.
// The atlas already stores lit radiance. An emitter supplies its own light.
float3 ContactSource(WTHit h,float3 p,float local,float2 sunBias)
{
    if(local<=0)return DiffuseSource(h,p);
    float3 lit=Radiance(h,p)*NonMetal(h.tint);
    if(h.tint!=0 && _WTEye.w>0)
    {
        float sunlight=saturate(dot(_WTLightDir,h.normal));
        if(sunlight>0 && _WTLightDir.y>0.02 && any(lit>0))
        {
            sunlight*=SunVisibility(p+sunBias.x*h.normal,sunBias.y,3);
        }
        float sky=saturate(0.5+0.5*h.normal.y)*lerp(0.18,1,smoothstep(0,1.5,h.distance));
        float3 shaded=Response(h)*(0.025+_WTEye.w*(0.36*sky+0.64*sunlight));
        lit=lerp(lit,shaded,local);
    }
    return lit+h.emission;
}

precise float3 Hemisphere(float3 n, float r2, float theta)
{
    float3 u=normalize(cross(abs(n.z)<0.85 ? float3(0,0,1) : float3(1,0,0),n));
    float sn,cs;
    sincos(theta,sn,cs);
    return n*sqrt(1-r2)+(u*sn+cross(n,u)*cs)*sqrt(r2);
}

float4 Irradiance(uint2 id, float3 start, float3 n, uint count, bool diffuse, uint phase, bool sun, out float shadow,
                  float groundWeight=0, float groundReflectance=1, float closeWeight=0, bool surface=false)
{
    float3 sum=0;
    float ao=0;
    // Phase zero preserves the original deterministic pattern on cuts,
    // spatial-only frames, untracked objects and water.
    uint hash=id.x*1597334677u + id.y*3812015801u;
    hash^=hash>>16;
    hash*=2246822519u;
    hash^=hash>>13;
    precise float angle=6.2831853*frac((hash & 65535u)/65536.0+phase*0.61803399);
    // A shared radial shift makes the whole face brighten and dim in
    // unison, especially under a small emitter. Rotate each pixel's strata
    // independently, retaining centered samples without temporal filtering.
    precise float radial=phase==0 ? 0.5 : frac((hash>>16)/65536.0+phase*0.41421356);
    // The first bounce, shadow and return segment must see the same
    // small gap. A 55 mm offset can cross the floor from either side.
    // Scale the normal lift by eight float epsilons and the minimum
    // ray length by one. Restoring both distant biases at a fixed altitude
    // skipped centimetre gaps even when the camera was inside one.
    float3 mag=abs(start);
    float roundoff=max(mag.x,max(mag.y,mag.z))*1.1920929e-7;
    float2 farBias=float2(0.055,0.05);
    float2 nearBias=clamp(float2(8,1)*roundoff,float2(0.007,0.004),farBias);
    float2 bias=lerp(farBias,nearBias,closeWeight);
    // A sea cell already supplies a raised starting point.
    precise float3 hemi=surface ? start+bias.x*n : start;
    float nearT=bias.y;
    uint directions=_WTDiffuseSteps<0 ? 0u : count;
    for (uint i=0;i<directions;++i)
    {
        precise float theta=angle+2.39996323*i;
        precise float3 v=Hemisphere(n,(i+radial)/count,theta);
        WTHit a=TraceInterval(hemi,v,nearT,_WTMap.y,3);
        if (a.distance<=0) continue;
        float3 p=hemi+a.distance*v;
        if (p.y< -1) continue;
        float att=saturate(1-a.distance/_WTMap.y);
        ao+=att*att;
        if (!diffuse || _WTDiffuseSteps==0) continue;
        float local=groundWeight*(1-smoothstep(1.5,4,a.distance));
        float closeBounce=closeWeight*(1-smoothstep(1.5,4,a.distance));
        float2 sunBias=lerp(float2(0.018,0.018),nearBias,closeBounce);
        float3 color=ContactSource(a,p,local,sunBias);
        if (_WTDiffuseSteps>1)
        {
            float3 bDir=Hemisphere(a.normal,frac(0.381966*i+0.33+phase*0.75487767),theta*2.73);
            float2 bounceBias=lerp(farBias,nearBias,closeBounce);
            precise float3 bStart=p+bounceBias.x*a.normal;
            WTHit b=TraceInterval(bStart,bDir,bounceBias.y,_WTMap.y,3);
            if (b.distance>0 && bStart.y+b.distance*bDir.y>=0)
                color+=0.5*(SurfaceHit(a) ? Response(a) : sqrt(saturate(color)))*
                    ContactSource(b,bStart+b.distance*bDir,local*(1-smoothstep(1.5,4,b.distance)),sunBias)*
                    (1-b.distance/_WTMap.y);
        }
        // The receiver reflects the complete path once, including emitted light.
        sum+=color*att*lerp(1,groundReflectance,local);
    }
    shadow=0;
    float incidence=smoothstep(0,0.48,dot(n,_WTLightDir));
    if (sun && incidence>0 && _WTLightDir.y>0.02)
    {
        WTHit s=TraceInterval(hemi,_WTLightDir,nearT,_WTMap.y,3);
        if (s.distance>0) shadow=incidence*smoothstep(0,0.4,1-s.distance/_WTMap.y);
    }
    precise float visibility=ao/count;
    return float4(sum/count,visibility);
}
