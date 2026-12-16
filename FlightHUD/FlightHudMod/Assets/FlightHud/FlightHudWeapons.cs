using System;
using System.Collections.Generic;
using System.Reflection;
using Jundroo.SimplePlanes.ModTools.Interfaces.Targeting;
using UnityEngine;

public partial class FlightHud
{
    PropertyInfo pStockCircle, pVantage, pUseVantage, pVantageTransform;
    // SP1은 모드 3을 MultiRole로 넘기지만 ModTools의 enum에는 0~2만 선언되어 있다.
    // ModTools 패키저가 외부 enum의 const 필드를 처리하지 못하므로 readonly로 둔다.
    static readonly TargetingSystemMode MultiRole = (TargetingSystemMode)3;
    struct WeaponEntry
    {
        public string Name, Value;
        public bool Selected, Gun;
    }
    readonly List<WeaponEntry> weaponEntries = new List<WeaponEntry>(12);
    Type gunScriptType;
    FieldInfo burstTimer;
    PropertyInfo gunDamaged;

    // 게임의 선택 상태를 읽기만 한다. 비행 HUD는 기체 교체 중에도 계속 그릴 수 있어야 한다.
    void BuildWeapons(Color color)
    {
        try
        {
            var system = ac.TargetingSystem;
            if (system == null) return;
            var selected = system.SelectedWeaponSystem;
            if (cfg.WeaponPanel) BuildWeaponPanel(system.Mode, system.WeaponSystems, selected, color);
            if (selected == null || !ShowLockCircle(selected.TargetingAngle)) return;
            if (GetStatic(pAnyDialogs) is bool dialog && dialog) return;

            // 기본 원은 일부 1인칭 시점에서만 나온다. UI 숨김 상태에서는 게임도 원을 숨긴다.
            object controller = GetInst(pCamMgrController, GetStatic(pCamMgrInstance));
            if (cockpitView)
            {
                if (!(GetInst(pStockCircle, controller) is bool allowed && allowed)) return;
                if (!(GetStatic(pUiHidden) is bool hidden && hidden)) return;
                BuildStockCircle(selected.TargetingAngle, projCam.fieldOfView, color);
                return;
            }

            // SP1의 사용자 지정 카메라가 자체 기준점을 쓰는 경우도 같은 좌표계를 사용한다.
            Transform frame = cockpitT;
            object vantage = GetInst(pVantage, controller);
            if (Alive(vantage) && GetInst(pUseVantage, vantage) is bool useVantage && useVantage)
            {
                var tracked = GetInst(pVantageTransform, vantage) as Transform;
                if (tracked != null) frame = tracked;
            }
            var marker = system.CurrentTarget;
            Vector3? position = marker != null && !marker.IsDead ? (Vector3?)marker.Position : null;
            BuildProjectedCircle(frame, position, selected.TargetingAngle, color);
        }
        catch (MissingReferenceException) { }
        catch (NullReferenceException) { }
        catch (InvalidOperationException) { }
    }

    // 연사 중 매 발 사이의 짧은 간격은 무시한다. 게임의 재장전 상태만 표시한다.
    string GunStatus(IEnumerable<IWeaponPart> parts)
    {
        if (parts == null) return "--";
        bool reloading = false, unknown = false;
        foreach (var part in parts)
        {
            if (part == null || !part.IsActive) continue;
            object script = part.Weapon;
            if (!Alive(script)) continue;
            if (gunScriptType != script.GetType())
            {
                gunScriptType = script.GetType();
                burstTimer = gunScriptType.GetField("_burstTimer", AnyInst);
                gunDamaged = gunScriptType.GetProperty("IsDamaged", AnyInst);
            }
            if (GetInst(gunDamaged, script) is bool damaged && damaged) continue;
            if (!(burstTimer?.GetValue(script) is float remaining))
            {
                unknown = true;
                continue;
            }
            if (remaining <= 0f) return "READY";
            reloading = true;
        }
        return unknown ? "--" : reloading ? "RELOAD" : "OFF";
    }

