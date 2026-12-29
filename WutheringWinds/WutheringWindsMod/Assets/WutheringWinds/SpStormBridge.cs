// SpStormBridge.cs - Defensive reflection bridge to SimplePlanes 1 internals for WutheringWinds.
// Coordinates cleanly with WindManager, EnvironmentManager/TOD_Sky (ViewDistance-safe fog),
// GameWorld FloatingOrigin, AircraftScript, EngineScript, PartScript, AudioStore, and CameraManagerScript.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Audio;
using SgModUi;

internal class SpStormBridge
{
    const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    bool resolved;
    readonly List<string> missingNotes = new List<string>();

    // WindManager
    Type tWindManager;
    PropertyInfo pWindInst, pWindVel;
    FieldInfo fWindSet, fWindPrevious;
    UnityEngine.Object heldWind;
    Vector3 savedSteadyWind;
    bool windErrorLogged, skyErrorLogged;

    // EnvironmentManager & TOD_Sky
    Type tEnvManager;
    PropertyInfo pEnvInst, pEnvSky, pEnvDynWeather;
    FieldInfo fEnvFogMult;
    MethodInfo mEnvApplyFog;
    FieldInfo fEnvDefaults, fPendingRestart;
    readonly WeatherTransitions transitions = new WeatherTransitions();
    readonly WeatherTransitions scatteringTransitions = new WeatherTransitions();
    internal readonly StockCloudMask CloudMask = new StockCloudMask();

    PropertyInfo pTodClouds, pTodAtmos, pTodComponents, pTodLightSource, pTodDaylight, pTodSunVisibility;
    FieldInfo fTodClouds, fTodAtmos, fTodComponents, fTodLightSource;
    FieldInfo fCloudCov, fCloudOp, fCloudBright, fAtmosBright, fAtmosFog;
    PropertyInfo pCloudCov, pCloudOp, pCloudBright, pAtmosBright, pAtmosFog;

    // GameWorld FloatingOrigin
    Type tGameWorld;
    PropertyInfo pWorldInst, pFloatingOriginOffset;

    // LevelBase / AircraftScript / BodyScript / PartScript / EngineScript
    Type tLevelBase, tAircraftScript;
    PropertyInfo pCurrentLevel, pPlayerAircraft;
    PropertyInfo pAcWindVel, pAcMainCockpit, pAcBodies, pAcParts, pAcEngines, pAcControls, pAcVelocity, pAcIsDestroyed;
    PropertyInfo pBodyRb;
    PropertyInfo pPartMaxHealth, pPartDamage, pPartConnected, pPartName, pPartObj;
    // AircraftScript.Parts is List<Part> (XML part data); each Part points at its live PartScript.
    PropertyInfo pPartDataScript;
    MethodInfo mPartOnDamaged;
    PropertyInfo pEngThrottle, pEngHealth, pEngDestroyed;
    PropertyInfo pCtrlPitch, pCtrlRoll, pCtrlYaw;

    // CameraManagerScript & XRCameraManagerScript (VR)
    Type tCamMgr;
    PropertyInfo pCamInst, pCamMain, pCamActiveCtrl, pCamXrMgr;
    FieldInfo fXrCamInst;
    PropertyInfo pXrCamEnabled, pXrCamMain;
    MethodInfo cockpitLookup;
    FieldInfo fCamActiveCtrl;
    public bool IsXrActive { get; private set; }

    // Optional FlightHUD external glitch & weather radar integration (late-bound, zero compile-time dependency)
    bool flightHudResolved;
    float nextFlightHudProbe;
    Action<float, float, string, string, int> triggerGlitch;
    Action<float, string, float> setStatic;
    Action clearGlitch;
    Func<bool> glitchActive, alertHandled;
    Action<int> setAlert;
    Action<int, float> setOutage;
    Action<Vector4[], float[], Vector2, float, float> setRadar;
    Action<Vector2, float, float> setApproach;
    Action clearRadar;
    public bool FlightHudLinked { get { return triggerGlitch != null; } }
    public bool FlightHudWeatherLinked { get { return setRadar != null; } }

    // AudioStore
    public AudioMixerGroup MixerOutside { get; private set; }
    public AudioMixerGroup MixerInside { get; private set; }

    // Saved sky/environment baseline for clean restore
    bool skyBaselineCaptured;
    UnityEngine.Object baselineSkyObj;
    float baseCloudCov, baseCloudOp, baseCloudBright;
    float baseAtmosBright, baseAtmosFog, baseFogMult;
    bool baseDynWeather, controlling;
    object baselineEnvironment;
    float clearBrightness;
    FieldInfo[] scatterFields;
    readonly float[] savedScatter = new float[3], clearScatter = new float[3];

    // Active engine thrust surge trackers (instance -> pre-dip functional health & timer)
    class EngineSurgeRec
    {
        public UnityEngine.Object Engine;
        public float BaselineHealth;
        public float DipHealth;
        public float Elapsed;
        public float Duration;
        public float LastWritten;
    }
    readonly List<EngineSurgeRec> activeEngineSurges = new List<EngineSurgeRec>();

    // Cached aircraft array to avoid FindObjectsOfType every FixedUpdate
    UnityEngine.Object[] cachedAircraft = new UnityEngine.Object[0];
    float nextAircraftScan;

    public string MissingSummary { get { return missingNotes.Count == 0 ? "none" : string.Join(", ", missingNotes.ToArray()); } }

