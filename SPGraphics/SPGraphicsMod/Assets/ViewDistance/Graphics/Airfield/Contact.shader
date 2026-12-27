Shader "Hidden/SPGraphics/TireContact"
{
    SubShader
    {
        Tags {"Queue"="Transparent-40" "RenderType"="Transparent" "DisableBatching"="True"}
        Pass
        {
            ZWrite Off ZTest LEqual Cull Off Offset -1,-1
            Blend Zero OneMinusSrcAlpha ColorMask RGB
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct Out {float4 clip:SV_POSITION;float2 p:TEXCOORD0;};
            Out vert(float4 v:POSITION)
            {
                Out o;o.clip=UnityObjectToClipPos(v);o.p=v.xz;return o;
            }
            float4 frag(Out i):SV_Target
            {
                float r=dot(i.p,i.p);
                float a=(0.47*exp2(-5*r)+0.48*exp2(-28*r))*saturate(1-r);
                return float4(0,0,0,a);
            }
            ENDCG
        }
    }
}
