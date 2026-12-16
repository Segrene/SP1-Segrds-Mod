using System;
using System.Collections;
using System.IO;
using System.Reflection;
using Assets.Game.Weapons;
using UnityEngine;
using Object = UnityEngine.Object;

public static partial class FlightHudTests
{
    sealed class Marker : ITarget
    {
        public Vector3 Position { get; set; }
        public Vector3 Velocity { get; set; }
        public TargetType TargetType { get; set; }
        public Vector3 AngularVelocity => Vector3.zero;
        public bool IsDead => false;
        public bool IsLost => !IsLocked;
        public bool IsLocked => false;
        public float MaxVisibleRange => 0;
        public void Alert(bool value) => throw new NotSupportedException();
    }

    static void CheckMap(FlightHud hud)
    {
        var settings = Read(hud, "external");
        Check((bool)Read(settings, "Minimap") && (float)Read(settings, "MapRange") == 10f, "minimap defaults");
        var selected = new Marker();
        float Auto(float x)
        {
            selected.Position = new Vector3(x, 50000, 0);
            Call(hud, "AutoRange", selected, Vector3.zero);
            return (float)Read(hud, "automaticRange");
        }
        Check(Auto(500) == 2 && Auto(1900) == 5 && Auto(1700) == 5 && Auto(1500) == 2,
            "AUTO uses horizontal range with zoom hysteresis");
        Check(Auto(18000) == 40 && Auto(45000) == 80 && Auto(100000) == 80, "AUTO upper range cap");
        Call(hud, "AutoRange", null, Vector3.zero);
        Check((float)Read(hud, "automaticRange") == 10, "AUTO returns to 10 km without selection");
        Set(settings, "MapRange", 0f);
        Set(Read(hud, "cockpit"), "MapRange", 80f);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        settings = Read(hud, "external");
        Check((float)Read(settings, "MapRange") == 0 && (float)Read(Read(hud, "cockpit"), "MapRange") == 80,
            "AUTO and 80 km survive reload");
        Set(Read(hud, "cockpit"), "MapRange", 10f);
        Set(settings, "MapRange", 5f);
        Set(settings, "MapSize", 1.2f);
        Set(settings, "MapHeadingUp", false);
        Set(settings, "MapTraffic", false);
        Set(settings, "MapAirports", false);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        settings = Read(hud, "external");
        Check(!(bool)Read(settings, "MapHeadingUp") && !(bool)Read(settings, "MapTraffic") &&
              !(bool)Read(settings, "MapAirports") && (float)Read(settings, "MapSize") == 1.2f &&
              (float)Read(settings, "MapRange") == 5f && (float)Read(Read(hud, "cockpit"), "MapRange") == 10f,
              "map settings round trip per view");
        Set(hud, "heading", 90f);
        Vector2 player = new Vector2(18000f, -39100f);
        Call(hud, "LayoutMap", player);
        var view = Read(hud, "map");
        Vector2 center = (Vector2)Read(view, "Center");
        float half = (float)Read(view, "Half");
        Check(center.x < 960f && center.y < 540f && half > 120f && (Vector2)Call(view, "Offset", Vector2.zero) == center,
            "speed column placement and center");
        Check((Vector2)Call(view, "Offset", Vector2.right * 5000f) == center + half * Vector2.right, "north up range");
        Set(settings, "MapHeadingUp", true);
        Call(hud, "LayoutMap", player);
        view = Read(hud, "map");
        Vector2 east = (Vector2)Call(view, "Offset", Vector2.right * 5000f);
        Check((east - center - Vector2.up * half).magnitude < 0.01f, "east heading rotates east to the top");
        Vector2 uv = (Vector2)Call(view, "Uv", Vector2.up, player - Vector2.right * 1000f, 20000f);
        Check((uv - new Vector2(0.8f, 0.5f)).magnitude < 0.0001f, "rotated terrain and symbols agree");
        Set(hud, "W", 1280f);
        Set(hud, "H", 1024f);
        Set(hud, "S", 1.8f);
        Set(settings, "ColSpread", 0.8f);
        Set(settings, "ColY", 0.75f);
        Call(hud, "LayoutMap", player);
        view = Read(hud, "map");
        center = (Vector2)Read(view, "Center");
        half = (float)Read(view, "Half");
        Check(center.x > half && center.y > half && center.y + half < 1024f, "narrow display and low columns");
        Rect bar = (Rect)Call(hud, "RangeBar");
        float edge = bar.xMin;
        for (int i = 0; i < 8; i++)
        {
            Rect cell = (Rect)Call(hud, "RangeCell", i);
            if (Mathf.Abs(edge - cell.xMin) > 0.01f) throw new Exception("Range cell gap");
            edge = cell.xMax;
        }
        Check(bar.yMin > 1024f - center.y + half && bar.yMax < 1024f && bar.xMin >= 0 &&
            Mathf.Abs(edge - bar.xMax) < 0.01f, "eight aligned range controls below map");

        // A small asymmetric island tests the height sampler without any game files.
        const int resolution = 129;
        float[,] heights = new float[resolution, resolution];
        for (int z = 0; z < resolution; z++)
            for (int x = 0; x < resolution; x++)
                heights[z, x] = Mathf.Clamp01(1f - Vector2.Distance(new Vector2(x, z), new Vector2(94f, 46f)) / 43f);
        RenderTerrainTest(hud, heights, false);

        // Optional local visual check with a 15 km tile of global heights. The mod never reads it.
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-flightHudPreviewHeights");
        if (index < 0) return;
        byte[] bytes = File.ReadAllBytes(args[index + 1]);
        float[,] sample = new float[1025, 1025];
        Buffer.BlockCopy(bytes, 0, sample, 0, bytes.Length);
        for (int z = 0; z < 1025; z++)
            for (int x = 0; x < 1025; x++) sample[z, x] = (sample[z, x] + 800f) / 3000f;
        RenderTerrainTest(hud, sample, true);
    }

