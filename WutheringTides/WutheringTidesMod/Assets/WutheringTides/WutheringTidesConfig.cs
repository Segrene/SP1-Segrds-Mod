// WutheringTidesConfig.cs - Settings, sea-state presets, and cfg serialization for WutheringTides.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using SgModUi;

public class WutheringTidesConfig
{
    public const int PresetAuto = 0;
    public const int PresetGlassy = 1;
    public const int PresetModerate = 2;
    public const int PresetRough = 3;
    public const int PresetGale = 4;
    public const int PresetTempest = 5;

    public static readonly string[] PresetNames =
    {
        "Auto", "Glassy", "Moderate", "Rough", "Gale", "Tempest"
    };

    public static readonly string[] ShortPresetLabels =
    {
        "Auto", "Glassy", "Mod", "Rough", "Gale", "Tempest"
    };

    public const int QualityFast = 0;
    public const int QualityBalanced = 1;
    public const int QualityHigh = 2;

    public static readonly string[] QualityNames = { "Fast", "Balanced", "High" };

    // Master
    public bool Enabled = true;
    public int Preset = PresetAuto;
    public int Quality = QualityBalanced;
    public bool LinkWutheringWinds = true;

    // Ocean appearance & wave tuning
    public float WaveHeightScale = 100f;       // 0..200 %
    public float WaveChoppiness = 100f;        // 0..150 %
    public float FoamAmount = 100f;            // 0..200 %
    public float ReflectionStrength = 100f;    // 0..150 %
    public bool LightningSeaGlow = true;
    public bool RainRipples = true;
    public bool SkyReflectionProbe = true;

    // Manual wind controls (used when Preset != Auto, or when no external wind is active)
    public float ManualWindKts = 16f;          // 0..80 kt
    public float ManualWindHeadingDeg = 250f;  // 0..355 deg (direction wind blows FROM, aviation convention)

    // Lightweight near-surface wave buoyancy & stock warship/carrier wave motion
    public bool WaveBuoyancy = true;
    public float BuoyancyStrength = 100f;      // 0..200 %
    public bool ShipWaveMotion = true;         // Heave/pitch/roll SP1 stock carriers & destroyers on waves
    public float ShipMotionStrength = 50f;     // 0..200 %, half strength by default (deck landings untested)

    // UI & hotkeys (ModUi Kit 1.5, left bar slot 8)
    public bool ShowButton = true;
    public Vector2 ButtonPos = new Vector2(-1f, -1f);
    public float UiScale = 0f;                 // 0 = auto
    public KeyCode KeyButton = KeyCode.Insert;
    public KeyCode KeyMenu = KeyCode.None;
    public KeyCode KeyToggle = KeyCode.None;

    public static WutheringTidesConfig CreateDefault()
    {
        var c = new WutheringTidesConfig();
        c.ApplyPreset(PresetAuto);
        return c;
    }

    public WutheringTidesConfig Clone()
    {
        return (WutheringTidesConfig)MemberwiseClone();
    }

    public void ApplyPreset(int presetIndex)
    {
        Preset = Mathf.Clamp(presetIndex, PresetAuto, PresetTempest);
        switch (Preset)
        {
            case PresetAuto:
                LinkWutheringWinds = true;
                WaveHeightScale = 100f;
                WaveChoppiness = 100f;
                FoamAmount = 100f;
                ReflectionStrength = 100f;
                break;

            case PresetGlassy:
                ManualWindKts = 4f;
                WaveHeightScale = 60f;
                WaveChoppiness = 45f;
                FoamAmount = 20f;
                ReflectionStrength = 120f;
                break;

            case PresetModerate:
                ManualWindKts = 15f;
                WaveHeightScale = 95f;
                WaveChoppiness = 85f;
                FoamAmount = 85f;
                ReflectionStrength = 105f;
                break;

            case PresetRough:
                ManualWindKts = 28f;
                WaveHeightScale = 110f;
                WaveChoppiness = 105f;
                FoamAmount = 115f;
                ReflectionStrength = 95f;
                break;

            case PresetGale:
                ManualWindKts = 42f;
                WaveHeightScale = 125f;
                WaveChoppiness = 120f;
                FoamAmount = 140f;
                ReflectionStrength = 85f;
                break;

            case PresetTempest:
                ManualWindKts = 60f;
                WaveHeightScale = 145f;
                WaveChoppiness = 135f;
                FoamAmount = 165f;
                ReflectionStrength = 75f;
                break;
        }
        Clamp();
    }

