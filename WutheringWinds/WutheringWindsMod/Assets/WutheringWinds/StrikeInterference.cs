// Temporary interference for the player's stock SP1 targeting and NGUI instruments.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using SgModUi;

// Stock weapons consult IsLocked before firing, then rebuild lock in ProcessTarget.
// Gate one processing tick at a time so swapping weapons cannot park an EMP cooldown.
internal sealed class StrikeLock
{
    const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const float TickGate = 0.0001f;
    readonly PropertyInfo targeting, weapon, target, locked, acquiring, progress;
    readonly FieldInfo standard, continuous;
    object gatedWeapon;
    FieldInfo gate;
    bool failed;

    public StrikeLock() : this(GameUi.FindType("Assets.Scripts.Parts.AircraftScript"),
        GameUi.FindType("Assets.Scripts.Parts.Targeting.MissileWeaponSystem"),
        GameUi.FindType("Assets.Scripts.Parts.Targeting.ContinuousMissileWeaponSystem")) { }

    internal StrikeLock(Type aircraft, Type normal, Type sustained)
    {
        targeting = aircraft?.GetProperty("TargetingSystem", Inst);
        weapon = targeting?.PropertyType.GetProperty("SelectedWeaponSystem", Inst);
        target = targeting?.PropertyType.GetProperty("CurrentTarget", Inst);
        locked = target?.PropertyType.GetProperty("IsLocked", Inst);
        acquiring = target?.PropertyType.GetProperty("IsAcquiring", Inst);
        progress = target?.PropertyType.GetProperty("LockTime", Inst);
        standard = normal?.GetField("_timeUntilCanLock", Inst);
        continuous = sustained?.GetField("_timeUntilCanLock", Inst);
    }

    public void Release()
    {
        if (gate == null) return;
        try
        {
            // Never erase another source of interference or force a lock back on.
            if ((float)gate.GetValue(gatedWeapon) == TickGate) gate.SetValue(gatedWeapon, 0f);
        }
        catch (Exception) { failed = true; }
        gate = null;
        gatedWeapon = null;
    }

    public void Interrupt(object aircraft)
    {
        Release();
        if (failed || aircraft == null || locked?.CanWrite != true || acquiring?.CanWrite != true
            || progress?.CanWrite != true) return;
        try
        {
            object system = targeting.GetValue(aircraft, null);
            if (system == null) return;
            object selected = weapon?.GetValue(system, null);
            if (selected == null) return;
            FieldInfo delay = selected.GetType() == standard?.DeclaringType ? standard
                : selected.GetType() == continuous?.DeclaringType ? continuous : null;
            if (delay?.FieldType != typeof(float)) return;
            object track = target.GetValue(system, null);
            if (track == null) return;
            locked.SetValue(track, false, null);
            acquiring.SetValue(track, false, null);
            progress.SetValue(track, 0f, null);
            if ((float)delay.GetValue(selected) <= 0f)
            {
                delay.SetValue(selected, TickGate);
                gatedWeapon = selected;
                gate = delay;
            }
        }
        catch (Exception e)
        {
            failed = true;
            Debug.LogWarning("[WutheringWinds] Missile interference unavailable: " + e.Message);
        }
    }
}

// UIPanel.onChange runs after NGUI builds widget geometry and before it batches draw calls.
// Distort only the generated quads. Transforms, click hitboxes, label text and visibility
// are owned by the game. FlightHUD's F9 mirror consumes local vertices from the same fill.
internal sealed class StockHudGlitch
{
    const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    readonly Type controllerType, predictorType, guiType;
    readonly FieldInfo boxes, panel, fill, geometry, changed;
    readonly PropertyInfo aircraft;
    readonly FieldInfo[] markers, arrows, reticles, gauges;
    readonly Buffer local, transformed, colors;
    readonly MethodInfo rebuild;
    Behaviour controller, predictor, gui;
    readonly List<PanelPass> passes = new List<PanelPass>();
    int key;
    float level;
    float markerRetryAt, gaugeRetryAt;
    bool failed;

