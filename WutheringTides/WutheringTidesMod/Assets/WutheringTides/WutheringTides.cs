// WutheringTides.cs - High-performance 3D GPU ocean & Gerstner wave surface mod for SimplePlanes 1.
// Integrates cleanly with WutheringWinds (official TrySampleSeaWeather contract + 1.5 fallback),
// ViewDistance (automatic farClipPlane horizon match), TOD_Sky lighting, and optional near-surface buoyancy.
//
// Performance architecture:
//   - Disables vanilla TasharenWater Renderer(s) to eliminate its costly 1024x1024 planar reflection pass.
//   - Renders the entire ocean to the horizon in 1 single draw call with a static concentric GPU mesh.
//   - Double-precision local phase tracking eliminates FloatingOrigin jitter at arbitrary world distances.
//   - Near-surface wave buoyancy early-outs in O(1) above sea level (0 CPU cost during flight).
//
// UI / cfg:
//   Shared ModUi.cs (Kit 1.10, internal SgModUi, Flat OnGUI + VR WorldSpace uGUI). Left-bar slot 8 (0 VD, 1 HUD, 6 AceCamera, 7 WW, 8 WT).
//   Settings: %USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\WutheringTides\wutheringtides.cfg (live reload 1 s).
//   All UI text, cfg comments, and logs are English only. C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using SgModUi;

[DefaultExecutionOrder(350)]
public class WutheringTides : MonoBehaviour
{
    public const string Version = "1.1";
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    static WutheringTides instance;

    // ---------------- Config & persistence ----------------
    WutheringTidesConfig cfg = WutheringTidesConfig.CreateDefault();
    string dir, cfgPath;
    CfgWatcher watcher;
    float saveAt = -1f;

    // ---------------- Core subsystems ----------------
    readonly SpOceanBridge bridge = new SpOceanBridge();
    readonly WaveFieldSolver solver = new WaveFieldSolver();
    readonly OceanRenderer ocean = new OceanRenderer();

    // ---------------- Runtime state ----------------
    bool levelEventsSubbed;
    bool wasInFlight;
    bool hasSeaLevel;
    float lastSeaLevelAbs;
    Vector3 lastOriginOffset;
    float simTime;
    Camera activeMainCam;
    OceanEnvironment cachedEnv = OceanEnvironment.CreateDefaultDaylight();
    SeaWeatherInput lastWeather;
    int lastBuoyancyParts;
    int lastActiveShips;
    int lastPreCullFrame = -1;

    static bool InFlight { get { return GameUi.InLevel && !GameUi.InDesigner; } }

    // ---------------- UI (SgModUi Kit 1.7, Slot 8) ----------------
    readonly ModWindow win = new ModWindow(0x57544944, "WutheringTides " + Version) { Width = 350f };
    readonly ScreenButton btn = new ScreenButton(8, "WutheringTides"); // 0 VD, 1 HUD, 6 AceCamera, 7 WW, 8 WT
    readonly Toast toast = new Toast("WutheringTides", 8);
    readonly NguiBlocker blocker = new NguiBlocker("WutheringTides", 2);
    Rect menuOpenRect, buttonRect;
    float drawnScale = 1f;
    int foldSig = -1;
    bool shrinkMenu;
    bool foldWaves = true;
    bool foldBuoyancy = false;
    bool foldAdvanced = false;
    string btnLabel = "WT Auto";
    int lastBtnPreset = -1;
    bool lastBtnEnabled;

    // ------------------------------------------------------------------ Public Static Cross-Mod API

    public static bool IsOceanActive
    {
        get
        {
            var o = instance;
            return o != null && o.isActiveAndEnabled && o.cfg.Enabled && InFlight && o.hasSeaLevel && o.ocean.Supported;
        }
    }

    public static float CurrentSeaState
    {
        get
        {
            var o = instance;
            return (o != null && o.cfg.Enabled) ? o.solver.CurrentSeaState : 0f;
        }
    }

