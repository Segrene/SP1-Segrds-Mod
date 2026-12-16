using System;
using System.Collections;
using System.IO;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

public static partial class FlightHudTests
{
    static void CheckRouteAndPlanner(FlightHud hud, Camera camera)
    {
        // 1. FlightRoute pure math tests (ported from SP2 FlightRouteTests)
        var route = new FlightRoute();
        var origin = new Vector3(12500, 1500, -32000);
        route.Add(origin);
        route.Add(origin + Vector3.forward * 750);
        route.Add(origin + Vector3.forward * 2750);
        Check(route.Gates.Count == 5, "route spacing across legs");
        route.Track(origin + Vector3.up * 100);
        Check(route.PassedPoints == 0, "route altitude matters");
        route.Track(origin);
        Check(route.PassedPoints == 1 && route.PassedGates == 0, "route start");
        route.Track(origin + Vector3.forward * 600);
        Check(route.PassedGates == 1 && route.SegmentPassed(1), "route swept gate");
        route.Track(origin + Vector3.forward * 900);
        Check(route.PassedPoints == 2, "route swept waypoint");
        route.Track(origin + Vector3.forward * 1300 + Vector3.right * 400);
        Check(route.PassedGates == 1, "route outside square");
        route.Track(origin + Vector3.forward * 1400);
        route.Track(origin + Vector3.forward * 1600);
        Check(route.PassedGates == 3, "route recover after missed gate");
        route.Track(origin + Vector3.forward * 2750);
        Check(route.PassedPoints == 3 && route.PassedGates == 5, "route finish");
        route.Restart();
        route.Track(origin + Vector3.forward * 2750);
        Check(route.PassedPoints == 0 && route.PassedGates == 0, "route no jump after restart");
        route.Track(origin);
        Check(route.PassedPoints == 1, "route do not collect points in reverse");
        route.Track(origin + Vector3.forward * 800);
        for (int i = 0; i < route.Gates.Count; i++)
        {
            var gate = route.Gates[i];
            var expected = origin + Vector3.forward * (i + 1) * FlightRoute.Spacing;
            if (Vector3.Distance(expected, gate.Center) >= 0.1f) throw new Exception("FlightHUD test failed: route gate position");
        }
        route.Move(1, origin + new Vector3(1000, 400, 1000));
        Check(route.PassedPoints == 1 && route.PassedGates == 0, "route editing rewinds progress");
        bool passedPoint = false;
        foreach (var p in route.Path)
        {
            if (p.y < 1499.99f || p.y > 1900.01f) throw new Exception("FlightHUD test failed: route altitude overshoot");
            passedPoint |= p == route.Points[1];
        }
        Check(passedPoint, "route curve passes waypoint");
        route.Remove(1);
        Check(route.Gates.Count == 5, "route removal rebuilds gates");
        route.Clear();
        Check(route.Gates.Count == 0 && route.Path.Count == 0 && route.Length == 0, "route clear");
        route.Add(origin);
        route.Add(origin);
        route.Add(origin + Vector3.up * 1200);
        Check(route.Gates.Count == 2, "route vertical or repeated points");
        foreach (var g in route.Gates)
        {
            if (Mathf.Abs(Vector3.Dot(g.Right, g.Up)) >= 0.001f) throw new Exception("FlightHUD test failed: route gate axes");
            if (Vector3.Cross(g.Right, g.Up).y <= 0.99f) throw new Exception("FlightHUD test failed: route gate orientation");
        }
        route.Clear();
        route.Add(origin);
        route.Add(origin + Vector3.forward * 750);
        route.Add(origin + Vector3.forward * 1800);
        route.Track(origin + Vector3.forward * 250);
        route.Track(origin + Vector3.forward * 600);
        Check(route.PassedPoints == 0 && route.GatePassed(0) && route.SegmentPassed(1),
            "route joining after first waypoint enables gates");
        route.Track(origin + Vector3.forward * 850);
        Check(!route.PointPassed(0) && route.PointPassed(1) && route.PassedPoints == 1,
            "route credits only reached waypoint");
        route.Restart();
        route.Track(origin + Vector3.forward * 1100);
        route.Track(origin + Vector3.forward * 1650);
        Check(!route.GatePassed(0) && route.GatePassed(2) && !route.SegmentPassed(1),
            "route joining later leg does not complete earlier legs");
        route.Restart();
        route.Track(origin + Vector3.forward * 620);
        route.Track(origin + Vector3.forward * 860);
        Check(route.PointPassed(1) && !route.PointPassed(0), "route rejoin without crossing gate");
        route.Move(1, origin + Vector3.forward * 800);
        Check(!route.PointPassed(1) && route.PassedGates == 0, "route reset nonconsecutive progress");
        route.Track(origin);
        route.Track(origin + Vector3.forward * 550 + Vector3.right * 240);
        route.Track(origin + Vector3.forward * 1150 + Vector3.right * 240);
        route.Track(origin + Vector3.forward * 1360);
        route.Track(origin + Vector3.forward * 1570);
        Check(route.PointPassed(0) && !route.PointPassed(1) && route.GatePassed(2),
            "route recover after missing intermediate waypoint");
        route.Track(origin + Vector3.forward * 1800);
        Check(route.PointPassed(2) && route.PassedPoints == 2, "route finish with missed waypoint");
        route.Clear();
        route.Add(origin);
        route.Add(origin + Vector3.forward * 800);
        route.Add(origin);
        route.Track(origin);
        route.Track(origin + Vector3.forward * 180);
        Check(route.PointPassed(0) && !route.PointPassed(2), "route loop finish at start");

        // 2. 3D route & minimap route rendering + OverlayInk lazy init + restart/reset lifecycle
        var hudRoute = (FlightRoute)Read(hud, "route");
        hudRoute.Clear();
        camera.transform.position = Vector3.zero;
        camera.transform.rotation = Quaternion.identity;
        camera.fieldOfView = 60f;
        camera.aspect = 16f / 9f;
        Set(hud, "W", 1920f);
        Set(hud, "H", 1080f);
        Set(hud, "S", 1f);
        Set(hud, "projCam", camera);
        Set(hud, "camPos", camera.transform.position);
        Set(hud, "camFwd", camera.transform.forward);
        Set(hud, "cockpitPos", camera.transform.position);
        Set(hud, "cockpitView", false);
        Set(hud, "mapVisible", false);
        Set(hud, "routeVisible", true);
        var routeSegs = (IList)Read(hud, "routeSegs");
        var routeLabels = (IList)Read(hud, "routeLabels");
        routeSegs.Clear();
        routeLabels.Clear();
        hudRoute.Add(new Vector3(0f, 0f, 400f));
        hudRoute.Add(new Vector3(0f, 0f, 1600f));
        Call(hud, "BuildRoute");
        Check(routeSegs.Count > 10 && routeLabels.Count == 2, "3D route segments and waypoint labels built");

        Set(hud, "mapVisible", true);
        Set(hud, "heading", 0f);
        Set(Read(hud, "external"), "MapRange", 10f);
        Call(hud, "LayoutMap", Vector2.zero);
        var topSegs = (IList)Read(hud, "topSegs");
        var lbls = (IList)Read(hud, "lbls");
        routeSegs.Clear();
        Call(hud, "BuildMapRoute");
        Check(routeSegs.Count > 2, "minimap route overlay segments built");

        // OnPlannerRestarted preserves waypoints and resets progress; ResetPlanner clears waypoints
        hudRoute.Track(new Vector3(0f, 0f, 400f));
        Check(hudRoute.PassedPoints == 1, "waypoint reached before restart");
        Call(hud, "OnPlannerRestarted", null, EventArgs.Empty);
        Check(hudRoute.Points.Count == 2 && hudRoute.PassedPoints == 0, "restart keeps route and resets progress");
        Call(hud, "ResetPlanner");
        Check(hudRoute.Points.Count == 0, "reset planner clears waypoints");

        // 3. ClipFixedReadouts clips farSegs and Far labels behind Speed/Alt/Heading zones even with stock UI hidden
        var farSegs = (IList)Read(hud, "farSegs");
        farSegs.Clear();
        lbls.Clear();
        ((IList)Read(hud, "panelRects")).Clear();
        Set(hud, "ballRadius", 0f);
        Set(hud, "panelTop", 0f);
        var ext = Read(hud, "external");
        Set(ext, "Outline", false);
        Set(ext, "AvoidGameUi", true);
        Set(ext, "HeadingTape", true);
        Set(ext, "ColSpread", 0.45f);
        Set(ext, "ColY", 0.45f);
        float tapeY = 1080f * (1f - (float)Read(ext, "TapeY"));
        // Line crossing the heading tape at top center
        Call(hud, "Line", new Vector2(600f, tapeY), new Vector2(1320f, tapeY), 2f, Color.green, true);
        // Far label directly inside heading tape vs far label in open sky
        Call(hud, "Label", new Vector2(960f, tapeY), "IN_TAPE", 14, TextAnchor.MiddleCenter, Color.green, true, 0f);
        Call(hud, "Label", new Vector2(960f, 540f), "OPEN_SKY", 14, TextAnchor.MiddleCenter, Color.green, true, 0f);
        Call(hud, "ClipFixedReadouts");
        Check(farSegs.Count == 2, "fixed readout clip splits far line across heading tape");
        Check(lbls.Count == 1 && (string)Read(lbls[0], "S") == "OPEN_SKY", "fixed readout clip hides occluded far label only");
        Set(ext, "Outline", true);

        // 4. Non-finite cfg value rejection in FlightHud
        string cfgPath = (string)Read(hud, "cfgPath");
        float prevSpread = (float)Read(ext, "ColSpread");
        File.WriteAllText(cfgPath, "[external]\ncolspread = NaN\nmapsize = Infinity\n");
        Call(hud, "LoadConfig");
        Check(Mathf.Approximately((float)Read(Read(hud, "external"), "ColSpread"), prevSpread),
            "non-finite cfg values rejected cleanly");

        // 5. Airport label overlap suppression & high-res TerrainChart(1024)
        var airports = (IList)Read(hud, "airports");
        airports.Clear();
        var airportType = typeof(FlightHud).GetNestedType("Airport", BindingFlags.NonPublic);
        var a1 = Activator.CreateInstance(airportType);
        Set(a1, "Position", new Vector2(1000f, 1000f));
        Set(a1, "Name", "ALPHA");
        var a2 = Activator.CreateInstance(airportType);
        Set(a2, "Position", new Vector2(1010f, 1010f));
        Set(a2, "Name", "BRAVO");
        airports.Add(a1);
        airports.Add(a2);
        Set(ext, "MapAirports", true);
        lbls.Clear();
        topSegs.Clear();
        Call(hud, "DrawAirports");
        Check(lbls.Count == 1 && (string)Read(lbls[0], "S") == "ALPHA", "overlapping airport label suppressed");
        airports.Clear();

        var chartType = typeof(FlightHud).GetNestedType("TerrainChart", BindingFlags.NonPublic);
        var worldChart = Activator.CreateInstance(chartType, new object[] { 1024 });
        try
        {
            Call(worldChart, "Tick", Vector2.zero, 20000f, Vector3.zero, (float?)0f, 0f);
            Check(worldChart != null, "1024 world terrain chart instantiated and ticked");
        }
        finally
        {
            var tex = (Texture2D)Read(worldChart, "Texture");
            if (tex != null) Object.DestroyImmediate(tex);
        }
    }
}
