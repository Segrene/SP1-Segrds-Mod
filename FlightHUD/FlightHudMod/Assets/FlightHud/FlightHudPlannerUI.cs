using System.Collections.Generic;
using SgModUi;
using UnityEngine;

public partial class FlightHud
{
    static readonly Color PlanBack = new Color32(8, 22, 32, 255);
    static readonly Color PlanPanel = new Color32(13, 34, 47, 255);
    static readonly Color PlanButton = new Color32(30, 61, 77, 255);
    static readonly Color PlanText = new Color32(226, 241, 246, 255);
    static readonly Color PlanDim = new Color32(148, 183, 196, 255);
    static readonly Color PlanCyan = new Color32(78, 230, 234, 255);
    static readonly Color PlanAmber = new Color32(255, 195, 87, 255);
    static readonly Color PlanGrid = new Color32(139, 194, 213, 39);
    GUIStyle planText, planField;
    readonly List<Rect> airportTags = new List<Rect>();
    static readonly string[] WaypointNumbers = MakeNumbers();

    static string[] MakeNumbers()
    {
        var numbers = new string[FlightRoute.Limit];
        for (int i = 0; i < numbers.Length; i++) numbers[i] = (i + 1).ToString("00");
        return numbers;
    }

    void Fill(Rect r, Color color)
    {
        if (Event.current.type != EventType.Repaint) return;
        var prev = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = prev;
    }

    void Caption(Rect r, string value, int size, Color ink, bool bold = false)
    {
        Caption(r, value, size, ink, bold, TextAnchor.MiddleLeft);
    }

    void Caption(Rect r, string value, int size, Color ink, bool bold, TextAnchor align)
    {
        if (Event.current.type != EventType.Repaint) return;
        planText.fontSize = size;
        planText.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        planText.normal.textColor = ink;
        planText.alignment = align;
        GUI.Label(r, value, planText);
    }

    bool PlanButtonAt(Rect r, string text, bool active = false, bool danger = false)
    {
        bool hover = r.Contains(Event.current.mousePosition);
        Color bg = active ? PlanCyan : danger ? (Color)new Color32(104, 49, 48, 255) : PlanButton;
        Fill(r, hover ? Color.Lerp(bg, Color.white, 0.15f) : bg);
        Caption(r, text, 14, active ? PlanBack : PlanText, true, TextAnchor.MiddleCenter);
        return GUI.Button(r, GUIContent.none, GUIStyle.none);
    }

    void DrawPlanner()
    {
        if (planText == null)
        {
            planText = new GUIStyle(GUI.skin.label) { padding = new RectOffset(), clipping = TextClipping.Clip, richText = false };
            planField = new GUIStyle(GUI.skin.textField) { fontSize = 17, alignment = TextAnchor.MiddleCenter };
        }
        var old = Ui.PushScale(plannerScale);
        try { DrawPlannerContent(); }
        finally { GUI.matrix = old; }
    }

    void DrawPlannerContent()
    {
        float width = Screen.width / plannerScale, height = Screen.height / plannerScale;
        Fill(new Rect(0, 0, width, height), PlanBack);
        ChartInput(Event.current);
        if (Event.current.type == EventType.Repaint) DrawChart();
        Fill(new Rect(0, 0, width, 64), PlanPanel);
        Fill(new Rect(0, 63, width, 1), PlanButton);
        Fill(new Rect(22, 20, 4, 24), PlanCyan);
        Caption(new Rect(38, 0, 190, 64), "WORLD MAP", 22, PlanText, true);
        Caption(new Rect(212, 0, 195, 64), "NORTH UP   /   METRIC", 12, PlanDim, true);
        float right = plot.xMax;
        if (HasExternalWeatherRadar && PlanButtonAt(new Rect(right - 422, 14, 64, 36), "WXR", cfg.MapWxr))
        {
            cfg.MapWxr = !cfg.MapWxr;
            MarkDirty();
        }
        if (PlanButtonAt(new Rect(right - 350, 14, 130, 36), "Center aircraft")) worldCenter = XZ(ac.GlobalPosition);
        if (PlanButtonAt(new Rect(right - 212, 14, 94, 36), route.Points.Count > 0 ? "Fit route" : "Overview")) FitPlan();
        if (PlanButtonAt(new Rect(right - 110, 14, 42, 36), "-")) ZoomChart(plot.center, 1.4f);
        if (PlanButtonAt(new Rect(right - 60, 14, 42, 36), "+")) ZoomChart(plot.center, 1 / 1.4f);
        Caption(new Rect(right + 20, 0, 145, 64), "FLIGHT PLAN", 16, PlanText, true);
        bool close = PlanButtonAt(new Rect(width - 151, 13, 131, 38), "Back to flight", true);
        Fill(new Rect(0, plot.yMax, width, 42), PlanBack);
        Caption(new Rect(19, plot.yMax, right - 38, 42),
            "Click to add    /    Drag to pan or move a point    /    Scroll to zoom", 14, PlanDim);
        DrawPlanPanel();
        if (close)
        {
            GUI.FocusControl(null);
            ClosePlanner();
        }
        var e = Event.current;
        if (e.isMouse || e.type == EventType.ScrollWheel) e.Use();
    }