    // Returns wave surface height offset (m) relative to SeaLevel at absolute world XZ coordinates.
    public static float SampleWaveHeight(Vector3 absWorldPos)
    {
        var o = instance;
        if (o == null || !o.isActiveAndEnabled || !o.cfg.Enabled || !o.hasSeaLevel) return 0f;
        return o.solver.SampleHeight((double)absWorldPos.x, (double)absWorldPos.z);
    }

    // Samples wave height offset (m, relative to SeaLevel) and unit world normal at absolute world XZ.
    public static bool TrySampleWaveSurface(Vector3 absWorldPos, out float waveHeightM, out Vector3 waveNormal)
    {
        var o = instance;
        if (o == null || !o.isActiveAndEnabled || !o.cfg.Enabled || !o.hasSeaLevel)
        {
            waveHeightM = 0f;
            waveNormal = Vector3.up;
            return false;
        }
        o.solver.SampleSurface((double)absWorldPos.x, (double)absWorldPos.z, out waveHeightM, out waveNormal);
        return true;
    }

    // ------------------------------------------------------------------ Lifecycle

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(this); return; }
        instance = this;
        if (transform.parent == null) DontDestroyOnLoad(gameObject);
    }

    void Start()
    {
        dir = Path.Combine(Application.persistentDataPath, "WutheringTides");
        cfgPath = Path.Combine(dir, "wutheringtides.cfg");
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(cfgPath)) SaveConfig();
        }
        catch (Exception e) { Show("folder error: " + e.Message); }

        watcher = new CfgWatcher(cfgPath);
        LoadConfig();
        if (Cfg.ReadVersion(cfgPath, "WutheringTides") != Version) SaveConfig();

        var carrier = GetComponent<MeshRenderer>();
        ocean.Initialize(carrier != null ? carrier.sharedMaterial : null, transform);
        Debug.Log("[WutheringTides] GPU ocean available: " + ocean.Supported);

        bridge.Resolve();
        SubscribeEvents();
        RefreshButtonLabel();
        Show("loaded (" + WutheringTidesConfig.PresetNames[cfg.Preset] + ", slot 8)");
    }

    void OnEnable()
    {
        Camera.onPreCull += OnCamPreCull;
        SubscribeEvents();
    }

    void OnDisable()
    {
        Camera.onPreCull -= OnCamPreCull;
        UnsubscribeEvents();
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
        UnsubscribeEvents();
        CleanupFlightState(true);
        ocean.Dispose();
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

    void OnLevelExited(object sender, EventArgs e) { CleanupFlightState(true); }
    void OnLevelRestarted(object sender, EventArgs e) { CleanupFlightState(false); }

    void CleanupFlightState(bool leavingLevel)
    {
        bridge.RestoreAllShips(lastSeaLevelAbs - lastOriginOffset.y);
        bridge.RestoreVanillaWater();
        bridge.InvalidateSceneCaches();
        ocean.SetVisible(false);
        activeMainCam = null;
        hasSeaLevel = false;
        lastBuoyancyParts = 0;
        lastActiveShips = 0;
        if (leavingLevel)
        {
            wasInFlight = false;
            simTime = 0f;
            solver.Reset();
        }
    }

    // ------------------------------------------------------------------ Physics & Frame Loop

    void FixedUpdate()
    {
        if (!InFlight || !cfg.Enabled || !ocean.Supported || Time.timeScale <= 0f)
        {
            lastBuoyancyParts = 0;
            lastActiveShips = 0;
            return;
        }
        hasSeaLevel = bridge.TryGetSeaLevel(out lastSeaLevelAbs, out lastOriginOffset);
        if (!hasSeaLevel)
        {
            lastBuoyancyParts = 0;
            lastActiveShips = 0;
            return;
        }
        float flatWaterSceneY = lastSeaLevelAbs - lastOriginOffset.y;

        if (cfg.WaveBuoyancy)
        {
            lastBuoyancyParts = bridge.StepNearSurfaceBuoyancy(
                solver,
                flatWaterSceneY,
                lastOriginOffset,
                cfg.BuoyancyStrength * 0.01f,
                Time.fixedDeltaTime);
        }
        else
        {
            lastBuoyancyParts = 0;
        }

        if (cfg.ShipWaveMotion)
        {
            Vector3 refPos = activeMainCam != null ? activeMainCam.transform.position : Vector3.zero;
            lastActiveShips = bridge.StepStockShipWaveMotion(
                solver,
                flatWaterSceneY,
                lastOriginOffset,
                refPos,
                cfg.ShipMotionStrength * 0.01f,
                Time.fixedDeltaTime);
        }
        else
        {
            if (bridge.ActiveShipCount > 0) bridge.RestoreAllShips(flatWaterSceneY);
            lastActiveShips = 0;
        }
    }

    void Update()
    {
        GameKeyboard.Update();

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

        if (!InFlight)
        {
            if (wasInFlight || ocean.IsVisible || bridge.VanillaWaterSuppressed) CleanupFlightState(true);
            return;
        }

        if (!wasInFlight)
        {
            wasInFlight = true;
            bridge.InvalidateSceneCaches();
        }

        if (!cfg.Enabled || !ocean.Supported)
        {
            if (ocean.IsVisible || bridge.VanillaWaterSuppressed) CleanupFlightState(false);
            return;
        }

        hasSeaLevel = bridge.TryGetSeaLevel(out lastSeaLevelAbs, out lastOriginOffset);
        if (!hasSeaLevel)
        {
            // Custom map with no ocean (SeaLevel == null)
            ocean.SetVisible(false);
            bridge.RestoreVanillaWater();
            return;
        }

        activeMainCam = bridge.GetMainCamera();
        bridge.SuppressVanillaWater(true);
        ocean.SetLayer(bridge.WaterLayer);

        bool paused = Time.timeScale <= 0f;
        float dt = paused ? 0f : Time.deltaTime;
        simTime += dt;

        Vector3 camPos = activeMainCam != null ? activeMainCam.transform.position : Vector3.zero;
        double absX = (double)camPos.x + (double)lastOriginOffset.x;
        double absZ = (double)camPos.z + (double)lastOriginOffset.z;
        Vector3 absSurfacePos = new Vector3((float)absX, lastSeaLevelAbs, (float)absZ);

        lastWeather = bridge.SampleWeather(absSurfacePos, cfg.LinkWutheringWinds, simTime);
        cachedEnv = bridge.SampleEnvironment();
        cachedEnv.UseSpecProbe &= cfg.SkyReflectionProbe;
        solver.Step(absX, absZ, dt, cfg, lastWeather, paused);

        if (activeMainCam != null)
        {
            ocean.SyncForCamera(activeMainCam, lastSeaLevelAbs - lastOriginOffset.y, solver, cachedEnv, cfg);
        }
    }

    void LateUpdate()
    {
        bool showUi = !GameUi.HideModUi;
        if (GameUi.HmdActive)
        {
            blocker.HideAll();
            float s = Ui.Scale(cfg.UiScale);
            if (btn.SyncVr(showUi && cfg.ShowButton, "WT", cfg.Enabled, win.Open, s) == ScreenButton.Clicked)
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
    }

    // Re-syncs right before MainCamera culls so Fly-By camera cuts, AceCamera poses,
    // FloatingOrigin updates, and ViewDistance farClipPlane edits apply with zero frame lag.
    void OnCamPreCull(Camera cam)
    {
        if (cam == null || !InFlight || !cfg.Enabled || !hasSeaLevel || !ocean.Supported) return;
        if (cam != activeMainCam || cam.orthographic || (cam.targetTexture != null && !bridge.IsXrActive)) return;

        float seaLevelAbs;
        Vector3 originOffset;
        if (bridge.TryGetSeaLevel(out seaLevelAbs, out originOffset))
        {
            lastSeaLevelAbs = seaLevelAbs;
            lastOriginOffset = originOffset;
        }

        Vector3 camPos = cam.transform.position;
        double absX = (double)camPos.x + (double)lastOriginOffset.x;
        double absZ = (double)camPos.z + (double)lastOriginOffset.z;

        // Zero-dt phase sync keeps waves locked in world space if camera moved between Update and PreCull
        if (lastPreCullFrame != Time.frameCount)
        {
            lastPreCullFrame = Time.frameCount;
            solver.Step(absX, absZ, 0f, cfg, lastWeather);
        }

        ocean.SyncForCamera(cam, lastSeaLevelAbs - lastOriginOffset.y, solver, cachedEnv, cfg);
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
            Show(cfg.Enabled ? "enabled (" + WutheringTidesConfig.PresetNames[cfg.Preset] + ")" : "disabled (vanilla water)");
        }
    }

    void RefreshButtonLabel()
    {
        if (lastBtnPreset == cfg.Preset && lastBtnEnabled == cfg.Enabled) return;
        lastBtnPreset = cfg.Preset;
        lastBtnEnabled = cfg.Enabled;
        btnLabel = cfg.Enabled ? ("WT " + WutheringTidesConfig.ShortPresetLabels[cfg.Preset]) : "WT off";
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

        if (shrinkMenu && Event.current.type == EventType.Layout)
        {
            win.Rect.height = 10f;
            shrinkMenu = false;
        }

        menuOpenRect = win.Draw(DrawMenuWindow, buttonRect, new Vector2(80f, 120f), w, h);
        GUI.matrix = oldMat;
    }

    static int DrawPresetGrid(int preset)
    {
        for (int first = 0; first < WutheringTidesConfig.PresetNames.Length; first += 3)
        {
            Ui.BeginRow();
            for (int i = first; i < first + 3 && i < WutheringTidesConfig.PresetNames.Length; i++)
            {
                if (Ui.ToggleButton(i == preset, WutheringTidesConfig.PresetNames[i])) preset = i;
            }
            Ui.EndRow();
        }
        return preset;
    }

    void DrawMenuWindow(int id)
    {
        bool ch = false;

        if (Ui.Toggle(ref cfg.Enabled, "Ocean waves active")) { ch = true; RefreshButtonLabel(); }
        if (!ocean.Supported) Ui.Label("GPU ocean shader unavailable on this device");

        int preset = DrawPresetGrid(cfg.Preset);
        if (preset != cfg.Preset)
        {
            cfg.ApplyPreset(preset);
            RefreshButtonLabel();
            ch = true;
            Show("sea preset: " + WutheringTidesConfig.PresetNames[cfg.Preset]);
        }

        ch |= Ui.Choice("Quality", ref cfg.Quality, WutheringTidesConfig.QualityNames);

        if (InFlight && cfg.Enabled && hasSeaLevel)
        {
            string source = cfg.Preset != WutheringTidesConfig.PresetAuto ? "Manual"
                : !lastWeather.FromWutheringWinds ? "Vanilla"
                : lastWeather.UsingOfficialApi ? "WW API" : "WW legacy";
            Ui.Label(string.Format(IC, "SEA STATE {0:0.0}   Hs {1:0.1} m   WIND {2:0} KT",
                solver.CurrentSeaState, solver.SignificantWaveHeight, solver.CurrentWindMps * WaveFieldSolver.MpsToKnots), Ui.SelectedText);
            Ui.Label(string.Format(IC, "SOURCE: {0}   WAVES: {1}   SHIPS: {2}   BUOY: {3}",
                source, solver.ActiveWaveCount, lastActiveShips, lastBuoyancyParts));
            if (lastWeather.FromWutheringWinds)
                Ui.Label(string.Format(IC, "{0}   RAIN {1:0%}   SHADE {2:0%}",
                    lastWeather.UsingOfficialApi ? "WW API" : "WW legacy", lastWeather.RainRate, lastWeather.CloudDarkness));
        }

        // Sections scroll when the window would be taller than the screen; the footer stays visible.
        win.BeginBody();

        if (Ui.Fold(ref foldWaves, "Waves & Appearance"))
        {
            ch |= Ui.Toggle(ref cfg.LinkWutheringWinds, "Link WutheringWinds weather");
            ch |= Ui.Range("Wave hgt", ref cfg.WaveHeightScale, 0f, 200f, 5f, cfg.WaveHeightScale.ToString("0", IC) + "%");
            ch |= Ui.Range("Choppiness", ref cfg.WaveChoppiness, 0f, 150f, 5f, cfg.WaveChoppiness.ToString("0", IC) + "%");
            ch |= Ui.Range("Foam", ref cfg.FoamAmount, 0f, 200f, 5f, cfg.FoamAmount.ToString("0", IC) + "%");
            ch |= Ui.Range("Reflect", ref cfg.ReflectionStrength, 0f, 150f, 5f, cfg.ReflectionStrength.ToString("0", IC) + "%");
            ch |= Ui.Toggle(ref cfg.LightningSeaGlow, "Lightning flash sea reflection");
            ch |= Ui.Toggle(ref cfg.RainRipples, "Rain surface ripples");
            if (cfg.Preset != WutheringTidesConfig.PresetAuto)
            {
                ch |= Ui.Range("Wind spd", ref cfg.ManualWindKts, 0f, 80f, 1f, cfg.ManualWindKts.ToString("0", IC) + " kt");
                ch |= Ui.Range("Wind dir", ref cfg.ManualWindHeadingDeg, 0f, 355f, 5f, cfg.ManualWindHeadingDeg.ToString("000", IC) + " deg");
            }
        }

        if (Ui.Fold(ref foldBuoyancy, "Ships, Buoyancy & Performance"))
        {
            ch |= Ui.Toggle(ref cfg.SkyReflectionProbe, "Sky reflection probe (TOD_Sky)");
            ch |= Ui.Toggle(ref cfg.ShipWaveMotion, "Stock carriers & warships ride waves");
            if (cfg.ShipWaveMotion)
                ch |= Ui.Range("Ship roll", ref cfg.ShipMotionStrength, 0f, 200f, 5f, cfg.ShipMotionStrength.ToString("0", IC) + "%");
            ch |= Ui.Toggle(ref cfg.WaveBuoyancy, "Craft near-surface wave buoyancy");
            if (cfg.WaveBuoyancy)
                ch |= Ui.Range("Buoyancy", ref cfg.BuoyancyStrength, 0f, 200f, 5f, cfg.BuoyancyStrength.ToString("0", IC) + "%");
            Ui.Label("Vanilla planar reflection pass is bypassed while active.");
            Ui.Label("Craft buoyancy runs only near SeaLevel (0 cost in flight).");
        }

        if (Ui.Fold(ref foldAdvanced, "Advanced"))
        {
            if (!Ui.VrMode) ch |= Ui.ScaleRow(ref cfg.UiScale);
            ch |= Ui.Toggle(ref cfg.ShowButton, Ui.VrMode ? "Show WT in the tablet mod list" : "Show screen button (" + Keys.Label(cfg.KeyButton) + ")");
            Ui.BeginRow();
            if (!Ui.VrMode && Ui.Button("Reset button pos"))
            {
                btn.ResetPosition();
                cfg.ButtonPos = btn.Pos;
                win.Unplace();
                ch = true;
            }
            if (Ui.Button("Dump info")) DumpDiagnostics();
            Ui.EndRow();
            Ui.Label("Button: " + Keys.Label(cfg.KeyButton) + " | Menu: " + Keys.Label(cfg.KeyMenu) + " | Toggle: " + Keys.Label(cfg.KeyToggle));
            if (bridge.MissingSummary != "none")
                Ui.Label("Missing SP hooks: " + bridge.MissingSummary);
        }

        win.EndBody();

        int foot = Ui.Footer(true, true);
        if (foot == Ui.FooterDefaults)
        {
            // Restore sea settings only; keep the screen button, UI size and hotkeys (same rule as FlightHUD).
            WutheringTidesConfig prev = cfg;
            cfg = WutheringTidesConfig.CreateDefault();
            cfg.ShowButton = prev.ShowButton;
            cfg.ButtonPos = prev.ButtonPos;
            cfg.UiScale = prev.UiScale;
            cfg.KeyButton = prev.KeyButton;
            cfg.KeyMenu = prev.KeyMenu;
            cfg.KeyToggle = prev.KeyToggle;
            RefreshButtonLabel();
            SaveConfig();
            Show("reset to defaults (Auto)");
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

        int sig = (foldWaves ? 1 : 0) | (foldBuoyancy ? 2 : 0) | (foldAdvanced ? 4 : 0)
                | (cfg.WaveBuoyancy ? 8 : 0) | (cfg.ShipWaveMotion ? 32 : 0) | (cfg.Preset != WutheringTidesConfig.PresetAuto ? 16 : 0);
        if (sig != foldSig)
        {
            foldSig = sig;
            shrinkMenu = true;
        }

        ModWindow.DragBar();
    }

    // ------------------------------------------------------------------ Config & Diagnostics

    void MarkDirty() { saveAt = Time.realtimeSinceStartup + 0.5f; }

    void LoadConfig()
    {
        try
        {
            if (!File.Exists(cfgPath)) return;
            string text = File.ReadAllText(cfgPath, Encoding.UTF8);
            cfg = WutheringTidesConfig.Parse(text);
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
            string dumpPath = Path.Combine(dir, "wutheringtides_dump.txt");
            var sb = new StringBuilder(1024);
            sb.AppendLine("WutheringTides " + Version + " diagnostic dump");
            sb.AppendLine("Time UTC: " + DateTime.UtcNow.ToString("o", IC));
            sb.AppendLine("InFlight: " + InFlight + ", Enabled: " + cfg.Enabled + ", Preset: " + WutheringTidesConfig.PresetNames[cfg.Preset] + ", Quality: " + WutheringTidesConfig.QualityNames[cfg.Quality]);
            sb.AppendLine("VR HMD active: " + GameUi.HmdActive + ", XR camera active: " + bridge.IsXrActive + ", ActiveCam: " + (activeMainCam != null ? activeMainCam.name + " (stereo=" + activeMainCam.stereoEnabled + ")" : "null"));
            if (GameUi.HmdActive) sb.AppendLine(VrTabletShared.Describe());
            sb.AppendLine("GPU Ocean Supported: " + ocean.Supported + ", Visible: " + ocean.IsVisible + ", Layer: " + bridge.WaterLayer);
            sb.AppendLine("Vanilla water suppressed: " + bridge.VanillaWaterSuppressed + " (renderers: " + bridge.SuppressedRendererCount + ")");
            sb.AppendLine("WutheringWinds link -> Official API: " + bridge.WutheringWindsOfficialApi + ", WW 1.5 fallback: " + bridge.WutheringWindsFallbackBound + ", Active source WW: " + lastWeather.FromWutheringWinds);
            sb.AppendLine("SeaLevelAbs: " + lastSeaLevelAbs.ToString("0.00", IC) + ", HasSeaLevel: " + hasSeaLevel + ", OriginOffset: " + lastOriginOffset);
            sb.AppendLine("SeaState: " + solver.CurrentSeaState.ToString("0.00", IC) + ", Hs: " + solver.SignificantWaveHeight.ToString("0.00", IC) + " m, MaxAmp: " + solver.MaxWaveAmplitude.ToString("0.00", IC) + " m");
            sb.AppendLine("Wind: " + solver.CurrentWindMps.ToString("0.0", IC) + " m/s (" + (solver.CurrentWindMps * WaveFieldSolver.MpsToKnots).ToString("0.0", IC) + " kt), Foam: " + solver.CurrentFoamFactor.ToString("0.00", IC));
            sb.AppendLine("StormDark: " + solver.CurrentStormDarkness.ToString("0.00", IC) + ", RainRate: " + solver.CurrentRainRate.ToString("0.00", IC) + ", Flash: " + solver.CurrentLightningFlash.ToString("0.00", IC));
            sb.AppendLine("Buoyancy cached parts: " + bridge.CachedBuoyancyCount + ", active last tick: " + lastBuoyancyParts);
            sb.AppendLine("Stock ships tracked: " + bridge.TrackedShipCount + ", active on waves: " + lastActiveShips);
            sb.AppendLine("Missing SP hooks: " + bridge.MissingSummary);
            File.WriteAllText(dumpPath, sb.ToString(), new UTF8Encoding(false));
            Show("dump saved to wutheringtides_dump.txt");
        }
        catch (Exception e) { Show("dump failed: " + e.Message); }
    }

    void Show(string msg) { toast.Show(msg, 4f); }
}
