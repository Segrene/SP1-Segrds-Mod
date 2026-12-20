// Camera-local GPU weather for the built-in renderer. No global image-effect component.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

public sealed class WeatherRenderer : IDisposable
{
    const CameraEvent CloudsEvent = CameraEvent.BeforeForwardAlpha;
    const CameraEvent GlassEvent = CameraEvent.BeforeImageEffects;
    static readonly int VolumeRT = Shader.PropertyToID("_WWCloudBuffer");
    static readonly int SceneRT = Shader.PropertyToID("_WWScene");
    static readonly int PropEyeRayX = Shader.PropertyToID("_EyeRayX");
    static readonly int PropEyeRayY = Shader.PropertyToID("_EyeRayY");
    static readonly int PropEyeRayZ = Shader.PropertyToID("_EyeRayZ");
    static readonly int PropEyePosOffset = Shader.PropertyToID("_EyePosOffset");
    static readonly int PropCloudTexelSize = Shader.PropertyToID("_WWCloudTexelSize");
    readonly Vector4[] centres = new Vector4[StormCellField.MaxCells], shapes = new Vector4[StormCellField.MaxCells];
    readonly Vector4[] flashes = new Vector4[StormCellField.MaxCells];
    readonly Vector4[] eyeRayX = new Vector4[2], eyeRayY = new Vector4[2], eyeRayZ = new Vector4[2], eyePosOffset = new Vector4[2];
    readonly float[] distances = new float[StormCellField.MaxCells];
    readonly Plane[] planes = new Plane[6], planesRight = new Plane[6];
    Vector3 syncedPosition, syncedOrigin;
    Quaternion syncedRotation;
    WutheringWindsConfig syncedConfig;
    StormCellField syncedField;
    Light syncedSun;
    float syncedFlash;
    readonly CanopyDrops drops = new CanopyDrops();
    Material material;
    Camera camera;
    CommandBuffer volume, glass;
    int width, height, quality;
    bool stereo;
    bool addedDepth;
    bool failed;

    public bool CloudsActive { get { return volume != null; } }
    public bool GlassActive { get { return glass != null; } }
    public bool StereoActive { get { return volume != null && stereo; } }
    public bool Supported { get { return material != null && !failed; } }

    public void Initialize(Material source)
    {
        if (source == null || source.shader == null || !source.shader.isSupported ||
            source.passCount != 3 || source.GetTexture("_Noise") == null || !SystemInfo.supports3DTextures ||
            SystemInfo.graphicsShaderLevel < 35 || GraphicsSettings.currentRenderPipeline != null) return;
        material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
    }

    void RemoveClouds()
    {
        if (volume == null) return;
        if (camera != null)
        {
            camera.RemoveCommandBuffer(CloudsEvent, volume);
            if (addedDepth && camera.depthTextureMode == DepthTextureMode.Depth)
                camera.depthTextureMode = DepthTextureMode.None;
        }
        addedDepth = false;
        volume.Release();
        volume = null;
    }

    void RemoveGlass()
    {
        if (glass == null) return;
        if (camera != null) camera.RemoveCommandBuffer(GlassEvent, glass);
        glass.Release();
        glass = null;
        drops.Clear();
    }

    public void Detach()
    {
        RemoveClouds();
        RemoveGlass();
        camera = null;
        syncedConfig = null;
        syncedField = null;
        syncedSun = null;
    }

    public void Dispose()
    {
        Detach();
        drops.Dispose();
        if (material != null) UnityEngine.Object.Destroy(material);
        material = null;
    }

