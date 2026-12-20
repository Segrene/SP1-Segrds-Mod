// unity run <project> --editor-version 2022.3.9f1 -- -executeMethod FlightHudTests.RunAll
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Assets.Game.Weapons;
using Jundroo.SimplePlanes.ModTools.Interfaces.Parts;
using Jundroo.SimplePlanes.ModTools.Interfaces.Targeting;
using UnityEngine;
using ITarget = Assets.Game.Weapons.ITarget;

public static partial class FlightHudTests
{
    // ModTools test doubles. Only the read-only display data is implemented.
    class Gun : IWeapon, IWeaponPart
    {
        public float _burstTimer;
        public bool IsDamaged { get; set; }
        public bool IsActive { get; set; } = true;
        public IWeapon Weapon => this;
        public float Distance { get; set; }
        public IPartScript Part => null;
        public int CurrentAmmo => int.MaxValue;
        public int TotalAmmo => int.MaxValue;
        public ITarget CurrentTarget { get; set; }
        public string CustomName => null;
        public WeaponFunction Function => default;
        public bool IsArmed => IsActive;
        public bool IsDestroyed => false;
        public TargetingStyle TargetingStyle => default;
        public WeaponType Type => default;
        public void Fire(ITarget target) => throw new NotSupportedException();
    }

