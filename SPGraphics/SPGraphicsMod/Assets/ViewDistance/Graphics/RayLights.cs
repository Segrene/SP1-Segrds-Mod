using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using SgModUi;
using UnityEngine.Experimental.Rendering;

// The owner enumerates only emitters created by this host. Never search
// inactive scenes for lights belonging to the game or a different mod.
internal sealed partial class Airfield
{
    internal void CollectLights(List<Light> dst)
    {
        dst.AddRange(lights);
        dst.AddRange(nearLights);
    }
}

public sealed partial class SPGraphics
{
    readonly List<Light> localEmitters=new List<Light>(96);

    // Borrow the current desktop TLAS, after pre-cull and before weather is
    // composited. The caller owns a vertical strip of at most six square tiles.
    // Inactive, old or unavailable scenes must never re-use a previous atlas.
    public static bool TraceMistV1(Camera camera,Light[] sources,int count,RenderTexture target,Action ready)
    {
        var h=instance;
        return h && h.Ready && !h.conflict && h.lampRays && !GameUi.HmdActive &&
            GameUi.InLevel && !GameUi.InDesigner && h.terrain.dxr.Mist(camera,h.lampRays,sources,count,target,ready);
    }

    // Main thread. Zero is a valid empty result, minus one means unavailable.
    // Return the required length even if the caller must grow its buffer.
    // References remain owned by the host and must not be modified.
    public static int CopyLocalLightsV1(Light[] destination)
    {
        var h=instance;
        if(!h || h.conflict || !h.Ready || !GameUi.InLevel || GameUi.InDesigner)return -1;
        if(h.Content==null)return 0;
        var list=h.localEmitters;
        list.Clear();
        h.airport.CollectLights(list);
        h.sites.CollectLights(list);
        list.AddRange(h.effects.Pool);
        int n=0;
        foreach(var l in list)
        {
            if(!l || !l.isActiveAndEnabled || l.cullingMask==0 ||
                !(l.intensity>.001f && l.intensity<10000 && l.range>.1f && l.range<2000) ||
                (l.type!=LightType.Point && l.type!=LightType.Spot))continue;
            if(destination!=null && n<destination.Length)destination[n]=l;
            n++;
        }
        list.Clear();
        return n;
    }
}

internal sealed partial class DxrTerrain
{
    Camera mistCamera;
    Vector3 mistCentre;
    int mistFrame=-1;
    static readonly string[] mistPos={"_MP0","_MP1","_MP2","_MP3","_MP4","_MP5"};
    static readonly string[] mistDir={"_MD0","_MD1","_MD2","_MD3","_MD4","_MD5"};
    readonly Light[] mistSources=new Light[6];
    Camera requestedMist;
    int mistRequest=-1,mistCount;
    Action mistReady;
    RayTracingShader mistShader;
    RenderTexture mistMap;

    // Both clients register onPreRender callbacks. Either can run first
    // after a camera or quality change. Never consume last frame's TLAS.
    void ClearMist()
    {
        mistReady=null;
        requestedMist=null;
        mistShader=null;
        mistMap=null;
        Array.Clear(mistSources,0,mistSources.Length);
    }

    internal bool Mist(Camera cam,RayTracingShader shader,Light[] sources,int count,RenderTexture target,Action ready)
    {
        if(!cam || cam.stereoEnabled || ready==null || !Active || frameFailed ||
            sceneGeometry==null || sceneGeometry.scene==null || sources==null || count<1 || count>6 ||
            count>sources.Length || !target || !target.IsCreated() || !target.enableRandomWrite ||
            target.width<32 || target.width>256 || target.height!=6*target.width ||
            target.format!=RenderTextureFormat.ARGBHalf || target.dimension!=TextureDimension.Tex2D ||
            target.antiAliasing!=1)return false;
        Array.Copy(sources,mistSources,count);
        mistRequest=Time.frameCount;
        mistCount=count;
        mistReady=ready;
        requestedMist=cam;
        mistShader=shader;
        mistMap=target;
        if(cam==mistCamera && mistFrame==Time.frameCount)FlushMist();
        return true;
    }
    void FlushMist()
    {
        if(mistReady==null)return;
        if(mistRequest!=Time.frameCount){ClearMist();return;}
        if(mistCamera!=requestedMist)return;
        try
        {
            if(mistMap && mistMap.IsCreated() && UploadMist(mistShader,mistMap,mistCount))mistReady();
        }
        catch(Exception e){Debug.LogWarning("[SPGraphics] Mist visibility unavailable. "+e.Message);}
        finally {ClearMist();}
    }

