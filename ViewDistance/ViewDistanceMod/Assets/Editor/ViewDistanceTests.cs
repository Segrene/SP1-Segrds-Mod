// ViewDistanceTests.cs - Editor batch unit tests for ViewDistanceMath and ViewDistance config/presets.
// Run via: unity run "ViewDistance\ViewDistanceMod" --editor-version 2022.3.9f1 -- -executeMethod ViewDistanceTests.RunAll
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public static partial class ViewDistanceTests
{
    static int passed;
    static int failed;
    static readonly List<string> failures = new List<string>();
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void RunAll()
    {
        passed = 0;
        failed = 0;
        failures.Clear();

        Run("FogDensityAndDistanceMath", TestFogDensityAndDistanceMath);
        Run("FogDensitySmallValueTransitions", TestFogDensitySmallValueTransitions);
        Run("CameraFarClipGuards", TestCameraFarClipGuards);
        Run("ProximityGuardsAndClamps", TestProximityGuardsAndClamps);
        Run("ParsingFormattingAndButtonLabel", TestParsingFormattingAndButtonLabel);
        Run("ConfigRoundTripNonFiniteAndPresets", TestConfigRoundTripNonFiniteAndPresets);
        Run("XrCameraRanges", TestXrCameraRanges);
        Run("DistantVisibility", TestDistantVisibility);
        Run("VrTabletMenu", TestVrTabletMenu);

        Debug.Log(string.Format("[ViewDistanceTests] finished: passed={0}, failed={1}", passed, failed));
        if (failed > 0)
        {
            foreach (string f in failures) Debug.LogError("[ViewDistanceTests] FAIL: " + f);
            EditorApplication.Exit(1);
        }
    }

    static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Debug.Log("[ViewDistanceTests] PASS: " + name);
        }
        catch (Exception e)
        {
            failed++;
            failures.Add(name + ": " + e.Message);
        }
    }

    static void Check(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    static void CheckNear(float actual, float expected, float tol, string msg)
    {
        if (float.IsNaN(actual) || float.IsInfinity(actual) || Mathf.Abs(actual - expected) > tol)
            throw new Exception(string.Format("{0} (expected {1}, got {2}, tol {3})", msg, expected, actual, tol));
    }

    static object Read(object obj, string field) { return obj.GetType().GetField(field, Flags).GetValue(obj); }
    static void Set(object obj, string field, object val) { obj.GetType().GetField(field, Flags).SetValue(obj, val); }
    static object Call(object obj, string method, params object[] args) { return obj.GetType().GetMethod(method, Flags).Invoke(obj, args); }

    static void TestFogDensityAndDistanceMath()
    {
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 100f, -1f), 1f, 1e-5f, "100% same");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 200f, -1f), 0.5f, 1e-5f, "200% same");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 50f, -1f), 2f, 1e-5f, "50% same");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 100f, 0f), 0f, 1e-5f, "fog off -> density 0");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 100f, 400f), 0.25f, 1e-5f, "independent fog 400%");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(false, true, 200f, 0f), 1f, 1e-5f, "mod off restores 1");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, false, 200f, 0f), 1f, 1e-5f, "doFog false restores 1");

        CheckNear(ViewDistanceMath.EffectiveFogDistanceScale(true, true, 100f, 0f), 100f, 1e-4f, "fog off linear distance scale");
        CheckNear(ViewDistanceMath.EffectiveFogDistanceScale(true, true, 200f, -1f), 2f, 1e-4f, "200% linear distance scale");
        CheckNear(ViewDistanceMath.EffectiveFogDistanceScale(false, true, 200f, 0f), 1f, 1e-4f, "disabled linear distance scale");
    }

    static void TestFogDensitySmallValueTransitions()
    {
        // SP1 40 km default exponential-squared fog density is ~6.5873e-5.
        const float baseD = 6.5873e-5f;
        float d500 = baseD / 5f;     // 1.3175e-5
        float d1000 = baseD / 10f;   // 6.5873e-6
        float d10000 = baseD / 100f; // 6.5873e-7

        Check(!ViewDistanceMath.Same(d500, d1000), "500% vs 1000% fog density must differ");
        Check(!ViewDistanceMath.Same(d1000, 0f), "1000% vs Off fog density must differ");
        Check(!ViewDistanceMath.Same(0f, d1000), "Off vs 1000% fog density must differ");
        Check(!ViewDistanceMath.Same(d10000, 0f), "10000% vs Off fog density must differ");
        Check(ViewDistanceMath.Same(d1000, d1000), "identical small fog density matches");

        float origDensity = RenderSettings.fogDensity;
        float origStart = RenderSettings.fogStartDistance;
        float origEnd = RenderSettings.fogEndDistance;
        var go = new GameObject("ViewDistanceFogTransitionTest");
        go.SetActive(false);
        try
        {
            RenderSettings.fogDensity = baseD;
            var vd = go.AddComponent<ViewDistance>();
            Set(vd, "doLod", false);
            Set(vd, "doShadow", false);
            Set(vd, "doFog", true);
            Set(vd, "modEnabled", true);

            Call(vd, "SetFogPercent", 500f, false);
            CheckNear(RenderSettings.fogDensity, d500, 1e-8f, "apply 500% fog");
            Call(vd, "SetFogPercent", 1000f, false);
            CheckNear(RenderSettings.fogDensity, d1000, 1e-8f, "500% -> 1000% fog");
            Call(vd, "SetFogPercent", 0f, false);
            CheckNear(RenderSettings.fogDensity, 0f, 1e-9f, "1000% -> Off fog");
            Call(vd, "SetFogPercent", 1000f, false);
            CheckNear(RenderSettings.fogDensity, d1000, 1e-8f, "Off -> 1000% fog");
            Call(vd, "SetFogPercent", 500f, false);
            CheckNear(RenderSettings.fogDensity, d500, 1e-8f, "1000% -> 500% fog");
            Call(vd, "SetFogPercent", -1f, false);
            CheckNear(RenderSettings.fogDensity, baseD, 1e-8f, "restore Same (100%) fog");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
            RenderSettings.fogDensity = origDensity;
            RenderSettings.fogStartDistance = origStart;
            RenderSettings.fogEndDistance = origEnd;
        }
    }

    static void TestCameraFarClipGuards()
    {
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 2f, true, true, 1000000f, 5000f), 80000f, 1f, "cam 200%");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 50f, true, true, 1000000f, 5000f), 1000000f, 1f, "cam maxFar cap");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 0.25f, true, true, 1000000f, 5000f), 10000f, 1f, "cam 25%");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 0.05f, true, true, 1000000f, 5000f), 5000f, 1f, "cam minFarFloor");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 100f, 0.05f, true, true, 1000000f, 5000f), 10000f, 1f, "cam near*100 floor");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(3000f, 0.1f, 0.5f, true, true, 1000000f, 5000f), 3000f, 1f, "cam below floor keeps base");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 2f, false, true, 1000000f, 5000f), 40000f, 1f, "mod off keeps base");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 2f, true, false, 1000000f, 5000f), 40000f, 1f, "doCamera off keeps base");
    }

    static void TestProximityGuardsAndClamps()
    {
        float s, a, u;

        // Standard island (20/35/45 km) at 200% -> 40/70/90 km
        ViewDistanceMath.ComputeProximitySquared(
            20000f * 20000f, 35000f * 35000f, 45000f * 45000f,
            2f, true, true, false, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(s), 40000f, 1f, "island 200% sync");
        CheckNear(Mathf.Sqrt(a), 70000f, 1f, "island 200% async");
        CheckNear(Mathf.Sqrt(u), 90000f, 1f, "island 200% unload");

        // Terrain tiles must NEVER shrink below 100%, but may still expand above 100%
        ViewDistanceMath.ComputeProximitySquared(
            30000f * 30000f, 45000f * 45000f, 55000f * 55000f,
            0.5f, true, true, true, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 55000f, 1f, "terrain never shrinks below 100%");

        ViewDistanceMath.ComputeProximitySquared(
            30000f * 30000f, 45000f * 45000f, 55000f * 55000f,
            2f, true, true, true, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 110000f, 1f, "terrain expands above 100%");

        // Excluded easter egg must not expand, but may shrink
        ViewDistanceMath.ComputeProximitySquared(
            5000f * 5000f, 8000f * 8000f, 10000f * 10000f,
            3f, true, true, false, true, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 10000f, 1f, "excluded never expands");

        ViewDistanceMath.ComputeProximitySquared(
            5000f * 5000f, 8000f * 8000f, 10000f * 10000f,
            0.5f, true, true, false, true, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 5000f, 1f, "excluded allowed to shrink");

        // Shrinking a short object (3/4/5 km) at 25% respects minUnloadFloor=3000 m
        ViewDistanceMath.ComputeProximitySquared(
            3000f * 3000f, 4000f * 4000f, 5000f * 5000f,
            0.25f, true, true, false, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 3000f, 1f, "minUnloadFloor protects short object");

        // Preserve native ranges already below minUnloadFloor
        ViewDistanceMath.ComputeProximitySquared(
            500f * 500f, 1000f * 1000f, 2000f * 2000f,
            0.5f, true, true, false, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 2000f, 1f, "native range below unload floor stays unchanged");

        // Expanding caps proportionally at maxLoad=150 km
        ViewDistanceMath.ComputeProximitySquared(
            15000f * 15000f, 40000f * 40000f, 50000f * 50000f,
            5f, true, true, false, false, 150000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 150000f, 1f, "maxLoad cap on unload");
        CheckNear(Mathf.Sqrt(s), 45000f, 1f, "maxLoad cap scales sync proportionally");
    }

    static void TestParsingFormattingAndButtonLabel()
    {
        Check(!ViewDistanceMath.Same(float.NaN, float.NaN), "Same rejects NaN");
        Check(!ViewDistanceMath.Same(float.PositiveInfinity, float.PositiveInfinity), "Same rejects Infinity");
        Check(ViewDistanceMath.Same(1000f, 1000.001f), "Same accepts tiny relative diff");

        CheckNear(ViewDistanceMath.ParseFogPercent("same"), -1f, 1e-4f, "fog same");
        CheckNear(ViewDistanceMath.ParseFogPercent("auto"), -1f, 1e-4f, "fog auto");
        CheckNear(ViewDistanceMath.ParseFogPercent("off"), 0f, 1e-4f, "fog off");
        CheckNear(ViewDistanceMath.ParseFogPercent("clear"), 0f, 1e-4f, "fog clear");
        CheckNear(ViewDistanceMath.ParseFogPercent("300%"), 300f, 1e-4f, "fog 300%");
        CheckNear(ViewDistanceMath.ParseFogPercent("5"), ViewDistanceMath.MinPercent, 1e-4f, "fog clamps min");
        CheckNear(ViewDistanceMath.ParseFogPercent("99999"), ViewDistanceMath.MaxPercent, 1e-4f, "fog clamps max");

        Check(ViewDistanceMath.FormatFogPercentCfg(-1f) == "-1", "format fog -1");
        Check(ViewDistanceMath.FormatFogPercentCfg(0f) == "0", "format fog 0");
        Check(ViewDistanceMath.FormatFogPercentCfg(500f) == "500", "format fog 500");

        Check(ViewDistanceMath.ButtonLabel(false, 200f, -1f, true) == "VD off", "off label");
        Check(ViewDistanceMath.ButtonLabel(true, 100f, -1f, true) == "VD 100%", "100% label");
        Check(ViewDistanceMath.ButtonLabel(true, 100f, 0f, true) == "VD Clear", "clear label");
        Check(ViewDistanceMath.ButtonLabel(true, 200f, 0f, true) == "VD 200%*", "custom fog off label");
        Check(ViewDistanceMath.ButtonLabel(true, 150f, 1000f, true) == "VD 150%*", "custom fog % label");
        Check(ViewDistanceMath.ButtonLabel(true, 100f, 0f, false) == "VD 100%", "doFog false hides Clear/*");
    }

    static void TestConfigRoundTripNonFiniteAndPresets()
    {
        var go = new GameObject("ViewDistanceTest");
        go.SetActive(false);
        try
        {
            var vd = go.AddComponent<ViewDistance>();
            Check((bool)Call(vd, "IsVanillaPreset") && !(bool)Call(vd, "IsOptimalPreset"), "starts at vanilla preset");

            // Optimal preset sets 500% + fog same (-1), enables core toggles, and preserves doLod/doShadow
            Set(vd, "modEnabled", false);
            Set(vd, "doFog", false);
            Set(vd, "doLod", false);
            Set(vd, "doShadow", true);
            Set(vd, "fogPercent", 1000f);
            Call(vd, "ApplyOptimalPreset", false);
            Check((bool)Read(vd, "modEnabled") && (bool)Call(vd, "IsOptimalPreset") && !(bool)Call(vd, "IsVanillaPreset"), "optimal preset active");
            CheckNear((float)Read(vd, "percent"), 500f, 1e-4f, "optimal percent");
            CheckNear((float)Read(vd, "fogPercent"), -1f, 1e-4f, "optimal fogPercent follows distance");
            CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 500f, -1f), 0.2f, 1e-5f, "optimal effective fog matches 500%");
            Check(!(bool)Read(vd, "doLod") && (bool)Read(vd, "doShadow"), "optimal preserves doLod and doShadow");

            Set(vd, "doCamera", false);
            Check(!(bool)Call(vd, "IsOptimalPreset"), "disabling core toggle leaves optimal preset");
            Call(vd, "ApplyVanillaPreset", false);
            Check((bool)Call(vd, "IsVanillaPreset"), "vanilla preset active");

            // Config round-trip
            Set(vd, "percent", 250f);
            Set(vd, "fogPercent", 0f);
            Set(vd, "minFarFloor", 7500f);
            Set(vd, "minUnloadFloor", 4500f);
            Set(vd, "doShadow", true);
            Set(vd, "proxExclude", new[] { "Cthulhu", "BrownPearl", "CustomEgg" });
            string text = (string)Call(vd, "FormatConfig");

            var go2 = new GameObject("ViewDistanceTestReload");
            go2.SetActive(false);
            try
            {
                var vd2 = go2.AddComponent<ViewDistance>();
                int bad = 0;
                Action<string> onBad = _ => bad++;
                Call(vd2, "LoadConfigLines", text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None), onBad);
                Check(bad == 0, "round-trip had bad lines: " + bad);
                CheckNear((float)Read(vd2, "percent"), 250f, 1e-4f, "percent round-trip");
                CheckNear((float)Read(vd2, "fogPercent"), 0f, 1e-4f, "fogpercent=0 round-trip");
                CheckNear((float)Read(vd2, "minFarFloor"), 7500f, 1e-4f, "minfarfloor round-trip");
                CheckNear((float)Read(vd2, "minUnloadFloor"), 4500f, 1e-4f, "minunloadfloor round-trip");
                Check((bool)Read(vd2, "doShadow"), "shadow round-trip");

                // Reject non-finite values
                Call(vd2, "LoadConfigLines", new[]
                {
                    "percent = NaN",
                    "percent = Infinity",
                    "maxfar = -Infinity",
                    "uiscale = NaN",
                    "minfarfloor = NaN",
                    "minunloadfloor = Infinity",
                    "buttonpos = NaN, 0.5"
                }, onBad);
                Check(bad == 7, "expected 7 bad non-finite lines, got " + bad);
                CheckNear((float)Read(vd2, "percent"), 250f, 1e-4f, "percent preserved after NaN/Inf");
                CheckNear((float)Read(vd2, "minFarFloor"), 7500f, 1e-4f, "minfarfloor preserved after NaN");

                // Legacy hotkeys and steps are ignored cleanly and omitted on save; only key_button remains
                int legacyBad = 0;
                Action<string> onLegacyBad = _ => legacyBad++;
                Call(vd2, "LoadConfigLines", new[]
                {
                    "key_menu = Home",
                    "key_window = F7",
                    "key_up = PageUp",
                    "key_down = PageDown",
                    "key_reset = End",
                    "steps = 50, 100, 200",
                    "key_button = Insert"
                }, onLegacyBad);
                Check(legacyBad == 0, "legacy hotkey lines ignored cleanly");
                Check((KeyCode)Read(vd2, "keyButton") == KeyCode.Insert, "key_button preserved");
                string savedText = (string)Call(vd2, "FormatConfig");
                Check(savedText.Contains("key_button = Insert"), "key_button written");
                Check(!savedText.Contains("key_menu") && !savedText.Contains("key_up") && !savedText.Contains("key_down")
                    && !savedText.Contains("key_reset") && !savedText.Contains("steps ="), "removed hotkeys omitted from cfg");

                // Named fog aliases
                int aliasBad = 0;
                Action<string> onAliasBad = _ => aliasBad++;
                Call(vd2, "LoadConfigLines", new[] { "fogpercent = same" }, onAliasBad);
                CheckNear((float)Read(vd2, "fogPercent"), -1f, 1e-4f, "fogpercent=same");
                Call(vd2, "LoadConfigLines", new[] { "fogpercent = clear" }, onAliasBad);
                CheckNear((float)Read(vd2, "fogPercent"), 0f, 1e-4f, "fogpercent=clear");
                Call(vd2, "LoadConfigLines", new[] { "fogpercent = 300%" }, onAliasBad);
                CheckNear((float)Read(vd2, "fogPercent"), 300f, 1e-4f, "fogpercent=300%");
                Check(aliasBad == 0, "fog aliases had bad lines");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go2);
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
        }
    }
}
