Shader "SPGraphics/FlightSources"
{
    Properties { _MainTex ("Source", 2D)="black" {} }
    SubShader
    {
        ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
        sampler2D _MainTex;
        float4 _MainTex_TexelSize;
        float4 _LightInput; // capture HDR, width, height
        float ReadEye(float2 uv)
        {
            float raw=SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0));
            #if defined(UNITY_REVERSED_Z)
                if(raw<=0)return 0;
            #else
                if(raw>=1)return 0;
            #endif
            return min(64000,LinearEyeDepth(raw));
        }

        float4 Capture(v2f_img i) : SV_Target
        {
            float2 colourUV=i.uv;
            #if UNITY_UV_STARTS_AT_TOP
                if(_MainTex_TexelSize.y<0)colourUV.y=1-colourUV.y;
            #endif
            float3 rgb=_LightInput.x>0?max(0,tex2D(_MainTex,colourUV).rgb):0;
            return float4(min(rgb,64),ReadEye(i.uv));
        }

        sampler2D _SPGFilmMap;
        float4 _SPGFilmEmission, _SPGFilmST;
        float4x4 _LightMatrix;
        float4 _LightView;
        struct Input
        {
            float4 pos : SV_POSITION;
            float2 uv : TEXCOORD0;
            float z : TEXCOORD1;
        };

        Input Vertex(appdata_base v)
        {
            Input o;
            float4 p=mul(unity_ObjectToWorld,v.vertex);
            o.pos=mul(_LightMatrix,p);
            o.uv=v.texcoord.xy*_SPGFilmST.xy+_SPGFilmST.zw;
            o.z=-dot(_LightView,p);
            return o;
        }

        float4 Emit(Input i) : SV_Target
        {
            float2 uv=i.pos.xy/_LightInput.yz;
            float z=ReadEye(uv);
            clip(min(z,max(.0006,i.z*.001)-abs(i.z-z))-.000001);
            return float4(min(64,_SPGFilmEmission.rgb*tex2D(_SPGFilmMap,i.uv).rgb),1);
        }
        ENDCG
        Pass
        {
            Name "SPG_RADIANCE"
            Cull Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Capture
            ENDCG
        }
        Pass
        {
            Name "SPG_EMITTER"
            ColorMask RGB
            Cull Back
            Blend One One
            BlendOp Max
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Emit
            ENDCG
        }
    }
}