    bool UploadMist(RayTracingShader shader,RenderTexture target,int count)
    {
        for(int i=0;i<count;i++)
        {
            var lamp=mistSources[i];
            if(!lamp || !lamp.isActiveAndEnabled || !(lamp.range>.1f && lamp.range<2000))return false;
            var p=lamp.transform.position-mistCentre;
            Vector3 d=lamp.transform.forward;
            float slope=lamp.type==LightType.Spot ? Mathf.Tan(lamp.spotAngle*.5f*Mathf.Deg2Rad) : 0;
            shader.SetVector(mistPos[i],new Vector4(p.x,p.y,p.z,lamp.range));
            shader.SetVector(mistDir[i],new Vector4(d.x,d.y,d.z,slope));
        }
        shader.SetShaderPass("WTBounce");
        shader.SetAccelerationStructure("_WTScene",sceneGeometry.scene);
        shader.SetTexture("_LampAtlas",target);
        shader.Dispatch("MistVisibility",target.width,target.width,count);
        return true;
    }
}

// A frame holds copied values, not mutable pooled Unity lights. The same
// camera-relative layout is used for stills and indirect lighting.
internal sealed class RayLights : IDisposable
{
    internal const int Limit=32;
    [StructLayout(LayoutKind.Sequential)]
    internal struct Lamp
    {
        public Vector4 position,cone,flux;
    }
    Light[] sources=new Light[64];
    readonly float[] rank=new float[Limit];
    readonly Lamp[] lamps=new Lamp[Limit];
    internal int Count {get;private set;}
    ComputeBuffer buffer;

    internal void Capture(Vector3 eye,bool enabled)
    {
        Count=0;
        int n=enabled?SPGraphics.CopyLocalLightsV1(sources):0;
        if(n>sources.Length)
        {
            sources=new Light[n];
            n=SPGraphics.CopyLocalLightsV1(sources);
        }
        for(int i=0;i<n;i++)
        {
            var l=sources[i];
            sources[i]=null;
            var v=l.transform.position-eye;
            float r=l.range;
            if(!(v.sqrMagnitude<2250000))continue;
            var rgb=l.color.linear*Mathf.Min(64,l.intensity);
            float score=rgb.maxColorComponent*r*r/(r*r+v.sqrMagnitude);
            if(!(score>0 && score<100000))continue;
            int index=Count;
            while(index>0 && score>rank[index-1])
            {
                if(index<Limit){rank[index]=rank[index-1];lamps[index]=lamps[index-1];}
                index--;
            }
            if(index>=Limit)continue;
            if(Count<Limit)Count++;
            var dir=l.transform.forward;
            bool spot=l.type==LightType.Spot;
            float outer=spot ? Mathf.Cos(l.spotAngle*Mathf.Deg2Rad*.5f) : -2;
            float inner=spot ? Mathf.Cos(l.innerSpotAngle*Mathf.Deg2Rad*.5f) : -1;
            rank[index]=score;
            lamps[index]=new Lamp{
                position=new Vector4(v.x,v.y,v.z,r),
                cone=new Vector4(dir.x,dir.y,dir.z,outer),
                flux=new Vector4(rgb.r,rgb.g,rgb.b,1/Mathf.Max(.001f,inner-outer))};
        }
        if(buffer==null)buffer=new ComputeBuffer(Limit,48);
        buffer.SetData(lamps,0,0,Mathf.Max(1,Count));
    }

    internal void Bind(CommandBuffer cmd,RayTracingShader rays,int mode)
    {
        cmd.SetRayTracingBufferParam(rays,"_SPGLights",buffer);
        cmd.SetRayTracingVectorParam(rays,"_SPGLightParams",new Vector4(Count,mode,0,0));
    }

    public void Dispose(){buffer?.Release();buffer=null;Count=0;}
}
