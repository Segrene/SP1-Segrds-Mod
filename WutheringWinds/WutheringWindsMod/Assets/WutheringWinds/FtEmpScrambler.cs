// FtEmpScrambler.cs - Funky Trees built-in readonly variable EMP noise / corruption for WutheringWinds.
// Hooks AircraftScript.ExpressionContext.Properties before expression compilation (and supports runtime recompile)
// so lightning strikes inject realistic 3-6 s Pitot-Static / INS / ADC / Gyro / Targeting sensor chaos
// into Funky Trees FCS, MFD labels, and custom avionics without ever producing NaN/Infinity.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using SgModUi;

public enum FtVarKind
{
    Skip = 0,
    Airspeed,
    Altitude,
    AltitudeAgl,
    AeroAngle,
    PitchAngle,
    RollAngle,
    Heading,
    AngularRate,
    GForce,
    Coordinate,
    UnitRatio,
    TargetDist,
    TargetElevation,
    TargetHeading,
    Ammo,
    ControlAxisSigned,
    ControlAxisUnit,
    GenericFloat
}

public static class FtEmpMath
{
    public static FtVarKind ClassifyVariable(string name)
    {
        if (string.IsNullOrEmpty(name)) return FtVarKind.Skip;
        switch (name)
        {
            // Never scramble Time (breaks rate/PID/timers) or weapon/gear/AG switches (prevents accidental missile fire or gear rip)
            case "Time":
            case "FireGuns":
            case "FireWeapons":
            case "LaunchCountermeasures":
            case "LandingGear":
            case "GearDown":
            case "Activate1":
            case "Activate2":
            case "Activate3":
            case "Activate4":
            case "Activate5":
            case "Activate6":
            case "Activate7":
            case "Activate8":
                return FtVarKind.Skip;

            case "IAS":
            case "TAS":
            case "GS":
                return FtVarKind.Airspeed;

            case "Altitude":
                return FtVarKind.Altitude;
            case "AltitudeAgl":
                return FtVarKind.AltitudeAgl;

            case "AngleOfAttack":
            case "AngleOfSlip":
                return FtVarKind.AeroAngle;

            case "PitchAngle":
                return FtVarKind.PitchAngle;
            case "RollAngle":
                return FtVarKind.RollAngle;
            case "Heading":
                return FtVarKind.Heading;

            case "PitchRate":
            case "RollRate":
            case "YawRate":
                return FtVarKind.AngularRate;

            case "GForce":
            case "VerticalG":
                return FtVarKind.GForce;

            case "Latitude":
            case "Longitude":
                return FtVarKind.Coordinate;

            case "Fuel":
            case "Rpm1":
            case "Rpm2":
            case "Rpm3":
            case "Rpm4":
                return FtVarKind.UnitRatio;

            case "TargetDistance":
                return FtVarKind.TargetDist;
            case "TargetElevation":
                return FtVarKind.TargetElevation;
            case "TargetHeading":
                return FtVarKind.TargetHeading;

            case "ammo":
                return FtVarKind.Ammo;

            case "Pitch":
            case "Roll":
            case "Yaw":
            case "Trim":
            case "VTOL":
            case "Vtol":
                return FtVarKind.ControlAxisSigned;

            case "Throttle":
            case "Brake":
                return FtVarKind.ControlAxisUnit;

            default:
                return FtVarKind.GenericFloat;
        }
    }

    public static bool ShouldCorruptBool(string name)
    {
        return name == "TargetLocked" || name == "TargetLocking" || name == "TargetSelected";
    }

    public static bool ShouldCorruptString(string name)
    {
        return name == "SelectedWeapon";
    }

    static float Hash01(int a, int b)
    {
        int n = a * 374761393 + b * 668265263;
        n = (n ^ (n >> 13)) * 1274126177;
        n ^= (n >> 16);
        return (n & 0x7fffffff) / 2147483647f;
    }

    static float HashSigned(int a, int b)
    {
        return Hash01(a, b) * 2f - 1f;
    }

