using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

internal sealed partial class DxrTerrain
{
    // Terrain records the TLAS and water seeds first. When this pass is
    // present, TerrainLighting appends its final GI blend after the probe
    // correction. Both buffers finish before forward transparency.
    const CameraEvent SurfaceStage=CameraEvent.AfterForwardOpaque;
    const int SurfacePixels=1920*1080;
    // Use separate shader assets for consecutive dispatches. On D3D12 the
    // second view can retain tiles from the previous frame with one asset.
    RayTracingShader surfaceRays, nearSurfaceRays;
    Shader surfaceComposite;
    // The stock desktop lens splits opaque geometry across two cameras.
    // Only the world view builds the scene. Never share a depth copy, a
    // deferred material or output textures across the two render events.
    sealed class SurfaceView
    {
        internal Camera camera;
        internal Material apply;
        internal CommandBuffer commands;
        internal RenderTexture depth, light, guide;
        internal readonly PathView path=new PathView();
        internal int frame=-1;
        internal bool failed;
        internal long Bytes { get { return light && guide && depth ? 20L*light.width*light.height : 0L; } }

        internal void Begin()
        {
            commands?.Clear();
            frame=-1;
        }

        internal void ReleaseTargets()
        {
            path.Release();
            Free(ref depth);
            Free(ref light);
            Free(ref guide);
        }

        internal void Release()
        {
            frame=-1;
            if(commands!=null)
            {
                if(camera)camera.RemoveCommandBuffer(SurfaceStage,commands);
                commands.Release();
                commands=null;
            }
            camera=null;
            if(apply)TerrainLighting.ReleaseResource(apply);
            apply=null;
            ReleaseTargets();
        }

        internal void Attach(Camera cam,Shader composite,string label)
        {
            apply=new Material(composite) {hideFlags=HideFlags.HideAndDontSave};
            if(apply.FindPass("SPG_SURFACE_DEPTH")!=0 || apply.FindPass("SPG_SURFACE_APPLY")!=1 ||
                apply.FindPass("SPG_SURFACE_REMOVE")!=2 || apply.FindPass("SPG_SURFACE_FLOOR")!=3)
                throw new InvalidOperationException("Missing opaque reflection passes.");
            commands=new CommandBuffer {name="SPGraphics / "+label};
            camera=cam;
            cam.AddCommandBuffer(SurfaceStage,commands);
        }
    }

    readonly SurfaceView worldSurfaces=new SurfaceView(), planeSurfaces=new SurfaceView();
    readonly CameraDepthRequest planeDepth=new CameraDepthRequest();
    readonly Plane[] surfaceFrustum=new Plane[6];
    bool reflectSurfaces;

    // The original diagnostics describe the world view only.
    RenderTexture surfaceDepth { get { return worldSurfaces.depth; } }
    RenderTexture surfaceLight { get { return worldSurfaces.light; } }
    RenderTexture surfaceGuide { get { return worldSurfaces.guide; } }
    int surfaceFrame { get { return worldSurfaces.frame; } }
    internal long SurfaceBytes { get { return worldSurfaces.Bytes; } }
    internal long NearSurfaceBytes { get { return planeSurfaces.Bytes; } }
    internal int NearSurfaceFrames { get; private set; }
    internal bool SurfaceFailed { get { return worldSurfaces.failed; } }
    internal bool NearSurfaceFailed { get { return planeSurfaces.failed; } }
    internal bool IsPlaneSurfaceCamera(Camera cam) { return cam && cam==planeSurfaces.camera; }

    void ResetSurfaceFailures()
    {
        worldSurfaces.failed=planeSurfaces.failed=false;
    }

