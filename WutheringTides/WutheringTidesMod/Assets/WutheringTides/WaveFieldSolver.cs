// WaveFieldSolver.cs - Deterministic multi-band Gerstner wave spectrum, Douglas sea-state model,
// double-precision floating-origin-safe phase advection, and synchronized CPU/GPU surface evaluation.
// Zero MonoBehaviour or scene dependencies so every equation can be verified in offline unit tests.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using UnityEngine;

public struct SeaWeatherInput
{
    public Vector2 WindXZ;          // Surface wind vector (m/s, direction wind blows TO)
    public float StormIntensity;    // 0..2 overall storm severity (1.0 = normal storm, 1.35 = Tempest)
    public float RainRate;          // 0..2 local rain intensity at sea surface
    public float LightningFlash;    // 0..1 transient lightning illumination below cloud deck
    public float CloudDarkness;     // 0..1 overhead storm darkening (0 clear .. 1 deep storm)
    public float SimTime;           // Simulation time (s)
    public bool FromWutheringWinds; // True when sourced from WutheringWinds (official or fallback)
    public bool UsingOfficialApi;   // True when sourced via WutheringWinds.TrySampleSeaWeather
}

public struct GerstnerWave
{
    public float DirX;          // Normalized horizontal propagation direction X
    public float DirZ;          // Normalized horizontal propagation direction Z
    public float Amplitude;     // Half wave height (m)
    public float Steepness;     // Horizontal crest pinching factor Q (0..1, safety-clamped)
    public float WaveNumber;    // k = 2*pi / wavelength (rad/m)
    public float AngularSpeed;  // omega = sqrt(g * k) (rad/s)
    public float Wavelength;    // lambda (m)
    public float LocalPhase;    // Phase at active mesh center in [0, 2*pi)
}

public class WaveFieldSolver
{
    public const int MaxWaves = 8;
    public const float Gravity = 9.81f;
    public const float KnotsToMps = 0.514444f;
    public const float MpsToKnots = 1.943844f;
    const double TwoPi = Math.PI * 2.0;

    // 8 canonical gravity-wave bands spanning towering open-ocean swells (245 m) down to steep wind chop (15 m).
    // Longer primary swells build dramatic storm troughs/crests and couple naturally with 120-300 m warships & carriers.
    static readonly float[] BaseWavelengths =
    {
        245f, 166f, 112f, 76f, 51f, 34f, 23f, 15.5f
    };

    // Relative angular offsets (deg) around dominant wind direction for realistic directional wave spreading.
    // Includes cross-swell components so waves build dramatic 3D peaks rather than parallel ridges.
    static readonly float[] AngleOffsetsDeg =
    {
        0f, -19f, 16f, -33f, 28f, -11f, 41f, -26f
    };

    // Relative amplitude weights across spectrum (primary swells carry heavy vertical heave, shorter waves add steep chop).
    static readonly float[] AmpWeights =
    {
        0.33f, 0.25f, 0.185f, 0.13f, 0.09f, 0.065f, 0.045f, 0.032f
    };

    // Relative steepness bias (shorter wind waves pitch steeper and break into whitecaps earlier).
    static readonly float[] SteepBias =
    {
        0.72f, 0.80f, 0.90f, 1.00f, 1.12f, 1.22f, 1.32f, 1.40f
    };

    readonly GerstnerWave[] waves = new GerstnerWave[MaxWaves];
    readonly double[] phaseAccum = new double[MaxWaves];
    readonly Vector4[] shaderWaveA = new Vector4[MaxWaves]; // (dirX, dirZ, amplitude, steepness)
    readonly Vector4[] shaderWaveB = new Vector4[MaxWaves]; // (waveNumber, localPhase, wavelength, speed)

    double centerAbsX;
    double centerAbsZ;
    bool hasCenter;
    bool initialized;

    // Smoothed physical sea state (oceans respond with realistic inertia instead of snapping)
    float smoothWindMps;
    float smoothWindToRad;
    float smoothSeaState;
    float smoothStormDarkness;
    float smoothRainRate;
    float smoothFlash;
    double rippleScrollU;
    double rippleScrollV;
    double foamScrollU;
    double foamScrollV;

