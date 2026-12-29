using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

// The persistent acceleration structure is shared by the static cache, moving
// receivers and the wave pass. No readback or scene-wide search in Prepare.
internal sealed partial class DxrTerrain
{
    sealed class Entry
    {
        public Renderer source;
        public MeshRenderer proxy, relative;
        public SkinPose skin;
        public Mesh mesh;
        public Material[] surfaces;
        public int submeshes, triangles, parents;
        public uint tint, opaqueMask, cutouts;
        public bool mobile,deforming,suspended,beacon,fixture;
        public Bounds meshBounds;
        public Shape shape;
        public int motionKey, motionFrame=-1;
        public uint InstanceId { get { return (tint!=0 ? tint : (uint)motionKey) | (mobile ? MovingId : 0u); } }
        public Matrix4x4 previousModel;

        // Mesh objects can lose or gain streams without changing identity.
        int vertices;
        bool uv,colours;

        public void RecordLayout(Mesh m,int count)
        {
            vertices=m.vertexCount;
            submeshes=m.subMeshCount;
            triangles=count;
            uv=m.HasVertexAttribute(VertexAttribute.TexCoord0);
            colours=m.HasVertexAttribute(VertexAttribute.Color);
        }

        public bool SameLayout(Mesh m,int count)
        {
            return vertices==m.vertexCount && submeshes==m.subMeshCount && triangles==count &&
                uv==m.HasVertexAttribute(VertexAttribute.TexCoord0) && colours==m.HasVertexAttribute(VertexAttribute.Color);
        }
    }
    readonly List<Entry> entries = new List<Entry>();
    readonly Dictionary<Renderer,Entry> previous = new Dictionary<Renderer,Entry>();
    readonly List<GameObject> retiredObjects = new List<GameObject>();
    Geometry sceneGeometry;
    RenderTexture incident, mirror, live, geometry, seaLight, seaSurface;
    internal Material denoiser;
    internal bool temporal;
    internal ReconstructionPass reconstruction;
    internal RayTracingShader materialRays;
    RenderTexture history, historyGuide;
    RenderTexture planeLive,planeGuide;
    internal Vector3 PlaneBasisZ { get; private set; }
    readonly Matrix4x4[] motion=new Matrix4x4[513];
    Camera historyCamera;
    int historyFrame=-1, historyQuality;
    bool historyMaterials,historyFailed,historyNearOnly;
    int historySteps;

    // Live GI and sea receivers still supply primary depth, guides and
    // sunlight when the diffuse and occlusion sliders are both zero.
    static int DiffuseSteps(LightingProfile cfg)
    {
        return cfg.RayBounce>0 ? (cfg.SecondBounce ? 2 : 1) : cfg.RayOcclusion>0 ? 0 : -1;
    }
    Vector3 oldEye,oldCentre,oldForward,oldUp,oldSun;
    float oldDay,oldRange,oldFov;
    internal int age,tracked;
    int samplePhase;
    static readonly int FilterTemp=Shader.PropertyToID("_SPGLiveTemp");
    static readonly int FilterStride=Shader.PropertyToID("_SPGStride");
    Material boundOcean;
    bool frameFailed, mirrorReported;
    public bool MirrorActive { get; private set; }
    public bool LiveActive { get; private set; }
    // The scene can be ready before its first onPreRender after a resize.
    internal bool CanTrace { get { return Active && !frameFailed && Instances>0; } }
    public int MovingCount { get; private set; }
    public bool Dirty { get; private set; }
    public int Frames { get; private set; }

    // Optional integration in ViewDistance. Uses the same up-to-date mobile scene.
    partial void TraceLocal(Camera cam, Vector3 localCentre);

    // Instance ID zero denotes the terrain radiance atlas. Reserve a marker
    // above three 7-bit colour channels for objects that the atlas cannot resolve.
    static uint PackTint(Color c)
    {
        return (1u<<21) | ((uint)Mathf.RoundToInt(Mathf.Clamp01(c.r)*127)<<14) |
            ((uint)Mathf.RoundToInt(Mathf.Clamp01(c.g)*127)<<7) | (uint)Mathf.RoundToInt(Mathf.Clamp01(c.b)*127);
    }

