#include "SurfaceLighting.hlsl"

float3 _WTX, _WTY, _WTZ;
float4 _SPGFull, _SPGWaveSize, _SPGFog, _SPGClip;
Texture2D<float> _SPGSurfaceDepth;
Texture2D<float4> _SPGWave;
RWTexture2D<float4> _SPGSurfaceOut, _SPGGuideOut;

float2 EncodeNormal(float3 n)
{
    n/=dot(abs(n),float3(1,1,1));
    return n.z>=0 ? n.xy : (1-abs(n.yx))*float2(n.x>=0 ? 1 : -1,n.y>=0 ? 1 : -1);
}

// World and near ray generation share the math, never the dispatch bindings.
void TraceSurface()
{
    uint2 id=DispatchRaysIndex().xy;
    _SPGSurfaceOut[id]=0;
    _SPGGuideOut[id]=0;
    float depth=_SPGSurfaceDepth.Load(int3(id,0));
    float reach=SurfaceReach(_WTMap.xy);
    if(!(depth>0.01 && depth<reach))return;

    // Both the raster copy and this primary ray use a real input pixel
    // centre, including on odd-sized targets and steeply inclined panels.
    uint2 dims=DispatchRaysDimensions().xy;
    uint2 samplePixel=((2*id+1)*(uint2)_SPGFull.xy)/(2*dims);
    float2 uv=(float2(samplePixel)+0.5)*_SPGFull.zw;
    float2 ndc=2*uv-1;
    precise float3 view=_WTZ+_WTX*ndc.x+_WTY*ndc.y;
    float scale=length(view);
    float range=depth*scale;
    if(range>=reach)return;
    float3 ray=view/scale;
    float3 eye=_WTEye.xyz;

    // Tides owns its displaced surface. A valid seed behind an opaque
    // hull is not a reason to discard the hull's own reflection.
    if(_SPGWaveSize.z>0 && abs(eye.y+range*ray.y)<14)
    {
        float4 wave=_SPGWave.Load(int3(uv*_SPGWaveSize.xy,0));
        if(wave.w>=1 && length(wave.xyz)<=range+0.02)return;
    }
    WTHit h;
    bool moving;
    if(!SurfaceReceiver(eye,ray,range,_SPGClip.xy*scale,h,moving))return;
    float3 response=SurfaceResponse(h,ray);
    float alpha=max(response.r,max(response.g,response.b));
    if(alpha<0.006)return;

    // A valid guide with zero radiance means a sky miss. It participates
    // in the roughness filter with zero alpha rather than extending a hit
    // indefinitely over the sky. No history survives a cut or a rebase.
    float3 face=SurfaceFace(h);
    _SPGGuideOut[id]=float4(EncodeNormal(face),depth,h.roughness);
    float3 p=eye+h.distance*ray;
    float3 reflection=reflect(ray,h.normal);
    // Never derive the local origin from an already rounded atlas hit.
    float3 local=_SPGRelativeEye.xyz+h.distance*ray;
    float4 incident=SurfaceIncident(p,local,moving,face,reflection,reach);
    // ForwardBase remaps D3D clip z from the active lens's near plane
    // to its far plane. Use the same coordinate only for probe correction.
    float fogDistance=max(0,depth-_SPGClip.x)*_SPGClip.y/(_SPGClip.y-_SPGClip.x);
    float density=fogDistance*_SPGFog.w;
    float visibility=saturate(fogDistance*_SPGFog.x+_SPGFog.y)*exp(-fogDistance*_SPGFog.z-density*density);
    float confidence=incident.a*visibility*(1-smoothstep(0.78,1,range/reach));
    if(confidence<=0)return;
    float3 environment=SurfaceEnvironment(h,p,reflection);
    float3 delta=(WorkingColour(incident.rgb)-environment)*response;
    if(all(isfinite(delta)))_SPGSurfaceOut[id]=float4(clamp(delta,-65504,65504),alpha)*confidence;
}
