Shader "Hidden/WutheringWinds/Weather"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _Noise ("Cloud density", 3D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            Name "VOLUME"
            CGPROGRAM
            #pragma vertex vertVol
            #pragma fragment march
            #pragma multi_compile_local _ WW_MOTION
            #pragma multi_compile_local _ WW_ULTRA
            #pragma multi_compile _ STEREO_INSTANCING_ON
            #pragma target 3.5
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            #include "CloudDensity.cginc"
            float4 _RayX, _RayY, _RayZ, _Light, _Shade;
            float4 _EyeRayX[2], _EyeRayY[2], _EyeRayZ[2], _EyePosOffset[2];
            float4 _WWHead, _WWMotionEye;
            float4 _Cells[42], _Shape[42], _Flashes[42];
            #include "CloudHorizon.cginc"
            float4 _SeaFog;
            float _Veil;
            float _Darkness;
            int _Count, _Steps;
            float _Far;

            #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(WW_MOTION)
            struct appdata_vol
            {
                uint vid : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            #else
            struct appdata_vol
            {
                float4 vertex : POSITION;
                float2 texcoord : TEXCOORD0;
            };
            #endif

            struct v2f_vol
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f_vol vertVol(appdata_vol v)
            {
                v2f_vol o;
                #if defined(WW_MOTION)
                UNITY_INITIALIZE_OUTPUT(v2f_vol, o);
                float2 uv = float2((v.vid << 1) & 2, v.vid & 2);
                o.pos = float4(uv * 2 - 1, 0.5, 1);
                #if UNITY_UV_STARTS_AT_TOP
                o.pos.y = -o.pos.y;
                #endif
                o.uv = uv;
                #elif defined(UNITY_STEREO_INSTANCING_ENABLED)
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f_vol, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float2 uv = float2((v.vid << 1) & 2, v.vid & 2);
                float2 ndc = uv * 2.0 - 1.0;
                o.pos = float4(ndc.x, ndc.y * _ProjectionParams.x, 0.5, 1.0);
                o.uv = uv;
                #else
                UNITY_INITIALIZE_OUTPUT(v2f_vol, o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                #endif
                return o;
            }

            #if defined(WW_ULTRA)
            #include "WorldSun.cginc"
            sampler2D _WWLightField;
            float4 _SunEffects, _GapLight;

            #include "Aerial.cginc"
            #include "RegionalWeather.cginc"

            int _SgLampCount;
            float4 _SgLampPos[6], _SgLampCone[6], _SgLampFlux[6];

            sampler2D _WWMistDepth;
            float _WWMistSize;
            sampler2D _WWPhotoRange;
            float4 _WWPhotoSize;

            // Match the light-space projections of SPGraphics TraceMistV1.
            // Compare depths before interpolation. Never filter between tiles.
            float mistVisibility(int k, float3 axis, float distanceM, float4 cone)
            {
                float2 uv;
                if (cone.w > 0)
                {
                    float3 x = normalize(cross(abs(cone.y)<.99 ? float3(0,1,0) : float3(0,0,1),cone.xyz));
                    float tangent = sqrt(max(1e-8,1-cone.w*cone.w))/cone.w;
                    uv = float2(dot(axis,x),dot(axis,cross(cone.xyz,x))) / max(1e-6,tangent*dot(axis,cone.xyz));
                }
                else
                {
                    uv = axis.xy / max(1e-6,dot(abs(axis),float3(1,1,1)));
                    if (axis.z<0) uv = (1-abs(uv.yx))*(step(0,uv)*2-1);
                }
                float2 at = clamp((uv*.5+.5)*_WWMistSize-.5,0,_WWMistSize-1.001);
                float2 weight = frac(at);
                float2 delta = float2(1,1.0/6)/_WWMistSize;
                float2 corner = (floor(at)+.5)*delta + float2(0,k/6.0);
                float4 d;
                d.x = tex2Dlod(_WWMistDepth,float4(corner,0,0)).a;
                d.y = tex2Dlod(_WWMistDepth,float4(corner+float2(delta.x,0),0,0)).a;
                d.z = tex2Dlod(_WWMistDepth,float4(corner+float2(0,delta.y),0,0)).a;
                d.w = tex2Dlod(_WWMistDepth,float4(corner+delta,0,0)).a;
                float4 seen = saturate((d-distanceM+.12)*8);
                return lerp(lerp(seen.x,seen.y,weight.x),lerp(seen.z,seen.w,weight.x),weight.y);
            }

            // Single scattering in the visible part of each light volume. Integrate
            // only the intersected chord, even on a ray that extends to the horizon.
            float3 localMist(float3 dir, float limit)
            {
                float3 radiance = 0;
                [loop] for (int k=0; k<_SgLampCount; ++k)
                {
                    float4 source = _SgLampPos[k];
                    float t = dot(source.xyz, dir);
                    float3 lateral = source.xyz - t*dir;
                    float det = source.w*source.w - dot(lateral,lateral);
                    if (det <= 0) continue;
                    float halfSpan = sqrt(det);
                    float lo = max(0,t-halfSpan), hi = min(limit,t+halfSpan);
                    if (hi <= lo) continue;
                    int taps = _WWMistSize > 0 ? 16 : 8;
                    float stepM = (hi-lo)/taps;
                    float4 cone = _SgLampCone[k], flux = _SgLampFlux[k];
                    float energy = 0;
                    [loop] for (int i=0; i<taps; ++i)
                    {
                        float s = lo + (i+0.5)*stepM;
                        float3 leg = s*dir-source.xyz;
                        float d2 = dot(leg,leg);
                        float3 axis = leg*rsqrt(max(0.001,d2));
                        float beam = saturate((dot(axis,cone.xyz)-cone.w)*flux.w);
                        float radial = d2/(source.w*source.w);
                        float fade = saturate(1-radial);
                        float phase = 0.58 + 0.42 / max(0.18,1.16+0.96*dot(dir,axis));
                        float visibility = 1;
                        [branch] if (_WWMistSize > 0 && beam > 0)
                            visibility = mistVisibility(k,axis,sqrt(d2),cone);
                        energy += visibility * beam*beam*(3-2*beam)*fade*fade*phase / (1+20*radial);
                    }
                    radiance += flux.rgb * (stepM*energy*exp2(-0.003*lo));
                }
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return 0.58*(1-exp2(-0.022*radiance));
                #else
                    return 0.30*(1-exp2(-0.009*radiance));
                #endif
            }

            #include "RainOptics.cginc"
            void sunlight(inout float4 result, float3 dir, float distanceM, float depth, float jitter, float cloudDistance)
            {
                if (_SunEffects.x + _SunEffects.y <= 0 || distanceM < 1) return;
                float transmission = 1 - result.a;
                // Modulate the opaque destination via premultiplied blending. Never
                // shadow the sky, the cloud radiance itself or the later HUD pass.
                if (_SunEffects.x > 0 && depth < _ProjectionParams.z * 0.999 && distanceM < _Far)
                    result.a += transmission * _SunEffects.x * occlusionAt(dir * distanceM);
                if (_SunEffects.y <= 0) return;
                // Single scattering along the visible air column. The same light
                // field controls gaps in the shafts and the moving ground shadow.
                float top = _Deck.z > 0.002 ? _Deck.x + _LightGrid.w : _SunEffects.w;
                // An opaque cloud still has illuminated air in front of it. Limit
                // the march by the opacity-weighted depth, not the final opacity.
                float path = min(min(distanceM, 14500), cloudDistance);
                float start = 0;
                if (dir.y > 0.0001) path = min(path, (top - _LightGrid.w) / dir.y);
                else if (dir.y < -0.0001) start = max(0, (top - _LightGrid.w) / dir.y);
                if (path <= start) return;
                int taps = _GapLight.w > 0.1 ? 36 : 20;
                // Pair opposite sub-cell offsets. A changed screen-space
                // dither phase cannot shift the entire sun column at once.
                bool stable = _WWBelow.w > 0;
                if (stable) taps += 8;
                float stride = (path - start) / taps;
                float lit = 0, blocked = 0;
                float mist = 0;
                [loop] for (int i=0; i<taps; i++)
                {
                    float phaseJ = stable ? .5 + (jitter-.5)*((i&1)==0?.22:-.22) : jitter;
                    float t = start + (i + phaseJ) * stride;
                    float3 p = t * dir;
                    float air = exp2(-t * 0.00018 - max(0,p.y + _LightGrid.w) * 0.00037);
                    float shade = occlusionAt(p);
                    // Only the remaining incident beam can be intercepted by
                    // terrain. Surface receivers already have their own shadows.
                    shade += (1 - shade) * worldSunShadow(p);
                    lit += air * (1 - shade);
                    blocked += air * shade;
                    mist += air * (1-shade) * exp2(-t * 0.00045);
                }
                float cosine = saturate(dot(dir,_Sun.xyz));
                float phase = 0.032 + 0.21 * pow(cosine,4) + 0.045 * pow(cosine,22);
                float gain = _SunEffects.y * stride * 0.00036;
                // Attenuate the stock sky haze in shaded columns. Leave the solar
                // disc and glare to the stock sky to avoid a second bright halo.
                float extinction = min(0.34, gain * (blocked * (0.13 + 0.19 * cosine) + 0.042 * lit));
                float shaft = _GapLight.w * _SunEffects.y;
                float column = saturate(mist * stride * 0.00064);
                float insideShadow = saturate(blocked * stride * 0.00032);
                float forward = pow(cosine,9);
                // Occluded mist is lit mostly by diffuse skylight. Forward
                // scattering from sunlit air remains bright in a dark storm.
                extinction += (1-extinction) * shaft * 0.97 * insideShadow;
                result.a += (1 - result.a) * extinction;
                result.rgb = result.rgb * (1 - extinction) + _Light.rgb * (gain * phase * lit);
                result.rgb += float3(0.012,0.035,0.063) * (shaft * insideShadow);
                result.rgb += lerp(float3(0.69,0.86,1), _GapLight.rgb,forward*forward) *
                              (shaft * column * (0.037 + forward * 2.35));
            }
            #endif

            #include "CloudVolume.cginc"

            float4 march(v2f_vol input
                #if defined(WW_MOTION)
                , out float2 moments : SV_Target1
                #endif
                ) : SV_Target0
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.uv;
                float2 xy = uv * 2 - 1;
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                float3 rayX = _EyeRayX[unity_StereoEyeIndex].xyz;
                float3 rayY = _EyeRayY[unity_StereoEyeIndex].xyz;
                float3 rayZ = _EyeRayZ[unity_StereoEyeIndex].xyz;
                float3 eyeOff = _EyePosOffset[unity_StereoEyeIndex].xyz;
                #else
                float3 rayX = _RayX.xyz;
                float3 rayY = _RayY.xyz;
                float3 rayZ = _RayZ.xyz;
                float3 eyeOff = float3(0, 0, 0);
                #if defined(WW_MOTION)
                eyeOff = _WWMotionEye.xyz;
                #endif
                if (_WWHead.w > 0)
                {
                    // Multipass has no instance ID. Select the asymmetric lens by
                    // projecting this pass's eye position onto the physical eye axis.
                    float3 axis = _EyePosOffset[1].xyz - _EyePosOffset[0].xyz;
                    int k = dot(_WorldSpaceCameraPos - _WWHead.xyz, axis) > 0 ? 1 : 0;
                    rayX = _EyeRayX[k].xyz;
                    rayY = _EyeRayY[k].xyz;
                    rayZ = _EyeRayZ[k].xyz;
                    eyeOff = _EyePosOffset[k].xyz;
                }
                #endif
                float3 rawDir = rayZ + xy.x * rayX + xy.y * rayY;
                float rayLen = length(rawDir);
                float3 dir = rawDir / rayLen;
                // Both textures are sampled in native UV frame. The render
                // projection sign describes the target, not the depth source.
                float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,uv));
                #if defined(WW_ULTRA)
                if (_WWPhotoSize.z>0)
                {
                    float range = tex2Dlod(_WWPhotoRange,float4(uv,0,0)).r;
                    depth = range>0 ? range/max(.001,rayLen) : _ProjectionParams.z;
                }
                #endif
                float limit = min(depth * rayLen, _Far);
                float phase = 0.38 * pow(saturate(dot(dir,_Sun.xyz)), 14);
                float jitter = frac(52.982 * frac(dot(input.pos.xy, float2(0.06711056,0.00583715))));
                jitter = lerp(0.18,0.82,jitter);
                float4 result = 0;
                float cloudDepth = 0;
                float2 moment;
                integrateClouds(result,cloudDepth,dir,eyeOff,limit,phase,jitter,moment);
                #if defined(WW_MOTION)
                moments=float2(moment.x/rayLen,moment.y);
                #endif
                // Integrate the linear density ramp along the visible part of the
                // ray. A horizontal view at the layer edge fades continuously.
                if (_SeaFog.y > 0 && limit > 35)
                {
                    float eyeAlt = _SeaFog.x + eyeOff.y;
                    float dy = abs(dir.y) < 0.00001 ? 0.00001 : dir.y;
                    float baseT = (-20 - eyeAlt) / dy;
                    float topT = (650 - eyeAlt) / dy;
                    float startT = max(35, min(baseT, topT));
                    float endT = min(limit, max(baseT, topT));
                    float midY = eyeAlt + dy * (startT + endT) * 0.5;
                    float path = max(0, endT - startT) * saturate(1 - midY / 650);
                    float opacity = 1 - exp2(-path * _SeaFog.y / 360);
                    float3 fog = lerp(_Shade.rgb, _Light.rgb, 0.76 + phase * 0.4);
                    // When looking down from above, clouds occlude the mist.
                    float behind = smoothstep(400,650,eyeAlt);
                    result = result * (1 - opacity * (1 - behind))
                        + float4(fog,1) * opacity * (1 - behind * result.a);
                }
                #if defined(WW_ULTRA)
                aerial(result,dir,limit,depth,cloudDepth);
                sunlight(result,dir,limit,depth,jitter,cloudDepth);
                regionalWeather(result,dir,eyeOff,limit,depth >= _ProjectionParams.z * 0.999);
                sunShower(result,dir,eyeOff,min(limit,cloudDepth));
                if (_SgLampCount > 0) result.rgb += localMist(dir,min(limit,cloudDepth));
                #endif
                return result;
            }
            ENDCG
        }

        Pass
        {
            Name "COMPOSITE"
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vertComp
            #pragma fragment compose
            #pragma multi_compile _ STEREO_INSTANCING_ON
            #pragma target 3.5
            #include "UnityCG.cginc"

            #if defined(UNITY_STEREO_INSTANCING_ENABLED)
            UNITY_DECLARE_SCREENSPACE_TEXTURE(_WWCloudBuffer);
            float4 _WWCloudTexelSize;
            struct appdata_comp
            {
                uint vid : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            #else
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            struct appdata_comp
            {
                float4 vertex : POSITION;
                float2 texcoord : TEXCOORD0;
            };
            #endif

            struct v2f_comp
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f_comp vertComp(appdata_comp v)
            {
                v2f_comp o;
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f_comp, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float2 uv = float2((v.vid << 1) & 2, v.vid & 2);
                float2 ndc = uv * 2.0 - 1.0;
                o.pos = float4(ndc.x, ndc.y * _ProjectionParams.x, 0.5, 1.0);
                o.uv = uv;
                #else
                UNITY_INITIALIZE_OUTPUT(v2f_comp, o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                #endif
                return o;
            }

            half4 compose(v2f_comp i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                // Average neighbouring jitter phases without any history buffer
                // (no ghost trails when the camera turns or the origin shifts).
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                float2 d = _WWCloudTexelSize.xy * 0.58;
                half4 c = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_WWCloudBuffer, i.uv);
                half4 n = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_WWCloudBuffer, i.uv + d)
                        + UNITY_SAMPLE_SCREENSPACE_TEXTURE(_WWCloudBuffer, i.uv - d)
                        + UNITY_SAMPLE_SCREENSPACE_TEXTURE(_WWCloudBuffer, i.uv + float2(d.x, -d.y))
                        + UNITY_SAMPLE_SCREENSPACE_TEXTURE(_WWCloudBuffer, i.uv - float2(d.x, -d.y));
                return c * 0.32h + n * 0.17h;
                #else
                float2 d = _MainTex_TexelSize.xy * 0.58;
                half4 c = tex2D(_MainTex,i.uv);
                half4 n = tex2D(_MainTex,i.uv + d) + tex2D(_MainTex,i.uv - d)
                        + tex2D(_MainTex,i.uv + float2(d.x,-d.y)) + tex2D(_MainTex,i.uv - float2(d.x,-d.y));
                return c * 0.32h + n * 0.17h;
                #endif
            }
            ENDCG
        }

        Pass
        {
            Name "GLASS"
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma vertex glassVert
            #pragma fragment glassFrag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _WWScene;
            struct vertex { float4 position : POSITION; float4 uv : TEXCOORD0; float4 data : TEXCOORD1; };
            struct interpolator { float4 pos : SV_POSITION; float4 uv : TEXCOORD0; float4 data : TEXCOORD1; float2 scene : TEXCOORD2; };
            interpolator glassVert(vertex v)
            {
                interpolator o;
                o.pos = float4(v.position.xy,0.5,1);
                o.uv = v.uv;
                o.data = v.data;
                o.scene = v.position.xy * 0.5 + 0.5;
                #if UNITY_UV_STARTS_AT_TOP
                o.scene.y = 1 - o.scene.y;
                #endif
                return o;
            }
            half4 glassFrag(interpolator i) : SV_Target
            {
                // Local +Y points along the motion. The taper behind the head
                // becomes a thin rivulet with a weaker refractive normal.
                float2 p = i.uv.xy;
                float tail = saturate((-p.y - 0.25) * i.data.z);
                float width = lerp(0.39,0.038,tail);
                float head = length(float2(p.x,p.y * 0.84));
                float trail = max(abs(p.x) / width,tail);
                float r = p.y < 0 ? min(head,trail) : head;
                float edge = max(0.07, fwidth(r));
                float alpha = (1 - smoothstep(1-edge,1+edge,r)) * i.data.w;
                bool bead = head < 1.1;
                float2 dn = bead ? float2(p.x,p.y*0.84) : float2(p.x / width * 0.36,0);
                if (!bead) alpha *= (1 - tail) * 0.58;
                float2 n = dn.x * i.uv.zw + dn.y * i.data.xy;
                float highlight = pow(saturate(1 - length(n - float2(-0.31,0.49))), 9);
                float rim = smoothstep(0.54,0.96,r);
                float2 offset = n * float2(1,-1);
                #if !UNITY_UV_STARTS_AT_TOP
                offset.y *= -1;
                #endif
                float2 sampleUV = clamp(i.scene - offset * 0.014 * float2(_ScreenParams.y/_ScreenParams.x,1),0.001,0.999);
                half3 bg = tex2D(_WWScene, sampleUV).rgb;
                half3 col = bg * (1 - rim * 0.32 - 0.09 * n.y) + (highlight * 0.91 + rim * saturate(-n.y) * 0.44) * half3(0.85,0.95,1);
                return half4(col,alpha);
            }
            ENDCG
        }
        // Sea-level light-space grid. Only Ultra allocates this pass. Independent
        // caster arrays include storms behind the viewer and beyond the frustum.
        Pass
        {
            Name "SUN_TRANSMISSION"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment lightField
            #pragma target 3.5
            #include "UnityCG.cginc"
            #define WW_ULTRA 1
            #include "CloudProjection.cginc"
            float4 lightField(v2f_img input) : SV_Target { return sunlightAt(input.uv); }
            ENDCG
        }
        Pass
        {
            Name "MIRRORED_CLOUDS"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment mirrorField
            #pragma target 3.5
            #include "UnityCG.cginc"
            #define WW_ULTRA 1
            #include "CloudProjection.cginc"
            float4 mirrorField(v2f_img input) : SV_Target { return mirrorAt(input.uv); }
            ENDCG
        }
        // The sky projection may run on the asynchronous queue. Apply sunlit
        // rain only after the current camera's terrain and cloud maps are bound.
        Pass
        {
            Name "MIRRORED_RAIN"
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment mirrorRain
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "CloudDensity.cginc"
            #include "WorldSun.cginc"
            sampler2D _WWLightField;
            #include "RainOptics.cginc"
            float4 mirrorRain(v2f_img input) : SV_Target
            {
                float az=(input.uv.x-0.5)*6.2831853;
                float y=input.uv.y;
                float3 dir=float3(sin(az),0,cos(az))*sqrt(saturate(1-y*y));
                dir.y=y;
                float4 rain=0;
                sunShower(rain,dir,float3(0,-2*_LightGrid.w,0),62000);
                return rain*smoothstep(0,0.045,y);
            }
            ENDCG
        }
    }
    Fallback Off
}
