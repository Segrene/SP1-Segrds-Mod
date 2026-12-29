// Shared solar visibility calculations for the lighting and weather shaders.
// V1 is valid only inside the producing camera. Zero strength means no provider.
#ifndef SP_WORLD_SUN_V1
#define SP_WORLD_SUN_V1
sampler2D _SPWorldSunV1;
float4 _SPWorldSunEyeV1;    // camera relative to the field centre at sea level, 1/span
float4 _SPWorldSunSlopeV1;  // light.xz / light.y, cell size (m), strength

float worldSunShadow(float3 relative)
{
    if (_SPWorldSunSlopeV1.w <= 0) return 0;
    float3 p = relative + _SPWorldSunEyeV1.xyz;
    // Any two points on the same solar ray project to the same sea coordinate.
    float2 delta = (p.xz - p.y * _SPWorldSunSlopeV1.xy) * _SPWorldSunEyeV1.w;
    float edge = max(abs(delta.x),abs(delta.y));
    if (edge >= 0.5) return 0;
    float2 caster = tex2Dlod(_SPWorldSunV1,float4(0.5 + delta,0,0)).rg;
    // Interpolate coverage separately. Filtering unweighted heights would
    // produce a steep false ramp from every cliff edge down to sea level.
    float height = caster.x / max(0.001,caster.y);
    float soft = _SPWorldSunSlopeV1.z + height * 0.0047;
    float under = smoothstep(0,soft,height - max(0,p.y));
    return _SPWorldSunSlopeV1.w * caster.y * under * (1 - smoothstep(0.39,0.5,edge));
}
#endif
