using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using ITarget = Assets.Game.Weapons.ITarget;
using TargetType = Assets.Game.Weapons.TargetType;

public partial class FlightHud
{
    static readonly float[] MapRanges = { 0f, 2f, 5f, 10f, 20f, 40f, 80f };
    static readonly string[] RangeNames = { "AUTO", "2", "5", "10", "20", "40", "80" };
    float automaticRange = 10f;
    ITarget autoTarget;
    float MapKm => cfg.MapRange > 0f ? cfg.MapRange : automaticRange;

    static int RangeIndex(float km)
    {
        if (km == 0f) return 0;
        int i = 1;
        while (i < MapRanges.Length - 1 && km > MapRanges[i]) i++;
        return i;
    }

    // 지도 회전과 무관한 수평거리 기준. 축소할 때 여유를 두어 경계 근처의 반복 전환을 피한다.
    void AutoRange(ITarget current, Vector3 origin)
    {
        // SP1의 IsLost는 !IsLocked다. 선택만 된 대상도 지도에 포함한다.
        if (current == null || current.IsDead)
        {
            automaticRange = 10f;
            autoTarget = null;
            return;
        }
        float km = XZ(current.Position - origin).magnitude * 0.001f;
        float next = MapRanges[Mathf.Max(1, RangeIndex(km / 0.88f))];
        if (current != autoTarget || next >= automaticRange || km <= next * 0.76f)
            automaticRange = next;
        autoTarget = current;
    }
    static bool foldMap;
    MethodInfo mapStarts;
    object mapLevel;
    TerrainChart chart;
    Material mapMaterial;
    bool mapVisible, terrainFailed;
    float nextMapStarts;
    MapView map;
    struct Airport
    {
        public Vector2 Position;
        public float Heading;
        public string Name;
        // 움직이는 배 위의 활주로 (USS Beast 캐터펄트): 배의 저장 자세 기준 출발 위치와 방향. TrackAirports 가 매 프레임 배의 실제 자세에 얹는다.
        public Transform Anchor;
        public Vector3 Local, LocalForward;
        public bool Hidden;
    }
    readonly List<Airport> airports = new List<Airport>();

    // 수평면 좌표와 GL 픽셀은 모두 오른쪽·위쪽이 양수다. 원점 이동은 전역 위치에서만 보정한다.
    static Vector2 XZ(Vector3 v) => new Vector2(v.x, v.z);
    struct MapView
    {
        public Vector2 Center, Player, East, North;
        public float Half, Radius, Scale;

        public Vector2 Rotate(Vector2 v) => East * v.x + North * v.y;
        public Vector2 Offset(Vector2 v) => Center + Rotate(v) * (Half / Radius);
        public Vector2 Direction(float degrees)
        {
            float a = degrees * Mathf.Deg2Rad;
            return Rotate(new Vector2(Mathf.Sin(a), Mathf.Cos(a)));
        }
        public bool Contains(Vector2 pixel, float margin)
        {
            Vector2 d = pixel - Center;
            return Mathf.Abs(d.x) <= Half - margin && Mathf.Abs(d.y) <= Half - margin;
        }
        public Vector2 Uv(Vector2 corner, Vector2 origin, float span)
        {
            Vector2 delta = new Vector2(Vector2.Dot(corner, East), Vector2.Dot(corner, North));
            return Vector2.one * 0.5f + (Player - origin + delta * Radius) / span;
        }
    }

    void ClearMap()
    {
        mapVisible = false;
        if (chart != null && chart.Texture != null) Destroy(chart.Texture);
        if (mapMaterial != null) Destroy(mapMaterial);
        chart = null;
        mapMaterial = null;
        mapLevel = null;
        autoTarget = null;
        automaticRange = 10f;
        terrainFailed = false;
        nextMapStarts = 0f;
        airports.Clear();
    }

