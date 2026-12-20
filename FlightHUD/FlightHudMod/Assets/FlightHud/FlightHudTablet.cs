// FlightHUD navigation pages for the shared cockpit tablet. All controls are
// stock uGUI components, so the game's tracked-device raycaster owns input.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using SgModUi;
using Deck = SgModUi.VrTabletShared;
using Skin = SgModUi.VrUiTheme;

public partial class FlightHud
{
    enum NavPage { Map, World, Mods }
    NavPage navPage;
    NavPanel nav;
    Vector2 navPlayer;
    bool navPressed, navDragged, navPanOnly, navConfirm, navDelete;
    int navPointer, navGrab = -1, navStep = 100;
    Vector2 navStart, navOrigin, navGhost;
    float navNextDraw, navConfirmUntil;
    const float NavWidth = Deck.ScreenW, NavHeight = 436f;
    static readonly Rect NavRect = new Rect(0, 0, NavWidth, NavHeight);
    static readonly Color NavBase = new Color32(10, 30, 31, 255);
    static readonly Color NavInk = new Color32(161, 241, 202, 255);
    static readonly Color NavTrack = new Color32(83, 237, 244, 255);
    static readonly Color NavMuted = new Color32(142, 176, 163, 255);
    static readonly Color NavGold = new Color32(255, 202, 102, 255);

    // Retain geometry between samples; a moving map should not allocate a
    // GameObject per line per frame. Labels are a separate layer above strokes.
    sealed class NavPanel
    {
        public Transform Frame;
        public GameObject Body, Pages, Editor, Readout;
        public RectTransform Surface;
        public Text Left, Middle, Right, Info, Hint;
        public int Hover = -1;
        readonly Text toast;
        public readonly Button[] PagesKeys = new Button[3], Keys = new Button[10], Edit = new Button[7];
        public readonly Text[] Captions = new Text[10], EditText = new Text[7];
        readonly List<RawImage> art = new List<RawImage>();
        readonly List<Text> labels = new List<Text>();
        Transform chartLayer, labelLayer;
        int sprites, strings;

        static Text Title(Transform parent, float x, float y, float w, float height, string title, Color color, TextAnchor anchor)
        {
            var box = Deck.Box(parent, "Readout", x, y, w, height);
            var text = Skin.AddText(box.transform, title, 16, color, anchor, true, parent.gameObject.layer);
            text.supportRichText = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            return text;
        }