    void DisposeScene(bool keepEmpty)
    {
        ReleaseGlass();
        if (sceneGeometry!=null) sceneGeometry.Dispose();
        sceneGeometry=null;
        relativeInstances=0;
        relativeDirty=relativeReady=relativeWanted=false;
        // With no candidates and no land instances every retained tile
        // is a negative result with no Unity object or acceleration handle.
        if(!keepEmpty)ReleaseLand();
        Retired+=entries.Count;
        snapshot=null;
        entries.Clear();
        shapes.Begin();
        previous.Clear();
        retiredObjects.Clear(); // Geometry owns the entire proxy hierarchy.
        candidates.Clear();
        fixtureCandidates.Clear();
        distant.Clear();
        if(!keepEmpty)
        {
            hidden.Clear();
            incomplete.Clear();
        }
        knownMobile.Clear();
        ReleaseSkins();
        if(!keepEmpty)excludedCandidates.Clear();
        newRenderers.Clear();
        relight=recast=Repaint=false;
        MovingCount=0;
        Dirty=false;
    }

    // The atlas uses sea level as its vertical origin. At altitude, rounding
    // a position to that frame can move a grazing hit outside the raster
    // depth interval. Keep an additional transform of each mobile instance
    // in a disjoint ray mask. Both lenses share this one world-camera anchor.
    // Bits 0..2 are normal static, moving and camera-relative geometry.
    // The parallel bits 3..5 are visible only to reflected object rays.
    // Keep this mapping in sync with SurfaceRay.hlsl.
    internal static uint SceneMask(bool mobile,bool relative,bool fixture)
    {
        uint mask=relative ? 4u : mobile ? 2u : 1u;
        return fixture ? mask<<3 : mask;
    }
    int relativeInstances;
    bool relativeDirty,relativeReady,relativeWanted;
    Vector3 surfaceOrigin;

    // Both opaque passes and the world RR guides use the same mask 4
    // anchor. A partial set of relative instances must never hide mask 2.
    Vector4 SurfaceEye(Vector3 position)
    {
        var local=position-surfaceOrigin;
        return new Vector4(local.x,local.y,local.z,relativeReady ? 1f : 0f);
    }

    internal static bool RelativeSurfaces(Vector3 eye,bool active)
    {
        // 512 m starts a 61 micrometre ULP. Keep the local frame across
        // small changes of altitude, including a camera switching lenses.
        float span=Mathf.Max(Mathf.Abs(eye.x),Mathf.Max(Mathf.Abs(eye.y),Mathf.Abs(eye.z)));
        return span>=(active ? 256f : 512f);
    }

    // A newly visible static layer has no tracked slots to poll. Drop a
    // pending prefetch as well, since it can predate the layer change.
    internal void CheckLayers(int captured,int current)
    {
        if(captured!=current)Dirty=true;
    }

    // Register renderers outside the camera callbacks. Creating a new
    // renderer during culling can leave it absent from the built TLAS.
    internal void SetRelativeFrame(bool surfaces,Vector3 anchor,Vector3 eye)
    {
        relativeReady=false;
        bool enable=surfaces && Active && sceneGeometry!=null && MovingCount>0 &&
            MovingCount<=MaxMovingInstances && RelativeSurfaces(eye,relativeWanted);
        if(enable && !relativeWanted)relativeDirty=true;
        relativeWanted=enable;
        // The source entry owns both transforms. Crossing a height threshold
        // stops querying and updating mask 4, without destroying and creating
        // hundreds of renderers while the GPU still reads the previous frame.
        if(!relativeWanted || relativeInstances==MovingCount)return;
        foreach(var entry in entries)
        {
            if(!entry.mobile || entry.relative || !entry.source || !entry.mesh)continue;
            var t=entry.source.transform;
            entry.relative=sceneGeometry.Add(entry.mesh,t.position-anchor,t.rotation,t.lossyScale,
                SceneMask(true,true,entry.fixture),entry.InstanceId,entry.surfaces,entry.opaqueMask,entry.cutouts,
                entry.deforming,entry.suspended,entry.parents,t);
            relativeInstances++;
            relativeDirty=true;
        }
    }

