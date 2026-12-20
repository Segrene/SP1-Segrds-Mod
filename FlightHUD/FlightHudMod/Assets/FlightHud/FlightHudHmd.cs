// FlightHudHmd.cs - VR 헤드셋 표시 (HMD 모드). v1.23
//
// VR 에서는 게임 CameraManagerScript.MainCamera 가 꺼진 평면 카메라라 HUD 를 찾지 못하고, OnGUI 글자와 GL 픽셀 그리기는 헤드셋에 보이지 않는다.
// HMD 모드는 HUD 계산(BuildHud)을 그대로 쓰되
//   1. 투영을 머리 위치의 가상 카메라(hmdProj)로 한다. 렌더하지 않는 Camera 이고, 픽셀 크기는 만들지 않은 RenderTexture(hmdSurface)로 정한다.
//   2. 그 가상 화면 픽셀 좌표로 모은 선, 글자, 미니맵을 머리 앞 거리 d 의 평면 위 점으로 옮겨 메시 하나(HmdMesh)에 모은다.
//      월드 경로와 웨이포인트 글자는 각 정점의 실제 깊이를 복원한다. 미니맵 경로는 HUD 평면에 남긴다.
//      가상 카메라와 같은 자세로 놓으므로 픽셀 하나의 방향이 투영 전 방향과 같다. 그래서 원거리 요소(지평선, 래더, FPM, 경로)는 세계에 붙어 보이고,
//      칼럼과 방위 테이프처럼 화면 고정 요소는 머리를 따라온다 (평면 화면에서 하던 것과 같은 원리).
//   3. 그 XR 카메라의 OnPreCull 에서 만들고 Graphics.DrawMesh(카메라 지정)로 낸다. XR 머리 자세가 정해진 뒤라 머리를 돌려도 늦게 따라오지 않는다.
// 셰이더는 UI/Default (단일 패스 인스턴싱 지원) + ZTest Always. 반투명 큐(3000)에서 거리 순으로 그리므로 조종석 위에는 보이고,
// 더 가까운 반투명 UI (기본 니보드, 모드 태블릿)는 HUD 를 덮는다. 텍스처가 바뀔 때마다 서브메시를 나누고, 뒤 서브메시일수록 조금 가깝게(배율) 놓아 순서를 지킨다.
// 평면 경로(GL)는 그대로다. 미니맵, 날씨 레이더, 글리치, 경로 글자 같은 공용 그리기 함수는 P* 래퍼로 GL 또는 이 메시에 낸다.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using SgModUi;

public partial class FlightHud
{
    // ---------------- 그리기 출력 래퍼 ----------------
    // 평면: GL 즉시 모드 (픽셀 행렬). HMD: 같은 호출을 가상 화면 픽셀 좌표로 받아 hmdMesh 에 모은다.

    bool hmdPaint;
    readonly HmdMesh hmdMesh = new HmdMesh();

    static readonly int MainTexId = Shader.PropertyToID("_MainTex");

    bool PSetPass(Material m)
    {
        if (!hmdPaint) return m.SetPass(0);
        // 선 재질(Hidden/Internal-Colored)에는 _MainTex 가 없다. mainTexture 를 읽으면 플레이어가 매번 경고를 남긴다.
        hmdMesh.Use(m.HasProperty(MainTexId) ? m.mainTexture : null, false);
        return true;
    }

    void PBegin() { if (hmdPaint) hmdMesh.BeginQuads(); else GL.Begin(GL.QUADS); }
    void PEnd() { if (!hmdPaint) GL.End(); }
    void PColor(Color c) { if (hmdPaint) hmdMesh.SetColor(c); else GL.Color(c); }
    void PTex(float u, float v) { if (hmdPaint) hmdMesh.SetUv(u, v); else GL.TexCoord2(u, v); }
    void PVertex(float x, float y) { if (hmdPaint) hmdMesh.AddVertex(x, y); else GL.Vertex3(x, y, 0f); }

    void PPushPixel()
    {
        if (hmdPaint) return;
        GL.PushMatrix();
        GL.LoadPixelMatrix(0f, W, 0f, H);
    }

    void PPop() { if (!hmdPaint) GL.PopMatrix(); }

    // ---------------- HMD 가상 화면 ----------------

    const int HmdPixelsHigh = 1800;      // 가상 화면 높이 (시야 70 도에서 1 픽셀 = 약 0.04 도, Quest 3 한 픽셀 정도)
    const float HmdAspect = 1.4f;        // 가상 화면 가로 / 세로
    const float HmdUnitDeg = 0.06f;      // 크기 100 % 일 때 HUD 1 단위(1080p 화면 1 픽셀)의 각크기

    bool hmdView;                        // VR 헤드셋 사용 중 (VR 프로필)
    Camera hmdProj;                      // 투영 전용 가상 카메라 (렌더하지 않음)
    RenderTexture hmdSurface;            // hmdProj 의 픽셀 크기만 정한다 (Create 하지 않음)
    int hmdDrawnFrame = -1;
    Camera hmdLastTarget;
    float hmdDepth;                      // 이번 프레임 HUD 평면 거리 (m)
    float hmdLoggedDepth = -1f;
    string hmdInfo = "not drawn yet";

    // 카메라 클립 평면에 잘리지 않는 HUD 셰이더 (FlightHudHmd.shader). 모드 프리팹의 꺼진 MeshRenderer 가 들고 온다.
    const string HmdShaderName = "Hidden/FlightHUD/HmdOverlay";
    Shader hmdShader;
    bool hmdShaderLooked;

