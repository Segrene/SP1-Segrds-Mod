// Built into each mod independently. Only the code that hid a renderer may restore it.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using SgModUi;

internal sealed class FtLabelMask
{
    readonly List<MeshRenderer> targets = new List<MeshRenderer>();
    readonly List<MeshRenderer> changed = new List<MeshRenderer>();
    readonly Type labelType;
    readonly FieldInfo dynamicInput;
    readonly PropertyInfo part, aircraft;
    Transform root;
    UnityEngine.Object owner;
    Camera pass;
    float nextScan;
    bool failed;
    int limit, seed;

    public FtLabelMask() : this(GameUi.FindType("Assets.Scripts.Parts.Modifiers.LabelScript")) { }

    internal FtLabelMask(Type type)
    {
        labelType = type;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        dynamicInput = type?.GetField("_hasDynamicInput", flags);
        part = type?.GetProperty("PartScript", flags);
        aircraft = part?.PropertyType.GetProperty("Aircraft", flags);
    }

    public void Reset()
    {
        Restore();
        targets.Clear();
        owner = null;
        root = null;
        limit = 0;
    }

    public void Prepare(UnityEngine.Object player, Transform cockpit, int maxLabels, int sample)
    {
        Restore(); // Also covers interrupted camera passes.

        if (failed || player == null || cockpit == null || maxLabels <= 0 ||
            dynamicInput == null || aircraft == null)
        {
            Reset();
            return;
        }
        if (owner == player && root == cockpit.root && limit == maxLabels && seed == sample && (limit < int.MaxValue || Time.unscaledTime < nextScan)) return;
        root = cockpit.root;
        owner = player;
        limit = maxLabels;
        seed = sample;
        nextScan = Time.unscaledTime + 2f;
        targets.Clear();
        try
        {
            Component[] labels = root.GetComponentsInChildren(labelType, true);
            int first = labels.Length > 0 ? (int)((uint)seed % (uint)labels.Length) : 0;
            int selected = 0;
            for (int i = 0; i < labels.Length && selected < limit; i++)
            {
                Component label = labels[(first + i) % labels.Length];
                if (label == null || !(bool)dynamicInput.GetValue(label)) continue;
                object p = part.GetValue(label, null);
                if (p == null || !ReferenceEquals(aircraft.GetValue(p, null), player)) continue;
                MeshRenderer main = label.GetComponent<MeshRenderer>();
                if (main == null || (limit < int.MaxValue && (!main.enabled || !main.gameObject.activeInHierarchy))) continue;
                targets.Add(main);
                selected++;
                // TMP creates separate children for fallback fonts and sprites.
                foreach (Transform child in label.transform)
                {
                    if (child.GetComponent("TMP_SubMesh") == null) continue;
                    MeshRenderer extra = child.GetComponent<MeshRenderer>();
                    if (extra != null) targets.Add(extra);
                }
            }
        }
        catch (Exception e)
        {
            failed = true;
            Reset();
            Debug.LogWarning("FT label masking unavailable: " + e.Message);
        }
    }

    public void Begin(Camera cam)
    {
        if (pass != null || targets.Count == 0 || cam == null) return;
        pass = cam;
        foreach (var r in targets)
        {
            if (r == null || r.forceRenderingOff) continue;
            r.forceRenderingOff = true;
            changed.Add(r);
        }
    }

    public void End(Camera cam)
    {
        if (cam == pass) Restore();
    }

    void Restore()
    {
        foreach (var r in changed) if (r != null) r.forceRenderingOff = false;
        changed.Clear();
        pass = null;
    }
}
