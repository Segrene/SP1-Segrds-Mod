using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public partial class FlightHud
{
    readonly FlightRoute route = new FlightRoute();
    readonly List<Seg> routeSegs = new List<Seg>(512);
    readonly List<Lbl> routeLabels = new List<Lbl>(FlightRoute.Limit);
    Coroutine routePass;
    Font routeFont;
    TextGenerator routeText;
    const float GateHalfSize = FlightRoute.HalfGate;
    bool routeVisible = true;
    // Canopy colliders are solid even when the cockpit glass is transparent.
    bool AircraftMasksRoute => !cockpitView && acRoot != null;
    static readonly Color RouteInk = new Color(0.32f, 0.94f, 1f, 0.94f);
    Color overlayInk;
    static readonly Color PassedInk = new Color(0.38f, 0.42f, 0.46f, 0.42f);

    Color OverlayInk()
    {
        if (overlayInk.a <= 0f)
            overlayInk = QualitySettings.activeColorSpace == ColorSpace.Linear ? RouteInk.linear : RouteInk;
        return overlayInk;
    }

    // Unity composites IMGUI windows after OnGUI. This final, input-free pass
    // draws only a route built for the current frame, including over windows.
    IEnumerator RenderRoute()
    {
        // The final back buffer applies sRGB conversion in linear projects.
        OverlayInk();
        var end = new WaitForEndOfFrame();
        while (true)
        {
            yield return end;
            if (hmdView || worldOpen || !routeVisible || builtFrame != Time.frameCount || routeSegs.Count == 0) continue;   // VR 은 HMD 메시에 넣는다
            DrawSegsPixel(routeSegs);
            if (routeLabels.Count != 0) DrawRouteLabels();
        }
    }

    void DrawRouteLabels()
    {
        if (routeFont == null) routeFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (routeFont == null) routeFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
        if (routeFont == null) return;
        if (routeText == null) routeText = new TextGenerator(32);
        int size = routeLabels[0].Size;
        var settings = new TextGenerationSettings {
            font = routeFont, fontSize = size, fontStyle = FontStyle.Bold, color = Color.white,
            scaleFactor = 1, lineSpacing = 1, textAnchor = TextAnchor.MiddleCenter,
            pivot = new Vector2(0.5f, 0.5f), generationExtents = new Vector2(W, H),
            horizontalOverflow = HorizontalWrapMode.Overflow, verticalOverflow = VerticalWrapMode.Overflow
        };
        // Warm the whole alphabet before binding the shared font atlas.
        routeFont.RequestCharactersInTexture("WP 0123456789.km", size, FontStyle.Bold);
        if (!routeFont.material.SetPass(0)) return;
        float outline = Mathf.Max(1f, Mathf.Round(1.2f * S));
        vtxCam = null;
        GL.PushMatrix();
        GL.LoadPixelMatrix(0, W, 0, H);
        GL.Begin(GL.QUADS);
        try
        {
            foreach (var label in routeLabels)
            {
                if (!routeText.Populate(label.S, settings)) continue;
                var vertices = routeText.verts;
                float half = 0;
                for (int i = 0; i < vertices.Count; i++)
                    half = Mathf.Max(half, Mathf.Abs(vertices[i].position.x));
                float pad = Mathf.Min(W * 0.5f, half + outline + 2);
                var center = new Vector2(Mathf.Round(Mathf.Clamp(label.P.x, pad, W - pad)),
                    Mathf.Round(Mathf.Clamp(label.P.y, size, H - size)));
                if (RouteLabelOccluded(center, half, size)) continue;
                if (cfg.Outline)
                {
                    GL.Color(new Color(0, 0, 0, label.C.a * 0.75f));
                    EmitText(vertices, center + Vector2.left * outline);
                    EmitText(vertices, center + Vector2.right * outline);
                    EmitText(vertices, center + Vector2.up * outline);
                    EmitText(vertices, center + Vector2.down * outline);
                }
                GL.Color(label.C);
                EmitText(vertices, center);
            }
        }
        finally { GL.End(); GL.PopMatrix(); }
    }

    // Test the actual on-screen text bounds, including edge-clamped labels.
    bool RouteLabelOccluded(Vector2 center, float half, float size)
    {
        if (!AircraftMasksRoute) return false;
        int steps = Mathf.Max(1, Mathf.CeilToInt(half * 4 / size));
        for (int i = 0; i <= steps; i++)
        {
            float x = center.x + half * (2f * i / steps - 1);
            if (LabelBehindAircraft(new Vector2(x, center.y)) ||
                LabelBehindAircraft(new Vector2(x, center.y + size * 0.35f)) ||
                LabelBehindAircraft(new Vector2(x, center.y - size * 0.35f))) return true;
        }
        return false;
    }

    static void EmitText(IList<UIVertex> vertices, Vector2 center)
    {
        for (int i = 0; i < vertices.Count; i++)
        {
            var v = vertices[i];
            GL.TexCoord2(v.uv0.x, v.uv0.y);
            GL.Vertex3(center.x + v.position.x, center.y + v.position.y, 0f);
        }
    }

    // Clip line segments before drawing. Keep viewport crossings even if
    // neither endpoint lies on screen.
    static bool ClipRouteLine(Rect rect, ref Vector2 a, ref Vector2 b)
    {
        float start, end;
        return ClipRouteSpan(rect, ref a, ref b, out start, out end);
    }

    static bool ClipRouteSpan(Rect rect, ref Vector2 a, ref Vector2 b, out float start, out float end)
    {
        start = 0f;
        end = 1f;
        Vector2 d = b - a;
        if (!ClipAxis(a.x, d.x, rect.xMin, rect.xMax, ref start, ref end) ||
            !ClipAxis(a.y, d.y, rect.yMin, rect.yMax, ref start, ref end)) return false;
        b = a + d * end;
        a += d * start;
        return true;
    }

    // The route is independent of aircraft fading, panel cutouts and instrument masks.
    void RouteStroke(Vector2 a, Vector2 b, float width, Color color, float invZA = 0f, float invZB = 0f)
    {
        if (color.a <= 0.003f) return;
        routeSegs.Add(new Seg { A = a, B = b, W = width, CA = color, CB = color, InvZA = invZA, InvZB = invZB });
    }

    void RouteMarker(Vector2 center, float radius, float width, Color color, float invZ = 0f)
    {
        for (int i = 1; i < smallCircle.Length; i++)
            RouteStroke(center + smallCircle[i - 1] * radius, center + smallCircle[i] * radius, width, color, invZ, invZ);
    }

    void BuildMapRoute()
    {
        Color ink = OverlayInk();
        float h = map.Half - 2 * map.Scale;
        var bounds = new Rect(map.Center - Vector2.one * h, Vector2.one * (2 * h));
        for (int i = 1; i < route.Path.Count; i++)
        {
            Vector2 a = map.Offset(XZ(route.Path[i - 1]) - map.Player);
            Vector2 b = map.Offset(XZ(route.Path[i]) - map.Player);
            if (ClipRouteLine(bounds, ref a, ref b)) RouteStroke(a, b, 1.4f * map.Scale,
                route.SegmentPassed(i) ? PassedInk : ink);
        }
        for (int i = 0; i < route.Points.Count; i++)
        {
            Vector2 p = map.Offset(XZ(route.Points[i]) - map.Player);
            if (map.Contains(p, 6 * map.Scale))
                RouteMarker(p, 3.3f * map.Scale, 1.5f * map.Scale, route.PointPassed(i) ? PassedInk : ink);
        }
    }

    void RouteLine(Vector3 a, Vector3 b, Color color, float width)
    {
        float za = Vector3.Dot(a - camPos, camFwd), zb = Vector3.Dot(b - camPos, camFwd);
        float near = Mathf.Max(1f, projCam.nearClipPlane);
        if (za <= near && zb <= near) return;
        if (za < near) a = Vector3.Lerp(a, b, (near - za) / (zb - za));
        else if (zb < near) b = Vector3.Lerp(b, a, (near - zb) / (za - zb));
        Vector2 start = projCam.WorldToScreenPoint(a), end = projCam.WorldToScreenPoint(b);
        float t0, t1;
        if (!ClipRouteSpan(projCam.pixelRect, ref start, ref end, out t0, out t1)) return;
        // Screen-space clipping is linear in reciprocal camera depth, including
        // the endpoints just moved onto the near plane. Zero denotes the HUD plane.
        float ia = 1f / Mathf.Max(near, za), ib = 1f / Mathf.Max(near, zb);
        RouteStroke(start, end, width * S, color, Mathf.Lerp(ia, ib, t0), Mathf.Lerp(ia, ib, t1));
    }

    void BuildRoute()
    {
        if (!routeVisible || route.Points.Count == 0) return;
        Vector3 offset = Vector3.zero;
        try
        {
            var world = FlightHudServiceProvider.Instance.GameWorld;
            if (world != null)
            {
                offset = world.FloatingOriginOffset;
                offset.y -= world.SeaLevel.GetValueOrDefault();
            }
        }
        catch (System.Exception) { }
        Color ink = OverlayInk();
        var path = route.Path;
        Color line = ink;
        line.a = 0.72f;
        for (int i = 1; i < path.Count; i++)
            RouteLine(path[i - 1] - offset, path[i] - offset, route.SegmentPassed(i) ? PassedInk : line, 1.45f);

        // Cull only when even the farthest corner is behind the camera.
        float gateRadius = GateHalfSize * Mathf.Sqrt(2f);
        for (int i = 0; i < route.Gates.Count; i++)
        {
            var gate = route.Gates[i];
            Vector3 p = gate.Center - offset;
            float distance = Vector3.Distance(p, camPos);
            if (distance > 14000 || Vector3.Dot(p - camPos, camFwd) < -gateRadius) continue;
            Color c = route.GatePassed(i) ? PassedInk : ink;
            c.a *= Mathf.InverseLerp(14000, 3000, distance) * Mathf.InverseLerp(10, 90, distance);
            Vector3 x = gate.Right * GateHalfSize, y = gate.Up * GateHalfSize;
            RouteLine(p - x - y, p + x - y, c, 1.7f);
            RouteLine(p + x - y, p + x + y, c, 1.7f);
            RouteLine(p + x + y, p - x + y, c, 1.7f);
            RouteLine(p - x + y, p - x - y, c, 1.7f);
        }

        for (int i = 0; i < route.Points.Count; i++)
        {
            Vector3 point = route.Points[i] - offset;
            Vector3 p = projCam.WorldToScreenPoint(point);
            if (p.z < 1 || !projCam.pixelRect.Contains(p)) continue;
            Color markerInk = route.PointPassed(i) ? PassedInk : ink;
            RouteMarker(p, 7f * S, 1.7f * S, markerInk, 1f / p.z);
            float dy = p.y + 32f * S > H ? -19f : 19f;
            routeLabels.Add(new Lbl {
                P = (Vector2)p + Vector2.up * (dy * S),
                S = "WP " + WaypointNumbers[i] + "   " + (Vector3.Distance(point, cockpitPos) / 1000f).ToString("0.0", IC) + " km",
                Size = Mathf.RoundToInt(13 * S), Anchor = TextAnchor.MiddleCenter, C = markerInk, InvZ = 1f / p.z
            });
        }
        // Only external views mask world guidance. Map symbols always stay visible.
        if (AircraftMasksRoute) ClipAircraft(routeSegs);
        if (mapVisible) BuildMapRoute();
    }
}