    public void Resolve()
    {
        if (resolved) return;
        resolved = true;
        missingNotes.Clear();

        // WindManager
        ResolveStockWeather(GameUi.FindType("Assets.Game.WindManager"),
            GameUi.FindType("Assets.Game.EnvironmentManager"), GameUi.FindType("TOD_Sky"));

        // GameWorld FloatingOrigin
        tGameWorld = GameUi.FindType("Assets.Game.GameWorld");
        if (tGameWorld != null)
        {
            pWorldInst = tGameWorld.GetProperty("Instance", AnyStatic);
            pFloatingOriginOffset = tGameWorld.GetProperty("FloatingOriginOffset", AnyInst);
        }
        else missingNotes.Add("GameWorld");

        // LevelBase & AircraftScript
        tLevelBase = GameUi.FindType("Assets.Scripts.Levels.LevelBase");
        if (tLevelBase != null)
        {
            pCurrentLevel = tLevelBase.GetProperty("CurrentLevel", AnyStatic);
            pPlayerAircraft = tLevelBase.GetProperty("PlayerControlledAircraft", AnyInst);
        }
        else missingNotes.Add("LevelBase");

        tAircraftScript = GameUi.FindType("Assets.Scripts.Parts.AircraftScript");
        if (tAircraftScript != null)
        {
            pAcWindVel = tAircraftScript.GetProperty("WindVelocity", AnyInst);
            pAcMainCockpit = tAircraftScript.GetProperty("MainCockpit", AnyInst);
            pAcBodies = tAircraftScript.GetProperty("Bodies", AnyInst);
            pAcParts = tAircraftScript.GetProperty("Parts", AnyInst);
            pAcEngines = tAircraftScript.GetProperty("Engines", AnyInst);
            pAcControls = tAircraftScript.GetProperty("Controls", AnyInst);
            pAcVelocity = tAircraftScript.GetProperty("Velocity", AnyInst);
            pAcIsDestroyed = tAircraftScript.GetProperty("IsDestroyed", AnyInst);
        }
        else missingNotes.Add("AircraftScript");

        var tBody = GameUi.FindType("Assets.Scripts.Parts.BodyScript");
        if (tBody != null) pBodyRb = tBody.GetProperty("RigidBody", AnyInst);

        var tPart = GameUi.FindType("Assets.Scripts.Parts.PartScript");
        if (tPart != null)
        {
            pPartMaxHealth = tPart.GetProperty("MaxHealth", AnyInst);
            pPartDamage = tPart.GetProperty("PartDamage", AnyInst);
            pPartConnected = tPart.GetProperty("ConnectedToMainCockpit", AnyInst);
            pPartObj = tPart.GetProperty("Part", AnyInst);
            mPartOnDamaged = tPart.GetMethod("OnDamaged", AnyInst, null, new[] { typeof(float), typeof(Vector3), typeof(Vector3) }, null);
            if (pPartObj != null)
                pPartName = pPartObj.PropertyType.GetProperty("Name", AnyInst);
        }
        else missingNotes.Add("PartScript");

        var tPartData = GameUi.FindType("Assets.Game.AircraftIo.Parts.Part");
        if (tPartData != null) pPartDataScript = tPartData.GetProperty("PartScript", AnyInst);

        var tEng = GameUi.FindType("Assets.Scripts.Parts.Modifiers.EngineScript");
        if (tEng != null)
        {
            pEngThrottle = tEng.GetProperty("EngineThrottle", AnyInst);
            pEngHealth = tEng.GetProperty("EngineThrottleFunctionalHealth", AnyInst);
            pEngDestroyed = tEng.GetProperty("EngineDestroyed", AnyInst);
        }
        else missingNotes.Add("EngineScript");

        var tCtrl = GameUi.FindType("Assets.Scripts.Parts.AircraftControls");
        if (tCtrl != null)
        {
            pCtrlPitch = tCtrl.GetProperty("Pitch", AnyInst);
            pCtrlRoll = tCtrl.GetProperty("Roll", AnyInst);
            pCtrlYaw = tCtrl.GetProperty("Yaw", AnyInst);
        }
        else missingNotes.Add("AircraftControls");

        // CameraManagerScript & XRCameraManagerScript (VR)
        tCamMgr = GameUi.FindType("Assets.Scripts.Levels.Camera.CameraManagerScript");
        if (tCamMgr != null)
        {
            pCamInst = tCamMgr.GetProperty("Instance", AnyStatic);
            pCamMain = tCamMgr.GetProperty("MainCamera", AnyInst);
            pCamXrMgr = tCamMgr.GetProperty("XRCameraManager", AnyInst);
            cockpitLookup = tCamMgr.GetMethod("GetCurrentCockpitCamera", AnyInst);
            pCamActiveCtrl = tCamMgr.GetProperty("Controller", AnyInst)
                ?? tCamMgr.GetProperty("CurrentCameraController", AnyInst);
            fCamActiveCtrl = tCamMgr.GetField("_currentCameraController", AnyInst);
        }
        var tXrCam = GameUi.FindType("Assets.Scripts.XR.XRCameraManagerScript");
        if (tXrCam != null)
        {
            fXrCamInst = tXrCam.GetField("_instance", AnyStatic);
            pXrCamEnabled = tXrCam.GetProperty("XrCamerasEnabled", AnyInst);
            pXrCamMain = tXrCam.GetProperty("MainCamera", AnyInst);
        }

        // AudioStore mixer groups
        var tAudioStore = GameUi.FindType("Assets.Game.Audio.AudioStore");
        if (tAudioStore != null)
        {
            try
            {
                var fOut = tAudioStore.GetField("FromOutside", AnyStatic);
                var fIn = tAudioStore.GetField("FromInside", AnyStatic);
                if (fOut != null) MixerOutside = fOut.GetValue(null) as AudioMixerGroup;
                if (fIn != null) MixerInside = fIn.GetValue(null) as AudioMixerGroup;
            }
            catch (Exception) { }
        }
    }

