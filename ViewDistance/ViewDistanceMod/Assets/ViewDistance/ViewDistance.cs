// ViewDistance.cs
// SimplePlanes 가시거리를 % 로 조절하는 모드 스크립트. 100% = 게임 기본값.
//
// 게임이 정한 값을 "기준값"으로 기억해 두고, 매 프레임 그 기준값 x 배율을 넣는다.
// 게임이 값을 새로 바꾸면(카메라 전환, 맵 로드, 그래픽 설정 변경) 그 값을 새 기준값으로 삼으므로
// 배율이 겹겹이 곱해지지 않는다. 100% 로 돌리거나 끄면 원래 값으로 돌아간다.
//
// 바꾸는 값:
//   카메라 farClipPlane, layerCullDistances   (멀리 있는 것이 잘려 나가는 거리)
//   RenderSettings fogStart / fogEnd / fogDensity (안개)
//   QualitySettings.lodBias                    (멀리 있는 물체가 저해상도 모델로 바뀌는 거리)
//   Unity Terrain 의 나무/디테일/베이스맵 거리  (맵이 Terrain 을 쓸 때만)
//   QualitySettings.shadowDistance             (기본 꺼짐)
//   [SimplePlanes 전용, 리플렉션] 섬·지형을 불러오는 거리 (ProximityLoadedObject, 기본 섬 45 km 밖에서 내려감)
//   [SimplePlanes 전용, 리플렉션] 바다 평면(TasharenWater) 크기 - 멀리 보면 바다가 먼저 끝나 어두운 띠가 보이는 것 방지
//   [SimplePlanes 전용, 리플렉션] 안개 밀도는 게임 공식(EnvironmentManager)대로 다시 계산해서 날씨 배율을 유지
//
// 설정 파일:  %USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\ViewDistance\viewdistance.cfg
//   (처음 실행 때 자동 생성, 메모장으로 고치면 1초 안에 자동으로 다시 읽음)
//
// 메뉴: 왼쪽 끝 모드 버튼 줄 0번 칸의 "VD 100%" 버튼(끌어서 이동). 메인 메뉴·디자이너·비행 어디서나 같은 버튼을 쓴다 (디자이너 툴바 버튼은 두지 않음).
//   버튼·창·메시지는 공용 UI 코드(ModUi.cs, 원본 project-files/mod-ui)로 그린다. 규칙: mod-ui/모드_UI_통일안.md
//   F9 스크린샷 모드에서도 보이고 Insert 로만 숨긴다 (게임 대화상자가 떠 있을 때만 잠깐 숨김, 1.11 / Kit 1.6). 창·버튼 아래의 게임 UI 로는 클릭이 새지 않게 막는다.
//   VR 헤드셋 (1.12 / Kit 1.8): 화면 버튼과 창 대신 공용 VR 모드 태블릿의 "VD" 탭에 같은 메뉴가 뜬다. 가시거리 적용은
//   켜진 카메라 전부(XR 카메라 포함)에 그대로 걸린다.
//
// 단축키 (수정키 없이, 글자 입력 중이 아닐 때만. cfg 의 key_button 으로 바꿀 수 있음):
//   Insert   화면 버튼과 열린 창 숨기기/보이기 (모든 모드 공통 키)
// SimplePlanes 는 Ctrl+Shift 를 눌러도 그 키의 원래 동작(B = 스로틀 0 등)을 실행하고, 왼쪽 Ctrl/Shift 는 스로틀이다.
// 그래서 비행·디자이너 어디서도 안 쓰는 키를, 수정키가 하나도 안 눌렸을 때만 받는다. 키 목록: manual/SimplePlanes_키보드_매핑.md
//
// 화면 문구는 게임 폰트 문제를 피하려고 영어로 둔다 (RefModel 모드와 같은 이유).
// 게임에 UnityEngine.TerrainModule 이 없으면 파일 맨 위에 #define NO_TERRAIN 을 넣어 지형 부분을 뺀다.
// C# 7.3 / Unity 2022.3.9f1 (SimplePlanes ModTools 요구 버전) 기준.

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