    static void RenderTerrainTest(FlightHud hud, float[,] heights, bool preview)
    {
        var data = new TerrainData { heightmapResolution = heights.GetLength(0), size = new Vector3(15000f, 3000f, 15000f) };
        data.SetHeights(0, 0, heights);
        var tile = Terrain.CreateTerrainGameObject(data);
        var offset = new Vector3(30000f, 20f, -21000f);
        tile.transform.position = new Vector3(-7500f, -800f, -7500f) - offset;
        var chart = Activator.CreateInstance(typeof(FlightHud).GetNestedType("TerrainChart", BindingFlags.NonPublic), true);
        Set(hud, "chart", chart);
        try
        {
            for (int i = 0; i < 28; i++)
                Call(chart, "Tick", Vector2.zero, 10000f, offset, (float?)-offset.y, i / 60f);
            Texture2D texture = (Texture2D)Read(chart, "Texture");
            Check(texture != null && (bool)Call(chart, "Covers", new Vector2(1000f, 0), 10000f) &&
                !(bool)Call(chart, "Covers", new Vector2(9000f, 0), 10000f), "map cache coverage and refresh margin");
            if (!preview)
            {
                Color land = texture.GetPixelBilinear(0.595f, 0.443f);
                Color sea = texture.GetPixelBilinear(0.405f, 0.557f);
                Check(land.g > sea.g + 0.12f && sea.g < 0.18f, "east/south island after floating origin shift");
                Call(chart, "Tick", new Vector2(3000f, 0f), 10000f, offset, (float?)-offset.y, 3f);
                Check((Vector2)Read(chart, "Center") == Vector2.zero, "old map stays in place until refresh completes");
            }
            CaptureMap(hud, preview);
        }
        finally
        {
            Object.DestroyImmediate((Texture2D)Read(chart, "Texture"));
            Set(hud, "chart", null);
            Object.DestroyImmediate(tile);
            Object.DestroyImmediate(data);
        }
    }

