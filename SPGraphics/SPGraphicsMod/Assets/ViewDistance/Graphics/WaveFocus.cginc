// Optical approximation shared by the ocean, SPGraphics and the still camera.
// xz is relative to the wave anchor. The centre phase and texture offsets
// already include absolute position, wind advection and the simulation clock.
#ifndef WT_WAVE_FOCUS
#define WT_WAVE_FOCUS
#ifdef SPG_WAVE_BUFFER
StructuredBuffer<float4> _SPGWaveFrame;
#define WT_A(i) _SPGWaveFrame[8+(i)]
#define WT_B(i) _SPGWaveFrame[16+(i)]
#define WT_COUNT ((int)_SPGWaveFrame[1].x)
#define WT_RIPPLE _SPGWaveFrame[4]
#else
#define WT_A(i) _WaveA[i]
#define WT_B(i) _WaveB[i]
#define WT_COUNT _WaveCount
#define WT_RIPPLE _RippleOffsets
#endif

float3 WTBend(float2 direction,float curvature)
{
    return direction.xxy*direction.xyy*curvature;
}

// Evaluate the determinant of the ray bundle near the mean-plane
// intersection. Reflection converges below concave faces, refraction
// underneath convex crests. Limit the singularity of a point sun.
float WTConcentration(float2 xz,float distanceM,float sunHeight,float roughness,bool reflection)
{
    float3 hessian=0;
    float2 slope=0;
    float energy=0;
    [loop] for(int i=0;i<WT_COUNT;i++)
    {
        float4 a=WT_A(i), b=WT_B(i);
        float s,c;
        sincos(dot(a.xy,xz)*b.x+b.y,s,c);
        float steep=a.z*b.x;
        float compression=max(.35,1-a.w*steep*s);
        slope+=a.xy*steep*c/compression;
        hessian+=WTBend(a.xy,-steep*b.x*s/(compression*compression));
        energy+=steep;
    }
    if(energy<=.00001)return 0;
    // Integral harmonics of the same 26 m tile as the surface detail.
    // Wrapping a phase at an origin shift leaves these terms continuous.
    float2 uv=6.283185307*(xz/26+WT_RIPPLE.xy);
    float2 k=float2(dot(uv,float2(7,4)),dot(uv,float2(-9,13)));
    float2 chop=sin(k+float2(4*slope.x,6*slope.y));
    float ripple=saturate(energy*14)*(1-.38*saturate(roughness*.5));
    hessian+=ripple*(WTBend(float2(.868243,.496139),-.089*chop.x)
                     +WTBend(float2(-.569210,.822192),-.115*chop.y));
    // Short ripples refract sharply into an undisturbed seabed. Their
    // reflected footprint on the hull is already spread by roughness.
    if(!reflection)
    {
        float2 bend=sin(float2(dot(uv,float2(3,-4)),dot(uv,float2(4,2)))+slope*8);
        float2 warp=2.8*bend+1.7*chop+slope*18;
        float2 ripples=sin(float2(dot(uv,float2(21,9)),dot(uv,float2(-17,27)))+warp);
        float2 crossing=sin(float2(dot(uv,float2(4,26)),dot(uv,float2(31,-13)))-warp.yx*.8);
        hessian+=ripple*(WTBend(float2(.919145,.393919),-.46*ripples.x)
                        +WTBend(float2(-.532813,.846233),-.5*ripples.y)
                        +WTBend(float2(.152057,.988372),-.28*crossing.x)
                        +WTBend(float2(.922194,-.386727),-.34*crossing.y));
    }
    float leverage=reflection ? -2*min(9,distanceM)/max(.55,sunHeight) :
        .25*min(9,distanceM)/max(.72,sunHeight);
    float3 j=float3(1,0,1)+leverage*hessian;
    float det=abs(j.x*j.z-j.y*j.y);
    float footprint=.13+.16*roughness+.013*distanceM;
    float focus=max(0,rsqrt(det*det+footprint*footprint)-(reflection?.82:.96));
    return min(4,focus)*saturate(energy*36);
}

float3 WTReflectPoint(float3 receiver,float height,float3 sun)
{
    // sun points toward the light. The reverse reflected ray goes down.
    return receiver+reflect(sun,float3(0,1,0))*(height/max(.001,sun.y));
}

float WTReflected(float3 normal,float height,float3 sun,float2 source,float roughness)
{
    float incident=saturate(dot(normal,reflect(sun,float3(0,1,0))));
    if(height<=0 || height>=25 || normal.y>=0 || sun.y<=.04 || incident<=0)return 0;
    float weight=incident*saturate(-normal.y*3)*smoothstep(.05,1.35,height)*(1-smoothstep(7,25,height));
    return weight*WTConcentration(source,height,sun.y,roughness,true);
}

float WTRefracted(float2 source,float depth,float sunHeight,float roughness)
{
    if(depth<=0 || depth>=15 || sunHeight<=.04)return 0;
    return smoothstep(.06,1.2,depth)*(1-smoothstep(5,15,depth))*
        WTConcentration(source,depth,sunHeight,roughness,false);
}
#endif