        public NavPanel(FlightHud owner, Transform frame)
        {
            Frame = frame;
            toast = frame.Find("Toast").GetComponentInChildren<Text>(true);
            int layer = frame.gameObject.layer;
            Pages = Skin.CreateUiObject("Pages", frame.Find("Header"), layer);
            Pages.transform.SetSiblingIndex(1);
            var pageWidth = Pages.AddComponent<LayoutElement>();
            pageWidth.minWidth = pageWidth.preferredWidth = 296f;
            pageWidth.flexibleWidth = 0f;
            var row = Pages.AddComponent<HorizontalLayoutGroup>();
            row.spacing = 4f;
            row.childControlWidth = row.childControlHeight = true;
            row.childForceExpandWidth = row.childForceExpandHeight = true;
            string[] names = { "MAP", "WORLD", "MOD" };
            for (int i = 0; i < names.Length; i++)
            {
                int k = i;
                Image face;
                Text txt;
                PagesKeys[i] = Skin.CreateButton(Pages.transform, names[i], names[i], 17, Skin.ButtonBg,
                    Color.white, TextAnchor.MiddleCenter, true, layer, out face, out txt);
                PagesKeys[i].gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                var stripe = Deck.Box(PagesKeys[i].transform, "Active", 0, 0, 1, 1);
                var band = (RectTransform)stripe.transform;
                band.anchorMin = Vector2.zero;
                band.anchorMax = Vector2.right;
                band.offsetMin = Vector2.right * 4f;
                band.offsetMax = new Vector2(-4f, 3f);
                Skin.AddBg(stripe, NavGold, false);
                PagesKeys[i].onClick.AddListener(() => owner.NavSwitch((NavPage)k));
            }

            Body = Deck.Box(frame, "Navigation", 0, 0, Deck.FrameW, Deck.FrameH);
            var left = Deck.SideRail(Body.transform, "Port", false);
            var right = Deck.SideRail(Body.transform, "Starboard", true);
            for (int i = 0; i < Keys.Length; i++)
            {
                int k = i;
                Keys[i] = Deck.HardKey(i < 5 ? left.transform : right.transform, "OSB" + i, "", out Captions[i]);
                Keys[i].onClick.AddListener(() => owner.NavKey(k));
                Describe(Keys[i], k);
            }

            var panel = Deck.Box(Body.transform, "Display", Deck.Inset, Deck.ScreenTop, NavWidth, Deck.ScreenH);
            Skin.AddBg(panel, NavBase, true);
            Transform display = panel.transform;
            Left = Title(display, 6, 0, 200, 38, "", NavInk, TextAnchor.MiddleLeft);
            Middle = Title(display, 196, 0, 300, 38, "", NavGold, TextAnchor.MiddleCenter);
            Right = Title(display, NavWidth - 206, 0, 200, 38, "", NavInk, TextAnchor.MiddleRight);
            var surface = Deck.Box(display, "Chart", 0, 38, NavWidth, NavHeight);
            Surface = (RectTransform)surface.transform;
            Skin.AddBg(surface, new Color32(7, 24, 33, 255), true);
            surface.AddComponent<RectMask2D>();
            chartLayer = Deck.Box(Surface, "Symbols", 0, 0, NavWidth, NavHeight).transform;
            labelLayer = Deck.Box(Surface, "Labels", 0, 0, NavWidth, NavHeight).transform;
            var trigger = surface.AddComponent<EventTrigger>();
            void Listen(EventTriggerType kind)
            {
                var entry = new EventTrigger.Entry { eventID = kind };
                entry.callback.AddListener(data => owner.NavInput(kind, data as PointerEventData));
                trigger.triggers.Add(entry);
            }
            Listen(EventTriggerType.PointerDown);
            Listen(EventTriggerType.InitializePotentialDrag);
            Listen(EventTriggerType.Drag);
            Listen(EventTriggerType.PointerUp);
            Readout = Deck.Box(display, "Telemetry", 0, 476, NavWidth, 46);
            Info = Title(Readout.transform, 0, 0, NavWidth, 46, "", NavInk, TextAnchor.MiddleCenter);
            Editor = Deck.Box(display, "Waypoint", 0, 478, NavWidth, 44);
            float x = 0f;
            float[] widths = { 72, 116, 72, 86, 142, 86, 94 };
            for (int i = 0; i < widths.Length; i++)
            {
                int k = i;
                Image face;
                var slot = Deck.Box(Editor.transform, "Field" + i, x, 0, widths[i], 44);
                var edit = Skin.CreateButton(slot.transform, "Action", "", 16, Skin.ButtonBg,
                    Color.white, TextAnchor.MiddleCenter, true, layer, out face, out EditText[i]);
                var rt = (RectTransform)edit.transform;
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = rt.offsetMax = Vector2.zero;
                edit.onClick.AddListener(() => owner.NavEdit(k));
                Edit[i] = edit;
                Describe(edit, k + 10);
                x += widths[i] + 4;
            }
            Hint = Title(Body.transform, Deck.Inset, Deck.ScreenTop + Deck.ScreenH + 4, NavWidth, 23,
                "", NavMuted, TextAnchor.MiddleCenter);
            Hint.fontSize = 14;
            Hint.fontStyle = FontStyle.Normal;
        }

        void Describe(Button key, int index)
        {
            var listener = key.gameObject.AddComponent<EventTrigger>();
            var enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            enter.callback.AddListener(e => Hover = index);
            listener.triggers.Add(enter);
            var leave = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
            leave.callback.AddListener(e => { if (Hover == index) Hover = -1; });
            listener.triggers.Add(leave);
        }

        static readonly string[] MapHints = {
            "Increase the map range", "Decrease the map range", "Follow the selected target's range",
            "Switch between north up and heading up", "Show or hide the small map on the headset",
            "Show or hide route guidance", "Toggle runways", "Toggle weather radar when storm data is available",
            "Toggle nearby traffic", "Open the world map to edit the flight plan"
        };
        static readonly string[] WorldHints = {
            "Zoom in at the crosshair", "Zoom out at the crosshair", "Fit the route or show the whole map",
            "Center the map on your aircraft", "Lock the chart to pan only, or enable tap and drag editing",
            "Add a waypoint at the crosshair", "Move the selected waypoint to the crosshair",
            "Add your current position and altitude", "Delete the selected waypoint with confirmation",
            "Clear the flight plan with confirmation", "Select the previous waypoint", "Center the selected waypoint",
            "Select the next waypoint", "Decrease altitude", "Use current aircraft altitude",
            "Increase altitude", "Change the altitude step between 10, 100 and 1000 m"
        };

