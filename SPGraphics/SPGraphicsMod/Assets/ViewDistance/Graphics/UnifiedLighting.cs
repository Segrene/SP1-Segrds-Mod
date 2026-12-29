using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

internal sealed partial class DxrTerrain
{
    internal RayTracingShader unifiedRays,nearUnifiedRays;
    internal Shader pathFilter;
    internal bool unifiedRequested;
    internal int pathDepth=2;
    internal bool UnifiedActive {get{return SurfaceActive && worldSurfaces.path.frame==surfaceFrame;}}
    internal bool UsingPath(Camera cam)
    {
        var view=IsPlaneSurfaceCamera(cam)?planeSurfaces:worldSurfaces;
        return cam==view.camera && view.path.frame==Time.frameCount;
    }

    bool CanUnify(LightingProfile cfg)
    {
        return unifiedRequested && PathPayload && pathFilter && pathFilter.isSupported &&
            unifiedRays && nearUnifiedRays && nearUnifiedRays!=unifiedRays && WantsSurfaces &&
            cfg.PreferDXR && cfg.LiveGI && cfg.RayQuality>0 && worldSurfaces.camera && !worldSurfaces.camera.stereoEnabled;
    }

    // The world and plane render at different times and resolutions. Never
    // reuse RR's world result as the near lens's pre-filtered input.
    sealed class PathView
    {
        readonly RayLights lights=new RayLights();
        readonly Matrix4x4[] motion=new Matrix4x4[513],previous=new Matrix4x4[513];
        readonly int[] lastSeen=new int[513],owner=new int[513];
        RenderTexture guide,history,historyGuide;
        Material filter;
        Camera camera;
        Vector3 oldX,oldY,oldZ,oldForward,oldUp,oldSun,oldEye,oldCentre;
        float oldDay,oldFov,oldRange;
        int quality,method,phase,oldDepth;
        internal int frame=-1,age,tracked,submissions;
        internal bool rr,filtered;
        internal long Bytes {get{return guide?((long)guide.width*guide.height*(history?40:16)):0;}}

        internal void Release()
        {
            if(frame<0 && !guide && !filter)return;
            Free(ref guide);
            Free(ref history);
            Free(ref historyGuide);
            lights.Dispose();
            TerrainLighting.ReleaseResource(filter);
            filter=null;
            camera=null;
            rr=filtered=false;
            frame=-1;
            age=phase=tracked=0;
        }

        bool PrepareHistory(DxrTerrain dxr,SurfaceView view,LightingProfile cfg,Vector3 eye,
            Vector3 sun,float day,bool reconstruct)
        {
            var cam=view.camera;
            int w=view.light.width,h=view.light.height;
            bool temporal=!reconstruct && SystemInfo.copyTextureSupport!=CopyTextureSupport.None;
            if(!Size(guide,w,h) || reconstruct!=rr || (temporal && (!Size(history,w,h) || !Size(historyGuide,w,h))))
            {
                Release();
                guide=Target(w,h,RenderTextureFormat.ARGBFloat,"SPG path surface");
                guide.filterMode=FilterMode.Point;
                if(!reconstruct)
                {
                    filter=new Material(dxr.pathFilter){hideFlags=HideFlags.HideAndDontSave};
                    if(filter.FindPass("SPG_FILTER")<0 || filter.FindPass("SPG_TEMPORAL")<0)
                        throw new InvalidOperationException("Missing path lighting filter");
                }
                if(temporal)
                {
                    history=Target(w,h,RenderTextureFormat.ARGBHalf,"SPG path history");
                    historyGuide=Target(w,h,RenderTextureFormat.ARGBFloat,"SPG path receiver history");
                    history.filterMode=historyGuide.filterMode=FilterMode.Point;
                }
            }
            rr=reconstruct;
            filtered=!rr;
            var delta=(eye-oldEye)+(dxr.cacheCentre-oldCentre);
            int output=dxr.reconstruction!=null && dxr.reconstruction.recorded==Time.frameCount ?
                dxr.reconstruction.backend:0;
            bool reuse=temporal && camera==cam && frame==Time.frameCount-1 && method==output &&
                quality==cfg.RayQuality && oldRange==cfg.RayRange && oldDepth==dxr.pathDepth &&
                delta.sqrMagnitude<1024 && Vector3.Dot(cam.transform.forward,oldForward)>.94f &&
                Vector3.Dot(cam.transform.up,oldUp)>.94f && Mathf.Abs(cam.fieldOfView-oldFov)<3 &&
                Vector3.Dot(oldSun,sun.normalized)>.997f && Mathf.Abs(oldDay-day)<.045f;
            age=reuse?Mathf.Min(65535,age+1):0;
            phase=NextPhase(phase,reuse || rr);
            tracked=0;
            if(temporal)
            {
                motion[0]=Matrix4x4.Translate(delta);
                foreach(var e in dxr.entries)
                {
                    int k=e.motionKey;
                    if(k<=0 || k>=motion.Length || e.suspended || !e.proxy)continue;
                    if(e.deforming)
                    {
                        motion[k]=Matrix4x4.zero;
                        lastSeen[k]=-1;
                        continue;
                    }
                    int id=e.proxy.GetInstanceID();
                    var model=e.proxy.transform.localToWorldMatrix;
                    model.m03-=eye.x;model.m13-=eye.y;model.m23-=eye.z;
                    motion[k]=reuse && lastSeen[k]==frame && owner[k]==id ? previous[k]*model.inverse : Matrix4x4.zero;
                    previous[k]=model;
                    lastSeen[k]=Time.frameCount;
                    owner[k]=id;
                    tracked++;
                }
            }
            camera=cam;
            quality=cfg.RayQuality;
            method=output;
            oldRange=cfg.RayRange;
            oldDepth=dxr.pathDepth;
            oldFov=cam.fieldOfView;
            oldForward=cam.transform.forward;
            oldUp=cam.transform.up;
            oldDay=day;
            oldSun=sun.normalized;
            oldEye=eye;
            oldCentre=dxr.cacheCentre;
            return reuse;
        }

