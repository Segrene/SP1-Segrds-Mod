// Sample GGX microfacets visible from v. Stretch into the unit hemisphere,
// sample its projected disk, then transform the normal back. The view-side
// masking cancels in the estimator, including at grazing angles.
float3 VisibleNormal(float3 n, float3 v, float a, float2 u)
{
    float3 x=normalize(cross(abs(n.z)<.9 ? float3(0,0,1) : float3(1,0,0),n));
    float3 y=cross(n,x);
    float3 view=normalize(float3(a*dot(v,x),a*dot(v,y),dot(v,n)));
    float3 t=dot(view.xy,view.xy)>1e-10 ? normalize(float3(-view.y,view.x,0)) : float3(1,0,0);
    float3 b=cross(view,t);
    float sn,cs;
    sincos(6.283185307*u.y,sn,cs);
    float2 p=sqrt(u.x)*float2(cs,sn);
    p.y=lerp(sqrt(saturate(1-p.x*p.x)),p.y,.5*(1+view.z));
    float3 q=p.x*t+p.y*b+sqrt(saturate(1-dot(p,p)))*view;
    return normalize(a*(q.x*x+q.y*y)+max(0,q.z)*n);
}