        public void UpdateHint(bool world)
        {
            string[] options = world ? WorldHints : MapHints;
            Hint.text = toast != null && !string.IsNullOrEmpty(toast.text) ? "" :
                Hover >= 0 && Hover < options.Length ? options[Hover] :
                world ? "Center the crosshair, then use + CTR to add or MOVE to reposition a waypoint." :
                "Point at a side key for details. Open WORLD to plan a route.";
        }

        public void Begin()
        {
            sprites = strings = 0;
        }

        public void End()
        {
            for (int i = sprites; i < art.Count && art[i].gameObject.activeSelf; i++) art[i].gameObject.SetActive(false);
            for (int i = strings; i < labels.Count && labels[i].transform.parent.gameObject.activeSelf; i++) labels[i].transform.parent.gameObject.SetActive(false);
        }

        // Chart coordinates start at the top left. North points up before rotation.
        public void Shape(Vector2 center, float width, float height, float angle, Color color, Texture texture = null)
        {
            if (sprites == art.Count)
            {
                var go = Deck.Box(chartLayer, "Ink", 0, 0, 1, 1);
                var image = go.AddComponent<RawImage>();
                image.raycastTarget = false;
                image.rectTransform.pivot = Vector2.one * 0.5f;
                art.Add(image);
            }
            RawImage im = art[sprites++];
            if (!im.gameObject.activeSelf) im.gameObject.SetActive(true);
            im.texture = texture;
            im.color = color;
            RectTransform rt = im.rectTransform;
            rt.anchoredPosition = new Vector2(center.x, -center.y);
            rt.sizeDelta = new Vector2(width, height);
            rt.localRotation = Quaternion.Euler(0, 0, angle);
        }

        public void Stroke(Vector2 a, Vector2 b, float width, Color color)
        {
            if (!ClipRouteLine(NavRect, ref a, ref b)) return;
            Vector2 d = b - a;
            if (d.sqrMagnitude < 0.04f) return;
            Shape((a + b) * 0.5f, d.magnitude + 0.6f, width, Mathf.Atan2(-d.y, d.x) * Mathf.Rad2Deg, color);
        }

        public void TextAt(Vector2 center, string caption, Color color, float width = 76, int size = 15)
        {
            if (strings == labels.Count)
            {
                var box = Deck.Box(labelLayer, "Tag", 0, 0, width, 23);
                Skin.AddBg(box, new Color32(6, 22, 23, 214), false);
                var label = Skin.AddText(box.transform, "", size, color, TextAnchor.MiddleCenter, true, box.layer);
                label.supportRichText = false;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                labels.Add(label);
            }
            Text t = labels[strings++];
            var rt = (RectTransform)t.transform.parent;
            if (!rt.gameObject.activeSelf) rt.gameObject.SetActive(true);
            rt.sizeDelta = new Vector2(width, 23);
            rt.anchoredPosition = new Vector2(center.x - width * 0.5f, 11.5f - center.y);
            t.text = caption;
            t.color = color;
            t.fontSize = size;
        }
    }

    void ReleaseNavigation()
    {
        if (nav == null) return;
        if (nav.Frame != null)
        {
            if (nav.Frame.parent == Deck.Tablet) Deck.ShowMods(true);
            nav.Body.SetActive(false);
            nav.Pages.SetActive(false);
            DestroyNow(nav.Body);
            DestroyNow(nav.Pages);
        }
        nav = null;
        navPressed = false;
    }