    void BuildWeaponPanel(TargetingSystemMode mode, IEnumerable<IWeaponSystem> systems,
        IWeaponSystem selected, Color color)
    {
        weaponEntries.Clear();
        if (systems == null) return;
        string gun = null;
        foreach (var item in systems)
        {
            if (item == null) continue;
            if (item.Mode == TargetingSystemMode.Off && item.WeaponPartName == "Guns")
            {
                gun = GunStatus(item.Weapons);
                continue;
            }
            if (mode == TargetingSystemMode.Off || (item.Mode != mode && item.Mode != MultiRole)) continue;
            int ammo = item.Ammo;
            weaponEntries.Add(new WeaponEntry {
                Name = WeaponLabel(item.WeaponPartName),
                Value = ammo == int.MaxValue ? "INF" : ammo < 0 ? "--" : ammo.ToString(IC),
                Selected = item == selected
            });
        }
        if (gun != null) weaponEntries.Insert(0, new WeaponEntry { Name = "GUN", Value = gun, Gun = true });
        Stock.Counts(out long flares, out long chaff);
        AppendCounts(flares, chaff);
        if (weaponEntries.Count == 0) return;

        // 전파고도 행까지 항상 비워 둔다. 목록 길이와 표시 내용은 배치에 관여하지 않는다.
        float top = ColumnY + 184f * S;
        float step = 31f * S;
        float limit = H - 40f * S;
        if (top + 2f * step > limit)
        {
            // 칼럼을 너무 낮게 둔 경우에도 GUN부터 아래로 쌓도록 ALT 위에 고정한다.
            limit = ColumnY - 50f * S;
            top = Mathf.Max(40f * S, limit - 5f * step);
        }
        int rows = Mathf.Max(1, 1 + Mathf.FloorToInt((limit - top) / step));
        for (int i = 0; i < weaponEntries.Count; i++)
        {
            float offset = (i / rows) * (AltBoxWidth + 28f * S);
            WeaponRow(offset, top + (i % rows) * step, weaponEntries[i], color);
        }
    }

    void AppendCounts(long flares, long chaff)
    {
        if (flares >= 0) weaponEntries.Add(new WeaponEntry { Name = "FLR", Value = flares.ToString(IC) });
        if (chaff >= 0) weaponEntries.Add(new WeaponEntry { Name = "CHAFF", Value = chaff.ToString(IC) });
    }

    static string WeaponLabel(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "WPN";
        name = name.Trim().Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
        if (name.Length <= 16) return name;
        int end = char.IsHighSurrogate(name[12]) ? 12 : 13;
        return name.Substring(0, end) + "...";
    }

    void WeaponRow(float offset, float y, WeaponEntry item, Color color)
    {
        float left = RightColumnX - offset, right = RightValueX - offset;
        if (item.Gun) right += 12f * S;
        if (item.Selected) Box(right - 46f * S, y - 13f * S, right + 8f * S, y + 13f * S, 1.6f * S, color);
        int size = Mathf.Max(8, Mathf.RoundToInt(17f * S));
        Label(G(left, y), item.Name, size, TextAnchor.MiddleLeft, color, false, (item.Gun ? 40f : 58f) * S);
        Label(G(right, y), item.Value, size, TextAnchor.MiddleRight, color, false, (item.Gun ? 64f : 40f) * S);
    }

    bool ShowLockCircle(float angle)
    {
        return cfg.LockCircle && angle > 0f && angle <= 180f &&
            (!cfg.HideWideCircles || angle < cfg.CircleCutoff);
    }

    // 1인칭에서만 게임 UI를 숨기기 전과 같은 크기를 유지한다.
    void BuildStockCircle(float angle, float fov, Color color)
    {
        if (!(fov > 0f)) return;
        float radius = angle / fov * W * 0.5f;
        Vector2 center = new Vector2(W, H) * 0.5f;
        if (!(radius >= 1f && radius <= center.magnitude)) return;
        color.a *= 0.8f;
        Circle(center, radius, Mathf.Max(1f, 1.6f * S), color, false, false, large: true);
    }

