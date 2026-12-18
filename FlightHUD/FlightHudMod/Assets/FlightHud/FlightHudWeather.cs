// FlightHudWeather.cs - External Weather Radar (WXR) overlay for FlightHUD minimap and world map.
// Decoupled static reflection API so weather mods (e.g., WutheringWinds) can stream storm cell
// positions, reflectivity intensity, active lightning discharges, and wind flow vectors without
// compile-time assembly dependencies.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using UnityEngine;

public partial class FlightHud
{
    const int MaxWxrCells = 32;
    const float WxrMpsToKnots = 1.943844f;

    struct WxrCell
    {
        public Vector2 Pos;       // Absolute world XZ (m)
        public float Radius;      // Horizontal cell radius (m)
        public float Intensity;   // Normalized storm reflectivity 0..1.6
        public float Flash;       // Active intra-cloud / direct strike lightning glow 0..1
    }

    static readonly WxrCell[] wxrCells = new WxrCell[MaxWxrCells];
    static int wxrCellCount;
    static Vector2 wxrWindXZ;
    static float wxrSeverity;
    static float wxrTtl;
    static Vector2 wxrEntryPoint;
    static float wxrEntrySeconds = -1f;
    static float wxrEntryStrength;

    // Optional companion to SetExternalWeatherRadar. Valid only for the latest scan.
    public static void SetExternalWeatherApproach(Vector2 entryXZ, float seconds, float intensity)
    {
        wxrEntrySeconds = -1f;
        if (wxrCellCount == 0 || wxrTtl <= 0f || !(seconds >= 0f && seconds <= 30f)
            || !(intensity >= 0.45f && intensity <= 2f) || !ValidRadarPosition(entryXZ)) return;
        wxrEntryPoint = entryXZ;
        wxrEntrySeconds = seconds;
        wxrEntryStrength = intensity;
    }

    static bool ValidRadarPosition(Vector2 v)
    {
        return !float.IsNaN(v.sqrMagnitude) && !float.IsInfinity(v.sqrMagnitude);
    }

    static string ApproachText()
    {
        return wxrEntrySeconds <= 0f ? "IN CELL" : "CELL " + Mathf.CeilToInt(wxrEntrySeconds).ToString(IC) + "s";
    }

    static Color ApproachColor()
    {
        Color c = wxrEntryStrength >= 1.1f ? WxrMagenta : wxrEntryStrength >= 0.78f ? WxrRed : WxrYellow;
        c.a = 1f;
        return c;
    }

    Texture2D wxrBlobTex;

    // NEXRAD-style reflectivity palette
    static readonly Color WxrGreen = new Color(0.10f, 0.84f, 0.28f, 0.36f);
    static readonly Color WxrYellow = new Color(0.98f, 0.88f, 0.14f, 0.46f);
    static readonly Color WxrRed = new Color(0.96f, 0.20f, 0.16f, 0.56f);
    static readonly Color WxrMagenta = new Color(0.92f, 0.22f, 0.94f, 0.64f);
    static readonly Color WxrLightning = new Color(0.92f, 0.98f, 1.00f, 0.65f);
    static readonly Color WxrWindInk = new Color(0.58f, 0.92f, 1.00f, 0.56f);

    // ---- Public reflection-friendly API for external weather mods ----

