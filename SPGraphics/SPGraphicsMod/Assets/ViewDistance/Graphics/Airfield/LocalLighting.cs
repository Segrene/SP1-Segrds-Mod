using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Object=UnityEngine.Object;

internal sealed partial class DxrTerrain
{
    internal Airfield airfield;
    partial void TraceLocal(Camera cam,Vector3 localCentre)
    {
        if(airfield!=null)airfield.Trace(cam,localCentre,sceneGeometry.scene);
    }
}

internal sealed partial class Airfield
{
    SPGraphics.Options settings;
    LightingProfile lightingProfile;
    DxrTerrain terrain;
    AirframeFinish frame;
    Transform focus;
    bool builtCross,failedRays;
    RayTracingShader rayGen;
    RenderTexture visibility;
    readonly Light[] selected=new Light[4];
    readonly float[] scores=new float[4];
    readonly Light[] nearLights=new Light[6];
    internal Light[] RunwayPool {get{return nearLights;}}
    readonly Vector4[] pos=new Vector4[4],cones=new Vector4[4],tints=new Vector4[4];
    static readonly string[] origins={"_P0","_P1","_P2","_P3"},dirs={"_D0","_D1","_D2","_D3"};
    static readonly int Map=Shader.PropertyToID("_SPGMap");
    internal int RayLamps {get;private set;}
    internal int NearLights {get;private set;}
    internal int RasterLamps {get;private set;}
    internal int RaySize {get;private set;}
    internal void SetLighting(SPGraphics host,SPGraphics.Options options,Transform aircraft,DxrTerrain dxr,LightingProfile profile)
    {
        settings=options;
        lightingProfile=profile;
        terrain=dxr;
        frame=host.airframe;
        focus=aircraft;
        rayGen=host.lampRays;
    }

