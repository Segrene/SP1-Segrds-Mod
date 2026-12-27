#ifndef SPG_LOCAL_LIGHT
#define SPG_LOCAL_LIGHT
#if defined(UNITY_PASS_FORWARDADD) && defined(SPOT) && defined(SHADOWS_DEPTH)
    #include "AutoLight.cginc"
#endif
sampler2D _SPGVisibility;
float4 _SPGPosition[4],_SPGCone[4],_SPGTint[4];
float4 _SPGMap; // count, inverse atlas resolution, apron elevation, edge fade
float2 LampUv(float3 v, float4 cone, int index, out float limit)
{
    float3 x=normalize(cross(float3(0,0,1),cone.xyz));
    float3 y=cross(cone.xyz,x);
    float z=dot(cone.xyz,v);
    float2 slope=float2(dot(v,x),dot(v,y))/max(z*cone.w,0.0001);
    limit=dot(slope,slope);
    return 0.25*(1+slope)+0.5*float2(index&1,index>>1);
}
// The depth in a neighbouring texel belongs to a different ray. Reproject
// the receiver plane to each tap, including the fractional texel offset.
float Visibility(float2 uv,float3 v,float3 n,float4 cone)
{
    float d=max(length(v),0.001);
    float3 unit=v/d;
    float3 x=normalize(cross(float3(0,0,1),cone.xyz));
    float3 y=cross(cone.xyz,x);
    float cosine=dot(unit,n);
    float3 slope=unit-n*(sign(cosine)/max(0.08,abs(cosine)));
    float2 gradient=float2(dot(slope,x),dot(slope,y))*(4*cone.w*_SPGMap.y*dot(v,cone.xyz));
    float2 offset=0.5-frac(uv/_SPGMap.y);
    float sum=0,weights=0;
    [unroll] for(int j=-1;j<=1;j++)
    [unroll] for(int k=-1;k<=1;k++)
    {
        float2 step=offset+float2(j,k);
        float closest=tex2Dlod(_SPGVisibility,float4(uv+step*_SPGMap.y,0,0)).a;
        float2 kernel=saturate(1.5-abs(step));
        float w=kernel.x*kernel.y;
        float adjust=clamp(dot(gradient,step),-0.042*d,0.042*d);
        sum+=w*smoothstep(0.01,0.085,d+adjust-closest-max(0.025,0.0025*d));
        weights+=w;
    }
    return 1-0.90*sum/weights;
}
float LocalVisibility(float3 world)
{
    float amount=1;
    float3 n=cross(ddx(world),ddy(world));
    n*=rsqrt(max(dot(n,n),1e-18));
    [loop] for(int index=0;index<(int)_SPGMap.x;index++)
    {
        float3 source=_SPGPosition[index].xyz;
        float3 delta=source-_WorldSpaceLightPos0.xyz;
        if(dot(delta,delta)>0.08)continue;
        float3 v=world-source;
        float limit;
        float2 uv=LampUv(v,_SPGCone[index],index,limit);
        if(limit<0.975)amount=lerp(1,Visibility(uv,v,n,_SPGCone[index]),_SPGMap.w);
    }
    return amount;
}
// A four-point estimate of flux from the actual first-hit surface around
// the aircraft. Reject taps blocked before the apron or beyond the cone.
float3 ApronBounce(float3 world,float3 normal)
{
    float height=world.y-_SPGMap.z;
    if(_SPGMap.x<0.5 || height<0 || height>12)return 0;
    float3 flux=0;
    [loop] for(int i=0;i<(int)_SPGMap.x;i++)
    {
        float3 axis=world-_SPGPosition[i].xyz;
        axis.y-=height;
        [unroll] for(int j=0;j<4;j++)
        {
            float3 tap=axis+float3((j&1)?1:-1,0,(j&2)?1:-1)*(1.5+height*0.8);
            float limit;
            float2 uv=LampUv(tap,_SPGCone[i],i,limit);
            if(limit>0.96)continue;
            float4 sampleHit=tex2Dlod(_SPGVisibility,float4(uv,0,0));
            flux+=_SPGTint[i].rgb*sampleHit.rgb*(1-smoothstep(0.18,0.75,abs(length(tap)-sampleHit.w)));
        }
    }
    return flux*0.25*saturate(0.55-0.55*normal.y)*saturate(1-height/12)*_SPGMap.w;
}
void ShadeLamp(Input i,SurfaceOutputStandard o,inout fixed4 color)
{
    if(_SPGMap.x<0.5 || _WorldSpaceLightPos0.w<0.5)return;
    float visibility=LocalVisibility(i.worldPos);
    #if defined(UNITY_PASS_FORWARDADD) && defined(SPOT) && defined(SHADOWS_DEPTH)
        // ForwardAdd is already shadowed. Use min(raster, ray) rather
        // than multiplying two measurements of the same occlusion.
        if(visibility<1)
        {
            float4 coord=mul(unity_WorldToShadow[0],float4(i.worldPos,1));
            float raster=UnityComputeForwardShadows(float2(0,0),i.worldPos,coord);
            visibility=min(1,visibility/max(raster,0.0001));
        }
    #endif
    color.rgb*=visibility;
}
#endif