    // Computes chaotic yet strictly finite corrupted float sensor value during lightning EMP.
    public static float CorruptFloat(float orig, FtVarKind kind, float intensity, float simTime, int seed, int varSalt)
    {
        if (kind == FtVarKind.Skip || intensity <= 0.001f) return orig;
        if (float.IsNaN(orig) || float.IsInfinity(orig)) orig = 0f;

        float g = Mathf.Clamp(intensity, 0f, 2f);
        float blend = Mathf.Clamp01(g);

        // Stepped random hold (~10-14 Hz digital ADC glitch) + continuous high-freq electrical buzz
        int tick = Mathf.FloorToInt(simTime * 11.5f);
        int key = seed ^ (tick * 265443576) ^ (varSalt * 1597334677);
        float stepR = HashSigned(key, varSalt + 17);
        float modeR = Hash01(key, varSalt + 53);
        float buzz = Mathf.Sin(simTime * (37f + (varSalt & 15) * 3.1f) + varSalt) * 0.35f
                   + Mathf.Cos(simTime * (61f + (varSalt & 7) * 4.7f)) * 0.2f;
        float wave = Mathf.Clamp(stepR * 0.8f + buzz * 0.45f, -1.35f, 1.35f);

        // Quadratic probability scaling keeps default ~45% FT noise tense and recoverable,
        // while 100-200% still unleashes frequent full wild overwrites and dropouts.
        float quad = blend * blend;
        bool wildOverwrite = modeR < 0.16f * quad;
        bool dropout = !wildOverwrite && modeR > (1f - 0.10f * quad);

        float val;
        switch (kind)
        {
            case FtVarKind.Airspeed:
                if (dropout) val = Mathf.Lerp(orig, 1.5f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, Hash01(key, 91) * 380f + 5f, blend);
                else val = orig + wave * 95f * g;
                return Mathf.Clamp(val, 0.5f, 650f); // Strictly > 0 so 1/IAS never divides by zero

            case FtVarKind.Altitude:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, Hash01(key, 92) * 14000f, blend);
                else val = orig + wave * 850f * g;
                return Mathf.Clamp(val, -500f, 25000f);

            case FtVarKind.AltitudeAgl:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, Hash01(key, 93) * 8000f, blend);
                else val = orig + wave * 650f * g;
                return Mathf.Clamp(val, 0f, 25000f);

