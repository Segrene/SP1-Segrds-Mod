// Shared raster inputs for screen-space and hardware reflections.
struct surface
{
    float4 pos : SV_POSITION;
    float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float3 xzCrest : TEXCOORD2;
};

surface reflectionVert(float4 vertex : POSITION)
{
    surface o;
    float3 localPos;
    float height;
    ExpandAndDisplace(vertex.xz,localPos,o.normal,o.xzCrest.z,height,o.xzCrest.xy);
    float4 wp = mul(unity_ObjectToWorld,float4(localPos,1));
    o.pos = mul(UNITY_MATRIX_VP,wp);
    o.world = wp.xyz;
    return o;
}

float reflectionRay(surface i, out float3 v, out float range, out float state, out float3 n, out float3 r, out float grazing, out float2 ripple)
{
    float3 toEye = _WorldSpaceCameraPos - i.world;
    range = length(toEye);
    v = toEye / max(0.01,range);
    state = _SeaParams2.x;
    float2 xz = i.xzCrest.xy;
    float4 patches = wavePatch(xz);
    float2 detailXZ = detailPoint(xz,patches);
    float2 nearRipples = tex2D(_DetailTex,detailXZ/26 + _RippleOffsets.xy).rg * 2 - 1;
    float2 rot = float2(0.8*detailXZ.x - 0.6*detailXZ.y,0.6*detailXZ.x + 0.8*detailXZ.y);
    float2 farRipples = tex2D(_DetailTex,rot/112 + _RippleOffsets.zw).rg * 2 - 1;
    ripple = nearRipples * (1-smoothstep(100,1100,range)) + farRipples * 0.65;
    ripple += (tex2D(_DetailTex,swellUV(detailXZ + patches.xy*56)).rg * 2 - 1) * smoothstep(400,3500,range);
    ripple += (tex2D(_DetailTex,bankUV(detailXZ + patches.xy*31)).rg * 2 - 1) * smoothstep(1200,8500,range);
    n = normalize(i.normal);
    float2 crest = float2(i.xzCrest.z,0);
    ResolveWaves(xz,range,patches,n,crest);
    n.xz += ripple * (0.104 + 0.17*state) * _Surface.w * (1-smoothstep(0.45,1,range/_Surface.x));
    n = normalize(n);
    r = reflect(-v,n);
    grazing = 1 - saturate(dot(n,v));
    float weight = (0.032 + 0.87 * pow(grazing,3.6)) * _SeaParams.y;
    weight *= (1 - 0.58*state) * (1 - smoothstep(0.55,1,range/_Surface.x));
    weight *= (1 - saturate(crest.x * _SeaParams.x * 3)) * (1 - 0.75*saturate(_SeaParams.w));
    if (weight < 0.012 || r.y < 0.001 || v.y <= 0 || dot(n,v) <= 0) return 0;
    return weight;
}
