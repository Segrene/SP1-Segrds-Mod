// FlightHudGlitch.cs - External avionics/HUD interference channel for FlightHUD.
// Models sparse, sharp analog stroke-vector CRT malfunction:
// lines tear apart into offset shards, stretch or shrink in length, bow/kink sharply,
// and snap/bridge onto neighboring HUD lines (CRT beam-blanking failure),
// while keeping low visual density and native HUD phosphor color (minimal RGB noise).
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using UnityEngine;

public partial class FlightHud
{
    static float extGlitchIntensity;
    static float extGlitchDuration;
    static float extGlitchRemaining;
    static string extGlitchLabel = "";
    static string extGlitchSublabel = "";
    static int extGlitchSeed = 1009;
    static int faultRoll, faultMask;
    static float faultHold;
    static bool StrikeActive => extGlitchRemaining > 0f && extGlitchIntensity > 0.01f;

    static float extStaticIntensity;
    static float extStaticRemaining;
    static string extStaticLabel = "";

    static float extGlitchClock;
    static bool extHudRenderedThisFrame;
    static int extHudRenderedFrame = -1;

    readonly List<Seg> crtWorkSegs = new List<Seg>(2048);
    Texture2D mapGlitchNoiseTex;
    static readonly string[] MapGlitchCodes = { "NO SIGNAL", "WXR ERR", "MFD FAULT", "GPS LOST" };

    // ---- Public reflection-friendly API for external mods ----

    /// <summary>
    /// Triggers a decaying CRT/avionics interference burst (e.g., lightning strike EMP).
    /// </summary>
    public static void TriggerExternalGlitch(float intensity, float durationSeconds, string label, string sublabel, int seed)
    {
        float dur = Mathf.Clamp(durationSeconds, 0.2f, 20f);
        float amp = Mathf.Clamp(intensity, 0f, 2f);
        if (amp <= 0.001f) return;

        extGlitchIntensity = Mathf.Max(extGlitchIntensity, amp);
        extGlitchDuration = Mathf.Max(dur, extGlitchRemaining);
        extGlitchRemaining = Mathf.Max(extGlitchRemaining, dur);
        extGlitchLabel = label ?? "AVIONICS INTERFERENCE";
        extGlitchSublabel = sublabel ?? "";
        extGlitchSeed = seed != 0 ? seed : (int)(Time.frameCount * 265443576 + 9176);
        faultRoll = 0;
        RollWarningFault();
    }

    /// <summary>
    /// Sets short-TTL continuous pre-strike or low-level static interference (e.g., St. Elmo corona).
    /// </summary>
    public static void SetExternalStatic(float intensity, string warningLabel, float ttlSeconds)
    {
        float amp = Mathf.Clamp01(intensity);
        if (amp <= 0.001f || ttlSeconds <= 0f)
        {
            extStaticIntensity = 0f;
            extStaticRemaining = 0f;
            extStaticLabel = "";
            return;
        }
        extStaticIntensity = amp;
        extStaticRemaining = Mathf.Clamp(ttlSeconds, 0.05f, 5f);
        extStaticLabel = warningLabel ?? "";
    }

    /// <summary>Immediately clears all active external HUD glitch and static states.</summary>
    public static void ClearExternalGlitch()
    {
        extGlitchIntensity = 0f;
        extGlitchDuration = 0f;
        extGlitchRemaining = 0f;
        extGlitchLabel = "";
        extGlitchSublabel = "";
        extStaticIntensity = 0f;
        extStaticRemaining = 0f;
        extStaticLabel = "";
        extHudRenderedThisFrame = false;
    }

    /// <summary>Effective current interference strength (0..2).</summary>
    public static float ExternalGlitchLevel
    {
        get { return ComputeEffectiveGlitchLevel(extGlitchIntensity, extGlitchDuration, extGlitchRemaining, extStaticIntensity); }
    }

    /// <summary>True when FlightHUD is visible in flight and actively rendering external interference.</summary>
    public static bool IsExternalHudGlitchActive
    {
        get
        {
            return instance != null
                && ExternalGlitchLevel > 0.01f
                && extHudRenderedThisFrame
                && (Time.frameCount - extHudRenderedFrame) <= 2;
        }
    }

    internal static float ComputeEffectiveGlitchLevel(float burstIntensity, float burstDuration, float burstRemaining, float staticIntensity)
    {
        float burst = 0f;
        if (burstRemaining > 0f && burstDuration > 0.001f && burstIntensity > 0f)
        {
            float frac = Mathf.Clamp01(burstRemaining / burstDuration);
            float env = frac > 0.22f ? Mathf.Lerp(0.76f, 1f, (frac - 0.22f) / 0.78f) : (frac / 0.22f) * 0.76f;
            burst = burstIntensity * env;
        }
        return Mathf.Clamp(Mathf.Max(burst, staticIntensity * 0.45f), 0f, 2f);
    }

    void UpdateExternalGlitch()
    {
        if (!InFlight())
        {
            if (extGlitchRemaining > 0f || extStaticRemaining > 0f) ClearExternalGlitch();
            return;
        }
        if (Time.timeScale <= 0f) return;

        float dt = Time.deltaTime;
        extGlitchClock += dt;

        if (extGlitchRemaining > 0f)
        {
            extGlitchRemaining = Mathf.Max(0f, extGlitchRemaining - dt);
            if (StrikeActive && (faultHold -= dt) <= 0f) RollWarningFault();
            if (extGlitchRemaining <= 0f)
            {
                extGlitchIntensity = 0f;
                extGlitchDuration = 0f;
                extGlitchLabel = "";
                extGlitchSublabel = "";
            }
        }
        if (extStaticRemaining > 0f)
        {
            extStaticRemaining = Mathf.Max(0f, extStaticRemaining - dt);
            if (extStaticRemaining <= 0f)
            {
                extStaticIntensity = 0f;
                extStaticLabel = "";
            }
        }
    }

