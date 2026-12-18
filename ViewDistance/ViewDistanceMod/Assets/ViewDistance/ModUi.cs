// ModUi.cs - shared internal UI helpers, Kit 1.6.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Jundroo.SimplePlanes.ModTools;
using UnityEngine;

namespace SgModUi
{
    // ------------------------------------------------------------------ 메뉴 부품

    internal static class Ui
    {
        public const string KitVersion = "1.6";
        public const float WindowWidth = 340f;
        public const float ButtonHeight = 26f;
        public const float LabelWidth = 80f;
        public const float ValueWidth = 64f;
        public const float ChoiceLabelWidth = 60f;

        public static readonly Color OnText = new Color(0.55f, 1f, 0.6f);
        public static readonly Color OffText = new Color(0.75f, 0.75f, 0.75f);
        public static readonly Color OffButton = new Color(0.6f, 0.6f, 0.6f);
        public static readonly Color SelectedText = new Color(0.4f, 0.95f, 1f);
        // Kit 1.1: 게임 스킨의 창 배경이 많이 비쳐서 창 안쪽에 어두운 판을 한 겹 더 깐다
        public static readonly Color WindowBack = new Color(0.08f, 0.09f, 0.11f, 0.6f);

        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        static GUIStyle toggleStyle, foldStyle;

        // ---- UI 크기: 0 = 자동 (화면 높이 / 1080 을 0.25 단위로, 최소 1), 아니면 0.5 ~ 4
        public static float AutoScale() { return Mathf.Clamp(Mathf.Round(Screen.height / 1080f * 4f) / 4f, 1f, 4f); }
        public static float Scale(float setting) { return setting > 0f ? Mathf.Clamp(setting, 0.5f, 4f) : AutoScale(); }

        public static Matrix4x4 PushScale(float s)
        {
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            return old;
        }

        // ---- 켜고 끄기: 게임 GUI 스킨의 체크박스는 켜짐/꺼짐이 잘 안 보여서 ■ / □ 글자 버튼으로 그린다. 바뀌면 true.
        public static bool Toggle(ref bool v, string label)
        {
            if (toggleStyle == null) toggleStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
            Color prev = GUI.contentColor;
            GUI.contentColor = v ? OnText : OffText;
            bool pressed = GUILayout.Button((v ? "■  " : "□  ") + label, toggleStyle);
            GUI.contentColor = prev;
            if (!pressed) return false;
            v = !v;
            return true;
        }

        // ---- 여러 개 중 하나: "이름(60) │ [A][B][C]" 버튼형 토글. 바뀌면 true.
        public static bool Choice(string label, ref int index, string[] names)
        {
            bool changed = false;
            GUILayout.BeginHorizontal();
            if (!string.IsNullOrEmpty(label)) GUILayout.Label(label, GUILayout.Width(ChoiceLabelWidth));
            for (int i = 0; i < names.Length; i++)
            {
                bool cur = index == i;
                if (GUILayout.Toggle(cur, names[i], "Button") && !cur) { index = i; changed = true; }
            }
            GUILayout.EndHorizontal();
            return changed;
        }

        // 값 목록 중 하나 (예: 0.01 / 0.1 / 1 m). format 은 ToString 형식, suffix 는 단위.
        public static bool Choice(string label, ref float value, float[] options, string format, string suffix)
        {
            bool changed = false;
            GUILayout.BeginHorizontal();
            if (!string.IsNullOrEmpty(label)) GUILayout.Label(label, GUILayout.Width(ChoiceLabelWidth));
            foreach (var o in options)
            {
                bool cur = Mathf.Approximately(value, o);
                if (GUILayout.Toggle(cur, o.ToString(format, IC) + suffix, "Button") && !cur) { value = o; changed = true; }
            }
            GUILayout.EndHorizontal();
            return changed;
        }

