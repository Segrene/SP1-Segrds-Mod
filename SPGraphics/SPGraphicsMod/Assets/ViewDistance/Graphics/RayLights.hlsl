#ifndef SPG_RAY_LIGHTS
#define SPG_RAY_LIGHTS
// Positions relative to the captured eye. Each entry is a punctual light,
// so it is sampled explicitly and never contributes to a BSDF miss.
struct SPGLamp { float4 position, cone, flux; };
StructuredBuffer<SPGLamp> _SPGLights;
float4 _SPGLightParams; // count, 0 importance / 1 uniform / 2 enumerate, reserved

float3 SPGLampRadiance(SPGLamp lamp,float3 receiver,out float3 l,out float range)
{
    float3 delta=lamp.position.xyz-receiver;
    float d2=dot(delta,delta);
    range=sqrt(max(1e-12,d2));
    l=delta/range;
    float u=d2/(lamp.position.w*lamp.position.w);
    float cone=saturate((-dot(l,lamp.cone.xyz)-lamp.cone.w)*lamp.flux.w);
    float falloff=saturate(1-u*u)*cone;
    return lamp.flux.rgb*(falloff*falloff/(1+25*u));
}

float SPGLampMass(SPGLamp lamp,float3 p,float3 n)
{
    float3 l;
    float range;
    float3 e=SPGLampRadiance(lamp,p,l,range);
    return dot(e,float3(.2126,.7152,.0722))*saturate(dot(n,l));
}

float3 SPGVisibleLamp(uint index,float3 receiver,float3 origin,float3 local,
                       float3 n,float3 face,float epsilon,out float3 l)
{
    float range;
    float3 light=SPGLampRadiance(_SPGLights[index],receiver,l,range);
    if(!any(light>0) || dot(face,l)<=0 || dot(n,l)<=0 || range<=epsilon*2) return 0;
    bool moving;
    // End just before the bulb. Decorative fixtures have their own
    // instance masks and must not shadow their paired light.
    if(SurfaceInterval(origin,local,l,epsilon,range-epsilon,0,false,moving).distance>0)return 0;
    #ifdef SPG_THIN_GLASS
    light*=GlassVisibility(receiver,l,epsilon,range-epsilon);
    #endif
    return light;
}

// Weighted reservoir with a remapped uniform variate. At every step u is
// still uniform conditional on the selected index. Divide by that light's
// actual inclusion probability. No clipped energy or temporal reuse.
int SPGPickLamp(float3 receiver,float3 n,float u,out float reciprocal)
{
    uint count=(uint)_SPGLightParams.x;
    reciprocal=count;
    if(count==0)return -1;
    if(_SPGLightParams.y==1)return (int)min(count-1,(uint)(u*count));
    float sum=0,chosen=0;
    int index=-1;
    [loop] for(uint i=0;i<count;i++)
    {
        float mass=SPGLampMass(_SPGLights[i],receiver,n);
        if(mass<=0)continue;
        float updated=sum+mass;
        float x=u*updated;
        if(x<mass || sum==0)
        {
            index=(int)i;
            chosen=mass;
            u=x/mass;
        }
        else u=(x-mass)/sum;
        u=min(.99999994,saturate(u));
        sum=updated;
    }
    reciprocal=chosen>0?sum/chosen:0;
    return index;
}
#endif
