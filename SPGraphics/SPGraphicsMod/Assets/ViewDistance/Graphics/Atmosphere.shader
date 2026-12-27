Shader "Hidden/SPGraphics/Atmosphere"
{
    Properties
    {
        _MainTex ("Source", 2D) = "black" {}
        _Stone ("Rock detail", 2D) = "gray" {}
        _Grit ("Grain", 2D) = "gray" {}
        _LandHeight ("Terrain height", 2D) = "black" {}
        _NightWeight ("Night exposure", Range(0,1)) = 0
    }
    SubShader
    {
        CGINCLUDE
        #include "UnityCG.cginc"
        // A cleared CameraPlane texel contains world colour, but no local
        // surface. Keep it outside the 850 m kernel and its depth weights.
        float ContactEyeDepth(float raw)
        {
            #if defined(UNITY_REVERSED_Z)
            if(raw<=0)return 100000;
            #else
            if(raw>=1)return 100000;
            #endif
            return LinearEyeDepth(raw);
        }
        ENDCG

        Pass
        {
            Name "AERIAL"
            ZTest Always ZWrite Off Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment scatter
            #include "UnityCG.cginc"
            #include "WorldSun.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _WWOptics, _Sun, _LightGrid, _Shafts;
            float3 _AirX, _AirY, _AirZ;
            #include "Aerial.cginc"

            // Screen-space visibility towards the stock sun. Keep the dome
            // and near aircraft intact. The weather mod owns its own shafts.
            float3 sunlight(float2 uv, float depth)
            {
                float2 delta=_Shafts.xy-uv;
                float radius=length(delta*float2(_Shafts.w,1));
                float2 edge=min(_Shafts.xy,1-_Shafts.xy);
                float strength=_Shafts.z*smoothstep(0,0.12,min(edge.x,edge.y));
                strength*=smoothstep(0.0,0.1,_Sun.y)*smoothstep(35,600,depth);
                strength*=1-smoothstep(0.03,0.58,radius);
                UNITY_BRANCH if(strength<=0.001) return 0;
                float jitter=frac(52.982*frac(dot(floor(uv*_ScreenParams.xy),float2(0.06711056,0.00583715))));
                float open=0;
                [unroll] for(int k=0;k<16;k++)
                {
                    float t=(k+jitter)/16.0;
                    float z=Linear01Depth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv+delta*t,0,0)));
                    open+=smoothstep(0.97,0.999,z);
                }
                float3 tint=lerp(float3(1,0.58,0.27),float3(1,0.92,0.8),smoothstep(0.04,0.45,_Sun.y));
                return tint*(strength*0.095*(open/16.0)*exp(-4*radius));
            }

            float4 scatter(v2f_img i) : SV_Target
            {
                // The main camera changes its near plane as it orbits the aircraft.
                // At extended range LinearEyeDepth(clear) can fall below 99.9% of far.
                // Test the hardware clear value before treating sky as a haze receiver.
                float raw=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv);
                #if defined(UNITY_REVERSED_Z)
                    bool sky=raw<=0;
                #else
                    bool sky=raw>=1;
                #endif
                float depth=sky?_ProjectionParams.z:LinearEyeDepth(raw);
                float3 shafts=sunlight(i.uv,depth);
                if (sky || depth>=_ProjectionParams.z*0.999) return float4(shafts,0);
                float2 xy=i.uv*2-1;
                float3 ray=_AirZ+xy.x*_AirX+xy.y*_AirY;
                float3 dir=normalize(ray);
                float reach=min(80000,depth*length(ray));
                float4 result=0;
                aerial(result,dir,reach,depth,min(reach,14500));
                if (_SPWorldSunSlopeV1.w>0 && result.a>0.001)
                {
                    // The local visibility field only covers the near portion.
                    float nearPath=min(reach,3000);
                    float shadow=0;
                    [unroll] for(int k=0;k<6;k++)
                        shadow+=worldSunShadow(dir*(nearPath*((k+0.5)/6.0)));
                    result.rgb*=1-0.52*(shadow/6.0)*(nearPath/reach);
                }
                result.rgb+=shafts;
                return result;
            }
            ENDCG
        }
        Pass
        {
            Name "CONTACT"
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment contact
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _MainTex;
            float4 _Pixels, _MainTex_TexelSize, _Contact;
            float3 _AirX, _AirY, _AirZ;

            float3 surface(float2 uv)
            {
                float2 xy=uv*2-1;
                return (_AirZ+xy.x*_AirX+xy.y*_AirY)*
                    ContactEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
            }
            float3 shortest(float3 a,float3 b) { return dot(a,a)<dot(b,b)?a:b; }

            // Short-range, single-view approximation. A radius in world units
            // bounds both the shadow and bounce contributions across depth edges.
            float4 contact(v2f_img i) : SV_Target
            {
                // A half-size texel otherwise straddles four depth texels.
                // Pick the same full-size centre for all finite differences.
                float2 uv=(floor(i.uv/_Pixels.xy+0.01)+0.5)*_Pixels.xy;
                float3 p=surface(uv);
                float d=length(p);
                UNITY_BRANCH if (d<0.25 || d>850) return 0;
                float2 stepUV=_Pixels.xy;
                float2 dx=float2(stepUV.x,0),dy=float2(0,stepUV.y);
                float3 tangent=shortest(surface(uv+dx)-p,p-surface(uv-dx));
                float3 bitangent=shortest(surface(uv+dy)-p,p-surface(uv-dy));
                float3 n=cross(tangent,bitangent);
                n*=rsqrt(max(1e-18,dot(n,n)))*(dot(n,p)>0?-1:1);
                float radius=clamp(0.07*d,0.65,12);
                // Keep the 1080p footprint when the internal resolution
                // changes. Recover a short, bounded contact radius at the
                // wheel without spreading the finite taps across the view.
                float height=2*_Pixels.w;
                float projected=_Contact.w/d;
                float limit=max(52.0,height*(52.0/1080.0));
                float pixels=min(radius*projected,max(limit,min(0.20*projected,0.08*height)));
                float2 dir=float2(1,0);
                float4 sum=0;
                [loop] for(int j=0;j<(int)_Contact.z;j++)
                {
                    float f=(j+0.6)/_Contact.z;
                    float2 q=uv+dir*stepUV*(1.5+pixels*f*f);
                    dir=mul(float2x2(-0.73737,-0.67549,0.67549,-0.73737),dir);
                    if(any(q<=0) || any(q>=1)) continue;
                    // Match depth and color to an actual texel, including at 4K.
                    q=(floor(q/stepUV)+0.5)*stepUV;
                    float3 v=surface(q)-p;
                    float r2=max(1e-8,dot(v,v));
                    float w=saturate(dot(v,n)*rsqrt(r2)-0.085)*saturate(1-r2/(radius*radius));
                    #if UNITY_UV_STARTS_AT_TOP
                    if(_MainTex_TexelSize.y<0) q.y=1-q.y;
                    #endif
                    float3 radiance=saturate(tex2Dlod(_MainTex,float4(q,0,0)).rgb);
                    sum+=float4(radiance,1)*w;
                }
                sum*=(1-smoothstep(550,850,d))/_Contact.z;
                return float4(sum.rgb*(_Contact.y*0.56),min(0.42,sum.a*(_Contact.x*1.9)));
            }
            ENDCG
        }
        Pass
        {
            Name "RESOLVE_CONTACT"
            ZTest Always ZWrite Off Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment resolveContact
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _MainTex;
            float4 _Pixels;

            float4 resolveContact(v2f_img i) : SV_Target
            {
                float z=ContactEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv));
                UNITY_BRANCH if(z>850) return 0;
                float2 p=(i.uv-0.5*_Pixels.xy)*_Pixels.zw-0.5;
                float2 t=frac(p);
                float4 sum=0;
                float weight=0;
                [unroll] for(int k=0;k<4;k++)
                {
                    float2 offset=float2(k%2,k/2);
                    float2 uv=(floor(p)+offset+0.5)/_Pixels.zw;
                    float2 at=(floor(uv/_Pixels.xy+0.01)+0.5)*_Pixels.xy;
                    float depth=ContactEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(at,0,0)));
                    float2 bilinear=lerp(1-t,t,offset);
                    float w=bilinear.x*bilinear.y*saturate(1-abs(depth-z)/(0.025+z*0.009));
                    sum+=tex2Dlod(_MainTex,float4(uv,0,0))*w;
                    weight+=w;
                }
                return sum/max(weight,0.2);
            }
            ENDCG
        }
        Pass
        {
            Name "CLIFF_DETAIL"
            ZTest Always ZWrite Off Cull Off
            Blend DstColor SrcAlpha ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment detail
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _Stone, _LandHeight, _Grit;
            float4 _Earth;
            float3 _Sun;
            float3 _AirX,_AirY,_AirZ,_LandEye;
            float4 _LandBounds,_LandScale;
            float ground(float2 uv)
            {
                return UnpackHeightmap(tex2Dlod(_LandHeight,float4(uv,0,0)))*_LandScale.y;
            }
            float4 detail(v2f_img i):SV_Target
            {
                float z=LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv));
                float2 s=i.uv*2-1;
                float3 p=_LandEye+(_AirZ+_AirX*s.x+_AirY*s.y)*z;
                float3 normal=cross(ddx(p),ddy(p));
                normal*=rsqrt(max(dot(normal,normal),1e-14));
                float2 uv=(p.xz-_LandBounds.xy)*_LandBounds.zw;
                float slope=1-smoothstep(0.53,0.87,abs(normal.y));
                float w=_Earth.y*slope*(1-smoothstep(440,1500,z))*smoothstep(20,80,p.y);
                float low=_Earth.x*(1-slope)*(1-smoothstep(210,730,z))*smoothstep(1.5,3.5,z);
                UNITY_BRANCH if(w+low<=0.001 || any(uv<=0)||any(uv>=1))return float4(0,0,0,1);
                // Restrict detail to the visible terrain surface. A vehicle or
                // building in front of the cliff must keep its own material.
                float2 coord=uv*_LandScale.z+_LandScale.w;
                float h=ground(coord)+_LandScale.x;
                // A narrow height match keeps tarmac, hulls, buildings and
                // cockpit surfaces out of the fine grain on flat ground.
                float elev=h+_Earth.w;
                low*=1-smoothstep(0.055+z*0.0004,0.30+z*0.0022,abs(h-p.y));
                low*=smoothstep(0.12,0.75,elev);
                UNITY_BRANCH if(low>0.001)
                {
                    float ice=step(0.5,_Earth.z)*(1-step(1.5,_Earth.z));
                    float sand=max(step(1.5,_Earth.z),1-smoothstep(2.5,8.5,elev))*(1-ice);
                    float2 a=float2(dot(p.xz,float2(0.86,0.51)),dot(p.xz,float2(-0.51,0.86)));
                    float lod=log2(max(1,z*0.14));
                    float3 mid=tex2Dlod(_Stone,float4(a/26.0,0,lod)).rgb;
                    float3 m=tex2Dlod(_Stone,float4(0.5,0.5,0,12)).rgb;
                    float grain=clamp(mid.g/max(m.g,0.03)-1,-0.65,0.72);
                    float micro=tex2Dlod(_Grit,float4(p.xz/3.25,0,lod+1.5)).g;
                    float mean=tex2Dlod(_Grit,float4(0.5,0.5,0,12)).g;
                    float grit=clamp(micro/max(mean,0.03)-1,-0.5,0.5);
                    float wave=sin(25*a.y+2*sin(1.53*a.x)+2.3*grain+0.9*grit);
                    float drift=sin(3.7*a.y+1.6*sin(a.x*0.59)+1.5*grain);
                    float sun=0.36+0.64*saturate(_Sun.y*3);
                    float grass=grain*0.45+grit*0.48;
                    float ripples=grain*0.22+grit*0.20+wave*0.11*(1-smoothstep(14,65,z));
                    float snow=grain*0.17+grit*0.14+drift*0.08*(1-smoothstep(40,240,z));
                    float relief=lerp(lerp(grass,ripples,sand),snow,ice);
                    float3 tint=lerp(lerp(float3(0.98,1.04,0.94),float3(1.05,1,0.93),sand),float3(0.94,0.98,1.04),ice);
                    return float4(0.5+low*(tint*(1+clamp(relief*sun,-0.39,0.39))-1),0.5);
                }
                w*=1-smoothstep(1.5,6+0.007*z,abs(h-p.y));
                UNITY_BRANCH if(w<=0.001)return float4(0,0,0,1);
                // A vertical wall can be within the terrain LOD height error.
                // Require the underlying heightmap to be steep there as well.
                float2 dx=float2(2*_LandScale.w,0);
                float2 slopeXZ=float2(ground(coord+dx)-ground(coord-dx),
                    ground(coord+dx.yx)-ground(coord-dx.yx))*_LandBounds.zw*(_LandScale.z/(2*dx.x));
                w*=smoothstep(0.10,0.42,dot(slopeXZ,slopeXZ));
                UNITY_BRANCH if(w<=0.001)return float4(0,0,0,1);
                float mixX=smoothstep(0.23,0.78,abs(normal.x));
                float lod=log2(max(1,0.018*z));
                float3 x=tex2Dlod(_Stone,float4(frac(p.zy/44),0,lod)).rgb;
                float3 y=tex2Dlod(_Stone,float4(frac(p.xy/44),0,lod)).rgb;
                float3 fine=tex2Dlod(_Stone,float4(frac((p.xy+p.zy*float2(0.84,-0.25))/8.7),0,lod+2)).rgb;
                float3 stone=lerp(y,x,mixX)*0.75+fine*0.25;
                // Read both samples in the player's colour space. The bundle
                // compiler and the host need not use the same sRGB settings.
                float3 mean=tex2Dlod(_Stone,float4(0.5,0.5,0,12)).rgb;
                float contrast=lerp(0.86,1.58,smoothstep(0.2,0.35,mean.g));
                float3 grain=clamp((stone/max(mean,0.05)-1)*contrast,-0.47,0.63);
                return float4(0.5+0.69*w*grain,0.5+0.20*w*grain.g);
            }
            ENDCG
        }
        Pass
        {
            Name "NIGHT"
            ZTest Always ZWrite Off Cull Off ColorMask RGB
            Blend Zero SrcAlpha
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment night
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float _NightWeight;
            float4 night(v2f_img i):SV_Target
            {
                float3 c=tex2D(_MainTex,i.uv).rgb;
                #if defined(UNITY_COLORSPACE_GAMMA)
                    c=GammaToLinearSpace(c);
                #endif
                // Use one multiplier for all channels, including saturated
                // approach lights. Never amplify an emitter or spread its halo.
                float peak=max(c.r,max(c.g,c.b));
                float exposure=0.29+0.12*(1-smoothstep(0,0.017,peak))
                                   +0.58*smoothstep(0.026,0.38,peak);
                // Leave the destination in its native color space and apply
                // only the attenuation. This also preserves its MSAA samples.
                return float4(0,0,0,lerp(1,exposure,_NightWeight));
            }
            ENDCG
        }
    }
    Fallback Off
}
