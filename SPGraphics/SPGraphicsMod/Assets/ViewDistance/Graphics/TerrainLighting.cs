using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Desktop flight renders the interval in front of the world near plane
// through the stock lens's second camera. It can change without a new world.
internal static class FlightCameraPair
{
    static readonly Type Lens=SgModUi.GameUi.FindType("Assets.Scripts.Airport.CameraScript");
    static readonly System.Reflection.FieldInfo Plane=Lens?.GetField("CameraPlane");

    internal static Camera FindPlane(Camera world)
    {
        var lens=world && Plane!=null ? world.GetComponent(Lens) : null;
        return lens ? Plane.GetValue(lens) as Camera : null;
    }

    internal static bool Lighting(Camera world,Camera plane)
    {
        return DxrTerrain.Paired(world,plane) && plane.cullingMask!=0 && !plane.targetTexture &&
            plane.clearFlags==CameraClearFlags.Depth && Mathf.Abs(plane.farClipPlane-world.nearClipPlane)<=.001f;
    }
}

// Keep camera depth flags while any SPGraphics pass uses them. Ownership
// starts at the first request for each bit, not at camera creation. Unrelated
// flags and flags already set on entry belong to the camera or other mods.
internal sealed class CameraDepthRequest
{
    sealed class State
    {
        internal int depth, motion;
        internal DepthTextureMode added;
    }
    static readonly Dictionary<Camera,State> states=new Dictionary<Camera,State>();
    Camera camera;
    DepthTextureMode mask;

    internal void Require(Camera target,DepthTextureMode bits)
    {
        bits&=DepthTextureMode.Depth|DepthTextureMode.MotionVectors;
        if(!target || bits==DepthTextureMode.None){Release();return;}
        if(camera!=target || mask!=bits)
        {
            Release();
            if(!states.TryGetValue(target,out var state))states.Add(target,state=new State());
            camera=target;
            mask=bits;
            DepthTextureMode first=DepthTextureMode.None;
            if((bits&DepthTextureMode.Depth)!=0 && state.depth++==0)first|=DepthTextureMode.Depth;
            if((bits&DepthTextureMode.MotionVectors)!=0 && state.motion++==0)first|=DepthTextureMode.MotionVectors;
            state.added|=first&~target.depthTextureMode;
        }
        if((target.depthTextureMode&bits)!=bits)target.depthTextureMode|=bits;
    }

    internal void Release()
    {
        if(ReferenceEquals(camera,null))return;
        var state=states[camera];
        DepthTextureMode last=DepthTextureMode.None;
        if((mask&DepthTextureMode.Depth)!=0 && --state.depth==0)last|=DepthTextureMode.Depth;
        if((mask&DepthTextureMode.MotionVectors)!=0 && --state.motion==0)last|=DepthTextureMode.MotionVectors;
        if(camera && (last&state.added)!=0)camera.depthTextureMode&=~(last&state.added);
        state.added&=~last;
        if(state.depth==0 && state.motion==0)states.Remove(camera);
        camera=null;
        mask=DepthTextureMode.None;
    }
}

internal sealed partial class DxrTerrain
{
    // The plane is drawn after RR. Keep its filtered result independent
    // of the lighting input submitted to the world reconstruction.
    // The live samplers are not ShaderLab properties on either provider.
    RenderTexture publishedLight;

    void BindLiveTextures(Material target,RenderTexture light,RenderTexture guide)
    {
        target.SetTexture("_WTLiveLight",light);
        target.SetTexture("_WTLiveDepth",guide);
        target.SetVector("_WTLiveSize",new Vector4(light.width,light.height,1f/light.width,1f/light.height));
    }

    void BindLive(Material target,RenderTexture light,RenderTexture planeLight,bool lighting)
    {
        BindLiveTextures(target,light,geometry);
        // RR can request material guides even with all lighting weights zero.
        target.SetFloat("_WTUseLive",lighting?1:0);
        publishedLight=lighting ? planeLight : null;
    }

    internal void InvalidateLiveBinding() { publishedLight=null; }

