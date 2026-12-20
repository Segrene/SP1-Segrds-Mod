// WutheringTidesTests.cs - Offline unit tests for WutheringTides wave physics, floating-origin
// invariance, mesh geometry, buoyancy delta math, config persistence, and CPU micro-benchmarks.
// Run via: unity run "WutheringTides/WutheringTidesMod" --editor-version 2022.3.9f1 -- -executeMethod WutheringTidesTests.RunAll
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

public static class WutheringTidesTests
{
    static int passed;
    static int failed;

    static void Check(bool cond, string name)
    {
        if (cond)
        {
            passed++;
            Debug.Log("[WT TEST] PASS " + name);
        }
        else
        {
            failed++;
            Debug.LogError("[WT TEST] FAIL " + name);
        }
    }

    public static void RunAll()
    {
        passed = 0;
        failed = 0;

        TestConfigRoundTripAndPresetOverride();
        TestSeaStateMonotonicity();
        TestWeatherContract();
        TestPausedSkyChange();
        TestGerstnerNonFoldingInvariant();
        TestDispersionAndDownwindPropagation();
        TestFloatingOriginAndCenterShiftInvariance();
        TestWindShiftNoPhaseSpin();
        TestQualityHeightConsistency();
        TestSurfaceInversionAccuracy();
        TestConcentricMeshTopologyAndHorizon();
        TestBuoyancyDeltaMath();
        TestStockShipWaveMotionMath();
        TestShipWakeSorter();
        TestCpuPerformanceBudget();
        TestVrModUiFullMenu();

        Debug.Log("[WT TEST] Summary: " + passed + " passed, " + failed + " failed.");
        if (failed > 0) throw new Exception("WutheringTidesTests failed (" + failed + " failures)");
    }

    static void TestConfigRoundTripAndPresetOverride()
    {
        var cfg = WutheringTidesConfig.CreateDefault();
        Check(cfg.ShipWaveMotion && Mathf.Abs(cfg.ShipMotionStrength - 50f) < 0.01f, "default stock ship motion 50%");
        cfg.ApplyPreset(WutheringTidesConfig.PresetRough);
        cfg.Quality = WutheringTidesConfig.QualityHigh;
        cfg.WaveHeightScale = 135f;
        cfg.FoamAmount = 140f;
        cfg.WaveBuoyancy = false;
        cfg.BuoyancyStrength = 75f;
        cfg.ShipWaveMotion = false;
        cfg.ShipMotionStrength = 140f;
        cfg.SkyReflectionProbe = false;
        cfg.KeyToggle = KeyCode.Keypad7;

        string text = cfg.Serialize("1.0");
        var parsed = WutheringTidesConfig.Parse(text);

        Check(parsed.Preset == WutheringTidesConfig.PresetRough, "cfg preset round-trip");
        Check(parsed.Quality == WutheringTidesConfig.QualityHigh, "cfg quality round-trip");
        Check(Mathf.Abs(parsed.WaveHeightScale - 135f) < 0.01f, "cfg explicit override wins over preset");
        Check(Mathf.Abs(parsed.FoamAmount - 140f) < 0.01f, "cfg foam round-trip");
        Check(!parsed.WaveBuoyancy && Mathf.Abs(parsed.BuoyancyStrength - 75f) < 0.01f, "cfg buoyancy round-trip");
        Check(!parsed.ShipWaveMotion && Mathf.Abs(parsed.ShipMotionStrength - 140f) < 0.01f, "cfg stock ship motion round-trip");
        Check(!parsed.SkyReflectionProbe && parsed.KeyToggle == KeyCode.Keypad7, "cfg probe & hotkey round-trip");
    }

    static class WeatherStub
    {
        public static bool TrySampleSeaWeather(Vector3 pos, out Vector2 wind, out float intensity,
            out float rain, out float flash, out float shade, out float time)
        {
            wind = new Vector2(pos.x, pos.z);
            intensity = 1.2f;
            rain = 1.4f;
            flash = 0.7f;
            shade = 0.4f;
            time = 82f;
            return pos.y == 0f;
        }
    }

