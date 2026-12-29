Shader "Hidden/SPGraphics/TerrainHit"
{
    Properties
    {
        [NoScaleOffset] _WTPartColour ("Part paint", 2D) = "white" {}
        [NoScaleOffset] _WTPartMetallic ("Part metallic", 2D) = "black" {}
        [NoScaleOffset] _WTAlbedo ("Surface", 2D) = "white" {}
        [NoScaleOffset] _WTMetal ("Metallic", 2D) = "black" {}
        [NoScaleOffset] _WTGlow ("Emission map", 2D) = "white" {}
        _WTBaseTint ("Base tint", Vector) = (1,1,1,1)
        _WTEmission ("Emission", Vector) = (0,0,0,0)
        _WTUV ("UV transform", Vector) = (1,1,0,0)
        _WTMaterial ("Surface flags", Vector) = (0,0,0,0)
        _WTClip ("Alpha test", Vector) = (-1,0,0,0)
        _WTCoating ("Site finish and power", Vector) = (0,0,0,0)
        _WTAnchor ("Terminal offset", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayBounds ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayEdge ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayTaxi ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayLanes ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayEdgeTint ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayTaxiTint ("Projection", Vector) = (0,0,0,0)
        _WTGloss ("Smoothness", Float) = 0.32
        _WTReceiver ("Reflection probe assignment", Vector) = (0,0,0,0)
        _PTLand ("Inverse terrain size and control texel", Vector) = (0,0,0,0)
        _PTLayer0 ("Land layer 0", Vector) = (0,0,0,0)
        _PTLayer1 ("Land layer 1", Vector) = (0,0,0,0)
        _PTLayer2 ("Land layer 2", Vector) = (0,0,0,0)
        _PTLayer3 ("Land layer 3", Vector) = (0,0,0,0)
    }
    SubShader
    {
        // Only the ray tracing pass is used. No raster writes on other APIs.
        Pass { ColorMask 0 ZWrite Off }
        Pass
        {
            Name "WTBounce"
            Tags { "LightMode"="WTBounce" }
            HLSLPROGRAM
            #pragma raytracing WTBounce
            #include "UnityRayTracingMeshUtils.cginc"
            #include "ScenePayload.hlsl"
            #include "Airfield/StructureFinish.cginc"
            #include "Airfield/Runway.cginc"
            Texture2D<float4> _WTPartColour, _WTPartMetallic;
            SamplerState sampler_WTPartColour, sampler_WTPartMetallic;
            Texture2D<float4> _WTAlbedo, _WTMetal, _WTGlow;
            SamplerState sampler_WTAlbedo, sampler_WTMetal, sampler_WTGlow;
            float4 _WTBaseTint, _WTEmission, _WTUV, _WTMaterial, _WTClip;
            float _WTGloss;
            float4 _WTReceiver;
            float4 _PTLand, _PTLayer0, _PTLayer1, _PTLayer2, _PTLayer3;
            float4 _WTCoating, _WTAnchor;

            // Match the authored bay grid at the actual hit. No derivatives
            // are available here, so use the interior of each raster seam.
            void SiteFinish(float3 objectPoint, float3 objectFace, float3 worldFace,
                inout float3 base, inout float metal, inout float3 emission)
            {
                float power=_WTCoating.y;
                float3 paint=base;
                #if !defined(UNITY_COLORSPACE_GAMMA)
                paint=pow(max(0,base),2.2);
                #endif
                int role=(int)_WTCoating.x;
                if(role==1)emission=paint*(0.043*power);
                if(role==7)emission=lerp(paint,float3(0.79,0.88,1),0.4)*(0.20+power*1.4);
                if(role==10)
                {
                    float tube=step(0.65,max(paint.r,paint.b));
                    emission=paint*power*lerp(0.15,2.0,tube);
                    metal=lerp(0.48,metal,tube);
                }
                float3x3 basis=(float3x3)ObjectToWorld3x4();
                if(role==11)
                {
                    float3 p=mul(basis,objectPoint)+_WTAnchor.xyz;
                    float runway=SPGRunwayMask(p.xz);
                    float gain=lerp(_RunwayLanes.w,1,runway);
                    #if !defined(UNITY_COLORSPACE_GAMMA)
                    gain=pow(gain,1/2.2);
                    #endif
                    base*=gain;
                    emission=power*SPGRunwaySpill(p.xz);
                    return;
                }
                if(role!=4 && role!=12)return;
                float2 cell;
                if(role==12)
                {
                    float3 p=mul(basis,objectPoint)+_WTAnchor.xyz;
                    cell=float2(abs(worldFace.x)>abs(worldFace.z)?p.z:p.x,p.y)/float2(2.8,2.35);
                }
                else
                {
                    float3x3 axes=transpose(basis);
                    float3 p=objectPoint*float3(length(axes[0]),length(axes[1]),length(axes[2]));
                    float2 uv=abs(objectFace.y)>0.77*length(objectFace)?p.xz:
                        float2(abs(objectFace.x)>abs(objectFace.z)?p.z:p.x,p.y);
                    cell=uv/float2(2.15,1.7);
                }
                float2 edge=abs(frac(cell+0.5)-0.5);
                float pane=step(0.025,edge.x)*step(role==12?0.035:0.036,edge.y);
                float3 seed=floor(cell.xyx);
                float3 v=frac(seed*(role==12?float3(0.1031,0.1030,0.0973):float3(0.1053,0.1231,0.1327)));
                v+=dot(v,v.yzx+(role==12?33.33:32.33));
                float k=frac((v.x+v.y)*v.z);
                float response;
                if(role==12)
                {
                    response=0.35+0.65*pane;
                    emission=float3(1,0.63,0.29)*(power*pane*step(0.24,k)*0.75);
                }
                else
                {
                    response=0.19+0.56*pane;
                    emission=lerp(float3(1,0.48,0.14),float3(0.7,0.87,1),smoothstep(0.72,0.98,k))*step(0.26,k)*pane*power*0.59;
                }
                #if !defined(UNITY_COLORSPACE_GAMMA)
                response=pow(response,1/2.2);
                #endif
                base*=response;
            }
            struct WTAttributes { float2 barycentrics; };
            float2 SurfaceUV(uint3 tri,float2 bary)
            {
                float2 a=UnityRayTracingFetchVertexAttribute2(tri.x,kVertexAttributeTexCoord0);
                float2 b=UnityRayTracingFetchVertexAttribute2(tri.y,kVertexAttributeTexCoord0);
                float2 c=UnityRayTracingFetchVertexAttribute2(tri.z,kVertexAttributeTexCoord0);
                return (a+(b-a)*bary.x+(c-a)*bary.y)*_WTUV.xy+_WTUV.zw;
            }

            // Opaque submeshes skip this stage. A rejected intersection must
            // leave the payload untouched so traversal can reach the next face.
            [shader("anyhit")]
            void WTAlpha(inout WTHit hit, WTAttributes attributes)
            {
                float alpha=_WTBaseTint.a;
                if(_WTClip.y>0)
                {
                    float2 uv=_WTUV.zw;
                    if(_WTClip.y==1)uv=SurfaceUV(UnityRayTracingFetchTriangleIndices(PrimitiveIndex()),attributes.barycentrics);
                    alpha*=_WTAlbedo.SampleLevel(sampler_WTAlbedo,uv,0).a;
                }
                if(alpha<_WTClip.x)IgnoreHit();
            }

            [shader("closesthit")]
            void WTTriangle(inout WTHit hit, WTAttributes attributes)
            {
                uint3 tri = UnityRayTracingFetchTriangleIndices(PrimitiveIndex());
                float3 a = UnityRayTracingFetchVertexAttribute3(tri.x, kVertexAttributePosition);
                float3 b = UnityRayTracingFetchVertexAttribute3(tri.y, kVertexAttributePosition);
                float3 c = UnityRayTracingFetchVertexAttribute3(tri.z, kVertexAttributePosition);
                float3 n = mul(cross(b-a,c-a), (float3x3)WorldToObject3x4());
                n *= rsqrt(max(dot(n,n),1e-18));
                hit.normal = dot(n,WorldRayDirection()) > 0 ? -n : n;
                hit.distance = RayTCurrent();
                hit.tint = InstanceID();
                // Strip the mobile tag before decoding the material. Slot
                // 513 means uniform RGB, which occupies all remaining bits.
                bool photo=hit.motionKey==SPGRequestPhoto;
                bool pane=hit.motionKey==SPGRequestPane;
                bool unified=hit.motionKey==SPGRequestUnified;
                bool requestNormal=hit.motionKey==SPGRequestShadingNormal || photo || pane || unified;
                hit.motionKey=(hit.tint & (1u<<23))==0 ? 0u :
                    (hit.tint & (1u<<21))!=0 ? 513u : hit.tint & 1023u;
                if(unified)hit.receiver=PackReceiver(hit.motionKey,_WTReceiver.xyz);
                // A reflection receiver does not need a temporal motion key.
                // Only that query asks for a shading normal. Keep the actual
                // face in the same payload for ray bias and edge rejection.
                if(requestNormal && _WTMaterial.x!=0 && UnityRayTracingHasVertexAttribute(kVertexAttributeNormal))
                {
                    float2 bc=attributes.barycentrics;
                    float3 local=UnityRayTracingFetchVertexAttribute3(tri.x,kVertexAttributeNormal)*(1-bc.x-bc.y)
                        + UnityRayTracingFetchVertexAttribute3(tri.y,kVertexAttributeNormal)*bc.x
                        + UnityRayTracingFetchVertexAttribute3(tri.z,kVertexAttributeNormal)*bc.y;
                    float3 shading=mul(local,(float3x3)WorldToObject3x4());
                    shading*=rsqrt(max(1e-18,dot(shading,shading)));
                    if(dot(shading,hit.normal)<0)shading=-shading;
                    float3 ray=WorldRayDirection();
                    // Do not send a reflected ray underneath the triangle.
                    if(dot(shading,hit.normal)>0.65 && dot(shading,ray)<0 &&
                       dot(reflect(ray,shading),hit.normal)>0.001)
                    {
                        hit.motionKey=SurfaceFaceKey(hit.normal);
                        hit.normal=shading;
                    }
                }
                if(pane)
                {
                    float3 tint=_WTBaseTint.rgb;
                    if(_WTMaterial.y>0)
                        tint*=_WTPartColour.SampleLevel(sampler_WTPartColour,SurfaceUV(tri,attributes.barycentrics),0).rgb;
                    // Pane-only query. Store optical depth at normal incidence.
                    hit.emission=_WTBaseTint.a*(.25+2*(1-saturate(tint)));
                    return;
                }
                hit.tint &= ~(1u<<23);
                hit.emission=0;
                hit.roughness=1-saturate(_WTGloss);
                if (_WTMaterial.x<0)
                {
                    float2 uv=SurfaceUV(tri,attributes.barycentrics);
                    bool enhanced=_WTMaterial.x< -1.5;
                    float4 theme=_WTPartColour.SampleLevel(sampler_WTPartColour,uv,0);
                    float3 rgb=theme.rgb*_WTBaseTint.rgb;
                    float4 finish=_WTPartMetallic.SampleLevel(sampler_WTPartMetallic,uv,0);
                    float metal=finish.r;
                    hit.roughness=1-(enhanced ? clamp(finish.a*_WTAnchor.x+_WTAnchor.y,_WTAnchor.z,_WTAnchor.w) : saturate(finish.a));
                    #if !defined(UNITY_COLORSPACE_GAMMA)
                    rgb=pow(max(rgb,0),1/2.2);
                    // Match the enhanced paint shader's exact finish transfer.
                    if(enhanced)metal=metal<=.0031308 ? 12.92*metal : 1.055*pow(max(metal,0),1/2.4)-.055;
                    else metal=pow(max(metal,0),1/2.2);
                    #endif
                    // Both stock and enhanced paint store emission in
                    // the palette alpha, independent of the tint override.
                    float3 glow=theme.rgb*theme.a;
                    #if defined(UNITY_COLORSPACE_GAMMA)
                    glow=pow(max(glow,0),2.2);
                    #endif
                    hit.emission=glow;
                    uint3 paint=(uint3)round(saturate(rgb)*127);
                    // The payload has 32 bits, unlike the 24-bit instance ID.
                    hit.tint=(1u<<22)|(paint.r<<14)|(paint.g<<7)|paint.b|
                        ((uint)round(saturate(metal)*255)<<24);
                }
                else if (_WTMaterial.x>0.5)
                {
                    float3 weights=float3(1-attributes.barycentrics.x-attributes.barycentrics.y,attributes.barycentrics);
                    float3 base=_WTBaseTint.rgb;
                    if (_WTMaterial.x>1.5)
                    {
                        base*=weights.x*UnityRayTracingFetchVertexAttribute3(tri.x,kVertexAttributeColor)
                            + weights.y*UnityRayTracingFetchVertexAttribute3(tri.y,kVertexAttributeColor)
                            + weights.z*UnityRayTracingFetchVertexAttribute3(tri.z,kVertexAttributeColor);
                    }
                    float metal=_WTMaterial.z;
                    float3 emission=_WTEmission.rgb;
                    if (_WTMaterial.y>0 || metal<0 || _WTMaterial.w>0)
                    {
                        float2 uv=SurfaceUV(tri,attributes.barycentrics);
                        // Prefer filtered mip levels for distant, sub-pixel hits.
                        float mip=max(0,log2(max(1,hit.distance)/85));
                        float4 albedo=_WTMaterial.y>0 ? _WTAlbedo.SampleLevel(sampler_WTAlbedo,uv,mip) : 1;
                        float3 color=albedo.rgb;
                        float3 lit=_WTMaterial.w>0 ? _WTGlow.SampleLevel(sampler_WTGlow,uv,mip).rgb : 1;
                        #if !defined(UNITY_COLORSPACE_GAMMA)
                        color=pow(max(0,color),1/2.2);
                        #endif
                        base*=color;
                        emission*=lit;
                        if (_WTMaterial.y>1.5)hit.roughness=1-saturate(albedo.a*_WTGloss);
                        if (metal<0)
                        {
                            float4 finish=_WTMetal.SampleLevel(sampler_WTMetal,uv,mip);
                            metal=finish.r;
                            if (_WTMaterial.y<=1.5)hit.roughness=1-saturate(finish.a*_WTGloss);
                        }
                    }
                    if(_WTCoating.x==5)
                    {
                        float3 local=cross(b-a,c-a);
                        if(UnityRayTracingHasVertexAttribute(kVertexAttributeNormal))
                        {
                            float3 smoothFace=weights.x*UnityRayTracingFetchVertexAttribute3(tri.x,kVertexAttributeNormal)
                                + weights.y*UnityRayTracingFetchVertexAttribute3(tri.y,kVertexAttributeNormal)
                                + weights.z*UnityRayTracingFetchVertexAttribute3(tri.z,kVertexAttributeNormal);
                            if(dot(smoothFace,smoothFace)>1e-10)local=smoothFace;
                        }
                        float deck=SPGDeck(local.y*rsqrt(max(dot(local,local),1e-18)));
                        float3 paint=base;
                        #if !defined(UNITY_COLORSPACE_GAMMA)
                        paint=pow(max(0,paint),2.2);
                        #endif
                        float3 finish=SPGNavalFinish(deck,SPGStripe(paint),_WTCoating.yzw,_WTAnchor);
                        #if !defined(UNITY_COLORSPACE_GAMMA)
                        finish.x=pow(finish.x,1/2.2);
                        #endif
                        base*=finish.x;
                        metal=finish.z;
                        hit.roughness=1-finish.y;
                    }
                    else if(_WTCoating.x>0)
                        SiteFinish(a*weights.x+b*weights.y+c*weights.z,cross(b-a,c-a),n,base,metal,emission);
                    uint3 rgb=(uint3)round(saturate(base)*127);
                    hit.tint=(1u<<23)|(rgb.r<<14)|(rgb.g<<7)|rgb.b|((uint)round(saturate(metal)*255)<<24);
                    // Standard HDR colours and sampled maps are linear in a
                    // linear player. Bound outliers without changing their hue.
                    #if defined(UNITY_COLORSPACE_GAMMA)
                    emission=pow(max(0,emission),2.2);
                    #endif
                    emission=max(0,emission);
                    hit.emission=emission*(8/max(8,max(emission.r,max(emission.g,emission.b))));
                }
                // The raster camera already owns the receiver's emission.
                // For this primary query only, return its probe assignment
                // in the unused field. Secondary rays still carry emission.
                if(requestNormal && !photo && !unified)hit.emission=_WTReceiver.xyz;
                if(photo && _PTLand.x>0)
                {
                    // Heightfield vertices are in terrain-local metres. Sample
                    // the unlit layer textures, never the irradiance cache.
                    float2 p=(ObjectRayOrigin()+ObjectRayDirection()*RayTCurrent()).xz;
                    float2 uv=saturate(p*_PTLand.xy)*(1-_PTLand.zw)+.5*_PTLand.zw;
                    float4 w=_WTPartColour.SampleLevel(sampler_WTPartColour,uv,0);
                    float level=max(0,log2(max(hit.distance,1)/110));
                    float3 c=w.x*_WTPartMetallic.SampleLevel(sampler_WTPartMetallic,p*_PTLayer0.xy+_PTLayer0.zw,level).rgb
                           + w.y*_WTAlbedo.SampleLevel(sampler_WTAlbedo,p*_PTLayer1.xy+_PTLayer1.zw,level).rgb
                           + w.z*_WTMetal.SampleLevel(sampler_WTMetal,p*_PTLayer2.xy+_PTLayer2.zw,level).rgb
                           + w.w*_WTGlow.SampleLevel(sampler_WTGlow,p*_PTLayer3.xy+_PTLayer3.zw,level).rgb;
                    uint3 rgb=(uint3)round(pow(saturate(c),1/2.2)*127);
                    hit.tint=(1u<<21)|(rgb.r<<14)|(rgb.g<<7)|rgb.b;
                    hit.roughness=.94;
                }
            }
            ENDHLSL
        }
    }
    Fallback Off
}