    void SyncNavigation(bool available)
    {
        Transform host = Deck.Tablet;
        if (!available || host == null || !haveData || !Alive(ac) || !InFlight())
        {
            ReleaseNavigation();
            return;
        }
        navPlayer = XZ(ac.GlobalPosition);
        if (nav == null || nav.Frame == null || nav.Frame.parent != host)
        {
            ReleaseNavigation();
            MountNavigation(host, win.Open);
        }
        if (!nav.Body.activeInHierarchy || !nav.Frame.GetComponent<Canvas>().enabled)
        {
            navPressed = navConfirm = navDelete = false;
            nav.Hover = -1;
            return;
        }
        float now = Time.unscaledTime;
        bool world = navPage == NavPage.World;
        if (world && metresPerPixel <= 0f) FitPlanAround(navPlayer);
        if (!worldChartFailed)
        {
            try
            {
                if (worldChart == null) worldChart = new TerrainChart(768, true);
                var game = FlightHudServiceProvider.Instance.GameWorld;
                float radius = world ? NavWidth * metresPerPixel * 0.35f : MapKm * 1300f;
                for (int i = 0; i < 2; i++)
                    worldChart.Tick(world ? worldCenter : navPlayer, radius,
                        game.FloatingOriginOffset, game.FloatingOriginSeaLevel, Time.realtimeSinceStartup);
            }
            catch (MissingReferenceException) { DisposeWorldChart(); }
            catch (Exception e)
            {
                worldChartFailed = true;
                Debug.LogWarning("[FlightHUD] Tablet terrain unavailable: " + e.Message);
            }
        }
        if (!navPressed && now < navNextDraw) return;
        navNextDraw = now + 0.1f;
        if (now >= navConfirmUntil) navConfirm = navDelete = false;
        TrackAirports();
        PaintNavigation();
    }

    void MountNavigation(Transform host, bool settings)
    {
        nav = new NavPanel(this, host.Find("Frame"));
        NavSwitch(settings ? NavPage.Mods : NavPage.Map);
    }

    static void NavStyle(Button b, bool active, bool enabled = true, bool caution = false)
    {
        if (b.interactable != enabled) b.interactable = enabled;
        Color color = caution ? Skin.CloseBtnBg : active ? Skin.ButtonSelectedBg : Skin.ButtonBg;
        if (b.colors.normalColor != color) b.colors = Skin.MakeButtonColors(color);
        var text = b.GetComponentInChildren<Text>(true);
        text.color = !enabled ? NavMuted : active || caution ? NavGold : Color.white;
    }

    void NavSwitch(NavPage page)
    {
        navPage = page;
        nav.Hover = -1;
        navPressed = navDragged = navConfirm = navDelete = false;
        navNextDraw = 0f;
        bool mods = page == NavPage.Mods, world = page == NavPage.World;
        nav.Body.SetActive(!mods);
        nav.Editor.SetActive(world);
        nav.Readout.SetActive(!world);
        Deck.ShowMods(mods);
        for (int i = 0; i < 3; i++)
        {
            NavStyle(nav.PagesKeys[i], (int)page == i);
            nav.PagesKeys[i].transform.Find("Active").gameObject.SetActive((int)page == i);
        }
        if (mods) return;
        if (world)
        {
            plot = NavRect;
            if (metresPerPixel <= 0f) FitPlanAround(navPlayer);
            if (selectedWp >= route.Points.Count) FocusWaypoint(-1);
        }
        PaintNavigation();
    }

    void NavKey(int key)
    {
        if (nav == null || navPressed || navPage == NavPage.Mods) return;
        if (navPage == NavPage.Map)
        {
            int range = RangeIndex(MapKm);
            switch (key)
            {
                case 0: hmd.MapRange = MapRanges[Mathf.Min(range + 1, MapRanges.Length - 1)]; break;
                case 1: hmd.MapRange = MapRanges[Mathf.Max(1, range - 1)]; break;
                case 2: hmd.MapRange = 0; break;
                case 3: hmd.MapHeadingUp = !hmd.MapHeadingUp; break;
                case 4: hmd.Minimap = !hmd.Minimap; break;
                case 5: routeVisible = !routeVisible; break;
                case 6: hmd.MapAirports = !hmd.MapAirports; nextMapStarts = 0f; break;
                case 7: hmd.MapWxr = !hmd.MapWxr; break;
                case 8: hmd.MapTraffic = !hmd.MapTraffic; break;
                case 9: NavSwitch(NavPage.World); return;
            }
            if (key != 5) MarkDirty();
        }
        else
        {
            bool confirmed = navConfirm && Time.unscaledTime < navConfirmUntil;
            bool deleted = navDelete && Time.unscaledTime < navConfirmUntil;
            navConfirm = navDelete = false;
            bool selected = selectedWp >= 0 && selectedWp < route.Points.Count;
            switch (key)
            {
                case 0: ZoomChart(plot.center, 0.625f); break;
                case 1: ZoomChart(plot.center, 1.6f); break;
                case 2: FitPlanAround(navPlayer); break;
                case 3: worldCenter = navPlayer; break;
                case 4: navPanOnly = !navPanOnly; break;
                case 5: PlaceNavPoint(worldCenter); break;
                case 6:
                    if (selected) route.Move(selectedWp, new Vector3(worldCenter.x, route.Points[selectedWp].y, worldCenter.y));
                    break;
                case 7: AddWaypoint(navPlayer, Mathf.Round(alt)); break;
                case 8:
                    if (!selected) break;
                    if (!deleted) { navDelete = true; navConfirmUntil = Time.unscaledTime + 3f; break; }
                    route.Remove(selectedWp);
                    FocusWaypoint(Mathf.Min(selectedWp, route.Points.Count - 1));
                    break;
                case 9:
                    if (!confirmed) { navConfirm = true; navConfirmUntil = Time.unscaledTime + 3f; break; }
                    route.Clear();
                    FocusWaypoint(-1);
                    break;
            }
        }
        navNextDraw = 0f;
        PaintNavigation();
    }

