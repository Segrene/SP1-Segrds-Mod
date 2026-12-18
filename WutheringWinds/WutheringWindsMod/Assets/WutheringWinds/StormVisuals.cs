// StormVisuals.cs - 3D billowing thunderhead cloud cells, velocity-aligned rain,
// 3D branching lightning bolts, St. Elmo warning arcs, dynamic flash lighting,
// canopy rain streaks, and AC7-style HUD/screen electrical static glitch.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

public class StormVisuals : IDisposable
{
    const int PuffsPerCell = 14;
    const int DeckGridHalf = 6; // 13x13 = 169 tiles x 2 layers = 338 deck puffs spanning ~36 km
    const int FarGridHalf = 6;
    const int FarPuffs = (FarGridHalf * 2 + 1) * (FarGridHalf * 2 + 1) * 2;
    const int MaxCloudParticles = FarPuffs + StormCellField.MaxCells * PuffsPerCell + (DeckGridHalf * 2 + 1) * (DeckGridHalf * 2 + 1) * 2;
    const int BoltPoolSize = 6;
    const int MaxBranchesPerBolt = 4;
    const int CoronaArcCount = 3;

    class BoltSlot
    {
        public bool Active;
        public float Age;
        public float Duration;
        public float BaseWidth;
        public bool IsDirectHit;
        public LineRenderer Core;
        public LineRenderer Glow;
        public LineRenderer[] Branches;
        public int ActiveBranches;
        public Vector3[] CorePos;
        public Vector3[][] BranchPos;
    }

    const int PuffSize = 256, SeaSize = 512;
    Task<Color32[][]> pendingClouds;

    // Pure numeric work only. Unity objects are created on the main thread.
    public void PrepareClouds()
    {
        if (pendingClouds == null && cloudTex == null)
            pendingClouds = Task.Run(() => new[] { BuildPuffPixels(PuffSize), BuildSeaPixels(SeaSize) });
    }