    /// <summary>
    /// Updates live storm cells and wind flow for FlightHUD minimap &amp; world map WXR overlays.
    /// cellPosRadiusIntensity[i] = (absWorldX, absWorldZ, radiusMeters, intensity 0..1.6).
    /// cellFlash[i] = optional lightning discharge glow (0..1).
    /// windWorldXZ = horizontal wind vector in m/s (direction wind blows TOWARD).
    /// </summary>
    public static void SetExternalWeatherRadar(
        Vector4[] cellPosRadiusIntensity,
        float[] cellFlash,
        Vector2 windWorldXZ,
        float stormSeverity,
        float ttlSeconds)
    {
        wxrEntrySeconds = -1f;
        if (!(ttlSeconds > 0f) || float.IsInfinity(ttlSeconds))
        {
            ClearExternalWeatherRadar();
            return;
        }

        int count = 0;
        if (cellPosRadiusIntensity != null)
        {
            int limit = Mathf.Min(cellPosRadiusIntensity.Length, MaxWxrCells);
            for (int i = 0; i < limit; i++)
            {
                Vector4 v = cellPosRadiusIntensity[i];
                if (!(v.z > 1f && v.w > 0.02f) || !ValidRadarPosition(new Vector2(v.x, v.y))
                    || float.IsInfinity(v.z) || float.IsInfinity(v.w)) continue;
                float fl = (cellFlash != null && i < cellFlash.Length && !float.IsNaN(cellFlash[i])) ? Mathf.Clamp01(cellFlash[i]) : 0f;
                wxrCells[count++] = new WxrCell
                {
                    Pos = new Vector2(v.x, v.y),
                    Radius = Mathf.Clamp(v.z, 50f, 25000f),
                    Intensity = Mathf.Clamp(v.w, 0f, 2f),
                    Flash = fl
                };
            }
        }

        wxrCellCount = count;
        wxrWindXZ = ValidRadarPosition(windWorldXZ) ? windWorldXZ : Vector2.zero;
        wxrSeverity = float.IsNaN(stormSeverity) ? 0f : Mathf.Clamp(stormSeverity, 0f, 2f);
        wxrTtl = Mathf.Clamp(ttlSeconds, 0.1f, 10f);
    }

    /// <summary>Immediately clears external weather radar data.</summary>
    public static void ClearExternalWeatherRadar()
    {
        wxrEntrySeconds = -1f;
        wxrCellCount = 0;
        wxrWindXZ = Vector2.zero;
        wxrSeverity = 0f;
        wxrTtl = 0f;
    }

    /// <summary>True while fresh weather radar telemetry is active.</summary>
    public static bool HasExternalWeatherRadar
    {
        get { return wxrTtl > 0f && (wxrCellCount > 0 || wxrWindXZ.sqrMagnitude > 0.25f || wxrSeverity > 0.05f); }
    }

    /// <summary>Active storm cell count currently streamed to the radar.</summary>
    public static int ExternalWeatherCellCount
    {
        get { return wxrTtl > 0f ? wxrCellCount : 0; }
    }

    // ---- Pure helpers (tested offline) ----

    // Aviation wind heading (degrees wind blows FROM: 270 = west wind blowing toward +X east).
    internal static float WxrWindFromDegrees(Vector2 windWorldXZ)
    {
        if (windWorldXZ.sqrMagnitude < 1e-4f) return 0f;
        float toDeg = Mathf.Atan2(windWorldXZ.x, windWorldXZ.y) * Mathf.Rad2Deg;
        return Mathf.Repeat(toDeg + 180f, 360f);
    }

    internal static float WxrWindKnots(Vector2 windWorldXZ)
    {
        return windWorldXZ.magnitude * WxrMpsToKnots;
    }

    // Returns reflectivity tier 0..4 (0 none, 1 green, 2 yellow, 3 red, 4 magenta) for an intensity value.
    internal static int WxrReflectivityTier(float intensity)
    {
        if (intensity < 0.12f) return 0;
        if (intensity < 0.45f) return 1;
        if (intensity < 0.78f) return 2;
        if (intensity < 1.10f) return 3;
        return 4;
    }

    void UpdateExternalWeather()
    {
        if (!InFlight())
        {
            if (wxrTtl > 0f || wxrCellCount > 0) ClearExternalWeatherRadar();
            return;
        }
        if (wxrTtl <= 0f) return;

        // Providers refresh in wall time. Freeze the last scan while the planner is paused.
        if (Time.timeScale > 0f)
        {
            wxrTtl = Mathf.Max(0f, wxrTtl - Time.unscaledDeltaTime);
            if (wxrTtl <= 0f) ClearExternalWeatherRadar();
        }
    }

    void DisposeWeatherResources()
    {
        if (wxrBlobTex != null)
        {
            Destroy(wxrBlobTex);
            wxrBlobTex = null;
        }
    }