    internal void ResolveStockWeather(Type wind, Type environment, Type tTodSky)
    {
        tWindManager = wind;
        if (tWindManager != null)
        {
            pWindInst = tWindManager.GetProperty("Instance", AnyStatic);
            pWindVel = tWindManager.GetProperty("WindVelocity", AnyInst);
            fWindSet = tWindManager.GetField("_lastSetWindVelocity", AnyInst);
            fWindPrevious = tWindManager.GetField("_previousWindVelocity", AnyInst);
        }
        else missingNotes.Add("WindManager");

        // EnvironmentManager
        tEnvManager = environment;
        if (tEnvManager != null)
        {
            pEnvInst = tEnvManager.GetProperty("Instance", AnyStatic);
            pEnvSky = tEnvManager.GetProperty("SkyScript", AnyInst);
            pEnvDynWeather = tEnvManager.GetProperty("DynamicWeatherEnabled", AnyInst);
            fEnvFogMult = tEnvManager.GetField("_fogDensityMultiplier", AnyInst);
            fEnvDefaults = tEnvManager.GetField("_defaultSettings", AnyInst);
            fPendingRestart = tEnvManager.GetField("_settingsToRestore", AnyStatic);
            transitions.Resolve(environment, "_weatherTransition");
            scatteringTransitions.Resolve(environment, "_atmosphereTransition");
            mEnvApplyFog = tEnvManager.GetMethod("ApplyCurrentFogDensity", AnyInst, null, Type.EmptyTypes, null);
        }
        else missingNotes.Add("EnvironmentManager");

        // TOD_Sky
        if (tTodSky != null)
        {
            fTodClouds = tTodSky.GetField("Clouds", AnyInst);
            pTodClouds = tTodSky.GetProperty("Clouds", AnyInst);
            fTodAtmos = tTodSky.GetField("Atmosphere", AnyInst);
            pTodAtmos = tTodSky.GetProperty("Atmosphere", AnyInst);
            fTodComponents = tTodSky.GetField("Components", AnyInst);
            pTodComponents = tTodSky.GetProperty("Components", AnyInst);
            pTodDaylight = tTodSky.GetProperty("LerpValue", AnyInst);
            pTodSunVisibility = tTodSky.GetProperty("SunVisibility", AnyInst);

            Type tCloud = fTodClouds != null ? fTodClouds.FieldType : (pTodClouds != null ? pTodClouds.PropertyType : null);
            if (tCloud != null)
            {
                fCloudCov = tCloud.GetField("Coverage", AnyInst); pCloudCov = tCloud.GetProperty("Coverage", AnyInst);
                fCloudOp = tCloud.GetField("Opacity", AnyInst); pCloudOp = tCloud.GetProperty("Opacity", AnyInst);
                fCloudBright = tCloud.GetField("Brightness", AnyInst); pCloudBright = tCloud.GetProperty("Brightness", AnyInst);
            }
            Type tAtm = fTodAtmos != null ? fTodAtmos.FieldType : (pTodAtmos != null ? pTodAtmos.PropertyType : null);
            if (tAtm != null)
            {
                scatterFields = new[] { tAtm.GetField("RayleighMultiplier", AnyInst),
                    tAtm.GetField("MieMultiplier", AnyInst), tAtm.GetField("Contrast", AnyInst) };
                fAtmosBright = tAtm.GetField("Brightness", AnyInst); pAtmosBright = tAtm.GetProperty("Brightness", AnyInst);
                fAtmosFog = tAtm.GetField("Fogginess", AnyInst); pAtmosFog = tAtm.GetProperty("Fogginess", AnyInst);
            }
            Type tComp = fTodComponents != null ? fTodComponents.FieldType : (pTodComponents != null ? pTodComponents.PropertyType : null);
            if (tComp != null)
            {
                fTodLightSource = tComp.GetField("LightSource", AnyInst);
                pTodLightSource = tComp.GetProperty("LightSource", AnyInst);
            }
        }
        else missingNotes.Add("TOD_Sky");
    }

    public Vector3 GetFloatingOriginOffset()
    {
        if (pWorldInst == null || pFloatingOriginOffset == null) return Vector3.zero;
        try
        {
            object gw = pWorldInst.GetValue(null, null);
            if (gw == null) return Vector3.zero;
            return (Vector3)pFloatingOriginOffset.GetValue(gw, null);
        }
        catch (Exception) { return Vector3.zero; }
    }

    // Setting the public velocity also resets the gust centre, target and variance.
    // Leave the user's heading/speed inputs, gust mode and saved preferences alone.
    public Vector3 StockWindContribution(bool control)
    {
        if (!control)
        {
            RestoreStockWind();
            return GetVanillaWindVelocity();
        }
        try
        {
            var manager = pWindInst?.GetValue(null, null) as UnityEngine.Object;
            if (manager != heldWind) RestoreStockWind();
            if (manager == null || pWindVel == null || !pWindVel.CanWrite) return Vector3.zero;
            Vector3 current = (Vector3)pWindVel.GetValue(manager, null);
            if (heldWind == null)
            {
                savedSteadyWind = fWindSet == null ? current : (Vector3)fWindSet.GetValue(manager);
                heldWind = manager;
            }
            if (current != Vector3.zero)
            {
                pWindVel.SetValue(manager, Vector3.zero, null);
                // Avoid a second SetWindOnAllAircraft from WindManager.Update after
                // the solver has already supplied the per-aircraft wind.
                fWindPrevious?.SetValue(manager, Vector3.zero);
            }
        }
        catch (Exception e) { WindWarning(e); }
        return Vector3.zero;
    }

    public void RestoreStockWind()
    {
        try
        {
            if (heldWind != null && pWindVel != null)
                pWindVel.SetValue(heldWind, savedSteadyWind, null);
        }
        catch (Exception e) { WindWarning(e); }
        finally { heldWind = null; }
    }