    void AddClouds()
    {
        addedDepth = (camera.depthTextureMode & DepthTextureMode.Depth) == 0;
        camera.depthTextureMode |= DepthTextureMode.Depth;
        volume = new CommandBuffer { name = stereo ? "WW / Cloud volume (SPI)" : "WW / Cloud volume" };
        if (stereo)
        {
            float scale = Mathf.Min(quality == 2 ? 0.45f : 0.35f,
                (quality == 2 ? 640f : 512f) / Mathf.Max(1, Mathf.Max(width, height)));
            int rtW = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            int rtH = Mathf.Max(1, Mathf.RoundToInt(height * scale));
            var desc = new RenderTextureDescriptor(rtW, rtH, RenderTextureFormat.ARGB32, 0)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = 2,
                sRGB = false,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false,
                vrUsage = VRTextureUsage.None
            };
            material.SetVector(PropCloudTexelSize, new Vector4(1f / rtW, 1f / rtH, rtW, rtH));
            volume.GetTemporaryRT(VolumeRT, desc, FilterMode.Bilinear);
            volume.SetRenderTarget(VolumeRT, 0, CubemapFace.Unknown, -1);
            volume.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 2);
            volume.SetGlobalTexture(VolumeRT, new RenderTargetIdentifier(VolumeRT));
            volume.SetRenderTarget(BuiltinRenderTextureType.CameraTarget, 0, CubemapFace.Unknown, -1);
            volume.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 2);
            volume.ReleaseTemporaryRT(VolumeRT);
        }
        else
        {
            float scale = Mathf.Min(quality == 2 ? 0.75f : 0.5f,
                (quality == 2 ? 1280f : 896f) / Mathf.Max(width, height));
            volume.GetTemporaryRT(VolumeRT, Mathf.Max(1, Mathf.RoundToInt(width * scale)),
                Mathf.Max(1, Mathf.RoundToInt(height * scale)), 0, FilterMode.Bilinear,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            volume.Blit(Texture2D.blackTexture, VolumeRT, material, 0);
            volume.Blit(VolumeRT, BuiltinRenderTextureType.CameraTarget, material, 1);
            volume.ReleaseTemporaryRT(VolumeRT);
        }
        camera.AddCommandBuffer(CloudsEvent, volume);
    }

    void AddGlass()
    {
        glass = new CommandBuffer { name = "WW / Canopy refraction" };
        glass.GetTemporaryRT(SceneRT, -1, -1, 0, FilterMode.Bilinear,
            camera.allowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default);
        glass.Blit(BuiltinRenderTextureType.CameraTarget, SceneRT);
        glass.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        glass.DrawMesh(drops.Geometry, Matrix4x4.identity, material, 0, 2);
        glass.ReleaseTemporaryRT(SceneRT);
        camera.AddCommandBuffer(GlassEvent, glass);
    }

    // Computes exact world-space frustum ray basis vectors & IPD eye offset from an asymmetric stereo projection/view pair.
    // For any NDC xy in [-1, 1], rawDir = rayZ + xy.x * rayX + xy.y * rayY has eye-space depth exactly 1.0,
    // so ray distance = LinearEyeDepth * length(rawDir) holds exactly even for off-axis OpenXR frustums.
    public static bool ComputeEyeBasis(
        Matrix4x4 proj, Matrix4x4 view, Vector3 camPos,
        out Vector3 rayX, out Vector3 rayY, out Vector3 rayZ, out Vector3 eyeOffset)
    {
        if (Mathf.Abs(proj.m00) < 1e-5f || Mathf.Abs(proj.m11) < 1e-5f)
        {
            rayX = Vector3.right;
            rayY = Vector3.up;
            rayZ = Vector3.forward;
            eyeOffset = Vector3.zero;
            return false;
        }
        Matrix4x4 invView = view.inverse;
        Vector3 right = invView.MultiplyVector(Vector3.right);
        Vector3 up = invView.MultiplyVector(Vector3.up);
        Vector3 fwd = invView.MultiplyVector(new Vector3(0f, 0f, -1f));
        Vector3 eyeWorldPos = invView.MultiplyPoint(Vector3.zero);
        float invP00 = 1f / proj.m00;
        float invP11 = 1f / proj.m11;
        rayX = right * invP00;
        rayY = up * invP11;
        rayZ = fwd + right * (proj.m02 * invP00) + up * (proj.m12 * invP11);
        eyeOffset = eyeWorldPos - camPos;
        return true;
    }

    // Called after any camera shake and after AceCamera has solved the chase pose.
    public void SetView(Camera cam)
    {
        if (volume == null || cam != camera) return;
        Transform t = camera.transform;
        float slope = Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
        Vector3 monoX = t.right * (slope * camera.aspect);
        Vector3 monoY = t.up * slope;
        Vector3 monoZ = t.forward;
        if (stereo)
        {
            Vector3 lx, ly, lz, lo, rx, ry, rz, ro;
            if (!ComputeEyeBasis(camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left),
                    camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left), t.position, out lx, out ly, out lz, out lo))
            {
                lx = monoX; ly = monoY; lz = monoZ; lo = Vector3.zero;
            }
            if (!ComputeEyeBasis(camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right),
                    camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right), t.position, out rx, out ry, out rz, out ro))
            {
                rx = monoX; ry = monoY; rz = monoZ; ro = Vector3.zero;
            }
            eyeRayX[0] = lx; eyeRayX[1] = rx;
            eyeRayY[0] = ly; eyeRayY[1] = ry;
            eyeRayZ[0] = lz; eyeRayZ[1] = rz;
            eyePosOffset[0] = lo; eyePosOffset[1] = ro;
            material.SetVectorArray(PropEyeRayX, eyeRayX);
            material.SetVectorArray(PropEyeRayY, eyeRayY);
            material.SetVectorArray(PropEyeRayZ, eyeRayZ);
            material.SetVectorArray(PropEyePosOffset, eyePosOffset);
        }
        material.SetVector("_RayX", monoX);
        material.SetVector("_RayY", monoY);
        material.SetVector("_RayZ", monoZ);
        material.SetFloat("_Far", Mathf.Min(160000f, camera.farClipPlane));
        if (syncedField != null && (t.position != syncedPosition || t.rotation != syncedRotation))
        {
            Vector3 eye = t.position + syncedOrigin;
            float shade = StormFieldSolver.ViewExtinction(eye, syncedField, syncedConfig, out _);
            UpdateField(eye, syncedConfig, syncedField, syncedSun, syncedFlash, shade);
        }
    }

    public void Sync(Camera cam, WutheringWindsConfig cfg, StormCellField field, Vector3 origin, Light sun,
        float flash, bool cockpit, float rain, Vector3 airVelocity, float dt, float darkness = 0f)
    {
        if (!Supported || cam == null || !cfg.Enabled || cam.orthographic)
        {
            Detach();
            return;
        }
        bool wantStereo = false;
        if (cam.stereoEnabled)
        {
            if (!SystemInfo.supports2DArrayTextures || XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.SinglePassInstanced)
            {
                // Multi-Pass / SinglePass double-wide / unsupported Tex2DArray falls back cleanly to classic 3D clouds.
                Detach();
                return;
            }
            wantStereo = true;
        }
        try
        {
            if (cam != camera || width != cam.pixelWidth || height != cam.pixelHeight || quality != cfg.CloudQuality || stereo != wantStereo)
            {
                Detach();
                camera = cam;
                width = cam.pixelWidth;
                height = cam.pixelHeight;
                quality = cfg.CloudQuality;
                stereo = wantStereo;
            }
            bool deck = cfg.CloudDeckEnabled && cfg.CloudDeckDensity > 0.5f;
            if (quality > 0 && (cfg.SeaFog > 0f || deck || (cfg.Clouds3DEnabled && field.Cells.Length > 0)))
            {
                if (volume == null) AddClouds();
                syncedOrigin = origin;
                syncedField = field;
                syncedConfig = cfg;
                syncedSun = sun;
                syncedFlash = flash;
                UpdateField(cam.transform.position + origin, cfg, field, sun, flash, darkness);
                SetView(cam);
            }
            else RemoveClouds();

            // Disable screen-space canopy droplet refraction in stereo VR (avoids eye-glued double vision; 3D rain streaks remain active).
            if (!stereo && cockpit && cfg.RainEnabled && cfg.CanopyRain && cfg.RefractDrops && rain > 0.008f)
            {
                Transform t = camera.transform;
                drops.Step(dt, rain, camera.aspect, t.InverseTransformDirection(airVelocity),
                    t.InverseTransformDirection(Physics.gravity));
                if (glass == null && dt > 0f) AddGlass();
            }
            else RemoveGlass();
        }
        catch (Exception e)
        {
            failed = true;
            Detach();
            Debug.LogWarning("[WutheringWinds] Using legacy visuals: " + e);
        }
    }

    void UpdateField(Vector3 eye, WutheringWindsConfig cfg, StormCellField field, Light sun, float flash, float darkness)
    {
        syncedPosition = camera.transform.position;
        syncedRotation = camera.transform.rotation;
        bool deck = cfg.CloudDeckEnabled && cfg.CloudDeckDensity > 0.5f;
        float veil = StormFieldSolver.CellVeil(eye, field, cfg);
        material.SetFloat("_Veil", veil);
        material.SetVector("_SeaFog", new Vector4(eye.y, cfg.SeaFog * 0.01f, 0f, 0f));
        float lod = cfg.DistantClouds && cfg.Clouds3DEnabled ? Mathf.Clamp01(cfg.CloudCellCount / 20f) : 0f;
        material.SetVector("_Banks", new Vector4(cfg.CloudBaseAltM - eye.y, cfg.CloudTopAltM - eye.y, lod, 0));
        material.SetVector("_BankEye", eye - field.WindTravel * 0.22f);
        int count = 0;
        if (cfg.Clouds3DEnabled)
        {
            bool dualPlanes = false;
            if (stereo)
            {
                Matrix4x4 vpL = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left) * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                Matrix4x4 vpR = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right) * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
                if (Mathf.Abs(vpL.m32) > 1e-5f && Mathf.Abs(vpR.m32) > 1e-5f)
                {
                    GeometryUtility.CalculateFrustumPlanes(vpL, planes);
                    GeometryUtility.CalculateFrustumPlanes(vpR, planesRight);
                    dualPlanes = true;
                }
            }
            if (!dualPlanes) GeometryUtility.CalculateFrustumPlanes(camera, planes);
            foreach (var c in field.Cells)
            {
                Vector3 offset = c.AbsCenter - eye;
                // The GPU ray test extends the ellipsoid by sqrt(1.33).
                Vector3 size = new Vector3(2f * c.Radius, c.TopAlt - c.BaseAlt, 2f * c.Radius);
                var bounds = new Bounds(syncedPosition + offset, size * 1.16f);
                if (dualPlanes)
                {
                    if (!GeometryUtility.TestPlanesAABB(planes, bounds) && !GeometryUtility.TestPlanesAABB(planesRight, bounds)) continue;
                }
                else if (!GeometryUtility.TestPlanesAABB(planes, bounds)) continue;
                float distance = offset.magnitude;
                float fade = field.Visibility(c);
                if (fade <= 0.001f) continue;
                // Front-to-back order allows early termination under dense cover.
                int i = count++;
                while (i > 0 && distances[i - 1] > distance)
                {
                    distances[i] = distances[i - 1];
                    centres[i] = centres[i - 1];
                    shapes[i] = shapes[i - 1];
                    flashes[i] = flashes[i - 1];
                    i--;
                }
                distances[i] = distance;
                centres[i] = new Vector4(offset.x, offset.y, offset.z, 1f / c.Radius);
                flashes[i] = c.FlashOffset;
                shapes[i] = new Vector4(2f / (c.TopAlt - c.BaseAlt), (c.Seed & 65535) / 65536f, fade, c.FlashGlow);
            }
        }
        material.SetInt("_Count", count);
        material.SetInt("_Steps", stereo ? (quality == 2 ? 36 : 24) : (quality == 2 ? 52 : 32));
        material.SetVectorArray("_Cells", centres);
        material.SetVectorArray("_Shape", shapes);
        material.SetVectorArray("_Flashes", flashes);
        material.SetFloat("_Darkness", darkness);
        material.SetVector("_Deck", new Vector4(cfg.CloudDeckBaseAltM - eye.y, cfg.CloudDeckTopAltM - eye.y,
            deck ? cfg.CloudDeckDensity * 0.01f * (1f - veil) : 0f, flash));
        material.SetVector("_Travel", eye - field.DeckTravel);
        material.SetVector("_Sun", sun != null ? -sun.transform.forward : Vector3.up);
        float daylight = sun != null ? Mathf.Clamp01(sun.intensity) : 0.83f;
        Color tint = sun != null ? Color.Lerp(Color.white, sun.color, 0.5f) : Color.white;
        float storm = cfg.SkyStormOverride ? Mathf.Clamp01(cfg.Intensity * 0.01f) : 0f;
        float below = deck ? Mathf.InverseLerp(cfg.CloudDeckTopAltM, cfg.CloudDeckBaseAltM, eye.y) : 1f;
        Color lit = tint * Mathf.Lerp(0.20f, 0.985f, daylight) * (1f - 0.32f * storm * below);
        Color dark = new Color(0.37f, 0.46f, 0.59f) * Mathf.Lerp(0.19f, 1f, daylight) * (1f - 0.53f * storm * below);
        // Only attenuate incident light. In-cloud lightning remains emissive.
        lit *= 1f - 0.77f * darkness;
        dark *= 1f - 0.62f * darkness;
        material.SetVector("_Light", QualitySettings.activeColorSpace == ColorSpace.Linear ? lit.linear : lit);
        material.SetVector("_Shade", QualitySettings.activeColorSpace == ColorSpace.Linear ? dark.linear : dark);
    }
}

