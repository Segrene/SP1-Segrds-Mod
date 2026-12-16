using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

public partial class FlightHud
{
    Component panel;
    Transform compass, pitch;
    Camera panelCamera;
    Component[] panelWidgets;
    PropertyInfo corners, widgetVisible, hasVertices;
    readonly List<Rect> panelRects = new List<Rect>();
    Vector2 ball;
    float ballRadius, panelTop;

    // NGUI의 실제 앵커와 크기를 사용한다. 계기판을 접는 애니메이션도 같은 좌표를 따른다.
    void ClipInstruments()
    {
        panelRects.Clear();
        ballRadius = panelTop = 0f;
        if (!cfg.AvoidGameUi || GetStatic(pUiHidden) is bool hidden && hidden) return;
        try
        {
            FindGui();
            if (guiScript == null) return;
            if (panel == null || panelCamera == null)
            {
                panel = guiScriptType.GetField("_instrumentPanel", AnyInst)?.GetValue(guiScript) as Component;
                if (panel == null) return;
                panelCamera = ((Component)guiScript).GetComponent<Camera>();
                compass = guiScriptType.GetField("_compassSprite", AnyInst)?.GetValue(guiScript) as Transform;
                pitch = guiScriptType.GetField("_pitchRollWidget", AnyInst)?.GetValue(guiScript) as Transform;
                var type = FindType("UIWidget");
                panelWidgets = type == null ? null : panel.GetComponentsInChildren(type, true);
                corners = type?.GetProperty("worldCorners", AnyInst);
                widgetVisible = type?.GetProperty("isVisible", AnyInst);
                hasVertices = type?.GetProperty("hasVertices", AnyInst);
            }
            if (panelCamera == null || !panelCamera.isActiveAndEnabled || !panel.gameObject.activeInHierarchy ||
                panelWidgets == null || compass == null) return;
            ReadInstrumentBounds();
            if (panelTop <= 0f) return;
            CutLines(topSegs);
        }
        catch (MissingReferenceException) { panel = null; }
    }

    // Keep pitch bars and the horizon clear of the HUD's own text, also with stock UI hidden.
    void ClipFixedReadouts()
    {
        float y = H - ColumnY;
        if (cfg.SpeedColumn || cfg.Fuel || cfg.Throttle || cfg.ActivationGroups)
            panelRects.Add(new Rect(LeftColumnX - 164 * S, y - 130 * S, 175 * S, 246 * S));
        if (cfg.AltColumn)
            panelRects.Add(new Rect(RightColumnX - 8 * S, y - 156 * S, AltBoxWidth + 92 * S, 180 * S));
        if (cfg.HeadingTape)
        {
            float half = 0.22f * H * Mathf.Clamp(cfg.HudScale, 0.7f, 1.5f);
            panelRects.Add(new Rect(W * 0.5f - half, H * (1 - cfg.TapeY) - 42 * S, 2 * half, 76 * S));
        }
        foreach (var rect in panelRects) panelTop = Mathf.Max(panelTop, rect.yMax);
        if (ballRadius > 0f) panelTop = Mathf.Max(panelTop, ball.y + ballRadius);
        if (panelTop <= 0f) return;
        CutLines(farSegs);
        for (int n = lbls.Count - 1; n >= 0; --n)
            if (lbls[n].Far && IntersectsPanel(lbls[n].P, lbls[n].Size)) lbls.RemoveAt(n);
    }

