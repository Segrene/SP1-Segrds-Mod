Shader "Hidden/WutheringTides/Ocean"
{
    Properties
    {
        [HideInInspector] _MainTex ("Indirect", 2D) = "black" {}
        [HideInInspector] _WTBedMap ("Seabed projection", Vector) = (0,0,0,0)
        _DetailTex ("Ocean Detail (RG=Normal B=Foam A=Streaks)", 2D) = "bump" {}
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry+5" "IgnoreProjector"="True" }

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "WorldSun.cginc"

        // Up to 8 Gerstner gravity waves packed as:
        // _WaveA[i] = (dirX, dirZ, amplitude, steepness)
        // _WaveB[i] = (waveNumber, localPhase, wavelength, speed)
        float4 _WaveA[8];
        float4 _WaveB[8];
        int _WaveCount;

        // Mesh expansion & LOD controls:
        // _MeshParams = (horizonRadiusM, altScale, gridStep, maxWaveAmp)
        float4 _MeshParams;

        float4 _MacroOffsets, _OffshoreOffsets;
        // (detail range in metres, SSR on, mirrored clouds on, roughness)
        float4 _Surface;

        // Periodic value noise. Wrapping the integer lattice keeps the field
        // continuous when the CPU re-anchors the ocean at the next tile.
        float2 gustHash(float2 id)
        {
            float2 p = frac(id / 16);
            float3 q = frac(p.xyx * float3(57.53,93.27,73.31));
            q += dot(q,q.yzx+31.13);
            return frac((q.xx + q.yz)*q.zy)-0.5;
        }

        float2 gust(float2 uv)
        {
            float2 p = floor(uv), f = frac(uv);
            f = f*f*(3-2*f);
            return lerp(lerp(gustHash(p),gustHash(p+float2(1,0)),f.x),
                        lerp(gustHash(p+float2(0,1)),gustHash(p+1),f.x),f.y);
        }

        float2 swellUV(float2 xz)
        {
            return float2(-0.52*xz.x + 0.85*xz.y,0.85*xz.x + 0.52*xz.y) / 420 + _MacroOffsets.xy;
        }

        float2 bankUV(float2 xz)
        {
            return float2(0.94*xz.x + 0.34*xz.y,0.94*xz.y - 0.34*xz.x) / 1570 + _MacroOffsets.zw;
        }

        // Two world-anchored lengths and directions. Both coordinates repeat
        // on whole texture periods, including when the mesh is re-centred.
        float4 wavePatch(float2 p)
        {
            float2 broad = gust(bankUV(p)*16);
            float2 chop = gust(swellUV(p)*16 + broad*1.7);
            return float4(broad,chop);
        }

        float2 detailPoint(float2 p, float4 patches)
        {
            return p + patches.xy * 19 + patches.zw * 8;
        }

        // Once short waves have been filtered out, two coherent swell trains
        // alone form a regular lattice. Vary their phase over several crests.
        float2 offshoreBend(float2 p)
        {
            float2 uv = float2(0.72*p.x - 0.69*p.y,0.72*p.y + 0.69*p.x)/2950 + _OffshoreOffsets.zw;
            float2 current = gust((p/6300 + _OffshoreOffsets.xy)*16);
            return 275*current + 107*gust(uv*16 + current*1.6);
        }

        // The mesh must filter displacements at the vertex spacing. Shading can
        // resolve shorter waves until they fall below the *pixel* spacing.
        void ResolveWaves(float2 xz, float distanceM, float4 patchNoise, inout float3 n, inout float2 crest)
        {
            // Vary the phase of short breakers before the long swell. Keep
            // the actual hull contact region and vertex displacement intact.
            float distant = smoothstep(60,420,distanceM);
            float swell = smoothstep(480,3200,distanceM);
            float2 bend = 0;
            if (distanceM > 480) bend = offshoreBend(xz);
            xz += bend*swell + patchNoise.xy * (34*distant + 46*swell) + patchNoise.zw * (15*distant);
            float2 dx = ddx(xz), dz = ddy(xz);
            float2 slope = 0, stretch = 1, shape = 0;
            [loop] for (int j=0; j<_WaveCount; ++j)
            {
                float4 a = _WaveA[j], b = _WaveB[j];
                float cycles = max(abs(dot(a.xy,dx)),abs(dot(a.xy,dz))) / max(1,b.z);
                float amp = a.z * (1-smoothstep(0.14,0.48,cycles));
                float sn,cs;
                sincos(dot(a.xy,xz)*b.x+b.y,sn,cs);
                float compression = a.w * b.x * amp * sn;
                slope += a.xy * (b.x * amp * cs);
                stretch -= a.xy * a.xy * compression;
                shape += float2(compression,amp*sn);
            }
            float fade = 1 - smoothstep(0.45,1,distanceM / _Surface.x);
            float blend = smoothstep(30,210,distanceM);
            n = normalize(lerp(n,float3(-slope.x/max(0.25,stretch.x),1,-slope.y/max(0.25,stretch.y)),blend) * fade
                          + float3(0,1-fade,0));
            float contrast = lerp(1,0.74+patchNoise.y*0.30,swell);
            crest = lerp(crest,shape,blend) * (fade*contrast);
        }

        float ExpandRingRadius(float r, float altScale, float horizonRadius)
        {
            r = saturate(r);
            float innerMax = 3600.0 * altScale;
            if (r <= 0.74)
            {
                float u = r * (1.0 / 0.74);
                float u2 = u * u;
                float u5 = u2 * u2 * u;
                return (160.0 * u + 240.0 * u2 + 3200.0 * u5) * altScale;
            }
            float v = (r - 0.74) * (1.0 / 0.26);
            float span = max(0.0, horizonRadius - innerMax);
            return innerMax + span * (0.06 * v + 0.94 * v * v * v);
        }

        void ExpandAndDisplace(
            float2 gridXZ,
            out float3 localPos,
            out float3 waveNormal,
            out float crestJacobian,
            out float crestHeight,
            out float2 baseXZ)
        {
            float horizonR = _MeshParams.x;
            float altScale = _MeshParams.y;
            float dg = _MeshParams.z;

            float r = max(abs(gridXZ.x), abs(gridXZ.y));
            float R = ExpandRingRadius(r, altScale, horizonR);
            float scale = r > 1e-5 ? (R / r) : 0.0;
            baseXZ = gridXZ * scale;

            // Local cell spacing estimate for Nyquist-safe vertex wave anti-aliasing
            float rNext = ExpandRingRadius(min(1.0, r + dg), altScale, horizonR);
            float rPrev = ExpandRingRadius(max(0.0, r - dg), altScale, horizonR);
            float cellM = max(0.5, (rNext - rPrev) * 0.5);

            // Fade vertex displacement cleanly well before the horizon skirt
            float horizonFade = 1.0 - smoothstep(horizonR * 0.45, horizonR * 0.85, R);

            float3 disp = float3(0.0, 0.0, 0.0);
            float dYdX = 0.0;
            float dYdZ = 0.0;
            float dXdX = 1.0;
            float dZdZ = 1.0;
            float jac = 0.0;

            [loop]
            for (int i = 0; i < _WaveCount; i++)
            {
                float4 wa = _WaveA[i];
                float4 wb = _WaveB[i];
                float amp = wa.z;
                if (amp <= 0.0001) continue;

                float lambda = wb.z;
                float nyquist = saturate((lambda - cellM * 1.4) / max(1.0, cellM * 2.0));
                float a = amp * nyquist * horizonFade;
                if (a <= 0.0001) continue;

                float k = wb.x;
                float q = wa.w;
                float theta = (wa.x * baseXZ.x + wa.y * baseXZ.y) * k + wb.y;
                float s, c;
                sincos(theta, s, c);

                float qa = q * a;
                float ka = k * a;
                float qka = q * ka;

                disp.x += wa.x * qa * c;
                disp.z += wa.y * qa * c;
                disp.y += a * s;

                dYdX += wa.x * ka * c;
                dYdZ += wa.y * ka * c;
                dXdX -= wa.x * wa.x * qka * s;
                dZdZ -= wa.y * wa.y * qka * s;
                jac += qka * s;
            }

            localPos = float3(baseXZ.x + disp.x, disp.y, baseXZ.y + disp.z);
            waveNormal = normalize(float3(-dYdX * max(0.25, dZdZ), max(0.25, dXdX * dZdZ), -dYdZ * max(0.25, dXdX)));
            crestJacobian = jac;
            crestHeight = disp.y;
        }
        ENDCG

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile _ STEREO_INSTANCING_ON
            #pragma target 3.5

            sampler2D _DetailTex;
            sampler2D _WWMirror;
            float _WWMirrorActive, _WTSeparateSky;

            // Floating-origin-safe detail scroll offsets:
            // _RippleOffsets = (nearU, nearV, farU, farV)
            // _FoamOffsets   = (foamU, foamV, windToX, windToZ)
            float4 _RainFrame;
            float4 _RippleOffsets;
            float4 _FoamOffsets;
            #include "WaveFocus.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_WTBedDepth);
            sampler2D _WTBedColour, _WWLightField;
            float4 _WTBedGrid, _WTBedMap, _WTFocus, _WTFocusEye, _WWSeaLight;

            float bedDepth(float2 coord)
            {
                float d=SAMPLE_DEPTH_TEXTURE_LOD(_WTBedDepth,float4(coord,0,0));
                #if defined(UNITY_REVERSED_Z)
                    d=1-d;
                #endif
                return _WTBedGrid.y*d-_WTBedGrid.x;
            }

            float3 shallowFocus(float3 world,float3 view,float3 normal,float3 sun,float roughness)
            {
                if(_WTBedMap.w<=0 || _WTFocus.x<=0 || _WTFocus.y<=0 || sun.y<=.04 || view.y<=.01)return 0;
                float2 uv=.5+(world.xz-_WTBedMap.xy)*_WTBedMap.z;
                if(any(abs(uv-.5)>.48))return 0;
                float depth=bedDepth(uv);
                if(depth<=0 || depth>=15)return 0;
                // Estimate the submerged receiver along the refracted view,
                // then reverse the refracted sunlight to its surface location.
                float3 v=refract(-view,normal,1/1.333);
                float2 offset=v.xz*max(.01,depth+world.y-_WTFocus.z)/max(.2,-v.y);
                uv+=offset*_WTBedMap.z;
                depth=bedDepth(uv);
                if(depth<=0 || depth>=15)return 0;
                float3 incoming=refract(-sun,float3(0,1,0),1/1.333);
                float2 source=world.xz+offset-incoming.xz*depth/max(.2,-incoming.y);
                float2 xz=source-_WorldSpaceCameraPos.xz;
                if(bedDepth(.5+(source-_WTBedMap.xy)*_WTBedMap.z)<=0)return 0;
                float visibility=1-worldSunShadow(float3(xz.x,_WTFocus.z-_WorldSpaceCameraPos.y,xz.y));
                if(_WWSeaLight.w>0)
                {
                    float2 cell=.5+(xz-_WWSeaLight.xy)*_WWSeaLight.z;
                    float4 sky=tex2Dlod(_WWLightField,float4(saturate(cell),0,0));
                    visibility*=saturate((1-sky.r)*(1-sky.a));
                }
                if(visibility<=.001)return 0;
                float gain=WTRefracted(xz,depth,sun.y,roughness)*visibility*_WTFocus.x*_WTFocus.y;
                float3 bed=tex2Dlod(_WTBedColour,float4(uv,0,0)).rgb;
                return gain*sun.y*exp2(-depth*float3(.38,.16,.12))*(.065+.28*saturate(bed));
            }

            // Environment & storm lighting fed from TOD_Sky + WutheringWinds:
            float4 _CloudLight;     // rgb = overcast foam light, w = cloud occlusion
            float4 _SunDir;         // xyz = normalized direction TOWARD sun/moon, w = daylight 0..1
            float4 _SunColor;       // rgb = sun/moon light color * intensity, w = sun visibility
            float4 _ZenithColor;    // rgb = sky zenith reflection color
            float4 _HorizonColor;   // rgb = sky horizon / fog reflection color
            float4 _DeepColor;      // rgb = deep ocean body color
            float4 _ScatterColor;   // rgb = backlit wave crest SSS teal color
            // _SeaParams = (foamStrength, reflStrength, stormDarkness, lightningFlash)
            float4 _SeaParams;
            // _SeaParams2 = (seaStateNorm, rainRate, qualityMode, probeWeight)
            float4 _SeaParams2;

            int _SgLampCount;
            float4 _SgLampPos[6], _SgLampCone[6], _SgLampFlux[6];
            int _WTBeaconCount;
            int _WTMatchedSpots;
            float4 _WTLightEye; // xyz main camera, w farthest possible contribution
            float4 _WTBeaconPos[8], _WTBeaconLight[8];

            // Point and spot images on a rough dielectric. Evaluate a finite
            // source on the current wave normal, independent of screen coverage.
            float3 localGlints(float3 toEye, float3 V, float3 N, float state, float foam)
            {
                float3 radiance = 0;
                float rough = saturate(0.06 + 0.18*state + 0.07*_Surface.w + 0.25*foam);
                [loop] for (int k=0; k<_SgLampCount; ++k)
                {
                    float4 source = _SgLampPos[k];
                    float3 delta = source.xyz+toEye;
                    float d2 = dot(delta,delta);
                    float range2 = source.w*source.w;
                    if (delta.y <= 0 || d2 >= 16*range2) continue;
                    float3 L = delta*rsqrt(max(0.001,d2));
                    float4 cone = _SgLampCone[k], flux = _SgLampFlux[k];
                    float beam = saturate((-dot(L,cone.xyz)-cone.w)*flux.w);
                    float nl = saturate(dot(N,L));
                    if (beam*nl <= 0) continue;
                    float3 H = L+V;
                    H *= rsqrt(max(0.0001,dot(H,H)));
                    float nh = saturate(dot(N,H)), nv = saturate(dot(N,V));
                    float a2 = min(1,rough*rough+0.09/max(0.25,d2));
                    float denom = 1-nh*nh*(1-a2);
                    float distribution = a2 / (denom*denom);
                    float fresnel = 0.02+0.98*pow(1-saturate(dot(V,H)),5);
                    float mask = nl / max(0.04,2*(nv*sqrt(a2+(1-a2)*nl*nl)+nl*sqrt(a2+(1-a2)*nv*nv)));
                    float falloff = 1-smoothstep(4,16,d2/range2);
                    float light = beam*beam*(3-2*beam)*falloff/(1+6*d2/range2);
                    float reflected = (_WTMatchedSpots & (1 << k)) == 0 ? fresnel*distribution*mask*(1-foam) : 0;
                    radiance += flux.rgb*light*(reflected + foam*nl*0.75);
                }
                // Coloured navigation bulbs are drawn in a transparent pass
                // after the ocean. Resolve their virtual images in slope space.
                // A finite angular radius avoids sub-pixel flashes at a distance.
                float nv = saturate(dot(N,V));
                float dielectric = 0.025+0.975*pow(1-nv,5);
                [loop] for (int j=0; j<_WTBeaconCount; j++)
                {
                    float4 source = _WTBeaconPos[j];
                    float3 delta = source.xyz+toEye;
                    float d2 = max(0.01,dot(delta,delta));
                    float size2 = source.w*source.w;
                    if (delta.y <= 0 || d2 > 360000) continue;
                    float3 L = delta*rsqrt(d2);
                    float3 H = V+L;
                    H *= rsqrt(max(1e-5,dot(H,H)));
                    float cosH = saturate(dot(N,H));
                    float spread = max(0.00055,0.16*rough*rough) + min(0.055,0.30*size2/d2);
                    float response = spread/(spread+1-cosH*cosH);
                    float attenuation = (1-smoothstep(250000,360000,d2))/(1+d2/(2100*size2));
                    float horizon = saturate(0.5+8*dot(N,L));
                    radiance += _WTBeaconLight[j].rgb*(response*response*attenuation*horizon*
                        (0.24+2.7*dielectric)*(1-foam));
                }
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return 0.93*(1-exp2(-0.85*radiance));
                #else
                    return 1.5*(1-exp2(-0.25*radiance));
                #endif
            }

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 waveNormal : TEXCOORD1;
                float4 waveData : TEXCOORD2; // x = localBaseX, y = localBaseZ, z = jacobian, w = crestHeight
                UNITY_FOG_COORDS(3)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 localPos, waveN;
                float jac, crestH;
                float2 baseXZ;
                ExpandAndDisplace(v.vertex.xz, localPos, waveN, jac, crestH, baseXZ);

                float4 wp = mul(unity_ObjectToWorld, float4(localPos, 1.0));
                o.pos = mul(UNITY_MATRIX_VP, wp);
                o.worldPos = wp.xyz;
                o.waveNormal = waveN;
                o.waveData = float4(baseXZ.x, baseXZ.y, jac, crestH);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 toCam = _WorldSpaceCameraPos - i.worldPos;
                float dist = length(toCam);
                float3 V = toCam / max(dist, 0.001);

                float seaNorm = _SeaParams2.x;
                float rainRate = _SeaParams2.y;
                float qualityMode = _SeaParams2.z;
                float probeWeight = _SeaParams2.w;

                float foamStrength = _SeaParams.x;
                float reflStrength = _SeaParams.y;
                float stormDark = _SeaParams.z;
                float lightningFlash = _SeaParams.w;

                // World-locked, floating-origin-safe detail normal sampling
                float2 baseXZ = i.waveData.xy;
                float4 patches = 0;
                if (qualityMode > 1.5) patches = wavePatch(baseXZ);
                float2 detailXZ = detailPoint(baseXZ,patches);
                float2 uvNear = detailXZ * (1.0 / 26.0) + _RippleOffsets.xy;
                half4 dNear = tex2D(_DetailTex, uvNear);
                float2 nNear = dNear.rg * 2.0 - 1.0;

                float2 rotXZ = float2(detailXZ.x * 0.80 - detailXZ.y * 0.60, detailXZ.x * 0.60 + detailXZ.y * 0.80);
                float2 uvFar = rotXZ * (1.0 / 112.0) + _RippleOffsets.zw;
                half4 dFar = tex2D(_DetailTex, uvFar);
                float2 nFar = dFar.rg * 2.0 - 1.0;

                float farMix = smoothstep(140.0, 2200.0, dist);
                float2 nDetail = lerp(nNear * 0.72 + nFar * 0.44, nFar * 0.78, farMix);
                half bankFoam = 0.5;

                if (qualityMode > 0.5 && dist > 600.0)
                {
                    // Macro swell shimmer keeps high-altitude views (2-10 km) rich instead of flat plastic
                    float2 uvMacro = swellUV(detailXZ + patches.xy*56);
                    float2 nMacro = tex2D(_DetailTex, uvMacro).rg * 2.0 - 1.0;
                    float macroMix = smoothstep(800.0, 5500.0, dist);
                    half4 bankSample = tex2D(_DetailTex, bankUV(detailXZ + patches.xy*31));
                    float2 bank = bankSample.rg * 2 - 1;
                    bankFoam = lerp(0.5,bankSample.a,macroMix);
                    nDetail = lerp(nDetail, nFar * 0.42 + nMacro * 0.76 + bank * 0.35, macroMix);
                }

                // One expanding impact per metre tile. A staggered phase and
                // jittered centre break up the grid. Filter out subpixel rings.
                float splash = 0;
                if (rainRate > 0.04 && dist < 420.0)
                {
                    float rainFade = (1.0 - smoothstep(140.0, 420.0, dist)) * saturate(rainRate);
                    float2 tile = baseXZ + _RainFrame.xy;
                    // Shift each row independently before hashing the tile.
                    // The 256 m repeat matches the double-precision CPU anchor.
                    tile.x += frac(floor(tile.y) * (97.0 / 256.0));
                    float2 id = frac(floor(tile) / 256.0);
                    float3 seed = frac(id.xyx * float3(26.32, 27.12, 25.45));
                    seed += dot(seed, seed.yzx + 33.33);
                    float3 rnd = frac((seed.xxy + seed.yzz) * seed.zyx);
                    float clock = _RainFrame.z + rnd.z;
                    float age = frac(clock);
                    float2 centre = frac(rnd.xy + floor(clock) * float2(109, 153) / 256.0);
                    float2 rel = frac(tile) - 0.5 + (centre - 0.5) * 0.66;
                    float radius = length(rel);
                    float band = radius - (0.025 + age * 0.245);
                    float width = 0.035 + 0.00065 * min(dist, 85.0);
                    float ring = saturate(1.0 - abs(band) / width);
                    float gain = rainFade * (1.0 - smoothstep(45.0, 145.0, dist));
                    gain *= smoothstep(0, 0.08, age) * (1 - smoothstep(0.4, 1, age));
                    float2 edge = abs(frac(tile) - 0.5);
                    gain *= 1 - smoothstep(0.41, 0.5, max(edge.x, edge.y));
                    splash = ring * gain * (0.48 + 0.52 * centre.y);
                    nDetail += rel / max(radius, 0.01) * (band / width * ring * gain * 1.4);
                    // Fine ripples remain between individual impacts.
                    nDetail += nNear * (0.26 * rainFade);
                }

                // Attenuate detail ripples gently far out while keeping subtle macro ocean sheen at altitude
                float rippleFade = lerp(1.0, 0.46, smoothstep(500.0, 18000.0, dist)) * (1.0-smoothstep(0.5,1,dist/_Surface.x));
                float rippleAmp = lerp(0.13, 0.42, seaNorm) * rippleFade;

                float3 geomN = normalize(i.waveNormal);
                bool underWave = dot(geomN, V) < -0.02 && dist < 400;
                if (qualityMode > 1.5) ResolveWaves(baseXZ,dist,patches,geomN,i.waveData.zw);

                float3 N = normalize(float3(
                    geomN.x + nDetail.x * rippleAmp,
                    max(0.22, geomN.y),
                    geomN.z + nDetail.y * rippleAmp));

                // Keep grazing-angle shading stable
                float NdotV = saturate(dot(N, V));

                // ---- Sky & Reflection Probe Reflection (Zero extra reflection camera!) ----
                float3 R = reflect(-V, N);
                R.y = max(R.y, 0.015);
                half skyGradT = pow(saturate(R.y), 0.52);
                half3 analyticSky = lerp(_HorizonColor.rgb, _ZenithColor.rgb, skyGradT);
                half3 reflCol = analyticSky;

                if (probeWeight > 0.0)
                {
                    float roughLod = lerp(0.4, 3.2, saturate(seaNorm * 0.75 + stormDark * 0.35));
                    half4 envSample = UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0, R, roughLod);
                    half3 probeCol = DecodeHDR(envSample, unity_SpecCube0_HDR);
                    half probeLuma = dot(probeCol, half3(0.30, 0.59, 0.11));
                    half probeMask = saturate(probeLuma * 6.0) * 0.62 * probeWeight;
                    reflCol = lerp(analyticSky, probeCol, probeMask);
                }

                // Sample the shared angular sky with the current eye's view and wave normal.
                // The foreground aircraft is never a source texel for the opposite eye.
                if (_WTSeparateSky > 0 && _WWMirrorActive > 0 && _Surface.z > 0)
                {
                    float2 skyUV = float2(0.5 + atan2(R.x,R.z) * 0.159154943, saturate(R.y));
                    half4 clouds = tex2Dlod(_WWMirror, float4(skyUV,0,0));
                    reflCol = reflCol * (1 - saturate(clouds.a)) + clouds.rgb;
                }

                // Electric blue-white lightning reflection flash across storm wave faces (fades toward horizon)
                if (lightningFlash > 0.005)
                {
                    float flashRange = lerp(1.0, 0.28, smoothstep(1200.0, 12000.0, dist));
                    float slopeGlint = saturate((1.0 - N.y) * 4.5);
                    half boltGlint = (0.22 + 0.55 * pow(1.0 - NdotV, 2.5) + 0.48 * slopeGlint) * lightningFlash * flashRange;
                    reflCol += half3(0.68, 0.82, 1.04) * boltGlint * 0.92;
                }

                // ---- Ocean Body Color + Crest Subsurface Scattering ----
                float3 L = normalize(_SunDir.xyz);
                half daylight = _SunDir.w;
                half sunVis = _SunColor.w * (1.0 - stormDark * 0.72);
                if (qualityMode > 2.5) sunVis *= 1 - worldSunShadow(-toCam);
                half NdotL = saturate(dot(N, L));

                // Deep abyssal blue shifts cooler/darker in storms, with stronger trough occlusion for dramatic 3D wave sculpture
                float crestNorm = saturate((i.waveData.w / max(0.35, _MeshParams.w)) * 0.5 + 0.5);
                float crestTop = saturate(i.waveData.w / max(0.35, _MeshParams.w));
                half troughAo = lerp(0.38, 1.36, crestNorm);
                half3 deepCol = _DeepColor.rgb * lerp(1.0, 0.60, stormDark) * troughAo;
                deepCol *= lerp(0.20, 1.0, daylight);

                // Backlit emerald-teal crest translucency when towering waves rise against sky/sunlight
                half backLit = pow(saturate(dot(V, -L) * 0.55 + 0.45), 2.2);
                half sssMask = saturate(crestTop * 0.95 + saturate(i.waveData.z) * 0.78) * (0.36 + 0.64 * backLit);
                half3 sssCol = _ScatterColor.rgb * sssMask * lerp(0.32, 1.30, sunVis) * lerp(0.24, 1.0, daylight) * (1.0 - stormDark * 0.32);

                half3 bodyCol = deepCol * (0.46 + 0.54 * NdotL) + sssCol;
                [branch] if(dist<500 && _WTFocus.x>0 && _WTBedMap.w>0 && distance(_WorldSpaceCameraPos,_WTFocusEye.xyz)<.05)
                    bodyCol+=shallowFocus(i.worldPos,V,N,L,_Surface.w)*(1-smoothstep(180,500,dist));

                // ---- Schlick Fresnel ----
                half fresnel = 0.02 + 0.98 * pow(1.0 - NdotV, 5.0);
                half reflWeight = saturate(fresnel * reflStrength * lerp(0.95, 0.84, stormDark));
                half3 waterCol = lerp(bodyCol, reflCol * lerp(0.70, 1.24, crestNorm), reflWeight);

                // ---- Dual-Lobe Sun/Moon Specular Glitter ----
                float3 H = normalize(L + V);
                float NdotH = saturate(dot(N, H));
                float sharpExp = lerp(340.0, 58.0, seaNorm);
                float broadExp = lerp(42.0, 12.0, seaNorm);
                float specSharp = pow(NdotH, sharpExp) * lerp(1.45, 0.72, seaNorm);
                float specBroad = pow(NdotH, broadExp) * lerp(0.14, 0.34, seaNorm);
                half3 specCol = _SunColor.rgb * (specSharp + specBroad) * sunVis * (0.35 + 0.65 * fresnel);
                if (qualityMode > 2.5)
                {
                    // The apparent sun path widens in the direction of the swell.
                    // Integrate unresolved capillary waves into the lobe at distance.
                    float2 wind = _FoamOffsets.zw;
                    float2 slopeDelta = H.xz - N.xz;
                    float along = dot(slopeDelta, wind);
                    float across = dot(slopeDelta, float2(-wind.y,wind.x));
                    float sigma = 0.032 + seaNorm * 0.085 + 0.012 * smoothstep(300,4500,dist);
                    float footprint = (along * along * 0.62 + across * across) / (sigma * sigma);
                    float sparkle = exp2(-0.85 * footprint) * lerp(2.3,0.72,seaNorm);
                    float halo = exp2(-0.095 * footprint) * (0.065 + 0.13 * seaNorm);
                    specCol = _SunColor.rgb * (sparkle + halo) * sunVis * (0.42 + 0.85 * fresnel)
                        * smoothstep(0.0,0.09,NdotL) * min(1.15,reflStrength);
                }
                waterCol += specCol;
                waterCol += splash * (0.24 * _HorizonColor.rgb + 0.16 * lightningFlash);

                // ---- Breaking Whitecaps & Wispy Lacy Foam Trails ----
                half foamMask = 0;
                if (foamStrength > 0.005)
                {
                    float foamDistFade = 1.0 - smoothstep(0.12, 0.92, dist/_Surface.x);
                    // Fragment compressed crests with wind-blown spray. Rotated
                    // samples with different periods prevent a visible foam tile.
                    float2 wind = _FoamOffsets.zw;
                    float2 drift = (dFar.rg - 0.5) * 1.8 + (dNear.rg - 0.5) * 0.38;
                    float2 fUv = (detailXZ + drift + wind * (i.waveData.w * 0.65)) / 22 + _FoamOffsets.xy;
                    half4 lace = tex2D(_DetailTex, fUv);
                    half behind = tex2D(_DetailTex, fUv + wind * 0.069).a;
                    float laceNoise = lace.b * 0.50 + dNear.b * 0.35 + dFar.b * 0.15;
                    float wisps = (lace.a + behind) * 0.5;
                    float variation = (dFar.a-0.5)*1.05 + (bankFoam-0.5)*0.55 +
                                      patches.z*0.22 + patches.x*0.18;
                    float spray = (wisps-0.5)*1.28 + (dNear.a-0.5)*0.68 + (laceNoise-0.5)*0.72;
                    // Retain broad breaker fronts when mipmaps no longer resolve bubbles.
                    float remote = smoothstep(650,4300,dist);
                    float breaking = i.waveData.z * (2.25 + remote*1.8) + crestTop * (0.55 + 0.53*remote) + (1-geomN.y)*1.45;
                    float gate = smoothstep(0.015,0.33,breaking);
                    float capStrength = smoothstep(0.22,1.02,breaking + variation + spray);
                    float froth = smoothstep(0.20,0.80,laceNoise + spray*0.64);
                    float cap = gate * capStrength * (0.16 + 0.84*froth);
                    // Soft remnants on the back of the crest, advected by the same wind.
                    float trail = smoothstep(0.45,0.88,wisps + variation*0.55) * (0.04 + 0.20*gate);
                    foamMask = saturate((cap + trail*smoothstep(0.42,0.9,seaNorm)) * foamStrength) * foamDistFade;

                    // Crisp storm-readable whitecap lighting (brighter in overcast daylight, dim at night, pops on lightning)
                    half3 foamAlbedo = lerp(half3(0.94, 0.97, 1.00), half3(0.82, 0.88, 0.94), stormDark);
                    half ambientDay = lerp(0.09, 0.50, daylight);
                    half3 ambientFoam = lerp(half3(ambientDay, ambientDay * 1.04, ambientDay * 1.12),
                                             _CloudLight.rgb, _CloudLight.w);
                    half3 foamLight = max(_HorizonColor.rgb * 1.05, ambientFoam)
                                    + _SunColor.rgb * (0.62 * sunVis * (0.35 + 0.65 * NdotL))
                                    + half3(0.82, 0.92, 1.08) * (lightningFlash * 1.25);
                    half3 foamCol = foamAlbedo * foamLight;
                    waterCol = lerp(waterCol, foamCol, foamMask);
                }

                // The mesh can also be seen by secondary cameras. The light
                // packet is relative to the main eye and is only valid there.
                float3 eyeOffset = _WorldSpaceCameraPos - _WTLightEye.xyz;
                [branch] if ((_SgLampCount > 0 || _WTBeaconCount > 0) && !underWave &&
                    dist <= _WTLightEye.w && dot(eyeOffset,eyeOffset) < 0.01)
                    waterCol += localGlints(toCam,V,N,seaNorm,foamMask);

                // Safe translucent tint if a wave crest briefly passes above a sea-skimming camera
                if (underWave)
                {
                    waterCol = lerp(waterCol, _DeepColor.rgb * 0.45 + _ScatterColor.rgb * 0.12, 0.78);
                }

                half4 finalCol = half4(waterCol, 1.0);
                // Stock fog can still be lit by the noon sun underneath the WW deck.
                // Only change the water's fog colour, retaining scene fog distance.
                half4 seaFog = lerp(unity_FogColor, _HorizonColor, _CloudLight.w);
                UNITY_APPLY_FOG_COLOR(i.fogCoord, finalCol, seaFog);
                return finalCol;
            }
            ENDCG
        }

        // Lightweight displaced depth pass so Unity's _CameraDepthTexture (used by WutheringWinds 1.5
        // volumetric clouds at BeforeForwardAlpha) receives accurate 3D ocean wave depth.
        Pass
        {
            Name "SHADOWCASTER"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            Cull Back

            CGPROGRAM
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_shadowcaster
            #pragma multi_compile _ STEREO_INSTANCING_ON
            #pragma target 3.5

            struct appdata_s
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f_s
            {
                V2F_SHADOW_CASTER;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f_s vertShadow(appdata_s v)
            {
                v2f_s o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f_s, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 localPos, waveN;
                float jac, crestH;
                float2 baseXZ;
                ExpandAndDisplace(v.vertex.xz, localPos, waveN, jac, crestH, baseXZ);
                v.vertex = float4(localPos, 1.0);
                v.normal = waveN;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragShadow(v2f_s i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }

        // Invoked explicitly by the main camera before clouds. Match the original
        // displaced surface in the depth buffer so land and ships stay untouched.
        Pass
        {
            Name "WATER_REFLECTIONS"
            Tags { "LightMode"="WTReflection" }
            ZWrite Off
            ZTest Equal
            Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex reflectionVert
            #pragma fragment reflectionFrag
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _WTReflectionSource, _DetailTex, _WWLightField;
            float4 _RippleOffsets, _SeaParams, _SeaParams2, _SunDir;
            sampler2D _WWMirror;
            float _WWMirrorActive;
            float4 _WWSeaLight;

            #include "WaveRays.cginc"
            float _WTUseMirror;
            float _WTSeparateSky;
            sampler2D _WTRayMirror;

            float edgeFade(float2 uv)
            {
                float2 d = min(uv,1-uv);
                return smoothstep(0.001,0.055,min(d.x,d.y));
            }

            // Project P + R * range * s/(1-s). The clip-space numerator is
            // linear in s. A miss must always retain the same directional
            // sky from the base pass. Screen sky would cut a dark aircraft
            // silhouette into a bright reflection when its source is hidden.
            float trace(float4 a, float4 b, out float2 hit, out float hitDepth)
            {
                float prev = 0;
                hit = 0;
                hitDepth = 0;
                // s=1 projects infinity. Even a far depth rounded down by
                // LinearEyeDepth would then look like a finite intersection.
                [loop] for (int k = 1; k < 16; k++)
                {
                    float s = k * (1.0 / 16.0);
                    float4 p = lerp(a,b,s);
                    if (p.w <= 0.001) return 0;
                    float2 uv = p.xy / p.w;
                    float edge = edgeFade(uv);
                    if (edge <= 0) return 0;
                    float rawDepth = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0));
                    #if defined(UNITY_REVERSED_Z)
                    if (rawDepth <= 0) { prev = s; continue; }
                    #else
                    if (rawDepth >= 1) { prev = s; continue; }
                    #endif
                    float z = LinearEyeDepth(rawDepth);
                    if (z < _ProjectionParams.z * 0.999 && z * (1-s) < p.w && z > a.w * 1.003)
                    {
                        // Refine the first depth crossing. Discard large depth
                        // jumps caused by a foreground silhouette over the water.
                        float lo = prev, hi = s;
                        hit = uv;
                        [unroll] for (int j=0; j<4; j++)
                        {
                            float mid = (lo + hi) * 0.5;
                            float4 q = lerp(a,b,mid);
                            float2 test = q.xy / q.w;
                            float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(test,0,0)));
                            if (depth > a.w * 1.003 && depth * (1-mid) < q.w && depth < _ProjectionParams.z * 0.999)
                            {
                                hi = mid; hit = test; z = depth;
                            }
                            else lo = mid;
                        }
                        float diff = lerp(a.w,b.w,hi) - z * (1-hi);
                        hitDepth = z;
                        float tolerance = max(0.45,0.018 * a.w + 0.004 * z);
                        return edgeFade(hit) * (1 - smoothstep(tolerance,2*tolerance,diff));
                    }
                    prev = s;
                }
                return 0;
            }

            // Avoid pulling foreground aircraft, open sky and unrelated coast
            // pixels into a rough reflection at a depth discontinuity.
            half4 reflectionTap(float2 uv, float z)
            {
                float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
                float valid = 1 - smoothstep(0.025,0.075,abs(depth-z)/max(z,1));
                return half4(tex2Dlod(_WTReflectionSource,float4(uv,0,0)).rgb,1)*valid;
            }

            half4 reflectionFrag(surface i) : SV_Target
            {
                float3 v,n,r;
                float range,state,grazing;
                float2 ripple;
                float weight=reflectionRay(i,v,range,state,n,r,grazing,ripple);
                if (weight<=0) return 0;
                float4 a = ComputeScreenPos(mul(UNITY_MATRIX_VP,float4(i.world,1)));
                float4 b = ComputeScreenPos(mul(UNITY_MATRIX_VP,float4(r * range,0)));
                float2 hit = 0;
                float z = 0;
                float surfaceHit = 0;
                half4 ray=0;
                if (_WTUseMirror > 0)
                    ray=tex2Dlod(_WTRayMirror,float4(i.pos.xy/_ScreenParams.xy,0,0));
                if (_WTSeparateSky>0) return half4(ray.rgb*weight,ray.a*weight);
                if (_Surface.y > 0 && ray.a<0.99) surfaceHit = trace(a,b,hit,z);
                float3 shaft = 0;
                if (_WWSeaLight.w > 0.001 && _SunDir.w > 0 && _SeaParams.z > 0.02)
                {
                    float2 coord = 0.5 + (i.world.xz - _WorldSpaceCameraPos.xz - _WWSeaLight.xy) * _WWSeaLight.z;
                    float4 light = tex2Dlod(_WWLightField,float4(saturate(coord),0,0));
                    float edge = smoothstep(0.001,0.11,min(min(coord.x,coord.y),min(1-coord.x,1-coord.y)));
                    float open = (1 - light.r) * (1 - light.a);
                    open *= 1 - worldSunShadow(i.world - _WorldSpaceCameraPos);
                    float strength = edge * _WWSeaLight.w * _SunDir.w * saturate(_SeaParams.z * 2.8);
                    // The sky light already accounts for cloud cover on average.
                    // Recover only the locally transmitted specular component.
                    float3 h = normalize(v + _SunDir.xyz);
                    float2 slope = h.xz - (n.xz + ripple * 0.085);
                    float variance = 0.0085 + 0.013 * state;
                    float response = exp2(-dot(slope,slope) / variance);
                    float scatter = response * (0.24 + 3.9 * response);
                    shaft = float3(1.0,0.87,0.67) * (strength * open * scatter * _SeaParams.y *
                            (1 - smoothstep(0.55,1,range/_Surface.x)) *
                            (0.24 + 0.76 * grazing) * (1 - 0.62*state));
                }
                // Do not paint over sun glints, whitecaps or lightning.
                half3 base = tex2Dlod(_WTReflectionSource,float4(a.xy/a.w,0,0)).rgb;
                // A small roughness footprint softens subpixel ripples across
                // high-contrast coastlines without using last frame's colour.
                float coverage = 0;
                half3 reflected = 0;
                if (surfaceHit > 0)
                {
                    float2 spread = float2(0.0015,0.004) * (0.8+2.6*state) * _Surface.w;
                    half4 taps = reflectionTap(hit,z) * 2 + reflectionTap(hit+spread,z) + reflectionTap(hit-spread,z);
                    spread.x = -spread.x;
                    taps += reflectionTap(hit+spread,z) + reflectionTap(hit-spread,z);
                    coverage = surfaceHit * saturate(taps.a / 4);
                    reflected = taps.rgb * coverage / max(taps.a,0.001);
                }
                reflected=ray.rgb + (1-ray.a)*reflected;
                coverage=ray.a + (1-ray.a)*coverage;
                if (_WWMirrorActive > 0 && _Surface.z > 0)
                {
                    float2 uv = float2(0.5+atan2(r.x,r.z)*0.159154943,r.y);
                    half4 cloud = tex2Dlod(_WWMirror,float4(uv,0,0));
                    reflected += cloud.rgb * (1-coverage);
                    coverage += cloud.a * (1-coverage);
                }
                float glint = smoothstep(0.44,0.92,dot(base,half3(0.25,0.65,0.10)));
                weight = saturate(weight) * (1-glint);
                return half4(reflected * ((0.82 - 0.16 * state) * weight) + shaft,weight * coverage);
            }
            ENDCG
        }

        Pass
        {
            Name "DXR_WAVES"
            Tags { "LightMode"="WTRays" }
            ZTest LEqual ZWrite On Cull Off
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex reflectionVert
            #pragma fragment rayOrigin
            sampler2D _DetailTex;
            float4 _RippleOffsets, _SeaParams, _SeaParams2;
            #include "WaveRays.cginc"

            float4 rayOrigin(surface i) : SV_Target
            {
                float3 v,n,r;
                float range,state,grazing;
                float2 ripple;
                if (reflectionRay(i,v,range,state,n,r,grazing,ripple)<=0) return 0;
                // Two 12-bit components fit exactly into a positive float integer.
                float2 q=round(saturate(0.5+0.5*r.xz/(1+r.y))*4095);
                return float4(i.world-_WorldSpaceCameraPos,1+q.x+4096*q.y);
            }
            ENDCG
        }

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
                float loss = 0.65*occ*_TerrainStrength.y/count + 0.55*shadow*_TerrainStrength.z;
                return float4(indirect,min(loss,0.78))*fade;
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
            sampler2D _DxrIndirect, _DxrSurface, _WTLiveLight, _WTLiveDepth;
            float4 _WTLiveSize;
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
                    float2 cell=input.uv*_WTLiveSize.xy;
                    float2 centre=floor(cell)+0.5;
                    float4 sum=0;
                    float count=0, shadow=0;
                    [unroll] for (int j=-1;j<=1;j++)
                    [unroll] for (int k=-1;k<=1;k++)
                    {
                        float2 at=centre+float2(k,j);
                        float2 tap=at*_WTLiveSize.zw;
                        float2 h=tex2Dlod(_WTLiveDepth,float4(tap,0,0)).rg;
                        float dz=abs(depth-h.x)/max(0.24,depth*0.022);
                        float2 offset=at-cell;
                        float w=(h.x>0 ? 1 : 0)*exp2(-dot(offset,offset)-dz*dz);
                        sum+=tex2Dlod(_WTLiveLight,float4(tap,0,0))*w;
                        shadow+=h.y*w;
                        count+=w;
                    }
                    float mixLive=smoothstep(0.04,0.60,count)*(1-smoothstep(680,950,length(p-_TerrainEye.xyz)));
                    float inv=rcp(max(0.0001,count));
                    gi=lerp(gi*confidence,sum*inv,mixLive);
                    receiver.y=lerp(receiver.y*confidence,shadow*inv,mixLive);
                    confidence=1;
                }
                float loss = 0.65*gi.a*_TerrainStrength.y + 0.55*receiver.y*_TerrainStrength.z;
                float3 bounce = gi.rgb * (0.42*_TerrainStrength.x);
                #if defined(UNITY_COLORSPACE_GAMMA)
                bounce = sqrt(max(0,bounce))*0.40;
                #endif
                return float4(bounce,min(0.78,loss)) *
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
    }
    Fallback Off
}