    bool SyncTransform(Entry entry, Vector3 localCentre,bool relative=false)
    {
        var t=entry.source.transform;
        var renderer=relative ? entry.relative : entry.proxy;
        var dst=renderer.transform;
        Vector3 p=t.position-localCentre;
        if(entry.parents>0)
        {
            if(!SyncProxyChain(dst,t,entry.parents,p))return false;
            sceneGeometry.scene.UpdateInstanceTransform(renderer);
            return true;
        }
        Quaternion rot=t.rotation;
        Vector3 scale=t.lossyScale;
        // Keep the last submitted transform as the reference. Sub-millimetre
        // jitter on a rebase must not schedule another static bake.
        bool samePosition=relative ? p.Equals(dst.position) : entry.mobile ? p==dst.position : (p-dst.position).sqrMagnitude<=1e-6f;
        if (samePosition && scale.Equals(dst.localScale))
        {
            // Compare the chord between equivalent unit quaternions directly.
            // A rounded dot product can hide centimetres at the end of a long arm.
            var last=dst.rotation;
            float sign=Quaternion.Dot(rot,last)<0 ? -1f : 1f;
            var delta=new Vector4(rot.x-last.x*sign,rot.y-last.y*sign,rot.z-last.z*sign,rot.w-last.w*sign);
            if(delta.sqrMagnitude==0)return false;
            var extents=entry.meshBounds.extents;
            var centre=entry.meshBounds.center;
            float side=(Vector3.Scale(extents,scale).magnitude+Vector3.Scale(centre,scale).magnitude);
            if(!relative && 4f*delta.sqrMagnitude*side*side<=1e-6f)return false;
        }
        dst.SetPositionAndRotation(p,rot);
        dst.localScale=scale;
        sceneGeometry.scene.UpdateInstanceTransform(renderer);
        return true;
    }

    void Retire(Entry entry, bool inRender=false)
    {
        if(entry.relative)
        {
            RetireProxy(entry.relative,entry.parents,inRender);
            relativeInstances--;
            relativeReady=false;
        }
        RetireProxy(entry.proxy,entry.parents,inRender);
        Retired++;
    }

    void RetireProxy(MeshRenderer renderer,int parents,bool inRender)
    {
        sceneGeometry.scene.RemoveInstance(renderer);
        var owner=ProxyOwner(renderer.transform,parents);
        // Remove the ray hit now. Unity forbids immediate destruction during
        // rendering in edit mode. Dirty schedules a refresh outside rendering.
        if (inRender) retiredObjects.Add(owner);
        else TerrainLighting.ReleaseResource(owner);
    }

    void SyncScene(Vector3 localCentre)
    {
        bool changed=relativeDirty;
        for (int i=entries.Count-1;i>=0;--i)
        {
            var entry=entries[i];
            var src=entry.source;
            if (!src || !entry.mesh)
            {
                Retire(entry,true);
                Instances--;
                Triangles-=entry.triangles;
                if (entry.mobile) MovingCount--;
                entries.RemoveAt(i);
                changed=Dirty=true;
                continue;
            }
            // Catch renderers hidden between LateUpdate and the render callback.
            bool hidden=Hidden(src);
            if(hidden && sceneGeometry.SetHidden(entry,true))
            {
                if(!entry.mobile && !entry.fixture)QueueRelight(true,src,"visibility");
                changed=true;
            }
            // A stock beacon can change state after the surface update.
            // Resynchronize the dormant proxy before making it visible.
            if(!hidden && entry.beacon && entry.suspended)
            {
                SyncTransform(entry,localCentre);
                changed|=sceneGeometry.SetHidden(entry,false);
            }
            if(entry.suspended)continue;
            if(relativeWanted && entry.relative)changed|=SyncTransform(entry,surfaceOrigin,true);
            // Script-driven scenery can move without a Rigidbody. Do not
            // consume Transform.hasChanged, which belongs to the source game.
            bool moved=SyncTransform(entry,localCentre);
            bool reshaped=entry.deforming && !entry.meshBounds.Equals(entry.mesh.bounds);
            if(reshaped)entry.meshBounds=entry.mesh.bounds;
            // GPU-writable or uncached dynamic geometry always needs a build.
            // Keep the live BLAS for a stationary, unchanged CPU mesh.
            bool dynamic=entry.deforming && (entry.shape==null || entry.shape.changed);
            changed|=moved || reshaped || dynamic;
            if(!entry.mobile && !entry.fixture && (moved || reshaped || (dynamic && entry.shape==null)))
                QueueRelight(true,src,moved ? "transform" : reshaped ? "bounds" : "dynamicMesh");
        }
        if (changed && Instances>0) sceneGeometry.scene.Build();
        relativeDirty=false;
        relativeReady=relativeWanted && relativeInstances>0 && relativeInstances==MovingCount &&
            sceneGeometry.scene.GetInstanceCount()==Instances+relativeInstances+GlassCount;
    }

    static void Free(ref RenderTexture rt)
    {
        if (rt) { rt.Release(); TerrainLighting.ReleaseResource(rt); }
        rt=null;
    }

    void ReleaseFrame()
    {
        DropHistory();
        if (boundOcean) boundOcean.SetFloat("_WTUseMirror",0);
        boundOcean=null;
        Free(ref incident);
        Free(ref mirror);
        Free(ref live);
        Free(ref geometry);
        Free(ref planeLive);
        Free(ref planeGuide);
        Free(ref seaLight);
        Free(ref seaSurface);
        LiveActive=MirrorActive=false;
    }