    static void CheckIncomingSources(FlightHud hud, IList segments, IList labels)
    {
        var type = typeof(FlightHudMarkerFixture);
        var cache = Activator.CreateInstance(typeof(FlightHud).GetNestedType("IncomingMarkers", BindingFlags.NonPublic),
            new object[] { type, type, type });
        Set(hud, "incomingMarkers", cache);
        var root = new GameObject("Incoming HUD test");
        var player = new object();
        var other = new object();
        FlightHudMarkerFixture Fixture(Vector3 position)
        {
            var go = new GameObject("HUD source");
            go.transform.SetParent(root.transform);
            go.transform.position = position;
            return go.AddComponent<FlightHudMarkerFixture>();
        }
        int Draw(float time, Rigidbody stock = null)
        {
            segments.Clear();
            labels.Clear();
            Call(hud, "DrawIncomingMarker", player, Vector3.zero, stock, time);
            if (segments.Count != 0 && (labels.Count != 1 || (string)Read(labels[0], "S") != "MSL"))
                throw new Exception("Unexpected incoming marker label");
            return segments.Count;
        }
        try
        {
            var target = Fixture(Vector3.zero);
            target.TargetAircraft = player;
            var air = Fixture(new Vector3(500, 0, 500));
            air.CurrentTarget = target;
            air.IsLocked = true;
            Check(Draw(0f) == 0, "no warning for an unused aircraft marker");
            air.Fired = true;
            Check(Draw(0.6f) >= 6, "aircraft marker without stock warning reaches both displays");
            air.IsLocked = false;
            Check(Draw(0.61f) == 0 && labels.Count == 0, "retained target without lock clears both displays");
            air.IsLocked = true;
            Check(Draw(0.62f) >= 6, "lock restored without waiting for a scene scan");
            air.OutOfFuel = true;
            Check(Draw(0.63f) == 0 && labels.Count == 0, "spent object with stale target and lock is hidden");
            air.OutOfFuel = false;
            target.IsDead = true;
            Check(Draw(0.64f) == 0, "invalid player target excluded");
            target.IsDead = false;
            target.TargetAircraft = other;
            Check(Draw(0.7f) == 0, "ignore markers for a different aircraft");
            target.TargetAircraft = player;
            air.Detonated = true;
            Check(Draw(0.8f) == 0, "expired aircraft marker removed");
            var level = Fixture(new Vector3(500, 0, -500));
            level.Target = target;
            var body = level.gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            Check(Draw(0.9f, body) >= 6, "stock warning remains immediate before the next scan");
            int levelOnly = Draw(1.2f);
            Check(levelOnly >= 6, "level marker without stock warning");
            level.enabled = false;
            Check(Draw(1.21f, body) == 0, "stock reference cannot restore a disabled level marker");
            level.enabled = true;
            var orphan = new GameObject("Orphan stock body");
            orphan.transform.SetParent(root.transform);
            orphan.transform.position = level.transform.position;
            var stale = orphan.AddComponent<Rigidbody>();
            stale.isKinematic = true;
            level.Target = null;
            Check(Draw(1.22f, stale) == 0, "unverified stock body is not a warning");
            level.Target = target;
            air.Detonated = false;
            air.transform.position = new Vector3(50, 0, 50);
            var found = (IList)Call(cache, "Collect", player, body, 1.3f);
            Check(found.Count == 2 && found.Contains(air.transform) && found.Contains(level.transform),
                "two sources plus duplicate stock marker give two distinct icons");
            segments.Clear();
            labels.Clear();
            Call(hud, "DrawIncomingMarker", player, Vector3.zero, body, 1.3f);
            Check(segments.Count >= 12 && labels.Count > 0, "two HUD chevrons plus two chart diamonds");
            air.IsLocked = false;
            Check(Draw(1.31f, body) == levelOnly, "losing one lock leaves only the level marker and diamond");
            air.IsLocked = true;
            level.Target = null;
            air.CurrentTarget = null;
            Check(Draw(1.4f, body) == 0, "stale stock warning and lost targets clear");
            air.CurrentTarget = target;
            air.gameObject.SetActive(false);
            Check(Draw(1.5f) == 0, "inactive game object excluded");
        }
        finally
        {
            Set(hud, "incomingMarkers", null);
            Object.DestroyImmediate(root);
            segments.Clear();
            labels.Clear();
        }
    }

