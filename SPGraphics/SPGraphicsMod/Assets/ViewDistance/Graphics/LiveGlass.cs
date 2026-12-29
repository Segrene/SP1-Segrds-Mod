using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

internal sealed partial class DxrTerrain
{
    const CameraEvent PaneStage=CameraEvent.BeforeForwardAlpha;
    sealed class PaneView
    {
        internal Camera camera;
        internal CommandBuffer cmd;
        internal RayTracingShader rays;
        internal Material inside,outside;
        internal RenderTexture back,reflection,filter;
        internal int frame=-1;
        internal int frames;
        readonly List<PaneScene.Entry> replaced=new List<PaneScene.Entry>();
        readonly List<Material> scratch=new List<Material>(4);

        internal void Attach(Camera cam,RayTracingShader ray,Shader composite)
        {
            if(camera==cam && cam && ray==rays)return;
            Release();
            if(!cam)return;
            camera=cam;
            rays=ray;
            inside=new Material(composite){hideFlags=HideFlags.HideAndDontSave,renderQueue=3005};
            outside=new Material(composite){hideFlags=HideFlags.HideAndDontSave,renderQueue=3001};
            outside.SetFloat("_ZWrite",1);
            cmd=new CommandBuffer{name="SPGraphics / Aircraft glass"};
            cam.AddCommandBuffer(PaneStage,cmd);
            Camera.onPostRender+=After;
        }