    sealed class Buffer
    {
        readonly FieldInfo list, buffer, size;
        public Buffer(Type type, string name)
        {
            list = type?.GetField(name, Inst);
            buffer = list?.FieldType.GetField("buffer", Inst);
            size = list?.FieldType.GetField("size", Inst);
        }

        public T[] Read<T>(object data, out int count)
        {
            count = 0;
            object values = list?.GetValue(data);
            if (values == null || !(size?.GetValue(values) is int n) || n <= 0) return null;
            var items = buffer?.GetValue(values) as T[];
            if (items == null || items.Length < n) return null;
            count = n;
            return items;
        }
    }

    struct Entry
    {
        public Behaviour Widget;
        public int Seed;
    }

    sealed class PanelPass
    {
        public readonly Behaviour Panel;
        public readonly List<Entry> Items = new List<Entry>();
        readonly StockHudGlitch owner;
        readonly Delegate callback;

        public PanelPass(StockHudGlitch owner, Behaviour panel)
        {
            this.owner = owner;
            Panel = panel;
            callback = Delegate.CreateDelegate(owner.changed.FieldType, this, nameof(AfterFill));
            owner.changed.SetValue(panel, Delegate.Combine(owner.changed.GetValue(panel) as Delegate, callback));
        }

        public void Detach()
        {
            if (Panel != null)
                owner.changed.SetValue(Panel, Delegate.Remove(owner.changed.GetValue(Panel) as Delegate, callback));
            Items.Clear();
        }

        public void AfterFill()
        {
            try
            {
                for (int i = 0; i < Items.Count; i++) owner.Distort(Panel, Items[i]);
                Items.Clear(); // A panel can refresh more than once per frame.
            }
            catch (Exception e) { owner.Fail(e); }
        }
    }

    public StockHudGlitch() : this(GameUi.FindType("Assets.Scripts.Airport.TargetingScriptFlat"),
        GameUi.FindType("Assets.Scripts.Airport.TargetBoxScriptFlat"),
        GameUi.FindType("Assets.Scripts.Parts.Targeting.Predictor.PredictorControllerScriptFlat"),
        GameUi.FindType("Assets.Scripts.Airport.GuiScript"), GameUi.FindType("UIWidget")) { }

    static FieldInfo[] Fields(Type type, params string[] names)
    {
        return Array.ConvertAll(names, name => type?.GetField(name, Inst));
    }

    internal StockHudGlitch(Type control, Type box, Type predictor, Type gui, Type widget)
    {
        controllerType = control;
        predictorType = predictor;
        guiType = gui;
        boxes = control?.BaseType?.GetField("_targetBoxes", Inst);
        aircraft = control?.GetProperty("Aircraft", Inst);
        markers = Fields(box, "_sprite", "_nameLabel", "_distanceLabel");
        arrows = Fields(control, "_offscreenArrowSprite", "_offscreenLabel");
        reticles = Fields(predictor, "_aimReticle", "_gunAimReticle", "_targetReticle");
        gauges = Fields(gui, "_altitudeLabel", "_speedLabel", "_fuelLabel", "_throttleLabel");
        panel = widget?.GetField("panel", Inst);
        changed = panel?.FieldType.GetField("onChange", Inst);
        fill = widget?.GetField("fillGeometry", Inst);
        geometry = widget?.GetField("geometry", Inst);
        rebuild = widget?.GetMethod("MarkAsChanged", Inst, null, Type.EmptyTypes, null);
        local = new Buffer(geometry?.FieldType, "verts");
        transformed = new Buffer(geometry?.FieldType, "mRtpVerts");
        colors = new Buffer(geometry?.FieldType, "cols");
    }

    public void Reset()
    {
        foreach (var pass in passes) pass.Detach();
        passes.Clear();
        controller = predictor = gui = null;
        markerRetryAt = gaugeRetryAt = 0f;
    }

    void Fail(Exception e)
    {
        failed = true;
        Reset();
        Debug.LogWarning("[WutheringWinds] Stock marker effects unavailable: " + e.Message);
    }

    static Behaviour Find(Behaviour current, Type type)
    {
        return current != null || type == null ? current : UnityEngine.Object.FindObjectOfType(type) as Behaviour;
    }

