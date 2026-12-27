#ifndef SPG_SCENE_PAYLOAD
#define SPG_SCENE_PAYLOAD

// Keep the 40-byte payload identical in hit, miss and ray generation.
// Ordinary queries pass zero and receive a geometric normal and motion key.
// A specular receiver requests an interpolated normal instead. In that case
// the optional packed face occupies the key and emission carries the
// receiver's probe choice. The raster pass retains the original emission.
struct WTHit
{
    float distance;
    float3 normal;
    uint tint;
    float3 emission;
    uint motionKey;
    float roughness;
};

static const uint SPGRequestShadingNormal=0xffffffffu;
static const uint SPGFaceTag=1u<<30;

uint SurfaceFaceKey(float3 normal)
{
    uint3 face=(uint3)round(saturate(normal*0.5+0.5)*1023);
    return SPGFaceTag|(face.z<<20)|(face.y<<10)|face.x;
}

float3 SurfaceFace(WTHit h)
{
    uint k=h.motionKey;
    if((k&SPGFaceTag)==0)return h.normal;
    return normalize(float3(k&1023u,(k>>10)&1023u,(k>>20)&1023u)*(2.0/1023.0)-1);
}

#endif
