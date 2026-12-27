#ifndef SPG_STOCK_PAINT
#define SPG_STOCK_PAINT
#include "UnityPBSLighting.cginc"

// Stock diffuse materials receive less sky fill than Standard in shade.
// Preserve that balance under overcast skies without dimming the floodlights.
inline void StockSky(inout UnityGI gi)
{
    #if defined(UNITY_PASS_FORWARDBASE)
        half daylight=dot(gi.light.color,half3(0.2126,0.7152,0.0722));
        gi.indirect.diffuse*=lerp(0.34,0.80,smoothstep(0.24,1.20,daylight));
    #endif
}

// Keep grazing sky reflection out of matte stock paint. Polished metal and
// glass retain the full response, as do additional passes for nearby lights.
inline half4 StockPaint(SurfaceOutputStandard s,float3 viewDir,UnityGI gi)
{
    half4 lit=LightingStandard(s,viewDir,gi);
    #if defined(UNITY_PASS_FORWARDBASE)
        half3 matte=s.Albedo*(gi.indirect.diffuse+gi.light.color*saturate(dot(s.Normal,gi.light.dir)));
        half gloss=smoothstep(0.45,0.80,s.Smoothness);
        lit.rgb=lerp(matte,lit.rgb,lerp(0.08,1,gloss));
    #endif
    return lit;
}
#endif