    static void TestWeatherContract()
    {
        var type = typeof(WutheringTides).Assembly.GetType("SpOceanBridge", true);
        var bridge = Activator.CreateInstance(type, true);
        type.GetMethod("BindWeatherProvider", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Invoke(bridge, new object[] { typeof(WeatherStub) });
        SeaWeatherInput Sample(Vector3 pos, bool link) => (SeaWeatherInput)type.GetMethod("SampleWeather")
            .Invoke(bridge, new object[] { pos, link, 55f });
        var ext = Sample(new Vector3(-6f, 0, 9f), true);
        Check(ext.FromWutheringWinds && ext.UsingOfficialApi && ext.SimTime == 82f && ext.StormIntensity == 1.2f
            && ext.WindXZ == new Vector2(-6f,9f), "WW API forwards absolute coordinates and time");
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetAuto);
        cfg.LightningSeaGlow = true;
        WaveFieldSolver.ResolveTargetWeather(cfg, ext, out var wind, out var state, out var dark, out var rain, out var flash);
        Check(wind == ext.WindXZ && dark == 0.4f && rain == 1.4f && flash == 0.7f, "Auto uses all WW signals");
        WaveFieldSolver.ResolveTargetWeather(cfg, Sample(Vector3.zero, true), out wind, out var calm, out _, out _, out _);
        Check(wind == Vector2.zero && calm < state, "WW dead calm is not replaced with standalone breeze");
        var solver = new WaveFieldSolver();
        solver.Step(21.25, -31.75, 0f, cfg, ext);
        Vector4 frame = solver.RainFrame;
        solver.Step(21.25 + 256 * 1920, -31.75 - 256 * 1920, 0f, cfg, ext);
        Check(solver.RainFrame == frame, "rain anchor and pause phase survive origin shift");
        ext.SimTime += 1f;
        solver.Step(21.25, -31.75, 0f, cfg, ext);
        Check(solver.RainFrame.z == frame.z + 1.5f, "rain uses provider time even without a physics tick");
        cfg.ApplyPreset(WutheringTidesConfig.PresetRough);
        cfg.LightningSeaGlow = false;
        WaveFieldSolver.ResolveTargetWeather(cfg, ext, out wind, out _, out dark, out rain, out flash);
        Check(wind != ext.WindXZ && dark == 0.4f && rain == 1.4f && flash == 0,
            "manual sea keeps WW lighting and rain and respects glow setting");
        var unavailable = Sample(Vector3.up, true);
        var disabled = Sample(Vector3.zero, false);
        Check(!unavailable.FromWutheringWinds && !disabled.FromWutheringWinds && disabled.SimTime == 55f
            && unavailable.RainRate == 0 && disabled.LightningFlash == 0, "inactive or unlinked WW releases weather");
    }