    static void CaptureMap(FlightHud hud, bool preview)
    {
        const int size = 600;
        Set(hud, "W", (float)size);
        Set(hud, "H", (float)size);
        Set(hud, "S", 2.2f);
        Set(hud, "heading", preview ? 32f : 90f);
        Set(hud, "cockpitT", hud.transform);
        Set(Read(hud, "external"), "MapRange", 10f);
        Call(hud, "LayoutMap", Vector2.zero);
        object view = Read(hud, "map");
        Set(view, "Center", new Vector2(300f, 330f));
        Set(view, "Half", 242f);
        Set(view, "Scale", 2.2f);
        Set(hud, "map", view);
        var segments = (IList)Read(hud, "topSegs");
        var labels = (IList)Read(hud, "lbls");
        segments.Clear();
        labels.Clear();
        Set(hud, "mapVisible", true);
        Set(Read(hud, "external"), "MapTraffic", true);
        if (!preview) CheckIncomingSources(hud, segments, labels);
        Call(hud, "DrawMapFrame", new Color(0.35f, 1f, 0.45f, 0.9f));
        if (preview)
        {
            var airport = Activator.CreateInstance(typeof(FlightHud).GetNestedType("Airport", BindingFlags.NonPublic));
            Set(airport, "Position", new Vector2(6019f, -5522f));
            Set(airport, "Name", "WRIGHT");
            ((IList)Read(hud, "airports")).Add(airport);
            Call(hud, "DrawAirports");
            Check(labels.Count == 3 && Mathf.Abs(((Vector2)Read(labels[2], "P")).x - 300f) + 37f * 2.2f < 242f,
                "runway name stays inside chart near edge");
        }
        var point = new Marker { TargetType = TargetType.Air, Position = new Vector3(4000, 0, 3200), Velocity = Vector3.forward };
        int before = segments.Count;
        Call(hud, "MapSymbol", point, true);
        Check(segments.Count == before + 18, "selected marker and ring");
        point.Position = new Vector3(30000, 0, 40000);
        before = segments.Count;
        Call(hud, "MapSymbol", point, false);
        Check(segments.Count == before, "outside markers clipped");
        Call(hud, "MapSymbol", point, true);
        Check(segments.Count == before + 2, "off-map selection edge arrow");
        if (preview) while (segments.Count > before) segments.RemoveAt(segments.Count - 1);
        point.Position = new Vector3(-2500, 0, 5600);
        Call(hud, "MapSymbol", point, false);
        Call(hud, "DrawOwnship");
        before = segments.Count;
        DrawSingleMarker(hud, new Vector3(-4600, 500, -3100));
        Check(segments.Count - before == 6 || segments.Count - before == 8, "incoming map diamond and direction");
        // The cropped chart preview excludes the separate main-screen warning.
        while (segments.Count > before + 4) segments.RemoveAt(segments.Count - 1);
        labels.RemoveAt(labels.Count - 1);
        Set(hud, "mapVisible", false);
        Call(hud, "DrawRangeBar", new Color(0.35f, 1f, 0.45f, 0.9f));
        Check(labels.Count >= 10 && (string)Read(labels[labels.Count - 8], "S") == "A" &&
            (string)Read(labels[labels.Count - 2], "S") == "80" &&
            (string)Read(labels[labels.Count - 1], "S") == "W", "range bar captions");
        Check(labels.Count >= 2 && (string)Read(labels[0], "S") == "10 km" && (string)Read(labels[1], "S") == "N", "range and north labels");

        var old = RenderTexture.active;
        var surface = RenderTexture.GetTemporary(size, size, 0);
        var capture = new Texture2D(size, size, TextureFormat.RGB24, false);
        try
        {
            RenderTexture.active = surface;
            GL.Clear(true, true, new Color(0.10f, 0.14f, 0.20f));
            Call(hud, "DrawMapBackground");
            Call(hud, "DrawSegsPixel", segments);
            if (preview) PreviewLabels(labels, size);
            capture.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            capture.Apply();
            Directory.CreateDirectory("Build");
            File.WriteAllBytes(preview ? "Build/map-local.png" : "Build/map-test.png", capture.EncodeToPNG());
            if (!preview)
            {
                Color land = capture.GetPixel(350, 414), water = capture.GetPixel(250, 246);
                Check(land.g > water.g + 0.05f, "rendered chart UV rotation");
            }
        }
        finally
        {
            RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(surface);
            Object.DestroyImmediate(capture);
            foreach (string field in new[] { "mapMaterial", "matTop", "matDepth" })
            {
                Object.DestroyImmediate((Material)Read(hud, field));
                Set(hud, field, null);
            }
        }
    }

