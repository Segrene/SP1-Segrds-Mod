Shader "Hidden/SPGraphics/Beacon"
{
    SubShader
    {
        Tags {"Queue"="Transparent+15" "RenderType"="Transparent" "IgnoreProjector"="True" "DisableBatching"="True"}
        Pass
        {
            ZWrite Off ZTest LEqual Cull Off Blend One One ColorMask RGB
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment lamp
            #pragma target 3.5
            #include "UnityCG.cginc"
            float _Night, _Naval;
            float3 _Approach;
            struct Input {float4 vertex:POSITION; float4 uv:TEXCOORD0; float4 color:COLOR;};
            struct Output {float4 pos:SV_POSITION;float2 uv:TEXCOORD0;float3 radiance:TEXCOORD1;};
            Output vert(Input v)
            {
                Output o;
                float3 eye=UnityObjectToViewPos(v.vertex);
                float z=max(0.1,-eye.z);
                // Tightly spaced deck lights otherwise add up to a solid white bar at sea.
                float distantDeck=_Naval*smoothstep(300,1800,z);
                float radius=max(v.uv.z,lerp(21,14,distantDeck)*z/(_ScreenParams.y*abs(UNITY_MATRIX_P._m11)));
                float3 localEye=mul(unity_WorldToObject,float4(_WorldSpaceCameraPos,1)).xyz;
                float threshold=v.uv.w;
                float3 tint=v.color.rgb;
                if(threshold>1.5)
                {
                    float3 view=localEye-v.vertex.xyz;
                    float slope=(view.y-_Approach.z)/max(1,length(view.xz));
                    tint=lerp(float3(1,0.015,0.003),float3(1,0.54,0.05),smoothstep(0.046,0.057,slope));
                    tint=lerp(tint,float3(0.73,1,0.86),smoothstep(0.066,0.081,slope));
                    tint*=smoothstep(0.55,0.96,dot(normalize(view.xz),_Approach.xy));
                }
                else if(abs(threshold)>0.5 && (localEye.z-v.vertex.z)*threshold<0)tint=float3(1,0.013,0.004);
                o.radiance=tint*_Night*(1-smoothstep(3500,8500,z))*lerp(1,0.55,saturate(z/2200));
                o.radiance*=lerp(1,0.22,distantDeck);
                eye.xy+=v.uv.xy*radius;
                o.pos=mul(UNITY_MATRIX_P,float4(eye,1));
                o.uv=v.uv.xy;
                return o;
            }
            float4 lamp(Output i):SV_Target
            {
                float d=dot(i.uv,i.uv);
                float w=5.4*exp2(-d*110)+0.42*exp2(-d*12)+0.061*exp2(-d*4);
                return float4(i.radiance*w*saturate(1-d),0);
            }
            ENDCG
        }
    }
}