    static void TestPausedSkyChange()
    {
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetAuto);
        var solver = new WaveFieldSolver();
        var weather = new SeaWeatherInput { FromWutheringWinds = true };
        solver.Step(0, 0, 0, cfg, weather);
        float state = solver.CurrentSeaState;
        weather.WindXZ = new Vector2(30f, 12f);
        weather.CloudDarkness = 1f;
        solver.Step(0, 0, 0, cfg, weather);
        Check(solver.CurrentStormDarkness == 0f, "PreCull does not snap lighting");
        solver.Step(0, 0, 0, cfg, weather, true);
        Check(solver.CurrentStormDarkness == 1f && solver.CurrentSeaState == state, "paused storm changes light only");
        weather.CloudDarkness = 0f;
        solver.Step(0, 0, 0.1f, cfg, weather);
        Check(solver.CurrentStormDarkness > 0f && solver.CurrentStormDarkness < 1f, "in-flight lighting is smoothed");
    }

    static void TestSeaStateMonotonicity()
    {
        float ss0 = WaveFieldSolver.ComputeTargetSeaState(0f, 0f);
        float ss15 = WaveFieldSolver.ComputeTargetSeaState(15f * WaveFieldSolver.KnotsToMps, 0.2f);
        float ss30 = WaveFieldSolver.ComputeTargetSeaState(30f * WaveFieldSolver.KnotsToMps, 0.8f);
        float ss50 = WaveFieldSolver.ComputeTargetSeaState(50f * WaveFieldSolver.KnotsToMps, 1.35f);

        Check(ss0 < ss15 && ss15 < ss30 && ss30 < ss50 && ss50 <= 8.001f, "Douglas sea state scales monotonically 0..8");

        float h1 = WaveFieldSolver.SeaStateToSignificantHeight(1f);
        float h4 = WaveFieldSolver.SeaStateToSignificantHeight(4f);
        float h8 = WaveFieldSolver.SeaStateToSignificantHeight(8f);
        Check(h1 < 0.35f && h4 > 2.2f && h4 < 3.5f && h8 > 12.0f && h8 < 16.0f, "dramatic significant wave height Hs across SS 1..8");
    }

    static void TestGerstnerNonFoldingInvariant()
    {
        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetTempest);
        cfg.Quality = WutheringTidesConfig.QualityHigh;
        cfg.WaveHeightScale = 200f;
        cfg.WaveChoppiness = 150f;

        var weather = new SeaWeatherInput
        {
            WindXZ = new Vector2(35f, 15f),
            StormIntensity = 1.8f,
            FromWutheringWinds = true
        };
        solver.Step(0.0, 0.0, 0.1f, cfg, weather);

        float totalSteep = solver.ComputeTotalSteepnessSum();
        Check(totalSteep <= 0.83f && totalSteep > 0.50f, "extreme Tempest steepness sum safely clamped <= 0.82 (" + totalSteep.ToString("0.000") + ")");

        // Ensure normals never flip downward anywhere over a dense sample grid
        bool allUp = true;
        for (int z = -20; z <= 20; z++)
        {
            for (int x = -20; x <= 20; x++)
            {
                float h;
                Vector3 n;
                solver.SampleSurface(x * 7.5, z * 7.5, out h, out n);
                if (n.y <= 0.15f || float.IsNaN(h) || float.IsNaN(n.y))
                {
                    allUp = false;
                    break;
                }
            }
        }
        Check(allUp, "all Gerstner normals stay strictly upward (no loop folding)");
    }

    static void TestDispersionAndDownwindPropagation()
    {
        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetRough);
        cfg.ManualWindHeadingDeg = 270f; // West wind -> blows toward +X (East)
        cfg.ManualWindKts = 30f;

        var weather = new SeaWeatherInput();
        solver.Step(0.0, 0.0, 0f, cfg, weather);

        GerstnerWave w0 = solver.GetWave(0);
        float expectedOmega = Mathf.Sqrt(WaveFieldSolver.Gravity * w0.WaveNumber);
        Check(Mathf.Abs(w0.AngularSpeed - expectedOmega) < 1e-4f, "deep-water dispersion omega = sqrt(g*k)");
        Check(w0.DirX > 0.99f && Mathf.Abs(w0.DirZ) < 0.02f, "primary swell aligns downwind (+X for 270 deg wind)");

        // Check phase travels downwind: phase(x + c*dt, t + dt) == phase(x, t)
        const float dt = 0.2f;
        float phaseSpeed = w0.AngularSpeed / w0.WaveNumber;
        float hBefore = Mathf.Sin(w0.DirX * 100f * w0.WaveNumber + w0.LocalPhase);
        solver.Step(0.0, 0.0, dt, cfg, weather);
        GerstnerWave w0After = solver.GetWave(0);
        float hDownwind = Mathf.Sin(w0After.DirX * (100f + phaseSpeed * dt) * w0After.WaveNumber + w0After.LocalPhase);
        Check(Mathf.Abs(hBefore - hDownwind) < 1e-3f, "wave crest propagates downwind at phase speed c = omega/k");
    }

    static void TestFloatingOriginAndCenterShiftInvariance()
    {
        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetGale);
        var weather = new SeaWeatherInput();

        // Start 480 km from world origin (extreme FloatingOrigin distance)
        double baseX = 480000.0;
        double baseZ = -315000.0;
        double probeX = baseX + 137.4;
        double probeZ = baseZ - 82.9;

        solver.Step(baseX, baseZ, 0f, cfg, weather);
        float h1;
        Vector3 n1;
        solver.SampleSurface(probeX, probeZ, out h1, out n1);

        // Move camera/mesh center by 4,250 m with dt = 0 (like a Fly-By camera cut or origin recenter)
        solver.Step(baseX + 4250.0, baseZ - 1900.0, 0f, cfg, weather);
        float h2;
        Vector3 n2;
        solver.SampleSurface(probeX, probeZ, out h2, out n2);

        Check(Mathf.Abs(h1 - h2) < 1e-3f && Vector3.Angle(n1, n2) < 0.1f,
            "wave height & normal invariant across 4.6 km center shift at 480 km from origin");
    }

    static void TestWindShiftNoPhaseSpin()
    {
        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.Preset = WutheringTidesConfig.PresetAuto;
        var w1 = new SeaWeatherInput { WindXZ = new Vector2(18f, 0f), StormIntensity = 1f, FromWutheringWinds = true };

        double farX = 650000.0;
        double farZ = 420000.0;
        solver.Step(farX, farZ, 0f, cfg, w1);
        float hBefore = solver.SampleHeight(farX, farZ);

        // Slowly rotate wind heading by 15 degrees at 650 km from origin over one 1/60 s step
        var w2 = new SeaWeatherInput { WindXZ = new Vector2(17.4f, 4.6f), StormIntensity = 1f, FromWutheringWinds = true };
        solver.Step(farX, farZ, 1f / 60f, cfg, w2);
        float hAfter = solver.SampleHeight(farX, farZ);

        Check(Mathf.Abs(hAfter - hBefore) < 0.18f,
            "wind direction shift at 650 km from origin does not spin/jump wave phase (dh=" + Mathf.Abs(hAfter - hBefore).ToString("0.000") + " m)");
    }

    static void TestQualityHeightConsistency()
    {
        var weather = new SeaWeatherInput { WindXZ = new Vector2(20f, 8f), StormIntensity = 1f, FromWutheringWinds = true };
        float[] amps = new float[3];
        for (int q = 0; q < 3; q++)
        {
            var solver = new WaveFieldSolver();
            var cfg = WutheringTidesConfig.CreateDefault();
            cfg.Quality = q;
            solver.Step(0.0, 0.0, 0f, cfg, weather);
            amps[q] = solver.MaxWaveAmplitude;
        }
        Check(Mathf.Abs(amps[0] - amps[1]) < 0.35f && Mathf.Abs(amps[1] - amps[2]) < 0.35f,
            "Fast/Balanced/High quality tiers maintain consistent overall wave amplitude");
    }

    static void TestSurfaceInversionAccuracy()
    {
        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetRough);
        solver.Step(0.0, 0.0, 0f, cfg, new SeaWeatherInput());

        // Pick a parametric point (u, v), find its exact GPU displaced world point (u + dx, v + dz, dy),
        // then query SampleSurface(u + dx, v + dz) and verify it recovers dy closely.
        float jac;
        Vector3 disp = solver.EvaluateParametricDisplacement(42f, -19f, 0f, out jac);
        float queriedH = solver.SampleHeight(42.0 + disp.x, -19.0 + disp.z);
        float err = Mathf.Abs(queriedH - disp.y);
        Check(err < 0.06f, "1-step Gerstner inversion matches displaced GPU crest height within 6 cm (err=" + err.ToString("0.000") + " m)");
    }

    static void TestConcentricMeshTopologyAndHorizon()
    {
        Mesh fastMesh = OceanMeshBuilder.BuildGrid(OceanMeshBuilder.GridResolutionForQuality(WutheringTidesConfig.QualityFast));
        Mesh balMesh = OceanMeshBuilder.BuildGrid(OceanMeshBuilder.GridResolutionForQuality(WutheringTidesConfig.QualityBalanced));
        Mesh highMesh = OceanMeshBuilder.BuildGrid(OceanMeshBuilder.GridResolutionForQuality(WutheringTidesConfig.QualityHigh));

        Check(fastMesh.triangles.Length / 3 == 4608, "Fast mesh triangle count = 4,608");
        Check(balMesh.triangles.Length / 3 == 11552, "Balanced mesh triangle count = 11,552");
        Check(highMesh.triangles.Length / 3 == 25088, "High mesh triangle count = 25,088");
        Check(highMesh.vertexCount < 65535, "High mesh stays within 16-bit index buffer limit");

        // Verify strictly monotonic radial ring expansion to 500 km horizon (ViewDistance 1000%)
        float prev = -1f;
        bool mono = true;
        for (int i = 0; i <= 100; i++)
        {
            float r = i / 100f;
            float rad = OceanMeshBuilder.EvaluateRingRadius(r, 1f, 500000f);
            if (rad <= prev) mono = false;
            prev = rad;
        }
        Check(mono && Mathf.Abs(prev - 500000f) < 1f, "ring expansion strictly monotonic and reaches 500 km horizon");

        UnityEngine.Object.DestroyImmediate(fastMesh);
        UnityEngine.Object.DestroyImmediate(balMesh);
        UnityEngine.Object.DestroyImmediate(highMesh);
    }

    static void TestBuoyancyDeltaMath()
    {
        // Zero wave height must yield exact zero impulse (no perturbation on flat sea)
        Vector3 zeroImp = WaveBuoyancyMath.ComputeDeltaWaveImpulse(
            -1f, 1f, 0f, 0f, Vector3.up, Vector3.zero, 500f, 50f, 1f, 0.02f);
        Check(zeroImp == Vector3.zero, "buoyancy delta impulse is exact zero when wave height == 0");

        // Rising wave crest (+1.5 m) above half-submerged hull must yield positive upward lift
        Vector3 crestImp = WaveBuoyancyMath.ComputeDeltaWaveImpulse(
            -1f, 1f, 0f, 1.5f, new Vector3(0.15f, 0.98f, 0f).normalized, Vector3.zero, 500f, 50f, 1f, 0.02f);
        Check(crestImp.y > 200f && crestImp.x > 0f, "wave crest lifts hull upward and tilts along wave normal");

        // Wave trough (-1.5 m) dropping below hull must yield negative delta buoyancy
        Vector3 troughImp = WaveBuoyancyMath.ComputeDeltaWaveImpulse(
            -1f, 1f, 0f, -1.5f, Vector3.up, Vector3.zero, 500f, 50f, 1f, 0.02f);
        Check(troughImp.y < -200f, "wave trough reduces flat-water buoyancy so vessel dips into trough");

        // High-altitude part far above crest gets exact zero impulse
        Vector3 airImp = WaveBuoyancyMath.ComputeDeltaWaveImpulse(
            50f, 52f, 0f, 4f, Vector3.up, Vector3.zero, 500f, 50f, 1f, 0.02f);
        Check(airImp == Vector3.zero, "airborne part gets exact zero wave buoyancy impulse");
    }

    static void TestShipWakeSorter()
    {
        Shader shader = Shader.Find("Sprites/Default");
        Check(shader != null, "wake test shader available");
        if (shader == null) return;
        var wakeMat = new Material(shader) { renderQueue = 3000 };
        var solidMat = new Material(shader) { renderQueue = 2000 };
        var wake = new GameObject("WaterTrail");
        var solid = new GameObject("Hull");
        try
        {
            var wakeRen = wake.AddComponent<ParticleSystem>().GetComponent<ParticleSystemRenderer>();
            wakeRen.sharedMaterial = wakeMat;
            var solidRen = solid.AddComponent<ParticleSystem>().GetComponent<ParticleSystemRenderer>();
            solidRen.sharedMaterial = solidMat;

            var sorter = new ShipWakeSorter();
            Check(sorter.Track(wakeRen) && !sorter.Track(wakeRen), "wake tracked once");
            Check(!sorter.Track(solidRen), "already-opaque material left alone");
            Check(wakeRen.sharedMaterial != wakeMat && wakeRen.sharedMaterial.renderQueue == ShipWakeSorter.WakeQueue,
                "wake drawn before cloud pass (queue <= 2500)");
            Check(wakeMat.renderQueue == 3000, "shared stock material untouched");

            sorter.Prune();
            Check(sorter.Count == 1, "live wake kept by prune");
            sorter.Restore();
            Check(sorter.Count == 0 && wakeRen.sharedMaterial == wakeMat, "wake material restored");

            sorter.Track(wakeRen);
            wakeRen.sharedMaterial = solidMat; // game swapped the material
            sorter.Prune();
            Check(sorter.Count == 0 && wakeRen.sharedMaterial == solidMat, "prune drops replaced materials");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(wake);
            UnityEngine.Object.DestroyImmediate(solid);
            UnityEngine.Object.DestroyImmediate(wakeMat);
            UnityEngine.Object.DestroyImmediate(solidMat);
        }
    }

    static void TestStockShipWaveMotionMath()
    {
        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetTempest);
        cfg.Quality = WutheringTidesConfig.QualityHigh;
        var weather = new SeaWeatherInput { WindXZ = new Vector2(26f, 10f), StormIntensity = 1.35f, FromWutheringWinds = true };
        solver.Step(0.0, 0.0, 0f, cfg, weather);

        // Scan over wave phases to measure peak storm response of a 115 m Destroyer vs 260 m Carrier
        float maxCarrierPitch = 0f, maxCarrierRoll = 0f, maxCarrierHeave = 0f;
        float maxDestPitch = 0f, maxDestRoll = 0f, maxDestHeave = 0f;
        bool signsValid = true;

        for (int step = 0; step < 60; step++)
        {
            solver.Step(0.0, 0.0, 0.2f, cfg, weather);
            ShipWaveTarget car = ShipWaveMath.EvaluateHullTarget(solver, 0.0, 0.0, 30f, 260f, 52f, true, 1f);
            ShipWaveTarget dst = ShipWaveMath.EvaluateHullTarget(solver, 0.0, 0.0, 30f, 115f, 16f, false, 1f);

            maxCarrierPitch = Mathf.Max(maxCarrierPitch, Mathf.Abs(car.PitchXDeg));
            maxCarrierRoll = Mathf.Max(maxCarrierRoll, Mathf.Abs(car.RollZDeg));
            maxCarrierHeave = Mathf.Max(maxCarrierHeave, Mathf.Abs(car.HeaveMeters));

            maxDestPitch = Mathf.Max(maxDestPitch, Mathf.Abs(dst.PitchXDeg));
            maxDestRoll = Mathf.Max(maxDestRoll, Mathf.Abs(dst.RollZDeg));
            maxDestHeave = Mathf.Max(maxDestHeave, Mathf.Abs(dst.HeaveMeters));

            // Check bow/starboard rotation sign consistency directly against sampled wave heights
            float yawRad = 30f * Mathf.Deg2Rad;
            float fx = Mathf.Sin(yawRad), fz = Mathf.Cos(yawRad);
            float rx = fz, rz = -fx;
            float hBow = solver.SampleHeight(fx * (115f * 0.42f), fz * (115f * 0.42f));
            float hStern = solver.SampleHeight(-fx * (115f * 0.42f), -fz * (115f * 0.42f));
            float hStbd = solver.SampleHeight(rx * (16f * 0.42f), rz * (16f * 0.42f));
            float hPort = solver.SampleHeight(-rx * (16f * 0.42f), -rz * (16f * 0.42f));

            Quaternion localTilt = Quaternion.Euler(dst.PitchXDeg, 0f, dst.RollZDeg);
            if (Mathf.Abs(hBow - hStern) > 0.25f)
            {
                float bowY = (localTilt * Vector3.forward).y;
                if (Mathf.Sign(bowY) != Mathf.Sign(hBow - hStern)) signsValid = false;
            }
            if (Mathf.Abs(hStbd - hPort) > 0.15f)
            {
                float stbdY = (localTilt * Vector3.right).y;
                if (Mathf.Sign(stbdY) != Mathf.Sign(hStbd - hPort)) signsValid = false;
            }
        }

        Debug.Log("[WT TEST] Tempest Ship Peak -> Carrier(260m): heave=" + maxCarrierHeave.ToString("0.0") + "m pitch=" + maxCarrierPitch.ToString("0.0") + "deg roll=" + maxCarrierRoll.ToString("0.0")
            + "deg | Destroyer(115m): heave=" + maxDestHeave.ToString("0.0") + "m pitch=" + maxDestPitch.ToString("0.0") + "deg roll=" + maxDestRoll.ToString("0.0") + "deg");

        Check(signsValid, "ship pitch/roll Euler signs lift bow/starboard toward higher wave crest");
        Check(maxCarrierHeave > 0.7f && maxCarrierHeave < 2.2f && maxCarrierPitch > 0.8f && maxCarrierPitch <= 5.51f && maxCarrierRoll <= 7.51f,
            "carrier heaves & rolls steadily on taller Tempest swells within calmer landing caps");
        Check(maxDestPitch > maxCarrierPitch * 2.0f && maxDestRoll > maxCarrierRoll * 2.0f && maxDestRoll <= 22.01f,
            "smaller destroyer keeps full dramatic pitch & roll relative to calmer carrier");

        // Verify PD physics drive keeps world yaw angular velocity exact zero and drives toward target
        float vy;
        Vector3 angVel;
        ShipWaveMath.ComputeSmoothPhysicsDrive(
            0f, 3.0f, 0f, Quaternion.Euler(0f, 120f, 0f), 120f, -5f, 8f, Vector3.zero, true, 0.02f, out vy, out angVel);
        Check(vy > 0.1f && Mathf.Abs(angVel.y) < 1e-6f && angVel.sqrMagnitude > 1e-5f,
            "ship PD physics drive lifts toward targetY with pitch/roll angular velocity and zero yaw drift");
    }

    static void TestCpuPerformanceBudget()
    {
        var solver = new WaveFieldSolver();
        var cfg = WutheringTidesConfig.CreateDefault();
        cfg.ApplyPreset(WutheringTidesConfig.PresetTempest);
        cfg.Quality = WutheringTidesConfig.QualityHigh;
        var weather = new SeaWeatherInput { WindXZ = new Vector2(28f, -12f), StormIntensity = 1.35f, FromWutheringWinds = true };

        // Warmup
        for (int i = 0; i < 10; i++) solver.Step(i * 5.0, i * 2.0, 1f / 60f, cfg, weather);

        var sw = Stopwatch.StartNew();
        const int Frames = 1000;
        for (int i = 0; i < Frames; i++)
            solver.Step(i * 4.5, -i * 2.3, 1f / 60f, cfg, weather);
        sw.Stop();
        double avgStepUs = (sw.Elapsed.TotalMilliseconds * 1000.0) / Frames;

        sw.Restart();
        float sink = 0f;
        const int Samples = 2000;
        for (int i = 0; i < Samples; i++)
            sink += solver.SampleHeight(i * 3.1, i * 1.7);
        sw.Stop();
        double avgSampleUs = (sw.Elapsed.TotalMilliseconds * 1000.0) / Samples;

        Debug.Log("[WT TEST] CPU Perf (High 8-wave): Step=" + avgStepUs.ToString("0.00") + " us/frame, SampleHeight=" + avgSampleUs.ToString("0.00") + " us/call (sink=" + sink.ToString("0.0") + ")");
        Check(avgStepUs < 150.0, "WaveFieldSolver.Step stays well under 0.15 ms/frame");
        Check(avgSampleUs < 50.0, "WaveFieldSolver.SampleHeight stays well under 0.05 ms/call");
    }

    // Kit 1.8 VR tablet: tab, full menu on the screen, tab switching between two mods, Hide/Show, Dock, Close, teardown.
    static void TestVrModUiFullMenu()
    {
        const System.Reflection.BindingFlags Inst = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var camGo = new GameObject("VrTestCam");
        var cam = camGo.AddComponent<Camera>();
        cam.enabled = true;
        var wtAsm = typeof(WutheringTides).Assembly;
        var gameUiType = wtAsm.GetType("SgModUi.GameUi", true);
        var fVrOverride = gameUiType.GetField("VrOverrideForTests", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var fCamOverride = gameUiType.GetField("VrCameraOverrideForTests", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        fVrOverride.SetValue(null, (bool?)true);
        fCamOverride.SetValue(null, cam);

        var go = new GameObject("WT_VrUiTest");
        object win2 = null, btn2 = null;
        try
        {
            var wt = go.AddComponent<WutheringTides>();
            object win = typeof(WutheringTides).GetField("win", Inst).GetValue(wt);
            object btn = typeof(WutheringTides).GetField("btn", Inst).GetValue(wt);
            var cfg = (WutheringTidesConfig)typeof(WutheringTides).GetField("cfg", Inst).GetValue(wt);
            var mDraw = typeof(WutheringTides).GetMethod("DrawMenuWindow", Inst);
            var drawFn = (GUI.WindowFunction)Delegate.CreateDelegate(typeof(GUI.WindowFunction), wt, mDraw);
            var mBtnSync = btn.GetType().GetMethod("SyncVr");
            var mWinSync = win.GetType().GetMethod("SyncVr");
            var fOpen = win.GetType().GetField("Open");
            Func<object, string, bool, int> syncTab = (b, label, active) => (int)mBtnSync.Invoke(b, new object[] { true, label, true, active, 1f });
            Action<object, GUI.WindowFunction, int> syncWin = (w, fn, slot) => mWinSync.Invoke(w, new object[] { fn, true, 1f, slot });

            // 1. Tab (slot 8) on a new shared tablet, shown at the dock, mod list on the empty screen
            Check(syncTab(btn, "WT Auto", false) == 0, "VR tablet tab initializes cleanly");
            var root = GameObject.Find("SgModUi_VrTabletRoot");
            Check(root != null, "shared SgModUi_VrTabletRoot created");
            Transform tablet = root != null ? root.transform.Find("SgModUi_VrTablet") : null;
            Transform pill = root != null ? root.transform.Find("Pill") : null;
            Transform dock = root != null ? root.transform.Find("Dock") : null;
            Transform tab8 = tablet != null ? tablet.Find("Frame/Screen/Home/Directory/Viewport/Content/Tab_08") : null;
            Transform home = tablet != null ? tablet.Find("Frame/Screen/Home") : null;
            Check(tab8 != null && tab8.GetComponent<UnityEngine.UI.Button>() != null, "tab Tab_08 created on the tablet");
            Check(tablet != null && tablet.gameObject.activeSelf && pill != null && !pill.gameObject.activeSelf, "tablet starts shown (pill hidden)");
            Check(dock != null && (tablet.localPosition - dock.localPosition).sqrMagnitude < 1e-8f, "tablet starts at its dock pose");
            Check(home != null && home.gameObject.activeSelf, "mod list shown while no window is open");
            var frameCanvas = tablet.Find("Frame").GetComponent<Canvas>();
            Check(frameCanvas.renderMode == RenderMode.WorldSpace && Mathf.Abs(tablet.Find("Frame").lossyScale.x - 0.00048f) < 1e-6f,
                "tablet frame is a WorldSpace canvas at 0.48 mm per pixel");
            Vector3 eyeLocal = tablet.InverseTransformPoint(cam.transform.position);
            Check(eyeLocal.z < -0.1f, "tablet front faces the camera (eye local z " + eyeLocal.z.ToString("0.00") + ")");

            // Tap the tab while the window is closed -> Clicked
            tab8.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Check(syncTab(btn, "WT Auto", false) == 1, "tapping a closed mod's tab fires ScreenButton.Clicked");

            // 2. Open the full WutheringTides menu on the tablet screen
            float originalHeight = cfg.WaveHeightScale, originalFoam = cfg.FoamAmount;
            fOpen.SetValue(win, true);
            syncWin(win, drawFn, 8);
            syncWin(win, drawFn, 8);
            var winCanvas = tablet.Find("SgModUi_VrWin_57544944");
            Check(winCanvas != null && winCanvas.GetComponent<Canvas>() != null && winCanvas.GetComponent<Canvas>().renderMode == RenderMode.WorldSpace,
                "WutheringTides VR menu builds a WorldSpace canvas on the tablet");
            var winPanel = winCanvas != null ? winCanvas.Find("Panel") : null;
            Check(winPanel != null && winPanel.gameObject.activeSelf && !home.gameObject.activeSelf, "selected window fills the screen (mod list hidden)");
            var sliders = winCanvas.GetComponentsInChildren<UnityEngine.UI.Slider>(false);
            var buttons = winCanvas.GetComponentsInChildren<UnityEngine.UI.Button>(false);
            Check(sliders.Length >= 4 && buttons.Length >= 12,
                "WutheringTides VR full menu exposes sliders & buttons (" + sliders.Length + " sliders, " + buttons.Length + " buttons)");
            var winRt = winCanvas.GetComponent<RectTransform>();
            Check(Mathf.Abs(winRt.rect.width - 692f) < 0.5f && Mathf.Abs(winRt.rect.height - 522f) < 0.5f, "window canvas matches the 692x522 screen area");
            var footer = winPanel.Find("FooterArea");
            Check(footer != null && footer.gameObject.activeSelf, "footer row pinned below the scrolling body");

            Check(cfg.WaveHeightScale == originalHeight && cfg.FoamAmount == originalFoam, "opening the tablet preserves ocean controls");
            // 3. Slider drag updates the config
            float beforeHgt = cfg.WaveHeightScale;
            sliders[0].value = 155f;
            syncWin(win, drawFn, 8);
            Check(Mathf.Abs(cfg.WaveHeightScale - 155f) < 0.01f && !Mathf.Approximately(beforeHgt, cfg.WaveHeightScale),
                "VR slider drag updates WutheringTidesConfig.WaveHeightScale");

            // 4. A second mod (slot 9) on the same tablet: its tab sorts after Tab_08, opening it switches the screen
            var sbType = wtAsm.GetType("SgModUi.ScreenButton", true);
            var mwType = wtAsm.GetType("SgModUi.ModWindow", true);
            btn2 = Activator.CreateInstance(sbType, new object[] { 9 });
            win2 = Activator.CreateInstance(mwType, new object[] { 0x7E570009, "Second mod" });
            GUI.WindowFunction emptyFn = id => { };
            Check(syncTab(btn2, "Second", false) == 0, "second mod's tab joins the tablet");
            Transform tab9 = tablet.Find("Frame/Screen/Home/Directory/Viewport/Content/Tab_09");
            Check(tab9 != null && tab9.GetSiblingIndex() > tab8.GetSiblingIndex(), "tabs sorted by slot");
            var list = tablet.Find("Frame/ScrollKeys/List").GetComponent<UnityEngine.UI.Button>();
            list.onClick.Invoke();
            syncWin(win, drawFn, 8);
            Check(tab9.gameObject.activeInHierarchy && !winPanel.gameObject.activeInHierarchy,
                "LIST shows registered mods without closing settings");
            tab9.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Check(syncTab(btn2, "Second", false) == 1, "tapping the second tab asks to open its window");
            fOpen.SetValue(win2, true);
            syncWin(win2, emptyFn, 9);
            syncTab(btn, "WT Auto", true);
            syncWin(win, drawFn, 8);
            var win2Canvas = tablet.Find("SgModUi_VrWin_7E570009");
            Check(win2Canvas != null && win2Canvas.Find("Panel").gameObject.activeSelf && !winPanel.gameObject.activeSelf,
                "opening the second window shows it and hides WutheringTides' screen");
            Check(winCanvas.gameObject.activeSelf, "the unselected window stays open (canvas active, panel hidden)");
            list.onClick.Invoke();
            syncWin(win2, emptyFn, 9);
            Check(tab8.gameObject.activeInHierarchy, "LIST restores the first mod entry");
            tab8.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Check(syncTab(btn, "WT Auto", true) == 0, "tapping an open mod's tab only selects it (no toggle)");
            syncWin(win, drawFn, 8);
            syncWin(win2, emptyFn, 9);
            Check(winPanel.gameObject.activeSelf && !win2Canvas.Find("Panel").gameObject.activeSelf, "selecting Tab_08 brings WutheringTides back");

            // 5. Hide folds the tablet to the pill, the pill brings it back at the dock
            tablet.Find("Frame/Header/BtnHide").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            syncTab(btn, "WT Auto", true);
            Check(!tablet.gameObject.activeSelf && pill.gameObject.activeSelf, "Hide folds the tablet away and shows the MOD TABLET pill");
            tablet.localPosition += new Vector3(0.1f, 0.05f, 0f);
            pill.Find("BtnShow").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            syncTab(btn, "WT Auto", true);
            Check(tablet.gameObject.activeSelf && !pill.gameObject.activeSelf && (tablet.localPosition - dock.localPosition).sqrMagnitude < 1e-8f,
                "the pill shows the tablet again at the dock");

            // 6. Dock returns a moved tablet
            tablet.localPosition += new Vector3(-0.2f, 0.1f, 0.05f);
            tablet.localRotation = Quaternion.Euler(10f, 30f, 0f);
            tablet.Find("Frame/Header/BtnDock").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Check((tablet.localPosition - dock.localPosition).sqrMagnitude < 1e-8f && Quaternion.Angle(tablet.localRotation, dock.localRotation) < 0.01f,
                "Dock puts the tablet back");

            // 7. Footer Close closes the window; the screen falls back to the mod list
            UnityEngine.UI.Button closeBtn = null;
            foreach (var b in winCanvas.GetComponentsInChildren<UnityEngine.UI.Button>(false))
            {
                var txt = b.GetComponentInChildren<UnityEngine.UI.Text>();
                if (txt != null && txt.text == "Close") closeBtn = b;
            }
            Check(closeBtn != null, "VR footer has a Close button");
            closeBtn.onClick.Invoke();
            syncWin(win, drawFn, 8);
            syncTab(btn, "WT Auto", (bool)fOpen.GetValue(win));
            Check(!(bool)fOpen.GetValue(win) && !winCanvas.gameObject.activeSelf && home.gameObject.activeSelf,
                "Close shuts the window and shows the mod list");

            // 8. Clean VR teardown (the tablet goes when the last tab and window go)
            mwType.GetMethod("DestroyVr").Invoke(win2, null);
            sbType.GetMethod("DestroyVr").Invoke(btn2, null);
            Check(GameObject.Find("SgModUi_VrTabletRoot") != null, "tablet stays while another mod still uses it");
            win.GetType().GetMethod("DestroyVr").Invoke(win, null);
            btn.GetType().GetMethod("DestroyVr").Invoke(btn, null);
            Check(GameObject.Find("SgModUi_VrTabletRoot") == null, "VR tablet tears down cleanly");
        }
        finally
        {
            try
            {
                if (win2 != null) win2.GetType().GetMethod("DestroyVr").Invoke(win2, null);
                if (btn2 != null) btn2.GetType().GetMethod("DestroyVr").Invoke(btn2, null);
            }
            catch (Exception) { }
            var leftover = GameObject.Find("SgModUi_VrTabletRoot");
            if (leftover != null) UnityEngine.Object.DestroyImmediate(leftover);
            fVrOverride.SetValue(null, null);
            fCamOverride.SetValue(null, null);
            UnityEngine.Object.DestroyImmediate(go);
            UnityEngine.Object.DestroyImmediate(camGo);
        }
    }
}
