// OceanRenderer.cs - GPU ocean surface and optional camera-local reflections.
// Maintains one static concentric mesh per quality tier and updates only shader uniforms per camera.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

public struct OceanEnvironment
{
    public Vector3 SunDirection;    // Normalized direction TOWARD sun or moon
    public Color SunColor;          // Sun/moon directional light color * intensity
    public float SunVisibility;     // 0..1 visibility of primary sky light
    public float Daylight;          // 0..1 day/night blend (TOD_Sky.LerpValue)
    public Color ZenithColor;       // Sky zenith color for Fresnel reflections
    public Color HorizonColor;      // Sky horizon / fog color for low-angle reflections
    public float SkyOvercast;       // 0..1 base sky cloud coverage/fogginess
    public bool UseSpecProbe;       // True when scene reflection probe (TOD_Sky.Probe) is available

    public static OceanEnvironment CreateDefaultDaylight()
    {
        return new OceanEnvironment
        {
            SunDirection = new Vector3(0.45f, 0.65f, 0.61f).normalized,
            SunColor = new Color(1.0f, 0.96f, 0.88f),
            SunVisibility = 1f,
            Daylight = 1f,
            ZenithColor = new Color(0.18f, 0.42f, 0.76f),
            HorizonColor = new Color(0.62f, 0.77f, 0.90f),
            SkyOvercast = 0.1f,
            UseSpecProbe = true
        };
    }
}

public sealed class OceanRenderer : IDisposable
{
    internal static void ReleaseResource(UnityEngine.Object resource)
    {
        if (!resource) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(resource);
        else UnityEngine.Object.DestroyImmediate(resource);
    }

    static readonly int PropWaveA = Shader.PropertyToID("_WaveA");
    static readonly int PropWaveB = Shader.PropertyToID("_WaveB");
    static readonly int PropWaveCount = Shader.PropertyToID("_WaveCount");
    static readonly int PropMeshParams = Shader.PropertyToID("_MeshParams");
    static readonly int PropRainFrame = Shader.PropertyToID("_RainFrame");
    static readonly int PropRippleOffsets = Shader.PropertyToID("_RippleOffsets");
    static readonly int PropFoamOffsets = Shader.PropertyToID("_FoamOffsets");
    static readonly int PropCloudLight = Shader.PropertyToID("_CloudLight");
    static readonly int PropSunDir = Shader.PropertyToID("_SunDir");
    static readonly int PropSunColor = Shader.PropertyToID("_SunColor");
    static readonly int PropZenithColor = Shader.PropertyToID("_ZenithColor");
    static readonly int PropHorizonColor = Shader.PropertyToID("_HorizonColor");
    static readonly int PropDeepColor = Shader.PropertyToID("_DeepColor");
    static readonly int PropScatterColor = Shader.PropertyToID("_ScatterColor");
    static readonly int PropSeaParams = Shader.PropertyToID("_SeaParams");
    static readonly int PropSeaParams2 = Shader.PropertyToID("_SeaParams2");
    static readonly int ReflectionSource = Shader.PropertyToID("_WTReflectionSource");
    CameraEvent reflectionEvent;
    bool sharp;
    readonly SpgLocalLights lamps = new SpgLocalLights();
    readonly ShipBeacons beacons = new ShipBeacons();
    static readonly int LightEye = Shader.PropertyToID("_WTLightEye");
    static readonly int Matched = Shader.PropertyToID("_WTMatchedSpots");
    public int LocalLights { get { return lamps.Count; } }
    public int BeaconLights { get { return beacons.Count; } }