    public int ActiveWaveCount { get; private set; }
    public float CurrentSeaState { get { return smoothSeaState; } }
    public float CurrentWindMps { get { return smoothWindMps; } }
    public float CurrentWindToRad { get { return smoothWindToRad; } }
    public float MaxWaveAmplitude { get; private set; }
    public float SignificantWaveHeight { get; private set; }
    public float CurrentFoamFactor { get; private set; }
    public float CurrentStormDarkness { get { return smoothStormDarkness; } }
    public float CurrentRainRate { get { return smoothRainRate; } }
    public float CurrentLightningFlash { get { return smoothFlash; } }
    public double CenterAbsX { get { return centerAbsX; } }
    public double CenterAbsZ { get { return centerAbsZ; } }
    public Vector4 RainFrame { get; private set; } // camera anchor modulo 256 m, drop phase
    public Vector4 RippleOffsets { get; private set; } // (nearU, nearV, farU, farV) in [0, 1)
    public Vector4 MacroOffsets { get; private set; }
    public Vector4 OffshoreOffsets { get; private set; }
    public Vector4 FoamOffsets { get; private set; }   // (foamU, foamV, windToX, windToZ)

    public Vector4[] ShaderWaveA { get { return shaderWaveA; } }
    public Vector4[] ShaderWaveB { get { return shaderWaveB; } }

    public WaveFieldSolver()
    {
        ActiveWaveCount = 6;
        for (int i = 0; i < MaxWaves; i++)
        {
            float wl = BaseWavelengths[i];
            float k = (float)(TwoPi / wl);
            waves[i].Wavelength = wl;
            waves[i].WaveNumber = k;
            waves[i].AngularSpeed = Mathf.Sqrt(Gravity * k);
            // Deterministic initial phase offsets so wave trains start de-correlated
            phaseAccum[i] = WrapTwoPi((i + 1) * 1.61803398875 * 2.13);
        }
    }

    public void Reset()
    {
        initialized = false;
        hasCenter = false;
        centerAbsX = 0.0;
        centerAbsZ = 0.0;
        smoothWindMps = 4f;
        smoothWindToRad = 70f * Mathf.Deg2Rad;
        smoothSeaState = 1.5f;
        smoothStormDarkness = 0f;
        smoothRainRate = 0f;
        smoothFlash = 0f;
        rippleScrollU = 0.0;
        rippleScrollV = 0.0;
        foamScrollU = 0.0;
        foamScrollV = 0.0;
        for (int i = 0; i < MaxWaves; i++)
            phaseAccum[i] = WrapTwoPi((i + 1) * 1.61803398875 * 2.13);
    }

    public static int WaveCountForQuality(int quality)
    {
        if (quality <= WutheringTidesConfig.QualityFast) return 4;
        if (quality >= WutheringTidesConfig.QualityHigh) return 8;
        return 6;
    }

    // Converts aviation FROM heading (deg) + speed (kt) to horizontal velocity (m/s, direction wind blows TO).
    public static Vector2 HeadingAndKnotsToWindXZ(float fromHeadingDeg, float speedKnots)
    {
        if (speedKnots <= 0.001f) return Vector2.zero;
        float toRad = (fromHeadingDeg + 180f) * Mathf.Deg2Rad;
        float mps = speedKnots * KnotsToMps;
        return new Vector2(Mathf.Sin(toRad) * mps, Mathf.Cos(toRad) * mps);
    }

    // Maps surface wind (m/s) + storm severity (0..2) to Douglas Sea State scale (0..8).
    public static float ComputeTargetSeaState(float windMps, float stormIntensity)
    {
        float windKts = Mathf.Max(0f, windMps * MpsToKnots);
        // Empirical open-ocean Beaufort/Douglas response:
        // 0 kt -> 0.5, 10 kt -> 2.1, 20 kt -> 3.8, 30 kt -> 5.2, 45 kt -> 6.8, 60+ kt -> 8.0
        float fromWind = 0.45f + 7.55f * Mathf.Pow(Mathf.Clamp01(windKts / 58f), 0.78f);
        float stormBoost = Mathf.Clamp01(stormIntensity) * 0.95f + Mathf.Max(0f, stormIntensity - 1f) * 1.25f;
        return Mathf.Clamp(fromWind + stormBoost * 0.65f, 0.25f, 8.0f);
    }

    // Maps Douglas Sea State (0..8) to significant wave height Hs (m, trough-to-crest average of top 1/3).
    // Tuned for bold, dramatic open-ocean swells while keeping Glassy seas calm.
    public static float SeaStateToSignificantHeight(float seaState)
    {
        float s = Mathf.Clamp(seaState, 0f, 8f);
        // SS 1: ~0.20 m, SS 3: ~1.37 m, SS 5: ~4.39 m, SS 6: ~6.8 m, SS 7: ~10.0 m, SS 8: ~13.9 m
        return 0.09f + 0.098f * s * s + 0.0148f * s * s * s;
    }

