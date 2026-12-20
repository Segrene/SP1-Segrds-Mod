using System;
using SgModUi;
using UnityEngine;

public partial class FlightHud
{
    object plannerLevel;
    string plannerMapName = "";
    string plannerLevelName = "";
    bool plannerEventsSubbed;
    TerrainChart worldChart;
    bool worldOpen, worldChartFailed, confirmClear;
    Vector2 worldCenter, pressPoint, pressCenter, grabOffset;
    float metresPerPixel, plannerScale;
    Rect plot;
    int selectedWp = -1, dragWp = -1, listStart;
    bool pressed, dragging;
    string altitudeText = "";
    const float PanelWidth = 324;
    const string AltitudeControl = "FlightHUD.WaypointAltitude";

    void SubscribePlannerEvents()
    {
        if (plannerEventsSubbed) return;
        try
        {
            var gs = FlightHudServiceProvider.Instance.GameState;
            if (gs != null)
            {
                gs.LevelRestarted += OnPlannerRestarted;
                gs.MapLocationChanged += OnPlannerLocationChanged;
                gs.LevelExited += OnPlannerExited;
                gs.DesignerEntered += OnPlannerExited;
                plannerEventsSubbed = true;
            }
        }
        catch (Exception) { }
    }

    void UnsubscribePlannerEvents()
    {
        if (!plannerEventsSubbed) return;
        try
        {
            var gs = FlightHudServiceProvider.Instance.GameState;
            if (gs != null)
            {
                gs.LevelRestarted -= OnPlannerRestarted;
                gs.MapLocationChanged -= OnPlannerLocationChanged;
                gs.LevelExited -= OnPlannerExited;
                gs.DesignerEntered -= OnPlannerExited;
            }
        }
        catch (Exception) { }
        plannerEventsSubbed = false;
    }

    void OnPlannerRestarted(object sender, EventArgs e)
    {
        // SP1 reloads the Terrain scene on retry. Keep the planned route and restart progress.
        ClosePlanner();
        DisposeWorldChart();
        route.Restart();
    }

    void OnPlannerLocationChanged(object sender, EventArgs e)
    {
        // Avoid sweeping across intermediate gates when relocating to a different airport.
        route.Restart();
    }

    void OnPlannerExited(object sender, EventArgs e)
    {
        ResetPlanner();
    }

    void DisposeWorldChart()
    {
        if (worldChart != null && worldChart.Texture != null) Destroy(worldChart.Texture);
        worldChart = null;
        worldChartFailed = false;
    }

    Vector2 OnChart(Vector2 point)
    {
        Vector2 delta = (point - worldCenter) / metresPerPixel;
        return plot.center + new Vector2(delta.x, -delta.y);
    }

    Vector2 FromChart(Vector2 screen)
    {
        Vector2 delta = (screen - plot.center) * metresPerPixel;
        return worldCenter + new Vector2(delta.x, -delta.y);
    }

    Vector2 WaypointTag(Vector2 position, Vector2 player)
    {
        if (Vector2.Distance(position, player) < 27) position.y += position.y < plot.center.y ? 30 : -30;
        return position;
    }

    void PlannerLayout()
    {
        plannerScale = Mathf.Clamp(Mathf.Min(Screen.width / 1180f, Screen.height / 850f), 0.25f, 3f);
        plot = new Rect(0, 64, Screen.width / plannerScale - PanelWidth, Screen.height / plannerScale - 106);
    }

    void FitPlan()
    {
        FitPlanAround(XZ(ac.GlobalPosition));
    }

