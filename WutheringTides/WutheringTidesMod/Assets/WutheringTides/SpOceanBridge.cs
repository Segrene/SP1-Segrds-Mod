// SpOceanBridge.cs - Defensive zero-fight reflection bridge to SimplePlanes 1 and WutheringWinds.
//
// Zero edits to WutheringWinds:
//   Tier 1: Binds official public static WutheringWinds.TrySampleSeaWeather(...) if present.
//   Tier 2: Safely reads current WutheringWinds 1.5 runtime state via cached reflection fields.
//   Tier 3: Falls back cleanly to vanilla WindManager + TOD_Sky when WutheringWinds is absent or off.
//
// Performance win:
//   Hides vanilla TasharenWater Renderer(s) while active so TasharenWater.OnWillRenderObject()
//   skips its expensive 1024x1024 planar reflection camera pass every frame, while preserving
//   TasharenWater.instance for ViewDistance compatibility and WaterVolume for SP1 physics.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using SgModUi;

internal class SpOceanBridge
{
    const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    delegate bool TrySampleSeaWeatherDelegate(
        Vector3 absWorldPos,
        out Vector2 windXZ,
        out float intensity,
        out float rainRate,
        out float lightningFlash,
        out float cloudDarkness,
        out float simTime);

    bool resolved;
    readonly List<string> missingNotes = new List<string>();

    // GameWorld
    Type tGameWorld;
    PropertyInfo pWorldInst, pSeaLevel, pFloatingOrigin;

    // WindManager
    Type tWindMgr;
    PropertyInfo pWindInst, pWindVel;

    // EnvironmentManager & TOD_Sky
    Type tEnvMgr;
    PropertyInfo pEnvInst, pEnvSky;
    PropertyInfo pTodLightDir, pTodSunDir, pTodLightCol, pTodLightInt, pTodSunVis, pTodMoonVis;
    PropertyInfo pTodSunSky, pTodMoonSky, pTodFogCol, pTodAmbCol, pTodLerp;
    FieldInfo fTodClouds, fTodAtmos;
    PropertyInfo pTodClouds, pTodAtmos;
    FieldInfo fCloudCov, fAtmosFog;
    PropertyInfo pCloudCov, pAtmosFog;

    // CameraManagerScript & XRCameraManagerScript
    Type tCamMgr;
    PropertyInfo pCamInst, pCamMain, pCamXrMgr;
    FieldInfo fXrCamInst;
    PropertyInfo pXrCamEnabled, pXrCamMain;

    // Vanilla Water (TasharenWater, WaterScript, WaterReflectionClipPlaneScript)
    Type tTasharenWater, tWaterScript, tReflClip;
    FieldInfo fTasharenInst;
    PropertyInfo pWaterInst;

    struct SuppressedRenderer
    {
        public Renderer Ren;
        public bool OriginalEnabled;
    }
    readonly List<SuppressedRenderer> suppressedRenderers = new List<SuppressedRenderer>(8);
    bool vanillaWaterSuppressed;
    float nextWaterScan;
    // Stock ship wakes drawn under the clouds while the WT ocean is shown (see ShipWakeSorter)
    readonly ShipWakeSorter wakeSorter = new ShipWakeSorter();
    float nextWakeScan;
    int detectedWaterLayer = 4;

    // Player aircraft & BuoyancyForce (only scanned when near sea level)
    Type tLevelBase, tBuoyancyForce, tPartInFluid;
    PropertyInfo pCurLevel, pPlayerAc, pAcMainCockpit;
    PropertyInfo pBuoyRb, pBuoyCol, pBuoyScale, pBuoyVol;
    FieldInfo fBuoyWeight, fBuoyOrigMass, fWaterFluidVol, fFluidDensity;
    Component[] cachedBuoyancy = new Component[0];
    float nextBuoyancyScan;

    // Stock warships & aircraft carriers (SinkableShipScript, AircraftCarrierScript, DestroyerScript, BrownPearlScript)
    Type tSinkableShip, tCarrierScript, tDestroyerScript, tBrownPearl;
    PropertyInfo pShipSinking, pShipEngineDisabled, pShipRb;
    FieldInfo fShipLength, fShipWidth, fCarrierSpeed, fDestroyerTopSpeed;

    class StockShipRec
    {
        public GameObject Go;
        public Transform Tr;
        public Rigidbody Rb;
        public Component Sinkable;
        public Component Carrier;
        public Component Destroyer;
        public Component BrownPearl;
        public bool IsCarrier;
        public float LengthM;
        public float WidthM;
        public float BaseWaterlineOffsetY;
        public float TargetCruiseSpeed;
        public float HeadingYawDeg;
        public RigidbodyConstraints OrigConstraints;
        public bool OrigUseGravity;
        public float AgeSec;
        public bool ActiveControl;
        public bool ReleasedForSinking;
    }
    readonly List<StockShipRec> trackedShips = new List<StockShipRec>(12);
    float nextShipScan;
    int lastActiveShipCount;

    // Optional WutheringWinds link (Tier 1 official contract -> Tier 2 WW 1.5 cached fallback)
    bool wwProbed;
    float nextWwProbe;
    TrySampleSeaWeatherDelegate wwOfficialSample;
    FieldInfo fWwInstance, fWwCfg, fWwWeatherActive, fWwSimTime, fWwSkyFlash, fWwRainCov, fWwViewDark;
    FieldInfo fCfgEnabled, fCfgIntensity, fCfgRainEnabled, fCfgRainInt, fCfgSkyStorm, fCfgDeckEnabled;
    MethodInfo mFreeWind;
    readonly object[] freeWindArgs = new object[2];

    public string MissingSummary { get { return missingNotes.Count == 0 ? "none" : string.Join(", ", missingNotes.ToArray()); } }
    public int WaterLayer { get { return detectedWaterLayer; } }
    public bool VanillaWaterSuppressed { get { return vanillaWaterSuppressed && suppressedRenderers.Count > 0; } }
    public int SuppressedRendererCount { get { return suppressedRenderers.Count; } }
    public bool WutheringWindsOfficialApi { get { return wwOfficialSample != null; } }
    public bool WutheringWindsFallbackBound { get { return fWwInstance != null && fWwCfg != null && mFreeWind != null; } }
    public int CachedBuoyancyCount { get { return cachedBuoyancy.Length; } }
    public int TrackedShipCount { get { return trackedShips.Count; } }
    public int ActiveShipCount { get { return lastActiveShipCount; } }
    public bool IsXrActive { get; private set; }

