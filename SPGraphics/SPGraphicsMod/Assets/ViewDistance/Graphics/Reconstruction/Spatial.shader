Shader "Hidden/SPGraphics/FSR1"
{
    Properties { _MainTex ("Source", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        HLSLINCLUDE
        #include "UnityCG.cginc"
        #define A_GPU 1
        #define A_HLSL 1
        #include "FSR/ffx_a.h"
        #define FSR_EASU_F 1
        #define FSR_RCAS_F 1
        #define FSR_RCAS_DENOISE 1
        #include "FSR/ffx_fsr1.h"
        Texture2D<float4> _MainTex;
        SamplerState sampler_MainTex;
        float4 _Dimensions;
        float _Stops;
        // EASU and RCAS operate on the perceptual, display-referred signal.
        // Match the existing world presenter's display range before stock FX.
        float4 perceptual(float4 value)
        {
            #if defined(UNITY_COLORSPACE_GAMMA)
                return saturate(value);
            #else
                return sqrt(saturate(value));
            #endif
        }
        AF4 FsrEasuRF(AF2 p){return perceptual(_MainTex.GatherRed(sampler_MainTex,p));}
        AF4 FsrEasuGF(AF2 p){return perceptual(_MainTex.GatherGreen(sampler_MainTex,p));}
        AF4 FsrEasuBF(AF2 p){return perceptual(_MainTex.GatherBlue(sampler_MainTex,p));}
        AF4 FsrRcasLoadF(ASU2 p){return _MainTex.Load(int3(clamp(p,0,int2(_Dimensions.zw)-1),0));}
        void FsrRcasInputF(inout AF1 r,inout AF1 g,inout AF1 b){}
        float4 easu(v2f_img i):SV_Target
        {
            uint4 a,b,c,d;
            FsrEasuCon(a,b,c,d,_Dimensions.x,_Dimensions.y,_Dimensions.x,_Dimensions.y,_Dimensions.z,_Dimensions.w);
            float3 value;
            FsrEasuF(value,uint2(i.pos.xy),a,b,c,d);
            return float4(saturate(value),1);
        }
        float4 rcas(v2f_img i):SV_Target
        {
            uint4 config;
            FsrRcasCon(config,_Stops);
            float3 rgb;
            FsrRcasF(rgb.r,rgb.g,rgb.b,uint2(i.pos.xy),config);
            rgb=saturate(rgb);
            #if !defined(UNITY_COLORSPACE_GAMMA)
                rgb*=rgb;
            #endif
            return float4(rgb,1);
        }
        ENDHLSL
        Pass
        {
            Name "EASU"
            HLSLPROGRAM
            #pragma only_renderers d3d11
            #pragma target 5.0
            #pragma vertex vert_img
            #pragma fragment easu
            ENDHLSL
        }
        Pass
        {
            Name "RCAS"
            HLSLPROGRAM
            #pragma only_renderers d3d11
            #pragma target 5.0
            #pragma vertex vert_img
            #pragma fragment rcas
            ENDHLSL
        }
    }
    Fallback Off
}