    void FitPlanAround(Vector2 player)
    {
        Vector2 min = player, max = min;
        if (route.Points.Count == 0)
        {
            try
            {
                var world = FlightHudServiceProvider.Instance.GameWorld;
                Vector3 offset = world != null ? world.FloatingOriginOffset : Vector3.zero;
                foreach (var terrain in Terrain.activeTerrains)
                {
                    if (terrain == null || terrain.terrainData == null) continue;
                    Vector3 origin = terrain.GetPosition();
                    Vector3 size = terrain.terrainData.size;
                    Vector2 lo = new Vector2(origin.x + offset.x, origin.z + offset.z);
                    Vector2 hi = lo + new Vector2(size.x, size.z);
                    min = Vector2.Min(min, lo);
                    max = Vector2.Max(max, hi);
                }
            }
            catch (Exception) { }
            foreach (var airport in airports)
            {
                if (airport.Hidden) continue;
                min = Vector2.Min(min, airport.Position);
                max = Vector2.Max(max, airport.Position);
            }
        }
        foreach (var p in route.Path)
        {
            min = Vector2.Min(min, XZ(p));
            max = Vector2.Max(max, XZ(p));
        }
        worldCenter = (min + max) * 0.5f;
        float fit = Mathf.Max((max.x - min.x) / plot.width, (max.y - min.y) / plot.height);
        metresPerPixel = Mathf.Clamp(Mathf.Max(12000f / plot.height, fit * 1.25f), 0.5f, 800f);
    }

    void ZoomChart(Vector2 pivot, float factor)
    {
        Vector2 anchor = FromChart(pivot);
        metresPerPixel = Mathf.Clamp(metresPerPixel * factor, 0.5f, 800f);
        worldCenter += anchor - FromChart(pivot);
    }

    void OpenPlanner()
    {
        if (!haveData || !Alive(ac) || hmdView) return;   // 마우스 전용 (VR 에서는 열지 않는다)
        PlannerLayout();
        ReadAirports();
        if (metresPerPixel <= 0) FitPlan();
        worldOpen = true;
        pressed = dragging = confirmClear = false;
        FocusWaypoint(selectedWp);
    }

    void ClosePlanner()
    {
        worldOpen = pressed = dragging = confirmClear = false;
        navPressed = navDelete = navConfirm = false;
        GameKeyboard.Release();
    }

    void ResetPlanner()
    {
        ClosePlanner();
        DisposeWorldChart();
        plannerLevel = null;
        plannerMapName = "";
        plannerLevelName = "";
        metresPerPixel = 0;
        route.Clear();
        routeVisible = true;
        selectedWp = -1;
        listStart = 0;
    }

    void UpdatePlanner()
    {
        if (!InFlight())
        {
            if (plannerLevel != null || worldOpen || route.Points.Count > 0 || plannerMapName.Length > 0)
                ResetPlanner();
            return;
        }

        string mapName = "", levelName = "";
        try
        {
            var gs = FlightHudServiceProvider.Instance.GameState;
            if (gs != null)
            {
                mapName = gs.CurrentMapName ?? "";
                levelName = gs.CurrentLevelName ?? "";
            }
        }
        catch (Exception) { }

        if ((plannerMapName.Length > 0 && plannerMapName != mapName) ||
            (plannerLevelName.Length > 0 && plannerLevelName != levelName))
        {
            ResetPlanner();
        }
        plannerMapName = mapName;
        plannerLevelName = levelName;

        object level = GetStatic(pCurrentLevel);
        if (!ReferenceEquals(plannerLevel, level))
        {
            // Keep waypoints on same-map retry, but drop stale Terrain refs from the unloaded scene.
            ClosePlanner();
            DisposeWorldChart();
            plannerLevel = level;
        }

        if (haveData && Alive(ac) && route.Points.Count > 0)
        {
            var position = ac.GlobalPosition;
            position.y = alt;
            route.Track(position);
        }
        if (!worldOpen) return;
        if (!Alive(ac) || !haveData || GameUi.DialogOpen || GameMenuOpen())
        {
            ClosePlanner();
            return;
        }
        PlannerLayout();
        if (worldChartFailed) return;
        try
        {
            if (worldChart == null) worldChart = new TerrainChart(1024);
            var world = FlightHudServiceProvider.Instance.GameWorld;
            float radius = Mathf.Max(plot.width, plot.height) * metresPerPixel * 0.34f;
            // Keep the previous, georeferenced image visible during a pan.
            for (int i = 0; i < 4; i++)
                worldChart.Tick(worldCenter, radius, world.FloatingOriginOffset,
                    world.FloatingOriginSeaLevel, Time.realtimeSinceStartup);
        }
        catch (MissingReferenceException)
        {
            DisposeWorldChart();
        }
        catch (Exception e)
        {
            worldChartFailed = true;
            Debug.LogWarning("[FlightHUD] World map terrain unavailable: " + e.Message);
        }
    }