    public void BindLights(Camera cam, float seaY, WutheringTidesConfig cfg)
    {
        bool active = SharedLighting && cfg.LocalGlints && cfg.Quality == WutheringTidesConfig.QualityUltra;
        float gain = active ? cfg.ReflectionStrength * 0.01f : 0f;
        lamps.Bind(material, cam, gain, true, seaY);
        beacons.Bind(material, cam, lamps.Pool, seaY, gain);
        if (material && cam && (lamps.Count > 0 || beacons.Count > 0))
        {
            Vector3 p = cam.transform.position;
            material.SetVector(LightEye, new Vector4(p.x, p.y, p.z, Mathf.Max(lamps.Reach, beacons.Reach)));
            material.SetInt(Matched, beacons.MatchedSpots(lamps));
        }
    }
    readonly Vector4[] packet=new Vector4[7];
    readonly Vector4[] waveFrame=new Vector4[24];
    Func<Camera,Material,Vector4[],bool> submitWaves;
    internal bool SharedWaves {get;private set;}
    Func<Camera,Material,Renderer,Vector4[],object> submit;
    Func<int> sharedStatus;
    float probeAfter;
    object shared;
    bool stereoSubmitted;
    public object LightingOwner { get { return shared; } }
    public bool SharedLighting { get { return shared!=null; } }
    internal bool SupportsCaustics { get { return SharedLighting && submitWaves!=null; } }
    int Status
    {
        get
        {
            if (!SharedLighting) return 0;
            try { return sharedStatus(); }
            catch (Exception e) { DropGraphics(e); return 0; }
        }
    }
    public bool LightingActive { get { return (Status&1)!=0; } }
    public bool DxrActive { get { return (Status&2)!=0; } }
    public bool LiveActive { get { return (Status&4)!=0; } }
    public bool RayMirrorActive { get { return (Status&8)!=0; } }
    public bool WorldSunActive { get { return (Status&16)!=0; } }
    public int MovingCount { get { return Status>>8; } }

    static T Link<T>(Type host, string name, Type result, params Type[] args) where T : class
    {
        var api=host.GetMethod(name,BindingFlags.Public|BindingFlags.Static,null,args,null);
        return api!=null && api.ReturnType==result && !api.ContainsGenericParameters
            ? Delegate.CreateDelegate(typeof(T),api,false) as T : null;
    }

    void ResolveGraphics()
    {
        if (!Application.isPlaying || submit!=null || Time.realtimeSinceStartup<probeAfter) return;
        probeAfter=Time.realtimeSinceStartup+3;
        var type=SgModUi.GameUi.FindType("SPGraphics");
        if (type==null) return;
        sharedStatus=Link<Func<int>>(type,"LightingStatusV1",typeof(int));
        if (sharedStatus==null) return;
        submit=Link<Func<Camera,Material,Renderer,Vector4[],object>>(type,"SubmitWaterV1",typeof(object),
            typeof(Camera),typeof(Material),typeof(Renderer),typeof(Vector4[]));
        submitWaves=Link<Func<Camera,Material,Vector4[],bool>>(type,"SubmitWaveFieldV1",typeof(bool),
            typeof(Camera),typeof(Material),typeof(Vector4[]));
    }

    // SPGraphics owns the textures. Only detach our references when its lighting goes away.
    void ClearLighting()
    {
        shared=null;
        stereoSubmitted=false;
        SharedWaves=false;
        lamps.Clear(material);
        beacons.Clear(material);
        if (!material) return;
        material.SetFloat("_WTUseMirror",0);
        material.SetTexture("_WTRayMirror",null);
        material.SetVector("_WTFocus",Vector4.zero);
        material.SetVector("_WTBedMap",Vector4.zero);
        material.SetTexture("_WTBedDepth",null);
        material.SetTexture("_WTBedColour",null);
    }

    void DropGraphics(Exception error=null)
    {
        if (SharedLighting || stereoSubmitted)
        {
            try { submit(null,material,meshRenderer,null); }
            catch (Exception e) { error=error ?? e; }
            ClearLighting();
        }
        submit=null;
        sharedStatus=null;
        submitWaves=null;
        probeAfter=error==null ? 0 : Time.realtimeSinceStartup+3;
        if (error!=null) Debug.LogWarning("[WutheringTides] Optional lighting link unavailable. "+error.Message);
    }