    Shader HmdOverlayShader()
    {
        if (!hmdShaderLooked)
        {
            hmdShaderLooked = true;
            var carrier = GetComponent<MeshRenderer>();
            Shader s = carrier != null && carrier.sharedMaterial != null ? carrier.sharedMaterial.shader : null;
            if (s == null || !s.isSupported || s.name != HmdShaderName) s = Shader.Find(HmdShaderName);
            hmdShader = s != null && s.isSupported ? s : null;
            Debug.Log("[FlightHUD] HMD overlay shader: " + (hmdShader != null ? "ok" : "not found, UI/Default inside the camera range"));
        }
        return hmdShader;
    }

    static Settings NewHmdSettings()
    {
        return new Settings
        {
            DrawBehind = false, AvoidGameUi = false, FadeEdges = true, KeepMarkers = false,
            ColSpread = 0.24f, ColY = 0.5f, TapeY = 0.26f
        };
    }

    // 그릴 XR 카메라: 나중에 그리는 가까운 카메라(PlaneCamera)가 있으면 그것.
    Camera HmdTargetCamera()
    {
        Camera c = mainCam != null && mainCam.isActiveAndEnabled ? mainCam : null;
        if (planeCam != null && planeCam.isActiveAndEnabled && (c == null || planeCam.depth >= c.depth)) c = planeCam;
        return c;
    }

    void EnsureHmdProjection(Transform head, float fov)
    {
        if (hmdProj == null)
        {
            var go = new GameObject("FlightHUD HMD projection") { hideFlags = HideFlags.HideAndDontSave };
            hmdProj = go.AddComponent<Camera>();
            hmdProj.enabled = false;
            hmdProj.stereoTargetEye = StereoTargetEyeMask.None;
            hmdProj.nearClipPlane = 0.05f;
            hmdProj.farClipPlane = FarDist * 4f;
        }
        int h = HmdPixelsHigh, w = Mathf.RoundToInt(h * HmdAspect);
        if (hmdSurface == null || hmdSurface.width != w || hmdSurface.height != h)
        {
            if (hmdSurface != null) DestroyNow(hmdSurface);
            hmdSurface = new RenderTexture(w, h, 0) { name = "FlightHUD HMD surface", hideFlags = HideFlags.HideAndDontSave };
        }
        if (hmdProj.targetTexture != hmdSurface) hmdProj.targetTexture = hmdSurface;
        hmdProj.fieldOfView = Mathf.Clamp(fov, 30f, 110f);
        hmdProj.aspect = (float)w / h;
        hmdProj.transform.SetPositionAndRotation(head.position, head.rotation);
    }

    // HUD 1 단위의 픽셀 수. 시야를 바꿔도 글자와 기호의 각크기는 그대로다.
    float HmdScale(float fov) { return Mathf.Max(0.3f, cfg.HudScale * HmdUnitDeg * H / Mathf.Clamp(fov, 30f, 110f)); }

    // XR 카메라의 OnPreCull 에서 부른다.
    void HmdFrame(Camera target)
    {
        if (hmdDrawnFrame == Time.frameCount) return;
        hmdDrawnFrame = Time.frameCount;
        builtFrame = Time.frameCount;
        ClearFrame();
        hmdMesh.Clear();
        if (!HudVisible()) return;
        try
        {
            hmdDepth = HmdPlaneDistance(target);
            EnsureHmdProjection(target.transform, cfg.HmdFov);
            BuildHud();
            VrMapPointer(target.transform);
            PaintHmd(hmdDepth);
            // 글자를 넣는 도중 글꼴 아틀라스가 다시 만들어지면 앞서 넣은 글자 UV 가 틀린다. 이제 모든 글자가 아틀라스에 있으니 한 번 더 그린다.
            if (hmdFontRebuilt) PaintHmd(hmdDepth);
            int layer = HmdLayer(target);
            hmdMesh.Submit(Matrix4x4.TRS(target.transform.position, target.transform.rotation, Vector3.one), target, layer);
            if (target != hmdLastTarget || !Mathf.Approximately(hmdDepth, hmdLoggedDepth))
            {
                hmdLastTarget = target;
                hmdLoggedDepth = hmdDepth;
                hmdInfo = string.Format(IC, "camera {0} (depth {1}, clip {2:0.###}-{3:0.###} m, stereo {4}), layer {5}, plane {6:0.#} m ({11}), fov {7:0}, surface {8}x{9}, {10}",
                    target.name, target.depth, target.nearClipPlane, target.farClipPlane, target.stereoEnabled, layer, hmdDepth,
                    hmdProj.fieldOfView, hmdSurface.width, hmdSurface.height, QualitySettings.activeColorSpace,
                    hmdMesh.Overlay != null ? "overlay shader" : "UI/Default");
                Debug.Log("[FlightHUD] HMD view: " + hmdInfo);
            }
        }
        catch (Exception e)
        {
            Show("HMD draw error " + e.GetType().Name + ": " + e.Message);
            ClearFrame();
            hmdMesh.Clear();
        }
    }

    // 게임은 지상 근처에서 조종석 카메라(PlaneCamera)의 먼 평면을 0.4 m 까지 줄인다. 전용 셰이더는 클립 평면에 잘리지 않으니
    // HUD 를 설정 거리에 그대로 둔다 (두 눈이 그 거리에 초점을 맞춘다). 셰이더가 없으면 카메라 범위 안으로 당긴다.
    float HmdPlaneDistance(Camera target)
    {
        hmdMesh.Overlay = HmdOverlayShader();
        float nearest = target.nearClipPlane * 1.5f + 0.05f;
        return hmdMesh.Overlay != null ? Mathf.Max(cfg.HmdDistance, nearest)
            : Mathf.Clamp(cfg.HmdDistance, nearest, target.farClipPlane * 0.9f);
    }

