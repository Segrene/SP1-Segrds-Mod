#include "Irradiance.hlsl"
#include "SurfaceRay.hlsl"

TextureCube<float4> _SPGProbe0, _SPGProbe1, _SPGProbe2, _SPGProbe3;
SamplerState sampler_SPGProbe0;
float4 _SPGProbeData[16], _SPGAmbient[6];

// Query a visible opaque receiver in the current scene. A depth
// interval avoids a full camera ray, and rejects unsupported meshes in
// front of the reflector. Uniform fallback tints have no measured finish.
bool SurfaceReceiver(float3 eye,float3 ray,float range,float2 limits,out WTHit h,out bool moving)
{
    float window=SurfaceWindow(range);
    h=SurfacePrimary(eye,ray,range,window,limits,moving);
    return h.distance>0 && SurfaceHit(h) && h.emission.x>0 && abs(h.distance-range)<window &&
        dot(h.normal,h.normal)>0.9;
}

float3 WorkingColour(float3 c)
{
    return _WTGamma!=0 ? pow(max(0,c),1/2.2) : c;
}

float3 ProbeColour(int index,float3 p,float3 direction,float mip)
{
    int start=index*4;
    float4 origin=_SPGProbeData[start+1];
    if(origin.w>0)
    {
        float3 lo=_SPGProbeData[start+2].xyz;
        float3 hi=_SPGProbeData[start+3].xyz;
        float3 t=lerp(p-lo,hi-p,step(0,direction))/max(0.00001,abs(direction));
        float3 projected=p-origin.xyz+direction*min(t.x,min(t.y,t.z));
        if(dot(projected,projected)>1e-10)direction=projected;
    }
    float4 env;
    [branch] if(index==0)env=_SPGProbe0.SampleLevel(sampler_SPGProbe0,direction,mip);
    else if(index==1)env=_SPGProbe1.SampleLevel(sampler_SPGProbe0,direction,mip);
    else if(index==2)env=_SPGProbe2.SampleLevel(sampler_SPGProbe0,direction,mip);
    else env=_SPGProbe3.SampleLevel(sampler_SPGProbe0,direction,mip);
    float4 hdr=_SPGProbeData[start];
    float alpha=max(0,1+hdr.w*(env.a-1));
    return env.rgb*(hdr.x*(_WTGamma!=0 ? alpha : pow(alpha,hdr.y)));
}

// Estimate the indirect specular already present on the Forward target.
// The primary hit carries the material class, cube pair and first weight.
float3 SurfaceEnvironment(WTHit h,float3 p,float3 direction)
{
    int pair=(int)h.emission.y;
    float mip=6*h.roughness*(1.7-0.7*h.roughness);
    float3 e=ProbeColour(pair&3,p,direction,mip);
    [branch] if(h.emission.z<0.99999)
        e=lerp(ProbeColour(pair>>2,p,direction,mip),e,h.emission.z);
    // StockPaint limits sky reflection to a fraction of the ambient
    // irradiance on concrete, steel and glazing. Do not remove a full
    // bright sky probe where the raster material already suppressed it.
    int kind=(int)h.emission.x;
    if((kind>=2 && kind<=4) || kind==6)
    {
        float3 n=h.normal;
        float3 sky=_SPGAmbient[n.x>=0 ? 0 : 1].rgb*(n.x*n.x)+
                   _SPGAmbient[n.y>=0 ? 2 : 3].rgb*(n.y*n.y)+
                   _SPGAmbient[n.z>=0 ? 4 : 5].rgb*(n.z*n.z);
        // Hull and cable diffuse adjustments happen after the probe cap.
        if(kind!=6)sky*=lerp(0.34,0.80,smoothstep(0.24,1.20,_WTEye.w));
        e=min(e,max(0,sky)*(kind==3 ? 0.80 : kind==4 ? 0.12 : 0.09));
        if(kind==2 || kind==6)e*=saturate(WorkingColour(Albedo(h.tint))*2);
    }
    return e;
}

float3 SurfaceResponse(WTHit h,float3 ray)
{
    // Match Forward Standard's indirect BRDF in the camera's working space,
    // including the gamma-space dielectric value and roughness reduction.
    float grazing=pow(1-saturate(dot(-ray,h.normal)),5);
    float dielectric=_WTGamma!=0 ? 0.220916 : 0.04;
    float nonMetal=NonMetal(h.tint);
    float3 f0=lerp(WorkingColour(Albedo(h.tint)),dielectric,nonMetal);
    float r=h.roughness;
    float f90=saturate(2-r-(1-dielectric)*nonMetal);
    float3 fresnel=lerp(f0,f90,grazing);
    fresnel*=_WTGamma!=0 ? 1-0.28*r*r*r : rcp(1+r*r*r*r);
    if(h.emission.x>=2)fresnel*=lerp(0.08,1,smoothstep(0.45,0.80,1-r));
    // Very broad lobes remain with the raster environment. Fade the
    // contribution continuously as the finite reflection kernel saturates.
    return fresnel*(1-smoothstep(0.18,0.74,h.roughness));
}

// Match the water and indirect-light paths for lit atlas hits, material
// colour, sunlight and emission. Preserve the raster sky on a miss.
float4 SurfaceIncident(float3 p,float3 local,bool moving,float3 n,float3 direction,float reach)
{
    float3 start,localStart;
    bool secondaryMoving;
    WTHit h=ReflectedSurface(p,local,moving,n,direction,reach,start,localStart,secondaryMoving);
    if(h.distance<=0)return 0;
    precise float3 contact=start+direction*h.distance;
    float visibility=1;
    // An atlas value is already lit. Test the direct term on a material
    // hit, leaving sky fill and self-emission independent of the blocker.
    [branch] if(h.tint!=0 && _WTEye.w>0 && _WTLightDir.y>0.02 && dot(_WTLightDir,h.normal)>0)
    {
        precise float3 localContact=localStart+direction*h.distance;
        float bias=SurfaceBias(secondaryMoving ? localContact : contact);
        float3 lift=h.normal*bias;
        if(_SPGRelativeEye.w==0)
            visibility=SunVisibility(contact+lift,bias,3);
        else
        {
            visibility=SunVisibility(localContact+lift,bias,4);
            if(visibility>0)visibility=SunVisibility(contact+lift,bias,1);
        }
    }
    float3 colour=Radiance(h,contact,visibility)+h.emission;
    float confidence=1-smoothstep(0.75,1,h.distance/reach);
    return float4(colour,confidence);
}