        internal void Dispatch(DxrTerrain dxr,SurfaceView view,LightingProfile cfg,Vector3 eye,
            Vector3 x,Vector3 y,Vector3 z,Vector3 sun,float day,bool near)
        {
            var cmd=view.commands;
            var shader=near?dxr.nearUnifiedRays:dxr.unifiedRays;
            bool reconstruct=!near && dxr.reconstruction!=null && dxr.reconstruction.camera==view.camera &&
                dxr.reconstruction.backend==3 && dxr.reconstruction.recorded==Time.frameCount;
            bool reuse=PrepareHistory(dxr,view,cfg,eye,sun,day,reconstruct);
            int w=view.light.width,h=view.light.height;
            var position=camera.transform.position;
            lights.Capture(position,true);
            lights.Bind(cmd,shader,0);
            PaneScene.Bind(cmd,shader,dxr.glassScene,position);
            cmd.SetRayTracingVectorParam(shader,"_SPGPathControls",new Vector4(phase,
                cfg.RayBounce*.01f,cfg.RayOcclusion*.01f,dxr.pathDepth));
            cmd.SetRayTracingTextureParam(shader,"_SPGPathGuideOut",guide);
            cmd.DispatchRays(shader,near?"SPGNearUnified":"SPGUnified",(uint)w,(uint)h,1,null);
            if(filtered)
            {
                filter.SetTexture("_SPGGuide",guide);
                filter.SetVector("_SPGSize",new Vector4(w,h,1f/w,1f/h));
                filter.SetVector("_SPGX",x);
                filter.SetVector("_SPGY",y);
                filter.SetVector("_SPGZ",z);
                int spatial=filter.FindPass("SPG_FILTER");
                cmd.GetTemporaryRT(FilterTemp,w,h,0,FilterMode.Point,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
                cmd.SetGlobalFloat(FilterStride,1);
                cmd.Blit(view.light,FilterTemp,filter,spatial);
                cmd.SetGlobalFloat(FilterStride,2);
                cmd.Blit(FilterTemp,view.light,filter,spatial);
                cmd.SetGlobalFloat(FilterStride,0);
                if(reuse)
                {
                    var basis=Matrix4x4.identity;
                    basis.SetColumn(0,oldX);basis.SetColumn(1,oldY);basis.SetColumn(2,oldZ);
                    filter.SetMatrixArray("_SPGMotion",motion);
                    filter.SetMatrix("_SPGPrevious",basis.inverse);
                    filter.SetVector("_SPGOldX",oldX);
                    filter.SetVector("_SPGOldY",oldY);
                    filter.SetVector("_SPGOldZ",oldZ);
                    filter.SetFloat("_SPGBlend",Mathf.Min(.96f,age/(age+1f)));
                    filter.SetTexture("_SPGHistory",history);
                    filter.SetTexture("_SPGReceiver",historyGuide);
                    cmd.Blit(view.light,FilterTemp,filter,filter.FindPass("SPG_TEMPORAL"));
                    cmd.CopyTexture(FilterTemp,view.light);
                }
                if(history)
                {
                    cmd.CopyTexture(view.light,history);
                    cmd.CopyTexture(guide,historyGuide);
                }
                cmd.ReleaseTemporaryRT(FilterTemp);
                cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                oldX=x;oldY=y;oldZ=z;
            }
            frame=Time.frameCount;
            submissions++;
        }
    }
}
