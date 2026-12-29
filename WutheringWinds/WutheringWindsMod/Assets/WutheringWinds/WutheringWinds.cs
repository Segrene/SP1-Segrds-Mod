// WutheringWinds.cs - Storms, 3D aerodynamic turbulence, fly-through thunderhead cloud cells,
// velocity-aligned rain, procedural storm audio, and Ace Combat 7-style lightning strikes for SimplePlanes.
//
// Zero-fight architecture:
//   - Injects 3D wind/updrafts/gusts, optionally mixed with stock wind, into AircraftScript.WindVelocity
//     (natively consumed by UnityFS.Wing, BodyScript, propellers, AoA/Sideslip, and Funky Trees FCS).
//   - Modulates EnvironmentManager._fogDensityMultiplier so ViewDistance preserves storm haze & cloud whiteout.
//   - Supplies AceCamera with directional motion, falling back to transient pre-cull shake for other views.
//   - Draws HUD/screen static glitch in a dedicated overlay component at GUI.depth = 15 (below FlightHUD depth 10,
//     below mod menus depth -10), hiding automatically in F9 screenshot mode and game dialogs.
//
// UI / cfg:
//   Settings: %USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\WutheringWinds\wutheringwinds.cfg (live reload 1 s).
//   All UI text, cfg comments, and logs are English only. C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using SgModUi;

// Apply weather after the stock managers update, before TOD_Sky.LateUpdate.
[DefaultExecutionOrder(300)]
public class WutheringWinds : MonoBehaviour
{
    public const string Version = "1.13";

    // Borrow for this camera/frame only. The owner releases it when the consumer stops.
    public static void StereoWorldV1(Camera source,Camera left,Camera right)
    {
        if(instance && instance.isActiveAndEnabled)instance.weather.StereoWorld(source,left,right);
    }

    public static RenderTexture LensAtmosphereV1(Camera cam)
    {
        return instance && instance.isActiveAndEnabled ? instance.weather.Mask(cam) : null;
    }

    public static bool CaptureAtmosphereV1(Camera cam,RenderTexture range,RenderTexture target)
    {
        return instance && instance.isActiveAndEnabled && instance.weather.Capture(cam,range,target);
    }

    public static RenderTexture CloudMotionV1(Camera cam, Vector3[] travel)
    {
        return instance && instance.isActiveAndEnabled ? instance.weather.Motion(cam,travel) : null;
    }

    // The cloud pass knows the visible cloud depth, including transparent gaps.
    // Keep ownership even at zero strength to respect a deliberate opt-out.
    public static bool SuppliesAtmosphereV1(Camera cam)
    {
        return instance && instance.isActiveAndEnabled && instance.weather.OwnsAir(cam);
    }
    public ComputeShader cloudProjection;
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    static WutheringWinds instance;

    // ---------------- Config & persistence ----------------
    WutheringWindsConfig cfg = WutheringWindsConfig.CreateDefault();
    string dir, cfgPath;
    CfgWatcher watcher;
    float saveAt = -1f;

    // ---------------- Core subsystems ----------------
    readonly SpStormBridge bridge = new SpStormBridge();
    readonly FtEmpHook ftEmp = new FtEmpHook();
    readonly StormCellField cellField = new StormCellField();
    readonly WeatherRenderer weather = new WeatherRenderer();
    readonly StormVisuals visuals = new StormVisuals();
    readonly StormAudioBank audioBank = new StormAudioBank();

    // ---------------- Audio sources & thunder queue ----------------
    struct PendingThunder
    {
        public float TriggerAt;
        public float Volume;
        public bool Close;
        public float ShakeKick;
    }
    readonly List<PendingThunder> thunderQueue = new List<PendingThunder>(12);
    AudioSource rainAudio, windAudio, rumbleAudio, staticAudio, thunderAudio;
    bool audioReady;

    // ---------------- Runtime flight & storm state ----------------
    bool levelEventsSubbed;
    bool wasInLevel;
    bool weatherActive;
    bool aiWindApplied;
    bool manualWarning;
    float rainCoverage = 1f, viewAbove;
    Camera pendingRainView;
    Vector3 rainOrigin;
    float rainStep;
    int motionSampleFrame = -1;
    Vector3 gustSmoothed;

    struct AiWeather
    {
        public UnityEngine.Object Aircraft;
        public Transform Cockpit;
        public float Mass, Speed, Altitude;
        public AtmosphereSample Sample;
    }
    readonly List<AiWeather> aiWeather = new List<AiWeather>(16);
    bool skyAppliedThisFlight;
    Vector3 lastOriginOffset;
    bool hasOriginOffset;
    float simTime;
    int strikeSeed = 7001;

    AtmosphereSample lastSample;
    Vector3 lastAirVelocity;
    float lastAirspeedMps;
    bool lastIsCockpit;
    bool hasPlayerAc;
    Transform lastCockpitTr;
    Vector3 lastPlayerVel;
    float lastPlayerMass = 4000f;

    // Lightning state machine
    float nextAmbientBoltTime = 2.5f;
    float strikeCooldown;
    bool warningActive;
    float warningDuration;
    float warningRemaining;
    float skyFlash;
    Vector3 surfaceStockWind;
    float screenFlash;
    float hudGlitchTimer;
    float hudGlitchDuration = 4.5f;
    float ftEmpTimer;
    float ftEmpDuration = 4.5f;
    int ftEmpSeed;
    float strikeShudderTimer;
    float controlUpsetTimer;
    float controlUpsetDuration = 4.0f;
    int controlUpsetSeed;
    FtLabelMask labelMask;
    StockHudGlitch stockHud;
    StrikeLock strikeLock;
    float lockRemaining;
    UnityEngine.Object struckAircraft;
    float impactRemaining, impactDuration;
    float viewImmersion, viewDarkness;
    int alertPhase, lastVrAlertPhase, outageSeed;
    float outageRemaining;
    int directStrikeCount;
    int aiStrikeCount;
    readonly Dictionary<int, float> aiStrikeCooldowns = new Dictionary<int, float>();
    readonly List<int> aiCooldownKeys = new List<int>(16);
    Vector4[] wxrCellBuf = new Vector4[0];
    float[] wxrFlashBuf = new float[0];
    float nextWxrPush;
    bool wxrForcePush;

    static bool InFlight { get { return GameUi.InLevel && !GameUi.InDesigner; } }

    // Transient camera shake (onPreCull -> onPostRender restore)
    float strikeShakeAmp;
    float turbShakeSmoothed;
    Camera shakenCam;
    Quaternion savedCamRot;
    bool camRotSaved;

    // Sibling overlay component (GUI.depth = 15)
    WutheringWindsOverlay overlayComp;

    // ---------------- UI (SgModUi Kit 1.7, Slot 7) ----------------
    readonly ModWindow win = new ModWindow(0x57574E44, "WutheringWinds " + Version) { Width = 360f };
    readonly ScreenButton btn = new ScreenButton(7, "WutheringWinds");
    readonly Toast toast = new Toast("WutheringWinds", 7);
    readonly NguiBlocker blocker = new NguiBlocker("WutheringWinds", 2);
    Rect menuOpenRect, buttonRect;
    float drawnScale = 1f;
    int foldSig = -1;
    bool shrinkMenu;
    bool foldWind = true;
    bool foldClouds = false;
    bool foldLightning = true;
    bool foldAudio = false;
    bool foldAdvanced = false;
    string btnLabel = "WW Yinshi";
    int lastBtnPreset = -1;
    bool lastBtnEnabled;