    public void UpdateLighting(Camera cam, float seaY, Vector3 offset, OceanEnvironment env, WutheringTidesConfig cfg)
    {
        SharedWaves=false;
        if (!cam || !cfg.Enabled) { DropGraphics(); return; }
        try
        {
            ResolveGraphics();
            if (submit==null) return;
            cfg.Write(packet);
            packet[4]=new Vector4(offset.x,offset.y,offset.z,seaY);
            packet[5]=new Vector4(env.SunDirection.x,env.SunDirection.y,env.SunDirection.z,env.Daylight);
            packet[6]=new Vector4(env.SunVisibility,0,0,0);
            // A stereo submission can set SPGraphics' per-eye water source even
            // though SubmitWaterV1 returns no desktop lighting owner.
            var owner=submit(cam,material,meshRenderer,packet);
            if (owner==null && SharedLighting) ClearLighting();
            shared=owner;
            stereoSubmitted=cam.stereoEnabled;
        }
        catch (Exception e) { DropGraphics(e); }
    }

    static readonly Color BaseDeepOcean = new Color(0.018f, 0.072f, 0.135f, 1f);
    static readonly Color BaseScatterTeal = new Color(0.045f, 0.30f, 0.34f, 1f);

    Material material;
    GameObject surfaceGo;
    MeshFilter meshFilter;
    MeshRenderer meshRenderer;
    Mesh currentMesh;
    int currentQuality = -1;
    int currentGridRes = 76;
    bool visible;
    Camera reflectionCamera;
    CommandBuffer reflections;
    int reflectionPass;
    bool addedDepth, hdr;
    public bool ReflectionsActive { get { return reflections != null; } }

    public bool Supported { get { return material != null; } }
    public bool IsVisible { get { return visible && surfaceGo != null && surfaceGo.activeSelf; } }
    public Mesh CurrentMesh { get { return currentMesh; } }

    public void Initialize(Material sourceMaterial, Transform parent)
    {
        if (material != null) return;
        if (sourceMaterial == null || sourceMaterial.shader == null || !sourceMaterial.shader.isSupported ||
            sourceMaterial.GetTexture("_DetailTex") == null || SystemInfo.graphicsShaderLevel < 35)
            return;

        material = new Material(sourceMaterial) { hideFlags = HideFlags.HideAndDontSave };
        reflectionPass = material.FindPass("WATER_REFLECTIONS");

        surfaceGo = new GameObject("WT_OceanSurface");
        if (parent != null) surfaceGo.transform.SetParent(parent, false);
        surfaceGo.layer = 4; // Water layer by default; synced to vanilla TasharenWater layer in flight
        meshFilter = surfaceGo.AddComponent<MeshFilter>();
        meshRenderer = surfaceGo.AddComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = material;
        meshRenderer.shadowCastingMode = ShadowCastingMode.On; // Populates _CameraDepthTexture for WW clouds
        meshRenderer.receiveShadows = false;
        meshRenderer.lightProbeUsage = LightProbeUsage.Off;
        meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
        meshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        surfaceGo.SetActive(false);
        visible = false;
    }

    public void SetLayer(int layer)
    {
        if (surfaceGo != null && layer >= 0 && layer <= 31 && surfaceGo.layer != layer)
            surfaceGo.layer = layer;
    }

    public void SetVisible(bool show)
    {
        visible = show && Supported;
        if (!visible)
        {
            RemoveReflections();
            DropGraphics();
        }
        if (surfaceGo != null && surfaceGo.activeSelf != visible)
            surfaceGo.SetActive(visible);
    }

