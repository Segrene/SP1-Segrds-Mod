// StormFieldSolver.cs - Pure deterministic 3D wind, turbulence, storm cloud cell field, and lightning math.
// Zero scene/MonoBehaviour dependencies so every equation can be verified in offline unit tests.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using UnityEngine;

public struct StormCell
{
    public Vector3 AbsCenter;        // Absolute world coordinates (X, Z horizontal; Y = mid-altitude)
    public float BaseAlt;            // Cloud base altitude (m)
    public float TopAlt;             // Cloud top altitude (m)
    public float Radius;             // Horizontal radius (m)
    public float UpdraftStrength;    // Core convective updraft (m/s)
    public float Charge;             // Intrinsic electrical activity 0.5..1.5
    public int Seed;                 // Deterministic visual puff seed
    internal int Layer;              // Vertical tier of an ordinary weather tile
    public float Visibility;
    internal double WorldX, WorldZ; // Sub-metre advection even far from the world origin
    public bool Tower;
    public int Group;
    public Vector3 FlashOffset;          // Bolt origin relative to the advecting cell, in metres.
    public float FlashGlow;          // Transient intra-cloud lightning illumination 0..1
}

public struct AtmosphereSample
{
    public Vector3 BaseWind;               // Steady altitude-sheared wind (m/s)
    public Vector3 GustWind;               // Turbulent 3D wind perturbation (m/s)
    public Vector3 ConvectiveDraft;        // Storm cell vertical updraft/downdraft (m/s)
    public Vector3 TotalWind;              // Sum injected into AircraftScript.WindVelocity (m/s)
    public Vector3 LocalAngularBuffet;     // Target angular acceleration (pitch, yaw, roll rad/s^2)
    public float TurbulenceLevel;          // Normalized instantaneous buffeting 0..2+
    public float CloudImmersion;           // 0..1 depth inside nearest 3D storm cell or high cloud deck
    public float DeckImmersion;            // 0..1 immersion specifically inside high-altitude overcast cloud deck
    public float AboveCloudDeck;           // 0..1 clear-sky breakout factor above CloudDeckTopAltM
    public float ElectricHazard;           // 0..1 instantaneous lightning charge environment
    public int NearestCellIndex;           // -1 if no cells
    public float NearestCellDist;          // Distance to nearest cell center (m)
}

public struct StrikeImpulse
{
    public Vector3 WorldLinearImpulse;     // N*s applied cleanly across aircraft mass
    public Vector3 LocalAngularVelocityKick; // rad/s kick (pitch, yaw, roll)
}

public static class StormNoise
{
    static float Hash3(int x, int y, int z)
    {
        int n = x * 374761393 + y * 668265263 + z * 1274126177;
        n = (n ^ (n >> 13)) * 1274126177;
        n ^= (n >> 16);
        return ((n & 0x7fffffff) / 1073741823.5f) - 1f; // -1..1
    }

    static float Fade(float t)
    {
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    // Smooth continuous 3D value noise in [-1, 1].
    public static float Value3D(float x, float y, float z)
    {
        int x0 = Mathf.FloorToInt(x);
        int y0 = Mathf.FloorToInt(y);
        int z0 = Mathf.FloorToInt(z);
        float fx = Fade(x - x0);
        float fy = Fade(y - y0);
        float fz = Fade(z - z0);

        float c000 = Hash3(x0, y0, z0);
        float c100 = Hash3(x0 + 1, y0, z0);
        float c010 = Hash3(x0, y0 + 1, z0);
        float c110 = Hash3(x0 + 1, y0 + 1, z0);
        float c001 = Hash3(x0, y0, z0 + 1);
        float c101 = Hash3(x0 + 1, y0, z0 + 1);
        float c011 = Hash3(x0, y0 + 1, z0 + 1);
        float c111 = Hash3(x0 + 1, y0 + 1, z0 + 1);

        float x00 = c000 + (c100 - c000) * fx;
        float x10 = c010 + (c110 - c010) * fx;
        float x01 = c001 + (c101 - c001) * fx;
        float x11 = c011 + (c111 - c011) * fx;

        float y0v = x00 + (x10 - x00) * fy;
        float y1v = x01 + (x11 - x01) * fy;
        return y0v + (y1v - y0v) * fz;
    }

    // 3-octave FBM in approximately [-1, 1].
    public static float Fbm3D(Vector3 p)
    {
        float sum = 0f;
        float amp = 0.5714286f; // 1 / (1 + 0.5 + 0.25)
        float freq = 1f;
        for (int i = 0; i < 3; i++)
        {
            sum += Value3D(p.x * freq, p.y * freq, p.z * freq) * amp;
            freq *= 2.07f;
            amp *= 0.5f;
        }
        return sum;
    }
}

public class StormCellField
{
    public const float RecycleRadius = 7400f;
    public const int TowerCells = 6;
    public const int MaxTowers = 3;
    public const int MaxCells = 24 + TowerCells * MaxTowers;
    public int ActiveTowers => TowerIndex < 0 ? 0 : (cells.Length - TowerIndex) / TowerCells;
    public int TowerIndex { get; private set; } = -1;
    public Vector3 TowerCenter => TowerIndex >= 0 ? cells[TowerIndex].AbsCenter : Vector3.zero;
    const float TowerRecycle = 17500f;
    readonly float[] towerVisibility = new float[MaxTowers];

    StormCell[] cells = new StormCell[0];
    int nextSeed = 1337;
    bool initialized;

    double windX, windZ;
    public Vector3 WindTravel { get { return new Vector3((float)windX, 0f, (float)windZ); } }
    public Vector3 DeckTravel { get { return WindTravel * 0.85f; } }
    public Vector3 CellVelocity { get; private set; }

    public StormCell[] Cells { get { return cells; } }
    public bool IsInitialized { get { return initialized; } }
    Vector3 recycleCenter;
    public Vector3 PlayerCenter { get { return recycleCenter; } }
    public Vector3 CloudTravel { get { return new Vector3((float)(windX * 0.22),0,(float)(windZ * 0.22)); } }
    public float DetailEnd { get; private set; }
    readonly StormCell[] closest = new StormCell[24];
    readonly float[] distances = new float[24];
    double selectionX, selectionZ;

