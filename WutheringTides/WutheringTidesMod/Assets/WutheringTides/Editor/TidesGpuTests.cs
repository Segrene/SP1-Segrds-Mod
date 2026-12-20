// TidesGpuTests.cs - Batch-mode GPU verification against the built Windows .spmod AssetBundle.
// Renders Glassy, Rough, Tempest, Lightning Flash, 50 km FloatingOrigin shift invariance,
// 120 km ViewDistance horizon extension, and foreground/depth-buffer occlusion.
// Run via: unity run "WutheringTides/WutheringTidesMod" --editor-version 2022.3.9f1 -- -executeMethod TidesGpuTests.Run
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class TidesGpuTests
{
    const int Width = 1152;
    const int Height = 648;

    static void Check(bool cond, string msg)
    {
        if (!cond) throw new Exception("[WT GPU] FAIL: " + msg);
        Debug.Log("[WT GPU] PASS " + msg);
    }

    static Color32[] Capture(Camera cam, string name)
    {
        cam.Render();
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = cam.targetTexture;
        var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        Directory.CreateDirectory("Build");
        File.WriteAllBytes("Build/" + name + ".png", tex.EncodeToPNG());
        Color32[] pixels = tex.GetPixels32();
        UnityEngine.Object.DestroyImmediate(tex);
        return pixels;
    }

    static int ChangedPixels(Color32[] a, Color32[] b)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b) > 10)
                n++;
        }
        return n;
    }

    static float MeanLumaBottomHalf(Color32[] pixels)
    {
        double sum = 0.0;
        int count = 0;
        for (int y = 0; y < Height / 2; y++)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x++)
            {
                Color32 p = pixels[row + x];
                sum += p.r * 0.2126 + p.g * 0.7152 + p.b * 0.0722;
                count++;
            }
        }
        return (float)(sum / Math.Max(1, count));
    }

    static float WaterBand(Color32[] image, int bottom, int top)
    {
        double total = 0;
        for (int i = bottom * Width; i < top * Width; i++)
        {
            var p = image[i];
            total += p.r * 0.2126 + p.g * 0.7152 + p.b * 0.0722;
        }
        return (float)(total / ((top - bottom) * Width));
    }

    // Regression: stock TOD can still feed bright midday sky, fog and a cached
    // reflection probe when WW's own storm deck has covered the visible sky.
    static void CheckDayStorm(Camera cam, OceanRenderer ocean)
    {
        cam.transform.SetPositionAndRotation(new Vector3(0, 34, 0), Quaternion.Euler(6f, 0, 0));
        cam.backgroundColor = new Color(0.09f, 0.10f, 0.12f);
        RenderSettings.fogDensity = 0.00055f;
        RenderSettings.fogColor = new Color(0.81f, 0.77f, 0.72f);
        var cube = new Cubemap(16, TextureFormat.RGBA32, true);
        var pixels = new Color[256];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color(0.98f, 0.88f, 0.75f);
        for (int side = 0; side < 6; side++) cube.SetPixels(pixels, (CubemapFace)side);
        cube.Apply();
        RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Custom;
        RenderSettings.customReflectionTexture = cube;
        RenderSettings.reflectionIntensity = 1f;
        var probe = new GameObject("Daylight reflection").AddComponent<ReflectionProbe>();
        probe.mode = UnityEngine.Rendering.ReflectionProbeMode.Custom;
        probe.customBakedTexture = cube;
        probe.size = Vector3.one * 500000f;
        probe.importance = 10;

        var env = OceanEnvironment.CreateDefaultDaylight();
        env.HorizonColor = RenderSettings.fogColor;
        env.ZenithColor = new Color(0.50f, 0.62f, 0.76f);
        var weather = new SeaWeatherInput {
            WindXZ = new Vector2(26f, 12f), StormIntensity = 1.35f,
            FromWutheringWinds = true, UsingOfficialApi = true
        };
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetAuto);
        cfg.Quality = WutheringTidesConfig.QualityHigh;
        var solver = new WaveFieldSolver();
        Color32[] Render(string name, float shade, bool useProbe)
        {
            weather.CloudDarkness = shade;
            env.UseSpecProbe = useProbe;
            solver.Reset();
            solver.Step(0, 0, 0f, cfg, weather);
            ocean.SyncForCamera(cam, 0f, solver, env, cfg);
            return Capture(cam, "Sea_" + name);
        }

        var clear = Render("DayClear", 0f, true);
        var analytic = Render("DayClearNoProbe", 0f, false);
        env.SkyOvercast = 0.92f;
        var medium = Render("DayOvercast", 0.60f, true);
        var day = Render("DayTempest", 0.972f, true);
        var noProbe = Render("DayTempestNoProbe", 0.972f, false);
        var core = Render("DayCore", 1f, true);
        weather.LightningFlash = 1f;
        var flash = Render("DayBolt", 0.972f, true);
        weather.LightningFlash = 0f;
        env.Daylight = 0f;
        env.SunVisibility = 0.14f;
        env.SunColor = new Color(0.15f, 0.22f, 0.32f);
        env.HorizonColor = RenderSettings.fogColor = new Color(0.045f, 0.06f, 0.09f);
        env.ZenithColor = new Color(0.025f, 0.035f, 0.06f);
        var night = Render("NightTempest", 0.972f, true);
        UnityEngine.Object.DestroyImmediate(probe.gameObject);
        RenderSettings.customReflectionTexture = null;
        UnityEngine.Object.DestroyImmediate(cube);

        // At 6 degrees down the horizon is at row 383, counting from the bottom.
        float Near(Color32[] frame) => WaterBand(frame, 0, 210);
        float Far(Color32[] frame) => WaterBand(frame, 340, 378);
        Debug.LogFormat("[WT GPU] Near clear {0:F1} partial {1:F1} storm {2:F1} core {3:F1} night {4:F1} flash {5:F1}",
            Near(clear), Near(medium), Near(day), Near(core), Near(night), Near(flash));
        Debug.LogFormat("[WT GPU] Far clear {0:F1} storm {1:F1} noProbe {2:F1} night {3:F1} clearProbeDelta {4:F1}",
            Far(clear), Far(day), Far(noProbe), Far(night), Mathf.Abs(Far(clear) - Far(analytic)));
        Check(Mathf.Abs(Far(clear) - Far(analytic)) > 3f, "clear sky retains the bright reflection probe");
        Check(Near(day) < Near(clear) * 0.55f && Far(day) < Far(clear) * 0.35f && Far(day) < 52f,
            "bright TOD inputs cannot wash out the storm surface or horizon");
        Check(Near(day) < Near(medium) && Near(medium) < Near(clear) && Near(core) <= Near(day) + 0.5f,
            "sea tracks increasing local cloud shade");
        Check(Mathf.Abs(Far(day) - Far(noProbe)) < 3f && Near(noProbe) < Near(analytic) * 0.6f,
            "daytime analytic and probe reflections both respect heavy overcast");
        Check(Near(night) < Near(day) && Near(night) > 0.1f && Near(flash) > Near(day) * 1.5f,
            "night stays darker and lightning remains visible");
    }

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");

        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogColor = new Color(0.56f, 0.71f, 0.84f);
        RenderSettings.fogDensity = 0.000035f;

        var cam = new GameObject("TestCam").AddComponent<Camera>();
        cam.enabled = false;
        cam.nearClipPlane = 0.5f;
        cam.farClipPlane = 60000f;
        cam.fieldOfView = 60f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.28f, 0.52f, 0.78f);
        cam.depthTextureMode = DepthTextureMode.Depth; // Exercises ShadowCaster depth pass (WutheringWinds cloud compat)
        cam.targetTexture = new RenderTexture(Width, Height, 24);

        var bundle = AssetBundle.LoadFromFile("ModAssetBundles/StandaloneWindows64/wutheringtides");
        Check(bundle != null, "load built Windows AssetBundle");
        var prefab = bundle.LoadAsset<GameObject>("Assets/_ModAssets_/WutheringTides.prefab");
        Check(prefab != null, "load exported WutheringTides prefab");
        var carrier = prefab.GetComponent<MeshRenderer>();
        Material sourceMat = carrier != null ? carrier.sharedMaterial : null;
        Check(sourceMat != null && sourceMat.GetTexture("_DetailTex") is Texture2D, "prefab carries Ocean.mat & OceanDetail texture");
        Check(!ShaderUtil.ShaderHasError(sourceMat.shader), "Ocean.shader compiles cleanly without errors");

        var ocean = new OceanRenderer();
        ocean.Initialize(sourceMat, null);
        Check(ocean.Supported, "OceanRenderer initialized and supported");

        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        var env = OceanEnvironment.CreateDefaultDaylight();
        env.UseSpecProbe = false; // Deterministic analytic sky in empty test scene

        // 1. Empty sky baseline
        cam.transform.SetPositionAndRotation(new Vector3(0f, 18f, 0f), Quaternion.Euler(10f, 35f, 0f));
        var emptySky = Capture(cam, "Sea_EmptySky");

        // 2. Glassy calm sea at low altitude (18 m)
        cfg.ApplyPreset(WutheringTidesConfig.PresetGlassy);
        cfg.Quality = WutheringTidesConfig.QualityBalanced;
        solver.Reset();
        solver.Step(0.0, 0.0, 0f, cfg, new SeaWeatherInput());
        ocean.SyncForCamera(cam, 0f, solver, env, cfg);
        var glassy = Capture(cam, "Sea_Glassy");
        Check(ChangedPixels(emptySky, glassy) > 250000, "Glassy ocean fills lower viewport cleanly");

        // 3. Rough open-ocean waves + whitecaps at low altitude (22 m)
        cfg.ApplyPreset(WutheringTidesConfig.PresetRough);
        cfg.Quality = WutheringTidesConfig.QualityBalanced;
        cam.transform.SetPositionAndRotation(new Vector3(0f, 22f, 0f), Quaternion.Euler(12f, 35f, 0f));
        solver.Reset();
        solver.Step(0.0, 0.0, 0f, cfg, new SeaWeatherInput());
        ocean.SyncForCamera(cam, 0f, solver, env, cfg);
        var rough = Capture(cam, "Sea_Rough");
        Check(ChangedPixels(glassy, rough) > 100000, "Rough swells & whitecaps visibly differ from Glassy sea");

        // 4. FloatingOrigin shift invariance (shift scene & origin by 50 km -> identical image!)
        Vector3 shift = new Vector3(38000f, 0f, -32000f);
        cam.transform.position = new Vector3(0f, 22f, 0f) - shift;
        double absX = (double)cam.transform.position.x + shift.x;
        double absZ = (double)cam.transform.position.z + shift.z;
        solver.Step(absX, absZ, 0f, cfg, new SeaWeatherInput());
        ocean.SyncForCamera(cam, 0f, solver, env, cfg);
        var shifted = Capture(cam, "Sea_OriginShift");
        int shiftDiff = ChangedPixels(rough, shifted);
        Debug.Log("[WT GPU] 50 km FloatingOrigin shift changed pixels = " + shiftDiff);
        Check(shiftDiff < 120, "ocean waves & ripples invariant under 50 km FloatingOrigin shift");

        // 5. Tempest storm ocean linked with WutheringWinds dark overcast + lightning flash reflection
        cam.transform.SetPositionAndRotation(new Vector3(0f, 28f, 0f), Quaternion.Euler(14f, 40f, 0f));
        cfg.Preset = WutheringTidesConfig.PresetAuto;
        cfg.Quality = WutheringTidesConfig.QualityHigh;
        var stormEnv = env;
        stormEnv.ZenithColor = new Color(0.11f, 0.14f, 0.19f);
        stormEnv.HorizonColor = new Color(0.24f, 0.28f, 0.34f);
        stormEnv.SunColor = new Color(0.55f, 0.60f, 0.68f);
        stormEnv.SunVisibility = 0.25f;
        stormEnv.SkyOvercast = 0.92f;
        cam.backgroundColor = stormEnv.HorizonColor;
        RenderSettings.fogColor = stormEnv.HorizonColor;
        RenderSettings.fogDensity = 0.00014f;

        var stormWeather = new SeaWeatherInput
        {
            WindXZ = new Vector2(26f, 12f),
            StormIntensity = 1.35f,
            RainRate = 1.4f,
            CloudDarkness = 0.88f,
            LightningFlash = 0f,
            FromWutheringWinds = true
        };
        solver.Reset();
        solver.Step(0.0, 0.0, 0f, cfg, stormWeather);
        ocean.SyncForCamera(cam, 0f, solver, stormEnv, cfg);
        var tempestDark = Capture(cam, "Sea_Tempest");
        cfg.RainRipples = false;
        ocean.SyncForCamera(cam, 0f, solver, stormEnv, cfg);
        var dry = Capture(cam, "Sea_Dry");
        int wetPixels = ChangedPixels(dry, tempestDark);
        Debug.Log("[WT GPU] Rain changed pixels = " + wetPixels);
        Check(wetPixels > 200, "linked rain adds near-surface ripples");
        cfg.RainRipples = true;
        stormWeather.SimTime = 0.24f;
        solver.Step(0.0, 0.0, 0f, cfg, stormWeather);
        ocean.SyncForCamera(cam, 0f, solver, stormEnv, cfg);
        Check(ChangedPixels(tempestDark, Capture(cam, "Sea_Rings")) > 200, "impact rings follow WW time");
        stormWeather.SimTime = 0f;

        stormWeather.LightningFlash = 1.0f;
        solver.Step(0.0, 0.0, 0f, cfg, stormWeather);
        ocean.SyncForCamera(cam, 0f, solver, stormEnv, cfg);
        var tempestFlash = Capture(cam, "Sea_TempestFlash");

        float darkLuma = MeanLumaBottomHalf(tempestDark);
        float flashLuma = MeanLumaBottomHalf(tempestFlash);
        Debug.Log("[WT GPU] Tempest luma: dark=" + darkLuma.ToString("0.0") + " flash=" + flashLuma.ToString("0.0"));
        Check(flashLuma > darkLuma * 1.40f && flashLuma > darkLuma + 5f, "WutheringWinds lightning flash illuminates storm wave faces & whitecaps");

        // 6. High-altitude ViewDistance horizon test (4,500 m alt, 180 km farClipPlane)
        RenderSettings.fogColor = new Color(0.56f, 0.71f, 0.84f);
        RenderSettings.fogDensity = 0.000012f;
        cam.backgroundColor = new Color(0.28f, 0.52f, 0.78f);
        cam.farClipPlane = 180000f;
        cam.transform.SetPositionAndRotation(new Vector3(0f, 4500f, 0f), Quaternion.Euler(18f, 20f, 0f));
        cfg.ApplyPreset(WutheringTidesConfig.PresetRough);
        cfg.Quality = WutheringTidesConfig.QualityFast;
        solver.Reset();
        solver.Step(0.0, 0.0, 0f, cfg, new SeaWeatherInput());
        ocean.SyncForCamera(cam, 0f, solver, env, cfg);
        var highAltFast = Capture(cam, "Sea_HighAltFast");
        Check(ChangedPixels(emptySky, highAltFast) > 250000, "Fast quality mode renders cleanly to 180 km ViewDistance horizon");

        // 7. Foreground object occlusion test (aircraft/ship hull stays cleanly in front of ocean)
        cam.farClipPlane = 60000f;
        cam.transform.SetPositionAndRotation(new Vector3(0f, 22f, 0f), Quaternion.Euler(12f, 0f, 0f));
        var hull = GameObject.CreatePrimitive(PrimitiveType.Cube);
        hull.transform.position = new Vector3(0f, 8f, 45f);
        hull.transform.localScale = new Vector3(14f, 6f, 18f);
        hull.GetComponent<Renderer>().sharedMaterial = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.85f, 0.15f, 0.10f) };
        ocean.SyncForCamera(cam, 0f, solver, env, cfg);
        var withHull = Capture(cam, "Sea_Occlusion");
        // Sample region where red hull sits; verify red channel dominates (not overwritten by ocean)
        int redPixels = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                Color32 p = withHull[y * Width + x];
                if (p.r > 120 && p.r > p.b + 45) redPixels++;
            }
        Check(redPixels > 5000, "foreground hull occludes ocean properly via Z-buffer (redPx=" + redPixels + ")");

        UnityEngine.Object.DestroyImmediate(hull);
        CheckDayStorm(cam, ocean);

        // 8. Verify Single Pass Instanced (STEREO_INSTANCING_ON) is retained in the built .spmod bundle AND compiles cleanly for both passes
        var bundleKw = sourceMat.shader.keywordSpace.FindKeyword("STEREO_INSTANCING_ON");
        Check(bundleKw.isValid, "built .spmod Ocean.shader retains STEREO_INSTANCING_ON keyword variant");

        var assetShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/WutheringTides/Ocean.shader");
        bool hasStereoForward = false, hasStereoShadow = false;
        var shaderData = assetShader != null ? ShaderUtil.GetShaderData(assetShader) : null;
        if (shaderData != null && shaderData.ActiveSubshader != null)
        {
            var pass0 = shaderData.ActiveSubshader.GetPass(0);
            var v0 = pass0.CompileVariant(UnityEditor.Rendering.ShaderType.Vertex, new[] { "STEREO_INSTANCING_ON" },
                UnityEditor.Rendering.ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64, false);
            var f0 = pass0.CompileVariant(UnityEditor.Rendering.ShaderType.Fragment, new[] { "STEREO_INSTANCING_ON" },
                UnityEditor.Rendering.ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64, false);
            hasStereoForward = v0.Success && f0.Success;

            var pass1 = shaderData.ActiveSubshader.GetPass(1);
            var v1 = pass1.CompileVariant(UnityEditor.Rendering.ShaderType.Vertex, new[] { "STEREO_INSTANCING_ON" },
                UnityEditor.Rendering.ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64, false);
            var f1 = pass1.CompileVariant(UnityEditor.Rendering.ShaderType.Fragment, new[] { "STEREO_INSTANCING_ON" },
                UnityEditor.Rendering.ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64, false);
            hasStereoShadow = v1.Success && f1.Success;
        }
        Check(hasStereoForward && hasStereoShadow, "Ocean.shader compiles STEREO_INSTANCING_ON D3D11 Forward & ShadowCaster variants cleanly");
        var stereoMat = new Material(sourceMat);
        stereoMat.EnableKeyword("STEREO_INSTANCING_ON");
        Check(stereoMat.IsKeywordEnabled("STEREO_INSTANCING_ON") && stereoMat.shader.isSupported,
            "Ocean.mat accepts STEREO_INSTANCING_ON keyword without fallback");
        UnityEngine.Object.DestroyImmediate(stereoMat);

        ocean.Dispose();
        cam.targetTexture.Release();
        bundle.Unload(false);
        Debug.Log("[WT GPU] All GPU probes PASSED.");
    }
}