    void DrawChart()
    {
        Fill(plot, new Color32(8, 29, 42, 255));
        if (worldChart?.Texture != null)
        {
            float span = worldChart.Span / metresPerPixel;
            Vector2 origin = OnChart(worldChart.Center) - Vector2.one * (span * 0.5f);
            var area = Rect.MinMaxRect(Mathf.Max(0, origin.x), Mathf.Max(plot.y, origin.y),
                Mathf.Min(plot.xMax, origin.x + span), Mathf.Min(plot.yMax, origin.y + span));
            if (area.width > 0 && area.height > 0)
                GUI.DrawTextureWithTexCoords(area, worldChart.Texture,
                    new Rect((area.x - origin.x) / span, 1 - (area.yMax - origin.y) / span,
                        area.width / span, area.height / span));
        }
        float step = Mathf.Pow(10, Mathf.Floor(Mathf.Log10(metresPerPixel * 120)));
        if (step / metresPerPixel < 60) step *= 5;
        else if (step / metresPerPixel < 100) step *= 2;
        float spacing = step / metresPerPixel;
        Vector2 zero = OnChart(Vector2.zero);
        for (float x = Mathf.Repeat(zero.x, spacing); x < plot.width; x += spacing)
            Fill(new Rect(x, plot.y, 1, plot.height), PlanGrid);
        for (float y = plot.y + Mathf.Repeat(zero.y - plot.y, spacing); y < plot.yMax; y += spacing)
            Fill(new Rect(0, y, plot.width, 1), PlanGrid);

        if (cfg.MapWxr) DrawChartWeather();
        DrawChartAirports();
        if (route.Path.Count > 1 && EnsureMats())
        {
            vtxCam = null;
            matTop.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, Screen.width / plannerScale, Screen.height / plannerScale, 0);
            GL.Begin(GL.QUADS);
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 1; i < route.Path.Count; i++)
                {
                    Color color = pass == 0 ? PlanBack : route.SegmentPassed(i) ? PlanDim : PlanCyan;
                    Vector2 a = OnChart(XZ(route.Path[i - 1])), b = OnChart(XZ(route.Path[i]));
                    if (ClipRouteLine(plot, ref a, ref b)) Quad(a, b, pass == 0 ? 5 : 2.6f, color, color);
                }
            }
            GL.End();
            GL.PopMatrix();
        }
        Vector2 player = OnChart(XZ(ac.GlobalPosition));
        for (int i = 0; i < route.Points.Count; i++)
        {
            Vector2 p = OnChart(XZ(route.Points[i]));
            if (!plot.Contains(p)) continue;
            Vector2 tag = WaypointTag(p, player);
            var r = new Rect(tag.x - 15, tag.y - 13, 30, 26);
            if (tag.y != p.y) Fill(new Rect(p.x - 1, Mathf.Min(tag.y, p.y), 2, 30), PlanCyan);
            Fill(new Rect(r.x - 2, r.y - 2, 34, 30), PlanBack);
            Fill(r, route.PointPassed(i) ? PlanDim : selectedWp == i ? PlanAmber : PlanCyan);
            Caption(r, WaypointNumbers[i], 14, PlanBack, true, TextAnchor.MiddleCenter);
        }
        if (plot.Contains(player))
        {
            var old = GUI.matrix;
            GUI.matrix = old * Matrix4x4.TRS(player, Quaternion.Euler(0, 0, heading), Vector3.one);
            Caption(new Rect(-20, -21, 40, 42), "▲", 31, PlanBack, true, TextAnchor.MiddleCenter);
            Caption(new Rect(-16, -18, 32, 36), "▲", 23, Color.white, true, TextAnchor.MiddleCenter);
            GUI.matrix = old;
        }
        float bottom = plot.yMax - 23;
        Fill(new Rect(14, bottom - 23, spacing + 28, 36), PlanBack);
        Fill(new Rect(28, bottom + 3, spacing, 2), PlanDim);
        Fill(new Rect(28, bottom - 2, 2, 6), PlanDim);
        Fill(new Rect(26 + spacing, bottom - 2, 2, 6), PlanDim);
        Caption(new Rect(28, bottom - 21, spacing, 21), step >= 1000 ? (step / 1000).ToString("0.#", IC) + " km" : step.ToString("0") + " m", 13, PlanText, true, TextAnchor.MiddleCenter);
        var mouse = Event.current.mousePosition;
        if (plot.Contains(mouse))
        {
            Vector2 wp = FromChart(mouse);
            Fill(new Rect(plot.xMax - 249, bottom - 23, 234, 36), PlanBack);
            Caption(new Rect(plot.xMax - 239, bottom - 23, 214, 36), Coordinates(wp), 14, PlanText, false, TextAnchor.MiddleCenter);
        }
        if (worldChartFailed || worldChart?.Texture == null)
            Caption(new Rect(20, plot.y + 12, 260, 26), worldChartFailed ? "Terrain unavailable" : "Loading terrain...", 14, PlanDim);
        if (cfg.MapWxr) DrawChartWeatherLegend();
    }

    static string Coordinates(Vector2 pos) =>
        "E  " + (pos.x / 1000).ToString("0.00", IC) + "    N  " + (pos.y / 1000).ToString("0.00", IC) + " km";

    void DrawChartAirports()
    {
        airportTags.Clear();
        TrackAirports();
        foreach (var airport in airports)
        {
            if (airport.Hidden) continue;
            Vector2 p = OnChart(airport.Position);
            if (!plot.Contains(p)) continue;
            var old = GUI.matrix;
            GUI.matrix = old * Matrix4x4.TRS(p, Quaternion.Euler(0, 0, airport.Heading), Vector3.one);
            Fill(new Rect(-3, -11, 6, 22), PlanBack);
            Fill(new Rect(-1.5f, -10, 3, 20), PlanText);
            GUI.matrix = old;
            var tag = new Rect(p.x + 16, p.y - 10, 160, 20);
            bool overlap = false;
            foreach (var rect in airportTags) if (rect.Overlaps(tag)) { overlap = true; break; }
            foreach (var wp in route.Points)
            {
                var marker = OnChart(XZ(wp));
                if (tag.Overlaps(new Rect(marker.x - 18, marker.y - 16, 36, 32))) { overlap = true; break; }
            }
            if (overlap) continue;
            airportTags.Add(tag);
            Caption(new Rect(tag.x + 1, tag.y + 1, tag.width, tag.height), airport.Name, 12, PlanBack, true);
            Caption(tag, airport.Name, 12, PlanText, true);
        }
    }

    void DrawPlanPanel()
    {
        float x = plot.xMax + 20, w = PanelWidth - 40, y = plot.y + 16;
        int count = route.Points.Count;
        Fill(new Rect(plot.xMax, plot.y, PanelWidth, plot.height + 42), PlanPanel);
        Caption(new Rect(x, y, w, 28), count + " / " + FlightRoute.Limit + " WAYPOINTS", 13, PlanDim, true);
        Caption(new Rect(x, y, w, 28), (route.Length / 1000f).ToString("0.0", IC) + " km", 19, PlanText, true, TextAnchor.MiddleRight);
        y += 43;
        if (PlanButtonAt(new Rect(x, y, w, 36), count < FlightRoute.Limit ? "+  Add aircraft position" : "Waypoint limit reached"))
            AddWaypoint(XZ(ac.GlobalPosition), Mathf.Round(alt));
        y += 51;
        int rows = VisibleRows;
        Rect list = new Rect(x, y, w, rows * 38);
        if (count == 0)
        {
            Caption(new Rect(x, y, w, 52), "Click the map to place a waypoint.\nAdd a second to start a route.", 15, PlanText);
            Caption(new Rect(x, y + 60, w, 44), "Altitude is measured from sea level.\nThe route follows your chosen heights.", 13, PlanDim);
        }
        var e = Event.current;
        if (list.Contains(e.mousePosition) && e.type == EventType.ScrollWheel)
        {
            listStart += e.delta.y > 0 ? 1 : -1;
            e.Use();
        }
        listStart = Mathf.Clamp(listStart, 0, Mathf.Max(0, count - rows));
        for (int i = listStart; i < Mathf.Min(count, listStart + rows); i++)
        {
            var p = route.Points[i];
            Rect row = new Rect(x, y + 38 * (i - listStart), w, 35);
            bool active = selectedWp == i;
            Fill(row, active || row.Contains(e.mousePosition) ? PlanButton : PlanBack);
            bool passed = route.PointPassed(i);
            Caption(new Rect(x + 10, row.y, 76, 35), "WP " + WaypointNumbers[i], 15, passed ? PlanDim : active ? PlanAmber : PlanCyan, true);
            if (passed) Caption(new Rect(x + 82, row.y, 62, 35), "PASSED", 12, PlanDim, true);
            Caption(new Rect(x + 144, row.y, w - 156, 35), p.y.ToString("0.#", IC) + " m", 15, passed ? PlanDim : PlanText, false, TextAnchor.MiddleRight);
            if (GUI.Button(row, GUIContent.none, GUIStyle.none))
            {
                GUI.FocusControl(null);
                FocusWaypoint(i);
                worldCenter = XZ(p);
            }
        }
        if (count > rows) Fill(new Rect(x + w + 5, y + list.height * listStart / count, 3, list.height * rows / count), PlanDim);
        y = plot.yMax - 220;
        Fill(new Rect(x, y, w, 1), PlanButton);
        if (selectedWp >= 0)
        {
            Caption(new Rect(x, y + 10, w, 27), "WP " + WaypointNumbers[selectedWp], 16, PlanAmber, true);
            Caption(new Rect(x + 68, y + 10, w - 68, 27), Coordinates(XZ(route.Points[selectedWp])), 13, PlanDim, false, TextAnchor.MiddleRight);
            Caption(new Rect(x, y + 40, w, 24), "ALTITUDE   /   METRES ASL", 12, PlanDim, true);
            DrawAltitude(x, y + 69, w);
            if (PlanButtonAt(new Rect(x, y + 116, w, 32), "Remove waypoint"))
            {
                GUI.FocusControl(null);
                route.Remove(selectedWp);
                FocusWaypoint(Mathf.Min(selectedWp, route.Points.Count - 1));
            }
        }
        if (PlanButtonAt(new Rect(x, y + 163, 150, 36), routeVisible ? "HUD route   ON" : "HUD route   OFF", routeVisible))
            routeVisible = !routeVisible;
        if (count > 0 && PlanButtonAt(new Rect(x + 159, y + 163, w - 159, 36), confirmClear ? "Confirm clear" : "Clear all", confirmClear))
        {
            if (confirmClear) { route.Clear(); FocusWaypoint(-1); GUI.FocusControl(null); }
            else confirmClear = true;
        }
        if (route.PassedPoints > 0 || route.PassedGates > 0)
        {
            if (PlanButtonAt(new Rect(x, y + 211, w, 34), "Reset progress")) route.Restart();
        }
        else Caption(new Rect(x, y + 210, w, 44), "This flight only   /   500 m gate spacing\nThe map does not pause the game.", 13, PlanDim);
    }

    void DrawAltitude(float x, float y, float w)
    {
        var e = Event.current;
        bool focused = GUI.GetNameOfFocusedControl() == AltitudeControl;
        if (focused) GameKeyboard.MarkTyping();
        bool enter = focused && e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
        GUI.SetNextControlName(AltitudeControl);
        string input = GUI.TextField(new Rect(x + 72, y, w - 144, 36), altitudeText, 9, planField);
        if (input != altitudeText)
        {
            altitudeText = input;
            if (float.TryParse(input, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, IC, out float h))
                SetAltitude(h);
        }
        bool down = PlanButtonAt(new Rect(x, y, 64, 36), "-100");
        bool up = PlanButtonAt(new Rect(x + w - 64, y, 64, 36), "+100");
        if (up || down || enter)
        {
            if (enter) e.Use();
            if (up || down) SetAltitude(route.Points[selectedWp].y + (up ? 100 : -100));
            GUI.FocusControl(null);
            FocusWaypoint(selectedWp);
        }
        else if (!focused && GUI.GetNameOfFocusedControl() != AltitudeControl)
            altitudeText = route.Points[selectedWp].y.ToString("0.#", IC);
    }
}
