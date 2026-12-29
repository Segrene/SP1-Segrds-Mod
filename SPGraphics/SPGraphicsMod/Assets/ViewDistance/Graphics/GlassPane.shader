Shader "Hidden/SPGraphics/GlassPane"
{
    Properties
    {
        _ZWrite ("Depth",Float) = 0
        _Ready ("Ready",Float) = 0
    }
    SubShader
    {
        Tags {"Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True"}
        Pass
        {
            Cull Back ZWrite [_ZWrite] ZTest LEqual ColorMask RGB
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            sampler2D _SPGBackdrop,_SPGReflection,_SPGFilter;
            float _Ready;
            struct v2f {float4 pos:SV_POSITION; float4 screen:TEXCOORD0;};
            v2f vert(float4 position:POSITION)
            {
                v2f o;
                o.pos=UnityObjectToClipPos(position);
                o.screen=ComputeScreenPos(o.pos);
                return o;
            }
            float4 frag(v2f i):SV_Target
            {
                clip(_Ready-.5);
                float2 uv=i.screen.xy/i.screen.w;
                float4 reflection=tex2D(_SPGReflection,uv);
                float4 trans=tex2D(_SPGFilter,uv);
                float2 bend=float2(reflection.a,trans.a);
                float3 colour=tex2D(_SPGBackdrop,saturate(uv+bend)).rgb;
                #if defined(UNITY_COLORSPACE_GAMMA)
                    colour=GammaToLinearSpace(colour);
                #endif
                colour=colour*trans.rgb+reflection.rgb;
                #if defined(UNITY_COLORSPACE_GAMMA)
                    colour=LinearToGammaSpace(colour);
                #endif
                return float4(colour,1);
            }
            ENDCG
        }
    }
}