        internal void Resize(int width,int height)
        {
            SurfaceSize(width,height,out int w,out int h);
            if(Size(back,width,height) && Size(filter,w,h) && Size(reflection,w,h))return;
            Drop();
            back=new RenderTexture(width,height,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                {name="SPG glass background",hideFlags=HideFlags.HideAndDontSave,wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
            if(!back.Create())throw new InvalidOperationException("No glass background");
            reflection=Target(w,h,RenderTextureFormat.ARGBHalf,"SPG glass reflection");
            filter=Target(w,h,RenderTextureFormat.ARGBHalf,"SPG glass transmission");
            foreach(var m in new[]{inside,outside})
            {
                m.SetTexture("_SPGBackdrop",back);
                m.SetTexture("_SPGReflection",reflection);
                m.SetTexture("_SPGFilter",filter);
                m.SetFloat("_Ready",1);
            }
        }

        internal void Replace(PaneScene.Entry e)
        {
            var r=e.source;
            if(!r)return;
            r.GetSharedMaterials(scratch);
            if(scratch.Count!=e.slots.Length)return;
            for(int i=0;i<scratch.Count;i++)
            {
                if(e.slots[i]!=scratch[i])return;
                if((e.faces&(1<<i))==0)continue;
                scratch[i]=PaneLayer(scratch[i].shader.name)==2 ? outside : inside;
            }
            replaced.Add(e);
            r.SetSharedMaterials(scratch);
        }

        void After(Camera cam){if(cam==camera)Restore();}

        internal void Restore()
        {
            foreach(var e in replaced)
            {
                var r=e.source;
                if(!r)continue;
                r.GetSharedMaterials(scratch);
                bool dirty=false;
                for(int i=0;i<scratch.Count && i<e.slots.Length;i++)
                {
                    if(scratch[i]!=inside && scratch[i]!=outside)continue;
                    scratch[i]=e.slots[i];
                    dirty=true;
                }
                if(dirty)r.SetSharedMaterials(scratch);
            }
            replaced.Clear();
        }

        internal void Begin()
        {
            Restore();
            frame=-1;
            cmd?.Clear();
        }

        internal void Drop()
        {
            Free(ref back);Free(ref filter);Free(ref reflection);
        }

        internal void Release()
        {
            if(cmd==null && !inside && !outside)return;
            Begin();
            Camera.onPostRender-=After;
            if(cmd!=null)
            {
                if(camera)camera.RemoveCommandBuffer(PaneStage,cmd);
                cmd.Release();
                cmd=null;
            }
            Drop();
            TerrainLighting.ReleaseResource(inside);
            TerrainLighting.ReleaseResource(outside);
            inside=outside=null;
            camera=null;
            rays=null;
            scratch.Clear();
        }
    }

    readonly PaneView worldGlass=new PaneView(),nearGlass=new PaneView();
    PaneScene glassScene;
    float nextPaneScan;
    internal bool GlassFailed {get;private set;}
    internal int GlassCount {get{return glassScene?.Count??0;}}
    internal bool IsNearGlass(Camera cam){return cam && nearGlass.camera==cam;}
    internal bool PaneManaged(Camera cam,Renderer renderer)
    {
        if(glassScene==null || (cam!=worldGlass.camera && cam!=nearGlass.camera))return false;
        foreach(var e in glassScene.Panes)if(e.source==renderer)return true;
        return false;
    }

    void ReleaseGlass()
    {
        worldGlass.Release();
        nearGlass.Release();
        glassScene?.Dispose();
        glassScene=null;
    }

    void StopGlass(Exception ex)
    {
        GlassFailed=true;
        ReleaseGlass();
        Debug.LogWarning("[SPGraphics] Aircraft glass stopped. "+ex);
    }

    internal void UpdateGlass(SPGraphics host,Camera cam,bool wanted)
    {
        if(!wanted)GlassFailed=false;
        if(!wanted || GlassFailed || !cam || !CanTrace || !host.glassRays || !host.nearGlassRays ||
            !host.glassPane || !host.glassPane.isSupported || cam.stereoEnabled || sceneGeometry==null)
        {
            ReleaseGlass();
            return;
        }
        try
        {
            worldGlass.Begin();
            nearGlass.Begin();
            var craft=host.airframe.PlayerRoot(out _);
            if(!craft){ReleaseGlass();return;}
            var pos=cam.transform.position;
            if(glassScene==null || craft!=glassScene.root || !glassScene.Sync(pos) ||
                (glassScene.Count==0 && Time.realtimeSinceStartup>=nextPaneScan))
            {
                glassScene?.Dispose();
                glassScene=new PaneScene();
                glassScene.Capture(hit,craft,pos,false);
                glassScene.Attach(sceneGeometry.scene);
                nextPaneScan=Time.realtimeSinceStartup+1;
            }
            if(GlassCount==0){worldGlass.Release();nearGlass.Release();return;}
            worldGlass.Attach(cam,host.glassRays,host.glassPane);
            var near=FlightCameraPair.FindPlane(cam);
            nearGlass.Attach(Paired(cam,near)?near:null,host.nearGlassRays,host.glassPane);
        }
        catch(Exception ex){StopGlass(ex);}
    }

    internal void PrepareGlass(Camera cam,RenderTexture atlas,LightingProfile cfg,Vector3 eye,
        Vector3 x,Vector3 y,Vector3 z,Vector3 sun,float daylight,float extent)
    {
        var view=cam==worldGlass.camera?worldGlass:nearGlass;
        if(cam!=view.camera || view.cmd==null)return;
        view.Begin();
        if(!CanTrace || !cfg.PreferDXR || !atlas || !atlas.IsCreated() || cam.stereoEnabled ||
            cam.orthographic || GlassCount==0 || (cam.cullingMask & (1<<21))==0)return;
        try
        {
            GeometryUtility.CalculateFrustumPlanes(cam,surfaceFrustum);
            bool visible=false;
            foreach(var e in glassScene.Panes)
                if(e.source && GeometryUtility.TestPlanesAABB(surfaceFrustum,e.source.bounds)){visible=true;break;}
            if(!visible){view.Drop();return;}
            var target=cam.targetTexture;
            int width=target?target.width:cam.pixelWidth;
            int height=target?target.height:cam.pixelHeight;
            if(width<=0 || height<=0)return;
            view.Resize(width,height);
            var cmd=view.cmd;
            var trace=view.rays;
            cmd.SetRayTracingShaderPass(trace,"WTBounce");
            cmd.SetRayTracingAccelerationStructure(trace,"_WTScene",sceneGeometry.scene);
            if(!sceneGeometry.BindProbes(cmd,trace,cam.transform.position-eye,
                worldSurfaces.frame==Time.frameCount || (view==nearGlass && worldGlass.frame==Time.frameCount)))
            {
                cmd.Clear();
                return;
            }
            PaneScene.Bind(cmd,trace,glassScene,cam.transform.position);
            cmd.SetRayTracingTextureParam(trace,"_WTLight",atlas);
            cmd.SetRayTracingVectorParam(trace,"_WTMap",new Vector4(2*extent,cfg.RayRange,0,atlas.width));
            cmd.SetRayTracingVectorParam(trace,"_WTLightDir",sun.normalized);
            cmd.SetRayTracingVectorParam(trace,"_WTEye",new Vector4(eye.x,eye.y,eye.z,daylight));
            cmd.SetRayTracingVectorParam(trace,"_SPGRelativeEye",SurfaceEye(cam.transform.position));
            cmd.SetRayTracingIntParam(trace,"_WTGamma",QualitySettings.activeColorSpace==ColorSpace.Gamma ? 1 : 0);
            cmd.SetRayTracingVectorParam(trace,"_WTX",x);
            cmd.SetRayTracingVectorParam(trace,"_WTY",y);
            cmd.SetRayTracingVectorParam(trace,"_WTZ",z);
            cmd.SetRayTracingVectorParam(trace,"_SPGClip",new Vector4(cam.nearClipPlane,cam.farClipPlane,0,0));
            cmd.SetRayTracingTextureParam(trace,"_SPGReflectionOut",view.reflection);
            cmd.SetRayTracingTextureParam(trace,"_SPGFilterOut",view.filter);
            cmd.DispatchRays(trace,view==nearGlass?"SPGNearGlass":"SPGGlass",
                (uint)view.filter.width,(uint)view.filter.height,1,null);
            cmd.Blit(BuiltinRenderTextureType.CameraTarget,view.back);
            cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            foreach(var e in glassScene.Panes)view.Replace(e);
            view.frame=Time.frameCount;
            view.frames++;
        }
        catch(Exception ex){StopGlass(ex);}
    }
}