    static Texture2D CloudTexture(Color32[] pixels, int size, TextureWrapMode wrap)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true);
        texture.wrapMode = wrap;
        texture.filterMode = FilterMode.Trilinear;
        texture.anisoLevel = wrap == TextureWrapMode.Repeat ? 4 : 1;
        texture.SetPixels32(pixels);
        texture.Apply(true, true);
        return texture;
    }

    GameObject root;
    Texture2D cloudTex;
    Texture2D deckSeaTex;
    Texture2D rainTex;
    Material cloudMat;
    Material deckCoreMat;
    Material rainMat;
    Material boltMat;

    // 3D Cloud single-draw-call ParticleSystem + world-locked opaque cloud-sea core disc
    ParticleSystem cloudPs;
    ParticleSystem.Particle[] cloudParticles = new ParticleSystem.Particle[MaxCloudParticles];
    GameObject deckCoreGo;
    Mesh deckCoreMesh;
    Vector2[] discCoords, discUvs;
    Vector2 deckAnchor;
    float deckRadius;
    const float SeaTile = 8400f;
    MeshRenderer deckCoreRenderer;

    // 3D Rain ParticleSystem
    ParticleSystem rainPs;
    const int RainCapacity = 2400;
    readonly ParticleSystem.Particle[] drops = new ParticleSystem.Particle[RainCapacity];
    readonly Vector3[] rainOffsets = new Vector3[RainCapacity];
    Camera rainCamera;
    Vector3 previousEye;
    int liveDrops;
    ParticleSystemRenderer rainRenderer;

    // 3D Lightning bolt pool
    readonly BoltSlot[] bolts = new BoltSlot[BoltPoolSize];
    readonly List<Vector3> tmpMain = new List<Vector3>(64);
    readonly List<List<Vector3>> tmpBranches = new List<List<Vector3>>(6);

    // St. Elmo corona warning arcs around player aircraft
    readonly LineRenderer[] coronaArcs = new LineRenderer[CoronaArcCount];
    readonly Vector3[] coronaBuf = new Vector3[7];

    // Transient lightning illumination light
    Light flashLight;

    // Cached GUI styles & textures
    GUIStyle warnStyle;
    GUIStyle warnShadowStyle;

    public bool IsInitialized { get { return root != null; } }
    public bool IsActive { get { return root != null && root.activeSelf; } }

    static Shader FindRuntimeShader(params string[] names)
    {
        for (int i = 0; i < names.Length; i++)
        {
            Shader s = Shader.Find(names[i]);
            if (s != null) return s;
        }
        return Shader.Find("Sprites/Default");
    }

    public void Initialize(Transform parent)
    {
        if (root != null) return;

        root = new GameObject("WutheringWinds_Visuals");
        if (parent != null) root.transform.SetParent(parent, false);

        rainTex = BuildRainStreakTexture(32, 128);

        Shader partShader = FindRuntimeShader("Particles/Alpha Blended", "Legacy Shaders/Particles/Alpha Blended", "Unlit/Transparent", "Sprites/Default");
        Shader deckShader = FindRuntimeShader("Sprites/Default", "Unlit/Transparent", "Particles/Alpha Blended");
        Shader lineShader = FindRuntimeShader("Particles/Alpha Blended", "Legacy Shaders/Particles/Alpha Blended", "Sprites/Default", "Hidden/Internal-Colored");

        // Legacy particle shaders double both RGB and alpha. Prefer a single,
        // premultiplied blend for clouds so overlapping sunlit puffs retain detail.
        cloudMat = new Material(FindRuntimeShader("Sprites/Default", "Particles/Alpha Blended", "Legacy Shaders/Particles/Alpha Blended"));
        if (cloudMat.HasProperty("_TintColor")) cloudMat.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));

        deckCoreMat = new Material(deckShader);
        deckCoreMat.renderQueue = 2990; // Right behind 3D cloud puff mantle (3000)

        rainMat = new Material(partShader);
        rainMat.mainTexture = rainTex;
        if (rainMat.HasProperty("_TintColor")) rainMat.SetColor("_TintColor", new Color(0.90f, 0.95f, 1f, 0.85f));

        boltMat = new Material(lineShader);
        if (boltMat.HasProperty("_TintColor")) boltMat.SetColor("_TintColor", Color.white);

        SetupCloudParticleSystem();
        SetupCloudDeckCore();
        SetupRainParticleSystem();
        SetupBoltPool();
        SetupCoronaArcs();
        SetupFlashLight();
    }

    void SetupCloudParticleSystem()
    {
        var go = new GameObject("WW_StormClouds3D");
        go.transform.SetParent(root.transform, false);
        cloudPs = go.AddComponent<ParticleSystem>();
        var main = cloudPs.main;
        main.loop = false;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = MaxCloudParticles;
        main.startLifetime = 1000f;
        main.startSpeed = 0f;
        var em = cloudPs.emission;
        em.enabled = false;
        var shape = cloudPs.shape;
        shape.enabled = false;

        var pr = go.GetComponent<ParticleSystemRenderer>();
        pr.renderMode = ParticleSystemRenderMode.Billboard;
        pr.sharedMaterial = cloudMat;
        pr.sortMode = ParticleSystemSortMode.Distance;
        pr.maxParticleSize = 1.6f; // Allow giant storm puffs to fill frame smoothly
        pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        pr.receiveShadows = false;
        cloudPs.Pause();
    }

    void SetupCloudDeckCore()
    {
        deckCoreGo = new GameObject("WW_CloudDeckCore");
        deckCoreGo.transform.SetParent(root.transform, false);
        deckCoreMesh = BuildCloudDeckDiscMesh(48);
        discCoords = deckCoreMesh.uv;
        discUvs = new Vector2[discCoords.Length];
        deckRadius = 0f;
        var mf = deckCoreGo.AddComponent<MeshFilter>();
        mf.sharedMesh = deckCoreMesh;
        deckCoreRenderer = deckCoreGo.AddComponent<MeshRenderer>();
        deckCoreRenderer.sharedMaterial = deckCoreMat;
        deckCoreRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        deckCoreRenderer.receiveShadows = false;
        deckCoreRenderer.enabled = false;
    }

    // Pure helper for unit tests: computes solid cloud-sea core opacity from density & vertical distance to core plane.
    public static float ComputeCloudDeckCoreAlpha(float deckDensityPct, float absVerticalDistToCoreM)
    {
        // <= 60%: translucent puffs only; 100%: 0.88; >= 130% (Tempest=150%): 1.0 (100% impenetrable!)
        float densNorm = Mathf.Clamp01((deckDensityPct - 60f) / 70f);
        float baseAlpha = densNorm <= 0f ? 0f : Mathf.Lerp(0.45f, 1f, Mathf.Pow(densNorm, 0.55f));
        if (deckDensityPct >= 130f) baseAlpha = 1f;
        // Fade to 0 before reaching MainCamera's 100 m nearClipPlane at high altitude (hidden inside peak whiteout fog)
        float passFade = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((absVerticalDistToCoreM - 110f) / 220f));
        return Mathf.Clamp01(baseAlpha * passFade);
    }

    void SetupRainParticleSystem()
    {
        var go = new GameObject("WW_Rain3D");
        go.transform.SetParent(root.transform, false);
        rainPs = go.AddComponent<ParticleSystem>();
        var main = rainPs.main;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = RainCapacity;
        var emission = rainPs.emission;
        emission.enabled = false;
        var shape = rainPs.shape;
        shape.enabled = false;
        rainPs.Pause();

        rainRenderer = go.GetComponent<ParticleSystemRenderer>();
        rainRenderer.renderMode = ParticleSystemRenderMode.Stretch;
        rainRenderer.velocityScale = 0.013f;
        rainRenderer.lengthScale = 5.5f;
        rainRenderer.cameraVelocityScale = 0f; // Velocity below already includes camera motion.
        rainRenderer.sharedMaterial = rainMat;
        rainRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        rainRenderer.receiveShadows = false;
    }

    void SetupBoltPool()
    {
        for (int i = 0; i < BoltPoolSize; i++)
        {
            var slot = new BoltSlot();
            var go = new GameObject("WW_Bolt_" + i);
            go.transform.SetParent(root.transform, false);

            slot.Core = CreateBoltLine(go, "Core");
            slot.Glow = CreateBoltLine(go, "Glow");
            slot.Branches = new LineRenderer[MaxBranchesPerBolt];
            slot.BranchPos = new Vector3[MaxBranchesPerBolt][];
            for (int b = 0; b < MaxBranchesPerBolt; b++)
                slot.Branches[b] = CreateBoltLine(go, "Branch_" + b);

            DeactivateSlot(slot);
            bolts[i] = slot;
        }
    }

    void SetupCoronaArcs()
    {
        var holder = new GameObject("WW_CoronaArcs");
        holder.transform.SetParent(root.transform, false);
        for (int i = 0; i < CoronaArcCount; i++)
        {
            var lr = CreateBoltLine(holder, "Arc_" + i);
            lr.positionCount = 0;
            lr.enabled = false;
            coronaArcs[i] = lr;
        }
    }

    void SetupFlashLight()
    {
        var go = new GameObject("WW_LightningLight");
        go.transform.SetParent(root.transform, false);
        flashLight = go.AddComponent<Light>();
        flashLight.type = LightType.Directional;
        flashLight.color = new Color(0.76f, 0.88f, 1f);
        flashLight.intensity = 0f;
        flashLight.shadows = LightShadows.None;
        flashLight.enabled = false;
    }

    LineRenderer CreateBoltLine(GameObject parent, string name)
    {
        var child = new GameObject(name);
        child.transform.SetParent(parent.transform, false);
        var lr = child.AddComponent<LineRenderer>();
        lr.useWorldSpace = true;
        lr.sharedMaterial = boltMat;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.numCapVertices = 2;
        lr.numCornerVertices = 2;
        lr.enabled = false;
        return lr;
    }

    static void DeactivateSlot(BoltSlot s)
    {
        s.Active = false;
        s.Core.enabled = false;
        s.Glow.enabled = false;
        for (int b = 0; b < s.Branches.Length; b++) s.Branches[b].enabled = false;
    }

    // Shifts active world-space lightning bolts when SimplePlanes shifts its floating origin.
    public void OnFloatingOriginShift(Vector3 originDelta)
    {
        if (originDelta.sqrMagnitude < 1e-6f) return;
        for (int i = 0; i < bolts.Length; i++)
        {
            var s = bolts[i];
            if (!s.Active) continue;
            ShiftArray(s.CorePos, -originDelta);
            if (s.CorePos != null)
            {
                s.Core.SetPositions(s.CorePos);
                s.Glow.SetPositions(s.CorePos);
            }
            for (int b = 0; b < s.ActiveBranches; b++)
            {
                ShiftArray(s.BranchPos[b], -originDelta);
                if (s.BranchPos[b] != null) s.Branches[b].SetPositions(s.BranchPos[b]);
            }
        }
    }

    static void ShiftArray(Vector3[] arr, Vector3 offset)
    {
        if (arr == null) return;
        for (int i = 0; i < arr.Length; i++) arr[i] += offset;
    }

    // Updates all 3D thunderhead cloud puffs AND the thick high-altitude overcast cloud deck inside one ParticleSystem.
    public void UpdateClouds(StormCellField field, Vector3 originOffset, Camera cam, Light skyLight, float aboveCloudDeck, float deckFlashGlow, WutheringWindsConfig cfg, bool useVolume = false)
    {
        if (cloudPs == null) return;
        bool wantCells = cfg != null && cfg.Enabled && cfg.Clouds3DEnabled && field != null && field.Cells.Length > 0;
        bool wantDeck = cfg != null && cfg.Enabled && cfg.CloudDeckEnabled && cfg.CloudDeckDensity > 0.5f;
        if (useVolume || (!wantCells && !wantDeck) || cam == null)
        {
            if (cloudPs.particleCount > 0) cloudPs.Clear();
            if (deckCoreRenderer != null) deckCoreRenderer.enabled = false;
            return;
        }

        Vector3 camPos = cam.transform.position;
        if (cloudTex == null)
        {
            PrepareClouds();
            Color32[][] pixels = pendingClouds.GetAwaiter().GetResult();
            pendingClouds = null;
            cloudMat.mainTexture = cloudTex = CloudTexture(pixels[0], PuffSize, TextureWrapMode.Clamp);
            deckCoreMat.mainTexture = deckSeaTex = CloudTexture(pixels[1], SeaSize, TextureWrapMode.Repeat);
        }
        Vector3 camAbs = camPos + originOffset;
        float backdrop = 1f - StormFieldSolver.CellVeil(camAbs, field, cfg);
        Color amb = RenderSettings.ambientLight;
        float dayLight = skyLight != null ? Mathf.Clamp01(skyLight.intensity * 0.85f) : 0.65f;
        Color sunTint = skyLight != null ? Color.Lerp(Color.white, skyLight.color, 0.45f) : Color.white;
        float stormDark = cfg.SkyStormOverride ? Mathf.Lerp(1f, 0.56f, Mathf.Clamp01(cfg.Intensity * 0.01f)) : 0.92f;
        float lum = Mathf.Clamp(Mathf.Max(amb.grayscale, dayLight * 0.72f) * stormDark, 0.14f, 0.88f);
        float sunlitLum = Mathf.Clamp(Mathf.Max(dayLight * 1.15f, amb.grayscale * 1.3f), 0.20f, 1.0f);

        Color baseCol = new Color(lum * 0.42f, lum * 0.46f, lum * 0.54f, 1f);
        Color topCol = new Color(lum * 0.86f, lum * 0.90f, lum * 0.96f, 1f);
        Color sunlitSeaCol = new Color(sunlitLum * sunTint.r, sunlitLum * sunTint.g, sunlitLum * sunTint.b, 1f);
        Color flashCol = new Color(0.76f, 0.88f, 1f, 1f);

        float farClip = cam.farClipPlane;
        float coreAlt = (cfg.CloudDeckBaseAltM + cfg.CloudDeckTopAltM) * 0.5f;
        float opacity = wantDeck ? backdrop * ComputeCloudDeckCoreAlpha(cfg.CloudDeckDensity, Mathf.Abs(camAbs.y - coreAlt)) : 0f;
        Vector3 sun = skyLight != null ? -skyLight.transform.forward : Vector3.up;
        Vector3 travel = field != null ? field.DeckTravel : Vector3.zero;
        Vector3 deckEye = camAbs - travel;
        int idx = 0;

        // 1. Lower/mid-altitude 3D thunderhead storm cells
        if (wantCells)
        {
            StormCell[] cells = field.Cells;
            for (int c = 0; c < cells.Length && idx < MaxCloudParticles; c++)
            {
                StormCell cell = cells[c];
                Vector3 centerWorld = cell.AbsCenter - originOffset;
                float halfH = Mathf.Max(180f, 0.5f * (cell.TopAlt - cell.BaseAlt));
                float baseWorldY = cell.BaseAlt - originOffset.y;
                float transmission = camAbs.y > coreAlt && cell.TopAlt < coreAlt ? 1f - opacity : 1f;
                if (transmission < 0.01f) continue;

                float cellDist = Vector3.Distance(centerWorld, camPos);
                if (cellDist > farClip + cell.Radius * 1.4f) continue;

                float farFade = transmission * Mathf.Clamp01((farClip * 0.95f - cellDist) / Mathf.Max(1200f, cell.Radius * 1.6f));
                farFade *= field.Visibility(cell);
                if (farFade <= 0.01f) continue;

                for (int p = 0; p < PuffsPerCell && idx < MaxCloudParticles; p++)
                {
                    float layerT = (float)p / (PuffsPerCell - 1);
                    float ang = Hash01(cell.Seed, p * 19 + 3) * Mathf.PI * 2f;
                    float radialFrac = p < 6
                        ? Mathf.Lerp(0.15f, 0.88f, Hash01(cell.Seed, p * 23 + 7))
                        : (p < 12 ? Mathf.Lerp(0.05f, 0.65f, Hash01(cell.Seed, p * 29 + 11))
                                  : Mathf.Lerp(0.10f, 0.72f, Hash01(cell.Seed, p * 31 + 13)));
                    float altFrac = p < 6
                        ? Mathf.Lerp(0.02f, 0.24f, Hash01(cell.Seed, p * 37 + 17))
                        : (p < 12 ? Mathf.Lerp(0.28f, 0.78f, Hash01(cell.Seed, p * 41 + 19))
                                  : Mathf.Lerp(0.76f, 0.98f, Hash01(cell.Seed, p * 43 + 23)));

                    // Stagger three overlapping interior puffs along the vertical axis.
                    // Random edge puffs alone leave conspicuous holes in tall cells.
                    bool interior = p == 0 || p == 6 || p == 12;
                    if (interior)
                    {
                        radialFrac *= 0.18f;
                        altFrac = p == 0 ? 0.17f : p == 6 ? 0.49f : 0.79f;
                    }
                    float r = cell.Radius * radialFrac;
                    float px = Mathf.Cos(ang), pz = Mathf.Sin(ang);
                    Vector3 puffPos = new Vector3(
                        centerWorld.x + px * r,
                        baseWorldY + altFrac * (halfH * 2f),
                        centerWorld.z + pz * r);

                    float puffSize = cell.Radius * Mathf.Lerp(1.04f, 1.48f, Hash01(cell.Seed, p * 47 + 29));
                    if (interior) puffSize = Mathf.Max(cell.Radius * 1.88f, halfH * 1.42f);
                    puffSize = Mathf.Clamp(puffSize, 260f, interior ? 3900f : 2000f);

                    float distToCam = Vector3.Distance(puffPos, camPos);
                    float nearFade = Mathf.Clamp01((distToCam - puffSize * 0.22f) / (puffSize * 0.55f));
                    float alpha = (interior ? 0.94f : Mathf.Lerp(0.69f, 0.54f, layerT)) * farFade * nearFade;
                    if (alpha <= 0.01f) continue;

                    Color col = Color.Lerp(baseCol, topCol, Mathf.Clamp01(altFrac * 1.15f));
                    float facing = (px * sun.x + pz * sun.z) * radialFrac + (altFrac - 0.4f) * sun.y;
                    float sunlit = Mathf.Clamp01(facing * 0.55f + altFrac * 0.4f + 0.14f);
                    col = Color.Lerp(col, sunlitSeaCol, sunlit * dayLight * (cfg.SkyStormOverride ? 0.36f : 0.85f));
                    if (cell.FlashGlow > 0.01f)
                        col = Color.Lerp(col, flashCol, cell.FlashGlow * 0.85f);
                    col.a = alpha;

                    var pt = new ParticleSystem.Particle();
                    pt.position = puffPos;
                    pt.velocity = Vector3.zero;
                    pt.startSize = puffSize;
                    pt.rotation = (Hash01(cell.Seed, p * 53 + 31) - 0.5f) * 95f;
                    pt.startColor = col;
                    pt.remainingLifetime = 100f;
                    pt.startLifetime = 100f;
                    cloudParticles[idx++] = pt;
                }
            }
        }

        if (wantCells && cfg.DistantClouds && backdrop > 0.01f && farClip > 6600f)
        {
            // A fixed world grid, not a sphere attached to the camera. Fade both
            // edges before recycling a tile. No collisions, WXR or charge.
            const float step = 6900f;
            Vector3 flow = field.WindTravel * 0.22f;
            Vector3 eye = camAbs - flow;
            int cx = Mathf.RoundToInt(eye.x / step), cz = Mathf.RoundToInt(eye.z / step);
            float gain = backdrop * Mathf.Clamp01(cfg.CloudCellCount / 20f);
            if (camAbs.y > coreAlt) gain *= 1f - opacity;
            for (int x = cx - FarGridHalf; x <= cx + FarGridHalf; x++)
            for (int z = cz - FarGridHalf; z <= cz + FarGridHalf; z++)
            {
                int seed = x * 73856093 ^ z * 19349663;
                Vector3 pos = new Vector3((x + Hash01(seed, 17) - 0.5f) * step,
                    Mathf.Lerp(cfg.CloudBaseAltM, cfg.CloudTopAltM, 0.22f + 0.4f * Hash01(seed, 24)),
                    (z + Hash01(seed, 37) - 0.5f) * step);
                float d = (pos - eye).magnitude;
                float fade = Mathf.InverseLerp(6600f, 10600f, d) * Mathf.InverseLerp(38000f, 26500f, d)
                    * Mathf.InverseLerp(farClip, farClip - 4800f, d) * gain;
                if (fade <= 0.01f) continue;
                float size = Mathf.Min(6800f, (cfg.CloudTopAltM - cfg.CloudBaseAltM) * 1.55f);
                for (int i = 0; i < 2; i++)
                {
                    Color tint = Color.Lerp(baseCol, topCol, 0.54f + i * 0.31f);
                    tint.a = fade * 0.59f;
                    cloudParticles[idx++] = new ParticleSystem.Particle {
                        position = pos + flow - originOffset + new Vector3(0.38f,0.14f,0.12f) * (size * i),
                        startColor = tint, startSize = size * (0.78f + 0.49f * Hash01(seed, i + 41)),
                        rotation = Hash01(seed, i + 49) * 80f, remainingLifetime = 100f, startLifetime = 100f
                    };
                }
            }
        }

        // 2. Sample both the cloud sea and its mantle in the same moving coordinate frame.
        if (wantDeck && backdrop > 0.001f && idx < MaxCloudParticles)
        {
            const float tileStep = 2800f;
            float deckBase = cfg.CloudDeckBaseAltM;
            float deckTop = Mathf.Max(deckBase + 600f, cfg.CloudDeckTopAltM);
            float densityScale = backdrop * Mathf.Clamp(cfg.CloudDeckDensity * 0.01f, 0f, 1.5f);
            float aboveView = Mathf.Clamp01((camAbs.y - (deckTop - 300f)) / 600f);
            float viewMix = Mathf.Max(aboveCloudDeck, aboveView);

            Color deckUnderCol = new Color(lum * 0.34f, lum * 0.38f, lum * 0.46f, 1f);
            Color deckUpperCol = Color.Lerp(topCol, sunlitSeaCol, Mathf.Lerp(0.32f, 1.0f, viewMix));

            UpdateCloudDeckCoreMesh(farClip, deckEye, originOffset - travel, coreAlt, opacity, deckUnderCol, sunlitSeaCol, flashCol, deckFlashGlow);

            int cx = Mathf.RoundToInt(deckEye.x / tileStep);
            int cz = Mathf.RoundToInt(deckEye.z / tileStep);
            float maxDeckDist = Mathf.Min(farClip * 0.96f, tileStep * (DeckGridHalf + 0.15f));

            for (int gz = -DeckGridHalf; gz <= DeckGridHalf && idx < MaxCloudParticles; gz++)
            {
                for (int gx = -DeckGridHalf; gx <= DeckGridHalf && idx < MaxCloudParticles; gx++)
                {
                    int tx = cx + gx;
                    int tz = cz + gz;
                    int tileSeed = tx * 73856093 ^ tz * 19349663 ^ 42013;

                    float jx = (Hash01(tileSeed, 11) - 0.5f) * tileStep * 0.65f;
                    float jz = (Hash01(tileSeed, 17) - 0.5f) * tileStep * 0.65f;
                    float absX = tx * tileStep + jx;
                    float absZ = tz * tileStep + jz;

                    float dx = absX - deckEye.x;
                    float dz = absZ - deckEye.z;
                    float horizDist = Mathf.Sqrt(dx * dx + dz * dz);
                    if (horizDist > maxDeckDist) continue;

                    float edgeFade = Mathf.Clamp01((maxDeckDist - horizDist) / (tileStep * 2.2f));
                    if (edgeFade <= 0.01f) continue;

                    float ripple = StormFieldSolver.DeckRipple(absX, absZ);
                    float bank = StormNoise.Value3D(absX * 0.00011f, 8.9f, absZ * 0.00011f);
                    float light = Mathf.Clamp01(0.55f + bank * 0.55f + ripple / 480f);

                    // Two overlapping vertical puff layers per tile: dark hanging underside + billowing sunlit top crest
                    for (int layer = 0; layer < 2 && idx < MaxCloudParticles; layer++)
                    {
                        // The transparent core has no depth writes. Attenuate the hidden side explicitly.
                        float transmission = (camAbs.y > coreAlt) == (layer == 0) ? 1f - opacity : 1f;
                        if (transmission < 0.01f) continue;
                        float altY = layer == 0
                            ? Mathf.Lerp(deckBase, deckTop, 0.18f) + ripple
                            : Mathf.Lerp(deckBase, deckTop, 0.86f) + ripple * 0.8f;

                        Vector3 posWorld = new Vector3(
                            absX + travel.x - originOffset.x + (layer == 1 ? (Hash01(tileSeed, 31) - 0.5f) * 650f : 0f),
                            altY - originOffset.y,
                            absZ + travel.z - originOffset.z + (layer == 1 ? (Hash01(tileSeed, 37) - 0.5f) * 650f : 0f));

                        float puffSize = tileStep * Mathf.Lerp(1.55f, 2.25f, Hash01(tileSeed, 41 + layer * 13)) * (1f + bank * 0.13f);
                        float distToCam = Vector3.Distance(posWorld, camPos);
                        float clipFade = Mathf.Clamp01((farClip - distToCam) / (tileStep * 1.2f));
                        if (clipFade <= 0.01f) continue;

                        float nearFade = Mathf.Clamp01((distToCam - puffSize * 0.32f) / (puffSize * 0.55f));
                        float baseAlpha = (layer == 0 ? 0.74f : 0.84f) * densityScale;
                        float alpha = Mathf.Min(baseAlpha, 0.96f) * edgeFade * nearFade * transmission * clipFade;
                        if (alpha <= 0.01f) continue;

                        Color col = layer == 0
                            ? Color.Lerp(deckUnderCol, sunlitSeaCol * 0.82f, viewMix * 0.55f)
                            : deckUpperCol;
                        col *= Mathf.Lerp(0.61f, 1.05f, light);
                        if (deckFlashGlow > 0.01f)
                        {
                            float glowMask = (layer == 0 ? 0.80f : 0.45f) * Mathf.Clamp01(1f - horizDist / 12000f);
                            col = Color.Lerp(col, flashCol, deckFlashGlow * glowMask);
                        }
                        col.a = alpha;

                        var pt = new ParticleSystem.Particle();
                        pt.position = posWorld;
                        pt.velocity = Vector3.zero;
                        pt.startSize = puffSize;
                        pt.rotation = (Hash01(tileSeed, 53 + layer * 19) - 0.5f) * 120f;
                        pt.startColor = col;
                        pt.remainingLifetime = 100f;
                        pt.startLifetime = 100f;
                        cloudParticles[idx++] = pt;
                    }
                }
            }
        }
        else if (deckCoreRenderer != null)
        {
            deckCoreRenderer.enabled = false;
        }

        cloudPs.SetParticles(cloudParticles, idx);
    }

    // Explicit mesh UVs work even with shaders that ignore material tiling.
    // Centre and UV origin move together, so recentering never changes the world sample.
    public static Vector2 SeaUv(Vector2 coord, float radius, Vector2 anchor)
    {
        return coord * (radius / SeaTile) + new Vector2(
            Mathf.Repeat(anchor.x / SeaTile, 1f), Mathf.Repeat(anchor.y / SeaTile, 1f));
    }

    void UpdateCloudDeckCoreMesh(float farClip, Vector3 deckEye, Vector3 localOrigin, float coreAlt,
        float alpha, Color deckUnderCol, Color sunlitSeaCol, Color flashCol, float deckFlashGlow)
    {
        if (deckCoreRenderer == null || deckCoreGo == null || deckCoreMat == null) return;
        if (alpha <= 0.01f)
        {
            deckCoreRenderer.enabled = false;
            return;
        }

        float radius = Mathf.Clamp(farClip * 0.94f, 18000f, 180000f);
        Vector2 eye = new Vector2(deckEye.x, deckEye.z);
        if (Mathf.Abs(radius - deckRadius) > 1f || (eye - deckAnchor).sqrMagnitude > 250f * 250f)
        {
            deckAnchor = eye;
            deckRadius = radius;
            for (int i = 0; i < discUvs.Length; i++)
                discUvs[i] = SeaUv(discCoords[i], radius, deckAnchor);
            deckCoreMesh.uv = discUvs;
            deckCoreGo.transform.localScale = new Vector3(radius, 1f, radius);
        }
        deckCoreGo.transform.position = new Vector3(deckAnchor.x, coreAlt, deckAnchor.y) - localOrigin;

        bool viewingFromAbove = deckEye.y >= coreAlt;
        Color col = viewingFromAbove ? sunlitSeaCol : deckUnderCol;
        if (deckFlashGlow > 0.01f)
            col = Color.Lerp(col, flashCol, deckFlashGlow * (viewingFromAbove ? 0.35f : 0.72f));
        col.a = alpha;
        if (deckCoreMat.HasProperty("_Color")) deckCoreMat.color = col;
        else if (deckCoreMat.HasProperty("_TintColor")) deckCoreMat.SetColor("_TintColor", col);
        deckCoreRenderer.enabled = true;
    }

    // Updates camera-anchored velocity-aligned 3D rain curtain (fades to 0 in clear sky above cloud deck).
    static float WrapRain(float x, float size)
    {
        return x - size * Mathf.Floor(x / size + 0.5f);
    }

    // Periodic world-space volumes. Near drops cover the aircraft camera; the
    // second band remains visible past the distant camera's near clip plane.
    public void UpdateRain(Camera cam, Vector3 origin, Vector3 wind, float immersion, float coverage,
        WutheringWindsConfig cfg, float dt)
    {
        if (rainPs == null) return;
        float gain = cfg.Enabled && cfg.RainEnabled ? coverage * cfg.RainIntensity * cfg.Intensity * 0.0001f : 0f;
        if (cam == null || gain <= 0.005f)
        {
            if (liveDrops > 0) rainPs.Clear();
            liveDrops = 0;
            rainCamera = null;
            return;
        }
        Vector3 eye = cam.transform.position + origin;
        Vector3 travel = eye - previousEye;
        if (cam != rainCamera || dt <= 0f || travel.sqrMagnitude > Mathf.Pow(5f + 650f * dt, 2f)) travel = Vector3.zero;
        previousEye = eye;
        rainCamera = cam;
        Vector3 fall = new Vector3(wind.x, Mathf.Min(-10f, wind.y - 42f), wind.z);
        Vector3 drift = fall * dt - travel;
        Vector3 relative = dt > 0f ? Vector3.ClampMagnitude(drift / dt, 340f) : fall;
        int count = Mathf.Clamp(Mathf.RoundToInt(820f * gain * (1f + immersion * 0.55f)), 1, RainCapacity);
        float farSize = Mathf.Clamp(cam.nearClipPlane * 2.5f, 120f, 320f);
        Vector3 farCenter = cam.transform.forward * (cam.nearClipPlane + farSize * 0.48f);
        Color32 nearInk = new Color(0.86f, 0.92f, 1f, 0.44f * coverage);
        Color32 farInk = new Color(0.79f, 0.87f, 1f, 0.36f * coverage);
        for (int i = 0; i < count; i++)
        {
            bool far = i % 3 == 0;
            float size = far ? farSize : 64f;
            Vector3 center = far ? farCenter : Vector3.zero;
            Vector3 v = rainOffsets[i] + drift - center;
            if (i >= liveDrops)
                v = size * new Vector3(Hash01(i, 73) - 0.5f, Hash01(i, 79) - 0.5f, Hash01(i, 83) - 0.5f);
            rainOffsets[i] = center + new Vector3(WrapRain(v.x, size), WrapRain(v.y, size), WrapRain(v.z, size));
            drops[i].position = cam.transform.position + rainOffsets[i];
            if (dt > 0f || i >= liveDrops) drops[i].velocity = relative;
            drops[i].startColor = far ? farInk : nearInk;
            drops[i].startSize = far ? 0.19f : 0.064f;
            drops[i].startLifetime = drops[i].remainingLifetime = 1f;
        }
        liveDrops = count;
        rainPs.SetParticles(drops, count);
    }

    // Spawns a jagged 3D branching lightning bolt from startWorld to endWorld.
    public void SpawnBolt(Vector3 startWorld, Vector3 endWorld, bool isDirectHit, int seed)
    {
        BoltSlot slot = null;
        float oldestAge = -1f;
        for (int i = 0; i < bolts.Length; i++)
        {
            if (!bolts[i].Active) { slot = bolts[i]; break; }
            if (bolts[i].Age > oldestAge) { oldestAge = bolts[i].Age; slot = bolts[i]; }
        }
        if (slot == null) return;

        int branches = isDirectHit ? 4 : 3;
        StormFieldSolver.BuildBoltGeometry(startWorld, endWorld, 4, branches, seed, tmpMain, tmpBranches);

        slot.Active = true;
        slot.Age = 0f;
        slot.Duration = isDirectHit ? 0.44f : 0.34f;
        slot.IsDirectHit = isDirectHit;
        slot.BaseWidth = isDirectHit ? 1.5f : Mathf.Clamp(Vector3.Distance(startWorld, endWorld) * 0.0045f, 2.2f, 8.5f);

        slot.CorePos = tmpMain.ToArray();
        slot.Core.positionCount = slot.CorePos.Length;
        slot.Core.SetPositions(slot.CorePos);
        slot.Core.enabled = true;

        slot.Glow.positionCount = slot.CorePos.Length;
        slot.Glow.SetPositions(slot.CorePos);
        slot.Glow.enabled = true;

        slot.ActiveBranches = Mathf.Min(tmpBranches.Count, slot.Branches.Length);
        for (int b = 0; b < slot.Branches.Length; b++)
        {
            if (b < slot.ActiveBranches)
            {
                slot.BranchPos[b] = tmpBranches[b].ToArray();
                slot.Branches[b].positionCount = slot.BranchPos[b].Length;
                slot.Branches[b].SetPositions(slot.BranchPos[b]);
                slot.Branches[b].enabled = true;
            }
            else
            {
                slot.BranchPos[b] = null;
                slot.Branches[b].enabled = false;
            }
        }

        // Aim transient directional flash light from strike toward scene
        if (flashLight != null)
        {
            Vector3 dir = (endWorld - startWorld);
            if (dir.sqrMagnitude > 1f) flashLight.transform.rotation = Quaternion.LookRotation(dir.normalized);
        }

        UpdateBoltSlotVisual(slot, 1f);
    }

    public void UpdateBoltsAndLighting(float dt, float globalFlashIntensity)
    {
        for (int i = 0; i < bolts.Length; i++)
        {
            var s = bolts[i];
            if (!s.Active) continue;
            s.Age += dt;
            if (s.Age >= s.Duration)
            {
                DeactivateSlot(s);
                continue;
            }
            float t = s.Age / s.Duration;
            // Realistic double-return-stroke flicker envelope
            float flicker;
            if (t < 0.16f) flicker = 1f;
            else if (t < 0.27f) flicker = 0.28f;
            else if (t < 0.44f) flicker = 0.92f;
            else flicker = Mathf.Pow(1f - ((t - 0.44f) / 0.56f), 1.8f) * (0.65f + 0.35f * Mathf.Sin(s.Age * 95f));

            UpdateBoltSlotVisual(s, Mathf.Clamp01(flicker));
        }

        if (flashLight != null)
        {
            if (globalFlashIntensity > 0.01f)
            {
                flashLight.enabled = true;
                flashLight.intensity = globalFlashIntensity * 2.2f;
            }
            else if (flashLight.enabled)
            {
                flashLight.intensity = 0f;
                flashLight.enabled = false;
            }
        }
    }

    static void UpdateBoltSlotVisual(BoltSlot s, float intensity)
    {
        float w = s.BaseWidth * Mathf.Lerp(0.45f, 1.1f, intensity);
        s.Core.startWidth = w;
        s.Core.endWidth = w * 0.55f;
        var coreCol = new Color(0.95f, 0.98f, 1f, intensity);
        s.Core.startColor = coreCol;
        s.Core.endColor = coreCol;

        s.Glow.startWidth = w * 3.4f;
        s.Glow.endWidth = w * 2.1f;
        var glowCol = new Color(0.42f, 0.68f, 1f, intensity * 0.55f);
        s.Glow.startColor = glowCol;
        s.Glow.endColor = glowCol;

        var brCol = new Color(0.75f, 0.88f, 1f, intensity * 0.85f);
        for (int b = 0; b < s.ActiveBranches; b++)
        {
            s.Branches[b].startWidth = w * 0.55f;
            s.Branches[b].endWidth = w * 0.12f;
            s.Branches[b].startColor = brCol;
            s.Branches[b].endColor = new Color(brCol.r, brCol.g, brCol.b, 0f);
        }
    }

    // Renders crackling St. Elmo's corona arcs across aircraft extremities during pre-strike warning.
    public void UpdateCoronaWarning(Transform cockpitTr, float warningProgress, float simTime)
    {
        bool active = cockpitTr != null && warningProgress > 0.02f;
        for (int i = 0; i < coronaArcs.Length; i++)
        {
            var lr = coronaArcs[i];
            if (lr == null) continue;
            if (!active)
            {
                if (lr.enabled) lr.enabled = false;
                continue;
            }

            // Flicker rapidly as charge builds toward strike
            int seed = Mathf.FloorToInt(simTime * 28f) * 37 + i * 113;
            bool visible = Hash01(seed, 5) < Mathf.Lerp(0.35f, 0.95f, warningProgress);
            lr.enabled = visible;
            if (!visible) continue;

            // Anchor arcs around nose/wingtip perimeter of the aircraft
            Vector3 startLocal, endLocal;
            if (i == 0) { startLocal = new Vector3(-4.5f, 0.4f, -0.5f); endLocal = new Vector3(0f, 0.6f, 5.2f); }
            else if (i == 1) { startLocal = new Vector3(4.5f, 0.4f, -0.5f); endLocal = new Vector3(0f, 0.6f, 5.2f); }
            else { startLocal = new Vector3(0f, 2.2f, -4.8f); endLocal = new Vector3(0f, 0.8f, 1.5f); }

            Vector3 a = cockpitTr.TransformPoint(startLocal);
            Vector3 b = cockpitTr.TransformPoint(endLocal);
            int n = coronaBuf.Length;
            for (int k = 0; k < n; k++)
            {
                float frac = (float)k / (n - 1);
                Vector3 p = Vector3.Lerp(a, b, frac);
                if (k > 0 && k < n - 1)
                {
                    float jag = 0.65f * warningProgress;
                    p += new Vector3(
                        (Hash01(seed, k * 7 + 1) - 0.5f) * 2f * jag,
                        (Hash01(seed, k * 7 + 2) - 0.5f) * 2f * jag,
                        (Hash01(seed, k * 7 + 3) - 0.5f) * 2f * jag);
                }
                coronaBuf[k] = p;
            }
            lr.positionCount = n;
            lr.SetPositions(coronaBuf);
            float w = Mathf.Lerp(0.05f, 0.16f, warningProgress);
            lr.startWidth = w;
            lr.endWidth = w * 0.6f;
            var col = new Color(0.55f, 0.85f, 1f, Mathf.Lerp(0.35f, 0.92f, warningProgress));
            lr.startColor = col;
            lr.endColor = col;
        }
    }

    // Draws cloud mist veil, cockpit canopy rain streaks, lightning exposure flash, and AC7 HUD static glitch.
    // Must be called from OnGUI at GUI.depth = 15 (below FlightHUD depth 10, below mod menus depth -10).
    public void DrawScreenOverlays(
        float cloudImmersion,
        float darkness,
        bool gpuClouds,
        float skyFlash,
        float aboveCloudDeck,
        float rainCoverage,
        float screenFlash,
        float warningProgress,
        float hudGlitchIntensity,
        int alertPhase,
        bool isCockpitView,
        float airspeedMps,
        float simTime,
        WutheringWindsConfig cfg,
        bool externalHudHandlesGlitch)
    {
        if (Event.current.type != EventType.Repaint || cfg == null || !cfg.Enabled) return;
        float sw = Screen.width;
        float sh = Screen.height;
        Color prevColor = GUI.color;

        // Dense storm layers absorb daylight. A discharge briefly illuminates the mist.
        if ((cfg.Clouds3DEnabled || cfg.CloudDeckEnabled) && cloudImmersion > 0.02f && cfg.CloudWhiteout > 0.5f)
        {
            float maxVeil = cfg.CloudDeckEnabled && cfg.CloudDeckDensity >= 120f ? 0.86f : 0.52f;
            // Volume scattering already obscures distant geometry. Retain a softer local veil.
            if (gpuClouds) maxVeil *= 1f - 0.68f * darkness;
            float veilA = Mathf.Clamp(cloudImmersion * cloudImmersion * (cfg.CloudWhiteout * 0.01f) * maxVeil, 0f, 0.88f);
            Color veilCol = Color.Lerp(new Color(0.68f, 0.73f, 0.78f, veilA), new Color(0.92f, 0.94f, 0.97f, veilA), aboveCloudDeck * 0.75f);
            Color absorbed = new Color(0.055f, 0.088f, 0.14f, veilA);
            veilCol = Color.Lerp(veilCol, absorbed, darkness);
            GUI.color = Color.Lerp(veilCol, new Color(0.78f, 0.87f, 1f, veilA), darkness * Mathf.Clamp01(skyFlash));
            GUI.DrawTexture(new Rect(0f, 0f, sw, sh), Texture2D.whiteTexture);
        }

        // 2. Cockpit / 1st-person canopy rain streaks (stops above cloud deck!)
        float belowDeck = Mathf.Clamp01(1f - aboveCloudDeck) * rainCoverage;
        if (isCockpitView && belowDeck > 0.05f && cfg.RainEnabled && cfg.CanopyRain && cfg.RainIntensity > 1f && cfg.Intensity > 1f)
        {
            DrawCanopyRain(sw, sh, airspeedMps, cloudImmersion, belowDeck, simTime, cfg);
        }

        // 3. Lightning exposure flash
        if (screenFlash > 0.01f)
        {
            GUI.color = new Color(0.84f, 0.92f, 1f, Mathf.Clamp(screenFlash * 0.58f, 0f, 0.64f));
            GUI.DrawTexture(new Rect(0f, 0f, sw, sh), Texture2D.whiteTexture);
        }

        // 4. St. Elmo pre-strike warning edge shimmer
        if (warningProgress > 0.25f && cfg.StrikeHudGlitch)
        {
            float pulse = 0.5f + 0.5f * Mathf.Sin(simTime * 28f);
            float borderA = (warningProgress - 0.25f) * 0.34f * pulse;
            GUI.color = new Color(0.45f, 0.82f, 1f, borderA);
            float edge = Mathf.Max(6f, sh * 0.014f);
            GUI.DrawTexture(new Rect(0f, 0f, sw, edge), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0f, sh - edge, sw, edge), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0f, edge, edge, sh - edge * 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(sw - edge, edge, edge, sh - edge * 2f), Texture2D.whiteTexture);

        }

        if (hudGlitchIntensity > 0.01f && cfg.StrikeHudGlitch && !externalHudHandlesGlitch)
            DrawAvionicsGlitch(sw, sh, hudGlitchIntensity, simTime);

        // Legacy or absent FlightHUD. Keep the same hierarchy, cadence and default inks.
        if (alertPhase != 0)
        {
            EnsureOverlayStyles(sh);
            Color ink = alertPhase == 1 ? new Color(1f, 0.75f, 0.15f) : new Color(1f, 0.25f, 0.2f);
            if (Mathf.Repeat(Time.realtimeSinceStartup, 0.5f) >= 0.35f) ink.a = 0.65f;
            DrawBanner(sw, sh * 0.145f, alertPhase == 1 ? "STATIC CHARGE" : "LIGHTNING STRIKE", ink);
        }

        GUI.color = prevColor;
    }

    void DrawCanopyRain(float sw, float sh, float airspeedMps, float cloudImmersion, float belowDeck, float simTime, WutheringWindsConfig cfg)
    {
        float gain = Mathf.Clamp((cfg.RainIntensity * 0.01f) * (cfg.Intensity * 0.01f) * Mathf.Lerp(0.65f, 1.35f, cloudImmersion) * belowDeck, 0f, 1.8f);
        int count = Mathf.Clamp(Mathf.RoundToInt(26 * gain), 6, 48);
        float speedFactor = Mathf.Clamp(airspeedMps / 120f, 0.12f, 2.2f);
        float cx = sw * 0.5f;
        float cy = sh * 0.48f;
        float diag = Mathf.Sqrt(cx * cx + cy * cy);

        Matrix4x4 oldMat = GUI.matrix;
        for (int i = 0; i < count; i++)
        {
            float ang = Hash01(901, i * 13 + 1) * Mathf.PI * 2f;
            float phase = (simTime * (0.45f + 0.75f * speedFactor) + Hash01(901, i * 17 + 5)) % 1f;
            float r = Mathf.Lerp(diag * 0.14f, diag * 1.05f, phase * phase);
            float x = cx + Mathf.Cos(ang) * r;
            float y = cy + Mathf.Sin(ang) * r;
            float len = Mathf.Lerp(14f, 52f, speedFactor * 0.5f) * Mathf.Lerp(0.6f, 1.3f, phase);
            float thick = Mathf.Max(1.5f, sh * 0.002f);
            float alpha = Mathf.Sin(phase * Mathf.PI) * 0.24f * Mathf.Clamp01(gain);

            GUI.color = new Color(0.84f, 0.91f, 0.98f, alpha);
            GUIUtility.RotateAroundPivot(ang * Mathf.Rad2Deg, new Vector2(x, y));
            GUI.DrawTexture(new Rect(x, y - thick * 0.5f, len, thick), Texture2D.whiteTexture);
            GUI.matrix = oldMat;
        }
    }

    void DrawAvionicsGlitch(float sw, float sh, float g, float simTime)
    {
        int frameSeed = Mathf.FloorToInt(simTime * 36f);
        int bars = Mathf.Clamp(Mathf.RoundToInt(6 + 14 * g), 4, 20);

        // Monochrome analog CRT horizontal retrace streaks (low RGB noise fallback when FlightHUD is absent)
        for (int i = 0; i < bars; i++)
        {
            float y = Hash01(frameSeed, i * 11 + 1) * sh;
            float h = Mathf.Lerp(1.2f, sh * 0.008f, Hash01(frameSeed, i * 11 + 2) * g);
            float x = (Hash01(frameSeed, i * 11 + 3) - 0.1f) * sw;
            float w = Mathf.Lerp(sw * 0.18f, sw * 0.78f, Hash01(frameSeed, i * 11 + 4));
            float a = g * Mathf.Lerp(0.10f, 0.28f, Hash01(frameSeed, i * 11 + 6));
            GUI.color = new Color(0.84f, 0.96f, 0.88f, a);
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
        }

    }

    void EnsureOverlayStyles(float sh)
    {
        int mainSize = Mathf.Clamp(Mathf.RoundToInt(sh * (30f / 1080f)), 16, 42);
        if (warnStyle == null || warnStyle.fontSize != mainSize)
        {
            warnStyle = new GUIStyle(GUI.skin.label);
            warnStyle.alignment = TextAnchor.MiddleCenter;
            warnStyle.fontSize = mainSize;
            warnStyle.fontStyle = FontStyle.Bold;
            warnStyle.normal.textColor = Color.white;

            warnShadowStyle = new GUIStyle(warnStyle);
            warnShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);

        }
    }

    void DrawBanner(float sw, float y, string title, Color col)
    {
        float h = warnStyle.fontSize + 10f;
        var rect = new Rect(0f, y, sw, h);
        GUI.color = new Color(0f, 0f, 0f, col.a * 0.65f);
        GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), title, warnShadowStyle);
        GUI.color = col;
        GUI.Label(rect, title, warnStyle);

    }

    public void SetActive(bool active)
    {
        if (root == null) return;
        if (!active) ClearAll();
        if (root.activeSelf != active) root.SetActive(active);
    }

    public void ClearAll()
    {
        if (cloudPs != null) cloudPs.Clear();
        if (deckCoreRenderer != null) deckCoreRenderer.enabled = false;
        if (rainPs != null) rainPs.Clear();
        liveDrops = 0;
        rainCamera = null;
        liveDrops = 0;
        rainCamera = null;
        for (int i = 0; i < bolts.Length; i++) if (bolts[i] != null) DeactivateSlot(bolts[i]);
        for (int i = 0; i < coronaArcs.Length; i++) if (coronaArcs[i] != null) coronaArcs[i].enabled = false;
        if (flashLight != null) { flashLight.intensity = 0f; flashLight.enabled = false; }
    }

    public void Dispose()
    {
        ClearAll();
        if (root != null) { UnityEngine.Object.Destroy(root); root = null; }
        if (deckCoreMesh != null) { UnityEngine.Object.Destroy(deckCoreMesh); deckCoreMesh = null; }
        if (cloudMat != null) { UnityEngine.Object.Destroy(cloudMat); cloudMat = null; }
        if (deckCoreMat != null) { UnityEngine.Object.Destroy(deckCoreMat); deckCoreMat = null; }
        if (rainMat != null) { UnityEngine.Object.Destroy(rainMat); rainMat = null; }
        if (boltMat != null) { UnityEngine.Object.Destroy(boltMat); boltMat = null; }
        if (cloudTex != null) { UnityEngine.Object.Destroy(cloudTex); cloudTex = null; }
        if (deckSeaTex != null) { UnityEngine.Object.Destroy(deckSeaTex); deckSeaTex = null; }
        if (rainTex != null) { UnityEngine.Object.Destroy(rainTex); rainTex = null; }
    }

    // Concentric radial disc mesh: alpha=1.0 across inner 78% (100% opaque under/over aircraft),
    // smoothly feathering to 0 at horizon edge (78..100%).
    static Mesh BuildCloudDeckDiscMesh(int segments)
    {
        float[] ringR = { 0.40f, 0.78f, 0.91f, 1.00f };
        float[] ringA = { 1.00f, 1.00f, 0.42f, 0.00f };

        int ringCount = ringR.Length;
        int vertCount = 1 + ringCount * segments;
        var verts = new Vector3[vertCount];
        var uvs = new Vector2[vertCount];
        var cols = new Color[vertCount];

        verts[0] = Vector3.zero;
        uvs[0] = Vector2.zero;
        cols[0] = new Color(1f, 1f, 1f, 1f);

        int v = 1;
        for (int r = 0; r < ringCount; r++)
        {
            float rad = ringR[r];
            float a = ringA[r];
            for (int s = 0; s < segments; s++)
            {
                float ang = (s / (float)segments) * Mathf.PI * 2f;
                float x = Mathf.Cos(ang) * rad;
                float z = Mathf.Sin(ang) * rad;
                verts[v] = new Vector3(x, 0f, z);
                uvs[v] = new Vector2(x, z);
                cols[v] = new Color(1f, 1f, 1f, a);
                v++;
            }
        }

        var tris = new List<int>(segments * 3 + (ringCount - 1) * segments * 6);
        for (int s = 0; s < segments; s++)
        {
            int next = (s + 1) % segments;
            tris.Add(0);
            tris.Add(1 + next);
            tris.Add(1 + s);
        }
        for (int r = 0; r < ringCount - 1; r++)
        {
            int i0 = 1 + r * segments;
            int i1 = 1 + (r + 1) * segments;
            for (int s = 0; s < segments; s++)
            {
                int next = (s + 1) % segments;
                tris.Add(i0 + s);
                tris.Add(i0 + next);
                tris.Add(i1 + next);

                tris.Add(i0 + s);
                tris.Add(i1 + next);
                tris.Add(i1 + s);
            }
        }

        var mesh = new Mesh();
        mesh.name = "WW_CloudDeckDisc";
        mesh.vertices = verts;
        mesh.uv = uvs;
        mesh.colors = cols;
        mesh.triangles = tris.ToArray();
        mesh.RecalculateNormals();
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(2f, 2f, 2f));
        return mesh;
    }

    // Periodic seamless billowing cloud-sea albedo texture (alpha=255 everywhere so core is 100% solid).
    static Color32[] BuildSeaPixels(int size)
    {
        var cols = new Color32[size * size];

        for (int y = 0; y < size; y++)
        {
            float fy = (float)y / size;
            for (int x = 0; x < size; x++)
            {
                float fx = (float)x / size;
                float shade = CloudSeaShade(fx, fy);
                byte b = (byte)Mathf.RoundToInt(shade * 255f);
                cols[y * size + x] = new Color32((byte)(b * (0.82f + 0.18f * shade)), b, (byte)(b + (255 - b) * 0.28f), 255);
            }
        }
        return cols;
    }

    // Bake warped ridges at five scales once. Positive wrap keeps the warp seamless.
    public static float CloudSeaShade(float u, float v)
    {
        u = Mathf.Repeat(u, 1f);
        v = Mathf.Repeat(v, 1f);
        float broad = PeriodicNoise2D(u, v, 4, 17);
        float x = Mathf.Repeat(u + broad * 0.072f, 1f);
        float y = Mathf.Repeat(v + PeriodicNoise2D(u, v, 6, 73) * 0.068f, 1f);
        float sum = 0f, weight = 0.5f;
        for (int i = 0; i < 5; i++)
        {
            float n = PeriodicNoise2D(x, y, 8 << i, 53 + i * 89);
            float ridge = 1f - Mathf.Abs(2f * n - 1f);
            sum += weight * Mathf.Sqrt(ridge);
            weight *= 0.54f;
        }
        return Mathf.Clamp(0.22f + broad * 0.34f + sum * 0.54f, 0.5f, 1f);
    }

    static float PeriodicNoise2D(float u, float v, int period, int seed)
    {
        float x = u * period;
        float y = v * period;
        int x0 = Mathf.FloorToInt(x) % period;
        int y0 = Mathf.FloorToInt(y) % period;
        int x1 = (x0 + 1) % period;
        int y1 = (y0 + 1) % period;
        float fx = x - Mathf.Floor(x);
        float fy = y - Mathf.Floor(y);
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);

        float c00 = Hash01(seed ^ (x0 * 73856093), y0 * 19349663);
        float c10 = Hash01(seed ^ (x1 * 73856093), y0 * 19349663);
        float c01 = Hash01(seed ^ (x0 * 73856093), y1 * 19349663);
        float c11 = Hash01(seed ^ (x1 * 73856093), y1 * 19349663);

        float a = c00 + (c10 - c00) * fx;
        float b = c01 + (c11 - c01) * fx;
        return a + (b - a) * fy;
    }

    // Bake a clustered height field. Neighbouring lobes occlude one another along
    // a slanted light ray. No per-pixel lighting loop runs during flight.
    static Color32[] BuildPuffPixels(int size)
    {
        var heights = new float[size * size];
        var pixels = new Color32[heights.Length];
        var lobes = new Vector3[36];
        lobes[0] = new Vector3(0f, 0f, 0.44f);
        for (int i = 1; i < lobes.Length; i++)
        {
            float angle = 2.4f * i;
            float radial = Mathf.Lerp(0.18f, 0.79f, Hash01(i, 89));
            float radius = Mathf.Min(0.34f, (1f - radial) * Mathf.Lerp(0.58f, 0.92f, Hash01(i, 7)));
            lobes[i] = new Vector3(radial * Mathf.Cos(angle), radial * Mathf.Sin(angle), radius);
        }
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = 2f * x / (size - 1) - 1f, v = 2f * y / (size - 1) - 1f;
                float n = StormNoise.Fbm3D(new Vector3(u * 6f, v * 6f, 2.5f));
                float fine = StormNoise.Fbm3D(new Vector3(u * 24f, v * 24f, 6.3f));
                float warp = StormNoise.Fbm3D(new Vector3(u * 3f, v * 3f, 23.8f));
                float height = 0f;
                foreach (Vector3 lobe in lobes)
                {
                    float dx = u + 0.19f * n - lobe.x, dy = v + 0.18f * warp - lobe.y;
                    float d = lobe.z * lobe.z - dx * dx - dy * dy;
                    float lobeHeight = d > 0f ? 0.08f + Mathf.Sqrt(d) * (1.42f - lobe.z) : Mathf.Max(0f, 0.08f + d);
                    height = Mathf.Max(height, lobeHeight);
                }
                float envelope = Mathf.Clamp01((1f - Mathf.Sqrt(u * u + v * v)) * 2.6f);
                float mask = Mathf.SmoothStep(0f, 1f, envelope);
                float haze = 0.39f * Mathf.Clamp01(1f - Mathf.Sqrt(u * u + v * v));
                heights[y * size + x] = mask * (0.60f * height + haze + n * 0.20f + fine * 0.072f);
            }
        }

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;
                float h = heights[i], shadow = 0f;
                for (int d = 2; d <= 64 && y + d < size && x >= d / 2; d *= 2)
                {
                    float blocker = heights[i + d * size - d / 2];
                    shadow = Mathf.Max(shadow, blocker - h - d * 0.0038f);
                }
                float a = Mathf.SmoothStep(0f, 1f, h * 2.1f);
                float shade = Mathf.Clamp01(0.78f + h * 0.38f - Mathf.Min(shadow * 1.38f, 0.28f));
                float cool = 1f - shade;
                pixels[i] = new Color(shade * (1f - cool * 0.22f), shade, shade + cool * 0.23f, a);
            }
        }
        return pixels;
    }

    static Texture2D BuildRainStreakTexture(int w, int h)
    {
        // Stretched particle billboards use U along velocity.
        var tex = new Texture2D(h, w, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        var cols = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            // Sharp droplet head near bottom (y=0..0.25), sleek crisp tail tapering toward top
            float fy = (float)y / (h - 1);
            float vy = fy < 0.16f
                ? Mathf.Pow(fy / 0.16f, 0.55f)
                : Mathf.Pow(Mathf.Clamp01(1f - (fy - 0.16f) / 0.84f), 0.75f);
            for (int x = 0; x < w; x++)
            {
                float nx = (x / (float)(w - 1)) * 2f - 1f;
                // Narrow crisp needle profile (zero blurry wide halo)
                float vx = Mathf.Clamp01(1f - Mathf.Abs(nx) * 4.2f);
                vx = Mathf.Pow(vx, 1.35f);
                float a = Mathf.Clamp01(vx * vy);
                byte ab = (byte)Mathf.RoundToInt(a * 255f);
                cols[x * h + y] = new Color32(246, 250, 255, ab);
            }
        }
        tex.SetPixels32(cols);
        tex.Apply(false, true);
        return tex;
    }

    static float Hash01(int seed, int salt)
    {
        int n = seed ^ (salt * 1103515245 + 12345);
        n = (n ^ (n >> 13)) * 1274126177;
        n ^= (n >> 16);
        return (n & 0x7fffffff) / 2147483647f;
    }
}
