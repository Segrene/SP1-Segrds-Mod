Shader "Hidden/SPGraphics/SurfaceReflections"
{
    Properties { _MainTex ("Source", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZTest Always ZWrite Off
        CGINCLUDE
        #include "UnityCG.cginc"
        UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
        float4 _SPGFull, _SPGGrid;
        float _SPGUnified;

        // Choose exactly the same input pixel as the ray-generation shader.
        int2 InputPixel(int2 id)
        {
            return int2(((2u*uint2(id)+1u)*(uint2)_SPGFull.xy)/(2u*(uint2)_SPGGrid.xy));
        }

        // The last fraction of the near camera's frustum is visible geometry
        // right up to the split. Reject the depth clear value, not a distance band.
        float ReceiverDepth(float raw)
        {
            #if defined(UNITY_REVERSED_Z)
            if(raw<=0)return 0;
            #else
            if(raw>=1)return 0;
            #endif
            return LinearEyeDepth(raw);
        }

        float CaptureDepth(v2f_img i) : SV_Target
        {
            int2 id=int2(i.uv*_SPGGrid.xy);
            float2 uv=(InputPixel(id)+0.5)*_SPGFull.zw;
            return ReceiverDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
        }

        Texture2D<float4> _SPGSurfaceLight, _SPGSurfaceGuide;
        float3 _WTX, _WTY, _WTZ;

        float3 DecodeNormal(float2 e)
        {
            float3 n=float3(e,1-abs(e.x)-abs(e.y));
            n.xy-=max(0,-n.z)*float2(n.x>=0 ? 1 : -1,n.y>=0 ? 1 : -1);
            return normalize(n);
        }

        // Compare a sample's plane with the visible pixel. A fixed depth
        // threshold alone rejects the continuous slope of a grazing mirror.
        float Support(int2 samplePixel,float4 guide,float3 n,int2 pixel,float3 view,float depth)
        {
            float2 delta=(samplePixel-pixel)*(2*_SPGFull.zw);
            float3 gap=(guide.z-depth)*view+(_WTX*delta.x+_WTY*delta.y)*guide.z;
            float error=abs(dot(n,gap))/max(0.0015,depth*0.00085);
            return 1-smoothstep(0.65,1.8,error);
        }

        float4 Composite(v2f_img i) : SV_Target
        {
            float depth=ReceiverDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv));
            if(depth<=0)return 0;
            int2 pixel=int2(i.uv*_SPGFull.xy);
            int2 centre=int2(i.uv*_SPGGrid.xy);
            float2 ndc=i.uv*2-1;
            float3 view=_WTZ+_WTX*ndc.x+_WTY*ndc.y;
            float4 guide=_SPGSurfaceGuide.Load(int3(centre,0));
            float4 light=0;
            float weight=0;
            int2 anchor=centre;
            if(all(_SPGGrid.xy==_SPGFull.xy))
            {
                if(guide.z<=0)return 0;
                light=_SPGSurfaceLight.Load(int3(centre,0));
                weight=1;
            }
            else
            {
                // Bracket the target with the actual snapped sample locations.
                // This also handles fractional ratios and one-pixel borders.
                int2 first=InputPixel(centre);
                int2 offset=pixel-first;
                int2 stepXY=int2(offset.x<0 ? -1 : 1,offset.y<0 ? -1 : 1);
                int2 other=clamp(centre+stepXY,0,int2(_SPGGrid.xy)-1);
                int2 span=InputPixel(other)-first;
                float2 f=saturate(abs(float2(offset))/max(1,abs(span)));
                float best=0;
                [unroll] for(int j=0;j<4;j++)
                {
                    int2 bit=int2(j&1,j>>1);
                    int2 q=centre+bit*(other-centre);
                    float4 g=_SPGSurfaceGuide.Load(int3(q,0));
                    if(g.z<=0)continue;
                    float2 k=lerp(1-f,f,bit);
                    float w=k.x*k.y*Support(first+bit*span,g,DecodeNormal(g.xy),pixel,view,depth);
                    if(w>best){best=w;guide=g;anchor=q;}
                    light+=w*_SPGSurfaceLight.Load(int3(q,0));
                    weight+=w;
                }
                if(weight<0.001)return 0;
            }

            float coverage=smoothstep(0.05,0.78,weight);
            light/=weight;
            // A deterministic footprint on the same receiver broadens the
            // reflected image. Keep sharp paint and silhouettes unfiltered.
            float radius=_SPGUnified>0 ? 0 : min(6,guide.w*guide.w*_SPGGrid.y/20);
            UNITY_BRANCH if(radius>0.35)
            {
                float3 normal=DecodeNormal(guide.xy);
                float4 sum=light;
                float count=1;
                int inner=max(1,(int)round(radius*0.48));
                int outer=max(1,(int)round(radius*0.72));
                [loop] for(int tap=0;tap<8;tap++)
                {
                    int2 d=int2((tap&1)==0 ? 1 : -1,(tap&2)==0 ? 1 : -1);
                    int2 q=anchor+(tap<4 ? (tap<2 ? int2(d.x,0) : int2(0,d.x))*inner : d*outer);
                    float4 g=_SPGSurfaceGuide.Load(int3(q,0));
                    if(g.z<=0)continue;
                    float3 n=DecodeNormal(g.xy);
                    float w=(tap<4 ? 0.76 : 0.42)*smoothstep(0.95,0.999,dot(n,normal));
                    w*=1-smoothstep(0.04,0.14,abs(g.w-guide.w));
                    w*=Support(InputPixel(q),g,n,pixel,view,depth);
                    sum+=w*_SPGSurfaceLight.Load(int3(q,0));
                    count+=w;
                }
                light=lerp(light,sum/count,smoothstep(0.35,1.6,radius));
            }
            return light*coverage;
        }
        // Both paths apply the same filtered correction. Neither multiplies
        // camera colour, direct lights or the receiver's own emission.
        float4 RemoveProbe(v2f_img i) : SV_Target { return max(0,-Composite(i)); }
        float4 AddReflection(v2f_img i) : SV_Target { return max(0,Composite(i)); }
        float4 LowerBound(v2f_img i) : SV_Target { return 0; }
        ENDCG
        Pass
        {
            Name "SPG_SURFACE_DEPTH"
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment CaptureDepth
            ENDCG
        }
        Pass
        {
            Name "SPG_SURFACE_APPLY"
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment AddReflection
            ENDCG
        }
        Pass
        {
            Name "SPG_SURFACE_REMOVE"
            Blend One One
            BlendOp RevSub
            ColorMask RGB
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment RemoveProbe
            ENDCG
        }
        Pass
        {
            Name "SPG_SURFACE_FLOOR"
            Blend One One
            BlendOp Max
            ColorMask RGB
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment LowerBound
            ENDCG
        }
    }
    Fallback Off
}
