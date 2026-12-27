Shader "SPGraphics/Airfield"
{
    Properties
    {
        _MainTex ("Original paint", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Paving ("Aggregate", 2D) = "gray" {}
        _Finish ("Surface", Float) = 0
        _Anchor ("Runway datum", Vector) = (0,0,0,0)
        _Night ("Lamp power", Float) = 0
        [HideInInspector] _SPGMap ("Local map", Vector)=(0,0,0,0)
        [HideInInspector] _SPGVisibility ("Visibility",2D)="black"{}
        _Metallic ("Metallic", Range(0,1)) = 0
        _Smoothness ("Smoothness", Range(0,1)) = 0.32
        _GlassTint ("Window tint", Vector) = (1,1,1,1)
        _RunwayWear ("Tyre marks", Vector) = (0,1,1,1)
        [HideInInspector] _RunwayBounds ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayEdge ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayTaxi ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayLanes ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayEdgeTint ("Projection", Vector) = (0,0,0,0)
        [HideInInspector] _RunwayTaxiTint ("Projection", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags {"RenderType"="Opaque" "Queue"="Geometry"}
        CGPROGRAM
        #pragma target 3.5
        #pragma surface surf AirfieldPaint vertex:orient finalcolor:ShadeLamp addshadow fullforwardshadows exclude_path:deferred exclude_path:prepass nolightmap nodynlightmap
        #include "UnityCG.cginc"
        #include "StockPaint.cginc"
        sampler2D _MainTex, _Paving;
        #include "Runway.cginc"
        float4 _Anchor, _Color, _GlassTint, _RunwayWear;
        float _Smoothness;
        float _Finish, _Night, _Metallic;
        inline void LightingAirfieldPaint_GI(SurfaceOutputStandard s,UnityGIInput data,inout UnityGI gi)
        {
            LightingStandard_GI(s,data,gi);
            if(_Finish<1.5)StockSky(gi);
            if(_Finish<1.5)gi.indirect.specular=min(gi.indirect.specular,gi.indirect.diffuse*0.12);
        }
        inline half4 LightingAirfieldPaint(SurfaceOutputStandard s,float3 viewDir,UnityGI gi)
        {
            return StockPaint(s,viewDir,gi);
        }
        struct Input
        {
            float2 uv_MainTex;
            float3 p;
            float3 face;
            float3 paint;
            float3 worldPos;
        };
        #include "Flood.cginc"
        void orient(inout appdata_full v, out Input i)
        {
            UNITY_INITIALIZE_OUTPUT(Input,i);
            i.face=UnityObjectToWorldNormal(v.normal);
            i.p=mul(unity_ObjectToWorld,v.vertex).xyz-_Anchor.xyz;
            i.paint=v.color.rgb;
            // Some stock submeshes do not have tangents. Use a stable basis
            // along the siding and the major axis of each concrete slab.
            float3 axis=abs(v.normal.y)>0.8 ? float3(0,0,1) : float3(0,1,0);
            v.tangent=float4(normalize(cross(axis,v.normal)),1);
        }
        float seam(float coord,float halfWidth)
        {
            float width=max(fwidth(coord)*0.65,0.0001);
            return (1-smoothstep(halfWidth,halfWidth+width,abs(frac(coord+0.5)-0.5)))*
                saturate(halfWidth*3/width);
        }
        float hash21(float2 p)
        {
            float3 v=frac(p.xyx*float3(0.1031,0.1030,0.0973));
            v+=dot(v,v.yzx+33.33);
            return frac((v.x+v.y)*v.z);
        }
        void surf(Input i,inout SurfaceOutputStandard o)
        {
            float3 p=i.p;
            float3 n=normalize(i.face);
            float3 base=tex2D(_MainTex,i.uv_MainTex).rgb*_Color.rgb;
            float2 u=p.xz;
            float3 paint=i.paint;
            #ifndef UNITY_COLORSPACE_GAMMA
                paint=GammaToLinearSpace(paint);
            #endif
            float3 light=0;
            float metal=_Metallic;
            float gloss=0.25;
            float3 normal=float3(0,0,1);
            if(_Finish<0.5)
            {
                // Suppress subpixel aggregate glints under night floodlights.
                // Keep the broad stains, expansion joints and paint intact.
                float bias=0.8*saturate(_Night);
                float3 grit=tex2Dbias(_Paving,float4(u*0.136,0,bias)).rgb;
                float dust=tex2D(_Paving,float2(dot(u,float2(0.021,-0.014)),dot(u,float2(0.014,0.021)))).g;
                float2 slab=u/float2(5.6,6.4);
                float joint=max(seam(slab.x,0.0023),seam(slab.y,0.002));
                float variance=hash21(floor(slab))-0.5;
                float runway=SPGRunwayMask(u);
                float rollout=(abs(u.y-_RunwayWear.x)-_RunwayWear.y)/max(0.001,_RunwayWear.z);
                float touchdown=exp2(-rollout*rollout);
                float lateral=(abs(u.x)-_RunwayWear.w)/2.8;
                float wheel=exp2(-lateral*lateral);
                float rubber=runway*touchdown*wheel*saturate(grit.r*2+dust);
                float mean=max(0.015,tex2Dlod(_Paving,float4(0.5,0.5,0,12)).g);
                float aggregate=clamp(0.55+0.36*grit.g/mean+0.09*dust/mean,0.48,1.58);
                float3 concrete=base*(_RunwayLanes.w*aggregate);
                concrete*=1+variance*0.108-joint*0.50;
                float3 asphalt=base*aggregate*(1-0.53*rubber);
                base=lerp(concrete,asphalt,runway);
                gloss=clamp(_Smoothness+(dust-grit.g)*0.36+rubber*0.18-joint*0.13,0.12,0.64);
                float2 h=float2(tex2Dbias(_Paving,float4(u*0.136+float2(0.0015,0),0,bias)).g,
                                tex2Dbias(_Paving,float4(u*0.136+float2(0,0.0015),0,bias)).g);
                normal=normalize(float3((h-grit.gg)*0.9,1));
                light=_Night*SPGRunwaySpill(u);
            }
            else if(_Finish<1.5)
            {
                // Ribbed, powder-coated metal. Roof, trim and walls keep
                // their respective vertex colours.
                float roof=smoothstep(0.7,0.88,abs(n.y));
                float vertical=abs(n.x)>abs(n.z)?p.z:p.x;
                float rib=lerp(vertical,p.z,roof)/0.34;
                float rows=lerp(p.y,p.x,roof)/2.8;
                float width=max(fwidth(rib),0.001);
                float cover=1-smoothstep(0.15,0.65,width);
                float phase=6.2831853*rib;
                float relief=sin(phase)*cover;
                float panel=max(seam(rib/5,0.005),seam(rows,0.004));
                float stud=seam(rib,0.058)*seam(rows-0.036,0.008);
                float grime=tex2D(_Paving,float2(vertical/8,rows/7)).r;
                float skirt=(1-smoothstep(0.5,2.5,p.y))*(1-roof);
                base=paint*(0.86+0.43*grime)*(1-0.09*relief-0.31*panel-0.36*skirt)+0.16*stud;
                normal=normalize(float3(0.235*relief,0,1));
                metal=saturate(_Metallic+stud*0.46+roof*0.12);
                gloss=saturate(_Smoothness-0.05+0.14*grime+0.06*roof-0.2*skirt);
            }
            else
            {
                // Terminal windows, broken into warm and dark bays.
                float2 panes=float2(abs(n.x)>abs(n.z)?p.z:p.x,p.y)/float2(2.8,2.35);
                float frame=max(seam(panes.x,0.025),seam(panes.y,0.035));
                float occupied=step(0.24,hash21(floor(panes)));
                base=_GlassTint.rgb*(1-0.65*frame);
                gloss=_Smoothness;
                light=_Night*(1-frame)*float3(1,0.63,0.29)*occupied*0.75;
            }
            o.Albedo=saturate(base);
            o.Metallic=metal;
            o.Smoothness=gloss;
            o.Normal=normal;
            o.Emission=light;
            o.Alpha=1;
        }
        ENDCG
    }
    FallBack "Diffuse"
}
