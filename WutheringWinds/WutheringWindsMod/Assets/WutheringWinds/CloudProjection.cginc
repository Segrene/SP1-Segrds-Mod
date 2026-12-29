#include "CloudDensity.cginc"
int _CasterCount;
float4 _Casters[42], _CasterShapes[42];

float4 sunlightAt(float2 uv)
{
    float2 xz = (uv - 0.5) * _LightGrid.z + _LightGrid.xy;
    float3 origin = float3(xz.x,-_LightGrid.w,xz.y);
    float3 sun = _Sun.xyz;
    float optical = 0, altitude = 0, extent = 0;
    [loop] for (int j=0; j<_CasterCount; j++)
    {
        float4 cell = _Casters[j], shape = _CasterShapes[j];
        float3 invR = float3(cell.w,shape.x,cell.w);
        float3 o = (origin - cell.xyz) * invR, v = sun * invR;
        float a = dot(v,v), b = dot(o,v);
        float det = b*b - a*(dot(o,o)-1.33);
        if (det <= 0) continue;
        float halfChord = sqrt(det);
        float begin = max(0,(-b-halfChord)/a), end = (-b+halfChord)/a;
        if (begin >= end) continue;
        float stepM = (end-begin)/10;
        float3 scale = billowScale(cell.w,shape.x);
        float sum = 0;
        [loop] for(int k=0; k<10; k++)
        {
            float3 p = o + v * (begin + (k + 0.5) * stepM);
            sum += cellDensity(p,p*scale + shape.y);
        }
        float tau = sum * stepM * cell.w * shape.z * 7.8;
        optical += tau;
        altitude += tau * (begin+end) * 0.5 * sun.y;
        extent += tau * (end-begin) * 0.5 * sun.y;
    }
    float deckTau = 0;
    if (_Deck.z > 0.002)
    {
        float thickness = _Deck.y - _Deck.x;
        [loop] for (int m=0; m<16; m++)
        {
            float h = (m+0.5)/16;
            float3 pos = origin + sun * ((_Deck.x + _LightGrid.w + h * thickness) / sun.y);
            deckTau += deckDensity((pos + _Travel.xyz)*float3(0.000167,0.00024,0.000167),h);
        }
        deckTau *= _Deck.z * 13.0 / (16 * sun.y);
    }
    float opacity = 1 - exp2(-optical);
    float weight = opacity / max(0.001,optical);
    return float4(opacity,altitude*weight,extent*weight,1-exp2(-deckTau));
}
float4 _Shade, _Light;
#include "CloudHorizon.cginc"
float4 _GapLight, _CasterFlashes[42];
float _Darkness;
#define _Count _CasterCount
#define _Cells _Casters
#define _Shape _CasterShapes
#define _Flashes _CasterFlashes
#define _Steps 48
#define _Veil 0.0
#include "CloudVolume.cginc"
#include "RegionalWeather.cginc"

float4 mirrorAt(float2 uv)
{
    float az = (uv.x - 0.5) * 6.2831853;
    float y = uv.y;
    float3 dir = float3(sin(az), 0, cos(az)) * sqrt(saturate(1-y*y));
    dir.y = y;
    float3 origin = float3(0,-2*_LightGrid.w,0);
    float phase = 0.38 * pow(saturate(dot(dir,_Sun.xyz)),14);
    float4 sky = 0;
    float depth = 0;
    float2 unusedMoment;
    integrateClouds(sky,depth,dir,origin,62000,phase,0.5,unusedMoment);
    regionalWeather(sky,dir,origin,62000,true);
    return sky * smoothstep(0,0.045,y);
}
