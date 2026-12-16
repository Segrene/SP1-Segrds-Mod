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
            File.WriteAllText(path, "[external]\nweaponpanel = false\n[cockpit]\nlockcircle = false\n");
            Check((bool)Call(hud, "LoadConfig"), "load settings");
            Call(hud, "SaveConfig");
            Call(hud, "LoadConfig");
            object outside = Read(hud, "external"), inside = Read(hud, "cockpit");
            Check(!(bool)Read(outside, "WeaponPanel") && (bool)Read(outside, "LockCircle") &&
                (bool)Read(inside, "WeaponPanel") && !(bool)Read(inside, "LockCircle"), "independent profile settings and defaults");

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
            CheckAircraftStatus(hud);
            CheckSimultaneousMarkers(hud, camera);
            CheckRouteAndPlanner(hud, camera);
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
}