    public void Resolve()
    {
        if (resolved) return;
        resolved = true;
        missingNotes.Clear();

        // GameWorld
        tGameWorld = GameUi.FindType("Assets.Game.GameWorld");
        if (tGameWorld != null)
        {
            pWorldInst = tGameWorld.GetProperty("Instance", AnyStatic);
            pSeaLevel = tGameWorld.GetProperty("SeaLevel", AnyInst);
            pFloatingOrigin = tGameWorld.GetProperty("FloatingOriginOffset", AnyInst);
        }
        else missingNotes.Add("GameWorld");

        // WindManager
        tWindMgr = GameUi.FindType("Assets.Game.WindManager");
        if (tWindMgr != null)
        {
            pWindInst = tWindMgr.GetProperty("Instance", AnyStatic);
            pWindVel = tWindMgr.GetProperty("WindVelocity", AnyInst);
        }

        // EnvironmentManager & TOD_Sky
        tEnvMgr = GameUi.FindType("Assets.Game.EnvironmentManager");
        if (tEnvMgr != null)
        {
            pEnvInst = tEnvMgr.GetProperty("Instance", AnyStatic);
            pEnvSky = tEnvMgr.GetProperty("SkyScript", AnyInst);
        }

        var tTodSky = GameUi.FindType("TOD_Sky");
        if (tTodSky != null)
        {
            pTodLightDir = tTodSky.GetProperty("LightDirection", AnyInst);
            pTodSunDir = tTodSky.GetProperty("SunDirection", AnyInst);
            pTodLightCol = tTodSky.GetProperty("LightColor", AnyInst);
            pTodLightInt = tTodSky.GetProperty("LightIntensity", AnyInst);
            pTodSunVis = tTodSky.GetProperty("SunVisibility", AnyInst);
            pTodMoonVis = tTodSky.GetProperty("MoonVisibility", AnyInst);
            pTodSunSky = tTodSky.GetProperty("SunSkyColor", AnyInst);
            pTodMoonSky = tTodSky.GetProperty("MoonSkyColor", AnyInst);
            pTodFogCol = tTodSky.GetProperty("FogColor", AnyInst);
            pTodAmbCol = tTodSky.GetProperty("AmbientColor", AnyInst);
            pTodLerp = tTodSky.GetProperty("LerpValue", AnyInst);
            fTodClouds = tTodSky.GetField("Clouds", AnyInst);
            pTodClouds = tTodSky.GetProperty("Clouds", AnyInst);
            fTodAtmos = tTodSky.GetField("Atmosphere", AnyInst);
            pTodAtmos = tTodSky.GetProperty("Atmosphere", AnyInst);

            Type tCloud = fTodClouds != null ? fTodClouds.FieldType : (pTodClouds != null ? pTodClouds.PropertyType : null);
            if (tCloud != null)
            {
                fCloudCov = tCloud.GetField("Coverage", AnyInst);
                pCloudCov = tCloud.GetProperty("Coverage", AnyInst);
            }
            Type tAtmos = fTodAtmos != null ? fTodAtmos.FieldType : (pTodAtmos != null ? pTodAtmos.PropertyType : null);
            if (tAtmos != null)
            {
                fAtmosFog = tAtmos.GetField("Fogginess", AnyInst);
                pAtmosFog = tAtmos.GetProperty("Fogginess", AnyInst);
            }
        }

        // CameraManagerScript & XRCameraManagerScript (VR)
        tCamMgr = GameUi.FindType("Assets.Scripts.Levels.Camera.CameraManagerScript");
        if (tCamMgr != null)
        {
            pCamInst = tCamMgr.GetProperty("Instance", AnyStatic);
            pCamMain = tCamMgr.GetProperty("MainCamera", AnyInst);
            pCamXrMgr = tCamMgr.GetProperty("XRCameraManager", AnyInst);
        }
        var tXrCam = GameUi.FindType("Assets.Scripts.XR.XRCameraManagerScript");
        if (tXrCam != null)
        {
            fXrCamInst = tXrCam.GetField("_instance", AnyStatic);
            pXrCamEnabled = tXrCam.GetProperty("XrCamerasEnabled", AnyInst);
            pXrCamMain = tXrCam.GetProperty("MainCamera", AnyInst);
        }

        // Vanilla water scripts
        tTasharenWater = GameUi.FindType("TasharenWater");
        if (tTasharenWater != null) fTasharenInst = tTasharenWater.GetField("instance", AnyStatic);
        tWaterScript = GameUi.FindType("Assets.Scripts.WaterScript");
        if (tWaterScript != null) pWaterInst = tWaterScript.GetProperty("Instance", AnyStatic);
        tReflClip = GameUi.FindType("Assets.Scripts.Levels.Camera.WaterReflectionClipPlaneScript");

        // Aircraft & BuoyancyForce
        tLevelBase = GameUi.FindType("Assets.Scripts.Levels.LevelBase");
        if (tLevelBase != null)
        {
            pCurLevel = tLevelBase.GetProperty("CurrentLevel", AnyStatic);
            pPlayerAc = tLevelBase.GetProperty("PlayerControlledAircraft", AnyInst);
        }
        var tAc = GameUi.FindType("Assets.Scripts.Parts.AircraftScript");
        if (tAc != null) pAcMainCockpit = tAc.GetProperty("MainCockpit", AnyInst);

        tBuoyancyForce = GameUi.FindType("BuoyancyForce");
        tPartInFluid = GameUi.FindType("PartInFluidVolumeScript");
        if (tBuoyancyForce != null && tPartInFluid != null)
        {
            pBuoyRb = tPartInFluid.GetProperty("BuoyanceForceRigidBody", AnyInst);
            pBuoyCol = tPartInFluid.GetProperty("BuoyancyCollider", AnyInst);
            pBuoyScale = tPartInFluid.GetProperty("BuoyancyScale", AnyInst);
            pBuoyVol = tPartInFluid.GetProperty("PartVolume", AnyInst);
            fBuoyWeight = tPartInFluid.GetField("_weightFactor", AnyInst);
            fBuoyOrigMass = tPartInFluid.GetField("_originalMass", AnyInst);
            fWaterFluidVol = tPartInFluid.GetField("_waterFluidVolume", AnyStatic);
            var tFluidVol = GameUi.FindType("FluidVolume");
            if (tFluidVol != null) fFluidDensity = tFluidVol.GetField("density", AnyInst);
        }

        // Stock warships & carriers
        tSinkableShip = GameUi.FindType("Assets.Scripts.Levels.SinkableShipScript");
        if (tSinkableShip != null)
        {
            pShipSinking = tSinkableShip.GetProperty("Sinking", AnyInst);
            pShipEngineDisabled = tSinkableShip.GetProperty("EngineDisabled", AnyInst);
            pShipRb = tSinkableShip.GetProperty("RigidBody", AnyInst);
            fShipLength = tSinkableShip.GetField("_shipLength", AnyInst);
            fShipWidth = tSinkableShip.GetField("_shipWidth", AnyInst);
        }
        tCarrierScript = GameUi.FindType("Assets.Scripts.Levels.AircraftCarrierScript");
        if (tCarrierScript != null) fCarrierSpeed = tCarrierScript.GetField("Speed", AnyInst);
        tDestroyerScript = GameUi.FindType("Assets.Scripts.Levels.Enemies.DestroyerScript");
        if (tDestroyerScript != null) fDestroyerTopSpeed = tDestroyerScript.GetField("_topSpeed", AnyInst);
        tBrownPearl = GameUi.FindType("Assets.Scripts.Levels.Enemies.BrownPearlScript");
    }