    void ReadInstrumentBounds()
    {
        panelRects.Clear();
        ball = panelCamera.WorldToScreenPoint(compass.position);
        ballRadius = panelTop = 0f;
        foreach (var w in panelWidgets)
        {
            if (w == null || !w.gameObject.activeInHierarchy) continue;
            Transform t = w.transform;
            // 피치 배경은 원형 창 뒤에서 움직이므로 그 사각형을 가림 영역으로 쓰지 않는다.
            if (pitch != null && t != pitch && t.IsChildOf(pitch)) continue;
            if (t != pitch && t != compass && (!(GetInst(widgetVisible, w) is bool shown && shown) ||
                !(GetInst(hasVertices, w) is bool filled && filled))) continue;
            var pts = GetInst(corners, w) as Vector3[];
            if (pts == null || pts.Length < 4) continue;
            Vector2 a = panelCamera.WorldToScreenPoint(pts[0]), b = panelCamera.WorldToScreenPoint(pts[1]);
            Vector2 c = panelCamera.WorldToScreenPoint(pts[2]), d = panelCamera.WorldToScreenPoint(pts[3]);
            float x = (c - b).magnitude, y = (b - a).magnitude;
            if (x <= 0f || y <= 0f) continue;
            if (t == pitch || t == compass || (Mathf.Abs(x - y) < x * 0.1f &&
                ((a + c) * 0.5f - ball).sqrMagnitude < x * x * 0.01f))
            {
                ballRadius = Mathf.Max(ballRadius, Mathf.Min(x, y) * 0.5f);
                continue;
            }
            Vector2 lo = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
            Vector2 hi = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
            if (hi.y <= 0f || lo.y >= H || hi.x <= 0f || lo.x >= W) continue;
            panelRects.Add(Rect.MinMaxRect(lo.x, lo.y, hi.x, hi.y));
            panelTop = Mathf.Max(panelTop, hi.y);
        }
        if (ballRadius > 0) panelTop = Mathf.Max(panelTop, ball.y + ballRadius);
    }

    bool IntersectsPanel(Vector2 p, float pad)
    {
        if (ballRadius > 0f && (p - ball).sqrMagnitude <= (ballRadius + pad) * (ballRadius + pad)) return true;
        foreach (var r in panelRects)
            if (p.x >= r.xMin - pad && p.x <= r.xMax + pad && p.y >= r.yMin - pad && p.y <= r.yMax + pad)
                return true;
        return false;
    }

    static bool ClipAxis(float a, float d, float min, float max, ref float enter, ref float exit)
    {
        if (Mathf.Abs(d) < 0.0001f) return a >= min && a <= max;
        float u = (min - a) / d, v = (max - a) / d;
        enter = Mathf.Max(enter, Mathf.Min(u, v));
        exit = Mathf.Min(exit, Mathf.Max(u, v));
        return enter < exit;
    }

    // 선분 양 끝이 모두 바깥이어도 교차 구간을 제거한다. 잘린 위치의 원래 알파를 보존한다.
    void CutLines(List<Seg> lines)
    {
        float outline = cfg.Outline ? Mathf.Max(1f, 1.2f * S) : 0f;
        for (int i = 0; i < lines.Count; i++)
        {
            Seg line = lines[i];
            float pad = line.W * 0.5f + outline;
            if (Mathf.Min(line.A.y, line.B.y) > panelTop + pad) continue;
            for (int j = -1; j < panelRects.Count; j++)
            {
                Vector2 delta = line.B - line.A;
                float enter = 0f, exit = 1f;
                if (j < 0)
                {
                    if (ballRadius <= 0f) continue;
                    Vector2 start = line.A - ball;
                    float r = ballRadius + pad, length = delta.sqrMagnitude;
                    if (length < 0.000001f) continue;
                    float dot = Vector2.Dot(start, delta);
                    float disc = dot * dot - length * (start.sqrMagnitude - r * r);
                    if (disc <= 0f) continue;
                    float root = Mathf.Sqrt(disc);
                    enter = Mathf.Max(0f, (-dot - root) / length);
                    exit = Mathf.Min(1f, (-dot + root) / length);
                    if (enter >= exit) continue;
                }
                else
                {
                    Rect r = panelRects[j];
                    if (!ClipAxis(line.A.x, delta.x, r.xMin - pad, r.xMax + pad, ref enter, ref exit) ||
                        !ClipAxis(line.A.y, delta.y, r.yMin - pad, r.yMax + pad, ref enter, ref exit)) continue;
                }
                if (exit < 0.99999f)
                {
                    Seg tail = line;
                    tail.A += delta * exit;
                    tail.CA = Color.Lerp(line.CA, line.CB, exit);
                    if (enter <= 0.00001f) { lines[i] = line = tail; continue; }
                    lines.Add(tail);
                }
                if (enter <= 0.00001f)
                {
                    lines[i] = lines[lines.Count - 1];
                    lines.RemoveAt(lines.Count - 1);
                    i--;
                    break;
                }
                line.B = line.A + delta * enter;
                line.CB = Color.Lerp(line.CA, line.CB, enter);
                lines[i] = line;
            }
        }
    }
}