    void NavEdit(int action)
    {
        if (navPressed || navPage != NavPage.World) return;
        navConfirm = navDelete = false;
        int count = route.Points.Count;
        if (action == 6) navStep = navStep == 10 ? 100 : navStep == 100 ? 1000 : 10;
        else if (action <= 2 && count > 0)
        {
            FocusWaypoint(Mathf.Clamp(selectedWp + action - 1, 0, count - 1));
            worldCenter = XZ(route.Points[selectedWp]);
        }
        else if (selectedWp >= 0 && selectedWp < count)
        {
            float y = route.Points[selectedWp].y;
            SetAltitude(action == 4 ? Mathf.Round(alt) : y + (action - 4) * navStep);
            FocusWaypoint(selectedWp);
        }
        PaintNavigation();
    }

    void PlaceNavPoint(Vector2 p)
    {
        int count = route.Points.Count;
        AddWaypoint(p, count == 0 ? Mathf.Max(1000f, Mathf.Round(alt)) : route.Points[count - 1].y);
    }

    static Vector2 NavTag(Vector2 p)
    {
        return new Vector2(Mathf.Clamp(p.x, 32, NavWidth - 32), p.y > 40 ? p.y - 26 : p.y + 26);
    }

    void NavInput(EventTriggerType kind, PointerEventData e)
    {
        if (nav == null || navPage != NavPage.World || e == null || !nav.Body.activeInHierarchy) return;
        if (kind == EventTriggerType.InitializePotentialDrag) { e.useDragThreshold = false; return; }
        if (navPressed && navPointer != e.pointerId) return;
        var hit = e.pointerCurrentRaycast;
        if (hit.gameObject != nav.Surface.gameObject)
        {
            if (kind == EventTriggerType.PointerUp) navPressed = false;
            return;
        }
        Vector3 local = nav.Surface.InverseTransformPoint(hit.worldPosition);
        Vector2 pt = new Vector2(local.x, -local.y);
        if (kind == EventTriggerType.PointerDown)
        {
            if (!plot.Contains(pt)) return;
            navPointer = e.pointerId;
            navStart = pt;
            navOrigin = worldCenter;
            navPressed = true;
            navDragged = navConfirm = navDelete = false;
            navGrab = -1;
            float best = 21f;
            for (int i = route.Points.Count - 1; i >= 0; i--)
            {
                Vector2 screen = OnChart(XZ(route.Points[i]));
                if (!plot.Contains(screen)) continue;
                Vector2 label = pt - NavTag(screen);
                float distance = Vector2.Distance(pt, screen);
                if (Mathf.Abs(label.x) <= 31f && Mathf.Abs(label.y) <= 12f)
                    distance = Mathf.Min(distance, 6f + label.magnitude * 0.4f);
                if (distance < best) { best = distance; navGrab = i; }
            }
            if (navGrab >= 0)
            {
                if (!navPanOnly) FocusWaypoint(navGrab);
                navGhost = XZ(route.Points[navGrab]);
            }
        }
        else if (navPressed)
        {
            Vector2 delta = pt - navStart;
            navDragged |= delta.sqrMagnitude > 100f;
            bool inside = plot.Contains(pt);
            if (navDragged && (navGrab < 0 || navPanOnly))
                worldCenter = navOrigin - new Vector2(delta.x, -delta.y) * metresPerPixel;
            else if (navDragged && inside && navGrab < route.Points.Count)
                navGhost = XZ(route.Points[navGrab]) + new Vector2(delta.x, -delta.y) * metresPerPixel;
            if (kind == EventTriggerType.PointerUp)
            {
                navPressed = false;
                // Commit once on release. Moving a point rebuilds all flight gates.
                if (inside && navPanOnly && !navDragged && navGrab >= 0 && navGrab < route.Points.Count)
                    FocusWaypoint(navGrab);
                if (inside && !navPanOnly)
                {
                    if (!navDragged && navGrab < 0) PlaceNavPoint(FromChart(navStart));
                    else if (navDragged && navGrab >= 0 && navGrab < route.Points.Count)
                        route.Move(navGrab, new Vector3(navGhost.x, route.Points[navGrab].y, navGhost.y));
                }
            }
        }
        navNextDraw = 0f;
    }