    public bool TryGetSeaLevel(out float seaLevelAbs, out Vector3 originOffset)
    {
        seaLevelAbs = 0f;
        originOffset = Vector3.zero;
        if (pWorldInst == null || pSeaLevel == null) return false;
        try
        {
            object gw = pWorldInst.GetValue(null, null);
            if (gw == null) return false;
            float? sl = (float?)pSeaLevel.GetValue(gw, null);
            if (!sl.HasValue) return false;
            seaLevelAbs = sl.Value;
            if (pFloatingOrigin != null) originOffset = (Vector3)pFloatingOrigin.GetValue(gw, null);
            return true;
        }
        catch (Exception) { return false; }
    }

    public Camera GetMainCamera()
    {
        IsXrActive = false;
        if (pCamInst != null)
        {
            try
            {
                object mgr = pCamInst.GetValue(null, null);
                if (mgr != null)
                {
                    if (pCamXrMgr != null && pXrCamEnabled != null && pXrCamMain != null)
                    {
                        var xrMgr = pCamXrMgr.GetValue(mgr, null) as UnityEngine.Object;
                        if (xrMgr != null)
                        {
                            object en = pXrCamEnabled.GetValue(xrMgr, null);
                            if (en is bool && (bool)en)
                            {
                                var xrCam = pXrCamMain.GetValue(xrMgr, null) as Camera;
                                if (xrCam != null)
                                {
                                    IsXrActive = true;
                                    return xrCam;
                                }
                            }
                        }
                    }
                    if (pCamMain != null)
                    {
                        var cam = pCamMain.GetValue(mgr, null) as Camera;
                        if (cam != null && cam.isActiveAndEnabled) return cam;
                    }
                }
            }
            catch (Exception) { }
        }
        if (fXrCamInst != null && pXrCamEnabled != null && pXrCamMain != null)
        {
            try
            {
                var xrMgr = fXrCamInst.GetValue(null) as UnityEngine.Object;
                if (xrMgr != null)
                {
                    object en = pXrCamEnabled.GetValue(xrMgr, null);
                    if (en is bool && (bool)en)
                    {
                        var xrCam = pXrCamMain.GetValue(xrMgr, null) as Camera;
                        if (xrCam != null)
                        {
                            IsXrActive = true;
                            return xrCam;
                        }
                    }
                }
            }
            catch (Exception) { }
        }
        Camera active = GameUi.ActiveMainCamera;
        if (active != null)
        {
            IsXrActive = active.stereoEnabled || GameUi.HmdActive;
            return active;
        }
        return Camera.main;
    }

    public Vector3 GetVanillaWindVelocity()
    {
        if (pWindInst == null || pWindVel == null) return Vector3.zero;
        try
        {
            object wm = pWindInst.GetValue(null, null);
            if (wm == null) return Vector3.zero;
            return (Vector3)pWindVel.GetValue(wm, null);
        }
        catch (Exception) { return Vector3.zero; }
    }

    // ---------------- Vanilla Water Suppression & Clean Restoration ----------------

    public void SuppressVanillaWater(bool suppress)
    {
        if (!suppress)
        {
            RestoreVanillaWater();
            return;
        }

        // Prune destroyed renderers (level reload) and periodically re-check until TasharenWater finishes Start()
        for (int i = suppressedRenderers.Count - 1; i >= 0; i--)
        {
            if (suppressedRenderers[i].Ren == null) suppressedRenderers.RemoveAt(i);
        }

        float now = Time.realtimeSinceStartup;
        if (suppressedRenderers.Count == 0 || now >= nextWaterScan)
        {
            nextWaterScan = now + 1.5f;
            ScanAndRecordVanillaWater();
        }

        for (int i = 0; i < suppressedRenderers.Count; i++)
        {
            Renderer r = suppressedRenderers[i].Ren;
            if (r != null && r.enabled) r.enabled = false;
        }
        vanillaWaterSuppressed = true;

        if (now >= nextWakeScan)
        {
            nextWakeScan = now + 2.0f;
            wakeSorter.Prune();
            ScanShipWakes();
        }
    }

    void ScanShipWakes()
    {
        try
        {
            if (tCarrierScript != null) TrackWakesOfType(tCarrierScript);
            if (tDestroyerScript != null) TrackWakesOfType(tDestroyerScript);
        }
        catch (Exception) { }
    }

    static readonly string[] WakeProperties = { "WaterTrail", "WaterTrail2" };
    static readonly string[] WakeChildNames = { "WaterTrail", "WaterTrailReal", "PropWash" };

