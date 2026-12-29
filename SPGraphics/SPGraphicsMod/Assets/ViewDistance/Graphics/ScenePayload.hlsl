#ifndef SPG_SCENE_PAYLOAD
#define SPG_SCENE_PAYLOAD

// Keep the 44-byte payload identical in hit, miss and ray generation.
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
    // Unified camera query only. A packed copy of the rigid key and
    // receiver classification leaves both face and emission intact.
    uint receiver;
};

static const uint SPGRequestShadingNormal=0xffffffffu;
// Keep the real emission for camera paths, including smooth paint.
static const uint SPGRequestPhoto=0xfffffffeu;
static const uint SPGRequestPane=0xfffffffdu;
static const uint SPGRequestUnified=0xfffffffcu;
static const uint SPGFaceTag=1u<<30;

uint PackReceiver(uint motion,float3 probe)
{
    return (motion&1023u)|(((uint)probe.x&7u)<<10)|(((uint)probe.y&15u)<<13)
        |((uint)round(saturate(probe.z)*32767)<<17);
}

float3 UnpackProbe(uint info)
{
    return float3((info>>10)&7u,(info>>13)&15u,(info>>17)*(1.0/32767.0));
}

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
