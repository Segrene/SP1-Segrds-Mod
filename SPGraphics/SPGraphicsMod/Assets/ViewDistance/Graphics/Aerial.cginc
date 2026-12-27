// Analytic integral of two exponential density profiles in km.
// The midpoint limit avoids a division at a horizontal view.
float2 airColumn(float height, float rise, float km)
{
    float2 invScale=float2(0.125,0.8);
    float2 a=exp(-max(height,0)*invScale);
    float2 b=exp(-max(height+rise,0)*invScale);
    if (abs(rise)<0.012) return km*(a+b)*0.5;
    return max(0,km*(a-b)/(rise*invScale));
}

void aerial(inout float4 result, float3 dir, float limit, float depth, float cloudDistance)
{
    if (_WWOptics.y<=0 || _WWOptics.z<=0 || limit<80) return;
    // Recover the mean visible cloud depth without counting the
    // uncovered sky as a 14.5 km receiver. TOD owns the sky dome.
    float opacity=saturate(result.a);
    float front=max(0,cloudDistance-(1-opacity)*min(limit,14500));
    float scene=depth<_ProjectionParams.z*0.999 ? limit : 0;
    float path=min(80000,front+(1-opacity)*scene);
    if (path<80) return;
    float km=path*0.001;
    float2 col=airColumn(_LightGrid.w*0.001,km*dir.y,km);
    float3 ray=col.x*float3(0.0058,0.0135,0.0331);
    float mie=col.y*0.011;
    float mu=clamp(dot(dir,_Sun.xyz),-1,1);
    float phaseR=0.75*(1+mu*mu);
    float phaseM=min(6,0.51*pow(max(0.09,1.49-1.4*mu),-1.5));
    float airMass=rcp(max(0.09,_Sun.y));
    float3 sun=exp(-airMass*float3(0.042,0.092,0.205));
    float3 incident=ray*(0.34+0.66*sun)*phaseR+mie*phaseM*sun;
    // The built-in premultiplied pass has scalar destination
    // transmission. Preserve spectral variation in the in-scatter.
    float tau=dot(ray,float3(0.21,0.72,0.07))+mie;
    float haze=1-exp(-tau*_WWOptics.y*0.58);
    float3 source=min(1.28,incident/max(0.0001,tau));
    float gain=saturate(_WWOptics.z*(1+2*_WWOptics.w));
    source*=lerp(0.67,0.30,_WWOptics.w)*lerp(0.48,1,gain);
    haze*=smoothstep(0.0,0.2,gain)*smoothstep(0.0,0.12,_Sun.y);
    result.rgb=lerp(result.rgb,source,haze);
    result.a+=haze*(1-result.a);
}