    void DropHistory()
    {
        Free(ref history);
        Free(ref historyGuide);
        historyCamera=null;
        age=tracked=samplePhase=0;
        historyFrame=-1;
    }

    // History confidence saturates. Sampling must continue cycling even
    // after a long uninterrupted flight reaches the age counter limit.
    static int NextPhase(int previousPhase,bool reuse)
    {
        return reuse ? 1+previousPhase%64 : 0;
    }

    // Reconstruct previous positions in eye-relative space. The world
    // origin can rebase independently of a carrier or the light atlas.
    bool BeginHistory(Camera cam,LightingProfile cfg,Vector3 eye,Vector3 centre,Vector3 sun,float day)
    {
        if(!Size(history,live.width,live.height) || !Size(historyGuide,live.width,live.height))
        {
            DropHistory();
            history=Target(live.width,live.height,RenderTextureFormat.ARGBHalf,"SPG irradiance history");
            historyGuide=Target(live.width,live.height,RenderTextureFormat.ARGBFloat,"SPG receiver history");
            history.filterMode=historyGuide.filterMode=FilterMode.Point;
        }
        Vector3 delta=(eye-oldEye)+(centre-oldCentre);
        int frame=Time.frameCount;
        bool valid=historyCamera==cam && frame==historyFrame+1 && historyQuality==cfg.RayQuality &&
            historyMaterials==cfg.MaterialGI && historySteps==DiffuseSteps(cfg) && oldRange==cfg.RayRange &&
            delta.sqrMagnitude<1024 && Vector3.Dot(cam.transform.forward,oldForward)>0.94f &&
            Vector3.Dot(cam.transform.up,oldUp)>0.94f &&
            Vector3.Dot(sun.normalized,oldSun)>0.997f && Mathf.Abs(day-oldDay)<0.045f &&
            Mathf.Abs(cam.fieldOfView-oldFov)<3f;
        age=valid?Mathf.Min(65535,age+1):0;
        motion[0]=Matrix4x4.Translate(delta);
        tracked=0;
        foreach(var e in entries)
        {
            if(e.motionKey==0 || e.suspended)continue;
            // A dynamic BLAS can move vertices independently of its transform.
            // Without a readable snapshot, neither frame proves rigid motion.
            if(e.deforming && e.shape==null)
            {
                motion[e.motionKey]=Matrix4x4.zero;
                e.motionFrame=-1;
                continue;
            }
            var model=e.proxy.transform.localToWorldMatrix;
            model.m03-=eye.x;model.m13-=eye.y;model.m23-=eye.z;
            motion[e.motionKey]=valid && e.motionFrame==historyFrame ?
                e.previousModel*model.inverse:Matrix4x4.zero;
            e.previousModel=model;
            e.motionFrame=frame;
            tracked++;
        }
        historyFrame=frame;
        historyCamera=cam;
        historyQuality=cfg.RayQuality;
        historyMaterials=cfg.MaterialGI;
        historySteps=DiffuseSteps(cfg);
        oldRange=cfg.RayRange;
        oldEye=eye;oldCentre=centre;oldSun=sun.normalized;oldDay=day;
        oldForward=cam.transform.forward;oldUp=cam.transform.up;oldFov=cam.fieldOfView;
        return valid;
    }

    Matrix4x4 oldProjection;
    Vector3 oldX,oldY,oldZ;
    void Accumulate(CommandBuffer cmd,int pass,bool valid,Vector3 x,Vector3 y,Vector3 z,
        Material filter,RenderTexture source,RenderTexture guide)
    {
        if(valid)
        {
            filter.SetMatrixArray("_SPGMotion",motion);
            filter.SetMatrix("_SPGPrevious",oldProjection);
            filter.SetVector("_SPGOldX",oldX);
            filter.SetVector("_SPGOldY",oldY);
            filter.SetVector("_SPGOldZ",oldZ);
            filter.SetFloat("_SPGBlend",Mathf.Min(0.96875f,age/(age+1f)));
            filter.SetTexture("_SPGHistory",history);
            filter.SetTexture("_SPGReceiver",historyGuide);
            cmd.Blit(source,FilterTemp,filter,pass);
            cmd.CopyTexture(FilterTemp,history);
        }
        else cmd.CopyTexture(source,history);
        cmd.CopyTexture(guide,historyGuide);
        var basis=Matrix4x4.identity;
        basis.SetColumn(0,x);basis.SetColumn(1,y);basis.SetColumn(2,z);
        oldProjection=basis.inverse;
        oldX=x;oldY=y;oldZ=z;
    }

