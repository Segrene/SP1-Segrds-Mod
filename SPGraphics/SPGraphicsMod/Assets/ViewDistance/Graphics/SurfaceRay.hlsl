// Shared by the opaque reflection pass and RR material guides. Both
// callers include Reconstruction/SceneTrace.hlsl before this file.
float4 _SPGRelativeEye;

// Masks 1 and 2 retain the atlas frame used by GI and water. At altitude
// mask 4 contains the same moving meshes relative to one shared camera
// anchor. Translation preserves t. Select the nearest physical hit before
// testing material eligibility or emission.
// Authored opaque fittings deliberately do not cast shadows. Only
// secondary surface rays (including RR distances) can see their masks.
// See DxrTerrain.SceneMask. Sun, GI, water and primary queries retain 1/2/4.
uint SurfaceMask(uint bits,bool fixtures)
{
    return fixtures ? (bits|(bits<<3)) : bits;
}

WTHit SurfaceInterval(float3 atlas,float3 local,float3 ray,float lo,float hi,
                      uint request,bool fixtures,out bool moving)
{
    moving=false;
    [branch] if(_SPGRelativeEye.w==0)
        return TraceInterval(atlas,ray,lo,hi,SurfaceMask(3,fixtures),request);

    WTHit mobile=TraceInterval(local,ray,lo,hi,SurfaceMask(4,fixtures),request);
    float end=mobile.distance>0 ? mobile.distance : hi;
    if(end>lo)
    {
        WTHit fixedHit=TraceInterval(atlas,ray,lo,end,SurfaceMask(1,fixtures),request);
        if(fixedHit.distance>0)return fixedHit;
    }
    moving=mobile.distance>0;
    return mobile;
}

float SurfaceReach(float2 map)
{
    return min(map.x*0.45,map.y);
}

float SurfaceWindow(float range)
{
    return clamp(0.001*range,0.008,0.35);
}

// Ask for the interpolated shading normal and the packed geometric face
// in one query. Only the primary hit is clipped to the camera frustum.
WTHit SurfacePrimary(float3 eye,float3 ray,float range,float window,float2 limits,out bool moving)
{
    // A visible raster sample can lie exactly on a clip plane. Roundoff
    // at a strict ray endpoint must not drop that sample from just one
    // pass. Pad only the frustum, never the depth window or secondary ray.
    float lo=max(max(0.01,range-window),limits.x-0.001);
    float hi=min(range+window,limits.y+0.001);
    if(hi<=lo){moving=false;return (WTHit)0;}
    return SurfaceInterval(eye,_SPGRelativeEye.xyz,ray,lo,hi,SPGRequestShadingNormal,false,moving);
}

float SurfaceBias(float3 p)
{
    float3 magnitude=abs(p);
    float span=max(magnitude.x,max(magnitude.y,magnitude.z));
    return max(0.002,span*0.0000006);
}

// Use the geometric face for the lift and the shading normal for the
// reflected direction. The reported distance is measured from this lift.
WTHit ReflectedSurface(float3 p,float3 local,bool moving,float3 face,float3 direction,float reach,
                       out float3 start,out float3 localStart,out bool secondaryMoving)
{
    float bias=SurfaceBias(moving ? local : p);
    start=p+face*bias;
    localStart=local+face*bias;
    WTHit h=SurfaceInterval(start,localStart,direction,bias,reach,0,true,secondaryMoving);
    // The sea is not an opaque mesh in the ray scene. Do not reflect
    // the submerged seafloor through the stock or displaced surface.
    if(h.distance>0 && p.y>=0 && start.y+direction.y*h.distance< -1)h.distance=-1;
    return h;
}