            case FtVarKind.AeroAngle:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, HashSigned(key, 94) * 42f, blend);
                else val = orig + wave * 24f * g;
                return Mathf.Clamp(val, -90f, 90f);

            case FtVarKind.PitchAngle:
                if (wildOverwrite) val = Mathf.Lerp(orig, HashSigned(key, 95) * 65f, blend);
                else val = orig + wave * 36f * g;
                return Mathf.Clamp(val, -90f, 90f);

            case FtVarKind.RollAngle:
                if (wildOverwrite) val = Mathf.Lerp(orig, HashSigned(key, 96) * 145f, blend);
                else val = orig + wave * 82f * g;
                return Mathf.Clamp(val, -180f, 180f);

            case FtVarKind.Heading:
                val = wildOverwrite ? Mathf.Lerp(orig, Hash01(key, 97) * 360f, blend) : orig + wave * 115f * g;
                return Mathf.Repeat(val, 360f);

            case FtVarKind.AngularRate:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, HashSigned(key, 98) * 145f, blend);
                else val = orig + wave * 95f * g;
                return Mathf.Clamp(val, -360f, 360f);

            case FtVarKind.GForce:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, HashSigned(key, 99) * 8f + 1.5f, blend);
                else val = orig + wave * 5.2f * g;
                return Mathf.Clamp(val, -8f, 16f);

            case FtVarKind.Coordinate:
                val = orig + wave * 6500f * g;
                return Mathf.Clamp(val, -500000f, 500000f);

            case FtVarKind.UnitRatio:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, Hash01(key, 100), blend);
                else val = orig + wave * 0.35f * g;
                return Mathf.Clamp01(val);

            case FtVarKind.TargetDist:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else if (wildOverwrite) val = Mathf.Lerp(orig, Hash01(key, 101) * 22000f, blend);
                else val = orig + wave * 3200f * g;
                return Mathf.Clamp(val, 0f, 30000f);

            case FtVarKind.TargetElevation:
                val = wildOverwrite ? Mathf.Lerp(orig, HashSigned(key, 102) * 65f, blend) : orig + wave * 32f * g;
                return Mathf.Clamp(val, -90f, 90f);

            case FtVarKind.TargetHeading:
                val = wildOverwrite ? Mathf.Lerp(orig, Hash01(key, 103) * 360f, blend) : orig + wave * 110f * g;
                return Mathf.Repeat(val, 360f);

            case FtVarKind.Ammo:
                if (dropout) val = Mathf.Lerp(orig, 0f, blend);
                else val = orig + wave * 28f * g;
                return Mathf.Clamp(val, 0f, 999f);

            case FtVarKind.ControlAxisSigned:
                val = orig + wave * 0.32f * g;
                return Mathf.Clamp(val, -1f, 1f);

            case FtVarKind.ControlAxisUnit:
                val = orig + wave * 0.26f * g;
                return Mathf.Clamp01(val);

            default:
                val = orig + wave * Mathf.Max(5f, Mathf.Abs(orig) * 0.65f) * g;
                return Mathf.Clamp(val, -100000f, 100000f);
        }
    }

    public static bool CorruptBool(bool orig, float intensity, float simTime, int seed, int varSalt)
    {
        if (intensity <= 0.05f) return orig;
        int tick = Mathf.FloorToInt(simTime * 13f);
        float r = Hash01(seed ^ (tick * 265443576), varSalt + 303);
        float flipProb = Mathf.Clamp01(intensity * 0.62f);
        return r < flipProb ? !orig : orig;
    }

    static readonly string[] GlitchWeaponStrings = { "ERR//EMP", "---", "???", "SNSR FLT", "NO DATA" };

    public static string CorruptString(string orig, float intensity, float simTime, int seed, int varSalt)
    {
        if (intensity <= 0.05f) return orig;
        int tick = Mathf.FloorToInt(simTime * 10f);
        float r = Hash01(seed ^ (tick * 265443576), varSalt + 409);
        if (r > Mathf.Clamp01(intensity * 0.85f)) return orig;
        int idx = Mathf.Abs(seed + tick + varSalt) % GlitchWeaponStrings.Length;
        return GlitchWeaponStrings[idx];
    }
}

internal class FtEmpState
{
    public bool Active;
    public float Intensity;
    public float SimTime;
    public int Seed;
}

internal class FtFloatProxy
{
    readonly Func<float> orig;
    readonly FtEmpState state;
    readonly FtVarKind kind;
    readonly int salt;

    public static readonly MethodInfo ReadMethod = typeof(FtFloatProxy).GetMethod("Read", BindingFlags.Instance | BindingFlags.Public);

    public FtFloatProxy(Func<float> orig, FtEmpState state, FtVarKind kind, int salt)
    {
        this.orig = orig;
        this.state = state;
        this.kind = kind;
        this.salt = salt;
    }

    public float Read()
    {
        float v = orig();
        if (!state.Active || state.Intensity <= 0.001f) return v;
        return FtEmpMath.CorruptFloat(v, kind, state.Intensity, state.SimTime, state.Seed, salt);
    }
}

internal class FtBoolProxy
{
    readonly Func<bool> orig;
    readonly FtEmpState state;
    readonly int salt;

    public static readonly MethodInfo ReadMethod = typeof(FtBoolProxy).GetMethod("Read", BindingFlags.Instance | BindingFlags.Public);

    public FtBoolProxy(Func<bool> orig, FtEmpState state, int salt)
    {
        this.orig = orig;
        this.state = state;
        this.salt = salt;
    }

    public bool Read()
    {
        bool v = orig();
        if (!state.Active || state.Intensity <= 0.001f) return v;
        return FtEmpMath.CorruptBool(v, state.Intensity, state.SimTime, state.Seed, salt);
    }
}