    // Resolves effective wind & sea inputs from config + external weather (WW or vanilla).
    public static void ResolveTargetWeather(
        WutheringTidesConfig cfg,
        SeaWeatherInput ext,
        out Vector2 targetWindXZ,
        out float targetSeaState,
        out float targetDarkness,
        out float targetRain,
        out float targetFlash)
    {
        if (cfg.Preset == WutheringTidesConfig.PresetAuto)
        {
            targetWindXZ = ext.WindXZ;
            if (!ext.FromWutheringWinds && targetWindXZ.sqrMagnitude < 0.04f)
                targetWindXZ = HeadingAndKnotsToWindXZ(cfg.ManualWindHeadingDeg, 6f);
            targetSeaState = ComputeTargetSeaState(targetWindXZ.magnitude, ext.StormIntensity);
            targetDarkness = Mathf.Clamp01(ext.CloudDarkness);
            targetRain = Mathf.Clamp(ext.RainRate, 0f, 2f);
            targetFlash = cfg.LightningSeaGlow ? Mathf.Clamp01(ext.LightningFlash) : 0f;
            return;
        }

        // Manual sea-state presets still pick up WW storm lighting/flash/rain if WW is active
        targetWindXZ = HeadingAndKnotsToWindXZ(cfg.ManualWindHeadingDeg, cfg.ManualWindKts);
        float presetStorm = 0f;
        switch (cfg.Preset)
        {
            case WutheringTidesConfig.PresetGlassy: targetSeaState = 0.8f; presetStorm = 0f; break;
            case WutheringTidesConfig.PresetModerate: targetSeaState = 3.0f; presetStorm = 0.15f; break;
            case WutheringTidesConfig.PresetRough: targetSeaState = 5.0f; presetStorm = 0.45f; break;
            case WutheringTidesConfig.PresetGale: targetSeaState = 6.5f; presetStorm = 0.85f; break;
            default: targetSeaState = 7.8f; presetStorm = 1.25f; break;
        }
        // Let manual wind slider refine the preset sea state cleanly
        float windDriven = ComputeTargetSeaState(targetWindXZ.magnitude, presetStorm);
        targetSeaState = Mathf.Lerp(targetSeaState, windDriven, 0.45f);
        targetDarkness = ext.FromWutheringWinds ? Mathf.Clamp01(ext.CloudDarkness) : Mathf.Clamp01(presetStorm * 0.45f);
        targetRain = ext.FromWutheringWinds ? Mathf.Clamp(ext.RainRate, 0f, 2f) : 0f;
        targetFlash = cfg.LightningSeaGlow ? Mathf.Clamp01(ext.LightningFlash) : 0f;
    }

