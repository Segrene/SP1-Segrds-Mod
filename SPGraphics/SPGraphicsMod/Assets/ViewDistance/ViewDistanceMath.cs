// ViewDistanceMath.cs - Pure math, clamping, and formatting helpers for ViewDistance (SP1).
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Globalization;
using UnityEngine;

public static class ViewDistanceMath
{
    public const float MinPercent = 10f;
    public const float MaxPercent = 10000f;
    public const float OptimalPercent = 500f;
    public const float OptimalFogPercent = -1f;

    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    public static bool Same(float a, float b)
    {
        if (float.IsNaN(a) || float.IsNaN(b) || float.IsInfinity(a) || float.IsInfinity(b)) return false;
        return Mathf.Abs(a - b) <= Mathf.Max(1e-10f, 1e-5f * Mathf.Max(Mathf.Abs(a), Mathf.Abs(b)));
    }

    public static float ParseFinite(string text)
    {
        float v = float.Parse((text ?? "").Trim(), NumberStyles.Float, IC);
        if (float.IsNaN(v) || float.IsInfinity(v)) throw new FormatException("Non-finite value");
        return v;
    }

    public static float ParsePercent(string text)
    {
        return ParseFinite((text ?? "").Trim().TrimEnd('%'));
    }

    public static float ParseFogPercent(string text)
    {
        string trimmed = (text ?? "").Trim();
        if (trimmed.Equals("same", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return -1f;
        if (trimmed.Equals("off", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("clear", StringComparison.OrdinalIgnoreCase))
            return 0f;
        float v = ParsePercent(trimmed);
        if (v < 0f) return -1f;
        if (v == 0f) return 0f;
        return Mathf.Clamp(v, MinPercent, MaxPercent);
    }

    public static string FormatFogPercentCfg(float fogPercent)
    {
        if (fogPercent < 0f) return "-1";
        if (fogPercent == 0f) return "0";
        return FormatPct(fogPercent);
    }

    public static string FormatPct(float p)
    {
        return p.ToString("0.#", IC);
    }

    public static float RoundPct(float p)
    {
        return p < 100f ? Mathf.Round(p) : Mathf.Round(p / 5f) * 5f;
    }

    public static float EffectiveFactor(bool modEnabled, float percent)
    {
        return modEnabled ? Mathf.Clamp(percent, MinPercent, MaxPercent) / 100f : 1f;
    }

    public static float EffectiveFogDensityMultiplier(bool modEnabled, bool doFog, float percent, float fogPercent)
    {
        if (!modEnabled || !doFog) return 1f;
        if (fogPercent == 0f) return 0f;
        float visPct = fogPercent > 0f ? fogPercent : percent;
        float visFactor = Mathf.Clamp(visPct, MinPercent, MaxPercent) / 100f;
        return 1f / visFactor;
    }

    public static float EffectiveFogDistanceScale(bool modEnabled, bool doFog, float percent, float fogPercent)
    {
        float mult = EffectiveFogDensityMultiplier(modEnabled, doFog, percent, fogPercent);
        return mult <= 0f ? 100f : 1f / mult;
    }

    public static float ComputeCameraFarClip(
        float baseFar,
        float nearClip,
        float factor,
        bool modEnabled,
        bool doCamera,
        float maxFar,
        float minFarFloor)
    {
        if (!modEnabled || !doCamera) return baseFar;
        float target = baseFar * factor;
        if (factor > 1f && maxFar > 0f)
            target = Mathf.Min(target, Mathf.Max(maxFar, baseFar));
        if (factor < 1f)
        {
            float floor = Mathf.Min(baseFar, Mathf.Max(minFarFloor, nearClip * 100f));
            target = Mathf.Max(target, floor);
        }
        return target;
    }

    public static void ComputeProximitySquared(
        float baseSyncSq,
        float baseAsyncSq,
        float baseUnloadSq,
        float factor,
        bool modEnabled,
        bool doProximity,
        bool isTerrain,
        bool isExcluded,
        float maxLoadMeters,
        float minUnloadFloorMeters,
        out float syncSq,
        out float asyncSq,
        out float unloadSq)
    {
        float effective = (modEnabled && doProximity) ? factor : 1f;
        if (isTerrain && effective < 1f) effective = 1f;
        if (isExcluded && effective > 1f) effective = 1f;

        float sqFactor = effective * effective;
        float maxBaseSq = Mathf.Max(baseUnloadSq, Mathf.Max(baseAsyncSq, baseSyncSq));
        if (sqFactor > 1f && maxLoadMeters > 0f && maxBaseSq > 0f)
        {
            float maxSq = maxLoadMeters * maxLoadMeters;
            if (maxBaseSq * sqFactor > maxSq)
                sqFactor = Mathf.Max(1f, maxSq / maxBaseSq);
        }
        else if (sqFactor < 1f && minUnloadFloorMeters > 0f && baseUnloadSq > 0f)
        {
            float minSq = minUnloadFloorMeters * minUnloadFloorMeters;
            if (baseUnloadSq * sqFactor < minSq)
                sqFactor = Mathf.Min(1f, minSq / baseUnloadSq);
        }

        syncSq = baseSyncSq * sqFactor;
        asyncSq = baseAsyncSq * sqFactor;
        unloadSq = baseUnloadSq * sqFactor;
    }

    public static string ButtonLabel(bool modEnabled, float percent, float fogPercent, bool doFog)
    {
        if (!modEnabled) return "SPG off";
        if (doFog && fogPercent == 0f && Mathf.Approximately(percent, 100f)) return "SPG Clear";
        string suffix = (doFog && fogPercent >= 0f) ? "*" : "";
        return "SPG " + FormatPct(percent) + "%" + suffix;
    }
}
