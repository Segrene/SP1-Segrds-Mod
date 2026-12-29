#ifndef SPG_THIN_GLASS
#define SPG_THIN_GLASS
// Player panes only, in a separate mask centred near the camera.
// The flight atlas, opaque masks and the optional high-altitude copy
// retain their original meanings. Offset is eye - pane anchor.
float4 _SPGGlassEye;

WTHit GlassInterval(float3 p,float3 d,float lo,float hi)
{
    WTHit h=(WTHit)0;
    if(_SPGGlassEye.w<=0 || hi<=lo)return h;
    return TraceInterval(p+_SPGGlassEye.xyz,d,lo,hi,128,SPGRequestPane);
}

float GlassResponse(WTHit h,float3 d,out float3 transmission,out float3 shift)
{
    // An 8 mm acrylic sheet with parallel interfaces. Follow Snell's law
    // inside, then emerge parallel to the incident ray. Absorption uses the
    // optical distance through the sheet, including oblique incidence.
    float3 t=refract(d,h.normal,1.0/1.49);
    float path=rcp(max(.1,-dot(h.normal,t)));
    shift=.008*path*t;
    transmission=exp(-h.emission*path);
    float x=saturate(1+dot(d,h.normal));
    return lerp(.03873,1,x*x*x*x*x);
}

float3 GlassVisibility(float3 p,float3 d,float lo,float hi)
{
    float3 weight=1;
    [branch] if(_SPGGlassEye.w>0)
    {
        [loop] for(uint i=0;i<4;i++)
        {
            WTHit h=GlassInterval(p,d,lo,hi);
            if(h.distance<=0)break;
            float3 transmission,shift;
            float f=GlassResponse(h,d,transmission,shift);
            weight*=transmission*(1-f);
            lo=h.distance+.002;
        }
    }
    return weight;
}
#endif