    void UpdateMap()
    {
        if (!haveData || cockpitT == null)
        {
            if (mapLevel != null && !InLevel()) ClearMap();
            return;
        }
        bool tablet = nav != null && nav.Body != null && nav.Body.activeInHierarchy;
        bool showHudMap = cfg.Minimap && common.HudOn && cfg.Visible;
        if (!showHudMap && !tablet) return;
        object level = GetStatic(pCurrentLevel);
        if (!ReferenceEquals(mapLevel, level))
        {
            ClearMap();
            mapLevel = level;
        }
        float now = Time.realtimeSinceStartup;
        if ((cfg.MapAirports || tablet) && now >= nextMapStarts)
        {
            nextMapStarts = now + 30f;
            ReadAirports();
        }
        try
        {
            if (cfg.MapRange == 0f) AutoRange(ac.TargetingSystem?.CurrentTarget, cockpitT.position);
            else autoTarget = null;
        }
        catch (Exception) { AutoRange(null, Vector3.zero); }
        if (!showHudMap || terrainFailed) return;
        try
        {
            if (chart == null) chart = new TerrainChart();
            var world = FlightHudServiceProvider.Instance.GameWorld;
            chart.Tick(XZ(ac.GlobalPosition), MapKm * 1000f, world.FloatingOriginOffset,
                world.FloatingOriginSeaLevel, now);
        }
        catch (MissingReferenceException) { ClearMap(); }
        catch (Exception e)
        {
            terrainFailed = true;
            Show("Map terrain unavailable: " + e.GetType().Name);
        }
    }

    void ReadAirports()
    {
        airports.Clear();
        if (mapStarts == null) return;
        try
        {
            var list = mapStarts.Invoke(null, null) as IEnumerable;
            if (list == null) return;
            foreach (object site in list)
            {
                if (site == null) continue;
                Type t = site.GetType();
                if (!(GetInst(t.GetProperty("IsRunwayTakeoff", AnyInst), site) is bool runway && runway)) continue;
                if (!(GetInst(t.GetProperty("Position", AnyInst), site) is Vector3 pos)) continue;
                if (!(GetInst(t.GetProperty("Rotation", AnyInst), site) is Vector3 rot)) continue;
                string name = GetInst(t.GetProperty("Name", AnyInst), site) as string;
                name = string.IsNullOrWhiteSpace(name) ? "RWY" : name.Replace(" Airport", "").Replace(" Catapult", "");
                var airport = new Airport { Position = XZ(pos), Heading = rot.y, Name = name.ToUpperInvariant() };
                AnchorSite(GetInst(t.GetProperty("DynamicObjects", AnyInst), site) as IEnumerable, pos, rot, ref airport);
                airports.Add(airport);
            }
        }
        catch (Exception) { airports.Clear(); }
        TrackAirports();
    }

    // 게임은 출발 위치 좌표를 고치지 않는다 (XML 저장값). 그래서 USS Beast 처럼 움직이는 배 위의 활주로는 배가 떠난 뒤에도 제자리에 그려졌다.
    // 그 출발 위치가 함께 옮기는 장면 물체(DynamicObjects) 가운데 바로 아래에 있는 것을 활주로의 배로 보고, 배의 저장 자세 기준으로 옮겨 둔다.
    // 경로를 예측하지 않고 매 프레임 배의 실제 자세를 쓰므로, 강한 외력으로 배가 경로를 벗어나도 따라간다.
    const float AnchorRadius = 200f;     // 출발 위치에서 배 기준점까지의 수평 거리 한도 (USS Beast 캐터펄트는 약 82 m)
    PropertyInfo pDynRegistered;
    FieldInfo fDynId, fDynTrack;
    bool dynReflected;

