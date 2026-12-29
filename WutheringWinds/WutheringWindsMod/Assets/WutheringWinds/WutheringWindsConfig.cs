// WutheringWindsConfig.cs - Settings, presets, and cfg serialization for WutheringWinds.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using SgModUi;

public class WutheringWindsConfig
{
    public const int PresetCalm = 0;
    public const int PresetSquall = 1;
    public const int PresetYinshi = 2;
    public const int PresetTempest = 3;

    public const int PresetCrosswind = 4;
    public const int PresetThermals = 5;
    public const int PresetShowers = 6;
    public const int PresetMarine = 7;
    public const int PresetClear = 8;
    public const int PresetTradeWinds = 9;
    public const int PresetSeaFog = 10;
    public const int PresetGale = 11;
    public const int PresetMonsoon = 12;
    public const int PresetDryStorm = 13;
    public const int PresetJetStream = 14;
    public const int PresetSupercell = 15;

    public static readonly string[] PresetNames = {
        "Calm", "Squall", "Yinshi", "Tempest", "Crosswind", "Thermals", "Showers", "Marine",
        "Clear", "Trade Winds", "Sea Fog", "Gale", "Monsoon", "Dry Storm", "Jet Stream", "Supercell"
    };
    public static readonly string[] ShortPresetLabels = {
        "Calm", "Squall", "Yinshi", "Tempest", "Xwind", "Thermal", "Showers", "Marine",
        "Clear", "Trades", "Fog", "Gale", "Monsoon", "Dry TS", "Jet", "Cell"
    };
    public static readonly string[] PresetDescriptions = {
        "Light breeze, scattered clouds", "Gusts and passing rain", "Layered thunderstorms", "Extreme wind and giant towers",
        "Steady crosswind practice", "Strong vertical drafts", "Local rain under cells", "Low ceiling and drizzle",
        "Still air, open sky", "Steady sea breeze", "Low visibility below 650 m", "Dry gusts and rough seas",
        "Heavy rain, no lightning", "Lightning without rain", "Wind shear near 8.5 km", "One giant tower, local rain"
    };
    public float SeaFog;


    // Master
    public bool Enabled = true;
    public bool ControlWeather = true;
    public int Preset = PresetYinshi;
    public float Intensity = 100f;             // 0..200 %
    public bool AffectAi = true;

    // Wind & Turbulence
    public float WindSpeedKts = 28f;           // 0..100 kt
    public float WindHeadingDeg = 250f;        // 0..360 deg (direction wind blows FROM, aviation convention)
    public bool AutoShiftWind = true;
    public float TurbulenceStrength = 100f;    // 0..200 %
    public float VerticalDrafts = 100f;        // 0..200 %
    public float BuffetTorque = 100f;          // 0..200 %
    public float CloudTurbulenceMult = 2.4f;   // 1.0..4.0 x

    // 3D Storm Clouds & Atmosphere
    public bool Clouds3DEnabled = true;
    public bool StormTower;
    public int TowerCount = 1;
    public bool DistantClouds = true;
    public float CloudRangeKm = 32f;
    public int CloudCellCount = 14;            // 4..24
    public float CloudBaseAltM = 450f;         // 150..4000 m
    public float CloudTopAltM = 8200f;         // 600..10000 m
    public float CloudRadiusM = 950f;          // 350..2200 m
    public bool CloudDeckEnabled = true;       // Thick high-altitude overcast cloud deck (clear sky above top)
    public float CloudDeckBaseAltM = 8200f;    // 2000..18000 m
    public float CloudDeckTopAltM = 10000f;    // base+600..20000 m
    public float CloudDeckDensity = 115f;      // 0..150 %
    public float CloudWhiteout = 88f;          // 0..100 %
    public bool SkyStormOverride = true;
    public float StormFogBoost = 100f;         // 0..250 %
    public bool RainEnabled = true;
    public bool LocalShowers;
    public float RainIntensity = 100f;         // 0..200 %
    public bool CanopyRain = true;
    public bool RefractDrops = true;
    public int CloudQuality = 1;
    public bool ScaleClouds = true;
    public bool AsyncClouds = true;
    public bool MultiScatter = true;
    public bool LightMist = true;
    public bool MistShadows = true;
    public bool Rainbows = true;
    public bool RegionalWeather;
    public float Aerial = 100f;
    public const int Ultra = 3;
    public static readonly string[] CloudModes = { "Classic", "GPU", "GPU High", "Ultra" };
    public float CloudShadowStrength = 55f;
    public float SunShaftStrength = 65f;

    // Lightning (Skies Unknown)
    public bool LightningEnabled = true;
    public float AmbientStrikeRate = 100f;     // 0..300 %
    public bool PlayerStrikeEnabled = true;
    public float PlayerStrikeRisk = 100f;      // 0..300 %
    public float StrikeWarningSec = 1.5f;      // 0..3.0 s
    public float StrikeJoltStrength = 100f;    // 0..200 %
    public bool ShowChargeWarning = true;
    public bool ShowStrikeWarning = true;
    public bool StrikeLabelDropout = true;
    public bool InstrumentOutage = true;
    public bool DarkCloudInteriors = true;
    public bool StrikeHudGlitch = true;
    public bool StrikeTargetGlitch = true;
    public bool StrikeGaugeGlitch;
    public float StrikeLockSeconds = 1.25f;
    public bool StrikeControlUpset = true;
    public bool StrikeEngineSurge = true;      // Hardcore default ON
    public bool StrikePartDamage;              // Opt-in (off by default); presets keep the pilot's choice
    public float StrikeDamagePct = 32f;        // 5..80 % of struck part MaxHealth
    public bool StrikeFtEmp = true;            // Funky Trees built-in readonly variable EMP noise
    public float StrikeEmpMinSec = 3.0f;       // 1..10 s random EMP minimum duration
    public float StrikeEmpMaxSec = 6.0f;       // 1..12 s random EMP maximum duration
    public float StrikeFtNoise = 45f;          // 0..200 % Funky Trees sensor scramble strength
    public float StrikeCooldownSec = 14f;      // 5..60 s