    struct CrtWarpParams
    {
        public float Level;
        public float Clock;
        public int Tick;              // ~24 Hz crisp stroke-glitch tick so shapes read sharply
        public int BandTick;          // ~14 Hz horizontal tear band tick
        public int Seed;
        public float SagSqueeze;      // 0..0.72 vertical deflection collapse on impact
        public float TearAmp;         // Sideways tear / H-sync shear amplitude (px)
        public float BendAmp;         // Line bow / kink deflection amplitude (px)
        public float JitterAmp;       // Crisp endpoint jitter (px)
        public float BridgeRange;     // Max distance for two HUD strokes to snap/bridge together (px)
        public float ScreenW;
        public float ScreenH;
        public float Scale;
    }

    CrtWarpParams BuildCrtParams(float level, bool inBurst, float age)
    {
        var p = new CrtWarpParams();
        p.Level = level;
        p.Clock = extGlitchClock;
        p.Tick = Mathf.FloorToInt(extGlitchClock * 24f);
        p.BandTick = Mathf.FloorToInt(extGlitchClock * 14f);
        p.Seed = extGlitchSeed;
        p.ScreenW = Mathf.Max(1f, W);
        p.ScreenH = Mathf.Max(1f, H);
        p.Scale = Mathf.Max(0.5f, S);

        // Impact CRT vertical deflection collapse sag (0.02..0.34 s)
        float sag = 0f;
        if (inBurst && age >= 0.02f && age <= 0.34f)
        {
            float peak = Mathf.Exp(-Mathf.Pow((age - 0.09f) / 0.07f, 2f));
            sag = Mathf.Clamp(peak * 0.70f * Mathf.Clamp01(level), 0f, 0.72f);
        }
        p.SagSqueeze = sag;

        float surge = inBurst ? (1f + 0.65f * Mathf.Exp(-age * 2.2f)) : 0.55f;
        float gain = level * surge * p.Scale;

        p.TearAmp = 76f * gain;
        p.BendAmp = 44f * gain;
        p.JitterAmp = 14f * gain;
        p.BridgeRange = Mathf.Clamp((180f + 130f * level) * p.Scale, 120f, 440f);
        return p;
    }

    // Applies crisp H-sync band offset + subtle high-freq deflection + impact sag to a point.
    static Vector2 ApplyBaseCrtField(Vector2 pt, CrtWarpParams p, int salt)
    {
        int band = Mathf.FloorToInt((pt.y / p.ScreenH) * 14f);
        int bandKey = p.Seed ^ (p.BandTick * 1103515245);
        int tickKey = p.Seed ^ (p.Tick * 265443576);

        float dx = 0f;
        float dy = 0f;

        // Sparse sharp H-sync horizontal slip bands (~35% of bands active at full level)
        if (GlitchHash01(bandKey, band * 41 + 3) < Mathf.Clamp01(p.Level * 0.36f))
            dx += GlitchHashSigned(bandKey + 7, band * 89 + 17) * p.TearAmp;

        // Crisp subtle endpoint jitter
        dx += GlitchHashSigned(tickKey + 13, salt * 37 + 1) * p.JitterAmp;
        dy += GlitchHashSigned(tickKey + 29, salt * 53 + 2) * (p.JitterAmp * 0.65f);

        float x = pt.x + dx;
        float y = pt.y + dy;

        if (p.SagSqueeze > 0.001f)
        {
            float cy = p.ScreenH * 0.5f;
            float cx = p.ScreenW * 0.5f;
            y = Mathf.Lerp(y, cy, p.SagSqueeze);
            x = cx + (x - cx) * (1f + p.SagSqueeze * 0.24f);
        }

        return new Vector2(x, y);
    }

    void ApplyExternalGlitch()
    {
        float level = ExternalGlitchLevel;
        if (level <= 0.01f)
        {
            extHudRenderedThisFrame = false;
            return;
        }

        extHudRenderedThisFrame = true;
        extHudRenderedFrame = Time.frameCount;

        float age = extGlitchDuration > 0f ? (extGlitchDuration - extGlitchRemaining) : 99f;
        bool inBurst = StrikeActive;
        CrtWarpParams p = BuildCrtParams(level, inBurst, age);

        // 1. Sparse stroke-vector CRT glitch: tear, stretch/shrink, bend/kink, and snap/bridge together
        DistortStrokeList(farSegs, p, true);
        DistortStrokeList(topSegs, p, false);

        // 2. Warp labels cleanly along the same field + sparse phosphor flicker & digit scramble
        WarpCrtLabelList(lbls, p);
        WarpRoute(p, inBurst);

        // 3. Minimal sparse monochrome phosphor retrace lines & minimap static
        if (inBurst || extStaticIntensity > 0.35f)
            AddSparseRetraceLines(p, inBurst);

        // 4. Native FlightHUD alert banner
        DrawExternalGlitchBanner(inBurst, p);
    }

