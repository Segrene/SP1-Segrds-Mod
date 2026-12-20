using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using SgModUi;

public partial class AceCamera
{
    sealed class View
    {
        public object Controller;
        public string Key, Title;
        public bool Cockpit, Custom;
    }

    readonly List<View> views = new List<View>();
    bool foldViews, redirecting;
    Vector2 cameraScroll;
    EventInfo switched;
    Delegate changed;
    MethodInfo cockpitLookup;
    PropertyInfo mainCameraProperty;
    FieldInfo planeCameraField;
    float nextViewRefresh;
    object headOwner;
    Transform headTransform;
    Quaternion savedHead, renderedHead;
    Camera headMain, headPlane;
    float mainFov, planeFov, writtenMain, writtenPlane;
    Vector3 headAngles, previousSpeed;
    float fovBoost;
    bool hasVelocity;

    static bool Special(object controller)
    {
        string name = controller?.GetType().Name;
        return name == "KillCameraController" || name == "TournamentRaceCameraController";
    }

    bool IsSpecialView(object manager)
    {
        return Special(pCamMgrController?.GetValue(manager, null));
    }

    // Store an opaque ID, not the aircraft name, in the shared preferences.
    static string CustomKey(string craft, string label, int index)
    {
        uint h = 2166136261;
        foreach (char ch in craft + "|" + label + "|" + index.ToString(IC))
            h = unchecked((h ^ ch) * 16777619);
        return "cam" + h.ToString("x8", IC);
    }

    void ReleaseViewHooks()
    {
        ResetHead();
        if (switched != null && changed != null && Alive(hookedCamMgr))
        {
            try { switched.RemoveEventHandler(hookedCamMgr, changed); }
            catch (Exception e) { lastErrorNote = e.Message; }
        }
        switched = null;
        changed = null;
        views.Clear();
        nextViewRefresh = 0f;
    }

    void RefreshViews(object mgr)
    {
        if (!Alive(mgr) || aceController == null || tCamMgr == null || Time.unscaledTime < nextViewRefresh) return;
        nextViewRefresh = Time.unscaledTime + 1f;
        try
        {
            if (switched == null)
            {
                cockpitLookup = tCamMgr.GetMethod("GetCurrentCockpitCamera", AnyInst);
                mainCameraProperty = tCamMgr.GetProperty("MainCamera", AnyInst);
                planeCameraField = tCamMgr.GetField("_planeCamera", AnyInst);
                switched = tCamMgr.GetEvent("SwitchedToNewViewMode", AnyInst);
                if (switched != null)
                {
                    changed = Delegate.CreateDelegate(switched.EventHandlerType, this,
                        typeof(AceCamera).GetMethod("ViewChanged", AnyInst));
                    switched.AddEventHandler(mgr, changed);
                }
            }

            var list = fCamMgrControllers.GetValue(mgr) as IList;
            if (list == null) return;
            var ac = GetPlayerAircraft();
            string craft = ac?.Aircraft?.Name ?? "";
            object cockpit = cockpitLookup?.Invoke(mgr, null);
            var vantage = tCamCtrl.GetProperty("CameraVantage", AnyInst);
            views.Clear();
            int customIndex = 0;
            foreach (object ctrl in list)
            {
                if (ctrl == null || Special(ctrl)) continue;
                bool custom = Alive(vantage?.GetValue(ctrl, null));
                string name = pCtrlName.GetValue(ctrl, null) as string ?? ctrl.GetType().Name;
                bool stockSeat = ctrl.GetType().Name == "CockpitCameraController";
                if (stockSeat && ctrl != cockpit) continue;
                if (custom) customIndex++;
                views.Add(new View {
                    Controller = ctrl, Custom = custom, Cockpit = ctrl == cockpit,
                    Title = custom ? "#" + customIndex + " " + name : name,
                    Key = custom ? CustomKey(craft, name, customIndex) : ctrl == aceController ? "ace" : ctrl.GetType().Name
                });
            }
        }
        catch (Exception e) { lastErrorNote = "Views: " + e.Message; }
    }

    View LookupView(object ctrl)
    {
        foreach (var view in views) if (view.Controller == ctrl) return view;
        return null;
    }

