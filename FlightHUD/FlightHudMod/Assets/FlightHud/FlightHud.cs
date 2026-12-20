// FlightHud.cs - SimplePlanes 시점별 비행 HUD 모드 스크립트. v1.23
//
// VR 헤드셋 (1.23): VR 프로필([hmd])로 HUD 를 머리 앞 3D 메시로 그린다 (FlightHudHmd.cs). 메뉴는 ModUi Kit 1.8 VR 태블릿의 HUD 탭.
//
// 화면 구성
//   원거리(카메라 중심 5000 m) 요소: 지평선 링(+ 나침반 눈금), 피치 래더(±90 도는 점), 보어사이트(기수 방향 +).
//     방향 벡터를 카메라 위치 + dir x 5000 m 로 투영하므로 기체·카메라가 움직여도 세계에 고정되어 보이고,
//     카메라 뒤쪽 반구(카메라 전방과의 내적 <= 0.05)는 그리지 않는다.
//   FPM(비행경로 표시)은 같은 방식으로 투영하지만 항상 맨 앞에 그린다.
//   고정 칼럼: 왼쪽 AG / FUEL / THR / TAS / GS(수평 대지속도) / ACC(속도 변화율) / G,
//     오른쪽 ALT / AOA / AOS / V/S / R(전파고도, 낮을 때만),
//     위쪽 가운데 방위 테이프.
//   기체 뒤에 그리기(drawbehind, 기본): 원거리 요소를 기체 바로 뒤 깊이에 깊이 테스트로 그려서 기체가 가린다.
//     SimplePlanes 비행 카메라는 MainCamera(먼 세계) 다음에 CameraPlane(가까운 것)을 그리고, 둘의 경계(MainCamera near)는
//     고도에 따라 바뀐다 (약 4000 m 위 100 m). 선은 MainCamera 의 onPostRender 에서 깊이 D(기체 바로 뒤, near 보다 작으면
//     near 바로 뒤)로 깊이 테스트한다. 기체가 MainCamera 에 있으면 깊이 버퍼가, CameraPlane 에 있으면 나중에 그려지는 기체가 덮는다.
//     글자(OnGUI)는 레이캐스트로 기체 콜라이더에 가리면 뺀다. drawbehind = false 면 같은 카메라 렌더 경로에서 깊이 검사 없이 그린다.
//   중앙 페이드(선택): 기체 화면 위치 주변의 원거리 요소를 흐리게 한다. FPM 은 예외.
//   게임 UI 피하기: 아래쪽 가운데 네비볼 영역과 좌우 끝 슬라이더 영역에서는 원거리 요소를 그리지 않는다.
//   경고(v1): STALL(받음각 한계 또는 최저 속도), PULL UP(속도 벡터 방향 지형/바다 충돌 예상 시간). 색은 설정 가능.
//
// 값의 출처 (SimplePlanes AircraftScript, 리플렉션으로 LevelBase.CurrentLevel.PlayerControlledAircraft 를 얻어 IAircraftScript 로 쓴다)
//   고도: IAircraftScript.Altitude = GlobalPosition.y - SeaLevel. SimplePlanes 는 floating origin 으로 월드 원점을 옮기므로
//     transform.position.y 를 쓰지 않고 게임 값을 쓴다 (게임 고도계와 같은 값).
//   전파고도: IAircraftScript.AltitudeAgl (게임과 같은 아래 방향 레이캐스트).
//   TAS: |Velocity - WindVelocity| (게임 SpeedType.TAS 와 같은 식). GS: Velocity 의 수평 성분 크기.
//   AOA: 조종석 기준 (Velocity - Wind) 의 atan2(-y, z). 기수가 비행경로보다 위면 + (게임 FT 변수 AngleOfAttack 과 부호 반대).
//   AOS: 조종석 기준 (Velocity - Wind) 의 atan2(x, z). 게임 FT 변수 AngleOfSlip 과 같은 식·부호 (기수보다 오른쪽으로 미끄러지면 +).
//   G: 조종석 위 방향 수직 하중 dot(up, a - gravity) / 9.81. 게임 FT 변수 VerticalG 와 같은 식 (수평 비행 1, 밀면 -).
//     a 는 물리 프레임마다 Velocity 차분을 0.15 초로 부드럽게 한 값 (게임 값은 매 프레임 원값이라 더 튄다).
//   방위: 조종석 forward 의 atan2(x, z) (게임 Heading 과 같음, +z 가 북).
//   단위: 기본은 게임 설정(Game.Instance.Settings.UnitSystem)을 따른다. 메뉴에서 Metric / Aviation 으로 바꿀 수 있다.
//
// 숨김(hidewithui): 게임 스크린샷 모드(GuiScript.UIHidden), 게임 대화상자(DialogBase.AnyDialogsOpen),
//   게임 메뉴/설정 패널(GuiScript._menuFlyout/_settingsFlyout.IsShown)이 열려 있으면 HUD 를 그리지 않는다.
//   HUD 버튼과 메뉴는 스크린샷 모드와 대화상자일 때만 숨긴다 (게임 메뉴가 열린 일시정지 상태에서도 설정할 수 있게).
//
// 조작: 왼쪽 끝 모드 버튼 줄 1번 칸의 "HUD" 버튼(끌어서 옮길 수 있음)으로 여는 OnGUI 메뉴. 버튼·창·메시지·클릭 차단은
//   공용 UI 코드(ModUi.cs, 원본 project-files/mod-ui)로 그린다. 규칙: mod-ui/모드_UI_통일안.md
//   메뉴 위쪽 Third person / First person 탭으로 두 프로필을 언제든 편집한다. 시점이 바뀌면 그 시점의 탭으로 옮긴다.
//   단축키 (수정키 없이, 글자 입력 중이 아닐 때만, cfg 의 key_* 로 변경): 숫자패드 * HUD 켜기/끄기, Insert 화면 버튼 숨기기(모든 모드 공통),
//   key_menu 메뉴 (기본 없음).
//   그리기 순서: HUD 글자·선은 FlightHudGui 컴포넌트(GUI.depth 10), 메뉴·버튼은 이 컴포넌트(GUI.depth -10)라 메뉴가 위에 온다.
// 설정 파일: %USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\FlightHUD\flighthud.cfg (메뉴에서 바꾸면 자동 저장).
// 화면 글자는 게임 폰트 문제를 피하려고 영어로 둔다 (RefModel, ViewDistance 모드와 같은 이유).
// C# 7.3 / Unity 2022.3.9f1 (SimplePlanes ModTools 요구 버전) 기준.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Jundroo.SimplePlanes.ModTools;
using Jundroo.SimplePlanes.ModTools.Interfaces;
using UnityEngine;
using UnityEngine.Rendering;
using SgModUi;

public partial class FlightHud : MonoBehaviour
{
    public const string Version = "1.23";

    // ---------------- 설정값 (flighthud.cfg) ----------------
    class Settings
    {
        public bool Visible = true;
        public Settings Copy() { return (Settings)MemberwiseClone(); }
        public bool HideWithUi = false;
        public bool HideFtLabels;
        public bool KeepMarkers = true;
        public bool Incoming = true;
        public int Units = 0;                 // 0 game, 1 metric, 2 aviation
        public bool Ladder = true, Compass = true, Boresight = true, Fpm = true;
        public bool SpeedColumn = true, AltColumn = true, HeadingTape = true;
        public bool Fuel = true, Throttle = true, ActivationGroups = true;
        public bool WeaponPanel = true, LockCircle = true;
        public bool Minimap = true, MapHeadingUp = true, MapAirports = true, MapTraffic = true, MapWxr = true;
        public float MapRange = 10f, MapSize = 1f;
        public bool HideWideCircles = false;
        public float CircleCutoff = 90f;
        public float LadderStep = 10f;
        public bool DrawBehind = true;        // 원거리 요소를 기체 뒤에 (깊이 테스트), false 면 항상 앞에
        public bool Fade = false;
        public float FadeRadius = 0.16f;      // 화면 높이 비율
        public float FadeAlpha = 0.2f;
        public bool AvoidGameUi = true, FadeEdges = true;
        public float HudScale = 1f;
        public float ColSpread = 0.45f;       // 화면 가운데에서 칼럼까지, 화면 높이 비율
        public float ColY = 0.45f;            // 칼럼 세로 위치, 화면 위에서부터 높이 비율
        public float TapeY = 0.09f;
        public Color Color = new Color(0.35f, 1f, 0.45f, 0.9f);
        public Color PullColor = new Color(1f, 0.25f, 0.2f, 1f);
        public Color StallColor = new Color(1f, 0.75f, 0.15f, 1f);
        public bool Outline = true;
        public bool WarnStall = true;
        public float StallAoa = 20f;          // deg
        public float StallSpeed = 0f;         // m/s, 0 = off
        public bool WarnGround = true;
        public float GroundTime = 5f;         // s
        public float HmdFov = 70f;            // VR 프로필만: 가상 화면 세로 시야 (도)
        public float HmdDistance = 20f;       // VR 프로필만: HUD 평면까지 거리 (m)
    }

    class CommonSettings
    {
        public bool HudOn = true;
        public float UiScale = 0f;            // 메뉴 크기, 0 = 자동
        public bool ShowButton = true;        // 화면의 HUD 버튼
        public Vector2 ButtonPos = new Vector2(-1f, -1f);   // 화면 비율, -1 = 모드 버튼 줄 기본 칸
        public KeyCode KeyMenu = KeyCode.None;
        public KeyCode KeyButton = KeyCode.Insert;
        public KeyCode KeyHud = KeyCode.KeypadMultiply;
        public bool ClassicText;              // true = 1.22 OnGUI 글자 (GUI.Label, 비교용)
    }

    CommonSettings common = new CommonSettings();
    Settings external = new Settings();
    Settings cockpit = new Settings { DrawBehind = false };
    Settings hmd = NewHmdSettings();
    Settings cfg { get { return hmdView ? hmd : cockpitView ? cockpit : external; } }

    static FlightHud instance;
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    string dir, cfgPath;
    float saveAt = -1f;
    readonly Toast toast = new Toast("FlightHUD", 1);   // 메시지 1번 줄
    CfgWatcher watcher;
    FlightHudGui hudGui;
    FtLabelMask labelMask;