    void AnchorSite(IEnumerable objects, Vector3 pos, Vector3 rot, ref Airport airport)
    {
        if (objects == null) return;
        string best = null;
        Vector3 bestPos = Vector3.zero, bestRot = Vector3.zero;
        float bestDist = AnchorRadius;
        foreach (object o in objects)
        {
            if (o == null) continue;
            Type ot = o.GetType();
            string id = GetInst(ot.GetProperty("Id", AnyInst), o) as string;
            if (string.IsNullOrEmpty(id) || !(GetInst(ot.GetProperty("Position", AnyInst), o) is Vector3 p)) continue;
            float dist = XZ(p - pos).magnitude;
            if (dist >= bestDist) continue;
            best = id;
            bestPos = p;
            bestDist = dist;
            bestRot = GetInst(ot.GetProperty("Rotation", AnyInst), o) is Vector3 r ? r : Vector3.zero;
        }
        if (best == null) return;
        bool registry;
        Transform ship = DynamicTransform(best, out registry);
        if (ship == null)
        {
            // 배가 장면에 없으면(가라앉아 사라짐) 활주로도 없다. 장면 목록을 못 읽으면 예전처럼 저장 위치에 그린다.
            if (registry)
            {
                airport.Hidden = true;
                nextMapStarts = Mathf.Min(nextMapStarts, Time.realtimeSinceStartup + 2f);
            }
            return;
        }
        Quaternion inv = Quaternion.Inverse(Quaternion.Euler(bestRot));
        airport.Anchor = ship;
        airport.Local = inv * (pos - bestPos);
        airport.LocalForward = inv * (Quaternion.Euler(rot) * Vector3.forward);
    }

    // DynamicObjectScript (게임 내부): 출발 위치가 옮기는 물체 목록. 저장할 때는 TransformToTrack 의 자세를 쓴다.
    internal static Func<string, Transform> DynamicTransformForTests;

    Transform DynamicTransform(string id, out bool registry)
    {
        if (DynamicTransformForTests != null)
        {
            registry = true;
            return DynamicTransformForTests(id);
        }
        if (!dynReflected)
        {
            dynReflected = true;
            Type dyn = FindType("Assets.Scripts.DynamicObjectScript");
            if (dyn != null)
            {
                pDynRegistered = dyn.GetProperty("RegisteredDynamicObjectScripts", AnyStatic);
                fDynId = dyn.GetField("Id", AnyInst);
                fDynTrack = dyn.GetField("TransformToTrack", AnyInst);
            }
        }
        var list = fDynId != null ? GetStatic(pDynRegistered) as IEnumerable : null;
        registry = list != null;
        if (list == null) return null;
        foreach (object o in list)
        {
            var c = o as Component;
            if (c == null || !(fDynId.GetValue(c) is string s) || s != id) continue;
            var track = fDynTrack != null ? fDynTrack.GetValue(c) as Transform : null;
            return track != null ? track : c.transform;
        }
        return null;
    }

    // 지도와 월드 맵을 그리기 직전에 부른다. 배는 FixedUpdate 에서 움직이니 같은 프레임에 그려지는 배와 같은 자리다.
    void TrackAirports()
    {
        Vector3 offset = Vector3.zero;
        bool haveOffset = false;
        for (int i = 0; i < airports.Count; i++)
        {
            Airport a = airports[i];
            if (ReferenceEquals(a.Anchor, null)) continue;
            if (a.Anchor == null)
            {
                a.Hidden = true;
                airports[i] = a;
                nextMapStarts = Mathf.Min(nextMapStarts, Time.realtimeSinceStartup + 2f);
                continue;
            }
            if (!haveOffset)
            {
                haveOffset = true;
                try { offset = FlightHudServiceProvider.Instance.GameWorld.FloatingOriginOffset; } catch (Exception) { }
            }
            Quaternion q = a.Anchor.rotation;
            a.Hidden = !a.Anchor.gameObject.activeInHierarchy;
            a.Position = XZ(a.Anchor.position + q * a.Local + offset);
            Vector3 f = q * a.LocalForward;
            if (f.x * f.x + f.z * f.z > 0.01f) a.Heading = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            airports[i] = a;
        }
    }