    void Pool(int slot,Vector3 p,Vector3 reference,Color tint,float range,float intensity)
    {
        Light l=nearLights[slot];
        float r=(p-reference).magnitude;
        float fade=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.78f*range,1.36f*range,r));
        // Drop the outgoing light before
        // the pool selects the next pair, even when the eye stays very close.
        if(slot>=4)fade*=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(layout.threshold.step*0.633f,layout.threshold.step,Mathf.Abs(p.x-reference.x)));
        if(fade<=0 || range<1){if(l)l.enabled=false;return;}
        if(!l)
        {
            var go=new GameObject("SPG runway spill"){hideFlags=HideFlags.DontSave};
            go.transform.SetParent(root.transform,false);
            nearLights[slot]=l=go.AddComponent<Light>();
            l.type=LightType.Point;
            l.renderMode=LightRenderMode.ForcePixel;
            l.shadows=LightShadows.None;
        }
        l.transform.localPosition=p;
        // Shadow only the nearby pool. Keep full coverage while the light is
        // strong, taper the last part and retire the cubemap at the boundary.
        float shadowRange=range*1.23f;
        float occlusion=settings.runwayShadows?
            1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.8f*shadowRange,shadowRange,r)):0;
        var shadows=occlusion>0.001f?LightShadows.Soft:LightShadows.None;
        if(l.shadows!=shadows)
        {
            l.shadows=shadows;
            l.shadowResolution=LightShadowResolution.Medium;
            l.shadowNearPlane=0.12f;l.shadowBias=0.025f;l.shadowNormalBias=0.15f;
        }
        l.shadowStrength=occlusion;
        l.color=tint;l.range=range;l.intensity=Power*intensity*fade;l.enabled=true;
        NearLights++;
    }

    void Runway(Vector3 local)
    {
        NearLights=0;
        var bounds=layout.pool;
        if(!settings.runwayLights || Power<0.003f || Mathf.Abs(local.x)>bounds.x ||
            Mathf.Abs(local.y)>bounds.y || local.z<bounds.z || local.z>bounds.w)
        {
            foreach(var l in nearLights)if(l)l.enabled=false;
            return;
        }
        Row(layout.center,local,0);
        Row(layout.side,local,2);
        Row(layout.threshold,local,4);
    }
    void Row(SPGContentPack.Row row,Vector3 local,int slot)
    {
        bool transverse=slot==4;
        int first=Mathf.FloorToInt(((transverse?local.x:local.z)-row.start)/row.step);
        for(int j=0;j<2;j++)
        {
            int i=first+j;
            float at=row.start+i*row.step;
            var p=transverse ? new Vector3(at,row.y,local.z<row.x?row.near:row.far) :
                new Vector3(slot==2?Mathf.Sign(local.x)*row.x:row.x,row.y,at);
            Pool(slot+j,p,local,row.At(i),i>=0 && i<row.count?row.range:0.01f,row.power);
        }
    }

    bool Hardware
    {
        // The linked water profile can override all three GI controls. Wait
        // for a successful live frame and a receiver before tracing.
        get {return !failedRays && rayGen &&
            (patches.Count>0 || (frame!=null && frame.Paints.Count>0)) &&
            terrain.Active && terrain.LiveActive &&
            lightingProfile.RayQuality>0 && lightingProfile.LiveGI && lightingProfile.PreferDXR;}
    }

    void UpdateLighting(Camera camera)
    {
        RayLamps=RasterLamps=0;
        var origin=focus?focus.position:camera.transform.position;
        Array.Clear(scores,0,4);
        Array.Clear(selected,0,4);
        if(settings.lampShadows && (camera.transform.position-origin).sqrMagnitude<250*250)
        foreach(var l in lights)
        {
            if(!l || !l.enabled || l.cullingMask==0)continue;
            var v=origin-l.transform.position;
            float distance=v.magnitude;
            if(distance>=l.range)continue;
            float cone=Mathf.Cos(l.spotAngle*Mathf.Deg2Rad*0.5f);
            float aim=Vector3.Dot(l.transform.forward,v/Mathf.Max(distance,0.1f));
            float score=l.intensity*Mathf.InverseLerp(cone-0.24f,1,aim)/(1+distance*distance);
            for(int i=0;i<4;i++)if(score>scores[i])
            {
                for(int j=3;j>i;j--){selected[j]=selected[j-1];scores[j]=scores[j-1];}
                selected[i]=l;scores[i]=score;break;
            }
        }
        bool trace=Hardware;
        foreach(var l in lights)
        {
            if(!l)continue;
            // The three main lights also reach stock materials and buildings
            // which have no shader binding for the local ray atlas.
            bool raster=l==selected[0] || l==selected[1] || l==selected[2];
            var mode=raster?LightShadows.Soft:LightShadows.None;
            if(mode!=l.shadows)
            {
                l.shadows=mode;
                l.shadowBias=0.028f;l.shadowNormalBias=0.2f;l.shadowNearPlane=0.55f;
                l.shadowStrength=0.87f;l.shadowResolution=LightShadowResolution.High;
            }
            if(raster)RasterLamps++;
        }
        if(!selected[0] || !trace)FreeAtlas();
    }

    internal void Trace(Camera cam,Vector3 centre,RayTracingAccelerationStructure scene)
    {
        if(cam!=view || !root || !selected[0] || !Hardware)return;
        try
        {
            int tier=lightingProfile.RayQuality;
            int side=tier==3?1536:tier==2?1024:512;
            if(!visibility || !visibility.IsCreated() || visibility.width!=side)
            {
                FreeAtlas();
                visibility=new RenderTexture(side,side,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                {name="SPG lamp visibility",hideFlags=HideFlags.HideAndDontSave,enableRandomWrite=true,
                    filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                if(!visibility.Create())throw new InvalidOperationException("Local light target");
            }
            rayGen.SetShaderPass("WTBounce");
            rayGen.SetAccelerationStructure("_WTScene",scene);
            rayGen.SetTexture("_LampAtlas",visibility);
            int count=0;
            for(int i=0;i<4;i++)
            {
                var l=selected[i];
                if(!l){rayGen.SetVector(origins[i],Vector4.zero);continue;}
                Vector3 p=l.transform.position,d=l.transform.forward;
                pos[i]=new Vector4(p.x,p.y,p.z,l.range);
                cones[i]=new Vector4(d.x,d.y,d.z,Mathf.Tan(l.spotAngle*Mathf.Deg2Rad*0.5f));
                tints[i]=(Vector4)(l.color.linear*l.intensity);
                rayGen.SetVector(origins[i],pos[i]-(Vector4)centre);
                rayGen.SetVector(dirs[i],cones[i]);
                count++;
            }
            rayGen.Dispatch("LocalLight",side,side,1);
            float distance=focus?(focus.position-cam.transform.position).magnitude:0;
            var parameters=new Vector4(count,1f/side,root.transform.position.y+layout.shadowY,
                1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(175,250,distance)));
            foreach(var m in frame.Paints)BindVisibility(m,parameters);
            foreach(var p in patches)BindVisibility(p.current,parameters);
            RayLamps=count;
            RaySize=side;
        }
        catch(Exception ex)
        {
            failedRays=true;
            Debug.LogWarning("[ViewDistance] Local shadow fallback: "+ex);
            FreeAtlas();
        }
    }
    void BindVisibility(Material m,Vector4 parameters)
    {
        if(!m)return;
        m.SetVector(Map,parameters);
        m.SetTexture("_SPGVisibility",visibility);
        m.SetVectorArray("_SPGPosition",pos);
        m.SetVectorArray("_SPGCone",cones);
        m.SetVectorArray("_SPGTint",tints);
    }

    void FreeAtlas()
    {
        if(!visibility)return;
        foreach(var m in frame.Paints)if(m)m.SetVector(Map,Vector4.zero);
        foreach(var p in patches)if(p.current)p.current.SetVector(Map,Vector4.zero);
        visibility.Release();Object.Destroy(visibility);visibility=null;RaySize=0;
    }

    void ReleaseLighting()
    {
        FreeAtlas();
        RayLamps=NearLights=RasterLamps=0;
        Array.Clear(nearLights,0,nearLights.Length);
        Array.Clear(selected,0,selected.Length);
    }
}