    void RemoveReflections()
    {
        Shader.SetGlobalFloat("_WTMirrorRequest", 0f);
        if (reflections == null) return;
        if (reflectionCamera != null)
        {
            reflectionCamera.RemoveCommandBuffer(reflectionEvent, reflections);
            if (addedDepth && reflectionCamera.depthTextureMode == DepthTextureMode.Depth)
                reflectionCamera.depthTextureMode = DepthTextureMode.None;
        }
        reflections.Release();
        reflections = null;
        reflectionCamera = null;
        addedDepth = false;
    }

    void SyncReflections(Camera cam, bool enabled, bool highResolution)
    {
        var stage = cam.clearFlags == CameraClearFlags.Skybox ? CameraEvent.AfterSkybox : CameraEvent.AfterImageEffectsOpaque;
        if (!enabled || cam != reflectionCamera || hdr != cam.allowHDR || stage != reflectionEvent || sharp != highResolution)
            RemoveReflections();
        if (!enabled) return;
        if (reflections == null)
        {
            reflectionCamera = cam;
            hdr = cam.allowHDR;
            // Use opaque radiance only. Actual clouds and fog composite over the water later.
            reflectionEvent = stage;
            reflections = new CommandBuffer { name = "WT / Screen-space water reflections" };
            sharp = highResolution;
            int scale=sharp ? -1 : -2;
            reflections.GetTemporaryRT(ReflectionSource, scale, scale, 0, FilterMode.Bilinear,
                hdr ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default);
            reflections.Blit(BuiltinRenderTextureType.CameraTarget, ReflectionSource);
            reflections.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            reflections.DrawRenderer(meshRenderer, material, 0, reflectionPass);
            reflections.ReleaseTemporaryRT(ReflectionSource);
            cam.AddCommandBuffer(reflectionEvent, reflections);
        }
        if ((cam.depthTextureMode & DepthTextureMode.Depth) == 0)
        {
            cam.depthTextureMode |= DepthTextureMode.Depth;
            addedDepth = true;
        }
    }

    void EnsureMeshForQuality(int quality)
    {
        if (currentQuality == quality && currentMesh != null) return;
        if (currentMesh != null)
        {
            ReleaseResource(currentMesh);
            currentMesh = null;
        }
        currentQuality = quality;
        currentGridRes = OceanMeshBuilder.GridResolutionForQuality(quality);
        currentMesh = OceanMeshBuilder.BuildGrid(currentGridRes);
        if (meshFilter != null) meshFilter.sharedMesh = currentMesh;
    }

