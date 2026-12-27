// ViewDistanceVrTests.cs - the ViewDistance menu on the shared VR mod tablet (Kit 1.8).
// The component is added to an inactive object, so Start never runs and the real viewdistance.cfg is never touched.
using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

public static partial class ViewDistanceTests
{
    static Button FindButton(Transform root, Func<string, bool> match)
    {
        foreach (var b in root.GetComponentsInChildren<Button>(false))
        {
            var t = b.GetComponentInChildren<Text>();
            if (t != null && match(t.text)) return b;
        }
        return null;
    }

    static Slider FindSlider(Transform root, string label)
    {
        foreach (var s in root.GetComponentsInChildren<Slider>(false))
        {
            var name = s.transform.parent.Find("Name");
            var t = name != null ? name.GetComponent<Text>() : null;
            if (t != null && t.text == label) return s;
        }
        return null;
    }

    static bool HasLabel(Transform root, Func<string, bool> match)
    {
        foreach (var t in root.GetComponentsInChildren<Text>(false))
            if (match(t.text)) return true;
        return false;
    }

    static void TestXrCameraRanges()
    {
        var go = new GameObject("VD range test");
        var target = new RenderTexture(32, 32, 0);
        try
        {
            var cam = go.AddComponent<Camera>();
            cam.farClipPlane = 40000f;
            cam.targetTexture = target;
            var layers = new float[32];
            layers[3] = 2000f;
            layers[4] = 3000f;
            cam.layerCullDistances = layers;
            var owner = new GameObject("VD");
            owner.transform.SetParent(go.transform);
            owner.SetActive(false);
            var vd = owner.AddComponent<ViewDistance>();
            Set(vd, "percent", 500f);
            var apply = typeof(ViewDistance).GetMethod("ApplyCamera", Flags, null, new[] { typeof(Camera) }, null);
            Action sync = () => apply.Invoke(vd, new object[] { cam });
            sync();
            Check(cam.farClipPlane == 40000f, "reflection render target is untouched");
            Set(vd, "xrWorld", cam);
            sync();
            Check(cam.farClipPlane == 200000f && cam.layerCullSpherical, "XR target uses world ranges");
            cam.farClipPlane = 40000f;
            typeof(ViewDistance).GetMethod("PrepareXrCamera", Flags).Invoke(vd, null);
            Check(cam.farClipPlane == 200000f, "stock late reset repaired before XR projection");
            layers = cam.layerCullDistances;
            layers[4] = 4000f;
            cam.layerCullDistances = layers;
            sync();
            Check(cam.layerCullDistances[3] == 10000f && cam.layerCullDistances[4] == 20000f, "per-layer baseline");
            Set(vd, "percent", 100f);
            sync();
            Check(cam.farClipPlane == 40000f && !cam.layerCullSpherical && cam.layerCullDistances[3] == 2000f &&
                cam.layerCullDistances[4] == 4000f, "vanilla restoration");
            cam.targetTexture = null;
            Set(vd, "xrWorld", null);
            Set(vd, "percent", 500f);
            sync();
            Check(cam.farClipPlane == 200000f && !cam.layerCullSpherical, "flat camera keeps planar layers");
            cam.farClipPlane = 0.4f;
            sync();
            Check(Mathf.Approximately(cam.farClipPlane, 0.4f), "cockpit range unchanged");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
            UnityEngine.Object.DestroyImmediate(target);
        }
    }