    internal bool BindPlaneLight(Material target)
    {
        if(!LiveActive || !CanTrace || !publishedLight || !publishedLight.IsCreated() ||
            !Size(planeGuide ? planeGuide : geometry,publishedLight.width,publishedLight.height))return false;
        BindLiveTextures(target,publishedLight,planeGuide ? planeGuide : geometry);
        return true;
    }
}

// A single, world-locked layer of radiance and depth, including off-screen terrain.
// Update outside camera callbacks. No per-frame scene traversal or CPU readback.
public sealed partial class TerrainLighting
{
    // This colour/depth map outlives a frame. A moving aircraft belongs
    // only in live geometry. Never retain its silhouette in the terrain.
    readonly List<Renderer> suppressed=new List<Renderer>();
    readonly List<Renderer> children=new List<Renderer>();

    void HideForAtlas(Renderer r)
    {
        if(!r || !r.enabled || r.forceRenderingOff)return;
        suppressed.Add(r);
        r.forceRenderingOff=true;
    }

    void CaptureAtlas(Renderer water)
    {
        var previous=RenderTexture.active;
        try
        {
            HideForAtlas(water);
            foreach(var body in UnityEngine.Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
            {
                if(!body)continue;
                body.GetComponentsInChildren(false,children);
                foreach(var r in children)HideForAtlas(r);
            }
            overhead.Render();
        }
        finally
        {
            RenderTexture.active=previous;
            foreach(var r in suppressed)if(r)r.forceRenderingOff=false;
            suppressed.Clear();
            children.Clear();
        }
    }

    internal static void ReleaseResource(UnityEngine.Object resource)
    {
        if (!resource) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(resource);
        else UnityEngine.Object.DestroyImmediate(resource);
    }

    public int Status()
    {
        return (Active?1:0) | (Active && dxr.Active?2:0) | (dxr.LiveActive?4:0) |
               (dxr.MirrorActive?8:0) | (dxr.SunField?16:0) | (dxr.MovingCount<<8);
    }

    const CameraEvent Stage = CameraEvent.AfterForwardOpaque;
    const float Ceiling = 9200f, SpanY = 10240f;
    static readonly int Indirect = Shader.PropertyToID("_WTIndirect");
    static readonly int SunMap = Shader.PropertyToID("_SPWorldSunV1");
    static readonly int SunEye = Shader.PropertyToID("_SPWorldSunEyeV1");
    static readonly int SunSlope = Shader.PropertyToID("_SPWorldSunSlopeV1");
    CommandBuffer publishSun, endSun;
    Camera source, overhead;
    Camera partner;
    // Only enabled by DirectSR on the verified DX12 Multi Pass world stack.
    internal bool xrWorld;
    // The two disabled world cameras are rendered sequentially. Reuse the TLAS,
    // atlas and transient ray targets, never a screen-space history.
    internal void SetPartner(Camera other)
    {
        if(other==partner)return;
        if(other)ReleasePlaneLight();
        if(partner)
        {
            if(rays!=null)partner.RemoveCommandBuffer(Stage,rays);
            if(publishSun!=null)
            {
                partner.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque,publishSun);
                partner.RemoveCommandBuffer(CameraEvent.AfterEverything,endSun);
            }
        }
        partner=other;
        if(!partner || rays==null)return;
        partner.AddCommandBuffer(Stage,rays);
        if(publishSun!=null)
        {
            partner.AddCommandBuffer(CameraEvent.BeforeForwardOpaque,publishSun);
            partner.AddCommandBuffer(CameraEvent.AfterEverything,endSun);
        }
    }
    RenderTexture atlas;
    CommandBuffer rays;
    Material material;
    Vector3 centre, lastSun, origin;
    float extent, daylight, nextRefresh;
    double previousTick;
    int previousFrame=-1;
    bool deferred;
    public int DeferredRefreshes { get; private set; }
    int tier;
    readonly CameraDepthRequest depthRequest=new CameraDepthRequest();
    readonly CameraDepthRequest planeLightDepth=new CameraDepthRequest();
    internal Shader nearLighting;
    Camera planeCamera;
    CommandBuffer planeLight;
    Material planeMaterial;
    int planePass=-1;
    bool planeLightFailed;
    Vector3 liveEye;
    Matrix4x4 liveProjection;
    bool failed;
    internal void ResetFailure()
    {
        failed=false;
        planeLightFailed=false;
        dxr.ResetFailure();
    }
    internal readonly DxrTerrain dxr = new DxrTerrain();
    bool preferDXR, includeLive, materials;
    Material oceanMaterial;
    Renderer oceanRenderer;
    LightingProfile settings;
    float lastRange;
    public bool Active { get { return rays != null && tier > 0; } }
    internal bool Failed { get { return failed; } }
    internal bool AcceptsOcean(Camera cam,Material water)
    {
        return !failed && water && cam==source && water==oceanMaterial && oceanRenderer && atlas && atlas.IsCreated();
    }

