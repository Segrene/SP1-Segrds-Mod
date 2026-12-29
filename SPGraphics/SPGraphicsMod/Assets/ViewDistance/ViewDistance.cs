// ViewDistance.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Jundroo.SimplePlanes.ModTools;
using SgModUi;

// Kit 2 releases a registration when its owner is destroyed, even on older hosts.
internal sealed class SPGDesktopLease : MonoBehaviour { }

// Cleanup runs on ordinary frames too. Allocate only after an error, and
// report each failed stage once per owner without hiding the original fault.
internal struct SPGCleanup
{
    HashSet<string> reported;
    public void Failed(string stage, Exception error)
    {
        if (reported == null) reported = new HashSet<string>();
        if (reported.Add(stage)) Debug.LogWarning("[SPGraphics] Cleanup failed in " + stage + ": " + error);
    }
}

// Stock CameraScript resets the world far plane in LateUpdate. Run after it
// and before the weather/ocean passes take their camera snapshots.
[DefaultExecutionOrder(250)]
public class ViewDistance : MonoBehaviour
{
    bool modEnabled = true;
    float percent = 100f;
    bool doCamera = true;
    bool doLayerCull = true;
    bool doFog = true;
    bool doLod = true;
    bool doTerrain = true;
    bool doShadow = false;
    float maxFar = 1000000f;
    float minCamFar = 1000f;
    float minFarFloor = 5000f;
    bool doProximity = true;
    bool islandLod, mirrorLod;
    float maxLoad = 500000f;
    float minUnloadFloor = 3000f;
    bool doWater = true;
    float fogPercent = -1f;
    bool showHud = true;
    bool showButton = true;
    string[] proxExclude = { "Cthulhu", "BrownPearl" };
    KeyCode keyButton = KeyCode.Insert;
    float uiScale = 0f;

    public const string Version = "1.2";
    const float MinPercent = ViewDistanceMath.MinPercent;
    const float MaxPercent = ViewDistanceMath.MaxPercent;

    class Track { public bool has; public float baseV; public float setV; }

    class CamRec
    {
        public Track far = new Track();
        public bool layersHas, sphericalOverride, world;
        public bool todChecked;
        public Component tod;
        public Action domeScale;
        public float[] baseLayers;
        public float[] setLayers;
        public float[] wantLayers;
        public float lastLayerK = -1f;
    }

    class TerrainRec
    {
        public Track tree = new Track();
        public Track billboard = new Track();
        public Track detail = new Track();
        public Track basemap = new Track();
    }

    class ProxRec { public Track sync = new Track(); public Track async = new Track(); public Track unload = new Track(); }

    readonly Dictionary<Camera, CamRec> cams = new Dictionary<Camera, CamRec>();
    readonly Dictionary<UnityEngine.Object, ProxRec> prox = new Dictionary<UnityEngine.Object, ProxRec>();
    readonly Track waterX = new Track();
    readonly Track waterZ = new Track();
    Transform waterTr;

    bool spResolved;
    Type plType, plTerrainType, loaderType, envType, waterType;
    FieldInfo fSyncSq, fAsyncSq, fUnloadSq, fFogMult, fWaterInst;
    MemberInfo loaderInstM, envInstM;
    MethodInfo mUpdateAll;
    Type todType, todSkyType;
    MethodInfo mDomeScale;
    UnityEngine.Object todSky;
    float nextSkyFind;
    readonly Track probeFar = new Track();
    float nextProxPass;
    string spNote = "";
#if !NO_TERRAIN
    readonly Dictionary<Terrain, TerrainRec> terrains = new Dictionary<Terrain, TerrainRec>();
#else
    readonly Dictionary<object, TerrainRec> terrains = new Dictionary<object, TerrainRec>();
#endif
    readonly Track fogStart = new Track();
    readonly Track fogEnd = new Track();
    readonly Track fogDensity = new Track();
    readonly Track lodBias = new Track();
    readonly Track shadowDist = new Track();

    static ViewDistance instance;
    SPGCleanup cleanup;
    // ModTools embeds the package ID in the runtime assembly name.
    internal static readonly bool Separate = typeof(ViewDistance).Assembly.GetName().Name.StartsWith("SPGraphics-", StringComparison.Ordinal);
    internal static readonly string Trial = Separate ? SPGTrial.Parse(Environment.GetCommandLineArgs()) : "";
    bool inactive;
    SPGDesktopLease desktopLease;
    volatile bool assemblyChanged;
    SPGraphics graphics;
    int page = Separate ? 1 : 0, previousGraphicsLayout = -1, previousProviderLayout = -1;
    static readonly string[] pages = { "Range", "Lighting", "Reflections", "Output", "Assets", "Photo" };
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    bool levelEventsSubbed;
    string dir, cfgPath, cfgBaseline;
    bool preserveCfg;
    CfgWatcher watcher;
    float nextCfgCheck, nextCleanup, nextTerrainPass, saveAt = -1f;
    int globalsFrame = -1;

    string percentText = "";

