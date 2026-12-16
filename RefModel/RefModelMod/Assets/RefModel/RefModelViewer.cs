// RefModelViewer.cs - SimplePlanes 디자이너에 3D 모델 와이어프레임(선)을 띄우는 모드 스크립트. v3.4 (2026-11-19)
// 파일: %USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\RefModels\ (refmodel.cfg, *.obj / *.gltf / *.glb, 하위 폴더 3단계까지)
// 설정: refmodel.cfg 의 전역 값 + 모델별 [model: 상대경로] 섹션 (위치·회전·크기·선 설정은 모델마다 따로 저장).
// 회전(pitch/yaw/roll)은 Transform 이 아니라 정점에 구워 넣는다 (단면선이 회전 후에도 SP 축에 수직).
// 선 생성(RefModelGeometry.cs): 특징선(edgeangle) + 선택적 단면선(frames: Z 단면, ribs: X 단면, profile: 중심선).
//   읽기와 선 계산은 백그라운드 스레드에서 하고, Mesh 생성만 메인 스레드에서 한다.
// 조작은 메뉴로만 한다 (키보드 단축키 없음: 디자이너의 NGUI UIKeyBinding 단축키와 겹치기 때문).
//   메뉴: 디자이너 버튼(ModTools CreateDesignerButton, 실패하면 우하단에 직접 그린 버튼)으로 여는 OnGUI 창. UI 글자는 영어만.
//   창·부품·메시지·클릭 차단은 공용 UI 코드(ModUi.cs)로 그린다.
//   cfg 는 1초마다 바뀌었는지 확인해 자동으로 다시 읽는다.
// 기준: world(월드 원점) 또는 cockpit(조종석 부품 기준, 조종석을 옮기면 따라감).
//   cockpit 모드: 모델의 anchorpivot 점(기본 center = 바운딩박스 중심)을 조종석 위치 + anchoroffset 에 둔다.
// 클릭 차단: 디자이너는 NGUI(UICamera, 레이어 9 콜라이더 레이캐스트)로 입력을 받으므로, 게임의 DevConsoleInputBlocker
//   프리팹(레이어 9 BoxCollider)을 UI Root 아래에 두고 매 프레임 메뉴 창 크기에 맞춘다 (Overload 모드와 같은 원리).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Jundroo.SimplePlanes.ModTools;
using SgModUi;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public class RefModelViewer : MonoBehaviour
{
    public const string Version = "3.5";

    string file = "";
    Vector3 position = Vector3.zero;
    Vector3 rotation = Vector3.zero;
    float scale = 1f;
    Color color = new Color(0.22f, 0.91f, 1f, 0.85f);
    bool xray = true;
    bool visible = true;
    bool mirrorX = false;
    string parentName = "";
    float nudge = 0.1f;
    int layer = -1;
    bool anchorCockpit = false;
    // 디자이너에서 부품 오브젝트 이름은 partType("FlightComputer-1")이 아니라 표시 이름("Flight Computer")이다.
    const string DefaultAnchorNames = "Flight Computer, Cockpit";
    const string OldDefaultAnchorNames = "FlightComputer-1, Cockpit";
    string anchorNames = DefaultAnchorNames;
    string anchorPivot = "center";
    Vector3 anchorOffset = Vector3.zero;
    bool anchorRotate = false;
    float edgeAngle = 30f;
    float frames = 0f;
    float frameWidth = 0f;
    float ribs = 0f;
    float ribStart = 1f;
    bool profile = false;
    float rotStep = 1f;

    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    string dir, cfgPath;
    GameObject lineObj;
    Mesh mesh;
    Material mat;
    readonly Toast toast = new Toast("RefModel", 1);   // 메시지 1번 줄 (0번은 ViewDistance)
    CfgWatcher watcher;
    float uiScale = 0f;   // 메뉴 크기, 0 = 자동
    int lineCount;

    void Start()
    {
        dir = Path.Combine(Application.persistentDataPath, "RefModels");
        cfgPath = Path.Combine(dir, "refmodel.cfg");
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(cfgPath)) SaveConfig();
        }
        catch (Exception e) { Show("folder error " + e.Message); }
        watcher = new CfgWatcher(cfgPath);
        ReloadAll();
        if (Cfg.ReadVersion(cfgPath, "RefModel") != Version) SaveConfig();   // 새 형식(첫 줄 버전, enabled, uiscale)으로 다시 쓴다
        CreateMenuButton();
    }

    void OnDestroy()
    {
        if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); }
        try { if (designerButton != null) designerButton.Show = false; } catch (Exception) { }
        blocker.Destroy();
        GameKeyboard.Release();
        if (iconSprite != null) Destroy(iconSprite);
        if (iconTex != null) Destroy(iconTex);
        if (lineObj != null) Destroy(lineObj);
        if (mesh != null) Destroy(mesh);
        if (mat != null) Destroy(mat);
    }

    void Update()
    {
        if (saveAt >= 0f && Time.realtimeSinceStartup >= saveAt) { saveAt = -1f; SaveConfig(); }
        if (watcher != null && watcher.Changed()) { ReloadAll(); RefreshObjList(); Show("cfg reloaded"); }
        GameKeyboard.Update();
        PumpBuild();
        KeepParent();
    }

    void SetAnchor(bool cockpit)
    {
        anchorCockpit = cockpit;
        anchorT = null;
        anchorWarned = false;
        nextAnchorSearch = 0f;
        ApplyTransform();
        MarkDirty();
        if (!anchorCockpit) Show("anchor: world origin");
    }

    void Nudge(Vector3 d)
    {
        if (anchorCockpit) anchorOffset += d; else position += d;
        ApplyTransform();
        MarkDirty();
    }

    void OnGUI()
    {
        float s = UiScale;
        drawnScale = s;
        menuDrawn = fallbackDrawn = new Rect();
        if (GameUi.HideModUi) return;   // 게임 대화상자가 열려 있으면 숨긴다
        DrawMenuGUI();
        toast.Draw(s);
    }

    void Show(string s) { toast.Show(s, 4f); }

    void ReloadAll()
    {
        LoadConfig();
        EnsureLineObj();
        ApplyLook();
        ApplyTransform();
        RequestBuild(true);
    }

    // ---------------- 설정 (전역 + 모델별) ----------------
    // 모델마다 다른 값: 위치, 회전, 크기, 좌우 반전, pivot, cockpit offset, 선 설정. 나머지(색, 투시, 표시, 기준 등)는 전역.

    class ModelSettings
    {
        public Vector3 Position, Rotation, AnchorOffset;
        public float Scale = 1f, EdgeAngle = 30f, Frames = 0f, FrameWidth = 0f, Ribs = 0f, RibStart = 1f;
        public bool Profile, MirrorX;
        public string AnchorPivot = "center";
        public ModelSettings Clone() { return (ModelSettings)MemberwiseClone(); }
    }

    ModelSettings modelDefaults = new ModelSettings();
    readonly Dictionary<string, ModelSettings> modelSettings = new Dictionary<string, ModelSettings>(StringComparer.OrdinalIgnoreCase);

    ModelSettings CaptureModel()
    {
        return new ModelSettings
        {
            Position = position, Rotation = rotation, AnchorOffset = anchorOffset, Scale = scale,
            EdgeAngle = edgeAngle, Frames = frames, FrameWidth = frameWidth, Ribs = ribs, RibStart = ribStart,
            Profile = profile, MirrorX = mirrorX, AnchorPivot = anchorPivot
        };
    }

    void ApplyModel(ModelSettings s)
    {
        position = s.Position; rotation = s.Rotation; anchorOffset = s.AnchorOffset; scale = s.Scale;
        edgeAngle = s.EdgeAngle; frames = s.Frames; frameWidth = s.FrameWidth; ribs = s.Ribs; ribStart = s.RibStart;
        profile = s.Profile; mirrorX = s.MirrorX; anchorPivot = s.AnchorPivot;
    }

    ModelSettings SettingsFor(string rel)
    {
        ModelSettings s;
        if (!string.IsNullOrEmpty(rel) && modelSettings.TryGetValue(rel, out s)) return s.Clone();
        return modelDefaults.Clone();
    }

    static string NormRel(string rel) { return (rel ?? "").Trim().Replace('\\', '/'); }

    static bool SetModelKey(ModelSettings s, string k, string v)
    {
        switch (k)
        {
            case "position": s.Position = V3(v); return true;
            case "rotation": s.Rotation = V3(v); return true;
            case "scale": s.Scale = F(v); return true;
            case "mirrorx": s.MirrorX = B(v); return true;
            case "anchorpivot": s.AnchorPivot = v; return true;
            case "anchoroffset": s.AnchorOffset = V3(v); return true;
            case "edgeangle": s.EdgeAngle = Mathf.Clamp(F(v), 0f, 180f); return true;
            case "frames": s.Frames = Mathf.Max(0f, F(v)); return true;
            case "framewidth": s.FrameWidth = Mathf.Max(0f, F(v)); return true;
            case "ribs": s.Ribs = Mathf.Max(0f, F(v)); return true;
            case "ribstart": s.RibStart = Mathf.Max(0f, F(v)); return true;
            case "profile": s.Profile = B(v); return true;
        }
        return false;
    }

    void SetGlobalKey(string k, string v)
    {
        switch (k)
        {
            case "file": file = NormRel(v); break;
            case "color": color = Col(v); break;
            case "xray": xray = B(v); break;
            case "enabled":
            case "visible": visible = B(v); break;   // visible = 3.3 이전 이름
            case "uiscale": uiScale = F(v); break;
            case "parent": parentName = v; break;
            case "nudge": nudge = F(v); break;
            case "rotstep": rotStep = F(v); break;
            case "layer": layer = int.Parse(v, IC); break;
            case "anchor": anchorCockpit = v.Trim().ToLowerInvariant() == "cockpit"; break;
            case "anchornames": anchorNames = v == OldDefaultAnchorNames ? DefaultAnchorNames : v; break;
            case "anchorrotate": anchorRotate = B(v); break;
        }
    }

    void LoadConfig()
    {
        if (watcher != null) watcher.Mark();
        modelSettings.Clear();
        var defaults = new ModelSettings();
        if (File.Exists(cfgPath))
        {
            var sections = new List<KeyValuePair<string, List<string[]>>>();
            List<string[]> cur = null;
            foreach (var raw in File.ReadAllLines(cfgPath))
            {
                var line = raw;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                string t = line.Trim();
                if (t.StartsWith("[") && t.EndsWith("]"))
                {
                    string inner = t.Substring(1, t.Length - 2).Trim();
                    cur = new List<string[]>();
                    if (inner.StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                        sections.Add(new KeyValuePair<string, List<string[]>>(NormRel(inner.Substring(6)), cur));
                    continue;
                }
                int eq = t.IndexOf('=');
                if (eq < 0) continue;
                string k = t.Substring(0, eq).Trim().ToLowerInvariant();
                string v = t.Substring(eq + 1).Trim();
                if (cur != null) { cur.Add(new[] { k, v, raw }); continue; }
                try { if (!SetModelKey(defaults, k, v)) SetGlobalKey(k, v); }
                catch (Exception) { Show("bad cfg line: " + raw); }
            }
            foreach (var sec in sections)
            {
                var s = defaults.Clone();
                foreach (var kv in sec.Value)
                {
                    try { SetModelKey(s, kv[0], kv[1]); }
                    catch (Exception) { Show("bad cfg line: " + kv[2]); }
                }
                modelSettings[sec.Key] = s;
            }
        }
        modelDefaults = defaults;
        ApplyModel(SettingsFor(file));
    }

    static void WriteModel(StringBuilder sb, ModelSettings s)
    {
        sb.AppendLine("position = " + S3(s.Position) + "   # world mode: meters, x right / y up / z forward");
        sb.AppendLine("rotation = " + S3(s.Rotation) + "   # pitch, yaw, roll in degrees (+ nose up, + nose right, + right wing down)");
        sb.AppendLine("scale = " + s.Scale.ToString(IC));
        sb.AppendLine("mirrorx = " + (s.MirrorX ? "true" : "false"));
        sb.AppendLine("anchorpivot = " + s.AnchorPivot + "   # model point put on the cockpit: center | origin | x,y,z");
        sb.AppendLine("anchoroffset = " + S3(s.AnchorOffset) + "   # cockpit mode offset in meters");
        sb.AppendLine("edgeangle = " + s.EdgeAngle.ToString(IC) + "   # draw edges where faces bend more than this (degrees), 0 = all edges");
        sb.AppendLine("frames = " + s.Frames.ToString(IC) + "   # fuselage frames: Z section spacing in m, 0 = off");
        sb.AppendLine("framewidth = " + s.FrameWidth.ToString(IC) + "   # keep frame lines only where |x| < this (m), 0 = no limit");
        sb.AppendLine("ribs = " + s.Ribs.ToString(IC) + "   # wing/tail ribs: X section spacing in m, 0 = off");
        sb.AppendLine("ribstart = " + s.RibStart.ToString(IC) + "   # first rib at |x| = this (m)");
        sb.AppendLine("profile = " + (s.Profile ? "true" : "false") + "   # centerline side profile (x = 0 section)");
    }

    void SaveConfig()
    {
        try
        {
            if (!string.IsNullOrEmpty(file)) modelSettings[file] = CaptureModel();
            var sb = new StringBuilder();
            sb.AppendLine(Cfg.Header("RefModel", Version, "Edit and save; changes apply within 1 second."));
            sb.AppendLine("# ---- common settings (same names in ViewDistance, FlightHUD and RefModel) ----");
            Cfg.Line(sb, "enabled", visible ? "true" : "false", "show the reference model");
            Cfg.Line(sb, "uiscale", uiScale.ToString("0.##", IC), "menu size, 0 = auto (by screen height, 2 on 4K), or 0.5 - 4");
            sb.AppendLine("# ---- RefModel: global settings ----");
            sb.AppendLine("file = " + file + "   # model path inside RefModels (subfolders use /)");
            sb.AppendLine("color = " + string.Format(IC, "{0}, {1}, {2}, {3}", color.r, color.g, color.b, color.a));
            sb.AppendLine("xray = " + (xray ? "true" : "false"));
            sb.AppendLine("parent = " + parentName);
            sb.AppendLine("nudge = " + nudge.ToString(IC) + "   # offset step in meters (menu Step)");
            sb.AppendLine("rotstep = " + rotStep.ToString(IC) + "   # rotation step in degrees (menu Step)");
            sb.AppendLine("layer = " + layer.ToString(IC));
            sb.AppendLine("anchor = " + (anchorCockpit ? "cockpit" : "world") + "   # world | cockpit");
            sb.AppendLine("anchornames = " + anchorNames + "   # cockpit object name prefixes, comma separated, first wins");
            sb.AppendLine("anchorrotate = " + (anchorRotate ? "true" : "false") + "   # follow cockpit rotation too");
            sb.AppendLine();
            sb.AppendLine("# Defaults for models without their own [model: ...] section");
            WriteModel(sb, modelDefaults);
            var keys = new List<string>(modelSettings.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var k in keys)
            {
                sb.AppendLine();
                sb.AppendLine("[model: " + k + "]");
                WriteModel(sb, modelSettings[k]);
            }
            File.WriteAllText(cfgPath, sb.ToString(), new UTF8Encoding(false));
            if (watcher != null) watcher.Mark();
        }
        catch (Exception e) { Show("cfg save failed " + e.Message); }
    }

    static float F(string s) { return float.Parse(s.Trim(), IC); }
    static bool B(string s) { s = s.Trim().ToLowerInvariant(); return s == "true" || s == "1" || s == "yes" || s == "on"; }
    static Vector3 V3(string s) { var p = s.Split(','); return new Vector3(F(p[0]), F(p[1]), F(p[2])); }
    static Color Col(string s) { var p = s.Split(','); return new Color(F(p[0]), F(p[1]), F(p[2]), p.Length > 3 ? F(p[3]) : 1f); }
    static string S3(Vector3 v) { return string.Format(IC, "{0}, {1}, {2}", v.x, v.y, v.z); }

    // ---------------- 모델 읽기 / 선 생성 (백그라운드) ----------------

    class BuildJob
    {
        public string Path, Key, Rel;
        public bool Mirror;
        public RefLineParams Prm;
        public RefGeometry Geo;      // null 이면 파일을 새로 읽는다
        public RefLineSet Result;
        public string Error;
        public bool Loaded;
        public volatile bool Done;
    }

    BuildJob job;
    bool buildPending, reloadPending;
    float rebuildAt = -1f;
    RefGeometry geoCache;
    string geoKey;
    string lastStats = "", lastBounds = "";

    void EnsureLineObj()
    {
        if (lineObj != null) return;
        lineObj = new GameObject("RefModelLines");
        lineObj.AddComponent<MeshFilter>();
        var mr = lineObj.AddComponent<MeshRenderer>();
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
    }

    const int ModelSearchDepth = 3;

    List<string> ListModels() { return RefModelLoader.ListModels(dir, ModelSearchDepth); }

    // cfg 의 file 이 없으면 폴더의 첫 모델을 쓴다 (그 모델의 설정으로 바꾼다).
    string ResolveModelPath()
    {
        if (!string.IsNullOrEmpty(file))
        {
            string p = RefModelLoader.ToFullPath(dir, file);
            if (File.Exists(p)) return p;
        }
        var models = ListModels();
        if (models.Count == 0) return null;
        file = models[0];
        ApplyModel(SettingsFor(file));
        return RefModelLoader.ToFullPath(dir, file);
    }

    RefLineParams CurrentLineParams()
    {
        return new RefLineParams
        {
            EdgeAngle = edgeAngle, Frames = frames, FrameWidth = frameWidth, Ribs = ribs, RibStart = ribStart, Profile = profile,
            Pitch = rotation.x, Yaw = rotation.y, Roll = rotation.z
        };
    }

    void RequestBuild(bool reloadFile)
    {
        if (reloadFile) reloadPending = true;
        buildPending = true;
    }

    // 선 설정 슬라이더: 손을 뗀 뒤 0.3 초 후에 한 번 다시 만든다.
    void LineParamChanged()
    {
        rebuildAt = Time.realtimeSinceStartup + 0.3f;
        MarkDirty();
    }

    void PumpBuild()
    {
        if (job != null)
        {
            if (!job.Done) return;
            var j = job;
            job = null;
            FinishBuild(j);
        }
        if (rebuildAt >= 0f && Time.realtimeSinceStartup >= rebuildAt) { rebuildAt = -1f; buildPending = true; }
        if (!buildPending) return;
        buildPending = false;
        bool reload = reloadPending;
        reloadPending = false;

        string path = ResolveModelPath();
        if (path == null) { Show("put a model (.obj .gltf .glb) into: " + dir); return; }
        string key;
        try { key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks.ToString(IC) + "|" + (mirrorX ? "m" : ""); }
        catch (Exception e) { Show("cannot read " + file + ": " + e.Message); return; }

        var nj = new BuildJob { Path = path, Key = key, Rel = file, Mirror = mirrorX, Prm = CurrentLineParams() };
        if (!reload && geoCache != null && geoKey == key) nj.Geo = geoCache;
        else Show("loading " + file + " ...");
        job = nj;
        ThreadPool.QueueUserWorkItem(RunBuild, nj);
    }

    static void RunBuild(object state)
    {
        var j = (BuildJob)state;
        try
        {
            if (j.Geo == null) { j.Geo = RefModelLoader.Load(j.Path, j.Mirror); j.Loaded = true; }
            if (!j.Geo.Prepared) j.Geo.Prepare();
            j.Result = RefLines.Build(j.Geo, j.Prm);
        }
        catch (Exception e) { j.Error = e.GetType().Name + ": " + e.Message; }
        finally { j.Done = true; }
    }

    void FinishBuild(BuildJob j)
    {
        if (j.Error != null) { Show("load failed (" + j.Rel + "): " + j.Error); return; }
        geoCache = j.Geo;
        geoKey = j.Key;
        var r = j.Result;

        EnsureLineObj();
        if (mesh != null) Destroy(mesh);
        mesh = new Mesh();
        mesh.name = "RefModel " + j.Rel;
        if (r.Vertices.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(r.Vertices);
        mesh.SetIndices(r.Indices.ToArray(), MeshTopology.Lines, 0);
        mesh.RecalculateBounds();
        lineObj.GetComponent<MeshFilter>().sharedMesh = mesh;
        lineCount = r.LineCount;
        ApplyLook();
        ApplyTransform();

        var g = j.Geo;
        lastBounds = string.Format(IC, "min ({0:0.###}, {1:0.###}, {2:0.###}) max ({3:0.###}, {4:0.###}, {5:0.###}) after rotation {6}",
            r.Min.x, r.Min.y, r.Min.z, r.Max.x, r.Max.y, r.Max.z, S3(rotation));
        lastStats = string.Format(IC, "{0} [{1}] {2} tris, {3} lines (edges {4}, frames {5}, ribs {6}, profile {7}, explicit {8})",
            j.Rel, g.Format, g.Tris != null ? g.Tris.Length / 3 : 0, r.LineCount, r.EdgeLines, r.FrameLines, r.RibLines, r.ProfileLines, r.ExplicitLines);
        string timing = j.Loaded
            ? string.Format(IC, " in {0:0} ms (read {1:0}, prepare {2:0}, lines {3:0})", g.LoadMs + g.PrepareMs + r.BuildMs, g.LoadMs, g.PrepareMs, r.BuildMs)
            : string.Format(IC, " in {0:0} ms", r.BuildMs);
        Show(lastStats + timing);
    }

    void ApplyLook()
    {
        if (lineObj == null) return;
        if (mat == null)
        {
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) sh = Shader.Find("Unlit/Color");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null) { Show("no usable shader"); return; }
            mat = new Material(sh);
            mat.hideFlags = HideFlags.HideAndDontSave;
        }
        mat.color = color;
        if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        if (mat.HasProperty("_Cull")) mat.SetInt("_Cull", (int)CullMode.Off);
        if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
        if (mat.HasProperty("_ZTest")) mat.SetInt("_ZTest", (int)(xray ? CompareFunction.Always : CompareFunction.LessEqual));
        mat.renderQueue = xray ? 4000 : 3000;
        lineObj.GetComponent<MeshRenderer>().sharedMaterial = mat;
        lineObj.SetActive(visible);
        lineObj.layer = layer >= 0 ? layer : gameObject.layer;
    }

    Transform currentParent;

    void ApplyTransform()
    {
        if (lineObj == null) return;
        if (anchorCockpit) { FollowAnchor(true); return; }
        Transform parent = null;
        if (!string.IsNullOrEmpty(parentName))
        {
            var go = GameObject.Find(parentName);
            if (go != null) parent = go.transform;
        }
        currentParent = parent;
        lineObj.transform.SetParent(parent, false);
        lineObj.transform.localPosition = position;
        lineObj.transform.localRotation = Quaternion.identity; // 회전은 정점에 구워져 있다
        lineObj.transform.localScale = Vector3.one * scale;
    }

    float nextParentCheck;

    void LateUpdate()
    {
        if (anchorCockpit) FollowAnchor(false);
        blocker.Set(0, menuDrawn.width > 0f, menuDrawn, drawnScale);
        blocker.Set(1, fallbackDrawn.width > 0f, fallbackDrawn, drawnScale);
    }

    Transform anchorT;
    float nextAnchorSearch;
    bool anchorWarned;

    Vector3 PivotLocal()
    {
        string p = (anchorPivot ?? "").Trim().ToLowerInvariant();
        if (p == "origin") return Vector3.zero;
        if (p == "center" || p == "" || mesh == null)
            return mesh != null ? mesh.bounds.center : Vector3.zero;
        try { return V3(anchorPivot); } catch (Exception) { return mesh.bounds.center; }
    }

    void FollowAnchor(bool force)
    {
        if (lineObj == null) return;
        if (anchorT == null && (force || Time.realtimeSinceStartup >= nextAnchorSearch))
        {
            anchorT = FindAnchor();
            nextAnchorSearch = Time.realtimeSinceStartup + 1f;
            if (anchorT != null) { anchorWarned = false; Show("anchor: cockpit " + PathOf(anchorT)); }
            else if (!anchorWarned) { anchorWarned = true; Show("anchor: cockpit NOT FOUND - press Dump scene in the menu and check scene_dump.txt"); }
        }
        if (lineObj.transform.parent != null) lineObj.transform.SetParent(null, false);
        lineObj.transform.localScale = Vector3.one * scale;
        // 모델 회전은 정점에 구워져 있으므로 여기서는 조종석 회전(anchorrotate)만 따른다.
        if (anchorT == null)
        {
            lineObj.transform.rotation = Quaternion.identity;
            lineObj.transform.position = anchorOffset - PivotLocal() * scale;
            return;
        }
        Quaternion baseRot = anchorRotate ? anchorT.rotation : Quaternion.identity;
        lineObj.transform.rotation = baseRot;
        lineObj.transform.position = anchorT.position + baseRot * (anchorOffset - PivotLocal() * scale);
    }

    string[] AnchorPatterns()
    {
        var list = new List<string>();
        foreach (var x in (anchorNames ?? "").Split(','))
        {
            var t = x.Trim();
            if (t.Length > 0) list.Add(t);
        }
        return list.ToArray();
    }

    // 기체 부품은 Designer(Clone)/AircraftContainer 아래에 있다. 찾으면 그 아래만, 못 찾으면 장면 전체를 뒤진다.
    List<Transform> AnchorSearchRoots()
    {
        var roots = new List<Transform>();
        var all = new List<Transform>();
        for (int s = 0; s < SceneManager.sceneCount; s++)
        {
            var sc = SceneManager.GetSceneAt(s);
            if (!sc.isLoaded) continue;
            foreach (var root in sc.GetRootGameObjects())
            {
                all.Add(root.transform);
                var ac = root.transform.Find("AircraftContainer");
                if (ac != null) roots.Add(ac);
            }
        }
        return roots.Count > 0 ? roots : all;
    }

    Transform FindAnchor()
    {
        var pats = AnchorPatterns();
        Transform best = null;
        int bestRank = int.MaxValue;
        foreach (var root in AnchorSearchRoots())
        {
            {
                foreach (var t in root.GetComponentsInChildren<Transform>(false))
                {
                    if (lineObj != null && t == lineObj.transform) continue;
                    if (t.gameObject.layer == 5 || t.gameObject.layer == 9) continue;
                    for (int i = 0; i < pats.Length && i < bestRank; i++)
                    {
                        if (t.name.StartsWith(pats[i], StringComparison.OrdinalIgnoreCase))
                        {
                            best = t;
                            bestRank = i;
                            break;
                        }
                    }
                }
            }
        }
        return best;
    }

    static string PathOf(Transform t)
    {
        if (t == null) return "(none)";
        string p = t.name;
        int guard = 0;
        for (var c = t.parent; c != null && guard < 8; c = c.parent, guard++) p = c.name + "/" + p;
        return p;
    }

    void KeepParent()
    {
        if (anchorCockpit) return;
        if (string.IsNullOrEmpty(parentName) || lineObj == null) return;
        if (Time.realtimeSinceStartup < nextParentCheck) return;
        nextParentCheck = Time.realtimeSinceStartup + 1f;
        if (currentParent == null || lineObj.transform.parent != currentParent) ApplyTransform();
    }

    void DumpScene()
    {
        var sb = new StringBuilder();
        sb.AppendLine("RefModel " + Version + " scene dump " + DateTime.Now.ToString("s"));
        sb.AppendLine("this object: " + gameObject.name + " layer " + gameObject.layer + " scene " + gameObject.scene.name);
        for (int s = 0; s < SceneManager.sceneCount; s++)
        {
            var sc = SceneManager.GetSceneAt(s);
            sb.AppendLine("== scene " + sc.name + " loaded=" + sc.isLoaded);
            if (!sc.isLoaded) continue;
            foreach (var go in sc.GetRootGameObjects()) DumpObj(sb, go.transform, 0);
        }
        sb.AppendLine("== anchor candidates (name contains cockpit / computer / seat), anchornames = " + anchorNames);
        sb.AppendLine("chosen: " + PathOf(FindAnchor()));
        int nc = 0;
        for (int s = 0; s < SceneManager.sceneCount && nc < 200; s++)
        {
            var sc = SceneManager.GetSceneAt(s);
            if (!sc.isLoaded) continue;
            foreach (var root in sc.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    string n = t.name.ToLowerInvariant();
                    if (n.Contains("cockpit") || n.Contains("computer") || n.Contains("seat"))
                    {
                        sb.AppendLine(string.Format(IC, "  {0} [active {1}, layer {2}] pos {3} rot {4}",
                            PathOf(t), t.gameObject.activeInHierarchy, t.gameObject.layer, t.position, t.eulerAngles));
                        if (++nc >= 200) break;
                    }
                }
        }
        sb.AppendLine("== RefModel geometry");
        sb.AppendLine("  " + (string.IsNullOrEmpty(lastStats) ? "(not loaded)" : lastStats));
        if (!string.IsNullOrEmpty(lastBounds)) sb.AppendLine("  bounds " + lastBounds + " (model space, before scale)");
        sb.AppendLine("  per-model settings: " + modelSettings.Count + " sections, current " + file);
        DumpKeyBindings(sb);
        sb.AppendLine("== RefModel input blockers (NGUI, layer 9)");
        sb.Append(blocker.Describe());
        sb.AppendLine("== cameras");
        foreach (var cam in Camera.allCameras)
            sb.AppendLine(string.Format(IC, "{0} pos {1} mask {2:X8} depth {3} enabled {4}",
                cam.name, cam.transform.position, cam.cullingMask, cam.depth, cam.enabled));
        string outp = Path.Combine(dir, "scene_dump.txt");
        File.WriteAllText(outp, sb.ToString(), new UTF8Encoding(false));
        Show("scene dump saved: " + outp);
    }

    static void DumpObj(StringBuilder sb, Transform t, int depth)
    {
        if (depth > 3) return;
        sb.Append(new string(' ', depth * 2));
        sb.AppendLine(string.Format(IC, "{0} [active {1}, layer {2}] pos {3} rot {4} children {5}",
            t.name, t.gameObject.activeInHierarchy, t.gameObject.layer, t.position, t.eulerAngles, t.childCount));
        if (t.childCount > 40) { sb.AppendLine(new string(' ', depth * 2 + 2) + "... (many children)"); return; }
        for (int i = 0; i < t.childCount; i++) DumpObj(sb, t.GetChild(i), depth + 1);
    }

    // ---------------- v3 디자이너 메뉴 ----------------

    readonly ModWindow win = new ModWindow(0x52464D, "RefModel " + Version);
    readonly NguiBlocker blocker = new NguiBlocker("RefModel", 2);
    Rect menuDrawn, fallbackDrawn;
    float drawnScale = 1f;
    Vector2 objScroll;
    List<string> objList = new List<string>();
    Dictionary<string, string> objNames = new Dictionary<string, string>();
    // 메뉴 구역 펼침 상태 (디자이너를 다시 열어도 게임을 끄기 전까지 유지)
    static bool foldPosition = true, foldRotation = true, foldColor = false, foldLines = true, foldModel = true, foldAdvanced = false;
    static readonly float[] RotSteps = { 1f, 5f, 15f, 90f };
    IDesignerButton designerButton;
    bool useFallbackButton;
    Rect fallbackRect;
    Texture2D iconTex;
    Sprite iconSprite;
    float saveAt = -1f;
    static readonly float[] Steps = { 0.01f, 0.1f, 1f };

    static readonly Color[] Swatches =
    {
        new Color(0.22f, 0.91f, 1f), Color.white, new Color(1f, 0.92f, 0.2f), new Color(1f, 0.55f, 0.1f),
        new Color(1f, 0.25f, 0.25f), new Color(0.3f, 1f, 0.3f), new Color(1f, 0.3f, 1f), Color.black
    };

    // 4K 화면에서도 1080p 기준 크기로 보이도록 OnGUI 를 확대한다 (공용 규칙: 0 = 자동, 0.25 단위).
    float UiScale { get { return Ui.Scale(uiScale); } }

    void MarkDirty() { saveAt = Time.realtimeSinceStartup + 0.5f; }

    void FlushSave() { if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); } }

    void CreateMenuButton()
    {
        try
        {
            iconSprite = MakeIcon();
            var ui = RefModelServiceProvider.Instance.UserInterface;
            designerButton = ui != null ? ui.CreateDesignerButton(iconSprite, "RefModel", ToggleMenu) : null;
            useFallbackButton = designerButton == null;
            if (useFallbackButton) Show("menu button: fallback (designer button returned null)");
            else Debug.Log("[RefModel] menu button: designer button");
        }
        catch (Exception e)
        {
            useFallbackButton = true;
            Show("menu button: fallback (" + e.GetType().Name + ")");
            Debug.Log("[RefModel] designer button failed: " + e);
        }
    }

    void ToggleMenu()
    {
        win.Toggle();
        if (win.Open) RefreshObjList();
        else FlushSave();
    }

    void RefreshObjList()
    {
        try { objList = ListModels(); objNames = RefModelLoader.DisplayNames(objList); }
        catch (Exception e) { objList = new List<string>(); objNames = new Dictionary<string, string>(); Show("list failed: " + e.Message); }
    }

    // 모델을 바꾸면 지금 모델의 값을 그 모델 섹션에 저장하고, 새 모델의 값(없으면 기본값)으로 바꾼다.
    void LoadModel(string name)
    {
        if (!string.IsNullOrEmpty(file)) modelSettings[file] = CaptureModel();
        file = name;
        ApplyModel(SettingsFor(name));
        rebuildAt = -1f;
        saveAt = -1f;
        SaveConfig();
        ApplyTransform();
        RequestBuild(true);
    }

    void RotateModel(int axis, float deg)
    {
        Vector3 r = rotation;
        r[axis] = WrapAngle(r[axis] + deg);
        rotation = r;
        LineParamChanged();
    }

    static float WrapAngle(float a)
    {
        a = (float)Math.Round(a, 3) % 360f;
        if (a > 180f) a -= 360f;
        if (a <= -180f) a += 360f;
        return a;
    }

    void SetScale(float v)
    {
        scale = Mathf.Clamp(v, 0.001f, 1000f);
        ApplyTransform();
        MarkDirty();
    }

    // 투명 배경에 하늘색 와이어프레임 큐브를 그린 64x64 아이콘.
    Sprite MakeIcon()
    {
        const int n = 64;
        iconTex = new Texture2D(n, n, TextureFormat.RGBA32, false);
        iconTex.wrapMode = TextureWrapMode.Clamp;
        iconTex.SetPixels32(new Color32[n * n]);
        var c = new Color32(56, 232, 255, 255);
        int f0 = 10, f1 = 40, o = 13;
        var front = new[] { new Vector2(f0, f0), new Vector2(f1, f0), new Vector2(f1, f1), new Vector2(f0, f1) };
        for (int i = 0; i < 4; i++)
        {
            Vector2 a = front[i], b = front[(i + 1) % 4];
            Vector2 d = new Vector2(o, o);
            IconLine(a, b, c);
            IconLine(a + d, b + d, c);
            IconLine(a, a + d, c);
        }
        iconTex.Apply();
        return Sprite.Create(iconTex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
    }

    void IconLine(Vector2 a, Vector2 b, Color32 c)
    {
        int steps = Mathf.CeilToInt(Vector2.Distance(a, b) * 2f) + 1;
        for (int i = 0; i <= steps; i++)
        {
            Vector2 p = Vector2.Lerp(a, b, i / (float)steps);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    int x = Mathf.RoundToInt(p.x) + dx, y = Mathf.RoundToInt(p.y) + dy;
                    if (x >= 0 && y >= 0 && x < iconTex.width && y < iconTex.height) iconTex.SetPixel(x, y, c);
                }
        }
    }

    void DrawMenuGUI()
    {
        float s = UiScale;
        Matrix4x4 oldMatrix = Ui.PushScale(s);
        float w = Screen.width / s, h = Screen.height / s;

        // 대체 버튼: 화면 오른쪽 끝 열, Play 버튼 바로 위.
        fallbackRect = new Rect(w - 112, h - 190, 100, 34);
        if (useFallbackButton)
        {
            if (GUI.Button(fallbackRect, "RefModel")) ToggleMenu();
            fallbackDrawn = fallbackRect;
        }
        // 처음 위치: 오른쪽 툴바 옆, 위쪽
        Vector2 first = new Vector2(w - Ui.WindowWidth - 16f, Mathf.Max(16f, h - 160f - 880f));
        menuDrawn = win.Draw(DrawMenuWindow, new Rect(), first, w, h);
        GUI.matrix = oldMatrix;
    }

    void DrawMenuWindow(int id)
    {
        if (Ui.Toggle(ref visible, "Visible")) { ApplyLook(); MarkDirty(); }
        if (Ui.Toggle(ref xray, "X-ray (draw through parts)")) { ApplyLook(); MarkDirty(); }
        int anchor = anchorCockpit ? 1 : 0;
        if (Ui.Choice("Anchor", ref anchor, new[] { "World", "Cockpit" })) SetAnchor(anchor == 1);

        Vector3 off = anchorCockpit ? anchorOffset : position;
        if (Ui.Fold(ref foldPosition, string.Format(IC, "{0}  {1:0.###}, {2:0.###}, {3:0.###}", anchorCockpit ? "Offset from cockpit" : "Position", off.x, off.y, off.z)))
        {
            if (Ui.Choice("Step", ref nudge, Steps, "0.##", " m")) MarkDirty();
            OffsetRow("X (right)", Vector3.right);
            OffsetRow("Y (up)", Vector3.up);
            OffsetRow("Z (forward)", Vector3.forward);
            if (GUILayout.Button("Reset offset"))
            {
                if (anchorCockpit) anchorOffset = Vector3.zero; else position = Vector3.zero;
                ApplyTransform();
                MarkDirty();
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label("Scale " + scale.ToString("0.####", IC), GUILayout.Width(90));
            if (GUILayout.Button("x0.5")) SetScale(scale * 0.5f);
            if (GUILayout.Button("-10%")) SetScale(scale / 1.1f);
            if (GUILayout.Button("1")) SetScale(1f);
            if (GUILayout.Button("+10%")) SetScale(scale * 1.1f);
            if (GUILayout.Button("x2")) SetScale(scale * 2f);
            GUILayout.EndHorizontal();
        }

        if (Ui.Fold(ref foldRotation, string.Format(IC, "Rotation  P {0:0.#}  Y {1:0.#}  R {2:0.#}", rotation.x, rotation.y, rotation.z)))
        {
            if (Ui.Choice("Step", ref rotStep, RotSteps, "0", "°")) MarkDirty();
            RotateRow("Pitch (+ nose up)", 0);
            RotateRow("Yaw (+ nose right)", 1);
            RotateRow("Roll (+ R wing down)", 2);
            if (GUILayout.Button("Reset rotation")) { rotation = Vector3.zero; LineParamChanged(); }
        }

        if (Ui.Fold(ref foldColor, "Color"))
        {
            if (Ui.ColorEditor("refmodel", ref color, Swatches, 0.05f, Show)) { ApplyLook(); MarkDirty(); }
        }

        if (Ui.Fold(ref foldLines, "Lines  " + lineCount.ToString(IC) + (job != null || buildPending || rebuildAt >= 0f ? "  (building...)" : "")))
        {
            if (Ui.Range("Edge angle", ref edgeAngle, 0f, 90f, 1f, edgeAngle <= 0f ? "all" : edgeAngle.ToString("0", IC) + " deg")) LineParamChanged();
            if (Ui.Range("Frames Z", ref frames, 0f, 1f, 0.05f, frames <= 0f ? "off" : frames.ToString("0.00", IC) + " m")) LineParamChanged();
            if (Ui.Range("Frame |x|<", ref frameWidth, 0f, 3f, 0.05f, frameWidth <= 0f ? "any" : frameWidth.ToString("0.00", IC) + " m")) LineParamChanged();
            if (Ui.Range("Ribs X", ref ribs, 0f, 2f, 0.05f, ribs <= 0f ? "off" : ribs.ToString("0.00", IC) + " m")) LineParamChanged();
            if (Ui.Toggle(ref profile, "Centerline profile")) LineParamChanged();
        }

        if (Ui.Fold(ref foldModel, "Model"))
        {
            if (GUILayout.Button("Refresh list")) RefreshObjList();
            objScroll = GUILayout.BeginScrollView(objScroll, GUILayout.Height(130));
            if (objList.Count == 0) GUILayout.Label("No .obj / .gltf / .glb files in RefModels");
            foreach (var f in objList)
            {
                bool cur = string.Equals(f, file, StringComparison.OrdinalIgnoreCase);
                string shown;
                if (!objNames.TryGetValue(f, out shown)) shown = f;
                Color prev = GUI.contentColor;
                if (cur) GUI.contentColor = Ui.SelectedText;
                bool pressed = GUILayout.Toggle(cur, (cur ? "> " : "") + shown, "Button");
                GUI.contentColor = prev;
                if (pressed && !cur) LoadModel(f);
            }
            GUILayout.EndScrollView();
        }

        if (Ui.Fold(ref foldAdvanced, "Advanced"))
        {
            if (Ui.ScaleRow(ref uiScale)) MarkDirty();
            if (GUILayout.Button("Dump scene")) DumpScene();
        }

        switch (Ui.Footer(false, true))
        {
            case Ui.FooterReload: FlushSave(); ReloadAll(); RefreshObjList(); Show("cfg reloaded"); break;
            case Ui.FooterClose: win.Close(); FlushSave(); break;
        }
        ModWindow.DragBar();
    }

    void OffsetRow(string label, Vector3 axis)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, GUILayout.Width(90));
        if (GUILayout.Button("-")) Nudge(-axis * nudge);
        if (GUILayout.Button("+")) Nudge(axis * nudge);
        GUILayout.EndHorizontal();
    }

    void RotateRow(string label, int axis)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, GUILayout.Width(140));
        if (GUILayout.Button("-")) RotateModel(axis, -rotStep);
        if (GUILayout.Button("+")) RotateModel(axis, rotStep);
        GUILayout.EndHorizontal();
    }

    // ---------------- NGUI 클릭 차단: 공용 NguiBlocker (ModUi.cs). LateUpdate 에서 메뉴 창·대체 버튼 영역에 맞춘다.

    // 디자이너 단축키는 NGUI UIKeyBinding(keyCode + modifier) 컴포넌트로 씬에 설정돼 있다. 리플렉션으로 목록을 남긴다.
    static void DumpKeyBindings(StringBuilder sb)
    {
        sb.AppendLine("== UIKeyBinding (designer keyboard shortcuts)");
        try
        {
            Type kb = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                kb = asm.GetType("UIKeyBinding", false);
                if (kb != null) break;
            }
            if (kb == null) { sb.AppendLine("  UIKeyBinding type not found"); return; }
            var fKey = kb.GetField("keyCode");
            var fMod = kb.GetField("modifier");
            var fAct = kb.GetField("action");
            int n = 0;
            foreach (var o in Resources.FindObjectsOfTypeAll(kb))
            {
                var c = o as Component;
                if (c == null || !c.gameObject.scene.IsValid()) continue;
                sb.AppendLine(string.Format(IC, "  {0} + {1} ({2}) {3} [active {4}]",
                    fMod != null ? fMod.GetValue(c) : "?", fKey != null ? fKey.GetValue(c) : "?", fAct != null ? fAct.GetValue(c) : "?",
                    PathOf(c.transform), c.gameObject.activeInHierarchy));
                n++;
            }
            sb.AppendLine("  count " + n);
        }
        catch (Exception e) { sb.AppendLine("  failed: " + e.Message); }
    }
}

// SimplePlanesModServiceProvider 는 abstract 라서 모드 쪽에서 하위 클래스를 하나 둬야 한다 (ModTools 템플릿의 ServiceProvider 와 같은 방식).
public class RefModelServiceProvider : SimplePlanesModServiceProvider
{
    static RefModelServiceProvider instance;
    public static RefModelServiceProvider Instance { get { return instance ?? (instance = new RefModelServiceProvider()); } }
}
