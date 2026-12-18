// AceCameraConfig.cs - Settings model (dynamic named profile list + quick presets) and cfg I/O for AceCamera.
// C# 7.3 / Unity 2022.3.9f1. Public text and cfg comments are English only.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using SgModUi;

public enum AceCameraPreset
{
    Rigid = 0,
    Dynamic = 1,
    Velocity = 2
}

public class AceCameraProfile
{
    public const int MaxNameLength = 20;

    public string Name = "Rigid";

    public bool LevelHorizon;
    public float UiScale = 0f;                          // 0 = auto
    public bool ShowButton = true;
    public Vector2 ButtonPos = new Vector2(-1f, -1f);   // -1 = default slot on left mod bar
    public KeyCode KeyMenu = KeyCode.None;
    public KeyCode KeyButton = KeyCode.Insert;          // common hide/show all mod buttons
    public KeyCode KeyProfile = KeyCode.None;           // optional cycle through saved profiles
    public KeyCode KeyView = KeyCode.None;              // optional direct jump to Ace Camera
    public KeyCode KeyRecenter = KeyCode.None;          // optional manual recenter
    public KeyCode KeyTargetHold = KeyCode.N;           // dedicated padlock key (N, Mouse2, Mouse3=M4, Mouse4=M5, None)
    public bool TargetKeyHoldEnabled = true;            // game NextTarget key: short tap = switch target, long hold = padlock
    public float TargetKeyHoldTime = 0.22f;             // s, hold threshold for game NextTarget key

    // Framing
    public float BasePitch = 7.5f;         // deg, elevation behind aircraft (vanilla Chase is 15)
    public float AimHeight = 0.75f;        // m, vertical framing offset along camera-up

    // Auto-recenter
    public bool AutoRecenter = true;
    public float RecenterDelay = 0.3f;     // s, wait after look input stops
    public float RecenterSpeed = 8.0f;     // 1/s, return rate

    // Inertia & Dynamic response
    public float Inertia = 0.12f;          // 0..1 (0 = rigid lock, 1 = heavy lag)
    public float RollInertia = 0.10f;      // 0..1 (independent bank follow lag)
    public float Sway = 0.0f;              // 0..1 (G-load & accel framing offset)
    public float AoaBlend = 0.0f;          // 0..1 (blend camera heading toward air-velocity vector)
    public float AoaLimit = 35.0f;         // deg (0..180, max camera deflection toward velocity vector)

    // Dynamic FOV
    public float SpeedFovMax = 6.0f;       // deg added at full speed
    public float SpeedFovStart = 120.0f;   // m/s TAS where speed FOV starts
    public float SpeedFovFull = 340.0f;    // m/s TAS where speed FOV reaches max
    public float GFovMax = 4.0f;           // deg added at 9G
    public float FovSmooth = 6.0f;         // 1/s

    // Target Hold (Padlock)
    public bool TargetHoldEnabled = true;
    public bool TargetHoldToggle = false;  // false = hold key, true = press to toggle
    public float TargetHoldSpeed = 10.0f;  // 1/s blend speed
    public float TargetHoldElevation = 10.0f; // deg lift above aircraft-target line
    public float TargetAfterDeath = 3f; // seconds to keep watching a destroyed target

    public AceCameraProfile Copy()
    {
        return (AceCameraProfile)MemberwiseClone();
    }

    internal void CopyPreferencesFrom(AceCameraProfile source)
    {
        LevelHorizon = source.LevelHorizon;
        UiScale = source.UiScale;
        ShowButton = source.ShowButton;
        ButtonPos = source.ButtonPos;
        KeyMenu = source.KeyMenu;
        KeyButton = source.KeyButton;
        KeyProfile = source.KeyProfile;
        KeyView = source.KeyView;
        KeyRecenter = source.KeyRecenter;
        KeyTargetHold = source.KeyTargetHold;
        TargetKeyHoldEnabled = source.TargetKeyHoldEnabled;
        TargetKeyHoldTime = source.TargetKeyHoldTime;
    }