    // Advances wave phases in double precision and updates the packed GPU wave arrays.
    // Call once per frame with the current camera/surface absolute XZ center in meters.
    public void Step(double absCenterX, double absCenterZ, float dt, WutheringTidesConfig cfg, SeaWeatherInput weather, bool paused = false)
    {
        if (cfg == null) return;
        dt = Mathf.Clamp(dt, 0f, 0.25f);
        ActiveWaveCount = WaveCountForQuality(cfg.Quality);

        Vector2 targetWindXZ;
        float targetSeaState, targetDark, targetRain, targetFlash;
        ResolveTargetWeather(cfg, weather, out targetWindXZ, out targetSeaState, out targetDark, out targetRain, out targetFlash);

        float targetWindMps = targetWindXZ.magnitude;
        float targetToRad = targetWindMps > 0.05f
            ? Mathf.Atan2(targetWindXZ.x, targetWindXZ.y)
            : smoothWindToRad;

        if (!initialized)
        {
            smoothWindMps = targetWindMps;
            smoothWindToRad = targetToRad;
            smoothSeaState = targetSeaState;
            smoothStormDarkness = targetDark;
            smoothRainRate = targetRain;
            smoothFlash = targetFlash;
            initialized = true;
        }
        else if (dt > 0f)
        {
            float oceanBlend = 1f - Mathf.Exp(-dt * 0.55f); // Smooth ~1.8 s swell inertia
            float lightBlend = 1f - Mathf.Exp(-dt * 4.5f);
            smoothWindMps = Mathf.Lerp(smoothWindMps, targetWindMps, oceanBlend);
            smoothWindToRad = LerpAngleRad(smoothWindToRad, targetToRad, oceanBlend * 0.65f);
            smoothSeaState = Mathf.Lerp(smoothSeaState, targetSeaState, oceanBlend);
            smoothStormDarkness = Mathf.Lerp(smoothStormDarkness, targetDark, lightBlend);
            smoothRainRate = Mathf.Lerp(smoothRainRate, targetRain, lightBlend);
        }
        // Paused preset changes can replace the sky while the wave phases are frozen.
        // An ordinary zero-dt PreCull pass must leave the smoothing intact.
        if (paused) smoothStormDarkness = targetDark;
        // Lightning flashes are instantaneous even on zero-dt PreCull syncs
        smoothFlash = targetFlash;

        // Compute horizontal movement of the active mesh center in double precision
        double deltaX = hasCenter ? (absCenterX - centerAbsX) : 0.0;
        double deltaZ = hasCenter ? (absCenterZ - centerAbsZ) : 0.0;
        centerAbsX = absCenterX;
        centerAbsZ = absCenterZ;
        hasCenter = true;

        float heightScale = cfg.WaveHeightScale * 0.01f;
        float chopScale = cfg.WaveChoppiness * 0.01f;
        float hs = SeaStateToSignificantHeight(smoothSeaState) * heightScale;
        SignificantWaveHeight = hs;

        // Total half-height budget distributed across active wave count so Fast/Balanced/High
        // maintain consistent overall wave height regardless of quality tier.
        float weightSum = 0f;
        for (int i = 0; i < ActiveWaveCount; i++) weightSum += AmpWeights[i];
        float invWeightSum = weightSum > 1e-5f ? (1f / weightSum) : 1f;

        // Total crest amplitude target (~0.62 * Hs peak across constructive wave trains)
        float totalAmpBudget = hs * 0.62f;

        // First compute raw amplitudes & steepness, then enforce mathematical non-folding invariant:
        // Sum_i (Q_i * k_i * A_i) <= MaxTotalSteepness (0.82) guarantees sharp crests with Jacobian > 0 everywhere!
        const float MaxTotalSteepness = 0.82f;
        float seaSteepFactor = Mathf.Lerp(0.20f, 0.84f, Mathf.Clamp01(smoothSeaState / 7.2f)) * chopScale;
        float rawSteepSum = 0f;
        float ampSum = 0f;

        for (int i = 0; i < MaxWaves; i++)
        {
            float ang = smoothWindToRad + AngleOffsetsDeg[i] * Mathf.Deg2Rad;
            float dx = Mathf.Sin(ang);
            float dz = Mathf.Cos(ang);
            waves[i].DirX = dx;
            waves[i].DirZ = dz;

            // Advance double-precision local phase at active mesh center:
            // phase(center) += (dir . deltaCenter) * k - omega * dt
            double dPhase = ((double)dx * deltaX + (double)dz * deltaZ) * waves[i].WaveNumber
                          - (double)waves[i].AngularSpeed * dt;
            phaseAccum[i] = WrapTwoPi(phaseAccum[i] + dPhase);
            waves[i].LocalPhase = (float)phaseAccum[i];

            if (i < ActiveWaveCount && totalAmpBudget > 0.0005f)
            {
                float a = totalAmpBudget * (AmpWeights[i] * invWeightSum);
                // Physical wave-breaking limit: individual wave steepness H/lambda <= ~1/8
                float maxPhysicalAmp = waves[i].Wavelength * 0.064f;
                if (a > maxPhysicalAmp) a = maxPhysicalAmp;

                waves[i].Amplitude = a;
                float qkA = Mathf.Clamp01(seaSteepFactor * SteepBias[i]) * a * waves[i].WaveNumber;
                rawSteepSum += qkA;
                ampSum += a;
            }
            else
            {
                waves[i].Amplitude = 0f;
                waves[i].Steepness = 0f;
            }
        }

        // Normalize steepness safely so waves never invert or fold into self-intersecting loops
        float steepNorm = rawSteepSum > MaxTotalSteepness ? (MaxTotalSteepness / rawSteepSum) : 1f;
        MaxWaveAmplitude = ampSum;

        for (int i = 0; i < MaxWaves; i++)
        {
            float a = waves[i].Amplitude;
            float k = waves[i].WaveNumber;
            float q = 0f;
            if (i < ActiveWaveCount && a > 1e-5f && k > 1e-5f)
            {
                float qkA = Mathf.Clamp01(seaSteepFactor * SteepBias[i]) * a * k * steepNorm;
                q = Mathf.Clamp(qkA / (k * a), 0f, 0.92f);
            }
            waves[i].Steepness = q;

            shaderWaveA[i] = new Vector4(waves[i].DirX, waves[i].DirZ, a, q);
            shaderWaveB[i] = new Vector4(k, waves[i].LocalPhase, waves[i].Wavelength, waves[i].AngularSpeed);
        }

        // Whitecap / foam intensity scales naturally with Beaufort sea state (starts above SS 2.5)
        float foamBase = Mathf.InverseLerp(2.1f, 7.2f, smoothSeaState);
        CurrentFoamFactor = Mathf.Clamp(foamBase * (cfg.FoamAmount * 0.01f), 0f, 2.2f);

        // Advance floating-origin-safe detail ripple & foam UV scrolls in double precision
        float windToX = Mathf.Sin(smoothWindToRad);
        float windToZ = Mathf.Cos(smoothWindToRad);
        float rippleSpeed = 0.032f + Mathf.Clamp(smoothWindMps, 0f, 35f) * 0.0045f;
        rippleScrollU = Wrap01(rippleScrollU - (double)windToX * rippleSpeed * dt);
        rippleScrollV = Wrap01(rippleScrollV - (double)windToZ * rippleSpeed * dt);
        foamScrollU = Wrap01(foamScrollU - (double)windToX * (rippleSpeed * 0.42f) * dt);
        foamScrollV = Wrap01(foamScrollV - (double)windToZ * (rippleSpeed * 0.42f) * dt);

        // Add fractional world-anchor offset so detail textures stay world-locked across camera movement
        const double NearTileInv = 1.0 / 26.0;
        const double FarTileInv = 1.0 / 112.0;
        const double FoamTileInv = 1.0 / 22.0;
        float nearU = (float)Wrap01(centerAbsX * NearTileInv + rippleScrollU);
        float nearV = (float)Wrap01(centerAbsZ * NearTileInv + rippleScrollV);
        float farU = (float)Wrap01((centerAbsX * 0.8 - centerAbsZ * 0.6) * FarTileInv + rippleScrollV);
        float farV = (float)Wrap01((centerAbsX * 0.6 + centerAbsZ * 0.8) * FarTileInv - rippleScrollU);
        float foamU = (float)Wrap01(centerAbsX * FoamTileInv + foamScrollU);
        float foamV = (float)Wrap01(centerAbsZ * FoamTileInv + foamScrollV);

        // Keep the impact pattern fixed in world space even during camera cuts.
        RainFrame = new Vector4((float)(centerAbsX % 256.0), (float)(centerAbsZ % 256.0),
            Mathf.Repeat(weather.SimTime * 1.5f, 256f), 0f);
        // Rotate the absolute anchor exactly as the shader rotates its local coordinates.
        MacroOffsets = new Vector4(
            (float)Wrap01((-centerAbsX * 0.52 + centerAbsZ * 0.85) / 420.0),
            (float)Wrap01((centerAbsX * 0.85 + centerAbsZ * 0.52) / 420.0),
            (float)Wrap01((centerAbsX * 0.94 + centerAbsZ * 0.34) / 1570.0),
            (float)Wrap01((centerAbsZ * 0.94 - centerAbsX * 0.34) / 1570.0));
        OffshoreOffsets = new Vector4(
            (float)Wrap01(centerAbsX / 6300.0), (float)Wrap01(centerAbsZ / 6300.0),
            (float)Wrap01((centerAbsX * 0.72 - centerAbsZ * 0.69) / 2950.0),
            (float)Wrap01((centerAbsZ * 0.72 + centerAbsX * 0.69) / 2950.0));
        RippleOffsets = new Vector4(nearU, nearV, farU, farV);
        FoamOffsets = new Vector4(foamU, foamV, windToX, windToZ);
    }

