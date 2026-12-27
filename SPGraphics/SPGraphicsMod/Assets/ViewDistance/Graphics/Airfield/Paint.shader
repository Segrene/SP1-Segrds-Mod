Shader "SPGraphics/Paint"
{
    Properties
    {
        _MainTex("Theme colour and emission",2D)="white"{}
        _MetallicGlossMap("Theme metal and gloss",2D)="black"{}
        _Color("Paint tint",Color)=(1,1,1,1)
        _PaintGloss("Smoothness transfer",Vector)=(1,0,0,1)
        [HideInInspector] _SPGMap ("Local map", Vector)=(0,0,0,0)
        [HideInInspector] _SPGVisibility ("Visibility",2D)="black"{}
        [HideInInspector] _SPGSeat ("Cabin emitters",Vector)=(0,0,0,0)
    }
    SubShader
    {
        Tags {"RenderType"="Opaque" "Queue"="Geometry"}
        CGPROGRAM
        #pragma target 3.5
        #pragma surface surf Standard finalcolor:FinishPaint fullforwardshadows addshadow exclude_path:deferred exclude_path:prepass nolightmap nodynlightmap
        #include "UnityCG.cginc"
        float4 _PaintGloss;
        sampler2D _MainTex,_MetallicGlossMap;
        fixed4 _Color;
        struct Input { float2 uv_MainTex; float3 worldPos; float3 worldNormal; };
        #include "Flood.cginc"
        float4 _SPGSeat,_SPGSources[12],_SPGFlux[12];
        float4 _SPGUnder[6],_SPGShell[6];
        float4 _SPGShellCentre[6],_SPGShellExtent[6];
        float _SPGUnderCount;
        void FinishPaint(Input i,SurfaceOutputStandard o,inout fixed4 color)
        {
            ShadeLamp(i,o,color);
            // Limit only a matched under-floor point light in the small near-eye
            // region where shadow bias can skip a thin cockpit shell.
            #if defined(UNITY_PASS_FORWARDADD) && (defined(POINT) || defined(POINT_COOKIE))
            float3 eye=_WorldSpaceCameraPos-_SPGSeat.xyz;
            if(_SPGUnderCount>0 && dot(eye,eye)<0.01)
            {
                float3 d=i.worldPos-_SPGSeat.xyz;
                float shell=1-smoothstep(0.90,2.10,dot(d,d));
                [loop] for(int k=0;k<(int)_SPGUnderCount;k++)
                {
                    float3 delta=_WorldSpaceLightPos0.xyz-_SPGUnder[k].xyz;
                    if(dot(delta,delta)<0.0004)
                    {
                        // A visible receiver on the lamp side of the hull
                        // must keep its direct light, even near the eye.
                        float4 plane=_SPGShell[k];
                        float depth=plane.w-dot(plane.xyz,d);
                        float3 lamp=_SPGUnder[k].xyz-_SPGSeat.xyz;
                        float reach=dot(plane.xyz,lamp)-plane.w;
                        // Project the lamp-to-fragment segment onto the hit
                        // plane. A short strut cannot shade the whole cabin.
                        float t=saturate(reach/max(reach+depth,0.00001));
                        float3 at=lerp(lamp,d,t)-_SPGShellCentre[k].xyz;
                        float3 margin=_SPGShellExtent[k].xyz-abs(at);
                        float edge=min(margin.x,min(margin.y,margin.z));
                        float inside=smoothstep(0,0.035,depth)*smoothstep(-0.008,0,edge);
                        color.rgb*=1-shell*_SPGUnder[k].w*inside;
                    }
                }
            }
            #endif
        }
        float3 InstrumentLight(float3 world,float3 normal,float3 paint)
        {
            float3 eye=_WorldSpaceCameraPos-_SPGSeat.xyz;
            float3 local=world-_SPGSeat.xyz;
            if(_SPGSeat.w<0.5 || dot(eye,eye)>0.01 || dot(local,local)>5)return 0;
            float3 spill=0;
            [loop] for(int k=0;k<(int)_SPGSeat.w;k++)
            {
                float3 delta=_SPGSources[k].xyz-world;
                float d2=max(dot(delta,delta),1e-6);
                float r=_SPGSources[k].w;
                float q=d2/(r*r);
                float falloff=saturate(1-q);
                float lambert=saturate(dot(normal,delta)*rsqrt(d2));
                // Dials face the seat. Restrict their spill to that side of
                // the instrument panel and reject back-facing receivers.
                float3 axis=_SPGSeat.xyz-_SPGSources[k].xyz;
                float side=-dot(delta,axis)*rsqrt(max(dot(axis,axis)*d2,1e-12));
                float facing=smoothstep(0,0.18,side)*smoothstep(0,0.12,lambert);
                spill+=_SPGFlux[k].rgb*(0.24+0.76*lambert)*facing*falloff*falloff/(1+3*q);
            }
            return spill*(0.26+paint*0.74);
        }
        void surf(Input i,inout SurfaceOutputStandard o)
        {
            // Point palettes already select a single cell. A live replacement
            // can use another size or filter, including a separate metal map.
            float2 uv=i.uv_MainTex;
            float4 paint=tex2Dlod(_MainTex,float4(uv,0,0));
            float4 finish=tex2Dlod(_MetallicGlossMap,float4(uv,0,0));
            float metal=finish.r;
            #ifndef UNITY_COLORSPACE_GAMMA
                metal=LinearToGammaSpaceExact(metal);
            #endif
            o.Albedo=saturate(paint.rgb*_Color.rgb);
            o.Metallic=saturate(metal);
            o.Smoothness=clamp(finish.a*_PaintGloss.x+_PaintGloss.y,_PaintGloss.z,_PaintGloss.w);
            o.Emission=paint.rgb*paint.a;
            if(_WorldSpaceLightPos0.w<0.5)
            {
                o.Emission+=o.Albedo*(1-o.Metallic)*ApronBounce(i.worldPos,normalize(i.worldNormal))*0.38;
                o.Emission+=InstrumentLight(i.worldPos,normalize(i.worldNormal),o.Albedo);
            }
            o.Alpha=1;
        }
        ENDCG
    }
    Fallback "Diffuse"
}
