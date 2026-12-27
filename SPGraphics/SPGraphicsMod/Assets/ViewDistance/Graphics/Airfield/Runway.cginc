#ifndef SPG_RUNWAY
#define SPG_RUNWAY
// Project the active pack's fixture rows on the paving. Coordinates are
// local metres from the same datum in the raster and ray paths.
float4 _RunwayBounds; // Inner and outer half-widths, near and far ends.
float4 _RunwayEdge, _RunwayTaxi; // Half-width, first light, spacing, near limit.
float4 _RunwayLanes; // Far limits, taxiway centre, adjacent slab gain.
float4 _RunwayEdgeTint, _RunwayTaxiTint;
float SPGRunwayMask(float2 uv)
{
    return (1-smoothstep(_RunwayBounds.x,_RunwayBounds.y,abs(uv.x)))*
        step(_RunwayBounds.z,uv.y)*step(uv.y,_RunwayBounds.w);
}
float3 SPGRowSpill(float2 uv,float4 row,float endPoint,float4 tint,float decay)
{
    float pitch=max(0.001,row.z);
    float dz=(frac((uv.y-row.y)/pitch+0.5)-0.5)*pitch;
    float dx=abs(uv.x)-row.x;
    return step(row.w,uv.y)*step(uv.y,endPoint)*tint.rgb*tint.w/(1+decay*(dz*dz+dx*dx));
}
float3 SPGRunwaySpill(float2 uv)
{
    return SPGRowSpill(uv,_RunwayEdge,_RunwayLanes.x,_RunwayEdgeTint,0.55)
         + SPGRowSpill(uv-float2(_RunwayLanes.z,0),_RunwayTaxi,_RunwayLanes.y,_RunwayTaxiTint,0.7);
}
#endif
