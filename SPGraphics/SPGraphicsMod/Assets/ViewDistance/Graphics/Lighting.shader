Shader "Hidden/SPGraphics/Lighting"
{
    Properties { _MainTex ("Indirect lighting", 2D) = "black" {} }
    SubShader
    {
        CGINCLUDE
        #include "UnityCG.cginc"
        // Negative material guides carry a rigid motion key above 14
        // colour bits. Normals and all static colours retain 24 bits.
        float3 guideRGB(float code)
        {
            if(code<0)
            {
                uint c=(uint)(-code);
                return float3(c&31u,(c>>5)&31u,(c>>10)&15u)/float3(31,31,15);
            }
            uint k=(uint)code;
            return float3(k&255u,(k>>8)&255u,(k>>16)&255u)*(1.0/255.0);
        }
        sampler2D _WTLiveLight, _WTLiveDepth;
        float4 _WTLiveSize;

        // Both cameras sample the same filtered irradiance and sun visibility.
        // Mobile keys are negative in the full-precision geometry guide.
        void gatherLive(float2 uv,float depth,bool mobileOnly,out float4 sum,out float shadow,out float count)
        {
            float2 cell=uv*_WTLiveSize.xy;
            float2 centre=floor(cell)+0.5;
            sum=0;
            shadow=0;
            count=0;
            [unroll] for (int j=-1;j<=1;j++)
            [unroll] for (int k=-1;k<=1;k++)
            {
                float2 at=centre+float2(k,j);
                float2 tap=at*_WTLiveSize.zw;
                float4 h=tex2Dlod(_WTLiveDepth,float4(tap,0,0));
                float dz=abs(depth-h.x)/max(0.24,depth*0.022);
                float2 offset=at-cell;
                float w=(h.x>0 && (!mobileOnly || h.w<0) ? 1 : 0)*exp2(-dot(offset,offset)-dz*dz);
                sum+=tex2Dlod(_WTLiveLight,float4(tap,0,0))*w;
                shadow+=h.y*w;
                count+=w;
            }
        }

        // Let contacts retain their gradation inside a cast shadow.
        // Clipping the sum flattened dense occlusion to a single value.
        float shadowLoss(float ao,float sun)
        {
            return 1-(1-saturate(0.65*ao))*(1-saturate(0.55*sun));
        }

        float4 diffuseBlend(float4 gi,float shadow,float3 strength)
        {
            float loss=shadowLoss(gi.a*strength.y,shadow*strength.z);
            float3 bounce=gi.rgb*(0.42*strength.x);
            #if defined(UNITY_COLORSPACE_GAMMA)
            bounce=sqrt(max(0,bounce))*0.40;
            #endif
            return float4(bounce,loss);
        }
        ENDCG
        Pass
        {
            Name "TERRAIN_TRACE"
            Tags { "LightMode"="WTTerrain" }
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment terrain
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            UNITY_DECLARE_DEPTH_TEXTURE(_TerrainHeight);
            sampler2D _TerrainLight;
            float4 _TerrainEye, _TerrainGrid, _TerrainStrength;
            float3 _TerrainX, _TerrainY, _TerrainZ, _TerrainSun;

            float2 mapUV(float3 p) { return 0.5 + p.xz * _TerrainEye.w; }
            float heightAt(float2 uv)
            {
                float depth = SAMPLE_DEPTH_TEXTURE_LOD(_TerrainHeight,float4(uv,0,0));
                #if defined(UNITY_REVERSED_Z)
                depth = 1-depth;
                #endif
                return _TerrainGrid.x - _TerrainGrid.y * depth;
            }

            // First intersection with the topmost terrain layer. Grow the
            // stride with distance, then refine the entry point for radiance.
            float traceHill(float3 p, float3 dir, int steps, out float2 hit)
            {
                float last = 0;
                hit = 0;
                [loop] for (int j=1;j<=steps;j++)
                {
                    float u = (float)j/steps;
                    float t = u * lerp(min(_TerrainStrength.w,steps*_TerrainGrid.z),_TerrainStrength.w,u);
                    float3 q = p + t*dir;
                    float2 uv = mapUV(q);
                    if (any(abs(uv-0.5)>0.498)) break;
                    if (heightAt(uv) >= q.y)
                    {
                        [unroll] for (int k=0;k<3;k++)
                        {
                            float mid = (last+t)*0.5;
                            float3 test = p+dir*mid;
                            if (heightAt(mapUV(test)) >= test.y) t = mid;
                            else last = mid;
                        }
                        hit = mapUV(p+dir*t);
                        return saturate(1-t/_TerrainStrength.w);
                    }
                    last = t;
                }
                return 0;
            }

            float4 terrain(v2f_img input) : SV_Target
            {
                float2 uv = input.uv;
                float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,uv));
                float2 xy = uv*2-1;
                float3 pos = _TerrainEye.xyz + depth * (_TerrainZ + xy.x*_TerrainX + xy.y*_TerrainY);
                float3 gradient = cross(ddx(pos),ddy(pos));
                float3 normal = gradient * rsqrt(max(0.000001,dot(gradient,gradient)));
                if (normal.y < 0) normal = -normal;
                float2 coord = mapUV(pos);
                float edge = max(abs(coord.x-0.5),abs(coord.y-0.5));
                if (depth > _ProjectionParams.z*0.999 || edge > 0.49 || pos.y < -1) return 0;
                float ground = heightAt(coord);
                float cell = _TerrainGrid.z;
                // Sea is absent from the atlas. Do not light a high aircraft
                // using the terrain far below, or darken the sky.
                if (abs(ground-pos.y)>max(14,3*cell) && abs(pos.y)>4) return 0;
                if (abs(pos.y)<4 && ground < -2) normal = float3(0,1,0);
                else
                {
                    // Match shadow incidence to the cached geometry. Depth
                    // derivatives alone expose long, flat terrain triangles.
                    float2 du = float2(cell*_TerrainEye.w*2,0);
                    float2 gradientXZ = float2(heightAt(coord-du)-heightAt(coord+du),
                        heightAt(coord-du.yx)-heightAt(coord+du.yx));
                    float3 smoothN = normalize(float3(gradientXZ.x,4*cell,gradientXZ.y));
                    normal = normalize(lerp(normal,smoothN,0.8*(1-smoothstep(4*cell,12*cell,length(gradientXZ)))));
                }
                float3 start = pos + normal*cell*0.7;
                start.y = max(pos.y,ground) + cell*0.85;
                int count = _TerrainGrid.w > 2 ? 16 : _TerrainGrid.w > 1 ? 10 : 6;
                int steps = _TerrainGrid.w > 2 ? 18 : _TerrainGrid.w > 1 ? 14 : 10;
                float3 tangent = normalize(cross(abs(normal.z)<0.85 ? float3(0,0,1) : float3(1,0,0),normal));
                float3 bitangent = cross(normal,tangent);
                float3 indirect = 0;
                float occ = 0;
                // Cosine-weighted hemisphere, interleaved across adjacent pixels.
                float angle = 6.2831853 * frac(dot(floor(input.pos.xy),float2(0.75487767,0.5698403)));
                [loop] for (int i=0;i<count;i++)
                {
                    float r2 = (i+0.5)/count;
                    float sn,cs;
                    sincos(angle+i*2.39996323,sn,cs);
                    float3 dir = normal*sqrt(1-r2) + (sn*tangent + cs*bitangent)*sqrt(r2);
                    float2 hit;
                    float weight = traceHill(start,dir,steps,hit);
                    if (weight > 0)
                    {
                        float3 light = tex2Dlod(_TerrainLight,float4(hit,0,0)).rgb;
                        #if defined(UNITY_COLORSPACE_GAMMA)
                        light = GammaToLinearSpace(light);
                        #endif
                        indirect += light * weight;
                        occ += weight*weight;
                    }
                }
                float shadow = 0;
                float incidence = smoothstep(0,0.48,dot(normal,_TerrainSun));
                if (_TerrainStrength.z > 0 && _TerrainSun.y > 0.02 && incidence>0)
                {
                    float2 hit;
                    shadow = incidence * smoothstep(0,0.4,traceHill(start,_TerrainSun,steps+6,hit));
                }
                float fade = 1-smoothstep(0.35,0.49,edge);
                indirect *= 0.42 * _TerrainStrength.x/count;
                #if defined(UNITY_COLORSPACE_GAMMA)
                indirect = sqrt(max(0,indirect))*0.40;
                #endif
                float loss=shadowLoss(occ*_TerrainStrength.y/count,shadow*_TerrainStrength.z);
                return float4(indirect,loss)*fade;
            }
            ENDCG
        }

        Pass
        {
            Name "DXR_APPLY"
            Tags { "LightMode"="WTTerrain" }
            ZTest Always ZWrite Off Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment applyDXR
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _DxrIndirect, _DxrSurface;
            float _WTUseLive, _WTSeaWeight;
            sampler2D _WTSeaLight, _WTSeaSurface;
            float4 _WTGrid;
            float4 _TerrainEye, _TerrainGrid, _TerrainStrength;
            float3 _TerrainX, _TerrainY, _TerrainZ;

            float4 applyDXR(v2f_img input) : SV_Target
            {
                float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,input.uv));
                float2 xy = input.uv*2-1;
                float3 p = _TerrainEye.xyz + depth*(_TerrainZ + xy.x*_TerrainX + xy.y*_TerrainY);
                float2 uv = 0.5 + p.xz*_TerrainEye.w;
                float edge = max(abs(uv.x-0.5),abs(uv.y-0.5));
                if (depth >= _ProjectionParams.z*0.999 || edge>=0.49 || p.y < -4) return 0;
                float2 receiver = tex2Dlod(_DxrSurface,float4(uv,0,0)).rg;
                // Reject aircraft and objects that are not on the cached surface.
                float tolerance = receiver.x < 0.1 ? 4 : max(8,2*_TerrainGrid.z);
                float confidence = 1-smoothstep(tolerance,2*tolerance,abs(p.y-receiver.x));
                float4 gi = tex2Dlod(_DxrIndirect,float4(uv,0,0));
                if (_WTUseLive>0 && _WTSeaWeight>0 && abs(p.y)<4)
                {
                    float2 grid=(p.xz-_WTGrid.xy)*_WTGrid.w;
                    float falloff=max(abs(grid.x-0.5),abs(grid.y-0.5));
                    float w=(1-smoothstep(0.36,0.49,falloff))*_WTSeaWeight*(1-smoothstep(2,4,abs(p.y)));
                    if (w>0)
                    {
                        float2 h=_WTGrid.zz*_WTGrid.w*0.72;
                        float4 nearSea=tex2Dlod(_WTSeaLight,float4(grid+h,0,0))+
                            tex2Dlod(_WTSeaLight,float4(grid-h,0,0))+
                            tex2Dlod(_WTSeaLight,float4(grid+float2(h.x,-h.y),0,0))+
                            tex2Dlod(_WTSeaLight,float4(grid+float2(-h.x,h.y),0,0));
                        gi=lerp(gi*confidence,0.25*nearSea,w);
                        receiver.y=lerp(receiver.y*confidence,tex2Dlod(_WTSeaSurface,float4(grid,0,0)).g,w);
                        confidence=1;
                    }
                }
                if (_WTUseLive>0 && depth<950)
                {
                    // Depth-weighted reconstruction avoids bleeding a nearby
                    // aircraft's shadow or colour across its silhouette.
                    float4 sum;
                    float count,shadow;
                    gatherLive(input.uv,depth,false,sum,shadow,count);
                    float mixLive=smoothstep(0.04,0.60,count)*(1-smoothstep(680,950,length(p-_TerrainEye.xyz)));
                    float inv=rcp(max(0.0001,count));
                    gi=lerp(gi*confidence,sum*inv,mixLive);
                    receiver.y=lerp(receiver.y*confidence,shadow*inv,mixLive);
                    confidence=1;
                }
                return diffuseBlend(gi,receiver.y,_TerrainStrength.xyz) *
                    confidence * (1-smoothstep(0.35,0.49,edge));
            }
            ENDCG
        }

        Pass
        {
            Name "TERRAIN_APPLY"
            Tags { "LightMode"="WTTerrain" }
            ZTest Always ZWrite Off Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment applyLighting
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 applyLighting(v2f_img input) : SV_Target
            {
                float2 uv = input.uv;
                float z = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,uv));
                if (z >= _ProjectionParams.z * 0.999) return 0;
                float4 sum = 0;
                float weights = 0.001;
                [unroll] for (int i=0;i<9;i++)
                {
                    float2 delta = float2(i%3-1,i/3-1);
                    float2 at = (floor(uv*_MainTex_TexelSize.zw)+0.5+delta)*_MainTex_TexelSize.xy;
                    float d = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(at,0,0)));
                    float w = (1-smoothstep(0.009,0.055,abs(z-d)/max(5,z))) / (1+dot(delta,delta));
                    sum += w * tex2Dlod(_MainTex,float4(at,0,0));
                    weights += w;
                }
                return sum/weights;
            }
            ENDCG
        }
        Pass
        {
            Name "SPG_FILTER"
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment filterGI
            Texture2D<float4> _MainTex, _SPGGuide;
            float4 _SPGSize;
            float3 _SPGX,_SPGY,_SPGZ;
            float _SPGStride;
            float4 filterGI(v2f_img i):SV_Target
            {
                // Index both inputs in native texture coordinates, including
                // when the raster camera and the live buffer differ in size.
                int2 p=int2(i.pos.xy);
                float4 h=_SPGGuide.Load(int3(p,0));
                if(h.x<=0)return 0;
                // Negative Y encodes -(roughness + .01) in the path guide.
                // Keep polished reflections sharp and leave legacy GI intact.
                if(h.y<0 && h.y>-.12)return _MainTex.Load(int3(p,0));
                float3 normal=guideRGB(h.z)*2-1;
                float3 colour=guideRGB(h.w);
                float2 uv=(p+0.5)*_SPGSize.zw*2-1;
                float3 view=_SPGZ+_SPGX*uv.x+_SPGY*uv.y;
                float plane=dot(normal,view);
                float2 slope=2*_SPGSize.zw*float2(dot(normal,_SPGX),dot(normal,_SPGY));
                float inv=rcp(max(0.025,h.x*0.002));
                float4 sum=0;
                float weight=0;
                [loop] for(int j=-2;j<=2;j++)
                [unroll] for(int k=-2;k<=2;k++)
                {
                    int2 stepXY=int2(k,j)*(int)_SPGStride;
                    int3 q=int3(p+stepXY,0);
                    float4 a=_SPGGuide.Load(q);
                    float3 dn=normal-(guideRGB(a.z)*2-1);
                    float3 dc=colour-guideRGB(a.w);
                    // Reject a different surface, but allow a continuous slope.
                    float dz=((a.x-h.x)*plane+dot(stepXY,slope)*a.x)*inv;
                    float w=exp2(-0.62*(j*j+k*k)-dz*dz-32*dot(dn,dn)-96*dot(dc,dc)
                                 -8*abs(a.y-h.y))*step(0.001,a.x);
                    sum+=_MainTex.Load(q)*w;
                    weight+=w;
                }
                return sum/max(0.001,weight);
            }
            ENDCG
        }
        Pass
        {
            Name "SPG_TEMPORAL"
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment temporalGI
            Texture2D<float4> _MainTex, _SPGGuide, _SPGHistory, _SPGReceiver;
            float4 _SPGSize;
            float3 _SPGX,_SPGY,_SPGZ,_SPGOldX,_SPGOldY,_SPGOldZ;
            float4x4 _SPGPrevious, _SPGMotion[513];
            float _SPGBlend;
            float4 temporalGI(v2f_img i):SV_Target
            {
                int2 p=int2(i.pos.xy);
                float4 h=_SPGGuide.Load(int3(p,0));
                float4 now=_MainTex.Load(int3(p,0));
                uint key=(uint)max(0,-h.w)>>14;
                if(h.x<=0 || key>512u)return now;
                float2 ndc=(p+0.5)*_SPGSize.zw*2-1;
                float3 pos=(_SPGZ+_SPGX*ndc.x+_SPGY*ndc.y)*h.x;
                float4x4 move=_SPGMotion[key];
                float4 old=mul(move,float4(pos,1));
                float3 prev=mul((float3x3)_SPGPrevious,old.xyz);
                if(old.w<0.5 || prev.z<=0.05)return now;
                float2 cell=(prev.xy/prev.z*0.5+0.5)*_SPGSize.xy-0.5;
                if(any(cell<0) || any(cell>_SPGSize.xy-1))return now;
                float3 n=normalize(mul((float3x3)move,2*guideRGB(h.z)-1));
                float3 albedo=guideRGB(h.w);
                float2 f=frac(cell);
                float4 sum=0;
                float weights=0;
                // Validate each bilinear tap before interpolation. Never pull
                // light through a newly exposed edge or from another proxy.
                [unroll] for(int j=0;j<4;j++)
                {
                    int2 delta=int2(j&1,j>>1);
                    int2 q=int2(floor(cell))+delta;
                    float4 a=_SPGReceiver.Load(int3(q,0));
                    float2 at=(q+0.5)*_SPGSize.zw*2-1;
                    float3 other=(_SPGOldZ+_SPGOldX*at.x+_SPGOldY*at.y)*a.x;
                    float3 diff=other-old.xyz;
                    float dz=dot(diff,n)/max(0.018,prev.z*0.0015);
                    float3 dn=2*guideRGB(a.z)-1-n;
                    float3 dc=albedo-guideRGB(a.w);
                    float2 bilinear=lerp(1-f,f,delta);
                    float w=bilinear.x*bilinear.y*exp2(-dz*dz-44*dot(dn,dn)-144*dot(dc,dc)
                                                     -12*abs(a.y-h.y));
                    if(((uint)max(0,-a.w)>>14)!=key || a.x<=0 || abs(a.x-prev.z)>max(0.12,prev.z*0.04))w=0;
                    sum+=w*_SPGHistory.Load(int3(q,0));
                    weights+=w;
                }
                if(weights<0.06)return now;
                // Clip history using current spatially filtered neighbours.
                // Keep a small noise floor on flat surfaces.
                float4 lo=now,hi=now;
                [unroll] for(int t=0;t<4;t++)
                {
                    int2 d=int2(t==0?1:t==1?-1:0,t==2?1:t==3?-1:0);
                    float4 g=_SPGGuide.Load(int3(p+d,0));
                    if(((uint)max(0,-g.w)>>14)==key && abs(g.x-h.x)<max(0.06,h.x*0.03))
                    {
                        float4 v=_MainTex.Load(int3(p+d,0));
                        lo=min(lo,v);hi=max(hi,v);
                    }
                }
                float4 limit=float4(0.012,0.012,0.012,0.055)+0.45*abs(now);
                float4 avg=sum/weights;
                float4 error=abs(avg-now)/limit;
                float change=max(max(error.r,error.g),max(error.b,error.a));
                // A stationary view can converge for longer than a pan.
                float retain=lerp(0.96875,0.79,smoothstep(0.12,2.6,length(cell-p)));
                float blend=min(_SPGBlend,retain)*saturate(weights*1.4)*(1-smoothstep(1.2,3.2,change));
                return lerp(now,clamp(avg,lo-limit,hi+limit),blend);
            }
            ENDCG
        }
        Pass
        {
            Name "SPG_NEAR_LIVE"
            Tags { "LightMode"="WTTerrain" }
            ZTest Always ZWrite Off Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment nearLive
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _TerrainEye, _TerrainStrength;
            float3 _TerrainX, _TerrainY, _TerrainZ;
            float4x4 _SPGToLive;

            float4 nearLive(v2f_img input) : SV_Target
            {
                // The colour behind this lens already contains world GI. Reject
                // the depth clear value without discarding the end of the split.
                float raw=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,input.uv);
                #if defined(UNITY_REVERSED_Z)
                if(raw<=0)return 0;
                #else
                if(raw>=1)return 0;
                #endif
                float depth=LinearEyeDepth(raw);
                float2 xy=input.uv*2-1;
                float3 delta=depth*(_TerrainZ+xy.x*_TerrainX+xy.y*_TerrainY);
                float3 p=_TerrainEye.xyz+delta;
                float edge=max(abs(p.x),abs(p.z))*_TerrainEye.w;
                if(edge>=0.49 || p.y< -4)return 0;
                // The world may use a different viewport, FOV and subpixel
                // jitter. Its guides store axial eye depth, not ray length.
                float3 q=mul(_SPGToLive,float4(delta,1)).xyz;
                if(q.z<=0 || q.z>=950 || any(abs(q.xy)>q.z))return 0;
                float4 sum;
                float count,shadow;
                gatherLive(0.5+0.5*q.xy/q.z,q.z,true,sum,shadow,count);
                if(count<=0.04)return 0;
                float weight=smoothstep(0.04,0.60,count)*(1-smoothstep(680,950,length(delta)));
                // Do not fill uncovered pixels from cached terrain or water.
                return diffuseBlend(sum*(weight/count),shadow*(weight/count),_TerrainStrength.xyz) *
                    (1-smoothstep(0.35,0.49,edge));
            }
            ENDCG
        }
        Pass
        {
            Name "SPG_PHOTO_BED"
            Tags { "LightMode"="WTTerrain" }
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment seaBed
            UNITY_DECLARE_DEPTH_TEXTURE(_BeamFloor);
            sampler2D _BeamAlbedo;
            float4 _BeamBed,_BeamEye;
            float _BeamSpan;
            float4 seaBed(v2f_img i) : SV_Target
            {
                float2 pos=_BeamEye.xz+(i.uv-.5)*2048;
                float2 uv=.5+(pos-_BeamBed.xy)*_BeamBed.z;
                if(any(abs(uv-.5)>.49))return float4(0,0,0,50);
                float d=SAMPLE_DEPTH_TEXTURE_LOD(_BeamFloor,float4(uv,0,0));
                #if defined(UNITY_REVERSED_Z)
                d=1-d;
                #endif
                return float4(tex2Dlod(_BeamAlbedo,float4(uv,0,0)).rgb,clamp(_BeamSpan*d-_BeamBed.w,-50,50));
            }
            ENDCG
        }
        Pass
        {
            Name "SPG_WAVE_SUN"
            Tags { "LightMode"="WTTerrain" }
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment seaSun
            #include "WorldSun.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_BeamFloor);
            sampler2D _WWLightField;
            float4 _WWSeaLight,_BeamBed,_BeamEye,_BeamLight;
            float _BeamSpan;
            float bedHeight(float2 p)
            {
                float2 uv=.5+(p-_BeamBed.xy)*_BeamBed.z;
                float d=SAMPLE_DEPTH_TEXTURE_LOD(_BeamFloor,float4(uv,0,0));
                #if defined(UNITY_REVERSED_Z)
                d=1-d;
                #endif
                return _BeamBed.w-_BeamSpan*d;
            }
            float seaSun(v2f_img i) : SV_Target
            {
                // One camera-local field for the world, near lens and still.
                float2 delta=(i.uv-.5)*2048;
                float2 q=delta+_BeamEye.xz;
                if(bedHeight(q)>=-.03)return 0;
                float light=1-worldSunShadow(float3(delta.x,_BeamEye.w-_BeamEye.y,delta.y));
                if(_WWSeaLight.w>.001)
                {
                    float2 coord=.5+(delta-_WWSeaLight.xy)*_WWSeaLight.z;
                    float4 cloud=tex2Dlod(_WWLightField,float4(saturate(coord),0,0));
                    light*=saturate((1-cloud.r)*(1-cloud.a));
                }
                // Coarse land shadow for the non-DXR path. This map excludes
                // moving aircraft. DXR also checks the exact geometry per ray.
                [loop] for(int k=0;k<10 && light>.001;k++)
                {
                    float s=6.0*exp2(.81*k);
                    if(bedHeight(q+s*_BeamLight.xz)>s*_BeamLight.y+.35)light=0;
                }
                return saturate(light);
            }
            ENDCG
        }
        Pass
        {
            Name "SPG_WAVE_CAUSTICS"
            Tags { "LightMode"="WTTerrain" }
            ZTest Always ZWrite Off Cull Off
            ColorMask RGB
            Blend One One
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment seaBeam
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _WaveA[8],_WaveB[8],_RippleOffsets;
            int _WaveCount;
            #include "WaveFocus.cginc"
            float4 _BeamX,_BeamY,_BeamZ,_BeamEye,_BeamLight,_BeamControl,_BeamTint;
            sampler2D _BeamSun,_BeamHits;
            float _BeamDXR;
            float4 seaBeam(v2f_img i) : SV_Target
            {
                float raw=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv);
                float z=LinearEyeDepth(raw);
                float2 xy=i.uv*2-1;
                float3 delta=z*(_BeamZ.xyz+xy.x*_BeamX.xyz+xy.y*_BeamY.xyz);
                float3 face=cross(ddx(delta),ddy(delta));
                float height=delta.y+(_BeamEye.y-_BeamEye.w);
                if(height<=.05 || height>=25 || z>=min(650,_ProjectionParams.z*.99999))return 0;
                float3 n;
                if(_BeamDXR>0)
                {
                    float4 hit=tex2Dlod(_BeamHits,float4(i.uv,0,0));
                    if(hit.w<=0 || abs(hit.w-z)>max(.055,.012*z))return 0;
                    n=hit.xyz;
                }
                else
                {
                    if(dot(face,face)<1e-18)return 0;
                    n=normalize(face);
                    n=dot(n,delta)>0 ? -n:n;
                }
                if(n.y>=0)return 0;
                float3 sun=_BeamLight.xyz;
                float2 q=WTReflectPoint(delta,height,sun).xz;
                if(any(abs(q)>1022))return 0;
                float lit=tex2Dlod(_BeamSun,float4(.5+q/2048,0,0)).r;
                if(lit<=.001)return 0;
                float focus=WTReflected(n,height,sun,q,_BeamControl.y);
                float fade=(1-smoothstep(200,650,z))*(1-.55*saturate(_BeamControl.z));
                return float4(float3(.052,.074,.083)*min(2,_BeamTint.rgb)*(_BeamControl.x*lit*focus*fade),0);
            }
            ENDCG
        }
    }
    Fallback Off
}