    // Keep both eyes on the same fault pattern. Split world strokes in screen
    // space, retaining reciprocal depth at the break and never joining gates.
    void WarpRoute(CrtWarpParams p, bool inBurst)
    {
        int key = p.Seed ^ (p.BandTick * 265443576);
        float strength = inBurst ? Mathf.Clamp01(p.Level * 1.35f) : 0f;
        int count = routeSegs.Count;
        for (int i = 0; i < count; i++)
        {
            Seg s = routeSegs[i];
            float tear = s.InvZA > 0f ? strength : 0f;
            int salt = 731 + i * 17;
            bool split = (s.B - s.A).sqrMagnitude > 144f * p.Scale * p.Scale &&
                         GlitchHash01(key, salt) < tear * 0.65f;
            s.A = RouteWarp(s.A, p, key, tear);
            s.B = RouteWarp(s.B, p, key, tear);
            float gain = RouteGain(key, i, p.Level);
            s.CA.a *= gain;
            s.CB.a *= gain;
            if (split && gain > 0f)
            {
                float t = 0.22f + 0.56f * GlitchHash01(key, salt + 1);
                Vector2 cut = Vector2.Lerp(s.A, s.B, t);
                float depth = Mathf.Lerp(s.InvZA, s.InvZB, t);
                float sign = GlitchHash01(key, salt + 2) < 0.5f ? -1f : 1f;
                Vector2 slip = new Vector2(sign * (10f + 22f * GlitchHash01(key, salt + 3)),
                    6f * GlitchHashSigned(key, salt + 4)) * (tear * p.Scale);
                Seg tail = s;
                s.B = cut;
                tail.A = cut + slip;
                tail.B += slip;
                s.InvZB = tail.InvZA = depth;
                routeSegs.Add(tail);
            }
            routeSegs[i] = s;
        }
        count = routeLabels.Count;
        for (int i = 0; i < count; i++)
        {
            Lbl l = routeLabels[i];
            l.P = RouteWarp(l.P, p, key, strength);
            l.C.a *= RouteGain(key, i + 127, p.Level);
            routeLabels[i] = l;
            // A displaced, dim second trace without changing waypoint IDs or ranges.
            if (strength > 0f && l.C.a > 0.01f && GlitchHash01(key, i + 991) < 0.68f * strength)
            {
                l.P += new Vector2(24f * GlitchHashSigned(key, i + 1017), -5f) * (strength * p.Scale);
                l.C.a *= 0.42f * strength;
                routeLabels.Add(l);
            }
        }
    }

    static Vector2 RouteWarp(Vector2 point, CrtWarpParams p, int key, float strength)
    {
        Vector2 warped = ApplyBaseCrtField(point, p, 731);
        if (strength <= 0f) return warped;
        // Narrow scan bands break up even small rings, unlike full-height HUD bands.
        int row = Mathf.FloorToInt(point.y / (9f * p.Scale));
        return warped + new Vector2(26f * GlitchHashSigned(key, row * 53 + 17),
            7f * GlitchHashSigned(key, row * 31 + 7)) * (strength * p.Scale);
    }

    static float RouteGain(int key, int index, float level)
    {
        float r = GlitchHash01(key, index * 41 + 317);
        return Mathf.Lerp(1f, r < 0.16f ? 0f : 0.5f + 0.5f * r, Mathf.Clamp01(level));
    }

    // Sample independently of the aircraft, frame rate and eye being rendered.
    // Both bits may be clear or set, and the same combination may repeat.
    static void RollWarningFault()
    {
        int salt = ++faultRoll * 37;
        faultMask = Mathf.Min(3, (int)(GlitchHash01(extGlitchSeed, salt) * 4f));
        faultHold = Mathf.Lerp(0.16f, 0.30f, GlitchHash01(extGlitchSeed, salt + 1));
    }

    void DrawWarningFault(Vector2 point, int size, bool showPull, bool showStall)
    {
        // One moving centre for both legends. Only their brightness varies independently.
        int key = extGlitchSeed ^ (Mathf.FloorToInt(extGlitchClock * 14f) * 265443576);
        float strength = Mathf.Clamp01(ExternalGlitchLevel);
        point += new Vector2(GlitchHashSigned(key, 313) * 7f, GlitchHashSigned(key, 314) * 3f)
            * (strength * S);
        if (showPull)
        {
            Color ink = cfg.PullColor;
            ink.a *= 1f - 0.52f * strength * GlitchHash01(key, 315);
            Label(point, "PULL UP", size, TextAnchor.MiddleCenter, ink, false);
        }
        if (showStall)
        {
            Color ink = cfg.StallColor;
            ink.a *= 1f - 0.52f * strength * GlitchHash01(key, 729);
            Label(point, "STALL", size, TextAnchor.MiddleCenter, ink, false);
        }
    }