    // Audio & Camera Shake
    public bool AudioEnabled = true;
    public float MasterVolume = 75f;           // 0..100 %
    public float ThunderVolume = 90f;          // 0..100 %
    public float RainWindVolume = 65f;         // 0..100 %
    public float CameraShake = 100f;           // 0..200 %

    // UI & Hotkeys
    public bool ShowButton = true;
    public Vector2 ButtonPos = new Vector2(-1f, -1f);
    public float UiScale = 0f;                 // 0 = auto
    public KeyCode KeyButton = KeyCode.Insert;
    public KeyCode KeyMenu = KeyCode.None;
    public KeyCode KeyToggle = KeyCode.None;
    public KeyCode KeyStrikeNow = KeyCode.None;

    public static WutheringWindsConfig CreateDefault()
    {
        var c = new WutheringWindsConfig();
        c.ApplyPreset(PresetYinshi);
        return c;
    }

    public WutheringWindsConfig Clone()
    {
        return (WutheringWindsConfig)MemberwiseClone();
    }

    public void ApplyPreset(int presetIndex)
    {
        Preset = Mathf.Clamp(presetIndex, PresetCalm, PresetNames.Length - 1);
        SeaFog = 0f;
        LocalShowers = false;
        StormTower = Preset == PresetTempest;
        TowerCount = StormTower ? 3 : 1;
        int basis = Preset;
        if (Preset == PresetMonsoon || Preset == PresetSupercell || Preset == PresetDryStorm)
            basis = PresetYinshi;
        else if (Preset >= PresetClear)
            basis = PresetCalm;
        switch (basis)
        {
            case PresetCrosswind:
            case PresetThermals:
            case PresetShowers:
            case PresetMarine:
            case PresetCalm:
                Intensity = 60f;
                WindSpeedKts = 8f;
                TurbulenceStrength = 25f;
                VerticalDrafts = 20f;
                BuffetTorque = 20f;
                CloudTurbulenceMult = 1.4f;
                Clouds3DEnabled = true;
                CloudCellCount = 6;
                CloudBaseAltM = 900f;
                CloudTopAltM = 2200f;
                CloudRadiusM = 800f;
                CloudDeckEnabled = false;
                CloudDeckBaseAltM = 8500f;
                CloudDeckTopAltM = 10000f;
                CloudDeckDensity = 60f;
                CloudWhiteout = 45f;
                SkyStormOverride = false;
                StormFogBoost = 15f;
                RainEnabled = false;
                RainIntensity = 25f;
                CanopyRain = false;
                LightningEnabled = false;
                AmbientStrikeRate = 15f;
                PlayerStrikeEnabled = false;
                PlayerStrikeRisk = 25f;
                StrikeWarningSec = 2.0f;
                StrikeJoltStrength = 60f;
                StrikeDamagePct = 15f;
                StrikeFtNoise = 25f;
                StrikeCooldownSec = 25f;
                CameraShake = 50f;
                if (Preset == PresetCrosswind)
                {
                    // Leave the wind heading under pilot control for runway practice.
                    Intensity = 100f;
                    WindSpeedKts = 32f;
                    Clouds3DEnabled = false;
                    VerticalDrafts = 0f;
                    TurbulenceStrength = 15f;
                    BuffetTorque = 10f;
                }
                else if (Preset == PresetThermals)
                {
                    Intensity = 80f;
                    WindSpeedKts = 9f;
                    CloudCellCount = 12;
                    CloudBaseAltM = 1250f;
                    CloudTopAltM = 2850f;
                    CloudRadiusM = 1050f;
                    VerticalDrafts = 90f;
                    TurbulenceStrength = 18f;
                    BuffetTorque = 15f;
                }
                else if (Preset == PresetShowers)
                {
                    Intensity = 85f;
                    WindSpeedKts = 22f;
                    CloudCellCount = 12;
                    CloudRadiusM = 1250f;
                    CloudBaseAltM = 650f;
                    CloudTopAltM = 3100f;
                    RainEnabled = CanopyRain = LocalShowers = true;
                    RainIntensity = 125f;
                    VerticalDrafts = 60f;
                    TurbulenceStrength = 55f;
                    CloudTurbulenceMult = 2f;
                    CloudWhiteout = 70f;
                }
                else if (Preset == PresetMarine)
                {
                    Intensity = 75f;
                    WindSpeedKts = 16f;
                    Clouds3DEnabled = false;
                    CloudDeckEnabled = SkyStormOverride = true;
                    CloudDeckBaseAltM = 2000f;
                    CloudDeckTopAltM = 3000f;
                    CloudDeckDensity = 135f;
                    CloudWhiteout = 95f;
                    StormFogBoost = 135f;
                    RainEnabled = CanopyRain = true;
                    RainIntensity = 40f;
                }
                break;

            case PresetSquall:
                Intensity = 85f;
                WindSpeedKts = 20f;
                TurbulenceStrength = 70f;
                VerticalDrafts = 65f;
                BuffetTorque = 65f;
                CloudTurbulenceMult = 2.0f;
                Clouds3DEnabled = true;
                CloudCellCount = 10;
                CloudBaseAltM = 600f;
                CloudTopAltM = 2300f;
                CloudRadiusM = 900f;
                CloudDeckEnabled = true;
                CloudDeckBaseAltM = 8200f;
                CloudDeckTopAltM = 9800f;
                CloudDeckDensity = 90f;
                CloudWhiteout = 70f;
                SkyStormOverride = true;
                StormFogBoost = 65f;
                RainEnabled = true;
                RainIntensity = 75f;
                CanopyRain = true;
                LightningEnabled = true;
                AmbientStrikeRate = 60f;
                PlayerStrikeEnabled = true;
                PlayerStrikeRisk = 50f;
                StrikeWarningSec = 1.8f;
                StrikeJoltStrength = 80f;
                StrikeHudGlitch = true;
                StrikeControlUpset = true;
                StrikeEngineSurge = true;
                StrikeDamagePct = 24f;
                StrikeFtEmp = true;
                StrikeEmpMinSec = 2.5f;
                StrikeEmpMaxSec = 4.5f;
                StrikeFtNoise = 35f;
                StrikeCooldownSec = 20f;
                CameraShake = 80f;
                break;

            case PresetYinshi:
                Intensity = 100f;
                WindSpeedKts = 28f;
                TurbulenceStrength = 100f;
                VerticalDrafts = 100f;
                BuffetTorque = 100f;
                CloudTurbulenceMult = 2.4f;
                Clouds3DEnabled = true;
                CloudCellCount = 14;
                CloudBaseAltM = 450f;
                CloudTopAltM = 8200f;
                CloudRadiusM = 950f;
                CloudDeckEnabled = true;
                CloudDeckBaseAltM = 8200f;
                CloudDeckTopAltM = 10000f;
                CloudDeckDensity = 115f;
                CloudWhiteout = 88f;
                SkyStormOverride = true;
                StormFogBoost = 100f;
                RainEnabled = true;
                RainIntensity = 100f;
                CanopyRain = true;
                LightningEnabled = true;
                AmbientStrikeRate = 100f;
                PlayerStrikeEnabled = true;
                PlayerStrikeRisk = 100f;
                StrikeWarningSec = 1.5f;
                StrikeJoltStrength = 100f;
                StrikeHudGlitch = true;
                StrikeControlUpset = true;
                StrikeEngineSurge = true;
                StrikeDamagePct = 32f;
                StrikeFtEmp = true;
                StrikeEmpMinSec = 3.0f;
                StrikeEmpMaxSec = 6.0f;
                StrikeFtNoise = 45f;
                StrikeCooldownSec = 14f;
                CameraShake = 100f;
                break;

            case PresetTempest:
                Intensity = 135f;
                WindSpeedKts = 46f;
                TurbulenceStrength = 155f;
                VerticalDrafts = 155f;
                BuffetTorque = 145f;
                CloudTurbulenceMult = 2.9f;
                Clouds3DEnabled = true;
                CloudCellCount = 22;
                CloudBaseAltM = 350f;
                CloudTopAltM = 10000f;
                CloudRadiusM = 1450f;
                CloudDeckEnabled = true;
                CloudDeckBaseAltM = 8800f;
                CloudDeckTopAltM = 11500f;
                CloudDeckDensity = 150f;
                CloudWhiteout = 100f;
                SkyStormOverride = true;
                StormFogBoost = 155f;
                RainEnabled = true;
                RainIntensity = 160f;
                CanopyRain = true;
                LightningEnabled = true;
                AmbientStrikeRate = 185f;
                PlayerStrikeEnabled = true;
                PlayerStrikeRisk = 175f;
                StrikeWarningSec = 1.15f;
                StrikeJoltStrength = 135f;
                StrikeHudGlitch = true;
                StrikeControlUpset = true;
                StrikeEngineSurge = true;
                StrikeDamagePct = 40f;
                StrikeFtEmp = true;
                StrikeEmpMinSec = 3.5f;
                StrikeEmpMaxSec = 6.5f;
                StrikeFtNoise = 65f;
                StrikeCooldownSec = 9f;
                CameraShake = 135f;
                break;
        }
        // Variants inherit the complete Calm or Yinshi profile before overrides.
        switch (Preset)
        {
            case PresetClear:
                Intensity = 100f;
                WindSpeedKts = TurbulenceStrength = VerticalDrafts = BuffetTorque = 0f;
                Clouds3DEnabled = false;
                break;
            case PresetTradeWinds:
                Intensity = 100f;
                WindSpeedKts = 18f;
                CloudCellCount = 13;
                CloudBaseAltM = 550f;
                CloudTopAltM = 1750f;
                CloudRadiusM = 680f;
                break;
            case PresetSeaFog:
                WindSpeedKts = 5f;
                SeaFog = 85f;
                CloudCellCount = 10;
                CloudBaseAltM = 220f;
                CloudTopAltM = 900f;
                CloudRadiusM = 1400f;
                break;
            case PresetGale:
                Intensity = 100f;
                WindSpeedKts = 38f;
                TurbulenceStrength = 112f;
                VerticalDrafts = 55f;
                BuffetTorque = 95f;
                CloudCellCount = 16;
                CloudRadiusM = 1200f;
                CloudTopAltM = 3500f;
                break;
            case PresetMonsoon:
                Intensity = 110f;
                WindSpeedKts = 24f;
                RainIntensity = 175f;
                SeaFog = 24f;
                CloudCellCount = 22;
                CloudBaseAltM = 220f;
                CloudRadiusM = 1500f;
                CloudDeckDensity = 140f;
                LightningEnabled = PlayerStrikeEnabled = false;
                break;
            case PresetDryStorm:
                WindSpeedKts = 21f;
                CloudBaseAltM = 2400f;
                CloudDeckEnabled = RainEnabled = CanopyRain = PlayerStrikeEnabled = false;
                AmbientStrikeRate = 145f;
                break;
            case PresetJetStream:
                Intensity = 100f;
                WindSpeedKts = 14f;
                CloudDeckEnabled = true;
                CloudDeckBaseAltM = 9400f;
                CloudDeckTopAltM = 10300f;
                CloudDeckDensity = 38f;
                break;
            case PresetSupercell:
                StormTower = LocalShowers = true;
                SkyStormOverride = CloudDeckEnabled = false;
                CloudCellCount = 10;
                RainIntensity = 165f;
                VerticalDrafts = 145f;
                CloudTurbulenceMult = 3.4f;
                break;
        }
        Clamp();
    }