    // One ordinary cell per jittered tile, in a coordinate system drifting
    // with the wind. Simulation, LOD and lightning use the same seed.
    public static float TileSize(int count)
    {
        return 5900f * Mathf.Sqrt(Mathf.PI / Mathf.Clamp(count,4,24));
    }

    public static StormCell Tile(int x, int z, float pitch, WutheringWindsConfig cfg)
    {
        int seed;
        unchecked
        {
            seed = x * 73856093 + z * 19349663 + 0x4235943;
            seed = (seed ^ (int)((uint)seed >> 16)) * 747796405 + 289133645;
            seed ^= (int)((uint)seed >> 15);
        }
        double wx = (x + 0.5 + 0.33 * HashSigned(seed,91)) * pitch;
        double wz = (z + 0.5 + 0.33 * HashSigned(seed,97)) * pitch;
        // Stratify heights across neighbouring tiles so even a small group
        // includes low, deep and elevated cells. Keep the tier on promotion.
        int layer = ((x+2*z)%5+5)%5;
        var c = MakeCell(new Vector3((float)wx,0,(float)wz),cfg,seed,layer);
        c.Layer = layer;
        c.WorldX = wx;
        c.WorldZ = wz;
        return c;
    }

    // Keep the physics budget fixed. Only renew the nearest set after moving
    // 96 metres relative to the wind. Retain slots and active flashes on overlap.
    void SelectLocal(int count, WutheringWindsConfig cfg, bool initial)
    {
        double px = recycleCenter.x - windX * 0.22, pz = recycleCenter.z - windZ * 0.22;
        double dx = px-selectionX, dz = pz-selectionZ;
        if (!initial && dx*dx+dz*dz < 96*96) return;
        selectionX = px;
        selectionZ = pz;
        float pitch = TileSize(count);
        int cx = (int)Math.Floor(px/pitch), cz = (int)Math.Floor(pz/pitch);
        for (int i=0; i<count; i++) distances[i] = float.MaxValue;
        for (int z=cz-4;z<=cz+4;z++)
        for (int x=cx-4;x<=cx+4;x++)
        {
            var c = Tile(x,z,pitch,cfg);
            dx = c.WorldX - px;
            dz = c.WorldZ - pz;
            float d = (float)(dx*dx+dz*dz);
            int k = count-1;
            if (d >= distances[k]) continue;
            while (k>0 && d < distances[k-1])
            {
                distances[k] = distances[k-1];
                closest[k] = closest[k-1];
                k--;
            }
            distances[k] = d;
            closest[k] = c;
        }
        int keep = 0, used = 0;
        if (!initial)
        {
            for (int i=0;i<count;i++)
            for (int j=0;j<count;j++)
                if (cells[i].Seed == closest[j].Seed)
                {
                    keep |= 1 << i;
                    used |= 1 << j;
                    break;
                }
        }
        int next = 0;
        for (int i=0;i<count;i++)
        {
            if ((keep & (1<<i)) != 0) continue;
            while ((used & (1<<next)) != 0) next++;
            var c = closest[next++];
            c.WorldX += windX * 0.22;
            c.WorldZ += windZ * 0.22;
            c.AbsCenter.x = (float)c.WorldX;
            c.AbsCenter.z = (float)c.WorldZ;
            cells[i] = c;
        }
    }

    // Both renderers fade around the aircraft that owns the field, even during fly-by views.
    public float Visibility(StormCell c)
    {
        if (c.Tower) return towerVisibility[c.Group];
        Vector3 d = c.AbsCenter - recycleCenter;
        return Mathf.SmoothStep(0f, 1f, c.Visibility)
            * Mathf.InverseLerp(RecycleRadius, 6400f, Mathf.Sqrt(d.x * d.x + d.z * d.z));
    }

    public void Reset()
    {
        initialized = false;
        cells = Array.Empty<StormCell>();
        TowerIndex = -1;
        windX = windZ = 0;
        CellVelocity = Vector3.zero;
    }

    static float NextRand01(ref int state)
    {
        state = state * 1664525 + 1013904223;
        return ((state >> 8) & 0x00ffffff) / 16777216f;
    }

