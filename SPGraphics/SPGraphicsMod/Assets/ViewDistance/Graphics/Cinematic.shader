Shader "SPGraphics/Cinematic"
{
    Properties { _MainTex ("Source",2D)="white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _MainTex_TexelSize;
        sampler3D _CinemaLut;
        sampler2D _SPGGlare0, _SPGGlare1, _SPGGlare2, _SPGGlare3;
        float4 _FilmControls; // grade, grain, bloom, flare
        float4 _FilmImage; // exposure / sample count, photo, aspect, seed
        float4 _FilmSource[4]; // UV, brightness, radius
        float4 _FilmTint[4];
        int _FilmCount;
        float _FilmFlip;

        float3 Bright(float2 uv)
        {
            float3 c=max(0,tex2D(_MainTex,uv).rgb*_FilmImage.x);
            float y=max(c.r,max(c.g,c.b));
            return min(64,c*max(0,y-1)/max(.001,y));
        }

        float4 Extract(v2f_img i) : SV_Target
        {
            float2 d=.5*abs(_MainTex_TexelSize.xy);
            return float4(.25*(Bright(i.uv+d)+Bright(i.uv-d)+Bright(i.uv+float2(d.x,-d.y))+Bright(i.uv+float2(-d.x,d.y))),1);
        }

        float4 Down(v2f_img i) : SV_Target
        {
            float2 d=abs(_MainTex_TexelSize.xy);
            float3 c=tex2D(_MainTex,i.uv).rgb*4;
            c+=2*(tex2D(_MainTex,i.uv+d.xy*float2(1,0)).rgb+tex2D(_MainTex,i.uv-d.xy*float2(1,0)).rgb+
                  tex2D(_MainTex,i.uv+d.xy*float2(0,1)).rgb+tex2D(_MainTex,i.uv-d.xy*float2(0,1)).rgb);
            c+=tex2D(_MainTex,i.uv+d).rgb+tex2D(_MainTex,i.uv-d).rgb+
               tex2D(_MainTex,i.uv+float2(d.x,-d.y)).rgb+tex2D(_MainTex,i.uv+float2(-d.x,d.y)).rgb;
            return float4(c/16,1);
        }

        float3 Bloom(float2 uv)
        {
            return .18*tex2D(_SPGGlare0,uv).rgb+.29*tex2D(_SPGGlare1,uv).rgb+
                   .32*tex2D(_SPGGlare2,uv).rgb+.21*tex2D(_SPGGlare3,uv).rgb;
        }

        // The plane clears depth and keeps the world colour. Its occupied
        // pixels replace the distant light, including with a black occluder.
        sampler2D _FilmNear, _FilmVisibility, _FilmAir;
        float _FilmWeather;
        float SunTransmission(float2 uv,float z)
        {
            if(_FilmWeather<.5 || z<65500)return 1;
            return saturate(1-tex2Dlod(_FilmAir,float4(uv,0,0)).a);
        }
        float LampVisible(float depth,float lampZ)
        {
            return depth<=0 || depth+min(.05,lampZ*.001)>=lampZ ? 1:0;
        }

        float4 Lights(v2f_img i) : SV_Target
        {
            float4 front=tex2D(_FilmNear,i.uv);
            float4 pixel=front.a>0?front:tex2D(_MainTex,i.uv);
            float2 scale=float2(_FilmImage.z,1);
            [loop] for(int j=0;j<_FilmCount;j++)
            {
                float4 lamp=_FilmSource[j];
                float4 tint=_FilmTint[j];
                float2 v=(i.uv-lamp.xy)*scale;
                float radius=max(.0015,.005*lamp.w);
                float disk=1-smoothstep(.55,1,length(v)/radius);
                float intensity=disk*LampVisible(pixel.a,tint.w)*lamp.z*SunTransmission(lamp.xy,tint.w);
                pixel.rgb=max(pixel.rgb,tint.rgb*intensity*6);
            }
            return pixel;
        }

        float3 Glints(float2 uv)
        {
            float2 scale=float2(_FilmImage.z,1);
            float3 c=0;
            [loop] for(int j=0;j<_FilmCount;j++)
            {
                float4 lamp=_FilmSource[j];
                if(_FilmImage.y==0)
                {
                    float depth=tex2Dlod(_FilmVisibility,float4(lamp.xy,0,0)).a;
                    lamp.z*=LampVisible(depth,_FilmTint[j].w)*SunTransmission(lamp.xy,_FilmTint[j].w);
                }
                float2 d=(uv-lamp.xy)*scale/max(.05,lamp.w);
                float2 axis=(lamp.xy-.5)*scale;
                float2 p=(uv-.5)*scale;
                float f=1/(1+dot(d,d)*650);
                float streak=exp2(-abs(d.y)*460-abs(d.x)*10);
                float halo=length(p+.55*axis);
                float disc=1-smoothstep(.04,.047,halo);
                float rim=exp2(-abs(halo-.044)*600);
                float small=1-smoothstep(.013,.017,length(p+.94*axis));
                float3 tint=_FilmTint[j].rgb;
                c+=lamp.z*(tint*(f*.54+streak*.19)+float3(.18,.5,.38)*(rim*.08+disc*.06)+
                    float3(.7,.32,.12)*small*.12);
            }
            return c;
        }

        float Noise(float2 p)
        {
            float3 q=frac(float3(p.xyx+_FilmImage.w*17.0)*float3(.1031,.1030,.0973));
            q+=dot(q,q.yzx+33.33);
            return frac((q.x+q.y)*q.z);
        }

        float4 Finish(v2f_img i) : SV_Target
        {
            float2 uv=i.uv;
            if(_FilmFlip>0)uv.y=1-uv.y;
            float4 source=tex2D(_MainTex,uv);
            float3 c=max(0,source.rgb*_FilmImage.x);
            if(_FilmControls.z>0)c+=Bloom(i.uv)*_FilmControls.z;
            if(_FilmControls.w>0)c+=Glints(i.uv)*_FilmControls.w;
            if(_FilmImage.y>0)
            {
                c=min(10000,c);
                c=saturate(c*(2.51*c+.03)/(c*(2.43*c+.59)+.14));
            }
            // Work on the display transform, never on accumulated radiance
            // or the motion-vector and reconstruction inputs.
            c=float3(LinearToGammaSpaceExact(c.r),LinearToGammaSpaceExact(c.g),LinearToGammaSpaceExact(c.b));
            if(_FilmControls.x>0)
                c=lerp(c,tex3D(_CinemaLut,(saturate(c)*31+.5)/32).rgb,_FilmControls.x);
            if(_FilmControls.y>0)
            {
                float g=Noise(i.pos.xy)-Noise(i.pos.yx+float2(29,13));
                float y=saturate(dot(c,float3(.2126,.7152,.0722)));
                c+=g*(.018+.21*y*(1-y))*_FilmControls.y;
            }
            if(_FilmImage.y>0)return float4(saturate(c),1);
            return float4(GammaToLinearSpaceExact(max(c.r,0)),GammaToLinearSpaceExact(max(c.g,0)),
                          GammaToLinearSpaceExact(max(c.b,0)),source.a);
        }
        ENDCG
        Pass
        {
            Name "SPG_EXTRACT"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Extract
            ENDCG
        }
        Pass
        {
            Name "SPG_SCATTER"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Down
            ENDCG
        }
        Pass
        {
            Name "SPG_FILM"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Finish
            ENDCG
        }
        Pass
        {
            Name "SPG_VISIBLE_LIGHTS"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Lights
            ENDCG
        }
    }
}
