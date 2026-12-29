// Shared by the eye march and the Ultra sunlight projection.
#if defined(WW_COMPUTE)
Texture3D<float4> _Noise;
SamplerState sampler_Noise;
#else
sampler3D _Noise;
#endif
float4 _Deck, _Travel, _Sun, _LightGrid;
float4 _WWBelow, _WWReturn; // local light centroid / enabled, uplight / sun visibility
float4 _WWOptics; // multiple scattering, aerial density, daylight, storm fraction

float baseNoise(float3 p)
{
    #if defined(WW_COMPUTE)
    return _Noise.SampleLevel(sampler_Noise,p,0).r;
    #else
    return tex3Dlod(_Noise, float4(p,0)).r;
    #endif
}

float detail(float3 p)
{
    float large = baseNoise(p);
    float medium = baseNoise(p.zxy * 3.27 + large * 0.18);
    float fine = baseNoise(p.yzx * 10.3 + medium * 0.24);
    float n = large * 0.51 + medium * 0.31 + fine * 0.18;
    #if defined(WW_ULTRA)
    // Break up wispy edges without changing weather-cell envelopes or physics.
    n += (baseNoise(p * 23.6 + fine * 0.19) - 0.5) * 0.085;
    #endif
    return n;
}

float deckDensity(float3 uv, float h)
{
    float banks = baseNoise(uv.zxy * 0.36 + 0.26);
    float envelope = min(h * 3.8, (1 - h) * 2.1);
    float amount = envelope + (detail(uv) - 0.50) * 2.25 + (banks - 0.5) * 0.87;
    float threshold = lerp(0.95,0.52,saturate(_Deck.z * 0.74));
    return saturate((amount - threshold) * 4.0) * saturate(min(h,1-h) * 20);
}

float3 billowScale(float invRadius, float invHeight)
{
    return float3(0.47, 0.47 * clamp(invRadius / invHeight, 0.82, 2.8), 0.47);
}

float cellDensity(float3 p, float3 q)
{
    return saturate((0.78 - dot(p,p) + (detail(q) - 0.5) * 2.05) * 4.6);
}