    public void SyncAndStep(Vector3 absPlayerPos, Vector3 playerVel, Vector3 baseWind, float dt, WutheringWindsConfig cfg)
    {
        if (cfg == null || !cfg.Enabled) return;
        dt = Mathf.Max(0f, dt);
        recycleCenter = absPlayerPos;
        // Integrate displacement, never multiply the latest heading by the entire flight time.
        windX += baseWind.x * dt;
        windZ += baseWind.z * dt;
        CellVelocity = new Vector3(baseWind.x, 0f, baseWind.z) * 0.22f;
        if (!cfg.Clouds3DEnabled)
        {
            initialized = false;
            cells = Array.Empty<StormCell>();
            TowerIndex = -1;
            return;
        }

        int wanted = Mathf.Clamp(cfg.CloudCellCount, 4, 24);
        int groups = cfg.StormTower ? Mathf.Clamp(cfg.TowerCount, 1, MaxTowers) : 0;
        int tower = groups > 0 ? wanted : -1;
        bool initialize = !initialized || TowerIndex != tower || cells.Length != wanted + groups * TowerCells;
        if (initialize)
        {
            TowerIndex = tower;
            Initialize(absPlayerPos, playerVel, wanted, groups, cfg);
        }

        Vector3 drift = CellVelocity * dt;
        Vector3 horizVel = new Vector3(playerVel.x, 0f, playerVel.z);
        bool hasHeading = horizVel.sqrMagnitude > 25f;
        Vector3 forwardDir = hasHeading ? horizVel.normalized : Vector3.forward;

        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Visibility = Mathf.Min(1f, cells[i].Visibility + dt * 0.55f);
            cells[i].WorldX += drift.x;
            cells[i].WorldZ += drift.z;
            cells[i].AbsCenter.x = (float)cells[i].WorldX;
            cells[i].AbsCenter.z = (float)cells[i].WorldZ;

            if (cells[i].Tower)
            {
                cells[i].FlashGlow = Mathf.Max(0, cells[i].FlashGlow - dt * 4.5f);
                continue;
            }

            if (initialize) continue;
            // Smoothly follow user altitude/radius slider changes
            Dimensions(cfg, cells[i].Seed, cells[i].Layer, out float targetBase, out float targetTop, out float targetRadius);
            float blend = dt > 0f ? Mathf.Clamp01(dt * 1.5f) : 1f;
            cells[i].BaseAlt = Mathf.Lerp(cells[i].BaseAlt, targetBase, blend);
            cells[i].TopAlt = Mathf.Lerp(cells[i].TopAlt, targetTop, blend);
            cells[i].AbsCenter.y = 0.5f * (cells[i].BaseAlt + cells[i].TopAlt);
            cells[i].Radius = Mathf.Lerp(cells[i].Radius, targetRadius, blend);

            // Decay intra-cloud flash illumination
            if (cells[i].FlashGlow > 0f)
                cells[i].FlashGlow = Mathf.Max(0f, cells[i].FlashGlow - dt * 4.5f);

        }
        SelectLocal(wanted,cfg,initialize);
        // Shrink the transition in dense patches so that a cell has already
        // reached full far-LOD weight before leaving the simulation budget.
        float outer = 0;
        for (int i=0;i<wanted;i++)
        {
            Vector3 d = cells[i].AbsCenter - absPlayerPos;
            outer = Mathf.Max(outer,d.x*d.x+d.z*d.z);
        }
        DetailEnd = Mathf.Clamp(Mathf.Sqrt(outer)-240f,2600f,5700f);
        for (int group = 0; group < ActiveTowers; group++)
        {
            int first = TowerIndex + group * TowerCells;
            Vector3 delta = cells[first].AbsCenter - absPlayerPos;
            float range = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
            if (range > TowerRecycle)
            {
                SpawnTower(group, absPlayerPos, forwardDir, cfg, false);
                range = 0f;
            }
            towerVisibility[group] = Mathf.SmoothStep(0f, 1f, cells[first].Visibility)
                * Mathf.InverseLerp(TowerRecycle, 14000f, range);
        }
    }

    // Favour the flight path, then fill the largest gap. Existing storms remain
    // in world space through a turn. A teleport may recycle every group at once.
    void SpawnTower(int group, Vector3 player, Vector3 course, WutheringWindsConfig cfg, bool initial)
    {
        Vector3 heading = course;
        float distance = 0f;
        float best = float.NegativeInfinity;
        // Stable variation at spawn avoids mirrored towers on either flank.
        float yaw = HashSigned(nextSeed, 89) * 13f;
        float flankRange = group == 1 ? 12300f : 10200f;
        for (int k = 0; k < 9; k++)
        {
            int sector = (k + 1) / 2 * (k % 2 == 0 ? -1 : 1);
            Vector3 dir = k == 0 || k == 8 ? course : Quaternion.AngleAxis(45f * sector + yaw, Vector3.up) * course;
            float range = k == 0 ? (ActiveTowers == 1 ? 9000f : 7600f) : flankRange;
            float gap = 12500f;
            for (int j = 0; j < (initial ? group : ActiveTowers); j++)
            {
                if (j == group) continue;
                Vector3 d = cells[TowerIndex + j * TowerCells].AbsCenter - player;
                d.y = 0f;
                if (d.sqrMagnitude < TowerRecycle * TowerRecycle)
                    gap = Mathf.Min(gap, (d - dir * range).magnitude);
            }
            float score = gap + Vector3.Dot(dir, course) * 2600f - Mathf.Max(0f, 9800f - gap) * 6f;
            if (score <= best) continue;
            best = score;
            heading = dir;
            distance = range;
        }
        Vector3 center = player + heading * distance;
        Vector3 side = Vector3.Cross(Vector3.up, heading);
        float lean = HashSigned(nextSeed, 93);
        float shoulder = HashSigned(nextSeed, 97);
        void Put(int index, float x, float z, float radius, float bottom, float top)
        {
            StormCell c = CreateCellAt(center + side * x + heading * z, cfg);
            c.Tower = true;
            c.Group = group;
            c.BaseAlt = bottom;
            c.TopAlt = top;
            c.AbsCenter.y = (bottom + top) * 0.5f;
            c.Radius = radius;
            c.Charge = 1.4f;
            c.UpdraftStrength = 13f;
            c.Visibility = initial ? 1f : 0f;
            cells[TowerIndex + group * TowerCells + index] = c;
        }
        Put(0, 0, 0, 3000, 0, 12500);
        Put(1, 0, 0, 4200, -800, 3400);
        Put(2, -2350, 250 + lean * 1150, 2300 + shoulder * 450, 1600, 9200 + shoulder * 1800);
        Put(3, 2200, -300 - lean * 950, 2350 - shoulder * 450, 400, 8600 - shoulder * 1800);
        Put(4, lean * 1100, 0, 5300, 8100, 12800);
        Put(5, lean * 1450, -650, 2100, 4600, 11400);
    }

    public void TriggerCellFlash(int cellIndex, float strength, Vector3? boltOrigin = null)
    {
        if (cellIndex < 0 || cellIndex >= cells.Length) return;
        cells[cellIndex].FlashGlow = Mathf.Max(cells[cellIndex].FlashGlow, Mathf.Clamp01(strength));
        cells[cellIndex].FlashOffset = boltOrigin.HasValue ? boltOrigin.Value - cells[cellIndex].AbsCenter : Vector3.zero;
    }

    void Initialize(Vector3 absPlayerPos, Vector3 playerVel, int count, int groups, WutheringWindsConfig cfg)
    {
        cells = new StormCell[count + groups * TowerCells];
        Vector3 horizVel = new Vector3(playerVel.x, 0f, playerVel.z);
        bool hasHeading = horizVel.sqrMagnitude > 25f;
        Vector3 forwardDir = hasHeading ? horizVel.normalized : Vector3.forward;

        for (int g = 0; g < groups; g++) SpawnTower(g, absPlayerPos, forwardDir, cfg, true);
        initialized = true;
    }