    public void Clamp()
    {
        Preset = Mathf.Clamp(Preset, PresetCalm, PresetNames.Length - 1);
        Intensity = Mathf.Clamp(Intensity, 0f, 200f);
        WindSpeedKts = Mathf.Clamp(WindSpeedKts, 0f, 100f);
        WindHeadingDeg = ((WindHeadingDeg % 360f) + 360f) % 360f;
        TurbulenceStrength = Mathf.Clamp(TurbulenceStrength, 0f, 200f);
        VerticalDrafts = Mathf.Clamp(VerticalDrafts, 0f, 200f);
        BuffetTorque = Mathf.Clamp(BuffetTorque, 0f, 200f);
        CloudTurbulenceMult = Mathf.Clamp(CloudTurbulenceMult, 1f, 4f);

        CloudQuality = Mathf.Clamp(CloudQuality, 0, Ultra);
        CloudShadowStrength = Mathf.Clamp(CloudShadowStrength, 0f, 100f);
        SunShaftStrength = Mathf.Clamp(SunShaftStrength, 0f, 100f);
        Aerial = Mathf.Clamp(Aerial, 0f, 150f);
        CloudRangeKm = Mathf.Clamp(CloudRangeKm, 16f, 40f);
        CloudCellCount = Mathf.Clamp(CloudCellCount, 4, 24);
        CloudBaseAltM = Mathf.Clamp(CloudBaseAltM, 150f, 4000f);
        CloudTopAltM = Mathf.Clamp(CloudTopAltM, Mathf.Max(600f, CloudBaseAltM + 400f), 10000f);
        TowerCount = Mathf.Clamp(TowerCount, 1, StormCellField.MaxTowers);
        CloudRadiusM = Mathf.Clamp(CloudRadiusM, 350f, 2200f);
        CloudDeckBaseAltM = Mathf.Clamp(CloudDeckBaseAltM, 2000f, 18000f);
        CloudDeckTopAltM = Mathf.Clamp(CloudDeckTopAltM, CloudDeckBaseAltM + 600f, 20000f);
        CloudDeckDensity = Mathf.Clamp(CloudDeckDensity, 0f, 150f);
        CloudWhiteout = Mathf.Clamp(CloudWhiteout, 0f, 100f);
        SeaFog = Mathf.Clamp(SeaFog, 0f, 100f);
        StormFogBoost = Mathf.Clamp(StormFogBoost, 0f, 250f);
        RainIntensity = Mathf.Clamp(RainIntensity, 0f, 200f);

        AmbientStrikeRate = Mathf.Clamp(AmbientStrikeRate, 0f, 300f);
        PlayerStrikeRisk = Mathf.Clamp(PlayerStrikeRisk, 0f, 300f);
        StrikeWarningSec = Mathf.Clamp(StrikeWarningSec, 0f, 3f);
        StrikeLockSeconds = Mathf.Clamp(StrikeLockSeconds, 0f, 3f);
        StrikeJoltStrength = Mathf.Clamp(StrikeJoltStrength, 0f, 200f);
        StrikeDamagePct = Mathf.Clamp(StrikeDamagePct, 5f, 80f);
        StrikeEmpMinSec = Mathf.Clamp(StrikeEmpMinSec, 1f, 10f);
        StrikeEmpMaxSec = Mathf.Clamp(StrikeEmpMaxSec, StrikeEmpMinSec, 12f);
        StrikeFtNoise = Mathf.Clamp(StrikeFtNoise, 0f, 200f);
        StrikeCooldownSec = Mathf.Clamp(StrikeCooldownSec, 5f, 60f);

        MasterVolume = Mathf.Clamp(MasterVolume, 0f, 100f);
        ThunderVolume = Mathf.Clamp(ThunderVolume, 0f, 100f);
        RainWindVolume = Mathf.Clamp(RainWindVolume, 0f, 100f);
        CameraShake = Mathf.Clamp(CameraShake, 0f, 200f);

        if (UiScale > 0f) UiScale = Mathf.Clamp(UiScale, 0.5f, 4f);
        else UiScale = 0f;

        if (ButtonPos.x < 0f || ButtonPos.y < 0f) ButtonPos = new Vector2(-1f, -1f);
        else ButtonPos = new Vector2(Mathf.Clamp01(ButtonPos.x), Mathf.Clamp01(ButtonPos.y));
    }