        // ---- 슬라이더 한 줄: "이름(80) │ 슬라이더 │ 값(64)". 슬라이더 값을 그대로 돌려준다 (로그 슬라이더 등은 호출하는 쪽이 변환).
        public static float SliderRow(string label, float value, float min, float max, string shown)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(LabelWidth));
            float v = GUILayout.HorizontalSlider(Mathf.Clamp(value, min, max), min, max, GUILayout.ExpandWidth(true));
            GUILayout.Label(shown, GUILayout.Width(ValueWidth));
            GUILayout.EndHorizontal();
            return v;
        }

        // 범위 값 (step 단위로 맞춤). 바뀌면 true.
        public static bool Range(string label, ref float value, float min, float max, float step, string shown)
        {
            float cur = Mathf.Clamp(value, min, max);
            float v = SliderRow(label, cur, min, max, shown);
            if (Mathf.Approximately(v, cur)) return false;
            float n = Mathf.Clamp(step > 0f ? Mathf.Round(v / step) * step : v, min, max);
            if (Mathf.Approximately(n, value)) return false;
            value = n;
            return true;
        }

        // ---- 접는 구역 머리글 "[+] 이름" / "[-] 이름". 펼쳐져 있으면 true.
        public static bool Fold(ref bool open, string title)
        {
            if (foldStyle == null) foldStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            GUILayout.Space(4);
            if (GUILayout.Button((open ? "[-] " : "[+] ") + title, foldStyle)) open = !open;
            return open;
        }

        // ---- 직접 입력: "이름 │ 입력칸 │ [Set]". Enter 또는 Set 이면 true. 입력 중에는 게임 키보드를 잠시 끈다.
        public static bool TextEntry(string controlName, string label, ref string text, float labelWidth)
        {
            bool focused = GUI.GetNameOfFocusedControl() == controlName;
            if (focused) GameKeyboard.MarkTyping();
            Event e = Event.current;
            bool enter = focused && e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            GUILayout.BeginHorizontal();
            if (!string.IsNullOrEmpty(label)) GUILayout.Label(label, GUILayout.Width(labelWidth));
            GUI.SetNextControlName(controlName);
            text = GUILayout.TextField(text ?? "", 32, GUILayout.ExpandWidth(true));
            bool set = GUILayout.Button("Set", GUILayout.Width(48));
            GUILayout.EndHorizontal();
            if (enter) e.Use();
            if (enter || set) { GUI.FocusControl(null); return true; }
            return false;
        }

        public static bool IsFocused(string controlName) { return GUI.GetNameOfFocusedControl() == controlName; }

        // ---- UI 크기 줄: "UI size 1.25x (auto) [-][+][Auto]". 바뀌면 true.
        public static bool ScaleRow(ref float uiScale)
        {
            bool ch = false;
            float cur = Scale(uiScale);
            GUILayout.BeginHorizontal();
            GUILayout.Label("UI size " + cur.ToString("0.##", IC) + "x" + (uiScale > 0f ? "" : " (auto)"));
            if (GUILayout.Button("-", GUILayout.Width(30))) { uiScale = Mathf.Max(0.5f, cur - 0.25f); ch = true; }
            if (GUILayout.Button("+", GUILayout.Width(30))) { uiScale = Mathf.Min(4f, cur + 0.25f); ch = true; }
            if (GUILayout.Button("Auto", GUILayout.Width(50))) { uiScale = 0f; ch = true; }
            GUILayout.EndHorizontal();
            return ch;
        }

        // ---- 아래 고정 버튼 줄: Defaults · Reload cfg · Close (Close 는 항상 오른쪽 끝)
        public const int FooterNone = 0, FooterDefaults = 1, FooterReload = 2, FooterClose = 3;

        public static int Footer(bool defaults, bool reload)
        {
            int r = FooterNone;
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (defaults && GUILayout.Button("Defaults")) r = FooterDefaults;
            if (reload && GUILayout.Button("Reload cfg")) r = FooterReload;
            if (GUILayout.Button("Close")) r = FooterClose;
            GUILayout.EndHorizontal();
            return r;
        }

        // ---- 색: 견본 줄 + Red/Green/Blue(0-255) + Opacity + "r, g, b" / #RRGGBB 입력. 바뀌면 true.
        static readonly Dictionary<string, string> rgbTexts = new Dictionary<string, string>();

        public static bool ColorEditor(string id, ref Color c, Color[] swatches, float minAlpha, Action<string> onError)
        {
            bool ch = false;
            GUILayout.BeginHorizontal();
            foreach (var sw in swatches)
            {
                Color prev = GUI.backgroundColor;
                GUI.backgroundColor = sw;
                if (GUILayout.Button("", GUILayout.Width(34), GUILayout.Height(20)))
                {
                    c = new Color(sw.r, sw.g, sw.b, c.a);
                    ch = true;
                    GUI.FocusControl(null);
                }
                GUI.backgroundColor = prev;
            }
            GUILayout.EndHorizontal();

            float r = Mathf.Round(c.r * 255f), g = Mathf.Round(c.g * 255f), b = Mathf.Round(c.b * 255f), a = c.a;
            bool cr = Range("Red", ref r, 0f, 255f, 1f, r.ToString("0", IC));
            bool cg = Range("Green", ref g, 0f, 255f, 1f, g.ToString("0", IC));
            bool cb = Range("Blue", ref b, 0f, 255f, 1f, b.ToString("0", IC));
            bool ca = Range("Opacity", ref a, minAlpha, 1f, 0.05f, (a * 100f).ToString("0", IC) + "%");
            if (cr || cg || cb || ca) { c = new Color(r / 255f, g / 255f, b / 255f, a); ch = true; }

            string field = "SgModUiRgb_" + id;
            string text;
            if (!IsFocused(field) || !rgbTexts.TryGetValue(id, out text)) text = FormatRgb(c);
            if (TextEntry(field, "RGB", ref text, 40f))
            {
                Color parsed;
                if (ParseRgb(text, out parsed)) { parsed.a = c.a; c = parsed; ch = true; }
                else if (onError != null) onError("RGB: use \"r, g, b\" (0-255) or #RRGGBB");
                text = FormatRgb(c);
            }
            rgbTexts[id] = text;
            return ch;
        }

        public static string FormatRgb(Color c)
        {
            return string.Format(IC, "{0}, {1}, {2}", Mathf.RoundToInt(c.r * 255f), Mathf.RoundToInt(c.g * 255f), Mathf.RoundToInt(c.b * 255f));
        }

        // "r, g, b" (0-255) 또는 "#RRGGBB" / "RRGGBB"
        public static bool ParseRgb(string text, out Color c)
        {
            c = Color.white;
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            if (t.IndexOf(',') < 0 && t.IndexOf(' ') < 0)
            {
                if (!t.StartsWith("#")) t = "#" + t;
                return t.Length == 7 && ColorUtility.TryParseHtmlString(t, out c);
            }
            var parts = t.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return false;
            float[] v = new float[3];
            for (int i = 0; i < 3; i++)
            {
                float f;
                if (!float.TryParse(parts[i], NumberStyles.Float, IC, out f)) return false;
                v[i] = Mathf.Clamp(f, 0f, 255f) / 255f;
            }
            c = new Color(v[0], v[1], v[2], 1f);
            return true;
        }
    }

    // ------------------------------------------------------------------ 설정 창 틀

    internal class ModWindow
    {
        public readonly int Id;
        public string Title;
        public float Width = Ui.WindowWidth;
        public Rect Rect;
        public bool Open;
        bool placed;
        bool reopenWithButton;        // Kit 1.6: Insert 로 버튼과 함께 숨긴 창 (다시 보이게 하면 연다)
        GUI.WindowFunction content;
        readonly GUI.WindowFunction backed;

        // Kit 1.5 본문 스크롤 (BeginBody/EndBody 를 부르는 창만). 지난 Repaint 에서 잰 값으로 다음 Layout 의 모양을 정한다.
        Vector2 bodyScroll;
        float bodyContent = -1f;      // 본문 내용 높이
        float bodyTop = -1f;          // 창 위쪽 끝에서 본문 시작까지 (제목 줄 + 맨 위 고정 줄)
        float bodyLimit;              // 이번 프레임 본문 최대 높이
        bool bodyScrolls;             // 이번 프레임에 스크롤로 감쌌는지 (Layout 에서 정하고 같은 프레임 동안 유지)
        bool bodyUsed;

        public ModWindow(int id, string title)
        {
            Id = id;
            Title = title;
            Rect = new Rect(0f, 0f, Width, 10f);
            backed = DrawBacked;
        }

        // 창 내용 아래에 어두운 판 (Repaint 때만, 레이아웃에는 영향 없음). 크기는 지난 프레임의 창 크기.
        void DrawBacked(int id)
        {
            if (Event.current.type == EventType.Repaint && Rect.width > 8f && Rect.height > 8f)
            {
                Color prev = GUI.color;
                GUI.color = Ui.WindowBack;
                GUI.DrawTexture(new Rect(3f, 3f, Rect.width - 6f, Rect.height - 6f), Texture2D.whiteTexture);
                GUI.color = prev;
            }
            if (content != null) content(id);
        }

        public void Toggle() { if (Open) Close(); else { Open = true; reopenWithButton = false; } }

        public void Close()
        {
            Open = false;
            reopenWithButton = false;
            GUIUtility.keyboardControl = 0;   // 입력칸 포커스가 남아 단축키가 막히지 않게
        }

        // Kit 1.6: 화면 버튼을 Insert(key_button)로 숨기거나 보일 때 부른다. 숨기면 열린 창도 닫고, 다시 보이면 그때 열려 있던 창을 연다.
        // 숨긴 사이에 창을 직접 열거나 닫으면 그 상태를 따른다.
        public void FollowButton(bool shown)
        {
            if (!shown)
            {
                if (Open) { Close(); reopenWithButton = true; }
            }
            else if (reopenWithButton)
            {
                reopenWithButton = false;
                Open = true;
            }
        }

        // 다음에 열 때 버튼 옆으로 다시 붙인다
        public void Unplace() { placed = false; }

        // GUI.matrix 를 UI 크기로 바꾼 상태에서 부른다. anchor = 이 창을 연 버튼 (없으면 폭 0), fallback = 버튼이 없을 때 처음 위치.
        // 열려 있으면 그린 창의 영역, 아니면 Rect.zero (NGUI 차단에 그대로 쓴다).
        public Rect Draw(GUI.WindowFunction fn, Rect anchor, Vector2 fallback, float w, float h)
        {
            if (!Open) return new Rect();
            float winW = Width > 0f ? Width : Ui.WindowWidth;
            if (!placed)
            {
                Rect.width = winW;
                if (anchor.width > 0f)
                {
                    bool leftHalf = anchor.center.x < w * 0.5f;
                    Rect.x = leftHalf ? anchor.xMax + 6f : anchor.xMin - winW - 6f;
                    Rect.y = anchor.yMin;
                }
                else { Rect.x = fallback.x; Rect.y = fallback.y; }
                placed = true;
            }
            if (Event.current.type == EventType.Layout) PlanBody(h);
            content = fn;
            // 본문이 스크롤될 때는 세로 막대 폭만큼 넓혀서 안쪽 줄 폭을 그대로 둔다
            float barW = bodyScrolls ? GUI.skin.verticalScrollbar.fixedWidth + GUI.skin.verticalScrollbar.margin.horizontal : 0f;
            Rect = GUILayout.Window(Id, Rect, backed, Title, GUILayout.Width(winW + barW));
            // Kit 1.5: 창 전체를 화면 안에 둔다 (화면보다 길면 위쪽을 맞춘다)
            Rect.x = Mathf.Clamp(Rect.x, 0f, Mathf.Max(0f, w - Rect.width));
            Rect.y = Mathf.Clamp(Rect.y, 0f, Mathf.Max(0f, h - Rect.height));
            return Rect;
        }

        // ---- Kit 1.5 본문 스크롤. 창 함수에서 맨 위 고정 줄 다음에 BeginBody, 아래 버튼 줄(Ui.Footer) 앞에 EndBody 를 부른다.
        //      본문이 화면에 다 들어가면 스크롤 없이 그대로 그리고, 넘치면 남는 높이만큼만 보이게 스크롤로 감싼다.
        //      스크롤 여부와 높이는 Layout 때 정해 같은 프레임 동안 바꾸지 않는다 (IMGUI 컨트롤 순서가 이벤트마다 같아야 함).
        void PlanBody(float h)
        {
            if (!bodyUsed) return;
            float top = bodyTop >= 0f ? bodyTop : 120f;
            float limit = Mathf.Max(120f, h - 8f - top - FooterReserve());
            bool scrolls = bodyContent > limit + 1f;
            // 모양이 바뀌면 GUILayout.Window 가 예전 높이를 붙잡지 않게 비운다 (내용에 맞춰 다시 잰다)
            if (scrolls != bodyScrolls || (scrolls && Mathf.Abs(limit - bodyLimit) > 1f)) Rect.height = 10f;
            bodyScrolls = scrolls;
            bodyLimit = limit;
        }

        // 아래 버튼 줄(Space 6 + 버튼 한 줄)과 창 아래쪽 여백
        static float FooterReserve()
        {
            GUIStyle b = GUI.skin.button, win = GUI.skin.window;
            float row = b.CalcHeight(new GUIContent("Close"), 100f) + b.margin.top + b.margin.bottom;
            return 6f + row + win.padding.bottom + win.border.bottom + 4f;
        }

        public void BeginBody()
        {
            bodyUsed = true;
            if (bodyScrolls)
                bodyScroll = GUILayout.BeginScrollView(bodyScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar,
                    GUILayout.Height(bodyLimit));
            GUILayout.BeginVertical();
        }

        public void EndBody()
        {
            GUILayout.EndVertical();
            bool repaint = Event.current.type == EventType.Repaint;
            if (repaint) bodyContent = GUILayoutUtility.GetLastRect().height;
            if (bodyScrolls) GUILayout.EndScrollView();
            if (repaint) bodyTop = GUILayoutUtility.GetLastRect().y;
        }

        // 창 함수 맨 끝에서 부른다: 제목 줄을 잡고 끌어 옮기기
        public static void DragBar() { GUI.DragWindow(new Rect(0, 0, 10000, 22)); }
    }

    // ------------------------------------------------------------------ 화면 버튼

    internal class ScreenButton
    {
        public const int None = 0, Clicked = 1, Moved = 2;

        public int Slot;                              // 왼쪽 끝 모드 버튼 줄의 칸: ViewDistance 0, FlightHUD 1, 이후 모드 2, 3 ...
        public Vector2 Pos = new Vector2(-1f, -1f);   // 화면 비율 (0-1, 왼쪽 위 기준). x < 0 이면 칸 기본 위치
        public Rect Rect;                             // 마지막으로 그린 영역 (UI 크기 좌표)
        bool pressed, dragging;
        Vector2 downMouse, grabPos, dragPos;          // Kit 1.5: 누른 곳, 눌렀을 때 버튼 위치, 끄는 중인 버튼 위치 (UI 크기 좌표)

        public ScreenButton(int slot) { Slot = slot; }

        public static Vector2 SlotPosition(int slot, float w, float h)
        {
            return new Vector2(6f, Mathf.Round(h * 0.10f) + slot * (Ui.ButtonHeight + 4f));
        }

        public void ResetPosition() { Pos = new Vector2(-1f, -1f); }

        // GUI.matrix 를 UI 크기로 바꾼 상태에서 부른다. on = 모드가 켜짐 (꺼지면 회색), active = 메뉴가 열려 있음 (눌린 모양).
        // 돌려주는 값: Clicked = 메뉴 열기/닫기, Moved = 끌어서 놓음 (Pos 에 새 위치, 호출하는 쪽이 cfg 에 저장).
        // Kit 1.5: 끄는 동안의 위치는 버튼이 직접 들고 있어서, 호출하는 쪽이 매 이벤트마다 Pos 를 cfg 값으로 다시 넣어도 된다.
        public int Draw(string label, bool on, bool active, float w, float h)
        {
            var style = GUI.skin.button;
            var content = new GUIContent(label);
            float bw = Mathf.Max(56f, style.CalcSize(content).x + 12f), bh = Ui.ButtonHeight;
            Vector2 p = dragging ? dragPos : Pos.x >= 0f ? new Vector2(Pos.x * w, Pos.y * h) : SlotPosition(Slot, w, h);
            var r = new Rect(Mathf.Clamp(p.x, 0f, Mathf.Max(0f, w - bw)), Mathf.Clamp(p.y, 0f, Mathf.Max(0f, h - bh)), bw, bh);
            Rect = r;
            int result = None;

            int id = GUIUtility.GetControlID(FocusType.Passive);
            Event e = Event.current;
            EventType type = e.GetTypeForControl(id);
            // 놓는 순간이 창 밖 등에서 사라져 다른 컨트롤이 잡았으면 끌기를 끝낸다 (끈 위치는 그대로 저장)
            if ((pressed || dragging) && GUIUtility.hotControl != id)
            {
                if (dragging) { Pos = Fraction(r, w, h); result = Moved; }
                pressed = dragging = false;
            }
            switch (type)
            {
                case EventType.MouseDown:
                    if (e.button == 0 && r.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        pressed = true; dragging = false;
                        downMouse = e.mousePosition;
                        grabPos = dragPos = r.position;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        if (!dragging && (e.mousePosition - downMouse).magnitude > 5f) dragging = true;
                        if (dragging)
                        {
                            Vector2 q = grabPos + (e.mousePosition - downMouse);
                            dragPos = new Vector2(Mathf.Clamp(q.x, 0f, Mathf.Max(0f, w - bw)), Mathf.Clamp(q.y, 0f, Mathf.Max(0f, h - bh)));
                            r.position = dragPos;
                            Rect = r;
                            Pos = Fraction(r, w, h);
                        }
                        e.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        if (dragging) Pos = Fraction(r, w, h);
                        result = dragging ? Moved : Clicked;
                        pressed = dragging = false;
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    Color prev = GUI.backgroundColor;
                    if (!on) GUI.backgroundColor = Ui.OffButton;
                    style.Draw(r, content, r.Contains(e.mousePosition), pressed, active, false);
                    GUI.backgroundColor = prev;
                    break;
            }
            return result;
        }

        static Vector2 Fraction(Rect r, float w, float h)
        {
            return new Vector2(Mathf.Clamp01(r.x / Mathf.Max(1f, w)), Mathf.Clamp01(r.y / Mathf.Max(1f, h)));
        }
    }

    // ------------------------------------------------------------------ 상태 메시지

    internal class Toast
    {
        public readonly string Prefix;
        public int Slot;          // 줄 번호: ViewDistance 0, FlightHUD / RefModel 1 (둘은 같은 장면에 안 뜸)
        string text = "";
        float until;
        static GUIStyle style, shadow;

        public Toast(string prefix, int slot) { Prefix = prefix; Slot = slot; }

        public void Show(string s, float seconds = 4f)
        {
            text = s;
            until = Time.realtimeSinceStartup + seconds;
            Debug.Log("[" + Prefix + "] " + s);
        }

        public bool Visible { get { return Time.realtimeSinceStartup < until && !string.IsNullOrEmpty(text); } }

        // OnGUI 에서 부른다 (자기 matrix 를 쓴다)
        public void Draw(float s)
        {
            if (!Visible) return;
            if (style == null)
            {
                style = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = false, clipping = TextClipping.Clip };
                style.normal.textColor = Color.white;
                shadow = new GUIStyle(style);
                shadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            }
            Matrix4x4 old = Ui.PushScale(s);
            float w = Mathf.Min(Screen.width / s - 40f, 1100f);
            var r = new Rect(20f, 60f + Slot * 24f, w, 24f);
            string t = Prefix + ": " + text;
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), t, shadow);
            GUI.Label(r, t, style);
            GUI.matrix = old;
        }
    }

    // ------------------------------------------------------------------ NGUI 클릭 차단

    // 게임 UI 와 디자이너는 NGUI UICamera 가 레이어 9 콜라이더로 쏜 레이캐스트로 입력을 받는다 (OnGUI 는 막지 못함).
    // 메뉴·버튼 위치에 게임의 DevConsoleInputBlocker 프리팹(레이어 9 BoxCollider)을 두고 매 프레임 크기를 맞춘다.
    internal class NguiBlocker
    {
        const int UiLayer = 9;
        readonly string name;
        readonly BoxCollider[] bcs;
        Camera uiCam;
        float nextTry;

        public NguiBlocker(string name, int count) { this.name = name; bcs = new BoxCollider[count]; }

        // LateUpdate 에서 부른다. guiRect 는 UI 크기 좌표 (위쪽이 0), s = 그때의 UI 크기.
        public void Set(int i, bool on, Rect guiRect, float s)
        {
            var bc = bcs[i];
            if (bc == null && !ReferenceEquals(bc, null)) { bcs[i] = null; uiCam = null; bc = null; }   // 장면이 바뀌어 지워짐
            if (!on || guiRect.width <= 0f || guiRect.height <= 0f)
            {
                if (bc != null && bc.gameObject.activeSelf) bc.gameObject.SetActive(false);
                return;
            }
            if (bc == null)
            {
                if (Time.realtimeSinceStartup < nextTry) return;
                bc = bcs[i] = Make(i);
                if (bc == null) { nextTry = Time.realtimeSinceStartup + 2f; return; }
            }
            if (!bc.gameObject.activeSelf) bc.gameObject.SetActive(true);
            if (uiCam == null) uiCam = FindUiCamera(bc.transform.parent);
            if (uiCam == null) return;

            float x0 = guiRect.xMin * s, x1 = guiRect.xMax * s;
            float y0 = Screen.height - guiRect.yMax * s, y1 = Screen.height - guiRect.yMin * s;
            Transform t = bc.transform;
            float depth = uiCam.transform.InverseTransformPoint(t.position).z;
            Vector3 l0 = t.InverseTransformPoint(uiCam.ScreenToWorldPoint(new Vector3(x0, y0, depth)));
            Vector3 l1 = t.InverseTransformPoint(uiCam.ScreenToWorldPoint(new Vector3(x1, y1, depth)));
            bc.center = new Vector3((l0.x + l1.x) * 0.5f, (l0.y + l1.y) * 0.5f, 0f);
            // Kit 1.1: 두께 0 이면 겹친 위젯과의 RaycastAll 판정이 불안정해서 얇은 두께를 준다
            bc.size = new Vector3(Mathf.Abs(l1.x - l0.x), Mathf.Abs(l1.y - l0.y), 0.01f);

            // Kit 1.1: 마우스가 이 영역 위에 있으면 게임 카메라가 휠·마우스 시점 입력을 읽지 않게 한다.
            // UIInfo.IsInteracting 은 다음 프레임 끝까지 유지되므로 LateUpdate 에서 매 프레임 알리면 된다.
            Vector3 m = Input.mousePosition;
            if (guiRect.Contains(new Vector2(m.x / s, (Screen.height - m.y) / s))) GameUi.SignalUiInteraction();
        }

        public void HideAll() { for (int i = 0; i < bcs.Length; i++) Set(i, false, new Rect(), 1f); }

        // 진단 파일용
        public string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine("  ui camera: " + (uiCam != null ? uiCam.name : "(none)"));
            for (int i = 0; i < bcs.Length; i++)
            {
                var b = bcs[i];
                if (b == null) { sb.AppendLine("  [" + i + "] (none)"); continue; }
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  [{0}] {1} active {2} layer {3} center {4} size {5}",
                    i, b.name, b.gameObject.activeInHierarchy, b.gameObject.layer, b.center, b.size));
            }
            return sb.ToString();
        }

        public void Destroy()
        {
            for (int i = 0; i < bcs.Length; i++)
                if (bcs[i] != null) UnityEngine.Object.Destroy(bcs[i].gameObject);
        }

        BoxCollider Make(int i)
        {
            Transform root = GameUi.UiRoot();
            if (root == null) return null;
            GameObject go = null;
            try
            {
                var prefab = Resources.Load<GameObject>("Prefabs/Gui/DevConsoleInputBlocker");
                if (prefab != null) go = UnityEngine.Object.Instantiate(prefab);
            }
            catch (Exception e) { Debug.Log("[" + name + "] blocker prefab failed: " + e.Message); }
            if (go == null) go = new GameObject();
            go.name = name + "InputBlocker" + i;
            // UIStretch 는 콜라이더를 화면 전체로 늘리므로 끈다
            foreach (var b in go.GetComponentsInChildren<Behaviour>(true))
                if (b != null && b.GetType().Name == "UIStretch") b.enabled = false;
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = UiLayer;
            go.transform.SetParent(root, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            go.transform.SetAsFirstSibling();
            var bc = go.GetComponent<BoxCollider>();
            if (bc == null) bc = go.AddComponent<BoxCollider>();
            GameUi.RaiseRaycastDepth(go);
            go.SetActive(true);
            return bc;
        }

        static Camera FindUiCamera(Transform uiRoot)
        {
            if (uiRoot != null)
                foreach (var c in uiRoot.GetComponentsInChildren<Camera>(true))
                    if ((c.cullingMask & (1 << UiLayer)) != 0) return c;
            foreach (var c in Camera.allCameras)
                if ((c.cullingMask & (1 << UiLayer)) != 0 && c.orthographic) return c;
            return null;
        }
    }

    // ------------------------------------------------------------------ 게임 상태

    // SimplePlanesModServiceProvider 는 abstract 라서 하위 클래스를 하나 둔다 (모드의 기존 ServiceProvider 와 따로 있어도 됨).
    internal class SgServices : SimplePlanesModServiceProvider
    {
        static SgServices instance;
        public static SgServices Instance { get { return instance ?? (instance = new SgServices()); } }
    }

    internal static class GameUi
    {
        const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static bool reflected;
        static PropertyInfo pUiHidden, pAnyDialogs, pFlyoutShown;
        static FieldInfo fMenuFlyout, fSettingsFlyout;
        static MemberInfo mNguiInputFocus;
        static Type guiScriptType;
        static UnityEngine.Object guiScript;
        static float nextGuiFind;
        public static string Missing = "";

        public static Type FindType(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { t = asm.GetType(fullName, false); } catch (Exception) { }
                if (t != null) return t;
            }
            return null;
        }

        static void Reflect()
        {
            if (reflected) return;
            reflected = true;
            var missing = new List<string>();
            guiScriptType = FindType("Assets.Scripts.Airport.GuiScript");
            if (guiScriptType != null)
            {
                pUiHidden = guiScriptType.GetProperty("UIHidden", AnyStatic);
                fMenuFlyout = guiScriptType.GetField("_menuFlyout", AnyInst);
                fSettingsFlyout = guiScriptType.GetField("_settingsFlyout", AnyInst);
            }
            var flyout = FindType("Assets.Scripts.Gui.FlyoutScript");
            if (flyout != null) pFlyoutShown = flyout.GetProperty("IsShown", AnyInst);
            var dlg = FindType("Assets.Scripts.Gui.DialogBase");
            if (dlg != null) pAnyDialogs = dlg.GetProperty("AnyDialogsOpen", AnyStatic);
            var uiCam = FindType("UICamera");
            if (uiCam != null)
            {
                mNguiInputFocus = uiCam.GetProperty("inputHasFocus", AnyStatic);
                if (mNguiInputFocus == null) mNguiInputFocus = uiCam.GetField("inputHasFocus", AnyStatic);
            }
            if (pUiHidden == null) missing.Add("UIHidden");
            if (pAnyDialogs == null) missing.Add("AnyDialogsOpen");
            if (fMenuFlyout == null || pFlyoutShown == null) missing.Add("menu flyout");
            if (mNguiInputFocus == null) missing.Add("UICamera.inputHasFocus");
            Missing = string.Join(", ", missing.ToArray());
        }

        static object GetStatic(MemberInfo m)
        {
            if (m == null) return null;
            try
            {
                var p = m as PropertyInfo;
                if (p != null) return p.GetValue(null, null);
                var f = m as FieldInfo;
                return f != null ? f.GetValue(null) : null;
            }
            catch (Exception) { return null; }
        }

        static bool StaticBool(MemberInfo m) { object o = GetStatic(m); return o is bool && (bool)o; }

        public static bool InLevel
        {
            get { try { var gs = SgServices.Instance.GameState; return gs != null && gs.IsInLevel; } catch (Exception) { return false; } }
        }

        public static bool InDesigner
        {
            get { try { var gs = SgServices.Instance.GameState; return gs != null && gs.IsInDesigner; } catch (Exception) { return false; } }
        }

        public static Transform UiRoot()
        {
            try
            {
                var go = SgServices.Instance.UserInterface.UIRootObject;
                if (go != null) return go.transform;
            }
            catch (Exception) { }
            var g = GameObject.Find("/UI Root");
            return g != null ? g.transform : null;
        }

        // 비행 중 스크린샷 모드 (F9, 게임 UI 숨김)
        public static bool ScreenshotMode { get { Reflect(); return StaticBool(pUiHidden); } }

        // 게임 대화상자 (저장, 확인 창 등)
        public static bool DialogOpen { get { Reflect(); return StaticBool(pAnyDialogs); } }

        // 게임 NGUI 입력칸에 글자를 넣는 중
        public static bool NguiTyping { get { Reflect(); return StaticBool(mNguiInputFocus); } }

        // ---- Kit 1.1: NGUI 레이캐스트 우선순위와 카메라 입력 차단

        static bool uiReflected;
        static PropertyInfo pWidgetDepth, pGameInstance, pUiInfo;
        static MethodInfo mSetInteracting;
        static UnityEngine.Object uiInfo;

        // NGUI UICamera 는 겹친 콜라이더를 UIWidget 깊이 순으로 고르고, 위젯이 없는 콜라이더는 깊이 0 으로 본다
        // (UICamera.Raycast, NGUITools.CalculateRaycastDepth). 그래서 표적 표시 같은 위젯이 메뉴 아래에서 클릭을 가져갔다.
        // 차단 콜라이더에 깊이 10000 의 빈 UIWidget 을 붙여 가장 위에 오게 한다.
        public static void RaiseRaycastDepth(GameObject go)
        {
            ReflectUiInput();
            if (pWidgetDepth == null) return;
            try
            {
                var widgetType = pWidgetDepth.DeclaringType;
                var widget = go.GetComponent(widgetType) ?? go.AddComponent(widgetType);
                pWidgetDepth.SetValue(widget, 10000, null);
            }
            catch (Exception e) { Debug.Log("[SgModUi] could not raise blocker depth: " + e.Message); }
        }

        // 비행 카메라(InteractiveCameraController)는 Game.Instance.UIInfo.IsInteracting 이면 휠 줌·시점 입력을 건너뛴다.
        public static void SignalUiInteraction()
        {
            ReflectUiInput();
            if (mSetInteracting == null) return;
            try
            {
                if (uiInfo == null)
                {
                    object game = pGameInstance.GetValue(null, null);
                    uiInfo = game != null ? pUiInfo.GetValue(game, null) as UnityEngine.Object : null;
                    if (uiInfo == null) return;
                }
                mSetInteracting.Invoke(uiInfo, null);
            }
            catch (Exception e)
            {
                mSetInteracting = null;
                Debug.Log("[SgModUi] could not signal UI interaction: " + e.Message);
            }
        }

        static void ReflectUiInput()
        {
            if (uiReflected) return;
            uiReflected = true;
            var widget = FindType("UIWidget");
            pWidgetDepth = widget != null ? widget.GetProperty("depth", AnyInst) : null;
            var game = FindType("Assets.Game.Game");
            pGameInstance = game != null ? game.GetProperty("Instance", AnyStatic) : null;
            pUiInfo = game != null ? game.GetProperty("UIInfo", AnyInst) : null;
            mSetInteracting = pUiInfo != null ? pUiInfo.PropertyType.GetMethod("SetIsInteracting", AnyInst, null, Type.EmptyTypes, null) : null;
            if (pGameInstance == null) mSetInteracting = null;
            if (pWidgetDepth == null) Debug.Log("[SgModUi] UIWidget.depth not found; menu clicks may reach game widgets");
            if (mSetInteracting == null) Debug.Log("[SgModUi] Game.UIInfo.SetIsInteracting not found; mouse wheel over menus may zoom the camera");
        }

        // 모드 버튼·메뉴를 숨겨야 할 때 (모든 모드 공통 규칙). Kit 1.6: 게임 대화상자가 떠 있을 때만.
        // F9 스크린샷 모드에서는 숨기지 않는다 (버튼·창은 Insert 로 숨긴다). F9 를 따를 것은 ScreenshotMode 를 직접 본다.
        public static bool HideModUi { get { return DialogOpen; } }

        // 비행 중 왼쪽 Menu 패널이나 설정 패널이 열려 있음
        public static bool MenuOpen
        {
            get
            {
                Reflect();
                if (guiScriptType == null || fMenuFlyout == null || pFlyoutShown == null) return false;
                if (guiScript == null && Time.realtimeSinceStartup >= nextGuiFind)
                {
                    nextGuiFind = Time.realtimeSinceStartup + 1f;
                    guiScript = UnityEngine.Object.FindObjectOfType(guiScriptType);
                }
                if (guiScript == null) return false;
                try
                {
                    object m = fMenuFlyout.GetValue(guiScript);
                    object sh = m != null ? pFlyoutShown.GetValue(m, null) : null;
                    if (sh is bool && (bool)sh) return true;
                    object st = fSettingsFlyout != null ? fSettingsFlyout.GetValue(guiScript) : null;
                    sh = st != null ? pFlyoutShown.GetValue(st, null) : null;
                    return sh is bool && (bool)sh;
                }
                catch (Exception) { return false; }
            }
        }
    }

    // ------------------------------------------------------------------ 단축키

    // 규칙 (manual/SimplePlanes_키보드_매핑.md): 게임이 안 쓰는 키를, 수정키가 하나도 안 눌렸을 때만,
    // 글자 입력 중(모드 메뉴 입력칸, 게임 입력칸)이 아닐 때만, 대화상자가 없을 때만 받는다. cfg 에서 KeyCode 이름 또는 None.
    internal static class Keys
    {
        public static bool ModifierHeld()
        {
            return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                   Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ||
                   Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
                   Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
        }

        public static bool Blocked()
        {
            return ModifierHeld() || GUIUtility.keyboardControl != 0 || GameUi.NguiTyping || GameUi.DialogOpen;
        }

        public static bool Pressed(KeyCode k) { return k != KeyCode.None && Input.GetKeyDown(k); }

        public static KeyCode Parse(string v)
        {
            v = (v ?? "").Trim();
            if (v.Length == 0 || v.Equals("none", StringComparison.OrdinalIgnoreCase)) return KeyCode.None;
            return (KeyCode)Enum.Parse(typeof(KeyCode), v, true);
        }

        // 화면 안내용 짧은 이름 (KeypadMultiply -> Numpad *)
        public static string Label(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.None: return "none";
                case KeyCode.KeypadMultiply: return "Numpad *";
                case KeyCode.KeypadDivide: return "Numpad /";
                case KeyCode.KeypadPlus: return "Numpad +";
                case KeyCode.KeypadMinus: return "Numpad -";
                case KeyCode.KeypadPeriod: return "Numpad .";
                case KeyCode.KeypadEnter: return "Numpad Enter";
                case KeyCode.PageUp: return "PageUp";
                case KeyCode.PageDown: return "PageDown";
            }
            string n = k.ToString();
            if (n.StartsWith("Keypad")) return "Numpad " + n.Substring(6);
            if (n.StartsWith("Alpha")) return n.Substring(5);
            return n;
        }
    }

    // 모드 메뉴 입력칸에 글자를 넣는 동안 게임(Rewired) 키보드 입력을 끈다. 그러지 않으면 숫자가 액티베이션 그룹 등을 같이 켠다.
    // Ui.TextEntry 가 MarkTyping 을 부르고, 모드의 Update 에서 Update() 를 부른다. 2 프레임 동안 표시가 없으면 다시 켠다.
    internal static class GameKeyboard
    {
        static int typingFrame = -100;
        static bool disabledByUs, resolved, failed;
        static PropertyInfo pControllers, pKeyboard, pEnabled;

        public static void MarkTyping() { typingFrame = Time.frameCount; }

        // 이 사본의 입력칸에 최근 2 프레임 안에 글자를 넣었는지. 키보드 상태는 바꾸지 않는다.
        public static bool IsTyping { get { return Time.frameCount - typingFrame <= 2; } }

        public static void Update() { Apply(IsTyping); }

        // 잠금 여부를 직접 정해 적용한다. 같은 값이면 아무것도 하지 않는다.
        public static void Apply(bool locked)
        {
            if (locked == disabledByUs) return;
            if (SetEnabled(!locked)) disabledByUs = locked;
            else if (!locked) disabledByUs = false;
        }

        // 모드가 꺼질 때 반드시 부른다
        public static void Release()
        {
            if (disabledByUs) SetEnabled(true);
            disabledByUs = false;
            typingFrame = -100;
        }

        static bool SetEnabled(bool on)
        {
            if (failed) return false;
            try
            {
                if (!resolved)
                {
                    resolved = true;
                    var reInput = GameUi.FindType("Rewired.ReInput");
                    pControllers = reInput != null ? reInput.GetProperty("controllers", BindingFlags.Public | BindingFlags.Static) : null;
                    if (pControllers == null) { failed = true; Debug.Log("[SgModUi] Rewired.ReInput.controllers not found"); return false; }
                }
                object helper = pControllers.GetValue(null, null);
                if (helper == null) return false;
                if (pKeyboard == null) pKeyboard = helper.GetType().GetProperty("Keyboard", BindingFlags.Public | BindingFlags.Instance);
                object kb = pKeyboard != null ? pKeyboard.GetValue(helper, null) : null;
                if (kb == null) return false;
                if (pEnabled == null) pEnabled = kb.GetType().GetProperty("enabled", BindingFlags.Public | BindingFlags.Instance);
                if (pEnabled == null || !pEnabled.CanWrite) { failed = true; Debug.Log("[SgModUi] Rewired Keyboard.enabled not found"); return false; }
                pEnabled.SetValue(kb, on, null);
                return true;
            }
            catch (Exception e) { failed = true; Debug.Log("[SgModUi] keyboard lock failed: " + e.Message); return false; }
        }
    }

    // ------------------------------------------------------------------ cfg

    // 형식: 첫 줄 "# <ModName> <version> settings. ...", 그다음 "key = value   # 설명" (소문자 키, UTF-8 BOM 없음, 영어 설명).
    // 공통 키 (있는 모드만): enabled, uiscale, button, buttonpos, key_menu, key_button
    internal static class Cfg
    {
        public static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public static string Header(string modName, string version, string note)
        {
            return "# " + modName + " " + version + " settings. " + note;
        }

        // 첫 줄에서 버전을 읽는다 ("# ViewDistance 1.7 settings..." -> "1.7"). 없으면 "".
        public static string ReadVersion(string path, string modName)
        {
            try
            {
                if (!File.Exists(path)) return "";
                using (var r = new StreamReader(path))
                {
                    string first = r.ReadLine() ?? "";
                    string pre = "# " + modName + " ";
                    if (!first.StartsWith(pre)) return "";
                    string rest = first.Substring(pre.Length);
                    int sp = rest.IndexOf(' ');
                    return sp > 0 ? rest.Substring(0, sp) : rest;
                }
            }
            catch (Exception) { return ""; }
        }

        // "key = value # comment" 한 줄을 나눈다. 값이 없는 줄이면 false.
        public static bool Split(string raw, out string key, out string value)
        {
            key = value = null;
            string line = raw;
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line.Substring(0, hash);
            int eq = line.IndexOf('=');
            if (eq < 0) return false;
            key = line.Substring(0, eq).Trim().ToLowerInvariant();
            value = line.Substring(eq + 1).Trim();
            return key.Length > 0;
        }

        public static void Line(StringBuilder sb, string key, string value, string comment)
        {
            sb.Append(key).Append(" = ").Append(value);
            if (!string.IsNullOrEmpty(comment)) sb.Append("   # ").Append(comment);
            sb.AppendLine();
        }

        public static void Write(string path, StringBuilder sb) { File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false)); }

        public static float F(string s) { return float.Parse(s.Trim().TrimEnd('%'), NumberStyles.Float, IC); }
        public static string Fs(float f) { return f.ToString("0.####", IC); }
        public static bool B(string s) { s = s.Trim().ToLowerInvariant(); return s == "true" || s == "1" || s == "yes" || s == "on"; }
        public static string Bs(bool b) { return b ? "true" : "false"; }

        // "r, g, b, a" (0-1) 또는 "#RRGGBB" / "#RRGGBBAA"
        public static Color Col(string s)
        {
            s = s.Trim();
            Color c;
            if (s.StartsWith("#") && ColorUtility.TryParseHtmlString(s, out c)) return c;
            var p = s.Split(',');
            return new Color(F(p[0]), F(p[1]), F(p[2]), p.Length > 3 ? F(p[3]) : 1f);
        }

        public static string Cs(Color c) { return string.Format(IC, "{0:0.###}, {1:0.###}, {2:0.###}, {3:0.###}", c.r, c.g, c.b, c.a); }

        public static Vector2 V2(string s) { var p = s.Split(','); return new Vector2(F(p[0]), F(p[1])); }
        public static string V2s(Vector2 v) { return string.Format(IC, "{0:0.####}, {1:0.####}", v.x, v.y); }

        // 화면 버튼 위치: -1, -1 = 기본 칸
        public static Vector2 ButtonPos(string s)
        {
            var v = V2(s);
            return v.x < 0f || v.y < 0f ? new Vector2(-1f, -1f) : new Vector2(Mathf.Clamp01(v.x), Mathf.Clamp01(v.y));
        }

        public static string KeyName(KeyCode k) { return k == KeyCode.None ? "None" : k.ToString(); }
    }

    // 1초마다 cfg 의 수정 시각을 확인한다. 모드가 직접 읽거나 쓴 뒤에는 Mark() 를 불러 자기 저장을 변경으로 보지 않게 한다.
    internal class CfgWatcher
    {
        readonly string path;
        DateTime stamp;
        float next;

        public CfgWatcher(string path) { this.path = path; }

        public void Mark()
        {
            try { stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; } catch (Exception) { }
        }

        public bool Changed()
        {
            float now = Time.realtimeSinceStartup;
            if (now < next) return false;
            next = now + 1f;
            try
            {
                if (!File.Exists(path)) return false;
                var t = File.GetLastWriteTimeUtc(path);
                if (t == stamp) return false;
                stamp = t;
                return true;
            }
            catch (Exception) { return false; }
        }
    }
}
