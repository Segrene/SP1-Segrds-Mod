Shader "Hidden/SPGraphics/Inputs"
{
    Properties { _MainTex ("Source", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
        sampler2D _CameraMotionVectorsTexture;
        sampler2D _MainTex;
        float4 _MainTex_TexelSize;
        float4 present(v2f_img i) : SV_Target { return float4(saturate(tex2D(_MainTex,i.uv).rgb),1); }
        sampler2D _SPGRight;
        float4 _SPGHead, _SPGEyeAxis;
        float4 xrPresent(v2f_img i) : SV_Target
        {
            bool right=dot(_WorldSpaceCameraPos-_SPGHead.xyz,_SPGEyeAxis.xyz)>0;
            // Eye selection is uniform across the entire Multi Pass view.
            UNITY_BRANCH if(right)return float4(tex2Dlod(_SPGRight,float4(i.uv,0,0)).rgb,1);
            return float4(tex2Dlod(_MainTex,float4(i.uv,0,0)).rgb,1);
        }
        // Direct XR reads the same sub-rectangle of the eye target at all
        // three capture points. Other passes already use a cropped texture.
        float4 _SPGSourceUV;
        float3 sourceColor(float2 uv)
        {
            float3 rgb=tex2D(_MainTex,uv*_SPGSourceUV.xy+_SPGSourceUV.zw).rgb;
            return all(isfinite(rgb)) ? max(rgb,0) : float3(0,0,0);
        }
        float4 clean(v2f_img i) : SV_Target
        {
            return float4(sourceColor(i.uv),1);
        }
        float depth(v2f_img i) : SV_Target { return SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv); }
        float4x4 _PreviousClip;
        float _ResetMotion, _Rebased;
        sampler2D _SPGOpaque, _SPGVelocity, _SPGReactive;
        sampler2D _SPGCloudMoment, _SPGLayer;
        float4 _CloudDeltaClip, _DepthAB;
        sampler2D _SPGBodyMotion;
        float _HasCloud, _HasLayer, _HasBodyMotion;
        float largest(float3 c) { return max(c.r,max(c.g,c.b)); }
        float changed(float2 uv)
        {
            float3 a=tex2D(_SPGOpaque,uv).rgb;
            float3 b=sourceColor(uv);
            return largest(abs(b-a))/(0.08+largest(max(a,b)));
        }
        float2 motion(v2f_img i) : SV_Target
        {
            float2 v = tex2D(_CameraMotionVectorsTexture, i.uv).rg;
            float z = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv);
            float4 clip = mul(_PreviousClip, float4(i.uv * 2 - 1, z, 1));
            if (_ResetMotion>0 || clip.w < 0.001) return 0;
            float2 scene = i.uv - (clip.xy / clip.w * 0.5 + 0.5);
            // Some stock surfaces produce implausible velocities even when stationary.
            float2 error = abs(scene - v);
            // Allow coherent foreground motion even when camera parallax is large.
            float tolerance=0.02+min(0.13,length(scene))*smoothstep(0.035,0.16,z);
            v = _Rebased==0 && all(isfinite(v)) && max(error.x,error.y)<tolerance ? v : scene;
            // Reconstruct the opaque surface first. At high speed the
            // camera-only fallback is wrong behind a moving glass pane.
            if(_HasBodyMotion>0)
            {
                float2 rigid=tex2D(_SPGBodyMotion,i.uv).rg;
                if(all(abs(rigid)<.5))v=rigid;
            }
            if(_HasCloud>0)
            {
                float2 m=tex2D(_SPGCloudMoment,i.uv).rg;
                float depth=m.x/max(.001,m.y);
                float surface=_DepthAB.y/max(1e-8,z+_DepthAB.x);
                if(m.y>.06 && depth>4 && depth<surface*.995)
                {
                    float raw=_DepthAB.y/depth-_DepthAB.x;
                    float4 old=mul(_PreviousClip,float4(i.uv*2-1,raw,1))-_CloudDeltaClip/depth;
                    float2 wind=i.uv-(old.xy/max(old.w,.001)*.5+.5);
                    if(old.w>.01 && all(abs(wind)<.45))
                        v=lerp(v,wind,smoothstep(.06,.9,m.y));
                }
            }
            if(_HasLayer>0)
            {
                float4 layer=tex2D(_SPGLayer,i.uv);
                float w=layer.z<.5 ? smoothstep(.012,.36,changed(i.uv)) : 1;
                v=lerp(v,layer.xy,layer.a*w);
            }
            return v;
        }
        float reactive(v2f_img i) : SV_Target
        {
            float change=changed(i.uv);
            float4 layer=tex2D(_SPGLayer,i.uv);
            float spin=layer.a*(1-abs(1-layer.z));
            // Alpha at the tips can be substantially lower than at the hub.
            return max(.82*smoothstep(.025,.68,change),
                max(.32*spin,.56*layer.a*smoothstep(.008,.15,change)));
        }
        float composition(v2f_img i) : SV_Target
        {
            float alpha=tex2D(_SPGReactive,i.uv).r;
            float2 v=tex2D(_SPGVelocity,i.uv).rg;
            float2 dv=(abs(ddx(v))+abs(ddy(v)))*_MainTex_TexelSize.zw;
            float border=smoothstep(0.8,5.0,max(dv.x,dv.y));
            // Reduce history locks around shear and faint glass. Keep contrast
            // in static markings that have neither alpha nor a velocity edge.
            float2 t=_MainTex_TexelSize.xy;
            float2 a=float2(t.x,0), b=float2(0,t.y);
            float support=max(max(tex2D(_SPGReactive,i.uv-a).r,tex2D(_SPGReactive,i.uv+a).r),
                              max(tex2D(_SPGReactive,i.uv-b).r,tex2D(_SPGReactive,i.uv+b).r));
            return max(.48*border,.75*smoothstep(.0,.38,max(alpha,.42*support)));
        }
        float4x4 _RasterVP, _OldObject, _NowObject;
        float _LayerKind;
        struct Moving { float4 pos:SV_POSITION; float4 old:TEXCOORD0; float4 now:TEXCOORD1; };
        Moving rigidVert(float4 p:POSITION)
        {
            Moving o;
            o.pos=mul(_RasterVP,mul(unity_ObjectToWorld,p));
            o.pos.y=-o.pos.y;
            o.old=mul(_OldObject,p);
            o.now=mul(_NowObject,p);
            return o;
        }
        float4 rigidMotion(Moving i):SV_Target
        {
            float2 uv=i.pos.xy*_DepthAB.zw;
            float z=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,uv);
            // Reversed depth. Never write through another wing or the cockpit.
            clip(i.pos.z*1.001+1e-6-z);
            // Body geometry must also match the visible opaque depth. This
            // rejects hidden faces and holes in alpha-tested materials.
            if(_LayerKind>1.5)clip(z*1.001+1e-6-i.pos.z);
            clip(min(i.old.w,i.now.w)-.02);
            float2 v=(i.now.xy/i.now.w-i.old.xy/i.old.w)*.5;
            clip(.48-max(abs(v.x),abs(v.y)));
            return float4(v,_LayerKind,1);
        }
        struct Painted { float4 pos:SV_POSITION; float3 paint:COLOR; float2 uv:TEXCOORD0; float depth:TEXCOORD1; };
        float4 _PaintMode;
        sampler2D _PaintMap, _GrainMap;
        Painted paintedVert(appdata_full v)
        {
            Painted o;
            o.pos=mul(_RasterVP,mul(unity_ObjectToWorld,v.vertex));
            o.pos.y=-o.pos.y;
            o.depth=o.pos.w;
            o.paint=v.color.rgb;
            o.uv=v.texcoord.xy;
            return o;
        }
        float4 paintedBase(Painted i):SV_Target
        {
            float depth=i.depth;
            float3 c=i.paint;
            if(_PaintMode.x==1)
            {
                float grain=tex2D(_GrainMap,i.uv/133).r-.5;
                float hills=tex2D(_GrainMap,i.uv/2400).r-.5;
                c*=1+grain*.34+hills*.42;
                if(_PaintMode.y>0)
                {
                    float4 runway=tex2D(_PaintMap,(i.uv-float2(1000,-7180))/float2(4096,512)+.5);
                    float urban=saturate((6200-length(i.uv-float2(0,1500)))/1300);
                    c=lerp(c,float3(.58,.56,.50),urban*.65);
                    c=lerp(c,runway.rgb,runway.a);
                }
            }
            else if(_PaintMode.x==2)
            {
                float4 apron=tex2D(_PaintMap,i.uv);
                c=lerp(c,apron.rgb,apron.a);
            }
            if(_PaintMode.x>0)c=GammaToLinearSpace(c);
            return float4(saturate(c),min(64000,depth));
        }
        // Smooth staircase corners at the output pixel scale only. Keep the
        // full-resolution instrument camera and the middle of thin lines intact.
        float luminanceOf(float3 c){return dot(c,float3(.299,.587,.114));}
        float3 edgeColour(float2 p){return saturate(tex2Dlod(_MainTex,float4(p,0,0)).rgb);}
        float4 resolveEdge(v2f_img i):SV_Target
        {
            float2 uv=i.uv;
            float2 x=float2(_MainTex_TexelSize.x,0), y=float2(0,_MainTex_TexelSize.y);
            float3 rgb=edgeColour(uv);
            float3 L=edgeColour(uv-x),R=edgeColour(uv+x),D=edgeColour(uv-y),U=edgeColour(uv+y);
            float c=luminanceOf(rgb),l=luminanceOf(L),r=luminanceOf(R),d=luminanceOf(D),u=luminanceOf(U);
            float dx=r-l,dy=u-d;
            float strength=max(abs(dx),abs(dy));
            float thin=step(max(max(l,r),max(d,u))+.025,c)+step(c+.025,min(min(l,r),min(d,u)));
            UNITY_BRANCH if(strength<=.044 || thin>0)return float4(rgb,1);
            float corner=min(abs(dx),abs(dy))/strength;
            float contrast=smoothstep(.044,.19,strength);
            float amount=contrast*smoothstep(.08,.78,corner);
            // A long luminous stroke is a local extremum across its width
            // even if two neighbours on the stroke match the centre. Fade
            // the entire RGB adjustment together to preserve its hue.
            float3 ridge=max(max(min(L,R),min(D,U))-rgb,rgb-min(max(L,R),max(D,U)));
            float protect=smoothstep(.20,.55,max(max(ridge.r,ridge.g),ridge.b));
            float3 colour=rgb;
            UNITY_BRANCH if(amount>=.005)
            {
                // Reuse the four axial samples. Bilinear filtering before
                // clipping lets HDR energy from one texel spill across the
                // edge in the final SDR pass. Clamp each tap before mixing.
                float2 a=.66*float2(dy,-dx)/strength;
                float2 diagonal=sign(a.x)*x+sign(a.y)*y;
                float3 pair=.5*(edgeColour(uv+diagonal)+edgeColour(uv-diagonal));
                float3 mid=lerp(rgb,.5*(L+R),abs(a.x));
                float3 outer=lerp(.5*(D+U),pair,abs(a.x));
                colour=lerp(rgb,lerp(mid,outer,abs(a.y)),amount*.78);
            }
            UNITY_BRANCH if(corner>=.48)return float4(lerp(colour,rgb,protect),1);

            // On shallow slopes a local gradient can look axis-aligned on
            // every step. Only blend along the tangent when the two sides
            // stay distinct beyond a narrow stroke. Never mix across it.
            bool vertical=abs(dx)>abs(dy);
            float2 normal=4*(vertical?x:y);
            float orientation=sign(vertical?dx:dy);
            float farLow=luminanceOf(edgeColour(uv-normal))*orientation;
            float farHigh=luminanceOf(edgeColour(uv+normal))*orientation;
            float nearLow=(vertical?l:d)*orientation;
            float nearHigh=(vertical?r:u)*orientation;
            float scale=max(.32,strength);
            float keep=smoothstep(.65,1,(farHigh-farLow)/scale);
            // A thin stroke can sit on a wider gradient. Suppress mixing
            // when the signal doubles back on either side of the edge.
            keep*=smoothstep(-.1,0,min(nearLow-farLow,farHigh-nearHigh)/scale);
            float weight=.45*contrast*(1-smoothstep(.16,.48,corner))*keep;
            float3 along=(vertical?D+U:L+R)*.5;
            colour+=(along-rgb)*min(weight,1-.78*amount);
            return float4(lerp(colour,rgb,protect),1);
        }
        ENDCG
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment depth
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment motion
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment present
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment clean
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment reactive
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment composition
            ENDCG
        }
        Pass
        {
            ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex rigidVert
            #pragma fragment rigidMotion
            ENDCG
        }
        Pass
        {
            ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex paintedVert
            #pragma fragment paintedBase
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment resolveEdge
            ENDCG
        }
        Pass
        {
            Name "XR_PRESENT"
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment xrPresent
            ENDCG
        }
        Pass
        {
            Name "XR_INPUTS"
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex xrVertex
            #pragma fragment xrInputs
            v2f_img xrVertex(uint id : SV_VertexID)
            {
                v2f_img o;
                UNITY_INITIALIZE_OUTPUT(v2f_img,o);
                o.uv=float2((id<<1)&2,id&2);
                o.pos=float4(o.uv*float2(2,-2)+float2(-1,1),0,1);
                return o;
            }
            void xrInputs(v2f_img i,out float4 rgb : SV_Target0,
                          out float z : SV_Target1,out float2 speed : SV_Target2)
            {
                rgb=clean(i);
                z=depth(i);
                speed=motion(i);
            }
            ENDCG
        }
    }
}