    Texture2D EnsureWxrTexture()
    {
        if (wxrBlobTex != null) return wxrBlobTex;
        const int sz = 64;
        var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        var px = new Color32[sz * sz];
        float inv = 2f / (sz - 1f);
        for (int y = 0; y < sz; y++)
        {
            float dy = y * inv - 1f;
            for (int x = 0; x < sz; x++)
            {
                float dx = x * inv - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float ang = Mathf.Atan2(dy, dx);
                // Organic lobed weather-radar echo silhouette rather than sterile perfect circles
                float lobe = 1f + 0.11f * Mathf.Cos(ang * 3f + 0.4f) + 0.07f * Mathf.Cos(ang * 5f - 1.2f);
                float effR = r / lobe;
                float a = effR >= 1f ? 0f : Mathf.SmoothStep(1f, 0f, Mathf.Pow(effR, 1.45f));
                byte ab = (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255);
                px[y * sz + x] = new Color32(255, 255, 255, ab);
            }
        }
        tex.SetPixels32(px);
        tex.Apply(false, false);
        wxrBlobTex = tex;
        return wxrBlobTex;
    }

    // ---- Minimap WXR background (called inside DrawMapBackground under GL.LoadPixelMatrix(0, W, 0, H)) ----

    void DrawMapWeatherBackground()
    {
        if (!HasExternalWeatherRadar || wxrCellCount <= 0 || map.Half < 8f || map.Radius < 1f) return;
        Texture2D tex = EnsureWxrTexture();
        if (tex == null || mapMaterial == null) return;

        mapMaterial.mainTexture = tex;
        if (!mapMaterial.SetPass(0)) return;

        float minX = map.Center.x - map.Half;
        float maxX = map.Center.x + map.Half;
        float minY = map.Center.y - map.Half;
        float maxY = map.Center.y + map.Half;
        float pxPerMeter = map.Half / map.Radius;
        float glitch = ExternalGlitchLevel;
        int gTick = glitch > 0.01f ? Mathf.FloorToInt(extGlitchClock * 22f) : 0;
        int gKey = extGlitchSeed ^ (gTick * 265443576);

        GL.Begin(GL.QUADS);
        // Render by reflectivity tier (green -> yellow -> red -> magenta -> lightning bloom)
        // so overlapping storm cells naturally merge into continuous weather mosaics.
        for (int pass = 0; pass < 5; pass++)
        {
            for (int i = 0; i < wxrCellCount; i++)
            {
                WxrCell c = wxrCells[i];
                float rScale;
                Color col;
                if (!GetWxrPassStyle(c, pass, out rScale, out col)) continue;

                Vector2 p = map.Offset(c.Pos - map.Player);
                float rPx = c.Radius * rScale * pxPerMeter;
                if (rPx < 1.5f) continue;

                if (glitch > 0.01f)
                {
                    if (GlitchHash01(gKey + 5, i * 31 + pass * 7) < Mathf.Clamp(glitch * 0.25f, 0f, 0.42f)) continue;
                    p.x += GlitchHashSigned(gKey + 13, i * 37 + pass * 11) * map.Half * 0.24f * glitch;
                    p.y += GlitchHashSigned(gKey + 29, i * 41 + pass * 13) * map.Half * 0.08f * glitch;
                    rPx *= Mathf.Lerp(0.75f, 1.35f, GlitchHash01(gKey + 43, i * 17 + pass));
                }

                EmitClippedMapBlob(p, rPx, minX, maxX, minY, maxY, col);
            }
        }
        GL.End();
    }

    static bool GetWxrPassStyle(WxrCell c, int pass, out float radiusScale, out Color col)
    {
        radiusScale = 1f;
        col = Color.clear;
        switch (pass)
        {
            case 0:
                if (c.Intensity < 0.12f) return false;
                radiusScale = 1.24f;
                col = WxrGreen;
                col.a *= Mathf.Clamp(0.75f + c.Intensity * 0.35f, 0.65f, 1.15f);
                return true;
            case 1:
                if (c.Intensity < 0.45f) return false;
                radiusScale = 0.80f;
                col = WxrYellow;
                col.a *= Mathf.Clamp01((c.Intensity - 0.35f) / 0.35f);
                return true;
            case 2:
                if (c.Intensity < 0.78f) return false;
                radiusScale = 0.48f;
                col = WxrRed;
                col.a *= Mathf.Clamp01((c.Intensity - 0.68f) / 0.32f);
                return true;
            case 3:
                if (c.Intensity < 1.10f) return false;
                radiusScale = 0.28f;
                col = WxrMagenta;
                col.a *= Mathf.Clamp01((c.Intensity - 1.02f) / 0.28f);
                return true;
            case 4:
                if (c.Flash < 0.08f) return false;
                radiusScale = 0.56f;
                col = WxrLightning;
                col.a = Mathf.Clamp01(c.Flash * 0.62f);
                return true;
            default:
                return false;
        }
    }

