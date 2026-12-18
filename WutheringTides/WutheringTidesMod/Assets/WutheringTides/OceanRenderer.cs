// OceanRenderer.cs - Single-draw-call GPU ocean surface renderer for WutheringTides.
// Maintains one static concentric mesh per quality tier and updates only shader uniforms per camera.
// C# 7.3 / Unity 2022.3.9f1.
using System;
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
        if (surfaceGo != null && surfaceGo.activeSelf != visible)
            surfaceGo.SetActive(visible);
    }

    void EnsureMeshForQuality(int quality)
    {
        if (currentQuality == quality && currentMesh != null) return;
        if (currentMesh != null)
        {
            UnityEngine.Object.Destroy(currentMesh);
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

        EnsureMeshForQuality(cfg.Quality);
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
        material.SetVector(PropScatterColor, new Vector4(scatterCol.r, scatterCol.g, scatterCol.b, 1f));

        float flash = cfg.LightningSeaGlow ? Mathf.Clamp01(solver.CurrentLightningFlash) : 0f;
        float rain = cfg.RainRipples ? Mathf.Clamp(solver.CurrentRainRate, 0f, 2f) : 0f;
        float reflStr = cfg.ReflectionStrength * 0.01f;

        material.SetVector(PropSeaParams, new Vector4(solver.CurrentFoamFactor, reflStr, stormDark, flash));
        material.SetVector(PropSeaParams2, new Vector4(
            Mathf.Clamp01(solver.CurrentSeaState / 8f),
            rain,
            (float)cfg.Quality,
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
            UnityEngine.Object.Destroy(currentMesh);
            currentMesh = null;
        }
        if (material != null)
        {
            UnityEngine.Object.Destroy(material);
            material = null;
        }
        if (surfaceGo != null)
        {
            UnityEngine.Object.Destroy(surfaceGo);
            surfaceGo = null;
        }
        meshFilter = null;
        meshRenderer = null;
        currentQuality = -1;
    }
}
