#include "SurfaceLighting.hlsl"
#include "ThinGlass.hlsl"

float3 _WTX,_WTY,_WTZ;
float4 _SPGClip;
RWTexture2D<float4> _SPGReflectionOut,_SPGFilterOut;

void TraceGlass()
{
    uint2 id=DispatchRaysIndex().xy;
    float2 uv=(float2(id)+.5)/float2(DispatchRaysDimensions().xy);
    float2 xy=2*uv-1;
    float3 view=_WTZ+xy.x*_WTX+xy.y*_WTY;
    float scale=length(view);
    float3 ray=view/scale;
    float lo=max(.001,_SPGClip.x*scale-.0001);
    float hi=min(_SPGClip.y*scale,SurfaceReach(_WTMap.xy));
    float3 light=0,transmit=1;
    float2 bend=0;
    [loop] for(uint i=0;i<4;i++)
    {
        WTHit pane=GlassInterval(0,ray,lo,hi);
        if(pane.distance<=0)break;
        // Raster depth rejects the front of the first pane. A second sheet
        // must not attenuate the seat or a panel between the two.
        if(i==0 && pane.distance+.001<hi)
        {
            bool moving;
            WTHit opaque=SurfaceInterval(_WTEye.xyz,_SPGRelativeEye.xyz,ray,pane.distance+.001,hi,0,false,moving);
            if(opaque.distance>0)hi=opaque.distance;
        }
        float3 p=ray*pane.distance;
        float3 transmission,shift;
        float f=GlassResponse(pane,ray,transmission,shift);
        float3 dir=reflect(ray,pane.normal);
        float4 hit=SurfaceIncident(_WTEye.xyz+p,_SPGRelativeEye.xyz+p,_SPGRelativeEye.w>0,
            SurfaceFace(pane),dir,SurfaceReach(_WTMap.xy));
        float3 sky=ProbeColour(0,_WTEye.xyz+p,dir,0);
        if(_WTGamma!=0)sky=pow(max(0,sky),2.2);
        light+=transmit*f*lerp(sky,hit.rgb,hit.w);
        transmit*=transmission*(1-f);
        // Approximate projection of the emerging parallel ray. The actual
        // camera colour, including scenery outside the RTAS, is retained.
        float3 forward=normalize(cross(_WTX,_WTY));
        float3 offset=shift-view*dot(forward,shift);
        float2 slope=float2(dot(offset,_WTX)/dot(_WTX,_WTX),dot(offset,_WTY)/dot(_WTY,_WTY));
        bend+=.5*slope/max(.45,pane.distance/scale);
        lo=pane.distance+.002;
    }
    bend=clamp(bend,-.005,.005);
    _SPGReflectionOut[id]=float4(light,bend.x);
    _SPGFilterOut[id]=float4(transmit,bend.y);
}