    void LayoutMap(Vector2 player)
    {
        float angle = (cfg.MapHeadingUp ? heading : 0f) * Mathf.Deg2Rad;
        float h = Mathf.Min(110f * S * cfg.MapSize, Mathf.Min(H * 0.18f, W * 0.2f));
        float padding = Mathf.Min(W, H) * 0.055f;
        float extra = BarHeight(h) + 4f * h / 110f;
        float margin = Mathf.Max(h, Mathf.Min(W * 0.4f, 93f));
        float x = Mathf.Clamp(W * 0.5f - H * cfg.ColSpread - 52f * S, padding + margin, W - padding - margin);
        float y = ColumnY + 168f * S + h;
        if (y + h + extra > H - padding) y = ColumnY - 48f * S - h - extra;
        y = Mathf.Clamp(y, padding + h, H - padding - h - extra);
        map = new MapView {
            Center = G(x, y), Player = player, Half = h, Scale = h / 110f, Radius = MapKm * 1000f,
            East = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)),
            North = new Vector2(-Mathf.Sin(angle), Mathf.Cos(angle))
        };
    }

    void BuildMap(Color color)
    {
        if (cfg.MapAirports) TrackAirports();
        LayoutMap(XZ(ac.GlobalPosition));
        mapVisible = true;
        DrawMapFrame(color);
        DrawRangeBar(color);
        if (cfg.MapAirports) DrawAirports();
        if (cfg.MapWxr) DrawMapWeatherVectors();
        if (cfg.MapTraffic) DrawMapTraffic();
        DrawOwnship();
    }

    void DrawMapBackground()
    {
        if (mapMaterial == null)
            mapMaterial = new Material(Canvas.GetDefaultCanvasMaterial()) { hideFlags = HideFlags.HideAndDontSave };
        bool ready = !terrainFailed && chart != null && chart.Covers(map.Player, map.Radius);
        mapMaterial.mainTexture = ready ? chart.Texture : Texture2D.whiteTexture;
        if (!PSetPass(mapMaterial)) return;
        PPushPixel();
        float mapGlitch = ExternalGlitchLevel;
        if (mapGlitch > 0.01f)
        {
            DrawGlitchedMapTerrain(ready, mapGlitch);
        }
        else
        {
            PBegin();
            PColor(ready ? Color.white : (Color)TerrainChart.Ocean);
            ChartCorner(new Vector2(-1, -1), ready);
            ChartCorner(new Vector2(-1, 1), ready);
            ChartCorner(new Vector2(1, 1), ready);
            ChartCorner(new Vector2(1, -1), ready);
            PEnd();
        }
        if (cfg.MapWxr) DrawMapWeatherBackground();
        if (mapGlitch > 0.01f) DrawMapDigitalGlitchOverlay(mapGlitch);
        Rect bar = RangeBar();
        mapMaterial.mainTexture = Texture2D.whiteTexture;
        if (PSetPass(mapMaterial))
        {
            PBegin();
            PColor((Color)TerrainChart.Ocean);
            PTex(0f, 0f);
            PVertex(bar.xMin, H - bar.yMax);
            PVertex(bar.xMin, H - bar.yMin);
            PVertex(bar.xMax, H - bar.yMin);
            PVertex(bar.xMax, H - bar.yMax);
            PEnd();
        }
        PPop();
    }

    void ChartCorner(Vector2 corner, bool ready)
    {
        Vector2 uv = ready ? map.Uv(corner, chart.Center, chart.Span) : Vector2.zero;
        Vector2 p = map.Center + corner * map.Half;
        PTex(uv.x, uv.y);
        PVertex(p.x, p.y);
    }

    void DrawMapFrame(Color color)
    {
        Vector2 center = map.Center;
        float h = map.Half, s = map.Scale, w = Mathf.Max(1f, s);
        Color faint = color;
        faint.a *= 0.38f;
        Box(center.x - h, H - center.y - h, center.x + h, H - center.y + h, w, faint);
        Circle(center, h * 0.5f, w, faint, false, true, true);
        for (int i = 0; i < 4; i++)
        {
            Vector2 up = smallCircle[i * 4], right = new Vector2(up.y, -up.x);
            Vector2 edge = center + up * h;
            Line(edge - right * h, edge - right * (h - 15f * s), 2f * s, color, false);
            Line(edge + right * h, edge + right * (h - 15f * s), 2f * s, color, false);
            for (int tick = -3; tick <= 3; tick++)
            {
                Vector2 p = edge + right * (tick * h * 0.25f);
                Line(p, p - up * ((tick == 0 ? 8f : 4f) * s), w, faint, false);
            }
        }
        int size = Mathf.Max(9, Mathf.RoundToInt(13f * s));
        Label(center + new Vector2(-h + 9f * s, -h + 13f * s), MapKm.ToString("0.#", IC) + " km",
            size, TextAnchor.MiddleLeft, color, false);
        Vector2 north = map.North;
        Vector2 arrow = center + north * (h - 8f * s);
        Line(arrow - north * (7f * s), arrow, 2f * s, Color.white, false);
        Label(arrow - north * (16f * s), "N", size, TextAnchor.MiddleCenter, Color.white, false);
    }

    static float BarHeight(float half) => Mathf.Max(21f, half * 0.22f);

    Rect RangeBar()
    {
        float half = Mathf.Max(map.Half, Mathf.Min(W * 0.4f, 93f));
        return new Rect(map.Center.x - half, H - map.Center.y + map.Half + 4f * map.Scale,
            half * 2f, BarHeight(map.Half));
    }

    // VR 에서는 월드 맵(W, 마우스 전용)을 열 수 없으니 범위 칸만 둔다.
    int RangeCellCount { get { return hmdView ? MapRanges.Length : MapRanges.Length + 1; } }

    Rect RangeCell(int i)
    {
        Rect bar = RangeBar();
        float unit = bar.width / RangeCellCount;
        return new Rect(bar.x + i * unit, bar.y, unit, bar.height);
    }

    bool MapButtonsActive() => !worldOpen && cfg.Minimap && HudVisible() && !win.Open &&
        !(GetStatic(pAnyDialogs) is bool dialog && dialog) && !GameMenuOpen();

    void MapInput()
    {
        if (GUI.Button(RangeCell(MapRanges.Length), GUIContent.none, GUIStyle.none))
        {
            OpenPlanner();
            return;
        }
        for (int i = 0; i < MapRanges.Length; i++)
        {
            if (GUI.Button(RangeCell(i), GUIContent.none, GUIStyle.none) && cfg.MapRange != MapRanges[i])
            {
                cfg.MapRange = MapRanges[i];
                MarkDirty();
            }
        }
    }

    void DrawRangeBar(Color ink)
    {
        float w = Mathf.Max(1f, map.Scale);
        Color faint = ink;
        faint.a *= 0.46f;
        Rect bar = RangeBar();
        Box(bar.xMin, bar.yMin, bar.xMax, bar.yMax, w, faint);
        for (int i = 0; i < RangeCellCount; i++)
        {
            Rect cell = RangeCell(i);
            bool world = i == MapRanges.Length;
            bool selected = !world && cfg.MapRange == MapRanges[i];
            bool pointed = hmdView && i == vrMapHover;   // VR 손 포인터가 가리키는 칸
            if (i > 0) Line(G(cell.x, cell.yMin), G(cell.x, cell.yMax), w, faint, false);
            if (selected) Box(cell.xMin, cell.yMin, cell.xMax, cell.yMax, 1.65f * w, ink);
            if (pointed) Box(cell.xMin + w, cell.yMin + w, cell.xMax - w, cell.yMax - w, 2.4f * w, Color.white);
            Label(G(cell.center.x, cell.center.y), world ? "W" : i == 0 ? "A" : RangeNames[i], Mathf.RoundToInt(cell.height * 0.55f),
                TextAnchor.MiddleCenter, world ? RouteInk : selected || pointed ? Color.white : ink, false, cell.width - 4f * w);
        }
    }

    void DrawOwnship()
    {
        Vector2 up = map.Direction(heading), right = new Vector2(up.y, -up.x), p = map.Center;
        float s = map.Scale;
        Vector2 tip = p + up * (10f * s), tail = p - up * (3f * s);
        for (int sign = -1; sign <= 1; sign += 2)
        {
            Vector2 wing = p + (right * (6f * sign) - up * 7f) * s;
            Line(tip, wing, 2.3f * s, Color.white, false);
            Line(wing, tail, 2.3f * s, Color.white, false);
        }
    }

    readonly List<Rect> runwayLabels = new List<Rect>();
    void DrawAirports()
    {
        float s = map.Scale;
        Color ink = new Color(0.48f, 0.92f, 1f);
        runwayLabels.Clear();
        foreach (var site in airports)
        {
            if (site.Hidden) continue;
            Vector2 p = map.Offset(site.Position - map.Player);
            if (!map.Contains(p, 9f * s)) continue;
            Vector2 along = map.Direction(site.Heading), side = new Vector2(along.y, -along.x);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Vector2 end = p + side * (2f * s * sign);
                Line(end - along * (6f * s), end + along * (6f * s), 1.4f * s, ink, false);
            }
            float dy = (p.y < map.Center.y ? -15f : 15f) * s;
            if (Mathf.Abs(p.y + dy - map.Center.y) > map.Half - 26f * s) dy = -dy;
            float limit = map.Half - 42f * s;
            Vector2 text = new Vector2(Mathf.Clamp(p.x, map.Center.x - limit, map.Center.x + limit), p.y + dy);
            var box = new Rect(text.x - 37 * s, text.y - 7 * s, 74 * s, 14 * s);
            bool overlap = false;
            foreach (var other in runwayLabels) if (box.Overlaps(other)) { overlap = true; break; }
            if (overlap) continue;
            runwayLabels.Add(box);
            Label(text, site.Name, Mathf.Max(8, Mathf.RoundToInt(11f * s)), TextAnchor.MiddleCenter, ink, false, 74f * s);
        }
    }

    // SP1의 기본 경고 목록에는 기체에서 나온 마커가 빠진다. 두 종류의 장면 컴포넌트를
    // 간격을 두고 찾고, 실제로 플레이어를 가리키는 활성 표시만 HUD에 넘긴다.
    sealed class IncomingMarkers
    {
        readonly Type aircraftType, levelType;
        readonly PropertyInfo currentTarget, levelTarget, targetAircraft, targetDead;
        readonly PropertyInfo fired, ended, locked, outOfFuel;
        UnityEngine.Object[] aircraftObjects, levelObjects;
        object player;
        float refreshAt;

        public IncomingMarkers(Type aircraft, Type level, Type airTarget)
        {
            aircraftType = aircraft;
            levelType = level;
            currentTarget = aircraft?.GetProperty("CurrentTarget", AnyInst);
            levelTarget = level?.GetProperty("Target", AnyInst);
            targetAircraft = airTarget?.GetProperty("TargetAircraft", AnyInst);
            targetDead = airTarget?.GetProperty("IsDead", AnyInst);
            fired = aircraft?.GetProperty("Fired", AnyInst);
            ended = aircraft?.GetProperty("Detonated", AnyInst);
            locked = aircraft?.GetProperty("IsLocked", AnyInst);
            outOfFuel = aircraft?.GetProperty("OutOfFuel", AnyInst);
        }

        bool Matches(object target)
        {
            return Alive(target) && targetAircraft != null && targetAircraft.DeclaringType.IsInstanceOfType(target)
                && ReferenceEquals(GetInst(targetAircraft, target), player) && GetInst(targetDead, target) is false;
        }

        static UnityEngine.Object[] Snapshot(Type type) => type == null ? null :
            UnityEngine.Object.FindObjectsByType(type, FindObjectsSortMode.None);

        readonly HashSet<int> seen = new HashSet<int>();
        readonly List<Transform> active = new List<Transform>();
        void Add(Transform view)
        {
            if (seen.Add(view.GetInstanceID())) active.Add(view);
        }

        void AddLevel(Behaviour view)
        {
            // 기본 경고 목록은 타깃이 사라진 뒤에도 물리 객체를 보관할 수 있다.
            if (view != null && view.isActiveAndEnabled && Matches(GetInst(levelTarget, view)))
                Add(view.transform);
        }

        public List<Transform> Collect(object currentPlayer, Rigidbody stock, float now)
        {
            seen.Clear();
            active.Clear();
            if (!Alive(currentPlayer)) return active;
            if (!ReferenceEquals(player, currentPlayer) || now >= refreshAt)
            {
                player = currentPlayer;
                aircraftObjects = Snapshot(aircraftType);
                levelObjects = Snapshot(levelType);
                refreshAt = now + 0.5f;
            }
            if (stock != null && levelType != null)
                AddLevel(stock.GetComponent(levelType) as Behaviour);
            if (aircraftObjects != null)
            {
                foreach (var obj in aircraftObjects)
                {
                    var view = obj as Behaviour;
                    if (view == null || !view.isActiveAndEnabled || !(GetInst(fired, view) is true)) continue;
                    // 연료가 끝나면 SP1은 CurrentTarget과 IsLocked를 마지막 값으로 둔 채 갱신을 멈춘다.
                    if (!(GetInst(ended, view) is false) || !(GetInst(outOfFuel, view) is false)
                        || !(GetInst(locked, view) is true) || !Matches(GetInst(currentTarget, view))) continue;
                    Add(view.transform);
                }
            }
            if (levelObjects != null)
            {
                foreach (var obj in levelObjects) AddLevel(obj as Behaviour);
            }
            return active;
        }
    }

    IncomingMarkers incomingMarkers;

    void DrawIncoming()
    {
        try
        {
            if (incomingMarkers == null)
                incomingMarkers = new IncomingMarkers(FindType("Assets.Scripts.Parts.Modifiers.Weapons.MissileScript"),
                    FindType("Assets.Scripts.Levels.Enemies.AntiAircraftMissileScript"),
                    FindType("Assets.Scripts.Parts.Targeting.AirTarget"));
            DrawIncomingMarker(ac, cockpitT.position, ac.TargetingSystem?.ClosestLaunchedMissile, Time.time);
        }
        catch (MissingReferenceException) { }
        catch (NullReferenceException) { }
    }

    void DrawIncomingMarker(object player, Vector3 origin, Rigidbody stock, float now)
    {
        markerLabels.Clear();
        foreach (var view in incomingMarkers.Collect(player, stock, now))
            AddIncoming(view.position, origin);
        FlushIncoming();
    }

    struct MarkerLabel { public Vector2 Point; public int Count; }
    readonly List<MarkerLabel> markerLabels = new List<MarkerLabel>();
    Color WarningInk => new Color(1f, 0.24f, 0.14f, cfg.Color.a);

    void FlushIncoming()
    {
        foreach (var item in markerLabels)
            Label(item.Point, item.Count == 1 ? "MSL" : "MSL x" + item.Count, Mathf.RoundToInt(15f * S),
                TextAnchor.MiddleCenter, WarningInk, false);
    }

    void AddIncoming(Vector3 world, Vector3 origin)
    {
        Vector3 delta = world - origin;
        if (!(delta.sqrMagnitude > 0.001f)) return;
        Color red = WarningInk;
        if (mapVisible && cfg.MapTraffic)
        {
            Vector2 p = map.Offset(XZ(delta));
            float size = map.Scale * 5f;
            if (map.Contains(p, size))
                for (int i = 0; i < 4; i++)
                    Line(p + smallCircle[i * 4] * size, p + smallCircle[(i + 1) * 4] * size, 1.8f * map.Scale, red, false);
        }

        Vector3 projected = projCam.WorldToScreenPoint(world);
        Rect viewport = projCam.pixelRect;
        bool inside = projected.z > 0f && viewport.Contains((Vector2)projected);
        Vector2 dir, tip;
        if (inside)
        {
            dir = projected.y > viewport.yMax - 46f * S ? Vector2.up : Vector2.down;
            tip = (Vector2)projected - dir * (6f * S);
            if (projected.x < viewport.xMin + 12f * S || projected.x > viewport.xMax - 12f * S)
            {
                dir = projected.x < viewport.center.x ? Vector2.left : Vector2.right;
                if (projected.y < viewport.yMin + 12f * S || projected.y > viewport.yMax - 12f * S)
                    dir = (dir + (projected.y < viewport.center.y ? Vector2.down : Vector2.up)).normalized;
                tip = (Vector2)projected - dir * (6f * S);
            }
        }
        else
        {
            Vector3 local = projCam.transform.InverseTransformPoint(world).normalized;
            dir = new Vector2(local.x, local.y);
            dir = dir.sqrMagnitude < 0.0001f ? Vector2.down : dir.normalized;
            tip = viewport.center + dir * (Mathf.Min(viewport.width, viewport.height) * 0.29f);
        }
        Vector2 side = new Vector2(-dir.y, dir.x);
        for (int i = 0; i < (projected.z <= 0f ? 2 : 1); i++)
        {
            Line(tip, tip + (side * 9f - dir * 11f) * S, 3f * S, red, false);
            Line(tip, tip - (side * 9f + dir * 11f) * S, 3f * S, red, false);
            tip -= dir * (9f * S);
        }
        Vector2 text = tip - dir * (24f * S);
        text.x = Mathf.Clamp(text.x, viewport.xMin + 39f * S, viewport.xMax - 39f * S);
        text.y = Mathf.Clamp(text.y, viewport.yMin + 12f * S, viewport.yMax - 12f * S);
        for (int i = 0; i < markerLabels.Count; i++)
        {
            var group = markerLabels[i];
            if (Mathf.Abs(text.x - group.Point.x) > 75f * S || Mathf.Abs(text.y - group.Point.y) > 22f * S) continue;
            group.Count++;
            group.Point += (text - group.Point) / group.Count;
            markerLabels[i] = group;
            return;
        }
        markerLabels.Add(new MarkerLabel { Point = text, Count = 1 });
    }

    void DrawMapTraffic()
    {
        try
        {
            var system = ac.TargetingSystem;
            if (system == null || system.Targets == null) return;
            ITarget current = system.CurrentTarget;
            foreach (var item in system.Targets)
            {
                if (item == null || item == current || item.IsDead) continue;
                MapSymbol(item, false);
            }
            if (current != null && !current.IsDead) MapSymbol(current, true);
        }
        catch (MissingReferenceException) { }
        catch (InvalidOperationException) { }
        catch (NullReferenceException) { }
    }

    void MapSymbol(ITarget item, bool selected)
    {
        Vector3 delta = item.Position - cockpitT.position;
        float range = item.MaxVisibleRange;
        if (range > 0f && delta.sqrMagnitude > range * range) return;
        Vector2 p = map.Offset(XZ(delta));
        float s = map.Scale, r = (selected ? 5f : 3.5f) * s;
        Color c = selected ? new Color(1f, 0.78f, 0.22f) : cfg.Color;
        if (!map.Contains(p, 8f * s))
        {
            if (!selected) return;
            Vector2 d = (p - map.Center).normalized;
            Vector2 tip = map.Center + d * ((map.Half - 4f * s) / Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y)));
            Vector2 side = new Vector2(d.y, -d.x) * r;
            Line(tip, tip - d * (8f * s) + side, 2f * s, c, false);
            Line(tip, tip - d * (8f * s) - side, 2f * s, c, false);
            return;
        }
        if (item.TargetType == TargetType.Air)
        {
            Vector2 up = map.Rotate(XZ(item.Velocity)).normalized;
            if (up.sqrMagnitude < 0.5f) up = Vector2.up;
            Vector2 side = new Vector2(up.y, -up.x) * r;
            Line(p + up * r, p - up * r + side, 1.7f * s, c, false);
            Line(p + up * r, p - up * r - side, 1.7f * s, c, false);
        }
        else if (item.TargetType == TargetType.Ground)
            Box(p.x - r, H - p.y - r, p.x + r, H - p.y + r, 1.4f * s, c);
        else Dot(p, 4f * s, c, false);
        if (selected) Circle(p, 8f * s, 1.3f * s, c, false, false);
    }
}