    void DistortStrokeList(List<Seg> list, CrtWarpParams p, bool isFar)
    {
        if (list == null || list.Count == 0) return;

        crtWorkSegs.Clear();
        int n = list.Count;
        int tickKey = p.Seed ^ (p.Tick * 265443576);
        float activeFrac = Mathf.Clamp01(p.Level * 0.78f);
        float dropProb = Mathf.Clamp(p.Level * 0.22f + p.SagSqueeze * 0.30f, 0f, 0.48f);
        float bloomMix = Mathf.Clamp01(p.Level * 0.16f + p.SagSqueeze * 0.45f);
        Color palePhosphor = Color.Lerp(cfg.Color, Color.white, 0.62f);

        // Keep total bridging strokes sparse so the screen never clogs
        int bridgeBudget = Mathf.Clamp(Mathf.RoundToInt((isFar ? 14 : 10) * p.Level), 3, 22);
        int bridgesUsed = 0;

        for (int i = 0; i < n; i++)
        {
            Seg orig = list[i];
            int salt = (i + 1) * 71 + (isFar ? 11 : 43);

            if (GlitchHash01(tickKey, salt + 3) < dropProb) continue;

            float flick = Mathf.Lerp(0.60f, 1.0f, GlitchHash01(tickKey + 17, salt + 5));
            Color ca = Color.Lerp(orig.CA, palePhosphor, bloomMix); ca.a = Mathf.Clamp01(orig.CA.a * flick);
            Color cb = Color.Lerp(orig.CB, palePhosphor, bloomMix); cb.a = Mathf.Clamp01(orig.CB.a * flick);
            float w = orig.W * (1f + p.SagSqueeze * 0.40f);

            Vector2 a = ApplyBaseCrtField(orig.A, p, salt + 1);
            Vector2 b = ApplyBaseCrtField(orig.B, p, salt + 2);

            float roll = GlitchHash01(tickKey + 31, salt + 9);

            // Leave a clean fraction untouched beyond base field so density stays low and graphic
            if (roll > activeFrac)
            {
                crtWorkSegs.Add(new Seg { A = a, B = b, W = w, CA = ca, CB = cb });
                continue;
            }

            // Pick one crisp stroke distortion mode for this line:
            //   0..0.26 : Stretch or shrink length (short stub or overshot elongated beam)
            //   0.26..0.52 : Tear apart into 2 offset broken shards
            //   0.52..0.76 : Bend / kink cleanly at 1-2 mid-vertices
            //   0.76..1.00 : Snap endpoint onto a neighboring stroke OR bridge between two lines (CRT blanking fault)
            float mode = roll / Mathf.Max(0.01f, activeFrac);

            if (mode < 0.26f)
            {
                // Stretch (1.30x..2.25x) or shrink (0.20x..0.62x)
                float sRand = GlitchHash01(tickKey + 47, salt + 13);
                float scale = sRand < 0.48f
                    ? Mathf.Lerp(0.20f, 0.62f, sRand / 0.48f)
                    : Mathf.Lerp(1.30f, 2.25f, (sRand - 0.48f) / 0.52f);
                float pivotT = GlitchHash01(tickKey + 53, salt + 15) < 0.35f ? 0f
                             : (GlitchHash01(tickKey + 59, salt + 16) < 0.5f ? 0.5f : 1f);
                Vector2 pivot = Vector2.Lerp(a, b, pivotT);
                Vector2 na = pivot + (a - pivot) * scale;
                Vector2 nb = pivot + (b - pivot) * scale;
                crtWorkSegs.Add(new Seg { A = na, B = nb, W = w, CA = ca, CB = cb });
            }
            else if (mode < 0.52f)
            {
                // Tear apart into 2 sharp offset shards with a clean gap/step
                float splitT = Mathf.Lerp(0.25f, 0.75f, GlitchHash01(tickKey + 67, salt + 19));
                Vector2 mid = Vector2.Lerp(a, b, splitT);
                Color cm = Color.Lerp(ca, cb, splitT);
                Vector2 dir = b - a;
                float len = dir.magnitude;
                Vector2 nrm = len > 0.1f ? new Vector2(-dir.y / len, dir.x / len) : Vector2.up;

                float tearX = GlitchHashSigned(tickKey + 71, salt + 21) * p.TearAmp * 0.95f;
                float tearN = GlitchHashSigned(tickKey + 73, salt + 22) * p.BendAmp * 0.55f;
                Vector2 shiftA = new Vector2(tearX * 0.35f, 0f) + nrm * (tearN * 0.4f);
                Vector2 shiftB = new Vector2(-tearX * 0.65f, 0f) - nrm * (tearN * 0.6f);

                // Optional gap or slight stretch on one shard
                Vector2 gap = dir * (0.08f * GlitchHash01(tickKey + 79, salt + 23));
                crtWorkSegs.Add(new Seg { A = a + shiftA, B = mid - gap + shiftA, W = w, CA = ca, CB = cm });
                crtWorkSegs.Add(new Seg { A = mid + gap + shiftB, B = b + shiftB, W = w, CA = cm, CB = cb });
            }
            else if (mode < 0.76f)
            {
                // Clean sharp bend / bow (only 2-3 segments — never cluttered!)
                Vector2 d = b - a;
                float len = d.magnitude;
                if (len < 6f)
                {
                    crtWorkSegs.Add(new Seg { A = a, B = b, W = w, CA = ca, CB = cb });
                }
                else
                {
                    Vector2 nrm = new Vector2(-d.y / len, d.x / len);
                    float bend1 = GlitchHashSigned(tickKey + 83, salt + 25) * p.BendAmp;
                    bool sCurve = GlitchHash01(tickKey + 89, salt + 27) < 0.45f;
                    if (sCurve)
                    {
                        float bend2 = -bend1 * Mathf.Lerp(0.6f, 1.2f, GlitchHash01(tickKey + 97, salt + 28));
                        Vector2 p1 = Vector2.Lerp(a, b, 0.33f) + nrm * bend1;
                        Vector2 p2 = Vector2.Lerp(a, b, 0.67f) + nrm * bend2;
                        Color c1 = Color.Lerp(ca, cb, 0.33f);
                        Color c2 = Color.Lerp(ca, cb, 0.67f);
                        crtWorkSegs.Add(new Seg { A = a, B = p1, W = w, CA = ca, CB = c1 });
                        crtWorkSegs.Add(new Seg { A = p1, B = p2, W = w, CA = c1, CB = c2 });
                        crtWorkSegs.Add(new Seg { A = p2, B = b, W = w, CA = c2, CB = cb });
                    }
                    else
                    {
                        float kinkT = Mathf.Lerp(0.30f, 0.70f, GlitchHash01(tickKey + 101, salt + 29));
                        Vector2 pm = Vector2.Lerp(a, b, kinkT) + nrm * bend1;
                        Color cm = Color.Lerp(ca, cb, kinkT);
                        crtWorkSegs.Add(new Seg { A = a, B = pm, W = w, CA = ca, CB = cm });
                        crtWorkSegs.Add(new Seg { A = pm, B = b, W = w, CA = cm, CB = cb });
                    }
                }
            }
            else
            {
                // Snap/fuse endpoint onto a nearby HUD stroke OR bridge across with an unblanked CRT flyback stroke!
                int partner = FindNearbyStroke(list, i, b, p.BridgeRange, tickKey + salt);
                if (partner >= 0 && bridgesUsed < bridgeBudget)
                {
                    bridgesUsed++;
                    Seg other = list[partner];
                    int pSalt = (partner + 1) * 71 + (isFar ? 11 : 43);
                    Vector2 targetPt = GlitchHash01(tickKey + 107, salt + 31) < 0.5f
                        ? ApplyBaseCrtField(other.A, p, pSalt + 1)
                        : ApplyBaseCrtField(other.B, p, pSalt + 2);

                    bool fuseEndpoint = GlitchHash01(tickKey + 109, salt + 33) < 0.55f;
                    if (fuseEndpoint)
                    {
                        // Pull endpoint B straight onto the partner line so two HUD elements stick/merge together!
                        crtWorkSegs.Add(new Seg { A = a, B = targetPt, W = w, CA = ca, CB = cb });
                    }
                    else
                    {
                        // Keep original stroke + add sharp unblanked CRT beam-jump bridge connecting B -> partner
                        crtWorkSegs.Add(new Seg { A = a, B = b, W = w, CA = ca, CB = cb });
                        Color brA = new Color(cb.r, cb.g, cb.b, cb.a * 0.75f);
                        Color brB = new Color(ca.r, ca.g, ca.b, ca.a * 0.55f);
                        crtWorkSegs.Add(new Seg { A = b, B = targetPt, W = Mathf.Max(1f, w * 0.72f), CA = brA, CB = brB });
                    }
                }
                else
                {
                    crtWorkSegs.Add(new Seg { A = a, B = b, W = w, CA = ca, CB = cb });
                }
            }
        }

        list.Clear();
        list.AddRange(crtWorkSegs);
    }