    void BuildProjectedCircle(Transform frame, Vector3? marker, float angle, Color color)
    {
        if (frame == null || projCam == null || !(angle > 0f && angle < 180f)) return;

        // 선택 마커가 있으면 같은 거리에서 시차를 맞춘다. 없으면 무한원 방향으로 그린다.
        Vector3 offset = Vector3.zero;
        if (marker.HasValue)
        {
            float distance = frame.InverseTransformPoint(marker.Value).magnitude;
            if (distance > 0.001f && !float.IsInfinity(distance))
                offset = (frame.position - projCam.transform.position) / distance;
        }

        // 카메라 기준 상대 벡터로 투영해 floating origin 이동에 따른 오차를 피한다.
        Matrix4x4 vp = projCam.projectionMatrix * projCam.worldToCameraMatrix;
        Matrix4x4 basis = frame.localToWorldMatrix;
        float radians = angle * Mathf.Deg2Rad;
        float radius = Mathf.Sin(radians);
        Vector3 c = ClipXYW(vp, offset + basis.MultiplyVector(Vector3.forward) * Mathf.Cos(radians));
        Vector3 x = ClipXYW(vp, basis.MultiplyVector(Vector3.right) * radius);
        Vector3 y = ClipXYW(vp, basis.MultiplyVector(Vector3.up) * radius);
        // 장면 전환 중 유효하지 않은 투영값으로 곡선을 재귀 분할하지 않는다.
        if (!(c.sqrMagnitude + x.sqrMagnitude + y.sqrMagnitude < float.PositiveInfinity)) return;
        color.a *= 0.8f;
        var arc = new ScreenArc { Hud = this, View = projCam.pixelRect, Color = color, Width = Mathf.Max(1f, 1.6f * S) };
        arc.Quarter(c, x, y);
        arc.Quarter(c, y, -x);
        arc.Quarter(c, -x, -y);
        arc.Quarter(c, -y, x);
    }

    static Vector3 ClipXYW(Matrix4x4 vp, Vector3 v)
    {
        Vector4 p = vp * new Vector4(v.x, v.y, v.z, 0f);
        return new Vector3(p.x, p.y, p.w);
    }

    // 원의 사분면을 동차 좌표의 유리 2차 베지어로 표현한다. 화면 뒤의 점은 원근 나눗셈 전에
    // 잘라야 기수가 시야 밖에 있어도 보이는 호만 남고 화면을 가로지르는 선이 생기지 않는다.
    struct ScreenArc
    {
        public FlightHud Hud;
        public Rect View;
        public Color Color;
        public float Width;

        public void Quarter(Vector3 center, Vector3 u, Vector3 v)
        {
            Draw(center + u, (center + u + v) * 0.70710678f, center + v, 0);
        }

        Vector2 Pixel(Vector3 p)
        {
            return new Vector2(View.x + View.width * 0.5f * (1f + p.x / p.z),
                View.y + View.height * 0.5f * (1f + p.y / p.z));
        }

        static int Outside(Vector3 p)
        {
            return (p.x < -p.z ? 1 : 0) | (p.x > p.z ? 2 : 0) |
                   (p.y < -p.z ? 4 : 0) | (p.y > p.z ? 8 : 0) | (p.z <= 0.000001f ? 16 : 0);
        }

        void Draw(Vector3 a, Vector3 b, Vector3 c, int depth)
        {
            int ma = Outside(a), mb = Outside(b), mc = Outside(c);
            if ((ma & mb & mc) != 0) return;
            if ((ma | mb | mc) == 0)
            {
                Vector2 start = Pixel(a), end = Pixel(c), chord = end - start, control = Pixel(b) - start;
                float t = Mathf.Clamp01(Vector2.Dot(control, chord) / Mathf.Max(1e-10f, chord.sqrMagnitude));
                if ((control - chord * t).sqrMagnitude <= 0.25f || depth >= 16)
                {
                    if (chord.sqrMagnitude > 0.0001f) Hud.Line(start, end, Width, Color, false);
                    return;
                }
            }
            if (depth >= 16) return;
            Vector3 ab = (a + b) * 0.5f, bc = (b + c) * 0.5f, mid = (ab + bc) * 0.5f;
            Draw(a, ab, mid, depth + 1);
            Draw(mid, bc, c, depth + 1);
        }
    }
}