    internal bool BindSeaFloor(Material target)
    {
        if(!AcceptsOcean(source,oceanMaterial) || !(extent>0))return false;
        var centreLocal=centre-origin;
        target.SetVector("_BeamBed",new Vector4(centreLocal.x,centreLocal.z,.5f/extent,Ceiling));
        target.SetFloat("_BeamSpan",SpanY);
        target.SetTexture("_BeamFloor",atlas,RenderTextureSubElement.Depth);
        return true;
    }
    int preparedFrame=-1;
    internal bool PreparedFor(Camera cam,LightingProfile profile)
    {
        return !failed && Active && preparedFrame==Time.frameCount && source==cam &&
               settings==profile && tier==LightingProfile.QualityUltra && !oceanRenderer;
    }
    internal bool CanGuide { get { return Active && settings!=null && settings.LiveGI && dxr.CanTrace; } }

    // Keep the provider profile intact. A live scene with zero GI weights
    // can still export RR guides, but a cached-only scene has no such consumer.
    static int EffectiveTier(LightingProfile cfg)
    {
        return !cfg.LiveGI && cfg.RayBounce<=0 && cfg.RayOcclusion<=0 && cfg.RaySun<=0
            ? 0 : cfg.RayQuality;
    }

    // The overhead colour and static irradiance maps cover the same area.
    // Move by whole cells on both grids. The common cell counts are
    // gcd(1536,512), gcd(1024,320) and gcd(512,192). Reflection-only
    // mode can switch to the highest tier without rebuilding the atlas.
    static Vector3 CacheCentre(Vector3 eye,float sea,float radius,int quality,int atlasSize,bool trace)
    {
        int divisions=trace ? (quality==0 || quality==3 ? 512 : 64) : atlasSize;
        float step=2*radius/divisions;
        return new Vector3(Mathf.Round(eye.x/step)*step,sea,Mathf.Round(eye.z/step)*step);
    }