    static void EmitClippedMapBlob(Vector2 center, float radiusPx, float minX, float maxX, float minY, float maxY, Color col)
    {
        float x0 = center.x - radiusPx, x1 = center.x + radiusPx;
        float y0 = center.y - radiusPx, y1 = center.y + radiusPx;
        float cx0 = Mathf.Max(x0, minX), cx1 = Mathf.Min(x1, maxX);
        float cy0 = Mathf.Max(y0, minY), cy1 = Mathf.Min(y1, maxY);
        if (cx1 <= cx0 || cy1 <= cy0) return;

        float invD = 0.5f / radiusPx;
        float u0 = (cx0 - x0) * invD, u1 = (cx1 - x0) * invD;
        float v0 = (cy0 - y0) * invD, v1 = (cy1 - y0) * invD;

        GL.Color(col);
        GL.TexCoord2(u0, v0); GL.Vertex3(cx0, cy0, 0f);
        GL.TexCoord2(u0, v1); GL.Vertex3(cx0, cy1, 0f);
        GL.TexCoord2(u1, v1); GL.Vertex3(cx1, cy1, 0f);
        GL.TexCoord2(u1, v0); GL.Vertex3(cx1, cy0, 0f);
    }

    // ---- Minimap WXR vector overlay (wind flow arrows + lightning discharge pings + wind readout) ----

