Shader "SPGraphics/Structure"
{
    Properties
    {
        _MainTex("Base",2D)="white"{}
        _Color("Tint",Color)=(1,1,1,1)
        _Paving("Aggregate",2D)="gray"{}
        _Role("Surface",Float)=0
        _FinishValues("Gain, smoothness, metal",Vector)=(1,0.32,0,0)
        _DeckValues("Upper finish and stripe gain",Vector)=(1,0.32,0,1)
        _Vertices("Vertex paint",Float)=0
        _Night("Lamps",Float)=0
        _BayPower("Hangar lamps",Float)=-1
    }
    SubShader
    {
        Tags {"RenderType"="Opaque" "Queue"="Geometry"}
        CGPROGRAM
        #pragma target 3.5
        #pragma surface surf Coated vertex:prepare fullforwardshadows addshadow exclude_path:deferred exclude_path:prepass nolightmap nodynlightmap
        #include "UnityCG.cginc"
        #include "StockPaint.cginc"
        #include "StructureFinish.cginc"
        sampler2D _MainTex,_Paving;
        float4 _Color,_FinishValues,_DeckValues;
        float4 _BayStart,_BayMin,_BayMax,_BayGrid,_BayStriping,_BayOuter,_BayCentre;
        float _Role,_Vertices,_Night,_BayPower,_BayFloorBounce;
        float4 _WarmSpot,_CoolSpot;
        half3 _WarmFlux,_CoolFlux;
        // Only the hull receives these cones. Use the same vertical axes, radii,
        // power and distance fade as the two real lights that illuminate aircraft.
        half cone(float4 source,float3 p,half3 n)
        {
            float3 v=source.xyz-p;
            float d2=max(0.0001,dot(v,v));
            float3 L=v*rsqrt(d2);
            float u=d2*source.w;
            float edge=saturate(1-u);
            return saturate(dot(n,L))*smoothstep(0.4695,0.8988,L.y)*edge*edge/(1+19*u);
        }
        inline void LightingCoated_GI(SurfaceOutputStandard s,UnityGIInput data,inout UnityGI gi)
        {
            LightingStandard_GI(s,data,gi);
            if(_Role<4.5)StockSky(gi);
            // The sky probe can remain bright above a dark runway. Limit only
            // its indirect specular term, leaving sun and local highlights intact.
            half glass=step(3.5,_Role)*step(_Role,4.5);
            gi.indirect.specular=min(gi.indirect.specular,gi.indirect.diffuse*lerp(0.09,0.8,glass))
                *lerp(saturate(s.Albedo*2),half3(1,1,1),glass);
            #if defined(UNITY_PASS_FORWARDBASE)
            if(_Role>4.5 && _Role<6.5)
            {
                // Dark non-skid paint, yellow stripes and white markings share
                // a mesh. Reduce daylight bounce only on the dark upper faces.
                half paint=max(s.Albedo.r,max(s.Albedo.g,s.Albedo.b));
                half nonSkid=smoothstep(0.76,0.97,s.Normal.y)*(1-smoothstep(0.15,0.46,paint));
                gi.light.color*=lerp(1,0.20,nonSkid);
                gi.indirect.diffuse*=lerp(0.27,0.065,nonSkid);
                gi.indirect.diffuse+=4.0*(_WarmFlux*cone(_WarmSpot,data.worldPos,s.Normal)
                                         +_CoolFlux*cone(_CoolSpot,data.worldPos,s.Normal));
            }
            #endif
        }
        inline half4 LightingCoated(SurfaceOutputStandard s,float3 viewDir,UnityGI gi)
        {
            return StockPaint(s,viewDir,gi);
        }
        struct Input {float2 uv_MainTex;float3 local;float3 face;float3 dye;};
        void prepare(inout appdata_full v,out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input,o);
            float3 scale=float3(length(unity_ObjectToWorld._m00_m10_m20),length(unity_ObjectToWorld._m01_m11_m21),length(unity_ObjectToWorld._m02_m12_m22));
            o.local=v.vertex.xyz*scale;
            o.face=v.normal;
            o.dye=v.color.rgb;
            float3 axis=abs(v.normal.y)>0.77?float3(0,0,1):float3(0,1,0);
            v.tangent=float4(normalize(cross(axis,v.normal)),1);
        }
        float seamMask(float x,float width)
        {
            float f=max(fwidth(x),0.0001);
            return (1-smoothstep(width,width+f,abs(frac(x+0.5)-0.5)))*saturate(width*2.5/f);
        }
        float random2(float2 cell)
        {
            float3 s=frac(cell.xyx*float3(0.1053,0.1231,0.1327));
            s+=dot(s,s.yzx+32.33);
            return frac((s.x+s.y)*s.z);
        }
        // Hull coordinates in metres. Match the overhead rows
        // without running a light pass per luminaire across the entire ship.
        void hangar(float3 p,float3 n,float grit,inout float3 c,inout float3 emission)
        {
            float floorMask=step(0.92,n.y)*step(abs(p.y-_BayStriping.x),0.16);
            float middle=_BayStart.x+_BayGrid.x*floor(0.5*(_BayGrid.z+1));
            float edge=abs(p.x-middle);
            float aa=clamp(fwidth(p.x),0.018,0.32);
            float sides=1-smoothstep(0.07,0.07+aa,abs(edge-_BayStriping.y));
            float centreMark=1-smoothstep(0.04,0.04+aa,edge);
            float cross=seamMask((p.z+4)/16.0,0.004)*smoothstep(10.2,10.4,edge);
            float hatch=step(0.5,frac((p.z-p.x)*0.72))*(1-smoothstep(0.05,0.5,fwidth(p.z-p.x)));
            float hazard=hatch*(1-smoothstep(0.46,0.5,abs(edge-_BayStriping.z)));
            float paint=max(max(hazard,sides),centreMark*(1-smoothstep(2,2.1,abs(frac(p.z/7)*7-3.5))));
            float3 coat=lerp(float3(0.80,0.82,0.78),float3(0.96,0.56,0.064),paint);
            c=lerp(c,coat*(0.80+grit*0.27),floorMask*max(paint,cross)*saturate(0.15/aa));
            float bulkhead=saturate(-sign(p.x)*n.x)*step(_BayStriping.w,abs(p.x));
            float kick=1-smoothstep(1.4,1.45,p.y-_BayStriping.x);
            float band=1-smoothstep(0.12,0.15,abs(p.y-_BayStriping.x-2.1));
            c=lerp(c,c*float3(0.16,0.25,0.32),bulkhead*kick);
            c=lerp(c,float3(0.75,0.34,0.055),bulkhead*band);
            float2 cell=clamp(round((p.xz-_BayStart.xz)/max(_BayGrid.xy,0.001)),0,_BayGrid.zw);
            float3 lamp=_BayStart.xyz+float3(cell.x*_BayGrid.x,0,cell.y*_BayGrid.y);
            float3 l=lamp-p;
            float falloff=exp2(-dot(l.xz,l.xz)*0.042);
            float3 tone=lerp(_BayOuter.rgb,_BayCentre.rgb,1-smoothstep(3.9,7.0,edge));
            #ifndef UNITY_COLORSPACE_GAMMA
                tone=GammaToLinearSpace(tone);
            #endif
            float pool=saturate(dot(normalize(l),n))*falloff;
            float wash=(1-abs(n.y))*(0.5+0.5*falloff);
            float3 base=max(c,0.065+0.036*grit);
            emission+=_BayPower*base*(0.054+tone*(0.68*pool+0.16*wash+0.22*falloff*saturate(-n.y)));
            // Optional diffuse return on unpainted floor panels. The aircraft
            // spots exclude the hull. Other packs default to zero.
            float bounce=_BayFloorBounce;
            #ifndef UNITY_COLORSPACE_GAMMA
                bounce=GammaToLinearSpaceExact(bounce);
            #endif
            float unpainted=floorMask*(1-saturate(max(paint,cross)));
            emission+=_BayPower*bounce*unpainted*tone*(0.5+0.5*falloff)*(0.8+0.27*grit);
        }
        void surf(Input i,inout SurfaceOutputStandard o)
        {
            float3 c=tex2D(_MainTex,i.uv_MainTex).rgb*_Color.rgb;
            float3 dye=i.dye;
            #ifndef UNITY_COLORSPACE_GAMMA
                dye=GammaToLinearSpace(dye);
            #endif
            c=lerp(c,dye,_Vertices);
            float3 p=i.local,n=normalize(i.face);
            float2 uv=abs(n.y)>0.77?p.xz:float2(abs(n.x)>abs(n.z)?p.z:p.x,p.y);
            float2 a=uv*0.139;
            float bias=0.8*saturate(_Night)*step(_Role,5.5);
            float3 rock=tex2Dbias(_Paving,float4(a,0,bias)).rgb;
            float mean=max(0.015,tex2Dlod(_Paving,float4(0.5,0.5,0,12)).g);
            float g=clamp(rock.g/mean-1,-0.7,0.9);
            float2 bump=float2(tex2Dbias(_Paving,float4(a+float2(0.0015,0),0,bias)).g,
                               tex2Dbias(_Paving,float4(a+float2(0,0.0015),0,bias)).g)-rock.gg;
            float2 panel=uv/float2(5.0,4.8);
            float joint=max(seamMask(panel.x,0.002),seamMask(panel.y,0.002));
            float stain=random2(floor(panel))-0.5;
            float spec=0.32,metal=0.01;
            float3 emission=0;
            if(_Role<0.5) // slabs and shoulders
            {
                c*=clamp(_FinishValues.x+0.34*g+0.10*stain-0.35*joint,0.23,1.28);
                metal=_FinishValues.z;spec=_FinishValues.y-0.16*g-0.14*joint;
            }
            else if(_Role<1.5) // retroreflective paint, preserved markings
            {
                c*=_FinishValues.x+0.20*g;
                metal=_FinishValues.z;spec=_FinishValues.y+0.09*g;
                emission=c*0.043*_Night;
            }
            else if(_Role<2.5) // weathered concrete
            {
                c*=_FinishValues.x+0.25*g+0.15*stain-0.27*joint;
                metal=_FinishValues.z;spec=_FinishValues.y-0.13*g;
            }
            else if(_Role<3.5) // painted steel siding
            {
                float rib=sin(uv.x*25.13)*(1-smoothstep(0.05,0.25,fwidth(uv.x)));
                c*=_FinishValues.x+0.15*g+0.085*rib-0.25*joint;
                bump.x+=0.12*rib;
                metal=_FinishValues.z;spec=_FinishValues.y-0.10*g;
            }
            else if(_Role<4.5) // glazed bays
            {
                float2 cell=uv/float2(2.15,1.7);
                float pane=1-max(seamMask(cell.x,0.025),seamMask(cell.y,0.036));
                float k=random2(floor(cell));
                c*=_FinishValues.x*(0.19+0.56*pane);
                metal=_FinishValues.z;spec=_FinishValues.y;bump=0;
                emission=lerp(float3(1,0.48,0.14),float3(0.7,0.87,1),smoothstep(0.72,0.98,k))*step(0.26,k)*pane*_Night*0.59;
            }
            else if(_Role<5.5) // naval steel and non-skid deck
            {
                float deck=SPGDeck(n.y);
                float2 pad=uv/3.05;
                float hole=length(frac(pad+0.5)-0.5);
                float ring=(1-smoothstep(0.009,0.016,abs(hole-0.028)))*(1-smoothstep(0.01,0.04,fwidth(pad.x)));
                float stripe=SPGStripe(c);
                float3 finish=SPGNavalFinish(deck,stripe,_FinishValues.xyz,_DeckValues);
                c*=finish.x+lerp(g*(0.24+0.58*deck)-0.26*joint+0.12*stain,0.12*g,stripe);
                c=lerp(c,float3(0.29,0.31,0.33),deck*ring*0.55);
                spec=finish.y-g*0.12;
                metal=finish.z;
                bump*=1.55;
                if(_BayPower>=0 && all(p>_BayMin.xyz) && all(p<_BayMax.xyz))
                    hangar(p,n,g,c,emission);
            }
            else if(_Role<6.5) // cable
            {
                metal=_FinishValues.z;spec=_FinishValues.y;
                c*=_FinishValues.x+g*0.22;
            }
            else if(_Role<7.5) // stock tunnel lighting
            {
                c*=_FinishValues.x;
                emission=lerp(c,float3(0.79,0.88,1),0.4)*(0.20+_Night*1.4);
                metal=_FinishValues.z;spec=_FinishValues.y;
            }
            else if(_Role<8.5) // packed earth
            {
                float fray=tex2D(_Paving,uv*0.042).g/mean-1;
                // One UV unit spans 18 m across the strip but 600 m along it.
                // Keep the broken edge out of both starting and touchdown zones.
                float wear=clamp(0.65*g+0.55*fray,-1,1);
                float2 margin=float2(0.91,0.975)+float2(0.09,0.025)*wear-abs(i.uv_MainTex);
                clip(min(margin.x,margin.y));
                float wheel=1-smoothstep(0.035,0.14,abs(abs(i.uv_MainTex.x)-0.28));
                c*=(1-0.19*wheel)*(_FinishValues.x+0.39*g+0.20*fray);
                metal=_FinishValues.z;spec=_FinishValues.y-0.11*g;
            }
            else if(_Role<9.5) // windsock fabric
            {
                c*=_FinishValues.x+0.12*g;
                metal=_FinishValues.z;spec=_FinishValues.y;
            }
            else // ceiling raceways and twin diffusers
            {
                c*=_FinishValues.x;
                float tube=step(0.65,max(c.r,c.b));
                emission=c*_BayPower*lerp(0.15,2.0,tube);
                metal=lerp(0.48,_FinishValues.z,tube);spec=_FinishValues.y;bump=0;
            }
            o.Albedo=saturate(c);
            o.Metallic=metal;
            o.Smoothness=saturate(spec);
            o.Normal=normalize(float3(bump*1.2,1));
            o.Emission=emission;
            o.Alpha=1;
        }
        ENDCG
    }
    Fallback "Diffuse"
}