    void PaintNavigation()
    {
        bool world = navPage == NavPage.World;
        int count = route.Points.Count;
        bool selected = selectedWp >= 0 && selectedWp < count;
        void Key(int i, string text, bool active = false, bool enabled = true, bool caution = false)
        {
            nav.Captions[i].text = text;
            NavStyle(nav.Keys[i], active, enabled, caution);
        }
        if (world)
        {
            Key(0, "ZM +", false, metresPerPixel > 0.5f);
            Key(1, "ZM -", false, metresPerPixel < 800f);
            Key(2, "FIT");
            Key(3, "OWN");
            Key(4, navPanOnly ? "PAN" : "TAP +", true);
            Key(5, "+ CTR", false, count < FlightRoute.Limit);
            Key(6, "MOVE", false, selected);
            Key(7, "+ AC", false, count < FlightRoute.Limit);
            Key(8, navDelete ? "YES?" : "DEL", false, selected, navDelete);
            Key(9, navConfirm ? "YES?" : "CLR", false, count > 0, navConfirm);
            void Edit(int i, string caption, bool enabled)
            {
                nav.EditText[i].text = caption;
                NavStyle(nav.Edit[i], i == 1 || i == 4, enabled);
            }
            Edit(0, "< PREV", selectedWp > 0);
            Edit(1, selected ? "WP " + WaypointNumbers[selectedWp] + " / " + count : "NO WP", count > 0);
            Edit(2, "NEXT >", selectedWp + 1 < count);
            Edit(3, "ALT -", selected);
            Edit(4, selected ? route.Points[selectedWp].y.ToString("0", IC) + " m MSL" : "ALTITUDE", selected);
            Edit(5, "ALT +", selected);
            Edit(6, navStep + " m", true);
            nav.Left.text = "PLAN    " + (route.Length / 1000f).ToString("0.0", IC) + " km";
            nav.Middle.text = navConfirm ? "CLEAR ALL?   PRESS YES" : navDelete ? "DELETE POINT?   PRESS YES" :
                navPressed && navGrab >= 0 && !navPanOnly ? "RELEASE TO PLACE" :
                navPanOnly ? "PAN ONLY    /    + CTR TO ADD" : count >= FlightRoute.Limit ? "WAYPOINT LIMIT" : "TAP TO ADD    /    DRAG TO MOVE";
            nav.Right.text = "NORTH UP";
        }
        else
        {
            Key(0, "RNG +", false, MapKm < 80f);
            Key(1, "RNG -", false, MapKm > 2f);
            Key(2, "AUTO", hmd.MapRange == 0f);
            Key(3, hmd.MapHeadingUp ? "HDG" : "N UP", true);
            Key(4, "MINI", hmd.Minimap);
            Key(5, "RTE", routeVisible);
            Key(6, "APT", hmd.MapAirports);
            Key(7, "WXR", hmd.MapWxr && HasExternalWeatherRadar, HasExternalWeatherRadar);
            Key(8, "TRAF", hmd.MapTraffic);
            Key(9, "PLAN");
            nav.Left.text = "HDG   " + (Mathf.RoundToInt(heading + 360f) % 360).ToString("000", IC) + "°";
            nav.Middle.text = (hmd.MapRange == 0 ? "AUTO   " : "RNG   ") + MapKm.ToString("0", IC) + " km";
            nav.Right.text = hmd.MapHeadingUp ? "HEADING UP" : "NORTH UP";
            int next = 0;
            while (next < count && route.PointPassed(next)) next++;
            string wp = count == 0 ? "NO FLIGHT PLAN" : !routeVisible ? "ROUTE HIDDEN" :
                next >= count ? "ROUTE COMPLETE" : "WP " + WaypointNumbers[next] + "     " +
                (Vector2.Distance(navPlayer, XZ(route.Points[next])) / 1000f).ToString("0.0", IC) + " km";
            nav.Info.text = "GS   " + (gsH * 3.6f).ToString("0", IC) + " km/h          " + wp +
                "          ALT   " + alt.ToString("0", IC) + " m";
        }
        nav.UpdateHint(world);
        PaintChart(world);
    }