internal class FtStringProxy
{
    readonly Func<string> orig;
    readonly FtEmpState state;
    readonly int salt;

    public static readonly MethodInfo ReadMethod = typeof(FtStringProxy).GetMethod("Read", BindingFlags.Instance | BindingFlags.Public);

    public FtStringProxy(Func<string> orig, FtEmpState state, int salt)
    {
        this.orig = orig;
        this.state = state;
        this.salt = salt;
    }

    public string Read()
    {
        string v = orig();
        if (!state.Active || state.Intensity <= 0.001f) return v;
        return FtEmpMath.CorruptString(v, state.Intensity, state.SimTime, state.Seed, salt);
    }
}

// Hooks Aircraft.AircraftGenerated and AircraftScript.ExpressionContext.Properties via reflection.
internal class FtEmpHook
{
    const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    bool resolved;
    bool subscribed;
    EventInfo evAircraftGenerated;
    Delegate generatedHandler;
    PropertyInfo pArgsAircraft;

    Type tAircraftScript;
    Type tAircraftControls;
    PropertyInfo pAcLoadContext;
    PropertyInfo pAcExprContext;
    PropertyInfo pAcVarSystem;
    PropertyInfo pCtxProperties;
    MethodInfo mVarSysRecompile;

    Type tInputCtrl;
    MethodInfo mInputCtrlStart;
    Type tLabelScript;
    PropertyInfo pLabelData;
    PropertyInfo pLabelDesignText;
    MethodInfo mLabelMatchInputs;

    readonly Dictionary<int, FtEmpState> statesByAircraftId = new Dictionary<int, FtEmpState>();
    public int WrappedVariableCount { get; private set; }
    public int HookedAircraftCount { get { return statesByAircraftId.Count; } }