// Stock CameraScript resets the world far plane in LateUpdate. Run after it
// and before the weather/ocean passes take their camera snapshots.
[DefaultExecutionOrder(250)]
public class ViewDistance : MonoBehaviour
{
    // ---- 설정값 (viewdistance.cfg) ----
    bool modEnabled = true;
    float percent = 100f;
    bool doCamera = true;
    bool doLayerCull = true;
    bool doFog = true;
    bool doLod = true;
    bool doTerrain = true;
    bool doShadow = false;
    float maxFar = 1000000f;      // 카메라 farClipPlane 상한 (m). 너무 크면 깊이 정밀도가 떨어져 깜빡임이 생길 수 있음
    float minCamFar = 1000f;      // 기준 거리가 이보다 짧은 카메라(기체·오버레이 전용 구간 카메라)는 건드리지 않음
    float minFarFloor = 5000f;    // 100% 아래로 줄일 때 카메라 farClipPlane 하한 (m)
    bool doProximity = true;      // 섬·지형 불러오는 거리
    float maxLoad = 500000f;      // 불러오는 거리 상한 (m)
    float minUnloadFloor = 3000f; // 100% 아래로 줄일 때 근접 오브젝트 언로드 하한 (m)
    bool doWater = true;          // 바다 평면 크기
    float fogPercent = -1f;       // 안개만 따로 정하는 % (-1 = percent 따름, 0 = 안개 끄기/맑음, >0 = 별도 %)
    bool showHud = true;
    bool showButton = true;       // 화면에 설정 창 버튼 띄우기 (위치는 btn.Pos, 끌어서 옮기면 저장)
    string[] proxExclude = { "Cthulhu", "BrownPearl" };   // 불러오는 거리를 늘리지 않을 오브젝트 이름 (일부만 맞아도 됨). 이스터에그가 출발하자마자 뜨는 것 방지
    KeyCode keyButton = KeyCode.Insert;
    float uiScale = 0f;           // 설정 창 크기. 0 = 자동 (화면 높이 / 1080, 4K 면 2배)

    public const string Version = "1.12";
    const float MinPercent = ViewDistanceMath.MinPercent;
    const float MaxPercent = ViewDistanceMath.MaxPercent;

    // ---- 기준값 추적 ----
    // has: 기준값을 잡았는지, baseV: 게임이 정한 값, setV: 우리가 마지막으로 넣은(그리고 다시 읽은) 값
    class Track { public bool has; public float baseV; public float setV; }

    class CamRec
    {
        public Track far = new Track();
        public bool layersHas, sphericalOverride, world;
        public bool todChecked;
        public Component tod;     // 이 카메라에 붙은 TOD_Camera (하늘 돔 크기를 far 에 맞추는 스크립트)
        public Action domeScale;  // tod.DoDomeScaleToFarClip 을 묶은 대리자 (리플렉션 Invoke 를 매번 하지 않으려고)
        public float[] baseLayers;
        public float[] setLayers;
        public float[] wantLayers;     // 매 프레임 새 배열을 만들지 않으려고 재사용하는 버퍼
        public float lastLayerK = -1f; // 마지막으로 레이어 거리에 적용한 배율 (1 이 이어지면 읽기 자체를 건너뜀)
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

    // ---- SimplePlanes 내부 (리플렉션으로 찾음, 못 찾으면 해당 기능만 조용히 꺼짐) ----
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

    // ---- 내부 ----
    static ViewDistance instance;
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    bool levelEventsSubbed;
    string dir, cfgPath;
    CfgWatcher watcher;
    float nextCfgCheck, nextCleanup, nextTerrainPass, saveAt = -1f;
    int globalsFrame = -1;

    string percentText = "";