    void OnApplicationFocus(bool focused)
    {
        if (!focused) pressed = dragging = navPressed = navDelete = navConfirm = false;
    }

    int VisibleRows => Mathf.Max(1, Mathf.FloorToInt((plot.height - 335f) / 38f));

    void FocusWaypoint(int index)
    {
        selectedWp = index;
        confirmClear = false;
        altitudeText = index < 0 ? "" : route.Points[index].y.ToString("0.#", IC);
        listStart = Mathf.Clamp(listStart, Mathf.Max(0, index - VisibleRows + 1), Mathf.Max(0, index));
    }

    void AddWaypoint(Vector2 position, float altitude)
    {
        if (route.Points.Count >= FlightRoute.Limit) return;
        route.Add(new Vector3(position.x, altitude, position.y));
        FocusWaypoint(route.Points.Count - 1);
    }

    void SetAltitude(float altitude)
    {
        if (selectedWp < 0 || float.IsNaN(altitude) || float.IsInfinity(altitude)) return;
        var p = route.Points[selectedWp];
        p.y = Mathf.Clamp(altitude, -1000, 100000);
        route.Move(selectedWp, p);
    }

    void ChartInput(Event e)
    {
        Vector2 cursor = e.mousePosition;
        if (e.type == EventType.ScrollWheel && plot.Contains(cursor))
        {
            ZoomChart(cursor, Mathf.Pow(1.09f, e.delta.y));
            e.Use();
        }
        else if (e.type == EventType.MouseDown && e.button == 0 && plot.Contains(cursor))
        {
            GUI.FocusControl(null);
            pressed = true;
            confirmClear = dragging = false;
            pressPoint = cursor;
            pressCenter = worldCenter;
            dragWp = -1;
            float nearest = 20;
            Vector2 player = OnChart(XZ(ac.GlobalPosition));
            for (int i = route.Points.Count - 1; i >= 0; i--)
            {
                Vector2 p = OnChart(XZ(route.Points[i]));
                float d = Mathf.Min(Vector2.Distance(cursor, p), Vector2.Distance(cursor, WaypointTag(p, player)));
                if (d >= nearest) continue;
                nearest = d;
                dragWp = i;
            }
            if (dragWp >= 0)
            {
                FocusWaypoint(dragWp);
                grabOffset = XZ(route.Points[dragWp]) - FromChart(cursor);
            }
            e.Use();
        }
        else if (pressed && e.type == EventType.MouseDrag && e.button == 0)
        {
            Vector2 delta = cursor - pressPoint;
            dragging |= delta.sqrMagnitude > 9;
            if (dragging && dragWp < 0)
                worldCenter = pressCenter - new Vector2(delta.x, -delta.y) * metresPerPixel;
            else if (dragging && plot.Contains(cursor))
            {
                Vector2 p = FromChart(cursor) + grabOffset;
                route.Move(dragWp, new Vector3(p.x, route.Points[dragWp].y, p.y));
            }
            e.Use();
        }
        else if (pressed && e.type == EventType.MouseUp && e.button == 0)
        {
            if (!dragging && dragWp < 0 && plot.Contains(cursor))
            {
                float height = route.Points.Count > 0 ? route.Points[route.Points.Count - 1].y : Mathf.Max(1000, Mathf.Round(alt));
                AddWaypoint(FromChart(cursor), height);
            }
            pressed = dragging = false;
            e.Use();
        }
    }
}