    // Alternate low banks, vertically developed cells and elevated clusters.
    // The tile fixes the vertical tier even when the simulation slot changes.
    static void Dimensions(WutheringWindsConfig cfg, int seed, int slot, out float bottom, out float top, out float radius)
    {
        bottom = Mathf.Max(140f, cfg.CloudBaseAltM + HashSigned(seed, 11) * 160f);
        radius = Mathf.Clamp(cfg.CloudRadiusM * (0.78f + 0.44f * Hash01(seed, 37)), 300f, 2600f);
        float span = cfg.CloudTopAltM - bottom;
        if (span < 4000f || (cfg.Preset != WutheringWindsConfig.PresetYinshi && cfg.Preset != WutheringWindsConfig.PresetTempest
            && cfg.Preset != WutheringWindsConfig.PresetMonsoon && cfg.Preset != WutheringWindsConfig.PresetDryStorm
            && cfg.Preset != WutheringWindsConfig.PresetSupercell))
        {
            top = Mathf.Clamp(cfg.CloudTopAltM + HashSigned(seed, 23) * 320f, bottom + 400f, 10000f);
            return;
        }
        int tier = slot % 5;
        float h = Hash01(seed, 23);
        float fraction = tier == 0 ? 0.39f + h * 0.24f : tier == 1 ? 0.25f + h * 0.13f
            : tier == 2 ? 1f : tier == 3 ? 0.68f + h * 0.2f : 0.90f + h * 0.1f;
        top = bottom + span * fraction;
        if (tier >= 3) bottom += span * (tier == 3 ? 0.22f : 0.49f) * (0.8f + h * 0.4f);
        if (tier == 2 || tier == 4) radius = Mathf.Min(2600f, radius * 1.34f);
    }

    StormCell CreateCellAt(Vector3 absHorizPos, WutheringWindsConfig cfg, int slot = 0)
    {
        int seed = nextSeed * 747796405 + 289133645;
        NextRand01(ref nextSeed);
        return MakeCell(absHorizPos,cfg,seed,slot);
    }

    static StormCell MakeCell(Vector3 absHorizPos, WutheringWindsConfig cfg, int seed, int slot)
    {
        Dimensions(cfg, seed, slot, out float baseAlt, out float topAlt, out float radius);

        var cell = new StormCell();
        cell.AbsCenter = new Vector3(absHorizPos.x, 0.5f * (baseAlt + topAlt), absHorizPos.z);
        cell.Visibility = 1f;
        cell.WorldX = absHorizPos.x;
        cell.WorldZ = absHorizPos.z;
        cell.BaseAlt = baseAlt;
        cell.TopAlt = topAlt;
        cell.Radius = radius;
        cell.UpdraftStrength = Mathf.Lerp(5.5f, 13.5f, Hash01(seed, 53));
        cell.Charge = Mathf.Lerp(0.65f, 1.45f, Hash01(seed, 71));
        cell.Seed = seed;
        cell.FlashGlow = 0f;
        return cell;
    }

    // Smooth footprint below and inside a shower. No rain above the parent cell.
    public float ShowerCoverage(Vector3 pos)
    {
        float coverage = 0f;
        for (int i = 0; i < cells.Length; i++)
        {
            StormCell c = cells[i];
            float x = pos.x - c.AbsCenter.x, z = pos.z - c.AbsCenter.z;
            float radial = Mathf.InverseLerp(1.44f, 0.16f, (x * x + z * z) / (c.Radius * c.Radius));
            float vertical = Mathf.InverseLerp(c.TopAlt, c.AbsCenter.y, pos.y);
            coverage = Mathf.Max(coverage, Mathf.SmoothStep(0f, 1f, radial) * Mathf.SmoothStep(0f, 1f, vertical) * Visibility(c));
        }
        return coverage;
    }

    public void EvaluatePoint(Vector3 absPos, out float immersion, out float convectiveDraftY, out float electricCharge, out int nearestIdx, out float nearestDist)
    {
        immersion = 0f;
        convectiveDraftY = 0f;
        float towerUp = 0f, towerDown = 0f;
        electricCharge = 0f;
        nearestIdx = -1;
        nearestDist = float.MaxValue;

        if (cells == null || cells.Length == 0) return;

        for (int i = 0; i < cells.Length; i++)
        {
            StormCell c = cells[i];
            float dx = absPos.x - c.AbsCenter.x;
            float dz = absPos.z - c.AbsCenter.z;
            float distSq = dx * dx + dz * dz;
            float strength = c.Tower ? towerVisibility[c.Group] : 1f;
            if (strength <= 0f) continue;
            if (distSq < nearestDist * nearestDist)
            {
                nearestDist = Mathf.Sqrt(distSq);
                nearestIdx = i;
            }

            // Skip cells far away
            float outerLimit = c.Radius * 1.65f;
            if (distSq > outerLimit * outerLimit) continue;
            float horizDist = Mathf.Sqrt(distSq);

            float halfH = Mathf.Max(150f, 0.5f * (c.TopAlt - c.BaseAlt));
            float midY = c.AbsCenter.y;
            float dy = (absPos.y - midY) / halfH;

            // Ellipsoidal horizontal/vertical normalized distance with anvil taper at top
            float rNorm = horizDist / Mathf.Max(100f, c.Radius);
            float shape = rNorm * rNorm + dy * dy;

            // Cloud immersion inside shape < 1.15 with smooth soft boundary
            if (shape < 1.25f)
            {
                // Add slight 3D noise to break perfect geometric ellipsoid boundary
                float edgeNoise = StormNoise.Value3D(absPos.x * 0.0022f, absPos.y * 0.0028f, absPos.z * 0.0022f) * 0.22f;
                float eff = Mathf.Clamp01(1f - (shape + edgeNoise) / 1.15f);
                eff = eff * eff * (3f - 2f * eff);
                eff *= strength;
                if (eff > immersion) immersion = eff;
            }

            // Convective vertical draft: updraft inside core (rNorm < 0.72), compensating downdraft ring (0.72..1.55)
            float vertBand = Mathf.Clamp01(1f - Mathf.Max(0f, Mathf.Abs(dy) - 0.85f) * 1.1f);
            if (vertBand > 0f)
            {
                float radialProfile;
                if (rNorm < 0.72f)
                {
                    float u = 1f - (rNorm / 0.72f);
                    radialProfile = u * u * (3f - 2f * u); // positive updraft
                }
                else
                {
                    float ringT = (rNorm - 0.72f) / 0.85f;
                    float bell = Mathf.Sin(Mathf.Clamp01(ringT) * Mathf.PI);
                    radialProfile = -0.58f * bell; // outer downdraft skirt
                }
                float draft = c.UpdraftStrength * radialProfile * vertBand * strength;
                if (!c.Tower) convectiveDraftY += draft;
                else
                {
                    towerUp = Mathf.Max(towerUp, draft);
                    towerDown = Mathf.Min(towerDown, draft);
                }
            }

            // Electrical hazard peaks inside cloud and right below cloud base (lightning corridor)
            float chargeVert = (absPos.y >= c.BaseAlt - 450f && absPos.y <= c.TopAlt + 350f)
                ? Mathf.Clamp01(1f - Mathf.Abs(absPos.y - (c.BaseAlt + halfH * 0.7f)) / (halfH + 650f))
                : 0f;
            float chargeHoriz = Mathf.Clamp01(1f - horizDist / (c.Radius * 1.45f));
            float cellCharge = chargeHoriz * chargeHoriz * chargeVert * c.Charge;
            cellCharge *= strength;
            if (cellCharge > electricCharge) electricCharge = cellCharge;
        }

        // A promoted ordinary tile can overlap a mature storm. Its lift
        // and downdraft belong to the same column, not a second tower.
        convectiveDraftY = towerUp + (convectiveDraftY + towerDown) * (1f - Mathf.Clamp01(towerUp / 13f));
        immersion = Mathf.Clamp01(immersion);
        electricCharge = Mathf.Clamp01(electricCharge);
    }