    // Evaluates exact displaced Gerstner wave height & surface normal at an absolute world XZ position.
    // Uses 1 fixed-point inversion step to account for Gerstner horizontal crest shift.
    public void SampleSurface(double absX, double absZ, out float heightMeters, out Vector3 normal)
    {
        float localX = (float)(absX - centerAbsX);
        float localZ = (float)(absZ - centerAbsZ);

        // Pass 1: estimate horizontal Gerstner displacement at query point
        float dispX = 0f, dispZ = 0f;
        int count = ActiveWaveCount;
        for (int i = 0; i < count; i++)
        {
            GerstnerWave w = waves[i];
            if (w.Amplitude <= 1e-5f) continue;
            float theta = (w.DirX * localX + w.DirZ * localZ) * w.WaveNumber + w.LocalPhase;
            float c = Mathf.Cos(theta);
            float qa = w.Steepness * w.Amplitude;
            dispX += w.DirX * qa * c;
            dispZ += w.DirZ * qa * c;
        }

        // Pass 2: evaluate displaced height & analytic surface normal at pre-image (local - disp)
        float qx = localX - dispX;
        float qz = localZ - dispZ;
        float h = 0f;
        float dYdX = 0f;
        float dYdZ = 0f;
        float dXdX = 1f;
        float dZdZ = 1f;

        for (int i = 0; i < count; i++)
        {
            GerstnerWave w = waves[i];
            if (w.Amplitude <= 1e-5f) continue;
            float theta = (w.DirX * qx + w.DirZ * qz) * w.WaveNumber + w.LocalPhase;
            float s = Mathf.Sin(theta);
            float c = Mathf.Cos(theta);
            float ka = w.WaveNumber * w.Amplitude;
            float qka = w.Steepness * ka;

            h += w.Amplitude * s;
            dYdX += w.DirX * ka * c;
            dYdZ += w.DirZ * ka * c;
            dXdX -= w.DirX * w.DirX * qka * s;
            dZdZ -= w.DirZ * w.DirZ * qka * s;
        }

        heightMeters = h;
        // Normal from partial derivatives of displaced surface
        float nx = -dYdX * Mathf.Max(0.25f, dZdZ);
        float ny = Mathf.Max(0.25f, dXdX * dZdZ);
        float nz = -dYdZ * Mathf.Max(0.25f, dXdX);
        normal = new Vector3(nx, ny, nz).normalized;
    }