    // The same transition event is used for game-forced views. Only accept the
    // three manual callers. Unknown or stripped stacks leave stock behaviour intact.
    static int ManualDirection()
    {
        int direction = 0;
        var stack = new System.Diagnostics.StackTrace(false);
        for (int i = 1; i < stack.FrameCount; i++)
        {
            var method = stack.GetFrame(i).GetMethod();
            if (method == null) continue;
            string type = method.DeclaringType?.Name;
            if (type == "CameraManagerScript")
            {
                if (method.Name == "SwitchToNextViewMode") direction = 1;
                if (method.Name == "SwitchToPreviousViewMode") direction = -1;
                if (method.Name == "UpdateCamera" || method.Name == "AutoSwitchCamera") return 0;
                if (method.Name == "Update") return direction;
            }
            if ((type == "GuiScript" && method.Name == "OnChangeViewButtonClicked") ||
                (type == "MinimapScript" && method.Name == "OnChangeCameraButtonClicked"))
                return direction;
        }
        return 0;
    }

    void ViewChanged(object oldView, object newView)
    {
        if (redirecting || !isActiveAndEnabled || !common.Enabled || common.SkipViews.Count == 0 ||
            Special(oldView) || Special(newView) || !Alive(hookedCamMgr) || mCamMgrSelectCamera == null) return;
        try
        {
            var skipped = LookupView(newView);
            if (skipped == null || !common.SkipViews.Contains(skipped.Key) || IsXrActive(hookedCamMgr)) return;
            int direction = ManualDirection();
            if (direction == 0) return;
            object seat = cockpitLookup?.Invoke(hookedCamMgr, null);
            // Native cycling substitutes the active cockpit at the stock cockpit slot.
            var order = new List<object>();
            foreach (object ctrl in (IList)fCamMgrControllers.GetValue(hookedCamMgr))
            {
                if (ctrl == null || Special(ctrl)) continue;
                if (ctrl.GetType().Name == "CockpitCameraController")
                {
                    if (seat != null) order.Add(seat);
                }
                else if (ctrl != seat) order.Add(ctrl);
            }
            int start = order.IndexOf(newView);
            if (start < 0) return;
            for (int n = 1; n < order.Count; n++)
            {
                var ctrl = order[(start + order.Count + direction * n) % order.Count];
                var item = LookupView(ctrl);
                if (item == null || common.SkipViews.Contains(item.Key) || !(bool)pCtrlIsActive.GetValue(ctrl, null)) continue;
                redirecting = true;
                mCamMgrSelectCamera.Invoke(hookedCamMgr, new object[] { ctrl, true, true });
                return;
            }
        }
        catch (Exception e) { lastErrorNote = "Cycle: " + e.Message; }
        finally { redirecting = false; }
    }

    void DrawViewSettings()
    {
        if (!Ui.Fold(ref foldViews, Ui.VrMode ? "Flat view settings" : "View cycle & first person")) return;
        if (Ui.VrMode) Ui.Label("These settings apply outside VR. The headset controls your view in VR.");
        common.StartInAce = MenuToggle(common.StartInAce, "Start flights in Ace Camera");
        common.CockpitMotion = MenuToggle(common.CockpitMotion, "Ace first person on cockpit");
        common.HeadMotion = MenuRange("Head motion", common.HeadMotion, 0f, 2f, 0.05f,
            (common.HeadMotion * 100f).ToString("0", IC) + "%");
        common.HeadFov = MenuRange("Speed FOV", common.HeadFov, 0f, 12f, 0.5f, "+" + common.HeadFov.ToString("0.0", IC) + " deg");
        if (views.Count == 0) { Ui.Label("Camera list available in flight"); return; }
        Ui.Label("Skip affects manual next / previous only.");
        bool vr = Ui.VrMode;
        bool scroll = views.Count > 6;
        if (scroll)
        {
            if (vr) Ui.BeginScroll(ref cameraScroll, 220f);
            else cameraScroll = GUILayout.BeginScrollView(cameraScroll, false, false, GUILayout.Height(155f));
        }
        foreach (var v in views)
        {
            Ui.BeginRow();
            if (vr) Ui.Label(v.Title);
            else GUILayout.Label(v.Title, GUILayout.ExpandWidth(true));
            ViewToggle(v.Key, "Skip", common.SkipViews);
            if (v.Custom && !v.Cockpit) ViewToggle(v.Key, "Ace FP", common.HeadViews);
            else Ui.Label(v.Cockpit ? "Cockpit" : "", 76f);
            Ui.EndRow();
        }
        if (scroll)
        {
            if (vr) Ui.EndScroll();
            else GUILayout.EndScrollView();
        }
    }