    void FilterLive(CommandBuffer cmd,Material filter,RenderTexture source,RenderTexture guide,
        Vector3 x,Vector3 y,Vector3 z,int filterPass,int temporalPass,bool reuse,int quality)
    {
        filter.SetTexture("_SPGGuide",guide);
        filter.SetVector("_SPGSize",new Vector4(source.width,source.height,1f/source.width,1f/source.height));
        filter.SetVector("_SPGX",x);
        filter.SetVector("_SPGY",y);
        filter.SetVector("_SPGZ",z);
        cmd.GetTemporaryRT(FilterTemp,source.width,source.height,0,FilterMode.Point,
            RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
        cmd.SetGlobalFloat(FilterStride,1);
        cmd.Blit(source,FilterTemp,filter,filterPass);
        // Grow the footprint on Ultra only. Lower tiers already
        // have much larger pixels in the lighting buffer.
        cmd.SetGlobalFloat(FilterStride,quality==3?4:2);
        cmd.Blit(FilterTemp,source,filter,filterPass);
        if(temporalPass>=0)Accumulate(cmd,temporalPass,reuse,x,y,z,filter,source,guide);
        cmd.SetGlobalFloat(FilterStride,0);
        cmd.ReleaseTemporaryRT(FilterTemp);
        cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    static bool Size(RenderTexture rt, int w, int h)
    {
        return rt && rt.width==w && rt.height==h && rt.IsCreated();
    }

    void Resize(int width, int height, int level, bool rays, bool diffuse, bool sharp)
    {
        int divisor=level==3 ? 2 : level==2 ? 3 : 4;
        int w=Mathf.Max(1,(width+divisor-1)/divisor);
        int h=Mathf.Max(1,(height+divisor-1)/divisor);
        // Keep GI resolution independent of the reflection budget.
        int rw=sharp ? width : w, rh=sharp ? height : h;
        if (!rays || !Size(incident,rw,rh) || !Size(mirror,rw,rh))
        {
            Free(ref incident);
            Free(ref mirror);
            if (rays)
            {
                incident=new RenderTexture(rw,rh,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear)
                    { name="WT wave rays", hideFlags=HideFlags.HideAndDontSave, filterMode=FilterMode.Point };
                if (!incident.Create()) throw new InvalidOperationException("Missing wave target");
                mirror=Target(rw,rh,RenderTextureFormat.ARGBHalf,"WT ray reflections");
            }
        }
        int grid=level==3 ? 256 : level==2 ? 192 : 128;
        if (!diffuse || !Size(seaLight,grid,grid) || !Size(seaSurface,grid,grid))
        {
            Free(ref seaLight);
            Free(ref seaSurface);
            if (diffuse)
            {
                seaLight=Target(grid,grid,RenderTextureFormat.ARGBHalf,"WT live water");
                seaSurface=Target(grid,grid,RenderTextureFormat.RGFloat,"WT water shadow");
            }
        }
        w=(w+1)/2;
        h=(h+1)/2;
        if (!diffuse || !Size(live,w,h) || !Size(geometry,w,h))
        {
            Free(ref live);
            Free(ref geometry);
            if (diffuse)
            {
                live=Target(w,h,RenderTextureFormat.ARGBHalf,"WT live bounce");
                geometry=Target(w,h,RenderTextureFormat.ARGBFloat,"WT live depth and guides");
                live.filterMode=geometry.filterMode=FilterMode.Point;
            }
        }
    }

    // The composite reads the sea grid only within four metres of sea
    // level. Use its per-eye ray basis, including asymmetric projections.
    // A side plane may reject the whole box, never just its centre.
    static bool BeyondSeaPlane(Vector3 n,Vector3 forward,Vector3 toBox)
    {
        if(Vector3.Dot(n,forward)<0)n=-n;
        float radius=385*(Mathf.Abs(n.x)+Mathf.Abs(n.z))+5*Mathf.Abs(n.y);
        return Vector3.Dot(n,toBox)<-radius;
    }

    static bool SeaVisible(Vector3 eye,Vector3 x,Vector3 y,Vector3 z,Vector4 grid)
    {
        Vector3 toBox=new Vector3(grid.x+384,0,grid.y+384)-eye;
        return !BeyondSeaPlane(Vector3.Cross(x,y),z,toBox) &&
               !BeyondSeaPlane(Vector3.Cross(y,z-x),z,toBox) &&
               !BeyondSeaPlane(Vector3.Cross(y,z+x),z,toBox) &&
               !BeyondSeaPlane(Vector3.Cross(x,z-y),z,toBox) &&
               !BeyondSeaPlane(Vector3.Cross(x,z+y),z,toBox);
    }

    // Share the scene and input values, but never mutate one shader's
    // bindings between live, sea and deferred mirror dispatches.
    void BindLighting(RayTracingShader rays,RenderTexture atlas,Vector4 map,Vector4 eye,
        Vector3 direction,int gamma,int steps)
    {
        rays.SetShaderPass("WTBounce");
        rays.SetAccelerationStructure("_WTScene",sceneGeometry.scene);
        rays.SetTexture("_WTLight",atlas);
        rays.SetVector("_WTMap",map);
        rays.SetVector("_WTLightDir",direction);
        rays.SetVector("_WTEye",eye);
        rays.SetInt("_WTGamma",gamma);
        rays.SetInt("_WTDiffuseSteps",steps);
    }

    // Native shares its guide across the two contiguous desktop frusta.
    // With a separate RR plane guide each dispatch starts at its own lens.
    internal static Vector4 LiveNear(Camera world,Camera plane,bool separate)
    {
        float first=world.nearClipPlane;
        if(!FlightCameraPair.Lighting(world,plane))return new Vector4(first,0,0,0);
        float close=plane.nearClipPlane;
        return new Vector4(separate ? first : close,close,0,0);
    }

    // Called for the world camera only, after camera cuts and upscaler resizing.
    public void Prepare(CommandBuffer cmd, Camera cam, Material apply, Material ocean, Renderer water,
        RenderTexture atlas, LightingProfile cfg, Vector3 eye, Vector3 x, Vector3 y, Vector3 z,
        Vector3 sun, float daylight, float extent, Vector3 centre, Vector3 localCentre, Camera plane, Material planeFilter,
        bool desktop)
    {
        apply.SetFloat("_WTUseLive",0);
        if (water) ocean.SetFloat("_WTUseMirror",0);
        if (frameFailed) return;
        try
        {
            int pass=water ? ocean.FindPass("DXR_WAVES") : -1;
            bool rays=mirrorRays && cfg.RayReflections && cfg.ReflectionStrength>0 && pass>=0 && eye.y>0 &&
                eye.y<cfg.SurfaceRange*1000 && water.enabled;
            bool diffuse=cfg.RayQuality>0 && cfg.LiveGI;
            // Static illumination and world shadows still use the scene when
            // both view-dependent effects are off. A moving bridge may have
            // no rigid body and cannot wait for the next overhead capture.
            surfaceOrigin=cam.transform.position;
            SyncScene(localCentre);
            mistCamera=!cam.stereoEnabled && Instances>0 ? cam : null;
            mistCentre=localCentre;
            mistFrame=Time.frameCount;
            FlushMist();
            if((desktop || (water && !cam.stereoEnabled)) && photo!=null && photo.Queued && !photo.Designer && Instances>0)
                SubmitPhoto(cam,eye,x,y,z,extent);
            if (!rays && !diffuse) { if (MirrorActive || LiveActive) ReleaseFrame(); return; }
            if (Instances==0) { ReleaseFrame(); return; }
            TraceLocal(cam,localCentre);
            var target=cam.targetTexture;
            Resize(target ? target.width : cam.pixelWidth,target ? target.height : cam.pixelHeight,
                cfg.RayQuality==0 ? 3 : cfg.RayQuality,rays,diffuse,cfg.SharpReflections);
            bool reconstruct=reconstruction!=null && reconstruction.backend==3 &&
                reconstruction.camera==cam && reconstruction.recorded==Time.frameCount;
            int steps=DiffuseSteps(cfg);
            bool unified=CanUnify(cfg) && cam==worldSurfaces.camera;
            int filterPass=!unified && diffuse && steps>=0 && denoiser ? denoiser.FindPass("SPG_FILTER"):-1;
            // RR reconstructs the world before CameraPlane is drawn. Only
            // the later lens needs our GI history in this mode.
            bool nearOnly=!unified && reconstruct && diffuse && plane && planeFilter && NearReceiver(plane);
            PlaneBasisZ=z;
            if(!nearOnly || !Size(planeLive,live.width,live.height) || !Size(planeGuide,live.width,live.height))
            {
                Free(ref planeLive);
                Free(ref planeGuide);
                if(nearOnly)
                {
                    planeLive=Target(live.width,live.height,RenderTextureFormat.ARGBHalf,"SPG plane bounce");
                    planeGuide=Target(live.width,live.height,RenderTextureFormat.ARGBFloat,"SPG plane guides");
                    planeLive.filterMode=planeGuide.filterMode=FilterMode.Point;
                }
            }
            int temporalPass=filterPass>=0 && (!reconstruct || nearOnly) && temporal && !historyFailed && !cam.stereoEnabled &&
                !cam.orthographic && SystemInfo.copyTextureSupport!=CopyTextureSupport.None ?
                denoiser.FindPass("SPG_TEMPORAL"):-1;
            int previousPhase=samplePhase;
            if(historyNearOnly!=nearOnly)
            {
                DropHistory();
                historyNearOnly=nearOnly;
            }
            bool reuse=false;
            if(temporalPass>=0)
            {
                try { reuse=BeginHistory(cam,cfg,eye,centre,sun,daylight); }
                catch(Exception ex)
                {
                    historyFailed=true;
                    temporalPass=-1;
                    DropHistory();
                    Debug.LogWarning("[SPGraphics] Using spatial GI only. "+ex.Message);
                }
            }
            else if(history || historyGuide)DropHistory();
            var map=new Vector4(2*extent,cfg.RayRange,
                cfg.RayQuality==3 ? 12 : cfg.RayQuality==2 ? 8 : 4,atlas.width);
            var observer=new Vector4(eye.x,eye.y,eye.z,daylight);
            Vector3 direction=sun.normalized;
            int gamma=QualitySettings.activeColorSpace==ColorSpace.Gamma ? 1 : 0;
            boundOcean=water ? ocean : null;
            if (rays)
            {
                cmd.SetRayTracingShaderPass(mirrorRays,"WTBounce");
                cmd.SetRayTracingAccelerationStructure(mirrorRays,"_WTScene",sceneGeometry.scene);
                cmd.SetRayTracingTextureParam(mirrorRays,"_WTLight",atlas);
                cmd.SetRayTracingVectorParam(mirrorRays,"_WTMap",map);
                cmd.SetRayTracingVectorParam(mirrorRays,"_WTLightDir",direction);
                cmd.SetRayTracingVectorParam(mirrorRays,"_WTEye",observer);
                cmd.SetRayTracingIntParam(mirrorRays,"_WTGamma",gamma);
                cmd.SetRenderTarget(incident);
                cmd.ClearRenderTarget(true,true,Color.clear);
                cmd.DrawRenderer(water,ocean,0,pass);
                cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                cmd.SetRayTracingTextureParam(mirrorRays,"_WTIncident",incident);
                cmd.SetRayTracingTextureParam(mirrorRays,"_WTMirrorOut",mirror);
                cmd.DispatchRays(mirrorRays,"WTMirror",(uint)mirror.width,(uint)mirror.height,1,null);
                ocean.SetTexture("_WTRayMirror",mirror);
                ocean.SetFloat("_WTUseMirror",1);
                if (cfg.RayQuality==0 && !mirrorReported)
                {
                    Debug.Log("[WT DXR] Reflection only submitted, GI off, instances="+Instances);
                    mirrorReported=true;
                }
            }
            if (diffuse)
            {
                BindLighting(shader,atlas,map,observer,direction,gamma,steps);
                shader.SetVector("_WTX",x);
                shader.SetVector("_WTY",y);
                shader.SetVector("_WTZ",z);
                shader.SetVector("_SPGLiveNear",desktop ? LiveNear(cam,plane,nearOnly) : Vector4.zero);
                // RR owns its own history. With a fixed phase every frame
                // presents the same GI outliers as if they were texture.
                bool rrSamples=reconstruct && !cam.stereoEnabled && !cam.orthographic;
                samplePhase=NextPhase(rrSamples ? previousPhase : samplePhase,reuse || rrSamples);
                shader.SetInt("_SPGPhase",samplePhase);
                shader.SetInt("_SPGReconstruct",rrSamples?1:0);
                shader.SetTexture("_WTLiveOut",live);
                shader.SetTexture("_WTLiveSurface",geometry);
                bool sunWeight=apply.GetVector("_TerrainStrength").z>0;
                bool lighting=steps>=0 || sunWeight;
                int cells=seaLight.width;
                const float width=768;
                float step=width/cells;
                // Use world cell numbers for the ray sequence even when
                // the acceleration structure moves to a new local centre.
                float column=Mathf.Round((centre.x+eye.x)/step)-cells/2;
                float row=Mathf.Round((centre.z+eye.z)/step)-cells/2;
                var grid=new Vector4(column*step-centre.x,row*step-centre.z,step,1f/width);
                float waterWeight=lighting && seaRays && eye.y<570 && SeaVisible(eye,x,y,z,grid) ?
                    1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(380,570,eye.y)) : 0;
                if(lighting && !unified)shader.Dispatch("WTLive",live.width,live.height,1);
                if(lighting && nearOnly)
                {
                    // RR samples a jittered world. The later camera needs
                    // stable depth, sun visibility and a separate filter.
                    var p=cam.nonJitteredProjectionMatrix;
                    PlaneBasisZ=cam.transform.forward+x*p.m02+y*p.m12;
                    shader.SetVector("_SPGPlaneZ",new Vector4(PlaneBasisZ.x,PlaneBasisZ.y,PlaneBasisZ.z,plane.farClipPlane));
                    // RR continues sampling after a cut. The later camera
                    // can only vary its samples while its own history is valid.
                    shader.SetInt("_SPGPlanePhase",NextPhase(previousPhase,reuse));
                    shader.SetTexture("_SPGPlaneOut",planeLive);
                    shader.SetTexture("_SPGPlaneGuide",planeGuide);
                    shader.Dispatch("SPGPlaneLive",planeLive.width,planeLive.height,1);
                }
                if(waterWeight>0)
                {
                    BindLighting(seaRays,atlas,map,observer,direction,gamma,steps);
                    seaRays.SetVector("_WTGrid",grid);
                    seaRays.SetVector("_SPGSeaCell",new Vector4(column,row,sunWeight?1:0,0));
                    seaRays.SetTexture("_WTSeaOut",seaLight);
                    seaRays.SetTexture("_WTSeaHeight",seaSurface);
                    seaRays.Dispatch("WTSea",cells,cells,1);
                }
                var view=reconstruction;
                if(view!=null && view.camera==cam && view.guides && view.recorded==Time.frameCount)
                {
                    // Keep material guides outside TerrainGI's UAV budget.
                    var draw=view.render;
                    view.DrawDistant(distant);
                    draw.SetRayTracingShaderPass(materialRays,"WTBounce");
                    draw.SetRayTracingAccelerationStructure(materialRays,"_WTScene",sceneGeometry.scene);
                    draw.SetRayTracingVectorParam(materialRays,"_WTEye",eye);
                    draw.SetRayTracingVectorParam(materialRays,"_SPGRelativeEye",SurfaceEye(cam.transform.position));
                    draw.SetRayTracingVectorParam(materialRays,"_WTMap",new Vector4(2*extent,cfg.RayRange,
                        view.viewToClip.m22,view.viewToClip.m23));
                    draw.SetRayTracingVectorParam(materialRays,"_WTX",x);
                    draw.SetRayTracingVectorParam(materialRays,"_WTY",y);
                    draw.SetRayTracingVectorParam(materialRays,"_WTZ",z);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGDepth",view.depth);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGFarPaint",view.farPaint);
                    // Reuse the displaced wave and visibility buffers already drawn for WT.
                    draw.SetRayTracingVectorParam(materialRays,"_SPGWaveSize",rays ?
                        new Vector4(incident.width,incident.height,1,0):Vector4.zero);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGWave",rays?incident:view.color);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGMirror",rays?mirror:view.color);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGDiffuse",view.diffuse);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGSpecular",view.specular);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGNormal",view.normal);
                    draw.SetRayTracingTextureParam(materialRays,"_SPGDistance",view.distance);
                    draw.DispatchRays(materialRays,"SPGMaterials",(uint)view.color.width,(uint)view.color.height,1,null);
                    view.EndGuides();
                }
                if(filterPass>=0)
                {
                    FilterLive(cmd,denoiser,live,geometry,x,y,z,filterPass,
                        nearOnly ? -1 : temporalPass,reuse,cfg.RayQuality);
                    if(nearOnly)
                        FilterLive(cmd,planeFilter,planeLive,planeGuide,x,y,PlaneBasisZ,
                            filterPass,temporalPass,reuse,cfg.RayQuality);
                }
                apply.SetVector("_WTGrid",grid);
                apply.SetFloat("_WTSeaWeight",waterWeight);
                apply.SetTexture("_WTSeaLight",seaLight);
                apply.SetTexture("_WTSeaSurface",seaSurface);
                if(!unified)BindLive(apply,temporalPass>=0 && !reconstruct ? history : live,
                    temporalPass>=0 ? history : nearOnly ? planeLive : live,lighting);
            }
            LiveActive=diffuse;
            MirrorActive=rays;
            Frames++;
        }
        catch (Exception e)
        {
            cmd.Clear();
            frameFailed=true;
            ReleaseFrame();
            Debug.LogWarning("[WT DXR] " + (cfg.RayQuality>0 ? "Using cached GI: " : "Using standard reflections: ")+e);
        }
    }
}