    static float Hash01(int seed, int salt)
    {
        int n = seed ^ (salt * 1103515245 + 12345);
        n = (n ^ (n >> 13)) * 1274126177;
        n ^= (n >> 16);
        return (n & 0x7fffffff) / 2147483647f;
    }

    static float HashSigned(int seed, int salt)
    {
        return Hash01(seed, salt) * 2f - 1f;
    }
}

public static class StormFieldSolver
{
    public const float KnotsToMps = 0.514444f;
    public const float MpsToKnots = 1.943844f;
    public const float SpeedOfSoundMps = 343f;

    // Aviation wind heading = direction wind blows FROM (e.g., 270 = west wind blowing toward east +X).
    public static Vector3 HeadingAndKnotsToWindVector(float fromHeadingDeg, float speedKnots)
    {
        if (speedKnots <= 0f) return Vector3.zero;
        float toRad = (fromHeadingDeg + 180f) * Mathf.Deg2Rad;
        float mps = speedKnots * KnotsToMps;
        return new Vector3(Mathf.Sin(toRad) * mps, 0f, Mathf.Cos(toRad) * mps);
    }

    // Calmer right on the ground/runway (0.45x at 0 m), ramping cleanly to 1.0x by 400 m AGL/MSL.
    public static float AltitudeWindShearFactor(float altitudeMeters)
    {
        float t = Mathf.Clamp01(altitudeMeters / 400f);
        return Mathf.Lerp(0.45f, 1f, t * (2f - t));
    }

    public static Vector3 FreeWind(float simTime, WutheringWindsConfig cfg)
    {
        float heading = cfg.WindHeadingDeg;
        if (cfg.AutoShiftWind)
            heading += Mathf.Sin(simTime * 0.017f) * 14f + Mathf.Cos(simTime * 0.0073f) * 7f;
        float speed = cfg.WindSpeedKts;
        if (cfg.Preset == WutheringWindsConfig.PresetGale)
        {
            float gust = Mathf.Max(0f, Mathf.Sin(simTime * 0.18f + 0.7f * Mathf.Sin(simTime * 0.059f)));
            speed *= 1f + 0.48f * gust * gust * gust;
        }
        return HeadingAndKnotsToWindVector(heading, speed) * (cfg.Intensity * 0.01f);
    }

    // Shared sea-level wind without runway friction, aircraft gusts or altitude shear.
    public static void SampleSurface(Vector3 pos, Vector3 stock, float time, WutheringWindsConfig cfg,
        StormCellField field, out Vector2 wind, out float intensity, out float rain, out float shade)
    {
        Vector3 v = FreeWind(time, cfg) * 0.9f;
        if (!cfg.ControlWeather) v += stock;
        wind = new Vector2(v.x, v.z);
        intensity = Mathf.Clamp(cfg.Intensity * 0.01f, 0f, 2f);
        float coverage = cfg.Clouds3DEnabled && field != null ? field.ShowerCoverage(pos) : 0f;
        rain = cfg.RainEnabled ? Mathf.Clamp(cfg.RainIntensity * 0.01f * intensity
            * (cfg.LocalShowers ? coverage : 1f), 0f, 2f) : 0f;
        float overcast = cfg.SkyStormOverride ? 0.72f : 0f;
        float shadow = coverage * (cfg.StormTower ? 0.88f : 0.34f);
        shade = Mathf.Clamp01(Mathf.Max(overcast, shadow) * intensity + cfg.SeaFog * 0.002f);
    }

    // First intersection with a moving ellipsoid along a constant-velocity 3D track.
    // This is a forecast of the nominal cell, not its noisy immersion boundary.
    public static float CellEntryTime(StormCell cell, Vector3 pos, Vector3 relativeVelocity)
    {
        float halfH = (cell.TopAlt - cell.BaseAlt) * 0.5f;
        if (cell.Radius <= 0f || halfH <= 0f) return -1f;
        Vector3 scale = new Vector3(1f / cell.Radius, 1f / halfH, 1f / cell.Radius);
        Vector3 p = Vector3.Scale(pos - cell.AbsCenter, scale);
        Vector3 v = Vector3.Scale(relativeVelocity, scale);
        float c = p.sqrMagnitude - 1f;
        if (c <= 0f) return 0f;
        float b = Vector3.Dot(p, v);
        float disc = b * b - v.sqrMagnitude * c;
        if (b >= 0f || disc <= 0f) return -1f;
        float t = c / (-b + Mathf.Sqrt(disc));
        return t <= 30f ? t : -1f;
    }