    void PaintChart(bool world)
    {
        float angle = !world && hmd.MapHeadingUp ? heading : 0f;
        float radians = angle * Mathf.Deg2Rad;
        Vector2 east = new Vector2(Mathf.Cos(radians), -Mathf.Sin(radians));
        Vector2 north = new Vector2(east.y, -east.x);
        Vector2 center = NavRect.center, origin = world ? worldCenter : navPlayer;
        float mpp = world ? metresPerPixel : MapKm * 1000f / center.y;
        Vector2 Pixel(Vector2 pos)
        {
            Vector2 d = (pos - origin) / mpp;
            return center + east * d.x + north * d.y;
        }
        nav.Begin();
        if (worldChart != null && worldChart.Texture != null)
        {
            float span = worldChart.Span / mpp;
            nav.Shape(Pixel(worldChart.Center), span, span, angle, Color.white, worldChart.Texture);
        }
        Color grid = new Color32(114, 209, 179, 36);
        for (int i = -4; i <= 4; i++)
        {
            float x = center.x + i * 74;
            nav.Shape(new Vector2(x, center.y), 1, NavHeight, 0, grid);
            if (Mathf.Abs(i) <= 2) nav.Shape(new Vector2(center.x, center.y + i * 74), NavWidth, 1, 0, grid);
        }
        if (hmd.MapWxr && HasExternalWeatherRadar)
        {
            Texture weather = EnsureWxrTexture();
            for (int pass = 0; pass < 5; pass++)
            for (int i = 0; i < wxrCellCount; i++)
            {
                WxrCell cell = wxrCells[i];
                float scale;
                Color ink;
                if (!GetWxrPassStyle(cell, pass, out scale, out ink)) continue;
                float size = cell.Radius * scale * 2f / mpp;
                Vector2 p = Pixel(cell.Pos);
                if (size >= 2f && p.x > -size && p.x < NavWidth + size && p.y > -size && p.y < NavHeight + size)
                    nav.Shape(p, size, size, angle, ink, weather);
            }
        }
        if (hmd.MapAirports || world)
        {
            airportTags.Clear();
            foreach (var airport in airports)
            {
                Vector2 p = Pixel(airport.Position);
                if (airport.Hidden || !NavRect.Contains(p)) continue;
                nav.Shape(p, 7, 24, angle - airport.Heading, NavBase);
                nav.Shape(p, 3, 21, angle - airport.Heading, Color.white);
                if (!world || string.IsNullOrEmpty(airport.Name)) continue;
                var area = new Rect(p.x + 8, p.y - 11, 134, 23);
                if (area.xMax > NavWidth || area.yMax > NavHeight - 32 || area.yMin < 0) continue;
                bool overlap = false;
                foreach (var tag in airportTags) if (tag.Overlaps(area)) { overlap = true; break; }
                foreach (var point in route.Points)
                    if (area.Overlaps(new Rect(Pixel(XZ(point)) - new Vector2(38, 36), new Vector2(76, 46)))) { overlap = true; break; }
                if (overlap) continue;
                airportTags.Add(area);
                string name = airport.Name;
                nav.TextAt(area.center, name.Length <= 17 ? name : name.Substring(0, 15) + "..", NavMuted, 134, 13);
            }
        }

        if (!world)
        {
            // Range ring and selected traffic use the same reference as the HUD.
            Vector2 last = center + Vector2.right * 109;
            for (int i = 1; i <= 48; i++)
            {
                float a = i * Mathf.PI / 24;
                Vector2 p = center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 109;
                nav.Stroke(last, p, 1.4f, new Color32(154, 224, 199, 141));
                last = p;
            }
            if (hmd.MapTraffic && Alive(ac) && cockpitT != null)
            {
                try
                {
                    var system = ac.TargetingSystem;
                    if (system != null && system.Targets != null)
                    foreach (var target in system.Targets)
                    {
                        if (target == null || target.IsDead) continue;
                        Vector3 delta = target.Position - cockpitT.position;
                        float limit = target.MaxVisibleRange;
                        if (limit > 0 && delta.sqrMagnitude > limit * limit) continue;
                        Vector2 p = Pixel(navPlayer + XZ(delta));
                        if (!NavRect.Contains(p)) continue;
                        bool active = target == system.CurrentTarget;
                        nav.Shape(p, 11, 11, 45, active ? NavGold : NavInk);
                        nav.Shape(p, 6, 6, 45, NavBase);
                    }
                }
                catch (MissingReferenceException) { }
                catch (InvalidOperationException) { }
            }
        }
        if (world || routeVisible)
        {
            var path = route.Path;
            if (path.Count > 1)
            {
                Vector2 a = Pixel(XZ(path[0]));
                // Bound the number of retained objects even for 64 long legs.
                int step = Mathf.Max(1, Mathf.CeilToInt((path.Count - 1) / 320f));
                for (int i = 1; i < path.Count; i += step)
                {
                    int end = Mathf.Min(path.Count - 1, i + step - 1);
                    Vector2 b = Pixel(XZ(path[end]));
                    nav.Stroke(a, b, 3f, route.SegmentPassed(end) ? NavMuted : NavTrack);
                    a = b;
                }
            }
            for (int i = 0; i < route.Points.Count; i++)
            {
                Vector2 p = Pixel(XZ(route.Points[i]));
                bool selected = world && i == selectedWp;
                if (selected && navPressed && navDragged && navGrab == i && !navPanOnly)
                {
                    nav.Stroke(p, Pixel(navGhost), 2, NavGold);
                    p = Pixel(navGhost);
                }
                if (!NavRect.Contains(p)) continue;
                Color ink = selected ? NavGold : route.PointPassed(i) ? NavMuted : NavTrack;
                nav.Shape(p, 16, 16, 45, ink);
                nav.Shape(p, 10, 10, 45, NavBase);
                if (selected) nav.Shape(p, 6, 6, 45, NavGold);
                Vector2 at = NavTag(p);
                nav.TextAt(at, "WP " + WaypointNumbers[i], ink, 62);
            }
        }
        Vector2 own = Pixel(navPlayer);
        if (NavRect.Contains(own))
        {
            float course = (heading - angle) * Mathf.Deg2Rad;
            Vector2 forward = new Vector2(Mathf.Sin(course), -Mathf.Cos(course));
            Vector2 side = new Vector2(-forward.y, forward.x);
            nav.Stroke(own - forward * 15, own + forward * 19, 5, Color.white);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                nav.Stroke(own + forward * 6, own - forward * 5 + sign * side * 15, 4, Color.white);
                nav.Stroke(own - forward * 10, own - forward * 15 + sign * side * 7, 3, Color.white);
            }
        }
        if (world)
        {
            for (int sign = -1; sign <= 1; sign += 2)
            {
                nav.Stroke(center + Vector2.right * (sign * 7), center + Vector2.right * (sign * 17), 2, NavGold);
                nav.Stroke(center + Vector2.up * (sign * 7), center + Vector2.up * (sign * 17), 2, NavGold);
            }
        }
        Vector2 compass = new Vector2(NavWidth - 38, 40);
        nav.TextAt(compass, "N", NavInk, 24);
        Vector2 northTip = compass + north * 30f, northBase = compass + north * 16f;
        nav.Stroke(northTip, northBase + east * 6f, 3f, NavInk);
        nav.Stroke(northTip, northBase - east * 6f, 3f, NavInk);
        nav.Stroke(northTip, northBase, 3f, NavInk);
        float spanM = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(mpp * 110f)));
        if (spanM * 5f <= mpp * 110f) spanM *= 5f;
        else if (spanM * 2f <= mpp * 110f) spanM *= 2f;
        float bar = spanM / mpp;
        nav.Shape(new Vector2(14 + bar / 2, NavHeight - 10), bar, 3, 0, NavInk);
        nav.TextAt(new Vector2(46, NavHeight - 26), spanM >= 1000f ?
            (spanM / 1000f).ToString("0.#", IC) + " km" : spanM.ToString("0", IC) + " m", NavInk, 72, 14);
        if (worldChart == null || worldChart.Texture == null || worldChartFailed)
            nav.TextAt(new Vector2(center.x, NavHeight - 20), worldChartFailed ? "TERRAIN UNAVAILABLE" : "LOADING TERRAIN", NavMuted, 202);
        nav.End();
    }
}