    void TrackWakesOfType(Type shipType)
    {
        UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(shipType);
        if (found == null) return;
        for (int i = 0; i < found.Length; i++)
        {
            var ship = found[i] as Component;
            if (ship == null) continue;
            for (int k = 0; k < WakeProperties.Length; k++)
            {
                PropertyInfo p = shipType.GetProperty(WakeProperties[k], AnyInst);
                var ps = p != null ? p.GetValue(ship, null) as Component : null;
                if (ps != null) TrackWakeRenderers(ps.transform);
            }
            for (int k = 0; k < WakeChildNames.Length; k++)
                TrackWakeRenderers(ship.transform.Find(WakeChildNames[k]));
        }
    }

    void TrackWakeRenderers(Transform root)
    {
        if (root == null) return;
        var rens = root.GetComponentsInChildren<ParticleSystemRenderer>(true);
        for (int i = 0; i < rens.Length; i++) wakeSorter.Track(rens[i]);
    }

    void ScanAndRecordVanillaWater()
    {
        try
        {
            if (fTasharenInst != null)
            {
                var tw = fTasharenInst.GetValue(null) as Component;
                if (tw != null)
                {
                    detectedWaterLayer = tw.gameObject.layer;
                    RecordRenderer(tw.GetComponent<Renderer>());
                }
            }

            if (pWaterInst != null)
            {
                var ws = pWaterInst.GetValue(null, null) as Component;
                if (ws != null)
                {
                    var rens = ws.GetComponentsInChildren<Renderer>(true);
                    for (int i = 0; i < rens.Length; i++)
                    {
                        if (rens[i] == null) continue;
                        if (rens[i].gameObject.name.StartsWith("WT_", StringComparison.Ordinal)) continue;
                        RecordRenderer(rens[i]);
                    }
                }
            }

            if (tReflClip != null)
            {
                var clipObj = UnityEngine.Object.FindObjectOfType(tReflClip) as Component;
                if (clipObj != null) RecordRenderer(clipObj.GetComponent<Renderer>());
            }
        }
        catch (Exception) { }
    }

    void RecordRenderer(Renderer r)
    {
        if (r == null) return;
        for (int i = 0; i < suppressedRenderers.Count; i++)
            if (suppressedRenderers[i].Ren == r) return;
        suppressedRenderers.Add(new SuppressedRenderer { Ren = r, OriginalEnabled = r.enabled });
    }

    public void RestoreVanillaWater()
    {
        for (int i = 0; i < suppressedRenderers.Count; i++)
        {
            Renderer r = suppressedRenderers[i].Ren;
            if (r != null) r.enabled = suppressedRenderers[i].OriginalEnabled;
        }
        suppressedRenderers.Clear();
        vanillaWaterSuppressed = false;
        nextWaterScan = 0f;
        wakeSorter.Restore();
        nextWakeScan = 0f;
    }

    public void InvalidateSceneCaches()
    {
        cachedBuoyancy = new Component[0];
        nextBuoyancyScan = 0f;
        nextWaterScan = 0f;
        nextWakeScan = 0f;
        nextShipScan = 0f;
        lastActiveShipCount = 0;
    }

    // ---------------- TOD_Sky Lighting & Atmosphere ----------------

    public OceanEnvironment SampleEnvironment()
    {
        OceanEnvironment env = OceanEnvironment.CreateDefaultDaylight();
        if (pEnvInst == null || pEnvSky == null) return env;
        try
        {
            object em = pEnvInst.GetValue(null, null);
            if (em == null) return env;
            var sky = pEnvSky.GetValue(em, null) as UnityEngine.Object;
            if (sky == null) return env;

            if (pTodLightDir != null) env.SunDirection = (Vector3)pTodLightDir.GetValue(sky, null);
            else if (pTodSunDir != null) env.SunDirection = (Vector3)pTodSunDir.GetValue(sky, null);
            if (env.SunDirection.y < 0.04f) env.SunDirection = new Vector3(env.SunDirection.x, 0.04f, env.SunDirection.z).normalized;

            float lightInt = pTodLightInt != null ? (float)pTodLightInt.GetValue(sky, null) : 1f;
            Color lightCol = pTodLightCol != null ? (Color)pTodLightCol.GetValue(sky, null) : Color.white;
            env.SunColor = lightCol * Mathf.Clamp(lightInt, 0.08f, 1.8f);

            float lerpVal = pTodLerp != null ? Mathf.Clamp01((float)pTodLerp.GetValue(sky, null)) : 1f;
            env.Daylight = lerpVal;

            float sunVis = pTodSunVis != null ? (float)pTodSunVis.GetValue(sky, null) : lerpVal;
            float moonVis = pTodMoonVis != null ? (float)pTodMoonVis.GetValue(sky, null) : (1f - lerpVal);
            env.SunVisibility = Mathf.Clamp01(Mathf.Max(sunVis, moonVis * 0.45f));

            Color sunSky = pTodSunSky != null ? (Color)pTodSunSky.GetValue(sky, null) : env.ZenithColor;
            Color moonSky = pTodMoonSky != null ? (Color)pTodMoonSky.GetValue(sky, null) : new Color(0.03f, 0.05f, 0.09f);
            Color fogCol = pTodFogCol != null ? (Color)pTodFogCol.GetValue(sky, null) : RenderSettings.fogColor;
            Color ambCol = pTodAmbCol != null ? (Color)pTodAmbCol.GetValue(sky, null) : RenderSettings.ambientLight;

            env.ZenithColor = Color.Lerp(moonSky, sunSky, lerpVal);
            env.HorizonColor = RenderSettings.fog ? Color.Lerp(fogCol, RenderSettings.fogColor, 0.55f) : Color.Lerp(ambCol, fogCol, 0.65f);

            float cloudCov = 0f;
            object cloudsObj = GetFieldOrProp(sky, fTodClouds, pTodClouds);
            if (cloudsObj != null) cloudCov = GetFloat(cloudsObj, fCloudCov, pCloudCov, 0f);
            float atmosFog = 0f;
            object atmosObj = GetFieldOrProp(sky, fTodAtmos, pTodAtmos);
            if (atmosObj != null) atmosFog = GetFloat(atmosObj, fAtmosFog, pAtmosFog, 0f);
            env.SkyOvercast = Mathf.Clamp01(Mathf.Max(cloudCov * 0.7f, atmosFog));
            env.UseSpecProbe = true;
        }
        catch (Exception) { }
        return env;
    }

