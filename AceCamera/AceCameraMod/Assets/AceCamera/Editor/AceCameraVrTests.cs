// AceCameraVrTests.cs - the AceCamera menu on the shared VR mod tablet (Kit 1.8).
// The component sits on an inactive object, so Start never runs and no cfg file is read or written.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

public static partial class AceCameraTests
{
    static Button VrButton(Transform root, Func<string, bool> match)
    {
        foreach (var b in root.GetComponentsInChildren<Button>(false))
        {
            var t = b.GetComponentInChildren<Text>();
            if (t != null && match(t.text)) return b;
        }
        return null;
    }

    static bool VrText(Transform root, Func<string, bool> match)
    {
        foreach (var t in root.GetComponentsInChildren<Text>(false))
            if (match(t.text)) return true;
        return false;
    }

    static void TestVrTabletMenu()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var asm = typeof(AceCamera).Assembly;
        var gameUi = asm.GetType("SgModUi.GameUi", true);
        var fVr = gameUi.GetField("VrOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        var fCam = gameUi.GetField("VrCameraOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        var camGo = new GameObject("ACE_VrTestCam");
        var cam = camGo.AddComponent<Camera>();
        var go = new GameObject("ACE_VrUiTest");
        go.SetActive(false);
        string tempCfg = Path.Combine(Path.GetTempPath(), "AceCameraVr-" + Guid.NewGuid().ToString("N") + ".cfg");
        fVr.SetValue(null, (bool?)true);
        fCam.SetValue(null, cam);
        try
        {
            var mod = go.AddComponent<AceCamera>();
            var type = typeof(AceCamera);
            type.GetField("dir", flags).SetValue(mod, Path.GetDirectoryName(tempCfg));
            type.GetField("cfgPath", flags).SetValue(mod, tempCfg);
            Func<string, object> get = name => type.GetField(name, flags).GetValue(mod);
            object win = get("win"), btn = get("btn");
            var profiles = (List<AceCameraProfile>)get("profiles");
            Func<AceCameraProfile> active = () => (AceCameraProfile)type.GetProperty("ActiveProfile", flags).GetValue(mod, null);
            var draw = (GUI.WindowFunction)Delegate.CreateDelegate(typeof(GUI.WindowFunction), mod, type.GetMethod("DrawMenuWindow", flags));
            var mSync = win.GetType().GetMethod("SyncVr");
            Action sync = () => { mSync.Invoke(win, new object[] { draw, true, 1f, 6 }); mSync.Invoke(win, new object[] { draw, true, 1f, 6 }); };

            int res = (int)btn.GetType().GetMethod("SyncVr").Invoke(btn, new object[] { true, "ACE", true, false, 1f });
            var root = GameObject.Find("SgModUi_VrTabletRoot");
            var tablet = root != null ? root.transform.Find("SgModUi_VrTablet") : null;
            var tab = tablet != null ? tablet.Find("Frame/Screen/Home/Directory/Viewport/Content/Tab_06") : null;
            Check(res == 0 && tab != null && VrText(tab, t => t == "ACE"), "ACE tab (slot 6) on the shared VR tablet");

            float recenter = active().RecenterSpeed;
            win.GetType().GetField("Open").SetValue(win, true);
            sync();
            var canvas = tablet.Find("SgModUi_VrWin_4143414D");
            Check(canvas != null && canvas.GetComponent<Canvas>().renderMode == RenderMode.WorldSpace, "ACE menu fills the tablet screen");
            Check(VrButton(canvas, t => t == "Rigid") != null && VrButton(canvas, t => t == "Velocity") != null, "preset row in VR");

            Check(active().RecenterSpeed == recenter, "opening the tablet preserves auto-recenter speed");
            Check(VrButton(canvas, t => t.Contains("Dynamic FOV")) == null &&
                VrButton(canvas, t => t.EndsWith("Flat view settings")) != null, "VR separates flat view settings and omits FOV");

            // Profile dropdown: open, pick the second profile, closes again
            int count = profiles.Count;
            Check(count >= 2, "default profiles (" + count + ")");
            var drop = VrButton(canvas, t => t.StartsWith(active().Name) && t.EndsWith("v"));
            Check(drop != null, "profile dropdown button in VR");
            drop.onClick.Invoke();
            sync();
            string second = profiles[1].Name;
            var item = VrButton(canvas, t => t.Trim() == second);
            Check(item != null, "dropdown lists the profiles");
            item.onClick.Invoke();
            sync();
            Check(active() == profiles[1] && !(bool)get("profileDropdownOpen"), "VR dropdown selects the second profile and closes");

            // Add, rename through the VR text field, then remove with the confirmation row
            VrButton(canvas, t => t == "+").onClick.Invoke();
            sync();
            Check(profiles.Count == count + 1 && active() == profiles[count], "VR + adds a profile and selects it");
            VrButton(canvas, t => t == "Ren").onClick.Invoke();
            sync();
            var input = canvas.GetComponentInChildren<InputField>(false);
            Check(input != null, "VR rename field");
            input.text = "VR Test";
            input.onEndEdit.Invoke("VR Test");
            sync();
            Check(active().Name == "VR Test" && !(bool)get("renamingProfile"), "VR rename commits the new name");
            VrButton(canvas, t => t == "-").onClick.Invoke();
            sync();
            Check(VrText(canvas, t => t == "Remove \"VR Test\"?"), "VR remove asks first");
            VrButton(canvas, t => t == "Remove").onClick.Invoke();
            sync();
            Check(profiles.Count == count && !(bool)get("confirmDeleteProfile"), "VR Remove deletes the profile");

            // Advanced: tablet tab toggle and Dump info, no UI size or button position
            VrButton(canvas, t => t.EndsWith(" Advanced")).onClick.Invoke();
            sync();
            Check(VrButton(canvas, t => t.Contains("Show ACE in the tablet mod list")) != null &&
                VrButton(canvas, t => t == "Reset button pos") == null &&
                VrButton(canvas, t => t == "Dump info") != null &&
                !VrText(canvas, t => t.StartsWith("UI size")) &&
                VrText(canvas, t => t.StartsWith("Keys: Target Hold")),
                "VR Advanced: tab toggle, Dump info and keys; no UI size or screen button position");

            VrButton(canvas, t => t == "Close").onClick.Invoke();
            sync();
            Check(!(bool)win.GetType().GetField("Open").GetValue(win), "VR Close closes the menu");

            Check(File.Exists(tempCfg) && File.ReadAllText(tempCfg).Contains(active().Name), "VR Close saves the edited profile list");

            win.GetType().GetMethod("DestroyVr").Invoke(win, null);
            btn.GetType().GetMethod("DestroyVr").Invoke(btn, null);
            Check(GameObject.Find("SgModUi_VrTabletRoot") == null, "ACE VR tablet tears down cleanly");
        }
        finally
        {
            var leftover = GameObject.Find("SgModUi_VrTabletRoot");
            if (leftover != null) UnityEngine.Object.DestroyImmediate(leftover);
            fVr.SetValue(null, null);
            fCam.SetValue(null, null);
            UnityEngine.Object.DestroyImmediate(go);
            UnityEngine.Object.DestroyImmediate(camGo);
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }
}
