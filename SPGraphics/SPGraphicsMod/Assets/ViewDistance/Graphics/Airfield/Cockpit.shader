Shader "Hidden/SPGraphics/Cockpit"
{
    Properties
    {
        _MainTex ("Display field",2D)="black"{}
        _Environment ("Aircraft probe",Cube)=""{}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #pragma target 3.5
        #include "UnityCG.cginc"
        sampler2D _MainTex, _SPGSeatSource, _SPGAtlas;
        UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
        float _SPGSeatDepth;
        samplerCUBE _Environment;
        float4 _MainTex_TexelSize, _SPGSpan, _SPGOptics, _Solar;
        float4 _SPGSeat, _SPGSources[12], _SPGFlux[12];
        struct Attributes
        {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
            float2 uv : TEXCOORD0;
            fixed4 color : COLOR;
        };
        struct Varyings
        {
            float4 pos : SV_POSITION;
            float4 screen : TEXCOORD0;
            float2 uv : TEXCOORD1;
            float3 normal : TEXCOORD2;
            float3 world : TEXCOORD3;
            fixed4 tint : COLOR;
        };
        Varyings MeshVertex(Attributes v)
        {
            Varyings o;
            o.pos=UnityObjectToClipPos(v.vertex);
            o.screen=ComputeScreenPos(o.pos);
            o.uv=v.uv;
            o.normal=UnityObjectToWorldNormal(v.normal);
            o.world=mul(unity_ObjectToWorld,v.vertex).xyz;
            o.tint=v.color;
            return o;
        }
        float3 SourceAt(Varyings i)
        {
            float2 uv=i.screen.xy/i.screen.w;
            if(_SPGSeatDepth>0.5)
            {
                float depth=LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,uv));
                clip(depth+0.009-i.screen.w);
            }
            return saturate(tex2D(_SPGSeatSource,uv).rgb);
        }
        half4 Dial(Varyings i):SV_Target
        {
            float3 c=SourceAt(i);
            float level=max(c.r,max(c.g,c.b));
            float3 emission=c*smoothstep(0.09,0.58,level)*float3(0.58,0.45,0.30);
            return half4(emission,0);
        }
        half4 Glyph(Varyings i):SV_Target
        {
            float3 c=SourceAt(i);
            float atlas=tex2D(_SPGAtlas,i.uv).a;
            float mask=smoothstep(0.31,0.55,atlas)*i.tint.a;
            return half4(c*smoothstep(0.025,0.40,max(c.r,max(c.g,c.b)))*mask,0);
        }
        float3 Convolve(float2 uv)
        {
            float2 stepUV=_SPGSpan.xy*abs(_MainTex_TexelSize.xy)*max(1,_ScreenParams.y/420.0);
            float3 glow=tex2D(_MainTex,uv).rgb*0.227027;
            glow+=(tex2D(_MainTex,uv+stepUV*1.384615).rgb+tex2D(_MainTex,uv-stepUV*1.384615).rgb)*0.316216;
            glow+=(tex2D(_MainTex,uv+stepUV*3.230769).rgb+tex2D(_MainTex,uv-stepUV*3.230769).rgb)*0.070270;
            return glow;
        }
        half4 Spread(v2f_img i):SV_Target {return half4(Convolve(i.uv),0);}
        half4 Glow(v2f_img i):SV_Target
        {
            float3 value=Convolve(i.uv)*_SPGOptics.x*lerp(0.16,0.42,_SPGOptics.y);
            return half4(value,0);
        }
        half4 ReflectPane(Varyings i):SV_Target
        {
            float3 v=normalize(_WorldSpaceCameraPos-i.world);
            float3 n=normalize(i.normal);
            float3 reflected=reflect(-v,n);
            float angle=saturate(abs(dot(v,n)));
            float fresnel=0.035+0.55*pow(1-angle,5);
            float3 light=texCUBElod(_Environment,float4(reflected,1.3)).rgb*_SPGOptics.z;
            light=light/(1+light*0.5);
            float sun=pow(saturate(dot(reflected,_Solar.xyz)),380)*_Solar.w;
            float3 result=(light*0.56+float3(1,0.88,0.73)*sun*1.7)*fresnel;
            [loop] for(int j=0;j<(int)_SPGSeat.w;j++)
            {
                float3 d=_SPGSources[j].xyz-i.world;
                float axial=dot(d,reflected);
                float3 radial=d-axial*reflected;
                float radius=0.19*_SPGSources[j].w;
                float spec=exp2(-dot(radial,radial)/max(radius*radius,1e-6))*step(0.01,axial);
                float3 axis=_SPGSeat.xyz-_SPGSources[j].xyz;
                float side=-dot(d,axis)*rsqrt(max(dot(axis,axis)*dot(d,d),1e-12));
                result+=_SPGFlux[j].rgb*spec*(0.08+fresnel)*smoothstep(0,0.18,side);
            }
            return half4(min(result,0.20),0);
        }
        ENDCG
        Pass
        {
            Name "DIAL"
            Blend One One
            CGPROGRAM
            #pragma vertex MeshVertex
            #pragma fragment Dial
            ENDCG
        }
        Pass
        {
            Name "DYNAMIC_LABEL"
            Blend One One
            CGPROGRAM
            #pragma vertex MeshVertex
            #pragma fragment Glyph
            ENDCG
        }
        Pass
        {
            Name "SPREAD"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Spread
            ENDCG
        }
        Pass
        {
            Name "COMPOSITE"
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Glow
            ENDCG
        }
        Pass
        {
            Name "INSIDE_GLASS"
            Blend One One
            ColorMask RGB
            ZTest LEqual
            CGPROGRAM
            #pragma vertex MeshVertex
            #pragma fragment ReflectPane
            ENDCG
        }
    }
}
