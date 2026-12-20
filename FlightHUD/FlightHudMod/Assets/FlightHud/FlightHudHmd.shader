// FlightHUD VR headset overlay. Looks like UI/Default (vertex colour x texture, alpha-only font atlas
// through _TextureSampleAdd), always drawn on top, and never clipped by the camera's near/far planes:
// the HUD plane sits at its real distance (20 m by default) so both eyes converge there, even in the
// game's cockpit camera whose far plane shrinks to 0.4 m near the ground.
Shader "Hidden/FlightHUD/HmdOverlay"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile _ STEREO_INSTANCING_ON
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _MainTex_TexelSize;
            fixed4 _TextureSampleAdd;

            v2f vert(appdata_t v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = UnityObjectToClipPos(v.vertex);
                // Depth is neither tested nor written. Halfway between the clip planes is inside the depth range
                // on every API (D3D/Metal/Vulkan 0..w, reversed or not; OpenGL -w..w); x and y keep the true
                // per-eye projection of the far plane.
                o.vertex.z = o.vertex.w * 0.5;
                o.texcoord = TRANSFORM_TEX(v.texcoord, _MainTex);
                o.color = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.texcoord;
                float2 dx = ddx(uv), dy = ddy(uv);
                if (uv.x <= -64.0)
                {
                    // Vector coverage in actual eye pixels, independent of HUD
                    // projection resolution. Preserve a solid core on thin ticks.
                    float pixel = max(0.001, length(float2(dx.y, dy.y)));
                    float radius = max(-64.0 - uv.x, 0.62 * pixel);
                    float coverage = saturate(0.5 + (radius - abs(uv.y)) / pixel);
                    return fixed4(i.color.rgb, i.color.a * coverage);
                }
                if (_TextureSampleAdd.r > 0.5)
                {
                    // Sample the alpha-only font atlas over the eye pixel footprint.
                    // Keep neighbouring glyphs out when the HUD is very small.
                    float2 limit = _MainTex_TexelSize.xy * 0.75;
                    float2 a = clamp((dx + dy) * 0.21, -limit, limit);
                    float2 b = clamp((dx - dy) * 0.21, -limit, limit);
                    half alpha = 0.25 * (tex2Dgrad(_MainTex, uv + a, dx, dy).a +
                                         tex2Dgrad(_MainTex, uv - a, dx, dy).a +
                                         tex2Dgrad(_MainTex, uv + b, dx, dy).a +
                                         tex2Dgrad(_MainTex, uv - b, dx, dy).a);
                    return fixed4(i.color.rgb, i.color.a * saturate(1.22 * alpha - 0.055));
                }
                return tex2Dgrad(_MainTex, uv, dx, dy) * i.color;
            }
            ENDCG
        }
    }
}