    public string Serialize(string version)
    {
        Clamp();
        var sb = new StringBuilder(2048);
        sb.AppendLine(Cfg.Header("WutheringWinds", version, "Edited files reload within 1 second."));
        sb.AppendLine("# Storms, 3D turbulence, fly-through thunderhead clouds, and lightning strikes for SimplePlanes.");
        sb.AppendLine();

        sb.AppendLine("# Master");
        Cfg.Line(sb, "enabled", Cfg.Bs(Enabled), "true/false, master switch");
        Cfg.Line(sb, "preset", PresetNames[Preset], string.Join(", ", PresetNames));
        Cfg.Line(sb, "intensity", Cfg.Fs(Intensity), "0-200 %, global storm strength multiplier");
        Cfg.Line(sb, "control_weather", Cfg.Bs(ControlWeather), "replace stock clouds, dynamic weather, fog, wind and gusts in flight");
        Cfg.Line(sb, "affect_ai", Cfg.Bs(AffectAi), "true/false, also apply 3D wind and turbulence to AI aircraft");
        sb.AppendLine();

        sb.AppendLine("# Wind and turbulence");
        Cfg.Line(sb, "wind_speed_kts", Cfg.Fs(WindSpeedKts), "0-100 knots, base storm wind speed");
        Cfg.Line(sb, "wind_heading_deg", Cfg.Fs(WindHeadingDeg), "0-360 deg, wind direction FROM (aviation convention)");
        Cfg.Line(sb, "auto_shift_wind", Cfg.Bs(AutoShiftWind), "true/false, slowly shift wind heading over time");
        Cfg.Line(sb, "turbulence_strength", Cfg.Fs(TurbulenceStrength), "0-200 %, 3D wind gust turbulence");
        Cfg.Line(sb, "vertical_drafts", Cfg.Fs(VerticalDrafts), "0-200 %, convective updrafts and downdrafts");
        Cfg.Line(sb, "buffet_torque", Cfg.Fs(BuffetTorque), "0-200 %, wingspan differential roll/pitch/yaw buffeting");
        Cfg.Line(sb, "cloud_turbulence_mult", Cfg.Fs(CloudTurbulenceMult), "1.0-4.0 x, extra turbulence inside 3D storm clouds");
        sb.AppendLine();

        sb.AppendLine("# 3D storm clouds, sky, and rain");
        Cfg.Line(sb, "async_clouds", Cfg.Bs(AsyncClouds), "DX12 Ultra, run sunlight and reflected clouds on the async compute queue");
        Cfg.Line(sb, "multiple_scattering", Cfg.Bs(MultiScatter), "Ultra, approximate four scattering orders in clouds and their reflection");
        Cfg.Line(sb, "spg_mist_shadows", Cfg.Bs(MistShadows), "Trace local light occlusion in mist with SPGraphics 1.2 and DXR");
        Cfg.Line(sb, "spg_light_mist", Cfg.Bs(LightMist), "Desktop Ultra, scatter SPGraphics lights in rain and mist");
        Cfg.Line(sb, "rainbows", Cfg.Bs(Rainbows), "Ultra, sunlit rain and its reflection, with optional terrain shading");
        Cfg.Line(sb, "regional_weather", Cfg.Bs(RegionalWeather), "Ultra, experimental local skies over WorldWonders coasts (visual only)");
        Cfg.Line(sb, "aerial_perspective", Cfg.Fs(Aerial), "0-150 %, Ultra Rayleigh and aerosol haze in front of terrain and clouds");
        Cfg.Line(sb, "scale_clouds", Cfg.Bs(ScaleClouds), "scale the Ultra volume with SPUpscale input resolution");
        Cfg.Line(sb, "cloud_quality", CloudQuality.ToString(CultureInfo.InvariantCulture), "0 classic particles, 1 GPU volume, 2 GPU high, 3 Ultra (VR requires compute shaders)");
        Cfg.Line(sb, "cloud_shadows", Cfg.Fs(CloudShadowStrength), "0-100 %, Ultra cloud shadows on opaque surfaces");
        Cfg.Line(sb, "sun_shafts", Cfg.Fs(SunShaftStrength), "0-100 %, Ultra volumetric sunlight through clouds");
        Cfg.Line(sb, "refract_drops", Cfg.Bs(RefractDrops), "refract the outside view through moving cockpit droplets");
        Cfg.Line(sb, "clouds_3d", Cfg.Bs(Clouds3DEnabled), "true/false, volumetric-style fly-through thunderhead cells");
        Cfg.Line(sb, "storm_tower", Cfg.Bs(StormTower), "moving six-cell thunderstorms from sea level to 12.8 km");
        Cfg.Line(sb, "tower_count", TowerCount.ToString(CultureInfo.InvariantCulture), "1-3 giant thunderstorms");
        Cfg.Line(sb, "cloud_range_km", Cfg.Fs(CloudRangeKm), "GPU cloud draw range (16-40 km), limited by camera far clip");
        Cfg.Line(sb, "distant_clouds", Cfg.Bs(DistantClouds), "draw low-detail clouds beyond the local weather field");
        Cfg.Line(sb, "cloud_cells", CloudCellCount.ToString(CultureInfo.InvariantCulture), "4-24, active 3D storm cloud cells around aircraft");
        Cfg.Line(sb, "cloud_base_alt_m", Cfg.Fs(CloudBaseAltM), "150-4000 m, thunderhead cloud base altitude");
        Cfg.Line(sb, "cloud_top_alt_m", Cfg.Fs(CloudTopAltM), "600-10000 m, upper limit of normal cloud tops");
        Cfg.Line(sb, "cloud_radius_m", Cfg.Fs(CloudRadiusM), "350-2200 m, horizontal storm cell radius");
        Cfg.Line(sb, "cloud_deck", Cfg.Bs(CloudDeckEnabled), "true/false, thick high-altitude overcast cloud deck (clear sky above top)");
        Cfg.Line(sb, "cloud_deck_base_m", Cfg.Fs(CloudDeckBaseAltM), "2000-18000 m, high cloud deck bottom altitude");
        Cfg.Line(sb, "cloud_deck_top_m", Cfg.Fs(CloudDeckTopAltM), "2600-20000 m, high cloud deck top ceiling (clear sky above)");
        Cfg.Line(sb, "cloud_deck_density", Cfg.Fs(CloudDeckDensity), "0-150 %, high cloud deck visual thickness");
        Cfg.Line(sb, "dark_cloud_interiors", Cfg.Bs(DarkCloudInteriors), "attenuate light inside dense storm clouds");
        Cfg.Line(sb, "cloud_whiteout", Cfg.Fs(CloudWhiteout), "0-100 %, visibility loss inside 3D clouds");
        Cfg.Line(sb, "sky_storm_override", Cfg.Bs(SkyStormOverride), "true/false, darken sky dome and overcast clouds");
        Cfg.Line(sb, "sea_fog", Cfg.Fs(SeaFog), "0-100 %, GPU sea mist below 650 m");
        Cfg.Line(sb, "storm_fog_boost", Cfg.Fs(StormFogBoost), "0-250 %, storm atmospheric haze (ViewDistance compatible)");
        Cfg.Line(sb, "rain", Cfg.Bs(RainEnabled), "true/false, 3D velocity-aligned rain streaks");
        Cfg.Line(sb, "local_showers", Cfg.Bs(LocalShowers), "true/false, rain only in and below 3D cells");
        Cfg.Line(sb, "rain_intensity", Cfg.Fs(RainIntensity), "0-200 %, rain particle density");
        Cfg.Line(sb, "canopy_rain", Cfg.Bs(CanopyRain), "true/false, cockpit/1st-person glass rain streak overlay");
        sb.AppendLine();

        sb.AppendLine("# Lightning strikes");
        Cfg.Line(sb, "lightning", Cfg.Bs(LightningEnabled), "true/false, enable lightning bolts and thunder");
        Cfg.Line(sb, "ambient_strike_rate", Cfg.Fs(AmbientStrikeRate), "0-300 %, frequency of distant/cloud bolts");
        Cfg.Line(sb, "player_strike", Cfg.Bs(PlayerStrikeEnabled), "true/false, allow direct lightning strikes on player aircraft");
        Cfg.Line(sb, "player_strike_risk", Cfg.Fs(PlayerStrikeRisk), "0-300 %, direct strike probability multiplier");
        Cfg.Line(sb, "strike_warning_sec", Cfg.Fs(StrikeWarningSec), "0-3.0 s, St. Elmo static telegraph before strike");
        Cfg.Line(sb, "strike_jolt", Cfg.Fs(StrikeJoltStrength), "0-200 %, aerodynamic impulse and roll/pitch kick");
        Cfg.Line(sb, "show_charge_warning", Cfg.Bs(ShowChargeWarning), "show STATIC CHARGE before a direct hit");
        Cfg.Line(sb, "show_strike_warning", Cfg.Bs(ShowStrikeWarning), "show LIGHTNING STRIKE after a direct hit");
        Cfg.Line(sb, "instrument_outage", Cfg.Bs(InstrumentOutage), "lose one or two FlightHUD instruments briefly after a strike");
        Cfg.Line(sb, "strike_label_dropout", Cfg.Bs(StrikeLabelDropout), "briefly interrupt dynamic aircraft labels, independently of sensor noise");
        Cfg.Line(sb, "strike_hud_glitch", Cfg.Bs(StrikeHudGlitch), "true/false, HUD/screen electrical static glitch");
        Cfg.Line(sb, "strike_target_glitch", Cfg.Bs(StrikeTargetGlitch), "glitch stock target boxes, labels and aiming marks with HUD static");
        Cfg.Line(sb, "strike_gauge_glitch", Cfg.Bs(StrikeGaugeGlitch), "glitch stock altitude, speed, fuel and throttle labels with HUD static");
        Cfg.Line(sb, "strike_lock_seconds", Cfg.Fs(StrikeLockSeconds), "0-3 s, interrupt player missile lock after a hit, 0 disables");
        Cfg.Line(sb, "strike_control_upset", Cfg.Bs(StrikeControlUpset), "true/false, brief decaying flight control interference");
        Cfg.Line(sb, "strike_engine_surge", Cfg.Bs(StrikeEngineSurge), "true/false, temporary engine thrust dip and recovery");
        Cfg.Line(sb, "strike_part_damage", Cfg.Bs(StrikePartDamage), "true/false, apply electrical/heat damage to struck part");
        Cfg.Line(sb, "strike_damage_pct", Cfg.Fs(StrikeDamagePct), "5-80 %, struck part MaxHealth damage per hit");
        Cfg.Line(sb, "strike_ft_emp", Cfg.Bs(StrikeFtEmp), "true/false, scramble Funky Trees built-in readonly variables during strike EMP");
        Cfg.Line(sb, "strike_emp_min_sec", Cfg.Fs(StrikeEmpMinSec), "1-10 s, minimum random strike EMP & HUD disruption duration");
        Cfg.Line(sb, "strike_emp_max_sec", Cfg.Fs(StrikeEmpMaxSec), "1-12 s, maximum random strike EMP & HUD disruption duration");
        Cfg.Line(sb, "strike_ft_noise", Cfg.Fs(StrikeFtNoise), "0-200 %, Funky Trees sensor scramble noise strength");
        Cfg.Line(sb, "strike_cooldown_sec", Cfg.Fs(StrikeCooldownSec), "5-60 s, minimum grace period between direct hits");
        sb.AppendLine();

        sb.AppendLine("# Audio and camera shake");
        Cfg.Line(sb, "audio", Cfg.Bs(AudioEnabled), "true/false, procedural rain, wind howl, thunder, and static audio");
        Cfg.Line(sb, "master_volume", Cfg.Fs(MasterVolume), "0-100 %, overall storm audio level");
        Cfg.Line(sb, "thunder_volume", Cfg.Fs(ThunderVolume), "0-100 %, thunder and lightning crack level");
        Cfg.Line(sb, "rain_wind_volume", Cfg.Fs(RainWindVolume), "0-100 %, ambient rain and wind howl level");
        Cfg.Line(sb, "camera_shake", Cfg.Fs(CameraShake), "0-200 %, turbulence and lightning camera shake");
        sb.AppendLine();

        sb.AppendLine("# UI and hotkeys (triggered only without Ctrl/Shift/Alt and when not typing)");
        Cfg.Line(sb, "button", Cfg.Bs(ShowButton), "true/false, show on-screen WW button");
        Cfg.Line(sb, "buttonpos", Cfg.V2s(ButtonPos), "x, y (0-1); -1, -1 = default left-bar slot 7");
        Cfg.Line(sb, "uiscale", Cfg.Fs(UiScale), "0 = auto (screen height / 1080), or 0.5-4");
        Cfg.Line(sb, "key_button", Cfg.KeyName(KeyButton), "show/hide screen button (shared Insert)");
        Cfg.Line(sb, "key_menu", Cfg.KeyName(KeyMenu), "open/close WutheringWinds menu");
        Cfg.Line(sb, "key_toggle", Cfg.KeyName(KeyToggle), "toggle WutheringWinds on/off");
        Cfg.Line(sb, "key_strike_now", Cfg.KeyName(KeyStrikeNow), "optional hotkey to trigger an immediate lightning strike");
        return sb.ToString();
    }