    // Reproduce the gaze-dependent cut on a world camera. Exercise real frustum
    // culling and the XR pre-render path without requiring an attached headset.
    static void TestDistantVisibility()
    {
        var rig = new GameObject("VD visibility");
        var world = rig.AddComponent<Camera>();
        var target = new RenderTexture(128, 128, 24);
        var pixels = new Texture2D(128, 128, TextureFormat.RGB24, false);
        var before = RenderTexture.active;
        var island = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var ink = new Material(Shader.Find("Unlit/Color")) { color = Color.green };
        try
        {
            island.layer = 30;
            island.transform.position = Vector3.forward * 52000f;
            island.transform.localScale = Vector3.one * 3000f;
            island.GetComponent<Renderer>().sharedMaterial = ink;
            world.targetTexture = target;
            world.cullingMask = 1 << 30;
            world.clearFlags = CameraClearFlags.SolidColor;
            world.backgroundColor = Color.black;
            world.nearClipPlane = 10f;
            world.fieldOfView = 110f;
            var owner = new GameObject("VD");
            owner.transform.SetParent(rig.transform);
            owner.SetActive(false);
            var vd = owner.AddComponent<ViewDistance>();
            Set(vd, "xrWorld", world);
            var prepare = typeof(ViewDistance).GetMethod("PrepareXrCamera", Flags);
            bool Visible(float yaw, float percent)
            {
                rig.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                world.farClipPlane = 40000f;
                Set(vd, "percent", percent);
                prepare.Invoke(vd, null);
                world.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, 128, 128), 0, 0);
                pixels.Apply();
                foreach (var p in pixels.GetPixels32()) if (p.g > 160 && p.r < 40) return true;
                return false;
            }
            Check(!Visible(0f, 100f) && Visible(45f, 100f), "40 km plane cuts a 52 km object only head-on");
            Check(Visible(0f, 500f) && Visible(45f, 500f), "extended world clip preserves both views");
            Check(!Visible(0f, 100f), "vanilla restores the stock clip");
        }
        finally
        {
            RenderTexture.active = before;
            world.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(rig);
            UnityEngine.Object.DestroyImmediate(island);
            UnityEngine.Object.DestroyImmediate(ink);
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(pixels);
        }
    }

    static void TestVrTabletMenu()
    {
        var vdAsm = typeof(ViewDistance).Assembly;
        var gameUi = vdAsm.GetType("SgModUi.GameUi", true);
        var fVr = gameUi.GetField("VrOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        var fCam = gameUi.GetField("VrCameraOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        var camGo = new GameObject("VD_VrTestCam");
        var cam = camGo.AddComponent<Camera>();
        var go = new GameObject("VD_VrUiTest");
        go.SetActive(false);
        float lodBias = QualitySettings.lodBias, shadow = QualitySettings.shadowDistance;
        float fogStart = RenderSettings.fogStartDistance, fogEnd = RenderSettings.fogEndDistance, fogDensity = RenderSettings.fogDensity;
        fVr.SetValue(null, (bool?)true);
        fCam.SetValue(null, cam);
        try
        {
            var vd = go.AddComponent<ViewDistance>();
            Set(vd, "percent", 1000f);
            object win = Read(vd, "win"), btn = Read(vd, "btn");
            var draw = (GUI.WindowFunction)Delegate.CreateDelegate(typeof(GUI.WindowFunction), vd,
                typeof(ViewDistance).GetMethod("DrawWindow", Flags));
            var mWinSync = win.GetType().GetMethod("SyncVr");
            Action sync = () => mWinSync.Invoke(win, new object[] { draw, true, 1f, 0 });

            int res = (int)btn.GetType().GetMethod("SyncVr").Invoke(btn, new object[] { true, "SPG", true, false, 1f });
            var root = GameObject.Find("SgModUi_VrTabletRoot");
            var tablet = root != null ? root.transform.Find("SgModUi_VrTablet") : null;
            var tab = tablet != null ? tablet.Find("Frame/Screen/Home/Directory/Viewport/Content/Tab_00") : null;
            Check(res == 0 && tab != null && HasLabel(tab, t => t == "SPG"), "VD tab (slot 0) on the shared VR tablet");

            win.GetType().GetField("Open").SetValue(win, true);
            sync();
            sync();
            var canvas = tablet.Find("SgModUi_VrWin_56445354");
            Check(canvas != null && canvas.GetComponent<Canvas>().renderMode == RenderMode.WorldSpace, "VD menu fills the tablet screen");

            Check(HasLabel(canvas, t => t.StartsWith("Far left = follow distance")), "fog note drawn through Ui.Label in VR");
            var distance = FindSlider(canvas, "Distance");
            Check(distance != null, "Distance slider row in VR");
            Check(Mathf.Approximately((float)Read(vd, "percent"), 1000f) && Mathf.Approximately(distance.value, 3f),
                "binding the logarithmic slider preserves 1000% instead of sending its 10% minimum");
            distance.value = Mathf.Log10(200f);
            sync();
            Check(Mathf.Approximately((float)Read(vd, "percent"), 200f), "VR Distance slider sets 200 %");

            var preset = FindButton(canvas, t => t == "Vanilla");
            Check(preset != null, "preset choice buttons in VR");
            preset.onClick.Invoke();
            sync();
            Check(Mathf.Approximately((float)Read(vd, "percent"), 100f), "VR Vanilla preset sets 100 %");

            var advanced = FindButton(canvas, t => t.EndsWith(" Advanced"));
            Check(advanced != null, "Advanced fold header in VR");
            advanced.onClick.Invoke();
            sync();
            sync();
            Check(FindButton(canvas, t => t.Contains("Show SPG in the tablet mod list")) != null &&
                FindButton(canvas, t => t == "Reset button position") == null &&
                !HasLabel(canvas, t => t.StartsWith("UI size")) &&
                FindButton(canvas, t => t == "Dump info") != null &&
                HasLabel(canvas, t => t.StartsWith("Key: ")),
                "VR Advanced: tab toggle, Dump info and key note; no screen button position or UI size");

            var close = FindButton(canvas, t => t == "Close");
            Check(close != null, "footer Close in VR");
            close.onClick.Invoke();
            sync();
            Check(!(bool)win.GetType().GetField("Open").GetValue(win), "VR Close closes the VD menu");

            win.GetType().GetMethod("DestroyVr").Invoke(win, null);
            btn.GetType().GetMethod("DestroyVr").Invoke(btn, null);
            Check(GameObject.Find("SgModUi_VrTabletRoot") == null, "VD VR tablet tears down cleanly");
        }
        finally
        {
            var leftover = GameObject.Find("SgModUi_VrTabletRoot");
            if (leftover != null) UnityEngine.Object.DestroyImmediate(leftover);
            fVr.SetValue(null, null);
            fCam.SetValue(null, null);
            UnityEngine.Object.DestroyImmediate(go);
            UnityEngine.Object.DestroyImmediate(camGo);
            QualitySettings.lodBias = lodBias;
            QualitySettings.shadowDistance = shadow;
            RenderSettings.fogStartDistance = fogStart;
            RenderSettings.fogEndDistance = fogEnd;
            RenderSettings.fogDensity = fogDensity;
        }
    }
}