    // ------------------------------------------------------------------ Lifecycle

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(this); return; }
        instance = this;
        if (transform.parent == null) DontDestroyOnLoad(gameObject);

        overlayComp = gameObject.GetComponent<WutheringWindsOverlay>();
        if (overlayComp == null) overlayComp = gameObject.AddComponent<WutheringWindsOverlay>();
        overlayComp.Owner = this;
    }

    void Start()
    {
        dir = Path.Combine(Application.persistentDataPath, "WutheringWinds");
        cfgPath = Path.Combine(dir, "wutheringwinds.cfg");
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(cfgPath)) SaveConfig();
        }
        catch (Exception e) { Show("folder error: " + e.Message); }

        watcher = new CfgWatcher(cfgPath);
        LoadConfig();
        if (Cfg.ReadVersion(cfgPath, "WutheringWinds") != Version) SaveConfig();

        var resources = GetComponent<MeshRenderer>();
        weather.Initialize(resources != null ? resources.sharedMaterial : null, cloudProjection);
        Debug.Log("[WW async] asset="+(cloudProjection!=null)+" device="+SystemInfo.graphicsDeviceType+" available="+weather.AsyncAvailable);
        Debug.Log("[WutheringWinds] GPU weather available: " + weather.Supported);
        if (cfg.Enabled && (cfg.CloudQuality == 0 || !weather.Supported)) visuals.PrepareClouds();
        bridge.Resolve();
        ftEmp.ResolveAndSubscribe();
        SubscribeEvents();
        RefreshButtonLabel();
        Show("loaded (" + WutheringWindsConfig.PresetNames[cfg.Preset] + ", slot 7)");
        win.Register(this,"WutheringWinds","WutheringWinds",Version,DrawMenuWindow,
            ()=>cfg.Enabled? WutheringWindsConfig.PresetNames[cfg.Preset]+" / "+cfg.WindSpeedKts.ToString("0")+" kt":"Weather off",
            "Toggle weather",()=>{cfg.Enabled=!cfg.Enabled;RefreshButtonLabel();MarkDirty();},
            "storm clouds rain wind lightning weather turbulence",on=>{if(!on)presetOpen=false;});
    }

    void OnEnable()
    {
        Camera.onPreCull += OnCamPreCull;
        Camera.onPostRender += OnCamPostRender;
        ftEmp.ResolveAndSubscribe();
        SubscribeEvents();
    }

    void OnDisable()
    {
        Camera.onPreCull -= OnCamPreCull;
        Camera.onPostRender -= OnCamPostRender;
        RestoreCameraShakeIfNeeded();
        UnsubscribeEvents();
        ftEmp.Unsubscribe();
        CleanupFlightState(true);
        btn.DestroyVr();
        win.DestroyVr();
        blocker.Destroy();
        GameKeyboard.Release();
    }

    void OnDestroy()
    {
        if (instance != this) return;
        if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); }
        Camera.onPreCull -= OnCamPreCull;
        Camera.onPostRender -= OnCamPostRender;
        RestoreCameraShakeIfNeeded();
        UnsubscribeEvents();
        ftEmp.Unsubscribe();
        CleanupFlightState(true);
        weather.Dispose();
        visuals.Dispose();
        audioBank.Dispose();
        btn.DestroyVr();
        win.DestroyVr();
        blocker.Destroy();
        GameKeyboard.Release();
        instance = null;
    }

    void SubscribeEvents()
    {
        if (levelEventsSubbed) return;
        try
        {
            var gs = SgServices.Instance.GameState;
            if (gs != null)
            {
                gs.LevelExited += OnLevelExited;
                gs.LevelRestarted += OnLevelRestarted;
                levelEventsSubbed = true;
            }
        }
        catch (Exception) { }
    }

    void UnsubscribeEvents()
    {
        if (!levelEventsSubbed) return;
        try
        {
            var gs = SgServices.Instance.GameState;
            if (gs != null)
            {
                gs.LevelExited -= OnLevelExited;
                gs.LevelRestarted -= OnLevelRestarted;
            }
        }
        catch (Exception) { }
        levelEventsSubbed = false;
    }

    void OnLevelExited(object sender, EventArgs e)
    {
        CleanupFlightState(true);
    }

    void OnLevelRestarted(object sender, EventArgs e)
    {
        CleanupFlightState(false);
    }

    void CleanupFlightState(bool restoreSky, bool leavingLevel = true)
    {
        RestoreCameraShakeIfNeeded();
        bridge.RestoreAllEngineSurges();
        bridge.ClearFlightHudGlitch();
        bridge.ClearFlightHudWeatherRadar();
        bridge.RestoreStockWind();
        bridge.CloudMask.Restore();
        if (weatherActive) RestoreAllAircraftWindToVanilla();
        aiWeather.Clear();
        aiWindApplied = false;
        weatherActive = false;
        motionSampleFrame = -1;
        gustSmoothed = Vector3.zero;
        pendingRainView = null;
        rainCoverage = 0f;
        if (restoreSky || skyAppliedThisFlight)
        {
            bridge.RestoreSkyAndFog();
            skyAppliedThisFlight = false;
        }
        bridge.InvalidateCaches();
        if (leavingLevel)
        {
            ftEmp.ClearAllStates();
            cellField.Reset();
            simTime = 0f;
        }
        else ftEmp.DeactivateStates();
        weather.Detach();
        visuals.SetActive(false);
        thunderQueue.Clear();
        MuteLoopAudio();

        hasOriginOffset = false;
        hasPlayerAc = false;
        labelMask?.Reset();
        EndStrikeInterference();
        struckAircraft = null;
        outageRemaining = 0f;
        impactRemaining = viewImmersion = viewDarkness = 0f;
        alertPhase = 0;
        lastVrAlertPhase = 0;
        lastCockpitTr = null;
        warningActive = false;
        warningRemaining = 0f;
        skyFlash = 0f;
        screenFlash = 0f;
        hudGlitchTimer = 0f;
        ftEmpTimer = 0f;
        strikeShudderTimer = 0f;
        controlUpsetTimer = 0f;
        strikeShakeAmp = 0f;
        turbShakeSmoothed = 0f;
        strikeCooldown = Mathf.Min(cfg.StrikeCooldownSec * 0.5f, 6f);
        aiStrikeCooldowns.Clear();
        nextWxrPush = 0f;
        wxrForcePush = false;
        lastSample = new AtmosphereSample();
        if (thunderAudio != null) thunderAudio.Stop();
        if (leavingLevel) wasInLevel = false;
    }

    void RestoreAllAircraftWindToVanilla()
    {
        Vector3 vanilla = bridge.GetVanillaWindVelocity();
        var acs = bridge.GetAllAircraftCached();
        for (int i = 0; i < acs.Length; i++)
            if (acs[i] != null) bridge.SetAircraftWindVelocity(acs[i], vanilla);
        var player = bridge.GetPlayerAircraft();
        if (player != null) bridge.SetAircraftWindVelocity(player, vanilla);
    }

    // ------------------------------------------------------------------ Audio setup

    void EnsureAudioInitialized()
    {
        if (audioReady) return;
        audioReady = true;
        try
        {
            audioBank.BuildAll();
            rainAudio = CreateAudioSource("WW_Audio_Rain", audioBank.RainLoop, true, bridge.MixerOutside);
            windAudio = CreateAudioSource("WW_Audio_Wind", audioBank.WindLoop, true, bridge.MixerOutside);
            rumbleAudio = CreateAudioSource("WW_Audio_StormRumble", audioBank.StormRumbleLoop, true, bridge.MixerOutside);
            staticAudio = CreateAudioSource("WW_Audio_Static", audioBank.StaticLoop, true, bridge.MixerInside ?? bridge.MixerOutside);
            thunderAudio = CreateAudioSource("WW_Audio_Thunder", null, false, bridge.MixerOutside);
        }
        catch (Exception e)
        {
            Debug.Log("[WutheringWinds] audio init failed: " + e.Message);
        }
    }

    AudioSource CreateAudioSource(string name, AudioClip clip, bool loop, UnityEngine.Audio.AudioMixerGroup group)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var src = go.AddComponent<AudioSource>();
        src.clip = clip;
        src.loop = loop;
        src.playOnAwake = false;
        src.spatialBlend = 0f;
        src.dopplerLevel = 0f;
        src.volume = 0f;
        if (group != null) src.outputAudioMixerGroup = group;
        return src;
    }

    void MuteLoopAudio()
    {
        SetLoopAudio(rainAudio, 0f, 1f);
        SetLoopAudio(windAudio, 0f, 1f);
        SetLoopAudio(rumbleAudio, 0f, 1f);
        SetLoopAudio(staticAudio, 0f, 1f);
    }

    static void SetLoopAudio(AudioSource src, float volume, float pitch)
    {
        if (src == null || src.clip == null) return;
        if (volume <= 0.002f)
        {
            src.volume = 0f;
            if (src.isPlaying) src.Pause();
        }
        else
        {
            src.volume = Mathf.Clamp01(volume);
            src.pitch = Mathf.Clamp(pitch, 0.5f, 2f);
            if (!src.isPlaying) src.Play();
        }
    }

    // ------------------------------------------------------------------ FixedUpdate (physics & wind)

    Vector3 TrackOrigin()
    {
        // Loading a location or moving a paused camera can rebase the world
        // without a physics tick. Apply each shift to local effects only once.
        Vector3 origin = bridge.GetFloatingOriginOffset();
        if (hasOriginOffset)
        {
            Vector3 delta = origin - lastOriginOffset;
            if (delta.sqrMagnitude > 0.01f) visuals.OnFloatingOriginShift(delta);
        }
        lastOriginOffset = origin;
        hasOriginOffset = true;
        return origin;
    }

    void FixedUpdate()
    {
        if (!InFlight || !cfg.Enabled || Time.timeScale <= 0f) return;

        float dt = Time.fixedDeltaTime;
        weatherActive = true;
        aiWeather.Clear();
        simTime += dt;

        Vector3 originOffset = TrackOrigin();

        var playerAc = bridge.GetPlayerAircraft();
        Transform cockpitTr;
        Vector3 playerVel;
        float massKg;
        if (playerAc == null || !bridge.TryGetAircraftKinematics(playerAc, out cockpitTr, out playerVel, out massKg))
        {
            hasPlayerAc = false;
            lastCockpitTr = null;
            return;
        }

        hasPlayerAc = true;
        lastCockpitTr = cockpitTr;
        lastPlayerVel = playerVel;
        lastPlayerMass = massKg;

        // Ensure Funky Trees readonly variable proxy is installed on the player aircraft
        if (cfg.StrikeFtEmp) ftEmp.EnsureHooked(playerAc, true);

        Vector3 absPlayerPos = cockpitTr.position + originOffset;
        Vector3 vanillaWind = bridge.StockWindContribution(cfg.ControlWeather);

        // Update 3D thunderhead storm cells around player
        Vector3 estBaseWind = StormFieldSolver.FreeWind(simTime, cfg);
        // Aim the initial storm down the runway even before the takeoff roll.
        Vector3 course = new Vector3(playerVel.x, 0f, playerVel.z);
        if (course.sqrMagnitude <= 25f) course = cockpitTr.forward * 10f;
        cellField.SyncAndStep(absPlayerPos, course, estBaseWind, dt, cfg);

        // Evaluate 3D wind, updrafts, cloud immersion, and differential wingspan buffeting
        lastSample = StormFieldSolver.Evaluate(absPlayerPos, playerVel, simTime, cfg, cellField);
        Vector3 gust = lastSample.GustWind + lastSample.ConvectiveDraft;
        gustSmoothed = Vector3.Lerp(gustSmoothed, gust, 1f - Mathf.Exp(-dt * 6f));
        lastAirVelocity = playerVel - (vanillaWind + lastSample.TotalWind);
        lastAirspeedMps = lastAirVelocity.magnitude;

        if (!bridge.IsAircraftDestroyed(playerAc))
        {
            bridge.SetAircraftWindVelocity(playerAc, vanillaWind + lastSample.TotalWind);
            Vector3 totalBuffet = lastSample.LocalAngularBuffet;
            // High-energy follow-through electrical shudder immediately after lightning impact
            if (strikeShudderTimer > 0f && cfg.StrikeJoltStrength > 0.5f)
            {
                strikeShudderTimer = Mathf.Max(0f, strikeShudderTimer - dt);
                float sh = (strikeShudderTimer / 0.65f) * (cfg.StrikeJoltStrength * 0.01f);
                float t = simTime * 34f + ftEmpSeed * 0.17f;
                totalBuffet += new Vector3(Mathf.Sin(t * 1.3f) * 2.2f, Mathf.Cos(t * 1.7f) * 1.8f, Mathf.Sin(t * 2.1f) * 4.4f) * sh;
            }
            bridge.ApplyTurbulenceBuffet(playerAc, cockpitTr, totalBuffet);
        }

        // Update Funky Trees readonly EMP noise state (smooth taper in final 0.55 s for clean FCS recapture)
        if (ftEmpTimer > 0f && cfg.StrikeFtEmp)
        {
            ftEmpTimer = Mathf.Max(0f, ftEmpTimer - dt);
            float taper = ftEmpTimer < 0.55f ? Mathf.Clamp01(ftEmpTimer / 0.55f) : 1f;
            float empGain = taper * (cfg.StrikeFtNoise * 0.01f);
            ftEmp.UpdatePlayerEmp(playerAc, ftEmpTimer > 0f && empGain > 0.01f, empGain, simTime, ftEmpSeed);
        }
        else
        {
            ftEmpTimer = 0f;
            ftEmp.UpdatePlayerEmp(playerAc, false, 0f, simTime, ftEmpSeed);
        }

        // Apply spatially sampled storm wind & turbulence to AI aircraft as well
        if (aiWindApplied && !cfg.AffectAi)
        {
            foreach (var ac in bridge.GetAllAircraftCached())
                if (ac != null && ac != playerAc) bridge.SetAircraftWindVelocity(ac, vanillaWind);
        }
        aiWindApplied = cfg.AffectAi;
        if (cfg.AffectAi)
        {
            var allAc = bridge.GetAllAircraftCached();
            for (int i = 0; i < allAc.Length; i++)
            {
                var ac = allAc[i];
                if (ac == null || ac == playerAc || bridge.IsAircraftDestroyed(ac)) continue;
                Transform aiTr;
                Vector3 aiVel;
                float aiMass;
                if (!bridge.TryGetAircraftKinematics(ac, out aiTr, out aiVel, out aiMass)) continue;
                AtmosphereSample aiSample = StormFieldSolver.Evaluate(aiTr.position + originOffset, aiVel, simTime, cfg, cellField);
                bridge.SetAircraftWindVelocity(ac, vanillaWind + aiSample.TotalWind);
                bridge.ApplyTurbulenceBuffet(ac, aiTr, aiSample.LocalAngularBuffet);
                if (cfg.LightningEnabled && cfg.PlayerStrikeEnabled)
                    aiWeather.Add(new AiWeather { Aircraft = ac, Cockpit = aiTr, Mass = aiMass,
                        Speed = aiVel.magnitude, Altitude = aiTr.position.y + originOffset.y, Sample = aiSample });
            }
        }

        bridge.UpdateEngineSurges(dt);
    }

    // ------------------------------------------------------------------ Update & LateUpdate

    void Update()
    {
        GameKeyboard.Update();

        // Live cfg reload / delayed save
        if (saveAt >= 0f && Time.realtimeSinceStartup >= saveAt)
        {
            saveAt = -1f;
            SaveConfig();
        }
        else if (watcher != null && watcher.Changed())
        {
            LoadConfig();
            RefreshButtonLabel();
            Show("config reloaded");
        }

        HandleHotkeys();

        bool inFlight = InFlight;
        if (!inFlight)
        {
            if (wasInLevel || visuals.IsActive) CleanupFlightState(true);
            return;
        }
        if (!wasInLevel)
        {
            wasInLevel = true;
            strikeCooldown = Mathf.Min(cfg.StrikeCooldownSec * 0.6f, 8f);
            nextAmbientBoltTime = 5f;
            bridge.InvalidateCaches();
        }

        if (!cfg.Enabled)
        {
            if (weatherActive) CleanupFlightState(false, false);
            return;
        }

        weatherActive = true;
        // Wind settings can also be changed while paused, between physics ticks.
        surfaceStockWind = bridge.StockWindContribution(cfg.ControlWeather);
        if (!visuals.IsInitialized) visuals.Initialize(transform);
        visuals.SetActive(true);
        if (cfg.AudioEnabled) EnsureAudioInitialized();

        bool paused = Time.timeScale <= 0f;
        float dt = paused ? 0f : Time.deltaTime;

        Camera cam = bridge.GetMainCamera(out lastIsCockpit);

        Vector3 originOffset = TrackOrigin();
        // Decay flashes, HUD static glitch, control upset, and camera shake
        if (dt > 0f)
        {
            skyFlash = Mathf.Max(0f, skyFlash - dt * 5.2f);
            screenFlash = Mathf.Max(0f, screenFlash - dt * 4.2f);
            if (outageRemaining > 0f) outageRemaining = Mathf.Max(0f, outageRemaining - dt);
            if (impactRemaining > 0f) impactRemaining = Mathf.Max(0f, impactRemaining - dt);
            if (lockRemaining > 0f) lockRemaining = Mathf.Max(0f, lockRemaining - dt);
            if (hudGlitchTimer > 0f) hudGlitchTimer = Mathf.Max(0f, hudGlitchTimer - dt);
            if (controlUpsetTimer > 0f) controlUpsetTimer = Mathf.Max(0f, controlUpsetTimer - dt);
            strikeShakeAmp = Mathf.Max(0f, strikeShakeAmp - dt * 2.8f);
            float targetTurbShake = lastSample.TurbulenceLevel * 0.42f;
            turbShakeSmoothed = Mathf.Lerp(turbShakeSmoothed, targetTurbShake, Mathf.Clamp01(dt * 8f));
        }

        // Step ambient & player-targeting lightning
        if (!paused)
        {
            StepLightningSystem(dt, cam);
            StepThunderQueue();
        }

        Vector3 eye = cam != null ? cam.transform.position + originOffset : Vector3.zero;
        viewDarkness = StormFieldSolver.ViewExtinction(eye, cellField, cfg, out viewImmersion, out viewAbove);
        rainCoverage = cfg.LocalShowers ? (cfg.Clouds3DEnabled ? cellField.ShowerCoverage(eye) : 0f) : 1f;

        // Update sky dome, storm fog (ViewDistance-compatible), 3D clouds + high deck, rain, bolts, and corona
        float stormSeverity = cfg.SkyStormOverride ? Mathf.Clamp01(cfg.Intensity * 0.01f) : 0f;
        // TOD cloud meshes draw in the transparent queue, after BeforeForwardAlpha.
        // Do not let them cover WW's GPU or classic clouds even in mixed mode.
        bridge.MaskStockClouds(cfg.ControlWeather || cfg.Clouds3DEnabled ||
            (cfg.CloudDeckEnabled && cfg.CloudDeckDensity > 0.5f));
        bool needSky = cfg.ControlWeather || cfg.SkyStormOverride
                    || ((cfg.Clouds3DEnabled || cfg.CloudDeckEnabled) && (viewImmersion > 0.01f || viewAbove > 0.01f))
                    || skyFlash > 0.01f;
        if (needSky)
        {
            bridge.ApplySkyAndFog(cfg.SkyStormOverride, stormSeverity, viewImmersion, viewAbove, cfg.CloudWhiteout, cfg.StormFogBoost, skyFlash, StormFieldSolver.CellVeil(eye, cellField, cfg), cfg.ControlWeather);
            skyAppliedThisFlight = true;
        }
        else if (skyAppliedThisFlight)
        {
            bridge.RestoreSkyAndFog();
            skyAppliedThisFlight = false;
        }

        Light skyLight = bridge.GetSkyDirectionalLight(out float directSun);
        float wet = rainCoverage * (1f - viewAbove) * cfg.Intensity * cfg.RainIntensity * 0.0001f;
        weather.Sync(cam, cfg, cellField, originOffset, skyLight, skyFlash, hasPlayerAc && lastIsCockpit,
            wet, lastAirVelocity, dt, viewDarkness, directSun);
        visuals.UpdateClouds(cellField, originOffset, cam, skyLight, viewAbove, skyFlash, cfg, weather.CloudsActive);
        // The stock fly-by camera can teleport in LateUpdate. Populate once, after that cut.
        pendingRainView = cam;
        rainOrigin = originOffset;
        rainStep = dt;
        visuals.UpdateBoltsAndLighting(dt, skyFlash * (1f - viewAbove));

        float warnProgress = warningActive && warningDuration > 0.01f
            ? Mathf.Clamp01(1f - warningRemaining / warningDuration)
            : 0f;
        visuals.UpdateCoronaWarning(lastCockpitTr, warnProgress, simTime);
        if (cfg.StrikeHudGlitch && warnProgress > 0.25f)
            bridge.SetFlightHudStatic(warnProgress, "", 0.12f);
        alertPhase = StormFieldSolver.AlertPhase(cfg, warningActive, impactRemaining, impactDuration);
        if (alertPhase != 0) bridge.SetLightningAlert(alertPhase);
        if (GameUi.HmdActive)
        {
            if (alertPhase != lastVrAlertPhase)
            {
                lastVrAlertPhase = alertPhase;
                if (alertPhase == 1) GameUi.ShowVrMessage("WARNING: STATIC CHARGE", Mathf.Max(1.5f, warningRemaining));
                else if (alertPhase == 2) GameUi.ShowVrMessage("LIGHTNING STRIKE", Mathf.Clamp(impactRemaining, 2.0f, 4.0f));
            }
        }
        else lastVrAlertPhase = 0;

        UpdateStrikeInterference(paused);
        PushFlightHudWeatherRadar();
        UpdateStormAudio(paused, warnProgress);
    }

    void EndStrikeInterference()
    {
        lockRemaining = 0f;
        strikeLock?.Release();
        strikeLock = null;
        stockHud?.Reset();
        stockHud = null;
    }

    void UpdateStrikeInterference(bool paused)
    {
        if (lockRemaining <= 0f && hudGlitchTimer <= 0f && stockHud == null && strikeLock == null) return;
        bool hit = (lockRemaining > 0f || hudGlitchTimer > 0f) && struckAircraft != null && hasPlayerAc
            && struckAircraft == bridge.GetPlayerAircraft() && !bridge.IsAircraftDestroyed(struckAircraft);
        if (!hit)
        {
            EndStrikeInterference();
            hudGlitchTimer = 0f;
            return;
        }

        if (cfg.StrikeLockSeconds <= 0f) lockRemaining = 0f;
        if (lockRemaining <= 0f) strikeLock?.Release();
        else if (!paused)
        {
            if (strikeLock == null) strikeLock = new StrikeLock();
            strikeLock.Interrupt(struckAircraft);
        }

        if (!cfg.StrikeHudGlitch || hudGlitchTimer <= 0f || paused ||
            (!cfg.StrikeTargetGlitch && !cfg.StrikeGaugeGlitch))
        {
            stockHud?.Reset();
            stockHud = null;
            return;
        }
        if (stockHud == null) stockHud = new StockHudGlitch();
        float frac = Mathf.Clamp01(hudGlitchTimer / Mathf.Max(0.01f, hudGlitchDuration));
        float env = frac > 0.22f ? Mathf.Lerp(0.76f, 1f, (frac - 0.22f) / 0.78f) : frac * (0.76f / 0.22f);
        stockHud.Prepare(struckAircraft, cfg.StrikeTargetGlitch, cfg.StrikeGaugeGlitch, outageSeed,
            hudGlitchDuration - hudGlitchTimer, env * Mathf.Clamp(cfg.StrikeJoltStrength * 0.01f, 0.75f, 1.6f));
    }

    void PushFlightHudWeatherRadar()
    {
        float now = Time.realtimeSinceStartup;
        if (!wxrForcePush && now < nextWxrPush) return;
        wxrForcePush = false;
        nextWxrPush = now + 0.15f;

        StormCell[] cells = cellField.Cells;
        int count = (cfg.Clouds3DEnabled && cells != null) ? cells.Length : 0;
        int tower = count > 0 ? cellField.TowerIndex : -1;
        int returns = tower >= 0 ? tower + cellField.ActiveTowers : count;
        if (wxrCellBuf.Length != returns)
        {
            wxrCellBuf = new Vector4[returns];
            wxrFlashBuf = new float[returns];
        }

        float stormGain = Mathf.Min(cfg.Intensity * 0.01f, 1.55f);
        float eta = -1f, strength = 0f;
        bool predict = hasPlayerAc && lastCockpitTr != null && lastPlayerVel.sqrMagnitude >= 225f;
        Vector3 pos = predict ? lastCockpitTr.position + lastOriginOffset : Vector3.zero;
        Vector3 relativeVelocity = lastPlayerVel - cellField.CellVelocity;
        for (int i = 0; i < count; i++)
        {
            StormCell c = cells[i];
            float updraftNorm = Mathf.Clamp01((c.UpdraftStrength - 5.5f) / 8.0f);
            float chargeNorm = Mathf.Clamp01((c.Charge - 0.65f) / 0.80f);
            float coreMetric = Mathf.Lerp(0.38f, 1.0f, 0.5f * updraftNorm + 0.5f * chargeNorm);
            int slot = c.Tower ? tower + c.Group : i;
            float echo = coreMetric * stormGain * cellField.Visibility(c);
            if (!c.Tower || (i - tower) % StormCellField.TowerCells == 0)
            {
                wxrCellBuf[slot] = new Vector4(c.AbsCenter.x, c.AbsCenter.z, c.Tower ? 5300f : c.Radius, echo);
                wxrFlashBuf[slot] = c.FlashGlow;
            }
            else wxrFlashBuf[slot] = Mathf.Max(wxrFlashBuf[slot], c.FlashGlow);
            if (!predict || echo < 0.45f) continue;
            float t = StormFieldSolver.CellEntryTime(c, pos, relativeVelocity);
            if (t >= 0f && (eta < 0f || t < eta || (t == eta && echo > strength)))
            {
                eta = t;
                strength = echo;
            }
        }

        Vector3 wv = lastSample.BaseWind;
        if (wv.sqrMagnitude < 0.01f && cfg.WindSpeedKts > 0.1f)
            wv = StormFieldSolver.FreeWind(simTime, cfg);
        Vector3 entry = pos + lastPlayerVel * eta;
        bridge.SetFlightHudWeatherRadar(wxrCellBuf, wxrFlashBuf, new Vector2(wv.x, wv.z), cfg.Intensity * 0.01f,
            1.5f, new Vector2(entry.x, entry.z), eta, strength);
    }

    void LateUpdate()
    {
        bool showUi = !GameUi.HideModUi;
        if (GameUi.HmdActive)
        {
            blocker.HideAll();
            if (!win.Open) presetOpen = false;
            float s = Ui.Scale(cfg.UiScale);
            if (btn.SyncVr(showUi && cfg.ShowButton, "WW", cfg.Enabled, win.Open, s) == ScreenButton.Clicked)
                win.Toggle();
            win.SyncVr(DrawMenuWindow, showUi, s, btn.Slot);
            toast.SyncVr();
        }
        else
        {
            btn.DestroyVr();
            win.DestroyVr();
            blocker.Set(0, showUi && cfg.ShowButton && buttonRect.width > 0f, buttonRect, drawnScale);
            blocker.Set(1, showUi && win.Open && menuOpenRect.width > 0f, menuOpenRect, drawnScale);
        }

        bool outage = cfg.Enabled && outageRemaining > 0f && struckAircraft != null
            && hasPlayerAc && struckAircraft == bridge.GetPlayerAircraft();
        if (outage && cfg.InstrumentOutage) bridge.SetInstrumentOutage(outageSeed, 3.6f - outageRemaining);
        if (outage && cfg.StrikeLabelDropout)
        {
            if (labelMask == null) labelMask = new FtLabelMask();
            labelMask.Prepare(struckAircraft, lastCockpitTr, 3 + ((outageSeed >> 9) & 1), outageSeed);
        }
        else labelMask?.Reset();

        // Apply decaying AC7 control disturbance cleanly AFTER AircraftScript.Update()
        if (!InFlight || !cfg.Enabled || Time.timeScale <= 0f) return;
        if (controlUpsetTimer <= 0f || !cfg.StrikeControlUpset) return;

        var playerAc = bridge.GetPlayerAircraft();
        if (playerAc == null || bridge.IsAircraftDestroyed(playerAc)) return;

        float frac = Mathf.Clamp01(controlUpsetTimer / Mathf.Max(0.2f, controlUpsetDuration));
        float env = Mathf.Pow(frac, 1.35f) * Mathf.Clamp(cfg.StrikeJoltStrength * 0.01f, 0.3f, 1.8f);
        float t = simTime * 16f + controlUpsetSeed * 0.13f;

        float pOff = (Mathf.Sin(t * 1.13f) * 0.42f + Mathf.Cos(t * 2.71f) * 0.22f) * env;
        float rOff = (Mathf.Cos(t * 1.37f) * 0.65f + Mathf.Sin(t * 3.19f) * 0.28f) * env;
        float yOff = (Mathf.Sin(t * 0.91f + 1.2f) * 0.34f) * env;
        bridge.ApplyControlUpset(playerAc, pOff, rOff, yOff);
    }

    // ------------------------------------------------------------------ Lightning System

    void StepLightningSystem(float dt, Camera cam)
    {
        if (!cfg.LightningEnabled || cfg.Intensity <= 0.5f)
        {
            warningActive = false;
            warningRemaining = 0f;
            return;
        }

        // 1. Ambient background / storm cell bolts
        bool ambient = cfg.AmbientStrikeRate * cfg.Intensity > 200f;
        if (ambient) nextAmbientBoltTime -= dt;
        if (ambient && nextAmbientBoltTime <= 0f && cam != null)
        {
            SpawnAmbientBolt(cam.transform.position);
            strikeSeed = strikeSeed * 1664525 + 1013904223;
            float r = ((strikeSeed >> 8) & 0x00ffffff) / 16777216f;
            nextAmbientBoltTime = StormFieldSolver.ComputeAmbientBoltInterval(cfg, r);
        }

        // 2. Direct lightning strikes against airborne AI aircraft (independent of player telegraph)
        var playerAc = bridge.GetPlayerAircraft();
        StepAiLightningStrikes(dt, cam, playerAc);

        // 3. Player-targeting lightning strike state machine
        if (strikeCooldown > 0f) strikeCooldown = Mathf.Max(0f, strikeCooldown - dt);

        bool validTarget = hasPlayerAc && playerAc != null && lastCockpitTr != null && !bridge.IsAircraftDestroyed(playerAc);
        if (!validTarget)
        {
            warningActive = false;
            warningRemaining = 0f;
            return;
        }

        if (warningActive)
        {
            // Recheck at impact as the aircraft may have landed or broken through the deck.
            if (!manualWarning && StormFieldSolver.ComputePlayerStrikeRatePerSecond(lastSample,
                lastCockpitTr.position.y + lastOriginOffset.y, cfg) <= 0f)
            {
                warningActive = false;
                warningRemaining = 0f;
                return;
            }
            warningRemaining -= dt;
            if (warningRemaining <= 0f)
            {
                warningActive = false;
                ExecuteDirectPlayerStrike(playerAc);
            }
            return;
        }

        if (cfg.PlayerStrikeEnabled && strikeCooldown <= 0f)
        {
            float absAlt = lastCockpitTr.position.y + lastOriginOffset.y;
            float rate = StormFieldSolver.ComputePlayerStrikeRatePerSecond(lastSample, absAlt, cfg);
            if (rate > 0f)
            {
                float p = 1f - Mathf.Exp(-rate * dt);
                if (UnityEngine.Random.value < p)
                {
                    BeginPlayerStrikeTelegraph(cfg.StrikeWarningSec);
                }
            }
        }
    }

    void BeginPlayerStrikeTelegraph(float warnSec, bool manual = false)
    {
        manualWarning = manual;
        if (warnSec <= 0.05f)
        {
            var playerAc = bridge.GetPlayerAircraft();
            if (playerAc != null && lastCockpitTr != null) ExecuteDirectPlayerStrike(playerAc);
            return;
        }
        warningActive = true;
        warningDuration = warnSec;
        warningRemaining = warnSec;
    }

    void TriggerManualStrikeNow()
    {
        if (!InFlight) { Show("enter flight to trigger a lightning strike"); return; }
        if (!cfg.Enabled) { cfg.Enabled = true; RefreshButtonLabel(); }
        if (!cfg.LightningEnabled) cfg.LightningEnabled = true;

        var playerAc = bridge.GetPlayerAircraft();
        if (playerAc == null || lastCockpitTr == null)
        {
            Show("no active aircraft found");
            return;
        }
        float quickWarn = cfg.StrikeWarningSec > 0.05f ? Mathf.Min(cfg.StrikeWarningSec, 0.55f) : 0f;
        BeginPlayerStrikeTelegraph(quickWarn, true);
    }

    void SpawnAmbientBolt(Vector3 camPos)
    {
        strikeSeed = strikeSeed * 1664525 + 1013904223;
        Vector3 originOffset = lastOriginOffset;
        Vector3 startWorld, endWorld;
        int chosenCell = -1;

        var cells = cellField.Cells;
        if (cfg.Clouds3DEnabled && cells != null && cells.Length > 0)
        {
            chosenCell = Mathf.Abs(strikeSeed) % cells.Length;
            StormCell c = cells[chosenCell];
            Vector3 cWorld = c.AbsCenter - originOffset;
            float jitterAng = UnityEngine.Random.value * Mathf.PI * 2f;
            float jitterR = UnityEngine.Random.Range(0f, c.Radius * 0.55f);
            Vector3 offset = new Vector3(Mathf.Cos(jitterAng) * jitterR, 0f, Mathf.Sin(jitterAng) * jitterR);

            float cloudTopY = c.TopAlt - originOffset.y;
            float cloudBaseY = c.BaseAlt - originOffset.y;
            startWorld = new Vector3(cWorld.x + offset.x, Mathf.Lerp(cloudBaseY, cloudTopY, 0.65f), cWorld.z + offset.z);

            // 65% cloud-to-ground/sea, 35% sheet/intra-cloud bolt
            if (UnityEngine.Random.value < 0.65f)
            {
                endWorld = new Vector3(
                    startWorld.x + UnityEngine.Random.Range(-320f, 320f),
                    -originOffset.y - 20f,
                    startWorld.z + UnityEngine.Random.Range(-320f, 320f));
            }
            else
            {
                float sheetAng = UnityEngine.Random.value * Mathf.PI * 2f;
                float sheetLen = Mathf.Max(550f, c.Radius * 0.95f);
                endWorld = startWorld + new Vector3(Mathf.Cos(sheetAng) * sheetLen, UnityEngine.Random.Range(-350f, 220f), Mathf.Sin(sheetAng) * sheetLen);
            }
            cellField.TriggerCellFlash(chosenCell, 1f, startWorld + originOffset);
            wxrForcePush = true;
        }
        else
        {
            float ang = UnityEngine.Random.value * Mathf.PI * 2f;
            float dist = UnityEngine.Random.Range(650f, 4400f);
            float baseX = camPos.x + Mathf.Cos(ang) * dist;
            float baseZ = camPos.z + Mathf.Sin(ang) * dist;
            startWorld = new Vector3(baseX, camPos.y + UnityEngine.Random.Range(650f, 1800f), baseZ);
            endWorld = new Vector3(baseX + UnityEngine.Random.Range(-250f, 250f), -originOffset.y - 20f, baseZ + UnityEngine.Random.Range(-250f, 250f));
        }

        visuals.SpawnBolt(startWorld, endWorld, false, strikeSeed);

        float distToCam = Vector3.Distance(camPos, 0.5f * (startWorld + endWorld));
        float prox = StormFieldSolver.ComputeThunderVolume(distToCam);
        skyFlash = Mathf.Max(skyFlash, Mathf.Clamp01(0.28f + prox * 0.65f));
        screenFlash = Mathf.Max(screenFlash, prox * 0.22f);

        QueueThunder(distToCam, distToCam < 1050f, prox * 0.85f, prox * 0.45f);
    }

    void ExecuteDirectPlayerStrike(UnityEngine.Object playerAc)
    {
        if (lastCockpitTr == null) return;
        strikeSeed = strikeSeed * 1664525 + 1013904223;
        directStrikeCount++;
        strikeCooldown = cfg.StrikeCooldownSec;

        // Randomized 3.0-6.0 s EMP disruption window (configurable)
        float empMin = Mathf.Min(cfg.StrikeEmpMinSec, cfg.StrikeEmpMaxSec);
        float empMax = Mathf.Max(cfg.StrikeEmpMinSec, cfg.StrikeEmpMaxSec);
        float empDur = UnityEngine.Random.Range(empMin, empMax);

        Vector3 hitPos = lastCockpitTr.position;
        Vector3 skyStart = hitPos + new Vector3(
            UnityEngine.Random.Range(-280f, 280f),
            UnityEngine.Random.Range(750f, 1350f),
            UnityEngine.Random.Range(-280f, 280f));
        Vector3 strikeDir = (hitPos - skyStart).normalized;

        // 1. Optional electrical/heat airframe part damage (opt-in, off by default)
        var notes = new List<string>(4);
        if (cfg.StrikePartDamage)
        {
            string struckPart;
            Vector3 partPos;
            if (bridge.ApplyStrikePartDamage(playerAc, lastCockpitTr, cfg.StrikeDamagePct, strikeDir, strikeSeed, out struckPart, out partPos))
            {
                hitPos = partPos;
                notes.Add("DAMAGE: " + struckPart.ToUpperInvariant());
            }
        }

        // 2. Spawn 3D jagged lightning bolt straight into struck point + illuminate nearest cell
        visuals.SpawnBolt(skyStart, hitPos, true, strikeSeed);
        if (lastSample.NearestCellIndex >= 0)
        {
            cellField.TriggerCellFlash(lastSample.NearestCellIndex, 1f, skyStart + lastOriginOffset);
            wxrForcePush = true;
        }

        // 3. Mass-normalized aerodynamic jolt & roll/pitch/yaw kick + electrical shudder follow-through
        if (cfg.StrikeJoltStrength > 0.5f)
        {
            StrikeImpulse imp = StormFieldSolver.ComputeStrikeImpulse(lastPlayerMass, cfg.StrikeJoltStrength, strikeSeed);
            bridge.ApplyStrikePhysics(playerAc, lastCockpitTr, imp, lastPlayerMass);
            strikeShudderTimer = 0.65f;
        }

        // 4. Funky Trees built-in readonly variable EMP noise (3-6 s random scramble)
        if (cfg.StrikeFtEmp && cfg.StrikeFtNoise > 0.5f)
        {
            ftEmp.EnsureHooked(playerAc, true);
            ftEmpDuration = empDur;
            ftEmpTimer = empDur;
            ftEmpSeed = strikeSeed;
            notes.Add("FT SENSORS EMP (" + empDur.ToString("0.0", IC) + "s)");
        }

        // 5. Optional temporary engine compressor stall / thrust dip (Hardcore default ON)
        if (cfg.StrikeEngineSurge)
        {
            int surged = bridge.TriggerEngineSurge(playerAc, 0.08f, empDur);
            if (surged > 0) notes.Add("ENGINE SURGE");
        }

        // 6. Optional decaying flight control disturbance
        if (cfg.StrikeControlUpset)
        {
            controlUpsetDuration = Mathf.Max(2.2f, empDur * 0.85f);
            controlUpsetTimer = controlUpsetDuration;
            controlUpsetSeed = strikeSeed;
            notes.Add("FCS UPSET");
        }

        // 7. Flash, native FlightHUD glitch integration (or standalone fallback), camera shake, and thunderclap
        skyFlash = 1f;
        screenFlash = 1f;
        impactRemaining = impactDuration = empDur;
        EndStrikeInterference();
        hudGlitchTimer = 0f;
        lockRemaining = cfg.StrikeLockSeconds;
        struckAircraft = playerAc;
        outageSeed = strikeSeed;
        outageRemaining = 3.6f;
        string strikeAlertSubtext = notes.Count > 0 ? string.Join("  |  ", notes.ToArray()) : "AIRFRAME DISCHARGE";
        if (cfg.StrikeHudGlitch)
        {
            hudGlitchDuration = empDur;
            hudGlitchTimer = empDur;
            float hudAmp = Mathf.Clamp(cfg.StrikeJoltStrength * 0.01f, 0.75f, 1.6f);
            bridge.TriggerFlightHudGlitch(hudAmp, empDur, "", "", strikeSeed);
        }
        strikeShakeAmp = Mathf.Max(strikeShakeAmp, 2.65f);

        QueueThunder(15f, true, 1f, 0f); // Immediate thunderclap
        Debug.Log("[WutheringWinds] Direct lightning strike #" + directStrikeCount + " (" + empDur.ToString("0.0", IC) + "s, " + strikeAlertSubtext + ")");
    }

    void StepAiLightningStrikes(float dt, Camera cam, UnityEngine.Object playerAc)
    {
        if (dt <= 0f) return;

        // Tick down active per-AI strike cooldowns
        if (aiStrikeCooldowns.Count > 0)
        {
            aiCooldownKeys.Clear();
            foreach (var kv in aiStrikeCooldowns) aiCooldownKeys.Add(kv.Key);
            for (int i = 0; i < aiCooldownKeys.Count; i++)
            {
                int k = aiCooldownKeys[i];
                float rem = aiStrikeCooldowns[k] - dt;
                if (rem <= 0f) aiStrikeCooldowns.Remove(k);
                else aiStrikeCooldowns[k] = rem;
            }
        }

        if (!cfg.AffectAi || !cfg.PlayerStrikeEnabled) return;

        Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
        bool hasCam = cam != null;
        // Reuse the last complete physics sample even on frames with no FixedUpdate.
        for (int i = 0; i < aiWeather.Count; i++)
        {
            AiWeather ai = aiWeather[i];
            var ac = ai.Aircraft;
            Transform aiTr = ai.Cockpit;
            if (ac == null || aiTr == null || ac == playerAc || ai.Altitude < 55f) continue;
            if (hasCam && (aiTr.position - camPos).sqrMagnitude > 12000f * 12000f) continue;
            int id = ac.GetInstanceID();
            if (aiStrikeCooldowns.ContainsKey(id)) continue;
            float rate = StormFieldSolver.ComputeAiStrikeRatePerSecond(ai.Sample, ai.Altitude, ai.Speed, cfg);
            if (rate <= 0f) continue;

            float p = 1f - Mathf.Exp(-rate * dt);
            if (UnityEngine.Random.value < p && !bridge.IsAircraftDestroyed(ac))
            {
                ExecuteDirectAiStrike(ac, aiTr, ai.Mass, ai.Sample, hasCam ? camPos : aiTr.position);
                aiStrikeCooldowns[id] = Mathf.Max(6f, cfg.StrikeCooldownSec * 1.25f);
                break; // At most one AI lightning strike per frame
            }
        }
    }

    void ExecuteDirectAiStrike(UnityEngine.Object aiAc, Transform aiTr, float aiMass, AtmosphereSample aiSample, Vector3 camPos)
    {
        if (aiTr == null) return;
        strikeSeed = strikeSeed * 1664525 + 1013904223;
        aiStrikeCount++;

        float empMin = Mathf.Min(cfg.StrikeEmpMinSec, cfg.StrikeEmpMaxSec);
        float empMax = Mathf.Max(cfg.StrikeEmpMinSec, cfg.StrikeEmpMaxSec);
        float surgeDur = UnityEngine.Random.Range(empMin, empMax);

        Vector3 hitPos = aiTr.position;
        Vector3 skyStart = hitPos + new Vector3(
            UnityEngine.Random.Range(-240f, 240f),
            UnityEngine.Random.Range(750f, 1350f),
            UnityEngine.Random.Range(-240f, 240f));
        Vector3 strikeDir = (hitPos - skyStart).normalized;

        // 1. Optional electrical/thermal airframe damage on the AI aircraft
        if (cfg.StrikePartDamage)
        {
            string struckPart;
            Vector3 partPos;
            if (bridge.ApplyStrikePartDamage(aiAc, aiTr, cfg.StrikeDamagePct, strikeDir, strikeSeed, out struckPart, out partPos))
                hitPos = partPos;
        }

        // 2. Spawn bright 3D bolt straight onto the struck AI aircraft + illuminate nearest storm cell
        visuals.SpawnBolt(skyStart, hitPos, true, strikeSeed);
        if (aiSample.NearestCellIndex >= 0)
        {
            cellField.TriggerCellFlash(aiSample.NearestCellIndex, 1f, skyStart + lastOriginOffset);
            wxrForcePush = true;
        }

        // 3. Mass-normalized aerodynamic jolt & roll/pitch kick on the AI aircraft
        if (cfg.StrikeJoltStrength > 0.5f)
        {
            StrikeImpulse imp = StormFieldSolver.ComputeStrikeImpulse(aiMass, cfg.StrikeJoltStrength, strikeSeed);
            bridge.ApplyStrikePhysics(aiAc, aiTr, imp, aiMass);
        }

        // 4. Optional engine compressor surge / temporary thrust dip on the AI aircraft
        if (cfg.StrikeEngineSurge)
            bridge.TriggerEngineSurge(aiAc, 0.12f, surgeDur);

        // 5. Distance-scaled flash & speed-of-sound thunder (never scrambles player HUD or player controls)
        float distToCam = Vector3.Distance(camPos, hitPos);
        float prox = StormFieldSolver.ComputeThunderVolume(distToCam);
        skyFlash = Mathf.Max(skyFlash, Mathf.Clamp01(0.32f + prox * 0.68f));
        screenFlash = Mathf.Max(screenFlash, prox * 0.35f);
        QueueThunder(distToCam, distToCam < 900f, prox * 0.95f, prox * 0.55f);

        Debug.Log("[WutheringWinds] Direct AI lightning strike #" + aiStrikeCount + " at " + Mathf.RoundToInt(distToCam) + " m");
    }

    void QueueThunder(float distMeters, bool close, float volume, float shakeOnArrival)
    {
        float delay = StormFieldSolver.ComputeThunderDelay(distMeters);
        if (thunderQueue.Count > 10) thunderQueue.RemoveAt(0);
        thunderQueue.Add(new PendingThunder
        {
            TriggerAt = simTime + delay,
            Volume = Mathf.Clamp01(volume),
            Close = close,
            ShakeKick = shakeOnArrival
        });
    }

    void StepThunderQueue()
    {
        for (int i = thunderQueue.Count - 1; i >= 0; i--)
        {
            if (simTime < thunderQueue[i].TriggerAt) continue;
            PendingThunder pt = thunderQueue[i];
            thunderQueue.RemoveAt(i);

            if (pt.ShakeKick > 0.01f)
                strikeShakeAmp = Mathf.Max(strikeShakeAmp, pt.ShakeKick);

            if (cfg.AudioEnabled && thunderAudio != null)
            {
                AudioClip clip = pt.Close ? audioBank.ThunderClose : audioBank.ThunderDistant;
                float vol = pt.Volume * (cfg.ThunderVolume * 0.01f) * (cfg.MasterVolume * 0.01f);
                if (clip != null && vol > 0.005f)
                {
                    thunderAudio.pitch = UnityEngine.Random.Range(0.88f, 1.12f);
                    thunderAudio.PlayOneShot(clip, Mathf.Clamp01(vol));
                }
            }
        }
    }

    void UpdateStormAudio(bool paused, float warnProgress)
    {
        if (!cfg.AudioEnabled || paused || !cfg.Enabled)
        {
            MuteLoopAudio();
            return;
        }

        float master = cfg.MasterVolume * 0.01f;
        float ambScale = (cfg.RainWindVolume * 0.01f) * master;
        float intensity = cfg.Intensity * 0.01f;

        // Rain ambience (silences above high cloud deck!)
        float belowDeck = Mathf.Clamp01(1f - viewAbove);
        float rainVol = cfg.RainEnabled
            ? ambScale * (cfg.RainIntensity * 0.01f) * intensity * Mathf.Lerp(0.48f, 0.96f, lastSample.CloudImmersion) * belowDeck * rainCoverage * (lastIsCockpit ? 0.72f : 0.88f)
            : 0f;
        float rainPitch = Mathf.Lerp(0.88f, 1.28f, Mathf.Clamp01(lastAirspeedMps / 220f));
        SetLoopAudio(rainAudio, rainVol * 0.68f, rainPitch);

        // Wind roar ambience (softer laminar air above cloud deck)
        float windNorm = Mathf.Clamp01(Mathf.Max(lastSample.TotalWind.magnitude / 28f, intensity * 0.42f));
        float windVol = ambScale * Mathf.Clamp01(windNorm * 0.75f + lastSample.TurbulenceLevel * 0.48f) * Mathf.Lerp(0.24f, 1f, belowDeck) * 0.80f;
        float windPitch = Mathf.Lerp(0.76f, 1.32f, Mathf.Clamp01(lastSample.TurbulenceLevel * 0.55f + windNorm * 0.45f));
        SetLoopAudio(windAudio, windVol, windPitch);

        // Deep, heavy low-frequency storm pressure & brooding rumble bed (strongest below/inside storm clouds)
        float stormBed = Mathf.Clamp01(intensity * 0.85f + lastSample.CloudImmersion * 0.42f + lastSample.TurbulenceLevel * 0.28f);
        if (!cfg.LightningEnabled) stormBed *= cfg.RainEnabled ? 0.30f * rainCoverage : 0f;
        float rumbleVol = ambScale * stormBed * Mathf.Lerp(0.16f, 1.0f, belowDeck) * (lastIsCockpit ? 0.92f : 0.98f);
        float rumblePitch = Mathf.Lerp(0.84f, 1.08f, Mathf.Clamp01(lastSample.CloudImmersion * 0.55f + lastSample.TurbulenceLevel * 0.45f));
        SetLoopAudio(rumbleAudio, rumbleVol, rumblePitch);

        // St. Elmo warning & post-strike avionics static
        float glitchFrac = hudGlitchDuration > 0.01f ? Mathf.Clamp01(hudGlitchTimer / hudGlitchDuration) : 0f;
        float staticLevel = Mathf.Max(warnProgress * 0.9f, glitchFrac * 0.75f);
        float staticVol = staticLevel * master * (cfg.ThunderVolume * 0.01f) * 0.52f;
        SetLoopAudio(staticAudio, staticVol, Mathf.Lerp(0.9f, 1.25f, warnProgress));
    }

    // ------------------------------------------------------------------ Zero-Fight Camera Shake

    // Optional WutheringTides API. Update caches stock wind once, even while paused.
    public static bool TrySampleSeaWeather(Vector3 absWorldPos, out Vector2 windXZ, out float intensity,
        out float rainRate, out float lightningFlash, out float cloudDarkness, out float simTime)
    {
        var owner = instance;
        if (owner == null || !owner.isActiveAndEnabled || !owner.weatherActive || !owner.cfg.Enabled || !InFlight)
        {
            windXZ = Vector2.zero;
            intensity = rainRate = lightningFlash = cloudDarkness = simTime = 0f;
            return false;
        }
        simTime = owner.simTime;
        lightningFlash = Mathf.Clamp01(owner.skyFlash);
        StormFieldSolver.SampleSurface(absWorldPos, owner.surfaceStockWind, simTime, owner.cfg, owner.cellField,
            out windXZ, out intensity, out rainRate, out cloudDarkness);
        return true;
    }

    // Optional AceCamera pull contract. A read claims this frame only. Use a pure pose
    // offset so repeated fixed/render callbacks cannot accumulate view drift.
    public static Vector3 SampleCameraMotion(Quaternion view)
    {
        var owner = instance;
        if (owner == null || !owner.isActiveAndEnabled || !owner.cfg.Enabled || !owner.hasPlayerAc
            || owner.bridge.IsXrActive || GameUi.HmdActive || owner.cfg.CameraShake <= 0.5f || Time.timeScale <= 0f || !InFlight) return Vector3.zero;
        owner.motionSampleFrame = Time.frameCount;
        Vector3 local = Quaternion.Inverse(view) * owner.gustSmoothed;
        Vector3 sway = new Vector3(-local.y * 0.032f, local.x * 0.025f, -local.x * 0.042f);
        return owner.ShakeDegrees() + Vector3.ClampMagnitude(sway, 1.1f) * (owner.cfg.CameraShake * 0.01f);
    }

    Vector3 ShakeDegrees()
    {
        float amp = (turbShakeSmoothed * 0.42f + strikeShakeAmp * 1.15f) * (cfg.CameraShake * 0.01f);
        if (amp < 0.004f) return Vector3.zero;
        float t = simTime;
        return new Vector3(Mathf.PerlinNoise(t * 24f, 1.7f) - 0.5f,
            Mathf.PerlinNoise(3.3f, t * 22f) - 0.5f,
            (Mathf.PerlinNoise(t * 19f, 9.1f) - 0.5f) * 1.4f) * (2f * amp);
    }

    void OnCamPreCull(Camera cam)
    {
        labelMask?.Begin(cam);
        ApplyLegacyShake(cam);
        weather.SetView(cam);
        if (cam != null && cam == pendingRainView)
        {
            pendingRainView = null;
            Vector3 eye = cam.transform.position + rainOrigin;
            float immersion, above;
            StormFieldSolver.ViewExtinction(eye, cellField, cfg, out immersion, out above);
            float coverage = cfg.LocalShowers ? (cfg.Clouds3DEnabled ? cellField.ShowerCoverage(eye) : 0f) : 1f;
            visuals.UpdateRain(cam, rainOrigin, lastSample.TotalWind, immersion, coverage * (1f - above), cfg, rainStep);
        }
    }

    void ApplyLegacyShake(Camera cam)
    {
        if (cam == null || !InFlight || !cfg.Enabled || Time.timeScale <= 0f || cfg.CameraShake <= 0.5f) return;
        if (motionSampleFrame == Time.frameCount || camRotSaved || cam.targetTexture != null || cam.orthographic || cam.stereoEnabled || bridge.IsXrActive || GameUi.HmdActive) return;
        bool dummy;
        if (cam != bridge.GetMainCamera(out dummy)) return;
        Vector3 degrees = ShakeDegrees();
        if (degrees == Vector3.zero) return;
        savedCamRot = cam.transform.rotation;
        shakenCam = cam;
        camRotSaved = true;
        cam.transform.rotation = savedCamRot * Quaternion.Euler(degrees);
    }

    void OnCamPostRender(Camera cam)
    {
        labelMask?.End(cam);
        if (camRotSaved && cam == shakenCam && shakenCam != null)
        {
            shakenCam.transform.rotation = savedCamRot;
            camRotSaved = false;
            shakenCam = null;
        }
    }

    void RestoreCameraShakeIfNeeded()
    {
        if (camRotSaved && shakenCam != null)
        {
            shakenCam.transform.rotation = savedCamRot;
        }
        camRotSaved = false;
        shakenCam = null;
    }

    // ------------------------------------------------------------------ Screen Overlays (GUI.depth = 15)

    internal void DrawFlightOverlays()
    {
        // Screen weather effects still hide in F9 screenshot mode (Kit 1.6 HideModUi now covers only game dialogs)
        // and skip 2D OnGUI desktop overlays while rendering inside a VR HMD.
        if (GameUi.HmdActive || !InFlight || !cfg.Enabled || GameUi.ScreenshotMode || GameUi.DialogOpen) return;

        float warnProgress = warningActive && warningDuration > 0.01f
            ? Mathf.Clamp01(1f - warningRemaining / warningDuration)
            : 0f;
        float glitchFrac = hudGlitchDuration > 0.01f ? Mathf.Clamp01(hudGlitchTimer / hudGlitchDuration) : 0f;
        bool externalHudHandlesGlitch = bridge.IsFlightHudHandlingGlitch();

        visuals.DrawScreenOverlays(
            viewImmersion,
            viewDarkness,
            weather.CloudsActive,
            skyFlash,
            viewAbove,
            rainCoverage,
            screenFlash,
            warnProgress,
            glitchFrac,
            alertPhase != 0 && !bridge.IsLightningAlertHandled() ? alertPhase : 0,
            lastIsCockpit && !weather.GlassActive,
            lastAirspeedMps,
            simTime,
            cfg,
            externalHudHandlesGlitch);
    }

    // ------------------------------------------------------------------ Hotkeys & UI (SgModUi Kit 1.6)

    void HandleHotkeys()
    {
        if (Keys.Blocked()) return;

        if (Keys.Pressed(cfg.KeyButton))
        {
            cfg.ShowButton = !cfg.ShowButton;
            win.FollowButton(cfg.ShowButton);   // Insert hides the open menu with the button and brings it back
            MarkDirty();
            Show(cfg.ShowButton ? "button shown" : "button hidden (press " + Keys.Label(cfg.KeyButton) + " to show)");
        }
        if (Keys.Pressed(cfg.KeyMenu))
        {
            win.Toggle();
        }
        if (Keys.Pressed(cfg.KeyToggle))
        {
            cfg.Enabled = !cfg.Enabled;
            RefreshButtonLabel();
            MarkDirty();
            Show(cfg.Enabled ? "enabled (" + WutheringWindsConfig.PresetNames[cfg.Preset] + ")" : "disabled");
        }
        if (Keys.Pressed(cfg.KeyStrikeNow))
        {
            TriggerManualStrikeNow();
        }
    }

    void RefreshButtonLabel()
    {
        if (lastBtnPreset == cfg.Preset && lastBtnEnabled == cfg.Enabled) return;
        lastBtnPreset = cfg.Preset;
        lastBtnEnabled = cfg.Enabled;
        btnLabel = cfg.Enabled ? ("WW " + WutheringWindsConfig.ShortPresetLabels[cfg.Preset]) : "WW off";
    }

    void OnGUI()
    {
        if (GameUi.HmdActive) return;
        GUI.depth = -10;
        // Button and menu also show in the designer so weather can be set before a flight.
        // The simulation itself still runs only in flight (InFlight).

        float s = Ui.Scale(cfg.UiScale);
        drawnScale = s;
        toast.Draw(s);

        if (GameUi.HideModUi)
        {
            buttonRect = new Rect();
            menuOpenRect = new Rect();
            return;
        }

        float w = Screen.width / s;
        float h = Screen.height / s;
        Matrix4x4 oldMat = Ui.PushScale(s);

        RefreshButtonLabel();

        buttonRect = new Rect();
        if (cfg.ShowButton)
        {
            // Write the position back after every event so a drag survives the per-event reset (same as FlightHUD).
            btn.Pos = cfg.ButtonPos;
            int r = btn.Draw(btnLabel, cfg.Enabled, win.Open, w, h);
            cfg.ButtonPos = btn.Pos;
            buttonRect = btn.Rect;
            if (r == ScreenButton.Clicked) win.Toggle();
            else if (r == ScreenButton.Moved)
            {
                if (!win.Open) win.Unplace();   // reopen beside the moved button
                MarkDirty();
            }
        }

        // Keep the same layout tree for all events until the next Layout pass.
        if (!win.Open) presetOpen = false;
        if (presetOpen && Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
        {
            TogglePresets();
            Event.current.Use();
        }
        if (!win.Docked && presetOpen && Event.current.type == EventType.MouseDown && !menuOpenRect.Contains(Event.current.mousePosition))
            TogglePresets();
        if (Event.current.type == EventType.Layout)
        {
            layoutPresetOpen = presetOpen;
            presetHeight = Mathf.Clamp(h - 150f, 80f, 336f);
            if (layoutPresetOpen)
                win.Rect.y = Mathf.Clamp(win.Rect.y, 0f, Mathf.Max(0f, h - presetHeight - 145f));
        }
        if (shrinkMenu && Event.current.type == EventType.Layout)
        {
            win.Rect.height = 10f;
            shrinkMenu = false;
        }

        menuOpenRect = win.Draw(DrawMenuWindow, buttonRect, new Vector2(80f, 100f), w, h);

        GUI.matrix = oldMat;
    }

    bool presetOpen, layoutPresetOpen;
    float presetHeight;
    Vector2 presetScroll;
    GUIStyle presetRow;

    void TogglePresets()
    {
        presetOpen = !presetOpen;
        shrinkMenu = true;
        if (presetOpen)
            presetScroll = new Vector2(0f, Mathf.Max(0f, cfg.Preset * (Ui.VrMode ? 34f : 28f) - presetHeight * 0.4f));
    }

    int DrawPresetDropdown(int preset)
    {
        if (Ui.VrMode)
        {
            layoutPresetOpen = presetOpen;
            presetHeight = 318f;
        }
        var names = WutheringWindsConfig.PresetNames;
        if (Ui.Button("Weather    " + names[preset] + (layoutPresetOpen ? "    [-]" : "    [v]"), 26f))
            TogglePresets();
        if (!layoutPresetOpen) return preset;

        Ui.BeginScroll(ref presetScroll, ModUi2.Drawing && !Ui.VrMode ? Mathf.Min(224f, presetHeight) : presetHeight);
        for (int i = 0; i < names.Length; i++)
        {
            string label = (i == preset ? " > " : "    ") + names[i] + "   /   " + WutheringWindsConfig.PresetDescriptions[i];
            if (Ui.Button(label, i == preset, 24f, true))
            {
                preset = i;
                TogglePresets();
            }
        }
        Ui.EndScroll();
        return preset;
    }

    static readonly string[] DesktopPages = { "Wind", "Clouds & rain", "Lightning", "Sound & shake", "Tools" };
    int desktopPage;

    void DrawMenuWindow(int id)
    {
        bool ch = false;

        // Top master bar
        if (Ui.Toggle(ref cfg.Enabled, "Weather active")) { ch = true; RefreshButtonLabel(); }
        ch |= Ui.Toggle(ref cfg.ControlWeather, "Override stock weather & wind");

        int preset = DrawPresetDropdown(cfg.Preset);
        if (preset != cfg.Preset)
        {
            cfg.ApplyPreset(preset);
            warningActive = false;
            warningRemaining = 0f;
            if (!cfg.LightningEnabled) skyFlash = 0f;
            RefreshButtonLabel();
            ch = true;
            Show("preset: " + WutheringWindsConfig.PresetNames[cfg.Preset]);
        }

        if (layoutPresetOpen)
        {
            if (ch) { cfg.Clamp(); MarkDirty(); }
            ModWindow.DragBar();
            return;
        }

        ch |= Ui.Range("Intensity", ref cfg.Intensity, 0f, 200f, 5f, cfg.Intensity.ToString("0", IC) + "%");

        // Live flight telemetry readout
        if (InFlight && cfg.Enabled)
        {
            Vector3 wind = lastSample.BaseWind;
            int from = Mathf.RoundToInt(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg + 360f) % 360;
            string direction = wind.sqrMagnitude > 0.25f ? from.ToString("000", IC) + "°" : "---";
            string state = ftEmpTimer > 0f ? "EMP " + ftEmpTimer.ToString("0.0", IC) + "s"
                : viewAbove > 0.7f ? "CLEAR ABOVE"
                : cfg.LightningEnabled ? "CHARGE " + Mathf.RoundToInt(lastSample.ElectricHazard * 100f) + "%"
                : cfg.RainEnabled && rainCoverage > 0.05f ? "RAIN" : "DRY";
            Ui.Label(string.Format(IC, "WIND  {0} / {1:0} KT     VERT  {2:+0.0;-0.0;0.0} m/s",
                direction, wind.magnitude * StormFieldSolver.MpsToKnots, lastSample.TotalWind.y), Ui.SelectedText);
            Ui.Label(string.Format(IC, "CLOUD  {0:0}%     {1}", lastSample.CloudImmersion * 100f, state));
        }

        // Sections scroll when the window would be taller than the screen; the footer stays visible.
        win.BeginBody();

        // Section 1: Wind & Turbulence
        bool pages = ModUi2.Drawing && !Ui.VrMode;
        if (pages) Ui.Tabs(ref desktopPage, DesktopPages);

        if (pages ? desktopPage == 0 : Ui.Fold(ref foldWind, "Wind & Turbulence"))
        {
            ch |= Ui.Range("Wind spd", ref cfg.WindSpeedKts, 0f, 100f, 1f, cfg.WindSpeedKts.ToString("0", IC) + " kt");
            ch |= Ui.Range("Heading", ref cfg.WindHeadingDeg, 0f, 355f, 5f, cfg.WindHeadingDeg.ToString("000", IC) + " deg");
            ch |= Ui.Toggle(ref cfg.AutoShiftWind, "Slowly shift wind heading");
            ch |= Ui.Range("Turbulence", ref cfg.TurbulenceStrength, 0f, 200f, 5f, cfg.TurbulenceStrength.ToString("0", IC) + "%");
            ch |= Ui.Range("Drafts", ref cfg.VerticalDrafts, 0f, 200f, 5f, cfg.VerticalDrafts.ToString("0", IC) + "%");
            ch |= Ui.Range("Buffet", ref cfg.BuffetTorque, 0f, 200f, 5f, cfg.BuffetTorque.ToString("0", IC) + "%");
            ch |= Ui.Range("Cloud mult", ref cfg.CloudTurbulenceMult, 1f, 4f, 0.1f, cfg.CloudTurbulenceMult.ToString("0.0", IC) + "x");
            ch |= Ui.Toggle(ref cfg.AffectAi, "Affect AI aircraft (wind & lightning)");
        }

        // Section 2: 3D Storm Clouds & Rain
        if (pages ? desktopPage == 1 : Ui.Fold(ref foldClouds, "3D Clouds & Rain"))
        {
            ch |= Ui.Choice("Clouds", ref cfg.CloudQuality, WutheringWindsConfig.CloudModes);
            if (cfg.CloudQuality > 0 && !weather.Supported) Ui.Label("GPU unavailable · using Classic");
            else if (cfg.CloudQuality == WutheringWindsConfig.Ultra)
            {
                if (!weather.UltraSupported || (bridge.IsXrActive && !weather.CanCompute)) Ui.Label("Ultra unavailable · using GPU High");
                else
                {
                    if (bridge.IsXrActive) Ui.Label("VR Ultra · stereo clouds and shared sunlight");
                    if (!cfg.Clouds3DEnabled && (!cfg.CloudDeckEnabled || cfg.CloudDeckDensity <= 0.5f))
                        Ui.Label("Enable 3D clouds or the cloud deck for sunlight effects.");
                    ch |= Ui.Toggle(ref cfg.ScaleClouds, "Scale clouds with upscaler");
                    ch |= Ui.Toggle(ref cfg.MultiScatter, "Multiple cloud scattering");
                    ch |= Ui.Toggle(ref cfg.Rainbows, "Rainbows in sunlit showers");
                    if (!bridge.IsXrActive)
                    {
                        if (!weather.MistLightingAvailable)
                            Ui.Label("Mist lights require an active SPGraphics pack.");
                        else
                        {
                            ch |= Ui.Toggle(ref cfg.LightMist, "SPGraphics lights in rain and mist");
                            if (cfg.LightMist)
                            {
                                if (weather.MistShadowsAvailable)
                                    ch |= Ui.Toggle(ref cfg.MistShadows, "Shadows in mist (requires active DXR)");
                                else Ui.Label("Mist shadows require SPGraphics 1.2 and active DXR.");
                                if (weather.MistLights > 0) Ui.Label("Lights in mist / " + weather.MistLights);
                            }
                        }
                    }
                    ch |= Ui.Toggle(ref cfg.RegionalWeather, "WorldWonders skies (experimental)");
                    ch |= Ui.Range("Aerial perspective", ref cfg.Aerial, 0f, 150f, 5f, cfg.Aerial.ToString("0", IC) + "%");
                    ch |= Ui.Toggle(ref cfg.AsyncClouds, "Async cloud lighting (DX12)");
                    if (cfg.AsyncClouds) Ui.Label(weather.AsyncActive ? "Async compute active" :
                        weather.AsyncAvailable ? "Async compute idle" : bridge.IsXrActive ? "Serial compute" : "Raster lighting active");
                    ch |= Ui.Range("Cloud shadows", ref cfg.CloudShadowStrength, 0f, 100f, 5f, cfg.CloudShadowStrength.ToString("0", IC) + "%");
                    ch |= Ui.Range("Sun shafts", ref cfg.SunShaftStrength, 0f, 100f, 5f, cfg.SunShaftStrength.ToString("0", IC) + "%");
                }
            }
            ch |= Ui.Toggle(ref cfg.Clouds3DEnabled, "3D fly-through storm clouds");
            ch |= Ui.Toggle(ref cfg.DistantClouds, "Distant clouds (LOD)");
            if (cfg.DistantClouds && cfg.CloudQuality > 0)
                ch |= Ui.Range("Cloud range", ref cfg.CloudRangeKm, 16f, 40f, 2f, cfg.CloudRangeKm.ToString("0", IC) + " km");
            ch |= Ui.Toggle(ref cfg.StormTower, "Giant thunderstorms");
            if (cfg.StormTower)
            {
                float groups = cfg.TowerCount;
                if (Ui.Range("Storms", ref groups, 1f, StormCellField.MaxTowers, 1f, cfg.TowerCount.ToString(IC)))
                {
                    cfg.TowerCount = Mathf.RoundToInt(groups);
                    ch = true;
                }
            }
            float cellsF = cfg.CloudCellCount;
            if (Ui.Range("Cells", ref cellsF, 4f, 24f, 1f, Mathf.RoundToInt(cellsF).ToString(IC)))
            {
                cfg.CloudCellCount = Mathf.RoundToInt(cellsF);
                ch = true;
            }
            ch |= Ui.Range("Base alt", ref cfg.CloudBaseAltM, 150f, 4000f, 50f, cfg.CloudBaseAltM.ToString("0", IC) + " m");
            ch |= Ui.Range("Top alt", ref cfg.CloudTopAltM, Mathf.Max(600f, cfg.CloudBaseAltM + 400f), 10000f, 100f, cfg.CloudTopAltM.ToString("0", IC) + " m");
            ch |= Ui.Range("Cell rad", ref cfg.CloudRadiusM, 350f, 2200f, 50f, cfg.CloudRadiusM.ToString("0", IC) + " m");
            ch |= Ui.Toggle(ref cfg.CloudDeckEnabled, "High-altitude cloud deck");
            if (cfg.CloudDeckEnabled)
            {
                ch |= Ui.Range("Deck base", ref cfg.CloudDeckBaseAltM, 2000f, 18000f, 200f, (cfg.CloudDeckBaseAltM * 0.001f).ToString("0.0", IC) + " km");
                ch |= Ui.Range("Deck top", ref cfg.CloudDeckTopAltM, Mathf.Max(2600f, cfg.CloudDeckBaseAltM + 600f), 20000f, 200f, (cfg.CloudDeckTopAltM * 0.001f).ToString("0.0", IC) + " km");
                ch |= Ui.Range("Deck dens", ref cfg.CloudDeckDensity, 0f, 150f, 5f, cfg.CloudDeckDensity.ToString("0", IC) + "%");
            }
            ch |= Ui.Toggle(ref cfg.DarkCloudInteriors, "Dark storm interiors");
            ch |= Ui.Range("Cloud mist", ref cfg.CloudWhiteout, 0f, 100f, 5f, cfg.CloudWhiteout.ToString("0", IC) + "%");
            ch |= Ui.Toggle(ref cfg.SkyStormOverride, "Overcast storm sky & fog");
            ch |= Ui.Range("Sea fog (GPU)", ref cfg.SeaFog, 0f, 100f, 5f, cfg.SeaFog.ToString("0", IC) + "%");
            ch |= Ui.Range("Storm fog", ref cfg.StormFogBoost, 0f, 250f, 5f, cfg.StormFogBoost.ToString("0", IC) + "%");
            ch |= Ui.Toggle(ref cfg.RainEnabled, "3D rain streaks");
            ch |= Ui.Toggle(ref cfg.LocalShowers, "Limit rain to 3D cloud cells");
            ch |= Ui.Range("Rain dens", ref cfg.RainIntensity, 0f, 200f, 5f, cfg.RainIntensity.ToString("0", IC) + "%");
            if (!Ui.VrMode) ch |= Ui.Toggle(ref cfg.CanopyRain, "Cockpit canopy rain");
            if (!Ui.VrMode) ch |= Ui.Toggle(ref cfg.RefractDrops, "Refractive droplets & trails");
        }

        // Section 3: Lightning (Skies Unknown)
        if (pages ? desktopPage == 2 : Ui.Fold(ref foldLightning, "Lightning Strikes"))
        {
            ch |= Ui.Toggle(ref cfg.LightningEnabled, "Lightning bolts & thunder");
            ch |= Ui.Range("Sky rate", ref cfg.AmbientStrikeRate, 0f, 300f, 10f, cfg.AmbientStrikeRate.ToString("0", IC) + "%");
            ch |= Ui.Toggle(ref cfg.PlayerStrikeEnabled, "Direct aircraft strikes");
            ch |= Ui.Range("Hit risk", ref cfg.PlayerStrikeRisk, 0f, 300f, 10f, cfg.PlayerStrikeRisk.ToString("0", IC) + "%");
            ch |= Ui.Toggle(ref cfg.ShowChargeWarning, "Before hit: STATIC CHARGE");
            ch |= Ui.Toggle(ref cfg.ShowStrikeWarning, "After hit: LIGHTNING STRIKE");
            ch |= Ui.Range("Lead time", ref cfg.StrikeWarningSec, 0f, 3f, 0.1f, cfg.StrikeWarningSec.ToString("0.0", IC) + " s");
            ch |= Ui.Range("Jolt", ref cfg.StrikeJoltStrength, 0f, 200f, 5f, cfg.StrikeJoltStrength.ToString("0", IC) + "%");
            ch |= Ui.Toggle(ref cfg.StrikeHudGlitch, "HUD & screen static glitch");
            ch |= Ui.Toggle(ref cfg.StrikeTargetGlitch, "Glitch stock targets & reticles");
            ch |= Ui.Toggle(ref cfg.StrikeGaugeGlitch, "Glitch stock flight readouts");
            ch |= Ui.Range("Lock loss", ref cfg.StrikeLockSeconds, 0f, 3f, 0.25f,
                cfg.StrikeLockSeconds > 0f ? cfg.StrikeLockSeconds.ToString("0.##", IC) + " s" : "Off");
            ch |= Ui.Toggle(ref cfg.InstrumentOutage, "Lose 1-2 HUD instruments on hit");
            ch |= Ui.Toggle(ref cfg.StrikeLabelDropout, "Lose 3-4 FT labels on hit");
            ch |= Ui.Toggle(ref cfg.StrikeFtEmp, "Funky Trees readonly EMP noise");
            if (cfg.StrikeFtEmp)
            {
                ch |= Ui.Range("EMP min", ref cfg.StrikeEmpMinSec, 1f, 10f, 0.5f, cfg.StrikeEmpMinSec.ToString("0.0", IC) + " s");
                ch |= Ui.Range("EMP max", ref cfg.StrikeEmpMaxSec, cfg.StrikeEmpMinSec, 12f, 0.5f, cfg.StrikeEmpMaxSec.ToString("0.0", IC) + " s");
                ch |= Ui.Range("FT noise", ref cfg.StrikeFtNoise, 0f, 200f, 5f, cfg.StrikeFtNoise.ToString("0", IC) + "%");
            }
            ch |= Ui.Toggle(ref cfg.StrikeControlUpset, "Brief flight control upset");
            ch |= Ui.Toggle(ref cfg.StrikeEngineSurge, "Engine thrust surge / dip");
            ch |= Ui.Toggle(ref cfg.StrikePartDamage, "Airframe electrical damage");
            if (cfg.StrikePartDamage)
                ch |= Ui.Range("Hit dmg", ref cfg.StrikeDamagePct, 5f, 80f, 1f, cfg.StrikeDamagePct.ToString("0", IC) + "%");
            ch |= Ui.Range("Cooldown", ref cfg.StrikeCooldownSec, 5f, 60f, 1f, cfg.StrikeCooldownSec.ToString("0", IC) + " s");

            Ui.Space(2);
            if (Ui.Button("Trigger Lightning Strike Now"))
                TriggerManualStrikeNow();
        }

        // Section 4: Audio & Camera Shake
        if (pages ? desktopPage == 3 : Ui.Fold(ref foldAudio, Ui.VrMode ? "Audio" : "Audio & Camera Shake"))
        {
            ch |= Ui.Toggle(ref cfg.AudioEnabled, "Procedural storm audio");
            ch |= Ui.Range("Master", ref cfg.MasterVolume, 0f, 100f, 5f, cfg.MasterVolume.ToString("0", IC) + "%");
            ch |= Ui.Range("Thunder", ref cfg.ThunderVolume, 0f, 100f, 5f, cfg.ThunderVolume.ToString("0", IC) + "%");
            ch |= Ui.Range("Rain/Wind", ref cfg.RainWindVolume, 0f, 100f, 5f, cfg.RainWindVolume.ToString("0", IC) + "%");
            if (!Ui.VrMode) ch |= Ui.Range("Cam shake", ref cfg.CameraShake, 0f, 200f, 5f, cfg.CameraShake.ToString("0", IC) + "%");
        }

        // Section 5: Advanced
        if (pages ? desktopPage == 4 : Ui.Fold(ref foldAdvanced, "Advanced"))
        {
            if (!Ui.VrMode) ch |= Ui.ScaleRow(ref cfg.UiScale);
            if (!ModUi2.Drawing) ch |= Ui.Toggle(ref cfg.ShowButton, Ui.VrMode ? "Show WW in the tablet mod list" : "Show screen button (" + Keys.Label(cfg.KeyButton) + ")");
            Ui.BeginRow();
            if (!Ui.VrMode && !ModUi2.Drawing && Ui.Button("Reset button pos"))
            {
                btn.ResetPosition();
                cfg.ButtonPos = btn.Pos;
                win.Unplace();
                ch = true;
            }
            if (Ui.Button("Dump info")) DumpDiagnostics();
            Ui.EndRow();
            Ui.Label((ModUi2.Drawing ? "" : "Button key: " + Keys.Label(cfg.KeyButton) + " | ") + "Menu: " + Keys.Label(cfg.KeyMenu));
            Ui.Label("Toggle: " + Keys.Label(cfg.KeyToggle) + " | Strike: " + Keys.Label(cfg.KeyStrikeNow));
            if (bridge.MissingSummary != "none")
                Ui.Label("Missing SP hooks: " + bridge.MissingSummary);
        }

        win.EndBody();

        // Footer
        int foot = Ui.Footer(true, true);
        if (foot == Ui.FooterDefaults)
        {
            // Restore weather settings only; keep the screen button, UI size and hotkeys (same rule as FlightHUD).
            WutheringWindsConfig prev = cfg;
            cfg = WutheringWindsConfig.CreateDefault();
            cfg.ShowButton = prev.ShowButton;
            cfg.ButtonPos = prev.ButtonPos;
            cfg.UiScale = prev.UiScale;
            cfg.KeyButton = prev.KeyButton;
            cfg.KeyMenu = prev.KeyMenu;
            cfg.KeyToggle = prev.KeyToggle;
            cfg.KeyStrikeNow = prev.KeyStrikeNow;
            RefreshButtonLabel();
            SaveConfig();
            Show("reset to defaults (Yinshi)");
        }
        else if (foot == Ui.FooterReload)
        {
            LoadConfig();
            RefreshButtonLabel();
            Show("config reloaded");
        }
        else if (foot == Ui.FooterClose)
        {
            win.Close();
        }

        if (ch)
        {
            cfg.Clamp();
            MarkDirty();
        }

        int sig = (foldWind ? 1 : 0) | (foldClouds ? 2 : 0) | (foldLightning ? 4 : 0)
                | (foldAudio ? 8 : 0) | (foldAdvanced ? 16 : 0) | (cfg.StrikePartDamage ? 32 : 0)
                | (cfg.StrikeFtEmp ? 64 : 0) | (cfg.CloudDeckEnabled ? 128 : 0);
        if (sig != foldSig)
        {
            foldSig = sig;
            shrinkMenu = true;
        }

        ModWindow.DragBar();
    }

    // ------------------------------------------------------------------ Config & Diagnostics

    void MarkDirty()
    {
        saveAt = Time.realtimeSinceStartup + 0.5f;
    }

    void LoadConfig()
    {
        try
        {
            if (!File.Exists(cfgPath)) return;
            string text = File.ReadAllText(cfgPath, Encoding.UTF8);
            cfg = WutheringWindsConfig.Parse(text);
            if (watcher != null) watcher.Mark();
        }
        catch (Exception e) { Show("load cfg error: " + e.Message); }
    }

    void SaveConfig()
    {
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(cfgPath, cfg.Serialize(Version), new UTF8Encoding(false));
            if (watcher != null) watcher.Mark();
        }
        catch (Exception e) { Show("save cfg error: " + e.Message); }
    }

    void DumpDiagnostics()
    {
        try
        {
            string dumpPath = Path.Combine(dir, "wutheringwinds_dump.txt");
            var sb = new StringBuilder(1024);
            sb.AppendLine("WutheringWinds " + Version + " diagnostic dump");
            sb.AppendLine("SPGraphics lights in mist: " + weather.MistLights);
            sb.AppendLine("Cloud setting: " + WutheringWindsConfig.CloudModes[cfg.CloudQuality] +
                ", volume: " + weather.VolumeSize + ", projected sunlight: " + weather.SunlightActive);
            sb.AppendLine("Async cloud lighting: " + weather.AsyncActive + ", available: " + weather.AsyncAvailable +
                ", compute submissions: " + weather.ProjectionCount);
            sb.AppendLine("Time UTC: " + DateTime.UtcNow.ToString("o", IC));
            sb.AppendLine("InFlight: " + InFlight + ", InDesigner: " + GameUi.InDesigner + ", Preset: " + WutheringWindsConfig.PresetNames[cfg.Preset] + ", Enabled: " + cfg.Enabled);
            sb.AppendLine("Missing SP hooks: " + bridge.MissingSummary);
            sb.AppendLine("FlightHUD linked: " + bridge.FlightHudLinked + " (WXR: " + bridge.FlightHudWeatherLinked + "), FT EMP hooked craft: " + ftEmp.HookedAircraftCount + ", wrapped vars: " + ftEmp.WrappedVariableCount);
            sb.AppendLine("AceCamera motion sampled recently: " + (motionSampleFrame >= 0 && Time.frameCount - motionSampleFrame <= 2));
            sb.AppendLine("GPU available: " + weather.Supported + ", clouds: " + weather.CloudsActive + ", stereoSPI: " + weather.StereoActive + ", glass: " + weather.GlassActive);
            sb.AppendLine("VR HMD active: " + GameUi.HmdActive + ", XR camera active: " + bridge.IsXrActive);
            if (GameUi.HmdActive) sb.AppendLine(VrTabletShared.Describe());
            sb.AppendLine("Deck displacement (m): " + cellField.DeckTravel + ", rain coverage: " + rainCoverage.ToString("0.00", IC));
            sb.AppendLine("ModUi missing: " + GameUi.Missing);
            sb.AppendLine("AudioReady: " + audioReady + ", MixerOutside: " + (bridge.MixerOutside != null) + ", MixerInside: " + (bridge.MixerInside != null));
            sb.AppendLine("Stock weather override: " + cfg.ControlWeather + ", masked TOD renderers: " + bridge.CloudMask.Count);
            sb.AppendLine("Cells active: " + cellField.Cells.Length + ", Player strikes: " + directStrikeCount + ", AI strikes: " + aiStrikeCount);
            sb.AppendLine("Last sample -> Wind: " + lastSample.TotalWind + " (" + (lastSample.TotalWind.magnitude * StormFieldSolver.MpsToKnots).ToString("0.0", IC) + " kt)");
            sb.AppendLine("  Gust: " + lastSample.GustWind + ", Draft: " + lastSample.ConvectiveDraft);
            sb.AppendLine("  CloudImmersion: " + lastSample.CloudImmersion.ToString("0.00", IC) + ", Charge: " + lastSample.ElectricHazard.ToString("0.00", IC));
            sb.AppendLine("  NearestCellIdx: " + lastSample.NearestCellIndex + ", Dist: " + lastSample.NearestCellDist.ToString("0.0", IC) + " m");
            sb.AppendLine("OriginOffset: " + lastOriginOffset);
            File.WriteAllText(dumpPath, sb.ToString(), new UTF8Encoding(false));
            Show("dump saved to wutheringwinds_dump.txt");
        }
        catch (Exception e) { Show("dump failed: " + e.Message); }
    }

    void Show(string msg) { toast.Show(msg, 4f); }
}

// Separate OnGUI component at GUI.depth = 15 so storm overlays render BELOW FlightHUD (depth 10)
// and BELOW WutheringWinds & other mod menus (depth -10).
internal class WutheringWindsOverlay : MonoBehaviour
{
    public WutheringWinds Owner;

    void OnGUI()
    {
        if (Owner == null) return;
        GUI.depth = 15;
        Owner.DrawFlightOverlays();
    }
}