    public void Clamp()
    {
        Preset = Mathf.Clamp(Preset, PresetAuto, PresetTempest);
        Quality = Mathf.Clamp(Quality, QualityFast, QualityHigh);
        WaveHeightScale = Mathf.Clamp(WaveHeightScale, 0f, 200f);
        WaveChoppiness = Mathf.Clamp(WaveChoppiness, 0f, 150f);
        FoamAmount = Mathf.Clamp(FoamAmount, 0f, 200f);
        ReflectionStrength = Mathf.Clamp(ReflectionStrength, 0f, 150f);
        ManualWindKts = Mathf.Clamp(ManualWindKts, 0f, 80f);
        ManualWindHeadingDeg = Mathf.Repeat(ManualWindHeadingDeg, 360f);
        BuoyancyStrength = Mathf.Clamp(BuoyancyStrength, 0f, 200f);
        ShipMotionStrength = Mathf.Clamp(ShipMotionStrength, 0f, 200f);
        if (UiScale > 0f) UiScale = Mathf.Clamp(UiScale, 0.5f, 4f);
        else UiScale = 0f;
    }

    public string Serialize(string version)
    {
        var sb = new StringBuilder(1600);
        var ic = CultureInfo.InvariantCulture;
        sb.AppendLine("# WutheringTides " + version + " settings. Edit and save; changes apply within 1 second.");
        Cfg.Line(sb, "enabled", Cfg.Bs(Enabled), "mod on/off");
        Cfg.Line(sb, "uiscale", Cfg.Fs(UiScale), "menu size, 0 = auto");
        Cfg.Line(sb, "button", Cfg.Bs(ShowButton), "on-screen button (Insert hides/shows all mod buttons)");
        Cfg.Line(sb, "buttonpos", Cfg.V2s(ButtonPos), "screen fraction, -1, -1 = default slot 8");
        Cfg.Line(sb, "key_button", KeyButton.ToString(), "toggle on-screen button");
        Cfg.Line(sb, "key_menu", KeyMenu.ToString(), "toggle WutheringTides window");
        Cfg.Line(sb, "key_toggle", KeyToggle.ToString(), "toggle ocean waves on/off");
        sb.AppendLine("# ---- Ocean & Performance ----");
        Cfg.Line(sb, "preset", PresetNames[Preset], "Auto | Glassy | Moderate | Rough | Gale | Tempest");
        Cfg.Line(sb, "quality", QualityNames[Quality], "Fast | Balanced | High");
        Cfg.Line(sb, "link_wutheringwinds", Cfg.Bs(LinkWutheringWinds), "automatically drive sea state from WutheringWinds in Auto mode");
        Cfg.Line(sb, "sky_reflection_probe", Cfg.Bs(SkyReflectionProbe), "sample TOD_Sky reflection cubemap (off = pure analytic sky reflection)");
        Cfg.Line(sb, "wave_height", WaveHeightScale.ToString("0.#", ic), "wave height scale % (0..200)");
        Cfg.Line(sb, "wave_choppiness", WaveChoppiness.ToString("0.#", ic), "Gerstner crest steepness % (0..150)");
        Cfg.Line(sb, "foam_amount", FoamAmount.ToString("0.#", ic), "whitecaps and wind foam streaks % (0..200)");
        Cfg.Line(sb, "reflection_strength", ReflectionStrength.ToString("0.#", ic), "sky and probe reflection intensity % (0..150)");
        Cfg.Line(sb, "lightning_sea_glow", Cfg.Bs(LightningSeaGlow), "reflect WutheringWinds lightning flashes on wave crests");
        Cfg.Line(sb, "rain_ripples", Cfg.Bs(RainRipples), "high-frequency rain surface ripples when raining");
        sb.AppendLine("# ---- Manual Wind (non-Auto presets) ----");
        Cfg.Line(sb, "manual_wind_kts", ManualWindKts.ToString("0.#", ic), "manual surface wind speed in knots (0..80)");
        Cfg.Line(sb, "manual_wind_heading", ManualWindHeadingDeg.ToString("0.#", ic), "direction wind blows FROM in degrees (0..360)");
        sb.AppendLine("# ---- Near-Surface Buoyancy & Stock Ships ----");
        Cfg.Line(sb, "wave_buoyancy", Cfg.Bs(WaveBuoyancy), "apply wave height buoyancy to vessels near sea level (0 cost in flight)");
        Cfg.Line(sb, "buoyancy_strength", BuoyancyStrength.ToString("0.#", ic), "wave buoyancy response % (0..200)");
        Cfg.Line(sb, "ship_wave_motion", Cfg.Bs(ShipWaveMotion), "pitch, roll, and heave stock carriers and destroyers on ocean swells");
        Cfg.Line(sb, "ship_motion_strength", ShipMotionStrength.ToString("0.#", ic), "stock carrier/warship wave motion strength % (0..200)");
        return sb.ToString();
    }