    // 평면 HudGUI / RenderRoute 와 같은 순서: 원거리 선, 미니맵 바탕, 앞 선, 글자, 경로 선, 경로 글자.
    void PaintHmd(float depth)
    {
        hmdFontRebuilt = false;
        vtxCam = null;
        float tanY = Mathf.Tan(hmdProj.fieldOfView * 0.5f * Mathf.Deg2Rad);
        hmdMesh.Begin(W, H, tanY * hmdProj.aspect * depth, tanY * depth, depth, QualitySettings.activeColorSpace == ColorSpace.Linear);
        hmdPaint = true;
        try
        {
            DrawSegsPixel(farSegs);
            if (mapVisible) DrawMapBackground();
            DrawSegsPixel(topSegs);
            EmitLabels(lbls, LabelsAll);
            if (routeVisible && routeSegs.Count > 0)
            {
                // 경로 색은 평면에서도 마지막 백 버퍼용으로 이미 선형이다 (OverlayInk).
                hmdMesh.LinearInput = true;
                DrawSegsPixel(routeSegs);
                EmitRouteLabelsHmd();
            }
        }
        finally
        {
            hmdPaint = false;
            hmdMesh.LinearInput = false;
        }
    }

    static int HmdLayer(Camera c)
    {
        int mask = c.cullingMask;
        int ws = LayerMask.NameToLayer("WorldSpaceUI");
        if (ws >= 0 && (mask & (1 << ws)) != 0) return ws;
        if ((mask & 1) != 0) return 0;
        for (int i = 0; i < 32; i++)
            if ((mask & (1 << i)) != 0) return i;
        return 0;
    }

    void DisposeHmd()
    {
        DisposeText();
        if (fontHooked) { Font.textureRebuilt -= OnFontRebuilt; fontHooked = false; }
        hmdMesh.Dispose();
        if (hmdProj != null) DestroyNow(hmdProj.gameObject);
        if (hmdSurface != null) DestroyNow(hmdSurface);
        hmdProj = null;
        hmdSurface = null;
        hmdLastTarget = null;
        hmdLoggedDepth = -1f;
    }