    public void Prepare(object player, bool targets, bool instruments, int seed, float age, float strength)
    {
        if (failed || changed == null || rebuild == null || geometry == null || fill == null) return;
        try
        {
            foreach (var pass in passes) pass.Items.Clear();
            key = seed ^ (Mathf.FloorToInt(age * 24f) * 265443576);
            level = Mathf.Clamp01(strength);
            if (targets && Time.unscaledTime >= markerRetryAt)
            {
                markerRetryAt = Time.unscaledTime + 0.5f;
                controller = Find(controller, controllerType);
                predictor = Find(predictor, predictorType);
            }
            if (instruments && Time.unscaledTime >= gaugeRetryAt)
            {
                gaugeRetryAt = Time.unscaledTime + 0.5f;
                gui = Find(gui, guiType);
            }
            if (targets && controller != null && controller.isActiveAndEnabled
                && ReferenceEquals(aircraft?.GetValue(controller, null), player))
            {
                if (boxes?.GetValue(controller) is IList list)
                    for (int i = 0; i < list.Count; i++)
                        Collect(list[i] as Behaviour, markers, 17 + i * 47);
                Collect(controller, arrows, 31);
                Collect(predictor, reticles, 41);
            }
            if (instruments) Collect(gui, gauges, 59);
        }
        catch (Exception e) { Fail(e); }
    }

    void Collect(Behaviour source, FieldInfo[] fields, int seed)
    {
        if (source == null || !source.isActiveAndEnabled) return;
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            if (field == null || !field.DeclaringType.IsInstanceOfType(source)) continue;
            var widget = field.GetValue(source) as Behaviour;
            if (widget == null || !widget.isActiveAndEnabled || !(bool)fill.GetValue(widget)) continue;
            var host = panel.GetValue(widget) as Behaviour;
            if (host == null || !host.isActiveAndEnabled) continue;
            PanelPass pass = null;
            foreach (var candidate in passes) if (candidate.Panel == host) { pass = candidate; break; }
            if (pass == null) passes.Add(pass = new PanelPass(this, host));
            rebuild.Invoke(widget, null);
            pass.Items.Add(new Entry { Widget = widget, Seed = seed + i });
        }
    }

    static float Noise(int a, int b)
    {
        int n = unchecked(a * 374761393 + b * 668265263);
        n = unchecked((n ^ (n >> 13)) * 1274126177);
        return ((n ^ (n >> 16)) & 0x7fffffff) / 2147483647f;
    }

    void Distort(Behaviour host, Entry entry)
    {
        var widget = entry.Widget;
        if (widget == null || !widget.isActiveAndEnabled || panel.GetValue(widget) as Behaviour != host) return;
        var data = geometry.GetValue(widget);
        if (data == null) return;
        var v = local.Read<Vector3>(data, out int n);
        var p = transformed.Read<Vector3>(data, out int np);
        var c = colors.Read<Color32>(data, out int nc);
        if (n == 0 || n % 4 != 0 || np != n || nc != n) return;
        // Ask NGUI for pristine geometry next frame, including the last frame of a strike.
        rebuild.Invoke(widget, null);
        Matrix4x4 toPanel = host.transform.worldToLocalMatrix * widget.transform.localToWorldMatrix;
        int id = key ^ entry.Seed;
        float x = (Noise(key, 1) - 0.5f) * 14f + (Noise(id, 2) - 0.5f) * 9f;
        float y = (Noise(id, 3) - 0.5f) * 4f;
        float dropout = Noise(id, 4) < level * 0.18f ? 0.08f : 1f;
        for (int q = 0; q < n; q += 4)
        {
            float jump = Noise(id, q + 5);
            float dx = x + (jump < 0.23f ? (jump - 0.115f) * 150f : 0f);
            var shift = new Vector3(dx, y, 0f) * level;
            Vector3 panelShift = toPanel.MultiplyVector(shift);
            float fade = Mathf.Lerp(1f, dropout * (0.48f + 0.52f * jump), level);
            for (int i = q; i < q + 4; i++)
            {
                v[i] += shift;
                p[i] += panelShift;
                c[i].a = (byte)(c[i].a * fade);
            }
        }
    }
}
