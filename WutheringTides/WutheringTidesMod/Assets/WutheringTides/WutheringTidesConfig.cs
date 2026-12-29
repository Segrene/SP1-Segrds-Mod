// WutheringTidesConfig.cs - Settings, sea-state presets, and cfg serialization for WutheringTides.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using SgModUi;

public class WutheringTidesConfig : LightingProfile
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

    public static readonly string[] QualityNames = { "Fast", "Balanced", "High", "Ultra" };

    // Master
    public bool Enabled = true;
    public int Preset = PresetAuto;
    public bool LinkWutheringWinds = true;

    // Ocean appearance & wave tuning
    public float WaveHeightScale = 100f;       // 0..200 %
    public float WaveChoppiness = 100f;        // 0..150 %
    public float FoamAmount = 100f;            // 0..200 %
    public bool LightningSeaGlow = true;
    public bool RainRipples = true;
    public static readonly string[] RayModes = { "Off", "Low", "High", "Ultra" };
    public bool ScreenReflections = true;
    public bool CloudMirror = true;
    public bool LocalGlints = true;
    public float Roughness = 100f;
    public float CausticsStrength = 70f;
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
        Quality = Mathf.Clamp(Quality, QualityFast, QualityUltra);
        WaveHeightScale = Mathf.Clamp(WaveHeightScale, 0f, 200f);
        WaveChoppiness = Mathf.Clamp(WaveChoppiness, 0f, 150f);
        FoamAmount = Mathf.Clamp(FoamAmount, 0f, 200f);
        RayQuality = Mathf.Clamp(RayQuality, 0, RayModes.Length - 1);
        SurfaceRange = Mathf.Clamp(SurfaceRange, 10f, 100f);
        Roughness = Mathf.Clamp(Roughness, 0f, 200f);
        CausticsStrength = Mathf.Clamp(CausticsStrength, 0f, 150f);
        RayBounce = Mathf.Clamp(RayBounce, 0f, 200f);
        RayOcclusion = Mathf.Clamp(RayOcclusion, 0f, 100f);
        RaySun = Mathf.Clamp(RaySun, 0f, 100f);
        RayRange = Mathf.Clamp(RayRange, 200f, 2400f);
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
        Cfg.Line(sb, "quality", QualityNames[Quality], "Fast | Balanced | High | Ultra (desktop screen reflections, stereo surface in VR)");
        Cfg.Line(sb, "link_wutheringwinds", Cfg.Bs(LinkWutheringWinds), "automatically drive sea state from WutheringWinds in Auto mode");
        Cfg.Line(sb, "terrain_rtgi", RayModes[RayQuality], "SPGraphics + desktop Ultra, terrain bounce and shadows (Off | Low | High | Ultra)");
        Cfg.Line(sb, "prefer_dxr", Cfg.Bs(PreferDXR), "SPGraphics can use DX12 hardware rays or heightfield lighting");
        Cfg.Line(sb, "dxr_reflections", Cfg.Bs(RayReflections), "Ultra + prefer_dxr, trace off-screen meshes even when terrain_rtgi is Off");
        Cfg.Line(sb, "dxr_world_sun", Cfg.Bs(WorldSun), "Terrain shadows on water highlights and WW Ultra shafts when DXR reflections or GI are active");
        Cfg.Line(sb, "dxr_live_gi", Cfg.Bs(LiveGI), "Update nearby diffuse light and shadows every frame");
        Cfg.Line(sb, "dxr_second_bounce", Cfg.Bs(SecondBounce), "Trace a second diffuse bounce in live GI");
        Cfg.Line(sb, "surface_range_km", SurfaceRange.ToString("0.#", ic), "Surface range (10..100 km)");
        Cfg.Line(sb, "screen_reflections", Cfg.Bs(ScreenReflections), "Reflect visible geometry");
        Cfg.Line(sb, "cloud_mirror", Cfg.Bs(CloudMirror), "Reflect WW Ultra clouds");
        Cfg.Line(sb, "spg_local_glints", Cfg.Bs(LocalGlints), "Desktop Ultra, scatter SPGraphics lights across wave facets");
        Cfg.Line(sb, "sharp_reflections", Cfg.Bs(SharpReflections), "Ultra, full input resolution for scene and DXR reflections, 2048 x 512 cloud sky");
        Cfg.Line(sb, "dxr_materials", Cfg.Bs(MaterialGI), "Use mesh surface color, metal and emission for DXR reflections and indirect light");
        Cfg.Line(sb, "caustics_strength", CausticsStrength.ToString("0.#", ic), "Desktop Ultra + SPGraphics 1.2 lighting, water caustics 0-150%");
        Cfg.Line(sb, "reflection_roughness", Roughness.ToString("0.#", ic), "Roughness (0..200%)");
        Cfg.Line(sb, "ray_bounce", RayBounce.ToString("0.#", ic), "Bounce (0..200%)");
        Cfg.Line(sb, "ray_occlusion", RayOcclusion.ToString("0.#", ic), "Occlusion (0..100%)");
        Cfg.Line(sb, "ray_sun", RaySun.ToString("0.#", ic), "Sun shadows (0..100%)");
        Cfg.Line(sb, "ray_range_m", RayRange.ToString("0.#", ic), "Ray length (200..2400 m)");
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
                case "terrain_rtgi": c.RayQuality = ParseNamedOrInt(v, RayModes, c.RayQuality); break;
                case "dxr_reflections": c.RayReflections = SafeBool(v, c.RayReflections); break;
                case "dxr_world_sun": c.WorldSun = SafeBool(v, c.WorldSun); break;
                case "sharp_reflections": c.SharpReflections = SafeBool(v, c.SharpReflections); break;
                case "dxr_materials": c.MaterialGI = SafeBool(v, c.MaterialGI); break;
                case "dxr_live_gi": c.LiveGI = SafeBool(v, c.LiveGI); break;
                case "dxr_second_bounce": c.SecondBounce = SafeBool(v, c.SecondBounce); break;
                case "prefer_dxr": c.PreferDXR = SafeBool(v, c.PreferDXR); break;
                case "surface_range_km": c.SurfaceRange = SafeFloat(v, c.SurfaceRange); break;
                case "screen_reflections": c.ScreenReflections = SafeBool(v, c.ScreenReflections); break;
                case "cloud_mirror": c.CloudMirror = SafeBool(v, c.CloudMirror); break;
                case "spg_local_glints": c.LocalGlints = SafeBool(v, c.LocalGlints); break;
                case "caustics_strength": c.CausticsStrength = SafeFloat(v, c.CausticsStrength); break;
                case "reflection_roughness": c.Roughness = SafeFloat(v, c.Roughness); break;
                case "ray_bounce": c.RayBounce = SafeFloat(v, c.RayBounce); break;
                case "ray_occlusion": c.RayOcclusion = SafeFloat(v, c.RayOcclusion); break;
                case "ray_sun": c.RaySun = SafeFloat(v, c.RaySun); break;
                case "ray_range_m": c.RayRange = SafeFloat(v, c.RayRange); break;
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