    // ---------------- 수명 ----------------

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(this); return; }
        instance = this;
        if (transform.parent == null) DontDestroyOnLoad(gameObject);
        hudGui = gameObject.AddComponent<FlightHudGui>();
        hudGui.Owner = this;
    }

    void Start()
    {
        dir = Path.Combine(Application.persistentDataPath, "FlightHUD");
        cfgPath = Path.Combine(dir, "flighthud.cfg");
        bool fresh = false;
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            fresh = !File.Exists(cfgPath);
        }
        catch (Exception e) { Show("folder error " + e.Message); }
        watcher = new CfgWatcher(cfgPath);
        if (LoadConfig() && (fresh || cfgVersion != Version)) SaveConfig();   // 새 키를 cfg 에 써 둔다
    }

    void OnEnable()
    {
        Camera.onPreCull += OnCamPreCull;
        Camera.onPostRender += OnCamPostRender;
        SubscribePlannerEvents();
        if (instance == this) routePass = StartCoroutine(RenderRoute());
    }

    void OnDisable()
    {
        labelMask?.Reset();
        Camera.onPreCull -= OnCamPreCull;
        Camera.onPostRender -= OnCamPostRender;
        UnsubscribePlannerEvents();
        if (routePass != null) StopCoroutine(routePass);
        routePass = null;
        ResetPlanner();
        ClearMap();
        DisposeWeatherResources();
        DisposeGlitchResources();
        if (markerMaterial != null) Destroy(markerMaterial);
        stockMarkers = null;
        incomingMarkers = null;
        blocker.Destroy();
        GameKeyboard.Release();
        ReleaseNavigation();
        btn.DestroyVr();
        win.DestroyVr();
        hmdMesh.Clear();
    }

    void OnDestroy()
    {
        if (instance != this) return;
        if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); }
        blocker.Destroy();
        GameKeyboard.Release();
        if (matTop != null) Destroy(matTop);
        if (matDepth != null) Destroy(matDepth);
        DisposeWeatherResources();
        DisposeGlitchResources();
        DisposeHmd();
        ReleaseNavigation();
        btn.DestroyVr();
        win.DestroyVr();
        if (hudGui != null) Destroy(hudGui);
        instance = null;
    }

    void Show(string s) { toast.Show(s, 4f); }

    void MarkDirty() { saveAt = Time.realtimeSinceStartup + 0.5f; }

    void FlushSave() { if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); } }

    // ---------------- 설정 파일 ----------------

    string cfgVersion = "";

    bool LoadConfig()
    {
        var shared = new CommonSettings();
        var outside = new Settings();
        var inside = new Settings { DrawBehind = false };
        var head = NewHmdSettings();
        Settings section = null;
        bool hasSections = false, legacyCockpit = false;
        cfgVersion = "";
        bool fadeSeen = false;
        bool? outsideEdges = null, insideEdges = null;
        try
        {
            if (watcher != null) watcher.Mark();
            if (File.Exists(cfgPath))
            {
                foreach (var raw in File.ReadAllLines(cfgPath))
                {
                    string line = raw;
                    if (line.StartsWith("# FlightHUD "))
                    {
                        var parts = line.Split(' ');
                        if (parts.Length > 2) cfgVersion = parts[2];
                    }
                    int hash = line.IndexOf('#');
                    if (hash >= 0) line = line.Substring(0, hash);
                    line = line.Trim();
                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        hasSections = true;
                        section = line.Equals("[external]", StringComparison.OrdinalIgnoreCase) ? outside :
                                  line.Equals("[cockpit]", StringComparison.OrdinalIgnoreCase) ? inside :
                                  line.Equals("[hmd]", StringComparison.OrdinalIgnoreCase) ? head : null;
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "fade") fadeSeen = true;
                    if (k == "fadeedges")
                    {
                        if (section == head) head.FadeEdges = B(v);
                        else if (section == inside) insideEdges = B(v);
                        else if (section == outside || !hasSections) outsideEdges = B(v);
                        continue;
                    }
                    try
                    {
                        if (section != null) SetKey(section, k, v);
                        else if (!hasSections)
                        {
                            if (k == "showincockpit") legacyCockpit = B(v);
                            else if (!SetCommonKey(shared, k, v)) SetKey(outside, k, v);
                        }
                    }
                    catch (Exception) { Show("bad cfg line: " + raw); }
                }
            }
        }
        catch (Exception e)
        {
            Show("cfg read failed " + e.Message);
            return false;
        }
        // 1.0 의 fade 기본값(켜짐)은 1.1 에서 기체 뒤 그리기로 대신하므로 끈다
        if (fadeSeen && cfgVersion == "1.0") outside.Fade = false;
        outside.FadeEdges = outsideEdges ?? outside.AvoidGameUi;
        inside.FadeEdges = insideEdges ?? inside.AvoidGameUi;
        if (!hasSections && File.Exists(cfgPath))
        {
            inside = outside.Copy();
            inside.Visible = legacyCockpit;
        }
        common = shared;
        external = outside;
        cockpit = inside;
        hmd = head;
        nextUnitCheck = 0f;
        return true;
    }

    static bool SetCommonKey(CommonSettings s, string k, string v)
    {
        switch (k)
        {
            case "enabled":
            case "hud": s.HudOn = B(v); break;   // hud = 1.3 이전 이름
            case "uiscale": s.UiScale = F(v); break;
            case "button": s.ShowButton = B(v); break;
            case "buttonpos": s.ButtonPos = Cfg.ButtonPos(v); break;
            case "key_menu": s.KeyMenu = Keys.Parse(v); break;
            case "key_button": s.KeyButton = Keys.Parse(v); break;
            case "key_hud": s.KeyHud = Keys.Parse(v); break;
            case "classictext": s.ClassicText = B(v); break;
            case "togglekey": if (v.Length > 0) s.KeyHud = Keys.Parse(v); break;   // 1.3 이전 이름. 1.3 은 빈 값(= 없음)을 썼으므로 비어 있으면 새 기본값(숫자패드 *)을 쓴다

            case "buttonx": { float x = F(v); if (x >= 0f) s.ButtonPos = new Vector2(Mathf.Clamp01(x), Mathf.Max(0f, s.ButtonPos.y)); } break;   // 1.3 이전
            case "buttony": { float y = F(v); if (y >= 0f) s.ButtonPos = new Vector2(Mathf.Max(0f, s.ButtonPos.x), Mathf.Clamp01(y)); } break;
            default: return false;
        }
        return true;
    }

    static void SetKey(Settings s, string k, string v)
    {
        switch (k)
        {
            case "visible": s.Visible = B(v); break;
            case "hideftlabels": s.HideFtLabels = B(v); break;
            case "hidewithui": s.HideWithUi = B(v); break;
            case "keepmarkers": s.KeepMarkers = B(v); break;
            case "incoming": s.Incoming = B(v); break;
            case "units":
                v = v.ToLowerInvariant();
                s.Units = v == "metric" ? 1 : v == "aviation" ? 2 : 0;
                break;
            case "ladder": s.Ladder = B(v); break;
            case "compass": s.Compass = B(v); break;
            case "boresight": s.Boresight = B(v); break;
            case "fpm": s.Fpm = B(v); break;
            case "speedcolumn": s.SpeedColumn = B(v); break;
            case "fuel": s.Fuel = B(v); break;
            case "throttle": s.Throttle = B(v); break;
            case "activationgroups": s.ActivationGroups = B(v); break;
            case "altcolumn": s.AltColumn = B(v); break;
            case "headingtape": s.HeadingTape = B(v); break;
            case "weaponpanel": s.WeaponPanel = B(v); break;
            case "minimap": s.Minimap = B(v); break;
            case "mapheadingup": s.MapHeadingUp = B(v); break;
            case "mapairports": s.MapAirports = B(v); break;
            case "maptraffic": s.MapTraffic = B(v); break;
            case "mapwxr": s.MapWxr = B(v); break;
            case "maprange": s.MapRange = MapRanges[RangeIndex(F(v))]; break;
            case "mapsize": s.MapSize = Mathf.Clamp(F(v), 0.6f, 1.5f); break;
            case "lockcircle": s.LockCircle = B(v); break;
            case "hidewidecircles": s.HideWideCircles = B(v); break;
            case "circlecutoff": s.CircleCutoff = Mathf.Clamp(F(v), 1f, 180f); break;
            case "ladderstep": s.LadderStep = Mathf.Clamp(F(v), 5f, 30f); break;
            case "drawbehind": s.DrawBehind = B(v); break;
            case "fade": s.Fade = B(v); break;
            case "faderadius": s.FadeRadius = Mathf.Clamp(F(v), 0.05f, 0.45f); break;
            case "fadealpha": s.FadeAlpha = Mathf.Clamp01(F(v)); break;
            case "avoidgameui": s.AvoidGameUi = B(v); break;
            case "hudscale": s.HudScale = Mathf.Clamp(F(v), 0.5f, 2f); break;
            case "colspread": s.ColSpread = Mathf.Clamp(F(v), 0.2f, 0.8f); break;
            case "coly": s.ColY = Mathf.Clamp(F(v), 0.2f, 0.75f); break;
            case "tapey": s.TapeY = Mathf.Clamp(F(v), 0.03f, 0.3f); break;
            case "color": s.Color = Col(v); break;
            case "pullupcolor": s.PullColor = Col(v); break;
            case "stallcolor": s.StallColor = Col(v); break;
            case "outline": s.Outline = B(v); break;
            case "warnstall": s.WarnStall = B(v); break;
            case "stallaoa": s.StallAoa = Mathf.Clamp(F(v), 5f, 60f); break;
            case "stallspeed": s.StallSpeed = Mathf.Clamp(F(v), 0f, 120f); break;
            case "warnground": s.WarnGround = B(v); break;
            case "groundtime": s.GroundTime = Mathf.Clamp(F(v), 1f, 20f); break;
            case "hmdfov": s.HmdFov = Mathf.Clamp(F(v), 40f, 100f); break;
            case "hmddistance": s.HmdDistance = Mathf.Clamp(F(v), 2f, 60f); break;

        }
    }

    void SaveConfig()
    {
        try
        {
            var s = common;
            var sb = new StringBuilder();
            sb.AppendLine(Cfg.Header("FlightHUD", Version, "Changed by the in-game menu (HUD button); you can also edit and save, changes apply within 1 second."));
            sb.AppendLine("# ---- common settings (same names in ViewDistance, FlightHUD and RefModel) ----");
            Cfg.Line(sb, "enabled", Bs(s.HudOn), "show the HUD");
            Cfg.Line(sb, "uiscale", s.UiScale.ToString("0.##", IC), "menu size, 0 = auto (by screen height, 2 on 4K), or 0.5 - 4");
            Cfg.Line(sb, "button", Bs(s.ShowButton), "on-screen HUD button that opens the menu (drag it to move)");
            Cfg.Line(sb, "buttonpos", Cfg.V2s(s.ButtonPos), "button position as a fraction of the screen from the top-left, -1, -1 = default slot");
            Cfg.Line(sb, "key_menu", Cfg.KeyName(s.KeyMenu), "hotkeys: Unity KeyCode names or None. They only work when no Ctrl/Shift/Alt is held and nothing is being typed");
            Cfg.Line(sb, "key_button", Cfg.KeyName(s.KeyButton), "show/hide the on-screen button (the same key in all of these mods)");
            sb.AppendLine("# ---- FlightHUD ----");
            Cfg.Line(sb, "key_hud", Cfg.KeyName(s.KeyHud), "show/hide the HUD (KeypadMultiply = numpad *)");
            Cfg.Line(sb, "classictext", Bs(s.ClassicText), "true = draw HUD text the 1.22 way (OnGUI labels), to compare with the 1.23 text renderer");
            WriteProfile(sb, "external", external);
            WriteProfile(sb, "cockpit", cockpit);
            WriteProfile(sb, "hmd", hmd);
            File.WriteAllText(cfgPath, sb.ToString(), new UTF8Encoding(false));
            cfgVersion = Version;
            if (watcher != null) watcher.Mark();
        }
        catch (Exception e) { Show("cfg save failed " + e.Message); }
    }

    static void WriteProfile(StringBuilder sb, string name, Settings s)
    {
        sb.AppendLine();
        if (name == "hmd") sb.AppendLine("# VR headset (SimplePlanes VR or VR mode): the HUD is drawn in 3D in front of your head");
        sb.AppendLine("[" + name + "]");
        if (name == "hmd")
        {
            sb.AppendLine("hmdfov = " + s.HmdFov.ToString(IC) + "   # vertical field of view of the HUD area, 40 to 100 degrees");
            sb.AppendLine("hmddistance = " + s.HmdDistance.ToString(IC) + "   # distance of the HUD from your eyes, 2 to 60 m");
        }
        sb.AppendLine("visible = " + Bs(s.Visible));
        sb.AppendLine("hideftlabels = " + Bs(s.HideFtLabels) + "   # hide dynamic player aircraft labels while this HUD is visible");
        sb.AppendLine("hidewithui = " + Bs(s.HideWithUi) + "   # hide in screenshot mode, while a game dialog is open, or while the game menu / settings panel is open");
        sb.AppendLine("keepmarkers = " + Bs(s.KeepMarkers) + "   # keep stock markers, gun lead and WARNING / LOCKED when the game UI is hidden");
        sb.AppendLine("incoming = " + Bs(s.Incoming) + "   # show incoming missile markers");
        sb.AppendLine("units = " + (s.Units == 1 ? "metric" : s.Units == 2 ? "aviation" : "game") + "   # game | metric (km/h, m, m/s) | aviation (kt, ft, ft/min)");
        sb.AppendLine("ladder = " + Bs(s.Ladder) + "   # horizon ring and pitch ladder (+-90 degrees shown as dots)");
        sb.AppendLine("compass = " + Bs(s.Compass) + "   # heading marks on the horizon ring");
        sb.AppendLine("boresight = " + Bs(s.Boresight) + "   # nose direction cross");
        sb.AppendLine("fpm = " + Bs(s.Fpm) + "   # flight path marker (always drawn on top)");
        sb.AppendLine("speedcolumn = " + Bs(s.SpeedColumn));
        sb.AppendLine("fuel = " + Bs(s.Fuel));
        sb.AppendLine("throttle = " + Bs(s.Throttle));
        sb.AppendLine("activationgroups = " + Bs(s.ActivationGroups) + "   # box active groups 1-8");
        sb.AppendLine("altcolumn = " + Bs(s.AltColumn));
        sb.AppendLine("headingtape = " + Bs(s.HeadingTape));
        sb.AppendLine("weaponpanel = " + Bs(s.WeaponPanel) + "   # current mode weapon list and gun status");
        sb.AppendLine("minimap = " + Bs(s.Minimap));
        sb.AppendLine("mapheadingup = " + Bs(s.MapHeadingUp) + "   # false keeps north at the top");
        sb.AppendLine("maprange = " + s.MapRange.ToString(IC) + "   # 0 = AUTO, or 2/5/10/20/40/80 km from center to edge");
        sb.AppendLine("mapsize = " + s.MapSize.ToString(IC) + "   # 0.6 to 1.5");
        sb.AppendLine("mapairports = " + Bs(s.MapAirports));
        sb.AppendLine("maptraffic = " + Bs(s.MapTraffic));
        sb.AppendLine("mapwxr = " + Bs(s.MapWxr) + "   # weather radar overlay (storm cells & wind flow from weather mods)");
        sb.AppendLine("lockcircle = " + Bs(s.LockCircle) + "   # add a circle when the game is not drawing one");
        sb.AppendLine("hidewidecircles = " + Bs(s.HideWideCircles) + "   # hide FlightHUD circles at or above circlecutoff");
        sb.AppendLine("circlecutoff = " + s.CircleCutoff.ToString(IC) + "   # degrees, 1 to 180 inclusive");
        sb.AppendLine("ladderstep = " + s.LadderStep.ToString(IC) + "   # degrees between pitch ladder bars");
        sb.AppendLine("drawbehind = " + Bs(s.DrawBehind) + "   # true: horizon, ladder and boresight are hidden behind the aircraft; false: drawn on top");
        sb.AppendLine("fade = " + Bs(s.Fade) + "   # fade far-field lines around the aircraft (flight path marker excluded)");
        sb.AppendLine("faderadius = " + s.FadeRadius.ToString(IC) + "   # fraction of screen height");
        sb.AppendLine("fadealpha = " + s.FadeAlpha.ToString(IC) + "   # opacity inside the faded area");
        sb.AppendLine("avoidgameui = " + Bs(s.AvoidGameUi) + "   # clip HUD lines at the visible instrument panel");
        sb.AppendLine("fadeedges = " + Bs(s.FadeEdges) + "   # fade near left and right screen edges");
        sb.AppendLine("hudscale = " + s.HudScale.ToString(IC) + "   # size of text and symbols");
        sb.AppendLine("colspread = " + s.ColSpread.ToString(IC) + "   # side column distance from screen center, fraction of screen height");
        sb.AppendLine("coly = " + s.ColY.ToString(IC) + "   # side column height, fraction of screen height from the top");
        sb.AppendLine("tapey = " + s.TapeY.ToString(IC) + "   # heading tape height, fraction of screen height from the top");
        sb.AppendLine("color = " + Cs(s.Color) + "   # HUD color: r, g, b, opacity (0-1)");
        sb.AppendLine("pullupcolor = " + Cs(s.PullColor) + "   # PULL UP warning color");
        sb.AppendLine("stallcolor = " + Cs(s.StallColor) + "   # STALL warning color");
        sb.AppendLine("outline = " + Bs(s.Outline) + "   # dark outline behind lines and text");
        sb.AppendLine("warnstall = " + Bs(s.WarnStall));
        sb.AppendLine("stallaoa = " + s.StallAoa.ToString(IC) + "   # degrees");
        sb.AppendLine("stallspeed = " + s.StallSpeed.ToString(IC) + "   # true airspeed in m/s, 0 = off");
        sb.AppendLine("warnground = " + Bs(s.WarnGround));
        sb.AppendLine("groundtime = " + s.GroundTime.ToString(IC) + "   # PULL UP when terrain or sea is closer than this many seconds along the flight path");
    }

    static float F(string s)
    {
        float value = float.Parse(s.Trim(), IC);
        if (float.IsNaN(value) || float.IsInfinity(value)) throw new FormatException("Invalid number");
        return value;
    }
    static bool B(string s) { s = s.Trim().ToLowerInvariant(); return s == "true" || s == "1" || s == "yes" || s == "on"; }
    static string Bs(bool b) { return b ? "true" : "false"; }
    static Color Col(string s) { return Cfg.Col(s); }
    static string Cs(Color c) { return string.Format(IC, "{0:0.###}, {1:0.###}, {2:0.###}, {3:0.###}", c.r, c.g, c.b, c.a); }

    // ---------------- SimplePlanes 내부 (리플렉션) ----------------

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

    bool reflected;
    PropertyInfo pCurrentLevel, pPlayerAircraft;
    PropertyInfo pCamMgrInstance, pCamMgrMain, pCamMgrController;
    PropertyInfo pUiHidden, pAnyDialogs;
    PropertyInfo pGameInstance, pGameSettings, pUnitSystem;
    FieldInfo fPlaneCamera;
    Type guiScriptType;
    FieldInfo fMenuFlyout, fSettingsFlyout;
    PropertyInfo pFlyoutShown;

    void Reflect()
    {
        if (reflected) return;
        reflected = true;
        var missing = new List<string>();
        var level = FindType("Assets.Scripts.Levels.LevelBase");
        if (level != null)
        {
            pCurrentLevel = level.GetProperty("CurrentLevel", AnyStatic);
            pPlayerAircraft = level.GetProperty("PlayerControlledAircraft", AnyInst);
            mapStarts = level.GetMethod("GetAllStartingLocations", AnyStatic, null, Type.EmptyTypes, null);
        }
        if (pCurrentLevel == null || pPlayerAircraft == null) missing.Add("LevelBase");
        var camMgr = FindType("Assets.Scripts.Levels.Camera.CameraManagerScript");
        if (camMgr != null)
        {
            fPlaneCamera = camMgr.GetField("_planeCamera", AnyInst);
            pCamMgrInstance = camMgr.GetProperty("Instance", AnyStatic);
            pCamMgrMain = camMgr.GetProperty("MainCamera", AnyInst);
            pCamMgrController = camMgr.GetProperty("Controller", AnyInst);
            if (pCamMgrController != null)
            {
                pStockCircle = pCamMgrController.PropertyType.GetProperty("AllowMissileLocking", AnyInst);
                pVantage = pCamMgrController.PropertyType.GetProperty("CameraVantage", AnyInst);
                if (pVantage != null)
                {
                    pUseVantage = pVantage.PropertyType.GetProperty("EnableMissileLocking", AnyInst);
                    pVantageTransform = pVantage.PropertyType.GetProperty("TransformToTrack", AnyInst);
                }
            }
        }
        if (pCamMgrInstance == null || pCamMgrMain == null) missing.Add("CameraManagerScript");
        guiScriptType = FindType("Assets.Scripts.Airport.GuiScript");
        if (guiScriptType != null)
        {
            pUiHidden = guiScriptType.GetProperty("UIHidden", AnyStatic);
            fMenuFlyout = guiScriptType.GetField("_menuFlyout", AnyInst);
            fSettingsFlyout = guiScriptType.GetField("_settingsFlyout", AnyInst);
        }
        var flyout = FindType("Assets.Scripts.Gui.FlyoutScript");
        if (flyout != null) pFlyoutShown = flyout.GetProperty("IsShown", AnyInst);
        var dlg = FindType("Assets.Scripts.Gui.DialogBase");
        if (dlg != null) pAnyDialogs = dlg.GetProperty("AnyDialogsOpen", AnyStatic);
        if (pUiHidden == null || pAnyDialogs == null) missing.Add("GuiScript/DialogBase");
        if (fMenuFlyout == null || pFlyoutShown == null) missing.Add("menu flyout");
        var game = FindType("Assets.Game.Game");
        if (game != null)
        {
            pGameInstance = game.GetProperty("Instance", AnyStatic);
            pGameSettings = game.GetProperty("Settings", AnyInst);
        }
        var gs = FindType("Assets.Game.Settings.GameSettings");
        if (gs != null) pUnitSystem = gs.GetProperty("UnitSystem", AnyInst);
        if (pGameInstance == null || pGameSettings == null || pUnitSystem == null) missing.Add("UnitSystem");
        if (missing.Count > 0) Show("game internals not found: " + string.Join(", ", missing.ToArray()));
    }

    static object GetStatic(PropertyInfo p)
    {
        if (p == null) return null;
        try { return p.GetValue(null, null); } catch (Exception) { return null; }
    }

    static object GetInst(PropertyInfo p, object o)
    {
        if (p == null || o == null) return null;
        try { return p.GetValue(o, null); } catch (Exception) { return null; }
    }

    static bool Alive(object o)
    {
        if (o == null) return false;
        var u = o as UnityEngine.Object;
        return !ReferenceEquals(u, null) ? u != null : true;
    }

    IAircraftScript FindAircraft()
    {
        object lvl = GetStatic(pCurrentLevel);
        if (!Alive(lvl)) return null;
        object a = GetInst(pPlayerAircraft, lvl);
        if (!Alive(a)) return null;
        return a as IAircraftScript;
    }

    Camera FindCamera(out bool isCockpitView)
    {
        isCockpitView = false;
        object mgr = GetStatic(pCamMgrInstance);
        if (Alive(mgr))
        {
            object ctrl = GetInst(pCamMgrController, mgr);
            if (ctrl != null)
            {
                string n = ctrl.GetType().Name;
                isCockpitView = n.IndexOf("Cockpit", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("FirstPerson", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            var c = GetInst(pCamMgrMain, mgr) as Camera;
            if (c != null && c.isActiveAndEnabled) return c;
        }
        return null;
    }

    // 스크린샷 모드 또는 게임 대화상자 (이때는 HUD 버튼·메뉴도 숨긴다)
    bool ScreenshotModeOrDialog()
    {
        object h = GetStatic(pUiHidden);
        if (h is bool && (bool)h) return true;
        object d = GetStatic(pAnyDialogs);
        return d is bool && (bool)d;
    }

    UnityEngine.Object guiScript;
    float nextGuiFind;

    bool GameMenuOpen()
    {
        if (guiScriptType == null || fMenuFlyout == null || pFlyoutShown == null) return false;
        FindGui();
        if (guiScript == null) return false;
        return FlyoutOpen();
    }

    void FindGui()
    {
        if (guiScriptType == null) return;
        if (guiScript == null && Time.realtimeSinceStartup >= nextGuiFind)
        {
            nextGuiFind = Time.realtimeSinceStartup + 1f;
            guiScript = FindObjectOfType(guiScriptType);
        }
    }

    bool FlyoutOpen()
    {
        try
        {
            object m = fMenuFlyout.GetValue(guiScript);
            object sh = m != null ? pFlyoutShown.GetValue(m, null) : null;
            if (sh is bool && (bool)sh) return true;
            object st = fSettingsFlyout != null ? fSettingsFlyout.GetValue(guiScript) : null;
            sh = st != null ? pFlyoutShown.GetValue(st, null) : null;
            return sh is bool && (bool)sh;
        }
        catch (Exception) { return false; }
    }

    // ---------------- 단위 ----------------

    float spdF = 3.6f, altF = 1f, vsF = 1f;       // 현재 시점 프로필의 단위 (HUD 표시)
    string spdU = "km/h", altU = "m", vsU = "m/s";
    bool vsWhole;
    float gameSpdF = 3.6f, gameAltF = 1f;         // 게임 설정 단위 (units = game 일 때)
    string gameSpdU = "km/h", gameAltU = "m";
    float nextUnitCheck;

    void UpdateUnits()
    {
        if (Time.realtimeSinceStartup < nextUnitCheck) return;
        nextUnitCheck = Time.realtimeSinceStartup + 2f;
        ReadGameUnits();
        float sf, af;
        string su, au;
        UnitsFor(cfg.Units, out sf, out su, out af, out au);
        SetUnits(sf, su, af, au);
    }

    // units: 0 game, 1 metric, 2 aviation. 메뉴는 편집 중인 탭의 프로필로 부른다.
    void UnitsFor(int units, out float sf, out string su, out float af, out string au)
    {
        if (units == 1) { sf = 3.6f; su = "km/h"; af = 1f; au = "m"; }
        else if (units == 2) { sf = 1.943844f; su = "kt"; af = 3.28084f; au = "ft"; }
        else { sf = gameSpdF; su = gameSpdU; af = gameAltF; au = gameAltU; }
    }

    void ReadGameUnits()
    {
        try
        {
            object game = GetStatic(pGameInstance);
            object settings = GetInst(pGameSettings, game);
            object us = GetInst(pUnitSystem, settings);
            var units = GetInst(us != null ? us.GetType().GetProperty("Units", AnyInst) : null, us) as IDictionary;
            if (units != null)
            {
                float sf = 0f, af = 0f;
                string su = null, au = null;
                foreach (DictionaryEntry e in units)
                {
                    string key = e.Key.ToString();
                    if (key != "Speed" && key != "ShortDistance") continue;
                    var ut = e.Value.GetType();
                    float f = Convert.ToSingle(ut.GetProperty("Factor", AnyInst).GetValue(e.Value, null), IC);
                    string ab = Convert.ToString(ut.GetProperty("Abbreviation", AnyInst).GetValue(e.Value, null), IC);
                    if (key == "Speed") { sf = f; su = ab; } else { af = f; au = ab; }
                }
                if (sf > 0f && af > 0f)
                {
                    gameSpdF = sf; gameSpdU = (su ?? "").Trim();
                    gameAltF = af; gameAltU = (au ?? "").Trim();
                    return;
                }
            }
        }
        catch (Exception) { }
        gameSpdF = 3.6f; gameSpdU = "km/h"; gameAltF = 1f; gameAltU = "m";
    }

    void SetUnits(float sf, string su, float af, string au)
    {
        spdF = sf; spdU = su; altF = af; altU = au;
        VsUnits(af, au, out vsF, out vsU, out vsWhole);
    }

    // 피트 단위면 수직속도는 ft/min, 그 밖에는 (고도 단위)/s
    static void VsUnits(float af, string au, out float vf, out string vu, out bool whole)
    {
        if (au.IndexOf("ft", StringComparison.OrdinalIgnoreCase) >= 0) { vf = af * 60f; vu = "fpm"; whole = true; }
        else { vf = af; vu = au + "/s"; whole = false; }
    }

    // ---------------- 비행 데이터 ----------------

    const int GroundMask = 9437200;   // 게임 AltitudeAgl 레이캐스트와 같은 마스크 (지형·물 레이어)
    const float FarDist = 5000f;

    IAircraftScript ac;
    Transform cockpitT;
    bool cockpitView;
    bool haveData;
    Vector3 vel, cockpitPos;
    float tas, gsH, accel, alt, agl, aoa, aos, vs, heading;
    float gLoad = 1f;
    Vector3 lastVel;
    bool stall, pullUp;
    float lastTas = -1f;
    float nextFind;

    void Update()
    {
        if (saveAt >= 0f && Time.realtimeSinceStartup >= saveAt) { saveAt = -1f; SaveConfig(); }
        Reflect();
        if (saveAt < 0f && watcher != null && watcher.Changed()) { if (LoadConfig()) Show("cfg reloaded"); }
        GameKeyboard.Update();
        // 공용 규칙: 수정키 없이, 글자 입력 중이 아닐 때만 (Keys.Blocked)
        if (!worldOpen && Application.isFocused && !Keys.Blocked())
        {
            if (Keys.Pressed(common.KeyHud)) { common.HudOn = !common.HudOn; Show(common.HudOn ? "HUD on" : "HUD off"); MarkDirty(); }
            if (Keys.Pressed(common.KeyMenu)) ToggleMenu();
            if (Keys.Pressed(common.KeyButton))
            {
                common.ShowButton = !common.ShowButton;
                Show(common.ShowButton ? "screen button on" : "screen button off (" + Keys.Label(common.KeyButton) + " to show)");
                MarkDirty();
                // Insert 는 열린 메뉴도 버튼과 같이 숨기고, 다시 누르면 다시 연다 (Kit 1.6)
                bool wasOpen = win.Open;
                win.FollowButton(common.ShowButton);
                if (wasOpen && !win.Open) FlushSave();
            }
        }
        ReadFlightData();
        FindCameras();
        // 메뉴 탭은 시점이 바뀔 때 그 시점의 탭으로 옮긴다. 그 사이에는 사용자가 고른 탭을 유지한다.
        int view = hmdView ? 2 : cockpitView ? 1 : 0;
        if (view != tabView) { tabView = view; menuTab = view; }
        UpdateUnits();
        UpdateExternalGlitch();
        UpdateExternalWeather();
        if (haveData) UpdateWarnings();
        UpdateMap();
        UpdatePlanner();
    }

    bool InLevel()
    {
        try
        {
            var gs = FlightHudServiceProvider.Instance.GameState;
            return gs != null && gs.IsInLevel;
        }
        catch (Exception) { return false; }
    }

    bool InFlight()
    {
        try
        {
            var gs = FlightHudServiceProvider.Instance.GameState;
            return gs != null && gs.IsInLevel && !gs.IsInDesigner;
        }
        catch (Exception) { return false; }
    }

    void ReadFlightData()
    {
        haveData = false;
        if (!InLevel()) { ClearExternalGlitch(); ClearExternalWeatherRadar(); ac = null; cockpitT = null; incomingMarkers = null; lastTas = -1f; return; }
        if (!Alive(ac) || Time.realtimeSinceStartup >= nextFind)
        {
            nextFind = Time.realtimeSinceStartup + 0.5f;
            var a = FindAircraft();
            if (!ReferenceEquals(a, ac))
            {
                ClearExternalGlitch();
                route.Restart();
                ac = a;
                lastTas = -1f;
                accel = vs = 0f;
                gLoad = 1f;
                nextBounds = 0f;
            }
        }
        if (!Alive(ac)) return;
        try
        {
            var mc = ac.MainCockpit as Component;
            cockpitT = mc != null ? mc.transform : null;
            if (cockpitT == null) return;

            vel = ac.Velocity;
            Vector3 air = vel - ac.WindVelocity;
            tas = air.magnitude;
            gsH = new Vector2(vel.x, vel.z).magnitude;
            alt = ac.Altitude;
            agl = ac.AltitudeAgl;
            cockpitPos = cockpitT.position;
            Vector3 la = cockpitT.InverseTransformDirection(air);
            aoa = tas > 0.5f ? Mathf.Atan2(-la.y, la.z) * Mathf.Rad2Deg : 0f;
            aos = tas > 0.5f ? Mathf.Atan2(la.x, la.z) * Mathf.Rad2Deg : 0f;
            Vector3 f = cockpitT.forward;
            heading = Mathf.Repeat(Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg, 360f);
            haveData = true;
        }
        catch (Exception e)
        {
            Show("flight data error " + e.GetType().Name + ": " + e.Message);
            ac = null;
            return;
        }
    }

    // 속도 변화율, G, 수직속도는 물리 프레임마다 부드럽게 (Update 마다 하면 물리 갱신이 없는 프레임에서 0 이 섞인다)
    void FixedUpdate()
    {
        if (!haveData || !Alive(ac) || cockpitT == null) return;
        float dt = Time.fixedDeltaTime;
        if (dt <= 0f) return;
        Vector3 v;
        float t;
        try { v = ac.Velocity; t = (v - ac.WindVelocity).magnitude; }
        catch (Exception) { return; }
        if (lastTas >= 0f)   // 직전 표본이 있음 (lastVel 도 유효)
        {
            float raw = (t - lastTas) / dt;
            accel = Mathf.Lerp(accel, raw, 1f - Mathf.Exp(-dt / 0.35f));
            Vector3 a = (v - lastVel) / dt;
            float nz = Vector3.Dot(cockpitT.up, a - Physics.gravity) / 9.81f;
            gLoad = Mathf.Lerp(gLoad, nz, 1f - Mathf.Exp(-dt / 0.15f));
        }
        lastTas = t;
        lastVel = v;
        vs = Mathf.Lerp(vs, v.y, 1f - Mathf.Exp(-dt / 0.15f));
    }

    void UpdateWarnings()
    {
        bool airborne = agl > 3f;
        stall = cfg.WarnStall && airborne && tas > 5f &&
                (aoa > cfg.StallAoa || (cfg.StallSpeed > 0f && tas < cfg.StallSpeed));

        pullUp = false;
        float spd = vel.magnitude;
        if (!cfg.WarnGround || spd < 15f || agl < 1.5f) return;
        Vector3 dirV = vel / spd;
        float range = spd * cfg.GroundTime;
        float fpa = Mathf.Asin(Mathf.Clamp(dirV.y, -1f, 1f)) * Mathf.Rad2Deg;
        float tImpact = float.PositiveInfinity;
        bool steep = false;
        RaycastHit hit;
        if (Physics.Raycast(cockpitPos, dirV, out hit, range, GroundMask, QueryTriggerInteraction.Ignore))
        {
            tImpact = hit.distance / spd;
            steep = hit.normal.y < 0.75f;
        }
        // 바다는 콜라이더가 없을 수 있어서 해수면 높이로 따로 계산한다 (floating origin 기준 해수면).
        float? sea = null;
        try { sea = FlightHudServiceProvider.Instance.GameWorld.FloatingOriginSeaLevel; } catch (Exception) { }
        if (sea.HasValue && vel.y < -0.1f)
        {
            float h = cockpitPos.y - sea.Value;
            if (h > 0f)
            {
                float t = h / -vel.y;
                if (t < tImpact) { tImpact = t; steep = false; }
            }
        }
        // 완만한 강하(착륙 접근 -3도 등)는 경고하지 않는다. 급경사 지형(산, 벽)은 수평 비행이어도 경고.
        pullUp = tImpact < cfg.GroundTime && (fpa < -6f || steep);
    }

    // ---------------- 카메라 ----------------
    // MainCamera: 먼 세계 (near 100 m). CameraPlane: 같은 리그의 가까운 카메라 (기체 포함, far 100 m), MainCamera 다음에 그린다.

    Camera mainCam, planeCam;
    float nextPlaneFind;

    void FindCameras()
    {
        // VR: 게임 MainCamera 는 꺼진 평면 카메라다. XR 카메라를 쓰고 VR 프로필로 그린다 (FlightHudHmd.cs).
        bool headset = GameUi.HmdActive;
        if (headset != hmdView)
        {
            hmdView = headset;
            nextUnitCheck = 0f;
            hmdMesh.Clear();
        }
        if (!haveData)
        {
            mainCam = null;
            planeCam = null;
            if (cockpitView) nextUnitCheck = 0f;
            cockpitView = false;
            return;
        }
        if (hmdView)
        {
            if (!cockpitView) nextUnitCheck = 0f;
            cockpitView = true;
            Camera main = GameUi.ActiveMainCamera, near = GameUi.ActivePlaneCamera;
            mainCam = main != null && main.isActiveAndEnabled ? main : null;
            planeCam = near != null && near != mainCam && near.isActiveAndEnabled ? near : null;
            return;
        }
        bool cv;
        var c = FindCamera(out cv);
        if (cv != cockpitView) nextUnitCheck = 0f;
        cockpitView = cv;
        if (c != mainCam) { mainCam = c; planeCam = null; nextPlaneFind = 0f; }
        if (mainCam != null && planeCam == null && Time.realtimeSinceStartup >= nextPlaneFind)
        {
            nextPlaneFind = Time.realtimeSinceStartup + 1f;
            object manager = GetStatic(pCamMgrInstance);
            if (fPlaneCamera != null && Alive(manager))
                planeCam = fPlaneCamera.GetValue(manager) as Camera;
            if (planeCam != null) return;
            var p = mainCam.transform.parent;
            var t = p != null ? p.Find("CameraPlane") : null;
            planeCam = t != null ? t.GetComponent<Camera>() : null;
        }
    }

    bool PlaneCamUsable { get { return planeCam != null && planeCam.isActiveAndEnabled; } }

    // 기체 크기 (조종석 기준 중심 + 반지름). 기체 바로 뒤 깊이를 정하는 데 쓴다.
    Transform acRoot;
    Vector3 acCenterLocal;
    float acRadius = 20f;
    float nextBounds;

    void UpdateAircraftBounds()
    {
        if (cockpitT == null) return;
        if (Time.realtimeSinceStartup < nextBounds && acRoot == cockpitT.root) return;
        nextBounds = Time.realtimeSinceStartup + 1f;
        acRoot = cockpitT.root;
        bool any = false;
        Bounds b = new Bounds();
        foreach (var col in acRoot.GetComponentsInChildren<Collider>(false))
        {
            if (col == null || col.isTrigger || !col.enabled) continue;
            if (!any) { b = col.bounds; any = true; }
            else b.Encapsulate(col.bounds);
        }
        if (!any) { acCenterLocal = Vector3.zero; acRadius = 20f; return; }
        acCenterLocal = cockpitT.InverseTransformPoint(b.center);
        acRadius = Mathf.Min(b.extents.magnitude, 500f);
    }

    // ---------------- 그리기 ----------------

    struct Seg { public Vector2 A, B; public float W, InvZA, InvZB; public Color CA, CB; }
    struct Lbl { public Vector2 P; public string S; public int Size; public TextAnchor Anchor; public Color C; public float MaxWidth, InvZ; public bool Far; }

    readonly List<Seg> farSegs = new List<Seg>(2048);   // 원거리 요소 (기체 뒤 모드면 깊이 테스트)
    readonly List<Seg> topSegs = new List<Seg>(256);    // 항상 맨 앞 (FPM, 칼럼, 테이프)
    readonly List<Lbl> lbls = new List<Lbl>(160);
    Material matTop, matDepth;
    GUIStyle textStyle;
    readonly GUIContent tmpContent = new GUIContent();
    float S, W, H;
    Vector2 fadeC;
    float fadeR;
    bool fadeActive;
    Camera projCam;
    Vector3 camPos, camFwd;
    int builtFrame = -1, farDrawnFrame = -1, farLabelsDrawnFrame = -1;
    bool occludeLabels;
    float depthD, nearestAircraftDepth;

    bool HudVisible()
    {
        if (!common.HudOn || !haveData || cockpitT == null) return false;
        if (!cfg.Visible) return false;
        if (cfg.HideWithUi && (ScreenshotModeOrDialog() || GameMenuOpen())) return false;
        return true;
    }

    static Material MakeMat(CompareFunction zt)
    {
        Shader sh = Shader.Find("Hidden/Internal-Colored");
        if (sh == null) sh = Shader.Find("Sprites/Default");
        if (sh == null) return null;
        var m = new Material(sh);
        m.hideFlags = HideFlags.HideAndDontSave;
        if (m.HasProperty("_SrcBlend")) m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        if (m.HasProperty("_DstBlend")) m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        if (m.HasProperty("_Cull")) m.SetInt("_Cull", (int)CullMode.Off);
        if (m.HasProperty("_ZWrite")) m.SetInt("_ZWrite", 0);
        if (m.HasProperty("_ZTest")) m.SetInt("_ZTest", (int)zt);
        return m;
    }

    bool EnsureMats()
    {
        if (matTop == null) matTop = MakeMat(CompareFunction.Always);
        if (matDepth == null) matDepth = MakeMat(CompareFunction.LessEqual);
        return matTop != null && matDepth != null;
    }

    void OnCamPreCull(Camera c)
    {
        if (c == mainCam || c == planeCam) labelMask?.Begin(c);
        if (hmdView)
        {
            if (!worldOpen && c != null && c == HmdTargetCamera()) HmdFrame(c);
            return;
        }
        if (!worldOpen && c != null && c == mainCam && builtFrame != Time.frameCount) BuildFrame();
    }

    // 같은 카메라 패스에서 색과 블렌딩을 공유하고 가림 여부만 깊이 검사로 결정한다.
    // 기체가 두 카메라 경계에 걸치면 뒤쪽 선은 먼저, 앞쪽 선은 가까운 카메라에서 마지막에 그린다.
    void OnCamPostRender(Camera c)
    {
        labelMask?.End(c);
        if (hmdView || worldOpen || builtFrame != Time.frameCount || farDrawnFrame == Time.frameCount) return;
        bool farText = cfg.DrawBehind && !common.ClassicText && CountFarLabels() > 0;
        if (farSegs.Count == 0 && !farText) return;
        Camera target = mainCam;
        if (PlaneCamUsable && (depthD < planeCam.farClipPlane ||
            (!cfg.DrawBehind && nearestAircraftDepth <= planeCam.farClipPlane)))
            target = planeCam;
        if (c != target) return;
        float d = Mathf.Clamp(depthD, c.nearClipPlane * 1.02f + 0.01f, c.farClipPlane * 0.98f);
        DrawCameraLines(c, farSegs, d, cfg.DrawBehind);
        farDrawnFrame = Time.frameCount;
        // 원거리 글자는 원거리 선 바로 위, 같은 층(게임 UI 아래)에서 기체에 가린 부분만 빠진다.
        if (farText) { DrawCameraLabels(c, d); farLabelsDrawnFrame = Time.frameCount; }
    }

    // FlightHudGui.OnGUI 에서 부른다 (GUI.depth 10, 메뉴보다 아래)
    internal void HudGUI()
    {
        if (worldOpen || hmdView) return;   // VR 은 HmdFrame 이 메시로 그린다
        if (InLevel() && mapVisible && MapButtonsActive()) MapInput();
        if (Event.current.type != EventType.Repaint) return;
        if (!InLevel()) return;
        if (builtFrame != Time.frameCount) BuildFrame();
        if (farDrawnFrame != Time.frameCount) DrawSegsPixel(farSegs);
        DrawStockMarkers();
        if (mapVisible) DrawMapBackground();
        DrawSegsPixel(topSegs);
        DrawLabelsFlat();
    }

    void ClearFrame()
    {
        mapVisible = false;
        farSegs.Clear();
        topSegs.Clear();
        lbls.Clear();
        routeSegs.Clear();
        routeLabels.Clear();
    }

    void BuildFrame()
    {
        builtFrame = Time.frameCount;
        ClearFrame();
        if (mainCam == null || !HudVisible()) return;
        try { BuildHud(); }
        catch (Exception e) { Show("draw error " + e.GetType().Name + ": " + e.Message); ClearFrame(); }
    }

    void BuildHud()
    {
        if (hmdView && hmdProj != null)
        {
            // VR: 머리 위치의 가상 화면 (FlightHudHmd.cs). 크기는 시야각 기준이라 시야를 바꿔도 글자 각크기는 같다.
            projCam = hmdProj;
            W = hmdProj.pixelWidth;
            H = hmdProj.pixelHeight;
            S = HmdScale(hmdProj.fieldOfView);
        }
        else
        {
            projCam = mainCam;
            W = Screen.width;
            H = Screen.height;
            S = Mathf.Max(0.5f, H / 1080f) * cfg.HudScale;
        }
        camPos = projCam.transform.position;
        camFwd = projCam.transform.forward;

        UpdateAircraftBounds();
        Vector3 center = cockpitT.TransformPoint(acCenterLocal);
        float z = Vector3.Dot(center - camPos, camFwd);
        nearestAircraftDepth = z - acRadius;
        depthD = Mathf.Max(z + acRadius + 0.5f, 0.5f);
        // 1.23 글자는 카메라 패스에서 깊이 검사로 가린다. 1.22 글자(classictext)만 광선 검사로 통째로 뺀다.
        occludeLabels = cfg.DrawBehind && acRoot != null && common.ClassicText;

        // 중앙 페이드: 기체(조종석) 화면 위치 기준
        fadeActive = false;
        if (cfg.Fade)
        {
            Vector3 sp = projCam.WorldToScreenPoint(cockpitPos);
            if (sp.z > 0f)
            {
                fadeC = new Vector2(sp.x, sp.y);
                fadeR = cfg.FadeRadius * H;
                fadeActive = true;
            }
        }

        Color c = cfg.Color;
        int available = (cfg.Ladder ? 1 : 0) | (cfg.Boresight ? 2 : 0) | (cfg.Fpm ? 4 : 0)
            | (cfg.SpeedColumn ? 8 : 0) | (cfg.AltColumn ? 16 : 0) | (cfg.HeadingTape ? 32 : 0);
        int live = available & ~(outageFrame == Time.frameCount ? InstrumentOutage(available, outageSeed, outageAge) : 0);
        if ((live & 1) != 0) BuildHorizonAndLadder(c);
        if ((live & 2) != 0) BuildBoresight(c);
        if ((live & 4) != 0) BuildFpm(c);
        if ((live & 8) != 0) BuildSpeedColumn(c);
        if (cfg.Fuel || cfg.Throttle || cfg.ActivationGroups) BuildAircraftStatus(c);
        if ((live & 16) != 0) BuildAltColumn(c);
        if ((live & 32) != 0) BuildHeadingTape(c);
        if (cfg.WeaponPanel || cfg.LockCircle) BuildWeapons(c);
        if (!hmdView) ClipInstruments();   // 게임 계기판(NGUI)은 VR 에 없다
        else { panelRects.Clear(); ballRadius = panelTop = 0f; }
        ClipFixedReadouts();
        if (cfg.Minimap) BuildMap(c);
        if (cfg.Incoming) DrawIncoming();
        BuildRoute();
        ApplyExternalGlitch();
        BuildWarnings();
    }

    // Sample route lines against aircraft colliders for external-view occlusion.
    readonly List<Seg> clipped = new List<Seg>(512);
    void ClipAircraft(List<Seg> lines)
    {
        clipped.Clear();
        foreach (var line in lines)
        {
            if (Mathf.Max(line.A.x, line.B.x) < 0f || Mathf.Min(line.A.x, line.B.x) > W ||
                Mathf.Max(line.A.y, line.B.y) < 0f || Mathf.Min(line.A.y, line.B.y) > H) continue;
            var delta = line.B - line.A;
            int steps = Mathf.Clamp(Mathf.CeilToInt(delta.magnitude / (8f * S)), 1, 96);
            int start = -1;
            for (int n = 0; n <= steps; ++n)
            {
                bool visible = n < steps && !LabelBehindAircraft(line.A + delta * ((n + 0.5f) / steps));
                if (visible && start < 0) start = n;
                if (visible || start < 0) continue;
                var part = line;
                float a = (float)start / steps, b = (float)n / steps;
                part.A = line.A + delta * a;
                part.B = line.A + delta * b;
                part.InvZA = Mathf.Lerp(line.InvZA, line.InvZB, a);
                part.InvZB = Mathf.Lerp(line.InvZA, line.InvZB, b);
                part.CA = Color.Lerp(line.CA, line.CB, a);
                part.CB = Color.Lerp(line.CA, line.CB, b);
                clipped.Add(part);
                start = -1;
            }
        }
        lines.Clear();
        lines.AddRange(clipped);
    }

    // ---- 투영 ----

    bool Proj(Vector3 dir, float minZ, out Vector2 p)
    {
        p = Vector2.zero;
        if (Vector3.Dot(dir, camFwd) < minZ) return false;
        Vector3 sp = projCam.WorldToScreenPoint(camPos + dir * FarDist);
        if (sp.z <= 0f) return false;
        p = new Vector2(sp.x, sp.y);
        return true;
    }

    static Vector3 DirAE(float azDeg, float elDeg)
    {
        float az = azDeg * Mathf.Deg2Rad, el = elDeg * Mathf.Deg2Rad;
        float ce = Mathf.Cos(el);
        return new Vector3(Mathf.Sin(az) * ce, Mathf.Sin(el), Mathf.Cos(az) * ce);
    }

    // 원거리 요소의 불투명도: 기체 주변 페이드 x 게임 UI 영역 회피
    float FarAlpha(Vector2 p)
    {
        float a = 1f;
        if (fadeActive)
        {
            float d = Vector2.Distance(p, fadeC);
            float t = Mathf.InverseLerp(fadeR * 0.55f, fadeR, d);
            t = t * t * (3f - 2f * t);
            a *= Mathf.Lerp(cfg.FadeAlpha, 1f, t);
        }
        if (cfg.FadeEdges) a *= EdgeAlpha(p);
        return a;
    }

    float EdgeAlpha(Vector2 p)
    {
        float edge = Mathf.Min(p.x, W - p.x);
        return Mathf.Clamp01((edge - W * 0.035f) / (W * 0.04f));
    }

    // ---- 선 모으기 ----

    void Line(Vector2 a, Vector2 b, float w, Color c, bool far)
    {
        Color ca = c, cb = c;
        if (far) { ca.a *= FarAlpha(a); cb.a *= FarAlpha(b); }
        if (ca.a <= 0.003f && cb.a <= 0.003f) return;
        (far ? farSegs : topSegs).Add(new Seg { A = a, B = b, W = w, CA = ca, CB = cb });
    }

    // 원거리 방향 두 개 사이 선 (둘 다 보일 때만)
    void FarLine(Vector3 d0, Vector3 d1, float w, Color c, float minZ)
    {
        Vector2 a, b;
        if (Proj(d0, minZ, out a) && Proj(d1, minZ, out b)) Line(a, b, w, c, true);
    }

    // 채운 점 (팔각형 = 정사각형 + 45도 돌린 정사각형). 아주 짧은 선은 Quad 가 양 끝을 두께/2 만큼 늘려 정사각형이 된다.
    void Dot(Vector2 p, float size, Color c, bool far)
    {
        const float e = 0.005f;
        Line(p - new Vector2(e, 0f), p + new Vector2(e, 0f), size, c, far);
        Line(p - new Vector2(e, e), p + new Vector2(e, e), size, c, far);
    }

    static readonly Vector2[] smallCircle = UnitCircle(16);
    static readonly Vector2[] largeCircle = UnitCircle(96);

    static Vector2[] UnitCircle(int count)
    {
        var points = new Vector2[count + 1];
        for (int i = 0; i < count; i++)
        {
            float angle = i * Mathf.PI * 2f / count;
            points[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }
        points[count] = points[0];
        return points;
    }

    void Circle(Vector2 p, float r, float w, Color c, bool far, bool dashed, bool large = false)
    {
        var points = large ? largeCircle : smallCircle;
        for (int i = 0; i < points.Length - 1; i += dashed ? 2 : 1)
            Line(p + points[i] * r, p + points[i + 1] * r, w, c, far);
    }

    void Label(Vector2 p, string s, int size, TextAnchor anchor, Color c, bool far, float maxWidth = 0f)
    {
        if (far)
        {
            c.a *= FarAlpha(p);
            if (c.a > 0.01f && occludeLabels && LabelBehindAircraft(p)) return;
        }
        if (c.a <= 0.01f) return;
        lbls.Add(new Lbl { P = p, S = s, Size = size, Anchor = anchor, C = c, MaxWidth = maxWidth, Far = far });
    }

    // 글자는 깊이 테스트를 못 하므로, 화면 위치에서 카메라 광선이 기체 콜라이더에 먼저 닿으면 뺀다.
    bool LabelBehindAircraft(Vector2 p)
    {
        // ScreenPointToRay 의 시작점은 near 평면이다. 높은 고도에서는 MainCamera near 가 100 m 라 그 안의 기체를 지나쳐 버리므로
        // 방향만 쓰고 시작점은 카메라 위치로 한다.
        Vector3 dir = projCam.ScreenPointToRay(new Vector3(p.x, p.y, 0f)).direction;
        RaycastHit hit;
        if (!Physics.Raycast(camPos, dir, out hit, depthD / Mathf.Max(0.05f, Vector3.Dot(dir, camFwd)) + 1f, ~0, QueryTriggerInteraction.Ignore)) return false;
        return hit.transform != null && hit.transform.IsChildOf(acRoot);
    }

    // GUI 좌표(위쪽 0) → GL 좌표(아래쪽 0)
    Vector2 G(float x, float yTop) { return new Vector2(x, H - yTop); }

    void Box(float x0, float yTop0, float x1, float yTop1, float w, Color c)
    {
        Vector2 a = G(x0, yTop0), b = G(x1, yTop0), d = G(x1, yTop1), e = G(x0, yTop1);
        Line(a, b, w, c, false); Line(b, d, w, c, false); Line(d, e, w, c, false); Line(e, a, w, c, false);
    }

    // ---- 선 그리기 ----
    // 화면 픽셀 좌표로 모은 사각형을, 픽셀 행렬(맨 앞) 또는 카메라 공간 깊이 D 의 월드 좌표(깊이 테스트)로 낸다.

    Camera vtxCam;
    Matrix4x4 vtxP, vtxC2W;
    Rect vtxRect;
    float vtxD;

    void DrawSegsPixel(List<Seg> list)
    {
        if (list.Count == 0 || !EnsureMats()) return;
        vtxCam = null;
        PSetPass(matTop);
        PPushPixel();
        EmitSegs(list);
        PPop();
    }

    void DrawCameraLines(Camera c, List<Seg> list, float d, bool behind)
    {
        if (list.Count == 0 || !EnsureMats()) return;
        (behind ? matDepth : matTop).SetPass(0);
        BeginCameraSpace(c, d);
        try { EmitSegs(list); }
        finally { EndCameraSpace(); }
    }

    // V() 가 화면 픽셀을 카메라 공간 깊이 d 의 월드 점으로 옮긴다 (선과 글자 공용).
    void BeginCameraSpace(Camera c, float d)
    {
        vtxCam = c;
        vtxP = c.projectionMatrix;
        vtxC2W = c.cameraToWorldMatrix;
        vtxRect = c.pixelRect;
        vtxD = d;
        GL.PushMatrix();
        GL.LoadProjectionMatrix(c.projectionMatrix);
        GL.modelview = c.worldToCameraMatrix;
    }

    void EndCameraSpace()
    {
        GL.PopMatrix();
        vtxCam = null;
    }

    void EmitSegs(List<Seg> list)
    {
        // GL 정점 색은 선형 렌더 타깃에서 선형 값으로 해석된다. 설정 RGB는 화면 sRGB다.
        bool linear = vtxCam != null && QualitySettings.activeColorSpace == ColorSpace.Linear;
        Color linearHud = linear ? cfg.Color.linear : cfg.Color;
        PBegin();
        if (cfg.Outline)
        {
            float o = Mathf.Max(1f, 1.2f * S);
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                Quad(s.A, s.B, s.W + 2f * o, new Color(0f, 0f, 0f, s.CA.a * 0.55f), new Color(0f, 0f, 0f, s.CB.a * 0.55f), s.InvZA, s.InvZB);
            }
        }
        bool glitchColor = linear && ExternalGlitchLevel > 0.01f;
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            Color a = s.CA, b = s.CB;
            if (linear)
            {
                if (glitchColor)
                {
                    a = s.CA.linear;
                    b = s.CB.linear;
                }
                else a = b = linearHud;
                a.a = s.CA.a;
                b.a = s.CB.a;
            }
            Quad(s.A, s.B, s.W, a, b, s.InvZA, s.InvZB);
        }
        PEnd();
    }

    void V(float x, float y)
    {
        if (vtxCam == null) { PVertex(x, y); return; }
        float nx = 2f * (x - vtxRect.x) / vtxRect.width - 1f;
        float ny = 2f * (y - vtxRect.y) / vtxRect.height - 1f;
        float cx = (nx + vtxP.m02) * vtxD / vtxP.m00;
        float cy = (ny + vtxP.m12) * vtxD / vtxP.m11;
        GL.Vertex(vtxC2W.MultiplyPoint3x4(new Vector3(cx, cy, -vtxD)));
    }

    // 두께 있는 선 = 사각형. 이음매 틈이 없도록 양 끝을 두께의 절반만큼 늘린다.
    void Quad(Vector2 a, Vector2 b, float w, Color ca, Color cb, float invZA = 0f, float invZB = 0f)
    {
        Vector2 d = b - a;
        float len = d.magnitude;
        if (len < 0.001f) return;
        d /= len;
        float h = w * 0.5f;
        // Reserve a narrow fringe for coverage in eye pixels. Only vector
        // strokes use this UV range, never maps, glyphs or the fallback shader.
        bool aa = hmdPaint && hmdMesh.Overlay != null;
        float edge = aa ? h + 1.5f : h;
        Vector2 n = new Vector2(-d.y, d.x) * edge;
        Vector2 a2 = a - d * h, b2 = b + d * h;
        bool spatial = aa && invZA > 0f && invZB > 0f;
        if (spatial) hmdMesh.SetRouteDepth(invZA);
        PColor(ca);
        if (aa) hmdMesh.SetUv(-64f - h, -edge);
        V(a2.x - n.x, a2.y - n.y);
        if (aa) hmdMesh.SetUv(-64f - h, edge);
        V(a2.x + n.x, a2.y + n.y);
        if (spatial) hmdMesh.SetRouteDepth(invZB);
        PColor(cb);
        V(b2.x + n.x, b2.y + n.y);
        if (aa) hmdMesh.SetUv(-64f - h, -edge);
        V(b2.x - n.x, b2.y - n.y);
        if (spatial) hmdMesh.SetRouteDepth(0f);
        if (aa) hmdMesh.SetUv(0f, 0f);
    }

    // 고정 폭 셀에서 긴 이름은 말줄임하고 숫자는 끝자리까지 보이도록 한다.
    void FitCell(Lbl label)
    {
        float width = textStyle.CalcSize(tmpContent).x;
        if (width <= label.MaxWidth) return;
        int minSize = label.Anchor == TextAnchor.MiddleLeft ? Mathf.CeilToInt(label.Size * 0.8f) : 1;
        textStyle.fontSize = Mathf.Max(minSize, Mathf.FloorToInt(label.Size * label.MaxWidth / width));
        while (textStyle.fontSize > minSize && textStyle.CalcSize(tmpContent).x > label.MaxWidth)
            textStyle.fontSize--;
        int end = label.S.Length;
        while (end > 0 && textStyle.CalcSize(tmpContent).x > label.MaxWidth)
        {
            end--;
            if (end > 0 && char.IsHighSurrogate(label.S[end - 1])) end--;
            tmpContent.text = label.S.Substring(0, end) + "...";
        }
    }

    void FlushLabels()
    {
        if (lbls.Count == 0) return;
        if (textStyle == null)
        {
            textStyle = new GUIStyle(GUI.skin.label);
            textStyle.wordWrap = false;
            textStyle.clipping = TextClipping.Overflow;
            textStyle.padding = new RectOffset(0, 0, 0, 0);
            textStyle.margin = new RectOffset(0, 0, 0, 0);
            textStyle.fontStyle = FontStyle.Bold;
        }
        Matrix4x4 old = GUI.matrix;
        GUI.matrix = Matrix4x4.identity;
        Color oldColor = GUI.color;
        GUI.color = Color.white;
        float o = Mathf.Max(1f, Mathf.Round(1.2f * S));
        for (int i = 0; i < lbls.Count; i++)
        {
            var l = lbls[i];
            if (l.Far && mapVisible && map.Contains(l.P, -l.Size)) continue;
            textStyle.fontSize = l.Size;
            textStyle.alignment = l.Anchor;
            tmpContent.text = l.S;
            if (l.MaxWidth > 0f) FitCell(l);
            float h = l.Size * 1.7f, w = 600f;
            float x = l.P.x, y = H - l.P.y;
            Rect r;
            switch (l.Anchor)
            {
                case TextAnchor.MiddleLeft: r = new Rect(x, y - h * 0.5f, w, h); break;
                case TextAnchor.MiddleRight: r = new Rect(x - w, y - h * 0.5f, w, h); break;
                default: r = new Rect(x - w * 0.5f, y - h * 0.5f, w, h); break;
            }
            if (cfg.Outline)
            {
                textStyle.normal.textColor = new Color(0f, 0f, 0f, l.C.a * 0.7f);
                GUI.Label(new Rect(r.x - o, r.y, r.width, r.height), tmpContent, textStyle);
                GUI.Label(new Rect(r.x + o, r.y, r.width, r.height), tmpContent, textStyle);
                GUI.Label(new Rect(r.x, r.y - o, r.width, r.height), tmpContent, textStyle);
                GUI.Label(new Rect(r.x, r.y + o, r.width, r.height), tmpContent, textStyle);
            }
            textStyle.normal.textColor = l.C;
            GUI.Label(r, tmpContent, textStyle);
        }
        GUI.color = oldColor;
        GUI.matrix = old;
    }

    // ---- 지평선 링 + 나침반 + 피치 래더 ----

    void BuildHorizonAndLadder(Color c)
    {
        float wRing = 2.2f * S, wBar = 1.8f * S;
        // 지평선 링과 눈금에 같은 게임 UI 회피 영역을 적용한다.
        Vector3 prev = DirAE(0f, 0f);
        for (int az = 1; az <= 360; az++)
        {
            Vector3 d = DirAE(az, 0f);
            FarLine(prev, d, wRing, c, 0.02f);
            prev = d;
        }

        int small = Mathf.RoundToInt(13f * S);
        if (cfg.Compass)
        {
            for (int az = 0; az < 360; az += 10)
            {
                bool major = az % 30 == 0;
                FarLine(DirAE(az, 0f), DirAE(az, major ? 1.1f : 0.6f), wBar, c, 0.05f);
                if (!major) continue;
                Vector2 p;
                if (Proj(DirAE(az, 2.0f), 0.15f, out p)) Label(p, CompassName(az), small, TextAnchor.MiddleCenter, c, true);
            }
        }

        // 피치 래더: 기수 방위를 중심으로, 자오선에 수직인 대원 호(각폭 일정)
        float step = Mathf.Max(5f, cfg.LadderStep);
        float hdg = heading;
        Vector3 right = new Vector3(Mathf.Cos(hdg * Mathf.Deg2Rad), 0f, -Mathf.Sin(hdg * Mathf.Deg2Rad));
        const float half = 5f, gap = 1.5f, tick = 0.8f, labelOff = 1.9f;
        for (float p = step; p < 90f - 0.01f; p += step)
        {
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                float pitch = p * sgn;
                Vector3 center = DirAE(hdg, pitch);
                if (Vector3.Dot(center, camFwd) < 0.1f) continue;
                bool dashed = sgn < 0;
                for (int side = -1; side <= 1; side += 2)
                {
                    const int pieces = 6;
                    for (int i = 0; i < pieces; i++)
                    {
                        if (dashed && (i % 2 == 1)) continue;
                        float t0 = gap + (half - gap) * i / pieces;
                        float t1 = gap + (half - gap) * (i + 1) / pieces;
                        FarLine(Arc(center, right, side * t0), Arc(center, right, side * t1), wBar, c, 0.05f);
                    }
                    // 끝 눈금: 지평선 쪽으로
                    Vector3 end = Arc(center, right, side * half);
                    FarLine(end, TowardHorizon(end, sgn, tick), wBar, c, 0.05f);
                    Vector2 lp;
                    if (Proj(Arc(center, right, side * (half + labelOff)), 0.1f, out lp))
                        Label(lp, pitch.ToString("0", IC), small, TextAnchor.MiddleCenter, c, true);
                }
            }
        }

        // 천정(+90)과 천저(-90): 점 + 원 (천저는 점선 원)
        for (int sgn = -1; sgn <= 1; sgn += 2)
        {
            Vector2 zp;
            if (!Proj(new Vector3(0f, sgn, 0f), 0.1f, out zp)) continue;
            Dot(zp, 6f * S, c, true);
            Circle(zp, 11f * S, wBar, c, true, sgn < 0);
        }
    }

    static Vector3 Arc(Vector3 center, Vector3 right, float deg)
    {
        float r = deg * Mathf.Deg2Rad;
        return center * Mathf.Cos(r) + right * Mathf.Sin(r);
    }

    // d 를 지평선 쪽으로 deg 만큼 기울인 방향 (sgn: 위쪽 바 = +1 은 아래로)
    static Vector3 TowardHorizon(Vector3 d, int sgn, float deg)
    {
        Vector3 up = Vector3.up - d * Vector3.Dot(Vector3.up, d);
        if (up.sqrMagnitude < 1e-6f) return d;
        up.Normalize();
        float r = deg * Mathf.Deg2Rad;
        return d * Mathf.Cos(r) - up * (sgn * Mathf.Sin(r));
    }

    static string CompassName(int az)
    {
        switch (az)
        {
            case 0: return "N";
            case 90: return "E";
            case 180: return "S";
            case 270: return "W";
        }
        return (az / 10).ToString("00", IC);
    }

    // ---- 보어사이트 / FPM ----

    // 3인칭: 방향 dir 이 찍힌 화면 점 p 에서 같은 피치로 이어지는 선의 화면 방향 (그 자리의 피치 래더·지평선과 평행).
    // 1인칭은 화면 가로 그대로 (VR 은 머리가 기울어지므로 3인칭처럼 수평에 맞춘다). 수직 방향이면 기수 방위를 쓴다.
    Vector2 LevelRight(Vector3 dir, Vector2 p)
    {
        if (cockpitView && !hmdView) return Vector2.right;
        Vector3 tangent = Vector3.Cross(Vector3.up, dir);
        if (tangent.sqrMagnitude < 1e-6f) tangent = DirAE(heading + 90f, 0f);
        Vector2 tip;
        if (Proj(dir + tangent.normalized * 0.01f, 0.001f, out tip) && (tip - p).sqrMagnitude > 1e-6f)
            return (tip - p).normalized;
        return Vector2.right;
    }

    void BuildBoresight(Color c)
    {
        Vector3 dir = cockpitT.forward;
        Vector2 p;
        if (!Proj(dir, 0.05f, out p)) return;
        Vector2 right = LevelRight(dir, p), up = new Vector2(-right.y, right.x);
        float w = 2f * S, g = 4f * S, l = 13f * S;
        Line(p + right * g, p + right * l, w, c, true);
        Line(p - right * g, p - right * l, w, c, true);
        Line(p + up * g, p + up * l, w, c, true);
        Line(p - up * g, p - up * l, w, c, true);
    }

    void BuildFpm(Color c)
    {
        float spd = vel.magnitude;
        if (spd < 2f) return;
        Vector3 dir = vel / spd;
        Vector2 p;
        if (!Proj(dir, 0.05f, out p)) return;
        if (cfg.FadeEdges)
        {
            c.a *= EdgeAlpha(p);
            if (c.a <= 0.003f) return;
        }
        float w = 2f * S, r = 7f * S;
        Circle(p, r, w, c, false, false);
        Vector2 right = LevelRight(dir, p), up = new Vector2(-right.y, right.x);
        Line(p + right * r, p + right * (r + 11f * S), w, c, false);
        Line(p - right * r, p - right * (r + 11f * S), w, c, false);
        Line(p + up * r, p + up * (r + 7f * S), w, c, false);
    }

    // ---- 고정 칼럼 ----

    float LeftColumnX => W * 0.5f - H * cfg.ColSpread;
    static readonly string[] GroupDigits = { "1", "2", "3", "4", "5", "6", "7", "8" };
    static readonly string[] PercentText = MakePercentText();

    static string[] MakePercentText()
    {
        var values = new string[101];
        for (int i = 0; i < values.Length; i++) values[i] = i.ToString(CultureInfo.InvariantCulture) + "%";
        return values;
    }

    void BuildAircraftStatus(Color c)
    {
        if (!Alive(ac)) return;
        var controls = ac.Controls;
        int groups = controls == null ? -1 : 0;
        if (cfg.ActivationGroups && controls != null)
            for (int i = 0; i < GroupDigits.Length; i++)
                if (controls.GetActivationState(i + 1)) groups |= 1 << i;

        // AircraftScript.InstrumentData와 같은 기준. 현재 탱크 용량이 줄어도 분모는 초기 용량이다.
        float capacity = cfg.Fuel && ac.FuelCapacity > 0f ? ac.InitialFuelCapacity : 0f;
        float fuel = capacity > 0f ? ac.Fuel / capacity : 0f;
        DrawAircraftStatus(c, fuel, controls != null ? controls.Throttle : -1f, groups);
    }

    void DrawAircraftStatus(Color c, float fuel, float throttle, int groups)
    {
        // TAS 위에 고정된 세 줄. 높은 칼럼과 큰 배율을 함께 써도 위쪽 여백을 확보한다.
        float s = Mathf.Min(S, ColumnY / 116f);
        float x = Mathf.Max(LeftColumnX, 155f * s);
        int small = Mathf.RoundToInt(13f * s), med = Mathf.RoundToInt(17f * s);
        Color dim = c;
        dim.a *= 0.38f;
        void Gauge(string name, float y, float fraction, int percent)
        {
            Label(G(x - 112f * s, y), name, small, TextAnchor.MiddleRight, c, false);
            Label(G(x - 8f * s, y), percent < 0 ? "--" : PercentText[percent], med, TextAnchor.MiddleRight, c, false);
            Vector2 start = G(x - 103f * s, y);
            Vector2 span = Vector2.right * (42f * s);
            Line(start, start + span, 2f * s, dim, false);
            if (fraction > 0f) Line(start, start + span * fraction, 3f * s, c, false);
        }
        float y = ColumnY - 45f * s;
        if (cfg.Throttle)
        {
            float t = Mathf.Clamp01(throttle);
            Gauge("THR", y, t, throttle >= 0f ? (int)(t * 100f) : -1);
            y -= 27f * s;
        }
        if (cfg.Fuel)
        {
            // 기본 계기는 연료에만 1을 더하고, 거의 빈 탱크는 0으로 표시한다.
            float f = Mathf.Clamp01(fuel);
            float value = f * 100f + 1f;
            Gauge("FUEL", y, f, value > 1.005f ? Mathf.Min(100, (int)value) : 0);
            y -= 29f * s;
        }
        if (!cfg.ActivationGroups) return;
        Label(G(x - 112f * s, y), "AG", small, TextAnchor.MiddleRight, c, false);
        if (groups < 0)
        {
            Label(G(x - 8f * s, y), "--", med, TextAnchor.MiddleRight, c, false);
            return;
        }
        for (int i = 0; i < GroupDigits.Length; i++)
        {
            float cx = x - (97.5f - i * 13f) * s;
            bool active = (groups & (1 << i)) != 0;
            if (active) Box(cx - 5.5f * s, y - 8f * s, cx + 5.5f * s, y + 8f * s, 1.1f * s, c);
            Label(G(cx, y), GroupDigits[i], small, TextAnchor.MiddleCenter, active ? c : dim, false);
        }
    }

    void BuildSpeedColumn(Color c)
    {
        float xl = LeftColumnX, y0 = ColumnY;
        int big = Mathf.RoundToInt(22f * S), med = Mathf.RoundToInt(17f * S), small = Mathf.RoundToInt(13f * S);
        float bw = 104f * S, bh = 17f * S, w = 1.6f * S;
        Box(xl - bw, y0 - bh, xl, y0 + bh, w, c);
        Label(G(xl - 8f * S, y0), (tas * spdF).ToString("0", IC), big, TextAnchor.MiddleRight, c, false);
        Label(G(xl - bw - 8f * S, y0), "TAS", small, TextAnchor.MiddleRight, c, false);
        Label(G(xl - 8f * S, y0 + 28f * S), spdU, small, TextAnchor.MiddleRight, c, false);
        float y1 = y0 + 56f * S, row = 27f * S;
        Label(G(xl - 8f * S, y1), (gsH * spdF).ToString("0", IC), med, TextAnchor.MiddleRight, c, false);
        Label(G(xl - bw - 8f * S, y1), "GS", small, TextAnchor.MiddleRight, c, false);
        float acc = accel * spdF;
        Label(G(xl - 8f * S, y1 + row), acc.ToString("+0.0;-0.0;0.0", IC) + "/s", med, TextAnchor.MiddleRight, c, false);
        Label(G(xl - bw - 8f * S, y1 + row), "ACC", small, TextAnchor.MiddleRight, c, false);
        Label(G(xl - 8f * S, y1 + 2f * row), gLoad.ToString("0.0", IC), med, TextAnchor.MiddleRight, c, false);
        Label(G(xl - bw - 8f * S, y1 + 2f * row), "G", small, TextAnchor.MiddleRight, c, false);
    }

    float RightColumnX => W * 0.5f + H * cfg.ColSpread;
    float ColumnY => H * cfg.ColY;
    float AltBoxWidth => 118f * S;
    float RightValueX => RightColumnX + AltBoxWidth - 8f * S;

    void BuildAltColumn(Color c)
    {
        float xr = RightColumnX, y0 = ColumnY;
        int big = Mathf.RoundToInt(22f * S), med = Mathf.RoundToInt(17f * S), small = Mathf.RoundToInt(13f * S);
        float bw = AltBoxWidth, bh = 17f * S, w = 1.6f * S;
        Box(xr, y0 - bh, xr + bw, y0 + bh, w, c);
        Label(G(RightValueX, y0), (alt * altF).ToString("#,##0", IC), big, TextAnchor.MiddleRight, c, false);
        Label(G(xr + bw + 8f * S, y0), "ALT", small, TextAnchor.MiddleLeft, c, false);
        Label(G(xr + bw - 8f * S, y0 + 28f * S), altU, small, TextAnchor.MiddleRight, c, false);
        // 줄 위치는 왼쪽 칼럼과 같다 (GS-AOA, ACC-AOS, G-V/S). 전파고도는 가끔만 보이므로 맨 아래 줄에 둬서 다른 줄이 움직이지 않게 한다.
        float y = y0 + 56f * S, row = 27f * S;
        string aoaText = tas > 5f ? aoa.ToString("0.0", IC) + "°" : "--";
        Label(G(xr + bw - 8f * S, y), aoaText, med, TextAnchor.MiddleRight, c, false);
        Label(G(xr + bw + 8f * S, y), "AOA", small, TextAnchor.MiddleLeft, c, false);
        y += row;
        string aosText = tas > 5f ? aos.ToString("0.0", IC) + "°" : "--";
        Label(G(xr + bw - 8f * S, y), aosText, med, TextAnchor.MiddleRight, c, false);
        Label(G(xr + bw + 8f * S, y), "AOS", small, TextAnchor.MiddleLeft, c, false);
        y += row;
        float v = vs * vsF;
        string vsText = vsWhole ? v.ToString("+#,##0;-#,##0;0", IC) : v.ToString("+0.0;-0.0;0.0", IC);
        Label(G(xr + bw - 8f * S, y), vsText, med, TextAnchor.MiddleRight, c, false);
        Label(G(xr + bw + 8f * S, y), "V/S " + vsU, small, TextAnchor.MiddleLeft, c, false);
        y += row;
        // 전파고도: 낮을 때만 (약 750 m / 2,500 ft 아래)
        if (agl < 750f && agl < alt - 1f)
        {
            Label(G(xr + bw - 8f * S, y), (agl * altF).ToString("#,##0", IC), med, TextAnchor.MiddleRight, c, false);
            Label(G(xr + bw + 8f * S, y), "R", small, TextAnchor.MiddleLeft, c, false);
        }
    }

    void BuildHeadingTape(Color c)
    {
        float cx = W * 0.5f, yb = H * cfg.TapeY;
        float halfW = 0.22f * H * Mathf.Clamp(cfg.HudScale, 0.7f, 1.5f), span = 30f, ppd = halfW / span;
        float w = 1.6f * S;
        int small = Mathf.RoundToInt(13f * S), med = Mathf.RoundToInt(17f * S);
        Line(G(cx - halfW, yb), G(cx + halfW, yb), w, c, false);
        int first = Mathf.CeilToInt((heading - span) / 5f) * 5;
        for (int d = first; d <= heading + span; d += 5)
        {
            float dx = (d - heading) * ppd;
            float edge = Mathf.Abs(dx) / halfW;
            Color cc = c;
            cc.a *= 1f - Mathf.Clamp01((edge - 0.75f) / 0.25f);
            if (cc.a <= 0.01f) continue;
            int az = (int)Mathf.Repeat(d, 360f);
            bool major = az % 10 == 0;
            Line(G(cx + dx, yb), G(cx + dx, yb - (major ? 11f : 6f) * S), w, cc, false);
            if (major)
            {
                string t = az % 90 == 0 ? CompassName(az) : az.ToString("000", IC);
                Label(G(cx + dx, yb - 22f * S), t, small, TextAnchor.MiddleCenter, cc, false);
            }
        }
        // 현재 방위: 위를 가리키는 꺾쇠 + 숫자 상자
        Line(G(cx - 6f * S, yb + 10f * S), G(cx, yb + 3f * S), w, c, false);
        Line(G(cx, yb + 3f * S), G(cx + 6f * S, yb + 10f * S), w, c, false);
        Box(cx - 30f * S, yb + 12f * S, cx + 30f * S, yb + 38f * S, w, c);
        int hd = Mathf.RoundToInt(heading) % 360;
        Label(G(cx, yb + 25f * S), hd.ToString("000", IC), med, TextAnchor.MiddleCenter, c, false);
    }

    // ---- 경고 ----

    // Weather advisories are refreshed each frame, independently of CRT interference.
    static int outageFrame = -1, outageSeed;
    static float outageAge;

    public static void SetInstrumentOutage(int seed, float seconds)
    {
        outageFrame = Time.frameCount;
        outageSeed = seed;
        outageAge = seconds;
    }

    // A single selection per strike. The second channel recovers first.
    public static int InstrumentOutage(int available, int seed, float age)
    {
        if (!(age >= 0f && age < 3.2f)) return 0;
        int start = (int)((uint)seed % 6u);
        int selected = 0;
        for (int i = 0; i < 6; i++)
        {
            int channel = 1 << ((i + start) % 6);
            if ((available & channel) == 0) continue;
            if (selected != 0) return selected | channel;
            selected = channel;
            if ((seed & 8) == 0 || age >= 1.8f) break;
        }
        return selected;
    }

    static int lightningPhase, lightningFrame = -1, lightningDrawnFrame = -1;
    public static void SetLightningAlert(int phase)
    {
        lightningPhase = phase;
        lightningFrame = Time.frameCount;
    }

    public static bool IsLightningAlertHandled
    {
        get { return lightningDrawnFrame == Time.frameCount; }
    }

    void BuildWarnings()
    {
        int phase = lightningFrame == Time.frameCount ? lightningPhase : 0;
        if (phase != 0) lightningDrawnFrame = Time.frameCount;
        bool fault = StrikeActive;
        bool showPull = fault ? (faultMask & 1) != 0 : pullUp;
        bool showStall = fault ? (faultMask & 2) != 0 : stall;
        if (!showPull && !showStall && phase == 0) return;
        // Keep short weather warnings visible on the first frame.
        bool on = Mathf.Repeat(Time.realtimeSinceStartup, 0.5f) < 0.35f;
        float cx = W * 0.5f, y = H * cfg.TapeY + 80f * S;
        int big = Mathf.RoundToInt(30f * S);
        if (fault)
        {
            DrawWarningFault(G(cx, y), big, showPull, showStall);
            y += 70f * S; // Keep the lightning annunciator steady.
        }
        else
        {
            if (showPull)
            {
                if (on) Label(G(cx, y), "PULL UP", big, TextAnchor.MiddleCenter, cfg.PullColor, false);
                y += 40f * S;
            }
            if (showStall)
            {
                if (on) Label(G(cx, y), "STALL", big, TextAnchor.MiddleCenter, cfg.StallColor, false);
                y += 40f * S;
            }
        }
        if (phase != 0)
        {
            Color ink = phase == 1 ? cfg.StallColor : cfg.PullColor;
            if (!on) ink.a *= 0.65f;
            Label(G(cx, y), phase == 1 ? "STATIC CHARGE" : "LIGHTNING STRIKE", big, TextAnchor.MiddleCenter, ink, false);
        }
    }

    // ---------------- HUD 버튼 + 메뉴 (RefModel 메뉴와 같은 형식) ----------------

    readonly ModWindow win = new ModWindow(0x464855, "Flight HUD " + Version);
    readonly ScreenButton btn = new ScreenButton(1, "FlightHUD");   // 모드 버튼 줄 1번 칸 (0번은 ViewDistance)
    readonly NguiBlocker blocker = new NguiBlocker("FlightHud", 4);
    Rect menuOpenRect, buttonRect;
    float drawnScale = 1f;
    static bool foldElements = false, foldFade = false, foldLayout = false, foldColor = true, foldWarn = false, foldAdvanced = false;
    static readonly float[] LadderSteps = { 5f, 10f, 15f, 20f };
    static readonly Color[] Swatches =
    {
        new Color(0.35f, 1f, 0.45f), new Color(0.22f, 0.91f, 1f), Color.white, new Color(1f, 0.92f, 0.2f),
        new Color(1f, 0.75f, 0.15f), new Color(1f, 0.25f, 0.2f), new Color(1f, 0.3f, 1f)
    };
    static int colorTarget;   // 0 HUD, 1 PULL UP, 2 STALL

    // 메뉴 탭: 0 3인칭(external), 1 1인칭(cockpit). 현재 시점 탭에 "(now)" 를 붙인다.
    // VR 헤드셋에서는 탭 없이 VR 프로필(2, hmd)만 고친다. 평면 시점 프로필은 VR 에서 쓰이지 않는다.
    int menuTab, tabView = -1;
    static readonly string[] TabNames = { "Third person", "First person" };
    static readonly string[] TabNamesExternal = { "Third person (now)", "First person" };
    static readonly string[] TabNamesCockpit = { "Third person", "First person (now)" };
    Settings MenuProfile { get { return menuTab == 2 ? hmd : menuTab == 1 ? cockpit : external; } }

    // GUILayout.Window 는 넘겨받은 높이보다 작아지지 않는다. 접는 구역이 바뀌면 다음 Layout 에서 높이를 비워 내용에 맞춘다.
    int menuFoldSig = -1;
    bool shrinkMenu;

    float UiScale { get { return Ui.Scale(common.UiScale); } }

    void ToggleMenu()
    {
        win.Toggle();
        if (!win.Open) FlushSave();
    }

    void OnGUI()
    {
        if (GameUi.HmdActive) { menuOpenRect = buttonRect = new Rect(); return; }   // VR: 메뉴는 태블릿 (LateUpdate), HUD 는 HmdFrame
        GUI.depth = -10;
        float s = UiScale;
        drawnScale = s;
        menuOpenRect = buttonRect = new Rect();
        if (worldOpen)
        {
            // The aircraft can unload between Update and the last GUI repaint.
            if (!InFlight() || !Alive(ac) || !haveData)
            {
                ClosePlanner();
                return;
            }
            GUI.depth = -200;
            DrawPlanner();
            return;
        }
        // 공용 규칙 (Kit 1.6): 버튼·메뉴는 메인 메뉴·디자이너·비행 어디서나, F9 스크린샷 모드에서도 보인다.
        // Insert(key_button)로만 숨기고, 게임 대화상자가 떠 있을 때만 잠깐 숨긴다 (HUD 자체는 비행 중에만, hidewithui 설정을 따름)
        if (GameUi.HideModUi) return;
        DrawMenuGUI();
        toast.Draw(s);
    }

    void DrawMenuGUI()
    {
        float s = UiScale;
        Matrix4x4 oldMatrix = Ui.PushScale(s);
        float w = Screen.width / s, h = Screen.height / s;
        if (common.ShowButton)
        {
            btn.Pos = common.ButtonPos;
            int r = btn.Draw("HUD", common.HudOn, win.Open, w, h);
            common.ButtonPos = btn.Pos;   // 끄는 동안 위치가 바뀐다
            if (r == ScreenButton.Clicked) ToggleMenu();
            else if (r == ScreenButton.Moved)
            {
                if (!win.Open) win.Unplace();   // 다음에 열 때 옮긴 버튼 옆에 붙인다
                MarkDirty();
            }
            buttonRect = btn.Rect;
        }
        if (shrinkMenu && Event.current.type == EventType.Layout) { shrinkMenu = false; win.Rect.height = 10f; }
        menuOpenRect = win.Draw(DrawMenuWindow, common.ShowButton ? btn.Rect : new Rect(), new Vector2(Mathf.Round(w * 0.5f - Ui.WindowWidth * 0.5f), 60f), w, h);
        GUI.matrix = oldMatrix;
    }

    // 켜고 끄기 (■/□, 공용). 바뀌면 저장 예약.
    bool Toggle(bool v, string label)
    {
        if (Ui.Toggle(ref v, label)) MarkDirty();
        return v;
    }

    void DrawMenuWindow(int id)
    {
        common.HudOn = Toggle(common.HudOn, "HUD on (" + Keys.Label(common.KeyHud) + ")");
        bool vr = Ui.VrMode;
        if (vr) menuTab = 2;
        else
        {
            if (menuTab > 1) menuTab = cockpitView ? 1 : 0;
            int tab = menuTab;
            if (Ui.Choice(null, ref tab, !haveData ? TabNames : cockpitView ? TabNamesCockpit : TabNamesExternal))
            {
                menuTab = tab;
                GUI.FocusControl(null);
            }
        }
        var s = MenuProfile;
        s.Visible = Toggle(s.Visible, menuTab == 2 ? "Show HUD in the VR headset" : menuTab == 1 ? "Show HUD in first-person view" : "Show HUD in third-person view");
        s.HideFtLabels = Toggle(s.HideFtLabels, "Hide aircraft FT labels with HUD");
        s.HideWithUi = Toggle(s.HideWithUi, "Hide in screenshot mode / game menu");
        if (!vr) s.DrawBehind = Toggle(s.DrawBehind, "Lines behind the aircraft (off = on top)");
        int units = s.Units;
        if (Ui.Choice("Units", ref units, new[] { "Game", "Metric", "Aviation" })) { s.Units = units; nextUnitCheck = 0f; MarkDirty(); }
        float mSpdF, mAltF, mVsF;
        string mSpdU, mAltU, mVsU;
        bool mVsWhole;
        UnitsFor(s.Units, out mSpdF, out mSpdU, out mAltF, out mAltU);
        VsUnits(mAltF, mAltU, out mVsF, out mVsU, out mVsWhole);
        if (!vr) Ui.Label("  " + mSpdU + ", " + mAltU + ", " + mVsU);
        else if (s.Minimap)
        {
            // Keep map controls within reach without aiming at the distant HMD plane.
            int range = RangeIndex(s.MapRange);
            Ui.BeginRow();
            if (Ui.FixedButton("Range -", 83f, false, range > 0)) { s.MapRange = MapRanges[range - 1]; MarkDirty(); }
            Ui.Label(range == 0 ? "AUTO" : RangeNames[range] + " km", 54f);
            if (Ui.FixedButton("Range +", 83f, false, range + 1 < MapRanges.Length)) { s.MapRange = MapRanges[range + 1]; MarkDirty(); }
            if (Ui.Button(s.MapHeadingUp ? "Heading up" : "North up")) { s.MapHeadingUp = !s.MapHeadingUp; MarkDirty(); }
            Ui.EndRow();
        }

        // 창이 화면보다 길어지면 구역들만 스크롤한다 (위 고정 줄과 아래 버튼 줄은 그대로, Kit 1.5)
        win.BeginBody();

        if (Ui.Fold(ref foldElements, "Elements"))
        {
            s.Ladder = Toggle(s.Ladder, "Horizon and pitch ladder");
            s.Compass = Toggle(s.Compass, "Compass marks on horizon");
            s.Boresight = Toggle(s.Boresight, "Boresight (nose)");
            s.Fpm = Toggle(s.Fpm, "Flight path marker");
            s.SpeedColumn = Toggle(s.SpeedColumn, "Speed column (left)");
            s.Throttle = Toggle(s.Throttle, "Throttle (THR)");
            s.Fuel = Toggle(s.Fuel, "Fuel remaining (FUEL)");
            s.ActivationGroups = Toggle(s.ActivationGroups, "Activation groups (AG 1-8)");
            s.AltColumn = Toggle(s.AltColumn, "Altitude column (right)");
            s.HeadingTape = Toggle(s.HeadingTape, "Heading tape (top)");
            s.WeaponPanel = Toggle(s.WeaponPanel, "Weapon list and gun status (right column)");
            s.KeepMarkers = Toggle(s.KeepMarkers, "Keep markers, gun lead and alerts with UI hidden");
            s.Incoming = Toggle(s.Incoming, "Incoming missile direction");
            s.LockCircle = Toggle(s.LockCircle, "Show lock-on circle");
            if (s.LockCircle)
            {
                s.HideWideCircles = Toggle(s.HideWideCircles, "Hide circles at or above angle");
                if (s.HideWideCircles)
                    s.CircleCutoff = MenuRange("Hide at", s.CircleCutoff, 1f, 180f, 1f, s.CircleCutoff.ToString("0", IC) + "°");
            }
            if (Ui.Choice("Ladder", ref s.LadderStep, LadderSteps, "0", "°")) MarkDirty();
        }

        if (Ui.Fold(ref foldMap, "Minimap"))
        {
            s.Minimap = Toggle(s.Minimap, "Show minimap");
            s.MapHeadingUp = Toggle(s.MapHeadingUp, "Heading up (off = north up)");
            int rangeIndex = RangeIndex(s.MapRange);
            if (Ui.Choice("Range (km)", ref rangeIndex, RangeNames)) { s.MapRange = MapRanges[rangeIndex]; MarkDirty(); }
            s.MapSize = MenuRange("Map size", s.MapSize, 0.6f, 1.5f, 0.05f, (s.MapSize * 100f).ToString("0", IC) + "%");
            s.MapAirports = Toggle(s.MapAirports, "Runway locations");
            s.MapTraffic = Toggle(s.MapTraffic, "Game markers");
            s.MapWxr = Toggle(s.MapWxr, "Weather radar (WXR)");
        }

        if (Ui.Fold(ref foldFade, "Center fade / game UI"))
        {
            s.Fade = Toggle(s.Fade, "Fade lines around the aircraft");
            s.FadeRadius = MenuRange("Radius", s.FadeRadius, 0.05f, 0.45f, 0.01f, (s.FadeRadius * 100f).ToString("0", IC) + "%");
            s.FadeAlpha = MenuRange("Opacity", s.FadeAlpha, 0f, 1f, 0.05f, (s.FadeAlpha * 100f).ToString("0", IC) + "%");
            if (!vr) s.AvoidGameUi = Toggle(s.AvoidGameUi, "Clip lines at navball and instruments");
            s.FadeEdges = Toggle(s.FadeEdges, vr ? "Fade lines near the HUD edges" : "Fade lines near screen edges");
        }

        if (Ui.Fold(ref foldLayout, "Layout"))
        {
            s.HudScale = MenuRange("Size", s.HudScale, 0.5f, 2f, 0.05f, (s.HudScale * 100f).ToString("0", IC) + "%");
            s.ColSpread = MenuRange("Columns", s.ColSpread, 0.2f, 0.8f, 0.01f, s.ColSpread.ToString("0.00", IC));
            s.ColY = MenuRange("Col height", s.ColY, 0.2f, 0.75f, 0.01f, s.ColY.ToString("0.00", IC));
            s.TapeY = MenuRange("Tape height", s.TapeY, 0.03f, 0.3f, 0.005f, s.TapeY.ToString("0.000", IC));
            if (menuTab == 2)
            {
                // VR: HUD 영역의 세로 시야와 초점 거리. 글자 각크기는 Size 로만 바뀐다.
                s.HmdFov = MenuRange("HUD area", s.HmdFov, 40f, 100f, 1f, s.HmdFov.ToString("0", IC) + "°");
                s.HmdDistance = MenuRange("Distance", s.HmdDistance, 2f, 60f, 1f, s.HmdDistance.ToString("0", IC) + " m");
            }
        }

        if (Ui.Fold(ref foldColor, "Colors"))
            DrawColorEditor(s);

        if (Ui.Fold(ref foldWarn, "Warnings"))
        {
            s.WarnStall = Toggle(s.WarnStall, "STALL");
            s.StallAoa = MenuRange("AoA limit", s.StallAoa, 5f, 60f, 1f, s.StallAoa.ToString("0", IC) + "°");
            float minSpd = s.StallSpeed * mSpdF;
            float maxSpd = 120f * mSpdF;
            float stepSpd = mSpdF >= 3f ? 5f : 1f;
            float ns = MenuRange("Min speed", minSpd, 0f, maxSpd, stepSpd, minSpd <= 0f ? "off" : minSpd.ToString("0", IC) + " " + mSpdU);
            if (ns != minSpd) s.StallSpeed = ns / mSpdF;
            s.WarnGround = Toggle(s.WarnGround, "PULL UP (terrain / sea ahead)");
            s.GroundTime = MenuRange("Warn time", s.GroundTime, 1f, 20f, 0.5f, s.GroundTime.ToString("0.0", IC) + " s");
        }

        if (Ui.Fold(ref foldAdvanced, "Advanced (all views)"))
        {
            if (!vr && Ui.ScaleRow(ref common.UiScale)) MarkDirty();
            common.ShowButton = Toggle(common.ShowButton, vr ? "Show HUD in the tablet mod list" : "Screen button (drag to move)");
            if (!vr && Ui.Button("Reset button position")) { common.ButtonPos = new Vector2(-1f, -1f); win.Unplace(); MarkDirty(); }
            if (vr && Ui.Button("Dump VR info")) DumpHmdInfo();
            if (!vr) common.ClassicText = Toggle(common.ClassicText, "Classic text (1.22 OnGUI, to compare)");
            Ui.Label("Keys: " + Keys.Label(common.KeyHud) + " HUD on/off, " + Keys.Label(common.KeyButton) + " hide/show mod buttons and menus"
                + (common.KeyMenu != KeyCode.None ? ", " + Keys.Label(common.KeyMenu) + " menu" : ""));
        }

        win.EndBody();

        switch (Ui.Footer(true, true))
        {
            case Ui.FooterDefaults:
            {
                // 편집 중인 탭의 프로필만 되돌린다. 화면 버튼·단축키·UI 크기는 그대로 둔다
                if (menuTab == 2) hmd = NewHmdSettings();
                else if (menuTab == 1) cockpit = new Settings { DrawBehind = false };
                else external = new Settings();
                nextUnitCheck = 0f;
                MarkDirty();
                break;
            }
            case Ui.FooterReload: FlushSave(); if (LoadConfig()) Show("cfg reloaded"); break;
            case Ui.FooterClose: win.Close(); FlushSave(); break;
        }
        int foldSig = (foldElements ? 1 : 0) | (foldFade ? 2 : 0) | (foldLayout ? 4 : 0) |
                      (foldColor ? 8 : 0) | (foldWarn ? 16 : 0) | (foldAdvanced ? 32 : 0) | (foldMap ? 64 : 0);
        if (foldSig != menuFoldSig)
        {
            if (menuFoldSig >= 0) shrinkMenu = true;
            menuFoldSig = foldSig;
        }
        ModWindow.DragBar();
    }

    Color GetTargetColor(Settings s) { return colorTarget == 1 ? s.PullColor : colorTarget == 2 ? s.StallColor : s.Color; }

    void SetTargetColor(Settings s, Color c)
    {
        if (colorTarget == 1) s.PullColor = c;
        else if (colorTarget == 2) s.StallColor = c;
        else s.Color = c;
        MarkDirty();
    }

    void DrawColorEditor(Settings s)
    {
        string[] targets = { "HUD", "PULL UP", "STALL" };
        int t = colorTarget;
        if (Ui.Choice("Edit", ref t, targets)) { colorTarget = t; GUI.FocusControl(null); }
        Color c = GetTargetColor(s);
        if (Ui.ColorEditor((menuTab == 2 ? "hmd" : menuTab == 1 ? "cockpit" : "external") + colorTarget, ref c, Swatches, 0.2f, Show)) SetTargetColor(s, c);
        s.Outline = Toggle(s.Outline, "Dark outline");
    }

    // 범위 슬라이더 (공용 Ui.Range, step 단위로 맞춤). 바뀌면 저장 예약.
    float MenuRange(string label, float value, float min, float max, float step, string shown)
    {
        float v = value;
        if (Ui.Range(label, ref v, min, max, step, shown)) MarkDirty();
        return v;
    }

    // ---------------- NGUI 클릭 차단 (공용 NguiBlocker) ----------------
    // 게임 UI 는 NGUI UICamera 가 레이어 9 콜라이더로 쏜 레이캐스트로 클릭을 받는다.
    // 메뉴와 버튼 위치에 레이어 9 BoxCollider 를 두면 그 아래의 게임 UI 로 클릭이 가지 않는다.

    void LateUpdate()
    {
        if (cfg.HideFtLabels && !worldOpen && mainCam != null && HudVisible() && InFlight())
        {
            if (labelMask == null) labelMask = new FtLabelMask();
            var current = FindAircraft();
            labelMask.Prepare(ReferenceEquals(ac, current) ? ac as Component : null, cockpitT, int.MaxValue, 0);
        }
        else labelMask?.Reset();
        if (GameUi.HmdActive)
        {
            // The tablet edits the same route without opening the desktop IMGUI planner.
            blocker.HideAll();
            if (worldOpen) ClosePlanner();
            bool showUi = !GameUi.HideModUi;
            float s = UiScale;
            if (btn.SyncVr(showUi && common.ShowButton, "HUD", common.HudOn, win.Open, s) == ScreenButton.Clicked) ToggleMenu();
            SyncNavigation(showUi && (common.ShowButton || win.Open));
            win.SyncVr(DrawMenuWindow, showUi, s, btn.Slot);
            toast.SyncVr();
            return;
        }
        ReleaseNavigation();
        btn.DestroyVr();
        win.DestroyVr();
        blocker.Set(0, menuOpenRect.width > 0f, menuOpenRect, drawnScale);
        blocker.Set(1, buttonRect.width > 0f, buttonRect, drawnScale);
        blocker.Set(2, mapVisible && MapButtonsActive(), RangeBar(), 1f);
        blocker.Set(3, worldOpen, new Rect(0, 0, Screen.width, Screen.height), 1f);
    }
}

// HUD 선·글자를 메뉴보다 아래(GUI.depth 10)에 그리는 컴포넌트. FlightHud.Awake 에서 붙인다.
public class FlightHudGui : MonoBehaviour
{
    internal FlightHud Owner;

    void OnGUI()
    {
        GUI.depth = 10;
        if (Owner != null && Owner.isActiveAndEnabled) Owner.HudGUI();
    }
}

// SimplePlanesModServiceProvider 는 abstract 라서 모드 쪽에서 하위 클래스를 하나 둬야 한다 (ModTools 템플릿의 ServiceProvider 와 같은 방식).
public class FlightHudServiceProvider : SimplePlanesModServiceProvider
{
    static FlightHudServiceProvider instance;
    public static FlightHudServiceProvider Instance { get { return instance ?? (instance = new FlightHudServiceProvider()); } }
}
