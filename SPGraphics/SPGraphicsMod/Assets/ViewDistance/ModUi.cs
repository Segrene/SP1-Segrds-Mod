// ModUI 2.0 (2026-12-22). Distribute ModUi.cs and ModUi2.cs together.
// Register the desktop panel in Start. VR keeps the existing tablet backend.
// The desktop host owns the heading, scroll view, UI scale and close action.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Jundroo.SimplePlanes.ModTools;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR;

namespace SgModUi
{

    internal static class Ui
    {
        public const string KitVersion = "2.0";
        public const float WindowWidth = 340f;
        public const float ButtonHeight = 26f;
        public const float LabelWidth = 80f;
        public const float ValueWidth = 64f;
        public const float ChoiceLabelWidth = 60f;

        public static readonly Color OnText = new Color(0.55f, 1f, 0.6f);
        public static readonly Color OffText = new Color(0.75f, 0.75f, 0.75f);
        public static readonly Color OffButton = new Color(0.6f, 0.6f, 0.6f);
        public static readonly Color SelectedText = new Color(0.4f, 0.95f, 1f);

        public static readonly Color WindowBack = new Color(0.045f, 0.085f, 0.09f, 0.78f);

        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        static GUIStyle toggleStyle, foldStyle, leftButtonStyle;

        // Kit 1.7: true while rendering a ModWindow callback into the VR WorldSpace uGUI backend.
        public static bool VrMode { get { return VrUiRuntime.ActiveSession != null; } }

        public static float AutoScale() { return Mathf.Clamp(Mathf.Round(Screen.height / 1080f * 4f) / 4f, 1f, 4f); }
        public static float Scale(float setting) { return setting > 0f ? Mathf.Clamp(setting, 0.5f, 4f) : AutoScale(); }

        public static Matrix4x4 PushScale(float s)
        {
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            return old;
        }

        public static void Label(string text)
        {
            if (VrMode) { VrUiRuntime.ActiveSession.EmitLabel(text ?? "", Color.white, 0f, TextAnchor.MiddleLeft, false); return; }
            GUILayout.Label(text ?? "");
        }

        public static void Label(string text, Color color)
        {
            if (VrMode) { VrUiRuntime.ActiveSession.EmitLabel(text ?? "", color, 0f, TextAnchor.MiddleLeft, false); return; }
            Color saved = GUI.contentColor;
            GUI.contentColor = color;
            GUILayout.Label(text ?? "");
            GUI.contentColor = saved;
        }

        public static void Label(string text, float width)
        {
            if (VrMode) { VrUiRuntime.ActiveSession.EmitLabel(text ?? "", Color.white, width, TextAnchor.MiddleLeft, false); return; }
            GUILayout.Label(text ?? "", GUILayout.Width(width));
        }

        public static bool Button(string label)
        {
            return Button(label, false, 0f, false);
        }

        public static bool Button(string label, float height)
        {
            return Button(label, false, height, false);
        }

        public static bool Button(string label, bool selected, float height, bool alignLeft)
        {
            if (VrMode)
                return VrUiRuntime.ActiveSession.EmitButton(label ?? "", selected, selected ? SelectedText : Color.white,
                    height > 0f ? Mathf.Max(height, 30f) : 32f, 0f, alignLeft ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter, false, null);

            Color saved = GUI.contentColor;
            if (selected) GUI.contentColor = SelectedText;
            GUIStyle style = null;
            if (alignLeft)
            {
                if (leftButtonStyle == null)
                    leftButtonStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontSize = 12 };
                style = leftButtonStyle;
            }
            bool pressed;
            if (style != null)
                pressed = height > 0f ? GUILayout.Button(label ?? "", style, GUILayout.Height(height)) : GUILayout.Button(label ?? "", style);
            else
                pressed = height > 0f ? GUILayout.Button(label ?? "", GUILayout.Height(height)) : GUILayout.Button(label ?? "");
            GUI.contentColor = saved;
            return pressed;
        }

        public static bool ToggleButton(bool active, string label, Color? textColor = null)
        {
            if (VrMode)
            {
                Color tc = textColor.HasValue ? textColor.Value : (active ? SelectedText : Color.white);
                bool clicked = VrUiRuntime.ActiveSession.EmitButton(label ?? "", active, tc, 32f, 0f, TextAnchor.MiddleCenter, false, null);
                return clicked ? !active : active;
            }
            Color saved = GUI.contentColor;
            if (textColor.HasValue) GUI.contentColor = textColor.Value;
            else if (active && !ModUi2.Drawing) GUI.contentColor = SelectedText;
            bool next = GUILayout.Toggle(active, label ?? "", "Button");
            GUI.contentColor = saved;
            return next;
        }

        // Fixed-width button for rows ("+", "Ren", "Remove" ...). A disabled one is greyed out and never reports a click.
        public static bool FixedButton(string label, float width, bool selected = false, bool enabled = true)
        {
            if (VrMode)
            {
                Color tc = !enabled ? new Color(1f, 1f, 1f, 0.35f) : selected ? SelectedText : Color.white;
                bool clicked = VrUiRuntime.ActiveSession.EmitButton(label ?? "", selected, tc, 32f, Mathf.Max(width, 24f), TextAnchor.MiddleCenter, false, null);
                return clicked && enabled;
            }
            bool savedEnabled = GUI.enabled;
            Color saved = GUI.contentColor;
            GUI.enabled = savedEnabled && enabled;
            if (selected) GUI.contentColor = SelectedText;
            bool pressed = GUILayout.Button(label ?? "", GUILayout.Width(width));
            GUI.contentColor = saved;
            GUI.enabled = savedEnabled;
            return pressed && enabled;
        }

        public static void Space(float px)
        {
            if (VrMode) { VrUiRuntime.ActiveSession.EmitSpace(px); return; }
            GUILayout.Space(px);
        }

        public static void BeginRow()
        {
            if (VrMode) { VrUiRuntime.ActiveSession.BeginRow(); return; }
            GUILayout.BeginHorizontal();
        }

        public static void EndRow()
        {
            if (VrMode) { VrUiRuntime.ActiveSession.EndRow(); return; }
            GUILayout.EndHorizontal();
        }

        public static void BeginScroll(ref Vector2 scroll, float height)
        {
            if (VrMode) { VrUiRuntime.ActiveSession.BeginScroll(ref scroll, height); return; }
            scroll = GUILayout.BeginScrollView(scroll, false, true, GUILayout.Height(height));
        }

        public static void EndScroll()
        {
            if (VrMode) { VrUiRuntime.ActiveSession.EndScroll(); return; }
            GUILayout.EndScrollView();
        }

        public static bool Toggle(ref bool v, string label)
        {
            if (VrMode)
            {
                bool hit = VrUiRuntime.ActiveSession.EmitButton((v ? "■  " : "□  ") + (label ?? ""), false,
                    v ? OnText : OffText, 32f, 0f, TextAnchor.MiddleLeft, false, VrUiTheme.ToggleRowBg);
                if (!hit) return false;
                v = !v;
                return true;
            }
            if (ModUi2.Drawing)
            {
                if (!ModUi2.ControlRow(label, v, false)) return false;
                v = !v;
                return true;
            }
            if (toggleStyle == null) toggleStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
            Color prev = GUI.contentColor;
            GUI.contentColor = v ? OnText : OffText;
            bool pressed = GUILayout.Button((v ? "■  " : "□  ") + label, toggleStyle);
            GUI.contentColor = prev;
            if (!pressed) return false;
            v = !v;
            return true;
        }

        public static bool Tabs(ref int index, string[] names)
        {
            if (!Choice("", ref index, names)) return false;
            if (ModUi2.Drawing && !VrMode)
            {
                GUI.FocusControl(null);
                GUI.ScrollTo(new Rect(0f, 0f, 1f, 1f));
            }
            return true;
        }

        public static bool Choice(string label, ref int index, string[] names)
        {
            if (names == null || names.Length == 0) return false;
            bool changed = false;
            if (VrMode)
            {
                var s = VrUiRuntime.ActiveSession;
                s.BeginRow();
                if (!string.IsNullOrEmpty(label)) s.EmitLabel(label, Color.white, ChoiceLabelWidth, TextAnchor.MiddleLeft, false);
                for (int i = 0; i < names.Length; i++)
                {
                    bool cur = index == i;
                    if (s.EmitButton(names[i] ?? "", cur, cur ? SelectedText : Color.white, 32f, 0f, TextAnchor.MiddleCenter, false, null) && !cur)
                    {
                        index = i;
                        changed = true;
                    }
                }
                s.EndRow();
                return changed;
            }
            GUILayout.BeginHorizontal();
            if (!string.IsNullOrEmpty(label)) GUILayout.Label(label, GUILayout.Width(ModUi2.Drawing ? 166f : ChoiceLabelWidth));
            for (int i = 0; i < names.Length; i++)
            {
                bool cur = index == i;
                if (GUILayout.Toggle(cur, names[i], "Button") && !cur) { index = i; changed = true; }
            }
            GUILayout.EndHorizontal();
            return changed;
        }

        public static bool Choice(string label, ref float value, float[] options, string format, string suffix)
        {
            if (options == null || options.Length == 0) return false;
            bool changed = false;
            if (VrMode)
            {
                var s = VrUiRuntime.ActiveSession;
                s.BeginRow();
                if (!string.IsNullOrEmpty(label)) s.EmitLabel(label, Color.white, ChoiceLabelWidth, TextAnchor.MiddleLeft, false);
                for (int i = 0; i < options.Length; i++)
                {
                    float o = options[i];
                    bool cur = Mathf.Approximately(value, o);
                    if (s.EmitButton(o.ToString(format, IC) + suffix, cur, cur ? SelectedText : Color.white, 32f, 0f, TextAnchor.MiddleCenter, false, null) && !cur)
                    {
                        value = o;
                        changed = true;
                    }
                }
                s.EndRow();
                return changed;
            }
            GUILayout.BeginHorizontal();
            if (!string.IsNullOrEmpty(label)) GUILayout.Label(label, GUILayout.Width(ModUi2.Drawing ? 166f : ChoiceLabelWidth));
            foreach (var o in options)
            {
                bool cur = Mathf.Approximately(value, o);
                if (GUILayout.Toggle(cur, o.ToString(format, IC) + suffix, "Button") && !cur) { value = o; changed = true; }
            }
            GUILayout.EndHorizontal();
            return changed;
        }