    // ---------------- Two-Tier WutheringWinds Integration ----------------

    void EnsureWutheringWindsProbed()
    {
        if (wwProbed) return;
        float now = Time.realtimeSinceStartup;
        if (now < nextWwProbe) return;
        nextWwProbe = now + 2.0f;

        BindWeatherProvider(GameUi.FindType("WutheringWinds"));
    }

    void BindWeatherProvider(Type tWw)
    {
        if (tWw == null) return;
        wwProbed = true;

        // Tier 1: Official pull API (WutheringWinds 1.7+)
        try
        {
            var paramTypes = new[]
            {
                typeof(Vector3),
                typeof(Vector2).MakeByRefType(),
                typeof(float).MakeByRefType(),
                typeof(float).MakeByRefType(),
                typeof(float).MakeByRefType(),
                typeof(float).MakeByRefType(),
                typeof(float).MakeByRefType()
            };
            MethodInfo m = tWw.GetMethod("TrySampleSeaWeather", BindingFlags.Static | BindingFlags.Public, null, paramTypes, null);
            if (m != null && m.ReturnType == typeof(bool))
            {
                wwOfficialSample = Delegate.CreateDelegate(typeof(TrySampleSeaWeatherDelegate), m, false) as TrySampleSeaWeatherDelegate;
            }
        }
        catch (Exception) { wwOfficialSample = null; }

        if (wwOfficialSample != null) return;

        // Tier 2: Defensive compatibility fallback for WutheringWinds 1.5 (zero edits to WW)
        try
        {
            fWwInstance = tWw.GetField("instance", AnyStatic);
            fWwCfg = tWw.GetField("cfg", AnyInst);
            fWwWeatherActive = tWw.GetField("weatherActive", AnyInst);
            fWwSimTime = tWw.GetField("simTime", AnyInst);
            fWwSkyFlash = tWw.GetField("skyFlash", AnyInst);
            fWwRainCov = tWw.GetField("rainCoverage", AnyInst);
            fWwViewDark = tWw.GetField("viewDarkness", AnyInst);

            Type tCfg = GameUi.FindType("WutheringWindsConfig");
            if (tCfg != null)
            {
                fCfgEnabled = tCfg.GetField("Enabled", AnyInst);
                fCfgIntensity = tCfg.GetField("Intensity", AnyInst);
                fCfgRainEnabled = tCfg.GetField("RainEnabled", AnyInst);
                fCfgRainInt = tCfg.GetField("RainIntensity", AnyInst);
                fCfgSkyStorm = tCfg.GetField("SkyStormOverride", AnyInst);
                fCfgDeckEnabled = tCfg.GetField("CloudDeckEnabled", AnyInst);
            }

            Type tSolver = GameUi.FindType("StormFieldSolver");
            if (tSolver != null && tCfg != null)
            {
                mFreeWind = tSolver.GetMethod("FreeWind", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(float), tCfg }, null);
            }
        }
        catch (Exception)
        {
            fWwInstance = null;
            fWwCfg = null;
            mFreeWind = null;
        }
    }

    public SeaWeatherInput SampleWeather(Vector3 absSurfacePos, bool linkWutheringWinds, float fallbackSimTime)
    {
        var result = new SeaWeatherInput
        {
            SimTime = fallbackSimTime
        };

        if (linkWutheringWinds)
        {
            EnsureWutheringWindsProbed();

            // Tier 1: Official public static contract
            if (wwOfficialSample != null)
            {
                try
                {
                    Vector2 windXZ;
                    float intensity, rain, flash, darkness, simT;
                    if (wwOfficialSample(absSurfacePos, out windXZ, out intensity, out rain, out flash, out darkness, out simT))
                    {
                        result.WindXZ = windXZ;
                        result.StormIntensity = Mathf.Clamp(intensity, 0f, 2f);
                        result.RainRate = Mathf.Clamp(rain, 0f, 2f);
                        result.LightningFlash = Mathf.Clamp01(flash);
                        result.CloudDarkness = Mathf.Clamp01(darkness);
                        result.SimTime = simT;
                        result.FromWutheringWinds = true;
                        result.UsingOfficialApi = true;
                        return result;
                    }
                }
                catch (Exception) { }
            }

            // Tier 2: WutheringWinds 1.5 cached fallback
            if (fWwInstance != null && fWwCfg != null && mFreeWind != null)
            {
                try
                {
                    var ww = fWwInstance.GetValue(null) as MonoBehaviour;
                    if (ww != null && ww.isActiveAndEnabled)
                    {
                        object cfgObj = fWwCfg.GetValue(ww);
                        bool wwEnabled = cfgObj != null && fCfgEnabled != null && (bool)fCfgEnabled.GetValue(cfgObj);
                        if (wwEnabled)
                        {
                            float simT = fWwSimTime != null ? (float)fWwSimTime.GetValue(ww) : fallbackSimTime;
                            freeWindArgs[0] = simT;
                            freeWindArgs[1] = cfgObj;
                            Vector3 freeWind = (Vector3)mFreeWind.Invoke(null, freeWindArgs);
                            Vector3 vanilla = GetVanillaWindVelocity();

                            // Sea-level effective surface wind (~0.90x WW free wind + vanilla base)
                            result.WindXZ = new Vector2(vanilla.x + freeWind.x * 0.90f, vanilla.z + freeWind.z * 0.90f);

                            float intensityPct = fCfgIntensity != null ? (float)fCfgIntensity.GetValue(cfgObj) : 100f;
                            float intensity = Mathf.Clamp(intensityPct * 0.01f, 0f, 2f);
                            result.StormIntensity = intensity;

                            bool rainOn = fCfgRainEnabled != null && (bool)fCfgRainEnabled.GetValue(cfgObj);
                            float rainPct = fCfgRainInt != null ? (float)fCfgRainInt.GetValue(cfgObj) : 100f;
                            float rainCov = fWwRainCov != null ? (float)fWwRainCov.GetValue(ww) : 1f;
                            result.RainRate = rainOn ? Mathf.Clamp(rainPct * 0.01f * intensity * rainCov, 0f, 2f) : 0f;

                            result.LightningFlash = fWwSkyFlash != null ? Mathf.Clamp01((float)fWwSkyFlash.GetValue(ww)) : 0f;

                            bool skyStorm = fCfgSkyStorm != null && (bool)fCfgSkyStorm.GetValue(cfgObj);
                            float viewDark = fWwViewDark != null ? (float)fWwViewDark.GetValue(ww) : 0f;
                            result.CloudDarkness = skyStorm
                                ? Mathf.Clamp01(Mathf.Max(intensity * 0.72f, viewDark))
                                : Mathf.Clamp01(viewDark * 0.6f);

                            result.SimTime = simT;
                            result.FromWutheringWinds = true;
                            result.UsingOfficialApi = false;
                            return result;
                        }
                    }
                }
                catch (Exception) { }
            }
        }

        // Tier 3: Standalone vanilla WindManager fallback
        Vector3 baseWind = GetVanillaWindVelocity();
        result.WindXZ = new Vector2(baseWind.x, baseWind.z);
        result.StormIntensity = Mathf.Clamp01(result.WindXZ.magnitude / 22f);
        result.RainRate = 0f;
        result.LightningFlash = 0f;
        result.CloudDarkness = 0f;
        result.FromWutheringWinds = false;
        return result;
    }

    // ---------------- Zero-Overhead Near-Surface Wave Buoyancy ----------------

    public float GetPlayerAltitudeAboveSea(float flatWaterSceneY)
    {
        if (pCurLevel == null || pPlayerAc == null || pAcMainCockpit == null) return 9999f;
        try
        {
            object lvl = pCurLevel.GetValue(null, null);
            if (lvl == null) return 9999f;
            object ac = pPlayerAc.GetValue(lvl, null);
            if (ac == null) return 9999f;
            var cockpit = pAcMainCockpit.GetValue(ac, null) as Component;
            if (cockpit == null) return 9999f;
            return cockpit.transform.position.y - flatWaterSceneY;
        }
        catch (Exception) { return 9999f; }
    }

    public int StepNearSurfaceBuoyancy(
        WaveFieldSolver solver,
        float flatWaterSceneY,
        Vector3 originOffset,
        float strengthScale,
        float fixedDt)
    {
        if (tBuoyancyForce == null || pBuoyRb == null || pBuoyCol == null || solver == null) return 0;

        float maxAmp = solver.MaxWaveAmplitude;
        if (maxAmp < 0.03f || strengthScale <= 0.001f) return 0;

        // Fast high-altitude early-out: zero scans and zero math during normal flight
        float playerAlt = GetPlayerAltitudeAboveSea(flatWaterSceneY);
        float activeBand = maxAmp + 10f;
        if (playerAlt > activeBand + 45f && cachedBuoyancy.Length == 0) return 0;

        float now = Time.realtimeSinceStartup;
        if (now >= nextBuoyancyScan && playerAlt < activeBand + 110f)
        {
            nextBuoyancyScan = now + 2.0f;
            try
            {
                var found = UnityEngine.Object.FindObjectsOfType(tBuoyancyForce);
                if (found != null && found.Length > 0)
                {
                    cachedBuoyancy = new Component[found.Length];
                    for (int i = 0; i < found.Length; i++) cachedBuoyancy[i] = found[i] as Component;
                }
                else cachedBuoyancy = new Component[0];
            }
            catch (Exception) { cachedBuoyancy = new Component[0]; }
        }

        if (cachedBuoyancy.Length == 0) return 0;

        // Read vanilla water density once per tick
        float fluidDensity = 1000f;
        try
        {
            if (fWaterFluidVol != null && fFluidDensity != null)
            {
                object fv = fWaterFluidVol.GetValue(null);
                if (fv != null) fluidDensity = (float)fFluidDensity.GetValue(fv);
            }
        }
        catch (Exception) { }

        float gDt = Mathf.Abs(Physics.gravity.y) * fixedDt;
        int affected = 0;

        for (int i = 0; i < cachedBuoyancy.Length; i++)
        {
            Component bf = cachedBuoyancy[i];
            if (bf == null || !bf.gameObject.activeInHierarchy) continue;

            // Fast altitude reject before touching collider or wave solver
            float approxY = bf.transform.position.y;
            if (Mathf.Abs(approxY - flatWaterSceneY) > activeBand) continue;

            try
            {
                var col = pBuoyCol.GetValue(bf, null) as Collider;
                if (col == null || !col.enabled) continue;
                Bounds b = col.bounds;
                if (b.min.y > flatWaterSceneY + maxAmp + 1f || b.max.y < flatWaterSceneY - maxAmp - 1f) continue;

                var rb = pBuoyRb.GetValue(bf, null) as Rigidbody;
                if (rb == null || rb.isKinematic) continue;

                double absX = (double)b.center.x + (double)originOffset.x;
                double absZ = (double)b.center.z + (double)originOffset.z;
                float waveH;
                Vector3 waveN;
                solver.SampleSurface(absX, absZ, out waveH, out waveN);

                float weightFactor = fBuoyWeight != null ? (float)fBuoyWeight.GetValue(bf) : 1.5f;
                float origMass = fBuoyOrigMass != null ? (float)fBuoyOrigMass.GetValue(bf) : 1f;
                float fullImpulse;
                if (weightFactor > 0f && origMass > 0f)
                {
                    fullImpulse = gDt * weightFactor * origMass;
                }
                else
                {
                    float partVol = pBuoyVol != null ? (float)pBuoyVol.GetValue(bf, null) : 1f;
                    float buoyScale = pBuoyScale != null ? (float)pBuoyScale.GetValue(bf, null) : 1f;
                    fullImpulse = gDt * fluidDensity * partVol * 0.01f * buoyScale;
                }

                Vector3 deltaImp = WaveBuoyancyMath.ComputeDeltaWaveImpulse(
                    b.min.y, b.max.y, flatWaterSceneY, waveH, waveN,
                    rb.velocity, fullImpulse, origMass > 0f ? origMass : rb.mass, strengthScale, fixedDt);

                if (deltaImp.sqrMagnitude > 1e-8f)
                {
                    rb.AddForceAtPosition(deltaImp, b.center, ForceMode.Impulse);
                    affected++;
                }
            }
            catch (Exception) { }
        }
        return affected;
    }

    // ---------------- Stock Aircraft Carrier & Warship Wave Motion ----------------

    public int StepStockShipWaveMotion(
        WaveFieldSolver solver,
        float flatWaterSceneY,
        Vector3 originOffset,
        Vector3 refCamScenePos,
        float motionScale,
        float fixedDt)
    {
        if (solver == null || motionScale <= 0.001f || (tSinkableShip == null && tCarrierScript == null && tDestroyerScript == null))
        {
            lastActiveShipCount = 0;
            return 0;
        }

        // Prune destroyed ships
        for (int i = trackedShips.Count - 1; i >= 0; i--)
        {
            if (trackedShips[i].Go == null || trackedShips[i].Rb == null) trackedShips.RemoveAt(i);
        }

        float now = Time.realtimeSinceStartup;
        if (now >= nextShipScan)
        {
            nextShipScan = now + 2.0f;
            ScanStockShips(flatWaterSceneY);
        }

        int active = 0;
        const float MaxActiveDistSq = 9500f * 9500f;

        for (int i = 0; i < trackedShips.Count; i++)
        {
            StockShipRec rec = trackedShips[i];
            if (rec.Go == null || rec.Rb == null || !rec.Go.activeInHierarchy) continue;

            bool sinking = IsShipSinking(rec);
            if (sinking)
            {
                if (!rec.ReleasedForSinking)
                {
                    // Hand full control back to SP1 SinkableShipScript so listing/sinking works natively
                    rec.Rb.useGravity = rec.OrigUseGravity;
                    rec.ActiveControl = false;
                    rec.ReleasedForSinking = true;
                }
                continue;
            }
            else if (rec.ReleasedForSinking)
            {
                // Ship was reset (IResettableObject.ResetObject)
                rec.ReleasedForSinking = false;
                rec.BaseWaterlineOffsetY = rec.Tr.position.y - flatWaterSceneY;
                rec.HeadingYawDeg = rec.Tr.eulerAngles.y;
                rec.AgeSec = 0f;
            }

            Vector3 pos = rec.Tr.position;
            float dxCam = pos.x - refCamScenePos.x;
            float dzCam = pos.z - refCamScenePos.z;
            if (dxCam * dxCam + dzCam * dzCam > MaxActiveDistSq)
            {
                if (rec.ActiveControl) RestoreSingleShip(rec, flatWaterSceneY);
                continue;
            }

            rec.AgeSec += fixedDt;
            // Smooth 0.35 s spawn settle delay + 1.6 s ramp so carrier deck launches start smoothly
            float ramp = Mathf.Clamp01((rec.AgeSec - 0.35f) / 1.6f);
            if (ramp <= 0.001f)
            {
                // Track clean level baseline while aircraft settles on carrier deck at spawn
                rec.BaseWaterlineOffsetY = pos.y - flatWaterSceneY;
                rec.HeadingYawDeg = rec.Tr.eulerAngles.y;
                continue;
            }

            // Read live yaw for turning ships (e.g., BrownPearl) while keeping straight ships locked on course
            if (rec.BrownPearl != null) rec.HeadingYawDeg = rec.Tr.eulerAngles.y;

            double absX = (double)pos.x + (double)originOffset.x;
            double absZ = (double)pos.z + (double)originOffset.z;
            ShipWaveTarget target = ShipWaveMath.EvaluateHullTarget(
                solver, absX, absZ, rec.HeadingYawDeg, rec.LengthM, rec.WidthM, rec.IsCarrier, motionScale * ramp);

            float targetY = flatWaterSceneY + rec.BaseWaterlineOffsetY + target.HeaveMeters;

            if (!rec.ActiveControl)
            {
                rec.OrigConstraints = rec.Rb.constraints;
                rec.OrigUseGravity = rec.Rb.useGravity;
                rec.ActiveControl = true;
            }

            if (rec.Rb.isKinematic)
            {
                Vector3 nextPos = new Vector3(pos.x, Mathf.Lerp(pos.y, targetY, 1f - Mathf.Exp(-fixedDt * 2.5f)), pos.z);
                Quaternion nextRot = Quaternion.Slerp(
                    rec.Tr.rotation,
                    Quaternion.Euler(0f, rec.HeadingYawDeg, 0f) * Quaternion.Euler(target.PitchXDeg, 0f, target.RollZDeg),
                    1f - Mathf.Exp(-fixedDt * 2.5f));
                rec.Rb.MovePosition(nextPos);
                rec.Rb.MoveRotation(nextRot);
            }
            else
            {
                // Unfreeze Y, Pitch(X), Roll(Z) while keeping yaw locked; disable gravity so hull tracks wave height
                rec.Rb.useGravity = false;
                RigidbodyConstraints wantedConstraints = rec.OrigConstraints
                    & ~RigidbodyConstraints.FreezePositionY
                    & ~RigidbodyConstraints.FreezeRotationX
                    & ~RigidbodyConstraints.FreezeRotationZ;
                if (rec.Rb.constraints != wantedConstraints) rec.Rb.constraints = wantedConstraints;

                float outVy;
                Vector3 outAngVel;
                ShipWaveMath.ComputeSmoothPhysicsDrive(
                    pos.y, targetY, rec.Rb.velocity.y,
                    rec.Tr.rotation, rec.HeadingYawDeg, target.PitchXDeg, target.RollZDeg,
                    rec.Rb.angularVelocity, rec.IsCarrier, fixedDt, out outVy, out outAngVel);

                // Preserve exact cruise speed along horizontal heading (prevents cos(pitch) decay in SP1 Update)
                Vector3 v = rec.Rb.velocity;
                bool engineDead = IsShipEngineDisabled(rec);
                if (!engineDead && rec.TargetCruiseSpeed > 0.25f)
                {
                    float yawRad = rec.HeadingYawDeg * Mathf.Deg2Rad;
                    v.x = Mathf.Sin(yawRad) * rec.TargetCruiseSpeed;
                    v.z = Mathf.Cos(yawRad) * rec.TargetCruiseSpeed;
                }
                v.y = outVy;
                rec.Rb.velocity = v;
                rec.Rb.angularVelocity = outAngVel;
            }
            active++;
        }

        lastActiveShipCount = active;
        return active;
    }

    public void RestoreAllShips(float flatWaterSceneY)
    {
        for (int i = 0; i < trackedShips.Count; i++)
        {
            StockShipRec rec = trackedShips[i];
            if (rec.Go != null && rec.Rb != null && rec.ActiveControl && !IsShipSinking(rec))
                RestoreSingleShip(rec, flatWaterSceneY);
        }
        trackedShips.Clear();
        lastActiveShipCount = 0;
        nextShipScan = 0f;
    }

    void RestoreSingleShip(StockShipRec rec, float flatWaterSceneY)
    {
        try
        {
            if (rec.Rb == null || rec.Tr == null) return;
            Vector3 p = rec.Tr.position;
            p.y = flatWaterSceneY + rec.BaseWaterlineOffsetY;
            rec.Tr.position = p;
            rec.Tr.rotation = Quaternion.Euler(0f, rec.HeadingYawDeg, 0f);
            if (!rec.Rb.isKinematic)
            {
                Vector3 v = rec.Rb.velocity;
                v.y = 0f;
                rec.Rb.velocity = v;
                rec.Rb.angularVelocity = Vector3.zero;
            }
            rec.Rb.constraints = rec.OrigConstraints;
            rec.Rb.useGravity = rec.OrigUseGravity;
            rec.ActiveControl = false;
        }
        catch (Exception) { }
    }

    void ScanStockShips(float flatWaterSceneY)
    {
        try
        {
            if (tSinkableShip != null) RegisterShipsOfType(tSinkableShip, flatWaterSceneY);
            if (tCarrierScript != null) RegisterShipsOfType(tCarrierScript, flatWaterSceneY);
            if (tDestroyerScript != null) RegisterShipsOfType(tDestroyerScript, flatWaterSceneY);
        }
        catch (Exception) { }
    }

    void RegisterShipsOfType(Type shipType, float flatWaterSceneY)
    {
        UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(shipType);
        if (found == null) return;
        for (int i = 0; i < found.Length; i++)
        {
            var comp = found[i] as Component;
            if (comp == null) continue;
            GameObject go = comp.gameObject;
            if (IsShipTracked(go)) continue;

            var rb = go.GetComponent<Rigidbody>();
            if (rb == null) continue;

            Component sinkable = tSinkableShip != null ? go.GetComponent(tSinkableShip) : null;
            Component carrier = tCarrierScript != null ? go.GetComponent(tCarrierScript) : null;
            Component destroyer = tDestroyerScript != null ? go.GetComponent(tDestroyerScript) : null;
            Component brownPearl = tBrownPearl != null ? go.GetComponent(tBrownPearl) : null;

            bool isCarrier = carrier != null || go.name.IndexOf("Carrier", StringComparison.OrdinalIgnoreCase) >= 0
                          || go.name.IndexOf("Beast", StringComparison.OrdinalIgnoreCase) >= 0
                          || go.name.IndexOf("Tiny", StringComparison.OrdinalIgnoreCase) >= 0;

            float lengthM = 0f;
            float widthM = 0f;
            if (sinkable != null)
            {
                if (fShipLength != null) lengthM = (float)fShipLength.GetValue(sinkable);
                if (fShipWidth != null) widthM = (float)fShipWidth.GetValue(sinkable);
            }
            if (lengthM < 15f || widthM < 6f)
            {
                EstimateHullDimensions(go, isCarrier, ref lengthM, ref widthM);
            }

            float cruiseSpeed = new Vector2(rb.velocity.x, rb.velocity.z).magnitude;
            if (carrier != null && fCarrierSpeed != null)
                cruiseSpeed = Mathf.Max(0f, (float)fCarrierSpeed.GetValue(carrier));
            else if (destroyer != null && fDestroyerTopSpeed != null)
                cruiseSpeed = Mathf.Max(0f, (float)fDestroyerTopSpeed.GetValue(destroyer));

            trackedShips.Add(new StockShipRec
            {
                Go = go,
                Tr = go.transform,
                Rb = rb,
                Sinkable = sinkable,
                Carrier = carrier,
                Destroyer = destroyer,
                BrownPearl = brownPearl,
                IsCarrier = isCarrier,
                LengthM = lengthM,
                WidthM = widthM,
                BaseWaterlineOffsetY = go.transform.position.y - flatWaterSceneY,
                TargetCruiseSpeed = cruiseSpeed,
                HeadingYawDeg = go.transform.eulerAngles.y,
                OrigConstraints = rb.constraints,
                OrigUseGravity = rb.useGravity
            });
        }
    }

    static void EstimateHullDimensions(GameObject go, bool isCarrier, ref float lengthM, ref float widthM)
    {
        var cols = go.GetComponentsInChildren<Collider>(false);
        if (cols != null && cols.Length > 0)
        {
            Bounds b = cols[0].bounds;
            for (int i = 1; i < cols.Length; i++)
                if (cols[i] != null && !cols[i].isTrigger) b.Encapsulate(cols[i].bounds);
            float sx = b.size.x;
            float sz = b.size.z;
            float major = Mathf.Max(sx, sz);
            float minor = Mathf.Min(sx, sz);
            if (lengthM < 15f && major >= 15f) lengthM = major;
            if (widthM < 6f && minor >= 6f) widthM = minor;
        }
        if (lengthM < 15f) lengthM = isCarrier ? 230f : 110f;
        if (widthM < 6f) widthM = isCarrier ? 46f : 16f;
    }

    bool IsShipTracked(GameObject go)
    {
        for (int i = 0; i < trackedShips.Count; i++)
            if (trackedShips[i].Go == go) return true;
        return false;
    }

    bool IsShipSinking(StockShipRec rec)
    {
        if (rec.Sinkable == null || pShipSinking == null) return false;
        try { return (bool)pShipSinking.GetValue(rec.Sinkable, null); }
        catch (Exception) { return false; }
    }

    bool IsShipEngineDisabled(StockShipRec rec)
    {
        if (rec.Sinkable == null || pShipEngineDisabled == null) return false;
        try { return (bool)pShipEngineDisabled.GetValue(rec.Sinkable, null); }
        catch (Exception) { return false; }
    }

    static object GetFieldOrProp(object target, FieldInfo f, PropertyInfo p)
    {
        if (f != null) return f.GetValue(target);
        if (p != null) return p.GetValue(target, null);
        return null;
    }

    static float GetFloat(object target, FieldInfo f, PropertyInfo p, float fallback)
    {
        object v = GetFieldOrProp(target, f, p);
        return v is float ? (float)v : fallback;
    }
}