    void DrawMapWeatherVectors()
    {
        if (!HasExternalWeatherRadar || map.Half < 8f) return;
        float s = map.Scale;
        float w = Mathf.Max(1f, 1.3f * s);

        // 1. Subtle wind-flow stream arrows inside the minimap quadrants + bottom-right wind readout
        float windSpeedMps = wxrWindXZ.magnitude;
        if (windSpeedMps > 0.5f)
        {
            Vector2 dir = map.Rotate(wxrWindXZ) / windSpeedMps;
            Vector2 side = new Vector2(-dir.y, dir.x);

            // 4 sparse flow arrows in the mid-outer ring so wind stream direction is readable at a glance
            Color flowCol = new Color(WxrWindInk.r, WxrWindInk.g, WxrWindInk.b, 0.34f * cfg.Color.a);
            float ring = map.Half * 0.62f;
            float arrowLen = 11f * s;
            float headLen = 4.5f * s;
            float drift = (Mathf.Repeat(Time.unscaledTime * Mathf.Clamp(windSpeedMps * 0.025f, 0.15f, 0.85f), 1f) - 0.5f) * (10f * s);
            for (int q = 0; q < 4; q++)
            {
                float ang = (q * 90f + 45f) * Mathf.Deg2Rad;
                Vector2 p = map.Center + new Vector2(Mathf.Cos(ang) * ring, Mathf.Sin(ang) * ring) + dir * drift;
                if (!map.Contains(p, 14f * s)) continue;
                Vector2 tail = p - dir * (arrowLen * 0.5f);
                Vector2 tip = p + dir * (arrowLen * 0.5f);
                Line(tail, tip, w, flowCol, false);
                Line(tip, tip - dir * headLen + side * (headLen * 0.65f), w, flowCol, false);
                Line(tip, tip - dir * headLen - side * (headLen * 0.65f), w, flowCol, false);
            }

            // Compact bottom-right wind badge + small crisp wind-direction arrow
            float kts = windSpeedMps * WxrMpsToKnots;
            Color badgeCol = new Color(0.56f, 0.94f, 1.0f, Mathf.Clamp01(cfg.Color.a));
            int size = Mathf.Max(9, Mathf.RoundToInt(11.5f * s));
            Vector2 labelPos = map.Center + new Vector2(map.Half - 9f * s, -map.Half + 13f * s);
            Label(labelPos, "W " + Mathf.RoundToInt(kts).ToString(IC) + "kt", size, TextAnchor.MiddleRight, badgeCol, false);

            Vector2 iconC = map.Center + new Vector2(map.Half - 60f * s, -map.Half + 13f * s);
            if (map.Contains(iconC, 7f * s))
            {
                Vector2 iTail = iconC - dir * (5.5f * s);
                Vector2 iTip = iconC + dir * (5.5f * s);
                Line(iTail, iTip, 1.5f * s, badgeCol, false);
                Line(iTip, iTip - dir * (3.2f * s) + side * (2.3f * s), 1.5f * s, badgeCol, false);
                Line(iTip, iTip - dir * (3.2f * s) - side * (2.3f * s), 1.5f * s, badgeCol, false);
            }
        }

        // Opposite the wind badge. The diamond marks predicted entry, not the cell centre.
        if (wxrEntrySeconds >= 0f && map.Half >= 55f)
        {
            Color ink = ApproachColor();
            ink.a = cfg.Color.a;
            Label(map.Center + new Vector2(map.Half - 9f * s, map.Half - 13f * s), ApproachText(),
                Mathf.Max(9, Mathf.RoundToInt(12f * s)), TextAnchor.MiddleRight, ink, false);
            Vector2 p = map.Offset(wxrEntryPoint - map.Player);
            float r = 5f * s;
            if (wxrEntrySeconds > 0f && map.Contains(p, r + w) && (p - map.Center).sqrMagnitude > 9f * r * r)
            {
                Vector2 dx = Vector2.right * r, dy = Vector2.up * r;
                Line(p + dy, p + dx, w, ink, false);
                Line(p + dx, p - dy, w, ink, false);
                Line(p - dy, p - dx, w, ink, false);
                Line(p - dx, p + dy, w, ink, false);
            }
        }

        // 2. Crisp lightning discharge zigzag icons on cells currently flashing
        for (int i = 0; i < wxrCellCount; i++)
        {
            WxrCell c = wxrCells[i];
            if (c.Flash < 0.10f) continue;
            Vector2 p = map.Offset(c.Pos - map.Player);
            if (!map.Contains(p, 8f * s)) continue;

            Color boltCol = new Color(1.0f, 0.96f, 0.56f, Mathf.Clamp01(c.Flash * 1.4f));
            float z = 5.5f * s;
            Vector2 p0 = p + new Vector2(0.25f * z, z);
            Vector2 p1 = p + new Vector2(-0.35f * z, 0.08f * z);
            Vector2 p2 = p + new Vector2(0.35f * z, -0.08f * z);
            Vector2 p3 = p + new Vector2(-0.25f * z, -z);
            Line(p0, p1, 1.7f * s, boltCol, false);
            Line(p1, p2, 1.7f * s, boltCol, false);
            Line(p2, p3, 1.7f * s, boltCol, false);
        }
    }

    // ---- World Map WXR overlay (called inside DrawChart() in FlightHudPlannerUI.cs) ----