    void WindWarning(Exception e)
    {
        if (windErrorLogged) return;
        windErrorLogged = true;
        Debug.LogWarning("[WutheringWinds] Stock wind control unavailable: " + e.Message);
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

    public UnityEngine.Object GetPlayerAircraft()
    {
        if (pCurrentLevel == null || pPlayerAircraft == null) return null;
        try
        {
            object lvl = pCurrentLevel.GetValue(null, null);
            if (lvl == null) return null;
            return pPlayerAircraft.GetValue(lvl, null) as UnityEngine.Object;
        }
        catch (Exception) { return null; }
    }

    public UnityEngine.Object[] GetAllAircraftCached()
    {
        if (tAircraftScript == null) return cachedAircraft;
        float now = Time.realtimeSinceStartup;
        if (now >= nextAircraftScan)
        {
            nextAircraftScan = now + 1.0f;
            try { cachedAircraft = UnityEngine.Object.FindObjectsOfType(tAircraftScript); }
            catch (Exception) { cachedAircraft = new UnityEngine.Object[0]; }
        }
        return cachedAircraft;
    }

    public void InvalidateCaches()
    {
        cachedAircraft = new UnityEngine.Object[0];
        nextAircraftScan = 0f;
    }

    public bool TryGetAircraftKinematics(UnityEngine.Object ac, out Transform cockpitTr, out Vector3 velocity, out float totalMassKg)
    {
        cockpitTr = null;
        velocity = Vector3.zero;
        totalMassKg = 4000f;
        if (ac == null) return false;
        try
        {
            var cockpit = pAcMainCockpit != null ? pAcMainCockpit.GetValue(ac, null) as Component : null;
            if (cockpit == null) return false;
            cockpitTr = cockpit.transform;

            if (pAcVelocity != null) velocity = (Vector3)pAcVelocity.GetValue(ac, null);

            float mass = 0f;
            var bodies = pAcBodies != null ? pAcBodies.GetValue(ac, null) as IEnumerable : null;
            if (bodies != null && pBodyRb != null)
            {
                foreach (var b in bodies)
                {
                    if (b == null) continue;
                    var rb = pBodyRb.GetValue(b, null) as Rigidbody;
                    if (rb != null) mass += rb.mass;
                }
            }
            if (mass > 50f) totalMassKg = mass;
            return true;
        }
        catch (Exception) { return false; }
    }

    public bool IsAircraftDestroyed(UnityEngine.Object ac)
    {
        if (ac == null || pAcIsDestroyed == null) return false;
        try { return (bool)pAcIsDestroyed.GetValue(ac, null); }
        catch (Exception) { return false; }
    }

    public void SetAircraftWindVelocity(UnityEngine.Object ac, Vector3 windVel)
    {
        if (ac == null || pAcWindVel == null) return;
        try { pAcWindVel.SetValue(ac, windVel, null); }
        catch (Exception) { }
    }

    public void ApplyTurbulenceBuffet(UnityEngine.Object ac, Transform cockpitTr, Vector3 localAngularAccel)
    {
        if (ac == null || cockpitTr == null || localAngularAccel.sqrMagnitude < 1e-7f) return;
        try
        {
            Vector3 worldAngAccel = cockpitTr.TransformDirection(localAngularAccel);
            var bodies = pAcBodies != null ? pAcBodies.GetValue(ac, null) as IEnumerable : null;
            if (bodies == null || pBodyRb == null) return;
            foreach (var b in bodies)
            {
                if (b == null) continue;
                var rb = pBodyRb.GetValue(b, null) as Rigidbody;
                if (rb == null || rb.isKinematic) continue;
                rb.AddTorque(worldAngAccel, ForceMode.Acceleration);
            }
        }
        catch (Exception) { }
    }

    public void ApplyStrikePhysics(UnityEngine.Object ac, Transform cockpitTr, StrikeImpulse impulse, float totalMassKg)
    {
        if (ac == null || cockpitTr == null) return;
        try
        {
            float safeMass = Mathf.Max(250f, totalMassKg);
            Vector3 dv = impulse.WorldLinearImpulse / safeMass;
            Vector3 worldAngKick = cockpitTr.TransformDirection(impulse.LocalAngularVelocityKick);

            var bodies = pAcBodies != null ? pAcBodies.GetValue(ac, null) as IEnumerable : null;
            if (bodies == null || pBodyRb == null) return;
            foreach (var b in bodies)
            {
                if (b == null) continue;
                var rb = pBodyRb.GetValue(b, null) as Rigidbody;
                if (rb == null || rb.isKinematic) continue;
                // Uniform velocity change across all attached bodies prevents artificial joint shear explosions
                rb.AddForce(dv, ForceMode.VelocityChange);
                rb.AddTorque(worldAngKick, ForceMode.VelocityChange);
            }
        }
        catch (Exception) { }
    }

    public void ApplyControlUpset(UnityEngine.Object ac, float pitchOffset, float rollOffset, float yawOffset)
    {
        if (ac == null || pAcControls == null) return;
        try
        {
            object ctrl = pAcControls.GetValue(ac, null);
            if (ctrl == null) return;
            if (pCtrlPitch != null)
            {
                float cur = (float)pCtrlPitch.GetValue(ctrl, null);
                pCtrlPitch.SetValue(ctrl, Mathf.Clamp(cur + pitchOffset, -1f, 1f), null);
            }
            if (pCtrlRoll != null)
            {
                float cur = (float)pCtrlRoll.GetValue(ctrl, null);
                pCtrlRoll.SetValue(ctrl, Mathf.Clamp(cur + rollOffset, -1f, 1f), null);
            }
            if (pCtrlYaw != null)
            {
                float cur = (float)pCtrlYaw.GetValue(ctrl, null);
                pCtrlYaw.SetValue(ctrl, Mathf.Clamp(cur + yawOffset, -1f, 1f), null);
            }
        }
        catch (Exception) { }
    }

    // Momentarily dips engine throttle & functional health (compressor stall / electrical surge) and smoothly recovers.
    public int TriggerEngineSurge(UnityEngine.Object ac, float dipFactor, float recoverSeconds)
    {
        if (ac == null || pAcEngines == null || pEngHealth == null) return 0;
        int affected = 0;
        try
        {
            var engines = pAcEngines.GetValue(ac, null) as IEnumerable;
            if (engines == null) return 0;
            foreach (var obj in engines)
            {
                var eng = obj as UnityEngine.Object;
                if (eng == null) continue;
                if (pEngDestroyed != null && (bool)pEngDestroyed.GetValue(eng, null)) continue;

                float curHealth = (float)pEngHealth.GetValue(eng, null);
                if (curHealth <= 0.05f) continue;

                EngineSurgeRec existing = null;
                for (int i = 0; i < activeEngineSurges.Count; i++)
                {
                    if (activeEngineSurges[i].Engine == eng) { existing = activeEngineSurges[i]; break; }
                }

                float baseline = existing != null ? existing.BaselineHealth : curHealth;
                float dipped = Mathf.Clamp(baseline * dipFactor, 0.12f, baseline);
                pEngHealth.SetValue(eng, dipped, null);

                if (pEngThrottle != null)
                {
                    float thr = (float)pEngThrottle.GetValue(eng, null);
                    pEngThrottle.SetValue(eng, thr * dipFactor, null);
                }

                if (existing != null)
                {
                    existing.DipHealth = dipped;
                    existing.Elapsed = 0f;
                    existing.Duration = Mathf.Max(0.8f, recoverSeconds);
                    existing.LastWritten = dipped;
                }
                else
                {
                    activeEngineSurges.Add(new EngineSurgeRec
                    {
                        Engine = eng,
                        BaselineHealth = baseline,
                        DipHealth = dipped,
                        Elapsed = 0f,
                        Duration = Mathf.Max(0.8f, recoverSeconds),
                        LastWritten = dipped
                    });
                }
                affected++;
            }
        }
        catch (Exception) { }
        return affected;
    }

    public void UpdateEngineSurges(float dt)
    {
        if (activeEngineSurges.Count == 0 || pEngHealth == null) return;
        for (int i = activeEngineSurges.Count - 1; i >= 0; i--)
        {
            var rec = activeEngineSurges[i];
            if (rec.Engine == null)
            {
                activeEngineSurges.RemoveAt(i);
                continue;
            }
            try
            {
                if (pEngDestroyed != null && (bool)pEngDestroyed.GetValue(rec.Engine, null))
                {
                    activeEngineSurges.RemoveAt(i);
                    continue;
                }
                // Respect any permanent vanilla battle damage that reduced health while we were surging
                float cur = (float)pEngHealth.GetValue(rec.Engine, null);
                if (cur < rec.LastWritten - 0.02f)
                    rec.BaselineHealth = Mathf.Min(rec.BaselineHealth, cur / Mathf.Max(0.1f, rec.LastWritten / Mathf.Max(0.1f, rec.BaselineHealth)));

                rec.Elapsed += dt;
                float t = Mathf.Clamp01(rec.Elapsed / rec.Duration);
                // Hold low briefly (0..0.25) then spool back up smoothly
                float spool = t < 0.22f ? 0f : Mathf.SmoothStep(0f, 1f, (t - 0.22f) / 0.78f);
                float next = Mathf.Lerp(rec.DipHealth, rec.BaselineHealth, spool);
                pEngHealth.SetValue(rec.Engine, next, null);
                rec.LastWritten = next;

                if (t >= 1f) activeEngineSurges.RemoveAt(i);
            }
            catch (Exception)
            {
                activeEngineSurges.RemoveAt(i);
            }
        }
    }

    public void RestoreAllEngineSurges()
    {
        if (pEngHealth != null)
        {
            for (int i = 0; i < activeEngineSurges.Count; i++)
            {
                var rec = activeEngineSurges[i];
                if (rec.Engine == null) continue;
                try { pEngHealth.SetValue(rec.Engine, rec.BaselineHealth, null); }
                catch (Exception) { }
            }
        }
        activeEngineSurges.Clear();
    }

    // Applies electrical/thermal damage to a realistic exposed part (prefers wing/tail/outer fuselage over cockpit).
    public bool ApplyStrikePartDamage(
        UnityEngine.Object ac,
        Transform cockpitTr,
        float damagePct,
        Vector3 strikeDir,
        int seed,
        out string partName,
        out Vector3 hitWorldPos)
    {
        partName = "Airframe";
        hitWorldPos = cockpitTr != null ? cockpitTr.position : Vector3.zero;
        if (ac == null || pAcParts == null || mPartOnDamaged == null || pPartMaxHealth == null) return false;

        try
        {
            var parts = pAcParts.GetValue(ac, null) as IEnumerable;
            if (parts == null) return false;

            var candidates = new List<Component>();
            var fallback = new List<Component>();
            Vector3 refPos = cockpitTr != null ? cockpitTr.position : Vector3.zero;

            foreach (var obj in parts)
            {
                var comp = PartScriptOf(obj);
                if (comp == null) continue;
                bool connected = pPartConnected == null || (bool)pPartConnected.GetValue(comp, null);
                if (!connected) continue;
                if (cockpitTr != null && comp.transform == cockpitTr)
                {
                    fallback.Add(comp);
                    continue;
                }
                float maxHp = (float)pPartMaxHealth.GetValue(comp, null);
                if (maxHp < 1f) continue;
                candidates.Add(comp);
            }

            List<Component> pool = candidates.Count > 0 ? candidates : fallback;
            if (pool.Count == 0) return false;

            // Pick among top outer/upper parts (lightning naturally hits wingtips, vertical tails, nose, upper spine)
            Component best = pool[Mathf.Abs(seed) % pool.Count];
            float bestScore = -9999f;
            int samples = Mathf.Min(pool.Count, 12);
            int rng = seed * 1664525 + 1013904223;
            for (int i = 0; i < samples; i++)
            {
                rng = rng * 1664525 + 1013904223;
                Component c = pool[Mathf.Abs(rng) % pool.Count];
                Vector3 d = c.transform.position - refPos;
                float score = d.magnitude * 0.55f + d.y * 1.35f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            float maxHealth = Mathf.Max(1f, (float)pPartMaxHealth.GetValue(best, null));
            float damage = maxHealth * Mathf.Clamp(damagePct * 0.01f, 0.05f, 0.85f);
            hitWorldPos = best.transform.position;

            if (pPartObj != null && pPartName != null)
            {
                object partData = pPartObj.GetValue(best, null);
                if (partData != null)
                {
                    string n = pPartName.GetValue(partData, null) as string;
                    if (!string.IsNullOrEmpty(n)) partName = n;
                }
            }

            mPartOnDamaged.Invoke(best, new object[] { damage, hitWorldPos, strikeDir });
            return true;
        }
        catch (Exception) { return false; }
    }

    // Parts holds Part data objects, not components; older builds may hand out PartScript directly.
    Component PartScriptOf(object part)
    {
        var comp = part as Component;
        if (comp != null || part == null) return comp;
        PropertyInfo p = pPartDataScript;
        if (p == null || !p.DeclaringType.IsInstanceOfType(part))
            p = part.GetType().GetProperty("PartScript", AnyInst);
        return p != null ? p.GetValue(part, null) as Component : null;
    }

    // TOD_Sky re-enables its cloud renderer every LateUpdate. forceRenderingOff
    // leaves that state intact and also covers the separate near billboard array.
    internal sealed class StockCloudMask
    {
        readonly List<Renderer> owned = new List<Renderer>();
        object source;
        Renderer layer;
        Renderer[] billboards;
        public int Count => owned.Count;

        public void Sync(object components)
        {
            if (!ReferenceEquals(source, components))
            {
                Restore();
                if (components == null) return;
                Type type = components.GetType();
                layer = type.GetProperty("CloudRenderer", AnyInst)?.GetValue(components, null) as Renderer;
                billboards = type.GetProperty("BillboardRenderers", AnyInst)?.GetValue(components, null) as Renderer[];
                source = components;
            }
            Hide(layer);
            if (billboards != null)
                foreach (Renderer r in billboards) Hide(r);
        }

        void Hide(Renderer r)
        {
            if (r == null || r.forceRenderingOff) return;
            r.forceRenderingOff = true;
            if (!owned.Contains(r)) owned.Add(r);
        }

        public void Restore()
        {
            foreach (Renderer r in owned) if (r != null) r.forceRenderingOff = false;
            owned.Clear();
            source = layer = null;
            billboards = null;
        }
    }

    public void MaskStockClouds(bool hide)
    {
        if (!hide) { CloudMask.Restore(); return; }
        try
        {
            object env = pEnvInst?.GetValue(null, null);
            var sky = env == null ? null : pEnvSky?.GetValue(env, null) as UnityEngine.Object;
            CloudMask.Sync(sky == null ? null : GetFieldOrProp(sky, fTodComponents, pTodComponents));
        }
        catch (Exception e) { CloudMask.Restore(); SkyWarning(e); }
    }

    // DynamicWeatherEnabled only stops scheduling new presets. Both an active
    // weather blend and the independent atmosphere coroutine can still write.
    sealed class WeatherTransitions
    {
        FieldInfo target;
        FieldInfo[] fields;
        object[] values;

        public void Resolve(Type type, string prefix)
        {
            target = type.GetField(prefix + "TargetTime", AnyInst);
            if (target?.FieldType != typeof(float?)) { target = null; return; }
            string[] names = { "FromValues", "ToValues", "CurrentTime", "WhilePaused", "TargetTime" };
            fields = Array.ConvertAll(names, name => type.GetField(prefix + name, AnyInst));
            values = new object[fields.Length];
        }

        public void Capture(object env)
        {
            if (target == null) return;
            for (int i = 0; i < fields.Length; i++) values[i] = fields[i]?.GetValue(env);
        }

        public void Suspend(object env)
        {
            if (target?.GetValue(env) != null) target.SetValue(env, null);
        }

        public void Restore(object env)
        {
            if (target == null) return;
            for (int i = 0; i < fields.Length; i++) fields[i]?.SetValue(env, values[i]);
            Array.Clear(values, 0, values.Length);
        }
    }

    void SkyWarning(Exception e)
    {
        if (skyErrorLogged) return;
        skyErrorLogged = true;
        Debug.LogWarning("[WutheringWinds] Stock weather control unavailable: " + e.Message);
    }

    void CaptureSky(object env, UnityEngine.Object sky, object clouds, object atmos, bool control)
    {
        baselineSkyObj = sky;
        baselineEnvironment = env;
        controlling = control;
        baseCloudCov = GetFloat(clouds, fCloudCov, pCloudCov, 0.3f);
        baseCloudOp = GetFloat(clouds, fCloudOp, pCloudOp, 1f);
        baseCloudBright = GetFloat(clouds, fCloudBright, pCloudBright, 1.4f);
        baseAtmosBright = GetFloat(atmos, fAtmosBright, pAtmosBright, 1.2f);
        baseAtmosFog = GetFloat(atmos, fAtmosFog, pAtmosFog, 0f);
        baseFogMult = fEnvFogMult != null ? (float)fEnvFogMult.GetValue(env) : 1f;
        baseDynWeather = pEnvDynWeather != null && (bool)pEnvDynWeather.GetValue(env, null);
        if (control)
        {
            transitions.Capture(env);
            scatteringTransitions.Capture(env);
            // Use the level's neutral lighting instead of inheriting a storm or
            // heavy fog that happened to be active when WW was switched on.
            object settings = fEnvDefaults?.GetValue(env);
            object neutral = settings?.GetType().GetProperty("AtmosphereSettings", AnyInst)?.GetValue(settings, null);
            clearBrightness = neutral == null ? 1.1f : GetFloat(neutral, fAtmosBright, pAtmosBright, 1.1f);
            for (int i = 0; scatterFields != null && i < scatterFields.Length; i++)
            {
                var f = scatterFields[i];
                if (f == null) continue;
                savedScatter[i] = (float)f.GetValue(atmos);
                clearScatter[i] = neutral == null ? savedScatter[i] : (float)f.GetValue(neutral);
            }
        }
        skyBaselineCaptured = true;
    }

    public void ApplySkyAndFog(bool skyOverride, float stormSeverity, float cloudImmersion, float aboveCloudDeck,
        float whiteoutPct, float fogBoostPct, float lightningFlash, float cellVeil, bool control)
    {
        if (pEnvInst == null || pEnvSky == null) return;
        try
        {
            object env = pEnvInst.GetValue(null, null);
            var sky = env == null ? null : pEnvSky.GetValue(env, null) as UnityEngine.Object;
            if (skyBaselineCaptured && (control != controlling || sky != baselineSkyObj || env != baselineEnvironment))
                RestoreSkyAndFog();
            if (sky == null) return;
            object clouds = GetFieldOrProp(sky, fTodClouds, pTodClouds);
            object atmos = GetFieldOrProp(sky, fTodAtmos, pTodAtmos);
            if (clouds == null || atmos == null) return;
            if (!skyBaselineCaptured) CaptureSky(env, sky, clouds, atmos, control);

            float above = Mathf.Clamp01(aboveCloudDeck);
            float below = 1f - above;
            float sev = skyOverride ? Mathf.Clamp01(stormSeverity) * below : 0f;
            float imm = Mathf.Clamp01(cloudImmersion);
            float flash = Mathf.Clamp01(lightningFlash) * below;

            if (control)
            {
                // The paused stock dialog reads this flag when it opens and can
                // save it to preferences. Its weather coroutine sleeps on pause.
                pEnvDynWeather?.SetValue(env, Time.timeScale <= 0f && baseDynWeather, null);
                transitions.Suspend(env);
                scatteringTransitions.Suspend(env);
                for (int i = 0; scatterFields != null && i < scatterFields.Length; i++)
                    scatterFields[i]?.SetValue(atmos, clearScatter[i]);
                // Coverage remains available to companion mods. TOD's cloud
                // layer is transparent even if the renderer references are absent.
                SetFloat(clouds, fCloudCov, pCloudCov, sev);
                SetFloat(clouds, fCloudOp, pCloudOp, 0f);
                SetFloat(atmos, fAtmosBright, pAtmosBright, clearBrightness * (1f - 0.54f * sev) + flash * 1.1f);
                SetFloat(atmos, fAtmosFog, pAtmosFog, Mathf.Clamp01(0.92f * sev + 0.35f * imm));
            }
            else if (skyOverride || above > 0.01f || flash > 0.01f)
            {
                SetFloat(clouds, fCloudCov, pCloudCov, Mathf.Lerp(baseCloudCov * below, 1f, sev));
                SetFloat(clouds, fCloudOp, pCloudOp, baseCloudOp * below * (1f - cellVeil));
                SetFloat(clouds, fCloudBright, pCloudBright, baseCloudBright * (1f - 0.72f * sev) + flash * 1.6f);
                SetFloat(atmos, fAtmosBright, pAtmosBright, baseAtmosBright * (1f - 0.54f * sev) + flash * 1.1f);
                SetFloat(atmos, fAtmosFog, pAtmosFog, Mathf.Clamp01(Mathf.Lerp(baseAtmosFog * below, 0.92f, sev) + imm * 0.35f));
            }
            float stormFog = 1f + 3.2f * sev * (fogBoostPct * 0.01f);
            float cloudFog = 1f + imm * imm * 33f * (whiteoutPct * 0.01f);
            float baseline = control ? 1f : Mathf.Lerp(baseFogMult, 1f, above);
            SetFog(env, Mathf.Max(baseline, Mathf.Max(stormFog, cloudFog)));
        }
        catch (Exception e) { SkyWarning(e); }
    }

    void SetFog(object env, float multiplier)
    {
        if (fEnvFogMult == null) return;
        fEnvFogMult.SetValue(env, multiplier);
        mEnvApplyFog?.Invoke(env, null);
    }

    void RestoreParameters(object clouds, object atmos)
    {
        if (clouds != null)
        {
            SetFloat(clouds, fCloudCov, pCloudCov, baseCloudCov);
            SetFloat(clouds, fCloudOp, pCloudOp, baseCloudOp);
            SetFloat(clouds, fCloudBright, pCloudBright, baseCloudBright);
        }
        if (atmos == null) return;
        SetFloat(atmos, fAtmosBright, pAtmosBright, baseAtmosBright);
        SetFloat(atmos, fAtmosFog, pAtmosFog, baseAtmosFog);
        if (controlling && scatterFields != null)
            for (int i = 0; i < scatterFields.Length; i++) scatterFields[i]?.SetValue(atmos, savedScatter[i]);
    }

    // Restart / Restart Here captures the environment before LevelExited.
    // Repair only the weather portion of that in-memory transfer, never the clock.
    void RestorePendingRestart()
    {
        object pending = fPendingRestart?.GetValue(null);
        if (pending == null) return;
        Type type = pending.GetType();
        RestoreParameters(type.GetProperty("CloudSettings", AnyInst)?.GetValue(pending, null),
            type.GetProperty("AtmosphereSettings", AnyInst)?.GetValue(pending, null));
        type.GetProperty("FogDensity", AnyInst)?.SetValue(pending, baseFogMult, null);
    }

    public void RestoreSkyAndFog()
    {
        if (!skyBaselineCaptured) return;
        skyBaselineCaptured = false;
        try
        {
            object env = baselineEnvironment;
            // EnvironmentManager survives level changes. Do not write the old
            // level's snapshot into the next level's sky or weather transitions.
            if (env == null || baselineSkyObj == null || !ReferenceEquals(pEnvSky.GetValue(env, null), baselineSkyObj)) return;
            object clouds = GetFieldOrProp(baselineSkyObj, fTodClouds, pTodClouds);
            object atmos = GetFieldOrProp(baselineSkyObj, fTodAtmos, pTodAtmos);
            if (controlling)
            {
                pEnvDynWeather?.SetValue(env, baseDynWeather, null);
                transitions.Restore(env);
                scatteringTransitions.Restore(env);
            }
            RestoreParameters(clouds, atmos);
            SetFog(env, baseFogMult);
            RestorePendingRestart();
        }
        catch (Exception e) { SkyWarning(e); }
        finally { baselineSkyObj = null; baselineEnvironment = null; }
    }

    public Light GetSkyDirectionalLight()
    {
        return GetSkyDirectionalLight(out _);
    }

    // The same Unity light can represent the moon. Only direct sunlight
    // qualifies for the two daylight arcs.
    public Light GetSkyDirectionalLight(out float solar)
    {
        solar = 0;
        if (pEnvInst == null || pEnvSky == null) return null;
        try
        {
            object env = pEnvInst.GetValue(null, null);
            if (env == null) return null;
            var sky = pEnvSky.GetValue(env, null) as UnityEngine.Object;
            if (sky == null) return null;
            object comps = GetFieldOrProp(sky, fTodComponents, pTodComponents);
            if (comps == null) return null;
            var light = GetFieldOrProp(comps, fTodLightSource, pTodLightSource) as Light;
            if (light && pTodDaylight != null && pTodSunVisibility != null)
            {
                try
                {
                    var day = (float)pTodDaylight.GetValue(sky, null);
                    var visible = (float)pTodSunVisibility.GetValue(sky, null);
                    if (day > 0.4f && visible > 0f)
                        solar = Mathf.InverseLerp(0.4f, 0.9f, day) * Mathf.Clamp01(visible);
                }
                catch (Exception) { solar = 0; }
            }
            return light;
        }
        catch (Exception) { return null; }
    }

    public Camera GetMainCamera(out bool isCockpitOrFirstPerson)
    {
        isCockpitOrFirstPerson = false;
        IsXrActive = false;
        if (pCamInst != null)
        {
            try
            {
                object mgr = pCamInst.GetValue(null, null);
                if (mgr != null)
                {
                    object ctrl = pCamActiveCtrl != null ? pCamActiveCtrl.GetValue(mgr, null)
                                : (fCamActiveCtrl != null ? fCamActiveCtrl.GetValue(mgr) : null);
                    if (ctrl != null)
                    {
                        string n = ctrl.GetType().Name;
                        if (n.IndexOf("Cockpit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            n.IndexOf("FirstPerson", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            ctrl == cockpitLookup?.Invoke(mgr, null))
                            isCockpitOrFirstPerson = true;
                    }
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
                                    if (ctrl == null) isCockpitOrFirstPerson = true;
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
                            isCockpitOrFirstPerson = true;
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

    void EnsureFlightHudResolved()
    {
        if (flightHudResolved) return;
        float now = Time.realtimeSinceStartup;
        if (now < nextFlightHudProbe) return;
        nextFlightHudProbe = now + 2.0f;

        Type tHud = GameUi.FindType("FlightHud");
        if (tHud == null) return;
        BindFlightHud(tHud);
    }

    // Discover only the public static contract. A missing or incompatible optional
    // member leaves that effect unbound without taking down other effects.
    static T Bind<T>(Type provider, string name) where T : class
    {
        try
        {
            var signature = typeof(T).GetMethod("Invoke").GetParameters();
            var args = new Type[signature.Length];
            for (int i = 0; i < args.Length; i++) args[i] = signature[i].ParameterType;
            var method = provider.GetMethod(name, BindingFlags.Static | BindingFlags.Public, null, args, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
        }
        catch (Exception) { return null; }
    }

    void BindFlightHud(Type provider)
    {
        triggerGlitch = Bind<Action<float, float, string, string, int>>(provider, "TriggerExternalGlitch");
        setStatic = Bind<Action<float, string, float>>(provider, "SetExternalStatic");
        clearGlitch = Bind<Action>(provider, "ClearExternalGlitch");
        setOutage = Bind<Action<int, float>>(provider, "SetInstrumentOutage");
        setAlert = Bind<Action<int>>(provider, "SetLightningAlert");
        alertHandled = Bind<Func<bool>>(provider, "get_IsLightningAlertHandled");
        glitchActive = Bind<Func<bool>>(provider, "get_IsExternalHudGlitchActive");
        setRadar = Bind<Action<Vector4[], float[], Vector2, float, float>>(provider, "SetExternalWeatherRadar");
        clearRadar = Bind<Action>(provider, "ClearExternalWeatherRadar");
        setApproach = Bind<Action<Vector2, float, float>>(provider, "SetExternalWeatherApproach");
        flightHudResolved = true;
    }

    public bool TriggerFlightHudGlitch(float intensity, float durationSec, string label, string sublabel, int seed)
    {
        EnsureFlightHudResolved();
        if (triggerGlitch == null) return false;
        try
        {
            triggerGlitch(intensity, durationSec, label, sublabel, seed);
            return true;
        }
        catch (Exception) { return false; }
    }

    public void SetFlightHudStatic(float intensity, string warningLabel, float ttlSec)
    {
        EnsureFlightHudResolved();
        try { setStatic?.Invoke(intensity, warningLabel, ttlSec); }
        catch (Exception) { }
    }

    public void ClearFlightHudGlitch()
    {
        try { clearGlitch?.Invoke(); }
        catch (Exception) { }
    }

    public void SetInstrumentOutage(int seed, float age)
    {
        EnsureFlightHudResolved();
        try { setOutage?.Invoke(seed, age); }
        catch (Exception) { setOutage = null; }
    }

    public void SetLightningAlert(int phase)
    {
        EnsureFlightHudResolved();
        try { setAlert?.Invoke(phase); }
        catch (Exception) { setAlert = null; }
    }

    public bool IsLightningAlertHandled()
    {
        try { return alertHandled != null && alertHandled(); }
        catch (Exception) { return false; }
    }

    public bool IsFlightHudHandlingGlitch()
    {
        EnsureFlightHudResolved();
        try { return glitchActive != null && glitchActive(); }
        catch (Exception) { return false; }
    }

    public void SetFlightHudWeatherRadar(Vector4[] cells, float[] flashes, Vector2 windXZ, float severity, float ttlSec, Vector2 entryXZ, float eta, float strength)
    {
        EnsureFlightHudResolved();
        if (setRadar == null) return;
        try
        {
            setRadar(cells, flashes, windXZ, severity, ttlSec);
            if (eta >= 0f && setApproach != null) setApproach(entryXZ, eta, strength);
        }
        catch (Exception) { }
    }

    public void ClearFlightHudWeatherRadar()
    {
        try { clearRadar?.Invoke(); }
        catch (Exception) { }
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

    static void SetFloat(object target, FieldInfo f, PropertyInfo p, float value)
    {
        if (f != null) f.SetValue(target, value);
        else if (p != null && p.CanWrite) p.SetValue(target, value, null);
    }
}