    // ---- 프레임당 할당을 없애려고 재사용하는 버퍼 ----
    Camera xrWorld;
    Camera[] camBuf = new Camera[8];
    int lastPreCullFrame = -100;   // 렌더 직전 콜백이 마지막으로 불린 프레임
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

    // ------------------------------------------------------------------ 수명

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(this); return; }
        instance = this;
        if (transform.parent == null) DontDestroyOnLoad(gameObject);
    }

    void Start()
    {
        dir = Path.Combine(Application.persistentDataPath, "ViewDistance");
        cfgPath = Path.Combine(dir, "viewdistance.cfg");
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(cfgPath)) SaveConfig();
        }
        catch (Exception e) { Show("folder error " + e.Message); }
        watcher = new CfgWatcher(cfgPath);
        LoadConfig();
        if (Cfg.ReadVersion(cfgPath, "ViewDistance") != Version) SaveConfig();   // 새 이름(key_menu 등)과 순서로 다시 쓴다
        percentText = FormatPct(percent);
        ResolveSP();
        SubscribeEvents();
        Show("loaded, " + Summary());
    }

    void OnEnable()
    {
        Camera.onPreCull += OnCamPreCull;
        Application.onBeforeRender += PrepareXrCamera;
        RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        SubscribeEvents();
    }

    void OnDisable()
    {
        Camera.onPreCull -= OnCamPreCull;
        Application.onBeforeRender -= PrepareXrCamera;
        RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        UnsubscribeEvents();
        RestoreAll(true);
        blocker.Destroy();
        btn.DestroyVr();
        win.DestroyVr();
        GameKeyboard.Release();
    }

    void OnDestroy()
    {
        if (instance != this) return;
        if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); }
        UnsubscribeEvents();
        RestoreAll(true);
        blocker.Destroy();
        btn.DestroyVr();
        win.DestroyVr();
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
            // A rig switched off during an XR transition is absent from Camera.allCameras.
            foreach (var cam in cams.Keys) if (cam != null) ApplyCamera(cam);
            globalsFrame = -1;
            ApplyGlobals();
            ApplyTerrains();
            if (allowProximityUpdate) ApplyProximity();
            else RestoreProximityRanges();
            ApplyWater();
            ApplySkyProbe();
        }
        catch (Exception) { }
        finally { modEnabled = was; }
    }

    // 장면 전환 중에는 새 지형 로드를 유발하지 않고 거리 값만 원래대로 되돌린다.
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
            catch (Exception) { }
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

    // ------------------------------------------------------------------ SimplePlanes 내부 찾기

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

    // ------------------------------------------------------------------ 적용

    float Factor { get { return ViewDistanceMath.EffectiveFactor(modEnabled, percent); } }

    void OnCamPreCull(Camera cam) { lastPreCullFrame = Time.frameCount; ApplyCamera(cam, true); ApplyGlobals(); }

    void OnBeginCameraRendering(ScriptableRenderContext ctx, Camera cam) { lastPreCullFrame = Time.frameCount; ApplyCamera(cam, true); ApplyGlobals(); }

    // XR may snapshot its projection before Camera.onPreCull. Reassert the
    // active world camera only, even when the XR provider supplies a target.
    void PrepareXrCamera()
    {
        if (xrWorld != null && xrWorld.isActiveAndEnabled) ApplyCamera(xrWorld, false);
    }

    void LateUpdate()
    {
        // 렌더 콜백이 안 불리는 경우를 대비한 보조 적용.
        // 레이어 거리는 컬링 직전(렌더 콜백)에만 쓰이므로, 렌더 콜백이 살아 있으면 여기서는 건너뛴다.
        // (layerCullDistances 는 읽을 때마다 새 배열을 돌려주므로 호출 수가 곧 할당량이다.)
        bool vr = GameUi.HmdActive;
        xrWorld = vr ? GameUi.ActiveMainCamera : null;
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
            // VR (Kit 1.8): 화면 버튼과 창 대신 공용 VR 태블릿의 VD 탭
            blocker.HideAll();
            bool showUi = !GameUi.HideModUi;
            float s = UiScale();
            if (btn.SyncVr(showUi && showButton, "VD", modEnabled, win.Open, s) == ScreenButton.Clicked) ToggleWindow();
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

    // 지금 값이 우리가 넣은 값과 다르면 게임이 바꾼 것이므로 새 기준값으로 삼고, 기준값 x 배율을 돌려준다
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

        // 기준값을 먼저 잡고, "세상을 그리는" 카메라인지 판단한다.
        // SimplePlanes 는 카메라를 거리 구간별로 나눠 쓴다 (기체 0.1~100 m, 세상 100 m~). 가까운 구간 카메라를 늘리면
        // 구간이 겹쳐 같은 물체를 두 번 그리므로, 기준 거리가 mincamfar 보다 짧은 카메라는 그대로 둔다.
        // 렌더 텍스처로 그리는 카메라(물 반사 등)는 본 카메라 값을 복사해 가므로 역시 건드리지 않는다 (이중 곱 방지).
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

            // 하늘 돔은 TOD_Camera.OnPreCull 에서 "그 순간의 far x 0.95" 로 커진다. 게임이 LateUpdate 에서 far 를 40 km 로
            // 되돌린 직후에 돔 크기가 정해지면 돔이 38 km 에 머물러, 바다 반사가 그 밖에서 검게 보인다 (수평선의 어두운 띠).
            // far 를 바꾼 뒤 돔 크기를 다시 맞춘다. 콜백 순서와 상관없이 맞게 된다.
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
            // 100% 이거나 모드가 꺼져 있고, 직전에도 그랬다면 바꿀 것이 없다 (게임 값 그대로).
            // 이때는 layerCullDistances 를 읽지도 않는다 (읽을 때마다 배열이 새로 생김).
            // 배율이 다시 1 이 아니게 되면 그때 읽어서, 그사이 게임이 바꾼 값을 새 기준값으로 삼는다.
            if (kk == 1f && r.lastLayerK == 1f && r.layersHas) return;
            float[] cur = cam.layerCullDistances;   // 엔진이 매번 새 복사본을 돌려준다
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
            if (set) cam.layerCullDistances = want;   // 엔진이 값을 복사해 가므로 버퍼를 다시 써도 된다
            // 우리가 넣은 값(넣지 않았으면 지금 값)을 기억한다. 다시 읽어 오지 않는다.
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

        if (doFog || fogEnd.has || envType != null)   // SimplePlanes 에서는 fog 를 꺼도 게임 기본 밀도로 고정해야 함
        {
            float mult = ViewDistanceMath.EffectiveFogDensityMultiplier(modEnabled, doFog, percent, fogPercent);
            float distScale = ViewDistanceMath.EffectiveFogDistanceScale(modEnabled, doFog, percent, fogPercent);
            float s = Want(fogStart, RenderSettings.fogStartDistance, distScale, 0f);
            float e = Want(fogEnd, RenderSettings.fogEndDistance, distScale, 0f);
            Want(fogDensity, RenderSettings.fogDensity, 1f, 0f);
            float d = fogDensity.baseV * mult;   // 지수 안개는 밀도에 반비례해서 보이는 거리가 늘어나고, 0 이면 안개 제거
            // SimplePlanes 는 안개 밀도를 "메인 카메라 far" 에서 직접 계산한다 (EnvironmentManager.UpdateFog):
            //   density = sqrt(ln(526.3158)) / (far * 0.95) * 날씨배율
            // 모드가 far 를 늘리면 게임도 안개를 줄여서 두 번 곱해질 수 있으므로, 게임 기본 far 로 공식을 다시 계산해 덮어쓴다.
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

    // 게임 공식으로 계산한 기준 안개 밀도. 못 구하면 0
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

    // 섬·지형 불러오는 거리. 게임은 거리의 제곱(*Squared)을 Start 에서 한 번 계산해 쓰므로 그 값을 배율의 제곱만큼 바꾼다.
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
                if (cs <= 0f && ca <= 0f && cu <= 0f) continue;   // 아직 Start 전
                ProxRec r;
                if (!prox.TryGetValue(o, out r)) { r = new ProxRec(); prox[o] = r; }
                Rebase(r.sync, cs); Rebase(r.async, ca); Rebase(r.unload, cu);

                // 세 거리를 같은 비율로 맞춰 로드/언로드 순서를 유지한다.
                // 지형 타일은 100% 아래로 줄이지 않고, 제외 목록(이스터에그 등)은 확장만 막는다.
                bool isTerrain = plTerrainType != null && plTerrainType.IsInstanceOfType(o);
                bool isExcluded = IsExcluded(o.name);
                float ws, wa, wu;
                ViewDistanceMath.ComputeProximitySquared(
                    r.sync.baseV, r.async.baseV, r.unload.baseV,
                    factor, modEnabled, doProximity,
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

    // 바다 평면을 카메라 거리 배율만큼 넓힌다 (카메라를 따라다니는 평면이라 가운데 기준으로 커짐)
    void ApplyWater()
    {
        if (waterType == null) return;
        if (!doWater && !waterX.has) return;
        Component w = null;
        try { w = fWaterInst.GetValue(null) as Component; } catch (Exception) { }
        if (w == null) { waterTr = null; return; }
        if (waterTr != w.transform) { waterTr = w.transform; waterX.has = false; waterZ.has = false; }
        float k = (doWater && doCamera) ? Factor : 1f;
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

    // TOD_Sky.Probe 를 읽는다. 속성·필드 찾기는 하늘 타입마다 한 번만 한다 (매 프레임 GetProperty 를 하지 않으려고).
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

    // 하늘이 비행기·유리 반사용으로 찍는 반사 프로브(TOD_Sky.Probe)도 커진 돔을 볼 수 있게 far 를 늘린다.
    // 프로브는 렌더할 때마다 자기 farClipPlane 을 카메라에 덮어쓰므로 카메라가 아니라 프로브 값을 바꿔야 한다.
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
            if (!doTerrain && !r.tree.has) continue;
            float kk = doTerrain ? k : 1f;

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
    }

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

    // ------------------------------------------------------------------ 입력

    void Update()
    {
        SubscribeEvents();
        float now = Time.realtimeSinceStartup;

        if (saveAt < 0f && watcher != null && watcher.Changed())
        {
            LoadConfig();
            ApplyNow();
            Show("cfg reloaded, " + Summary());
        }
        if (saveAt > 0f && now >= saveAt) { saveAt = -1f; SaveConfig(); }
        if (now >= nextTerrainPass)
        {
            nextTerrainPass = now + 1f;
            try { ApplyTerrains(); } catch (Exception) { }
        }
        if (now >= nextProxPass)
        {
            nextProxPass = now + 1f;
            try { ApplyProximity(); } catch (Exception) { }
        }
        if (now >= nextCleanup)
        {
            nextCleanup = now + 5f;
            Cleanup();
        }

        GameKeyboard.Update();

        // 창 포커스가 없거나 수정키가 눌려 있거나 글자 입력 중이면 무시 (공용 규칙: Keys.Blocked)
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

    // ------------------------------------------------------------------ 화면 (공용 UI: ModUi.cs)

    readonly ModWindow win = new ModWindow(0x56445354, "View Distance " + Version) { Width = 350f };
    readonly ScreenButton btn = new ScreenButton(0, "ViewDistance");          // 모드 버튼 줄 0번 칸
    readonly Toast toast = new Toast("ViewDistance", 0);      // 메시지 0번 줄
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
        if (!win.Open) SaveSoon();
    }

    void OnGUI()
    {
        GUI.depth = -10;
        float s = UiScale();
        drawnScale = s;
        drawnWin = drawnBtn = new Rect();
        if (GameUi.HideModUi) return;   // 게임 대화상자만 (Kit 1.6: F9 에서는 숨기지 않고, Insert 로 숨긴다)
        if (GameUi.HmdActive) return;   // VR: 메뉴는 태블릿 (LateUpdate)

        if (showHud) toast.Draw(s);

        Matrix4x4 old = Ui.PushScale(s);
        float w = Screen.width / s, h = Screen.height / s;
        bool useBtn = showButton;
        if (useBtn)
        {
            // 글자는 값이 바뀔 때만 다시 만든다 (OnGUI 는 프레임마다 여러 번 불림)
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
            int r = btn.Draw(btnLabel, modEnabled, win.Open, w, h);
            if (r == ScreenButton.Clicked) ToggleWindow();
            else if (r == ScreenButton.Moved) SaveSoon();
            drawnBtn = btn.Rect;
        }
        if (shrinkMenu && Event.current.type == EventType.Layout)
        {
            shrinkMenu = false;
            win.Rect.height = 10f;
        }
        // 버튼을 숨겼으면 (Home 키로 열 때) 왼쪽 위에 띄운다
        Vector2 fallback = new Vector2(40f, Mathf.Round(h * 0.1f));
        drawnWin = win.Draw(DrawWindow, useBtn ? btn.Rect : new Rect(), fallback, w, h);
        GUI.matrix = old;
    }

    static float RoundPct(float p) { return ViewDistanceMath.RoundPct(p); }

    void DrawWindow(int id)
    {
        int sig = (foldFog ? 1 : 0) | (foldParts ? 2 : 0) | (foldAdvanced ? 4 : 0);
        if (menuFoldSig >= 0 && sig != menuFoldSig) shrinkMenu = true;
        menuFoldSig = sig;

        bool ch = false;
        ch |= Ui.Toggle(ref modEnabled, "Mod enabled (off = game default)");

        int quickPreset = IsVanillaPreset() ? 0 : (IsOptimalPreset() ? 1 : -1);
        if (Ui.Choice("Preset", ref quickPreset, QuickPresetLabels))
        {
            if (quickPreset == 0) ApplyVanillaPreset(true);
            else if (quickPreset == 1) ApplyOptimalPreset(true);
        }

        // 가시거리 %: 10% ~ 10000% 로그 슬라이더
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

        // 안개(대기)만 따로: Same / Off / 200% / 500% / 1000% 또는 로그 슬라이더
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
            Ui.Label("Far left = follow distance (Fog > Distance exposes horizon edge)");
        }

        if (Ui.Fold(ref foldParts, "What it changes"))
        {
            ch |= Ui.Toggle(ref doCamera, "Camera far clip");
            ch |= Ui.Toggle(ref doLayerCull, "Per-layer cull distances");
            ch |= Ui.Toggle(ref doFog, "Fog");
            ch |= Ui.Toggle(ref doLod, "LOD bias (model detail at distance)");
            ch |= Ui.Toggle(ref doProximity, "Island / terrain load distance");
            ch |= Ui.Toggle(ref doWater, "Widen sea surface (hides horizon gap)");
            ch |= Ui.Toggle(ref doTerrain, "Terrain trees / details");
            ch |= Ui.Toggle(ref doShadow, "Shadow distance");
        }
        if (ch) { ApplyNow(); Show(Summary()); SaveSoon(); }

        if (Ui.Fold(ref foldAdvanced, "Advanced"))
        {
            bool vr = Ui.VrMode;   // VR 태블릿: UI 크기와 버튼 위치는 쓰지 않는다
            if (!vr && Ui.ScaleRow(ref uiScale)) SaveSoon();
            if (Ui.Toggle(ref showButton, vr ? "Show VD in the tablet mod list" : "Screen button (drag to move)")) SaveSoon();
            if (Ui.Toggle(ref showHud, "Status messages")) SaveSoon();
            if (!vr && Ui.Button("Reset button position")) { btn.ResetPosition(); SaveSoon(); }
            Ui.Label("Key: " + Keys.Label(keyButton) + " hide/show mod buttons and menus");
            Ui.Label(InfoText());
            if (Ui.Button("Dump info")) DumpInfo();
        }

        switch (Ui.Footer(true, true))
        {
            case Ui.FooterDefaults: ResetDefaults(); break;
            case Ui.FooterReload: LoadConfig(); ApplyNow(); Show("cfg reloaded, " + Summary()); break;
            case Ui.FooterClose: win.Close(); SaveSoon(); break;
        }
        ModWindow.DragBar();
    }

    // Defaults: 가시거리 설정만 기본값으로 (버튼 위치, 단축키, UI 크기는 그대로)
    void ResetDefaults()
    {
        modEnabled = true;
        fogPercent = -1f;
        doCamera = doLayerCull = doFog = doLod = doTerrain = doProximity = doWater = true;
        doShadow = false;
        minFarFloor = 5000f;
        minUnloadFloor = 3000f;
        SetPercent(100f, true);
        Show("defaults, " + Summary());
    }

    string InfoText()
    {
        var sb = new StringBuilder();
        // Camera.main 은 SimplePlanes 에서 효과용 카메라를 가리키므로, 기준 거리가 가장 긴 켜진 카메라를 보여 준다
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

    // ------------------------------------------------------------------ 설정 파일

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
            if (eq < 0) continue;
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
                    case "steps": break;   // 제거된 구버전 키는 오류 없이 무시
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

    void LoadConfig()
    {
        try
        {
            if (!File.Exists(cfgPath)) return;
            if (watcher != null) watcher.Mark();
            LoadConfigLines(File.ReadAllLines(cfgPath), raw => Show("bad cfg line: " + raw));
        }
        catch (Exception e) { Show("cfg read failed " + e.Message); }
    }

    string FormatConfig()
    {
        var sb = new StringBuilder();
        // 공개 배포용이라 cfg 안내문은 영어로 쓴다. 공통 키(모든 모드 같은 이름)를 맨 위에 둔다.
        sb.AppendLine(Cfg.Header("ViewDistance", Version, "Edit and save; the game picks changes up within 1 second."));
        sb.AppendLine("# Click the VD button to open settings, or press " + Cfg.KeyName(keyButton) + " to show/hide the on-screen mod buttons.");
        sb.AppendLine("# ---- common settings (same names in ViewDistance, FlightHUD and RefModel) ----");
        Cfg.Line(sb, "enabled", Bs(modEnabled), "false = game default");
        Cfg.Line(sb, "uiscale", uiScale.ToString("0.##", IC), "menu size, 0 = auto (by screen height, 2 on 4K), or 0.5 - 4");
        Cfg.Line(sb, "button", Bs(showButton), "on-screen VD button that opens the settings (drag it to move)");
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
        sb.AppendLine("fogpercent = " + ViewDistanceMath.FormatFogPercentCfg(fogPercent) + "   # separate fog %: -1 = same as percent, 0 = off (clear), or 10 - 10000");
        sb.AppendLine("hud = " + Bs(showHud) + "   # short on-screen message when something changes");
        sb.AppendLine("proxexclude = " + string.Join(", ", proxExclude) + "   # objects whose load distance is never raised (name contains any of these). Keeps easter eggs from triggering at spawn");
        return sb.ToString();
    }

    void SaveConfig()
    {
        try
        {
            File.WriteAllText(cfgPath, FormatConfig(), new UTF8Encoding(false));
            if (watcher != null) watcher.Mark();
        }
        catch (Exception e) { Show("cfg save failed " + e.Message); }
    }

    static float F(string s) { return ViewDistanceMath.ParseFinite(s); }
    static bool B(string s) { s = s.Trim().ToLowerInvariant(); return s == "true" || s == "1" || s == "yes" || s == "on"; }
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

    // ------------------------------------------------------------------ 진단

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