    internal bool ReflectSurfaces
    {
        get { return reflectSurfaces; }
        set
        {
            if(value==reflectSurfaces)return;
            reflectSurfaces=value;
            ResetSurfaceFailures();
            if(!value)ReleaseSurfaces();
        }
    }
    internal bool SurfaceReady
    {
        get
        {
            return surfaceRays && surfaceComposite && surfaceComposite.isSupported &&
                SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat);
        }
    }
    internal bool WantsSurfaces { get { return reflectSurfaces && !SurfaceFailed && Available && SurfaceReady; } }
    internal bool SurfaceActive
    {
        get { return worldSurfaces.camera && surfaceFrame>=0 && surfaceFrame>=Time.frameCount-1 && CanTrace && !SurfaceFailed; }
    }
    internal int SurfaceFrames { get; private set; }

    internal void ConfigureSurfaces(RayTracingShader generation,RayTracingShader near,Shader composite)
    {
        if(surfaceRays==generation && nearSurfaceRays==near && surfaceComposite==composite)return;
        ReleaseSurfaces();
        surfaceRays=generation;
        nearSurfaceRays=near;
        surfaceComposite=composite;
        ResetSurfaceFailures();
    }

    void ReleasePlaneSurfaces()
    {
        planeSurfaces.Release();
        planeDepth.Release();
    }

    void ReleaseSurfaces()
    {
        sceneGeometry?.ReleaseProbes();
        ReleasePlaneSurfaces();
        worldSurfaces.Release();
    }

    internal static bool Paired(Camera world,Camera plane)
    {
        return world && plane && plane!=world && plane.isActiveAndEnabled && !plane.orthographic &&
            !plane.stereoEnabled && plane.targetDisplay==world.targetDisplay && plane.depth>world.depth;
    }

    internal void BindSurfaces(Camera cam)
    {
        if(!cam)
        {
            if(worldSurfaces.commands!=null || planeSurfaces.commands!=null)ReleaseSurfaces();
            return;
        }
        if(worldSurfaces.camera!=cam || worldSurfaces.commands==null)
        {
            try
            {
                ReleaseSurfaces();
                worldSurfaces.Attach(cam,surfaceComposite,"Opaque ray reflections");
            }
            catch(Exception ex)
            {
                worldSurfaces.failed=true;
                ReleaseSurfaces();
                Debug.LogWarning("[SPGraphics] Opaque ray reflections disabled. "+ex);
                return;
            }
        }
        // A missing, replaced or failed near lens must not disable the main pass.
        try
        {
            BindPlaneSurfaces(cam,NearSurfaceFailed ? null : FlightCameraPair.FindPlane(cam));
        }
        catch(Exception ex)
        {
            planeSurfaces.failed=true;
            ReleasePlaneSurfaces();
            Debug.LogWarning("[SPGraphics] Opaque ray reflections disabled on the near camera. "+ex);
        }
    }

    void BindPlaneSurfaces(Camera world,Camera plane)
    {
        if(!Paired(world,plane))
        {
            if(planeSurfaces.commands!=null)ReleasePlaneSurfaces();
            return;
        }
        if(planeSurfaces.camera!=plane || planeSurfaces.commands==null)
        {
            ReleasePlaneSurfaces();
            if(!nearSurfaceRays || nearSurfaceRays==surfaceRays)
                throw new InvalidOperationException("Missing independent near reflection shader.");
            planeSurfaces.Attach(plane,surfaceComposite,"Near opaque ray reflections");
        }
        planeDepth.Require(plane,DepthTextureMode.Depth);
    }

    internal bool NearReceiver(Camera cam)
    {
        GeometryUtility.CalculateFrustumPlanes(cam,surfaceFrustum);
        int mask=cam.cullingMask;
        foreach(var entry in entries)
        {
            var r=entry.source;
            if(!entry.fixture && !entry.suspended && r && r.enabled && r.gameObject.activeInHierarchy &&
                (mask&(1<<r.gameObject.layer))!=0 && GeometryUtility.TestPlanesAABB(surfaceFrustum,r.bounds))
                return true;
        }
        return false;
    }

    // Full input resolution up to 1080p. Larger or unusual viewports use
    // a proportional sample grid with a fixed memory and primary-ray limit.
    static void SurfaceSize(int width,int height,out int w,out int h)
    {
        double scale=Math.Min(1d,Math.Sqrt(SurfacePixels/((double)width*height)));
        w=Math.Max(1,(int)(width*scale));
        h=Math.Max(1,(int)(height*scale));
    }

    void ResizeSurfaces(SurfaceView view,int w,int h)
    {
        if(Size(view.depth,w,h) && Size(view.light,w,h) && Size(view.guide,w,h))return;
        view.ReleaseTargets();
        view.depth=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear)
        {
            name="SPG reflection depth", filterMode=FilterMode.Point, wrapMode=TextureWrapMode.Clamp,
            hideFlags=HideFlags.HideAndDontSave
        };
        if(!view.depth.Create())throw new InvalidOperationException("Missing reflection depth.");
        view.light=Target(w,h,RenderTextureFormat.ARGBHalf,"SPG opaque reflection");
        view.guide=Target(w,h,RenderTextureFormat.ARGBHalf,"SPG reflection receiver");
        view.light.filterMode=view.guide.filterMode=FilterMode.Point;
        Debug.Log("[SPGraphics] "+(view==worldSurfaces ? "Opaque" : "Near opaque")+" ray reflections "+w+"x"+h+" bytes="+view.Bytes);
    }

    static Vector4 FogParameters()
    {
        if(!RenderSettings.fog)return new Vector4(0,1,0,0);
        float density=Mathf.Max(0,RenderSettings.fogDensity);
        if(RenderSettings.fogMode==FogMode.Exponential)return new Vector4(0,1,density,0);
        if(RenderSettings.fogMode==FogMode.ExponentialSquared)return new Vector4(0,1,0,density);
        float end=RenderSettings.fogEndDistance;
        float scale=1/Mathf.Max(.0001f,end-RenderSettings.fogStartDistance);
        return new Vector4(-scale,end*scale,0,0);
    }

    internal void BeginSurfaces(Camera cam)
    {
        if(!unifiedRequested && cam==worldSurfaces.camera)
        {
            worldSurfaces.path.Release();
            planeSurfaces.path.Release();
        }
        if(cam==worldSurfaces.camera)worldSurfaces.Begin();
        if(cam==worldSurfaces.camera || cam==planeSurfaces.camera)planeSurfaces.Begin();
    }

    internal CommandBuffer PrepareSurfaces(Camera cam,RenderTexture atlas,LightingProfile cfg,Vector3 eye,
        Vector3 x,Vector3 y,Vector3 z,Vector3 sun,float daylight,float extent)
    {
        bool near=IsPlaneSurfaceCamera(cam);
        var view=near ? planeSurfaces : worldSurfaces;
        var cmd=view.commands;
        if(cmd==null || view.camera!=cam || view.failed)return null;
        if(near && (worldSurfaces.frame!=Time.frameCount || !Paired(worldSurfaces.camera,cam)))return null;
        if(!CanTrace || !WantsSurfaces || !cfg.PreferDXR || cam.stereoEnabled || cam.orthographic ||
            cam.cullingMask==0 || !atlas || !atlas.IsCreated())return null;
        try
        {
            if(near && !NearReceiver(cam))return null;
            var target=cam.targetTexture;
            int width=target ? target.width : cam.pixelWidth;
            int height=target ? target.height : cam.pixelHeight;
            if(width<1 || height<1)return null;
            bool unified=CanUnify(cfg) && (!near || worldSurfaces.path.frame==Time.frameCount);
            SurfaceSize(width,height,out int w,out int h);
            if(unified && w*h>1280*720)
            {
                double scale=Math.Sqrt((1280d*720d)/(w*h));
                w=Math.Max(1,(int)(w*scale));
                h=Math.Max(1,(int)(h*scale));
            }
            if(!unified)view.path.Release();
            ResizeSurfaces(view,w,h);
            var input=new Vector4(width,height,1f/width,1f/height);
            var output=new Vector4(w,h,1f/w,1f/h);
            view.apply.SetVector("_SPGFull",input);
            view.apply.SetVector("_SPGGrid",output);
            view.apply.SetFloat("_SPGUnified",unified?1:0);
            view.apply.SetVector("_WTX",x);
            view.apply.SetVector("_WTY",y);
            view.apply.SetVector("_WTZ",z);
            view.apply.SetTexture("_SPGSurfaceGuide",view.guide);
            view.apply.SetTexture("_SPGSurfaceLight",view.light);

            // Use the same depth sampling convention as the reconstruction
            // guides, but own the copy even on Native and before transparency.
            cmd.Blit(Texture2D.blackTexture,view.depth,view.apply,0);
            // A missing GPU dispatch must produce no composite, even if the
            // preceding frame's reflection texture is still allocated.
            cmd.SetRenderTarget(view.guide);
            cmd.ClearRenderTarget(false,true,Color.clear);
            cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            var trace=unified ? (near?nearUnifiedRays:unifiedRays) : (near?nearSurfaceRays:surfaceRays);
            cmd.SetRayTracingShaderPass(trace,"WTBounce");
            cmd.SetRayTracingAccelerationStructure(trace,"_WTScene",sceneGeometry.scene);
            if(!sceneGeometry.BindProbes(cmd,trace,cam.transform.position-eye,near))
            {
                // A scene can briefly have no sky cubemap during a reload.
                // Leave raster lighting intact and retry on the next render.
                cmd.Clear();
                return null;
            }
            cmd.SetRayTracingTextureParam(trace,"_WTLight",atlas);
            cmd.SetRayTracingVectorParam(trace,"_WTMap",new Vector4(2*extent,cfg.RayRange,0,atlas.width));
            cmd.SetRayTracingVectorParam(trace,"_WTLightDir",sun.normalized);
            cmd.SetRayTracingVectorParam(trace,"_WTEye",new Vector4(eye.x,eye.y,eye.z,daylight));
            cmd.SetRayTracingVectorParam(trace,"_SPGRelativeEye",SurfaceEye(cam.transform.position));
            cmd.SetRayTracingIntParam(trace,"_WTGamma",QualitySettings.activeColorSpace==ColorSpace.Gamma ? 1 : 0);
            cmd.SetRayTracingVectorParam(trace,"_WTX",x);
            cmd.SetRayTracingVectorParam(trace,"_WTY",y);
            cmd.SetRayTracingVectorParam(trace,"_WTZ",z);
            cmd.SetRayTracingVectorParam(trace,"_SPGFull",input);
            cmd.SetRayTracingVectorParam(trace,"_SPGFog",FogParameters());
            cmd.SetRayTracingVectorParam(trace,"_SPGClip",new Vector4(cam.nearClipPlane,cam.farClipPlane,0,0));
            cmd.SetRayTracingTextureParam(trace,"_SPGSurfaceDepth",view.depth);
            bool waves=!near && MirrorActive && incident && incident.IsCreated();
            cmd.SetRayTracingVectorParam(trace,"_SPGWaveSize",waves ?
                new Vector4(incident.width,incident.height,1,0) : Vector4.zero);
            cmd.SetRayTracingTextureParam(trace,"_SPGWave",waves ? incident : atlas);
            cmd.SetRayTracingTextureParam(trace,"_SPGSurfaceOut",view.light);
            cmd.SetRayTracingTextureParam(trace,"_SPGGuideOut",view.guide);
            if(unified)view.path.Dispatch(this,view,cfg,eye,x,y,z,sun,daylight,near);
            else cmd.DispatchRays(trace,near ? "SPGNearReflections" : "SPGSurfaceReflections",(uint)w,(uint)h,1,null);
            // Negative source values can be clamped before blending on LDR
            // targets. Split the signed correction, preserving destination alpha.
            cmd.Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CameraTarget,view.apply,2);
            cmd.Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CameraTarget,view.apply,1);
            // Fixed-point targets already saturate. A floating-point target
            // can otherwise retain negative light after probe subtraction.
            if(cam.allowHDR || target)
                cmd.Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CameraTarget,view.apply,3);
            view.frame=Time.frameCount;
            if(near)NearSurfaceFrames++;
            else SurfaceFrames++;
            return cmd;
        }
        catch(Exception ex)
        {
            cmd.Clear();
            view.path.Release();
            view.failed=true;
            Debug.LogWarning("[SPGraphics] Unable to record opaque ray reflections"+
                (near ? " on the near camera. " : ". ")+ex);
            return null;
        }
    }

    sealed partial class Geometry
    {
        // Bind the renderer's actual probe choice only for opaque reflection
        // rays. Never copy six faces or mutate the source renderer or probe.
        // Slot 0 is the scene sky. A local probe that will not fit leaves its
        // receivers on raster lighting instead of subtracting another probe.
        sealed class ProbeTable
        {
            static readonly int[] cubeNames={
                Shader.PropertyToID("_SPGProbe0"),Shader.PropertyToID("_SPGProbe1"),
                Shader.PropertyToID("_SPGProbe2"),Shader.PropertyToID("_SPGProbe3")
            };
            static readonly Vector3[] axes={Vector3.right,Vector3.left,Vector3.up,
                Vector3.down,Vector3.forward,Vector3.back};
            readonly Color[] sky=new Color[6];
            readonly Vector4[] ambient=new Vector4[6];
            readonly Texture[] cubes=new Texture[4];
            readonly ReflectionProbe[] probes=new ReflectionProbe[4];
            readonly Vector4[] data=new Vector4[16];
            readonly List<ReflectionProbeBlendInfo> nearest=new List<ReflectionProbeBlendInfo>(4);
            readonly Dictionary<Binding,Vector4> receivers=new Dictionary<Binding,Vector4>();
            Vector3 centre;
            int count;
            bool reported;

            static bool Usable(Texture t)
            {
                return t && t.dimension==TextureDimension.Cube && (!(t is RenderTexture rt) || rt.IsCreated());
            }

            public void Begin(Vector3 localCentre)
            {
                centre=localCentre;
                Array.Clear(cubes,0,cubes.Length);
                count=1;
                cubes[0]=ReflectionProbe.defaultTexture;
                data[0]=ReflectionProbe.defaultTextureHDRDecodeValues;
                receivers.Clear();
            }

            int Index(ReflectionProbe p)
            {
                if(!p)return Usable(cubes[0]) ? 0 : -1;
                for(int i=1;i<count;i++)if(probes[i]==p)return i;
                if(count==cubes.Length || !Usable(p.texture))return -1;
                int slot=count++;
                probes[slot]=p;
                cubes[slot]=p.texture;
                data[slot*4]=p.textureHDRDecodeValues;
                if(p.boxProjection)
                {
                    var box=p.bounds;
                    var origin=p.transform.position-centre;
                    data[slot*4+1]=new Vector4(origin.x,origin.y,origin.z,1);
                    data[slot*4+2]=box.min-centre;
                    data[slot*4+3]=box.max-centre;
                }
                else data[slot*4+1]=Vector4.zero;
                return slot;
            }

            // Return the first two active probe slots plus the first weight.
            // Off still uses the default environment in Unity's Forward path.
            public Vector2 Resolve(Renderer r)
            {
                var usage=r.reflectionProbeUsage;
                nearest.Clear();
                if(usage!=ReflectionProbeUsage.Off)r.GetClosestReflectionProbes(nearest);
                int a=Index(nearest.Count>0 ? nearest[0].probe : null),b=a;
                float w=1;
                if(nearest.Count!=0 && usage!=ReflectionProbeUsage.Simple)
                {
                    if(nearest.Count>1)
                    {
                        b=Index(nearest[1].probe);
                        w=Mathf.Clamp01(nearest[0].weight/Mathf.Max(1e-6f,nearest[0].weight+nearest[1].weight));
                    }
                    else if(usage==ReflectionProbeUsage.BlendProbesAndSkybox && nearest[0].weight<0.99999f)
                    {
                        b=Index(null);
                        w=Mathf.Clamp01(nearest[0].weight);
                    }
                }
                return new Vector2(a<0 || b<0 ? -1 : a+4*b,w);
            }

            public void Add(Binding binding,int type,Vector2 pair)
            {
                var value=type>0 && pair.x>=0 ? new Vector4(type,pair.x,pair.y,0) : Vector4.zero;
                // The common case is a single aircraft palette shared across
                // parts. Never let an unrelated renderer overwrite its probe.
                if(receivers.TryGetValue(binding,out var previous) &&
                    (previous.x!=value.x || previous.y!=value.y || Mathf.Abs(previous.z-value.z)>0.02f))
                    value=Vector4.zero;
                receivers[binding]=value;
            }

            public bool Submit(CommandBuffer cmd,RayTracingShader trace)
            {
                Texture fallback=Usable(cubes[0]) ? cubes[0] : count>1 ? cubes[1] : null;
                if(!fallback)return false;
                int accepted=0;
                foreach(var pair in receivers)
                {
                    if(pair.Value.x>0)accepted++;
                    if(pair.Key.receiver.Equals(pair.Value))continue;
                    pair.Key.hit.SetVector("_WTReceiver",pair.Value);
                    pair.Key.receiver=pair.Value;
                }
                if(!reported)
                {
                    Debug.Log("[SPGraphics] Opaque probe slots="+count+" receivers="+accepted+"/"+receivers.Count);
                    reported=true;
                }
                for(int i=0;i<cubes.Length;i++)
                {
                    if(i>=count || !Usable(cubes[i]))cubes[i]=fallback;
                    probes[i]=null;
                }
                // The structure shaders limit their probe by diffuse sky.
                // Reconstruct the six cardinal lobes in the working space.
                var sh=RenderSettings.ambientProbe;
                sh.Evaluate(axes,sky);
                bool gamma=QualitySettings.activeColorSpace==ColorSpace.Gamma;
                for(int i=0;i<6;i++)ambient[i]=gamma ? sky[i].gamma : sky[i];
                return Bind(cmd,trace);
            }

            // The near view uses the same TLAS and probe slots prepared for
            // the world. Do not resolve probes or modify hit materials twice.
            public bool Bind(CommandBuffer cmd,RayTracingShader trace)
            {
                for(int i=0;i<cubes.Length;i++)
                {
                    if(!Usable(cubes[i]))return false;
                    cmd.SetRayTracingTextureParam(trace,cubeNames[i],cubes[i]);
                }
                cmd.SetRayTracingVectorArrayParam(trace,"_SPGProbeData",data);
                cmd.SetRayTracingVectorArrayParam(trace,"_SPGAmbient",ambient);
                return true;
            }
        }

        ProbeTable probeTable;
        public void ReleaseProbes() { probeTable=null; }

        static int ReceiverClass(Binding b)
        {
            if(!b.source || !b.hit)return 0;
            if(b.palette)return 1;
            if(b.shader=="Standard")
            {
                // These features move the visible sample or replace the probe.
                // Avoid subtracting lighting that cannot be reconstructed.
                if(b.source.IsKeywordEnabled("_GLOSSYREFLECTIONS_OFF") ||
                    b.source.IsKeywordEnabled("_PARALLAXMAP") ||
                    b.source.IsKeywordEnabled("_NORMALMAP") || b.probeOcclusion)
                    return 0;
                return 1;
            }
            if(b.shader=="SPGraphics/Structure")
            {
                // Structure applies StockSky only below role 4.5. At the
                // exact fractional boundary the glass and hull masks overlap.
                if(b.structureRole==4.5f)return 0;
                if(b.structureRole>4.5f)return 6;
                return b.structureRole>=3.5f ? 3 : 2;
            }
            if(b.shader=="SPGraphics/Airfield")return b.values.finish.x==12 ? 5 : 4;
            return 0;
        }

        public bool BindProbes(CommandBuffer cmd,RayTracingShader trace,Vector3 localCentre,bool reuse)
        {
            if(reuse)return probeTable!=null && probeTable.Bind(cmd,trace);
            if(probeTable==null)probeTable=new ProbeTable();
            probeTable.Begin(localCentre);
            foreach(var layout in layouts)
            {
                if(layout.excluded || !layout.owner || layout.entry==null || layout.entry.fixture || layout.entry.suspended)continue;
                Vector2 pair=new Vector2(-1,0);
                bool resolved=false;
                for(int i=0;i<layout.count;i++)
                {
                    var b=observed[layout.start+i].binding;
                    if(b==null || !b.hit)continue;
                    int type=ReceiverClass(b);
                    if(type>0 && !resolved)
                    {
                        pair=probeTable.Resolve(layout.owner);
                        resolved=true;
                    }
                    probeTable.Add(b,type,pair);
                }
            }
            return probeTable.Submit(cmd,trace);
        }
    }
}
