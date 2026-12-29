// Wave packet in the shutter's world-aligned camera frame. The Tides
// solver centres phases on the active eye, even across a floating origin.
#define SPG_WAVE_BUFFER
#include "WaveFocus.cginc"
Texture2D<float4> _PTSeaBed;
Texture2D<float> _PTSeaLight;
SamplerState sampler_PTSeaBed;
SamplerState sampler_PTSeaLight;
float4 _PTSea; // surface enabled, reflected gain

float WaterHeight(float2 p,float fade,out float3 normal)
{
    float2 baseXZ=p,shift=0,slope=0;
    float height=0;
    // Invert the horizontal Gerstner displacement, then evaluate height
    // and gradients at the undisplaced point.
    [loop] for(int step=0;step<2;step++)
    {
        shift=0; slope=0; height=0;
        [loop] for(int i=0;i<WT_COUNT;i++)
        {
            float4 a=WT_A(i),b=WT_B(i);
            float s,c;
            sincos(dot(a.xy,baseXZ)*b.x+b.y,s,c);
            float amp=fade*a.z;
            float steep=amp*b.x;
            shift+=a.xy*a.w*amp*c;
            height+=amp*s;
            slope+=a.xy*steep*c/max(.35,1-a.w*steep*s);
        }
        baseXZ=p-shift;
    }
    normal=normalize(float3(-slope.x,1,-slope.y));
    return height;
}

float WaterDistance(float3 start,float3 ray,float epsilon,float reach,out float3 normal)
{
    normal=float3(0,1,0);
    if(_PTSea.x<=0 || ray.y>=-1e-5)return 0;
    float y=start.y+_SPGWaveFrame[0].y-_SPGWaveFrame[0].w;
    float d=-y/ray.y;
    if(y<=0 || d>reach+_SPGWaveFrame[6].w/-ray.y)return 0;
    float fade=(1-smoothstep(320,1850,d))*smoothstep(.008,.06,-ray.y);
    if(fade>.0001)
    {
        [loop] for(int k=0;k<2;k++)
        {
            float height=WaterHeight(start.xz+ray.xz*d,fade,normal);
            d=(height-y)/ray.y;
        }
    }
    return d>epsilon && d<reach?d:0;
}

float SeaLighting(float2 q)
{
    if(_PTSea.y<=0 || any(abs(q)>1022))return 0;
    float lit=_PTSeaLight.SampleLevel(sampler_PTSeaLight,.5+q/2048,0);
    return lit>.001 ? lit : 0;
}

float3 WaterBody(float3 q,float3 n,float3 v)
{
    float3 sun=_SPGWaveFrame[2].xyz;
    float noon=_SPGWaveFrame[2].w;
    float3 body=_SPGWaveFrame[6].rgb*(.18+.82*noon)*(.55+.45*saturate(dot(n,sun)));
    body+=_SPGWaveFrame[7].rgb*(.25*noon*(1-saturate(n.y)));
    float d=length(q.xz);
    if(d<500)
    {
        float4 bed=_PTSeaBed.SampleLevel(sampler_PTSeaBed,.5+q.xz/2048,0);
        if(bed.w>0 && bed.w<15)
        {
            float3 refr=refract(-v,n,1/1.333);
            float h=q.y+_SPGWaveFrame[0].y-_SPGWaveFrame[0].w;
            float2 xz=q.xz+refr.xz*max(.01,bed.w+h)/max(.2,-refr.y);
            bed=_PTSeaBed.SampleLevel(sampler_PTSeaBed,.5+xz/2048,0);
            float3 l=refract(-sun,float3(0,1,0),1/1.333);
            float2 src=xz-l.xz*bed.w/max(.2,-l.y);
            float lit=SeaLighting(src);
            if(bed.w>0 && bed.w<15 && lit>0)
            {
                float gain=WTRefracted(src,bed.w,sun.y,_SPGWaveFrame[1].z)*lit*_SPGWaveFrame[1].y*_SPGWaveFrame[3].w;
                body+=gain*sun.y*exp2(-bed.w*float3(.38,.16,.12))*(.065+.28*saturate(bed.rgb))*
                    (1-smoothstep(180,500,d));
            }
        }
    }
    return body;
}

float3 WaterBeam(float3 p,float3 local,float3 n,float epsilon)
{
    float3 receiver=local-_SPGRelativeEye.xyz;
    float height=receiver.y+_SPGWaveFrame[0].y-_SPGWaveFrame[0].w;
    if(n.y>=0 || height<=.05 || height>=25)return 0;
    float3 sun=_SPGWaveFrame[2].xyz;
    float3 q=WTReflectPoint(receiver,height,sun);
    float lit=SeaLighting(q.xz);
    if(lit<=0)return 0;
    float intensity=WTReflected(n,height,sun,q.xz,_SPGWaveFrame[1].z);
    if(intensity<=0)return 0;
    float3 down=reflect(sun,float3(0,1,0));
    float reach=height/sun.y;
    bool moving;
    if(reach>.06 && SurfaceInterval(p,local,down,max(.012,epsilon),reach-.015,0,false,moving).distance>0)return 0;
    if(SurfaceInterval(_PTEye.xyz+q,_SPGRelativeEye.xyz+q,sun,.025,_PTEye.w,0,false,moving).distance>0)return 0;
    float fade=(1-smoothstep(200,650,length(receiver)))*(1-.55*saturate(_SPGWaveFrame[1].w));
    return float3(.052,.074,.083)*min(2,_SPGWaveFrame[3].rgb)*(_PTSea.y*lit*intensity*fade);
}