    public void Update(Camera cam, float seaY, Vector3 offset, LightingSun env,
                       LightingProfile cfg, Material ocean, Renderer water)
    {
        bool surfaces=!xrWorld && cfg!=null && cfg.PreferDXR && dxr.WantsSurfaces;
        // SP zeros the world camera mask for three frames during loading. Never
        // commit an empty six-second cache or bind the temporary transition
        // camera during a restart. Use the first unmasked world frame.
        if (failed || !cam || cam.cullingMask==0 || !ocean || cfg==null || cfg.Quality != LightingProfile.QualityUltra ||
            cam.orthographic || cam.stereoEnabled!=xrWorld || GraphicsSettings.currentRenderPipeline ||
            (cam!=source && cam.gameObject.scene.name=="Transition") ||
            !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
            !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Depth) ||
            ((cfg.RayQuality == 0 || (cfg.RayBounce <= 0 && cfg.RayOcclusion <= 0 && cfg.RaySun <= 0)) &&
             !surfaces && !(cfg.PreferDXR && cfg.RayReflections && cfg.ReflectionStrength>0 && dxr.Available)))
        {
            Release();
            return;
        }
        try
        {
            int quality=EffectiveTier(cfg);
            bool reuse = cam == source && oceanRenderer==water && oceanMaterial==ocean && dxr.Active && tier != quality &&
                (tier == 0 || tier == 3) && (quality == 0 ||
                (quality == 3 && material && material.FindPass("DXR_APPLY")>=0));
            if (reuse) tier = quality;
            else if (cam != source || tier != quality || oceanRenderer!=water || oceanMaterial!=ocean) Release();
            if (!source) Allocate(cam, ocean, quality);
            settings=cfg;
            oceanMaterial=ocean;
            oceanRenderer=water;
            // Opaque reflections use the same current transforms and hit materials
            // even in a reflection-only scene. Do not change the provider's options.
            bool wantLive=surfaces || (tier>0 && cfg.LiveGI) || (cfg.RayReflections && cfg.ReflectionStrength>0);
            bool wantMaterials=surfaces || cfg.MaterialGI;
            var eye = cam.transform.position + offset;
            float radius = Mathf.Max(3000, cfg.RayRange * 4);
            var delta = new Vector2(centre.x - eye.x, centre.z - eye.z);
            dxr.CheckLayers(overhead.cullingMask,cam.cullingMask);
            bool invalid = !atlas.IsCreated() || dxr.Lost || dxr.Dirty || dxr.LandInvalid(cam,centre-offset) ||
                dxr.SyncSurfaces(cam,centre-offset) || (wantLive && dxr.NewMobile(cam)) ||
                wantLive!=includeLive || radius != extent || delta.sqrMagnitude > radius * radius * 0.04f ||
                cfg.PreferDXR != preferDXR || cfg.RayRange != lastRange || wantMaterials != materials ||
                (env.SunDirection-lastSun).sqrMagnitude > 0.004f || Mathf.Abs(daylight-env.Daylight) > 0.08f;

            // Do not stack a periodic camera render on a physics catch-up
            // frame. Never defer invalidations, and never skip twice in a row.
            double tick=Time.fixedTimeAsDouble;
            bool due=Time.time > nextRefresh;
            deferred=due && !invalid && !deferred && !reuse && dxr.Active &&
                Application.isPlaying && Time.timeScale==1f && Time.unscaledDeltaTime<0.025f &&
                previousFrame==Time.frameCount-1 && tick-previousTick>1.5*Time.fixedDeltaTime;
            previousFrame=Time.frameCount;
            previousTick=tick;
            if (deferred) DeferredRefreshes++;
            if (invalid || (due && !deferred))
            {
                extent = radius;
                centre = CacheCentre(eye,seaY+offset.y,extent,tier,atlas.width,cfg.PreferDXR && dxr.Available);
                overhead.cullingMask = cam.cullingMask;
                overhead.orthographicSize = extent;
                overhead.transform.position = centre - offset + Vector3.up * (Ceiling + 1);
                CaptureAtlas(water);
                if (!atlas.IsCreated()) throw new InvalidOperationException("Terrain target unavailable");
                material.SetTexture("_TerrainLight", atlas);
                material.SetTexture("_TerrainHeight", atlas, RenderTextureSubElement.Depth);
                preferDXR = cfg.PreferDXR;
                lastRange = cfg.RayRange;
                includeLive=wantLive;
                materials=wantMaterials;
                rays.Clear();
                bool attempt = preferDXR && (tier==0 || material.FindPass("DXR_APPLY") >= 0);
                bool useDXR = attempt &&
                    dxr.Refresh(centre,offset,extent,cam,water,atlas,material,lastRange,tier,env.SunDirection,includeLive,
                        materials,env.Daylight);
                Record(useDXR);
                if (!useDXR)
                {
                    dxr.Fallback(attempt);
                    // Visibility and height changes matter while paused in
                    // heightfield mode, including on a device without DXR.
                    dxr.WatchLand(centre-offset,extent,cam);
                }
                daylight = env.Daylight;
                lastSun = env.SunDirection;
                nextRefresh = Time.time + 6f;
            }
            else if (reuse || dxr.RelightDue)
            {
                if(reuse)rays.Clear();
                if(dxr.Repaint)
                {
                    overhead.transform.position=centre-offset+Vector3.up*(Ceiling+1);
                    CaptureAtlas(water);
                }
                dxr.ConfigureGI(tier,atlas,material,extent,lastRange,lastSun,daylight);
            }
            else if (!deferred && dxr.Active && Time.timeScale>0 && nextRefresh-Time.time<=0.05f)
                dxr.Prefetch(CacheCentre(eye,seaY+offset.y,extent,tier,atlas.width,true),offset,extent);
            dxr.SetRelativeFrame(surfaces,cam.transform.position,SceneEye(cam.transform.position,offset,centre));
            dxr.UpdateSun(cfg.WorldSun && daylight>0.01f,lastSun,extent,atlas.width);
            if (!dxr.SunField) RemoveSun();
            material.SetVector("_TerrainStrength", new Vector4(cfg.RayBounce*0.01f, cfg.RayOcclusion*0.01f,
                cfg.RaySun*0.01f * Mathf.Clamp01(env.SunVisibility) * Mathf.Clamp01(env.Daylight), cfg.RayRange));
            material.SetVector("_TerrainSun", env.SunDirection.normalized);
            material.SetVector("_TerrainGrid", new Vector4(Ceiling, SpanY, 2*extent/atlas.width, tier));
            // The opaque ocean itself owns the camera depth. Use the
            // existing water-free overhead capture for shallow receivers.
            if(water && ocean.HasProperty("_WTBedMap"))
            {
                var anchor=centre-offset;
                ocean.SetTexture("_WTBedDepth",atlas,RenderTextureSubElement.Depth);
                ocean.SetTexture("_WTBedColour",atlas,RenderTextureSubElement.Color);
                ocean.SetVector("_WTBedMap",new Vector4(anchor.x,anchor.z,.5f/extent,1));
                ocean.SetVector("_WTBedGrid",new Vector4(Ceiling,SpanY,2*extent/atlas.width,0));
            }
            Bind(cam, offset, cfg);
        }
        catch (Exception ex)
        {
            failed = true;
            Release();
            Debug.LogWarning("[SP Lighting] Terrain lighting disabled: " + ex);
        }
    }

    void Allocate(Camera cam, Material ocean, int quality)
    {
        source = cam;
        tier = quality;
        // Reflection-only rays still need the overhead colour of off-screen hits.
        int size = tier == 0 || tier == 3 ? 1536 : tier == 2 ? 1024 : 512;
        atlas = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32)
        {
            name = "WT Terrain", hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        var go = new GameObject("WT Terrain Cache") { hideFlags = HideFlags.HideAndDontSave };
        overhead = go.AddComponent<Camera>();
        overhead.enabled = false;
        overhead.cameraType = CameraType.Reflection;
        overhead.stereoTargetEye = StereoTargetEyeMask.None;
        overhead.renderingPath = RenderingPath.Forward;
        overhead.useOcclusionCulling = false;
        overhead.allowMSAA = overhead.allowHDR = false;
        overhead.clearFlags = CameraClearFlags.SolidColor;
        overhead.backgroundColor = Color.clear;
        overhead.orthographic = true;
        overhead.aspect = 1;
        overhead.nearClipPlane = 1;
        overhead.farClipPlane = SpanY + 1;
        overhead.transform.rotation = Quaternion.Euler(90, 0, 0);
        overhead.targetTexture = atlas;

        material = new Material(ocean) { hideFlags = HideFlags.HideAndDontSave };
        rays = new CommandBuffer { name = "WT / Terrain diffuse bounce and shadows" };
        Record(false);
        cam.AddCommandBuffer(Stage, rays);
        Camera.onPreRender += Prepare;
        dxr.reconstruction?.AfterGuidesAttached(cam);
    }

    void Record(bool hardware)
    {
        rays.Clear();
        if (tier == 0) return;
        if (hardware)
        {
            ApplyHardware(rays);
            return;
        }
        int trace = material.FindPass("TERRAIN_TRACE"), apply = material.FindPass("TERRAIN_APPLY");
        if (trace < 0 || apply < 0) throw new InvalidOperationException("Missing terrain shader");
        int scale = tier == 3 ? -2 : tier == 2 ? -3 : -4;
        rays.GetTemporaryRT(Indirect, scale, scale, 0, FilterMode.Bilinear,
            RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        rays.Blit(Texture2D.blackTexture, Indirect, material, trace);
        rays.Blit(Indirect, BuiltinRenderTextureType.CameraTarget, material, apply);
        rays.ReleaseTemporaryRT(Indirect);
    }

    public void Bind(Camera cam, Vector3 offset, LightingProfile cfg)
    {
        if (rays == null) return;
        if (cam != source || cam.stereoEnabled!=xrWorld || cam.orthographic || cfg==null || EffectiveTier(cfg) != tier ||
            cfg.Quality != LightingProfile.QualityUltra) { Release(); return; }
        origin = offset;
        bool surfaces=!xrWorld && !partner && dxr.Active && cfg.PreferDXR && dxr.WantsSurfaces;
        dxr.BindSurfaces(surfaces ? cam : null);
        depthRequest.Require(cam,tier>0 || surfaces ? DepthTextureMode.Depth : DepthTextureMode.None);
        BindPlaneLight(cam,cfg);
    }

    void ReleasePlaneLight()
    {
        if(planeLight!=null)
        {
            if(planeCamera)planeCamera.RemoveCommandBuffer(Stage,planeLight);
            planeLight.Release();
            planeLight=null;
        }
        planeLightDepth.Release();
        if(planeMaterial)ReleaseResource(planeMaterial);
        planeMaterial=null;
        planeCamera=null;
        planePass=-1;
    }

    void FailPlaneLight(Exception ex)
    {
        planeLightFailed=true;
        ReleasePlaneLight();
        Debug.LogWarning("[SPGraphics] Near live lighting disabled. "+ex);
    }

    void BindPlaneLight(Camera world,LightingProfile cfg)
    {
        try
        {
            // This request is independent of opaque reflections. Both consumers
            // can own the camera's depth bit and stop in either order.
            bool enabled=nearLighting && !planeLightFailed && !xrWorld && !partner && tier>0 &&
                cfg.PreferDXR && cfg.LiveGI && dxr.Active &&
                (cfg.RayBounce>0 || cfg.RayOcclusion>0 || cfg.RaySun>0);
            BindLightPair(world,enabled ? FlightCameraPair.FindPlane(world) : null);
        }
        catch(Exception ex) { FailPlaneLight(ex); }
    }

    void BindLightPair(Camera world,Camera plane)
    {
        if(!FlightCameraPair.Lighting(world,plane))
        {
            if(planeLight!=null)ReleasePlaneLight();
            return;
        }
        if(planeCamera!=plane || planeLight==null || !planeMaterial || planeMaterial.shader!=nearLighting)
        {
            ReleasePlaneLight();
            // The linked ocean supplies its own world shader. Always use
            // Core's pass for the near camera, without changing that shader.
            planeMaterial=new Material(nearLighting) {hideFlags=HideFlags.HideAndDontSave};
            planePass=planeMaterial.FindPass("SPG_NEAR_LIVE");
            if(planePass<0)throw new InvalidOperationException("Missing near live lighting pass.");
            planeLight=new CommandBuffer {name="SPGraphics / Near live lighting"};
            planeCamera=plane;
            plane.AddCommandBuffer(Stage,planeLight);
        }
        planeLightDepth.Require(plane,DepthTextureMode.Depth);
    }

    void PreparePlaneLight(Camera cam,CommandBuffer surface,Vector3 eye,Vector3 x,Vector3 y,Vector3 z)
    {
        try
        {
            if(cam!=planeCamera || !planeMaterial || !FlightCameraPair.Lighting(source,cam) ||
                (cam.depthTextureMode&DepthTextureMode.Depth)==0 || !dxr.BindPlaneLight(planeMaterial) ||
                (surface==null && !dxr.NearReceiver(cam)))return;
            planeMaterial.SetVector("_TerrainStrength",material.GetVector("_TerrainStrength"));
            planeMaterial.SetVector("_TerrainEye",new Vector4(eye.x,eye.y,eye.z,0.5f/extent));
            planeMaterial.SetVector("_TerrainX",x);
            planeMaterial.SetVector("_TerrainY",y);
            planeMaterial.SetVector("_TerrainZ",z);
            planeMaterial.SetMatrix("_SPGToLive",liveProjection*Matrix4x4.Translate(eye-liveEye));
            // A reflection buffer can be attached later than the standalone
            // blend. Append directly to it so the corrected probe is shaded once.
            (surface ?? planeLight).Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CameraTarget,
                planeMaterial,planePass);
        }
        catch(Exception ex) { FailPlaneLight(ex); }
    }

    void ApplyHardware(CommandBuffer afterOpaque)
    {
        int pass=material.FindPass("DXR_APPLY");
        if(pass<0)throw new InvalidOperationException("Missing DXR apply pass");
        afterOpaque.Blit(Texture2D.blackTexture, BuiltinRenderTextureType.CameraTarget, material, pass);
    }

    void RemoveSun()
    {
        if (publishSun==null) return;
        if(partner)
        {
            partner.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque,publishSun);
            partner.RemoveCommandBuffer(CameraEvent.AfterEverything,endSun);
        }
        if (source)
        {
            source.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque,publishSun);
            source.RemoveCommandBuffer(CameraEvent.AfterEverything,endSun);
        }
        publishSun.Release();
        endSun.Release();
        publishSun=endSun=null;
    }

    void PublishSun(Vector3 eye)
    {
        var field=dxr.SunField;
        if (!field || !field.IsCreated()) { RemoveSun(); return; }
        if (publishSun==null)
        {
            publishSun=new CommandBuffer { name="WT / World sunlight" };
            endSun=new CommandBuffer { name="WT / Release world sunlight" };
            endSun.SetGlobalVector(SunSlope,Vector4.zero);
            endSun.SetGlobalVector(SunEye,Vector4.zero);
            endSun.SetGlobalTexture(SunMap,Texture2D.blackTexture);
            source.AddCommandBuffer(CameraEvent.BeforeForwardOpaque,publishSun);
            source.AddCommandBuffer(CameraEvent.AfterEverything,endSun);
            if(partner)
            {
                partner.AddCommandBuffer(CameraEvent.BeforeForwardOpaque,publishSun);
                partner.AddCommandBuffer(CameraEvent.AfterEverything,endSun);
            }
        }
        // Use the exact cached sun and current camera, even after an origin shift.
        float gain=Mathf.InverseLerp(0.065f,0.15f,lastSun.y)*Mathf.InverseLerp(0.01f,0.22f,daylight);
        publishSun.Clear();
        publishSun.SetGlobalTexture(SunMap,field);
        publishSun.SetGlobalVector(SunEye,new Vector4(eye.x,eye.y,eye.z,0.5f/extent));
        publishSun.SetGlobalVector(SunSlope,new Vector4(lastSun.x/lastSun.y,lastSun.z/lastSun.y,
            2*extent/field.width,gain));
    }

    // Use the same local centre as the RTAS. Adding a metre-scale camera
    // position to a large floating origin first discards sub-pixel motion.
    static Vector3 SceneEye(Vector3 position,Vector3 origin,Vector3 centre)
    {
        return position-(centre-origin);
    }

    void Prepare(Camera cam)
    {
        bool nearSurface=dxr.IsPlaneSurfaceCamera(cam);
        bool near=nearSurface || cam==planeCamera || dxr.IsNearGlass(cam);
        if (cam != source && cam != partner && !near) return;
        // A recording exception must never replay a previous probe correction
        // or the previous frame's GI blend.
        if(!near)
        {
            preparedFrame=-1;
            dxr.InvalidateLiveBinding();
        }
        planeLight?.Clear();
        dxr.BeginSurfaces(cam);
        if (!material || (near && (xrWorld || partner || !source || preparedFrame!=Time.frameCount)))return;
        var pose=cam.transform;
        Vector3 position=pose.position, right=pose.right, up=pose.up, forward=pose.forward;
        Matrix4x4 p;
        if(xrWorld)
        {
            rays.Clear();
            if(!cam.stereoEnabled || (int)cam.stereoActiveEye>1)return;
            var index=(Camera.StereoscopicEye)cam.stereoActiveEye;
            var inv=cam.GetStereoViewMatrix(index).inverse;
            position=inv.GetColumn(3);
            right=inv.GetColumn(0);up=inv.GetColumn(1);forward=-inv.GetColumn(2);
            p=cam.GetStereoProjectionMatrix(index);
        }
        else p=cam.projectionMatrix;
        Vector3 eye = SceneEye(position,origin,centre);
        Vector3 x = right / p.m00, y = up / p.m11;
        Vector3 z=forward + x*p.m02 + y*p.m12;
        if(near)
        {
            // The world already advanced the scene, GI and temporal history.
            // Only project this lens's own opaque receivers into that scene.
            var correction=nearSurface ? dxr.PrepareSurfaces(cam,atlas,settings,eye,x,y,z,lastSun,daylight,extent) : null;
            if(cam==planeCamera && !dxr.UsingPath(cam))PreparePlaneLight(cam,correction,eye,x,y,z);
            dxr.PrepareGlass(cam,atlas,settings,eye,x,y,z,lastSun,daylight,extent);
            return;
        }
        material.SetVector("_TerrainEye", new Vector4(eye.x,eye.y,eye.z,0.5f/extent));
        material.SetVector("_TerrainX",x);
        material.SetVector("_TerrainY",y);
        material.SetVector("_TerrainZ",z);
        if (dxr.Active)
        {
            PublishSun(eye);
            rays.Clear();
            dxr.Prepare(rays,cam,material,oceanMaterial,oceanRenderer,atlas,settings,eye,x,y,z,lastSun,daylight,extent,centre,
                centre-origin,planeCamera,planeMaterial,!xrWorld && !partner && !oceanRenderer && !cam.stereoEnabled);
            if(planeCamera)
            {
                // Reconstruction can restore the world camera's projection
                // before the near camera draws. Keep the actual ray basis.
                var basis=Matrix4x4.identity;
                basis.SetColumn(0,x);basis.SetColumn(1,y);basis.SetColumn(2,dxr.PlaneBasisZ);
                liveProjection=basis.inverse;
                liveEye=eye;
            }
            // Correct the unoccluded probe first. DXR_APPLY attenuates the
            // destination by (1 - loss), including its original reflection.
            // On a skipped or failed recording keep the regular GI path.
            var surface=xrWorld ? null : dxr.PrepareSurfaces(cam,atlas,settings,eye,x,y,z,lastSun,daylight,extent);
            if (tier > 0 && !dxr.UsingPath(cam)) ApplyHardware(surface ?? rays);
            if(!xrWorld && !partner)dxr.PrepareGlass(cam,atlas,settings,eye,x,y,z,lastSun,daylight,extent);
            if((partner || xrWorld) && dxr.MirrorActive && oceanRenderer)
            {
                int pass=oceanMaterial.FindPass("WATER_REFLECTIONS");
                if(pass>=0)rays.DrawRenderer(oceanRenderer,oceanMaterial,0,pass);
            }
        }
        else if(xrWorld)Record(false);
        preparedFrame=Time.frameCount;
    }

    public void Release()
    {
        preparedFrame=-1;
        dxr.InvalidateLiveBinding();
        ReleasePlaneLight();
        SetPartner(null);
        RemoveSun();
        if (!source && rays == null && !atlas && !material) return;
        if (rays != null)
        {
            Camera.onPreRender -= Prepare;
            if (source)
            {
                source.RemoveCommandBuffer(Stage, rays);
            }
            rays.Release();
            rays = null;
        }
        dxr.Release();
        if (overhead)
        {
            overhead.targetTexture = null;
            ReleaseResource(overhead.gameObject);
        }
        if(oceanMaterial && oceanMaterial.HasProperty("_WTBedMap"))
        {
            oceanMaterial.SetVector("_WTBedMap",Vector4.zero);
            oceanMaterial.SetTexture("_WTBedDepth",null);
            oceanMaterial.SetTexture("_WTBedColour",null);
        }
        if (atlas) { atlas.Release(); ReleaseResource(atlas); }
        if (material) ReleaseResource(material);
        source = overhead = null;
        oceanRenderer=null;
        oceanMaterial=null;
        settings=null;
        atlas = null;
        material = null;
        depthRequest.Release();
        extent = 0;
        previousFrame=-1;
        deferred=false;
    }
}