    Camera xrWorld;
    Camera[] camBuf = new Camera[8];
    int lastPreCullFrame = -100;
    PropertyInfo pSkyProbe;
    FieldInfo fSkyProbe;
    Type skyProbeOwner;
    readonly List<Camera> deadCams = new List<Camera>();
    readonly List<UnityEngine.Object> deadProx = new List<UnityEngine.Object>();
#if !NO_TERRAIN
    readonly List<Terrain> deadTerrains = new List<Terrain>();
#endif
    string btnLabel;
    float btnLabelPct = float.NaN;
    float btnLabelFogPct = float.NaN;
    bool btnLabelOn;
    bool btnLabelDoFog;

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(this); return; }
        instance = this;
        if (Separate)
        {
            percent = ViewDistanceMath.OptimalPercent;
            if (Trial.Length != 0) gameObject.AddComponent<SPGTrial>();
            if (Trial == "Stock") { StandDown(); return; }
            if (YieldToDistance()) return;
        }
        if (transform.parent == null) DontDestroyOnLoad(gameObject);
    }

    // This player initializes OpenXR on demand. Choose the render layout before
    // it creates the swapchains, never while a headset is already presenting.
    object xrSettings, previousLayout;
    PropertyInfo xrMode;
    void PrepareStereo()
    {
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 ||
            Application.unityVersion != "2022.3.62f3" || UnityEngine.XR.XRSettings.enabled ||
            Array.IndexOf(Environment.GetCommandLineArgs(), "-spgKeepSinglePass") >= 0) return;
        try
        {
            var t = Type.GetType("UnityEngine.XR.OpenXR.OpenXRSettings, Unity.XR.OpenXR", false);
            if (t == null) return;
            var settings = t.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
            var mode = t.GetProperty("renderMode", BindingFlags.Public | BindingFlags.Instance);
            if (settings == null || mode == null || !mode.CanWrite) return;
            var old = mode.GetValue(settings, null);
            if (old.ToString() != "SinglePassInstanced") return;
            mode.SetValue(settings, Enum.Parse(mode.PropertyType, "MultiPass"), null);
            previousLayout = old;
            xrSettings = settings;
            xrMode = mode;
            Debug.Log("[SPGraphics] DX12 OpenXR mode before session: " + mode.GetValue(settings, null));
        }
        catch (Exception e) { Debug.LogWarning("[SPGraphics] OpenXR layout unavailable: " + e.Message); }
    }

    // AssemblyLoad may run on a loader thread. Defer all reflection and
    // camera/UI work to the main thread and avoid polling assemblies in flight.
    void AssemblyChanged(object sender, AssemblyLoadEventArgs args) { assemblyChanged = true; }

    bool YieldToDistance()
    {
        if (!Separate || !SPGTrial.OtherDistance()) return false;
        Debug.LogWarning("[SPGraphics] Disable ViewDistance and restart. SPGraphics is inactive.");
        StandDown();
        return true;
    }

    void StandDown()
    {
        // A late conflict can arrive after this component has already gained
        // ownership. Let OnDisable release its changes in that case only.
        if (cfgPath != null) enabled = false;
        inactive = true;
        if (desktopLease) Destroy(desktopLease);
        RestoreStereo();
        var host = GetComponent<SPGraphics>();
        if (host) host.StandDown();
        var render = GetComponent<SPGReconstruction>();
        if (render) render.enabled = false;
        enabled = false;
    }

    void Start()
    {
        if (YieldToDistance()) return;
        // SimplePlanes can load the other package between Awake and Start.
        // Resolve ownership before changing the OpenXR layout or any camera.
        PrepareStereo();
        graphics = GetComponent<SPGraphics>();
        var args=Environment.GetCommandLineArgs();
        int initial=Array.IndexOf(args,"-spModUI");
        if(initial>=0 && initial+1<args.Length && args[initial+1]=="SPGraphics")page=1;
        desktopLease = gameObject.AddComponent<SPGDesktopLease>();
        win.Register(desktopLease,"SPGraphics","SPGraphics",Version,id=>{if(this && !inactive)DrawWindow(id);},
            () => this && !inactive ? (modEnabled ? FormatPct(percent)+"%":"Stock range")+"   /   "+(graphics ? graphics.DesktopStatus:"Original") : "Inactive",
            "Toggle Core lighting",()=>{if(this && !inactive && graphics)graphics.ToggleEnhanced();},
            "viewdistance view distance fog atmosphere gi dxr lighting core vanilla enhanced reflections terrain pbr shadows cockpit path tracing photo designer"+
            (GameUi.FindType("SPUpscale")==null?" upscaling upscale dlss sr rr fsr reconstruction":""));
        dir = Path.Combine(Application.persistentDataPath, Separate ? "SPGraphics" : "ViewDistance");
        cfgPath = Path.Combine(dir, Separate ? "spgraphics.cfg" : "viewdistance.cfg");
        if (Trial.Length==0)
        {
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (!File.Exists(cfgPath)) SaveConfig();
            }
            catch (Exception e) { Show("folder error " + e.Message); }
            watcher = new CfgWatcher(cfgPath);
            LoadConfig();
        }
        if (Separate) Debug.Log("[SPGraphics] Range "+FormatPct(percent)+"% trial="+Trial);
        percentText = FormatPct(percent);
        ResolveSP();
        AttachCallbacks();
        Show("loaded, " + Summary());
    }

    void OnEnable()
    {
        if (inactive) { enabled = false; return; }
        if (cfgPath != null && !YieldToDistance()) AttachCallbacks();
    }

    void AttachCallbacks()
    {
        if (Separate)
        {
            AppDomain.CurrentDomain.AssemblyLoad += AssemblyChanged;
            assemblyChanged = true;
        }
        Camera.onPreCull += OnCamPreCull;
        Camera.onPostRender += FinishMirror;
        Application.onBeforeRender += PrepareXrCamera;
        RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        SubscribeEvents();
    }

    void OnDisable()
    {
        if (Separate) AppDomain.CurrentDomain.AssemblyLoad -= AssemblyChanged;
        Camera.onPreCull -= OnCamPreCull;
        Camera.onPostRender -= FinishMirror;
        Application.onBeforeRender -= PrepareXrCamera;
        RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        UnsubscribeEvents();
        if (inactive || cfgPath == null) return;
        RestoreAll(true);
        ReleaseUi();
    }

    void ReleaseUi()
    {
        try { blocker.Destroy(); } catch (Exception e) { cleanup.Failed("UI blocker", e); }
        try { btn.DestroyVr(); } catch (Exception e) { cleanup.Failed("VR button", e); }
        try { win.DestroyVr(); } catch (Exception e) { cleanup.Failed("VR window", e); }
        try { GameKeyboard.Release(); } catch (Exception e) { cleanup.Failed("keyboard", e); }
    }

    void RestoreStereo()
    {
        if (xrSettings != null && !UnityEngine.XR.XRSettings.enabled)
        {
            try
            {
                if (xrMode.GetValue(xrSettings, null).ToString() == "MultiPass")
                    xrMode.SetValue(xrSettings, previousLayout, null);
            }
            catch (Exception e) { Debug.LogWarning("[SPGraphics] OpenXR restore: " + e.Message); }
            xrSettings = previousLayout = null;
            xrMode = null;
        }
    }

    void OnDestroy()
    {
        if (instance != this) return;
        if (desktopLease) Destroy(desktopLease);
        RestoreStereo();
        if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); }
        UnsubscribeEvents();
        if (!inactive) RestoreAll(true);
        ReleaseUi();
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
        RestoreAll(false);
        ResetSceneTracks();
        win.Close();
    }

    void OnLevelRestarted(object sender, EventArgs e)
    {
        RestoreAll(false);
        ResetSceneTracks();
        nextProxPass = 0f;
        nextTerrainPass = 0f;
    }

    void RestoreAll(bool allowProximityUpdate)
    {
        bool was = modEnabled;
        modEnabled = false;
        try
        {
            try { FinishMirror(mirror); } catch (Exception e) { cleanup.Failed("mirror", e); }
            // A rig switched off during an XR transition is absent from Camera.allCameras.
            foreach (var cam in cams.Keys)
            {
                if (!cam) continue;
                try { ApplyCamera(cam); } catch (Exception e) { cleanup.Failed("camera", e); }
            }
            globalsFrame = -1;
            try { ApplyGlobals(); } catch (Exception e) { cleanup.Failed("globals", e); }
#if !NO_TERRAIN
            // Restore tracked objects even while their tiles are inactive.
            foreach (var pair in terrains)
            {
                if (!pair.Key) continue;
                try { ApplyTerrain(pair.Key, pair.Value, 1f); } catch (Exception e) { cleanup.Failed("terrain", e); }
            }
#endif
            try
            {
                if (allowProximityUpdate) ApplyProximity();
                else RestoreProximityRanges();
            }
            catch (Exception e) { cleanup.Failed("proximity", e); }
            try { ScaleWater(1f); } catch (Exception e) { cleanup.Failed("water", e); }
            try { ApplySkyProbe(); } catch (Exception e) { cleanup.Failed("sky", e); }
        }
        finally { modEnabled = was; }
    }

    void RestoreProximityRanges()
    {
        if (plType == null || fSyncSq == null || fAsyncSq == null || fUnloadSq == null) return;
        foreach (var pair in prox)
        {
            var item = pair.Key;
            if (item == null) continue;
            var r = pair.Value;
            try
            {
                RestoreRange(item, fSyncSq, r.sync);
                RestoreRange(item, fAsyncSq, r.async);
                RestoreRange(item, fUnloadSq, r.unload);
            }
            catch (Exception e) { cleanup.Failed("proximity range", e); }
        }
    }

    static void RestoreRange(UnityEngine.Object item, FieldInfo field, Track range)
    {
        if (range.has && !Same(range.setV, range.baseV) && Same((float)field.GetValue(item), range.setV))
            field.SetValue(item, range.baseV);
    }

    void ResetSceneTracks()
    {
        cams.Clear();
        prox.Clear();
#if !NO_TERRAIN
        terrains.Clear();
#endif
        waterTr = null;
        waterX.has = false;
        waterZ.has = false;
        todSky = null;
        probeFar.has = false;
        fogStart.has = false;
        fogEnd.has = false;
        fogDensity.has = false;
    }

    const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static Type FindType(string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t = null;
            try { t = asm.GetType(fullName, false); } catch (Exception) { }
            if (t != null) return t;
        }
        return null;
    }

    static MemberInfo StaticMember(Type t, string name)
    {
        if (t == null) return null;
        var p = t.GetProperty(name, AnyStatic);
        if (p != null) return p;
        return t.GetField(name, AnyStatic);
    }

    static object GetStatic(MemberInfo m)
    {
        try
        {
            var p = m as PropertyInfo;
            if (p != null) return p.GetValue(null, null);
            var f = m as FieldInfo;
            if (f != null) return f.GetValue(null);
        }
        catch (Exception) { }
        return null;
    }

    void ResolveSP()
    {
        if (spResolved) return;
        spResolved = true;
        var sb = new StringBuilder();
        try
        {
            plType = FindType("Assets.Scripts.Proximity.ProximityLoadedObject");
            plTerrainType = FindType("Assets.Scripts.Proximity.ProximityLoadedTerrain");
            loaderType = FindType("Assets.Scripts.Proximity.ProximityLoader");
            if (plType != null)
            {
                fSyncSq = plType.GetField("_synchronousLoadDistanceSquared", AnyInst);
                fAsyncSq = plType.GetField("_asynchronousLoadDistanceSquared", AnyInst);
                fUnloadSq = plType.GetField("_unloadDistanceSquared", AnyInst);
            }
            if (loaderType != null)
            {
                loaderInstM = StaticMember(loaderType, "Instance");
                mUpdateAll = loaderType.GetMethod("UpdateAll", AnyInst, null, Type.EmptyTypes, null);
            }
            if (fSyncSq == null || fAsyncSq == null || fUnloadSq == null) plType = null;
            sb.Append(plType != null ? "proximity ok" : "proximity NOT found");

            envType = FindType("Assets.Game.EnvironmentManager");
            if (envType != null)
            {
                envInstM = StaticMember(envType, "Instance");
                fFogMult = envType.GetField("_fogDensityMultiplier", AnyInst);
            }
            if (envInstM == null || fFogMult == null || fFogMult.FieldType != typeof(float)) envType = null;
            sb.Append(envType != null ? ", fog ok" : ", fog formula NOT found (generic fog)");

            waterType = FindType("TasharenWater");
            if (waterType != null) fWaterInst = waterType.GetField("instance", AnyStatic);
            if (fWaterInst == null) waterType = null;
            sb.Append(waterType != null ? ", water ok" : ", water NOT found");

            todType = FindType("TOD_Camera");
            if (todType != null) mDomeScale = todType.GetMethod("DoDomeScaleToFarClip", AnyInst, null, Type.EmptyTypes, null);
            if (mDomeScale == null) todType = null;
            todSkyType = FindType("TOD_Sky");
            sb.Append(todType != null ? ", sky dome ok" : ", sky dome NOT found");
            sb.Append(todSkyType != null ? ", sky probe ok" : ", sky probe NOT found");
        }
        catch (Exception e) { sb.Append(" resolve error " + e.Message); }
        spNote = sb.ToString();
        Debug.Log("[ViewDistance] " + spNote);
    }

    float Factor { get { return ViewDistanceMath.EffectiveFactor(modEnabled, percent); } }

    Camera mirror;
    RenderTexture mirrorTarget;
    readonly float[] mirrorDistances = new float[32];
    float[] mirrorOriginal;
    float[] mirrorFrameDistances;
    int mirrorFrame = -1;
    bool mirrorSpherical;
    int mirrorPasses;

    void OnCamPreCull(Camera cam)
    {
        lastPreCullFrame = Time.frameCount;
        ApplyCamera(cam, true);
        ApplyGlobals();
        if (!mirrorLod || Factor <= 1f || !cam || cam.enabled || !cam.targetTexture || mirrorOriginal != null) return;
        if (mirror != cam || mirrorTarget != cam.targetTexture)
        {
            if (!cam.name.StartsWith("Mirror Refl Camera id", StringComparison.Ordinal) ||
                !cam.targetTexture.name.StartsWith("__MirrorReflection", StringComparison.Ordinal)) return;
            mirror = cam;
            mirrorTarget = cam.targetTexture;
            mirrorFrame = -1;
        }
        // Keep the water's oblique projection and the horizon dome unchanged.
        // The getter allocates. Share the stock snapshot across this frame's eye passes.
        if (mirrorFrame != Time.frameCount)
        {
            mirrorFrameDistances = cam.layerCullDistances;
            mirrorFrame = Time.frameCount;
            for (int i = 0; i < 32; ++i)
            {
                float v = mirrorFrameDistances[i];
                mirrorDistances[i] = v > 0f ? Mathf.Min(v, 24000f) : 24000f;
            }
        }
        mirrorOriginal = mirrorFrameDistances;
        mirrorSpherical = cam.layerCullSpherical;
        cam.layerCullSpherical = true;
        cam.layerCullDistances = mirrorDistances;
        ++mirrorPasses;
    }

    void FinishMirror(Camera cam)
    {
        if (mirrorOriginal == null || cam != mirror) return;
        if (cam)
        {
            cam.layerCullDistances = mirrorOriginal;
            cam.layerCullSpherical = mirrorSpherical;
        }
        mirrorOriginal = null;
    }

    void OnBeginCameraRendering(ScriptableRenderContext ctx, Camera cam) { lastPreCullFrame = Time.frameCount; ApplyCamera(cam, true); ApplyGlobals(); }

    // XR may snapshot its projection before Camera.onPreCull. Reassert the
    // active world camera only, even when the XR provider supplies a target.
    void PrepareXrCamera()
    {
        if (xrWorld != null && xrWorld.isActiveAndEnabled) ApplyCamera(xrWorld, false);
    }

    void LateUpdate()
    {
        // LevelLoader selects the start in its first LateUpdate. An earlier
        // UpdateAll can request scenery at the temporary origin and leave an
        // unplaced collider there for the aircraft's first physics step.
        float now = Time.realtimeSinceStartup;
        if (now >= nextProxPass)
        {
            nextProxPass = now + 1f;
            try { ApplyProximity(); } catch (Exception) { }
        }

        bool vr = GameUi.HmdActive;
        xrWorld = vr ? GameUi.ActiveMainCamera : null;
        if (mirrorOriginal != null) FinishMirror(mirror);
        bool preCullLive = lastPreCullFrame >= Time.frameCount - 1;
        int count = Camera.allCamerasCount;
        if (camBuf.Length < count) camBuf = new Camera[Mathf.Max(count, camBuf.Length * 2)];
        count = Camera.GetAllCameras(camBuf);
        for (int i = 0; i < count; i++) ApplyCamera(camBuf[i], !preCullLive);
        Array.Clear(camBuf, 0, count);
        ApplyGlobals();
        try { ApplyWater(); } catch (Exception) { }
        try { ApplySkyProbe(); } catch (Exception) { }
        if (vr)
        {
            blocker.HideAll();
            bool showUi = !GameUi.HideModUi;
            float s = UiScale();
            if (btn.SyncVr(showUi && showButton, "SPG", modEnabled, win.Open, s) == ScreenButton.Clicked) ToggleWindow();
            win.SyncVr(DrawWindow, showUi, s, btn.Slot);
            if (showHud) toast.SyncVr();
            return;
        }
        btn.DestroyVr();
        win.DestroyVr();
        blocker.Set(0, drawnWin.width > 0f, drawnWin, drawnScale);
        blocker.Set(1, drawnBtn.width > 0f, drawnBtn, drawnScale);
    }

    static bool Same(float a, float b)
    {
        return ViewDistanceMath.Same(a, b);
    }

    static float Want(Track t, float current, float factor, float max)
    {
        if (!t.has || !Same(current, t.setV)) { t.baseV = current; t.has = true; }
        float v = t.baseV * factor;
        if (max > 0f && v > max) v = Mathf.Max(max, Mathf.Min(t.baseV, v));
        return v;
    }

    void ApplyCamera(Camera cam) { ApplyCamera(cam, true); }

    void ApplyCamera(Camera cam, bool layers)
    {
        if (cam == null || cam.orthographic) return;
        CamRec r;
        if (!cams.TryGetValue(cam, out r)) { r = new CamRec(); cams[cam] = r; }

        {
            float cur0 = cam.farClipPlane;
            if (!r.far.has || !Same(cur0, r.far.setV)) { r.far.baseV = cur0; r.far.has = true; r.far.setV = cur0; }
        }
        bool world = (cam.targetTexture == null || cam == xrWorld) && r.far.baseV >= minCamFar;
        r.world = world;
        float k = world ? Factor : 1f;

        {
            float cur = cam.farClipPlane;
            float want = world
                ? ViewDistanceMath.ComputeCameraFarClip(r.far.baseV, cam.nearClipPlane, Factor, modEnabled, doCamera, maxFar, minFarFloor)
                : r.far.baseV;
            if (want <= cam.nearClipPlane) want = cur;
            if (!Same(cur, want)) cam.farClipPlane = want;
            r.far.setV = cam.farClipPlane;

            if (todType != null && mDomeScale != null)
            {
                if (!r.todChecked)
                {
                    r.todChecked = true;
                    r.tod = cam.GetComponent(todType);
                    if (r.tod != null) r.domeScale = (Action)Delegate.CreateDelegate(typeof(Action), r.tod, mDomeScale, false);
                }
                if (r.tod != null)
                {
                    try { if (r.domeScale != null) r.domeScale(); else mDomeScale.Invoke(r.tod, null); }
                    catch (Exception) { }
                }
            }
        }

        if (layers && (doLayerCull || r.layersHas))
        {
            float kk = doLayerCull ? k : 1f;
            if (kk == 1f && r.lastLayerK == 1f && r.layersHas) return;
            float[] cur = cam.layerCullDistances;
            if (cur == null || cur.Length != 32) return;
            if (!r.layersHas)
            {
                r.baseLayers = cur;
                r.layersHas = true;
            }
            else
            {
                // Stock or another mod may change a single layer. Never re-scale
                // the already multiplied distances on the untouched layers.
                for (int i = 0; i < 32; i++)
                    if (!Same(cur[i], r.setLayers[i])) r.baseLayers[i] = cur[i];
            }
            if (r.wantLayers == null) r.wantLayers = new float[32];
            else Array.Clear(r.wantLayers, 0, 32);
            var want = r.wantLayers;
            bool any = false;
            for (int i = 0; i < 32; i++)
            {
                float b = r.baseLayers[i];
                if (b > 0f) { want[i] = Mathf.Min(b * kk, Mathf.Max(maxFar, b)); any = true; }
            }
            // A planar layer limit depends on gaze direction. Only override
            // custom ranges on the extended XR world camera, never the cockpit.
            bool spherical = cam == xrWorld && kk > 1f && any;
            if (spherical && !cam.layerCullSpherical)
            {
                cam.layerCullSpherical = true;
                r.sphericalOverride = true;
            }
            else if (!spherical && r.sphericalOverride)
            {
                cam.layerCullSpherical = false;
                r.sphericalOverride = false;
            }
            bool set = any && !SameArr(cur, want);
            if (set) cam.layerCullDistances = want;
            if (r.setLayers == null) r.setLayers = new float[32];
            Array.Copy(set ? want : cur, r.setLayers, 32);
            r.lastLayerK = kk;
        }
    }

    static bool SameArr(float[] a, float[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (!Same(a[i], b[i])) return false;
        return true;
    }

    void ApplyGlobals()
    {
        if (globalsFrame == Time.frameCount) return;
        globalsFrame = Time.frameCount;
        float k = Factor;

        if (!modEnabled)
        {
            // Relinquish only the values we still own. A second disabled
            // frame must not overwrite the map or another weather provider.
            if (fogStart.has && Same(fogStart.setV, RenderSettings.fogStartDistance)) RenderSettings.fogStartDistance = fogStart.baseV;
            if (fogEnd.has && Same(fogEnd.setV, RenderSettings.fogEndDistance)) RenderSettings.fogEndDistance = fogEnd.baseV;
            if (fogDensity.has && Same(fogDensity.setV, RenderSettings.fogDensity)) RenderSettings.fogDensity = fogDensity.baseV;
            fogStart.has = fogEnd.has = fogDensity.has = false;
        }
        else if (doFog || fogEnd.has || envType != null)
        {
            float mult = ViewDistanceMath.EffectiveFogDensityMultiplier(modEnabled, doFog, percent, fogPercent);
            float distScale = ViewDistanceMath.EffectiveFogDistanceScale(modEnabled, doFog, percent, fogPercent);
            float s = Want(fogStart, RenderSettings.fogStartDistance, distScale, 0f);
            float e = Want(fogEnd, RenderSettings.fogEndDistance, distScale, 0f);
            Want(fogDensity, RenderSettings.fogDensity, 1f, 0f);
            float d = fogDensity.baseV * mult;
            float spD = SpFogDensity();
            if (spD > 0f) { fogDensity.baseV = spD; d = spD * mult; }
            if (!Same(RenderSettings.fogStartDistance, s)) RenderSettings.fogStartDistance = s;
            if (!Same(RenderSettings.fogEndDistance, e)) RenderSettings.fogEndDistance = e;
            if (!Same(RenderSettings.fogDensity, d)) RenderSettings.fogDensity = d;
            fogStart.setV = RenderSettings.fogStartDistance;
            fogEnd.setV = RenderSettings.fogEndDistance;
            fogDensity.setV = RenderSettings.fogDensity;
        }

        if (doLod || lodBias.has)
        {
            float kk = doLod ? k : 1f;
            float v = Want(lodBias, QualitySettings.lodBias, kk, 0f);
            if (!Same(QualitySettings.lodBias, v)) QualitySettings.lodBias = v;
            lodBias.setV = QualitySettings.lodBias;
        }

        if (doShadow || shadowDist.has)
        {
            float kk = doShadow ? k : 1f;
            float v = Want(shadowDist, QualitySettings.shadowDistance, kk, 0f);
            if (!Same(QualitySettings.shadowDistance, v)) QualitySettings.shadowDistance = v;
            shadowDist.setV = QualitySettings.shadowDistance;
        }
    }

    float WorldBaseFar()
    {
        float best = 0f;
        foreach (var kv in cams)
        {
            var c = kv.Key;
            if (c == null || !c.isActiveAndEnabled || !kv.Value.world || !kv.Value.far.has) continue;
            if (kv.Value.far.baseV > best) best = kv.Value.far.baseV;
        }
        return best >= minCamFar ? best : 0f;
    }

    float SpFogDensity()
    {
        if (envType == null) return 0f;
        try
        {
            object env = GetStatic(envInstM);
            if (env == null) return 0f;
            float far = WorldBaseFar();
            if (far <= 0f) return 0f;
            float mult = (float)fFogMult.GetValue(env);
            return Mathf.Sqrt(Mathf.Log(526.3158f)) / (far * 0.95f) * mult;
        }
        catch (Exception) { return 0f; }
    }

    void ApplyProximity()
    {
        if (plType == null) return;
        if (!doProximity && prox.Count == 0) return;
        float factor = Factor;
        bool changed = false;
        UnityEngine.Object[] objs;
        try { objs = UnityEngine.Object.FindObjectsOfType(plType, true); }
        catch (Exception) { return; }
        foreach (var o in objs)
        {
            if (o == null) continue;
            try
            {
                float cs = (float)fSyncSq.GetValue(o), ca = (float)fAsyncSq.GetValue(o), cu = (float)fUnloadSq.GetValue(o);
                if (cs <= 0f && ca <= 0f && cu <= 0f) continue;
                ProxRec r;
                if (!prox.TryGetValue(o, out r)) { r = new ProxRec(); prox[o] = r; }
                Rebase(r.sync, cs); Rebase(r.async, ca); Rebase(r.unload, cu);

                bool isTerrain = plTerrainType != null && plTerrainType.IsInstanceOfType(o);
                bool isExcluded = IsExcluded(o.name);
                float ws, wa, wu;
                ViewDistanceMath.ComputeProximitySquared(
                    r.sync.baseV, r.async.baseV, r.unload.baseV,
                    islandLod && !isTerrain ? Mathf.Min(factor, 1f) : factor, modEnabled, doProximity,
                    isTerrain, isExcluded,
                    maxLoad, minUnloadFloor,
                    out ws, out wa, out wu);
                if (!Same(cs, ws)) { fSyncSq.SetValue(o, ws); changed = true; }
                if (!Same(ca, wa)) { fAsyncSq.SetValue(o, wa); changed = true; }
                if (!Same(cu, wu)) { fUnloadSq.SetValue(o, wu); changed = true; }
                r.sync.setV = (float)fSyncSq.GetValue(o);
                r.async.setV = (float)fAsyncSq.GetValue(o);
                r.unload.setV = (float)fUnloadSq.GetValue(o);
            }
            catch (Exception) { }
        }
        if (changed && mUpdateAll != null)
        {
            object loader = GetStatic(loaderInstM);
            if (loader != null) { try { mUpdateAll.Invoke(loader, null); } catch (Exception) { } }
        }
    }

    bool IsExcluded(string name)
    {
        if (proxExclude == null || string.IsNullOrEmpty(name)) return false;
        foreach (var x in proxExclude)
            if (x.Length > 0 && name.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    static void Rebase(Track t, float cur)
    {
        if (!t.has || !Same(cur, t.setV)) { t.baseV = cur; t.has = true; t.setV = cur; }
    }

    void ApplyWater()
    {
        if (waterType == null) return;
        if (!doWater && !waterX.has) return;
        Component w = null;
        try { w = fWaterInst.GetValue(null) as Component; } catch (Exception) { }
        // A temporary gap in the singleton must not turn an expanded scale
        // into the next baseline. Restore the old owner before a handoff.
        var current = w ? w.transform : null;
        if (current != waterTr)
        {
            ScaleWater(1f);
            waterTr = current;
            waterX.has = waterZ.has = false;
        }
        ScaleWater(doWater && doCamera ? Factor : 1f);
    }

    void ScaleWater(float k)
    {
        if (!waterTr || (k == 1f && !waterX.has && !waterZ.has)) return;
        Vector3 sc = waterTr.localScale;
        float x = Want(waterX, sc.x, k, 0f);
        float z = Want(waterZ, sc.z, k, 0f);
        if (!Same(sc.x, x) || !Same(sc.z, z)) waterTr.localScale = new Vector3(x, sc.y, z);
        waterX.setV = waterTr.localScale.x;
        waterZ.setV = waterTr.localScale.z;
    }

    static object GetMember(object obj, string name)
    {
        if (obj == null) return null;
        var t = obj.GetType();
        var p = t.GetProperty(name, AnyInst);
        if (p != null) return p.GetValue(obj, null);
        var f = t.GetField(name, AnyInst);
        if (f != null) return f.GetValue(obj);
        return null;
    }

    ReflectionProbe SkyProbe(object sky)
    {
        var t = sky.GetType();
        if (t != skyProbeOwner)
        {
            skyProbeOwner = t;
            pSkyProbe = t.GetProperty("Probe", AnyInst);
            fSkyProbe = pSkyProbe == null ? t.GetField("Probe", AnyInst) : null;
        }
        if (pSkyProbe != null) return pSkyProbe.GetValue(sky, null) as ReflectionProbe;
        if (fSkyProbe != null) return fSkyProbe.GetValue(sky) as ReflectionProbe;
        return null;
    }

    UnityEngine.Object FindSky()
    {
        if (todSkyType == null) return null;
        if (todSky == null && Time.realtimeSinceStartup >= nextSkyFind)
        {
            nextSkyFind = Time.realtimeSinceStartup + 2f;
            try { todSky = UnityEngine.Object.FindObjectOfType(todSkyType); } catch (Exception) { }
            probeFar.has = false;
        }
        return todSky;
    }

    void ApplySkyProbe()
    {
        var sky = FindSky();
        if (sky == null) return;
        var probe = SkyProbe(sky);
        if (probe == null) return;
        float cur = probe.farClipPlane;
        Rebase(probeFar, cur);
        float want = probeFar.baseV;
        float world = WorldBaseFar();
        if (world > 0f && doCamera && modEnabled)
        {
            float far = ViewDistanceMath.ComputeCameraFarClip(world, 0.1f, Factor, modEnabled, doCamera, maxFar, minFarFloor);
            want = Mathf.Max(want, far * 0.95f * 1.05f);
        }
        if (!Same(cur, want)) probe.farClipPlane = want;
        probeFar.setV = probe.farClipPlane;
    }

    void ApplyTerrains()
    {
#if !NO_TERRAIN
        float k = Factor;
        foreach (var t in Terrain.activeTerrains)
        {
            if (t == null) continue;
            TerrainRec r;
            if (!terrains.TryGetValue(t, out r)) { r = new TerrainRec(); terrains[t] = r; }
            ApplyTerrain(t, r, doTerrain ? k : 1f);
        }
#endif
    }

#if !NO_TERRAIN
    void ApplyTerrain(Terrain t, TerrainRec r, float kk)
    {
        if (kk == 1f && !r.tree.has) return;
        float v = Want(r.tree, t.treeDistance, kk, 0f);
        if (!Same(t.treeDistance, v)) t.treeDistance = v;
        r.tree.setV = t.treeDistance;

        v = Want(r.billboard, t.treeBillboardDistance, kk, 0f);
        if (!Same(t.treeBillboardDistance, v)) t.treeBillboardDistance = v;
        r.billboard.setV = t.treeBillboardDistance;

        v = Want(r.detail, t.detailObjectDistance, kk, 0f);
        if (!Same(t.detailObjectDistance, v)) t.detailObjectDistance = v;
        r.detail.setV = t.detailObjectDistance;

        v = Want(r.basemap, t.basemapDistance, kk, 0f);
        if (!Same(t.basemapDistance, v)) t.basemapDistance = v;
        r.basemap.setV = t.basemapDistance;
    }
#endif

    void ApplyNow()
    {
        globalsFrame = -1;
        nextProxPass = 0f;
        nextTerrainPass = 0f;
        ApplyGlobals();
    }

    void SetPercent(float p, bool save)
    {
        p = Mathf.Clamp(p, MinPercent, MaxPercent);
        percent = p;
        percentText = FormatPct(p);
        ApplyNow();
        Show(Summary());
        if (save) SaveSoon();
    }

    void SetFogPercent(float fp, bool save)
    {
        if (fp < 0f) fogPercent = -1f;
        else if (fp == 0f) fogPercent = 0f;
        else fogPercent = Mathf.Clamp(fp, MinPercent, MaxPercent);
        ApplyNow();
        Show(FogSummary());
        if (save) SaveSoon();
    }

    void ApplyVanillaPreset(bool save)
    {
        modEnabled = true;
        percent = 100f;
        fogPercent = -1f;
        percentText = FormatPct(percent);
        ApplyNow();
        Show("Vanilla preset (100%, fog same)");
        if (save) SaveSoon();
    }

    void ApplyOptimalPreset(bool save)
    {
        modEnabled = true;
        percent = ViewDistanceMath.OptimalPercent;
        fogPercent = ViewDistanceMath.OptimalFogPercent;
        doCamera = true;
        doLayerCull = true;
        doFog = true;
        doProximity = true;
        doWater = true;
        percentText = FormatPct(percent);
        ApplyNow();
        Show("Optimal preset (500%, fog same)");
        if (save) SaveSoon();
    }

    bool IsVanillaPreset()
    {
        return modEnabled && Mathf.Approximately(percent, 100f) && fogPercent < 0f;
    }

    bool IsOptimalPreset()
    {
        return modEnabled && doCamera && doLayerCull && doFog && doProximity && doWater
            && Mathf.Approximately(percent, ViewDistanceMath.OptimalPercent)
            && fogPercent < 0f;
    }

    // Sample the world camera at render completion. The distance slider alone
    // cannot prove ownership, or that the game kept the requested far plane.
    internal bool TrialRangeApplied(Camera cam)
    {
        if (!isActiveAndEnabled || inactive || !IsOptimalPreset() || !cam ||
            !cams.TryGetValue(cam, out var r) || !r.world || !r.far.has) return false;
        float expected = r.far.baseV * (ViewDistanceMath.OptimalPercent * 0.01f);
        return Same(r.far.setV, expected) && Same(cam.farClipPlane, expected);
    }

    string Summary()
    {
        if (!modEnabled) return "view distance mod OFF (game default)";
        string s = "view distance " + FormatPct(percent) + "%";
        if (doFog && fogPercent == 0f) s += ", fog off";
        else if (doFog && fogPercent > 0f) s += ", fog " + FormatPct(fogPercent) + "%";
        return s;
    }

    string FogSummary()
    {
        if (!doFog) return "fog control off (game default)";
        if (fogPercent < 0f) return "fog follows view distance (" + FormatPct(percent) + "%)";
        if (fogPercent == 0f) return "fog off (clear)";
        return "fog visibility " + FormatPct(fogPercent) + "%";
    }

    static string FormatPct(float p) { return ViewDistanceMath.FormatPct(p); }

    void Update()
    {
        if (assemblyChanged)
        {
            assemblyChanged = false;
            if (YieldToDistance()) return;
        }
        SubscribeEvents();
        float now = Time.realtimeSinceStartup;

        if (saveAt < 0f && watcher != null && watcher.Changed() && LoadConfig())
        {
            ApplyNow();
            Show("cfg reloaded, " + Summary());
        }
        if (saveAt > 0f && now >= saveAt) { saveAt = -1f; SaveConfig(); }
        if (now >= nextTerrainPass)
        {
            nextTerrainPass = now + 1f;
            try { ApplyTerrains(); } catch (Exception) { }
        }
        if (now >= nextCleanup)
        {
            nextCleanup = now + 5f;
            Cleanup();
        }

        GameKeyboard.Update();

        if (!Application.isFocused || Keys.Blocked()) return;
        if (Keys.Pressed(keyButton)) { showButton = !showButton; win.FollowButton(showButton); Show(showButton ? "screen button on" : "screen button off (" + Keys.Label(keyButton) + " to show)"); SaveSoon(); }
    }

    void Cleanup()
    {
        deadCams.Clear();
        foreach (var kv in cams) if (kv.Key == null) deadCams.Add(kv.Key);
        foreach (var c in deadCams) cams.Remove(c);
        deadCams.Clear();
        deadProx.Clear();
        foreach (var kv in prox) if (kv.Key == null) deadProx.Add(kv.Key);
        foreach (var o in deadProx) prox.Remove(o);
        deadProx.Clear();
#if !NO_TERRAIN
        deadTerrains.Clear();
        foreach (var kv in terrains) if (kv.Key == null) deadTerrains.Add(kv.Key);
        foreach (var t in deadTerrains) terrains.Remove(t);
        deadTerrains.Clear();
#endif
    }

    readonly ModWindow win = new ModWindow(0x56445354, "SPGraphics " + Version) { Width = 350f };
    readonly ScreenButton btn = new ScreenButton(0, "ViewDistance");
    readonly Toast toast = new Toast("ViewDistance", 0);
    readonly NguiBlocker blocker = new NguiBlocker("ViewDistance", 2);
    Rect drawnWin, drawnBtn;
    float drawnScale = 1f;
    int menuFoldSig = -1;
    bool shrinkMenu;
    static bool foldFog = true, foldParts = false, foldAdvanced = false;
    static readonly float[] Presets = { 50f, 100f, 200f, 300f, 500f, 1000f };
    static readonly string[] QuickPresetLabels = { "Vanilla", "Optimal (500%, Fog same)" };
    static readonly float[] FogQuickChoices = { -1f, 0f, 200f, 500f, 1000f };
    static readonly string[] FogQuickLabels = { "Same", "Off", "200%", "500%", "1000%" };
    const string PercentField = "VdPercent";

    float UiScale() { return Ui.Scale(uiScale); }

    void ToggleWindow()
    {
        win.Toggle();
    }

    void OnGUI()
    {
        GUI.depth = -10;
        float s = UiScale();
        drawnScale = s;
        drawnWin = drawnBtn = new Rect();
        if (GameUi.HideModUi) return;
        if (GameUi.HmdActive) return;

        if (showHud) toast.Draw(s);

        Matrix4x4 old = Ui.PushScale(s);
        float w = Screen.width / s, h = Screen.height / s;
        bool useBtn = showButton;
        if (useBtn)
        {
            if (btnLabel == null
                || btnLabelOn != modEnabled
                || btnLabelDoFog != doFog
                || !Mathf.Approximately(btnLabelPct, percent)
                || !Mathf.Approximately(btnLabelFogPct, fogPercent))
            {
                btnLabelOn = modEnabled;
                btnLabelDoFog = doFog;
                btnLabelPct = percent;
                btnLabelFogPct = fogPercent;
                btnLabel = ViewDistanceMath.ButtonLabel(modEnabled, percent, fogPercent, doFog);
            }
            int r = btn.Draw(!modEnabled && graphics && graphics.Enabled ? "SPG FX" : btnLabel, modEnabled || (graphics && graphics.Enabled), win.Open, w, h);
            if (r == ScreenButton.Clicked) ToggleWindow();
            else if (r == ScreenButton.Moved) SaveSoon();
            drawnBtn = btn.Rect;
        }
        if (shrinkMenu && Event.current.type == EventType.Layout)
        {
            shrinkMenu = false;
            win.Rect.height = 10f;
        }
        Vector2 fallback = new Vector2(40f, Mathf.Round(h * 0.1f));
        drawnWin = win.Draw(DrawWindow, useBtn ? btn.Rect : new Rect(), fallback, w, h);
        GUI.matrix = old;
    }

    static float RoundPct(float p) { return ViewDistanceMath.RoundPct(p); }

    void DrawWindow(int id)
    {
        if (!Ui.VrMode && graphics)
        {
            if (Trial.Length != 0)
            {
                Ui.Label("Comparison run  /  " + (Trial == "Ultra12" ? "DX12" : "DX11") + " Ultra");
                Ui.Label("Temporary settings are locked for this run.");
                Ui.Label("Launch normally to change your settings.");
                if (Ui.Footer(false, false) == Ui.FooterClose) win.Close();
                ModWindow.DragBar();
                return;
            }
            if (Ui.Tabs(ref page, pages)) shrinkMenu = true;
            if (page != 0)
            {
                graphics.DrawSettings(page);
                if (previousGraphicsLayout != graphics.LayoutKey || previousProviderLayout != graphics.ProviderLayout) shrinkMenu = true;
                previousGraphicsLayout = graphics.LayoutKey;
                previousProviderLayout = graphics.ProviderLayout;
                switch (Ui.Footer(true, true))
                {
                    case Ui.FooterDefaults: graphics.ResetOptions(); shrinkMenu = true; break;
                    case Ui.FooterReload: graphics.LoadOptions(); shrinkMenu = true; break;
                    case Ui.FooterClose: win.Close(); break;
                }
                ModWindow.DragBar();
                return;
            }
        }
        int sig = (foldFog ? 1 : 0) | (foldParts ? 2 : 0) | (foldAdvanced ? 4 : 0);
        if (menuFoldSig >= 0 && sig != menuFoldSig) shrinkMenu = true;
        menuFoldSig = sig;

        bool ch = false;
        ch |= Ui.Toggle(ref modEnabled, "View distance enabled");
        if(Ui.VrMode && graphics)graphics.DrawVrSettings();

        int quickPreset = IsVanillaPreset() ? 0 : (IsOptimalPreset() ? 1 : -1);
        if (Ui.Choice("Preset", ref quickPreset, QuickPresetLabels))
        {
            if (quickPreset == 0) ApplyVanillaPreset(true);
            else if (quickPreset == 1) ApplyOptimalPreset(true);
        }

        float lp = Mathf.Log10(percent);
        float nlp = Ui.SliderRow("Distance", lp, Mathf.Log10(MinPercent), Mathf.Log10(MaxPercent), FormatPct(percent) + " %");
        if (!Mathf.Approximately(nlp, lp)) SetPercent(RoundPct(Mathf.Pow(10f, nlp)), true);

        float preset = percent;
        if (Ui.Choice("", ref preset, Presets, "0.#", "")) SetPercent(preset, true);

        if (!Ui.IsFocused(PercentField)) percentText = FormatPct(percent);
        if (Ui.TextEntry(PercentField, "Exact %", ref percentText, 60f))
        {
            try
            {
                float p = ViewDistanceMath.ParsePercent(percentText);
                SetPercent(p, true);
            }
            catch (Exception)
            {
                Show("not a number: " + percentText);
            }
        }

        string fogHeader = "Fog  " + (fogPercent < 0f
            ? "(same as distance)"
            : fogPercent == 0f ? "(off / clear)" : FormatPct(fogPercent) + " %");
        if (Ui.Fold(ref foldFog, fogHeader))
        {
            int quickIdx = -1;
            for (int i = 0; i < FogQuickChoices.Length; i++)
            {
                if (Mathf.Approximately(fogPercent, FogQuickChoices[i])) { quickIdx = i; break; }
            }
            if (Ui.Choice("", ref quickIdx, FogQuickLabels))
                SetFogPercent(FogQuickChoices[quickIdx], true);

            float lo = Mathf.Log10(MinPercent) - 0.2f;
            float fl = fogPercent > 0f ? Mathf.Log10(fogPercent) : lo;
            string shown = fogPercent < 0f ? "same" : (fogPercent == 0f ? "off" : FormatPct(fogPercent) + " %");
            float nfl = Ui.SliderRow("Visibility", fl, lo, Mathf.Log10(MaxPercent), shown);
            if (!Mathf.Approximately(nfl, fl))
            {
                float nextFp = nfl < Mathf.Log10(MinPercent) ? -1f : RoundPct(Mathf.Pow(10f, nfl));
                SetFogPercent(nextFp, true);
            }
            Ui.Label(Ui.VrMode ? "Far left = follow distance (Fog > Distance exposes horizon edge)" :
                "Keep fog within view distance to hide the horizon edge.");
        }

        if (Ui.Fold(ref foldParts, Ui.VrMode ? "What it changes" : "Distance controls"))
        {
            ch |= Ui.Toggle(ref doCamera, "Camera far clip");
            ch |= Ui.Toggle(ref doLayerCull, "Per-layer cull distances");
            ch |= Ui.Toggle(ref doFog, "Fog");
            ch |= Ui.Toggle(ref doLod, "LOD bias (model detail at distance)");
            ch |= Ui.Toggle(ref doProximity, "Island / terrain load distance");
            ch |= Ui.Toggle(ref islandLod, "Extend terrain only (stock object ranges)");
            ch |= Ui.Toggle(ref doWater, "Widen sea surface (hides horizon gap)");
            ch |= Ui.Toggle(ref mirrorLod, "Limit stock water reflections to 24 km");
            ch |= Ui.Toggle(ref doTerrain, "Terrain trees / details");
            ch |= Ui.Toggle(ref doShadow, "Shadow distance");
        }
        if (ch) { ApplyNow(); Show(Summary()); SaveSoon(); }

        if (Ui.Fold(ref foldAdvanced, Ui.VrMode ? "Advanced" : "Interface and diagnostics"))
        {
            bool vr = Ui.VrMode;
            if (!vr && !ModUi2.Drawing && Ui.ScaleRow(ref uiScale)) SaveSoon();
            if (!ModUi2.Drawing && Ui.Toggle(ref showButton, vr ? "Show SPG in the tablet mod list" : "Screen button (drag to move)")) SaveSoon();
            if (Ui.Toggle(ref showHud, "Status messages")) SaveSoon();
            if (!vr && !ModUi2.Drawing && Ui.Button("Reset button position")) { btn.ResetPosition(); SaveSoon(); }
            if (!ModUi2.Drawing) Ui.Label("Key: " + Keys.Label(keyButton) + " hide/show mod buttons and menus");
            Ui.Label(InfoText());
            if (Ui.Button("Dump info")) DumpInfo();
        }

        switch (Ui.Footer(true, true))
        {
            case Ui.FooterDefaults: ResetDefaults(); break;
            case Ui.FooterReload:
                if (LoadConfig()) { saveAt = -1f; ApplyNow(); Show("cfg reloaded, " + Summary()); }
                break;
            case Ui.FooterClose: win.Close(); break;
        }
        ModWindow.DragBar();
    }

    void ResetDefaults()
    {
        modEnabled = true;
        fogPercent = -1f;
        doCamera = doLayerCull = doFog = doLod = doTerrain = doProximity = doWater = true;
        doShadow = false;
        islandLod = mirrorLod = false;
        minFarFloor = 5000f;
        minUnloadFloor = 3000f;
        SetPercent(Separate ? ViewDistanceMath.OptimalPercent : 100f, true);
        Show("defaults, " + Summary());
    }

    string InfoText()
    {
        var sb = new StringBuilder();
        Camera main = null;
        CamRec r = null;
        foreach (var kv in cams)
        {
            var c = kv.Key;
            if (c == null || !c.isActiveAndEnabled || !kv.Value.world || !kv.Value.far.has) continue;
            if (r == null || kv.Value.far.baseV > r.far.baseV) { main = c; r = kv.Value; }
        }
        if (main != null)
            sb.AppendLine(string.Format(IC, "World camera far: {0:0} m -> {1:0} m ({2})", r.far.baseV, main.farClipPlane, main.name));
        else
            sb.AppendLine("World camera: none yet");
        {
            ProxRec best = null;
            foreach (var kv in prox) if (kv.Key != null && (best == null || kv.Value.unload.baseV > best.unload.baseV)) best = kv.Value;
            if (best != null)
                sb.AppendLine(string.Format(IC, "Island unload: {0:0.#} km -> {1:0.#} km ({2} objects)",
                    Mathf.Sqrt(best.unload.baseV) / 1000f, Mathf.Sqrt(best.unload.setV) / 1000f, prox.Count));
            else if (plType == null)
                sb.AppendLine("Island loader: not found");
        }
        if (lodBias.has) sb.AppendLine(string.Format(IC, "LOD bias: {0:0.##} -> {1:0.##}", lodBias.baseV, QualitySettings.lodBias));
        sb.Append(string.Format(IC, "Fog: {0}", RenderSettings.fog ? RenderSettings.fogMode.ToString() : "off"));
        if (RenderSettings.fog && fogEnd.has)
        {
            if (RenderSettings.fogMode == FogMode.Linear)
                sb.Append(string.Format(IC, ", end {0:0} -> {1:0} m", fogEnd.baseV, RenderSettings.fogEndDistance));
            else
                sb.Append(string.Format(IC, ", density {0:0.######} -> {1:0.######}", fogDensity.baseV, RenderSettings.fogDensity));
        }
        sb.AppendLine();
        sb.Append(string.Format(IC, "Cameras tracked: {0}, terrains: {1}", cams.Count, terrains.Count));
        return sb.ToString();
    }

    void Show(string s) { toast.Show(s, 3f); }

    void SaveSoon() { saveAt = Time.realtimeSinceStartup + 0.5f; }

    void LoadConfigLines(IEnumerable<string> lines, Action<string> onBadLine)
    {
        if (lines == null) return;
        foreach (var raw in lines)
        {
            var line = raw;
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line.Substring(0, hash);
            int eq = line.IndexOf('=');
            if (eq < 0)
            {
                if (!string.IsNullOrWhiteSpace(line)) onBadLine?.Invoke(raw);
                continue;
            }
            string k = line.Substring(0, eq).Trim().ToLowerInvariant();
            string v = line.Substring(eq + 1).Trim();
            try
            {
                switch (k)
                {
                    case "enabled": modEnabled = B(v); break;
                    case "percent": percent = Mathf.Clamp(ViewDistanceMath.ParsePercent(v), MinPercent, MaxPercent); break;
                    case "camera": doCamera = B(v); break;
                    case "layercull": doLayerCull = B(v); break;
                    case "fog": doFog = B(v); break;
                    case "lod": doLod = B(v); break;
                    case "terrain": doTerrain = B(v); break;
                    case "shadow": doShadow = B(v); break;
                    case "maxfar": maxFar = Mathf.Clamp(F(v), 10000f, 10000000f); break;
                    case "mincamfar": minCamFar = Mathf.Clamp(F(v), 0f, 50000f); break;
                    case "minfarfloor": minFarFloor = Mathf.Clamp(F(v), 1000f, 80000f); break;
                    case "proximity": doProximity = B(v); break;
                    case "islandlod": islandLod = B(v); break;
                    case "mirrorlod": mirrorLod = B(v); break;
                    case "maxload": maxLoad = Mathf.Clamp(F(v), 10000f, 5000000f); break;
                    case "minunloadfloor": minUnloadFloor = Mathf.Clamp(F(v), 500f, 50000f); break;
                    case "water": doWater = B(v); break;
                    case "fogpercent": fogPercent = ViewDistanceMath.ParseFogPercent(v); break;
                    case "hud": showHud = B(v); break;
                    case "uiscale":
                        float s = F(v);
                        uiScale = s <= 0f ? 0f : Mathf.Clamp(s, 0.5f, 4f);
                        break;
                    case "button": showButton = B(v); break;
                    case "key_button": keyButton = Keys.Parse(v); break;
                    case "key_menu":
                    case "key_window":
                    case "key_up":
                    case "key_down":
                    case "key_reset":
                    case "steps": break;
                    case "buttonpos": btn.Pos = ParseButtonPos(v); break;
                    case "proxexclude": proxExclude = SplitList(v); break;
                }
            }
            catch (Exception)
            {
                if (onBadLine != null) onBadLine(raw);
            }
        }
        percentText = FormatPct(percent);
    }

    bool LoadConfig()
    {
        if (Trial.Length!=0) return false;
        try
        {
            if (!File.Exists(cfgPath)) return false;
            if (watcher != null) watcher.Mark();
            // A legacy file may contain keys or comments unknown to this version.
            // Never rewrite it at startup. Preserve the first copy on explicit save.
            preserveCfg = Cfg.ReadVersion(cfgPath, Separate ? "SPGraphics" : "ViewDistance") != Version;
            var current = File.ReadAllText(cfgPath);
            LoadConfigLines(current.Split(new[]{'\r','\n'}, StringSplitOptions.RemoveEmptyEntries),
                raw => { preserveCfg = true; Show("bad cfg line: " + raw); });
            cfgBaseline = current;
            return true;
        }
        catch (Exception e) { preserveCfg = true; Show("cfg read failed " + e.Message); return false; }
    }

    string FormatConfig()
    {
        var sb = new StringBuilder();
        sb.AppendLine(Cfg.Header(Separate ? "SPGraphics" : "ViewDistance", Version, "Edit and save. Changes apply within 1 second."));
        sb.AppendLine("# Click the distance button to open settings, or press " + Cfg.KeyName(keyButton) + " to show/hide the on-screen mod buttons.");
        sb.AppendLine("# ---- common settings (same names in ViewDistance, FlightHUD and RefModel) ----");
        Cfg.Line(sb, "enabled", Bs(modEnabled), "false = game default");
        Cfg.Line(sb, "uiscale", uiScale.ToString("0.##", IC), "menu size, 0 = auto (by screen height, 2 on 4K), or 0.5 - 4");
        Cfg.Line(sb, "button", Bs(showButton), "on-screen distance button that opens the settings (drag it to move)");
        Cfg.Line(sb, "buttonpos", Cfg.V2s(btn.Pos), "button position as a fraction of the screen from the top-left, -1, -1 = default slot");
        Cfg.Line(sb, "key_button", Cfg.KeyName(keyButton), "show/hide the on-screen button (Unity KeyCode name or None; ignored while modifiers are held or typing)");
        sb.AppendLine("# ---- ViewDistance ----");
        sb.AppendLine("percent = " + FormatPct(percent) + "   # view distance %, 100 = game default (" + FormatPct(MinPercent) + " - " + FormatPct(MaxPercent) + ")");
        sb.AppendLine("camera = " + Bs(doCamera) + "   # camera far clip (game default 40 km) and sky dome");
        sb.AppendLine("layercull = " + Bs(doLayerCull) + "   # per-layer cull distances");
        sb.AppendLine("fog = " + Bs(doFog) + "   # thin the fog by the same ratio");
        sb.AppendLine("lod = " + Bs(doLod) + "   # LOD bias (heavier when raised)");
        sb.AppendLine("terrain = " + Bs(doTerrain) + "   # terrain tree / detail / basemap distances");
        sb.AppendLine("shadow = " + Bs(doShadow) + "   # shadow distance (shadows may get blurrier)");
        sb.AppendLine("maxfar = " + maxFar.ToString("0.###", IC) + "   # upper limit for camera far clip (m)");
        sb.AppendLine("mincamfar = " + minCamFar.ToString("0.###", IC) + "   # cameras with a shorter default far (aircraft-only cameras) are left alone (m)");
        sb.AppendLine("minfarfloor = " + minFarFloor.ToString("0.###", IC) + "   # minimum camera far clip when shrinking below 100% (m)");
        sb.AppendLine("proximity = " + Bs(doProximity) + "   # island / terrain load distance (terrain tiles are never shrunk below 100%). Uses more memory when raised");
        sb.AppendLine("maxload = " + maxLoad.ToString("0.###", IC) + "   # upper limit for load distance (m)");
        sb.AppendLine("minunloadfloor = " + minUnloadFloor.ToString("0.###", IC) + "   # minimum proximity unload distance when shrinking below 100% (m)");
        sb.AppendLine("water = " + Bs(doWater) + "   # widen the sea surface to match");
        sb.AppendLine("islandlod = " + Bs(islandLod) + "   # leave non-terrain loaders at stock range above 100%");
        sb.AppendLine("mirrorlod = " + Bs(mirrorLod) + "   # limit stock water reflections above 100%");
        sb.AppendLine("fogpercent = " + ViewDistanceMath.FormatFogPercentCfg(fogPercent) + "   # separate fog %: -1 = same as percent, 0 = off (clear), or 10 - 10000");
        sb.AppendLine("hud = " + Bs(showHud) + "   # short on-screen message when something changes");
        sb.AppendLine("proxexclude = " + string.Join(", ", proxExclude) + "   # objects whose load distance is never raised (name contains any of these). Keeps easter eggs from triggering at spawn");
        return sb.ToString();
    }

    void SaveConfig()
    {
        if (Trial.Length!=0) return;
        try
        {
            // A queued UI save can run before the next one-second watcher poll.
            // Compare contents, including edits that preserved the file timestamp.
            if (File.Exists(cfgPath) && (cfgBaseline == null ||
                !string.Equals(File.ReadAllText(cfgPath), cfgBaseline, StringComparison.Ordinal)))
            {
                if (!LoadConfig()) return;
                if (isActiveAndEnabled) ApplyNow();
                Show("External settings loaded. Reapply any pending menu changes.");
                return;
            }
            string text = FormatConfig();
            SPGSettingsFile.Write(cfgPath, text, preserveCfg);
            cfgBaseline = text;
            preserveCfg = false;
            if (watcher != null) watcher.Mark();
        }
        catch (Exception e) { Show("cfg save failed " + e.Message); }
    }

    static float F(string s) { return ViewDistanceMath.ParseFinite(s); }
    static bool B(string s)
    {
        switch (s.Trim().ToLowerInvariant())
        {
            case "true": case "1": case "yes": case "on": return true;
            case "false": case "0": case "no": case "off": return false;
            default: throw new FormatException("Expected yes or no");
        }
    }
    static string Bs(bool b) { return b ? "true" : "false"; }

    static Vector2 ParseButtonPos(string value)
    {
        var parts = (value ?? "").Split(',');
        if (parts.Length < 2) throw new FormatException("buttonpos expects x, y");
        float x = ViewDistanceMath.ParseFinite(parts[0]);
        float y = ViewDistanceMath.ParseFinite(parts[1]);
        return x < 0f || y < 0f ? new Vector2(-1f, -1f) : new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
    }

    static string[] SplitList(string s)
    {
        var list = new List<string>();
        foreach (var p in s.Split(',')) { var t = p.Trim(); if (t.Length > 0) list.Add(t); }
        return list.ToArray();
    }

    void DumpInfo()
    {
        var sb = new StringBuilder();
        sb.AppendLine("ViewDistance dump " + DateTime.Now.ToString("s"));
        sb.AppendLine("unity " + Application.unityVersion + ", " + Summary());
        for (int s = 0; s < SceneManager.sceneCount; s++)
        {
            var sc = SceneManager.GetSceneAt(s);
            sb.AppendLine("scene " + sc.name + " loaded=" + sc.isLoaded);
        }
        sb.AppendLine("render pipeline: " + (GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.name : "built-in"));
        sb.AppendLine(string.Format(IC, "quality level {0} ({1}), lodBias {2} (base {3}), maxLOD {4}, shadowDistance {5}",
            QualitySettings.GetQualityLevel(), QualitySettings.names[QualitySettings.GetQualityLevel()],
            QualitySettings.lodBias, lodBias.has ? lodBias.baseV : float.NaN, QualitySettings.maximumLODLevel, QualitySettings.shadowDistance));
        sb.AppendLine(string.Format(IC, "fog {0} mode {1} start {2} end {3} density {4} (base start {5} end {6} density {7})",
            RenderSettings.fog, RenderSettings.fogMode, RenderSettings.fogStartDistance, RenderSettings.fogEndDistance, RenderSettings.fogDensity,
            fogStart.baseV, fogEnd.baseV, fogDensity.baseV));
        sb.AppendLine("== cameras (all, including disabled)");
        foreach (var cam in Resources.FindObjectsOfTypeAll<Camera>())
        {
            if (cam == null) continue;
            CamRec r;
            cams.TryGetValue(cam, out r);
            sb.AppendLine(string.Format(IC, "{0} active {1} enabled {2} ortho {3} depth {4} near {5} far {6} base {7} mask {8:X8} rt {9}",
                ObjPath(cam.transform), cam.gameObject.activeInHierarchy, cam.enabled, cam.orthographic, cam.depth,
                cam.nearClipPlane, cam.farClipPlane, r != null && r.far.has ? r.far.baseV : float.NaN,
                cam.cullingMask, cam.targetTexture != null ? cam.targetTexture.name : "-"));
            sb.AppendLine(string.Format(IC, "    XR world={0} stereo={1} spherical={2} appliedFar={3:0}",
                cam == xrWorld, cam.stereoEnabled, cam.layerCullSpherical, r != null ? r.far.setV : float.NaN));
            if (cam == xrWorld && cam.stereoEnabled)
            {
                foreach (Camera.StereoscopicEye eye in new[] { Camera.StereoscopicEye.Left, Camera.StereoscopicEye.Right })
                {
                    Matrix4x4 p = cam.GetStereoProjectionMatrix(eye);
                    sb.AppendLine(string.Format(IC, "    {0} projection m22={1:R} m23={2:R} estimated far={3:0} m",
                        eye, p.m22, p.m23, p.m23 / (p.m22 + 1f)));
                }
            }
            var lc = cam.layerCullDistances;
            var lsb = new StringBuilder();
            if (lc != null) for (int i = 0; i < lc.Length; i++) if (lc[i] > 0f) lsb.Append(string.Format(IC, " L{0}={1}", i, lc[i]));
            if (lsb.Length > 0) sb.AppendLine("    layerCull" + lsb);
        }
#if !NO_TERRAIN
        sb.AppendLine("== terrains");
        foreach (var t in Terrain.activeTerrains)
            sb.AppendLine(string.Format(IC, "{0} tree {1} billboard {2} detail {3} basemap {4} pixelError {5}",
                ObjPath(t.transform), t.treeDistance, t.treeBillboardDistance, t.detailObjectDistance, t.basemapDistance, t.heightmapPixelError));
#endif
        sb.AppendLine("sp: " + spNote);
        sb.AppendLine(string.Format(IC, "world base far {0}, sp fog density {1}", WorldBaseFar(), SpFogDensity()));
        if (envType != null)
        {
            object env = GetStatic(envInstM);
            if (env != null) { try { sb.AppendLine("fog weather multiplier " + ((float)fFogMult.GetValue(env)).ToString(IC)); } catch (Exception) { } }
        }
        if (waterTr != null)
        {
            var rend = waterTr.GetComponent<Renderer>();
            sb.AppendLine(string.Format(IC, "water {0} scale {1} (base x {2} z {3}) bounds {4}", ObjPath(waterTr), waterTr.localScale,
                waterX.baseV, waterZ.baseV, rend != null ? rend.bounds.size.ToString() : "-"));
        }
        try
        {
            var sky = FindSky();
            if (sky != null)
            {
                var comps = GetMember(sky, "Components");
                var dome = GetMember(comps, "DomeTransform") as Transform;
                var probe = GetMember(sky, "Probe") as ReflectionProbe;
                sb.AppendLine(string.Format(IC, "sky dome scale {0}, probe far {1} (base {2})",
                    dome != null ? dome.localScale.ToString() : "-", probe != null ? probe.farClipPlane : float.NaN, probeFar.baseV));
            }
            foreach (var kv in cams)
                if (kv.Key != null && kv.Value.tod != null) sb.AppendLine("TOD_Camera on " + ObjPath(kv.Key.transform));
        }
        catch (Exception e) { sb.AppendLine("sky dump error " + e.Message); }
        sb.AppendLine("== proximity loaded objects (distances in m: base -> now, sync / async / unload)");
        foreach (var kv in prox)
        {
            if (kv.Key == null) continue;
            var r = kv.Value;
            sb.AppendLine(string.Format(IC, "{0} [{1}]{8}  {2:0} / {3:0} / {4:0}  ->  {5:0} / {6:0} / {7:0}", kv.Key.name, kv.Key.GetType().Name,
                Mathf.Sqrt(r.sync.baseV), Mathf.Sqrt(r.async.baseV), Mathf.Sqrt(r.unload.baseV),
                Mathf.Sqrt(r.sync.setV), Mathf.Sqrt(r.async.setV), Mathf.Sqrt(r.unload.setV), IsExcluded(kv.Key.name) ? " (excluded)" : ""));
        }
        var lods = FindObjectsOfType<LODGroup>();
        sb.AppendLine("LODGroups in scene: " + lods.Length);
        string outp = Path.Combine(dir, "vd_dump.txt");
        try
        {
            File.WriteAllText(outp, sb.ToString(), new UTF8Encoding(false));
            Show("dump saved: " + outp);
        }
        catch (Exception e) { Show("dump failed " + e.Message); }
    }

    static string ObjPath(Transform t)
    {
        string s = t.name;
        int guard = 0;
        while (t.parent != null && guard++ < 8) { t = t.parent; s = t.name + "/" + s; }
        return s;
    }
}