    static int FindNearbyStroke(List<Seg> list, int selfIdx, Vector2 fromPt, float maxDist, int seed)
    {
        int n = list.Count;
        if (n < 2) return -1;
        float maxSq = maxDist * maxDist;
        float minSq = 144f; // Ignore coincident endpoints (< 12 px) so snaps/bridges are clearly visible
        int best = -1;
        float bestSq = maxSq;

        // Sample a bounded window of neighboring & strided strokes (O(1) per segment)
        int probes = Mathf.Min(18, n - 1);
        int start = (selfIdx + 1 + (Mathf.Abs(seed) % Mathf.Max(1, n - 1))) % n;
        for (int k = 0; k < probes; k++)
        {
            int j = (start + k * 3) % n;
            if (j == selfIdx) continue;
            float dSq = (list[j].A - fromPt).sqrMagnitude;
            if (dSq >= minSq && dSq < bestSq)
            {
                bestSq = dSq;
                best = j;
            }
        }
        return best;
    }

    void WarpCrtLabelList(List<Lbl> list, CrtWarpParams p)
    {
        if (list == null || list.Count == 0) return;
        float dropProb = Mathf.Clamp(p.Level * 0.14f + p.SagSqueeze * 0.40f, 0f, 0.48f);
        float bloomMix = Mathf.Clamp01(p.Level * 0.16f + p.SagSqueeze * 0.42f);
        Color palePhosphor = Color.Lerp(cfg.Color, Color.white, 0.62f);
        int tickKey = p.Seed ^ (p.Tick * 265443576);

        int write = 0;
        for (int i = 0; i < list.Count; i++)
        {
            Lbl l = list[i];
            if (GlitchHash01(tickKey, i * 29 + 11) < dropProb) continue;

            l.P = ApplyBaseCrtField(l.P, p, (i + 1) * 53);

            if (!string.IsNullOrEmpty(l.S))
                l.S = ScrambleTelemetryText(l.S, p.Level, tickKey ^ (i * 97));

            float flick = Mathf.Lerp(0.58f, 1.0f, GlitchHash01(tickKey + 31, i * 17 + 3));
            Color c = Color.Lerp(l.C, palePhosphor, bloomMix);
            c.a = Mathf.Clamp01(l.C.a * flick);
            l.C = c;

            list[write++] = l;
        }
        if (write < list.Count) list.RemoveRange(write, list.Count - write);
    }