    void ViewToggle(string key, string label, HashSet<string> set)
    {
        bool before = set.Contains(key);
        bool after = Ui.VrMode
            ? before != Ui.FixedButton((before ? "■ " : "□ ") + label, 76f, before)
            : GUILayout.Toggle(before, label, GUILayout.Width(76f));
        if (after == before) return;
        if (before) set.Remove(key); else set.Add(key);
        MarkDirty();
    }

    // Use only the final native pose. Preserve free look, cockpit visibility,
    // zoom targets and camera part output variables.
    void ApplyHead()
    {
        try
        {
            if (!common.Enabled || !Alive(hookedCamMgr) || views.Count == 0 || IsXrActive(hookedCamMgr))
            { ResetHead(); return; }
            var ctrl = pCamMgrController.GetValue(hookedCamMgr, null);
            var view = LookupView(ctrl);
            if (view == null || !(view.Cockpit ? common.CockpitMotion : view.Custom && common.HeadViews.Contains(view.Key)))
            { ResetHead(); return; }
            if (headOwner != ctrl) { ResetHead(); headOwner = ctrl; }
            var pose = pCamMgrCamTransform.GetValue(hookedCamMgr, null) as Transform;
            var main = mainCameraProperty?.GetValue(hookedCamMgr, null) as Camera;
            var ac = GetPlayerAircraft();
            if (!Alive(ac) || pose == null || main == null || main.stereoEnabled) { ResetHead(); return; }
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            Vector3 speed = ac.Velocity;
            if (dt > 0f)
            {
                Vector3 accel = hasVelocity ? (speed - previousSpeed) / dt : Vector3.zero;
                Vector3 rate = Vector3.zero;
                Rigidbody rb = realBodyFn?.Invoke();
                if (rb != null) rate = pose.InverseTransformDirection(rb.angularVelocity);
                Vector3 g = pose.InverseTransformDirection(accel) / 9.81f;
                Vector3 inertia = new Vector3(0.32f * g.y - 0.14f * g.z, -0.38f * g.x, 0.22f * g.x) - rate * 1.45f;
                headAngles = Vector3.Lerp(headAngles, Vector3.ClampMagnitude(inertia, 3.2f), 1f - Mathf.Exp(-dt * 8f));
                float boost = Mathf.InverseLerp(60f, 280f, (speed - ac.WindVelocity).magnitude);
                fovBoost = Mathf.Lerp(fovBoost, boost * common.HeadFov, 1f - Mathf.Exp(-dt * 5f));
                previousSpeed = speed;
                hasVelocity = true;
            }
            headTransform = pose;
            savedHead = pose.rotation;
            Vector3 angles = (headAngles + ReadWeatherMotion(savedHead)) * common.HeadMotion;
            renderedHead = AceCameraSolver.ApplyExternalMotion(savedHead, angles, 0f, false, false);
            pose.rotation = renderedHead;
            if (fovBoost < 0.001f || Mathf.Abs(main.fieldOfView - GetGameBaseFov()) > 0.1f) return;
            headMain = main;
            mainFov = main.fieldOfView;
            main.fieldOfView = writtenMain = Mathf.Min(150f, mainFov + fovBoost);
            headPlane = planeCameraField?.GetValue(hookedCamMgr) as Camera;
            if (headPlane != null && headPlane != headMain)
            {
                planeFov = headPlane.fieldOfView;
                headPlane.fieldOfView = writtenPlane = Mathf.Min(150f, planeFov + fovBoost);
            }
        }
        catch (Exception e) { ResetHead(); lastErrorNote = "First person: " + e.Message; }
    }

    IEnumerator RestoreAfterRender()
    {
        var end = new WaitForEndOfFrame();
        while (true) { yield return end; RestoreHead(); }
    }

    void RestoreHead()
    {
        if (headTransform != null && headTransform.rotation == renderedHead) headTransform.rotation = savedHead;
        if (headMain != null && Mathf.Approximately(headMain.fieldOfView, writtenMain)) headMain.fieldOfView = mainFov;
        if (headPlane != null && headPlane != headMain && Mathf.Approximately(headPlane.fieldOfView, writtenPlane))
            headPlane.fieldOfView = planeFov;
        headTransform = null;
        headMain = headPlane = null;
    }

    void ResetHead()
    {
        RestoreHead();
        headOwner = null;
        headAngles = Vector3.zero;
        hasVelocity = false;
        fovBoost = 0f;
    }
}