    public float SampleHeight(double absX, double absZ)
    {
        float h;
        Vector3 n;
        SampleSurface(absX, absZ, out h, out n);
        return h;
    }

    // Evaluates the exact GPU vertex displacement (un-inverted parametric Gerstner) at mesh-local XZ.
    // Exposed for deterministic CPU-vs-GPU verification tests.
    public Vector3 EvaluateParametricDisplacement(float localX, float localZ, float cellSizeMeters, out float jacobian)
    {
        float dx = 0f, dy = 0f, dz = 0f;
        float jac = 0f;
        int count = ActiveWaveCount;
        for (int i = 0; i < count; i++)
        {
            GerstnerWave w = waves[i];
            if (w.Amplitude <= 1e-5f) continue;
            float att = cellSizeMeters > 0f
                ? Mathf.Clamp01((w.Wavelength - cellSizeMeters * 1.4f) / Mathf.Max(1f, cellSizeMeters * 2.0f))
                : 1f;
            if (att <= 0.001f) continue;
            float a = w.Amplitude * att;
            float theta = (w.DirX * localX + w.DirZ * localZ) * w.WaveNumber + w.LocalPhase;
            float s = Mathf.Sin(theta);
            float c = Mathf.Cos(theta);
            float qa = w.Steepness * a;

            dx += w.DirX * qa * c;
            dz += w.DirZ * qa * c;
            dy += a * s;
            jac += w.Steepness * w.WaveNumber * a * s;
        }
        jacobian = jac;
        return new Vector3(dx, dy, dz);
    }

    public GerstnerWave GetWave(int index)
    {
        return waves[Mathf.Clamp(index, 0, MaxWaves - 1)];
    }

    // Computes total steepness invariant Sum(Q_i * k_i * A_i) across active waves.
    public float ComputeTotalSteepnessSum()
    {
        float sum = 0f;
        for (int i = 0; i < ActiveWaveCount; i++)
            sum += waves[i].Steepness * waves[i].WaveNumber * waves[i].Amplitude;
        return sum;
    }

    static double WrapTwoPi(double x)
    {
        double r = x % TwoPi;
        return r < 0.0 ? r + TwoPi : r;
    }

    static double Wrap01(double x)
    {
        double r = x - Math.Floor(x);
        return r < 0.0 ? r + 1.0 : r;
    }

    static float LerpAngleRad(float a, float b, float t)
    {
        float diff = Mathf.Repeat(b - a + Mathf.PI, Mathf.PI * 2f) - Mathf.PI;
        return a + diff * Mathf.Clamp01(t);
    }
}