    class Group : IWeaponSystem
    {
        public Group(string name, TargetingSystemMode mode, int ammo, params IWeaponPart[] parts)
        {
            WeaponPartName = name;
            Mode = mode;
            Ammo = ammo;
            Weapons = parts;
        }
        public string WeaponPartName { get; }
        public TargetingSystemMode Mode { get; }
        public int Ammo { get; }
        public IEnumerable<IWeaponPart> Weapons { get; }
        public float MinRange => 0;
        public bool ShowGunReticule { get; set; }
        public float TargetingAngle => 0;
        public ITargetingSystem TargetingSystem { get; set; }
        public void AddWeapon(IWeaponPart part) => throw new NotSupportedException();
        public bool CanFire(ITarget target) => throw new NotSupportedException();
        public IWeaponPart Fire(ITarget target) => throw new NotSupportedException();
        public float GetSuitabilityForTarget(ITarget target) => throw new NotSupportedException();
        public void ProcessTarget(ITarget target, float dt) => throw new NotSupportedException();
        public void ShowMessage(string message) => throw new NotSupportedException();
        public void Update(float dt) => throw new NotSupportedException();
    }

    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Read(object obj, string key) => obj.GetType().GetField(key, Flags).GetValue(obj);
    static void Set(object obj, string key, object value) => obj.GetType().GetField(key, Flags).SetValue(obj, value);
    static object Call(object obj, string key, params object[] args) =>
        obj.GetType().GetMethod(key, Flags).Invoke(obj, args);

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("FlightHUD test failed: " + message);
        Debug.Log("[FlightHudTests] PASS " + message);
    }

    public static void RunAll()
    {
        var root = new GameObject("HUD test");
        root.SetActive(false);
        var cameraObject = new GameObject("HUD test camera");
        var screen = new RenderTexture(1920, 1080, 0);
        string path = Path.GetTempFileName();
        try
        {
            var hud = root.AddComponent<FlightHud>();
            Set(hud, "cfgPath", path);
            File.WriteAllText(path, "[external]\nweaponpanel = false\n[cockpit]\nlockcircle = false\nhideftlabels = true\n");
            Check((bool)Call(hud, "LoadConfig"), "load settings");
            Call(hud, "SaveConfig");
            Call(hud, "LoadConfig");
            object outside = Read(hud, "external"), inside = Read(hud, "cockpit");
            Check(!(bool)Read(outside, "WeaponPanel") && (bool)Read(outside, "LockCircle") &&
                (bool)Read(inside, "WeaponPanel") && !(bool)Read(inside, "LockCircle"), "independent profile settings and defaults");

            Check(!(bool)Read(outside, "HideFtLabels") && (bool)Read(inside, "HideFtLabels"), "independent FT label preferences");
            Set(hud, "W", 1920f);
            Set(hud, "H", 1080f);
            Set(hud, "S", 1f);
            var labels = (IList)Read(hud, "lbls");
            var segments = (IList)Read(hud, "topSegs");
            string Text(int i) => (string)Read(labels[i], "S");
            Vector2 Position(int i) => (Vector2)Read(labels[i], "P");
            void Panel(TargetingSystemMode mode, Group selected, params Group[] items)
            {
                labels.Clear();
                segments.Clear();
                Call(hud, "BuildWeaponPanel", mode, items, selected, Color.green);
            }
            const TargetingSystemMode air = TargetingSystemMode.AirToAir, ground = TargetingSystemMode.AirToGround;
            const TargetingSystemMode off = TargetingSystemMode.Off;
            var a = new Group("A", air, 0);
            var b = new Group("B", ground, 3);
            var both = new Group("Both", (TargetingSystemMode)3, 4);
            var first = new Gun();
            var second = new Gun { _burstTimer = 0.5f };
            var guns = new Group("Guns", off, int.MaxValue, first, second);
            Panel(air, null);
            Check(labels.Count == 0 && segments.Count == 0, "unarmed");
            Panel(off, null, a, b, both, guns);
            Check(labels.Count == 2 && Text(0) == "GUN" && Text(1) == "READY", "off mode, one gun ready");
            Vector2 nameOrigin = Position(0), valueOrigin = Position(1);
            first._burstTimer = 1f;
            Panel(air, a, a, b, both, guns);
            Check(labels.Count == 6 && Text(1) == "RELOAD" && Text(2) == "A" && Text(3) == "0" &&
                Text(4) == "Both" && Text(5) == "4" && segments.Count == 4, "air mode, zero count and reload");
            Check(Position(0) == nameOrigin && Position(1) == valueOrigin &&
                Position(2).x == nameOrigin.x && Position(4).x == nameOrigin.x &&
                Position(3).x == valueOrigin.x - 12f && Position(5).x == Position(3).x &&
                Position(1).y > Position(3).y && Position(3).y > Position(5).y, "fixed first row and alignment");
            Check((TextAnchor)Read(labels[2], "Anchor") == TextAnchor.MiddleLeft &&
                (TextAnchor)Read(labels[3], "Anchor") == TextAnchor.MiddleRight, "left names and right values");
            Vector2 firstItem = Position(2), firstCount = Position(3);
            Panel(air, both, a, b, both, guns);
            Check(Position(2) == firstItem && Position(3) == firstCount &&
                (int)Read(labels[2], "Size") == (int)Read(labels[4], "Size") &&
                Mathf.Abs(((Vector2)Read(segments[0], "A")).y - Position(5).y - 13f) < 0.01f,
                "only the selection box moves");
            var wide = new Group("Extra long name", air, 1234567890);
            Panel(air, wide, wide, guns);
            Check(Position(0) == nameOrigin && Position(1) == valueOrigin && Position(2) == firstItem &&
                Position(3) == firstCount && (float)Read(labels[2], "MaxWidth") +
                (float)Read(labels[3], "MaxWidth") < firstCount.x - firstItem.x, "fixed cells for long values");
            first._burstTimer = 0f;
            Panel(ground, both, guns, a, b, both);
            Check(labels.Count == 6 && Text(1) == "READY" && Text(2) == "B" && Text(4) == "Both" &&
                Position(0) == nameOrigin && Position(1) == valueOrigin, "ground mode and selection change");
            Set(outside, "ColSpread", 0.35f);
            Set(outside, "ColY", 0.40f);
            Panel(ground, b, guns, b);
            Check(Vector2.Distance(Position(0), nameOrigin + new Vector2(-108f, 54f)) < 0.01f &&
                Vector2.Distance(Position(1), valueOrigin + new Vector2(-108f, 54f)) < 0.01f, "column sliders move both anchors");
            Set(hud, "alt", 600f);
            Set(hud, "agl", 300f);
            Call(hud, "BuildAltColumn", Color.green);
            Check(((Vector2)Read(segments[4], "A")).x == Position(0).x && Position(4).x == Position(3).x &&
                Text(labels.Count - 1) == "R" && Position(labels.Count - 1).y > Position(0).y,
                "ALT axis and radar altitude clearance");
            Set(outside, "ColSpread", 0.45f);
            Set(outside, "ColY", 0.75f);
            Set(hud, "S", 2f);
            Panel(off, null, guns);
            Vector2 largeOrigin = Position(0);
            Panel(air, a, guns, a, both);
            Check(Position(0) == largeOrigin && Position(5).y > 1080f * 0.25f + 30f,
                "low column and large HUD keep a fixed anchor above ALT");
            Set(outside, "ColY", 0.45f);
            Set(hud, "S", 1f);
            first.IsActive = false;
            second.IsDamaged = true;
            Panel(air, null, guns, a, both);
            Check(Text(1) == "OFF" && labels.Count == 6 && segments.Count == 0, "no usable gun and no selection");
            Panel(air, null, new Group("Long\ncustom weapon name", air, 125));
            Check(Text(0).Length <= 16 && !Text(0).Contains("\n"), "single-line custom name");
            Panel(air, null, new Group(null, air, -1));
            Check(Text(0) == "WPN" && Text(1) == "--", "unknown values");
            var many = new Group[18];
            for (int i = 0; i < many.Length; i++) many[i] = new Group("Group " + i, air, i);
            Panel(air, many[17], many);
            Check(labels.Count == 36 && Position(0) == nameOrigin && Position(34).x < Position(0).x &&
                Position(34).x > 0 && Position(34).y > 0 && Text(35) == "17" && segments.Count == 4, "wrap long lists");
            Panel(air, many[17], many[0], many[1], many[2], many[3], many[4], many[5], many[6],
                many[7], many[8], many[9], many[10], many[11], many[12], guns);
            Check(Position(0) == nameOrigin && Position(1) == valueOrigin && Position(2) == firstItem &&
                Position(3) == firstCount && Position(26).x < nameOrigin.x, "wrapping never reflows the first column");
            Set(hud, "W", 3840f);
            Set(hud, "H", 2160f);
            Set(hud, "S", 2f);
            Panel(air, a, guns, a, both);
            Check(Position(0) == nameOrigin * 2f && Position(1) == valueOrigin * 2f &&
                Position(3) == firstCount * 2f, "4K right column anchors");
            Set(hud, "W", 1920f);
            Set(hud, "H", 1080f);
            Set(hud, "S", 1f);

            bool Visible(float angle) => (bool)Call(hud, "ShowLockCircle", angle);
            Check(!Visible(0f) && !Visible(float.NaN) && Visible(135f) &&
                (float)Read(outside, "CircleCutoff") == 90f, "old settings keep wide circles enabled");
            Set(outside, "HideWideCircles", true);
            Check(Visible(89.99f) && !Visible(90f) && !Visible(135f), "inclusive 90 degree cutoff");
            Set(outside, "CircleCutoff", 30f);
            Call(hud, "SaveConfig");
            Call(hud, "LoadConfig");
            Check(Visible(29.99f) && !Visible(30f) && !Visible(135f), "custom cutoff survives reload");
            Set(hud, "cockpitView", true);
            Check(!Visible(10f) && !(bool)Read(Read(hud, "cockpit"), "HideWideCircles"), "independent cockpit switch");
            void StockRing(float angle, float fov)
            {
                segments.Clear();
                Call(hud, "BuildStockCircle", angle, fov, Color.green);
            }
            Vector2 Point(int index) => (Vector2)Read(segments[index], "A");
            StockRing(10f, 60f);
            Check(segments.Count == 96 && Vector2.Distance(Point(0), new Vector2(1120f, 540f)) < 0.01f, "stock screen size");
            StockRing(10f, 30f);
            Check(Mathf.Abs(Point(0).x - 1280f) < 0.01f, "dynamic FOV");

            var camera = cameraObject.AddComponent<Camera>();
            // Batch mode may not have a Game view. Use an explicit rendering surface.
            camera.targetTexture = screen;
            camera.aspect = 1920f / 1080f;
            camera.fieldOfView = 60f;
            Set(hud, "cockpitView", false);
            Set(hud, "projCam", camera);
            Set(Read(hud, "external"), "HideWideCircles", false);
            var frame = root.transform;
            void Ring(float angle, Vector3? marker)
            {
                segments.Clear();
                Call(hud, "BuildProjectedCircle", frame, marker, angle, Color.green);
            }

            // Independent reference: project 720 points with the actual Unity camera and check
            // the nearest rendered line, including partial contours crossing the camera plane.
            void Compare(float angle, float distance, string title)
            {
                Vector3? marker = distance > 0f ? (Vector3?)frame.TransformPoint(Vector3.forward * distance) : null;
                Ring(angle, marker);
                var starts = new Vector2[segments.Count];
                var ends = new Vector2[segments.Count];
                var rect = camera.pixelRect;
                bool InView(Vector2 p) => p.x >= rect.xMin && p.y >= rect.yMin && p.x <= rect.xMax && p.y <= rect.yMax;
                for (int i = 0; i < segments.Count; i++)
                {
                    starts[i] = Point(i);
                    ends[i] = (Vector2)Read(segments[i], "B");
                    if (!InView(starts[i]) || !InView(ends[i])) throw new Exception("Unclipped point: " + title);
                }
                float worst = 0f;
                int visible = 0;
                for (int i = 0; i < 720; i++)
                {
                    Vector3 dir = Quaternion.AngleAxis(i * 0.5f, Vector3.forward) *
                        (Quaternion.AngleAxis(angle, Vector3.up) * Vector3.forward);
                    Vector3 world = distance > 0f ? frame.TransformPoint(dir * distance) :
                        camera.transform.position + frame.TransformVector(dir) * 1000f;
                    Vector3 screenPoint = camera.WorldToScreenPoint(world);
                    if (screenPoint.z <= 0f || !InView(screenPoint)) continue;
                    visible++;
                    float best = float.PositiveInfinity;
                    for (int j = 0; j < starts.Length; j++)
                    {
                        Vector2 delta = (Vector2)screenPoint - starts[j], segment = ends[j] - starts[j];
                        float t = Mathf.Clamp01(Vector2.Dot(delta, segment) / Mathf.Max(1e-10f, segment.sqrMagnitude));
                        best = Mathf.Min(best, (delta - t * segment).magnitude);
                    }
                    worst = Mathf.Max(worst, best);
                }
                Check(visible > 0 && worst < 0.55f, title + " (" + visible + " samples, max " + worst + " px)");
            }

            Compare(10f, 0f, "front view");
            frame.rotation = Quaternion.Euler(8f, 25f, 31f);
            Compare(30f, 0f, "off-axis 30 degrees");
            camera.transform.position = new Vector3(-15f, 6f, -22f);
            camera.transform.rotation = Quaternion.Euler(2f, 6f, 15f);
            Compare(12f, 120f, "chase view with parallax");
            frame.rotation = Quaternion.Euler(0f, 96f, 0f);
            Compare(90f, 6300f, "90 degree side view");
            frame.rotation = Quaternion.Euler(12f, 131f, 23f);
            Compare(135f, 6300f, "135 degrees with nose behind camera");
            camera.fieldOfView = 25f;
            camera.aspect = 21f / 9f;
            Compare(135f, 6300f, "wide aspect zoom");
            var uhd = new RenderTexture(3840, 2160, 0);
            try
            {
                camera.targetTexture = uhd;
                camera.aspect = 16f / 9f;
                camera.fieldOfView = 55f;
                Check(camera.pixelWidth == 3840 && camera.pixelHeight == 2160, "4K projection surface");
                Compare(135f, 6300f, "4K offset camera");
                frame.rotation = camera.transform.rotation * Quaternion.Euler(8f, 36f, 3f);
                Compare(20f, 800f, "4K partial edge, nose off center");
            }
            finally
            {
                camera.targetTexture = screen;
                UnityEngine.Object.DestroyImmediate(uhd);
            }
            frame.rotation = camera.transform.rotation;
            Ring(135f, null);
            Check(segments.Count == 0, "no false boundary when the whole screen is inside");
            frame.rotation = camera.transform.rotation * Quaternion.Euler(0f, 180f, 0f);
            Ring(10f, null);
            Check(segments.Count == 0, "no mirrored arc in rear view");
            Ring(180f, null);
            Check(segments.Count == 0, "no degenerate circle");
            CheckMarkers(hud, camera);
            CheckInstruments(hud, camera);
            CheckMap(hud);
            CheckMovingRunways(hud);
            CheckAircraftStatus(hud);
            CheckSimultaneousMarkers(hud, camera);
            CheckRouteAndPlanner(hud, camera);
            CheckExternalGlitch(hud);
            CheckWeatherRadar(hud);
            CheckFtLabels(root, camera);
            CheckHmd(hud);
            CheckFlatText(hud);
            labels.Clear();
            Set(hud, "stall", false);
            Set(hud, "pullUp", false);
            FlightHud.SetLightningAlert(1);
            Call(hud, "BuildWarnings");
            FlightHud.SetLightningAlert(2);
            Call(hud, "BuildWarnings");
            FlightHud.SetLightningAlert(0);
            Call(hud, "BuildWarnings");
            Check(labels.Count == 2 && Text(0) == "STATIC CHARGE" && Text(1) == "LIGHTNING STRIKE",
                "independent weather alerts without CRT interference");
            Debug.Log("[FlightHudTests] All checks passed.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(cameraObject);
            UnityEngine.Object.DestroyImmediate(screen);
            UnityEngine.Object.DestroyImmediate(root);
            File.Delete(path);
        }
    }
    static void CheckInstruments(FlightHud hud, Camera camera)
    {
        var settings = Read(hud, "external");
        Set(settings, "AvoidGameUi", true);
        Set(settings, "FadeEdges", false);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        settings = Read(hud, "external");
        Check((bool)Read(settings, "AvoidGameUi") && !(bool)Read(settings, "FadeEdges") &&
            (float)Call(hud, "FarAlpha", new Vector2(2, 400)) == 1f, "edge fade independent of instrument clip");
        Set(settings, "FadeEdges", true);
        Check((float)Call(hud, "FarAlpha", new Vector2(2, 400)) == 0f, "screen edge fade enabled");
        Set(settings, "Outline", false);
        Set(hud, "ball", new Vector2(300, 100));
        Set(hud, "ballRadius", 49f);
        Set(hud, "panelTop", 149f);
        var lines = (IList)Read(hud, "topSegs");
        lines.Clear();
        void Add(float a, float b, float y) =>
            Call(hud, "Line", new Vector2(a, y), new Vector2(b, y), 2f, Color.green, false);
        Add(100, 500, 100);
        Call(hud, "CutLines", lines);
        Check(lines.Count == 2 && Mathf.Abs(((Vector2)Read(lines[0], "B")).x - 250f) < 0.01f &&
            Mathf.Abs(((Vector2)Read(lines[1], "A")).x - 350f) < 0.01f &&
            ((Color)Read(lines[0], "CB")).a == 1f, "sharp navball cut through both endpoints");
        lines.Clear();
        var rects = (IList)Read(hud, "panelRects");
        rects.Add(new Rect(200, 40, 100, 70));
        Add(100, 500, 100);
        Add(215, 240, 80);
        Add(0, 500, 200);
        Call(hud, "CutLines", lines);
        Check(lines.Count == 3 && Mathf.Abs(((Vector2)Read(lines[0], "B")).x - 199f) < 0.01f,
            "overlapping panel, hidden and clear lines");
        rects.Clear();
        Set(hud, "projCam", camera);
        Set(hud, "mapVisible", false);
        lines.Clear();
        DrawSingleMarker(hud, camera.transform.forward * 100f);
        Check(lines.Count == 2, "front warning chevron");
        lines.Clear();
        DrawSingleMarker(hud, -camera.transform.forward * 100f);
        Check(lines.Count == 4, "rear warning double chevron");
        Set(settings, "Outline", true);
    }

    static void CheckFtLabels(GameObject root, Camera camera)
    {
        MeshRenderer Add(bool dynamicInput, UnityEngine.Object owner)
        {
            var go = new GameObject("FT fixture");
            go.transform.SetParent(root.transform);
            var label = go.AddComponent<FlightHudMarkerFixture>();
            label.Aircraft = owner;
            label._hasDynamicInput = dynamicInput;
            return go.AddComponent<MeshRenderer>();
        }
        var active = Add(true, root);
        var decal = Add(false, root);
        var other = Add(true, camera);
        var hidden = Add(true, root);
        hidden.forceRenderingOff = true;
        Type maskType = typeof(FlightHud).Assembly.GetType("FtLabelMask", true);
        object Mask() => Activator.CreateInstance(maskType, Flags, null, new object[] { typeof(FlightHudMarkerFixture) }, null);
        var hud = Mask();
        var storm = Mask();
        foreach (var mask in new[] { hud, storm })
        {
            Call(mask, "Prepare", root, root.transform, int.MaxValue, 11);
            Call(mask, "Begin", camera);
        }
        Check(active.forceRenderingOff && !decal.forceRenderingOff && !other.forceRenderingOff, "only player dynamic labels suppressed");
        Call(storm, "End", camera);
        Check(active.forceRenderingOff, "second pass does not release first mask");
        Call(hud, "End", camera);
        Check(!active.forceRenderingOff && hidden.forceRenderingOff, "pre-hidden state preserved");
        Call(hud, "Begin", camera);
        Call(hud, "Reset");
        Check(!active.forceRenderingOff, "interrupted camera cleanup");
        var pool = new List<MeshRenderer>();
        var owner = new GameObject("FT outage owner");
        owner.transform.SetParent(root.transform);
        for (int i = 0; i < 12; i++) pool.Add(Add(true, owner));
        root.SetActive(true);
        Call(storm, "Prepare", owner, root.transform, 4, 17);
        Call(storm, "Begin", camera);
        Check(pool.FindAll(r => r.forceRenderingOff).Count == 4, "bounded FT outage");
        Call(storm, "End", camera);
        Check(!pool.Exists(r => r.forceRenderingOff), "label recovery");
        root.SetActive(false);
        for (int s = 0; s < 32; s++)
        {
            int first = FlightHud.InstrumentOutage(63, s, 0);
            int later = FlightHud.InstrumentOutage(63, s, 2);
            if ((first & later) != later || later == 0 || (later & (later - 1)) != 0 ||
                FlightHud.InstrumentOutage(63, s, 3.3f) != 0) throw new Exception("instrument recovery");
        }
        Check(FlightHud.InstrumentOutage(4, 9, 1f) == 4 && FlightHud.InstrumentOutage(0, 12, 0f) == 0,
            "outages only use enabled instruments");
    }

    static void CheckExternalGlitch(FlightHud hud)
    {
        FlightHud.ClearExternalGlitch();
        Check(FlightHud.ExternalGlitchLevel == 0f, "glitch level starts at 0");

        // Digit scrambling preserves non-numeric text and mutates numeric telemetry
        var mScramble = typeof(FlightHud).GetMethod("ScrambleTelemetryText", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check((string)mScramble.Invoke(null, new object[] { "STALL", 1f, 42 }) == "STALL", "non-numeric text preserved");
        bool scrambled = false;
        for (int s = 1; s <= 25; s++)
        {
            string res = (string)mScramble.Invoke(null, new object[] { "ALT 4250", 1f, s * 97 });
            if (res != "ALT 4250" && res.StartsWith("ALT ")) { scrambled = true; break; }
        }
        Check(scrambled, "numeric telemetry digits scramble while keeping label prefix");

        // TriggerExternalGlitch activates level, applies sparse stroke-vector CRT deformation while preserving phosphor hue
        FlightHud.TriggerExternalGlitch(1.2f, 4.5f, "LIGHTNING STRIKE", "ENGINE SURGE", 1337);
        Check(FlightHud.ExternalGlitchLevel > 0.9f, "triggered glitch active");

        var top = (IList)Read(hud, "topSegs");
        var far = (IList)Read(hud, "farSegs");
        var lbls = (IList)Read(hud, "lbls");
        top.Clear();
        far.Clear();
        lbls.Clear();
        // 12 parallel horizontal HUD lines (400 px each) -> verify sparse tear/bend/stretch/bridge without dense clutter
        for (int i = 0; i < 12; i++)
            Call(hud, "Line", new Vector2(400f, 300f + i * 36f), new Vector2(800f, 300f + i * 36f), 2f, Color.green, true);
        Call(hud, "Line", new Vector2(400, 500), new Vector2(800, 500), 2f, Color.green, false);
        Call(hud, "Label", new Vector2(300, 500), "TAS 412", 18, TextAnchor.MiddleLeft, Color.green, false, 0f);
        var routeLines = (IList)Read(hud, "routeSegs");
        var waypoints = (IList)Read(hud, "routeLabels");
        routeLines.Clear();
        waypoints.Clear();
        for (int i = 0; i < 20; i++)
            Call(hud, "RouteStroke", new Vector2(300, 500 + i * 10), new Vector2(620, 530 + i * 10),
                2f, Color.cyan, 0.1f, 0.001f);
        waypoints.Add(lbls[lbls.Count - 1]);
        Call(hud, "ApplyExternalGlitch");
        Vector2 warped = (Vector2)Read(routeLines[0], "A");
        Check(warped != new Vector2(300, 500) && warped == (Vector2)Read(waypoints[0], "P") &&
            (string)Read(waypoints[0], "S") == "TAS 412", "route and label follow one CRT field, ID intact");
        int tails = 0;
        bool torn = true;
        for (int i = 0; i < 20; i++)
        {
            float cut = (float)Read(routeLines[i], "InvZB");
            if (cut == 0.001f) continue;
            var tail = routeLines[20 + tails++];
            torn &= cut > 0.001f && cut < 0.1f && cut == (float)Read(tail, "InvZA") &&
                (float)Read(tail, "InvZB") == 0.001f &&
                Vector2.Distance((Vector2)Read(routeLines[i], "B"), (Vector2)Read(tail, "A")) >= 4.99f;
        }
        Check(torn && tails >= 5 && routeLines.Count == 20 + tails, "strike separates world route shards without depth jumps: " + tails);
        routeLines.Clear();
        waypoints.Clear();

        Check(far.Count >= 6 && far.Count <= 34, "sparse CRT stroke count stays lean: " + far.Count);
        float minLen = float.MaxValue, maxLen = 0f, maxDeltaY = 0f;
        bool greenDominant = true;
        for (int i = 0; i < far.Count; i++)
        {
            Vector2 a = (Vector2)Read(far[i], "A");
            Vector2 b = (Vector2)Read(far[i], "B");
            Color ca = (Color)Read(far[i], "CA");
            float len = Vector2.Distance(a, b);
            minLen = Mathf.Min(minLen, len);
            maxLen = Mathf.Max(maxLen, len);
            maxDeltaY = Mathf.Max(maxDeltaY, Mathf.Abs(b.y - a.y));
            if (ca.g < ca.r || ca.g < ca.b) greenDominant = false;
        }
        Check(minLen < 330f || maxLen > 450f, "CRT glitch stretches or shrinks/tears strokes: minLen=" + minLen + ", maxLen=" + maxLen);
        Check(maxDeltaY > 8f, "CRT glitch bends/bridges strokes off horizontal axis: maxDeltaY=" + maxDeltaY);
        Check(greenDominant, "CRT warp preserves native phosphor hue without RGB confetti");
        Check(top.Count >= 5 && top.Count <= 28, "top CRT retrace & banner stay sparse: " + top.Count);
        bool hasBanner = false;
        for (int i = 0; i < lbls.Count; i++)
        {
            string txt = (string)Read(lbls[i], "S");
            if (txt == "LIGHTNING STRIKE") hasBanner = true;
        }
        Check(hasBanner, "glitch renders native FlightHUD alert banner");

        // Minimap digital distortion slice math: active burst shears slices and generates chroma/blank anomalies; zero level is clean
        var mSlice = typeof(FlightHud).GetMethod("ComputeMapGlitchSlice", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        object[] cleanArgs = { 3, 14, 0f, 1337, 10, 0f, 0f, 1f, false, false };
        mSlice.Invoke(null, cleanArgs);
        Check(Mathf.Abs((float)cleanArgs[5]) < 0.0001f && !(bool)cleanArgs[8] && !(bool)cleanArgs[9], "minimap slice clean at zero glitch");

        bool anyShear = false, anyChroma = false;
        for (int s = 0; s < 14; s++)
        {
            object[] args = { s, 14, 1.2f, 1337, 10, 0f, 0f, 1f, false, false };
            mSlice.Invoke(null, args);
            if (Mathf.Abs((float)args[5]) > 0.05f) anyShear = true;
            if ((bool)args[9]) anyChroma = true;
        }
        Check(anyShear && anyChroma, "minimap glitch produces digital UV slice shear and chroma split");

        FlightHud.SetExternalStatic(0.6f, "STATIC CHARGE", 0.5f);
        FlightHud.ClearExternalGlitch();
        Check(FlightHud.ExternalGlitchLevel == 0f, "clear external glitch resets to 0");

        var lamps = typeof(FlightHud).GetField("faultMask", BindingFlags.Static | BindingFlags.NonPublic);
        var hold = typeof(FlightHud).GetField("faultHold", BindingFlags.Static | BindingFlags.NonPublic);
        var roll = typeof(FlightHud).GetMethod("RollWarningFault", BindingFlags.Static | BindingFlags.NonPublic);
        int DrawFault(bool real)
        {
            Set(hud, "stall", real);
            Set(hud, "pullUp", real);
            lbls.Clear();
            Call(hud, "BuildWarnings");
            int mask = 0;
            foreach (var label in lbls)
            {
                string txt = (string)Read(label, "S");
                if (txt == "PULL UP") mask |= 1;
                if (txt == "STALL") mask |= 2;
            }
            return mask;
        }
        FlightHud.SetLightningAlert(0);
        FlightHud.SetExternalStatic(0.9f, "STATIC CHARGE", 0.5f);
        Check(DrawFault(false) == 0, "pre-strike static cannot generate false warnings");
        FlightHud.TriggerExternalGlitch(1f, 4f, "", "", 1337);
        var clock = typeof(FlightHud).GetField("extGlitchClock", BindingFlags.Static | BindingFlags.NonPublic);
        float savedClock = (float)clock.GetValue(null);
        float scale = (float)Read(hud, "S"), height = (float)Read(hud, "H");
        Vector2 centre = new Vector2((float)Read(hud, "W") * 0.5f,
            height - (height * (float)Read(Prop(hud, "cfg"), "TapeY") + 80f * scale));
        float maxShake = 0f, minAlpha = 1f;
        bool valid = true, repeat = false;
        int seen = 0, prev = -1;
        for (int i = 0; i < 96; i++)
        {
            int mask = (int)lamps.GetValue(null);
            float duration = (float)hold.GetValue(null);
            clock.SetValue(null, i * 0.25f);
            valid &= duration >= 0.16f && duration <= 0.30f && DrawFault(false) == mask && DrawFault(true) == mask;
            foreach (var label in lbls)
            {
                Vector2 offset = ((Vector2)Read(label, "P") - centre) / scale;
                valid &= Mathf.Abs(offset.x) <= 7.01f && Mathf.Abs(offset.y) <= 3.01f;
                maxShake = Mathf.Max(maxShake, Mathf.Abs(offset.x));
                minAlpha = Mathf.Min(minAlpha, ((Color)Read(label, "C")).a);
            }
            if (mask == 3)
                valid &= ((Vector2)Read(lbls[0], "P")).Equals((Vector2)Read(lbls[1], "P"));
            seen |= 1 << mask;
            repeat |= mask == prev;
            prev = mask;
            roll.Invoke(null, null);
        }
        clock.SetValue(null, savedClock);
        Check(valid && seen == 15 && repeat, "four repeatable warning faults at 160-300 ms, identical centres during overlap");
        Check(maxShake > 5f && minAlpha < 0.65f, "increased warning jitter and brightness variation during strikes");
        FlightHud.ClearExternalGlitch();
        Check(DrawFault(false) == 0, "warning fault clears immediately");
    }

    static void CheckWeatherRadar(FlightHud hud)
    {
        FlightHud.ClearExternalWeatherRadar();
        Check(!FlightHud.HasExternalWeatherRadar && FlightHud.ExternalWeatherCellCount == 0, "weather radar starts clear");

        var mFromDeg = typeof(FlightHud).GetMethod("WxrWindFromDegrees", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mKnots = typeof(FlightHud).GetMethod("WxrWindKnots", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mTier = typeof(FlightHud).GetMethod("WxrReflectivityTier", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        float westFrom = (float)mFromDeg.Invoke(null, new object[] { new Vector2(15f, 0f) });
        float southFrom = (float)mFromDeg.Invoke(null, new object[] { new Vector2(0f, 15f) });
        Check(Mathf.Abs(westFrom - 270f) < 0.1f, "west wind (+X) reports FROM 270 deg: " + westFrom);
        Check(Mathf.Abs(southFrom - 180f) < 0.1f, "south wind (+Z) reports FROM 180 deg: " + southFrom);

        float kts = (float)mKnots.Invoke(null, new object[] { new Vector2(10f, 0f) });
        Check(Mathf.Abs(kts - 19.43844f) < 0.05f, "wind m/s to knots conversion: " + kts);

        Check((int)mTier.Invoke(null, new object[] { 0.05f }) == 0, "tier 0 clear");
        Check((int)mTier.Invoke(null, new object[] { 0.30f }) == 1, "tier 1 green");
        Check((int)mTier.Invoke(null, new object[] { 0.65f }) == 2, "tier 2 yellow");
        Check((int)mTier.Invoke(null, new object[] { 0.95f }) == 3, "tier 3 red");
        Check((int)mTier.Invoke(null, new object[] { 1.30f }) == 4, "tier 4 magenta");

        Vector4[] cells =
        {
            new Vector4(1200f, 1800f, 950f, 0.95f),
            new Vector4(-2200f, 900f, 1200f, 1.30f),
            new Vector4(500f, -1500f, 800f, 0.42f),
            new Vector4(0f, 0f, 0f, 1f) // degenerate radius -> ignored
        };
        float[] flashes = { 0.9f, 0f, 0f, 0f };
        FlightHud.SetExternalWeatherRadar(cells, flashes, new Vector2(18f, 4f), 1.0f, 2.0f);
        Check(FlightHud.HasExternalWeatherRadar && FlightHud.ExternalWeatherCellCount == 3, "weather radar ingests valid cells");

        // Verify minimap WXR vector pass draws wind arrows, wind label, and lightning bolt ping
        var top = (IList)Read(hud, "topSegs");
        var lbls = (IList)Read(hud, "lbls");
        top.Clear();
        lbls.Clear();
        Call(hud, "LayoutMap", new Vector2(0f, 0f));
        Call(hud, "DrawMapWeatherVectors");
        Check(top.Count >= 6, "minimap WXR emits wind flow & lightning ping vectors: " + top.Count);
        bool hasWindBadge = false;
        for (int i = 0; i < lbls.Count; i++)
        {
            string s = (string)Read(lbls[i], "S");
            if (s != null && s.StartsWith("W ") && s.EndsWith("kt")) hasWindBadge = true;
        }
        Check(hasWindBadge, "minimap WXR emits wind speed badge");

        FlightHud.SetExternalWeatherApproach(new Vector2(300f, 400f), 8.1f, 0.92f);
        lbls.Clear();
        Call(hud, "DrawMapWeatherVectors");
        bool hasEntry = false;
        foreach (object label in lbls) if ((string)Read(label, "S") == "CELL 9s") hasEntry = true;
        Check(hasEntry, "WXR predicts cell entry in rounded-up seconds");
        FlightHud.SetExternalWeatherApproach(Vector2.zero, 0f, 0.8f);
        Check((float)typeof(FlightHud).GetField("wxrEntrySeconds", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null) == 0f, "inside cell");
        FlightHud.SetExternalWeatherRadar(cells, flashes, Vector2.zero, 1f, 2f);
        lbls.Clear();
        Call(hud, "DrawMapWeatherVectors");
        Check(lbls.Count == 0, "legacy scan clears previous approach");
        FlightHud.SetExternalWeatherApproach(new Vector2(float.NaN, 0f), 1f, 1f);
        Call(hud, "DrawMapWeatherVectors");
        Check(lbls.Count == 0, "invalid forecast suppressed");
        FlightHud.SetExternalWeatherRadar(new[] { new Vector4(float.NaN, 0f, 100f, 1f) }, null, Vector2.zero, 0f, 1f);
        Check(!FlightHud.HasExternalWeatherRadar, "invalid radar coordinates ignored");

        // Verify mapwxr config round-trip
        object outside = Read(hud, "external");
        Check((bool)Read(outside, "MapWxr"), "MapWxr defaults true");
        Set(outside, "MapWxr", false);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        outside = Read(hud, "external");
        Check(!(bool)Read(outside, "MapWxr"), "mapwxr persists across cfg save/load");
        Set(outside, "MapWxr", true);

        FlightHud.ClearExternalWeatherRadar();
        Check(!FlightHud.HasExternalWeatherRadar && FlightHud.ExternalWeatherCellCount == 0, "clear weather radar resets cleanly");
    }
}