    static void DestroyNow(UnityEngine.Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o);
        else DestroyImmediate(o);
    }

    internal string HmdDescribe()
    {
        return "HMD: " + (hmdView ? "on" : "off") + ", " + hmdInfo + ", last mesh " + hmdMesh.VertexCount + " vertices in " + hmdMesh.BatchCount + " batches";
    }

    // 메뉴 Advanced → Dump VR info. flighthud.cfg 옆에 쓴다.
    void DumpHmdInfo()
    {
        try
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine("FlightHUD " + Version + " VR dump, " + DateTime.UtcNow.ToString("o", IC));
            sb.AppendLine(HmdDescribe());
            sb.AppendLine("XR eye texture: " + UnityEngine.XR.XRSettings.eyeTextureWidth + "x" +
                UnityEngine.XR.XRSettings.eyeTextureHeight + ", MSAA: " + QualitySettings.antiAliasing);
            Camera main = GameUi.ActiveMainCamera, near = GameUi.ActivePlaneCamera;
            sb.AppendLine("XR main camera: " + CamInfo(main));
            sb.AppendLine("XR plane camera: " + CamInfo(near));
            Camera target = HmdTargetCamera();
            sb.AppendLine("Drawing into: " + (target != null ? target.name : "none") + ", in flight " + InFlight() + ", HUD visible " + HudVisible());
            sb.AppendLine(string.Format(IC, "Profile: size {0:0.00}, area {1:0} deg, distance {2:0} m, columns {3:0.00}, column height {4:0.00}, tape {5:0.000}",
                hmd.HudScale, hmd.HmdFov, hmd.HmdDistance, hmd.ColSpread, hmd.ColY, hmd.TapeY));
            sb.AppendLine(VrMapDescribe());
            sb.AppendLine(VrTabletShared.Describe());
            string path = Path.Combine(Path.GetDirectoryName(cfgPath) ?? "", "flighthud_vr_dump.txt");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Debug.Log("[FlightHUD] " + sb);
            Show("VR info saved: flighthud_vr_dump.txt");
        }
        catch (Exception e) { Show("VR dump failed: " + e.Message); }
    }

    static string CamInfo(Camera c)
    {
        if (c == null) return "none";
        return string.Format(IC, "{0} (enabled {1}, depth {2}, clip {3:0.###}-{4:0} m, stereo {5}, eye {6}, mask 0x{7:X8})",
            c.name, c.isActiveAndEnabled, c.depth, c.nearClipPlane, c.farClipPlane, c.stereoEnabled, c.stereoTargetEye, c.cullingMask);
    }

    // ---------------- VR 미니맵 조작 ----------------
    // 평면에서는 미니맵 아래 범위 막대를 마우스로 누른다. VR 의 게임 레이저(uGUI)는 20 m 앞 HUD 평면까지 닿지 않는다
    // (조종석 카메라 범위 밖이라 레이저와 점이 잘린다). 그래서 손 포인터의 광선을 HUD 평면과 직접 교차해 미니맵 위에 커서를 그리고,
    // 게임의 UI 클릭 버튼(트리거)으로 범위 칸을 누른다. 조종간·스로틀을 잡은 손은 쓰지 않는다 (트리거가 무장 발사와 겹친다).
    // 게임 레이저가 태블릿이나 니보드를 가리키는 손도 그쪽에 양보한다.

    internal struct VrPointer
    {
        public int Side;               // 0 왼손, 1 오른손
        public Vector3 Origin, Direction;
        public bool Pressed;           // UI 클릭 버튼
        public bool Busy;              // 조종 장치를 잡고 있다
        public bool OnGameUi;          // 게임 레이저가 다른 UI 위에 있다
        public Component Hand;         // 진동 (없으면 null)
    }

    internal static IList VrPointersForTests;   // 테스트: 상자에 담은 VrPointer 들
    readonly List<VrPointer> vrPointers = new List<VrPointer>(2);
    readonly bool[] vrPressed = new bool[2];
    int vrMapHover = -1, vrMapHandsSeen, vrMapHandsFree, vrMapClicks;
    bool vrMapCursor;

    Type tFlightHand;
    PropertyInfo pHandType, pHandGripping, pPointerRaycast, pActionPhase;
    FieldInfo fHandPointer, fPointerTransform, fPointerClick;
    MethodInfo mHandHaptic, mActionPressed;
    Type actionType;
    bool vrHandsReflected;
    UnityEngine.Object[] vrHands;
    float vrHandsAt;

    void ReflectVrHands()
    {
        if (vrHandsReflected) return;
        vrHandsReflected = true;
        tFlightHand = FindType("Assets.Scripts.XR.FlightHand");
        Type hand = FindType("Assets.Scripts.XR.HandScriptBase");
        Type module = FindType("Assets.Scripts.XR.UI.InputModules.TrackedPointerInputModule");
        if (tFlightHand != null) pHandGripping = tFlightHand.GetProperty("GrippingAnything", AnyInst);
        if (hand != null)
        {
            pHandType = hand.GetProperty("HandType", AnyInst);
            fHandPointer = hand.GetField("_pointerInput", AnyInst);
            mHandHaptic = hand.GetMethod("SendHaptic", AnyInst, null, new[] { typeof(float), typeof(float) }, null);
        }
        if (module != null)
        {
            fPointerTransform = module.GetField("_pointerTransform", AnyInst);
            fPointerClick = module.GetField("_clickInput", AnyInst);
            pPointerRaycast = module.GetProperty("PointerCurrentRaycast", AnyInst);
        }
    }

    List<VrPointer> ReadVrPointers()
    {
        vrPointers.Clear();
        if (VrPointersForTests != null)
        {
            foreach (object o in VrPointersForTests) vrPointers.Add((VrPointer)o);
            return vrPointers;
        }
        ReflectVrHands();
        if (tFlightHand == null || fHandPointer == null) return vrPointers;
        float now = Time.unscaledTime;
        if (vrHands == null || now >= vrHandsAt)
        {
            vrHands = UnityEngine.Object.FindObjectsOfType(tFlightHand);
            vrHandsAt = now + 2f;
        }
        foreach (var o in vrHands)
        {
            var hand = o as Component;
            if (hand == null || !hand.gameObject.activeInHierarchy) continue;
            object type = GetInst(pHandType, hand);
            int side = type != null ? Convert.ToInt32(type, IC) : -1;
            object module = fHandPointer.GetValue(hand);
            var moduleC = module as Component;
            if (side < 0 || side > 1 || moduleC == null) continue;
            var pointer = fPointerTransform != null ? fPointerTransform.GetValue(module) as Transform : null;
            if (pointer == null) pointer = moduleC.transform;
            if (!pointer.gameObject.activeInHierarchy) continue;
            bool busy = GetInst(pHandGripping, hand) is bool gripping && gripping;
            object ray = GetInst(pPointerRaycast, module);
            bool onUi = ray is UnityEngine.EventSystems.RaycastResult && ((UnityEngine.EventSystems.RaycastResult)ray).gameObject != null;
            vrPointers.Add(new VrPointer
            {
                Side = side, Origin = pointer.position, Direction = pointer.forward, Hand = hand, Busy = busy, OnGameUi = onUi,
                Pressed = ActionPressed(fPointerClick != null ? fPointerClick.GetValue(module) : null)
            });
        }
        return vrPointers;
    }

    // InputAction (Input System): IsPressed, 없으면 단계로 본다.
    bool ActionPressed(object action)
    {
        if (action == null) return false;
        Type t = action.GetType();
        if (t != actionType)
        {
            actionType = t;
            mActionPressed = t.GetMethod("IsPressed", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            pActionPhase = t.GetProperty("phase", AnyInst);
        }
        try
        {
            if (mActionPressed != null) return mActionPressed.Invoke(action, null) is bool b && b;
            object phase = pActionPhase != null ? pActionPhase.GetValue(action, null) : null;
            string name = phase != null ? phase.ToString() : "";
            return name == "Started" || name == "Performed";
        }
        catch (Exception) { return false; }
    }

    void VrHaptic(Component hand, float amplitude, float duration)
    {
        if (hand == null || mHandHaptic == null) return;
        try { mHandHaptic.Invoke(hand, new object[] { amplitude, duration }); } catch (Exception) { }
    }

    // 손 광선이 HUD 평면(머리 앞 hmdDepth)을 지나는 가상 화면 픽셀 (GL, 아래쪽 0).
    bool HmdRayPixel(Transform head, Vector3 origin, Vector3 direction, out Vector2 gl)
    {
        gl = Vector2.zero;
        Quaternion inv = Quaternion.Inverse(head.rotation);
        Vector3 o = inv * (origin - head.position), f = inv * direction.normalized;
        if (f.z < 0.05f) return false;
        float t = (hmdDepth - o.z) / f.z;
        if (t <= 0f) return false;
        Vector3 p = o + f * t;
        float sy = Mathf.Tan(hmdProj.fieldOfView * 0.5f * Mathf.Deg2Rad) * hmdDepth, sx = sy * hmdProj.aspect;
        gl = new Vector2((p.x / sx + 1f) * 0.5f * W, (p.y / sy + 1f) * 0.5f * H);
        return true;
    }

    // 커서가 보이는 곳: 미니맵 사각형과 범위 막대 (GUI 좌표, 위쪽 0)
    Rect VrMapArea()
    {
        Rect bar = RangeBar();
        float h = map.Half, m = 12f * map.Scale;
        return Rect.MinMaxRect(Mathf.Min(map.Center.x - h, bar.xMin) - m, H - map.Center.y - h - m,
            Mathf.Max(map.Center.x + h, bar.xMax) + m, bar.yMax + m);
    }

    // BuildHud 다음에 부른다 (이번 프레임의 지도 배치). 칸 강조는 다음 프레임 막대에, 커서는 이번 프레임에 그린다.
    void VrMapPointer(Transform head)
    {
        var pointers = ReadVrPointers();
        bool active = mapVisible && cfg.Minimap && !worldOpen && !(GetStatic(pAnyDialogs) is bool dialog && dialog) && !GameMenuOpen();
        int hover = -1, free = 0;
        Component hoverHand = null;
        Vector2 cursor = Vector2.zero;
        bool haveCursor = false;
        for (int i = 0; i < pointers.Count; i++)
        {
            VrPointer p = pointers[i];
            int side = p.Side == 0 ? 0 : 1;
            bool click = p.Pressed && !vrPressed[side];
            vrPressed[side] = p.Pressed;
            if (p.Busy || p.OnGameUi) continue;
            free++;
            Vector2 gl;
            if (!active || !HmdRayPixel(head, p.Origin, p.Direction, out gl)) continue;
            var gui = new Vector2(gl.x, H - gl.y);
            if (!VrMapArea().Contains(gui)) continue;
            int cell = -1;
            for (int c = 0; c < RangeCellCount; c++)
                if (RangeCell(c).Contains(gui)) { cell = c; break; }
            if (click && cell >= 0 && cell < MapRanges.Length)
            {
                vrMapClicks++;
                VrHaptic(p.Hand, 0.45f, 0.04f);
                if (cfg.MapRange != MapRanges[cell])
                {
                    cfg.MapRange = MapRanges[cell];
                    MarkDirty();
                }
            }
            // 두 손이 다 지도 위면 칸 위에 있는 손을 쓴다.
            if (haveCursor && (hover >= 0 || cell < 0)) continue;
            haveCursor = true;
            cursor = gl;
            hover = cell;
            hoverHand = p.Hand;
        }
        if (hover >= 0 && hover != vrMapHover) VrHaptic(hoverHand, 0.12f, 0.015f);
        vrMapHover = hover;
        vrMapCursor = haveCursor;
        vrMapHandsSeen = pointers.Count;
        vrMapHandsFree = free;
        if (!haveCursor) return;
        float s = map.Scale;
        Circle(cursor, 7f * s, 1.8f * s, Color.white, false, false);
        Dot(cursor, 3.2f * s, Color.white, false);
    }

    internal string VrMapDescribe()
    {
        ReflectVrHands();
        return "VR map pointer: hand script " + (tFlightHand != null ? "found" : "missing") + ", pointer module " +
            (fPointerTransform != null && fPointerClick != null ? "found" : "missing") + ", hands " + vrMapHandsSeen + " (" + vrMapHandsFree +
            " free), cursor " + (vrMapCursor ? "on the map" : "off") + ", cell " + vrMapHover + ", clicks " + vrMapClicks;
    }

    // ---------------- 글자 (1.23 공용 글자 그리기) ----------------
    // OnGUI GUI.Label 대신 내장 글꼴 아틀라스의 글자 사각형을 그린다. 평면 화면(GL 픽셀), 평면 카메라 패스(깊이 검사, 기체 뒤 원거리 글자),
    // VR 메시가 모두 같은 배치와 크기 맞춤을 쓴다. 모든 글자를 먼저 요청해서 사각형을 내는 동안 아틀라스가 바뀌지 않게 한다.
    // 평면 1.22 와 같은 상자(가로 600, 세로 글자 크기 x 1.7), 같은 고정 폭 칸 맞춤과 외곽선(검정 4방향, 불투명도 0.7).

    const int LabelsAll = 0, LabelsNear = 1, LabelsFar = 2;

    Font hudFont;
    bool hmdFontRebuilt, fontHooked;
    TextGenerator hudText;
    struct HudText { public string S; public int Size; }
    readonly List<HudText> hudTexts = new List<HudText>(256);
    Material textTop, textDepth;

    void OnFontRebuilt(Font f) { if (f == hudFont) hmdFontRebuilt = true; }

    Font BuiltinFont()
    {
        if (hudFont != null) return hudFont;
        try { hudFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (Exception) { }
        if (hudFont == null) { try { hudFont = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch (Exception) { } }
        if (hudFont != null && !fontHooked) { Font.textureRebuilt += OnFontRebuilt; fontHooked = true; }
        return hudFont;
    }

    static Vector2 AnchorPivot(TextAnchor a)
    {
        int i = (int)a;   // UpperLeft 0 ... LowerRight 8
        return new Vector2((i % 3) * 0.5f, 1f - (i / 3) * 0.5f);
    }

    static TextGenerationSettings TextSettings(Font font, int size, TextAnchor anchor, Vector2 extents)
    {
        return new TextGenerationSettings
        {
            font = font, fontSize = size, fontStyle = FontStyle.Bold, color = Color.white,
            scaleFactor = 1f, lineSpacing = 1f, richText = false, textAnchor = anchor, alignByGeometry = false,
            pivot = AnchorPivot(anchor), generationExtents = extents,
            horizontalOverflow = HorizontalWrapMode.Overflow, verticalOverflow = VerticalWrapMode.Overflow,
            updateBounds = false, resizeTextForBestFit = false
        };
    }

    // UI/Default (또는 같은 모양의 HMD 셰이더) 재질. 글꼴 아틀라스는 알파만 있어 uGUI Text 처럼 RGB 를 1 로 채운다.
    internal static Material HudTextMaterial(Texture tex, bool font, CompareFunction zTest, string name, Shader shader = null)
    {
        Material canvas = shader == null ? Canvas.GetDefaultCanvasMaterial() : null;
        Shader sh = shader != null ? shader : canvas != null ? canvas.shader : Shader.Find("UI/Default");
        var m = new Material(sh) { name = name, hideFlags = HideFlags.HideAndDontSave };
        m.SetInt("unity_GUIZTestMode", (int)zTest);
        m.SetVector("_TextureSampleAdd", font ? new Vector4(1f, 1f, 1f, 0f) : Vector4.zero);
        m.renderQueue = (int)RenderQueue.Transparent;
        m.mainTexture = tex;
        return m;
    }

    bool LabelSelected(Lbl l, int which)
    {
        if (string.IsNullOrEmpty(l.S)) return false;
        if (which == LabelsNear && l.Far) return false;
        if (which == LabelsFar && !l.Far) return false;
        return !(l.Far && mapVisible && map.Contains(l.P, -l.Size));
    }

    // 평면 화면 층 (FlightHudGui.OnGUI, GUI.depth 10): 1.22 FlushLabels 자리. 원거리 글자를 카메라 패스에서 이미 그렸으면 가까운 글자만.
    void DrawLabelsFlat()
    {
        if (common.ClassicText) { FlushLabels(); return; }
        if (lbls.Count == 0) return;
        vtxCam = null;
        GL.PushMatrix();
        GL.LoadPixelMatrix(0f, W, 0f, H);
        try { EmitLabels(lbls, farLabelsDrawnFrame == Time.frameCount ? LabelsNear : LabelsAll); }
        finally { GL.PopMatrix(); }
    }

    // 평면 카메라 패스 (기체 뒤 그리기): 원거리 글자를 원거리 선과 같은 깊이 D 에서 깊이 검사로 그린다. 기체에 가린 부분만 빠진다.
    void DrawCameraLabels(Camera c, float d)
    {
        BeginCameraSpace(c, d);
        try { EmitLabels(lbls, LabelsFar); }
        finally { EndCameraSpace(); }
    }

    int CountFarLabels()
    {
        int n = 0;
        for (int i = 0; i < lbls.Count; i++) if (lbls[i].Far) n++;
        return n;
    }

    void EmitLabels(List<Lbl> list, int which)
    {
        if (list.Count == 0) return;
        Font font = BuiltinFont();
        if (font == null) return;
        if (hudText == null) hudText = new TextGenerator(64);
        hudTexts.Clear();
        int count = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var l = list[i];
            if (!LabelSelected(l, which))
            {
                hudTexts.Add(new HudText());
                continue;
            }
            string s = l.S;
            int size = Mathf.Max(1, l.Size);
            if (l.MaxWidth > 0f) FitText(font, l, ref s, ref size);
            font.RequestCharactersInTexture(s, size, FontStyle.Bold);
            hudTexts.Add(new HudText { S = s, Size = size });
            count++;
        }
        if (count == 0 || !UseFontPass(font)) return;
        bool toLinear = vtxCam != null && QualitySettings.activeColorSpace == ColorSpace.Linear;
        float o = cfg.Outline ? Mathf.Max(1f, Mathf.Round(1.2f * S)) : 0f;
        PBegin();
        try
        {
            for (int i = 0; i < list.Count; i++)
            {
                var t = hudTexts[i];
                if (t.S == null) continue;
                var l = list[i];
                if (!hudText.Populate(t.S, TextSettings(font, t.Size, l.Anchor, new Vector2(600f, l.Size * 1.7f)))) continue;
                Color c = l.C;
                if (toLinear) { c = c.linear; c.a = l.C.a; }
                EmitGlyphs(hudText.verts, l.P, c, o, 0.7f);
            }
        }
        finally { PEnd(); }
    }

    // 글꼴 패스: VR 은 메시 배치, 평면은 GL 재질 (화면 층은 항상 맨 앞, 카메라 층은 깊이 검사).
    bool UseFontPass(Font font)
    {
        Texture atlas = font.material.mainTexture;
        if (hmdPaint) { hmdMesh.Use(atlas, true); return true; }
        bool depth = vtxCam != null;
        Material m = depth ? textDepth : textTop;
        if (m == null)
        {
            m = HudTextMaterial(atlas, true, depth ? CompareFunction.LessEqual : CompareFunction.Always, depth ? "FlightHUD text (depth)" : "FlightHUD text");
            if (depth) textDepth = m; else textTop = m;
        }
        m.mainTexture = atlas;
        return m.SetPass(0);
    }

    void FitText(Font font, Lbl l, ref string s, ref int size)
    {
        var st = TextSettings(font, size, l.Anchor, new Vector2(600f, l.Size * 1.7f));
        float width = hudText.GetPreferredWidth(s, st);
        if (width <= l.MaxWidth) return;
        int minSize = l.Anchor == TextAnchor.MiddleLeft ? Mathf.CeilToInt(l.Size * 0.8f) : 1;
        size = Mathf.Max(minSize, Mathf.FloorToInt(l.Size * l.MaxWidth / width));
        st.fontSize = size;
        while (size > minSize && hudText.GetPreferredWidth(s, st) > l.MaxWidth) st.fontSize = --size;
        string full = s;
        int end = full.Length;
        while (end > 0 && hudText.GetPreferredWidth(s, st) > l.MaxWidth)
        {
            end--;
            if (end > 0 && char.IsHighSurrogate(full[end - 1])) end--;
            s = full.Substring(0, end) + "...";
        }
    }

    // 평면 DrawRouteLabels 와 같은 배치 (가운데 정렬, 화면 안으로 당김). HMD 는 1인칭이라 기체 가림 검사는 없다.
    void EmitRouteLabelsHmd()
    {
        if (routeLabels.Count == 0) return;
        Font font = BuiltinFont();
        if (font == null) return;
        if (hudText == null) hudText = new TextGenerator(64);
        int size = routeLabels[0].Size;
        font.RequestCharactersInTexture("WP 0123456789.km", size, FontStyle.Bold);
        if (!UseFontPass(font)) return;
        float outline = cfg.Outline ? Mathf.Max(1f, Mathf.Round(1.2f * S)) : 0f;
        var st = TextSettings(font, size, TextAnchor.MiddleCenter, new Vector2(W, H));
        PBegin();
        try
        {
            foreach (var label in routeLabels)
            {
                if (!hudText.Populate(label.S, st)) continue;
                var vertices = hudText.verts;
                float half = 0f;
                for (int i = 0; i < vertices.Count; i++) half = Mathf.Max(half, Mathf.Abs(vertices[i].position.x));
                float pad = Mathf.Min(W * 0.5f, half + outline + 2f);
                var center = new Vector2(Mathf.Clamp(label.P.x, pad, W - pad), Mathf.Clamp(label.P.y, size, H - size));
                hmdMesh.SetRouteDepth(label.InvZ);
                EmitGlyphs(vertices, center, label.C, outline, 0.75f);
            }
        }
        finally { hmdMesh.SetRouteDepth(0f); PEnd(); }
    }

    void EmitGlyphs(IList<UIVertex> verts, Vector2 at, Color c, float outline, float outlineAlpha)
    {
        int n = verts.Count - verts.Count % 4;
        if (n == 0) return;
        if (!hmdPaint && vtxCam == null)
        {
            // 평면 화면: GUI.Label 처럼 글자 시작을 픽셀에 맞춰 흐려지지 않게 한다.
            Vector2 first = at + (Vector2)verts[0].position;
            at += new Vector2(Mathf.Round(first.x) - first.x, Mathf.Round(first.y) - first.y);
        }
        if (outline > 0f)
        {
            PColor(new Color(0f, 0f, 0f, c.a * outlineAlpha));
            GlyphQuads(verts, n, at + new Vector2(-outline, 0f));
            GlyphQuads(verts, n, at + new Vector2(outline, 0f));
            GlyphQuads(verts, n, at + new Vector2(0f, -outline));
            GlyphQuads(verts, n, at + new Vector2(0f, outline));
        }
        PColor(c);
        GlyphQuads(verts, n, at);
    }

    // V: 화면 픽셀 (vtxCam 없음) 또는 카메라 공간 깊이 D 의 월드 점. HMD 는 PVertex 를 거쳐 메시로 간다.
    void GlyphQuads(IList<UIVertex> verts, int n, Vector2 at)
    {
        for (int i = 0; i < n; i++)
        {
            var v = verts[i];
            PTex(v.uv0.x, v.uv0.y);
            V(at.x + v.position.x, at.y + v.position.y);
        }
    }

    void DisposeText()
    {
        if (textTop != null) DestroyNow(textTop);
        if (textDepth != null) DestroyNow(textDepth);
        textTop = textDepth = null;
    }
    // ---------------- 메시 ----------------

    internal sealed class HmdMesh
    {
        struct Batch { public Texture Tex; public bool Font; public int Start, Count; }

        readonly List<Vector3> pos = new List<Vector3>(16384);
        readonly List<Color> col = new List<Color>(16384);
        readonly List<Vector2> uv = new List<Vector2>(16384);
        readonly List<int> idx = new List<int>(24576);
        readonly List<Batch> batches = new List<Batch>(16);
        readonly Dictionary<long, Material> mats = new Dictionary<long, Material>();
        Mesh mesh;
        float w = 1f, h = 1f, sx = 1f, sy = 1f, d = 1f;
        float rayScale = 1f;
        bool linear;
        Color cur = Color.white;
        Vector2 curUv;
        int inQuad;

        // true: 들어오는 색이 이미 선형 값이다 (선형 색 공간에서 바꾸지 않는다).
        public bool LinearInput;

        // 클립 평면에 잘리지 않는 셰이더. null 이면 UI/Default.
        Shader overlay;
        public Shader Overlay
        {
            get { return overlay; }
            set
            {
                if (value == overlay) return;
                overlay = value;
                foreach (var m in mats.Values) DestroyNow(m);
                mats.Clear();
            }
        }

        public int VertexCount { get { return pos.Count; } }
        public int BatchCount { get { return batches.Count; } }
        public float Depth { get { return d; } }
        internal Mesh Mesh { get { return mesh; } }
        internal Vector3 Position(int i) { return pos[i]; }
        internal Color VertexColor(int i) { return col[i]; }
        internal Texture BatchTexture(int i) { return batches[i].Tex; }
        internal bool BatchIsFont(int i) { return batches[i].Font; }
        internal int BatchQuads(int i) { return batches[i].Count / 6; }
        internal Material BatchMaterial(int i) { return Mat(batches[i].Tex, batches[i].Font); }

        public void Begin(float width, float height, float halfWidth, float halfHeight, float depth, bool linearSpace)
        {
            Clear();
            w = Mathf.Max(1f, width);
            h = Mathf.Max(1f, height);
            sx = halfWidth;
            sy = halfHeight;
            d = depth;
            linear = linearSpace;
        }

        public void Clear()
        {
            pos.Clear();
            col.Clear();
            uv.Clear();
            idx.Clear();
            batches.Clear();
            inQuad = 0;
            LinearInput = false;
            rayScale = 1f;
            cur = Color.white;
            curUv = Vector2.zero;
        }

        public void Use(Texture tex, bool font)
        {
            if (tex == null) tex = Texture2D.whiteTexture;
            inQuad = 0;
            int n = batches.Count;
            if (n > 0 && batches[n - 1].Tex == tex && batches[n - 1].Font == font) return;
            var b = new Batch { Tex = tex, Font = font, Start = idx.Count };
            if (n > 0 && batches[n - 1].Count == 0) batches[n - 1] = b;
            else batches.Add(b);
        }

        public void BeginQuads() { inQuad = 0; }

        public void SetColor(Color c)
        {
            if (linear && !LinearInput)
            {
                Color l = c.linear;
                l.a = c.a;
                cur = l;
            }
            else cur = c;
        }

        public void SetUv(float u, float v) { curUv = new Vector2(u, v); }

        // Restore the world point along its head-centred ray before the GPU
        // projects it for each eye. UI/Default still needs the clipped fallback.
        public void SetRouteDepth(float invZ)
        {
            rayScale = invZ > 0f && overlay != null ? 1f / (d * invZ) : 1f;
        }

        // 가상 화면 픽셀 (x 오른쪽, y 위쪽) → 머리 기준 평면 위 점 (+z 앞).
        public void AddVertex(float x, float y)
        {
            if (batches.Count == 0) Use(Texture2D.whiteTexture, false);
            pos.Add(new Vector3((x / w * 2f - 1f) * sx, (y / h * 2f - 1f) * sy, d) * rayScale);
            col.Add(cur);
            uv.Add(curUv);
            if (++inQuad < 4) return;
            inQuad = 0;
            int b = pos.Count - 4;
            idx.Add(b); idx.Add(b + 1); idx.Add(b + 2);
            idx.Add(b); idx.Add(b + 2); idx.Add(b + 3);
            int last = batches.Count - 1;
            var batch = batches[last];
            batch.Count += 6;
            batches[last] = batch;
        }

        public void Submit(Matrix4x4 head, Camera cam, int layer)
        {
            if (pos.Count == 0 || batches.Count == 0 || cam == null) return;
            Upload();
            for (int i = 0; i < batches.Count; i++)
            {
                if (batches[i].Count == 0) continue;
                // 반투명 정렬은 먼 것부터다. 뒤 서브메시를 머리 쪽으로 아주 조금 당겨서 (방향은 그대로) 순서를 지킨다.
                float k = 1f - 0.0004f * i;
                Graphics.DrawMesh(mesh, head * Matrix4x4.Scale(new Vector3(k, k, k)), Mat(batches[i].Tex, batches[i].Font),
                    layer, cam, i, null, false, false, false);
            }
        }

        internal void Upload()
        {
            if (mesh == null)
            {
                mesh = new Mesh { name = "FlightHUD HMD", hideFlags = HideFlags.HideAndDontSave };
                mesh.MarkDynamic();
            }
            mesh.Clear();
            mesh.indexFormat = pos.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(pos);
            mesh.SetColors(col);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = batches.Count;
            for (int i = 0; i < batches.Count; i++)
                mesh.SetIndices(idx, batches[i].Start, batches[i].Count, MeshTopology.Triangles, i, false);
            // 머리에서 평면까지 덮는다: 먼 평면이 HUD 보다 가까운 카메라에서도 절두체 컬링에 걸리지 않는다.
            mesh.bounds = new Bounds(new Vector3(0f, 0f, d * 0.5f), new Vector3(2f * sx + 1f, 2f * sy + 1f, d + 1f));
        }

        Material Mat(Texture tex, bool font)
        {
            long key = ((long)tex.GetInstanceID() << 1) | (font ? 1L : 0L);
            Material m;
            if (!mats.TryGetValue(key, out m) || m == null)
                mats[key] = m = HudTextMaterial(tex, font, CompareFunction.Always, "FlightHUD HMD " + tex.name, overlay);
            m.mainTexture = tex;
            return m;
        }

        public void Dispose()
        {
            foreach (var m in mats.Values) DestroyNow(m);
            mats.Clear();
            if (mesh != null) DestroyNow(mesh);
            mesh = null;
            Clear();
        }
    }
}