        public static float SliderRow(string label, float value, float min, float max, string shown)
        {
            if (VrMode)
                return VrUiRuntime.ActiveSession.EmitSliderRow(label ?? "", Mathf.Clamp(value, min, max), min, max, shown ?? "");
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(ModUi2.Drawing ? 166f : LabelWidth));
            float v = GUILayout.HorizontalSlider(Mathf.Clamp(value, min, max), min, max, GUILayout.ExpandWidth(true));
            GUILayout.Label(shown, GUILayout.Width(ValueWidth));
            GUILayout.EndHorizontal();
            return v;
        }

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

        public static bool Fold(ref bool open, string title)
        {
            if (VrMode)
            {
                var s = VrUiRuntime.ActiveSession;
                s.EmitSpace(4f);
                if (s.EmitButton((open ? "[-] " : "[+] ") + (title ?? ""), false, Color.white, 32f, 0f, TextAnchor.MiddleLeft, true, VrUiTheme.FoldBg))
                    open = !open;
                return open;
            }
            if (ModUi2.Drawing)
            {
                GUILayout.Space(6);
                if (ModUi2.ControlRow(title, open, true)) open = !open;
                return open;
            }
            if (foldStyle == null) foldStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            GUILayout.Space(4);
            if (GUILayout.Button((open ? "[-] " : "[+] ") + title, foldStyle)) open = !open;
            return open;
        }

        public static bool TextEntry(string controlName, string label, ref string text, float labelWidth)
        {
            if (VrMode)
                return VrUiRuntime.ActiveSession.EmitTextEntry(controlName ?? "", label ?? "", ref text, labelWidth);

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

        public static bool IsFocused(string controlName)
        {
            if (VrMode) return VrUiRuntime.ActiveSession.IsControlFocused(controlName);
            return GUI.GetNameOfFocusedControl() == controlName;
        }

        public static bool ScaleRow(ref float uiScale)
        {
            if(ModUi2.Drawing)return false;
            bool ch = false;
            float cur = Scale(uiScale);
            if (VrMode)
            {
                var s = VrUiRuntime.ActiveSession;
                s.BeginRow();
                s.EmitLabel("UI size " + cur.ToString("0.##", IC) + "x" + (uiScale > 0f ? "" : " (auto)"), Color.white, 0f, TextAnchor.MiddleLeft, false);
                if (s.EmitButton("-", false, Color.white, 32f, 38f, TextAnchor.MiddleCenter, false, null)) { uiScale = Mathf.Max(0.5f, cur - 0.25f); ch = true; }
                if (s.EmitButton("+", false, Color.white, 32f, 38f, TextAnchor.MiddleCenter, false, null)) { uiScale = Mathf.Min(4f, cur + 0.25f); ch = true; }
                if (s.EmitButton("Auto", false, Color.white, 32f, 58f, TextAnchor.MiddleCenter, false, null)) { uiScale = 0f; ch = true; }
                s.EndRow();
                return ch;
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label("UI size " + cur.ToString("0.##", IC) + "x" + (uiScale > 0f ? "" : " (auto)"));
            if (GUILayout.Button("-", GUILayout.Width(30))) { uiScale = Mathf.Max(0.5f, cur - 0.25f); ch = true; }
            if (GUILayout.Button("+", GUILayout.Width(30))) { uiScale = Mathf.Min(4f, cur + 0.25f); ch = true; }
            if (GUILayout.Button("Auto", GUILayout.Width(50))) { uiScale = 0f; ch = true; }
            GUILayout.EndHorizontal();
            return ch;
        }

        public const int FooterNone = 0, FooterDefaults = 1, FooterReload = 2, FooterClose = 3;

        public static int Footer(bool defaults, bool reload)
        {
            int r = FooterNone;
            if (VrMode)
            {
                var s = VrUiRuntime.ActiveSession;
                s.EmitSpace(4f);
                s.BeginRow();
                if (defaults && s.EmitButton("Defaults", false, Color.white, 34f, 0f, TextAnchor.MiddleCenter, false, null)) r = FooterDefaults;
                if (reload && s.EmitButton("Reload cfg", false, Color.white, 34f, 0f, TextAnchor.MiddleCenter, false, null)) r = FooterReload;
                if (s.EmitButton("Close", false, Color.white, 34f, 0f, TextAnchor.MiddleCenter, false, VrUiTheme.CloseBtnBg)) r = FooterClose;
                s.EndRow();
                return r;
            }
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (defaults && GUILayout.Button("Defaults")) r = FooterDefaults;
            if (reload && GUILayout.Button(ModUi2.Drawing ? "Reload config" : "Reload cfg")) r = FooterReload;
            if (!ModUi2.Drawing && GUILayout.Button("Close")) r = FooterClose;
            GUILayout.EndHorizontal();
            return r;
        }

        static readonly Dictionary<string, string> rgbTexts = new Dictionary<string, string>();

        public static bool ColorEditor(string id, ref Color c, Color[] swatches, float minAlpha, Action<string> onError)
        {
            bool ch = false;
            if (VrMode)
            {
                var s = VrUiRuntime.ActiveSession;
                s.BeginRow();
                for (int i = 0; swatches != null && i < swatches.Length; i++)
                {
                    Color sw = swatches[i];
                    if (s.EmitButton("", false, Color.white, 24f, 36f, TextAnchor.MiddleCenter, false, sw))
                    {
                        c = new Color(sw.r, sw.g, sw.b, c.a);
                        ch = true;
                    }
                }
                s.EndRow();
            }
            else
            {
                GUILayout.BeginHorizontal();
                foreach (var sw in swatches)
                {
                    Color prev = GUI.backgroundColor;
                    GUI.backgroundColor = ModUi2.Drawing ? Color.white : sw;
                    if (GUILayout.Button("", GUILayout.Width(34), GUILayout.Height(20)))
                    {
                        c = new Color(sw.r, sw.g, sw.b, c.a);
                        ch = true;
                        GUI.FocusControl(null);
                    }
                    GUI.backgroundColor = prev;
                    if (ModUi2.Drawing && Event.current.type == EventType.Repaint)
                    {
                        var rect = GUILayoutUtility.GetLastRect();
                        GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, sw, 0f, 5f);
                    }
                }
                GUILayout.EndHorizontal();
            }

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

    internal class ModWindow
    {
        public readonly int Id;
        public string Title;
        public float Width = Ui.WindowWidth;
        public Rect Rect;
        public bool Open;
        string desktopId;
        Action<string,bool> route;
        object[] desktopEntry;
        bool vrOpened;
        public bool Docked { get { return route != null && ModUi2.Connected; } }
        void CheckDesktop()
        {
            if(route==null || GameUi.HmdActive)return;
            if(route.Target is MonoBehaviour host && !host && (desktopEntry[1] as MonoBehaviour))
                route=ModUi2.Join(desktopEntry);
            if(vrOpened && Docked)
            {
                vrOpened=false;
                if(Open)((Action<bool>)desktopEntry[8])(false);
            }
        }
        public void Register(MonoBehaviour owner, string id, string name, string version, GUI.WindowFunction draw,
            Func<string> sample, string quick, Action toggle, string keywords,
            Action<bool> focus=null, Func<bool> available=null)
        {
            desktopId=id;
            GUI.WindowFunction body = _ => {
                ModUi2.Drawing=true;
                try { draw(Id); }
                finally { ModUi2.Drawing=false; }
            };
            Action<bool> select = value => {
                Open=value;
                vrOpened=false;
                reopenWithButton=false;
                if(focus!=null) focus(value);
            };
            desktopEntry=new object[]{id,owner,name,version,body,sample,quick,toggle,select,available,keywords};
            route=ModUi2.Join(desktopEntry);
        }
        bool placed;
        bool reopenWithButton;
        GUI.WindowFunction content;
        readonly GUI.WindowFunction backed;

        Vector2 bodyScroll;
        float bodyContent = -1f;
        float bodyTop = -1f;
        float bodyLimit;
        bool bodyScrolls;
        bool bodyUsed;

        // Kit 1.7 VR WorldSpace uGUI window backend (lazily instantiated only when HMD is active)
        VrWindowView vrView;
        bool vrShown;                 // Kit 1.8: shown by the last SyncVr (a window that opens selects its tablet tab)

        public ModWindow(int id, string title)
        {
            Id = id;
            Title = title;
            Rect = new Rect(0f, 0f, Width, 10f);
            backed = DrawBacked;
        }

        void DrawBacked(int id)
        {
            if (Event.current.type == EventType.Repaint && Rect.width > 8f && Rect.height > 8f)
            {
                Color prev = GUI.color;
                GUI.color = Ui.WindowBack;
                GUI.DrawTexture(new Rect(3f, 3f, Rect.width - 6f, Rect.height - 6f), Texture2D.whiteTexture);
                GUI.color = Ui.SelectedText;
                GUI.DrawTexture(new Rect(7f, 2f, 28f, 2f), Texture2D.whiteTexture);
                GUI.color = prev;
            }
            if (content != null) content(id);
        }

        public void Toggle()
        {
            CheckDesktop();
            if(Docked){route(desktopId,!Open);return;}
            if(Open)Close();
            else { Open=true; vrOpened=GameUi.HmdActive; reopenWithButton=false; }
        }

        public void Close()
        {
            if(Docked && Open)route(desktopId,false);
            Open = false;
            reopenWithButton = false;
            if (!Ui.VrMode) GUIUtility.keyboardControl = 0;
        }

        public void FollowButton(bool shown)
        {
            if (!shown)
            {
                if (Open) { Close(); reopenWithButton = true; }
            }
            else if (reopenWithButton)
            {
                reopenWithButton = false;
                CheckDesktop();
                if(Docked)route(desktopId,true);
                else {Open=true;vrOpened=GameUi.HmdActive;}
            }
        }

        public void Unplace()
        {
            placed = false;
            if (vrView != null) vrView.ResetPlacement();
        }

        public Rect Draw(GUI.WindowFunction fn, Rect anchor, Vector2 fallback, float w, float h)
        {
            CheckDesktop();
            if (Docked) return new Rect();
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

            float barW = bodyScrolls ? GUI.skin.verticalScrollbar.fixedWidth + GUI.skin.verticalScrollbar.margin.horizontal : 0f;
            Rect = GUILayout.Window(Id, Rect, backed, Title, GUILayout.Width(winW + barW));

            Rect.x = Mathf.Clamp(Rect.x, 0f, Mathf.Max(0f, w - Rect.width));
            Rect.y = Mathf.Clamp(Rect.y, 0f, Mathf.Max(0f, h - Rect.height));
            return Rect;
        }

        public void SyncVr(GUI.WindowFunction fn, bool visible, float uiScale, int slot = 0)
        {
            if (!GameUi.HmdActive)
            {
                DestroyVr();
                return;
            }
            if (!visible || !Open || fn == null)
            {
                vrShown = false;
                if (vrView != null) vrView.SetVisible(false);
                return;
            }
            if (vrView == null) vrView = new VrWindowView(this, slot);
            bool justOpened = !vrShown;
            vrShown = true;
            vrOpened = true;
            vrView.Sync(fn, justOpened);
        }

        public void DestroyVr()
        {
            vrShown = false;
            if (vrView != null)
            {
                vrView.Dispose();
                vrView = null;
            }
        }

        void PlanBody(float h)
        {
            if (!bodyUsed) return;
            float top = bodyTop >= 0f ? bodyTop : 120f;
            float limit = Mathf.Max(120f, h - 8f - top - FooterReserve());
            bool scrolls = bodyContent > limit + 1f;

            if (scrolls != bodyScrolls || (scrolls && Mathf.Abs(limit - bodyLimit) > 1f)) Rect.height = 10f;
            bodyScrolls = scrolls;
            bodyLimit = limit;
        }

        static float FooterReserve()
        {
            GUIStyle b = GUI.skin.button, win = GUI.skin.window;
            float row = b.CalcHeight(new GUIContent("Close"), 100f) + b.margin.top + b.margin.bottom;
            return 6f + row + win.padding.bottom + win.border.bottom + 4f;
        }

        public void BeginBody()
        {
            if (Ui.VrMode) { VrUiRuntime.ActiveSession.EnterBody(); return; }
            if (ModUi2.Drawing) return;
            bodyUsed = true;
            if (bodyScrolls)
                bodyScroll = GUILayout.BeginScrollView(bodyScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar,
                    GUILayout.Height(bodyLimit));
            GUILayout.BeginVertical();
        }

        public void EndBody()
        {
            if (Ui.VrMode) { VrUiRuntime.ActiveSession.ExitBody(); return; }
            if (ModUi2.Drawing) return;
            GUILayout.EndVertical();
            bool repaint = Event.current.type == EventType.Repaint;
            if (repaint) bodyContent = GUILayoutUtility.GetLastRect().height;
            if (bodyScrolls) GUILayout.EndScrollView();
            if (repaint) bodyTop = GUILayoutUtility.GetLastRect().y;
        }

        public static void DragBar()
        {
            if (Ui.VrMode || ModUi2.Drawing) return;
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }
    }

    internal class ScreenButton
    {
        public const int None = 0, Clicked = 1, Moved = 2;

        public int Slot;
        public Vector2 Pos = new Vector2(-1f, -1f);
        public Rect Rect;
        bool pressed, dragging;
        Vector2 downMouse, grabPos, dragPos;

        // Kit 1.8 VR tablet tab handle
        VrTabletTab vrTab;

        readonly string tabletTitle;
        public ScreenButton(int slot) : this(slot, null) { }
        public ScreenButton(int slot, string tabletTitle) { Slot = slot; this.tabletTitle = tabletTitle; }

        public static Vector2 SlotPosition(int slot, float w, float h)
        {
            return new Vector2(6f, Mathf.Round(h * 0.10f) + slot * (Ui.ButtonHeight + 4f));
        }

        public void ResetPosition()
        {
            Pos = new Vector2(-1f, -1f);
            if (GameUi.HmdActive) VrTabletShared.Dock();

        }

        public int Draw(string label, bool on, bool active, float w, float h)
        {
            if (ModUi2.Connected) { Rect=new Rect();return None; }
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
                    Color ink = GUI.color;
                    GUI.color = active ? Ui.SelectedText : on ? Ui.OnText : Ui.OffButton;
                    GUI.DrawTexture(new Rect(r.x + 3f, r.y + 6f, 2f, r.height - 12f), Texture2D.whiteTexture);
                    GUI.color = ink;
                    break;
            }
            return result;
        }

        public int SyncVr(bool visible, string label, bool on, bool active, float uiScale)
        {
            if (!GameUi.HmdActive)
            {
                DestroyVr();
                return None;
            }
            if (!visible)
            {
                if (vrTab != null) vrTab.SetVisible(false);
                return None;
            }
            if (vrTab == null) vrTab = new VrTabletTab(Slot, tabletTitle);
            return vrTab.Sync(label ?? "", on, active) ? Clicked : None;
        }

        public void DestroyVr()
        {
            if (vrTab != null)
            {
                vrTab.Dispose();
                vrTab = null;
            }
        }

        static Vector2 Fraction(Rect r, float w, float h)
        {
            return new Vector2(Mathf.Clamp01(r.x / Mathf.Max(1f, w)), Mathf.Clamp01(r.y / Mathf.Max(1f, h)));
        }
    }

    internal class Toast
    {
        public readonly string Prefix;
        public int Slot;
        string text = "";
        float until;
        string lastVrShown;
        int lastVrTablet;         // Kit 1.8: tablet the text was written to (a new tablet gets it again)
        static GUIStyle style, shadow;

        public Toast(string prefix, int slot) { Prefix = prefix; Slot = slot; }

        public void Show(string s, float seconds = 4f)
        {
            text = s;
            until = Time.realtimeSinceStartup + seconds;
            Debug.Log("[" + Prefix + "] " + s);
            if (GameUi.HmdActive && !string.IsNullOrEmpty(s))
            {
                lastVrShown = Prefix + ": " + s;
                VrTabletShared.SetToastText(lastVrShown);
                lastVrTablet = VrTabletShared.RootId;
            }
        }

        public bool Visible { get { return Time.realtimeSinceStartup < until && !string.IsNullOrEmpty(text); } }

        public void SyncVr()
        {
            if (!GameUi.HmdActive) { lastVrShown = null; return; }
            if (Visible)
            {
                string full = Prefix + ": " + text;
                int tabletId = VrTabletShared.RootId;
                if (lastVrShown != full || lastVrTablet != tabletId)
                {
                    lastVrShown = full;
                    lastVrTablet = tabletId;
                    VrTabletShared.SetToastText(full);
                }
            }
            else if (lastVrShown != null)
            {
                VrTabletShared.ClearToastIfMatching(lastVrShown);
                lastVrShown = null;
            }
        }

        public void Draw(float s)
        {
            if (GameUi.HmdActive || !Visible) return;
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

    internal class NguiBlocker
    {
        const int UiLayer = 9;
        readonly string name;
        readonly BoxCollider[] bcs;
        Camera uiCam;
        float nextTry;

        public NguiBlocker(string name, int count) { this.name = name; bcs = new BoxCollider[count]; }

        public void Set(int i, bool on, Rect guiRect, float s)
        {
            var bc = bcs[i];
            if (bc == null && !ReferenceEquals(bc, null)) { bcs[i] = null; uiCam = null; bc = null; }
            if (GameUi.HmdActive || !on || guiRect.width <= 0f || guiRect.height <= 0f)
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

            bc.size = new Vector3(Mathf.Abs(l1.x - l0.x), Mathf.Abs(l1.y - l0.y), 0.01f);

            Vector3 m = Input.mousePosition;
            if (guiRect.Contains(new Vector2(m.x / s, (Screen.height - m.y) / s))) GameUi.SignalUiInteraction();
        }

        public void HideAll() { for (int i = 0; i < bcs.Length; i++) Set(i, false, new Rect(), 1f); }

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

        // Kit 1.7: Optional test override for EditMode unit tests (null in production).
        internal static bool? VrOverrideForTests;
        internal static Camera VrCameraOverrideForTests;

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

        public static bool ScreenshotMode { get { Reflect(); return StaticBool(pUiHidden); } }

        public static bool DialogOpen { get { Reflect(); return StaticBool(pAnyDialogs); } }

        public static bool NguiTyping { get { Reflect(); return StaticBool(mNguiInputFocus); } }

        static bool xrReflected;
        static PropertyInfo pXrDevMgr, pXrHmdActive;
        static FieldInfo fXrCamInst;
        static PropertyInfo pXrCamEnabled, pXrCamMain, pXrCamPlane;
        static PropertyInfo pCamMgrInst, pCamMgrMain, pCamMgrXr;
        static PropertyInfo pFlightRigInst;
        static PropertyInfo pLevelCur, pLevelGui;
        static MethodInfo mGuiShowMessage;
        static Type tCustomRaycaster;
        static FieldInfo fRaycasterSecondaryCam;
        static PropertyInfo pRaycasterIgnoreRev;

        static void ReflectXr()
        {
            if (xrReflected) return;
            xrReflected = true;
            ReflectUiInput();
            var game = FindType("Assets.Game.Game");
            if (game != null)
            {
                pXrDevMgr = game.GetProperty("XRDeviceManager", AnyInst);
                if (pXrDevMgr != null) pXrHmdActive = pXrDevMgr.PropertyType.GetProperty("HmdActive", AnyInst);
            }
            var tXrCam = FindType("Assets.Scripts.XR.XRCameraManagerScript");
            if (tXrCam != null)
            {
                // Read private static _instance directly to avoid XRCameraManagerScript.Instance logging errors when null.
                fXrCamInst = tXrCam.GetField("_instance", AnyStatic);
                pXrCamEnabled = tXrCam.GetProperty("XrCamerasEnabled", AnyInst);
                pXrCamMain = tXrCam.GetProperty("MainCamera", AnyInst);
                pXrCamPlane = tXrCam.GetProperty("PlaneCamera", AnyInst);
            }
            var tCamMgr = FindType("Assets.Scripts.Levels.Camera.CameraManagerScript");
            if (tCamMgr != null)
            {
                pCamMgrInst = tCamMgr.GetProperty("Instance", AnyStatic);
                pCamMgrMain = tCamMgr.GetProperty("MainCamera", AnyInst);
                pCamMgrXr = tCamMgr.GetProperty("XRCameraManager", AnyInst);
            }
            var tRig = FindType("Assets.Scripts.XR.FlightXRRigManager");
            if (tRig != null) pFlightRigInst = tRig.GetProperty("Instance", AnyStatic);

            var tLevel = FindType("Assets.Scripts.Levels.LevelBase");
            if (tLevel != null)
            {
                pLevelCur = tLevel.GetProperty("CurrentLevel", AnyStatic);
                pLevelGui = tLevel.GetProperty("GuiScript", AnyInst);
                if (pLevelGui != null)
                    mGuiShowMessage = pLevelGui.PropertyType.GetMethod("ShowMessage", AnyInst, null, new[] { typeof(string), typeof(float) }, null);
            }

            tCustomRaycaster = FindType("Assets.Scripts.XR.UI.InputModules.CustomTrackedDeviceRaycaster");
            if (tCustomRaycaster != null)
            {
                fRaycasterSecondaryCam = tCustomRaycaster.GetField("_secondaryEventCamera", AnyInst);
                pRaycasterIgnoreRev = tCustomRaycaster.GetProperty("ignoreReversedGraphics", AnyInst);
            }
        }

        static object GetActiveXrCameraManager()
        {
            ReflectXr();
            try
            {
                if (pCamMgrInst != null && pCamMgrXr != null)
                {
                    object cm = pCamMgrInst.GetValue(null, null);
                    if (cm != null)
                    {
                        var xr = pCamMgrXr.GetValue(cm, null) as UnityEngine.Object;
                        if (xr != null) return xr;
                    }
                }
                if (fXrCamInst != null)
                {
                    var xr = fXrCamInst.GetValue(null) as UnityEngine.Object;
                    if (xr != null) return xr;
                }
            }
            catch (Exception) { }
            return null;
        }

        // True when SimplePlanes is actively rendering to a VR headset (SP1 VR mode or SimplePlanes VR).
        public static bool HmdActive
        {
            get
            {
                if (VrOverrideForTests.HasValue) return VrOverrideForTests.Value;
                ReflectXr();
                try
                {
                    if (pGameInstance != null && pXrDevMgr != null && pXrHmdActive != null)
                    {
                        object game = pGameInstance.GetValue(null, null);
                        object dm = game != null ? pXrDevMgr.GetValue(game, null) : null;
                        if (dm != null)
                        {
                            object active = pXrHmdActive.GetValue(dm, null);
                            if (active is bool && (bool)active) return true;
                        }
                    }
                    object xrMgr = GetActiveXrCameraManager();
                    if (xrMgr != null && pXrCamEnabled != null)
                    {
                        object en = pXrCamEnabled.GetValue(xrMgr, null);
                        if (en is bool && (bool)en) return true;
                    }
                }
                catch (Exception) { }
                try { return XRSettings.isDeviceActive; } catch (Exception) { return false; }
            }
        }

        // XR-safe main world camera (fixes CameraManagerScript.MainCamera returning the disabled flat camera in VR).
        public static Camera ActiveMainCamera
        {
            get
            {
                if (VrCameraOverrideForTests != null) return VrCameraOverrideForTests;
                ReflectXr();
                try
                {
                    object xrMgr = GetActiveXrCameraManager();
                    if (xrMgr != null && pXrCamEnabled != null && pXrCamMain != null)
                    {
                        object en = pXrCamEnabled.GetValue(xrMgr, null);
                        if (en is bool && (bool)en)
                        {
                            var xrMain = pXrCamMain.GetValue(xrMgr, null) as Camera;
                            if (xrMain != null) return xrMain;
                        }
                    }
                    if (pCamMgrInst != null && pCamMgrMain != null)
                    {
                        object cm = pCamMgrInst.GetValue(null, null);
                        if (cm != null)
                        {
                            var flatMain = pCamMgrMain.GetValue(cm, null) as Camera;
                            if (flatMain != null && flatMain.isActiveAndEnabled) return flatMain;
                        }
                    }
                }
                catch (Exception) { }
                return Camera.main;
            }
        }

        // XR close-range cockpit camera (PlaneCamera in flight avoids 100 m near-clip at high altitude).
        public static Camera ActivePlaneCamera
        {
            get
            {
                if (VrCameraOverrideForTests != null) return VrCameraOverrideForTests;
                ReflectXr();
                try
                {
                    object xrMgr = GetActiveXrCameraManager();
                    if (xrMgr != null && pXrCamEnabled != null && pXrCamPlane != null)
                    {
                        object en = pXrCamEnabled.GetValue(xrMgr, null);
                        if (en is bool && (bool)en)
                        {
                            var planeCam = pXrCamPlane.GetValue(xrMgr, null) as Camera;
                            if (planeCam != null && planeCam.isActiveAndEnabled) return planeCam;
                        }
                    }
                }
                catch (Exception) { }
                return ActiveMainCamera;
            }
        }

        // Cockpit seat anchor (FlightXRRigManager.transform in Flight, else XR camera offset parent).
        public static Transform XrRigAnchor(out bool isFlightCockpit)
        {
            isFlightCockpit = false;
            ReflectXr();
            try
            {
                if (pFlightRigInst != null)
                {
                    var rig = pFlightRigInst.GetValue(null, null) as Component;
                    if (rig != null && rig.gameObject.activeInHierarchy)
                    {
                        isFlightCockpit = true;
                        return rig.transform;
                    }
                }
            }
            catch (Exception) { }
            Camera cam = ActiveMainCamera;
            return cam != null ? cam.transform.parent : null;
        }

        // Displays a message through SimplePlanes's native VR HUD message system (XrUiScript in VR, NGUI in flat).
        public static bool ShowVrMessage(string text, float duration = 4f)
        {
            if (string.IsNullOrEmpty(text)) return false;
            ReflectXr();
            if (pLevelCur == null || pLevelGui == null || mGuiShowMessage == null) return false;
            try
            {
                object lvl = pLevelCur.GetValue(null, null);
                object gui = lvl != null ? pLevelGui.GetValue(lvl, null) : null;
                if (gui == null) return false;
                mGuiShowMessage.Invoke(gui, new object[] { text, duration });
                return true;
            }
            catch (Exception) { return false; }
        }

        internal static void AttachVrRaycaster(Canvas canvas, Camera secondaryCam)
        {
            if (canvas == null) return;
            ReflectXr();
            if (tCustomRaycaster != null)
            {
                try
                {
                    Component rc = canvas.GetComponent(tCustomRaycaster);
                    if (rc == null) rc = canvas.gameObject.AddComponent(tCustomRaycaster);
                    if (fRaycasterSecondaryCam != null && secondaryCam != null && secondaryCam != canvas.worldCamera)
                        fRaycasterSecondaryCam.SetValue(rc, secondaryCam);
                    if (pRaycasterIgnoreRev != null && pRaycasterIgnoreRev.CanWrite)
                        pRaycasterIgnoreRev.SetValue(rc, true, null);
                    return;
                }
                catch (Exception e) { Debug.Log("[SgModUi] CustomTrackedDeviceRaycaster setup failed: " + e.Message); }
            }
            if (canvas.GetComponent<GraphicRaycaster>() == null)
                canvas.gameObject.AddComponent<GraphicRaycaster>();
        }

        static bool uiReflected;
        static PropertyInfo pWidgetDepth, pGameInstance, pUiInfo;
        static MethodInfo mSetInteracting;
        static UnityEngine.Object uiInfo;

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

        public static bool HideModUi { get { return DialogOpen; } }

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

        public static bool Pressed(KeyCode k) { return k != KeyCode.None && Input.GetKeyDown(k) && !((k==KeyCode.Insert || k==KeyCode.F8) && ModUi2.Connected); }

        public static KeyCode Parse(string v)
        {
            v = (v ?? "").Trim();
            if (v.Length == 0 || v.Equals("none", StringComparison.OrdinalIgnoreCase)) return KeyCode.None;
            return (KeyCode)Enum.Parse(typeof(KeyCode), v, true);
        }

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

    internal static class GameKeyboard
    {
        static int typingFrame = -100;
        static bool disabledByUs, resolved, failed, warned;
        static PropertyInfo pControllers, pKeyboard, pEnabled;

        public static void MarkTyping() { typingFrame = Time.frameCount; }

        public static bool IsTyping { get { return Time.frameCount - typingFrame <= 2; } }

        public static void Update() { Apply(IsTyping); }

        const string LockKey = "Segrene.ModUI.Keyboard.v1";
        static readonly object token = new object();
        static HashSet<object> owners;
        static HashSet<object> Owners()
        {
            if (owners != null) return owners;
            owners = AppDomain.CurrentDomain.GetData(LockKey) as HashSet<object>;
            if (owners == null)
            {
                owners = new HashSet<object>();
                AppDomain.CurrentDomain.SetData(LockKey, owners);
            }
            return owners;
        }

        static bool LegacyOwner()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var local = typeof(GameKeyboard);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == local.Assembly || assembly.IsDynamic) continue;
                try
                {
                    var other = assembly.GetType(local.FullName, false);
                    if (other == null || other.GetField("LockKey", flags) != null) continue;
                    var owns = other.GetField("disabledByUs", flags);
                    if (owns != null && owns.FieldType == typeof(bool) && (bool)owns.GetValue(null)) return true;
                }
                catch (Exception) { }
            }
            return false;
        }

        public static void Apply(bool locked)
        {
            if (locked)
            {

                if (SetEnabled(false) && !disabledByUs)
                {
                    Owners().Add(token);
                    disabledByUs = true;
                }
            }
            else if (disabledByUs)
            {

                if (owners.Count == 1 && !LegacyOwner() && !SetEnabled(true)) return;
                owners.Remove(token);
                disabledByUs = false;
            }
        }

        public static void Release()
        {
            Apply(false);
            if (disabledByUs) Apply(false);
            typingFrame = -100;
        }

        static bool SetEnabled(bool on)
        {
            if (failed && !on) return false;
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
                if (!on && pEnabled.CanRead && !(bool)pEnabled.GetValue(kb, null))
                    return Owners().Count != 0;
                pEnabled.SetValue(kb, on, null);
                return true;
            }
            catch (Exception e)
            {

                pKeyboard = pEnabled = null;
                if (!warned) Debug.Log("[SgModUi] keyboard lock failed: " + e.Message);
                warned = true;
                return false;
            }
        }
    }

    // ------------------------------------------------------------------ cfg

    internal static class Cfg
    {
        public static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public static string Header(string modName, string version, string note)
        {
            return "# " + modName + " " + version + " settings. " + note;
        }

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

        public static Vector2 ButtonPos(string s)
        {
            var v = V2(s);
            return v.x < 0f || v.y < 0f ? new Vector2(-1f, -1f) : new Vector2(Mathf.Clamp01(v.x), Mathf.Clamp01(v.y));
        }

        public static string KeyName(KeyCode k) { return k == KeyCode.None ? "None" : k.ToString(); }
    }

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

    // ------------------------------------------------------------------ Kit 1.7 VR WorldSpace uGUI Backend (Zero MonoBehaviours)

    internal static class VrUiTheme
    {
        public const int FontSizeNormal = 16;
        public const int FontSizeSmall = 14;
        public const int FontSizeTitle = 17;

        public static readonly Color PanelBg = new Color(0.06f, 0.08f, 0.11f, 0.94f);
        public static readonly Color PanelBorder = new Color(0.20f, 0.27f, 0.36f, 0.95f);
        public static readonly Color TitleBg = new Color32(25, 53, 52, 255);
        public static readonly Color ButtonBg = new Color32(36, 60, 58, 255);
        public static readonly Color ButtonHover = new Color32(73, 115, 101, 255);
        public static readonly Color ButtonPressed = new Color32(18, 41, 38, 255);
        public static readonly Color ButtonSelectedBg = new Color32(25, 80, 72, 255);
        public static readonly Color ButtonOffBg = new Color32(34, 44, 44, 255);
        public static readonly Color ToggleRowBg = new Color32(23, 40, 39, 255);
        public static readonly Color FoldBg = new Color32(34, 61, 57, 255);
        public static readonly Color CloseBtnBg = new Color32(101, 64, 43, 255);
        public static readonly Color ScrollBg = new Color32(9, 19, 17, 255);
        public static readonly Color TrackBg = new Color32(53, 74, 70, 255);
        public static readonly Color FillBg = new Color32(101, 220, 192, 255);
        public static readonly Color HandleBg = new Color32(224, 255, 243, 255);
        public static readonly Color InputBg = new Color32(10, 23, 22, 255);
        public static readonly Color ToastBg = new Color32(19, 35, 31, 255);
        // Kit 1.8 tablet
        public static readonly Color TabletBezel = new Color32(17, 26, 24, 255);
        public static readonly Color TabletEdge = new Color32(80, 99, 90, 255);
        public static readonly Color TabletBack = new Color32(39, 50, 44, 255);
        public static readonly Color ScreenBg = new Color32(10, 22, 21, 255);
        public static readonly Color ScreenPanelBg = new Color32(14, 27, 27, 255);

        public static readonly Color Amber = new Color32(255, 200, 112, 255);
        static Font cachedFont;
        static Sprite cachedWhiteSprite;

        public static Font Font
        {
            get
            {
                if (cachedFont != null) return cachedFont;
                try { cachedFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (Exception) { }
                if (cachedFont == null) { try { cachedFont = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch (Exception) { } }
                if (cachedFont == null) { try { cachedFont = Font.CreateDynamicFontFromOSFont("Arial", 16); } catch (Exception) { } }
                return cachedFont;
            }
        }

        public static Sprite WhiteSprite
        {
            get
            {
                if (cachedWhiteSprite != null) return cachedWhiteSprite;
                var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                var cols = new Color[16];
                for (int i = 0; i < cols.Length; i++) cols[i] = Color.white;
                tex.SetPixels(cols);
                tex.Apply(false, true);
                cachedWhiteSprite = Sprite.Create(tex, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f));
                cachedWhiteSprite.hideFlags = HideFlags.HideAndDontSave;
                return cachedWhiteSprite;
            }
        }

        public static int ResolveUiLayer(Camera renderCam)
        {
            int ws = LayerMask.NameToLayer("WorldSpaceUI");
            if (ws >= 0 && (renderCam == null || (renderCam.cullingMask & (1 << ws)) != 0)) return ws;
            int ui = LayerMask.NameToLayer("UI");
            if (ui >= 0 && (renderCam == null || (renderCam.cullingMask & (1 << ui)) != 0)) return ui;
            return 0;
        }

        public static void DestroyObj(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        public static void SetLayerRecursive(GameObject go, int layer)
        {
            if (go == null) return;
            go.layer = layer;
            Transform t = go.transform;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursive(t.GetChild(i).gameObject, layer);
        }

        public static ColorBlock MakeButtonColors(Color baseCol)
        {
            var cb = ColorBlock.defaultColorBlock;
            cb.normalColor = baseCol;
            cb.highlightedColor = Color.Lerp(baseCol, ButtonHover, 0.55f);
            cb.pressedColor = Color.Lerp(baseCol, ButtonPressed, 0.65f);
            cb.selectedColor = cb.highlightedColor;
            cb.disabledColor = new Color(baseCol.r * 0.6f, baseCol.g * 0.6f, baseCol.b * 0.6f, 0.55f);
            cb.colorMultiplier = 1f;
            cb.fadeDuration = 0.06f;
            return cb;
        }

        public static GameObject CreateUiObject(string name, Transform parent, int layer)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = layer;
            go.transform.SetParent(parent, false);
            return go;
        }

        public static Image AddBg(GameObject go, Color color, bool raycast)
        {
            var img = go.AddComponent<Image>();
            img.sprite = WhiteSprite;
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        public static Text AddText(Transform parent, string text, int fontSize, Color color, TextAnchor align, bool bold, int layer)
        {
            var go = CreateUiObject("Text", parent, layer);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(6f, 2f);
            rt.offsetMax = new Vector2(-6f, -2f);
            var t = go.AddComponent<Text>();
            t.font = Font;
            t.text = text ?? "";
            t.fontSize = fontSize;
            t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            t.color = color;
            t.alignment = align;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        public static Button CreateButton(Transform parent, string name, string label, int fontSize, Color bg, Color textCol, TextAnchor align, bool bold, int layer, out Image bgImg, out Text txt)
        {
            var go = CreateUiObject(name, parent, layer);
            bgImg = AddBg(go, Color.white, true);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = bgImg;
            btn.transition = Selectable.Transition.ColorTint;
            btn.colors = MakeButtonColors(bg);
            txt = AddText(go.transform, label, fontSize, textCol, align, bold, layer);
            // Profile names and localized game view names may exceed their cell.
            txt.supportRichText = false;
            txt.resizeTextForBestFit = true;
            txt.resizeTextMinSize = 10;
            txt.resizeTextMaxSize = fontSize;
            txt.verticalOverflow = VerticalWrapMode.Truncate;
            return btn;
        }

        // Attaches 3D WorldSpace drag-to-move onto a title/header Graphic using EventTrigger (zero MonoBehaviours).
        public static void AttachDragMove(GameObject handleGo, Transform moveTarget)
        {
            if (handleGo == null || moveTarget == null) return;
            var trigger = handleGo.GetComponent<EventTrigger>();
            if (trigger == null) trigger = handleGo.AddComponent<EventTrigger>();
            Vector3 grabOffset = Vector3.zero;
            bool dragging = false;

            var onBegin = new EventTrigger.Entry { eventID = EventTriggerType.BeginDrag };
            onBegin.callback.AddListener(data =>
            {
                var ped = data as PointerEventData;
                if (ped == null || !ped.pointerCurrentRaycast.isValid) return;
                grabOffset = moveTarget.position - ped.pointerCurrentRaycast.worldPosition;
                dragging = true;
            });
            trigger.triggers.Add(onBegin);

            var onDrag = new EventTrigger.Entry { eventID = EventTriggerType.Drag };
            onDrag.callback.AddListener(data =>
            {
                if (!dragging) return;
                var ped = data as PointerEventData;
                if (ped == null || !ped.pointerCurrentRaycast.isValid) return;
                Vector3 nextPos = ped.pointerCurrentRaycast.worldPosition + grabOffset;
                Camera cam = GameUi.ActiveMainCamera;
                if (cam != null)
                {
                    Vector3 eye = cam.transform.position;
                    Vector3 delta = nextPos - eye;
                    float dist = delta.magnitude;
                    if (dist < 0.35f) nextPos = eye + (dist > 0.001f ? delta / dist : cam.transform.forward) * 0.35f;
                    else if (dist > 2.2f) nextPos = eye + (delta / dist) * 2.2f;
                    Vector3 look = nextPos - eye;
                    if (look.sqrMagnitude > 0.001f)
                    {
                        Vector3 up = moveTarget.parent != null ? moveTarget.parent.up : Vector3.up;
                        moveTarget.rotation = Quaternion.LookRotation(look.normalized, up);
                    }
                }
                moveTarget.position = nextPos;
            });
            trigger.triggers.Add(onDrag);

            var onEnd = new EventTrigger.Entry { eventID = EventTriggerType.EndDrag };
            onEnd.callback.AddListener(data => { dragging = false; });
            trigger.triggers.Add(onEnd);
        }

        public static void ConfigureWorldCanvas(GameObject canvasGo, Camera renderCam, Camera mainCam, int sortingOrder)
        {
            var canvas = canvasGo.GetComponent<Canvas>();
            if (canvas == null) canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = renderCam;
            canvas.sortingOrder = sortingOrder;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            if (scaler == null) scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 3f;   // Kit 1.8: sharper text when the tablet is held close

            GameUi.AttachVrRaycaster(canvas, mainCam);
        }

        public static void StepScrollRect(ScrollRect sr, float deltaViewportFraction)
        {
            if (sr == null || sr.content == null || sr.viewport == null) return;
            float contentH = sr.content.rect.height;
            float viewH = sr.viewport.rect.height;
            float overflow = contentH - viewH;
            if (overflow <= 1f) { sr.verticalNormalizedPosition = 1f; return; }
            float stepNorm = (viewH * Mathf.Abs(deltaViewportFraction)) / overflow;
            float next = sr.verticalNormalizedPosition + (deltaViewportFraction >= 0f ? stepNorm : -stepNorm);
            sr.verticalNormalizedPosition = Mathf.Clamp01(next);
        }

        public static ScrollRect BuildScrollBox(
            Transform parent, string name, int layer,
            out RectTransform viewportRt, out RectTransform contentRt,
            out GameObject railGo, out Scrollbar scrollbar)
        {
            var boxGo = CreateUiObject(name, parent, layer);
            AddBg(boxGo, ScrollBg, false);
            var hlg = boxGo.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f;
            hlg.padding = new RectOffset(3, 3, 3, 3);
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            // Viewport
            var vpGo = CreateUiObject("Viewport", boxGo.transform, layer);
            var vpLe = vpGo.AddComponent<LayoutElement>();
            vpLe.flexibleWidth = 1f;
            vpLe.flexibleHeight = 1f;
            // Subtle nearly-transparent raycast target so drag-scrolling works even on empty space inside viewport.
            AddBg(vpGo, new Color(0f, 0f, 0f, 0.01f), true);
            vpGo.AddComponent<RectMask2D>();
            viewportRt = vpGo.GetComponent<RectTransform>();

            // Content
            var contentGo = CreateUiObject("Content", vpGo.transform, layer);
            contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = new Vector2(0f, 0f);
            var contentVlg = contentGo.AddComponent<VerticalLayoutGroup>();
            contentVlg.spacing = 4f;
            contentVlg.padding = new RectOffset(2, 2, 2, 2);
            contentVlg.childControlWidth = true;
            contentVlg.childControlHeight = true;
            contentVlg.childForceExpandWidth = true;
            contentVlg.childForceExpandHeight = false;
            var contentFitter = contentGo.AddComponent<ContentSizeFitter>();
            contentFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            contentFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Right VR scroll rail: [▲] + draggable Scrollbar + [▼] (works in SP1 Flight where thumbstick scroll is null!)
            railGo = CreateUiObject("ScrollRail", boxGo.transform, layer);
            var railLe = railGo.AddComponent<LayoutElement>();
            railLe.minWidth = 28f;
            railLe.preferredWidth = 28f;
            railLe.flexibleWidth = 0f;
            var railVlg = railGo.AddComponent<VerticalLayoutGroup>();
            railVlg.spacing = 3f;
            railVlg.childControlWidth = true;
            railVlg.childControlHeight = true;
            railVlg.childForceExpandWidth = true;
            railVlg.childForceExpandHeight = false;

            Image upImg, dnImg;
            Text upTxt, dnTxt;
            var upBtn = CreateButton(railGo.transform, "BtnUp", "^", FontSizeNormal, ButtonBg, Color.white, TextAnchor.MiddleCenter, true, layer, out upImg, out upTxt);
            var upLe = upBtn.gameObject.AddComponent<LayoutElement>();
            upLe.minHeight = 26f;
            upLe.preferredHeight = 26f;

            var sbGo = CreateUiObject("Scrollbar", railGo.transform, layer);
            var sbLe = sbGo.AddComponent<LayoutElement>();
            sbLe.flexibleHeight = 1f;
            sbLe.minHeight = 24f;
            AddBg(sbGo, TrackBg, true);
            var slideArea = CreateUiObject("SlidingArea", sbGo.transform, layer);
            var slideRt = slideArea.GetComponent<RectTransform>();
            slideRt.anchorMin = Vector2.zero;
            slideRt.anchorMax = Vector2.one;
            slideRt.offsetMin = new Vector2(3f, 3f);
            slideRt.offsetMax = new Vector2(-3f, -3f);
            var handleGo = CreateUiObject("Handle", slideArea.transform, layer);
            var handleRt = handleGo.GetComponent<RectTransform>();
            handleRt.anchorMin = Vector2.zero;
            handleRt.anchorMax = Vector2.one;
            handleRt.offsetMin = Vector2.zero;
            handleRt.offsetMax = Vector2.zero;
            var handleImg = AddBg(handleGo, Color.white, true);

            scrollbar = sbGo.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.handleRect = handleRt;
            scrollbar.targetGraphic = handleImg;
            scrollbar.colors = MakeButtonColors(FillBg);
            scrollbar.SetValueWithoutNotify(1f);

            var dnBtn = CreateButton(railGo.transform, "BtnDown", "v", FontSizeNormal, ButtonBg, Color.white, TextAnchor.MiddleCenter, true, layer, out dnImg, out dnTxt);
            var dnLe = dnBtn.gameObject.AddComponent<LayoutElement>();
            dnLe.minHeight = 26f;
            dnLe.preferredHeight = 26f;

            var sr = boxGo.AddComponent<ScrollRect>();
            sr.viewport = viewportRt;
            sr.content = contentRt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.inertia = true;
            sr.decelerationRate = 0.135f;
            sr.scrollSensitivity = 36f;
            sr.verticalScrollbar = scrollbar;
            sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;

            upBtn.onClick.AddListener(() => StepScrollRect(sr, 0.35f));
            dnBtn.onClick.AddListener(() => StepScrollRect(sr, -0.35f));
            return sr;
        }
    }

    // Kit 1.8: shared VR mod tablet (kneeboard style). Every mod assembly finds the same scene objects by name,
    // so all mods share one tablet: each ScreenButton is a tab, each ModWindow fills the screen while its tab is selected.
    // Scene layout (anchor = FlightXRRigManager in flight, else the XR camera's parent):
    //   SgModUi_VrTabletRoot          always active, identity under the anchor (found with GameObject.Find)
    //     State                       inactive; child names hold the shared state: "Hidden", "Sel_07", "Info=..."
    //     Dock                        inactive; its local pose is the docked tablet pose
    //     Pill                        small "MOD TABLET" canvas at the dock, shown while the tablet is hidden
    //     SgModUi_VrTablet            the tablet; in flight also a disabled KneeboardScript + kinematic Rigidbody (hand grip)
    //       BackPlate                 canvas facing backwards (the front canvases are switched off when seen from behind)
    //       Frame                     canvas: Header (drag bar, Dock, Hide), DisplayKeys, Screen/Home/Directory, Toast
    //       GripVolume, GripTarget    flight only: trigger box registered in PosedGripScript.ColliderLookup
    //       SgModUi_VrWin_<id>        one canvas per mod window over the screen area; its Panel is active only while selected
    // Button listeners only use the transforms they captured, so they work no matter which assembly built the tablet.
    internal static class VrTabletShared
    {
        public const string RootName = "SgModUi_VrTabletRoot";
        public const string TabletName = "SgModUi_VrTablet";
        public const string WindowPrefix = "SgModUi_VrWin_";
        public const string TabPrefix = "Tab_";
        const string SelPrefix = "Sel_";
        const string InfoPrefix = "Info=";
        const string HiddenFlag = "Hidden";
        const string GripVolumeName = "GripVolume";

        // Landscape body, 41.1 x 30.1 cm at normal scale. The side rails leave
        // nearly the full height available to the original settings layout.
        public const float MetersPerPixel = 0.00048f;
        public const float FrameW = 856f, FrameH = 628f;
        public const float ScreenW = 692f, ScreenH = 522f;
        public const float ScreenTop = 68f, Inset = (FrameW - ScreenW) * 0.5f;
        const float HeaderTop = 20f, HeaderH = 42f, ToastTop = 594f, ToastH = 23f;
        const float PillW = 200f, PillH = 56f;
        const float GripDepth = 0.04f;

        // Screen area centre in tablet space (frame canvas origin is its centre), slightly in front of the frame.
        public static Vector3 ScreenLocalPosition
        {
            get { return new Vector3(0f, (FrameH * 0.5f - ScreenTop - ScreenH * 0.5f) * MetersPerPixel, -0.0006f); }
        }

        const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        // Per-assembly cache of the shared scene objects
        static GameObject root;
        static Transform tablet, tabRow, state, dock, pill, home, displayKeys, scrollKeys;
        static Text toastText;
        static Canvas frameCanvas, backCanvas, pillCanvas, dimCanvas;
        static int layer = -1;
        static readonly List<Canvas> canvases = new List<Canvas>(10);
        static int facingFrame = -1;

        public static Transform Tablet { get { return Valid() ? tablet : null; } }
        public static Transform TabRow { get { return Valid() ? tabRow : null; } }
        // Every mod has its own assembly. This shared scene flag also survives
        // construction in a different order (a weather mod can own the frame).
        public static bool ModPage { get { return displayKeys != null && displayKeys.gameObject.activeSelf; } }
        public static void ShowMods(bool visible)
        {
            if (!Valid() || displayKeys == null || scrollKeys == null) return;
            SetActive(displayKeys.gameObject, visible);
            SetActive(scrollKeys.gameObject, visible);
            Refresh();
        }

        // 416 px of usable height: five 78 px entries and four 6 px gaps.
        // Recompute only when membership changes, even on a hidden page.
        public static void DirectoryChanged()
        {
            if (!Valid() || tabRow == null) return;
            int count = 0;
            for (int i = 0; i < tabRow.childCount; i++)
                if (tabRow.GetChild(i).gameObject.activeSelf) count++;
            var rail = home.Find("Directory/ScrollRail");
            SetActive(rail.gameObject, count > 5);
            var heading = home.Find("Heading/Count").GetComponent<Text>();
            heading.text = "MOD SETTINGS   /   " + count.ToString("D2", CultureInfo.InvariantCulture);
        }

        public static int RootId { get { return Valid() ? root.GetInstanceID() : 0; } }
        public static bool Hidden { get { return Valid() && state.Find(HiddenFlag) != null; } }

        static bool Valid() { return root != null && root.name == RootName && tablet != null && state != null; }

        // Finds or builds the tablet for the current VR seat. false when there is no XR camera yet.
        public static bool Ensure(out int uiLayer)
        {
            Camera mainCam = GameUi.ActiveMainCamera;
            Camera renderCam = GameUi.ActivePlaneCamera;
            if (renderCam == null) renderCam = mainCam;
            uiLayer = VrUiTheme.ResolveUiLayer(renderCam);
            bool isFlight;
            Transform anchor = GameUi.XrRigAnchor(out isFlight);

            if (!Valid()) Rebind();
            if (Valid() && root.transform.parent != anchor)
            {
                // A new flight rig, or leaving the cockpit: build a fresh tablet for the new seat.
                Kill(root);
                Unbind();
            }
            if (!Valid())
            {
                if (mainCam == null && anchor == null) return false;
                Create(anchor, isFlight, renderCam, mainCam, uiLayer);
            }
            if (frameCanvas != null && frameCanvas.worldCamera != renderCam)
            {
                frameCanvas.worldCamera = renderCam;
                if (backCanvas != null) backCanvas.worldCamera = renderCam;
                if (dimCanvas != null) dimCanvas.worldCamera = renderCam;
                if (pillCanvas != null) pillCanvas.worldCamera = renderCam;
            }
            if (layer != uiLayer)
            {
                layer = uiLayer;
                SetLayerKeepGrip(root, uiLayer);
            }
            return Valid();
        }

        // ---- shared state

        // Each mod embeds its own copy of the kit. Two independent DLLs can
        // use the same desktop slot without selecting each other's windows.
        static readonly string LocalSelection = SelPrefix + Guid.NewGuid().ToString("N") + "_";

        public static int Selected
        {
            get
            {
                Transform t = Valid() ? FindStateChild(SelPrefix) : null;
                int v;
                if (t != null && t.name.StartsWith(LocalSelection, StringComparison.Ordinal)
                    && int.TryParse(t.name.Substring(LocalSelection.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
                return -1;
            }
        }

        public static void Select(int slot)
        {
            if (!Valid()) return;
            string name = slot < 0 ? SelPrefix : LocalSelection + slot.ToString("D2", CultureInfo.InvariantCulture);
            Transform t = FindStateChild(SelPrefix);
            if (t != null) { if (t.name != name) t.name = name; }
            else AddStateChild(state, name);
        }

        public static void ClearSelectionIf(int slot)
        {
            if (Valid() && Selected == slot) Select(-1);
        }

        // Back to the dock pose (and out of hiding). ScreenButton.ResetPosition calls this in VR.
        public static void Dock()
        {
            if (!Valid()) Rebind();
            if (!Valid()) return;
            DockNow(tablet, dock, state);
            Refresh();
        }

        public static void SetToastText(string text)
        {
            if (!Valid()) Rebind();
            if (toastText != null) toastText.text = text ?? "";
        }

        public static void ClearToastIfMatching(string text)
        {
            if (toastText != null && toastText.text == text) toastText.text = "";
        }

        // Called by every tab and window sync: shows the tablet (or the pill while hidden) when any mod has a tab or an open window,
        // shows the mod list when no window is on the screen, and swaps to the back plate when the tablet is seen from behind.
        public static void Refresh()
        {
            if (!Valid()) return;
            bool any = AnyActiveChild(tabRow, TabPrefix) || AnyActiveChild(tablet, WindowPrefix);
            bool hidden = state.Find(HiddenFlag) != null;
            SetActive(tablet.gameObject, any && !hidden);
            if (pill != null) SetActive(pill.gameObject, any && hidden && PlacePill());
            if (home != null) SetActive(home.gameObject, ModPage && !AnyWindowShown());
            UpdateFacing();
        }

        public static void CleanupIfEmpty(GameObject removing)
        {
            if (!Valid()) return;
            if (HasChildExcept(tabRow, TabPrefix, removing) || HasChildExcept(tablet, WindowPrefix, removing)) return;
            Kill(root);
            Unbind();
        }

        public static string Describe()
        {
            if (!Valid()) Rebind();
            if (!Valid()) return "VR tablet: none";
            var sb = new StringBuilder("VR tablet: anchor=");
            Transform a = root.transform.parent;
            sb.Append(a != null ? a.name : "(scene root)");
            sb.Append(", shown=").Append(tablet.gameObject.activeSelf).Append(", hidden=").Append(Hidden).Append(", local tab=").Append(Selected);
            sb.Append(", pose=").Append(Fmt(tablet.localPosition)).Append(" rot ").Append(Fmt(tablet.localEulerAngles));
            sb.Append(", scale=").Append(tablet.lossyScale.x.ToString("0.###", CultureInfo.InvariantCulture));
            if (dock != null) sb.Append(", dock=").Append(Fmt(dock.localPosition));
            if (pill != null) sb.Append(", button=").Append(!pill.gameObject.activeSelf ? "off" : pillAboveMenu ? "above the VR menu" : "at the dock");
            Transform info = FindStateChild(InfoPrefix);
            if (info != null) sb.Append(", ").Append(info.name.Substring(InfoPrefix.Length));
            return sb.ToString();
        }

        // ---- binding

        static void Rebind()
        {
            Unbind();
            GameObject found = GameObject.Find(RootName);
            if (found == null) return;
            Bind(found);
            if (!Valid() || tabRow == null)
            {
                // Not a tablet this kit can drive: replace it.
                Kill(found);
                Unbind();
            }
        }

        static void Bind(GameObject r)
        {
            root = r;
            Transform rt = r.transform;
            tablet = rt.Find(TabletName);
            state = rt.Find("State");
            dock = rt.Find("Dock");
            pill = rt.Find("Pill");
            pillCanvas = pill != null ? pill.GetComponent<Canvas>() : null;
            Transform frame = tablet != null ? tablet.Find("Frame") : null;
            frameCanvas = frame != null ? frame.GetComponent<Canvas>() : null;
            Transform dim = tablet != null ? tablet.Find("Dimming") : null;
            dimCanvas = dim != null ? dim.GetComponent<Canvas>() : null;
            Transform back = tablet != null ? tablet.Find("BackPlate") : null;
            backCanvas = back != null ? back.GetComponent<Canvas>() : null;
            displayKeys = frame != null ? frame.Find("DisplayKeys") : null;
            scrollKeys = frame != null ? frame.Find("ScrollKeys") : null;
            home = frame != null ? frame.Find("Screen/Home") : null;
            tabRow = home != null ? home.Find("Directory/Viewport/Content") : null;
            Transform tb = frame != null ? frame.Find("Toast") : null;
            toastText = tb != null ? tb.GetComponentInChildren<Text>(true) : null;
            layer = r.layer;
        }

        static void Unbind()
        {
            root = null;
            tablet = tabRow = state = dock = pill = home = displayKeys = scrollKeys = null;
            toastText = null;
            frameCanvas = backCanvas = pillCanvas = dimCanvas = null;
            layer = -1;
        }

        static void Kill(GameObject r)
        {
            if (r == null) return;
            UnregisterGrip(r);
            r.name = "~" + RootName;   // other assemblies stop treating it as the live tablet this frame
            r.SetActive(false);
            VrUiTheme.DestroyObj(r);
        }

        // ---- building

        static void Create(Transform anchor, bool isFlight, Camera renderCam, Camera mainCam, int uiLayer)
        {
            root = new GameObject(RootName);
            root.layer = uiLayer;
            layer = uiLayer;
            Transform rt = root.transform;
            if (anchor != null) rt.SetParent(anchor, false);
            rt.localPosition = Vector3.zero;
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;

            var stateGo = new GameObject("State");
            stateGo.layer = uiLayer;
            stateGo.transform.SetParent(rt, false);
            stateGo.SetActive(false);
            state = stateGo.transform;

            var dockGo = new GameObject("Dock");
            dockGo.layer = uiLayer;
            dockGo.transform.SetParent(rt, false);
            dockGo.SetActive(false);
            dock = dockGo.transform;

            Type kbType = isFlight ? GameUi.FindType("Assets.Scripts.XR.UI.KneeboardScript") : null;
            Component stockKb = isFlight ? FindStockKneeboard(kbType) : null;
            Vector3 dockPos;
            Quaternion dockRot;
            ComputeDock(anchor, isFlight, mainCam, stockKb, out dockPos, out dockRot);
            dock.localPosition = dockPos;
            dock.localRotation = dockRot;

            var tabletGo = new GameObject(TabletName);
            tabletGo.layer = uiLayer;
            tabletGo.SetActive(false);   // stays inactive while the grip components are added
            tabletGo.transform.SetParent(rt, false);
            tablet = tabletGo.transform;
            tablet.localPosition = dockPos;
            tablet.localRotation = dockRot;
            tablet.localScale = Vector3.one;

            string grip = isFlight ? SetupGrip(tabletGo, kbType, stockKb, uiLayer) : "off (not in the cockpit)";
            bool canGrip = grip.StartsWith("on", StringComparison.Ordinal);

            BuildPill(rt, dockPos, dockRot, renderCam, mainCam, uiLayer);
            BuildBackPlate(renderCam, mainCam, uiLayer);
            BuildFrame(renderCam, mainCam, uiLayer, canGrip);

            string info = "grip " + grip + ", stock kneeboard " + (stockKb != null
                ? Fmt(anchor != null ? anchor.InverseTransformPoint(stockKb.transform.position) : stockKb.transform.position)
                : "not found");
            AddStateChild(state, InfoPrefix + info);
            tabletGo.SetActive(true);
            Debug.Log("[SgModUi] VR tablet created (Kit " + Ui.KitVersion + ", " + (isFlight ? "cockpit" : "menu") + "): dock " + Fmt(dockPos) + ", " + info);
        }

        static void ComputeDock(Transform anchor, bool isFlight, Camera cam, Component stockKb, out Vector3 pos, out Quaternion rot)
        {
            if (isFlight && anchor != null)
            {
                // Rig frame: origin = pilot's eye after recenter, +Z = aircraft forward. Mirror the stock kneeboard to the other thigh.
                Vector3 p = new Vector3(0.28f, -0.42f, 0.32f);
                if (stockKb != null)
                {
                    Vector3 k = anchor.InverseTransformPoint(stockKb.transform.position);
                    bool sane = Mathf.Abs(k.x) > 0.06f && Mathf.Abs(k.x) < 0.8f && k.y > -1f && k.y < 0.2f && k.z > -0.2f && k.z < 1f;
                    if (sane) p = new Vector3(-k.x, k.y, k.z);
                    else if (k.x > 0.06f) p.x = -p.x;
                }
                // Leave clearance for the centre stick when the stock board sits close to the midline.
                if (Mathf.Abs(p.x) < 0.245f) p.x = p.x < 0f ? -0.245f : 0.245f;
                if (p.magnitude < 0.35f) p = p.normalized * 0.35f;
                pos = p;
                rot = Quaternion.LookRotation(p.normalized, Vector3.up);   // canvas front (-Z) faces the eye
                return;
            }
            Vector3 up = anchor != null ? anchor.up : Vector3.up;
            if (cam != null)
            {
                Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, up);
                if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.ProjectOnPlane(cam.transform.up, up);
                if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.forward;
                fwd.Normalize();
                Vector3 right = Vector3.Cross(up, fwd).normalized;
                Vector3 eye = cam.transform.position;
                Vector3 w = eye + fwd * 0.62f - right * 0.24f - up * 0.18f;
                Quaternion wr = Quaternion.LookRotation((w - eye).normalized, up);
                pos = anchor != null ? anchor.InverseTransformPoint(w) : w;
                rot = anchor != null ? Quaternion.Inverse(anchor.rotation) * wr : wr;
                return;
            }
            pos = new Vector3(-0.24f, -0.18f, 0.62f);
            rot = Quaternion.LookRotation(pos.normalized, Vector3.up);
        }

        static void BuildPill(Transform rt, Vector3 dockPos, Quaternion dockRot, Camera renderCam, Camera mainCam, int uiLayer)
        {
            var pillGo = VrUiTheme.CreateUiObject("Pill", rt, uiLayer);
            var prt = pillGo.GetComponent<RectTransform>();
            prt.sizeDelta = new Vector2(PillW, PillH);
            prt.pivot = new Vector2(0.5f, 0.5f);
            prt.localPosition = dockPos;
            prt.localRotation = dockRot;
            prt.localScale = Vector3.one * 0.0006f;
            VrUiTheme.ConfigureWorldCanvas(pillGo, renderCam, mainCam, 49);
            pillCanvas = pillGo.GetComponent<Canvas>();

            Image img;
            Text txt;
            var btn = VrUiTheme.CreateButton(pillGo.transform, "BtnShow", "MOD TABLET", VrUiTheme.FontSizeTitle, VrUiTheme.ButtonSelectedBg,
                Ui.SelectedText, TextAnchor.MiddleCenter, true, uiLayer, out img, out txt);
            Stretch(btn.GetComponent<RectTransform>());
            Transform tab = tablet, dk = dock, st = state, pl = pillGo.transform;
            btn.onClick.AddListener(() =>
            {
                DockNow(tab, dk, st);
                if (tab != null) tab.gameObject.SetActive(true);
                if (pl != null) pl.gameObject.SetActive(false);
                CloseOpenFlightMenu();
            });
            pill = pillGo.transform;
            pillGo.SetActive(false);
        }

        // One small sliced bevel for the housing and keys. No extra shader,
        // scene asset or MonoBehaviour is required in the mod bundle.
        static Sprite bevel;
        static void Bevel(Image img, float density)
        {
            if (bevel == null)
            {
                const int n = 64;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, false)
                    { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                var pixels = new Color32[n * n];
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int a = Mathf.Min(x, n - 1 - x), b = Mathf.Min(y, n - 1 - y);
                    float edge = Mathf.Min(Mathf.Min(a, b), (a + b - 19f) * 0.7071f);
                    float shade = (a < b ? x < 32 : y > 31) ? 1f : 0.54f;
                    float v = edge < 1f ? 0.28f : edge < 4f ? shade : edge < 6f ? 0.74f : 0.88f;
                    pixels[y * n + x] = new Color(v, v, v, Mathf.Clamp01(edge + 0.75f));
                }
                tex.SetPixels32(pixels);
                tex.Apply(false, true);
                bevel = Sprite.Create(tex, new Rect(0, 0, n, n), Vector2.one * 0.5f, 100f, 0,
                    SpriteMeshType.FullRect, Vector4.one * 28f);
                bevel.hideFlags = HideFlags.HideAndDontSave;
            }
            img.sprite = bevel;
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = density;
        }

        public static GameObject Box(Transform parent, string name, float x, float y, float width, float height)
        {
            var go = VrUiTheme.CreateUiObject(name, parent, parent.gameObject.layer);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.up;
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(width, height);
            return go;
        }

        static void Housing(GameObject body, bool front)
        {
            Color rubber = new Color32(42, 48, 45, 255);
            Color shell = new Color32(153, 145, 111, 255);
            Bevel(VrUiTheme.AddBg(body, rubber, true), 0.76f);
            void Plate(string name, float x, float y, float w, float h, Color c, float density)
            {
                var plate = Box(body.transform, name, x, y, w, h);
                var image = VrUiTheme.AddBg(plate, c, false);
                if (density > 0f) Bevel(image, density);
            }
            Plate("Case", 7, 7, FrameW - 14, FrameH - 14, shell, 0.92f);
            for (int i = 0; i < 2; i++)
            {
                float x = i == 0 ? 10 : FrameW - 70;
                Plate("Keybed", x, 60, 60, 508, new Color32(62, 64, 53, 255), 1.6f);
                for (int j = 0; j < 7; j++)
                    Plate("Edge grip", x + (i == 0 ? -9 : 62), 228 + j * 26, 7, 18, rubber, 8);
            }
            Plate("Inset", Inset - 9, 11, ScreenW + 18, FrameH - 18, rubber, 2f);
            Plate("Glass", Inset - 5, 15, ScreenW + 10, FrameH - 26, front ? VrUiTheme.TabletBezel : VrUiTheme.TabletBack, 3f);
            for (int j = 0; j < 2; j++)
            {
                float x = j == 0 ? 30 : FrameW - 46;
                for (int k = 0; k < 2; k++)
                {
                    float y = k == 0 ? 30 : FrameH - 46;
                    Plate("Fastener", x, y, 16, 16, rubber, 4);
                    Plate("Slot", x + 4, y + 7, 8, 2, shell, 0);
                }
                for (int k = 0; k < 4; k++)
                    Plate("Grip", x - 11, 158 + 102 * k, 38, 2, new Color32(46, 46, 38, 255), 0);
            }
            if (front) Plate("Ready", FrameW - 43, 55, 10, 4, VrUiTheme.FillBg, 0);
            else for (int j = 0; j < 8; j++)
                Plate("Rib", 130, 90 + j * 61, FrameW - 260, 10, rubber, 5);
        }

        static void InsetBand(GameObject go)
        {
            var rect = (RectTransform)go.transform;
            rect.offsetMin = new Vector2(Inset, rect.offsetMin.y);
            rect.offsetMax = new Vector2(-Inset, rect.offsetMax.y);
        }

        public static GameObject SideRail(Transform frame, string name, bool right)
        {
            var rail = Box(frame, name, right ? FrameW - 69 : 9, 65, 60, 498);
            var group = rail.AddComponent<VerticalLayoutGroup>();
            group.spacing = 12f;
            group.childAlignment = TextAnchor.MiddleCenter;
            group.childControlHeight = group.childControlWidth = true;
            group.childForceExpandHeight = false;
            group.childForceExpandWidth = true;
            return rail;
        }

        public static Button HardKey(Transform row, string name, string caption, out Text text)
        {
            Image face;
            var key = VrUiTheme.CreateButton(row, name, caption, 15, VrUiTheme.ButtonBg,
                Color.white, TextAnchor.MiddleCenter, true, row.gameObject.layer, out face, out text);
            Bevel(face, 1.55f);
            // Raised rubber cap with two low ribs along its lower lip.
            for (int i = 0; i < 2; i++)
            {
                var rib = Box(key.transform, "Rib", 15, 0, 30, 1.5f);
                var rect = (RectTransform)rib.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0, 0);
                rect.anchoredPosition = new Vector2(15f, 11f + i * 4f);
                VrUiTheme.AddBg(rib, new Color32(3, 14, 13, 120), false);
            }
            text.rectTransform.offsetMin = new Vector2(2f, 3f);
            text.rectTransform.offsetMax = new Vector2(-2f, -3f);
            var size = key.gameObject.AddComponent<LayoutElement>();
            size.minHeight = 36f;
            size.preferredHeight = 90f;
            var dash = Box(key.transform, "Index", 21, 12, 18, 3);
            VrUiTheme.AddBg(dash, new Color32(184, 202, 189, 190), false);
            return key;
        }

        static void ScrollKey(Transform tab, ScrollRect directory, int index)
        {
            if (directory.isActiveAndEnabled)
            {
                ScrollPage(directory, index);
                return;
            }
            for (int i = 0; i < tab.childCount; i++)
            {
                var window = tab.GetChild(i);
                if (!window.name.StartsWith(WindowPrefix, StringComparison.Ordinal)) continue;
                var body = window.Find("Panel/BodyArea");
                if (body == null || !body.gameObject.activeInHierarchy) continue;
                ScrollPage(body.GetComponent<ScrollRect>(), index);
                break;
            }
        }

        static void ScrollPage(ScrollRect sr, int index)
        {
            sr.StopMovement();
            if (index == 0 || index == 3) sr.verticalNormalizedPosition = index == 0 ? 1f : 0f;
            else VrUiTheme.StepScrollRect(sr, index == 1 ? 0.76f : -0.76f);
        }

        static void BuildBackPlate(Camera renderCam, Camera mainCam, int uiLayer)
        {
            var backGo = VrUiTheme.CreateUiObject("BackPlate", tablet, uiLayer);
            var brt = backGo.GetComponent<RectTransform>();
            brt.sizeDelta = new Vector2(FrameW, FrameH);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.localPosition = new Vector3(0f, 0f, 0.012f);
            brt.localRotation = Quaternion.Euler(0f, 180f, 0f);
            brt.localScale = Vector3.one * MetersPerPixel;
            VrUiTheme.ConfigureWorldCanvas(backGo, renderCam, mainCam, 47);
            backCanvas = backGo.GetComponent<Canvas>();
            Housing(backGo, false);
            // BackPlate faces away from the pilot, so local +Z runs towards
            // the front glass. Keep the rim visible even when Frame is culled.
            float w = FrameW * 0.5f, h = FrameH * 0.5f, bevelCut = 25f;
            float depth = brt.localPosition.z / MetersPerPixel;
            Vector2[] rim = {
                new Vector2(-w + bevelCut, h), new Vector2(w - bevelCut, h),
                new Vector2(w, h - bevelCut), new Vector2(w, -h + bevelCut),
                new Vector2(w - bevelCut, -h), new Vector2(-w + bevelCut, -h),
                new Vector2(-w, -h + bevelCut), new Vector2(-w, h - bevelCut)
            };
            for (int i = 0; i < rim.Length; i++)
            {
                Vector3 a = rim[i], b = rim[(i + 1) % rim.Length];
                var edge = VrUiTheme.CreateUiObject("Rim", brt, uiLayer);
                var strip = (RectTransform)edge.transform;
                strip.sizeDelta = new Vector2((b - a).magnitude + 0.5f, depth);
                strip.localPosition = (a + b + Vector3.forward * depth) * 0.5f;
                strip.localRotation = Quaternion.LookRotation(Vector3.Cross(b - a, Vector3.forward), Vector3.forward);
                VrUiTheme.AddBg(edge, i % 2 == 0 ? new Color32(43, 48, 43, 255) : new Color32(61, 65, 54, 255), false);
                var seam = Box(strip, "Seam", 0f, depth * 0.46f, strip.sizeDelta.x, 2f);
                VrUiTheme.AddBg(seam, new Color32(20, 26, 22, 255), false);
            }
            VrUiTheme.AddText(backGo.transform, "SG MOD TABLET", VrUiTheme.FontSizeTitle, new Color(0.45f, 0.52f, 0.6f, 1f), TextAnchor.MiddleCenter, true, uiLayer);
        }

        static void BuildFrame(Camera renderCam, Camera mainCam, int uiLayer, bool canGrip)
        {
            var frameGo = VrUiTheme.CreateUiObject("Frame", tablet, uiLayer);
            var frt = frameGo.GetComponent<RectTransform>();
            frt.sizeDelta = new Vector2(FrameW, FrameH);
            frt.pivot = new Vector2(0.5f, 0.5f);
            frt.localPosition = Vector3.zero;
            frt.localRotation = Quaternion.identity;
            frt.localScale = Vector3.one * MetersPerPixel;
            VrUiTheme.ConfigureWorldCanvas(frameGo, renderCam, mainCam, 48);
            frameCanvas = frameGo.GetComponent<Canvas>();
            Housing(frameGo, true);
            Transform tab = tablet, dk = dock, st = state;

            // Header: drag bar (laser), Dock, Hide
            var header = Band(frameGo.transform, "Header", HeaderTop, HeaderH, uiLayer);
            InsetBand(header);
            var hlg = header.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            var handle = VrUiTheme.CreateUiObject("Handle", header.transform, uiLayer);
            VrUiTheme.AddBg(handle, VrUiTheme.TitleBg, true);
            var handleLe = handle.AddComponent<LayoutElement>();
            handleLe.minWidth = 148f;
            handleLe.flexibleWidth = 1f;
            var gripTitle = VrUiTheme.AddText(handle.transform, "KNEEBOARD", 16, VrUiTheme.Amber, TextAnchor.MiddleLeft, true, uiLayer);
            gripTitle.horizontalOverflow = HorizontalWrapMode.Overflow;
            gripTitle.rectTransform.offsetMin = new Vector2(32f, 2f);
            for (int i = 0; i < 3; i++)
            {
                var rib = VrUiTheme.CreateUiObject("Grip", handle.transform, uiLayer);
                var r = (RectTransform)rib.transform;
                r.anchorMin = r.anchorMax = new Vector2(0f, 0.5f);
                r.anchoredPosition = new Vector2(10f + i * 5f, 0f);
                r.sizeDelta = new Vector2(2f, 14f);
                VrUiTheme.AddBg(rib, VrUiTheme.TabletEdge, false);
            }
            VrUiTheme.AttachDragMove(handle, tab);

            Image img;
            Text txt;
            Text sizeLabel;
            var sizeBtn = VrUiTheme.CreateButton(header.transform, "Size", "100%", 15, VrUiTheme.ButtonBg,
                Color.white, TextAnchor.MiddleCenter, true, uiLayer, out img, out sizeLabel);
            FixedWidth(sizeBtn.gameObject, 74f);
            sizeBtn.onClick.AddListener(() =>
            {
                float factor = tab.localScale.x > 1.05f ? 0.85f : tab.localScale.x < 0.95f ? 1f : 1.15f;
                tab.localScale = Vector3.one * factor;
                sizeLabel.text = Mathf.RoundToInt(factor * 100f) + "%";
            });
            var dockBtn = VrUiTheme.CreateButton(header.transform, "BtnDock", "DOCK", VrUiTheme.FontSizeNormal, VrUiTheme.ButtonBg,
                Color.white, TextAnchor.MiddleCenter, false, uiLayer, out img, out txt);
            FixedWidth(dockBtn.gameObject, 72f);
            dockBtn.onClick.AddListener(() => DockNow(tab, dk, st));

            var hideBtn = VrUiTheme.CreateButton(header.transform, "BtnHide", "HIDE", VrUiTheme.FontSizeNormal, VrUiTheme.CloseBtnBg,
                Color.white, TextAnchor.MiddleCenter, false, uiLayer, out img, out txt);
            FixedWidth(hideBtn.gameObject, 72f);
            hideBtn.onClick.AddListener(() =>
            {
                SetFlag(st, HiddenFlag, true);
                if (tab != null) tab.gameObject.SetActive(false);
                Refresh();   // the MOD TABLET button: above the VR menu in flight, else at the dock
            });

            // The directory and the selected mod take turns using the entire screen.
            var screen = Band(frameGo.transform, "Screen", ScreenTop, ScreenH, uiLayer);
            InsetBand(screen);
            VrUiTheme.AddBg(screen, VrUiTheme.ScreenBg, true);
            home = VrUiTheme.CreateUiObject("Home", screen.transform, uiLayer).transform;
            Stretch((RectTransform)home);
            var heading = Band(home, "Heading", 4f, 46f, uiLayer);
            VrUiTheme.AddBg(heading, VrUiTheme.TitleBg, false);
            var title = VrUiTheme.AddText(heading.transform, "MOD SETTINGS", 20, Color.white, TextAnchor.MiddleLeft, true, uiLayer);
            title.rectTransform.offsetMin = new Vector2(16f, 2f);
            title.name = "Count";
            var level = VrUiTheme.AddText(heading.transform, "", 16, VrUiTheme.Amber, TextAnchor.MiddleRight, true, uiLayer);
            level.rectTransform.offsetMax = new Vector2(-16f, -2f);

            RectTransform viewport, content;
            GameObject rail;
            Scrollbar bar;
            var directory = VrUiTheme.BuildScrollBox(home, "Directory", uiLayer, out viewport, out content, out rail, out bar);
            var area = (RectTransform)directory.transform;
            Stretch(area);
            area.offsetMin = new Vector2(6f, 40f);
            area.offsetMax = new Vector2(-6f, -56f);
            tabRow = content;
            content.GetComponent<VerticalLayoutGroup>().spacing = 6f;
            directory.inertia = false;
            var railSize = rail.GetComponent<LayoutElement>();
            railSize.minWidth = railSize.preferredWidth = 40f;
            foreach (var arrow in rail.GetComponentsInChildren<Button>(true))
                arrow.GetComponent<LayoutElement>().preferredHeight = 40f;
            var tip = Band(home, "Tip", 485f, 34f, uiLayer);
            VrUiTheme.AddText(tip.transform, "Select a mod to open settings. Press LIST to return.", 16,
                VrUiTheme.HandleBg, TextAnchor.MiddleCenter, false, uiLayer);

            var help = VrUiTheme.CreateUiObject("Help", home, uiLayer);
            Stretch((RectTransform)help.transform);
            VrUiTheme.AddBg(help, VrUiTheme.ScreenBg, true);
            BuildHelp(help.transform, canGrip, uiLayer);
            help.SetActive(false);

            // The frame creator owns these listeners, even if another DLL is
            // currently drawing the window or the map.
            displayKeys = SideRail(frameGo.transform, "DisplayKeys", false).transform;
            scrollKeys = SideRail(frameGo.transform, "ScrollKeys", true).transform;
            BuildDisplayKeys(displayKeys, tab, level, renderCam);
            var helpKey = HardKey(displayKeys, "Help", "HELP", out txt);
            void ShowDirectory(bool showHelp)
            {
                Select(-1);
                help.SetActive(showHelp);
                directory.gameObject.SetActive(!showHelp);
                helpKey.colors = VrUiTheme.MakeButtonColors(showHelp ? VrUiTheme.ButtonSelectedBg : VrUiTheme.ButtonBg);
                Refresh();
            }
            helpKey.onClick.AddListener(() => ShowDirectory(!help.activeSelf));
            string[] caps = { "TOP", "UP", "DOWN", "END" };
            for (int i = 0; i < caps.Length; i++)
            {
                int index = i;
                var key = HardKey(scrollKeys, "Key" + i, caps[i], out txt);
                key.onClick.AddListener(() => ScrollKey(tab, directory, index));
            }
            var list = HardKey(scrollKeys, "List", "LIST", out txt);
            txt.color = VrUiTheme.Amber;
            list.onClick.AddListener(() => ShowDirectory(false));

            // Shared toast line
            var toast = Band(frameGo.transform, "Toast", ToastTop, ToastH, uiLayer);
            InsetBand(toast);
            VrUiTheme.AddBg(toast, VrUiTheme.ToastBg, false);
            toastText = VrUiTheme.AddText(toast.transform, "", VrUiTheme.FontSizeSmall, new Color(0.88f, 0.96f, 1f, 1f), TextAnchor.MiddleLeft, false, uiLayer);
            toastText.horizontalOverflow = HorizontalWrapMode.Wrap;
            toastText.verticalOverflow = VerticalWrapMode.Truncate;
        }

        static void BuildDisplayKeys(Transform keys, Transform tab, Text level, Camera renderCam)
        {
            // A non-interactive shade in front of both world canvases preserves
            // map symbols, HUD colours and hit targets. No change to scene exposure.
            var shade = VrUiTheme.CreateUiObject("Dimming", tab, tab.gameObject.layer);
            var rt = (RectTransform)shade.transform;
            rt.sizeDelta = new Vector2(FrameW, FrameH);
            rt.localPosition = new Vector3(0f, 0f, -0.001f);
            rt.localScale = Vector3.one * MetersPerPixel;
            dimCanvas = shade.AddComponent<Canvas>();
            dimCanvas.renderMode = RenderMode.WorldSpace;
            dimCanvas.worldCamera = renderCam;
            dimCanvas.sortingOrder = 61;
            var glass = VrUiTheme.AddBg(shade, Color.black, false);
            Bevel(glass, 0.76f);

            Text label;
            var day = HardKey(keys, "Day", "DAY", out label);
            var night = HardKey(keys, "Night", "NIGHT", out label);
            var brighter = HardKey(keys, "Brighter", "BRT +", out label);
            var darker = HardKey(keys, "Darker", "BRT -", out label);
            int brightness = 100;
            void Apply(int value)
            {
                brightness = Mathf.Clamp(value, 20, 100);
                float light = brightness * 0.01f;
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) light = Mathf.GammaToLinearSpace(light);
                glass.color = new Color(0f, 0f, 0f, 1f - light);
                shade.SetActive(brightness < 100);
                level.text = "BRT   " + brightness + "%";
                day.colors = VrUiTheme.MakeButtonColors(brightness == 100 ? VrUiTheme.ButtonSelectedBg : VrUiTheme.ButtonBg);
                night.colors = VrUiTheme.MakeButtonColors(brightness <= 40 ? VrUiTheme.ButtonSelectedBg : VrUiTheme.ButtonBg);
            }
            day.onClick.AddListener(() => Apply(100));
            night.onClick.AddListener(() => Apply(40));
            brighter.onClick.AddListener(() => Apply(brightness + 10));
            darker.onClick.AddListener(() => Apply(brightness - 10));
            Apply(100);
        }

        static void BuildHelp(Transform parent, bool canGrip, int uiLayer)
        {
            var heading = Band(parent, "Heading", 14f, 40f, uiLayer);
            VrUiTheme.AddText(heading.transform, "KNEEBOARD CONTROLS", 21, VrUiTheme.FillBg, TextAnchor.MiddleCenter, true, uiLayer);
            HomeRow(parent, "LIST", "Return to the mod list. Use the right keys to scroll the list or settings.", 62f, uiLayer);
            HomeRow(parent, "BRT", "DAY and NIGHT set brightness for all pages. Adjust with BRT + and BRT -.", 132f, uiLayer);
            HomeRow(parent, "SIZE", "Tap the percentage to cycle through three tablet sizes.", 202f, uiLayer);
            HomeRow(parent, "MOVE", canGrip ? "Grip with either hand or drag the top bar." : "Point at the top bar and drag.", 272f, uiLayer);
            HomeRow(parent, "DOCK", "Return the tablet to its original position.", 342f, uiLayer);
            HomeRow(parent, "HIDE", "In flight, press B and select MOD TABLET above the ring to bring it back. Outside a flight, use the dock.", 412f, uiLayer, 92f);
        }

        static void HomeRow(Transform parent, string label, string help, float top, int uiLayer, float height = 62f)
        {
            var row = Band(parent, label, top, height, uiLayer);
            VrUiTheme.AddBg(row, VrUiTheme.ToggleRowBg, false);
            var key = VrUiTheme.AddText(row.transform, label, 14, VrUiTheme.Amber, TextAnchor.MiddleLeft, true, uiLayer);
            key.rectTransform.offsetMin = new Vector2(18f, 0f);
            var note = VrUiTheme.AddText(row.transform, help, 15, Color.white, TextAnchor.MiddleLeft, false, uiLayer);
            note.rectTransform.offsetMin = new Vector2(90f, 0f);
            note.rectTransform.offsetMax = new Vector2(-16f, 0f);
        }

        // Bands start with 8 px side margins. InsetBand reserves the two key rails.
        static GameObject Band(Transform parent, string name, float top, float height, int uiLayer)
        {
            var go = VrUiTheme.CreateUiObject(name, parent, uiLayer);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(8f, -(top + height));
            rt.offsetMax = new Vector2(-8f, -top);
            return go;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        static void FixedWidth(GameObject go, float w)
        {
            var le = go.AddComponent<LayoutElement>();
            le.minWidth = w;
            le.preferredWidth = w;
            le.flexibleWidth = 0f;
        }

        static void DockNow(Transform tab, Transform dk, Transform st)
        {
            if (tab == null || dk == null) return;
            tab.localPosition = dk.localPosition;
            tab.localRotation = dk.localRotation;
            SetFlag(st, HiddenFlag, false);
        }

        // ---- MOD TABLET button while the tablet is hidden: above the game's VR menu (B button ring) in flight

        // Tests stand in for the game's FlightMenuScript: return the open menu's root, or null while it is closed.
        // While set, the scene counts as having a VR menu.
        internal static Func<Transform> FlightMenuOverrideForTests;
        internal static int FlightMenuClosesForTests;

        static Type tFlightMenu;
        static PropertyInfo pMenuInstances, pMenuIsOpen;
        static FieldInfo fMenuTooltip;
        static MethodInfo mCloseMenus;
        static bool flightMenuLooked;
        static bool pillAboveMenu;
        static int pillFrame = -1;
        static bool pillShown;
        static readonly List<Graphic> menuGraphics = new List<Graphic>(64);
        static readonly Vector3[] menuCorners = new Vector3[4];

        // The open VR menu (FlightMenuScript.Instances with IsOpen), or null. hasMenu: this scene has one at all.
        static Transform OpenFlightMenu(out bool hasMenu, out Transform exclude, out Component menu)
        {
            hasMenu = false;
            exclude = null;
            menu = null;
            if (FlightMenuOverrideForTests != null)
            {
                hasMenu = true;
                return FlightMenuOverrideForTests();
            }
            if (!flightMenuLooked)
            {
                flightMenuLooked = true;
                tFlightMenu = GameUi.FindType("Assets.Scripts.XR.UI.FlightMenuScript");
                if (tFlightMenu != null)
                {
                    pMenuInstances = tFlightMenu.GetProperty("Instances", AnyStatic);
                    pMenuIsOpen = tFlightMenu.GetProperty("IsOpen", AnyInst);
                    fMenuTooltip = tFlightMenu.GetField("tooltipScript", AnyInst);
                    mCloseMenus = tFlightMenu.GetMethod("CloseMenus", AnyInst, null, Type.EmptyTypes, null);
                }
            }
            if (pMenuInstances == null || pMenuIsOpen == null) return null;
            try
            {
                var list = pMenuInstances.GetValue(null, null) as IEnumerable;
                if (list == null) return null;
                foreach (object o in list)
                {
                    var c = o as Component;
                    if (c == null) continue;
                    hasMenu = true;
                    if (!c.gameObject.activeInHierarchy || !(bool)pMenuIsOpen.GetValue(c, null)) continue;
                    menu = c;
                    var tip = fMenuTooltip != null ? fMenuTooltip.GetValue(c) as Component : null;
                    exclude = tip != null ? tip.transform : null;
                    return c.transform;
                }
            }
            catch (Exception) { }
            return null;
        }

        // Puts the MOD TABLET button where it belongs this frame; false while it should stay out of sight (VR menu closed).
        static bool PlacePill()
        {
            if (pillFrame == Time.frameCount && FlightMenuOverrideForTests == null) return pillShown;
            pillFrame = Time.frameCount;
            bool hasMenu;
            Transform exclude;
            Component menu;
            Transform open = OpenFlightMenu(out hasMenu, out exclude, out menu);
            if (!hasMenu)
            {
                // No VR menu here (main menu, designer): the button waits at the dock.
                pillAboveMenu = false;
                pill.localPosition = dock.localPosition;
                pill.localRotation = dock.localRotation;
                return pillShown = true;
            }
            if (open == null) return pillShown = false;

            // Only the ring buttons determine placement. A decorative background,
            // tooltip or long weapon label can extend far beyond the controls.
            Canvas cv = open.GetComponentInChildren<Canvas>();
            Transform frame = cv != null ? cv.transform : open;
            float minX = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            menuGraphics.Clear();
            open.GetComponentsInChildren(false, menuGraphics);
            // Fall back to visible graphics if this menu has no button targets.
            for (int pass = 0; pass < 2 && maxY == float.MinValue; pass++)
            {
                for (int i = 0; i < menuGraphics.Count; i++)
                {
                    Graphic g = menuGraphics[i];
                    if (g == null || !g.enabled || g.color.a < 0.02f || (exclude != null && g.transform.IsChildOf(exclude))) continue;
                    if (pass == 0 && g.GetComponent<Button>() == null) continue;
                    g.rectTransform.GetWorldCorners(menuCorners);
                    for (int k = 0; k < 4; k++)
                    {
                        Vector3 l = frame.InverseTransformPoint(menuCorners[k]);
                        minX = Mathf.Min(minX, l.x);
                        maxX = Mathf.Max(maxX, l.x);
                        maxY = Mathf.Max(maxY, l.y);
                    }
                }
            }
            menuGraphics.Clear();
            if (maxY == float.MinValue) return pillShown = false;
            Vector3 top = frame.TransformPoint(new Vector3((minX + maxX) * 0.5f, maxY, 0f));
            pill.SetPositionAndRotation(top + frame.up * (0.008f + PillH * 0.5f * 0.0006f), frame.rotation);
            pillAboveMenu = true;
            return pillShown = true;
        }

        // The MOD TABLET button was pressed: close the VR menu it sat above.
        static void CloseOpenFlightMenu()
        {
            pillFrame = -1;
            if (FlightMenuOverrideForTests != null)
            {
                FlightMenuClosesForTests++;
                return;
            }
            bool hasMenu;
            Transform exclude;
            Component menu;
            if (OpenFlightMenu(out hasMenu, out exclude, out menu) == null || menu == null || mCloseMenus == null) return;
            try { mCloseMenus.Invoke(menu, null); }
            catch (Exception e) { Debug.Log("[SgModUi] VR menu close failed: " + e.Message); }
        }

        // ---- hand grip (flight): the game's own kneeboard grip, reused through a disabled KneeboardScript

        static Component FindStockKneeboard(Type kbType)
        {
            if (kbType == null) return null;
            try
            {
                Type fms = GameUi.FindType("Assets.Scripts.XR.UI.FlightMenuScript");
                PropertyInfo pInst = fms != null ? fms.GetProperty("Instances", AnyStatic) : null;
                FieldInfo fKb = fms != null ? fms.GetField("kneeboard", AnyInst) : null;
                var list = pInst != null ? pInst.GetValue(null, null) as IEnumerable : null;
                if (list != null && fKb != null)
                {
                    foreach (object m in list)
                    {
                        var kb = m != null ? fKb.GetValue(m) as Component : null;
                        if (kb != null) return kb;
                    }
                }
                foreach (UnityEngine.Object o in UnityEngine.Object.FindObjectsOfType(kbType, true))
                {
                    var c = o as Component;
                    if (c != null && c.gameObject.name != TabletName) return c;
                }
            }
            catch (Exception e) { Debug.Log("[SgModUi] stock kneeboard lookup failed: " + e.Message); }
            return null;
        }

        static IDictionary GripLookup()
        {
            try
            {
                Type pg = GameUi.FindType("Assets.Scripts.Parts.Modifiers.XR.PosedGripScript");
                PropertyInfo p = pg != null ? pg.GetProperty("ColliderLookup", AnyStatic) : null;
                if (p != null) return p.GetValue(null, null) as IDictionary;
                FieldInfo f = pg != null ? pg.GetField("ColliderLookup", AnyStatic) : null;
                return f != null ? f.GetValue(null) as IDictionary : null;
            }
            catch (Exception) { return null; }
        }

        // FlightHand.GripStart overlaps its grip capsules with gripLayerMask (triggers included) and looks the collider up in
        // PosedGripScript.ColliderLookup, then reads the collider's attachedRigidbody (so the tablet needs a Rigidbody).
        // KneeboardScript then moves its own transform with the hand. Its Start (instructions, map) never runs: it stays disabled.
        static string SetupGrip(GameObject tabletGo, Type kbType, Component stockKb, int uiLayer)
        {
            Behaviour kb = null;
            try
            {
                if (kbType == null) return "off (KneeboardScript not found)";
                FieldInfo fCol = kbType.GetField("_gripCollider", AnyInst);
                FieldInfo fTarget = kbType.GetField("_gripTarget", AnyInst);
                FieldInfo fPose = kbType.GetField("_gripPose", AnyInst);
                PropertyInfo pPose = kbType.GetProperty("Pose", AnyInst);
                IDictionary lookup = GripLookup();
                if (fCol == null || fTarget == null || lookup == null) return "off (grip members not found)";

                object pose = null;
                int gripLayer = -1;
                if (stockKb != null)
                {
                    pose = fPose != null ? fPose.GetValue(stockKb) : null;
                    if (pose == null && pPose != null) pose = pPose.GetValue(stockKb, null);
                    var stockCol = fCol.GetValue(stockKb) as Collider;
                    if (stockCol != null) gripLayer = stockCol.gameObject.layer;
                }
                if (gripLayer < 0) gripLayer = GripLayerFromHands(uiLayer);
                if (gripLayer < 0) return "off (grip layer unknown)";

                var rb = tabletGo.AddComponent<Rigidbody>();
                rb.isKinematic = true;
                rb.useGravity = false;
                rb.interpolation = RigidbodyInterpolation.None;

                // Entirely behind the canvas face so it never blocks the laser, 2 cm wider than the tablet on every side.
                var volGo = new GameObject(GripVolumeName);
                volGo.layer = gripLayer;
                volGo.transform.SetParent(tabletGo.transform, false);
                volGo.transform.localPosition = new Vector3(0f, 0f, 0.001f + GripDepth * 0.5f);
                var box = volGo.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.size = new Vector3(FrameW * MetersPerPixel + 0.04f, FrameH * MetersPerPixel + 0.04f, GripDepth);

                var targetGo = new GameObject("GripTarget");
                targetGo.layer = uiLayer;
                targetGo.transform.SetParent(tabletGo.transform, false);

                kb = tabletGo.AddComponent(kbType) as Behaviour;
                if (kb == null) return "off (could not add KneeboardScript)";
                kb.enabled = false;
                fCol.SetValue(kb, box);
                fTarget.SetValue(kb, targetGo.transform);
                if (pose != null)
                {
                    if (fPose != null) fPose.SetValue(kb, pose);
                    if (pPose != null)
                    {
                        try { pPose.SetValue(kb, pose, null); }
                        catch (Exception)
                        {
                            FieldInfo backing = kbType.GetField("<Pose>k__BackingField", AnyInst);
                            if (backing != null) backing.SetValue(kb, pose);
                        }
                    }
                }
                PruneLookup(lookup, kbType);
                lookup[box] = kb;
                return "on (layer " + gripLayer + (pose != null ? ", stock hand pose)" : ", default hand pose)");
            }
            catch (Exception e)
            {
                // Never leave a half-set KneeboardScript behind (its OnDestroy would remove a null collider).
                if (kb != null) UnityEngine.Object.DestroyImmediate(kb);
                return "off (" + e.GetType().Name + ": " + e.Message + ")";
            }
        }

        static int GripLayerFromHands(int uiLayer)
        {
            try
            {
                Type tRig = GameUi.FindType("Assets.Scripts.XR.FlightXRRigManager");
                Type tHand = GameUi.FindType("Assets.Scripts.XR.FlightHand");
                PropertyInfo pInst = tRig != null ? tRig.GetProperty("Instance", AnyStatic) : null;
                FieldInfo fMask = tHand != null ? tHand.GetField("gripLayerMask", AnyInst) : null;
                var rig = pInst != null ? pInst.GetValue(null, null) as Component : null;
                var hand = rig != null && tHand != null ? rig.GetComponentInChildren(tHand, true) : null;
                if (hand == null || fMask == null) return -1;
                int mask = ((LayerMask)fMask.GetValue(hand)).value;
                for (int i = 1; i < 32; i++)
                    if ((mask & (1 << i)) != 0 && i != uiLayer) return i;
                if ((mask & 1) != 0) return 0;
            }
            catch (Exception) { }
            return -1;
        }

        // Drop entries left by tablets that were destroyed before their KneeboardScript ever woke up.
        static void PruneLookup(IDictionary lookup, Type kbType)
        {
            List<object> dead = null;
            foreach (DictionaryEntry e in lookup)
            {
                var key = e.Key as UnityEngine.Object;
                var val = e.Value as UnityEngine.Object;
                if (key == null && val == null && e.Value != null && e.Value.GetType() == kbType)
                {
                    if (dead == null) dead = new List<object>();
                    dead.Add(e.Key);
                }
            }
            if (dead != null) foreach (object k in dead) lookup.Remove(k);
        }

        static void UnregisterGrip(GameObject r)
        {
            Transform vol = r != null ? r.transform.Find(TabletName + "/" + GripVolumeName) : null;
            Collider c = vol != null ? vol.GetComponent<Collider>() : null;
            if (c == null) return;
            try
            {
                IDictionary lookup = GripLookup();
                if (lookup != null && lookup.Contains(c)) lookup.Remove(c);
            }
            catch (Exception) { }
        }

        // ---- helpers

        static void UpdateFacing()
        {
            if (frameCanvas == null || backCanvas == null || !tablet.gameObject.activeInHierarchy) return;
            if (Application.isPlaying)
            {
                if (facingFrame == Time.frameCount) return;
                facingFrame = Time.frameCount;
            }
            Camera cam = GameUi.ActiveMainCamera;
            if (cam == null) return;
            float z = tablet.InverseTransformPoint(cam.transform.position).z;
            bool fromBehind = frameCanvas.enabled ? z > 0.004f : z > -0.004f;
            tablet.GetComponentsInChildren(true, canvases);
            for (int i = 0; i < canvases.Count; i++)
            {
                if (canvases[i] == backCanvas) continue;
                if (canvases[i].enabled == fromBehind) canvases[i].enabled = !fromBehind;
            }
            canvases.Clear();
        }

        static bool AnyActiveChild(Transform parent, string prefix)
        {
            if (parent == null) return false;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform c = parent.GetChild(i);
                if (c.gameObject.activeSelf && c.name.StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        static bool AnyWindowShown()
        {
            for (int i = 0; i < tablet.childCount; i++)
            {
                Transform c = tablet.GetChild(i);
                if (!c.gameObject.activeSelf || !c.name.StartsWith(WindowPrefix, StringComparison.Ordinal)) continue;
                Transform panel = c.Find("Panel");
                if (panel != null && panel.gameObject.activeSelf) return true;
            }
            return false;
        }

        static bool HasChildExcept(Transform parent, string prefix, GameObject removing)
        {
            if (parent == null) return false;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform c = parent.GetChild(i);
                if (c.gameObject != removing && c.name.StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        static Transform FindStateChild(string prefix)
        {
            if (state == null) return null;
            for (int i = 0; i < state.childCount; i++)
            {
                Transform c = state.GetChild(i);
                if (c.name.StartsWith(prefix, StringComparison.Ordinal)) return c;
            }
            return null;
        }

        static void AddStateChild(Transform st, string name)
        {
            if (st == null) return;
            var go = new GameObject(name);
            go.layer = st.gameObject.layer;
            go.transform.SetParent(st, false);
        }

        static void SetFlag(Transform st, string flag, bool on)
        {
            if (st == null) return;
            Transform t = st.Find(flag);
            if (on && t == null) AddStateChild(st, flag);
            else if (!on && t != null)
            {
                t.name = "~" + flag;
                VrUiTheme.DestroyObj(t.gameObject);
            }
        }

        static void SetActive(GameObject go, bool on)
        {
            if (go != null && go.activeSelf != on) go.SetActive(on);
        }

        static void SetLayerKeepGrip(GameObject go, int l)
        {
            if (go == null || go.name == GripVolumeName) return;
            go.layer = l;
            Transform t = go.transform;
            for (int i = 0; i < t.childCount; i++) SetLayerKeepGrip(t.GetChild(i).gameObject, l);
        }

        static string Fmt(Vector3 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0.00}, {1:0.00}, {2:0.00})", v.x, v.y, v.z);
        }
    }

    // One full-width entry in the shared, scrollable mod directory.
    internal sealed class VrTabletTab : IDisposable
    {
        readonly int slot;
        readonly string title;
        GameObject go;
        Button button;
        Text labelText, status;
        bool clicked;
        string lastLabel;
        bool lastOn, lastActive, stateInit;

        public VrTabletTab(int slot, string title) { this.slot = slot; this.title = title; }

        string TabName { get { return VrTabletShared.TabPrefix + slot.ToString("D2", CultureInfo.InvariantCulture); } }

        void BuildEntry(Transform row, int layer)
        {
            Image face;
            bool named = !string.IsNullOrEmpty(title);
            button = VrUiTheme.CreateButton(row, TabName, "", named ? 17 : 21, VrUiTheme.ButtonBg,
                VrUiTheme.FillBg, named ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft, true, layer, out face, out labelText);
            go = button.gameObject;
            var size = go.AddComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = 78f;
            if (named)
            {
                var code = VrTabletShared.Box(go.transform, "Code", 12, 12, 76, 54);
                VrUiTheme.AddBg(code, VrUiTheme.InputBg, false);
                labelText.rectTransform.SetParent(code.transform, false);
                var name = VrUiTheme.AddText(go.transform, title, 21, Color.white, TextAnchor.MiddleLeft, true, layer);
                name.supportRichText = false;
                name.resizeTextForBestFit = true;
                name.resizeTextMinSize = 14;
                name.resizeTextMaxSize = 21;
                name.verticalOverflow = VerticalWrapMode.Truncate;
                name.rectTransform.offsetMin = new Vector2(108f, 2f);
                name.rectTransform.offsetMax = new Vector2(-162f, -2f);
            }
            else
            {
                labelText.rectTransform.offsetMin = new Vector2(24f, 2f);
                labelText.rectTransform.offsetMax = new Vector2(-162f, -2f);
            }
            status = VrUiTheme.AddText(go.transform, "", 16, Color.white, TextAnchor.MiddleRight, true, layer);
            status.rectTransform.offsetMax = new Vector2(-62f, -2f);
            var arrow = VrUiTheme.AddText(go.transform, ">", 23, VrUiTheme.Amber, TextAnchor.MiddleRight, true, layer);
            arrow.rectTransform.offsetMax = new Vector2(-20f, -2f);
            button.onClick.AddListener(() => { clicked = true; });
            // Keep equal slots in registration order. Never replace another
            // assembly's entry. Slot numbers can extend beyond two digits.
            for (int i = 0; i < row.childCount - 1; i++)
            {
                string other = row.GetChild(i).name;
                int key;
                if (other.StartsWith(VrTabletShared.TabPrefix, StringComparison.Ordinal)
                    && int.TryParse(other.Substring(VrTabletShared.TabPrefix.Length), out key) && key > slot)
                {
                    go.transform.SetSiblingIndex(i);
                    break;
                }
            }
        }

        // active = the mod's window is open. true = the mod should open its window (tab tapped while the window is closed).
        public bool Sync(string label, bool on, bool active)
        {
            int uiLayer;
            if (!VrTabletShared.Ensure(out uiLayer)) return false;
            Transform row = VrTabletShared.TabRow;
            if (row == null) return false;

            if (go == null || go.transform.parent != row)
            {
                if (go != null) VrUiTheme.DestroyObj(go);
                BuildEntry(row, uiLayer);
                VrTabletShared.DirectoryChanged();
                stateInit = false;
                clicked = false;
            }
            if (!go.activeSelf) SetVisible(true);
            if (!stateInit || lastLabel != label)
            {
                lastLabel = label;
                labelText.text = label ?? "";
            }
            if (!stateInit || lastOn != on || lastActive != active)
            {
                stateInit = true;
                lastOn = on;
                lastActive = active;
                Color bg = on ? VrUiTheme.ButtonBg : VrUiTheme.ButtonOffBg;
                button.colors = VrUiTheme.MakeButtonColors(bg);
                labelText.color = on ? VrUiTheme.FillBg : Ui.OffText;
                status.color = on ? VrUiTheme.FillBg : VrUiTheme.Amber;
                status.text = (active ? "OPEN  /  " : "") + (on ? "ON" : "OFF");
            }
            VrTabletShared.Refresh();

            if (!clicked) return false;
            clicked = false;
            VrTabletShared.Select(slot);
            VrTabletShared.Refresh();
            return !active;
        }

        public void SetVisible(bool visible)
        {
            if (go != null && go.activeSelf != visible)
            {
                go.SetActive(visible);
                VrTabletShared.DirectoryChanged();
                VrTabletShared.Refresh();
            }
        }

        public void Dispose()
        {
            bool had = go != null;
            GameObject removing = go;
            if (had)
            {
                VrTabletShared.ClearSelectionIf(slot);
                go.SetActive(false);
                VrTabletShared.DirectoryChanged();
                go.name = "~" + TabName;
                VrUiTheme.DestroyObj(go);
            }
            go = null;
            button = null;
            labelText = status = null;
            clicked = false;
            stateInit = false;
            if (had)
            {
                VrTabletShared.CleanupIfEmpty(removing);
                VrTabletShared.Refresh();
            }
        }
    }

    internal static class VrUiRuntime
    {
        public static VrWindowView ActiveSession;
    }

    internal sealed class VrWindowView : IDisposable
    {
        enum NodeKind { Label, Button, SliderRow, TextEntry, Space, Row, Scroll }

        sealed class VrContainer
        {
            public Transform Root;
            public readonly List<VrNode> Children = new List<VrNode>(16);
            public int Cursor;
        }

        sealed class VrNode
        {
            public NodeKind Kind;
            public GameObject Go;
            public LayoutElement Layout;
            public Text Label;
            public Text ValueLabel;
            public Button Button;
            public Button AuxButton;
            public Slider Slider;
            public InputField Input;
            public ScrollRect ScrollRect;
            public GameObject ScrollRail;
            public RectTransform ScrollViewport;
            public RectTransform ScrollContent;
            public VrContainer Sub;

            public string LastText;
            public string LastValueText;
            public Color LastTextColor;
            public Color LastBgColor;
            public TextAnchor LastAlign;
            public bool LastBold;
            public float LastWidth;
            public float LastHeight;
            public float LastMin;
            public float LastMax;
            public string ControlName;

            public bool Clicked;
            public bool ValueChanged, BindingSlider;
            public float PendingValue;
            public bool Submitted;
            public string PendingText;
            public bool DirtyInit;

            public void ClearPending()
            {
                Clicked = false;
                ValueChanged = false;
                Submitted = false;
            }
        }

        readonly ModWindow owner;
        readonly int slot;

        GameObject canvasGo;
        Canvas canvas;
        GameObject panelGo;
        RectTransform panelRt;
        Text titleText;
        GameObject headerGo;
        GameObject bodyBoxGo;
        RectTransform bodyViewportRt;
        RectTransform bodyContentRt;
        GameObject bodyRailGo;
        GameObject footerGo;
        Transform poolRoot;

        readonly VrContainer headerContainer = new VrContainer();
        readonly VrContainer bodyContainer = new VrContainer();
        readonly VrContainer footerContainer = new VrContainer();
        readonly Stack<VrContainer> containerStack = new Stack<VrContainer>(8);
        readonly Dictionary<NodeKind, Stack<VrNode>> pool = new Dictionary<NodeKind, Stack<VrNode>>();

        int uiLayer;
        bool bodyUsedThisPass;
        bool footerUsedThisPass;
        bool everUsedBody;        // Kit 1.8: called BeginBody at least once (passes that skip it, like an early return, stay as they are)
        bool routeAllToBody;      // Kit 1.8: a window that never calls BeginBody scrolls as a whole
        bool railShown;
        bool startAtTop;
        bool layoutDirty;
        string lastTitle;
        string focusedControlName;

        public VrWindowView(ModWindow owner, int slot)
        {
            this.owner = owner;
            this.slot = slot;
        }

        // Kit 1.8: the window fills the tablet screen, so there is no placement to reset (kept for ModWindow.Unplace).
        public void ResetPlacement() { }

        public void SetVisible(bool visible)
        {
            if (canvasGo != null && canvasGo.activeSelf != visible)
            {
                canvasGo.SetActive(visible);
                VrTabletShared.Refresh();
            }
        }

        // Kit 1.8: renders the mod's DrawMenuWindow callback onto the tablet screen. Called only while the window is open
        // and visible. justOpened = it has just opened, so its tab becomes the selected one. The callback runs only while
        // its tab is selected and the tablet is not hidden.
        public void Sync(GUI.WindowFunction fn, bool justOpened)
        {
            int layer;
            if (!VrTabletShared.Ensure(out layer)) return;
            Transform tablet = VrTabletShared.Tablet;
            Camera mainCam = GameUi.ActiveMainCamera;
            Camera renderCam = GameUi.ActivePlaneCamera;
            if (renderCam == null) renderCam = mainCam;

            if (canvasGo == null || canvasGo.transform.parent != tablet)
            {
                // First use, or the tablet was rebuilt (new flight): the old widgets went with the old tablet.
                if (canvasGo != null) VrUiTheme.DestroyObj(canvasGo);
                ResetState();
                uiLayer = layer;
                BuildWindowShell(tablet, renderCam, mainCam);
            }
            else
            {
                if (canvas != null && canvas.worldCamera != renderCam) canvas.worldCamera = renderCam;
                if (uiLayer != layer)
                {
                    uiLayer = layer;
                    VrUiTheme.SetLayerRecursive(canvasGo, layer);
                }
            }

            if (justOpened) VrTabletShared.Select(slot);
            if (!canvasGo.activeSelf) canvasGo.SetActive(true);
            bool selected = VrTabletShared.ModPage && VrTabletShared.Selected == slot;
            if (panelGo.activeSelf != selected) panelGo.SetActive(selected);
            if (!selected || VrTabletShared.Hidden)
            {
                VrTabletShared.Refresh();
                return;
            }

            if (lastTitle != owner.Title)
            {
                lastTitle = owner.Title;
                titleText.text = owner.Title ?? "";
            }

            // Execute the mod's DrawMenuWindow callback in VR mode
            headerContainer.Cursor = 0;
            bodyContainer.Cursor = 0;
            footerContainer.Cursor = 0;
            containerStack.Clear();
            containerStack.Push(routeAllToBody ? bodyContainer : headerContainer);
            bodyUsedThisPass = false;
            footerUsedThisPass = false;
            focusedControlName = null;

            VrWindowView prev = VrUiRuntime.ActiveSession;
            VrUiRuntime.ActiveSession = this;
            try
            {
                fn(owner.Id);
            }
            finally
            {
                VrUiRuntime.ActiveSession = prev;
                while (containerStack.Count > 0) TrimUnused(containerStack.Pop());
                TrimUnused(headerContainer);
                TrimUnused(bodyContainer);
                TrimUnused(footerContainer);
            }
            if (bodyUsedThisPass) everUsedBody = true;
            routeAllToBody = !everUsedBody;

            if (!owner.Open)
            {
                SetVisible(false);
                return;
            }

            SetShown(headerGo, headerContainer.Children.Count > 0);
            bool showBody = bodyContainer.Children.Count > 0;
            SetShown(bodyBoxGo, showBody);
            SetShown(footerGo, footerUsedThisPass && footerContainer.Children.Count > 0);

            if (layoutDirty)
            {
                if (showBody) LayoutRebuilder.ForceRebuildLayoutImmediate(bodyContentRt);
                LayoutRebuilder.ForceRebuildLayoutImmediate(panelRt);
                layoutDirty = false;
            }
            if (showBody)
            {
                // The body takes the screen height left over; show the scroll rail only when the content is taller (with a little hysteresis).
                float contentH = LayoutUtility.GetPreferredHeight(bodyContentRt);
                float viewH = bodyViewportRt.rect.height;
                bool needRail = railShown ? contentH > viewH - 2f : contentH > viewH + 2f;
                if (needRail != railShown)
                {
                    railShown = needRail;
                    bodyRailGo.SetActive(needRail);
                    LayoutRebuilder.ForceRebuildLayoutImmediate(bodyContentRt);
                    LayoutRebuilder.ForceRebuildLayoutImmediate(panelRt);
                }
                if (startAtTop && viewH > 0f)
                {
                    bodyBoxGo.GetComponent<ScrollRect>().verticalNormalizedPosition = 1f;
                    startAtTop = false;
                }
            }
            VrTabletShared.Refresh();
        }

        void SetShown(GameObject go, bool on)
        {
            if (go != null && go.activeSelf != on)
            {
                go.SetActive(on);
                layoutDirty = true;
            }
        }

        void ResetState()
        {
            canvasGo = null;
            canvas = null;
            panelGo = null;
            panelRt = null;
            titleText = null;
            headerGo = null;
            bodyBoxGo = null;
            bodyViewportRt = null;
            bodyContentRt = null;
            bodyRailGo = null;
            footerGo = null;
            poolRoot = null;
            headerContainer.Children.Clear();
            headerContainer.Cursor = 0;
            headerContainer.Root = null;
            bodyContainer.Children.Clear();
            bodyContainer.Cursor = 0;
            bodyContainer.Root = null;
            footerContainer.Children.Clear();
            footerContainer.Cursor = 0;
            footerContainer.Root = null;
            containerStack.Clear();
            pool.Clear();
            lastTitle = null;
            railShown = false;
            layoutDirty = true;
        }

        void BuildWindowShell(Transform tablet, Camera renderCam, Camera mainCam)
        {
            canvasGo = VrUiTheme.CreateUiObject(VrTabletShared.WindowPrefix + owner.Id.ToString("X", CultureInfo.InvariantCulture), tablet, uiLayer);
            var canvasRt = canvasGo.GetComponent<RectTransform>();
            canvasRt.sizeDelta = new Vector2(VrTabletShared.ScreenW, VrTabletShared.ScreenH);
            canvasRt.pivot = new Vector2(0.5f, 0.5f);
            canvasRt.localPosition = VrTabletShared.ScreenLocalPosition;
            canvasRt.localRotation = Quaternion.identity;
            float s = VrTabletShared.MetersPerPixel;
            canvasRt.localScale = new Vector3(s, s, s);
            VrUiTheme.ConfigureWorldCanvas(canvasGo, renderCam, mainCam, 52 + (slot & 7));
            canvas = canvasGo.GetComponent<Canvas>();

            // Hidden pool root for recycled inactive widgets
            var poolGo = VrUiTheme.CreateUiObject("_Pool", canvasGo.transform, uiLayer);
            poolGo.SetActive(false);
            poolRoot = poolGo.transform;

            // Panel fills the screen: title strip, pinned header, scrolling body (takes the rest), pinned footer
            panelGo = VrUiTheme.CreateUiObject("Panel", canvasGo.transform, uiLayer);
            panelRt = panelGo.GetComponent<RectTransform>();
            panelRt.anchorMin = Vector2.zero;
            panelRt.anchorMax = Vector2.one;
            panelRt.offsetMin = Vector2.zero;
            panelRt.offsetMax = Vector2.zero;
            VrUiTheme.AddBg(panelGo, VrUiTheme.ScreenPanelBg, true);

            var panelVlg = panelGo.AddComponent<VerticalLayoutGroup>();
            panelVlg.spacing = 5f;
            panelVlg.padding = new RectOffset(6, 6, 6, 6);
            panelVlg.childControlWidth = true;
            panelVlg.childControlHeight = true;
            panelVlg.childForceExpandWidth = true;
            panelVlg.childForceExpandHeight = false;

            var titleBar = VrUiTheme.CreateUiObject("TitleBar", panelGo.transform, uiLayer);
            VrUiTheme.AddBg(titleBar, VrUiTheme.TitleBg, false);
            var tbLe = titleBar.AddComponent<LayoutElement>();
            tbLe.minHeight = 28f;
            tbLe.preferredHeight = 28f;
            titleText = VrUiTheme.AddText(titleBar.transform, owner.Title ?? "", VrUiTheme.FontSizeTitle, Color.white, TextAnchor.MiddleLeft, true, uiLayer);
            titleText.verticalOverflow = VerticalWrapMode.Truncate;
            lastTitle = owner.Title;

            // 1. Header Area (pinned above body scroll)
            headerGo = VrUiTheme.CreateUiObject("HeaderArea", panelGo.transform, uiLayer);
            // Pinned areas never take spare height: rows whose HorizontalLayoutGroup force-expands its children
            // report flexibleHeight 1, which would split the screen between the header and the body.
            headerGo.AddComponent<LayoutElement>().flexibleHeight = 0f;
            var headerVlg = headerGo.AddComponent<VerticalLayoutGroup>();
            headerVlg.spacing = 4f;
            headerVlg.childControlWidth = true;
            headerVlg.childControlHeight = true;
            headerVlg.childForceExpandWidth = true;
            headerVlg.childForceExpandHeight = false;
            headerContainer.Root = headerGo.transform;

            // 2. Scrollable Body Area (ModWindow.BeginBody/EndBody, or the whole window when it never calls them)
            Scrollbar bodySb;
            ScrollRect bodyScroll = VrUiTheme.BuildScrollBox(panelGo.transform, "BodyArea", uiLayer,
                out bodyViewportRt, out bodyContentRt, out bodyRailGo, out bodySb);
            bodyBoxGo = bodyScroll.gameObject;
            startAtTop = true;
            var bodyLe = bodyBoxGo.AddComponent<LayoutElement>();
            bodyLe.minHeight = 60f;
            bodyLe.preferredHeight = 60f;
            bodyLe.flexibleHeight = 1f;
            bodyContainer.Root = bodyContentRt;
            bodyRailGo.SetActive(false);
            bodyBoxGo.SetActive(false);

            // 3. Footer Area (pinned at the bottom of the screen)
            footerGo = VrUiTheme.CreateUiObject("FooterArea", panelGo.transform, uiLayer);
            footerGo.AddComponent<LayoutElement>().flexibleHeight = 0f;
            var footerVlg = footerGo.AddComponent<VerticalLayoutGroup>();
            footerVlg.spacing = 4f;
            footerVlg.childControlWidth = true;
            footerVlg.childControlHeight = true;
            footerVlg.childForceExpandWidth = true;
            footerVlg.childForceExpandHeight = false;
            footerContainer.Root = footerGo.transform;
            footerGo.SetActive(false);

            layoutDirty = true;
        }

        // ---- Session Container Management

        VrContainer Current { get { return containerStack.Count > 0 ? containerStack.Peek() : headerContainer; } }

        public void EnterBody()
        {
            while (containerStack.Count > 1) TrimUnused(containerStack.Pop());
            bodyUsedThisPass = true;
            if (containerStack.Count == 0 || containerStack.Peek() != bodyContainer) containerStack.Push(bodyContainer);
        }

        public void ExitBody()
        {
            while (containerStack.Count > 1 && containerStack.Peek() != bodyContainer) TrimUnused(containerStack.Pop());
            if (containerStack.Count > 1 && containerStack.Peek() == bodyContainer) containerStack.Pop();
            footerUsedThisPass = true;
            containerStack.Push(footerContainer);
        }

        public void BeginRow()
        {
            VrNode node = NextNode(Current, NodeKind.Row);
            node.Sub.Cursor = 0;
            containerStack.Push(node.Sub);
        }

        public void EndRow()
        {
            if (containerStack.Count <= 1) return;
            VrContainer c = containerStack.Pop();
            TrimUnused(c);
        }

        public void BeginScroll(ref Vector2 scroll, float height)
        {
            VrNode node = NextNode(Current, NodeKind.Scroll);
            if (!node.DirtyInit)
            {
                node.ScrollRect.StopMovement();
                node.ScrollContent.anchoredPosition = new Vector2(0f, Mathf.Max(0f, scroll.y));
            }
            else scroll = node.ScrollContent.anchoredPosition;
            float h = Mathf.Clamp(height, 80f, 320f);
            if (!node.DirtyInit || Mathf.Abs(node.LastHeight - h) > 0.5f)
            {
                node.DirtyInit = true;
                node.LastHeight = h;
                node.Layout.minHeight = h;
                node.Layout.preferredHeight = h;
                layoutDirty = true;
            }
            node.Sub.Cursor = 0;
            containerStack.Push(node.Sub);
        }

        public void EndScroll()
        {
            if (containerStack.Count <= 1) return;
            VrContainer c = containerStack.Pop();
            TrimUnused(c);
        }

        public bool IsControlFocused(string controlName)
        {
            return !string.IsNullOrEmpty(controlName) && focusedControlName == controlName;
        }

        // ---- Widget Emitters

        public void EmitLabel(string text, Color color, float width, TextAnchor align, bool bold)
        {
            VrContainer parent = Current;
            bool inRow = parent != headerContainer && parent != bodyContainer && parent != footerContainer
                && parent.Root != null && parent.Root.GetComponent<HorizontalLayoutGroup>() != null;
            VrNode node = NextNode(parent, NodeKind.Label);
            if (!node.DirtyInit || node.LastText != text)
            {
                node.LastText = text;
                node.Label.text = text;
                layoutDirty = true;
            }
            if (!node.DirtyInit || node.LastTextColor != color)
            {
                node.LastTextColor = color;
                node.Label.color = color;
            }
            if (!node.DirtyInit || node.LastAlign != align || node.LastBold != bold)
            {
                node.LastAlign = align;
                node.LastBold = bold;
                node.Label.alignment = align;
                node.Label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            }
            if (!node.DirtyInit || Mathf.Abs(node.LastWidth - width) > 0.5f)
            {
                node.LastWidth = width;
                if (width > 0f)
                {
                    node.Layout.minWidth = width;
                    node.Layout.preferredWidth = width;
                    node.Layout.flexibleWidth = 0f;
                }
                else
                {
                    node.Layout.minWidth = 0f;
                    node.Layout.preferredWidth = -1f;
                    node.Layout.flexibleWidth = inRow ? 1f : 0f;
                }
                layoutDirty = true;
            }
            node.DirtyInit = true;
        }

        public bool EmitButton(string label, bool selected, Color textColor, float height, float width, TextAnchor align, bool bold, Color? bgOverride)
        {
            VrContainer parent = Current;
            bool inRow = parent.Root != null && parent.Root.GetComponent<HorizontalLayoutGroup>() != null;
            VrNode node = NextNode(parent, NodeKind.Button);

            Color bg = bgOverride.HasValue ? bgOverride.Value : (selected ? VrUiTheme.ButtonSelectedBg : VrUiTheme.ButtonBg);
            if (!node.DirtyInit || node.LastText != label)
            {
                node.LastText = label;
                node.Label.text = label;
                layoutDirty = true;
            }
            if (!node.DirtyInit || node.LastTextColor != textColor)
            {
                node.LastTextColor = textColor;
                node.Label.color = textColor;
            }
            if (!node.DirtyInit || node.LastBgColor != bg)
            {
                node.LastBgColor = bg;
                node.Button.colors = VrUiTheme.MakeButtonColors(bg);
            }
            if (!node.DirtyInit || node.LastAlign != align || node.LastBold != bold)
            {
                node.LastAlign = align;
                node.LastBold = bold;
                node.Label.alignment = align;
                node.Label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            }
            if (!node.DirtyInit || Mathf.Abs(node.LastHeight - height) > 0.5f || Mathf.Abs(node.LastWidth - width) > 0.5f)
            {
                node.LastHeight = height;
                node.LastWidth = width;
                node.Layout.minHeight = height;
                node.Layout.preferredHeight = height;
                if (width > 0f)
                {
                    node.Layout.minWidth = width;
                    node.Layout.preferredWidth = width;
                    node.Layout.flexibleWidth = 0f;
                }
                else
                {
                    node.Layout.minWidth = 0f;
                    node.Layout.preferredWidth = -1f;
                    node.Layout.flexibleWidth = inRow ? 1f : 0f;
                }
                layoutDirty = true;
            }
            node.DirtyInit = true;

            if (!node.Clicked) return false;
            node.Clicked = false;
            return true;
        }

        public float EmitSliderRow(string label, float value, float min, float max, string shown)
        {
            VrNode node = NextNode(Current, NodeKind.SliderRow);
            if (!node.DirtyInit || node.LastText != label)
            {
                node.ValueChanged = false;
                node.LastText = label;
                node.Label.text = label;
            }
            if (!node.DirtyInit || node.LastValueText != shown)
            {
                node.LastValueText = shown;
                node.ValueLabel.text = shown;
            }
            if (!node.DirtyInit || Mathf.Abs(node.LastMin - min) > 1e-5f || Mathf.Abs(node.LastMax - max) > 1e-5f)
            {
                node.LastMin = min;
                node.LastMax = max;
                // Slider.minValue/maxValue can synchronously clamp the previous
                // value and fire onValueChanged. Never feed that back as a drag.
                node.BindingSlider = true;
                try
                {
                    node.Slider.minValue = min;
                    node.Slider.maxValue = max;
                }
                finally { node.BindingSlider = false; }
            }
            node.DirtyInit = true;

            if (node.ValueChanged)
            {
                node.ValueChanged = false;
                return Mathf.Clamp(node.PendingValue, min, max);
            }
            if (Mathf.Abs(node.Slider.value - value) > 1e-4f)
                node.Slider.SetValueWithoutNotify(value);
            return value;
        }

        public bool EmitTextEntry(string controlName, string label, ref string text, float labelWidth)
        {
            VrNode node = NextNode(Current, NodeKind.TextEntry);
            node.ControlName = controlName;
            bool hasLabel = !string.IsNullOrEmpty(label);
            if (node.Label.gameObject.activeSelf != hasLabel) node.Label.gameObject.SetActive(hasLabel);
            if (hasLabel && (!node.DirtyInit || node.LastText != label || Mathf.Abs(node.LastWidth - labelWidth) > 0.5f))
            {
                node.LastText = label;
                node.LastWidth = labelWidth;
                node.Label.text = label;
                var le = node.Label.GetComponent<LayoutElement>();
                if (le != null) { le.minWidth = labelWidth; le.preferredWidth = labelWidth; }
            }
            if (node.Input.isFocused)
            {
                focusedControlName = controlName;
                GameKeyboard.MarkTyping();
            }
            else if (!node.Submitted && node.Input.text != (text ?? ""))
            {
                node.Input.SetTextWithoutNotify(text ?? "");
            }
            node.DirtyInit = true;

            if (node.Submitted || node.Clicked)
            {
                text = node.Submitted ? (node.PendingText ?? "") : (node.Input.text ?? "");
                node.Submitted = false;
                node.Clicked = false;
                return true;
            }
            return false;
        }

        public void EmitSpace(float px)
        {
            VrNode node = NextNode(Current, NodeKind.Space);
            float h = Mathf.Max(1f, px);
            if (!node.DirtyInit || Mathf.Abs(node.LastHeight - h) > 0.5f)
            {
                node.DirtyInit = true;
                node.LastHeight = h;
                node.Layout.minHeight = h;
                node.Layout.preferredHeight = h;
                layoutDirty = true;
            }
        }

        // ---- Node Pooling & Reconciliation

        VrNode NextNode(VrContainer container, NodeKind kind)
        {
            int idx = container.Cursor++;
            if (idx < container.Children.Count)
            {
                VrNode cur = container.Children[idx];
                if (cur.Kind == kind)
                {
                    if (!cur.Go.activeSelf) cur.Go.SetActive(true);
                    return cur;
                }
                RecycleNode(cur);
                VrNode rep = AcquireNode(kind, container.Root);
                container.Children[idx] = rep;
                rep.Go.transform.SetSiblingIndex(idx);
                layoutDirty = true;
                return rep;
            }
            VrNode fresh = AcquireNode(kind, container.Root);
            container.Children.Add(fresh);
            fresh.Go.transform.SetSiblingIndex(idx);
            layoutDirty = true;
            return fresh;
        }

        void TrimUnused(VrContainer container)
        {
            if (container == null) return;
            for (int i = container.Children.Count - 1; i >= container.Cursor; i--)
            {
                RecycleNode(container.Children[i]);
                container.Children.RemoveAt(i);
                layoutDirty = true;
            }
        }

        void RecycleNode(VrNode node)
        {
            if (node == null) return;
            node.ClearPending();
            node.DirtyInit = false;
            if (node.Sub != null)
            {
                node.Sub.Cursor = 0;
                TrimUnused(node.Sub);
            }
            if (node.Go != null)
            {
                node.Go.SetActive(false);
                if (poolRoot != null) node.Go.transform.SetParent(poolRoot, false);
            }
            Stack<VrNode> stack;
            if (!pool.TryGetValue(node.Kind, out stack))
            {
                stack = new Stack<VrNode>(8);
                pool[node.Kind] = stack;
            }
            stack.Push(node);
        }

        VrNode AcquireNode(NodeKind kind, Transform parent)
        {
            Stack<VrNode> stack;
            if (pool.TryGetValue(kind, out stack) && stack.Count > 0)
            {
                VrNode reused = stack.Pop();
                reused.ClearPending();
                reused.Go.transform.SetParent(parent, false);
                reused.Go.SetActive(true);
                return reused;
            }
            return CreateNode(kind, parent);
        }

        VrNode CreateNode(NodeKind kind, Transform parent)
        {
            var node = new VrNode { Kind = kind };
            switch (kind)
            {
                case NodeKind.Label:
                {
                    var go = VrUiTheme.CreateUiObject("Lbl", parent, uiLayer);
                    var le = go.AddComponent<LayoutElement>();
                    le.minHeight = 22f;
                    var t = go.AddComponent<Text>();
                    t.font = VrUiTheme.Font;
                    t.fontSize = VrUiTheme.FontSizeSmall;
                    t.color = Color.white;
                    t.alignment = TextAnchor.MiddleLeft;
                    t.horizontalOverflow = HorizontalWrapMode.Wrap;
                    t.verticalOverflow = VerticalWrapMode.Overflow;
                    t.raycastTarget = false;
                    node.Go = go;
                    node.Layout = le;
                    node.Label = t;
                    break;
                }
                case NodeKind.Button:
                {
                    Image bgImg;
                    Text txt;
                    var btn = VrUiTheme.CreateButton(parent, "Btn", "", VrUiTheme.FontSizeNormal, VrUiTheme.ButtonBg,
                        Color.white, TextAnchor.MiddleCenter, false, uiLayer, out bgImg, out txt);
                    var le = btn.gameObject.AddComponent<LayoutElement>();
                    le.minHeight = 32f;
                    le.preferredHeight = 32f;
                    btn.onClick.AddListener(() => { node.Clicked = true; });
                    node.Go = btn.gameObject;
                    node.Layout = le;
                    node.Button = btn;
                    node.Label = txt;
                    break;
                }
                case NodeKind.SliderRow:
                {
                    var go = VrUiTheme.CreateUiObject("SliderRow", parent, uiLayer);
                    var le = go.AddComponent<LayoutElement>();
                    le.minHeight = 34f;
                    le.preferredHeight = 34f;
                    le.flexibleHeight = 0f;   // the row's force-expanding HorizontalLayoutGroup would otherwise report 1
                    var hlg = go.AddComponent<HorizontalLayoutGroup>();
                    hlg.spacing = 6f;
                    hlg.childControlWidth = true;
                    hlg.childControlHeight = true;
                    hlg.childForceExpandWidth = false;
                    hlg.childForceExpandHeight = true;

                    var lblGo = VrUiTheme.CreateUiObject("Name", go.transform, uiLayer);
                    var lblLe = lblGo.AddComponent<LayoutElement>();
                    lblLe.minWidth = 122f;
                    lblLe.preferredWidth = 150f;
                    var lbl = lblGo.AddComponent<Text>();
                    lbl.font = VrUiTheme.Font;
                    lbl.fontSize = VrUiTheme.FontSizeSmall;
                    lbl.color = Color.white;
                    lbl.alignment = TextAnchor.MiddleLeft;
                    lbl.raycastTarget = false;

                    var slGo = VrUiTheme.CreateUiObject("Slider", go.transform, uiLayer);
                    var slLe = slGo.AddComponent<LayoutElement>();
                    slLe.flexibleWidth = 1f;
                    slLe.minWidth = 80f;
                    // Invisible full-height hit box so VR laser hits anywhere on the slider row easily
                    VrUiTheme.AddBg(slGo, new Color(0f, 0f, 0f, 0.01f), true);

                    var bgGo = VrUiTheme.CreateUiObject("Track", slGo.transform, uiLayer);
                    var bgRt = bgGo.GetComponent<RectTransform>();
                    bgRt.anchorMin = new Vector2(0f, 0.34f);
                    bgRt.anchorMax = new Vector2(1f, 0.66f);
                    bgRt.offsetMin = Vector2.zero;
                    bgRt.offsetMax = Vector2.zero;
                    VrUiTheme.AddBg(bgGo, VrUiTheme.TrackBg, false);

                    var fillArea = VrUiTheme.CreateUiObject("FillArea", slGo.transform, uiLayer);
                    var fillAreaRt = fillArea.GetComponent<RectTransform>();
                    fillAreaRt.anchorMin = new Vector2(0f, 0.34f);
                    fillAreaRt.anchorMax = new Vector2(1f, 0.66f);
                    fillAreaRt.offsetMin = new Vector2(4f, 0f);
                    fillAreaRt.offsetMax = new Vector2(-4f, 0f);
                    var fillGo = VrUiTheme.CreateUiObject("Fill", fillArea.transform, uiLayer);
                    var fillRt = fillGo.GetComponent<RectTransform>();
                    fillRt.sizeDelta = Vector2.zero;
                    VrUiTheme.AddBg(fillGo, VrUiTheme.FillBg, false);

                    var handleArea = VrUiTheme.CreateUiObject("HandleArea", slGo.transform, uiLayer);
                    var haRt = handleArea.GetComponent<RectTransform>();
                    haRt.anchorMin = Vector2.zero;
                    haRt.anchorMax = Vector2.one;
                    haRt.offsetMin = new Vector2(9f, 2f);
                    haRt.offsetMax = new Vector2(-9f, -2f);
                    var handleGo = VrUiTheme.CreateUiObject("Handle", handleArea.transform, uiLayer);
                    var hRt = handleGo.GetComponent<RectTransform>();
                    hRt.sizeDelta = new Vector2(18f, 0f);
                    var handleImg = VrUiTheme.AddBg(handleGo, VrUiTheme.HandleBg, true);

                    var slider = slGo.AddComponent<Slider>();
                    slider.fillRect = fillRt;
                    slider.handleRect = hRt;
                    slider.targetGraphic = handleImg;
                    slider.direction = Slider.Direction.LeftToRight;
                    slider.wholeNumbers = false;
                    slider.colors = VrUiTheme.MakeButtonColors(VrUiTheme.HandleBg);
                    slider.onValueChanged.AddListener(v =>
                    {
                        if (node.BindingSlider) return;
                        node.PendingValue = v;
                        node.ValueChanged = true;
                    });

                    var valGo = VrUiTheme.CreateUiObject("Val", go.transform, uiLayer);
                    var valLe = valGo.AddComponent<LayoutElement>();
                    valLe.minWidth = 88f;
                    valLe.preferredWidth = 106f;
                    var val = valGo.AddComponent<Text>();
                    val.font = VrUiTheme.Font;
                    val.fontSize = VrUiTheme.FontSizeSmall;
                    val.color = new Color(0.86f, 0.94f, 1f, 1f);
                    val.alignment = TextAnchor.MiddleRight;
                    val.raycastTarget = false;

                    node.Go = go;
                    node.Layout = le;
                    node.Label = lbl;
                    node.Slider = slider;
                    node.ValueLabel = val;
                    break;
                }
                case NodeKind.TextEntry:
                {
                    var go = VrUiTheme.CreateUiObject("TextEntry", parent, uiLayer);
                    var le = go.AddComponent<LayoutElement>();
                    le.minHeight = 32f;
                    le.preferredHeight = 32f;
                    le.flexibleHeight = 0f;
                    var hlg = go.AddComponent<HorizontalLayoutGroup>();
                    hlg.spacing = 4f;
                    hlg.childControlWidth = true;
                    hlg.childControlHeight = true;
                    hlg.childForceExpandWidth = false;
                    hlg.childForceExpandHeight = true;

                    var lblGo = VrUiTheme.CreateUiObject("Name", go.transform, uiLayer);
                    var lblLe = lblGo.AddComponent<LayoutElement>();
                    lblLe.minWidth = 48f;
                    lblLe.preferredWidth = 48f;
                    var lbl = lblGo.AddComponent<Text>();
                    lbl.font = VrUiTheme.Font;
                    lbl.fontSize = VrUiTheme.FontSizeSmall;
                    lbl.color = Color.white;
                    lbl.alignment = TextAnchor.MiddleLeft;
                    lbl.raycastTarget = false;

                    var fieldGo = VrUiTheme.CreateUiObject("Input", go.transform, uiLayer);
                    var fieldLe = fieldGo.AddComponent<LayoutElement>();
                    fieldLe.flexibleWidth = 1f;
                    VrUiTheme.AddBg(fieldGo, VrUiTheme.InputBg, true);
                    var textComp = VrUiTheme.AddText(fieldGo.transform, "", VrUiTheme.FontSizeSmall, Color.white, TextAnchor.MiddleLeft, false, uiLayer);
                    textComp.supportRichText = false;
                    var input = fieldGo.AddComponent<InputField>();
                    input.textComponent = textComp;
                    input.characterLimit = 32;
                    input.onEndEdit.AddListener(v => { node.PendingText = v; node.Submitted = true; });

                    Image setImg;
                    Text setTxt;
                    var setBtn = VrUiTheme.CreateButton(go.transform, "Set", "Set", VrUiTheme.FontSizeSmall, VrUiTheme.ButtonBg,
                        Color.white, TextAnchor.MiddleCenter, false, uiLayer, out setImg, out setTxt);
                    var setLe = setBtn.gameObject.AddComponent<LayoutElement>();
                    setLe.minWidth = 48f;
                    setLe.preferredWidth = 48f;
                    setBtn.onClick.AddListener(() => { node.Clicked = true; });

                    node.Go = go;
                    node.Layout = le;
                    node.Label = lbl;
                    node.Input = input;
                    node.AuxButton = setBtn;
                    break;
                }
                case NodeKind.Space:
                {
                    var go = VrUiTheme.CreateUiObject("Space", parent, uiLayer);
                    var le = go.AddComponent<LayoutElement>();
                    le.minHeight = 4f;
                    le.preferredHeight = 4f;
                    node.Go = go;
                    node.Layout = le;
                    break;
                }
                case NodeKind.Row:
                {
                    var go = VrUiTheme.CreateUiObject("Row", parent, uiLayer);
                    var hlg = go.AddComponent<HorizontalLayoutGroup>();
                    hlg.childAlignment = TextAnchor.MiddleLeft;
                    hlg.spacing = 4f;
                    hlg.childControlWidth = true;
                    hlg.childControlHeight = true;
                    hlg.childForceExpandWidth = false;
                    hlg.childForceExpandHeight = false;
                    node.Go = go;
                    node.Sub = new VrContainer { Root = go.transform };
                    break;
                }
                case NodeKind.Scroll:
                {
                    RectTransform vpRt, cRt;
                    GameObject rail;
                    Scrollbar sb;
                    ScrollRect sr = VrUiTheme.BuildScrollBox(parent, "InnerScroll", uiLayer, out vpRt, out cRt, out rail, out sb);
                    var le = sr.gameObject.AddComponent<LayoutElement>();
                    le.minHeight = 120f;
                    le.preferredHeight = 200f;
                    le.flexibleHeight = 0f;
                    node.Go = sr.gameObject;
                    node.Layout = le;
                    node.ScrollRect = sr;
                    node.ScrollViewport = vpRt;
                    node.ScrollContent = cRt;
                    node.ScrollRail = rail;
                    node.Sub = new VrContainer { Root = cRt };
                    break;
                }
            }
            return node;
        }

        public void Dispose()
        {
            bool had = canvasGo != null;
            GameObject removing = canvasGo;
            if (had)
            {
                canvasGo.name = "~" + canvasGo.name;
                VrUiTheme.DestroyObj(canvasGo);
            }
            ResetState();
            if (had)
            {
                VrTabletShared.CleanupIfEmpty(removing);
                VrTabletShared.Refresh();
            }
        }
    }
}
