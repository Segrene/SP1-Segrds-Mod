// Raster supplies the visible surface and all direct light. Evaluate two
// strata of the first BSDF (cosine diffuse and visible GGX) and follow the
// same transport rule at their next hit. Never add the primary emission.
#include "SurfaceTrace.hlsl"
#include "PathGuide.hlsl"
#include "VisibleNormal.hlsl"
#include "ThinGlass.hlsl"
#include "RayLights.hlsl"

RWTexture2D<float4> _SPGPathGuideOut;
float4 _SPGPathControls; // phase, diffuse strength, contact strength, reflection depth

float2 PathSample(uint2 id,uint dimension,uint phase)
{
    uint h=id.x*1597334677u+id.y*3812015801u+dimension*3266489917u;
    h^=h>>16;
    h*=2246822519u;
    h^=h>>13;
    return frac(float2(h&65535u,h>>16)*(1.0/65536.0)+phase*float2(.754877666,.569840296));
}

float3 PathProbe(float3 p,float3 d,float roughness)
{
    float3 sky=ProbeColour(0,p,d,6*roughness*(1.7-.7*roughness));
    return _WTGamma!=0?pow(max(0,sky),2.2):sky;
}

float3 PathLighting(WTHit h,float3 p,float3 local,bool moving,float selection)
{
    float3 face=SurfaceFace(h);
    float eps=SurfaceBias(moving?local:p);
    float3 lift=eps*face;
    float3 visible=1;
    float3 receiver=local-_SPGRelativeEye.xyz;
    if(h.tint!=0 && _WTEye.w>0 && _WTLightDir.y>.02 && dot(h.normal,_WTLightDir)>0)
    {
        bool moved;
        WTHit block=SurfaceInterval(p+lift,local+lift,_WTLightDir,eps,_WTMap.y,0,false,moved);
        visible=block.distance>0 ? 0 : GlassVisibility(receiver+lift,_WTLightDir,eps,_WTMap.y);
    }
    float3 colour=Radiance(h,p,dot(visible,float3(.2126,.7152,.0722)))*NonMetal(h.tint);
    if(_SPGLightParams.x>0)
    {
        float inv;
        int lamp=SPGPickLamp(receiver,h.normal,selection,inv);
        if(lamp>=0)
        {
            float3 l;
            float3 direct=SPGVisibleLamp(lamp,receiver+lift,p+lift,local+lift,h.normal,face,eps,l);
            colour+=Response(h)*direct*(inv*.31830989*saturate(dot(h.normal,l)));
        }
    }
    return colour+h.emission;
}

float3 PathDirection(WTHit h,float3 d,float2 sampleUV)
{
    if(h.roughness<.04)return reflect(d,h.normal);
    float3 halfVector=VisibleNormal(h.normal,-d,h.roughness*h.roughness,sampleUV);
    return reflect(d,halfVector);
}

// First visibility is shared by both strata. The continuation follows
// the material at the first bounce, including an emitter in a second mirror.
float3 FollowPath(float3 p,float3 local,bool moving,float3 face,float3 d,float reach,
    uint2 id,uint phase,uint dim,out float distance)
{
    distance=-1;
    if(dot(face,d)<=0)return 0;
    float eps=SurfaceBias(moving?local:p);
    float3 start=p+face*eps;
    float3 localStart=local+face*eps;
    bool moved;
    WTHit h=SurfaceInterval(start,localStart,d,eps,reach,SPGRequestUnified,true,moved);
    if(h.distance<=0 || (p.y>=0 && start.y+d.y*h.distance< -1))return 0;
    distance=h.distance;
    float3 tr=GlassVisibility(localStart-_SPGRelativeEye.xyz,d,eps,h.distance);
    float3 q=start+d*h.distance;
    float3 relative=localStart+d*h.distance;
    float2 u=PathSample(id,dim,phase);
    float3 result=PathLighting(h,q,relative,moved,u.x);
    if(_SPGPathControls.w>1 && SurfaceHit(h))
    {
        float3 albedo=Albedo(h.tint);
        float nm=NonMetal(h.tint);
        float3 diffuse=.96*albedo*nm;
        float3 f0=lerp(albedo,.04,nm);
        float3 f=lerp(f0,1,pow(saturate(1+dot(d,h.normal)),5));
        float spec=dot(f,float3(.2126,.7152,.0722))*(1-smoothstep(.48,.88,h.roughness));
        float diff=dot(diffuse,float3(.2126,.7152,.0722));
        float prob=spec<=.001?0:diff<=.001?1:clamp(spec/(spec+diff),.10,.90);
        bool glossy=u.y<prob;
        float3 response=glossy?f/max(prob,.001):diffuse/max(1-prob,.001);
        float2 v=PathSample(id,dim+1,phase);
        float3 direction=glossy ? PathDirection(h,d,v) : Hemisphere(h.normal,v.x,6.2831853*v.y);
        float3 nextFace=SurfaceFace(h);
        if(dot(direction,nextFace)>.001 && any(response>0))
        {
            float bias=SurfaceBias(moved?relative:q);
            float3 lift=bias*nextFace;
            bool lastMoving;
            WTHit last=SurfaceInterval(q+lift,relative+lift,direction,bias,reach,SPGRequestUnified,true,lastMoving);
            float3 incoming=0;
            if(last.distance>0 && q.y+direction.y*last.distance>=-1)
            {
                incoming=PathLighting(last,q+lift+direction*last.distance,relative+lift+direction*last.distance,
                    lastMoving,PathSample(id,dim+2,phase).x);
                incoming*=GlassVisibility(relative+lift-_SPGRelativeEye.xyz,direction,bias,last.distance);
                incoming*=1-smoothstep(.75,1,last.distance/reach);
            }
            else if(glossy)incoming=PathProbe(q,direction,h.roughness);
            // The primary probe is removed in the composite. The secondary
            // receiver has no Forward colour underneath it to subtract.
            result+=response*incoming;
        }
    }
    return tr*result;
}