    public void CopySettingsFrom(AceCameraProfile source)
    {
        if (source == null) return;
        CopyPreferencesFrom(source);
        CopyMotionFrom(source);
    }

    // Presets change the camera response while retaining controls and leveling.
    public void CopyMotionFrom(AceCameraProfile source)
    {
        if (source == null) return;
        BasePitch = source.BasePitch;
        AimHeight = source.AimHeight;
        AutoRecenter = source.AutoRecenter;
        RecenterDelay = source.RecenterDelay;
        RecenterSpeed = source.RecenterSpeed;
        Inertia = source.Inertia;
        RollInertia = source.RollInertia;
        Sway = source.Sway;
        AoaBlend = source.AoaBlend;
        AoaLimit = source.AoaLimit;
        SpeedFovMax = source.SpeedFovMax;
        SpeedFovStart = source.SpeedFovStart;
        SpeedFovFull = source.SpeedFovFull;
        GFovMax = source.GFovMax;
        FovSmooth = source.FovSmooth;
        TargetHoldEnabled = source.TargetHoldEnabled;
        TargetHoldToggle = source.TargetHoldToggle;
        TargetHoldSpeed = source.TargetHoldSpeed;
        TargetHoldElevation = source.TargetHoldElevation;
        TargetAfterDeath = source.TargetAfterDeath;
    }

    public static AceCameraProfile CreatePreset(AceCameraPreset preset)
    {
        switch (preset)
        {
            case AceCameraPreset.Dynamic: return CreateDynamicDefaults();
            case AceCameraPreset.Velocity: return CreateVelocityDefaults();
            default: return CreateRigidDefaults();
        }
    }

    public static AceCameraProfile CreateDefaultForSlot(int slotIndex)
    {
        if (slotIndex == 1) return CreateDynamicDefaults();
        if (slotIndex == 2) return CreateVelocityDefaults();
        if (slotIndex == 0) return CreateRigidDefaults();
        AceCameraProfile p = CreateRigidDefaults();
        p.Name = "Profile " + (slotIndex + 1);
        return p;
    }