    void DrawChartWeather()
    {
        if (!HasExternalWeatherRadar) return;

        // 1. Layered NEXRAD storm cell blobs clipped strictly to plot rect
        Texture2D tex = EnsureWxrTexture();
        if (tex != null && wxrCellCount > 0 && metresPerPixel > 0.001f)
        {
            Color prevColor = GUI.color;
            for (int pass = 0; pass < 5; pass++)
            {
                for (int i = 0; i < wxrCellCount; i++)
                {
                    WxrCell c = wxrCells[i];
                    float rScale;
                    Color col;
                    if (!GetWxrPassStyle(c, pass, out rScale, out col)) continue;

                    Vector2 center = OnChart(c.Pos);
                    float rPx = (c.Radius * rScale) / metresPerPixel;
                    if (rPx < 2f) continue;

                    float x0 = center.x - rPx, y0 = center.y - rPx;
                    float diam = rPx * 2f;
                    var area = Rect.MinMaxRect(
                        Mathf.Max(plot.xMin, x0), Mathf.Max(plot.yMin, y0),
                        Mathf.Min(plot.xMax, x0 + diam), Mathf.Min(plot.yMax, y0 + diam));
                    if (area.width <= 0f || area.height <= 0f) continue;

                    // GUI Y increases downward; Texture2D V increases upward
                    var uv = new Rect(
                        (area.x - x0) / diam,
                        1f - (area.yMax - y0) / diam,
                        area.width / diam,
                        area.height / diam);
                    GUI.color = col;
                    GUI.DrawTextureWithTexCoords(area, tex, uv);
                }
            }
            GUI.color = prevColor;
        }

        // 2. Wind-flow vector field + lightning discharge pings via GL.QUADS clipped to plot
        float windSpeedMps = wxrWindXZ.magnitude;
        bool hasWind = windSpeedMps > 0.5f;
        bool hasFlash = false;
        for (int i = 0; i < wxrCellCount; i++)
        {
            if (wxrCells[i].Flash >= 0.10f) { hasFlash = true; break; }
        }

        if ((hasWind || hasFlash) && EnsureMats())
        {
            vtxCam = null;
            matTop.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, Screen.width / plannerScale, Screen.height / plannerScale, 0);
            GL.Begin(GL.QUADS);

            if (hasWind)
            {
                // World +Z (North) maps to chart -Y (up)
                Vector2 chartDir = new Vector2(wxrWindXZ.x, -wxrWindXZ.y) / windSpeedMps;
                Vector2 chartSide = new Vector2(-chartDir.y, chartDir.x);

                // World-anchored flow grid spaced roughly every 105-140 px on screen
                float worldSpacing = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(Mathf.Max(100f, metresPerPixel * 115f))));
                if (worldSpacing / metresPerPixel < 68f) worldSpacing *= 2f;
                if (worldSpacing / metresPerPixel < 68f) worldSpacing *= 2.5f;
                float pxSpacing = worldSpacing / metresPerPixel;