void UnifiedSurfacePT()
{
    uint2 id=DispatchRaysIndex().xy;
    _SPGSurfaceOut[id]=0;
    _SPGGuideOut[id]=0;
    _SPGPathGuideOut[id]=0;
    float depth=_SPGSurfaceDepth.Load(int3(id,0));
    float reach=SurfaceReach(_WTMap.xy);
    if(!(depth>.01 && depth<reach))return;
    uint2 pixel=((2*id+1)*(uint2)_SPGFull.xy)/(2*DispatchRaysDimensions().xy);
    float2 uv=(float2(pixel)+.5)*_SPGFull.zw;
    float2 ndc=uv*2-1;
    float3 view=_WTZ+_WTX*ndc.x+_WTY*ndc.y;
    float scale=length(view);
    float3 ray=view/scale;
    float range=depth*scale;
    float3 p=_WTEye.xyz+range*ray;
    if(range>=reach || p.y< -1)return;
    if(_SPGWaveSize.z>0 && abs(p.y)<14)
    {
        float4 wave=_SPGWave.Load(int3(uv*_SPGWaveSize.xy,0));
        if(wave.w>=1 && length(wave.xyz)<=range+.02)return;
    }
    float window=SurfaceWindow(range);
    float lo=max(max(.01,range-window),_SPGClip.x*scale-.001);
    float hi=min(range+window,_SPGClip.y*scale+.001);
    if(hi<=lo)return;
    bool moving;
    WTHit h=SurfaceInterval(_WTEye.xyz,_SPGRelativeEye.xyz,ray,lo,hi,SPGRequestUnified,false,moving);
    if(h.distance<=0 || abs(h.distance-range)>window || dot(h.normal,h.normal)<.9)return;
    p=_WTEye.xyz+h.distance*ray;
    float3 local=_SPGRelativeEye.xyz+h.distance*ray;
    float3 face=SurfaceFace(h);
    float3 kd=Response(h);
    uint key=h.receiver&1023u;
    uint phase=key<=512u?(uint)_SPGPathControls.x:0u;
    float3 diffuse=0;
    float occlusion=0;
    // Independent cosine strata keep a bright diffuse receiver visible next
    // to a sharp mirror. A sky miss is already present in Forward ambient.
    if(any(kd>.002))
    {
        float2 seed=PathSample(id,1,phase);
        [loop] for(uint i=0;i<2;i++)
        {
            float3 d=Hemisphere(h.normal,(seed.x+i)*.5,6.2831853*frac(seed.y+.5*i));
            float dist;
            float3 lit=FollowPath(p,local,moving,face,d,reach,id,phase,2+i*3,dist);
            if(dist<=0)continue;
            float att=saturate(1-dist/reach);
            diffuse+=.5*lit*att;
            occlusion+=.5*(1-smoothstep(.04,4,dist));
        }
    }
    // Correct only indirect sky light. Neither sun, panel glyphs nor real
    // emission should be attenuated by an occlusion multiplier on camera RGB.
    float3 n=h.normal;
    float3 ambient=_SPGAmbient[n.x>=0?0:1].rgb*n.x*n.x+_SPGAmbient[n.y>=0?2:3].rgb*n.y*n.y+
                   _SPGAmbient[n.z>=0?4:5].rgb*n.z*n.z;
    if(_WTGamma!=0)ambient=pow(max(ambient,0),2.2);
    float3 bounce=kd*.96*diffuse*_SPGPathControls.y;
    float3 loss=kd*max(0,ambient)*occlusion*_SPGPathControls.z*.60;
    float3 delta=WorkingColour(bounce)-WorkingColour(loss);
    WTHit receiver=h;
    receiver.emission=UnpackProbe(h.receiver);
    if(receiver.emission.x>0)
    {
        float3 fresnel=SurfaceResponse(receiver,ray);
        if(any(fresnel>.005))
        {
            float3 reflected=PathDirection(h,ray,PathSample(id,8,phase));
            float dist;
            float3 light=FollowPath(p,local,moving,face,reflected,reach,id,phase,9,dist);
            if(dist>0)
            {
                float3 probe=SurfaceEnvironment(receiver,p,reflect(ray,n));
                delta+=(WorkingColour(light)-probe)*fresnel*(1-smoothstep(.75,1,dist/reach));
            }
        }
    }
    float fog=max(0,depth-_SPGClip.x)*_SPGClip.y/(_SPGClip.y-_SPGClip.x);
    float density=fog*_SPGFog.w;
    float visibility=saturate(fog*_SPGFog.x+_SPGFog.y)*exp(-fog*_SPGFog.z-density*density);
    float fade=visibility*(1-smoothstep(.78,1,range/reach));
    if(!all(isfinite(delta)))return;
    _SPGGuideOut[id]=float4(EncodeNormal(face),depth,h.roughness);
    _SPGPathGuideOut[id]=float4(depth,-.01-h.roughness,Guide(face*.5+.5),MaterialGuide(sqrt(saturate(kd)),key));
    _SPGSurfaceOut[id]=float4(clamp(delta,-16,16)*fade,fade);
}