    public static AceCameraProfile CreateDefaultByName(string name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            if (name.Equals("Dynamic", StringComparison.OrdinalIgnoreCase)) return CreateDynamicDefaults();
            if (name.Equals("Velocity", StringComparison.OrdinalIgnoreCase)) return CreateVelocityDefaults();
        }
        AceCameraProfile p = CreateRigidDefaults();
        if (!string.IsNullOrEmpty(name)) p.Name = name;
        return p;
    }

    public static AceCameraProfile CreateRigidDefaults()
    {
        return new AceCameraProfile
        {
            Name = "Rigid",
            BasePitch = 7.5f,
            AimHeight = 0.75f,
            AutoRecenter = true,
            RecenterDelay = 0.3f,
            RecenterSpeed = 8.0f,
            Inertia = 0.12f,
            RollInertia = 0.10f,
            Sway = 0.0f,
            AoaBlend = 0.0f,
            AoaLimit = 35.0f,
            SpeedFovMax = 6.0f,
            SpeedFovStart = 120.0f,
            SpeedFovFull = 340.0f,
            GFovMax = 4.0f,
            FovSmooth = 6.0f,
            TargetHoldEnabled = true,
            TargetHoldToggle = false,
            TargetHoldSpeed = 10.0f,
            TargetHoldElevation = 10.0f
        };
    }

    public static AceCameraProfile CreateDynamicDefaults()
    {
        return new AceCameraProfile
        {
            Name = "Dynamic",
            BasePitch = 8.5f,
            AimHeight = 1.0f,
            AutoRecenter = true,
            RecenterDelay = 0.5f,
            RecenterSpeed = 5.5f,
            Inertia = 0.42f,
            RollInertia = 0.38f,
            Sway = 0.35f,
            AoaBlend = 0.45f,
            AoaLimit = 35.0f,
            SpeedFovMax = 12.0f,
            SpeedFovStart = 100.0f,
            SpeedFovFull = 320.0f,
            GFovMax = 8.0f,
            FovSmooth = 4.5f,
            TargetHoldEnabled = true,
            TargetHoldToggle = false,
            TargetHoldSpeed = 8.0f,
            TargetHoldElevation = 11.0f
        };
    }

    public static AceCameraProfile CreateVelocityDefaults()
    {
        return new AceCameraProfile
        {
            Name = "Velocity",
            BasePitch = 7.5f,
            AimHeight = 0.75f,
            AutoRecenter = true,
            RecenterDelay = 0.4f,
            RecenterSpeed = 6.5f,
            Inertia = 0.28f,
            RollInertia = 0.25f,
            Sway = 0.20f,
            AoaBlend = 1.0f,
            AoaLimit = 180.0f,
            SpeedFovMax = 10.0f,
            SpeedFovStart = 110.0f,
            SpeedFovFull = 330.0f,
            GFovMax = 6.0f,
            FovSmooth = 5.0f,
            TargetHoldEnabled = true,
            TargetHoldToggle = false,
            TargetHoldSpeed = 9.0f,
            TargetHoldElevation = 10.0f
        };
    }

    public static string SanitizeName(string raw, string fallback)
    {
        if (string.IsNullOrEmpty(raw)) return fallback;
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == '#' || ch == '\r' || ch == '\n' || ch == '\t' || ch == '[' || ch == ']') continue;
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
        }
        string cleaned = sb.ToString().Trim();
        if (cleaned.Length > MaxNameLength) cleaned = cleaned.Substring(0, MaxNameLength).Trim();
        return cleaned.Length > 0 ? cleaned : fallback;
    }

    public void Clamp(string fallbackName = "Profile 1")
    {
        Name = SanitizeName(Name, fallbackName);
        TargetKeyHoldTime = Mathf.Clamp(TargetKeyHoldTime, 0.10f, 0.50f);
        BasePitch = Mathf.Clamp(BasePitch, -15f, 30f);
        AimHeight = Mathf.Clamp(AimHeight, -3f, 5f);
        RecenterDelay = Mathf.Clamp(RecenterDelay, 0f, 3f);
        RecenterSpeed = Mathf.Clamp(RecenterSpeed, 1f, 20f);
        Inertia = Mathf.Clamp01(Inertia);
        RollInertia = Mathf.Clamp01(RollInertia);
        Sway = Mathf.Clamp01(Sway);
        AoaBlend = Mathf.Clamp01(AoaBlend);
        AoaLimit = Mathf.Clamp(AoaLimit, 0f, 180f);
        SpeedFovMax = Mathf.Clamp(SpeedFovMax, 0f, 30f);
        SpeedFovStart = Mathf.Clamp(SpeedFovStart, 30f, 400f);
        SpeedFovFull = Mathf.Clamp(SpeedFovFull, SpeedFovStart + 20f, 900f);
        GFovMax = Mathf.Clamp(GFovMax, 0f, 25f);
        FovSmooth = Mathf.Clamp(FovSmooth, 1f, 15f);
        TargetHoldSpeed = Mathf.Clamp(TargetHoldSpeed, 2f, 20f);
        TargetHoldElevation = Mathf.Clamp(TargetHoldElevation, 0f, 25f);
        TargetAfterDeath = Mathf.Clamp(TargetAfterDeath, 0f, 10f);
    }
}

public class AceCameraCommon
{
    public const int MaxProfiles = 24;

    public bool Enabled = true;
    public bool StartInAce;
    public bool CockpitMotion;                          // opt-in: stock cockpit stays untouched by default
    public float HeadMotion = 1f;
    public float HeadFov = 3f;
    public readonly HashSet<string> SkipViews = new HashSet<string>();
    public readonly HashSet<string> HeadViews = new HashSet<string>();
    public int ActiveProfile = 0;                       // 0..profiles.Count-1
    internal bool LegacyPreferences;
}