                if (pxSpacing >= 45f && pxSpacing <= 400f)
                {
                    Vector2 zero = OnChart(Vector2.zero);
                    float driftPhase = Mathf.Repeat(Time.unscaledTime * Mathf.Clamp(windSpeedMps * 0.015f, 0.08f, 0.45f), 1f);
                    Vector2 driftPx = chartDir * ((driftPhase - 0.5f) * pxSpacing * 0.45f);
                    float shaftHalf = Mathf.Clamp(8f + windSpeedMps * 0.28f, 9f, 18f);
                    float headLen = 5.5f;

                    float startX = plot.xMin + Mathf.Repeat(zero.x - plot.xMin, pxSpacing);
                    float startY = plot.yMin + Mathf.Repeat(zero.y - plot.yMin, pxSpacing);

                    for (float y = startY; y < plot.yMax; y += pxSpacing)
                    {
                        for (float x = startX; x < plot.xMax; x += pxSpacing)
                        {
                            Vector2 p = new Vector2(x, y) + driftPx;
                            if (!plot.Contains(p)) continue;

                            // Slightly brighten flow arrows near active storm cells
                            float alpha = 0.28f;
                            Vector2 worldP = FromChart(p);
                            for (int cIdx = 0; cIdx < wxrCellCount; cIdx++)
                            {
                                float lim = wxrCells[cIdx].Radius * 1.45f;
                                if ((worldP - wxrCells[cIdx].Pos).sqrMagnitude <= lim * lim)
                                {
                                    alpha = 0.52f;
                                    break;
                                }
                            }
                            Color cArrow = new Color(0.62f, 0.94f, 1.0f, alpha);
                            Vector2 a = p - chartDir * shaftHalf;
                            Vector2 b = p + chartDir * shaftHalf;
                            if (ClipRouteLine(plot, ref a, ref b)) Quad(a, b, 1.6f, cArrow, cArrow);

                            Vector2 h1a = p + chartDir * shaftHalf;
                            Vector2 h1b = h1a - chartDir * headLen + chartSide * (headLen * 0.65f);
                            if (ClipRouteLine(plot, ref h1a, ref h1b)) Quad(h1a, h1b, 1.6f, cArrow, cArrow);

                            Vector2 h2a = p + chartDir * shaftHalf;
                            Vector2 h2b = h2a - chartDir * headLen - chartSide * (headLen * 0.65f);
                            if (ClipRouteLine(plot, ref h2a, ref h2b)) Quad(h2a, h2b, 1.6f, cArrow, cArrow);
                        }
                    }
                }
            }

            if (hasFlash)
            {
                for (int i = 0; i < wxrCellCount; i++)
                {
                    WxrCell c = wxrCells[i];
                    if (c.Flash < 0.10f) continue;
                    Vector2 p = OnChart(c.Pos);
                    if (!plot.Contains(p)) continue;

                    Color boltCol = new Color(1.0f, 0.97f, 0.55f, Mathf.Clamp01(c.Flash * 1.4f));
                    float z = 9f;
                    // Y-down GUI coordinates: top is -z, bottom is +z
                    Vector2 p0 = p + new Vector2(0.25f * z, -z);
                    Vector2 p1 = p + new Vector2(-0.35f * z, -0.08f * z);
                    Vector2 p2 = p + new Vector2(0.35f * z, 0.08f * z);
                    Vector2 p3 = p + new Vector2(-0.25f * z, z);
                    Vector2 s0 = p0, s1 = p1; if (ClipRouteLine(plot, ref s0, ref s1)) Quad(s0, s1, 2.4f, boltCol, boltCol);
                    s0 = p1; s1 = p2; if (ClipRouteLine(plot, ref s0, ref s1)) Quad(s0, s1, 2.4f, boltCol, boltCol);
                    s0 = p2; s1 = p3; if (ClipRouteLine(plot, ref s0, ref s1)) Quad(s0, s1, 2.4f, boltCol, boltCol);
                }
            }

            GL.End();
            GL.PopMatrix();
        }
    }

    void DrawChartWeatherLegend()
    {
        if (!HasExternalWeatherRadar) return;

        float windSpeedMps = wxrWindXZ.magnitude;
        bool hasWind = windSpeedMps > 0.5f;

        // Compact top-right WXR legend & wind telemetry card (drawn above airports & route)
        var card = new Rect(plot.xMax - 252f, plot.y + 12f, 238f, wxrEntrySeconds >= 0f ? 70f : 48f);
        Fill(card, new Color(PlanBack.r, PlanBack.g, PlanBack.b, 0.86f));
        Fill(new Rect(card.x, card.y, 3f, card.height), new Color(0.20f, 0.88f, 0.42f, 1f));
        Caption(new Rect(card.x + 10f, card.y + 3f, 48f, 20f), "WXR", 13, PlanText, true);

        // 4 NEXRAD severity color swatches
        Fill(new Rect(card.x + 56f, card.y + 9f, 14f, 8f), new Color(WxrGreen.r, WxrGreen.g, WxrGreen.b, 0.92f));
        Fill(new Rect(card.x + 72f, card.y + 9f, 14f, 8f), new Color(WxrYellow.r, WxrYellow.g, WxrYellow.b, 0.92f));
        Fill(new Rect(card.x + 88f, card.y + 9f, 14f, 8f), new Color(WxrRed.r, WxrRed.g, WxrRed.b, 0.92f));
        Fill(new Rect(card.x + 104f, card.y + 9f, 14f, 8f), new Color(WxrMagenta.r, WxrMagenta.g, WxrMagenta.b, 0.92f));
        Caption(new Rect(card.x + 124f, card.y + 3f, 106f, 20f), wxrCellCount.ToString(IC) + " CELLS", 12, PlanDim, true, TextAnchor.MiddleRight);

        string windLine = hasWind
            ? string.Format(IC, "WIND  {0:000}°  /  {1:0} KT", Mathf.RoundToInt(WxrWindFromDegrees(wxrWindXZ)) % 360, WxrWindKnots(wxrWindXZ))
            : "WIND  CALM";
        Caption(new Rect(card.x + 10f, card.y + 24f, 220f, 20f), windLine, 13, PlanCyan, true);
        if (wxrEntrySeconds >= 0f)
            Caption(new Rect(card.x + 10f, card.y + 46f, 220f, 20f), "TRACK   /   " + ApproachText(), 13, ApproachColor(), true);
    }
}