    // Updates mesh transform & GPU uniforms right before rendering the active world camera.
    public void SyncForCamera(
        Camera cam,
        float seaLevelSceneY,
        WaveFieldSolver solver,
        OceanEnvironment env,
        WutheringTidesConfig cfg)
    {
        if (!Supported || cam == null || solver == null || cfg == null) return;

        var layout=UnityEngine.XR.XRSettings.stereoRenderingMode;
        bool stereoUltra = cam.stereoEnabled && !cam.orthographic && cfg.Quality == WutheringTidesConfig.QualityUltra &&
            (layout == UnityEngine.XR.XRSettings.StereoRenderingMode.SinglePassInstanced ||
             layout == UnityEngine.XR.XRSettings.StereoRenderingMode.MultiPass);
        material.SetFloat("_WTSeparateSky",stereoUltra ? 1f : 0f);
        EnsureMeshForQuality(stereoUltra ? cfg.Quality : Mathf.Min(cfg.Quality, WutheringTidesConfig.QualityHigh));
        SetVisible(true);

        Vector3 camPos = cam.transform.position;
        surfaceGo.transform.position = new Vector3(camPos.x, seaLevelSceneY, camPos.z);
        surfaceGo.transform.rotation = Quaternion.identity;
        surfaceGo.transform.localScale = Vector3.one;

        // Extend horizon smoothly beyond camera.farClipPlane so ViewDistance never exposes a sea edge
        float horizonR = Mathf.Clamp(cam.farClipPlane * 1.12f, 28000f, 950000f);
        float altAboveSea = Mathf.Max(0f, camPos.y - seaLevelSceneY);
        float altScale = 1f + Mathf.Clamp(altAboveSea - 80f, 0f, 12000f) * 0.0022f;
        float gridStep = 2f / Mathf.Max(16, currentGridRes);
        float maxAmp = Mathf.Max(0.25f, solver.MaxWaveAmplitude);

        material.SetVectorArray(PropWaveA, solver.ShaderWaveA);
        material.SetVectorArray(PropWaveB, solver.ShaderWaveB);
        material.SetInt(PropWaveCount, solver.ActiveWaveCount);
        material.SetVector(PropMeshParams, new Vector4(horizonR, altScale, gridStep, maxAmp));
        material.SetVector(PropRainFrame, solver.RainFrame);
        material.SetVector(PropRippleOffsets, solver.RippleOffsets);
        material.SetVector("_MacroOffsets", solver.MacroOffsets);
        material.SetVector("_OffshoreOffsets", solver.OffshoreOffsets);
        material.SetVector("_Surface", new Vector4(cfg.SurfaceRange * 1000f, cfg.ScreenReflections ? 1 : 0,
            cfg.CloudMirror ? 1 : 0, cfg.Roughness * 0.01f));
        material.SetVector(PropFoamOffsets, solver.FoamOffsets);

        Vector3 sunDir = env.SunDirection.sqrMagnitude > 0.001f ? env.SunDirection.normalized : Vector3.up;
        float daylight = Mathf.Clamp01(env.Daylight);
        float stormDark = Mathf.Clamp01(Mathf.Max(solver.CurrentStormDarkness, env.SkyOvercast * 0.55f));

        // The procedural WW deck is missing from TOD sky colours and reflection
        // probes. Shade incident light in display space before linear conversion.
        float cover = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.18f, 0.98f, stormDark));
        float skyScale = Mathf.Lerp(0.25f, 1f, daylight);
        Color sunCol = ToShaderColor(env.SunColor * (1f - 0.85f * cover));
        Color zenithCol = ShadedSky(env.ZenithColor, cover, 0.092f * skyScale);
        Color horizonCol = ShadedSky(env.HorizonColor, cover, 0.142f * skyScale);
        Color foam = ToShaderColor(new Color(0.27f, 0.30f, 0.35f) * skyScale);
        material.SetVector(PropCloudLight, new Vector4(foam.r, foam.g, foam.b, cover));
        Color deepCol = ToShaderColor(BaseDeepOcean);
        Color scatterCol = ToShaderColor(BaseScatterTeal);

        material.SetVector(PropSunDir, new Vector4(sunDir.x, sunDir.y, sunDir.z, daylight));
        material.SetVector(PropSunColor, new Vector4(sunCol.r, sunCol.g, sunCol.b, Mathf.Clamp01(env.SunVisibility)));
        material.SetVector(PropZenithColor, new Vector4(zenithCol.r, zenithCol.g, zenithCol.b, 1f));
        material.SetVector(PropHorizonColor, new Vector4(horizonCol.r, horizonCol.g, horizonCol.b, 1f));
        material.SetVector(PropDeepColor, new Vector4(deepCol.r, deepCol.g, deepCol.b, 1f));
        float transmission=daylight*Mathf.Clamp01(env.SunVisibility)*(1-cover)*(1-Mathf.Clamp01(stormDark*.72f));
        float caustics=cfg.CausticsStrength*.01f;
        // Separate from the seven-vector lighting packet. Re-submit at
        // pre-cull after the zero-dt camera rebase in WutheringTides.
        SharedWaves=false;
        if(SupportsCaustics && cfg.Quality==WutheringTidesConfig.QualityUltra &&
            !cam.stereoEnabled && !cam.orthographic && cfg.Enabled)
        {
            waveFrame[0]=new Vector4(camPos.x,camPos.y,camPos.z,seaLevelSceneY);
            waveFrame[1]=new Vector4(solver.ActiveWaveCount,caustics,cfg.Roughness*.01f,solver.CurrentFoamFactor);
            waveFrame[2]=new Vector4(sunDir.x,sunDir.y,sunDir.z,daylight);
            waveFrame[3]=new Vector4(sunCol.r,sunCol.g,sunCol.b,transmission);
            waveFrame[4]=solver.RippleOffsets;
            waveFrame[5]=solver.MacroOffsets;
            waveFrame[6]=new Vector4(deepCol.r,deepCol.g,deepCol.b,solver.MaxWaveAmplitude);
            waveFrame[7]=new Vector4(scatterCol.r,scatterCol.g,scatterCol.b,stormDark);
            Array.Copy(solver.ShaderWaveA,0,waveFrame,8,8);
            Array.Copy(solver.ShaderWaveB,0,waveFrame,16,8);
            try {SharedWaves=submitWaves(cam,material,waveFrame);}
            catch(Exception e)
            {
                submitWaves=null;
                Debug.LogWarning("[WutheringTides] Optional wave link unavailable. "+e.Message);
            }
        }
        material.SetVector("_WTFocusEye",camPos);
        material.SetVector("_WTFocus",new Vector4(SharedWaves ? caustics : 0,transmission,seaLevelSceneY,0));
        material.SetVector(PropScatterColor, new Vector4(scatterCol.r, scatterCol.g, scatterCol.b, 1f));

        float flash = cfg.LightningSeaGlow ? Mathf.Clamp01(solver.CurrentLightningFlash) : 0f;
        float rain = cfg.RainRipples ? Mathf.Clamp(solver.CurrentRainRate, 0f, 2f) : 0f;
        float reflStr = cfg.ReflectionStrength * 0.01f;
        SyncReflections(cam, cfg.Quality == WutheringTidesConfig.QualityUltra && reflStr > 0 &&
            reflectionPass >= 0 && !cam.stereoEnabled && !cam.orthographic && altAboveSea > 0 && altAboveSea < cfg.SurfaceRange * 1000f &&
            SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Depth) && GraphicsSettings.currentRenderPipeline == null,
            cfg.SharpReflections);

        Shader.SetGlobalFloat("_WTMirrorRequest", stereoUltra && cfg.CloudMirror && reflStr>0 ? 1f :
            ReflectionsActive && cfg.CloudMirror ? (sharp ? 2f : 1f) : 0f);
        material.SetVector(PropSeaParams, new Vector4(solver.CurrentFoamFactor, reflStr, stormDark, flash));
        material.SetVector(PropSeaParams2, new Vector4(
            Mathf.Clamp01(solver.CurrentSeaState / 8f),
            rain,
            ReflectionsActive ? WutheringTidesConfig.QualityUltra : currentQuality,
            env.UseSpecProbe && cover < 0.99f ? 1f - cover : 0f));
    }

    static Color ShadedSky(Color sky, float cover, float ceiling)
    {
        // Preserve an already dark night sky and remove the warm daylight cast
        // under deep cloud. The ceiling is an upper bound, not an ambient floor.
        float luma = sky.r * 0.2126f + sky.g * 0.7152f + sky.b * 0.0722f;
        Color cloud = new Color(0.84f, 1f, 1.19f) * Mathf.Min(ceiling, luma * 0.72f);
        return ToShaderColor(Color.Lerp(sky, cloud, cover));
    }

    static Color ToShaderColor(Color c)
    {
        return QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c;
    }

    public void Dispose()
    {
        SetVisible(false);
        if (currentMesh != null)
        {
            ReleaseResource(currentMesh);
            currentMesh = null;
        }
        if (material != null)
        {
            ReleaseResource(material);
            material = null;
        }
        if (surfaceGo != null)
        {
            ReleaseResource(surfaceGo);
            surfaceGo = null;
        }
        meshFilter = null;
        meshRenderer = null;
        currentQuality = -1;
    }
}
