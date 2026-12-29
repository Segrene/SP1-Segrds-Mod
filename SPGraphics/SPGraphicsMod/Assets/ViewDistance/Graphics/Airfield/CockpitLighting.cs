using System;
using System.Collections.Generic;
using System.Reflection;
using SgModUi;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

// The stock cockpit seat can be a Cockpit block or a part camera. Never
// attach to chase, reflection, minimap or photo cameras.
internal sealed class CockpitLighting
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    const CameraEvent Stage=CameraEvent.AfterForwardAlpha;
    static readonly int Source=Shader.PropertyToID("_SPGSeatSource"), Seeds=Shader.PropertyToID("_SPGSeeds"),
        Soft=Shader.PropertyToID("_SPGSoft"), Span=Shader.PropertyToID("_SPGSpan"),
        Atlas=Shader.PropertyToID("_SPGAtlas"), Params=Shader.PropertyToID("_SPGOptics"),
        Seat=Shader.PropertyToID("_SPGSeat"), Sources=Shader.PropertyToID("_SPGSources"), Flux=Shader.PropertyToID("_SPGFlux");
    struct Window {public Renderer r;public int index;}
    readonly List<Window> panes=new List<Window>();
    readonly List<Renderer> dials=new List<Renderer>(),texts=new List<Renderer>(),bulbs=new List<Renderer>();
    readonly Vector4[] positions=new Vector4[12],colours=new Vector4[12];
    readonly Plane[] frustum=new Plane[6];
    PropertyInfo manager,controller;
    FieldInfo plane;
    MethodInfo seat;
    Type labelType;
    Transform root;
    AirframeFinish airframe;
    Airfield airport;
    readonly Vector4[] underbody=new Vector4[6],shellPlanes=new Vector4[6];
    readonly Vector4[] shellCentres=new Vector4[6],shellExtents=new Vector4[6];
    readonly RaycastHit[] shellHits=new RaycastHit[32];
    SPGraphics.Options cfg;
    SPGraphics graphics;
    SPGContentPack.AircraftProfile profile;
    Camera world,near;
    ReflectionProbe[] probes;
    Material glass;
    readonly CameraDepthRequest worldDepth=new CameraDepthRequest(), nearDepth=new CameraDepthRequest();
    CommandBuffer mainPass,nearPass;
    LightingSun sky;
    bool failed;
    int count,lit;
    internal bool Active {get{return mainPass!=null;}}
    internal string Status {get{return "active="+Active+" glass="+panes.Count+" dials="+dials.Count+" ft="+texts.Count+
        " spill="+lit+" probe="+(glass && glass.GetTexture("_Environment")!=null);}}

    internal void ResetFailure(){failed=false;}

    internal void Update(SPGraphics host,Camera cam,SPGraphics.Options options,LightingSun sun)
    {
        if(failed)return;
        try
        {
            bool shield=options.panelShield && options.aircraftPbr && options.runwayShadows && host.airport.NearLights>0;
            if(host.Content?.aircraft==null || !host.airframe.Root || !host.cockpitShader || !host.cockpitShader.isSupported ||
                (!options.cockpitGlass && !options.instruments && !options.labelGlow && !shield))
            {Release();return;}
            if(manager==null)
            {
                var t=GameUi.FindType("Assets.Scripts.Levels.Camera.CameraManagerScript");
                manager=t.GetProperty("Instance",Flags);
                controller=t.GetProperty("Controller",Flags);
                plane=t.GetField("_planeCamera",Flags);
                seat=t.GetMethod("GetCurrentCockpitCamera",Flags);
                labelType=GameUi.FindType("Assets.Scripts.Parts.Modifiers.LabelScript");
            }
            var mgr=manager.GetValue(null,null) as Object;
            object current=mgr?controller.GetValue(mgr,null):null;
            if(current==null || current!=seat.Invoke(mgr,null)){Release();return;}
            Camera close=plane?.GetValue(mgr) as Camera;
            if(close==cam || !close || !close.isActiveAndEnabled || close.stereoEnabled)close=null;
            if(root!=host.airframe.Root || world!=cam || near!=close)
            {
                Release();
                world=cam;near=close;airframe=host.airframe;root=airframe.Root;airport=host.airport;
                glass=new Material(host.cockpitShader){hideFlags=HideFlags.HideAndDontSave};
                profile=host.Content.aircraft;
                Bind();
                mainPass=new CommandBuffer{name="SPGraphics / Cockpit"};
                world.AddCommandBuffer(Stage,mainPass);
                if(near)
                {
                    nearPass=new CommandBuffer{name="SPGraphics / Near cockpit"};
                    near.AddCommandBuffer(Stage,nearPass);
                }
                Camera.onPreCull+=Prepare;
            }
            cfg=options;sky=sun;graphics=host;
            RequestGlowDepth();
        }
        catch(Exception e){Disable(e);}
    }

    void RequestGlowDepth()
    {
        // CameraDepthTexture must be generated independently for each
        // projection. A near-layer dial cannot use the world's depth.
        bool emit=cfg.cabinPower>0 && ((cfg.instruments && dials.Count>0) || (cfg.labelGlow && texts.Count>0));
        var mode=emit ? DepthTextureMode.Depth : DepthTextureMode.None;
        worldDepth.Require(world,mode);
        nearDepth.Require(near,mode);
    }

    void Bind()
    {
        foreach(var r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            string name=r.name;
            if(Array.IndexOf(profile.dials,name)>=0)dials.Add(r);
            if(name==profile.bulb && r.sharedMaterial && r.sharedMaterial.shader && r.sharedMaterial.shader.name==profile.bulbShader)bulbs.Add(r);
            if(name.IndexOf(profile.canopy,StringComparison.OrdinalIgnoreCase)<0)continue;
            var list=r.sharedMaterials;
            for(int i=0;i<list.Length;i++)
                if(list[i] && list[i].shader && list[i].shader.name==profile.glassShader)
                    panes.Add(new Window{r=r,index=i});
        }
        if(labelType!=null)
        {
            var data=labelType.GetProperty("Data",Flags);
            var design=data?.PropertyType.GetProperty("DesignText",Flags);
            foreach(var script in root.GetComponentsInChildren(labelType,true))
            {
                var raw=data?.GetValue(script,null);
                var text=raw==null?null:design?.GetValue(raw,null) as string;
                if(string.IsNullOrEmpty(text) || !text.Contains("{") || !text.Contains("}"))continue;
                var r=script.GetComponent<MeshRenderer>();
                if(r)texts.Add(r);
            }
        }
        probes=root.root.GetComponentsInChildren<ReflectionProbe>(true);
    }

    static bool Visible(Renderer r)
    {
        return r && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy;
    }
    void Add(Vector3 p,float range,Color rgb,float strength)
    {
        if(count>=positions.Length)return;
        positions[count]=new Vector4(p.x,p.y,p.z,range);
        colours[count]=(Vector4)(rgb*strength);
        count++;
    }

    // Cast from the lamp so that a seat inside the aircraft collider
    // still finds the outside of the hull. Ignore other vehicles, ground
    // and triggers. A light in unobstructed view needs no bias correction.
    bool ShellBetween(Vector3 lamp,Vector3 eye,int index)
    {
        var delta=eye-lamp;
        float length=delta.magnitude;
        int hits=Physics.RaycastNonAlloc(lamp,delta/length,shellHits,length,
            Physics.AllLayers,QueryTriggerInteraction.Ignore);
        float first=length;
        for(int i=0;i<hits;i++)
        {
            var hit=shellHits[i];
            if(hit.distance>=first || !hit.collider.transform.IsChildOf(root))continue;
            var n=hit.normal;
            float inset=Vector3.Dot(n,hit.point-eye);
            if(inset<=0)continue;
            var bounds=hit.collider.bounds;
            shellCentres[index]=bounds.center-eye;
            shellExtents[index]=bounds.extents;
            shellPlanes[index]=new Vector4(n.x,n.y,n.z,inset);
            first=hit.distance;
        }
        return first<length;
    }

    void Illuminate(Camera cam)
    {
        var eye=cam.transform.position;
        var amount=cfg.cabinPower*.01f;
        // The dominant light points to the moon on clear nights.
        float sunUp=Mathf.Min(Mathf.InverseLerp(0.1f,0.95f,sky.Daylight),
            Mathf.InverseLerp(-0.09f,0.21f,sky.SunDirection.y));
        float night=1-Mathf.SmoothStep(0,1,sunUp);
        count=lit=0;
        if(cfg.instruments && amount>0)
        {
            foreach(var r in bulbs)
            {
                if(!Visible(r) || !r.sharedMaterial || !r.sharedMaterial.HasProperty("_Color"))continue;
                var p=r.bounds.center;
                if((p-eye).sqrMagnitude>1.7f*1.7f || count>=8)continue;
                var c=r.sharedMaterial.color;
                Add(p,Mathf.Clamp(r.bounds.size.magnitude*5f,0.068f,0.18f),c.linear,amount*Mathf.Lerp(profile.bulbDay,profile.bulbNight,night));
                lit++;
            }
            // Group instruments into a few broad, dim sources. Layout follows the
            // actual instruments, including non-standard and animated panels.
            Vector3 left=Vector3.zero,right=Vector3.zero;
            int a=0,b=0;
            foreach(var r in dials)
            {
                if(!Visible(r))continue;
                var p=r.bounds.center;
                if((p-eye).sqrMagnitude>4)continue;
                if(Vector3.Dot(cam.transform.right,p-eye)<0){left+=p;a++;}else{right+=p;b++;}
            }
            var tint=SPGContentPack.Tint(profile.dialColor);
            float strength=amount*Mathf.Lerp(profile.dialDay,profile.dialNight,night);
            if(a>0)Add(Vector3.Lerp(left/a,eye,0.14f),profile.dialRange,tint,strength);
            if(b>0)Add(Vector3.Lerp(right/b,eye,0.14f),profile.dialRange,tint,strength);
        }
        var seatData=new Vector4(eye.x,eye.y,eye.z,count);
        int below=0;
        if(cfg.panelShield && cfg.runwayShadows)
        foreach(var l in airport.RunwayPool)
        {
            // The pool retires its cubemap before the last light fades.
            // The cockpit still needs the shell while the bulb is on.
            if(!l || !l.enabled)continue;
            var p=l.transform.position;
            float shield=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.02f,0.20f,eye.y-p.y));
            if(shield<=0 || !ShellBetween(p,eye,below))continue;
            underbody[below++]=new Vector4(p.x,p.y,p.z,shield);
            if(below==underbody.Length)break;
        }
        foreach(var m in airframe.Paints)if(m)
        {
            SetEmitters(m,seatData);
            m.SetFloat("_SPGUnderCount",below);
            if(below>0)
            {
                m.SetVectorArray("_SPGUnder",underbody);
                m.SetVectorArray("_SPGShell",shellPlanes);
                m.SetVectorArray("_SPGShellCentre",shellCentres);
                m.SetVectorArray("_SPGShellExtent",shellExtents);
            }
        }
        SetEmitters(glass,seatData);
        Texture cube=null;
        float best=float.MaxValue,weight=0;
        foreach(var p in probes)
        {
            if(!p || !p.isActiveAndEnabled || !p.texture || p.texture.dimension!=TextureDimension.Cube)continue;
            float d=(p.transform.position-eye).sqrMagnitude;
            if(d<best){best=d;cube=p.texture;weight=p.intensity;}
        }
        glass.SetTexture("_Environment",cube);
        glass.SetVector(Params,new Vector4(amount,night,cube?Mathf.Clamp(weight,0,2):0,0));
        var s=sky.SunDirection;
        glass.SetVector("_Solar",new Vector4(s.x,s.y,s.z,sky.SunVisibility*Mathf.Clamp01(sky.Daylight)*Mathf.Clamp01(s.y*8)));
    }
    void SetEmitters(Material m,Vector4 seatData)
    {
        m.SetVector(Seat,seatData);
        if(count==0)return;
        m.SetVectorArray(Sources,positions);
        m.SetVectorArray(Flux,colours);
    }

    bool Within(Renderer r,Camera cam)
    {
        if(!Visible(r) || (cam.cullingMask&(1<<r.gameObject.layer))==0)return false;
        var b=r.bounds;
        return b.SqrDistance(cam.transform.position)<9 && GeometryUtility.TestPlanesAABB(frustum,b);
    }
    void Prepare(Camera cam)
    {
        if(cam!=world && cam!=near)return;
        try
        {
            var cb=cam==world?mainPass:nearPass;
            cb.Clear();
            if(!root)return;
            if(cam==world)Illuminate(cam);
            GeometryUtility.CalculateFrustumPlanes(cam,frustum);
            bool emit=false;
            if(cfg.cabinPower>0)
            {
                if(cfg.instruments)foreach(var r in dials)if(Within(r,cam)){emit=true;break;}
                if(!emit && cfg.labelGlow)foreach(var r in texts)if(Within(r,cam)){emit=true;break;}
            }
            if(emit)
            {
                // Extract only the live instrument meshes and dynamic glyphs.
                // Preserve the game's text animation, clipping, tint and formatting.
                cb.GetTemporaryRT(Source,-2,-2,0,FilterMode.Bilinear,RenderTextureFormat.ARGBHalf);
                cb.GetTemporaryRT(Seeds,-2,-2,0,FilterMode.Bilinear,RenderTextureFormat.ARGBHalf);
                cb.GetTemporaryRT(Soft,-4,-4,0,FilterMode.Bilinear,RenderTextureFormat.ARGBHalf);
                cb.Blit(BuiltinRenderTextureType.CameraTarget,Source);
                cb.SetRenderTarget(Seeds);
                cb.ClearRenderTarget(false,true,Color.clear);
                cb.SetGlobalFloat("_SPGSeatDepth",(cam.depthTextureMode & DepthTextureMode.Depth)!=0?1:0);
                if(cfg.instruments)foreach(var r in dials)if(Within(r,cam))cb.DrawRenderer(r,glass,0,0);
                if(cfg.labelGlow)foreach(var r in texts)
                {
                    if(!Within(r,cam) || !r.sharedMaterial || !r.sharedMaterial.mainTexture)continue;
                    cb.SetGlobalTexture(Atlas,r.sharedMaterial.mainTexture);
                    cb.DrawRenderer(r,glass,0,1);
                }
                cb.ReleaseTemporaryRT(Source);
                cb.SetGlobalVector(Span,new Vector4(1,0,0,0));
                cb.Blit(Seeds,Soft,glass,2);
                cb.SetGlobalVector(Span,new Vector4(0,0.5f,0,0));
                cb.Blit(Soft,BuiltinRenderTextureType.CameraTarget,glass,3);
                cb.ReleaseTemporaryRT(Soft);
                cb.ReleaseTemporaryRT(Seeds);
            }
            if(cfg.cockpitGlass)
                foreach(var p in panes)
                    if(Within(p.r,cam) && !graphics.UsesGlass(cam,p.r))cb.DrawRenderer(p.r,glass,p.index,4);
        }
        catch(Exception e){Disable(e);}
    }
    void Disable(Exception e)
    {
        failed=true;
        Release();
        Debug.LogWarning("[ViewDistance] Cockpit lighting disabled: "+e);
    }
    internal void Release()
    {
        if(!root && !glass && mainPass==null)return;
        Camera.onPreCull-=Prepare;
        worldDepth.Release();nearDepth.Release();
        if(mainPass!=null){if(world)world.RemoveCommandBuffer(Stage,mainPass);mainPass.Release();mainPass=null;}
        if(nearPass!=null){if(near)near.RemoveCommandBuffer(Stage,nearPass);nearPass.Release();nearPass=null;}
        if(airframe!=null)foreach(var m in airframe.Paints)if(m){m.SetVector(Seat,Vector4.zero);m.SetFloat("_SPGUnderCount",0);}
        if(glass)Object.Destroy(glass);
        panes.Clear();texts.Clear();bulbs.Clear();dials.Clear();
        root=null;world=near=null;probes=null;glass=null;airframe=null;profile=null;airport=null;
        graphics=null;
        lit=count=0;
    }
}
