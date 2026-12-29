// WutheringWindsTests.cs - Editor batch unit tests for WutheringWindsConfig, StormFieldSolver,
// StormCellField, and StormAudioSynth.
// Run via -executeMethod WutheringWindsTests.RunAll in batch mode.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public static class WutheringWindsTests
{
    static int passed;
    static int failed;
    static readonly List<string> failures = new List<string>();

    public static void RunAll()
    {
        passed = 0;
        failed = 0;
        failures.Clear();

        Run("DefaultConfigMatchesYinshiHardcoreSpec", TestDefaultConfigMatchesYinshiHardcoreSpec);
        Run("ConfigSerializeParseRoundTrip", TestConfigSerializeParseRoundTrip);
        Run("ConfigPresetsAndClamping", TestConfigPresetsAndClamping);
        Run("WindHeadingAviationConvention", TestWindHeadingAviationConvention);
        Run("AltitudeWindShearAndGroundSafety", TestAltitudeWindShearAndGroundSafety);
        Run("NoiseContinuityAndFloatingOriginInvariance", TestNoiseContinuityAndFloatingOriginInvariance);
        Run("StormCellImmersionAndConvectiveDrafts", TestStormCellImmersionAndConvectiveDrafts);
        Run("CloudApproach", TestCloudApproach);
        Run("StormCellRecyclingAndFlashDecay", TestStormCellRecyclingAndFlashDecay);
        Run("CloudTurbulenceSurgeAndElectricHazard", TestCloudTurbulenceSurgeAndElectricHazard);
        Run("StrikeRateGroundProtectionAndDisabledZero", TestStrikeRateGroundProtectionAndDisabledZero);
        Run("StrikeImpulseMassScalingAndNoNaN", TestStrikeImpulseMassScalingAndNoNaN);
        Run("ThunderDelayAndRolloff", TestThunderDelayAndRolloff);
        Run("BoltGeometryEndpointsAndBranches", TestBoltGeometryEndpointsAndBranches);
        Run("ProceduralAudioSynthesisBoundsAndNonSilence", TestProceduralAudioSynthesisBoundsAndNonSilence);
        Run("FtEmpVariableClassificationAndSafety", TestFtEmpVariableClassificationAndSafety);
        Run("FtEmpCorruptionBoundsAndZeroNaN", TestFtEmpCorruptionBoundsAndZeroNaN);
        Run("HighCloudDeckImmersionAndClearSkyAbove", TestHighCloudDeckImmersionAndClearSkyAbove);
        Run("OptionalHudBridge", TestOptionalHudBridge);
        Run("StrikeInterferenceConfig", TestStrikeConfig);
        Run("StrikeMissileLock", TestStrikeLock);
        Run("StockHudGlitch", TestStockHudGlitch);
        Run("StockWeatherOverride", TestStockWeatherOverride);
        Run("StockWindOverride", TestStockWindOverride);
        Run("GpuSettings", TestGpuSettings);
        Run("RegionalWeather", RegionalWeatherTests.RunAll);
        Run("OptionalMistProvider", TestOptionalMistProvider);
        Run("OptionalLightSettings", () =>
        {
            var cfg = WutheringWindsConfig.Parse("cloud_quality = 3");
            Assert(cfg.MistShadows && cfg.LightMist && cfg.Rainbows && !cfg.RegionalWeather, "existing presets keep regional skies off");
            cfg.MistShadows = false;
            cfg.LightMist = false;
            cfg.Rainbows = false;
            cfg.RegionalWeather = true;
            var next = WutheringWindsConfig.Parse(cfg.Serialize(WutheringWinds.Version));
            Assert(!next.MistShadows && !next.LightMist && !next.Rainbows && next.RegionalWeather, "independent opt-outs persist");
        });
        Run("WeatherAlerts", TestWeatherAlerts);
        Run("ViewExtinction", TestViewExtinction);
        Run("StormTower", TestStormTower);
        Run("StormLayers", TestStormLayers);
        Run("TowerSpacing", TestTowerSpacing);
        Run("WeatherPresets", TestWeatherPresets);
        Run("SeaWeatherContract", TestSeaWeather);
        Run("WindProfiles", TestWindProfiles);
        Run("IntegratedWeatherTravel", TestIntegratedWeatherTravel);
        Run("LocalShowers", TestLocalShowers);
        Run("CellApproach", TestCellApproach);
        Run("MovingDeckUV", TestMovingDeckUV);
        Run("AiStrikeRateProtectionAndScaling", TestAiStrikeRateProtectionAndScaling);
        Run("ModWindowFollowsInsert", TestModWindowFollowButton);
        Run("StereoEyeBasisMath", TestStereoEyeBasisMath);
        Run("VrModUiFullMenuAndPresets", TestVrModUiFullMenuAndPresets);

        Debug.Log(string.Format("[WutheringWindsTests] finished: passed={0}, failed={1}", passed, failed));
        if (failed > 0)
        {
            foreach (string f in failures) Debug.LogError("[WutheringWindsTests] FAIL: " + f);
            EditorApplication.Exit(1);
        }
    }

    static void TestOptionalMistProvider()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var weather = new WeatherRenderer())
        {
            var type = typeof(WeatherRenderer);
            var lamps = type.GetField("lamps", flags).GetValue(weather);
            var active = type.GetProperty("MistLightingAvailable", flags);
            var shadows = type.GetProperty("MistShadowsAvailable", flags);
            var status = lamps.GetType().GetField("status", flags);
            var copy = lamps.GetType().GetField("copy", flags);
            Assert(!(bool)active.GetValue(weather), "No host in editor");
            int bits = 1;
            status.SetValue(lamps, (Func<int>)(() => bits));
            Assert(!(bool)active.GetValue(weather), "Inactive pack disables mist lights");
            bits = 5;
            Assert((bool)active.GetValue(weather) && !(bool)shadows.GetValue(weather),
                "Older content hosts retain scattering without traced shadows");
            copy.SetValue(lamps, (Func<Light[], int>)(_ => 0));
            status.SetValue(lamps, (Func<int>)(() => { throw new InvalidOperationException(); }));
            Assert(!(bool)active.GetValue(weather) && copy.GetValue(lamps) == null &&
                status.GetValue(lamps) == null, "Lost host releases optional callbacks");
            Assert(!WutheringWinds.CaptureAtmosphereV1(null, null, null) &&
                WutheringWinds.LensAtmosphereV1(null) == null, "Detached weather declines capture requests");
        }
    }

    // Optional batch-only render probe. No project scene or game save is modified.
    public static void RenderClouds()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Batch mode only");
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
        var camera = new GameObject("Cloud preview").AddComponent<Camera>();
        camera.enabled = false;
        camera.nearClipPlane = 100f;
        camera.farClipPlane = 36000f;
        camera.fieldOfView = 60f;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(0.37f, 0.59f, 0.78f);
        RenderSettings.ambientLight = Color.gray;
        var sun = new GameObject("Preview sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.transform.rotation = Quaternion.Euler(38f, 110f, 0f);
        var visuals = new StormVisuals();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        visuals.Initialize(null);
        Debug.Log("[CloudProbe] setup ms: " + watch.ElapsedMilliseconds);
        var target = new RenderTexture(960, 540, 24);
        camera.targetTexture = target;
        var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        System.IO.Directory.CreateDirectory("Build");
        foreach (int preset in new[] { WutheringWindsConfig.PresetTempest, WutheringWindsConfig.PresetShowers })
        {
            var c = WutheringWindsConfig.CreateDefault();
            c.ApplyPreset(preset);
            bool high = c.CloudDeckEnabled;
            camera.transform.position = Vector3.up * (high ? 13900f : 830f);
            camera.transform.rotation = Quaternion.Euler(high ? 20f : -9f, high ? 14f : 105f, 0f);
            var field = new StormCellField();
            field.SyncAndStep(camera.transform.position, Vector3.forward * 150f, Vector3.zero, 0f, c);
            visuals.UpdateClouds(field, Vector3.zero, camera, sun, high ? 1f : 0f, 0f, c);
            watch.Restart();
            for (int i = 0; i < 200; i++)
                visuals.UpdateClouds(field, Vector3.zero, camera, sun, high ? 1f : 0f, 0f, c);
            Debug.Log("[CloudProbe] " + preset + " mean CPU ms: " + watch.Elapsed.TotalMilliseconds / 200);
            camera.Render();
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            image.Apply();
            RenderTexture.active = null;
            System.IO.File.WriteAllBytes("Build/" + WutheringWindsConfig.PresetNames[preset] + ".png", image.EncodeToPNG());
        }
        camera.targetTexture = null;
        target.Release();
    }

    internal sealed class CloudSettingsStub
    {
        public float Coverage = 0.72f, Opacity = 0.91f, Brightness = 0.63f;
    }

    internal sealed class AtmosphereStub
    {
        public float Brightness = 0.54f, Fogginess = 1f, RayleighMultiplier = 0.65f, MieMultiplier = 0.74f, Contrast = 1.7f;
    }

    internal sealed class ComponentsStub
    {
        public Renderer CloudRenderer { get; set; }
        public Renderer[] BillboardRenderers { get; set; }
    }

    internal sealed class SkyStub : ScriptableObject
    {
        public CloudSettingsStub Clouds = new CloudSettingsStub();
        public AtmosphereStub Atmosphere = new AtmosphereStub();
        public ComponentsStub Components { get; } = new ComponentsStub();
    }

    internal sealed class RestartStub
    {
        public CloudSettingsStub CloudSettings { get; } = new CloudSettingsStub { Opacity = 0 };
        public AtmosphereStub AtmosphereSettings { get; } = new AtmosphereStub { Fogginess = 0.92f };
        public float FogDensity { get; set; } = 4.2f;
        public float TimeOfDay { get; set; } = 17.3f;
    }

    internal sealed class EnvironmentStub
    {
        public static EnvironmentStub Instance { get; set; }
        public static RestartStub _settingsToRestore;
        public SkyStub SkyScript { get; set; }
        public bool DynamicWeatherEnabled { get; set; } = true;
        public float _fogDensityMultiplier = 20f;
        public float? _weatherTransitionTargetTime = 14f, _atmosphereTransitionTargetTime = 29f;
        public float _weatherTransitionCurrentTime = 8f;
        public float _timeTransitionTargetTime = 18f;
    }

    sealed class WindStub : ScriptableObject
    {
        public static WindStub Instance { get; set; }
        public Vector3 _lastSetWindVelocity = Vector3.right * 12f, _previousWindVelocity = Vector3.right * 15f;
        Vector3 wind = Vector3.right * 15f;
        public Vector3 WindVelocity
        {
            get => wind;
            set { wind = _lastSetWindVelocity = value; }
        }
    }

    internal static object WeatherBridge()
    {
        var type = typeof(WutheringWinds).Assembly.GetType("SpStormBridge", true);
        var bridge = Activator.CreateInstance(type);
        type.GetMethod("ResolveStockWeather", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(bridge, new object[] { typeof(WindStub), typeof(EnvironmentStub), typeof(SkyStub) });
        return bridge;
    }

    static void TestStockWeatherOverride()
    {
        var cfg = WutheringWindsConfig.Parse("preset = Tempest");
        Assert(cfg.ControlWeather, "existing configuration defaults to weather control");
        cfg.ControlWeather = false;
        cfg.ApplyPreset(WutheringWindsConfig.PresetMarine);
        Assert(!WutheringWindsConfig.Parse(cfg.Serialize("1.6")).ControlWeather, "opt-out survives preset and reload");
        object bridge = WeatherBridge();
        var env = EnvironmentStub.Instance = new EnvironmentStub();
        var sky = env.SkyScript = ScriptableObject.CreateInstance<SkyStub>();
        var apply = bridge.GetType().GetMethod("ApplySkyAndFog");
        var restore = bridge.GetType().GetMethod("RestoreSkyAndFog");
        void Step(float storm) => apply.Invoke(bridge, new object[] { storm > 0, storm, 0f, 0f, 95f, 100f, 0f, 0f, true });
        try
        {
            Step(0f);
            Assert(sky.Clouds.Opacity == 0 && sky.Atmosphere.Fogginess == 0 && env._fogDensityMultiplier == 1f, "clear preset overrides heavy fog");
            Assert(!env.DynamicWeatherEnabled && !env._weatherTransitionTargetTime.HasValue &&
                !env._atmosphereTransitionTargetTime.HasValue && env._timeTransitionTargetTime == 18f, "only weather transitions held");
            env._weatherTransitionTargetTime = 20f;
            env._weatherTransitionCurrentTime = 0f;
            sky.Clouds.Opacity = 1f;
            sky.Atmosphere.Contrast = 3f;
            Step(1f);
            Assert(!env._weatherTransitionTargetTime.HasValue && sky.Clouds.Opacity == 0f &&
                sky.Atmosphere.Contrast == 1.7f && sky.Atmosphere.Fogginess > 0.8f && env._fogDensityMultiplier < 5f, "weather reasserted");
            var restart = EnvironmentStub._settingsToRestore = new RestartStub();
            restore.Invoke(bridge, null);
            restore.Invoke(bridge, null);
            Assert(restart.CloudSettings.Opacity == 0.91f && restart.FogDensity == 20f &&
                restart.AtmosphereSettings.Fogginess == 1f && restart.TimeOfDay == 17.3f, "restart keeps clock and stock weather");
            EnvironmentStub._settingsToRestore = null;
            Assert(env.DynamicWeatherEnabled && env._fogDensityMultiplier == 20f && sky.Clouds.Opacity == 0.91f &&
                sky.Clouds.Coverage == 0.72f && sky.Atmosphere.Brightness == 0.54f && sky.Atmosphere.Fogginess == 1f, "snapshot restored");
            Assert(env._weatherTransitionTargetTime == 14f && env._weatherTransitionCurrentTime == 8f &&
                env._atmosphereTransitionTargetTime == 29f, "blends resume at original progress");
            Step(1f);
            env.SkyScript = null;
            env._fogDensityMultiplier = 2f;
            restore.Invoke(bridge, null);
            Assert(env._fogDensityMultiplier == 2f, "old snapshot cannot enter new level");
        }
        finally { EnvironmentStub.Instance = null; EnvironmentStub._settingsToRestore = null; UnityEngine.Object.DestroyImmediate(sky); }
    }

    static void TestStockWindOverride()
    {
        var manager = WindStub.Instance = ScriptableObject.CreateInstance<WindStub>();
        object bridge = WeatherBridge();
        var get = bridge.GetType().GetMethod("StockWindContribution");
        Vector3 Read(bool control) => (Vector3)get.Invoke(bridge, new object[] { control });
        try
        {
            Assert(Read(false).x == 15f, "mixed wind mode");
            Assert(Read(true) == Vector3.zero && manager.WindVelocity == Vector3.zero &&
                manager._previousWindVelocity == Vector3.zero, "no duplicate stock wind");
            manager.WindVelocity = Vector3.left * 8f;
            Assert(Read(true) == Vector3.zero && manager.WindVelocity == Vector3.zero, "stock wind change blocked");
            Assert(Read(false).x == 12f && manager._lastSetWindVelocity.x == 12f, "restore steady wind, not a transient gust");
        }
        finally { WindStub.Instance = null; UnityEngine.Object.DestroyImmediate(manager); }
    }

    static class RadarStub
    {
        public static int Calls;
        public static int Phase;
        public static bool IsLightningAlertHandled => Phase != 0;
        public static void SetLightningAlert(int phase) { Phase = phase; }
        public static bool IsExternalHudGlitchActive { get { return true; } }
        public static void SetExternalWeatherRadar(Vector4[] cells, float[] flashes, Vector2 wind, float severity, float ttl)
        {
            Calls = 1;
        }
        public static void SetExternalWeatherApproach(Vector2 point, float time, float strength)
        {
            if (Calls == 1 && time == 7f && point == Vector2.up) Calls++;
        }
        public static void ClearExternalWeatherRadar() { Calls = 0; }
    }

    static void TestOptionalHudBridge()
    {
        var type = typeof(WutheringWinds).Assembly.GetType("SpStormBridge", true);
        var bridge = Activator.CreateInstance(type);
        var bind = type.GetMethod("BindFlightHud",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var send = type.GetMethod("SetFlightHudWeatherRadar");
        var scan = new object[] { null, null, Vector2.zero, 1f, 1f, Vector2.up, 7f, 1f };
        bind.Invoke(bridge, new object[] { typeof(RadarStub) });
        Assert(!(bool)type.GetProperty("FlightHudLinked").GetValue(bridge)
            && (bool)type.GetProperty("FlightHudWeatherLinked").GetValue(bridge), "independent capabilities");
        Assert((bool)type.GetMethod("IsFlightHudHandlingGlitch").Invoke(bridge, null), "property getter delegate");
        send.Invoke(bridge, scan);
        type.GetMethod("SetLightningAlert").Invoke(bridge, new object[] { 2 });
        Assert(RadarStub.Phase == 2 && (bool)type.GetMethod("IsLightningAlertHandled").Invoke(bridge, null), "native alerts");
        Assert(RadarStub.Calls == 2, "scan before approach");
        type.GetMethod("ClearFlightHudWeatherRadar").Invoke(bridge, null);
        Assert(RadarStub.Calls == 0, "clear bound");
        bind.Invoke(bridge, new object[] { typeof(string) });
        Assert(!(bool)type.GetMethod("IsLightningAlertHandled").Invoke(bridge, null), "legacy fallback");
        send.Invoke(bridge, scan);
        Assert(!(bool)type.GetProperty("FlightHudWeatherLinked").GetValue(bridge)
            && RadarStub.Calls == 0, "no stale provider");
    }

    static void TestWeatherAlerts()
    {
        var c = WutheringWindsConfig.CreateDefault();
        c.StrikeHudGlitch = false;
        Assert(StormFieldSolver.AlertPhase(c, true, 0, 0) == 1, "pre without CRT");
        c.ShowChargeWarning = false;
        Assert(StormFieldSolver.AlertPhase(c, true, 0, 0) == 0, "no pre");
        Assert(StormFieldSolver.AlertPhase(c, false, 4, 5) == 2, "post without CRT");
        Assert(StormFieldSolver.AlertPhase(c, false, 2, 5) == 0, "post timeout");
        c.ShowStrikeWarning = false;
        Assert(StormFieldSolver.AlertPhase(c, false, 4, 5) == 0, "no post");
        AssertNear(StormFieldSolver.ComputeAmbientBoltInterval(c, 0f), 5.85f, 0.001f, "ambient minimum at 100%");
        AssertNear(StormFieldSolver.ComputeAmbientBoltInterval(c, 1f), 22.75f, 0.001f, "ambient maximum at 100%");
    }

    static void TestStormTower()
    {
        var cfg = WutheringWindsConfig.Parse("preset = Tempest\ncloud_cells = 18\ncloud_radius_m = 1100");
        Assert(cfg.StormTower && cfg.CloudCellCount == 22 && cfg.CloudRadiusM == 1450, "legacy stock upgrades");
        cfg.CloudCellCount = 24;
        var field = new StormCellField();
        Vector3 wind = Vector3.right * 25;
        field.SyncAndStep(Vector3.zero, Vector3.forward * 80f, wind, 0, cfg);
        Assert(field.Cells.Length == 42 && field.TowerIndex == 24 && field.ActiveTowers == 3, "bounded capacity");
        Vector3 center = field.TowerCenter;
        Vector3 offset = field.Cells[26].AbsCenter - center;
        field.SyncAndStep(center, Vector3.forward * 80f, wind, 1, cfg);
        AssertNear(field.TowerCenter.x - center.x, 5.5f, 0.01f, "advection");
        Assert((field.Cells[26].AbsCenter - field.TowerCenter - offset).magnitude < 0.1f, "coherent cells");
        field.EvaluatePoint(field.TowerCenter, out _, out float draft, out _, out _, out _);
        Assert(draft > 0 && draft <= 13.01f, "no stacked tower draft");
        field.SyncAndStep(new Vector3(0,0,50000), Vector3.forward * 80f, wind, 0.02f, cfg);
        Assert(field.TowerCenter.z > 57000f && field.Visibility(field.Cells[24]) == 0f, "coherent recycle");
        cfg.ApplyPreset(WutheringWindsConfig.PresetYinshi);
        field.SyncAndStep(Vector3.zero, Vector3.zero, wind, 0.1f, cfg);
        Assert(field.TowerIndex == -1 && field.Cells.Length == 14, "preset releases tower");
    }

    static void TestStormLayers()
    {
        foreach (string preset in new[] { "Yinshi", "Tempest" })
        {
            bool tempest = preset == "Tempest";
            var c = WutheringWindsConfig.Parse("preset = " + preset + "\ncloud_top_alt_m = " + (tempest ? "3000" : "2400"));
            Assert(c.CloudTopAltM == (tempest ? 10000f : 8200f) && c.DistantClouds, "default layer migration");
            var field = new StormCellField();
            field.SyncAndStep(Vector3.zero, Vector3.forward * 100f, Vector3.zero, 0, c);
            bool low = false, high = false, elevated = false;
            foreach (var cell in field.Cells)
            {
                if (cell.Tower) continue;
                high |= cell.TopAlt >= c.CloudDeckBaseAltM;
                low |= cell.TopAlt < 4300f;
                elevated |= cell.BaseAlt > 3000f;
                Assert(cell.TopAlt <= c.CloudTopAltM + 0.01f, "height bound");
            }
            Assert(low && high && elevated, "mixed ordinary cells");
            Assert(StormFieldSolver.CellVeil(field.Cells[0].AbsCenter, field, c) == 1f, "core masks backdrop");
            Assert(StormFieldSolver.CellVeil(new Vector3(90000, 9200, 0), field, c) == 0f, "deck cannot mask itself");
            c.CloudTopAltM = tempest ? 3000f : 2400f;
            c.TowerCount = 2;
            c.DistantClouds = false;
            var saved = WutheringWindsConfig.Parse(c.Serialize(WutheringWinds.Version));
            Assert(saved.CloudTopAltM == c.CloudTopAltM && saved.TowerCount == 2 && !saved.DistantClouds, "explicit values survive reload");
        }
    }

    static void TestTowerSpacing()
    {
        var c = WutheringWindsConfig.CreateDefault();
        c.ApplyPreset(WutheringWindsConfig.PresetTempest);
        var field = new StormCellField();
        for (int n = 0; n < 100; n++)
        {
            var pos = new Vector3(0, 0, n * 1300f);
            field.SyncAndStep(pos, Vector3.forward * 230f, Vector3.left * 15f, 5f, c);
            for (int g = 0; g < 3; g++)
            {
                int first = field.TowerIndex + g * StormCellField.TowerCells;
                var anchor = field.Cells[first];
                for (int j = 0; j < StormCellField.TowerCells; j++)
                    Assert(field.Cells[first + j].Group == g && field.Visibility(field.Cells[first + j]) == field.Visibility(anchor), "group fade");
                for (int j = 0; j < g; j++)
                    Assert(Vector3.Distance(anchor.AbsCenter, field.Cells[field.TowerIndex + j * StormCellField.TowerCells].AbsCenter) > 9000f, "distinct storm centres");
            }
        }
        c.TowerCount = 1;
        field.SyncAndStep(Vector3.zero, Vector3.zero, Vector3.zero, 0, c);
        Assert(field.ActiveTowers == 1 && field.Cells.Length == 28, "one tower mode");
    }

    static void TestViewExtinction()
    {
        var c = WutheringWindsConfig.CreateDefault();
        var field = new StormCellField();
        field.SyncAndStep(Vector3.up * 1200f, Vector3.forward * 100f, Vector3.zero, 0f, c);
        var center = field.Cells[0].AbsCenter;
        float shade = StormFieldSolver.ViewExtinction(center, field, c, out float density);
        Assert(shade > 0.7f && density > 0.7f, "dark core");
        Assert(StormFieldSolver.ViewExtinction(Vector3.up * 16000, field, c, out _) == 0f, "clear sky");
        c.SkyStormOverride = false;
        Assert(StormFieldSolver.ViewExtinction(center, field, c, out float bright) == 0f && bright == density, "bright clouds keep mist");
        c.SkyStormOverride = true;
        c.DarkCloudInteriors = false;
        Assert(StormFieldSolver.ViewExtinction(center, field, c, out _) == 0f, "classic whiteout option");
    }

    static void TestGpuSettings()
    {
        var old = WutheringWindsConfig.Parse("preset = Tempest\ncanopy_rain = false");
        Assert(old.CloudQuality == 1 && old.RefractDrops && !old.CanopyRain, "legacy canopy switch retained");
        old.CloudQuality = 2;
        old.RefractDrops = false;
        old.ApplyPreset(WutheringWindsConfig.PresetShowers);
        var saved = WutheringWindsConfig.Parse(old.Serialize(WutheringWinds.Version));
        Assert(saved.CloudQuality == 2 && !saved.RefractDrops && saved.CanopyRain, "graphics preferences survive preset and reload");
        Assert(WutheringWindsConfig.Parse("cloud_quality = -2").CloudQuality == 0, "classic lower bound");
        var ultra = WutheringWindsConfig.Parse("cloud_quality = 99\ncloud_shadows = 150\nsun_shafts = -1");
        Assert(ultra.CloudQuality == 3 && ultra.CloudShadowStrength == 100f && ultra.SunShaftStrength == 0f, "Ultra bounds");
        Assert(ultra.AsyncClouds, "legacy settings accept asynchronous projection when supported");
        ultra.AsyncClouds=false;
        Assert(ultra.MultiScatter && ultra.Aerial==100,"legacy Ultra enables optical effects");
        ultra.MultiScatter=false;
        ultra.Aerial=65;
        ultra.CloudShadowStrength = 35f;
        ultra.SunShaftStrength = 75f;
        ultra.ApplyPreset(WutheringWindsConfig.PresetTempest);
        saved = WutheringWindsConfig.Parse(ultra.Serialize(WutheringWinds.Version));
        Assert(!saved.AsyncClouds, "async opt-out survives preset and reload");
        Assert(!saved.MultiScatter && saved.Aerial==65 && WutheringWindsConfig.Parse("aerial_perspective=400").Aerial==150,
            "cloud scattering and atmosphere save independently and clamp");
        Assert(saved.CloudQuality == 3 && saved.CloudShadowStrength == 35f && saved.SunShaftStrength == 75f,
            "Ultra lighting survives weather preset and reload");
        Assert(WeatherRenderer.UpscaledCloudSize(2560,1440,3840,2160) == new Vector2Int(1707,960), "relative 4K Quality");
        Assert(WeatherRenderer.UpscaledCloudSize(1920,1080,3840,2160) == new Vector2Int(1280,720), "relative 4K Performance");
        Assert(!WutheringWindsConfig.Parse("scale_clouds = false").ScaleClouds, "fixed cloud size opt-out");
        Assert(WeatherRenderer.CloudSize(3840,2160,3) == new Vector2Int(2560,1440), "4K Ultra");
        Assert(WeatherRenderer.CloudSize(3840,2160,2) == new Vector2Int(1280,720), "unchanged 4K High");
        Assert(WeatherRenderer.CloudSize(2227,1253,3) == new Vector2Int(2227,1253), "no oversampling at DLSS Balanced");
        Assert(WeatherRenderer.CloudSize(1080,1920,3) == new Vector2Int(1080,1920), "portrait Ultra");
        var fallback = new WeatherRenderer();
        fallback.Initialize(null);
        Assert(!fallback.Supported && !fallback.CloudsActive && !fallback.GlassActive, "no material falls back cleanly");
        fallback.Dispose();
    }

    static void TestWeatherPresets()
    {
        for (int i = 0; i < WutheringWindsConfig.PresetNames.Length; i++)
        {
            var c = WutheringWindsConfig.CreateDefault();
            c.ApplyPreset(i);
            var r = WutheringWindsConfig.Parse(c.Serialize("1.1"));
            Assert(r.Preset == i && c.LocalShowers == r.LocalShowers && c.CloudDeckEnabled == r.CloudDeckEnabled,
                "preset round trip " + i);
            Assert(c.SeaFog == r.SeaFog && !string.IsNullOrEmpty(WutheringWindsConfig.ShortPresetLabels[i])
                && !string.IsNullOrEmpty(WutheringWindsConfig.PresetDescriptions[i]), "dropdown and fog " + i);
            if (i >= 4 && i != WutheringWindsConfig.PresetDryStorm && i != WutheringWindsConfig.PresetSupercell) Assert(!r.LightningEnabled && !r.PlayerStrikeEnabled, "no electrical effects");
        }
        var s = WutheringWindsConfig.Parse("wind_speed_kts = 17\npreset = Showers\nintensity = NaN");
        Assert(s.LocalShowers && s.WindSpeedKts == 17f && s.Intensity == 85f, "partial preset overrides");
        s.ApplyPreset(WutheringWindsConfig.PresetTempest);
        Assert(!s.LocalShowers && s.PlayerStrikeEnabled, "no local rain leak");
    }

    static void TestStrikeConfig()
    {
        var c = WutheringWindsConfig.Parse("preset = Tempest");
        Assert(c.StrikeTargetGlitch && !c.StrikeGaugeGlitch && c.StrikeLockSeconds == 1.25f, "old cfg defaults");
        c.StrikeTargetGlitch = false;
        c.StrikeGaugeGlitch = true;
        c.StrikeLockSeconds = 0f;
        c.ApplyPreset(WutheringWindsConfig.PresetYinshi);
        c = WutheringWindsConfig.Parse(c.Serialize(WutheringWinds.Version));
        Assert(!c.StrikeTargetGlitch && c.StrikeGaugeGlitch && c.StrikeLockSeconds == 0f, "opt-outs persist");
        Assert(WutheringWindsConfig.Parse("strike_lock_seconds = 99").StrikeLockSeconds == 3f, "duration cap");
    }

    sealed class TrackStub
    {
        public bool IsLocked { get; set; } = true;
        public bool IsAcquiring { get; set; } = true;
        public float LockTime { get; set; } = 2f;
    }
    sealed class SystemStub
    {
        public TrackStub CurrentTarget { get; set; }
        public object SelectedWeaponSystem { get; set; }
    }
    sealed class AircraftStub { public SystemStub TargetingSystem { get; } = new SystemStub(); }
    sealed class MissileStub { public float _timeUntilCanLock = 0f; }
    sealed class ContinuousStub { public float _timeUntilCanLock = 0f; }

    static object StrikeBridge(string name, params Type[] types)
    {
        return Activator.CreateInstance(typeof(WutheringWinds).Assembly.GetType(name, true),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            null, types, null);
    }

    static void TestStrikeLock()
    {
        var ac = new AircraftStub();
        var sys = ac.TargetingSystem;
        var effect = StrikeBridge("StrikeLock", typeof(AircraftStub), typeof(MissileStub), typeof(ContinuousStub));
        void Hit() => effect.GetType().GetMethod("Interrupt").Invoke(effect, new object[] { ac });
        void Release() => effect.GetType().GetMethod("Release").Invoke(effect, null);
        var missile = new MissileStub();
        var continuous = new ContinuousStub();
        sys.SelectedWeaponSystem = missile;
        Hit();
        Assert(missile._timeUntilCanLock == 0f, "no target");
        var track = sys.CurrentTarget = new TrackStub();
        sys.SelectedWeaponSystem = new object();
        Hit();
        Assert(track.IsLocked && track.LockTime == 2f, "other weapons untouched");
        sys.SelectedWeaponSystem = missile;
        Hit();
        Assert(sys.CurrentTarget == track && !track.IsLocked && !track.IsAcquiring && track.LockTime == 0f
            && missile._timeUntilCanLock > 0f, "lock dropped without deselection");
        sys.SelectedWeaponSystem = continuous;
        track.IsLocked = true;
        Hit();
        Assert(!track.IsLocked && missile._timeUntilCanLock == 0f && continuous._timeUntilCanLock > 0f, "swap");
        continuous._timeUntilCanLock = 1.3f;
        Hit();
        Release();
        Assert(continuous._timeUntilCanLock == 1.3f, "native countermeasure cooldown wins");
        sys.SelectedWeaponSystem = missile;
        Hit();
        Release();
        Assert(!track.IsLocked && track.LockTime == 0f && missile._timeUntilCanLock == 0f, "natural reacquisition");
    }

    public class PanelStub : MonoBehaviour { public Action onChange; }
    public class BufferStub<T>
    {
        public int size = 4;
        public T[] buffer = new T[8];
    }
    public class GeometryStub
    {
        public BufferStub<Vector3> verts = new BufferStub<Vector3>();
        public BufferStub<Vector3> mRtpVerts = new BufferStub<Vector3>();
        public BufferStub<Color32> cols = new BufferStub<Color32>();
    }
    public class WidgetStub : MonoBehaviour
    {
        public PanelStub panel;
        public bool fillGeometry = true;
        public GeometryStub geometry = new GeometryStub();
        public bool dirty;
        public void MarkAsChanged() { dirty = true; }
        public void Fill()
        {
            if (!dirty) return;
            dirty = false;
            for (int i = 0; i < 4; i++)
            {
                geometry.verts.buffer[i] = geometry.mRtpVerts.buffer[i] = Vector3.right * i;
                geometry.cols.buffer[i] = new Color32(180, 255, 220, 255);
            }
        }
    }
    public class BoxStub : MonoBehaviour { public WidgetStub _sprite, _nameLabel, _distanceLabel; }
    public class TargetBaseStub : MonoBehaviour
    {
        public List<BoxStub> _targetBoxes = new List<BoxStub>();
        public object Aircraft { get; set; }
    }
    public class TargetControllerStub : TargetBaseStub { public WidgetStub _offscreenArrowSprite; }
    public class GuiStub : MonoBehaviour { public WidgetStub _speedLabel, _lockWarning; }

    static void TestStockHudGlitch()
    {
        var obj = new GameObject("Strike HUD fixture");
        try
        {
            var host = obj.AddComponent<PanelStub>();
            int otherCalls = 0;
            Action other = () => otherCalls++;
            host.onChange = other;
            var control = obj.AddComponent<TargetControllerStub>();
            var player = control.Aircraft = new object();
            var box = obj.AddComponent<BoxStub>();
            control._targetBoxes.Add(box);
            var gui = obj.AddComponent<GuiStub>();
            WidgetStub Widget()
            {
                var widget = obj.AddComponent<WidgetStub>();
                widget.panel = host;
                widget.dirty = true;
                widget.Fill();
                return widget;
            }
            var icon = box._sprite = Widget();
            box._nameLabel = Widget();
            box._distanceLabel = Widget();
            control._offscreenArrowSprite = Widget();
            gui._speedLabel = Widget();
            gui._lockWarning = Widget();
            var effect = StrikeBridge("StockHudGlitch", typeof(TargetControllerStub), typeof(BoxStub),
                null, typeof(GuiStub), typeof(WidgetStub));
            void Frame(object ac, bool markers, bool gauges)
            {
                effect.GetType().GetMethod("Prepare").Invoke(effect, new object[] { ac, markers, gauges, 191, 0.3f, 1f });
                foreach (var item in obj.GetComponents<WidgetStub>()) item.Fill();
                host.onChange();
            }
            Frame(player, true, false);
            Vector3 shift = icon.geometry.verts.buffer[0];
            Assert(shift.sqrMagnitude > 0 && icon.geometry.mRtpVerts.buffer[0] == shift
                && icon.geometry.cols.buffer[0].a < 255, "NGUI and F9 geometry");
            Assert(icon.geometry.verts.buffer[4] == Vector3.zero && obj.transform.position == Vector3.zero,
                "unused capacity and click transform untouched");
            Assert(box._nameLabel.dirty && box._distanceLabel.dirty && control._offscreenArrowSprite.dirty
                && !gui._speedLabel.dirty && !gui._lockWarning.dirty, "target graphics only");
            Frame(player, true, false);
            Assert(icon.geometry.verts.buffer[0] == shift, "no cumulative drift");
            Frame(new object(), true, false);
            Assert(icon.geometry.verts.buffer[0] == Vector3.zero && !icon.dirty, "different aircraft");
            Frame(player, false, true);
            Assert(gui._speedLabel.dirty && !gui._lockWarning.dirty && !icon.dirty, "instrument opt-in");
            effect.GetType().GetMethod("Reset").Invoke(effect, null);
            gui._speedLabel.Fill();
            Assert(host.onChange == other && otherCalls == 4 && gui._speedLabel.geometry.cols.buffer[0].a == 255,
                "clean geometry and original panel callback restored");
        }
        finally { UnityEngine.Object.DestroyImmediate(obj); }
    }

    static void TestWindProfiles()
    {
        var c = WutheringWindsConfig.CreateDefault();
        c.ApplyPreset(WutheringWindsConfig.PresetJetStream);
        float Speed(float y) => StormFieldSolver.Evaluate(Vector3.up * y, Vector3.zero, 0f, c, null).BaseWind.magnitude;
        Assert(Speed(8500) > Speed(4500) * 5 && Speed(12000) < Speed(8500) / 5, "bounded jet");
        c.ApplyPreset(WutheringWindsConfig.PresetGale);
        Assert(StormFieldSolver.FreeWind(7f, c).magnitude > StormFieldSolver.FreeWind(0f, c).magnitude * 1.4f, "gust");
        c.ApplyPreset(WutheringWindsConfig.PresetDryStorm);
        Assert(c.LightningEnabled && !c.PlayerStrikeEnabled && !c.RainEnabled, "dry lightning");
        c.ApplyPreset(WutheringWindsConfig.PresetSupercell);
        Assert(c.StormTower && c.TowerCount == 1 && c.LocalShowers, "isolated storm");
        c.ApplyPreset(WutheringWindsConfig.PresetSeaFog);
        Assert(c.SeaFog > 0f && !c.StormTower, "sea mist");
        c.ApplyPreset(WutheringWindsConfig.PresetTempest);
        Assert(c.SeaFog == 0 && c.TowerCount == 3 && c.CloudTopAltM == 10000f, "Tempest restored");
    }

    static void TestSeaWeather()
    {
        Assert(!WutheringWinds.TrySampleSeaWeather(Vector3.zero, out var wind, out var intensity, out var rain,
            out var flash, out var shade, out var time) && wind == Vector2.zero
            && intensity + rain + flash + shade + time == 0, "unavailable provider");
        var c = WutheringWindsConfig.CreateDefault();
        var field = new StormCellField();
        c.ApplyPreset(WutheringWindsConfig.PresetShowers);
        c.ControlWeather = true;
        field.SyncAndStep(Vector3.zero, Vector3.zero, Vector3.zero, 0f, c);
        var p = field.Cells[0].AbsCenter;
        p.y = 0;
        void Sample(Vector3 pos) => StormFieldSolver.SampleSurface(pos, Vector3.right, 5f, c, field,
            out wind, out intensity, out rain, out shade);
        Sample(p);
        AssertNear(rain, 0.85f * 1.25f, 0.001f, "local surface rain");
        AssertNear(wind.magnitude, StormFieldSolver.FreeWind(5f,c).magnitude * 0.9f, 0.001f, "marine wind");
        Assert(shade > 0, "cloud shadow");
        Sample(p + Vector3.right * 40000);
        Assert(shade == 0 && rain == 0, "outside shower");
        c.ApplyPreset(WutheringWindsConfig.PresetClear);
        Sample(p);
        Assert(wind == Vector2.zero && shade == 0 && rain == 0, "clear sea");
        c.ControlWeather = false;
        Sample(p);
        Assert(wind == Vector2.right, "mixed wind once");
        c.ApplyPreset(WutheringWindsConfig.PresetTempest);
        c.Intensity = c.RainIntensity = 200;
        Sample(p);
        Assert(intensity == 2 && rain == 2 && shade == 1, "clamped storm");
    }

    static void TestIntegratedWeatherTravel()
    {
        var c = WutheringWindsConfig.CreateDefault();
        c.Clouds3DEnabled = false;
        var field = new StormCellField();
        field.SyncAndStep(Vector3.zero, Vector3.zero, Vector3.right * 10f, 1200f, c);
        Vector3 prev = field.DeckTravel;
        field.SyncAndStep(Vector3.zero, Vector3.zero, Vector3.forward * 15f, 0.02f, c);
        AssertNear(prev.x, 10200f, 0.01f, "deck moves with cells disabled");
        AssertNear((field.DeckTravel - prev).magnitude, 0.255f, 0.001f, "turn without position jump");
        field.SyncAndStep(Vector3.zero, Vector3.zero, Vector3.forward * 15f, 0f, c);
        AssertNear(field.DeckTravel.z, 0.255f, 0.001f, "pause");
        Vector3 p = new Vector3(20f, c.CloudDeckBaseAltM, 0f);
        float immersion, above;
        StormFieldSolver.EvaluateCloudDeck(p, c, out immersion, out above);
        var sample = StormFieldSolver.Evaluate(p + field.DeckTravel, Vector3.zero, 1200f, c, field);
        AssertNear(sample.DeckImmersion, immersion, 0.0001f, "physics tracks moving deck");
        c.CloudDeckDensity = 0f;
        StormFieldSolver.EvaluateCloudDeck(p, c, out immersion, out above);
        Assert(immersion == 0f && above == 0f, "no invisible deck");
        field.Reset();
        Assert(field.DeckTravel == Vector3.zero, "reset");
    }

    static void TestLocalShowers()
    {
        var c = WutheringWindsConfig.CreateDefault();
        c.ApplyPreset(WutheringWindsConfig.PresetShowers);
        var field = new StormCellField();
        field.SyncAndStep(Vector3.zero, Vector3.zero, Vector3.zero, 0f, c);
        var p = field.Cells[0].AbsCenter;
        p.y = 10f;
        AssertNear(field.ShowerCoverage(p), 1f, 0.001f, "rain shaft below cloud");
        Assert(field.ShowerCoverage(p + Vector3.up * 6000f) == 0f, "dry above");
        Assert(field.ShowerCoverage(p + Vector3.right * 30000f) == 0f, "dry between systems");
    }

    static void TestCellApproach()
    {
        var cell = new StormCell { Radius = 1000f, BaseAlt = 500f, TopAlt = 1500f, AbsCenter = Vector3.up * 1000f };
        Vector3 p = cell.AbsCenter - Vector3.right * 3000f;
        AssertNear(StormFieldSolver.CellEntryTime(cell, p, Vector3.right * 100f), 20f, 0.001f, "closing");
        AssertNear(StormFieldSolver.CellEntryTime(cell, p, Vector3.right * 80f), 25f, 0.001f, "tail drift");
        Assert(StormFieldSolver.CellEntryTime(cell, p, Vector3.left * 100f) < 0f, "receding");
        Assert(StormFieldSolver.CellEntryTime(cell, p, Vector3.right * 50f) < 0f, "past horizon");
        Assert(StormFieldSolver.CellEntryTime(cell, p, new Vector3(100f, 40f, 0f)) < 0f, "climb clears cloud");
        Assert(StormFieldSolver.CellEntryTime(cell, p + Vector3.up * 600f, Vector3.right * 200f) < 0f, "above cloud");
        Assert(StormFieldSolver.CellEntryTime(cell, cell.AbsCenter, Vector3.zero) == 0f, "inside");
    }

    static void TestMovingDeckUV()
    {
        Vector2 point = new Vector2(-55432f, 202345f);
        Vector2 anchor = point + new Vector2(267f, -800f);
        Vector2 a = StormVisuals.SeaUv(Vector2.zero, 20000f, point);
        Vector2 b = StormVisuals.SeaUv((point - anchor) / 140000f, 140000f, anchor);
        AssertNear(StormVisuals.CloudSeaShade(a.x, a.y), StormVisuals.CloudSeaShade(b.x, b.y), 0.001f, "recenter");
        for (int i = 0; i < 64; i++)
        {
            float t = i / 64f;
            float shade = StormVisuals.CloudSeaShade(t, 1f);
            Assert(shade >= 0.5f && shade <= 1f, "shade bounds");
            AssertNear(shade, StormVisuals.CloudSeaShade(t - 1f, 0f), 0.0001f, "wrap");
        }
    }

    static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Debug.Log("[WutheringWindsTests] PASS: " + name);
        }
        catch (Exception e)
        {
            failed++;
            failures.Add(name + ": " + e.Message);
            Debug.LogError("[WutheringWindsTests] FAIL: " + name + " -> " + e);
        }
    }

    static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    static void AssertNear(float actual, float expected, float eps, string msg)
    {
        if (float.IsNaN(actual) || float.IsInfinity(actual) || Mathf.Abs(actual - expected) > eps)
            throw new Exception(string.Format("{0}: expected {1}, got {2} (eps {3})", msg, expected, actual, eps));
    }

    static bool IsFinite(Vector3 v)
    {
        return !float.IsNaN(v.x) && !float.IsInfinity(v.x)
            && !float.IsNaN(v.y) && !float.IsInfinity(v.y)
            && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
    }

    static void TestDefaultConfigMatchesYinshiHardcoreSpec()
    {
        var c = WutheringWindsConfig.CreateDefault();
        Assert(c.Enabled, "default enabled");
        Assert(c.Preset == WutheringWindsConfig.PresetYinshi, "default preset should be Yinshi");
        Assert(c.Clouds3DEnabled, "3D clouds should be enabled by default");
        Assert(c.CloudDeckEnabled, "high-altitude cloud deck should be enabled by default");
        AssertNear(c.CloudDeckBaseAltM, 8200f, 0.01f, "default cloud deck base 8.2 km");
        AssertNear(c.CloudDeckTopAltM, 10000f, 0.01f, "default cloud deck top 10.0 km");
        Assert(c.RainEnabled && c.CanopyRain, "rain and canopy rain enabled");
        Assert(c.LightningEnabled && c.PlayerStrikeEnabled, "lightning and direct strikes enabled");
        Assert(c.StrikeHudGlitch && c.StrikeControlUpset, "HUD glitch and control upset enabled");
        Assert(c.StrikeEngineSurge, "hardcore default: engine surge ON");
        Assert(!c.StrikePartDamage, "part damage is opt-in (OFF by default)");
        AssertNear(c.StrikeDamagePct, 32f, 0.01f, "default part damage pct");
        Assert(c.StrikeFtEmp, "hardcore default: Funky Trees readonly EMP ON");
        AssertNear(c.StrikeEmpMinSec, 3f, 0.01f, "default EMP min 3s");
        AssertNear(c.StrikeEmpMaxSec, 6f, 0.01f, "default EMP max 6s");
        AssertNear(c.StrikeFtNoise, 45f, 0.01f, "default toned-down FT noise 45%");
        Assert(c.KeyButton == KeyCode.Insert, "shared Insert button hotkey");

        // Field initializers must already describe the Yinshi default.
        Assert(new WutheringWindsConfig().Serialize("t") == c.Serialize("t"), "field initializers match CreateDefault()");

        // Presets never flip the opt-in part damage switch either way.
        var p = WutheringWindsConfig.CreateDefault();
        p.StrikePartDamage = true;
        for (int i = 0; i < WutheringWindsConfig.PresetNames.Length; i++)
        {
            p.ApplyPreset(i);
            Assert(p.StrikePartDamage, "preset keeps part damage ON: " + WutheringWindsConfig.PresetNames[i]);
        }
        p.StrikePartDamage = false;
        for (int i = 0; i < WutheringWindsConfig.PresetNames.Length; i++)
        {
            p.ApplyPreset(i);
            Assert(!p.StrikePartDamage, "preset keeps part damage OFF: " + WutheringWindsConfig.PresetNames[i]);
        }
    }

    static void TestConfigSerializeParseRoundTrip()
    {
        var orig = WutheringWindsConfig.CreateDefault();
        orig.Enabled = false;
        orig.Preset = WutheringWindsConfig.PresetTempest;
        orig.Intensity = 145f;
        orig.AffectAi = false;
        orig.WindSpeedKts = 52f;
        orig.WindHeadingDeg = 135f;
        orig.AutoShiftWind = false;
        orig.TurbulenceStrength = 165f;
        orig.VerticalDrafts = 120f;
        orig.BuffetTorque = 95f;
        orig.CloudTurbulenceMult = 3.2f;
        orig.Clouds3DEnabled = false;
        orig.CloudCellCount = 19;
        orig.CloudBaseAltM = 750f;
        orig.CloudTopAltM = 3600f;
        orig.CloudRadiusM = 1350f;
        orig.CloudDeckEnabled = false;
        orig.CloudDeckBaseAltM = 9600f;
        orig.CloudDeckTopAltM = 12400f;
        orig.CloudDeckDensity = 130f;
        orig.CloudWhiteout = 72f;
        orig.SkyStormOverride = false;
        orig.StormFogBoost = 180f;
        orig.RainEnabled = false;
        orig.RainIntensity = 140f;
        orig.CanopyRain = false;
        orig.LightningEnabled = false;
        orig.AmbientStrikeRate = 220f;
        orig.PlayerStrikeEnabled = false;
        orig.PlayerStrikeRisk = 190f;
        orig.StrikeWarningSec = 2.4f;
        orig.StrikeJoltStrength = 155f;
        orig.StrikeHudGlitch = false;
        orig.ShowChargeWarning = orig.ShowStrikeWarning = orig.DarkCloudInteriors = false;
        orig.StrikeLabelDropout = true;
        orig.StrikeControlUpset = false;
        orig.StrikeEngineSurge = false;
        orig.StrikePartDamage = true; // non-default value
        orig.StrikeDamagePct = 42f;
        orig.StrikeFtEmp = false;
        orig.StrikeEmpMinSec = 4.5f;
        orig.StrikeEmpMaxSec = 8.5f;
        orig.StrikeFtNoise = 145f;
        orig.StrikeCooldownSec = 27f;
        orig.AudioEnabled = false;
        orig.MasterVolume = 60f;
        orig.ThunderVolume = 85f;
        orig.RainWindVolume = 40f;
        orig.CameraShake = 125f;
        orig.ShowButton = false;
        orig.ButtonPos = new Vector2(0.12f, 0.64f);
        orig.UiScale = 1.5f;
        orig.KeyButton = KeyCode.F10;
        orig.KeyMenu = KeyCode.F8;
        orig.KeyToggle = KeyCode.F7;
        orig.KeyStrikeNow = KeyCode.F6;

        string text = orig.Serialize("1.0");
        var parsed = WutheringWindsConfig.Parse(text);

        Assert(parsed.Enabled == orig.Enabled, "Enabled");
        Assert(parsed.Preset == orig.Preset, "Preset");
        AssertNear(parsed.Intensity, orig.Intensity, 0.01f, "Intensity");
        Assert(parsed.AffectAi == orig.AffectAi, "AffectAi");
        AssertNear(parsed.WindSpeedKts, orig.WindSpeedKts, 0.01f, "WindSpeedKts");
        AssertNear(parsed.WindHeadingDeg, orig.WindHeadingDeg, 0.01f, "WindHeadingDeg");
        Assert(parsed.AutoShiftWind == orig.AutoShiftWind, "AutoShiftWind");
        AssertNear(parsed.TurbulenceStrength, orig.TurbulenceStrength, 0.01f, "TurbulenceStrength");
        AssertNear(parsed.VerticalDrafts, orig.VerticalDrafts, 0.01f, "VerticalDrafts");
        AssertNear(parsed.BuffetTorque, orig.BuffetTorque, 0.01f, "BuffetTorque");
        AssertNear(parsed.CloudTurbulenceMult, orig.CloudTurbulenceMult, 0.01f, "CloudTurbulenceMult");
        Assert(parsed.Clouds3DEnabled == orig.Clouds3DEnabled, "Clouds3DEnabled");
        Assert(parsed.CloudCellCount == orig.CloudCellCount, "CloudCellCount");
        AssertNear(parsed.CloudBaseAltM, orig.CloudBaseAltM, 0.01f, "CloudBaseAltM");
        AssertNear(parsed.CloudTopAltM, orig.CloudTopAltM, 0.01f, "CloudTopAltM");
        AssertNear(parsed.CloudRadiusM, orig.CloudRadiusM, 0.01f, "CloudRadiusM");
        Assert(parsed.CloudDeckEnabled == orig.CloudDeckEnabled, "CloudDeckEnabled");
        AssertNear(parsed.CloudDeckBaseAltM, orig.CloudDeckBaseAltM, 0.01f, "CloudDeckBaseAltM");
        AssertNear(parsed.CloudDeckTopAltM, orig.CloudDeckTopAltM, 0.01f, "CloudDeckTopAltM");
        AssertNear(parsed.CloudDeckDensity, orig.CloudDeckDensity, 0.01f, "CloudDeckDensity");
        AssertNear(parsed.CloudWhiteout, orig.CloudWhiteout, 0.01f, "CloudWhiteout");
        Assert(parsed.SkyStormOverride == orig.SkyStormOverride, "SkyStormOverride");
        AssertNear(parsed.StormFogBoost, orig.StormFogBoost, 0.01f, "StormFogBoost");
        Assert(parsed.RainEnabled == orig.RainEnabled, "RainEnabled");
        AssertNear(parsed.RainIntensity, orig.RainIntensity, 0.01f, "RainIntensity");
        Assert(parsed.CanopyRain == orig.CanopyRain, "CanopyRain");
        Assert(parsed.LightningEnabled == orig.LightningEnabled, "LightningEnabled");
        AssertNear(parsed.AmbientStrikeRate, orig.AmbientStrikeRate, 0.01f, "AmbientStrikeRate");
        Assert(parsed.PlayerStrikeEnabled == orig.PlayerStrikeEnabled, "PlayerStrikeEnabled");
        AssertNear(parsed.PlayerStrikeRisk, orig.PlayerStrikeRisk, 0.01f, "PlayerStrikeRisk");
        AssertNear(parsed.StrikeWarningSec, orig.StrikeWarningSec, 0.01f, "StrikeWarningSec");
        AssertNear(parsed.StrikeJoltStrength, orig.StrikeJoltStrength, 0.01f, "StrikeJoltStrength");
        Assert(!parsed.ShowChargeWarning && !parsed.ShowStrikeWarning && !parsed.DarkCloudInteriors && parsed.StrikeLabelDropout, "lightning and visibility flags");
        Assert(parsed.StrikeHudGlitch == orig.StrikeHudGlitch, "StrikeHudGlitch");
        Assert(parsed.StrikeControlUpset == orig.StrikeControlUpset, "StrikeControlUpset");
        Assert(parsed.StrikeEngineSurge == orig.StrikeEngineSurge, "StrikeEngineSurge");
        Assert(parsed.StrikePartDamage == orig.StrikePartDamage, "StrikePartDamage");
        AssertNear(parsed.StrikeDamagePct, orig.StrikeDamagePct, 0.01f, "StrikeDamagePct");
        Assert(parsed.StrikeFtEmp == orig.StrikeFtEmp, "StrikeFtEmp");
        AssertNear(parsed.StrikeEmpMinSec, orig.StrikeEmpMinSec, 0.01f, "StrikeEmpMinSec");
        AssertNear(parsed.StrikeEmpMaxSec, orig.StrikeEmpMaxSec, 0.01f, "StrikeEmpMaxSec");
        AssertNear(parsed.StrikeFtNoise, orig.StrikeFtNoise, 0.01f, "StrikeFtNoise");
        AssertNear(parsed.StrikeCooldownSec, orig.StrikeCooldownSec, 0.01f, "StrikeCooldownSec");
        Assert(parsed.AudioEnabled == orig.AudioEnabled, "AudioEnabled");
        AssertNear(parsed.MasterVolume, orig.MasterVolume, 0.01f, "MasterVolume");
        AssertNear(parsed.ThunderVolume, orig.ThunderVolume, 0.01f, "ThunderVolume");
        AssertNear(parsed.RainWindVolume, orig.RainWindVolume, 0.01f, "RainWindVolume");
        AssertNear(parsed.CameraShake, orig.CameraShake, 0.01f, "CameraShake");
        Assert(parsed.ShowButton == orig.ShowButton, "ShowButton");
        AssertNear(parsed.ButtonPos.x, orig.ButtonPos.x, 0.001f, "ButtonPos.x");
        AssertNear(parsed.ButtonPos.y, orig.ButtonPos.y, 0.001f, "ButtonPos.y");
        AssertNear(parsed.UiScale, orig.UiScale, 0.01f, "UiScale");
        Assert(parsed.KeyButton == orig.KeyButton, "KeyButton");
        Assert(parsed.KeyMenu == orig.KeyMenu, "KeyMenu");
        Assert(parsed.KeyToggle == orig.KeyToggle, "KeyToggle");
        Assert(parsed.KeyStrikeNow == orig.KeyStrikeNow, "KeyStrikeNow");
    }

    static void TestConfigPresetsAndClamping()
    {
        float prevWind = -1f;
        for (int p = WutheringWindsConfig.PresetCalm; p <= WutheringWindsConfig.PresetTempest; p++)
        {
            var c = new WutheringWindsConfig();
            c.ApplyPreset(p);
            Assert(c.WindSpeedKts > prevWind, "wind speed increases across presets");
            prevWind = c.WindSpeedKts;
        }

        var bad = new WutheringWindsConfig();
        bad.Intensity = 999f;
        bad.WindHeadingDeg = -45f;
        bad.CloudCellCount = 100;
        bad.CloudBaseAltM = 2000f;
        bad.CloudTopAltM = 1500f;
        bad.StrikeDamagePct = 500f;
        bad.Clamp();

        AssertNear(bad.Intensity, 200f, 0.01f, "clamped intensity");
        AssertNear(bad.WindHeadingDeg, 315f, 0.01f, "wrapped heading");
        Assert(bad.CloudCellCount == 24, "clamped cell count");
        Assert(bad.CloudTopAltM >= bad.CloudBaseAltM + 400f, "cloud top above base + 400m");
        var low = new WutheringWindsConfig { CloudBaseAltM = 150f, CloudTopAltM = 100f };
        low.Clamp();
        AssertNear(low.CloudTopAltM, 600f, 0.01f, "cloud top floor 600 m (matches menu)");
        AssertNear(bad.StrikeDamagePct, 80f, 0.01f, "clamped damage pct");
    }

    static void TestWindHeadingAviationConvention()
    {
        // 270 deg (West wind) blows toward East (+X)
        Vector3 west = StormFieldSolver.HeadingAndKnotsToWindVector(270f, 20f);
        AssertNear(west.x, 20f * StormFieldSolver.KnotsToMps, 0.02f, "west wind +X");
        AssertNear(west.z, 0f, 0.02f, "west wind Z");

        // 360 deg (North wind) blows toward South (-Z)
        Vector3 north = StormFieldSolver.HeadingAndKnotsToWindVector(360f, 30f);
        AssertNear(north.x, 0f, 0.02f, "north wind X");
        AssertNear(north.z, -30f * StormFieldSolver.KnotsToMps, 0.02f, "north wind -Z");

        // 180 deg (South wind) blows toward North (+Z)
        Vector3 south = StormFieldSolver.HeadingAndKnotsToWindVector(180f, 10f);
        AssertNear(south.z, 10f * StormFieldSolver.KnotsToMps, 0.02f, "south wind +Z");
    }

    static void TestAltitudeWindShearAndGroundSafety()
    {
        AssertNear(StormFieldSolver.AltitudeWindShearFactor(0f), 0.45f, 0.01f, "ground shear");
        AssertNear(StormFieldSolver.AltitudeWindShearFactor(500f), 1.0f, 0.01f, "aloft shear");

        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.AutoShiftWind = false;
        cfg.WindSpeedKts = 10f; // ~5 m/s so parked IAS < 15 m/s
        AtmosphereSample parked = StormFieldSolver.Evaluate(new Vector3(0f, 5f, 0f), Vector3.zero, 10f, cfg, null);
        Assert(IsFinite(parked.TotalWind) && IsFinite(parked.LocalAngularBuffet), "parked finite");
        AssertNear(parked.LocalAngularBuffet.magnitude, 0f, 0.001f, "zero rotational buffet while parked on runway");
        AssertNear(parked.GustWind.y, 0f, 0.001f, "zero vertical gust at 5 m ground boundary");
    }

    static void TestNoiseContinuityAndFloatingOriginInvariance()
    {
        for (int i = 0; i < 40; i++)
        {
            float x = i * 0.27f - 5f;
            float a = StormNoise.Fbm3D(new Vector3(x, 1.3f, -2.7f));
            float b = StormNoise.Fbm3D(new Vector3(x + 0.005f, 1.3f, -2.7f));
            Assert(Mathf.Abs(a) <= 1.1f, "fbm bounded");
            Assert(Mathf.Abs(b - a) < 0.06f, "fbm smooth continuity");
        }

        // Shifting floating origin leaves absolute coordinates identical -> identical storm evaluation
        var cfg = WutheringWindsConfig.CreateDefault();
        var field = new StormCellField();
        Vector3 absPos = new Vector3(12450f, 1100f, -8320f);
        Vector3 vel = new Vector3(0f, 0f, 160f);
        field.SyncAndStep(absPos, vel, Vector3.right * 10f, 0.02f, cfg);

        Vector3 originA = new Vector3(10000f, 0f, -8000f);
        Vector3 originB = new Vector3(12000f, 500f, -9000f);
        Vector3 localA = absPos - originA;
        Vector3 localB = absPos - originB;

        AtmosphereSample sa = StormFieldSolver.Evaluate(localA + originA, vel, 42.5f, cfg, field);
        AtmosphereSample sb = StormFieldSolver.Evaluate(localB + originB, vel, 42.5f, cfg, field);

        AssertNear((sa.TotalWind - sb.TotalWind).magnitude, 0f, 0.0001f, "origin invariant wind");
        AssertNear((sa.LocalAngularBuffet - sb.LocalAngularBuffet).magnitude, 0f, 0.0001f, "origin invariant buffet");
        AssertNear(sa.CloudImmersion, sb.CloudImmersion, 0.0001f, "origin invariant cloud immersion");
    }

    static void TestStormCellImmersionAndConvectiveDrafts()
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        var field = new StormCellField();
        field.SyncAndStep(new Vector3(0f, 1000f, 0f), new Vector3(0f, 0f, 150f), Vector3.right * 12f, 0.02f, cfg);

        Assert(field.Cells.Length == cfg.CloudCellCount, "spawned exact cell count");

        StormCell c0 = field.Cells[0];
        float imm, draft, charge, dist;
        int idx;

        // Inside cell core -> high immersion, strong positive updraft, high electric charge
        field.EvaluatePoint(c0.AbsCenter, out imm, out draft, out charge, out idx, out dist);
        Assert(imm > 0.75f, "high immersion at cell core: " + imm);
        Assert(draft > 3f, "positive convective updraft in core: " + draft);
        Assert(charge > 0.4f, "elevated electric charge in core: " + charge);
        Assert(idx == 0, "nearest cell index 0");

        // Outer skirt ring (r = 1.05 * Radius) -> compensating downdraft
        Vector3 ringPos = c0.AbsCenter + new Vector3(c0.Radius * 1.1f, 0f, 0f);
        float immR, draftR, chargeR, distR;
        int idxR;
        field.EvaluatePoint(ringPos, out immR, out draftR, out chargeR, out idxR, out distR);
        Assert(draftR < -0.5f, "outer downdraft ring negative: " + draftR);

        // Very far away -> zero immersion and zero draft
        Vector3 farPos = c0.AbsCenter + new Vector3(50000f, 0f, 50000f);
        field.EvaluatePoint(farPos, out imm, out draft, out charge, out idx, out dist);
        AssertNear(imm, 0f, 0.001f, "far zero immersion");
        AssertNear(draft, 0f, 0.001f, "far zero draft");
    }

    static void TestCloudApproach()
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.Clouds3DEnabled = true;
        cfg.StormTower = false;
        cfg.CloudRangeKm = 36;
        Assert(WutheringWindsConfig.Parse(cfg.Serialize(WutheringWinds.Version)).CloudRangeKm == 36 &&
            WutheringWindsConfig.Parse("cloud_range_km = 99").CloudRangeKm == 40, "cloud distance persistence and cap");
        foreach (int count in new[]{4,6,14,24})
        {
            cfg.CloudCellCount = count;
            var field = new StormCellField();
            float pitch = StormCellField.TileSize(count);
            var target = StormCellField.Tile(-19, 31, pitch, cfg);
            Vector3 wind = new Vector3(-28,0,13);
            bool seen = false;
            var ids = new HashSet<int>();
            for (int step=0;step<=640;step++)
            {
                // 500 m/s through 32 km of the same advecting cloud field.
                Vector3 centre = target.AbsCenter + wind*(0.22f * step * 0.1f);
                Vector3 player = centre - Vector3.forward * (32000-50*step);
                field.SyncAndStep(player,Vector3.forward*500,wind,step==0 ? 0 : 0.1f,cfg);
                Assert(field.Cells.Length==count,"fixed local simulation budget");
                bool active = false;
                ids.Clear();
                foreach (var cell in field.Cells)
                {
                    Assert(ids.Add(cell.Seed),"unique local tile");
                    if (cell.Seed != target.Seed) continue;
                    active = true;
                    Assert((centre-cell.AbsCenter).magnitude < 0.06f && cell.Radius==target.Radius,
                        "distant tile promotes with its original pose and radius");
                    if (!seen) Assert((centre-player).magnitude >= field.DetailEnd,"promotion precedes detail transition");
                    seen = true;
                }
                if ((centre-player).magnitude < field.DetailEnd) Assert(active,"no hole at LOD hand-off");
            }
            Assert(seen,"predicted cloud enters simulation");
            field.SyncAndStep(Vector3.zero,Vector3.right,wind,0,cfg);
            field.SyncAndStep(target.AbsCenter+field.CloudTravel,Vector3.left,wind,0,cfg);
            bool revisited = false;
            foreach (var c in field.Cells) if (c.Seed==target.Seed) revisited = true;
            Assert(revisited,"same tile after a teleport and heading reversal");
        }
    }

    static void TestStormCellRecyclingAndFlashDecay()
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        var field = new StormCellField();
        Vector3 start = new Vector3(0f, 1200f, 0f);
        field.SyncAndStep(start, new Vector3(0f, 0f, 200f), Vector3.zero, 0.02f, cfg);

        field.TriggerCellFlash(0, 1f);
        Assert(field.Cells[0].FlashGlow > 0.9f, "flash triggered");
        field.SyncAndStep(start, new Vector3(0f, 0f, 200f), Vector3.zero, 0.5f, cfg);
        Assert(field.Cells[0].FlashGlow < 0.01f, "flash decayed to zero");

        // Teleport player 20 km north -> all old cells must recycle near new player position
        Vector3 moved = new Vector3(0f, 1200f, 20000f);
        field.SyncAndStep(moved, new Vector3(0f, 0f, 200f), Vector3.zero, 0.02f, cfg);
        for (int i = 0; i < field.Cells.Length; i++)
        {
            float horizDist = Vector2.Distance(
                new Vector2(field.Cells[i].AbsCenter.x, field.Cells[i].AbsCenter.z),
                new Vector2(moved.x, moved.z));
            Assert(horizDist <= StormCellField.RecycleRadius, "recycled cell within radius: " + horizDist);
        }
    }

    static void TestCloudTurbulenceSurgeAndElectricHazard()
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        var field = new StormCellField();
        field.SyncAndStep(new Vector3(0f, 1200f, 0f), new Vector3(0f, 0f, 180f), Vector3.zero, 0.02f, cfg);

        Vector3 insidePos = field.Cells[0].AbsCenter;
        Vector3 clearPos = insidePos + new Vector3(45000f, 0f, 45000f);
        Vector3 vel = new Vector3(0f, 0f, 180f);

        AtmosphereSample inside = StormFieldSolver.Evaluate(insidePos, vel, 12.3f, cfg, field);
        AtmosphereSample clear = StormFieldSolver.Evaluate(clearPos, vel, 12.3f, cfg, field);

        Assert(inside.CloudImmersion > 0.7f, "inside cloud immersion");
        AssertNear(clear.CloudImmersion, 0f, 0.01f, "clear air immersion");
        Assert(inside.ElectricHazard > clear.ElectricHazard * 2f, "cloud electric hazard much higher than clear air");

        float rateIn = StormFieldSolver.ComputePlayerStrikeRatePerSecond(inside, insidePos.y, cfg);
        float rateOut = StormFieldSolver.ComputePlayerStrikeRatePerSecond(clear, clearPos.y, cfg);
        Assert(rateIn > rateOut * 3f, "direct strike risk spikes inside thunderhead clouds");
    }

    static void TestStrikeRateGroundProtectionAndDisabledZero()
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        var s = new AtmosphereSample { CloudImmersion = 1f, ElectricHazard = 1f };

        AssertNear(StormFieldSolver.ComputePlayerStrikeRatePerSecond(s, 20f, cfg), 0f, 0.0001f, "no strikes on runway < 35m");
        float aloft = StormFieldSolver.ComputePlayerStrikeRatePerSecond(s, 1200f, cfg);
        AssertNear(aloft, 0.104f / 3f, 0.00001f, "aloft hazard reduced threefold");

        cfg.PlayerStrikeEnabled = false;
        AssertNear(StormFieldSolver.ComputePlayerStrikeRatePerSecond(s, 1200f, cfg), 0f, 0.0001f, "zero when player strikes disabled");
    }

    static void TestStrikeImpulseMassScalingAndNoNaN()
    {
        float[] masses = { 800f, 12000f, 120000f };
        for (int i = 0; i < masses.Length; i++)
        {
            StrikeImpulse imp = StormFieldSolver.ComputeStrikeImpulse(masses[i], 100f, 99 + i * 7);
            Assert(IsFinite(imp.WorldLinearImpulse), "finite linear impulse");
            Assert(IsFinite(imp.LocalAngularVelocityKick), "finite angular kick");

            float dv = imp.WorldLinearImpulse.magnitude / masses[i];
            Assert(dv >= 6.5f && dv <= 24f, "mass-normalized delta-v bounded: " + dv);
            Assert(imp.WorldLinearImpulse.y < 0f, "strike kicks downward");
            Assert(Mathf.Abs(imp.LocalAngularVelocityKick.z) >= 1.4f, "strong roll kick");
        }
    }

    static void TestThunderDelayAndRolloff()
    {
        AssertNear(StormFieldSolver.ComputeThunderDelay(3430f), 10f, 0.05f, "speed of sound 3430m = 10s");
        AssertNear(StormFieldSolver.ComputeThunderDelay(0f), 0.02f, 0.001f, "min delay 20ms");

        float vNear = StormFieldSolver.ComputeThunderVolume(100f);
        float vMid = StormFieldSolver.ComputeThunderVolume(1500f);
        float vFar = StormFieldSolver.ComputeThunderVolume(5000f);
        Assert(vNear > vMid && vMid > vFar && vFar > 0.01f && vNear <= 1f, "monotonic acoustic rolloff");
    }

    static void TestBoltGeometryEndpointsAndBranches()
    {
        var main = new List<Vector3>();
        var branches = new List<List<Vector3>>();
        Vector3 a = new Vector3(10f, 1400f, 20f);
        Vector3 b = new Vector3(80f, 200f, -50f);

        StormFieldSolver.BuildBoltGeometry(a, b, 4, 4, 42, main, branches);
        Assert(main.Count == 17, "4 subdivisions -> 17 vertices");
        AssertNear(Vector3.Distance(main[0], a), 0f, 0.001f, "bolt start matches");
        AssertNear(Vector3.Distance(main[main.Count - 1], b), 0f, 0.001f, "bolt end matches");
        Assert(branches.Count == 4, "4 branches built");

        for (int i = 0; i < main.Count; i++) Assert(IsFinite(main[i]), "main vertex finite");
        for (int i = 0; i < branches.Count; i++)
        {
            Assert(branches[i].Count >= 2, "branch has vertices");
            for (int k = 0; k < branches[i].Count; k++) Assert(IsFinite(branches[i][k]), "branch vertex finite");
        }

        // Degenerate tiny bolt guard
        StormFieldSolver.BuildBoltGeometry(a, a, 4, 3, 1, main, branches);
        Assert(main.Count == 2 && branches.Count == 0, "degenerate bolt safe");
    }

    static void TestProceduralAudioSynthesisBoundsAndNonSilence()
    {
        float[][] clips =
        {
            StormAudioSynth.GenerateRainSamples(StormAudioBank.SampleRate, 1.0f, 11),
            StormAudioSynth.GenerateWindSamples(StormAudioBank.SampleRate, 1.0f, 22),
            StormAudioSynth.GenerateStormRumbleSamples(StormAudioBank.SampleRate, 2.0f, 66),
            StormAudioSynth.GenerateThunderCloseSamples(StormAudioBank.SampleRate, 1.5f, 33),
            StormAudioSynth.GenerateThunderDistantSamples(StormAudioBank.SampleRate, 1.5f, 44),
            StormAudioSynth.GenerateStaticSamples(StormAudioBank.SampleRate, 1.0f, 55)
        };

        for (int c = 0; c < clips.Length; c++)
        {
            float[] buf = clips[c];
            Assert(buf != null && buf.Length > 1000 && (buf.Length % 2) == 0, "valid stereo buffer #" + c);
            double sumSq = 0.0;
            float peak = 0f;
            for (int i = 0; i < buf.Length; i++)
            {
                float s = buf[i];
                Assert(!float.IsNaN(s) && !float.IsInfinity(s), "finite sample in clip #" + c);
                float a = Mathf.Abs(s);
                if (a > peak) peak = a;
                sumSq += s * s;
            }
            float rms = (float)Math.Sqrt(sumSq / buf.Length);
            Assert(peak <= 1.0f && peak > 0.25f, "clip #" + c + " peak in range: " + peak);
            Assert(rms > 0.015f, "clip #" + c + " non-silent RMS: " + rms);
        }

        // Verify heavy storm rumble is genuinely strong (substantial RMS) and dominated by low frequencies
        float[] rumble = clips[2];
        double rSumSq = 0.0, diffSumSq = 0.0;
        for (int i = 2; i < rumble.Length; i += 2)
        {
            float cur = rumble[i];
            float prev = rumble[i - 2];
            rSumSq += cur * cur;
            float d = cur - prev;
            diffSumSq += d * d;
        }
        float rumbleRms = (float)Math.Sqrt(rSumSq / (rumble.Length / 2));
        float hfRatio = (float)Math.Sqrt(diffSumSq / Math.Max(1e-9, rSumSq));
        Assert(rumbleRms > 0.14f, "storm rumble has strong heavy weight (RMS): " + rumbleRms);
        Assert(hfRatio < 0.18f, "storm rumble is low-frequency dominated (hfRatio): " + hfRatio);
    }

    static void TestFtEmpVariableClassificationAndSafety()
    {
        // Safety skips: Time and discrete weapon/gear/activation switches must never be scrambled
        string[] skipped = { "Time", "FireWeapons", "FireGuns", "LaunchCountermeasures", "LandingGear", "GearDown", "Activate1", "Activate8" };
        for (int i = 0; i < skipped.Length; i++)
            Assert(FtEmpMath.ClassifyVariable(skipped[i]) == FtVarKind.Skip, "must skip " + skipped[i]);

        Assert(FtEmpMath.ClassifyVariable("IAS") == FtVarKind.Airspeed, "IAS -> Airspeed");
        Assert(FtEmpMath.ClassifyVariable("TAS") == FtVarKind.Airspeed, "TAS -> Airspeed");
        Assert(FtEmpMath.ClassifyVariable("AngleOfAttack") == FtVarKind.AeroAngle, "AoA -> AeroAngle");
        Assert(FtEmpMath.ClassifyVariable("PitchRate") == FtVarKind.AngularRate, "PitchRate -> AngularRate");
        Assert(FtEmpMath.ClassifyVariable("Altitude") == FtVarKind.Altitude, "Altitude -> Altitude");
        Assert(FtEmpMath.ClassifyVariable("AltitudeAgl") == FtVarKind.AltitudeAgl, "AltitudeAgl -> AltitudeAgl");
        Assert(FtEmpMath.ClassifyVariable("Heading") == FtVarKind.Heading, "Heading -> Heading");
        Assert(FtEmpMath.ClassifyVariable("Fuel") == FtVarKind.UnitRatio, "Fuel -> UnitRatio");
        Assert(FtEmpMath.ClassifyVariable("Pitch") == FtVarKind.ControlAxisSigned, "Pitch -> ControlAxisSigned");
        Assert(FtEmpMath.ClassifyVariable("Throttle") == FtVarKind.ControlAxisUnit, "Throttle -> ControlAxisUnit");
        Assert(FtEmpMath.ShouldCorruptBool("TargetLocked") && FtEmpMath.ShouldCorruptBool("TargetSelected"), "bool targeting vars corruptible");
        Assert(!FtEmpMath.ShouldCorruptBool("FireWeapons"), "FireWeapons bool not corruptible");
        Assert(FtEmpMath.ShouldCorruptString("SelectedWeapon"), "SelectedWeapon corruptible");
    }

    static void TestFtEmpCorruptionBoundsAndZeroNaN()
    {
        // Zero intensity returns exact original value
        AssertNear(FtEmpMath.CorruptFloat(210f, FtVarKind.Airspeed, 0f, 5f, 123, 7), 210f, 0.0001f, "zero intensity preserves IAS");
        Assert(FtEmpMath.CorruptBool(true, 0f, 5f, 123, 7) == true, "zero intensity preserves bool");
        Assert(FtEmpMath.CorruptString("AIM-9", 0f, 5f, 123, 7) == "AIM-9", "zero intensity preserves string");

        // Sweep every non-Skip FtVarKind across 80 ticks at high intensity -> finite, bounded, actually perturbed
        FtVarKind[] kinds =
        {
            FtVarKind.Airspeed, FtVarKind.Altitude, FtVarKind.AltitudeAgl, FtVarKind.AeroAngle,
            FtVarKind.PitchAngle, FtVarKind.RollAngle, FtVarKind.Heading, FtVarKind.AngularRate,
            FtVarKind.GForce, FtVarKind.Coordinate, FtVarKind.UnitRatio, FtVarKind.TargetDist,
            FtVarKind.TargetElevation, FtVarKind.TargetHeading, FtVarKind.Ammo,
            FtVarKind.ControlAxisSigned, FtVarKind.ControlAxisUnit
        };

        for (int k = 0; k < kinds.Length; k++)
        {
            FtVarKind kind = kinds[k];
            float orig = kind == FtVarKind.UnitRatio || kind == FtVarKind.ControlAxisUnit ? 0.65f
                       : (kind == FtVarKind.ControlAxisSigned ? 0.15f : 120f);
            bool anyChanged = false;
            for (int step = 0; step < 80; step++)
            {
                float v = FtEmpMath.CorruptFloat(orig, kind, 1.2f, step * 0.09f, 991, k * 31 + 13);
                Assert(!float.IsNaN(v) && !float.IsInfinity(v), "finite output for " + kind);
                if (Mathf.Abs(v - orig) > 0.01f) anyChanged = true;

                if (kind == FtVarKind.Airspeed) Assert(v >= 0.5f && v <= 650f, "Airspeed safe non-zero: " + v);
                if (kind == FtVarKind.AltitudeAgl) Assert(v >= 0f && v <= 25000f, "AGL non-negative: " + v);
                if (kind == FtVarKind.UnitRatio || kind == FtVarKind.ControlAxisUnit) Assert(v >= 0f && v <= 1f, "Unit range: " + v);
                if (kind == FtVarKind.ControlAxisSigned) Assert(v >= -1f && v <= 1f, "Signed axis range: " + v);
                if (kind == FtVarKind.Heading || kind == FtVarKind.TargetHeading) Assert(v >= 0f && v < 360f, "Heading wrap: " + v);
            }
            Assert(anyChanged, "EMP must perturb " + kind);
        }

        // Bool and string corruption actually triggers across ticks
        bool flipped = false;
        bool strCorrupted = false;
        for (int step = 0; step < 40; step++)
        {
            if (FtEmpMath.CorruptBool(true, 1f, step * 0.1f, 777, 19) == false) flipped = true;
            if (FtEmpMath.CorruptString("AIM-120", 1f, step * 0.1f, 777, 23) != "AIM-120") strCorrupted = true;
        }
        Assert(flipped, "bool EMP flips TargetLocked");
        Assert(strCorrupted, "string EMP scrambles SelectedWeapon");
    }

    static void TestHighCloudDeckImmersionAndClearSkyAbove()
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.CloudDeckEnabled = true;
        cfg.CloudDeckBaseAltM = 8500f;
        cfg.CloudDeckTopAltM = 10500f;

        Vector3 vel = new Vector3(0f, 0f, 220f);

        // Well below cloud deck (3 km)
        AtmosphereSample below = StormFieldSolver.Evaluate(new Vector3(0f, 3000f, 0f), vel, 15f, cfg, null);
        AssertNear(below.DeckImmersion, 0f, 0.01f, "below deck immersion 0");
        AssertNear(below.AboveCloudDeck, 0f, 0.01f, "below deck above factor 0");

        // Inside thick high cloud deck (9.5 km)
        AtmosphereSample inside = StormFieldSolver.Evaluate(new Vector3(0f, 9500f, 0f), vel, 15f, cfg, null);
        Assert(inside.DeckImmersion > 0.9f && inside.CloudImmersion > 0.9f, "dense immersion inside high cloud deck: " + inside.DeckImmersion);
        Assert(inside.ElectricHazard > 0.5f, "elevated electric hazard inside deck: " + inside.ElectricHazard);
        AssertNear(inside.AboveCloudDeck, 0f, 0.05f, "still inside deck, not above");

        // Clear sky above cloud deck ceiling (11.5 km)
        AtmosphereSample above = StormFieldSolver.Evaluate(new Vector3(0f, 11500f, 0f), vel, 15f, cfg, null);
        AssertNear(above.DeckImmersion, 0f, 0.01f, "zero deck immersion above ceiling");
        AssertNear(above.AboveCloudDeck, 1f, 0.01f, "full clear-sky breakout above ceiling");
        AssertNear(above.ElectricHazard, 0f, 0.01f, "zero electric hazard above clouds");
        AssertNear(StormFieldSolver.ComputePlayerStrikeRatePerSecond(above, 11500f, cfg), 0f, 0.0001f, "zero direct strike rate in clear sky above deck");
        Assert(above.TurbulenceLevel < inside.TurbulenceLevel * 0.35f, "calm laminar air above cloud deck");

        // Tempest cloud deck core must be 100% opaque above/below and fade cleanly before 100m nearClipPlane
        var tempest = new WutheringWindsConfig();
        tempest.ApplyPreset(WutheringWindsConfig.PresetTempest);
        AssertNear(StormVisuals.ComputeCloudDeckCoreAlpha(tempest.CloudDeckDensity, 800f), 1.0f, 0.001f, "Tempest cloud sea core 100% opaque");
        AssertNear(StormVisuals.ComputeCloudDeckCoreAlpha(tempest.CloudDeckDensity, 90f), 0.0f, 0.001f, "core fades cleanly before 100m near clip plane");
        AssertNear(StormVisuals.ComputeCloudDeckCoreAlpha(50f, 800f), 0.0f, 0.001f, "low density leaves translucent puffs only");
    }

    // Kit 1.6: Insert hides the open menu together with the screen button and reopens it when the button comes back.
    // SgModUi types are internal to the mod assembly, so the test reaches them by reflection.
    static void TestModWindowFollowButton()
    {
        Type t = typeof(WutheringWindsConfig).Assembly.GetType("SgModUi.ModWindow");
        Assert(t != null, "SgModUi.ModWindow found");
        if (t == null) return;
        object w = Activator.CreateInstance(t, 1, "test");
        FieldInfo open = t.GetField("Open");
        MethodInfo follow = t.GetMethod("FollowButton");
        MethodInfo toggle = t.GetMethod("Toggle");
        Assert(open != null && follow != null && toggle != null, "ModWindow.Open/FollowButton/Toggle found");
        if (open == null || follow == null || toggle == null) return;
        Func<bool> isOpen = () => (bool)open.GetValue(w);
        Action<bool> button = shown => follow.Invoke(w, new object[] { shown });

        open.SetValue(w, true);
        button(false);
        Assert(!isOpen(), "hiding the button closes the open window");
        button(true);
        Assert(isOpen(), "showing the button reopens that window");

        open.SetValue(w, false);
        button(false);
        button(true);
        Assert(!isOpen(), "a closed window stays closed");

        open.SetValue(w, true);
        button(false);
        toggle.Invoke(w, null);
        toggle.Invoke(w, null);
        button(true);
        Assert(!isOpen(), "opening and closing by hand while hidden wins over reopen");

        button(false);
        toggle.Invoke(w, null);
        button(true);
        Assert(isOpen(), "a window opened by hand while hidden stays open");
    }

    static void TestAiStrikeRateProtectionAndScaling()
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        var storm = new AtmosphereSample { CloudImmersion = 0.9f, ElectricHazard = 0.95f, AboveCloudDeck = 0f };
        var above = new AtmosphereSample { CloudImmersion = 0f, ElectricHazard = 0f, AboveCloudDeck = 1f };

        // Ground & parked AI aircraft must never be struck
        AssertNear(StormFieldSolver.ComputeAiStrikeRatePerSecond(storm, 20f, 120f, cfg), 0f, 0.0001f, "AI protected below 35m");
        AssertNear(StormFieldSolver.ComputeAiStrikeRatePerSecond(storm, 800f, 5f, cfg), 0f, 0.0001f, "stationary/parked AI protected");
        AssertNear(StormFieldSolver.ComputeAiStrikeRatePerSecond(above, 12000f, 200f, cfg), 0f, 0.0001f, "AI protected in clear sky above deck");

        // Airborne AI in storm cloud gets struck at 0.85x player rate
        float playerRate = StormFieldSolver.ComputePlayerStrikeRatePerSecond(storm, 1500f, cfg);
        float aiRate = StormFieldSolver.ComputeAiStrikeRatePerSecond(storm, 1500f, 140f, cfg);
        AssertNear(aiRate, playerRate * 0.85f, 0.00001f, "AI hazard scales with reduced player hazard");

        // Respects AffectAi toggle
        cfg.AffectAi = false;
        AssertNear(StormFieldSolver.ComputeAiStrikeRatePerSecond(storm, 1500f, 140f, cfg), 0f, 0.0001f, "AI strike rate zero when AffectAi disabled");
    }

    static void TestStereoEyeBasisMath()
    {
        // 1. Symmetric frustum must match mono camera basis identically
        var camGo = new GameObject("StereoMathCam");
        try
        {
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 72f;
            cam.aspect = 1.5f;
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = 50000f;
            cam.transform.SetPositionAndRotation(new Vector3(12f, 340f, -80f), Quaternion.Euler(15f, -40f, 8f));

            Vector3 rx, ry, rz, off;
            Assert(WeatherRenderer.ComputeEyeBasis(cam.projectionMatrix, cam.worldToCameraMatrix, cam.transform.position, out rx, out ry, out rz, out off),
                "ComputeEyeBasis succeeds on symmetric projection");
            float slope = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            Assert((rx - cam.transform.right * (slope * cam.aspect)).magnitude < 1e-4f, "symmetric rayX matches");
            Assert((ry - cam.transform.up * slope).magnitude < 1e-4f, "symmetric rayY matches");
            Assert((rz - cam.transform.forward).magnitude < 1e-4f, "symmetric rayZ matches");
            Assert(off.magnitude < 1e-4f, "mono eyeOffset is zero");

            // 2. Asymmetric OpenXR frustum (wider outer left tangent than inner right tangent) + IPD shift (-0.032 m)
            float left = -1.15f, right = 0.85f, bottom = -0.95f, top = 1.05f;
            float n = 0.5f, f = 50000f;
            Matrix4x4 asym = Matrix4x4.Frustum(left * n, right * n, bottom * n, top * n, n, f);
            Vector3 eyePos = cam.transform.position - cam.transform.right * 0.032f;
            Matrix4x4 eyeWorld = Matrix4x4.TRS(eyePos, cam.transform.rotation, Vector3.one);
            Matrix4x4 flipZ = Matrix4x4.Scale(new Vector3(1f, 1f, -1f));
            Matrix4x4 eyeView = flipZ * eyeWorld.inverse;

            Assert(WeatherRenderer.ComputeEyeBasis(asym, eyeView, cam.transform.position, out rx, out ry, out rz, out off),
                "ComputeEyeBasis succeeds on asymmetric OpenXR frustum");
            AssertNear(Vector3.Dot(off, -cam.transform.right), 0.032f, 1e-4f, "IPD offset matches -3.2 cm");

            // Verify all 4 NDC corners map to exact frustum tangents at eye-space depth = 1
            Vector3 topLeftRay = rz - rx + ry;
            AssertNear(Vector3.Dot(topLeftRay, cam.transform.forward), 1f, 1e-4f, "top-left ray forward depth == 1");
            AssertNear(Vector3.Dot(topLeftRay, cam.transform.right), left, 1e-4f, "top-left ray matches asymmetric left tangent");
            AssertNear(Vector3.Dot(topLeftRay, cam.transform.up), top, 1e-4f, "top-left ray matches asymmetric top tangent");

            Vector3 botRightRay = rz + rx - ry;
            AssertNear(Vector3.Dot(botRightRay, cam.transform.forward), 1f, 1e-4f, "bottom-right ray forward depth == 1");
            AssertNear(Vector3.Dot(botRightRay, cam.transform.right), right, 1e-4f, "bottom-right ray matches asymmetric right tangent");
            AssertNear(Vector3.Dot(botRightRay, cam.transform.up), bottom, 1e-4f, "bottom-right ray matches asymmetric bottom tangent");

            // 3. Degenerate zero matrix returns false safely without NaN
            Assert(!WeatherRenderer.ComputeEyeBasis(Matrix4x4.zero, Matrix4x4.identity, Vector3.zero, out rx, out ry, out rz, out off),
                "degenerate zero projection rejected cleanly");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(camGo);
        }
    }

    static void TestVrModUiFullMenuAndPresets()
    {
        var camGo = new GameObject("WW_VrTestCam");
        var cam = camGo.AddComponent<Camera>();
        cam.enabled = true;
        var wwAsm = typeof(WutheringWinds).Assembly;
        var gameUiType = wwAsm.GetType("SgModUi.GameUi", true);
        var fVrOverride = gameUiType.GetField("VrOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        var fCamOverride = gameUiType.GetField("VrCameraOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        fVrOverride.SetValue(null, (bool?)true);
        fCamOverride.SetValue(null, cam);

        var go = new GameObject("WW_VrUiTest");
        try
        {
            var ww = go.AddComponent<WutheringWinds>();
            var fWin = typeof(WutheringWinds).GetField("win", BindingFlags.Instance | BindingFlags.NonPublic);
            var fBtn = typeof(WutheringWinds).GetField("btn", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCfg = typeof(WutheringWinds).GetField("cfg", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDraw = typeof(WutheringWinds).GetMethod("DrawMenuWindow", BindingFlags.Instance | BindingFlags.NonPublic);
            object win = fWin.GetValue(ww);
            object btn = fBtn.GetValue(ww);
            var cfg = (WutheringWindsConfig)fCfg.GetValue(ww);

            float cooldown = cfg.StrikeCooldownSec, cloudMult = cfg.CloudTurbulenceMult;
            var mBtnSync = btn.GetType().GetMethod("SyncVr");
            int res = (int)mBtnSync.Invoke(btn, new object[] { true, "WW", true, false, 1f });
            Assert(res == 0, "WW VR tablet tab created");
            var tabletRoot = GameObject.Find("SgModUi_VrTabletRoot");
            var tablet = tabletRoot != null ? tabletRoot.transform.Find("SgModUi_VrTablet") : null;
            Assert(tablet != null && tablet.Find("Frame/Screen/Home/Directory/Viewport/Content/Tab_07") != null, "WW Tab_07 created on the shared VR tablet");

            win.GetType().GetField("Open").SetValue(win, true);
            var drawFn = (GUI.WindowFunction)Delegate.CreateDelegate(typeof(GUI.WindowFunction), ww, mDraw);
            var mWinSync = win.GetType().GetMethod("SyncVr");
            mWinSync.Invoke(win, new object[] { drawFn, true, 1f, 7 });
            mWinSync.Invoke(win, new object[] { drawFn, true, 1f, 7 });

            mBtnSync.Invoke(btn, new object[] { true, "WW", true, true, 1f });
            var winCanvas = tablet.Find("SgModUi_VrWin_57574E44");
            Assert(winCanvas != null && winCanvas.GetComponent<Canvas>().renderMode == RenderMode.WorldSpace
                && winCanvas.Find("Panel").gameObject.activeSelf, "WW VR menu fills the tablet screen (WorldSpace canvas)");
            // The long WW menu scrolls inside the fixed screen: the rail appears and the body stays within the screen
            var body = winCanvas.Find("Panel/BodyArea");
            Assert(body != null && body.gameObject.activeSelf && body.Find("ScrollRail").gameObject.activeSelf,
                "WW VR menu body scrolls with a rail inside the 522 px screen");
            Canvas.ForceUpdateCanvases();
            Assert(body.GetComponent<UnityEngine.UI.ScrollRect>().verticalNormalizedPosition > 0.99f,
                "WW VR scroll starts at Wind & Turbulence");
            Assert(Mathf.Approximately(cfg.StrikeCooldownSec, cooldown) && Mathf.Approximately(cfg.CloudTurbulenceMult, cloudMult),
                "WW VR setup preserves positive-minimum sliders");
            var sliders = winCanvas.GetComponentsInChildren<UnityEngine.UI.Slider>(false);
            Assert(sliders.Length >= 8, "WW VR menu exposes full slider controls (" + sliders.Length + ")");
            // 2026-12-19 in-game report: the pinned Intensity slider grew to 152 px and squeezed the sections below.
            var layoutDump = new System.Text.StringBuilder("WW VR layout:");
            float headerSlider = 0f;
            foreach (Transform part in winCanvas.Find("Panel"))
            {
                if (!part.gameObject.activeSelf) continue;
                layoutDump.Append(" | ").Append(part.name).Append(' ').Append(((RectTransform)part).rect.height.ToString("0"));
                if (part.name != "HeaderArea") continue;
                foreach (Transform row in part)
                {
                    if (!row.gameObject.activeSelf) continue;
                    float h = ((RectTransform)row).rect.height;
                    if (row.name == "SliderRow") headerSlider = h;
                    layoutDump.Append(" [").Append(row.name).Append(' ').Append(h.ToString("0")).Append(']');
                }
            }
            Debug.Log(layoutDump.ToString());
            float bodyHeight = ((RectTransform)body).rect.height;
            Assert(Mathf.Abs(headerSlider - 34f) < 0.5f && bodyHeight > 280f,
                "WW VR pinned Intensity slider keeps its 34 px row and the sections get the rest (" + layoutDump + ")");

            // Open the 16-preset scrollable dropdown inside VR menu and select Tempest preset
            UnityEngine.UI.Button presetToggleBtn = null;
            foreach (var b in winCanvas.GetComponentsInChildren<UnityEngine.UI.Button>(false))
            {
                var txt = b.GetComponentInChildren<UnityEngine.UI.Text>();
                if (txt != null && txt.text.StartsWith("Weather    ")) { presetToggleBtn = b; break; }
            }
            Assert(presetToggleBtn != null, "WW VR menu contains Weather preset dropdown button");
            presetToggleBtn.onClick.Invoke();
            mWinSync.Invoke(win, new object[] { drawFn, true, 1f, 7 });
            mWinSync.Invoke(win, new object[] { drawFn, true, 1f, 7 });

            UnityEngine.UI.Button tempestBtn = null;
            foreach (var b in winCanvas.GetComponentsInChildren<UnityEngine.UI.Button>(false))
            {
                var txt = b.GetComponentInChildren<UnityEngine.UI.Text>();
                if (txt != null && txt.text.Contains("Tempest")) { tempestBtn = b; break; }
            }
            Assert(tempestBtn != null, "WW VR preset dropdown lists Tempest preset inside scrollable list");
            tempestBtn.onClick.Invoke();
            mWinSync.Invoke(win, new object[] { drawFn, true, 1f, 7 });
            Assert(cfg.Preset == WutheringWindsConfig.PresetTempest, "clicking Tempest in VR preset dropdown applies preset");

            win.GetType().GetMethod("DestroyVr").Invoke(win, null);
            btn.GetType().GetMethod("DestroyVr").Invoke(btn, null);
            Assert(GameObject.Find("SgModUi_VrTabletRoot") == null, "WW VR tablet and window tear down cleanly");
        }
        finally
        {
            var leftover = GameObject.Find("SgModUi_VrTabletRoot");
            if (leftover != null) UnityEngine.Object.DestroyImmediate(leftover);
            fVrOverride.SetValue(null, null);
            fCamOverride.SetValue(null, null);
            UnityEngine.Object.DestroyImmediate(go);
            UnityEngine.Object.DestroyImmediate(camGo);
        }
    }
}