// All positions and sizes are in screen heights. A single mesh draws only the
// wet pixels and the glass pass samples a private, unmodified copy of the world.
internal sealed class CanopyDrops : IDisposable
{
    const int Capacity = 480;
    struct Bead
    {
        public Vector2 Position, Velocity;
        public float Radius, Age, Life, Mobility;
    }
    readonly Bead[] beads = new Bead[Capacity];
    readonly List<Vector3> vertices = new List<Vector3>(Capacity * 4);
    readonly List<Vector4> shape = new List<Vector4>(Capacity * 4);
    readonly List<Vector4> axes = new List<Vector4>(Capacity * 4);
    readonly List<int> indices = new List<int>(Capacity * 6);
    readonly System.Random random = new System.Random(78237);
    float spawn;
    int count;
    Mesh mesh;

    public Mesh Geometry { get { return mesh; } }
    public void Clear() { count = 0; spawn = 0f; }

    public void Dispose()
    {
        if (mesh != null) UnityEngine.Object.Destroy(mesh);
        mesh = null;
        Clear();
    }

    float Next() { return (float)random.NextDouble(); }

    public void Step(float dt, float rain, float aspect, Vector3 air, Vector3 gravity)
    {
        if (mesh == null)
        {
            mesh = new Mesh { name = "WW_Glass", hideFlags = HideFlags.HideAndDontSave };
            mesh.MarkDynamic();
        }
        if (dt <= 0f) return;
        dt = Mathf.Min(dt, 0.10f);
        float speed = Mathf.Clamp01(air.magnitude / 230f);
        float wet = Mathf.Clamp(rain, 0f, 2f);
        spawn += dt * (100f + 230f * speed) * aspect * wet;
        while (spawn >= 1f && count < Capacity)
        {
            spawn--;
            float s = Next();
            var p = new Vector2((Next() - 0.5f) * aspect, Next() - 0.5f);
            if (p.sqrMagnitude < 0.0324f && Next() < 0.65f) continue;
            beads[count++] = new Bead
            {
                Position = p, Radius = 0.0016f + s * s * 0.0082f,
                Life = Mathf.Lerp(1.4f, 0.48f, speed) * (0.64f + Next()),
                Mobility = 0.18f + s * 0.86f
            };
        }
        spawn = Mathf.Min(spawn, 1f);
        vertices.Clear();
        shape.Clear();
        axes.Clear();
        indices.Clear();
        Vector2 slide = new Vector2(gravity.x, gravity.y) * 0.024f - new Vector2(air.x,air.y) * 0.0024f;
        for (int i = count - 1; i >= 0; i--)
        {
            Bead b = beads[i];
            b.Age += dt;
            Vector2 flow = slide + (b.Position + Vector2.up * 0.08f) * (speed * 3.6f);
            b.Velocity = Vector2.Lerp(b.Velocity, flow * b.Mobility, 1f - Mathf.Exp(-dt * 8f));
            b.Position += dt * b.Velocity;
            if (b.Age >= b.Life || Mathf.Abs(b.Position.x) > aspect * 0.5f + 0.07f || Mathf.Abs(b.Position.y) > 0.57f)
            {
                beads[i] = beads[--count];
                continue;
            }
            beads[i] = b;
            float opacity = Mathf.Clamp01(b.Age * 19f) * Mathf.Clamp01((b.Life - b.Age) * 6f) * Mathf.Clamp01(wet * 4f);
            float velocity = b.Velocity.magnitude;
            Vector2 axis = velocity < 0.0001f ? Vector2.down : b.Velocity / velocity;
            Vector2 side = new Vector2(axis.y, -axis.x);
            float tail = 1.3f + Mathf.Min(18f, velocity * 0.063f / b.Radius);
            Vector4 data = new Vector4(axis.x, axis.y, 1f / tail, opacity * 0.90f);
            int start = vertices.Count;
            for (int j = 0; j < 4; j++)
            {
                float x = (j & 1) == 0 ? -1.16f : 1.16f;
                float y = j < 2 ? -tail - 0.3f : 1.4f;
                Vector2 p = b.Position + (x * side + y * axis) * b.Radius;
                vertices.Add(new Vector3(2f * p.x / aspect, 2f * p.y, 0f));
                shape.Add(new Vector4(x, y, side.x, side.y));
                axes.Add(data);
            }
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            indices.Add(start + 2); indices.Add(start + 1); indices.Add(start + 3);
        }
        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, shape);
        mesh.SetUVs(1, axes);
        mesh.SetTriangles(indices, 0, false);
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 4f);
    }
}