    static float ReadFinite(string value)
    {
        float number = Cfg.F(value);
        if (float.IsInfinity(number) || float.IsNaN(number)) throw new FormatException("Non-finite value");
        return number;
    }

    public static WutheringWindsConfig Parse(string text)
    {
        var c = CreateDefault();
        if (string.IsNullOrEmpty(text)) return c;

        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        // A partial config can select a full preset. Explicit keys override it in any order.
        foreach (string line in lines)
        {
            string key, value;
            if (Cfg.Split(line, out key, out value) && key == "preset") c.ApplyPreset(ParsePreset(value));
        }
        bool towerSpecified = false, countSpecified = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string key, val;
            if (!Cfg.Split(lines[i], out key, out val)) continue;
            try
            {
                switch (key)
                {
                    case "control_weather": c.ControlWeather = Cfg.B(val); break;
                    case "enabled": c.Enabled = Cfg.B(val); break;
                    case "intensity": c.Intensity = ReadFinite(val); break;
                    case "affect_ai": c.AffectAi = Cfg.B(val); break;

                    case "wind_speed_kts": c.WindSpeedKts = ReadFinite(val); break;
                    case "wind_heading_deg": c.WindHeadingDeg = ReadFinite(val); break;
                    case "auto_shift_wind": c.AutoShiftWind = Cfg.B(val); break;
                    case "turbulence_strength": c.TurbulenceStrength = ReadFinite(val); break;
                    case "vertical_drafts": c.VerticalDrafts = ReadFinite(val); break;
                    case "buffet_torque": c.BuffetTorque = ReadFinite(val); break;
                    case "cloud_turbulence_mult": c.CloudTurbulenceMult = ReadFinite(val); break;

                    case "async_clouds": c.AsyncClouds = Cfg.B(val); break;
                    case "multiple_scattering": c.MultiScatter = Cfg.B(val); break;
                    case "spg_mist_shadows": c.MistShadows = Cfg.B(val); break;
                    case "spg_light_mist": c.LightMist = Cfg.B(val); break;
                    case "rainbows": c.Rainbows = Cfg.B(val); break;
                    case "regional_weather": c.RegionalWeather = Cfg.B(val); break;
                    case "aerial_perspective": c.Aerial = ReadFinite(val); break;
                    case "scale_clouds": c.ScaleClouds = Cfg.B(val); break;
                    case "cloud_quality": c.CloudQuality = Mathf.RoundToInt(ReadFinite(val)); break;
                    case "cloud_shadows": c.CloudShadowStrength = ReadFinite(val); break;
                    case "sun_shafts": c.SunShaftStrength = ReadFinite(val); break;
                    case "refract_drops": c.RefractDrops = Cfg.B(val); break;
                    case "clouds_3d": c.Clouds3DEnabled = Cfg.B(val); break;
                    case "tower_count": c.TowerCount = Mathf.RoundToInt(ReadFinite(val)); countSpecified = true; break;
                    case "cloud_range_km": c.CloudRangeKm = ReadFinite(val); break;
                    case "distant_clouds": c.DistantClouds = Cfg.B(val); break;
                    case "storm_tower": c.StormTower = Cfg.B(val); towerSpecified = true; break;
                    case "cloud_cells": c.CloudCellCount = Mathf.RoundToInt(ReadFinite(val)); break;
                    case "cloud_base_alt_m": c.CloudBaseAltM = ReadFinite(val); break;
                    case "cloud_top_alt_m": c.CloudTopAltM = ReadFinite(val); break;
                    case "cloud_radius_m": c.CloudRadiusM = ReadFinite(val); break;
                    case "cloud_deck": c.CloudDeckEnabled = Cfg.B(val); break;
                    case "cloud_deck_base_m": c.CloudDeckBaseAltM = ReadFinite(val); break;
                    case "cloud_deck_top_m": c.CloudDeckTopAltM = ReadFinite(val); break;
                    case "cloud_deck_density": c.CloudDeckDensity = ReadFinite(val); break;
                    case "cloud_whiteout": c.CloudWhiteout = ReadFinite(val); break;
                    case "sky_storm_override": c.SkyStormOverride = Cfg.B(val); break;
                    case "sea_fog": c.SeaFog = ReadFinite(val); break;
                    case "storm_fog_boost": c.StormFogBoost = ReadFinite(val); break;
                    case "rain": c.RainEnabled = Cfg.B(val); break;
                    case "local_showers": c.LocalShowers = Cfg.B(val); break;
                    case "rain_intensity": c.RainIntensity = ReadFinite(val); break;
                    case "canopy_rain": c.CanopyRain = Cfg.B(val); break;

                    case "lightning": c.LightningEnabled = Cfg.B(val); break;
                    case "ambient_strike_rate": c.AmbientStrikeRate = ReadFinite(val); break;
                    case "player_strike": c.PlayerStrikeEnabled = Cfg.B(val); break;
                    case "player_strike_risk": c.PlayerStrikeRisk = ReadFinite(val); break;
                    case "strike_warning_sec": c.StrikeWarningSec = ReadFinite(val); break;
                    case "strike_jolt": c.StrikeJoltStrength = ReadFinite(val); break;
                    case "show_charge_warning": c.ShowChargeWarning = Cfg.B(val); break;
                    case "show_strike_warning": c.ShowStrikeWarning = Cfg.B(val); break;
                    case "instrument_outage": c.InstrumentOutage = Cfg.B(val); break;
                    case "strike_label_dropout": c.StrikeLabelDropout = Cfg.B(val); break;
                    case "dark_cloud_interiors": c.DarkCloudInteriors = Cfg.B(val); break;
                    case "strike_hud_glitch": c.StrikeHudGlitch = Cfg.B(val); break;
                    case "strike_target_glitch": c.StrikeTargetGlitch = Cfg.B(val); break;
                    case "strike_gauge_glitch": c.StrikeGaugeGlitch = Cfg.B(val); break;
                    case "strike_lock_seconds": c.StrikeLockSeconds = ReadFinite(val); break;
                    case "strike_control_upset": c.StrikeControlUpset = Cfg.B(val); break;
                    case "strike_engine_surge": c.StrikeEngineSurge = Cfg.B(val); break;
                    case "strike_part_damage": c.StrikePartDamage = Cfg.B(val); break;
                    case "strike_damage_pct": c.StrikeDamagePct = ReadFinite(val); break;
                    case "strike_ft_emp": c.StrikeFtEmp = Cfg.B(val); break;
                    case "strike_emp_min_sec": c.StrikeEmpMinSec = ReadFinite(val); break;
                    case "strike_emp_max_sec": c.StrikeEmpMaxSec = ReadFinite(val); break;
                    case "strike_ft_noise": c.StrikeFtNoise = ReadFinite(val); break;
                    case "strike_cooldown_sec": c.StrikeCooldownSec = ReadFinite(val); break;

                    case "audio": c.AudioEnabled = Cfg.B(val); break;
                    case "master_volume": c.MasterVolume = ReadFinite(val); break;
                    case "thunder_volume": c.ThunderVolume = ReadFinite(val); break;
                    case "rain_wind_volume": c.RainWindVolume = ReadFinite(val); break;
                    case "camera_shake": c.CameraShake = ReadFinite(val); break;

                    case "button": c.ShowButton = Cfg.B(val); break;
                    case "buttonpos": c.ButtonPos = Cfg.ButtonPos(val); break;
                    case "uiscale": c.UiScale = ReadFinite(val); break;
                    case "key_button": c.KeyButton = Keys.Parse(val); break;
                    case "key_menu": c.KeyMenu = Keys.Parse(val); break;
                    case "key_toggle": c.KeyToggle = Keys.Parse(val); break;
                    case "key_strike_now": c.KeyStrikeNow = Keys.Parse(val); break;
                }
            }
            catch (Exception) { }
        }
        // Preserve explicit custom heights and all subsequent 1.5 saves.
        if (!countSpecified)
        {
            if (c.Preset == PresetYinshi && c.CloudTopAltM == 2400f) c.CloudTopAltM = 8200f;
            if (c.Preset == PresetTempest && c.CloudTopAltM == 3000f) c.CloudTopAltM = 10000f;
        }
        // Upgrade only the previous stock Tempest pair, never a customized count or radius.
        if (!towerSpecified && c.Preset == PresetTempest && c.CloudCellCount == 18 && c.CloudRadiusM == 1100f)
        {
            c.CloudCellCount = 22;
            c.CloudRadiusM = 1450f;
        }
        c.Clamp();
        return c;
    }

    static int ParsePreset(string v)
    {
        if (string.IsNullOrEmpty(v)) return PresetYinshi;
        string s = v.Trim();
        int idx;
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx))
            return Mathf.Clamp(idx, PresetCalm, PresetNames.Length - 1);
        for (int i = 0; i < PresetNames.Length; i++)
            if (PresetNames[i].Equals(s, StringComparison.OrdinalIgnoreCase)) return i;
        return PresetYinshi;
    }
}