    public static WutheringTidesConfig Parse(string text)
    {
        var c = CreateDefault();
        if (string.IsNullOrEmpty(text)) return c;

        // First pass: detect preset so explicit overrides win afterward
        string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            string k, v;
            if (!Cfg.Split(lines[i], out k, out v)) continue;
            if (k == "preset")
            {
                int idx = ParseNamedOrInt(v, PresetNames, c.Preset);
                c.ApplyPreset(idx);
                break;
            }
        }

        // Second pass: apply all explicit values
        for (int i = 0; i < lines.Length; i++)
        {
            string k, v;
            if (!Cfg.Split(lines[i], out k, out v)) continue;
            switch (k)
            {
                case "enabled": c.Enabled = SafeBool(v, c.Enabled); break;
                case "uiscale": c.UiScale = SafeFloat(v, c.UiScale); break;
                case "button": c.ShowButton = SafeBool(v, c.ShowButton); break;
                case "buttonpos": c.ButtonPos = SafeButtonPos(v, c.ButtonPos); break;
                case "key_button": c.KeyButton = SafeKey(v, c.KeyButton); break;
                case "key_menu": c.KeyMenu = SafeKey(v, c.KeyMenu); break;
                case "key_toggle": c.KeyToggle = SafeKey(v, c.KeyToggle); break;

                case "preset": c.Preset = ParseNamedOrInt(v, PresetNames, c.Preset); break;
                case "quality": c.Quality = ParseNamedOrInt(v, QualityNames, c.Quality); break;
                case "link_wutheringwinds": c.LinkWutheringWinds = SafeBool(v, c.LinkWutheringWinds); break;
                case "sky_reflection_probe": c.SkyReflectionProbe = SafeBool(v, c.SkyReflectionProbe); break;
                case "wave_height": c.WaveHeightScale = SafeFloat(v, c.WaveHeightScale); break;
                case "wave_choppiness": c.WaveChoppiness = SafeFloat(v, c.WaveChoppiness); break;
                case "foam_amount": c.FoamAmount = SafeFloat(v, c.FoamAmount); break;
                case "reflection_strength": c.ReflectionStrength = SafeFloat(v, c.ReflectionStrength); break;
                case "lightning_sea_glow": c.LightningSeaGlow = SafeBool(v, c.LightningSeaGlow); break;
                case "rain_ripples": c.RainRipples = SafeBool(v, c.RainRipples); break;

                case "manual_wind_kts": c.ManualWindKts = SafeFloat(v, c.ManualWindKts); break;
                case "manual_wind_heading": c.ManualWindHeadingDeg = SafeFloat(v, c.ManualWindHeadingDeg); break;

                case "wave_buoyancy": c.WaveBuoyancy = SafeBool(v, c.WaveBuoyancy); break;
                case "buoyancy_strength": c.BuoyancyStrength = SafeFloat(v, c.BuoyancyStrength); break;
                case "ship_wave_motion": c.ShipWaveMotion = SafeBool(v, c.ShipWaveMotion); break;
                case "ship_motion_strength": c.ShipMotionStrength = SafeFloat(v, c.ShipMotionStrength); break;
            }
        }

        c.Clamp();
        return c;
    }

    static bool SafeBool(string v, bool fallback)
    {
        if (string.IsNullOrEmpty(v)) return fallback;
        string s = v.Trim().ToLowerInvariant();
        if (s == "true" || s == "1" || s == "yes" || s == "on") return true;
        if (s == "false" || s == "0" || s == "no" || s == "off") return false;
        return fallback;
    }

    static float SafeFloat(string v, float fallback)
    {
        if (string.IsNullOrEmpty(v)) return fallback;
        try { return Cfg.F(v); } catch (Exception) { return fallback; }
    }

    static Vector2 SafeButtonPos(string v, Vector2 fallback)
    {
        if (string.IsNullOrEmpty(v)) return fallback;
        try { return Cfg.ButtonPos(v); } catch (Exception) { return fallback; }
    }

    static KeyCode SafeKey(string v, KeyCode fallback)
    {
        if (string.IsNullOrEmpty(v)) return fallback;
        try { return Keys.Parse(v); } catch (Exception) { return fallback; }
    }

    static int ParseNamedOrInt(string raw, string[] names, int fallback)
    {
        if (string.IsNullOrEmpty(raw)) return fallback;
        for (int i = 0; i < names.Length; i++)
        {
            if (string.Equals(raw, names[i], StringComparison.OrdinalIgnoreCase)) return i;
        }
        int parsed;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            return Mathf.Clamp(parsed, 0, names.Length - 1);
        return fallback;
    }
}