    public void ResolveAndSubscribe()
    {
        if (!resolved)
        {
            resolved = true;
            var tAircraft = GameUi.FindType("Assets.Game.AircraftIo.Aircraft");
            if (tAircraft != null) evAircraftGenerated = tAircraft.GetEvent("AircraftGenerated", AnyStatic);

            tAircraftScript = GameUi.FindType("Assets.Scripts.Parts.AircraftScript");
            tAircraftControls = GameUi.FindType("Assets.Scripts.Parts.AircraftControls");
            if (tAircraftScript != null)
            {
                pAcLoadContext = tAircraftScript.GetProperty("LoadContext", AnyInst);
                pAcExprContext = tAircraftScript.GetProperty("ExpressionContext", AnyInst);
                pAcVarSystem = tAircraftScript.GetProperty("VariableSystem", AnyInst);
            }

            var tCtx = GameUi.FindType("Assets.Scripts.Expressions.Context");
            if (tCtx != null) pCtxProperties = tCtx.GetProperty("Properties", AnyInst);

            var tVarSys = GameUi.FindType("Assets.Scripts.Parts.VariableSystemScript");
            if (tVarSys != null) mVarSysRecompile = tVarSys.GetMethod("RecompileAll", AnyInst, null, Type.EmptyTypes, null);

            tInputCtrl = GameUi.FindType("Assets.Scripts.Parts.Modifiers.InputControllerScript");
            if (tInputCtrl != null) mInputCtrlStart = tInputCtrl.GetMethod("Start", AnyInst, null, Type.EmptyTypes, null);

            tLabelScript = GameUi.FindType("Assets.Scripts.Parts.Modifiers.LabelScript");
            if (tLabelScript != null)
            {
                pLabelData = tLabelScript.GetProperty("Data", AnyInst);
                mLabelMatchInputs = tLabelScript.GetMethod("MatchInputs", AnyInst, null, new[] { typeof(string) }, null);
                if (pLabelData != null) pLabelDesignText = pLabelData.PropertyType.GetProperty("DesignText", AnyInst);
            }
        }

        if (!subscribed && evAircraftGenerated != null)
        {
            try
            {
                var m = typeof(FtEmpHook).GetMethod("OnAircraftGenerated", AnyInst);
                generatedHandler = Delegate.CreateDelegate(evAircraftGenerated.EventHandlerType, this, m, false);
                if (generatedHandler != null)
                {
                    evAircraftGenerated.AddEventHandler(null, generatedHandler);
                    subscribed = true;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[WutheringWinds] AircraftGenerated hook failed: " + e.Message);
            }
        }
    }

    public void Unsubscribe()
    {
        if (subscribed && evAircraftGenerated != null && generatedHandler != null)
        {
            try { evAircraftGenerated.RemoveEventHandler(null, generatedHandler); }
            catch (Exception) { }
        }
        subscribed = false;
        ClearAllStates();
    }

    public void ClearAllStates()
    {
        DeactivateStates();
        statesByAircraftId.Clear();
    }

    // A master toggle does not destroy the aircraft or its already compiled proxy getters.
    public void DeactivateStates()
    {
        foreach (var kv in statesByAircraftId)
        {
            kv.Value.Active = false;
            kv.Value.Intensity = 0f;
        }
    }

    void OnAircraftGenerated(object sender, EventArgs e)
    {
        if (e == null) return;
        try
        {
            if (pArgsAircraft == null) pArgsAircraft = e.GetType().GetProperty("AircraftScript", AnyInst);
            var ac = pArgsAircraft != null ? pArgsAircraft.GetValue(e, null) as UnityEngine.Object : null;
            if (ac == null) return;
            // Only wrap flight aircraft (never Designer craft)
            if (!IsFlightAircraft(ac)) return;
            WrapAircraftContext(ac, false);
        }
        catch (Exception) { }
    }

    bool IsFlightAircraft(UnityEngine.Object ac)
    {
        if (ac == null || pAcLoadContext == null) return true;
        try
        {
            object val = pAcLoadContext.GetValue(ac, null);
            return val != null && val.ToString() == "Flight";
        }
        catch (Exception) { return false; }
    }

    public FtEmpState EnsureHooked(UnityEngine.Object ac, bool recompileIfLate)
    {
        if (ac == null) return null;
        int id = ac.GetInstanceID();
        FtEmpState state;
        if (statesByAircraftId.TryGetValue(id, out state)) return state;
        if (!IsFlightAircraft(ac)) return null;
        return WrapAircraftContext(ac, recompileIfLate);
    }

    public void UpdatePlayerEmp(UnityEngine.Object playerAc, bool active, float intensity, float simTime, int seed)
    {
        if (playerAc == null) return;
        FtEmpState state;
        int id = playerAc.GetInstanceID();
        if (!statesByAircraftId.TryGetValue(id, out state))
        {
            if (!active) return;
            state = EnsureHooked(playerAc, true);
            if (state == null) return;
        }
        state.Active = active && intensity > 0.001f;
        state.Intensity = active ? intensity : 0f;
        state.SimTime = simTime;
        state.Seed = seed;
    }

    FtEmpState WrapAircraftContext(UnityEngine.Object ac, bool recompileExisting)
    {
        if (pAcExprContext == null || pCtxProperties == null) return null;
        int id = ac.GetInstanceID();
        FtEmpState state;
        if (statesByAircraftId.TryGetValue(id, out state)) return state;

        state = new FtEmpState();
        statesByAircraftId[id] = state;

        try
        {
            object ctx = pAcExprContext.GetValue(ac, null);
            if (ctx == null) return state;
            var props = pCtxProperties.GetValue(ctx, null) as IDictionary;
            if (props == null || props.Count == 0) return state;

            var keys = new List<string>(props.Count);
            foreach (object k in props.Keys)
            {
                string s = k as string;
                if (!string.IsNullOrEmpty(s)) keys.Add(s);
            }

            int wrapped = 0;
            for (int i = 0; i < keys.Count; i++)
            {
                string name = keys[i];
                object entry = props[name];
                if (entry == null) continue;

                Type tupleType = entry.GetType();
                FieldInfo f1 = tupleType.GetField("Item1");
                FieldInfo f2 = tupleType.GetField("Item2");
                if (f1 == null || f2 == null) continue;

                var origMethod = f1.GetValue(entry) as MethodInfo;
                object origInst = f2.GetValue(entry);
                if (origMethod == null || origInst == null) continue;

                // Only wrap built-in readonly variables owned by AircraftScript or AircraftControls
                // (never touch user-defined AircraftVariable instances!)
                Type instType = origInst.GetType();
                bool isBuiltInOwner = (tAircraftScript != null && tAircraftScript.IsAssignableFrom(instType))
                                   || (tAircraftControls != null && tAircraftControls.IsAssignableFrom(instType));
                if (!isBuiltInOwner) continue;

                int salt = name.GetHashCode() ^ (i * 7919);
                Type ret = origMethod.ReturnType;

                if (ret == typeof(float))
                {
                    FtVarKind kind = FtEmpMath.ClassifyVariable(name);
                    if (kind == FtVarKind.Skip) continue;
                    var origDel = Delegate.CreateDelegate(typeof(Func<float>), origInst, origMethod, false) as Func<float>;
                    if (origDel == null) continue;
                    var proxy = new FtFloatProxy(origDel, state, kind, salt);
                    props[name] = Activator.CreateInstance(tupleType, new object[] { FtFloatProxy.ReadMethod, proxy });
                    wrapped++;
                }
                else if (ret == typeof(bool))
                {
                    if (!FtEmpMath.ShouldCorruptBool(name)) continue;
                    var origDel = Delegate.CreateDelegate(typeof(Func<bool>), origInst, origMethod, false) as Func<bool>;
                    if (origDel == null) continue;
                    var proxy = new FtBoolProxy(origDel, state, salt);
                    props[name] = Activator.CreateInstance(tupleType, new object[] { FtBoolProxy.ReadMethod, proxy });
                    wrapped++;
                }
                else if (ret == typeof(string))
                {
                    if (!FtEmpMath.ShouldCorruptString(name)) continue;
                    var origDel = Delegate.CreateDelegate(typeof(Func<string>), origInst, origMethod, false) as Func<string>;
                    if (origDel == null) continue;
                    var proxy = new FtStringProxy(origDel, state, salt);
                    props[name] = Activator.CreateInstance(tupleType, new object[] { FtStringProxy.ReadMethod, proxy });
                    wrapped++;
                }
            }

            WrappedVariableCount = wrapped;
            if (recompileExisting && wrapped > 0) RecompileExistingCraft(ac);
        }
        catch (Exception e)
        {
            Debug.Log("[WutheringWinds] FT EMP wrap error: " + e.Message);
        }
        return state;
    }

    void RecompileExistingCraft(UnityEngine.Object ac)
    {
        try
        {
            // 1. VariableSystemScript (all Setters + VariableOutputs)
            if (pAcVarSystem != null && mVarSysRecompile != null)
            {
                object vs = pAcVarSystem.GetValue(ac, null);
                if (vs != null) mVarSysRecompile.Invoke(vs, null);
            }

            var comp = ac as Component;
            if (comp == null) return;

            // 2. InputControllerScript (rebinds _activateInput and _inputAxis against wrapped Context)
            if (tInputCtrl != null && mInputCtrlStart != null)
            {
                var ctrls = comp.GetComponentsInChildren(tInputCtrl, true);
                for (int i = 0; i < ctrls.Length; i++)
                {
                    try { mInputCtrlStart.Invoke(ctrls[i], null); }
                    catch (Exception) { }
                }
            }

            // 3. LabelScript (re-parses cockpit MFD / XML labels)
            if (tLabelScript != null && mLabelMatchInputs != null && pLabelData != null && pLabelDesignText != null)
            {
                var labels = comp.GetComponentsInChildren(tLabelScript, true);
                for (int i = 0; i < labels.Length; i++)
                {
                    try
                    {
                        object data = pLabelData.GetValue(labels[i], null);
                        string txt = data != null ? pLabelDesignText.GetValue(data, null) as string : null;
                        if (!string.IsNullOrEmpty(txt)) mLabelMatchInputs.Invoke(labels[i], new object[] { txt });
                    }
                    catch (Exception) { }
                }
            }
        }
        catch (Exception) { }
    }
}