public static class AceCameraConfigIO
{
    public static List<AceCameraProfile> CreateDefaultProfiles()
    {
        return new List<AceCameraProfile>
        {
            AceCameraProfile.CreateRigidDefaults(),
            AceCameraProfile.CreateDynamicDefaults(),
            AceCameraProfile.CreateVelocityDefaults()
        };
    }

    public static string GenerateUniqueProfileName(IList<AceCameraProfile> profiles, string prefix = "Profile")
    {
        for (int n = 1; n <= 999; n++)
        {
            string candidate = prefix + " " + n;
            bool exists = false;
            if (profiles != null)
            {
                for (int i = 0; i < profiles.Count; i++)
                {
                    if (profiles[i] != null && string.Equals(profiles[i].Name, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
            }
            if (!exists) return candidate;
        }
        return prefix + " New";
    }

    public static bool AddProfile(List<AceCameraProfile> profiles, int copyFromIndex, out int newIndex)
    {
        newIndex = -1;
        if (profiles == null || profiles.Count >= AceCameraCommon.MaxProfiles) return false;
        AceCameraProfile next;
        if (profiles.Count > 0 && copyFromIndex >= 0 && copyFromIndex < profiles.Count && profiles[copyFromIndex] != null)
        {
            next = profiles[copyFromIndex].Copy();
        }
        else
        {
            next = AceCameraProfile.CreateRigidDefaults();
        }
        next.Name = GenerateUniqueProfileName(profiles, "Profile");
        next.Clamp(next.Name);
        profiles.Add(next);
        newIndex = profiles.Count - 1;
        return true;
    }

    public static bool RemoveProfile(List<AceCameraProfile> profiles, int removeIndex, ref int activeIndex)
    {
        if (profiles == null || profiles.Count <= 1) return false;
        if (removeIndex < 0 || removeIndex >= profiles.Count) return false;
        profiles.RemoveAt(removeIndex);
        if (activeIndex > removeIndex) activeIndex--;
        activeIndex = Mathf.Clamp(activeIndex, 0, profiles.Count - 1);
        return true;
    }

    public static void Parse(
        IEnumerable<string> lines,
        out AceCameraCommon common,
        out List<AceCameraProfile> profiles,
        out string cfgVersion,
        Action<string> onError)
    {
        common = new AceCameraCommon();
        profiles = new List<AceCameraProfile>();
        cfgVersion = "";

        if (lines == null)
        {
            profiles = CreateDefaultProfiles();
            return;
        }

        // Older files put these keys above the first profile. Apply them as
        // defaults before reading overrides in each named section.
        var defaults = new AceCameraProfile();
        AceCameraProfile section = null;
        AceCameraProfile flatFallback = null;
        AceCameraProfile legacyRigid = null;
        AceCameraProfile legacyDynamic = null;
        string pendingProfileName = null;

        foreach (string raw in lines)
        {
            if (raw == null) continue;
            if (cfgVersion.Length == 0 && raw.StartsWith("# AceCamera "))
            {
                string[] parts = raw.Split(' ');
                if (parts.Length > 2) cfgVersion = parts[2];
            }

            string trimmed = raw;
            int hash = trimmed.IndexOf('#');
            if (hash >= 0) trimmed = trimmed.Substring(0, hash);
            trimmed = trimmed.Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
            {
                string secName = trimmed.Substring(1, trimmed.Length - 2).Trim();
                if (secName.Equals("rigid", StringComparison.OrdinalIgnoreCase) ||
                    secName.Equals("fixed", StringComparison.OrdinalIgnoreCase))
                {
                    if (legacyRigid == null)
                    {
                        legacyRigid = AceCameraProfile.CreateRigidDefaults();
                        legacyRigid.CopyPreferencesFrom(defaults);
                        if (profiles.Count < AceCameraCommon.MaxProfiles) profiles.Add(legacyRigid);
                    }
                    section = legacyRigid;
                }
                else if (secName.Equals("dynamic", StringComparison.OrdinalIgnoreCase))
                {
                    if (legacyDynamic == null)
                    {
                        legacyDynamic = AceCameraProfile.CreateDynamicDefaults();
                        legacyDynamic.CopyPreferencesFrom(defaults);
                        if (profiles.Count < AceCameraCommon.MaxProfiles) profiles.Add(legacyDynamic);
                    }
                    section = legacyDynamic;
                }
                else if (IsProfileSectionHeader(secName))
                {
                    if (profiles.Count < AceCameraCommon.MaxProfiles)
                    {
                        AceCameraProfile p = AceCameraProfile.CreateDefaultForSlot(profiles.Count);
                        p.CopyPreferencesFrom(defaults);
                        profiles.Add(p);
                        section = p;
                    }
                    else
                    {
                        section = null;
                    }
                }
                else
                {
                    section = null;
                }
                continue;
            }

            string k, v;
            if (!Cfg.Split(raw, out k, out v)) continue;

            try
            {
                if (section != null)
                {
                    SetProfileKey(section, k, v);
                }
                else
                {
                    if (SetPreference(defaults, k, v))
                        common.LegacyPreferences = true;
                    else if (!SetCommonKey(common, k, v, ref pendingProfileName))
                    {
                        if (flatFallback == null) flatFallback = AceCameraProfile.CreateRigidDefaults();
                        SetProfileKey(flatFallback, k, v);
                    }
                }
            }
            catch (Exception)
            {
                if (onError != null) onError("bad cfg line: " + raw);
            }
        }

        if (profiles.Count == 0)
        {
            profiles = CreateDefaultProfiles();
            if (flatFallback != null)
            {
                profiles[0] = flatFallback;
            }
            foreach (var p in profiles) p.CopyPreferencesFrom(defaults);
        }

        for (int i = 0; i < profiles.Count; i++)
        {
            profiles[i].Clamp("Profile " + (i + 1));
        }

        if (!string.IsNullOrEmpty(pendingProfileName))
        {
            int found = FindProfileIndexByName(profiles, pendingProfileName);
            if (found >= 0) common.ActiveProfile = found;
        }

        common.ActiveProfile = Mathf.Clamp(common.ActiveProfile, 0, profiles.Count - 1);
    }

    static bool IsProfileSectionHeader(string secName)
    {
        if (string.IsNullOrEmpty(secName)) return false;
        if (secName.Equals("profile", StringComparison.OrdinalIgnoreCase)) return true;
        if (!secName.StartsWith("profile", StringComparison.OrdinalIgnoreCase)) return false;
        string suffix = secName.Substring(7).Trim();
        int n;
        return suffix.Length > 0 && int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
    }

    static int FindProfileIndexByName(List<AceCameraProfile> profiles, string name)
    {
        for (int i = 0; i < profiles.Count; i++)
        {
            if (string.Equals(profiles[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    // Clamp alone does not reject NaN. Throw before assignment so Parse can
    // report the line and retain the last valid value for this field.
    static float ParseFinite(string value)
    {
        float number = Cfg.F(value);
        if (float.IsNaN(number) || float.IsInfinity(number)) throw new FormatException();
        return number;
    }

    static Vector2 ParseButtonPosition(string value)
    {
        string[] parts = value.Split(',');
        if (parts.Length != 2) throw new FormatException();
        float x = ParseFinite(parts[0]);
        float y = ParseFinite(parts[1]);
        if (x < 0f || y < 0f) return new Vector2(-1f, -1f);
        return new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
    }

    static bool SetCommonKey(AceCameraCommon c, string k, string v, ref string pendingProfileName)
    {
        switch (k)
        {
            case "start_in_ace": c.StartInAce = Cfg.B(v); return true;
            case "cockpit_motion": c.CockpitMotion = Cfg.B(v); return true;
            case "head_motion": c.HeadMotion = Mathf.Clamp(ParseFinite(v), 0f, 2f); return true;
            case "head_fov": c.HeadFov = Mathf.Clamp(ParseFinite(v), 0f, 12f); return true;
            case "skip_views":
            case "head_views":
                var selected = k == "skip_views" ? c.SkipViews : c.HeadViews;
                foreach (string key in v.Split(','))
                    if (key.Trim().Length > 0 && key.Trim() != "-") selected.Add(key.Trim());
                return true;
            case "enabled": c.Enabled = Cfg.B(v); return true;
            case "profile":
            {
                int num;
                if (int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out num))
                {
                    c.ActiveProfile = Mathf.Max(0, num - 1);
                    pendingProfileName = null;
                }
                else if (v.Trim().Length > 0)
                {
                    pendingProfileName = v.Trim();
                }
                return true;
            }
            case "mode":
            case "style":
                // Legacy v0.1 compatibility
                if (v.Equals("dynamic", StringComparison.OrdinalIgnoreCase))
                {
                    c.ActiveProfile = 1;
                    pendingProfileName = "Dynamic";
                }
                else if (v.Equals("rigid", StringComparison.OrdinalIgnoreCase) || v.Equals("fixed", StringComparison.OrdinalIgnoreCase))
                {
                    c.ActiveProfile = 0;
                    pendingProfileName = "Rigid";
                }
                else
                {
                    c.ActiveProfile = Mathf.Max(0, Mathf.RoundToInt(ParseFinite(v)));
                }
                return true;
            default:
                return false;
        }
    }

    static bool SetPreference(AceCameraProfile c, string k, string v)
    {
        switch (k)
        {
            case "levelhorizon": c.LevelHorizon = Cfg.B(v); return true;
            case "uiscale": c.UiScale = ParseFinite(v); return true;
            case "button": c.ShowButton = Cfg.B(v); return true;
            case "buttonpos": c.ButtonPos = ParseButtonPosition(v); return true;
            case "key_menu": if (v.Length > 0) c.KeyMenu = Keys.Parse(v); return true;
            case "key_button": if (v.Length > 0) c.KeyButton = Keys.Parse(v); return true;
            case "key_profile":
            case "key_style":
                if (v.Length > 0) c.KeyProfile = Keys.Parse(v);
                return true;
            case "key_view": if (v.Length > 0) c.KeyView = Keys.Parse(v); return true;
            case "key_recenter": if (v.Length > 0) c.KeyRecenter = Keys.Parse(v); return true;
            case "key_target_hold":
            case "key_padlock":
                if (v.Length > 0) c.KeyTargetHold = Keys.Parse(v);
                return true;
            case "targetkeyhold": c.TargetKeyHoldEnabled = Cfg.B(v); return true;
            case "targetkeyholdtime": c.TargetKeyHoldTime = Mathf.Clamp(ParseFinite(v), 0.10f, 0.50f); return true;
            default: return false;
        }
    }

    static void SetProfileKey(AceCameraProfile p, string k, string v)
    {
        switch (k)
        {
            case "name": p.Name = v; break;
            default: SetPreference(p, k, v); break;
            case "basepitch": p.BasePitch = ParseFinite(v); break;
            case "aimheight": p.AimHeight = ParseFinite(v); break;
            case "recenter": p.AutoRecenter = Cfg.B(v); break;
            case "recenterdelay": p.RecenterDelay = ParseFinite(v); break;
            case "recenterspeed": p.RecenterSpeed = ParseFinite(v); break;
            case "inertia": p.Inertia = ParseFractionOrPercent(v); break;
            case "rollinertia": p.RollInertia = ParseFractionOrPercent(v); break;
            case "sway": p.Sway = ParseFractionOrPercent(v); break;
            case "aoablend": p.AoaBlend = ParseFractionOrPercent(v); break;
            case "aoalimit": p.AoaLimit = ParseFinite(v); break;
            case "speedfov": p.SpeedFovMax = ParseFinite(v); break;
            case "speedfovstart": p.SpeedFovStart = ParseFinite(v); break;
            case "speedfovfull": p.SpeedFovFull = ParseFinite(v); break;
            case "gfov": p.GFovMax = ParseFinite(v); break;
            case "fovsmooth": p.FovSmooth = ParseFinite(v); break;
            case "targethold": p.TargetHoldEnabled = Cfg.B(v); break;
            case "targetholdtoggle": p.TargetHoldToggle = Cfg.B(v); break;
            case "targetholdspeed": p.TargetHoldSpeed = ParseFinite(v); break;
            case "targetholdelev": p.TargetHoldElevation = ParseFinite(v); break;
            case "targetafterdeath": p.TargetAfterDeath = ParseFinite(v); break;
        }
    }

    static float ParseFractionOrPercent(string v)
    {
        bool hadPercent = v != null && v.IndexOf('%') >= 0;
        float f = ParseFinite(v);
        if (hadPercent || f > 1.001f) f *= 0.01f;
        return Mathf.Clamp01(f);
    }

    public static string Serialize(string version, AceCameraCommon c, IList<AceCameraProfile> profiles)
    {
        IList<AceCameraProfile> list = (profiles != null && profiles.Count > 0) ? profiles : CreateDefaultProfiles();
        int count = Mathf.Min(list.Count, AceCameraCommon.MaxProfiles);
        int active = Mathf.Clamp(c.ActiveProfile, 0, count - 1);

        var sb = new StringBuilder();
        sb.AppendLine(Cfg.Header("AceCamera", version, "Edit and save; changes apply within 1 second."));
        Cfg.Line(sb, "enabled", Cfg.Bs(c.Enabled), "enable Ace Camera view mode in the flight camera cycle");
        Cfg.Line(sb, "start_in_ace", Cfg.Bs(c.StartInAce), "start flights in Ace Camera without changing the saved default");
        Cfg.Line(sb, "cockpit_motion", Cfg.Bs(c.CockpitMotion), "Ace first-person motion on the stock cockpit");
        Cfg.Line(sb, "head_motion", Cfg.Fs(c.HeadMotion), "0-2, head response to acceleration, rotation and weather");
        Cfg.Line(sb, "head_fov", Cfg.Fs(c.HeadFov), "0-12 degrees of extra FOV at speed, suspended during manual zoom");
        Cfg.Line(sb, "skip_views", c.SkipViews.Count == 0 ? "-" : string.Join(",", c.SkipViews), "manual next and previous only");
        Cfg.Line(sb, "head_views", c.HeadViews.Count == 0 ? "-" : string.Join(",", c.HeadViews), "aircraft camera IDs with first-person effects");
        Cfg.Line(sb, "profile", (active + 1).ToString(CultureInfo.InvariantCulture), "active profile index (1..N) or profile name");

        for (int i = 0; i < count; i++)
        {
            sb.AppendLine();
            AceCameraProfile p = list[i] ?? AceCameraProfile.CreateDefaultForSlot(i);
            p.Clamp("Profile " + (i + 1));
            WriteProfile(sb, "profile" + (i + 1), p);
        }
        return sb.ToString();
    }

    static void WriteProfile(StringBuilder sb, string sectionName, AceCameraProfile p)
    {
        sb.Append('[').Append(sectionName).AppendLine("]");
        Cfg.Line(sb, "name", p.Name, "display name shown in the profile dropdown");
        Cfg.Line(sb, "levelhorizon", Cfg.Bs(p.LevelHorizon), "keep the horizon level in this profile");
        Cfg.Line(sb, "uiscale", Cfg.Fs(p.UiScale), "menu size, 0 = auto");
        Cfg.Line(sb, "button", Cfg.Bs(p.ShowButton), "on-screen button (Insert hides/shows all mod buttons)");
        Cfg.Line(sb, "buttonpos", Cfg.V2s(p.ButtonPos), "screen fraction, -1 = default slot on left mod bar");
        Cfg.Line(sb, "key_menu", Cfg.KeyName(p.KeyMenu), "Unity KeyCode name or None (no Ctrl/Shift/Alt held)");
        Cfg.Line(sb, "key_button", Cfg.KeyName(p.KeyButton), "toggle the camera button");
        Cfg.Line(sb, "key_profile", Cfg.KeyName(p.KeyProfile), "cycle through saved profiles");
        Cfg.Line(sb, "key_view", Cfg.KeyName(p.KeyView), "jump directly to Ace Camera view");
        Cfg.Line(sb, "key_recenter", Cfg.KeyName(p.KeyRecenter), "recenter camera behind aircraft");
        Cfg.Line(sb, "key_target_hold", Cfg.KeyName(p.KeyTargetHold), "dedicated target hold key (e.g. N, Mouse2, Mouse3=M4, Mouse4=M5; works while holding Shift/Ctrl)");
        Cfg.Line(sb, "targetkeyhold", Cfg.Bs(p.TargetKeyHoldEnabled), "game Next Target key: short tap switches target, long hold activates target hold");
        Cfg.Line(sb, "targetkeyholdtime", Cfg.Fs(p.TargetKeyHoldTime), "hold threshold for Next Target key (s, 0.10..0.50)");
        Cfg.Line(sb, "basepitch", Cfg.Fs(p.BasePitch), "default elevation angle behind aircraft (deg)");
        Cfg.Line(sb, "aimheight", Cfg.Fs(p.AimHeight), "vertical framing offset above aircraft (m)");
        Cfg.Line(sb, "recenter", Cfg.Bs(p.AutoRecenter), "auto-recenter after manual look stops");
        Cfg.Line(sb, "recenterdelay", Cfg.Fs(p.RecenterDelay), "delay before auto-recenter starts (s)");
        Cfg.Line(sb, "recenterspeed", Cfg.Fs(p.RecenterSpeed), "auto-recenter return rate (1/s)");
        Cfg.Line(sb, "inertia", Cfg.Fs(p.Inertia), "pitch/yaw follow inertia (0 = rigid lock, 1 = heavy lag)");
        Cfg.Line(sb, "rollinertia", Cfg.Fs(p.RollInertia), "roll follow inertia (0 = locked to wings, 1 = heavy lag)");
        Cfg.Line(sb, "sway", Cfg.Fs(p.Sway), "maneuver G-load / acceleration framing sway (0..1)");
        Cfg.Line(sb, "aoablend", Cfg.Fs(p.AoaBlend), "blend camera heading toward air-velocity vector (0..1)");
        Cfg.Line(sb, "aoalimit", Cfg.Fs(p.AoaLimit), "max camera deflection toward velocity vector (deg, 0..180)");
        Cfg.Line(sb, "speedfov", Cfg.Fs(p.SpeedFovMax), "extra FOV at high speed (deg)");
        Cfg.Line(sb, "speedfovstart", Cfg.Fs(p.SpeedFovStart), "TAS where speed FOV starts (m/s)");
        Cfg.Line(sb, "speedfovfull", Cfg.Fs(p.SpeedFovFull), "TAS where speed FOV peaks (m/s)");
        Cfg.Line(sb, "gfov", Cfg.Fs(p.GFovMax), "extra FOV at high G (deg, peaks at 9G)");
        Cfg.Line(sb, "fovsmooth", Cfg.Fs(p.FovSmooth), "FOV smoothing rate (1/s)");
        Cfg.Line(sb, "targethold", Cfg.Bs(p.TargetHoldEnabled), "enable target hold (padlock) tracking");
        Cfg.Line(sb, "targetholdtoggle", Cfg.Bs(p.TargetHoldToggle), "false = hold to track, true = toggle on press / long hold");
        Cfg.Line(sb, "targetholdspeed", Cfg.Fs(p.TargetHoldSpeed), "target hold transition rate (1/s)");
        Cfg.Line(sb, "targetholdelev", Cfg.Fs(p.TargetHoldElevation), "elevation lift above aircraft-target line (deg)");
        Cfg.Line(sb, "targetafterdeath", Cfg.Fs(p.TargetAfterDeath), "seconds to follow a destroyed target or hold its last direction (0-10, 0 = off)");
    }
}