    static void CheckAircraftStatus(FlightHud hud)
    {
        var labels = (IList)Read(hud, "lbls");
        var lines = (IList)Read(hud, "topSegs");
        var outside = Read(hud, "external");
        var inside = Read(hud, "cockpit");
        string Text(int i) => (string)Read(labels[i], "S");
        Vector2 Pos(int i) => (Vector2)Read(labels[i], "P");
        Color ink = (Color)Read(outside, "Color");
        void Draw(float fuel, float throttle, int groups)
        {
            labels.Clear();
            lines.Clear();
            Call(hud, "DrawAircraftStatus", ink, fuel, throttle, groups);
        }
        Check((bool)Read(outside, "Fuel") && (bool)Read(outside, "Throttle") &&
            (bool)Read(outside, "ActivationGroups"), "old profile enables aircraft status");
        Set(inside, "Fuel", false);
        Set(inside, "ActivationGroups", false);
        Set(outside, "Throttle", false);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        outside = Read(hud, "external");
        Set(hud, "cockpitView", true);
        Draw(1, 0.898f, 255);
        Check(labels.Count == 2 && Text(0) == "THR" && Text(1) == "89%", "cockpit only throttle after reload");
        Set(hud, "cockpitView", false);
        Draw(0.72f, 1, 0);
        Check(labels.Count == 11 && Text(0) == "FUEL" && Text(1) == "73%" && Text(2) == "AG",
            "external fuel and AG after reload, stock whole percent behavior");
        Set(outside, "Throttle", true);
        Set(outside, "ColSpread", 0.45f);
        Set(outside, "ColY", 0.45f);
        Draw(0.00001f, 0f, 0);
        Check(Text(1) == "0%" && Text(3) == "0%", "idle and nearly empty");
        Draw(0.001f, 1f, 0);
        Check(Text(1) == "100%" && Text(3) == "1%", "full throttle and last fuel percent");
        Draw(1f, -1f, -1);
        Check(Text(1) == "--" && Text(3) == "100%" && Text(5) == "--", "missing controls keep fuel visible");
        int layouts = 0;
        foreach (var wh in new[] { new Vector2(1280,720), new Vector2(1920,1080), new Vector2(1920,1440),
            new Vector2(3440,1440), new Vector2(3840,2160) })
        foreach (float scale in new[] { 0.5f, 1f, 2f })
        foreach (float height in new[] { 0.2f, 0.45f, 0.75f })
        {
            Set(hud, "W", wh.x);
            Set(hud, "H", wh.y);
            Set(hud, "S", wh.y / 1080f * scale);
            Set(outside, "ColY", height);
            Draw(1, 1, 255);
            if (Pos(0).y <= wh.y * (1 - height) + 17 * wh.y / 1080f * scale ||
                Pos(0).y >= Pos(2).y || Pos(2).y >= Pos(4).y || Pos(4).y >= wh.y)
                throw new Exception("Status row bounds " + wh);
            foreach (object line in lines)
                foreach (string field in new[] { "A", "B" })
                {
                    var p = (Vector2)Read(line, field);
                    if (p.x < 0 || p.x > wh.x || p.y < 0 || p.y > wh.y) throw new Exception("Status clipped");
                }
            layouts++;
        }
        Check(layouts == 45, "status row bounds across 45 layout combinations");
        const int w = 960, h = 560;
        Set(hud, "W", (float)w);
        Set(hud, "H", (float)h);
        Set(hud, "S", 2f);
        Set(outside, "ColSpread", 0.2f);
        Set(outside, "ColY", 0.5f);
        Draw(1, 1, 0);
        Vector2 first = Pos(5);
        int checkedBoxes = 0;
        for (int mask = 0; mask <= 255; mask++)
        {
            Draw(1, 1, mask);
            int boxes = 0;
            for (int i = 0; i < 8; i++)
            {
                bool active = (mask & (1 << i)) != 0;
                if (active)
                {
                    object edge = lines[4 + 4 * boxes++];
                    float center = (((Vector2)Read(edge, "A")).x + ((Vector2)Read(edge, "B")).x) / 2f;
                    if (center == Pos(5 + i).x) checkedBoxes++;
                }
                if (Text(5 + i) != (i + 1).ToString() || Pos(5 + i) != first + Vector2.right * (26 * i) ||
                    (((Color)Read(labels[5 + i], "C")).a == ink.a) != active)
                    throw new Exception("AG cell mismatch " + mask);
            }
            if (lines.Count != 4 + 4 * boxes) throw new Exception("AG border count " + mask);
        }
        Check(checkedBoxes == 8 * 128, "all 256 AG combinations retain fixed positions and active boxes");
        Draw(0.731f, 1f, 0x8D);
        Set(hud, "tas", 1144f / 3.6f);
        Set(hud, "gsH", 996f / 3.6f);
        Set(hud, "accel", 5.8f / 3.6f);
        Set(hud, "gLoad", 1.6f);
        Call(hud, "BuildSpeedColumn", ink);
        Check(Pos(1).x == Pos(13).x && Pos(3).x == Pos(13).x && Pos(0).x == Pos(14).x, "align with TAS column");
        var surface = RenderTexture.GetTemporary(w, h, 0);
        var old = RenderTexture.active;
        var capture = new Texture2D(420, h, TextureFormat.RGB24, false);
        try
        {
            RenderTexture.active = surface;
            GL.Clear(true, true, new Color(0.08f, 0.15f, 0.21f));
            Call(hud, "DrawSegsPixel", lines);
            PreviewLabels(labels, w, h);
            capture.ReadPixels(new Rect(0, 0, capture.width, h), 0, 0);
            capture.Apply();
            File.WriteAllBytes("Build/status.png", capture.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(surface);
            Object.DestroyImmediate(capture);
        }
    }

    static void DrawSingleMarker(FlightHud hud, Vector3 delta)
    {
        var origin = ((Camera)Read(hud, "projCam")).transform.position;
        ((IList)Read(hud, "markerLabels")).Clear();
        Call(hud, "AddIncoming", origin + delta, origin);
        Call(hud, "FlushIncoming");
    }

    static void CheckSimultaneousMarkers(FlightHud hud, Camera camera)
    {
        const int w = 960, h = 480;
        var rt = RenderTexture.GetTemporary(w, h, 0);
        var old = RenderTexture.active;
        var previous = camera.targetTexture;
        var capture = new Texture2D(w, h, TextureFormat.RGB24, false);
        var root = new GameObject("MarkerTest");
        var player = new object();
        var t = typeof(FlightHudMarkerFixture);
        object cache = Activator.CreateInstance(typeof(FlightHud).GetNestedType("IncomingMarkers", BindingFlags.NonPublic),
            new object[] {t,t,t});
        var segs = (IList)Read(hud, "topSegs");
        var labels = (IList)Read(hud, "lbls");
        var origin = new Vector3(9, -3, 24);
        void Clear() { segs.Clear(); labels.Clear(); }
        Vector3 World(float x, float y, float z) => camera.ScreenToWorldPoint(new Vector3(x, y, z));
        var target = root.AddComponent<FlightHudMarkerFixture>();
        target.TargetAircraft = player;
        FlightHudMarkerFixture Add(Vector3 pos, bool level)
        {
            var go = new GameObject("Source");
            go.transform.SetParent(root.transform);
            go.transform.position = pos;
            var source = go.AddComponent<FlightHudMarkerFixture>();
            if (level) source.Target = target;
            else { source.Fired = true; source.IsLocked = true; source.CurrentTarget = target; }
            return source;
        }
        try
        {
            camera.transform.position = new Vector3(-8, 7, -32);
            camera.transform.rotation = Quaternion.Euler(14, 37, -12);
            camera.targetTexture = rt;
            camera.aspect = 2f;
            Set(hud, "W", (float)w);
            Set(hud, "H", (float)h);
            Set(hud, "S", 1f);
            Set(hud, "mapVisible", false);
            Set(hud, "incomingMarkers", cache);
            Set(hud, "projCam", camera);
            var textGroups = (IList)Read(hud, "markerLabels");
            float maxMiss = 0;
            int count = 0;
            foreach (float fov in new float[]{30,60,100})
            {
                camera.fieldOfView = fov;
                foreach (float z in new float[]{15,250,6000})
                foreach (float x in new float[]{1,80,400,480,812,959})
                foreach (float y in new float[]{1,90,240,400,479})
                {
                    Clear(); textGroups.Clear();
                    Call(hud, "AddIncoming", World(x,y,z), origin);
                    Call(hud, "FlushIncoming");
                    if (segs.Count != 2 || labels.Count != 1) throw new Exception("in-view count");
                    Vector2 tip = (Vector2)Read(segs[0],"A");
                    Vector2 tail = ((Vector2)Read(segs[0],"B") + (Vector2)Read(segs[1],"B")) * 0.5f;
                    Vector2 label = (Vector2)Read(labels[0],"P");
                    if (label.x < 0 || label.y < 0 || label.x >= w || label.y >= h) throw new Exception("label clipped");
                    maxMiss = Mathf.Max(maxMiss, (tip + 6f * (tip-tail).normalized - new Vector2(x,y)).magnitude);
                    count++;
                }
            }
            Check(maxMiss < 0.01f, "projection incl. parallax and edge cases N=" + count + " maxErrPx=" + maxMiss);
            camera.fieldOfView = 60;
            foreach (float x in new[] { w - 1f, w + 1f, w - 1f })
            {
                Clear();
                DrawSingleMarker(hud, World(x, h / 2, 100) - camera.transform.position);
                var tip = (Vector2)Read(segs[0], "A");
                float expected = x < w ? x - 6f : w / 2 + h * 0.29f;
                Check(segs.Count == 2 && labels.Count == 1 && Mathf.Abs(tip.x - expected) < 0.01f,
                    "right edge transition at x=" + x);
            }
            var a = Add(World(216,316,90),true);
            var body = a.gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            Add(World(640,254,800),false);
            Add(World(672,258,1300),false);
            Add(camera.transform.position - camera.transform.forward * 500f, false);
            Clear();
            Call(hud,"DrawIncomingMarker",player,origin,body,1f);
            Check(segs.Count == 10 && labels.Count == 3, "four distinct, one duplicate, three labels incl. rear");
            bool grouped = false;
            foreach (object l in labels) grouped |= (string)Read(l,"S") == "MSL x2";
            Check(grouped,"paired label without moving either tip");
            void CheckCount(int n)
            {
                var collected = (IList)Call(cache, "Collect", player, body, (float)n);
                Clear();
                Call(hud, "DrawIncomingMarker", player, origin, body, n + 0.1f);
                // One rear double chevron and n - 1 single chevrons.
                Check(collected.Count == n && segs.Count == 2 * n + 2, "simultaneous markers " + n);
            }
            CheckCount(4);
            Clear();
            void Stroke(Vector2 from,Vector2 to,float width,Color c) => Call(hud,"Line",from,to,width,c,false);
            var grid = new Color(0.13f,0.22f,0.28f);
            var cross = new Color(0.29f,0.52f,0.62f);
            for (int i = 0; i < w; i+=48) Stroke(new Vector2(i,0),new Vector2(i,h),1f,grid);
            for (int i = 0; i < h; i+=48) Stroke(new Vector2(0,i),new Vector2(w,i),1f,grid);
            Stroke(new Vector2(461,240),new Vector2(499,240),1f,cross);
            Stroke(new Vector2(480,221),new Vector2(480,259),1f,cross);
            void TextAt(float x,float y,string caption,Color c,int font) => Call(hud,"Label",
                new Vector2(x,y),caption,font,TextAnchor.MiddleCenter,c,false,0f);
            TextAt(480,447,"FLIGHT HUD    /    CAMERA PROJECTION TEST",cross,15);
            TextAt(480,37,"BEHIND CAMERA",cross,12);
            foreach (var pos in new [] {new Vector2(216,316),new Vector2(640,254),new Vector2(672,258)})
            {
                Stroke(pos-Vector2.right*1.2f,pos+Vector2.right*1.2f,4f,Color.white);
                Stroke(pos-Vector2.up*10, pos-Vector2.up*32, 1f,cross);
            }
            TextAt(216,263,"SINGLE",cross,12);
            TextAt(656,201,"PAIR",cross,12);
            Call(hud,"DrawIncomingMarker",player,origin,body,4.2f);
            RenderTexture.active = rt;
            GL.Clear(true,true,new Color(0.038f,0.082f,0.115f));
            Call(hud,"DrawSegsPixel",segs);
            PreviewLabels(labels,w,h);
            capture.ReadPixels(new Rect(0,0,w,h),0,0);
            capture.Apply();
            File.WriteAllBytes("Build/multi.png", capture.EncodeToPNG());
            for(int i=4;i<32;i++)
            {
                Add(World(56+(i%8)*113,46+(i/8)*113,100+i), i%2 == 0);
                if (i == 7 || i == 15 || i == 31) CheckCount(i+1);
            }
        }
        finally
        {
            RenderTexture.active = old;
            camera.targetTexture = previous;
            Object.DestroyImmediate(capture);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate((Material)Read(hud,"matTop"));
            Object.DestroyImmediate((Material)Read(hud,"matDepth"));
            RenderTexture.ReleaseTemporary(rt);
        }
    }

    // Batch tests run outside OnGUI. Render the queued labels into the preview only.
    static void PreviewLabels(IList labels, int size, int height = 0)
    {
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var material = new Material(font.material);
        var generator = new TextGenerator();
        GL.PushMatrix();
        try
        {
            GL.LoadPixelMatrix(0, size, 0, height > 0 ? height : size);
            foreach (object label in labels)
            {
                Vector2 p = (Vector2)Read(label, "P");
                var anchor = (TextAnchor)Read(label, "Anchor");
                var settings = new TextGenerationSettings {
                    font = font, fontSize = (int)Read(label, "Size"), fontStyle = FontStyle.Bold,
                    color = Color.white, scaleFactor = 1, lineSpacing = 1,
                    horizontalOverflow = HorizontalWrapMode.Overflow, verticalOverflow = VerticalWrapMode.Overflow,
                    textAnchor = anchor,
                    pivot = new Vector2(anchor == TextAnchor.MiddleLeft ? 0f : anchor == TextAnchor.MiddleRight ? 1f : 0.5f, 0.5f),
                    generationExtents = new Vector2(size, size)
                };
                generator.Populate((string)Read(label, "S"), settings);
                material.mainTexture = font.material.mainTexture;
                material.SetPass(0);
                GL.Begin(GL.QUADS);
                GL.Color((Color)Read(label, "C"));
                foreach (var v in generator.verts)
                {
                    GL.TexCoord2(v.uv0.x, v.uv0.y);
                    GL.Vertex3(p.x + v.position.x, p.y + v.position.y, 0);
                }
                GL.End();
            }
        }
        finally
        {
            GL.PopMatrix();
            Object.DestroyImmediate(material);
        }
    }
}
