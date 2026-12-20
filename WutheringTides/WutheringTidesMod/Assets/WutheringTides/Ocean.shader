Shader "Hidden/WutheringTides/Ocean"
{
    Properties
    {
        _DetailTex ("Ocean Detail (RG=Normal B=Foam A=Streaks)", 2D) = "bump" {}
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry+5" "IgnoreProjector"="True" }

        CGINCLUDE
        #include "UnityCG.cginc"

        // Up to 8 Gerstner gravity waves packed as:
        // _WaveA[i] = (dirX, dirZ, amplitude, steepness)
        // _WaveB[i] = (waveNumber, localPhase, wavelength, speed)
        float4 _WaveA[8];
        float4 _WaveB[8];
        int _WaveCount;

        // Mesh expansion & LOD controls:
        // _MeshParams = (horizonRadiusM, altScale, gridStep, maxWaveAmp)
        float4 _MeshParams;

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

            // Floating-origin-safe detail scroll offsets:
            // _RippleOffsets = (nearU, nearV, farU, farV)
            // _FoamOffsets   = (foamU, foamV, windToX, windToZ)
            float4 _RainFrame;
            float4 _RippleOffsets;
            float4 _FoamOffsets;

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
                float2 uvNear = baseXZ * (1.0 / 26.0) + _RippleOffsets.xy;
                half4 dNear = tex2D(_DetailTex, uvNear);
                float2 nNear = dNear.rg * 2.0 - 1.0;

                float2 rotXZ = float2(baseXZ.x * 0.80 - baseXZ.y * 0.60, baseXZ.x * 0.60 + baseXZ.y * 0.80);
                float2 uvFar = rotXZ * (1.0 / 112.0) + _RippleOffsets.zw;
                half4 dFar = tex2D(_DetailTex, uvFar);
                float2 nFar = dFar.rg * 2.0 - 1.0;

                float farMix = smoothstep(140.0, 2200.0, dist);
                float2 nDetail = lerp(nNear * 0.72 + nFar * 0.44, nFar * 0.78, farMix);
                half foamTex = saturate(dNear.b * 0.62 + dFar.b * 0.56);
                half streakTex = dNear.a;

                if (qualityMode > 0.5 && dist > 600.0)
                {
                    // Macro swell shimmer keeps high-altitude views (2-10 km) rich instead of flat plastic
                    float2 uvMacro = float2(baseXZ.x * -0.52 + baseXZ.y * 0.85, baseXZ.x * 0.85 + baseXZ.y * 0.52) * (1.0 / 420.0) + _RippleOffsets.zw * 0.5;
                    float2 nMacro = tex2D(_DetailTex, uvMacro).rg * 2.0 - 1.0;
                    float macroMix = smoothstep(800.0, 5500.0, dist);
                    nDetail = lerp(nDetail, nFar * 0.42 + nMacro * 0.76, macroMix);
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
                float rippleFade = lerp(1.0, 0.32, smoothstep(500.0, 14000.0, dist)) * (1.0 - smoothstep(18000.0, 55000.0, dist));
                float rippleAmp = lerp(0.13, 0.42, seaNorm) * rippleFade;

                float3 geomN = normalize(i.waveNormal);
                bool underWave = dot(geomN, V) < -0.02;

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
                waterCol += specCol;
                waterCol += splash * (0.24 * _HorizonColor.rgb + 0.16 * lightningFlash);

                // ---- Breaking Whitecaps & Wispy Lacy Foam Trails ----
                if (foamStrength > 0.005)
                {
                    float foamDistFade = 1.0 - smoothstep(1800.0, 14000.0, dist);
                    float2 fUv = baseXZ * (1.0 / 22.0) + _FoamOffsets.xy;
                    half foamPattern = tex2D(_DetailTex, fUv).b;
                    half lacy = saturate(foamPattern * 0.68 + foamTex * 0.46);
                    half fineLace = smoothstep(0.24, 0.72, lacy);

                    // Dramatic breaking whitecaps anchored to compressed steep crests & rolling faces
                    float slope = saturate((1.0 - geomN.y) * 5.6);
                    float crestTrigger = saturate((i.waveData.z + 0.02) * 3.8 + slope * 0.85 + crestTop * 0.86);
                    float capSignal = crestTrigger * (0.36 + 1.04 * lacy) * (0.72 + 0.54 * foamStrength);
                    float whitecap = smoothstep(0.32, 0.68, capSignal) * (0.42 + 0.58 * fineLace);

                    // Subtle broken lacy spindrift trails only in Gale / Tempest (never zebra bars)
                    float streaks = 0.0;
                    if (qualityMode > 0.5 && seaNorm > 0.52)
                    {
                        float2 wDir = _FoamOffsets.zw;
                        float2 wPerp = float2(-wDir.y, wDir.x);
                        float along = dot(baseXZ, wDir);
                        float across = dot(baseXZ, wPerp);
                        // Warp perpendicular coordinate by swell height so trails meander organically
                        float2 sUv = float2((across + i.waveData.w * 2.4) * 0.045, along * 0.011) + float2(0.0, _FoamOffsets.x * 0.35);
                        half sNoise = tex2D(_DetailTex, sUv).a;
                        float windMask = smoothstep(0.52, 0.88, seaNorm);
                        streaks = smoothstep(0.64, 0.88, sNoise * (0.55 + 0.55 * streakTex)) * fineLace * windMask * 0.32;
                    }

                    half foamMask = saturate((whitecap + streaks) * saturate(foamStrength * 0.96)) * foamDistFade;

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
    }
    Fallback Off
}