    public static float DeckRipple(float x, float z)
    {
        return StormNoise.Value3D(x * 0.00028f, 3.7f, z * 0.00028f) * 140f;
    }

    // Evaluates thick high-altitude overcast cloud deck immersion and clear-sky breakout above its ceiling.
    public static void EvaluateCloudDeck(Vector3 absPos, WutheringWindsConfig cfg, out float deckImmersion, out float aboveDeck)
    {
        deckImmersion = 0f;
        aboveDeck = 0f;
        if (cfg == null || !cfg.CloudDeckEnabled || cfg.CloudDeckDensity <= 0.5f) return;

        float baseAlt = cfg.CloudDeckBaseAltM;
        float topAlt = Mathf.Max(baseAlt + 600f, cfg.CloudDeckTopAltM);

        // Gentle undulating top & bottom surface ripples so cloud sea looks organic rather than flat
        float ripple = DeckRipple(absPos.x, absPos.z);
        float effBase = baseAlt + ripple;
        float effTop = topAlt + ripple * 0.85f;
        float alt = absPos.y;

        // Smooth thick cloud wall: ramps 0->1 entering bottom, solid 1 inside deck, 1->0 breaking out top
        float enterT = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((alt - (effBase - 260f)) / 520f));
        float exitT = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(((effTop + 180f) - alt) / 420f));
        deckImmersion = Mathf.Clamp01(enterT * exitT) * Mathf.Clamp01(cfg.CloudDeckDensity / 60f);

        // Clear-sky breakout smoothly engages as aircraft climbs above the cloud deck top
        aboveDeck = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((alt - (effTop - 80f)) / 420f));
    }

    // Only local cells can obscure the high deck. Sampling the combined
    // immersion here would make the deck erase itself while crossing its base.
    public static float CellVeil(Vector3 eye, StormCellField field, WutheringWindsConfig cfg)
    {
        if (!cfg.Clouds3DEnabled || field == null) return 0f;
        field.EvaluatePoint(eye, out float local, out _, out _, out _, out _);
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.06f, 0.48f, local));
    }

    // Camera-space visibility is independent of the aircraft sampling point (fly-by cameras).
    public static float ViewExtinction(Vector3 eye, StormCellField field, WutheringWindsConfig cfg, out float immersion)
    {
        return ViewExtinction(eye, field, cfg, out immersion, out _);
    }

    public static float ViewExtinction(Vector3 eye, StormCellField field, WutheringWindsConfig cfg, out float immersion, out float above)
    {
        float cell = 0f;
        if (cfg.Clouds3DEnabled && field != null)
            field.EvaluatePoint(eye, out cell, out _, out _, out _, out _);
        EvaluateCloudDeck(eye - (field != null ? field.DeckTravel : Vector3.zero), cfg, out float deck, out above);
        if (cfg.StormTower) above *= 1f - cell;
        immersion = Mathf.Max(cell, deck);
        if (!cfg.DarkCloudInteriors || !cfg.SkyStormOverride || immersion <= 0f) return 0f;
        float overhead = Mathf.InverseLerp(cfg.CloudDeckTopAltM, cfg.CloudDeckBaseAltM, eye.y);
        float depth = Mathf.Max(cell, deck * Mathf.SmoothStep(0.15f, 1f, overhead * 1.6f));
        return Mathf.Clamp01(depth * cfg.Intensity * 0.01f);
    }

    public static int AlertPhase(WutheringWindsConfig cfg, bool charging, float remaining, float duration)
    {
        if (charging && cfg.ShowChargeWarning) return 1;
        return cfg.ShowStrikeWarning && remaining > 0f && duration - remaining < 2.5f ? 2 : 0;
    }

    public static AtmosphereSample Evaluate(
        Vector3 absPos,
        Vector3 aircraftVel,
        float simTime,
        WutheringWindsConfig cfg,
        StormCellField cellField)
    {
        var s = new AtmosphereSample();
        s.NearestCellIndex = -1;
        s.NearestCellDist = float.MaxValue;
        if (cfg == null || !cfg.Enabled || cfg.Intensity <= 0.01f) return s;

        float intensity = cfg.Intensity * 0.01f;

        float shear = AltitudeWindShearFactor(Mathf.Max(0f, absPos.y));
        float jet = 0f;
        if (cfg.Preset == WutheringWindsConfig.PresetJetStream)
            jet = Mathf.SmoothStep(1f, 0f, Mathf.Abs(absPos.y - 8500f) / 2600f);
        s.BaseWind = FreeWind(simTime, cfg) * (shear + 5f * jet);

        // Evaluate 3D thunderhead cloud cells
        float cellImmersion = 0f;
        float draftY = 0f;
        float cellCharge = 0f;
        int nearestIdx = -1;
        float nearestDist = float.MaxValue;
        if (cellField != null && cfg.Clouds3DEnabled)
            cellField.EvaluatePoint(absPos, out cellImmersion, out draftY, out cellCharge, out nearestIdx, out nearestDist);

        // Evaluate thick high-altitude overcast cloud deck (8-12+ km) & clear sky above top
        float deckImmersion, aboveDeck;
        EvaluateCloudDeck(cellField != null ? absPos - cellField.DeckTravel : absPos, cfg, out deckImmersion, out aboveDeck);

        float immersion = Mathf.Max(cellImmersion, deckImmersion);
        s.CloudImmersion = immersion;
        s.DeckImmersion = deckImmersion;
        if (cfg.StormTower) aboveDeck *= 1f - cellImmersion;
        s.AboveCloudDeck = aboveDeck;
        s.NearestCellIndex = nearestIdx;
        s.NearestCellDist = nearestDist;

        float stormAir = 1f - aboveDeck;

        // Electric charge exists in storm air & peaks inside thunderheads/deck, dropping to 0 in clear sky above deck
        float openStormCharge = cfg.SkyStormOverride ? (0.18f * Mathf.Clamp01(intensity)) : 0.05f;
        float deckCharge = deckImmersion * 0.85f * Mathf.Clamp(intensity, 0.5f, 1.8f);
        s.ElectricHazard = Mathf.Clamp01(Mathf.Max(openStormCharge, Mathf.Max(cellCharge * Mathf.Clamp(intensity, 0.5f, 1.8f), deckCharge)) * stormAir);

        // Cloud turbulence surge inside cells/deck; smooth laminar air above cloud deck top
        float cloudMult = Mathf.Lerp(1f, cfg.CloudTurbulenceMult, immersion);
        float aboveCalm = Mathf.Lerp(1f, 0.10f, aboveDeck);
        float turbGain = (cfg.TurbulenceStrength * 0.01f) * intensity * cloudMult * aboveCalm;
        // Clear-air turbulence peaks on the flanks of the jet.
        turbGain *= 1f + 12f * jet * (1f - jet);
        float draftGain = (cfg.VerticalDrafts * 0.01f) * intensity * Mathf.Lerp(1f, 1.55f, immersion) * stormAir;

        // Advected 3D spatial coordinates (wind carries turbulent eddies across the sky)
        Vector3 advected = cellField != null ? absPos - cellField.WindTravel * 0.65f : absPos;
        Vector3 macroP = advected * 0.0028f + new Vector3(0f, simTime * 0.09f, 0f);
        Vector3 chopP = advected * 0.0145f + new Vector3(simTime * 0.42f, -simTime * 0.31f, simTime * 0.27f);

        // Macro wind gusts (m/s) + higher-frequency Dryden-like chop
        float gx = StormNoise.Fbm3D(macroP + new Vector3(11.3f, 0f, 3.7f)) * 7.5f
                 + StormNoise.Value3D(chopP.x + 5.1f, chopP.y, chopP.z) * 3.4f;
        float gy = StormNoise.Fbm3D(macroP + new Vector3(29.7f, 14.2f, 19.1f)) * 5.2f
                 + StormNoise.Value3D(chopP.x, chopP.y + 8.3f, chopP.z) * 2.8f;
        float gz = StormNoise.Fbm3D(macroP + new Vector3(47.1f, 6.4f, 31.8f)) * 7.5f
                 + StormNoise.Value3D(chopP.x, chopP.y, chopP.z + 12.9f) * 3.4f;

        // Attenuate vertical wind gusts very close to the ground (physical boundary layer)
        float groundVerticalDamp = Mathf.Clamp01((absPos.y - 12f) / 140f);
        s.GustWind = new Vector3(gx * turbGain, gy * draftGain * groundVerticalDamp, gz * turbGain);
        s.ConvectiveDraft = new Vector3(0f, draftY * draftGain * groundVerticalDamp, 0f);

        // Hard clamp total storm wind vector for numerical safety
        Vector3 total = s.BaseWind + s.GustWind + s.ConvectiveDraft;
        float maxWind = 95f;
        if (total.sqrMagnitude > maxWind * maxWind)
            total = total.normalized * maxWind;
        s.TotalWind = total;

        // Differential wingspan shear -> rotational buffeting torque (local pitch, yaw, roll rad/s^2)
        float ias = (aircraftVel - total).magnitude;
        float qScale = Mathf.Clamp(Mathf.Pow(ias / 105f, 1.2f), 0f, 2.2f);
        float airborneFade = Mathf.Clamp01((ias - 15f) / 28f);
        float buffetGain = (cfg.BuffetTorque * 0.01f) * turbGain * qScale * airborneFade;

        Vector3 rotP = advected * 0.022f + new Vector3(simTime * 0.95f, simTime * 0.72f, -simTime * 0.83f);
        float pitchBuffet = StormNoise.Value3D(rotP.x + 101f, rotP.y, rotP.z) * 0.36f;
        float yawBuffet = StormNoise.Value3D(rotP.x, rotP.y + 211f, rotP.z) * 0.24f;
        float rollBuffet = StormNoise.Value3D(rotP.x, rotP.y, rotP.z + 307f) * 0.85f;
        s.LocalAngularBuffet = new Vector3(pitchBuffet, yawBuffet, rollBuffet) * buffetGain;

        // Normalized turbulence magnitude for camera shake & UI readout
        float gustMag = (s.GustWind.magnitude + Mathf.Abs(s.ConvectiveDraft.y)) / 14f;
        s.TurbulenceLevel = Mathf.Clamp(gustMag * Mathf.Lerp(0.35f, 1.35f, airborneFade), 0f, 2.5f);
        return s;
    }

    // Probability per second of initiating a direct aircraft lightning strike.
    public static float ComputePlayerStrikeRatePerSecond(AtmosphereSample sample, float altitudeM, WutheringWindsConfig cfg)
    {
        if (cfg == null || !cfg.Enabled || !cfg.LightningEnabled || !cfg.PlayerStrikeEnabled) return 0f;
        if (cfg.Intensity <= 0.01f || cfg.PlayerStrikeRisk <= 0.01f) return 0f;

        // Never strike aircraft parked on the ground (< 35 m MSL) or flying in clear sky above cloud deck
        float altMask = Mathf.Clamp01((altitudeM - 35f) / 120f) * Mathf.Clamp01(1f - sample.AboveCloudDeck);
        if (altMask <= 0f) return 0f;

        float risk = (cfg.PlayerStrikeRisk * 0.01f) * (cfg.Intensity * 0.01f);

        // Reduce the hazard itself so existing saved percentages also benefit.
        float rate = 0.007f + sample.CloudImmersion * 0.065f + sample.ElectricHazard * 0.032f;
        return Mathf.Clamp(rate * risk * altMask, 0f, 0.35f) / 3f;
    }

    // Probability per second of a lightning bolt directly striking an airborne AI aircraft.
    public static float ComputeAiStrikeRatePerSecond(AtmosphereSample sample, float altitudeM, float speedMps, WutheringWindsConfig cfg)
    {
        if (cfg == null || !cfg.AffectAi) return 0f;
        // Protect stationary/parked AI aircraft on runways, carriers, or high-altitude strips
        if (speedMps < 18f) return 0f;
        return ComputePlayerStrikeRatePerSecond(sample, altitudeM, cfg) * 0.85f;
    }

    // Ambient background storm bolt interval (seconds).
    public static float ComputeAmbientBoltInterval(WutheringWindsConfig cfg, float rand01)
    {
        if (cfg == null || !cfg.Enabled || !cfg.LightningEnabled) return 999f;
        float rate = (cfg.AmbientStrikeRate * 0.01f) * (cfg.Intensity * 0.01f);
        if (rate <= 0.02f) return 999f;
        float meanSec = Mathf.Clamp(13f / rate, 1.625f, 112.5f);
        return meanSec * Mathf.Lerp(0.45f, 1.75f, Mathf.Clamp01(rand01));
    }

    public static float ComputeThunderDelay(float distanceMeters)
    {
        return Mathf.Clamp(Mathf.Max(0f, distanceMeters) / SpeedOfSoundMps, 0.02f, 20f);
    }

    public static float ComputeThunderVolume(float distanceMeters)
    {
        // Inverse-distance acoustic rolloff: 1.0 at <= 180 m, audible up to ~6 km
        float d = Mathf.Max(0f, distanceMeters);
        return Mathf.Clamp01(1f / (1f + Mathf.Pow(d / 1150f, 1.35f)));
    }

    // Mass-normalized strike jolt so light props and heavy jets both feel an authentic AC7 wrench without NaN/explosions.
    public static StrikeImpulse ComputeStrikeImpulse(float totalMassKg, float joltStrengthPct, int seed)
    {
        var imp = new StrikeImpulse();
        float gain = Mathf.Clamp(joltStrengthPct * 0.01f, 0f, 2f);
        if (gain <= 0.001f) return imp;

        float safeMass = Mathf.Clamp(totalMassKg, 250f, 250000f);

        int s = seed * 747796405 + 289133645;
        float r1 = SignedRand(ref s);
        float r2 = SignedRand(ref s);
        float r3 = SignedRand(ref s);
        float r4 = SignedRand(ref s);

        // Strong downward + lateral delta-v kick: ~7.5..14.0 m/s at 100% strength
        float dvDown = Mathf.Lerp(7.2f, 13.8f, 0.5f + 0.5f * r1) * gain;
        float dvSide = r2 * 7.8f * gain;
        imp.WorldLinearImpulse = new Vector3(dvSide, -dvDown, r3 * 4.2f * gain) * safeMass;

        // Sharp roll/pitch/yaw angular velocity kick (rad/s): roll is strongest (AC7 signature!)
        float rollKick = (r4 >= 0f ? 1f : -1f) * Mathf.Lerp(1.45f, 2.45f, Mathf.Abs(r4)) * gain;
        float pitchKick = Mathf.Lerp(-0.95f, 0.55f, 0.5f + 0.5f * r1) * gain;
        float yawKick = r2 * 0.85f * gain;
        imp.LocalAngularVelocityKick = new Vector3(pitchKick, yawKick, rollKick);
        return imp;
    }

    // Recursive midpoint displacement for jagged 3D lightning trunk + secondary branches.
    public static void BuildBoltGeometry(
        Vector3 start,
        Vector3 end,
        int subdivisions,
        int branchCount,
        int seed,
        List<Vector3> mainPoints,
        List<List<Vector3>> branches)
    {
        mainPoints.Clear();
        branches.Clear();

        int sub = Mathf.Clamp(subdivisions, 2, 5);
        int segs = 1 << sub;
        float totalLen = Vector3.Distance(start, end);
        if (totalLen < 0.5f)
        {
            mainPoints.Add(start);
            mainPoints.Add(end);
            return;
        }

        Vector3[] pts = new Vector3[segs + 1];
        pts[0] = start;
        pts[segs] = end;

        Vector3 axis = (end - start).normalized;
        Vector3 upRef = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.92f ? Vector3.right : Vector3.up;
        Vector3 ortho1 = Vector3.Cross(axis, upRef).normalized;
        Vector3 ortho2 = Vector3.Cross(axis, ortho1).normalized;

        int rng = seed * 1664525 + 1013904223;
        float disp = totalLen * 0.16f;
        int step = segs;
        while (step > 1)
        {
            int half = step >> 1;
            for (int i = 0; i < segs; i += step)
            {
                Vector3 mid = 0.5f * (pts[i] + pts[i + step]);
                float j1 = SignedRand(ref rng) * disp;
                float j2 = SignedRand(ref rng) * disp;
                pts[i + half] = mid + ortho1 * j1 + ortho2 * j2;
            }
            disp *= 0.54f;
            step = half;
        }

        for (int i = 0; i <= segs; i++) mainPoints.Add(pts[i]);

        int bCount = Mathf.Clamp(branchCount, 0, 5);
        for (int b = 0; b < bCount; b++)
        {
            // Anchor branch between 18% and 78% down the main bolt
            float tAnchor = Mathf.Lerp(0.18f, 0.78f, (b + 0.5f) / Mathf.Max(1, bCount));
            int anchorIdx = Mathf.Clamp(Mathf.RoundToInt(tAnchor * segs), 1, segs - 1);
            Vector3 bStart = pts[anchorIdx];

            float bLen = totalLen * Mathf.Lerp(0.22f, 0.46f, 0.5f + 0.5f * SignedRand(ref rng));
            Vector3 sideDir = (ortho1 * SignedRand(ref rng) + ortho2 * SignedRand(ref rng)).normalized;
            Vector3 bDir = (axis * 0.78f + sideDir * 0.62f).normalized;
            Vector3 bEnd = bStart + bDir * bLen;

            var bPts = new List<Vector3>(5);
            bPts.Add(bStart);
            Vector3 cur = bStart;
            int bSegs = 4;
            for (int k = 1; k < bSegs; k++)
            {
                float frac = (float)k / bSegs;
                Vector3 target = Vector3.Lerp(bStart, bEnd, frac);
                float jag = bLen * 0.11f;
                cur = target + ortho1 * (SignedRand(ref rng) * jag) + ortho2 * (SignedRand(ref rng) * jag);
                bPts.Add(cur);
            }
            bPts.Add(bEnd);
            branches.Add(bPts);
        }
    }

    static float SignedRand(ref int state)
    {
        state = state * 1664525 + 1013904223;
        return (((state >> 8) & 0x00ffffff) / 8388608f) - 1f;
    }
}