    internal static string ScrambleTelemetryText(string text, float level, int seed)
    {
        if (string.IsNullOrEmpty(text) || level <= 0.10f) return text;

        bool hasDigit = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] >= '0' && text[i] <= '9') { hasDigit = true; break; }
        }
        if (!hasDigit) return text;

        float mode = GlitchHash01(seed, 5);
        if (text.Length <= 6 && mode < Mathf.Clamp01(level * 0.18f))
        {
            float m2 = GlitchHash01(seed, 19);
            if (m2 < 0.55f) return "---";
            if (m2 < 0.82f) return "ERR";
            return "888";
        }

        char[] chars = text.ToCharArray();
        float digitProb = Mathf.Clamp01(level * 0.55f);
        bool changed = false;
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= '0' && chars[i] <= '9')
            {
                float dr = GlitchHash01(seed, i * 31 + 13);
                if (dr < digitProb)
                {
                    if (dr < digitProb * 0.16f) chars[i] = '-';
                    else chars[i] = (char)('0' + (Mathf.Abs(seed + i * 73) % 10));
                    changed = true;
                }
            }
        }
        return changed ? new string(chars) : text;
    }

    void AddSparseRetraceLines(CrtWarpParams p, bool inBurst)
    {
        // Keep retrace strokes intentionally sparse (2..6 clean phosphor lines, zero clutter)
        Color phosphor = Color.Lerp(cfg.Color, Color.white, 0.42f);
        int count = Mathf.Clamp(Mathf.RoundToInt((inBurst ? 4 : 2) * p.Level), 1, 6);
        int seed = p.Seed ^ (p.Tick * 265443576);

        for (int i = 0; i < count; i++)
        {
            float y = GlitchHash01(seed, i * 11 + 1) * H;
            float x0 = GlitchHash01(seed, i * 11 + 2) * W * 0.65f;
            float len = Mathf.Lerp(W * 0.12f, W * 0.48f, GlitchHash01(seed, i * 11 + 3));
            float w = Mathf.Lerp(0.9f, 1.8f, GlitchHash01(seed, i * 11 + 4)) * S;
            float a = Mathf.Clamp01(p.Level * 0.28f + p.SagSqueeze * 0.35f);
            Color col = new Color(phosphor.r, phosphor.g, phosphor.b, a);

            Vector2 a0 = ApplyBaseCrtField(new Vector2(x0, y), p, i * 17 + 1);
            Vector2 b0 = ApplyBaseCrtField(new Vector2(x0 + len, y + GlitchHashSigned(seed, i * 19) * 18f * S), p, i * 17 + 2);
            topSegs.Add(new Seg { A = a0, B = b0, W = w, CA = col, CB = col });
        }

        if (p.SagSqueeze > 0.25f)
        {
            float cy = H * 0.5f;
            Color beam = new Color(phosphor.r, phosphor.g, phosphor.b, Mathf.Clamp01(p.SagSqueeze * 0.85f));
            topSegs.Add(new Seg { A = new Vector2(0f, cy), B = new Vector2(W, cy), W = (2.0f + 4.0f * p.SagSqueeze) * S, CA = beam, CB = beam });
        }

        if (mapVisible && map.Half > 8f)
        {
            int bars = Mathf.Clamp(Mathf.RoundToInt(7 * p.Level), 2, 12);
            for (int i = 0; i < bars; i++)
            {
                float my = map.Center.y + GlitchHashSigned(seed + 83, i * 7 + 1) * map.Half * 0.94f;
                float mx0 = map.Center.x + GlitchHashSigned(seed + 83, i * 7 + 2) * map.Half * 0.82f;
                float mlen = Mathf.Lerp(map.Half * 0.30f, map.Half * 1.45f, GlitchHash01(seed + 83, i * 7 + 3));
                float mx1 = Mathf.Clamp(mx0 + mlen, map.Center.x - map.Half, map.Center.x + map.Half);
                mx0 = Mathf.Clamp(mx0, map.Center.x - map.Half, map.Center.x + map.Half);
                Color mc = GlitchHash01(seed + 83, i * 7 + 5) < 0.35f
                    ? new Color(0.25f, 0.95f, 1.0f, Mathf.Clamp01(p.Level * 0.62f))
                    : new Color(phosphor.r, phosphor.g, phosphor.b, Mathf.Clamp01(p.Level * 0.55f));
                topSegs.Add(new Seg { A = new Vector2(mx0, my), B = new Vector2(mx1, my), W = Mathf.Max(1.0f, 1.6f * S), CA = mc, CB = mc });
            }

            if (inBurst && p.Level > 0.38f && GlitchHash01(seed + 199, p.BandTick) < 0.72f)
            {
                int codeIdx = Mathf.Abs(p.Seed + (p.BandTick / 2)) % MapGlitchCodes.Length;
                Color errCol = (p.BandTick & 1) == 0
                    ? new Color(1.0f, 0.28f, 0.24f, Mathf.Clamp01(p.Level * 0.92f))
                    : new Color(0.45f, 0.98f, 1.0f, Mathf.Clamp01(p.Level * 0.88f));
                int errSize = Mathf.Max(10, Mathf.RoundToInt(14f * map.Scale));
                Vector2 errPos = map.Center + new Vector2(
                    GlitchHashSigned(seed + 211, p.Tick) * map.Half * 0.14f,
                    GlitchHashSigned(seed + 223, p.Tick) * map.Half * 0.12f);
                Label(errPos, MapGlitchCodes[codeIdx], errSize, TextAnchor.MiddleCenter, errCol, false);
            }
        }
    }

    void DisposeGlitchResources()
    {
        if (mapGlitchNoiseTex != null)
        {
            Destroy(mapGlitchNoiseTex);
            mapGlitchNoiseTex = null;
        }
    }

    Texture2D EnsureMapGlitchNoiseTexture()
    {
        if (mapGlitchNoiseTex != null) return mapGlitchNoiseTex;
        const int sz = 64;
        var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Point;
        var px = new Color32[sz * sz];
        int rng = 941083;
        for (int i = 0; i < px.Length; i++)
        {
            float v = GlitchHash01(rng, i * 17 + 5);
            float cPick = GlitchHash01(rng + 37, i * 29 + 11);
            byte r, g, b, a;
            if (v < 0.22f)
            {
                // Dark digital dropout grain
                r = 4; g = 10; b = 14; a = 215;
            }
            else if (v > 0.84f)
            {
                // Bright static snow + sparse digital chroma speckles
                if (cPick < 0.25f) { r = 60; g = 255; b = 255; }
                else if (cPick < 0.45f) { r = 255; g = 55; b = 170; }
                else if (cPick < 0.65f) { r = 110; g = 255; b = 135; }
                else { r = 245; g = 250; b = 255; }
                a = 235;
            }
            else
            {
                byte lum = (byte)Mathf.RoundToInt(Mathf.Lerp(32f, 185f, v));
                r = lum;
                g = (byte)Mathf.Min(255, lum + 18);
                b = (byte)Mathf.Min(255, lum + 12);
                a = (byte)Mathf.RoundToInt(Mathf.Lerp(45f, 165f, GlitchHash01(rng + 71, i * 13 + 3)));
            }
            px[i] = new Color32(r, g, b, a);
        }
        tex.SetPixels32(px);
        tex.Apply(false, false);
        mapGlitchNoiseTex = tex;
        return mapGlitchNoiseTex;
    }

    // Pure testable slice distortion helper for glitched minimap raster rendering.
    internal static void ComputeMapGlitchSlice(
        int sliceIndex,
        int sliceCount,
        float level,
        int seed,
        int tick,
        out float uvShiftX,
        out float uvShiftY,
        out float uvScaleX,
        out bool blanked,
        out bool chromaSplit)
    {
        int key = seed ^ (tick * 265443576);
        int salt = sliceIndex * 53 + 17;
        float roll = GlitchHash01(key, salt);
        float activeProb = Mathf.Clamp01(level * 0.78f);

        uvShiftX = 0f;
        uvShiftY = 0f;
        uvScaleX = 1f;
        blanked = false;
        chromaSplit = false;

        if (roll >= activeProb || sliceCount <= 0) return;

        float mag = Mathf.Clamp(level, 0f, 1.8f);
        uvShiftX = GlitchHashSigned(key + 11, salt + 3) * 0.44f * mag;
        uvShiftY = GlitchHashSigned(key + 23, salt + 7) * 0.16f * mag;
        float scRoll = GlitchHash01(key + 31, salt + 13);
        if (scRoll < 0.32f) uvScaleX = Mathf.Lerp(0.55f, 1.55f, scRoll / 0.32f);
        blanked = GlitchHash01(key + 43, salt + 19) < Mathf.Clamp(level * 0.15f, 0f, 0.28f);
        chromaSplit = !blanked && GlitchHash01(key + 59, salt + 29) < Mathf.Clamp(level * 0.48f, 0f, 0.65f);
    }

    // Draws horizontally torn, row-jumped, chroma-split minimap terrain inside DrawMapBackground().
    void DrawGlitchedMapTerrain(bool ready, float level)
    {
        const int slices = 14;
        int tick = Mathf.FloorToInt(extGlitchClock * 22f);
        float invSlices = 1f / slices;
        Color baseTint = ready ? Color.white : (Color)TerrainChart.Ocean;

        PBegin();
        for (int s = 0; s < slices; s++)
        {
            float y0 = -1f + 2f * (s * invSlices);
            float y1 = -1f + 2f * ((s + 1) * invSlices);

            float shX, shY, scX;
            bool blanked, chroma;
            ComputeMapGlitchSlice(s, slices, level, extGlitchSeed, tick, out shX, out shY, out scX, out blanked, out chroma);

            if (blanked)
            {
                PColor(new Color(0.02f, 0.05f, 0.07f, 1f));
                EmitMapSliceQuad(y0, y1, 0f, 0f, 1f, false);
                continue;
            }

            // Slight digital luminance flicker on glitched bands
            float flick = Mathf.Lerp(0.76f, 1.12f, GlitchHash01(extGlitchSeed ^ (tick * 131), s * 19 + 5));
            Color col = new Color(
                Mathf.Clamp01(baseTint.r * flick),
                Mathf.Clamp01(baseTint.g * flick),
                Mathf.Clamp01(baseTint.b * flick),
                1f);
            PColor(col);
            EmitMapSliceQuad(y0, y1, shX, shY, scX, ready);

            // Digital RGB chromatic shear ghost on torn terrain slices
            if (ready && chroma)
            {
                float split = 0.08f * Mathf.Clamp(level, 0.3f, 1.6f);
                PColor(new Color(1.0f, 0.18f, 0.38f, Mathf.Clamp01(0.28f * level)));
                EmitMapSliceQuad(y0, y1, shX + split, shY, scX, true);
                PColor(new Color(0.12f, 0.96f, 1.0f, Mathf.Clamp01(0.28f * level)));
                EmitMapSliceQuad(y0, y1, shX - split, shY, scX, true);
            }
        }
        PEnd();
    }

    void EmitMapSliceQuad(float y0, float y1, float shiftX, float shiftY, float scaleX, bool ready)
    {
        float ux0 = -scaleX + shiftX;
        float ux1 = scaleX + shiftX;
        float uy0 = y0 + shiftY;
        float uy1 = y1 + shiftY;

        Vector2 uv00 = ready ? map.Uv(new Vector2(ux0, uy0), chart.Center, chart.Span) : Vector2.zero;
        Vector2 uv01 = ready ? map.Uv(new Vector2(ux0, uy1), chart.Center, chart.Span) : Vector2.zero;
        Vector2 uv11 = ready ? map.Uv(new Vector2(ux1, uy1), chart.Center, chart.Span) : Vector2.zero;
        Vector2 uv10 = ready ? map.Uv(new Vector2(ux1, uy0), chart.Center, chart.Span) : Vector2.zero;

        Vector2 p00 = map.Center + new Vector2(-1f, y0) * map.Half;
        Vector2 p01 = map.Center + new Vector2(-1f, y1) * map.Half;
        Vector2 p11 = map.Center + new Vector2(1f, y1) * map.Half;
        Vector2 p10 = map.Center + new Vector2(1f, y0) * map.Half;

        PTex(uv00.x, uv00.y); PVertex(p00.x, p00.y);
        PTex(uv01.x, uv01.y); PVertex(p01.x, p01.y);
        PTex(uv11.x, uv11.y); PVertex(p11.x, p11.y);
        PTex(uv10.x, uv10.y); PVertex(p10.x, p10.y);
    }

    // Overlays crisp animated pixel static snow, corrupted digital macroblocks, and scan bars inside the minimap.
    void DrawMapDigitalGlitchOverlay(float level)
    {
        if (level <= 0.01f || mapMaterial == null || map.Half < 8f) return;

        float minX = map.Center.x - map.Half;
        float maxX = map.Center.x + map.Half;
        float minY = map.Center.y - map.Half;
        float maxY = map.Center.y + map.Half;
        float span = map.Half * 2f;

        int tick = Mathf.FloorToInt(extGlitchClock * 24f);
        int key = extGlitchSeed ^ (tick * 265443576);

        // 1. Crisp point-filtered pixel static snow tiled across the minimap
        Texture2D noiseTex = EnsureMapGlitchNoiseTexture();
        if (noiseTex != null)
        {
            mapMaterial.mainTexture = noiseTex;
            if (PSetPass(mapMaterial))
            {
                float tile = Mathf.Lerp(1.1f, 2.2f, GlitchHash01(key, 3));
                float uOff = GlitchHash01(key, 7);
                float vOff = GlitchHash01(key, 11);
                float snowAlpha = Mathf.Clamp(level * 0.42f, 0.06f, 0.56f);

                PBegin();
                PColor(new Color(1f, 1f, 1f, snowAlpha));
                PTex(uOff, vOff);               PVertex(minX, minY);
                PTex(uOff, vOff + tile);        PVertex(minX, maxY);
                PTex(uOff + tile, vOff + tile); PVertex(maxX, maxY);
                PTex(uOff + tile, vOff);        PVertex(maxX, minY);
                PEnd();
            }
        }

        // 2. Digital corrupted macroblocks (coarse 16x16 grid tiles) + sharp digital scan tears
        mapMaterial.mainTexture = Texture2D.whiteTexture;
        if (!PSetPass(mapMaterial)) return;

        const int grid = 16;
        float cell = span / grid;
        int blockCount = Mathf.Clamp(Mathf.RoundToInt(16f * level), 4, 26);

        PBegin();
        for (int i = 0; i < blockCount; i++)
        {
            int gx = Mathf.FloorToInt(GlitchHash01(key + 17, i * 19 + 1) * grid);
            int gy = Mathf.FloorToInt(GlitchHash01(key + 17, i * 19 + 2) * grid);
            int gw = 1 + Mathf.FloorToInt(GlitchHash01(key + 17, i * 19 + 3) * 5.2f);
            int gh = 1 + (GlitchHash01(key + 17, i * 19 + 4) < 0.28f ? 1 : 0);

            float x0 = minX + gx * cell;
            float y0 = minY + gy * cell;
            float x1 = Mathf.Min(maxX, x0 + gw * cell);
            float y1 = Mathf.Min(maxY, y0 + gh * cell);
            if (x1 <= x0 || y1 <= y0) continue;

            float pick = GlitchHash01(key + 31, i * 23 + 5);
            float a = Mathf.Clamp01(level * Mathf.Lerp(0.38f, 0.84f, GlitchHash01(key + 41, i * 29 + 7)));
            Color c;
            if (pick < 0.30f)      c = new Color(0.02f, 0.05f, 0.07f, Mathf.Min(0.92f, a + 0.12f)); // dead black tile
            else if (pick < 0.54f) c = new Color(0.18f, 0.96f, 1.00f, a * 0.72f);                    // digital cyan
            else if (pick < 0.74f) c = new Color(0.24f, 1.00f, 0.42f, a * 0.70f);                    // radar green
            else if (pick < 0.88f) c = new Color(1.00f, 0.18f, 0.62f, a * 0.68f);                    // chroma magenta
            else                   c = new Color(0.96f, 0.99f, 1.00f, a * 0.78f);                    // white flash tile

            PColor(c);
            PTex(0f, 0f); PVertex(x0, y0);
            PTex(0f, 1f); PVertex(x0, y1);
            PTex(1f, 1f); PVertex(x1, y1);
            PTex(1f, 0f); PVertex(x1, y0);
        }

        // Sharp horizontal digital scanline sync tears spanning the minimap
        int tears = Mathf.Clamp(Mathf.RoundToInt(4f * level), 1, 6);
        for (int i = 0; i < tears; i++)
        {
            float ty = minY + GlitchHash01(key + 73, i * 13 + 1) * (span - 3f);
            float th = Mathf.Max(1.2f, Mathf.Lerp(1.2f, 3.2f, GlitchHash01(key + 73, i * 13 + 2)) * map.Scale);
            float ty1 = Mathf.Min(maxY, ty + th);
            Color tc = (i & 1) == 0
                ? new Color(0.32f, 0.98f, 1.0f, Mathf.Clamp01(level * 0.58f))
                : new Color(1.0f, 0.98f, 0.96f, Mathf.Clamp01(level * 0.52f));
            PColor(tc);
            PTex(0f, 0f); PVertex(minX, ty);
            PTex(0f, 1f); PVertex(minX, ty1);
            PTex(1f, 1f); PVertex(maxX, ty1);
            PTex(1f, 0f); PVertex(maxX, ty);
        }
        PEnd();
    }

    void DrawExternalGlitchBanner(bool inBurst, CrtWarpParams p)
    {
        string mainText = inBurst ? extGlitchLabel : extStaticLabel;
        string subText = inBurst ? extGlitchSublabel : "";
        if (string.IsNullOrEmpty(mainText)) return;

        float pulse = 0.68f + 0.32f * Mathf.Sin(extGlitchClock * 24f);
        float yTop = H * 0.21f;

        Color baseCol = inBurst
            ? Color.Lerp(cfg.StallColor, cfg.PullColor, Mathf.Clamp01(p.Level * 0.65f))
            : Color.Lerp(cfg.Color, Color.white, 0.35f);
        Color mainCol = new Color(baseCol.r, baseCol.g, baseCol.b, pulse);

        int mainSize = Mathf.RoundToInt(22f * S);
        int subSize = Mathf.RoundToInt(14f * S);

        if (inBurst)
        {
            float halfW = Mathf.Clamp(mainText.Length * mainSize * 0.36f + 24f * S, 130f * S, W * 0.42f);
            float boxTop = yTop - 16f * S;
            float boxBot = boxTop + (string.IsNullOrEmpty(subText) ? (34f * S) : (56f * S));
            float x0 = W * 0.5f - halfW;
            float x1 = W * 0.5f + halfW;
            Vector2 tl = ApplyBaseCrtField(G(x0, boxTop), p, 301);
            Vector2 tr = ApplyBaseCrtField(G(x1, boxTop), p, 302);
            Vector2 br = ApplyBaseCrtField(G(x1, boxBot), p, 303);
            Vector2 bl = ApplyBaseCrtField(G(x0, boxBot), p, 304);
            float bw = Mathf.Max(1.5f, 2f * S);
            topSegs.Add(new Seg { A = tl, B = tr, W = bw, CA = mainCol, CB = mainCol });
            topSegs.Add(new Seg { A = tr, B = br, W = bw, CA = mainCol, CB = mainCol });
            topSegs.Add(new Seg { A = br, B = bl, W = bw, CA = mainCol, CB = mainCol });
            topSegs.Add(new Seg { A = bl, B = tl, W = bw, CA = mainCol, CB = mainCol });
        }

        Vector2 mainPos = ApplyBaseCrtField(G(W * 0.5f, yTop), p, 701);
        Label(mainPos, mainText, mainSize, TextAnchor.MiddleCenter, mainCol, false);
        if (!string.IsNullOrEmpty(subText))
        {
            Color subCol = Color.Lerp(cfg.Color, Color.white, 0.45f);
            subCol.a = pulse * 0.90f;
            Vector2 subPos = ApplyBaseCrtField(G(W * 0.5f, yTop + 24f * S), p, 709);
            Label(subPos, subText, subSize, TextAnchor.MiddleCenter, subCol, false);
        }
    }

    static float GlitchHash01(int a, int b)
    {
        int n = a * 374761393 + b * 668265263;
        n = (n ^ (n >> 13)) * 1274126177;
        n ^= (n >> 16);
        return (n & 0x7fffffff) / 2147483647f;
    }

    static float GlitchHashSigned(int a, int b)
    {
        return GlitchHash01(a, b) * 2f - 1f;
    }
}
