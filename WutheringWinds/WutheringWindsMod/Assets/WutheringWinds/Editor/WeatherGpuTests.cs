using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class WeatherGpuTests
{
    const int Width = 1152, Height = 648;

    static Color32[] Capture(Camera camera, string name)
    {
        camera.Render();
        var save = RenderTexture.active;
        RenderTexture.active = camera.targetTexture;
        var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0,0,Width,Height), 0, 0);
        tex.Apply();
        RenderTexture.active = save;
        Directory.CreateDirectory("Build");
        File.WriteAllBytes("Build/" + name + ".png", tex.EncodeToPNG());
        Color32[] pixels = tex.GetPixels32();
        UnityEngine.Object.DestroyImmediate(tex);
        return pixels;
    }

    static int Changed(Color32[] a, Color32[] b)
    {
        int changed = 0;
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b) > 12) changed++;
        return changed;
    }

    static void Check(bool test, string message)
    {
        if (!test) throw new Exception("GPU probe failed: " + message);
        Debug.Log("[WW GPU] PASS " + message);
    }

    static Color32[] CaptureClear(Camera cam, WeatherRenderer gpu)
    {
        gpu.Detach();
        return Capture(cam, "TowerSky");
    }

    static float Brightness(Color32[] pixels)
    {
        double sum = 0;
        foreach (var p in pixels) sum += p.r * 0.2126 + p.g * 0.7152 + p.b * 0.0722;
        return (float)(sum / pixels.Length);
    }

    static void ProbeMist(Camera cam, WeatherRenderer gpu, Light light)
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.ApplyPreset(WutheringWindsConfig.PresetSeaFog);
        cfg.Clouds3DEnabled = false;
        cfg.CloudQuality = 1;
        var field = new StormCellField();
        void Step() => gpu.Sync(cam, cfg, field, Vector3.zero, light, 0, false, 0, Vector3.zero, 0.016f);
        gpu.Detach();
        cam.transform.SetPositionAndRotation(Vector3.up * 20, Quaternion.identity);
        var sky = Capture(cam, "MistClear");
        Step();
        Check(Changed(sky, Capture(cam, "SeaFog")) > 50000, "mist visible without cloud cells");
        cam.transform.SetPositionAndRotation(Vector3.up * 1200, Quaternion.Euler(-65, 0, 0));
        Step();
        var above = Capture(cam, "MistClimb");
        cfg.SeaFog = 0;
        Step();
        Check(!gpu.CloudsActive && Changed(above, Capture(cam, "MistOff")) < 100, "mist clears above layer");
    }

    static void ProbeRain(Camera cam, WutheringWindsConfig cfg)
    {
        var visuals = new StormVisuals();
        visuals.Initialize(null);
        var rain = (ParticleSystem)typeof(StormVisuals).GetField("rainPs",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(visuals);
        var particles = new ParticleSystem.Particle[2400];
        cfg.ApplyPreset(WutheringWindsConfig.PresetTempest);
        cam.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        var sky = Capture(cam, "RainClear");
        void Step(float wet) => visuals.UpdateRain(cam, Vector3.zero, Vector3.zero, 0, wet, cfg, 1f/60f);
        Step(1);
        cam.transform.position = new Vector3(3500,1200,0);
        Step(1);
        int count = rain.GetParticles(particles);
        int near = 0, far = 0;
        for (int k = 0; k < count; k++)
        {
            var p = particles[k].position - cam.transform.position;
            if (p.magnitude < 56f) near++;
            if (p.z > cam.nearClipPlane) far++;
        }
        Check(near > 500 && far > 100, "rain spans both clipping ranges after camera cut");
        Check(Changed(sky, Capture(cam, "FlyByRain")) > 100, "far camera renders rain");
        cam.nearClipPlane = 0.2f;
        Step(1);
        Check(Changed(sky, Capture(cam, "NearRain")) > 100, "close camera renders rain");
        Step(0);
        Check(rain.particleCount == 0, "dry camera clears both rain volumes");
    }

    static void ProbeTower(Camera cam, WeatherRenderer gpu, WutheringWindsConfig cfg, StormCellField field, Light sun)
    {
        cfg.ApplyPreset(WutheringWindsConfig.PresetTempest);
        cfg.CloudDeckEnabled = false;
        cfg.CloudQuality = 2;
        field.Reset();
        field.SyncAndStep(Vector3.zero, Vector3.forward * 150f, Vector3.zero, 0, cfg);
        Check(field.Cells.Length == 40 && field.TowerIndex == 22, "live Tempest population");
        Vector3 axis = field.TowerCenter;
        axis.y = 0;
        int occupied = 0;
        for (int y = 0; y <= 12000; y += 250)
        {
            StormFieldSolver.ViewExtinction(axis + Vector3.up * y, field, cfg, out float immersion);
            if (immersion > 0.1f) occupied++;
        }
        Debug.Log("[WW GPU] Tower axial coverage: " + occupied + "/49");
        Check(occupied == 49, "continuous centerline coverage to 12 km");
        cam.fieldOfView = 69;
        cam.transform.SetPositionAndRotation(axis + new Vector3(0,6000,13600), Quaternion.Euler(0,180,0));
        void Render(float shade)
        {
            gpu.Sync(cam, cfg, field, Vector3.zero, sun, 0f, false, 0f, Vector3.zero, 1f / 60f, shade);
        }
        Render(0f);
        var tower = Capture(cam, "Tower");
        Check(Changed(tower, CaptureClear(cam, gpu)) > 50000, "distant fly-by still sees the cluster");
        cam.fieldOfView = 65;
        cam.transform.SetPositionAndRotation(axis + Vector3.up * 6200, Quaternion.identity);
        float dark = StormFieldSolver.ViewExtinction(cam.transform.position, field, cfg, out _);
        Render(0f);
        float reference = Brightness(Capture(cam, "TowerBright"));
        Render(dark);
        float core = Brightness(Capture(cam, "TowerDark"));
        field.TriggerCellFlash(field.TowerIndex, 1f, cam.transform.position + new Vector3(430, 200, 920));
        Render(dark);
        var discharge = Capture(cam, "TowerFlash");
        float flash = Brightness(discharge);
        long gradient = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width / 2; x++)
                gradient += discharge[y * Width + x + Width/2].g - discharge[y * Width + x].g;
        Check(gradient > Width * Height * 5L, "flash is strongest on the bolt side");
        Debug.Log("[WW GPU] Tower RGB luma: reference=" + reference + " core=" + core + " flash=" + flash);
        Check(core < reference * 0.65f && flash > core * 1.5f, "dark interior and emissive lightning");
    }

    static void ProbeStormSky(Camera cam, WeatherRenderer gpu, Light sun)
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.ApplyPreset(WutheringWindsConfig.PresetTempest);
        cfg.CloudQuality = 2;
        var field = new StormCellField();
        field.SyncAndStep(Vector3.zero, Vector3.forward * 160f, Vector3.zero, 0f, cfg);
        Vector3 origin = Vector3.zero;
        void Render()
        {
            float dark = StormFieldSolver.ViewExtinction(cam.transform.position + origin, field, cfg, out _);
            gpu.Sync(cam, cfg, field, origin, sun, 0f, false, 0f, Vector3.zero, 1f/60f, dark);
        }
        cam.transform.SetPositionAndRotation(new Vector3(0, 3750, -75000), Quaternion.identity);
        cfg.CloudDeckEnabled = false;
        cfg.DistantClouds = false;
        Render();
        var empty = Capture(cam, "NoBanks");
        cfg.DistantClouds = true;
        Render();
        var lod = Capture(cam, "Banks");
        int coverage = Changed(empty, lod);
        Debug.Log("[WW GPU] Far LOD changed pixels = " + coverage);
        Check(coverage > 45000 && coverage < Width * Height * 0.83f, "isolated distant cloud band");
        origin = new Vector3(5000,200,3000);
        cam.transform.position -= origin;
        Render();
        Check(Changed(lod, Capture(cam, "BanksShift")) < 100, "distant field survives origin shift");
        cam.farClipPlane = 6400f;
        Render();
        Check(Changed(empty, Capture(cam, "BanksClipped")) < 100, "short far clip excludes distant clouds");
        cam.farClipPlane = 50000f;
        origin = Vector3.zero;
        cfg.CloudDeckEnabled = true;
        cam.transform.SetPositionAndRotation(new Vector3(0,4900,0), Quaternion.Euler(-4, 33, 0));
        Render();
        Capture(cam, "TempestSky");
        Vector3 eye = field.TowerCenter;
        eye.y = 1348;
        cam.transform.SetPositionAndRotation(eye, Quaternion.Euler(-16,115,22));
        Check(StormFieldSolver.CellVeil(eye, field, cfg) == 1f, "banked view inside the storm core");
        gpu.SetView(cam);
        var cut = Capture(cam, "StormCut");
        Render();
        var inside = Capture(cam, "StormInside");
        Check(Changed(cut, inside) < 100, "camera cut updates the local veil before culling");
        cfg.CloudDeckEnabled = false;
        cfg.DistantClouds = false;
        Color sky = cam.backgroundColor;
        cam.backgroundColor = Color.black;
        Render();
        int leak = Changed(inside, Capture(cam, "StormNoSky"));
        Debug.Log("[WW GPU] Core backdrop changed pixels = " + leak);
        Check(leak < 100, "no deck, far clouds or sky bleeding through the core");
        cam.backgroundColor = sky;
        cfg.ApplyPreset(WutheringWindsConfig.PresetYinshi);
        field.Reset();
        field.SyncAndStep(Vector3.zero, Vector3.forward * 160f, Vector3.zero, 0f, cfg);
        cam.transform.SetPositionAndRotation(new Vector3(0,3900,0), Quaternion.Euler(-4, 28, 0));
        Render();
        var nearOnly = Capture(cam, "YinshiNearOnly");
        cfg.DistantClouds = true;
        Render();
        Check(Changed(nearOnly, Capture(cam, "YinshiSky")) > 5000, "Yinshi fills gaps between near cells and the deck");
    }

    // Reproduce the stock TOD queues (Cloud Layer 2530, Cloud Billboard Near 2540)
    // with opaque test colours. Leave the sky, celestial and rain passes alone.
    static void ProbeLowSky(Camera cam, WeatherRenderer gpu, Light sun)
    {
        object bridge = WutheringWindsTests.WeatherBridge();
        var mask = bridge.GetType().GetMethod("MaskStockClouds");
        void Hide(bool hide) => mask.Invoke(bridge, new object[] { hide });
        var sky = ScriptableObject.CreateInstance<WutheringWindsTests.SkyStub>();
        WutheringWindsTests.EnvironmentStub.Instance = new WutheringWindsTests.EnvironmentStub { SkyScript = sky };
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.ApplyPreset(WutheringWindsConfig.PresetTempest);
        cfg.CloudQuality = 1;
        var field = new StormCellField();
        field.SyncAndStep(Vector3.zero, Vector3.forward * 160f, Vector3.zero, 0f, cfg);
        // Isolate the giant storms and upper deck for a view from under their base.
        for (int i = 0; i < field.TowerIndex; i++) field.Cells[i].Visibility = 0;
        void Step() => gpu.Sync(cam, cfg, field, Vector3.zero, sun, 0f, false, 0, Vector3.zero, 1f / 60f);
        cam.transform.SetPositionAndRotation(Vector3.up * 25f, Quaternion.Euler(-36f, 0, 0));
        gpu.Detach();
        var clear = Capture(cam, "GroundClear");
        cfg.CloudDeckEnabled = cfg.DistantClouds = false;
        Step();
        var tower = Capture(cam, "GroundTower");
        Check(Changed(tower, clear) > 50000, "tower visible from 25 metres");
        cfg.CloudDeckEnabled = cfg.DistantClouds = true;
        Step();
        var expected = Capture(cam, "GroundWeather");
        Check(Changed(tower, expected) > 40000, "upper clouds visible around tower from below");
        Renderer Panel(int queue, float x)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.transform.SetParent(cam.transform, false);
            obj.transform.localPosition = new Vector3(x,0,3000f);
            obj.transform.localScale = new Vector3(3400,4100,1);
            var r = obj.GetComponent<Renderer>();
            r.sharedMaterial = new Material(Shader.Find("Unlit/Color")) { renderQueue = queue, color = Color.magenta };
            return r;
        }
        var layer = sky.Components.CloudRenderer = Panel(2530,-1650f);
        var board = Panel(2540,1650f);
        var hidden = Panel(2540,0);
        hidden.forceRenderingOff = true;
        sky.Components.BillboardRenderers = new[] { board, hidden };
        try
        {
            var blocked = Capture(cam, "GroundBlocked");
            int overwritten = Changed(expected, blocked);
            Check(overwritten > Width * Height * 0.9f, "stock queues reproduce low sky occlusion");
            Hide(true);
            layer.enabled = true;
            board.enabled = true;
            var actual = Capture(cam, "GroundFixed");
            int diff = Changed(expected, actual);
            Debug.Log("[WW GPU] Low sky changed pixels: before=" + overwritten + ", after=" + diff);
            Check(diff < 100, "both late cloud layers masked without moving WW over transparents");
            Hide(false);
            Check(Changed(blocked, Capture(cam, "GroundRestored")) < 100 && hidden.forceRenderingOff, "restore stock renderers and respect other masks");
            cam.transform.position = Vector3.up * 3400f;
            Hide(true);
            Step();
            var high = Capture(cam, "ClimbFixed");
            Hide(false);
            Check(Changed(high, Capture(cam, "ClimbBlocked")) > 400000, "clouds visible during climb");
        }
        finally
        {
            Hide(false);
            foreach (var r in new[] { layer, board, hidden })
            {
                UnityEngine.Object.DestroyImmediate(r.sharedMaterial);
                UnityEngine.Object.DestroyImmediate(r.gameObject);
            }
            WutheringWindsTests.EnvironmentStub.Instance = null;
            UnityEngine.Object.DestroyImmediate(sky);
        }
    }

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var cam = new GameObject("Test").AddComponent<Camera>();
        cam.enabled = false;
        cam.nearClipPlane = 80;
        cam.farClipPlane = 50000;
        cam.fieldOfView = 60;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.27f, 0.53f, 0.78f);
        cam.targetTexture = new RenderTexture(Width,Height,24);
        var light = new GameObject("Sun").AddComponent<Light>();
        light.type = LightType.Directional;
        light.transform.rotation = Quaternion.Euler(42f, 137f, 0f);
        var gpu = new WeatherRenderer();
        var bundle = AssetBundle.LoadFromFile("ModAssetBundles/StandaloneWindows64/wutheringwinds");
        Check(bundle != null, "load built Windows bundle");
        var prefab = bundle.LoadAsset<GameObject>("Assets/_ModAssets_/WutheringWinds.prefab");
        var source = prefab.GetComponent<MeshRenderer>().sharedMaterial;
        Check(source != null && source.GetTexture("_Noise") is Texture3D, "prefab carries texture volume");
        gpu.Initialize(source);
        Check(gpu.Supported, "material and volume supported");
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.ApplyPreset(WutheringWindsConfig.PresetTempest);
        var field = new StormCellField();
        Vector3 origin = Vector3.zero;
        cam.transform.position = Vector3.up * 13300;
        cam.transform.rotation = Quaternion.Euler(19f, 14f, 0f);
        var air = Vector3.forward * 145;
        field.SyncAndStep(cam.transform.position, air, Vector3.zero, 0, cfg);
        void Sync(bool cockpit = false, float wet = 1)
        {
            gpu.Sync(cam, cfg, field, origin, light, 0, cockpit, wet, air, 1f/60f);
        }
        var sky = Capture(cam, "Clear");
        Sync();
        var deck = Capture(cam, "Volume");
        cfg.CloudQuality = 2;
        Sync();
        var high = Capture(cam, "VolumeHigh");
        origin = new Vector3(2000,500,4000);
        cam.transform.position -= origin;
        Sync();
        var shifted = Capture(cam, "VolumeShift");
        cfg.Clouds3DEnabled = false;
        Sync();
        var still = Capture(cam, "StillDeck");
        field.SyncAndStep(cam.transform.position + origin, air, Vector3.right * 25f, 12f, cfg);
        Sync();
        Check(Changed(still, Capture(cam, "Drift")) > 15000, "wind advects the deck without cells");
        origin = Vector3.zero;
        cfg.ApplyPreset(WutheringWindsConfig.PresetShowers);
        field.Reset();
        cam.transform.position = Vector3.up * 850;
        cam.transform.rotation = Quaternion.Euler(-10, 24, 0);
        field.SyncAndStep(cam.transform.position, air, Vector3.zero, 0, cfg);
        Sync();
        var cells = Capture(cam, "CellVolume");
        for (int frame = 0; frame < 90; frame++) Sync(true, 1.8f);
        var canopy = Capture(cam, "Canopy");
        gpu.Sync(cam, cfg, field, origin, light, 0, true, 1.8f, air, 0f);
        Check(Changed(canopy,Capture(cam, "Paused")) == 0, "pause freezes droplet geometry");
        for (int frame = 0; frame < 12; frame++) Sync(true, 1.8f);
        Check(Changed(canopy,Capture(cam, "Moving")) > 1000, "droplets follow flow");
        Sync(false);
        var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
        block.transform.SetParent(cam.transform, false);
        block.transform.localPosition = new Vector3(0,-53,154);
        block.transform.localScale = new Vector3(180,54,10);
        block.GetComponent<Renderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(0.75f,0.18f,0.05f) };
        cfg.CloudQuality = 0;
        Sync();
        var solid = Capture(cam, "DepthBase");
        cfg.CloudQuality = 1;
        Sync();
        var depth = Capture(cam, "Depth");
        for (int frame = 0; frame < 90; frame++) Sync(true);
        var rain = Capture(cam, "RainGlass");
        Sync(true,0);
        var dry = Capture(cam, "DryGlass");
        Check(!gpu.GlassActive, "dry canopy releases pass");
        gpu.Sync(cam, cfg, field, origin, light, 0, true, 1.8f, air, 0f);
        Check(!gpu.GlassActive, "paused re-entry does not restore stale droplets");
        Sync(true);
        Sync(false);
        Check(!gpu.GlassActive && gpu.CloudsActive, "external view removes glass only");
        gpu.Detach();
        Check(cam.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length == 0
            && cam.GetCommandBuffers(CameraEvent.BeforeImageEffects).Length == 0, "command buffers detached");
        int leaks = 0;
        for (int y = 30; y < 185; y++)
            for (int x = Width/2-220; x < Width/2+220; x++)
            {
                int j = y * Width + x;
                if (Math.Abs(solid[j].b - depth[j].b) > 5) leaks++;
            }
        Debug.Log("[WW GPU] deck/sky=" + Changed(deck,sky) + " high/shift=" + Changed(high,shifted)
            + " cells/sky=" + Changed(cells,sky) + " glass=" + Changed(rain,depth)
            + " leaks=" + leaks + " dry=" + Changed(dry,depth));
        Check(Changed(deck,sky) > 150000 && Changed(high,sky) > 150000, "deck draws at both quality levels");
        Check(Changed(high,shifted) < 100, "origin invariant");
        Check(Changed(cells,sky) > 10000, "3D cells without deck");
        Check(leaks < 50, "foreground occlusion");
        Check(Changed(rain,depth) > 300 && Changed(rain,depth) < 150000, "local glass distortion");
        Check(Changed(dry,depth) < 100, "dry recovery");
        Check(!ShaderUtil.ShaderHasError(source.shader), "no shader errors");
        block.SetActive(false);
        ProbeTower(cam, gpu, cfg, field, light);
        ProbeStormSky(cam, gpu, light);
        ProbeLowSky(cam, gpu, light);
        ProbeMist(cam, gpu, light);
        gpu.Detach();
        ProbeStereoInstanced(cam, source, light);
        ProbeRain(cam, cfg);
        cam.targetTexture.Release();
        bundle.Unload(false);
    }

    static Color32[] ReadSlice(RenderTexture arr, int slice, string saveName)
    {
        int w = arr.width, h = arr.height;
        var flat = RenderTexture.GetTemporary(w, h, 0, arr.format, RenderTextureReadWrite.sRGB);
        Graphics.CopyTexture(arr, slice, 0, flat, 0, 0);
        var prev = RenderTexture.active;
        RenderTexture.active = flat;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(flat);
        Directory.CreateDirectory("Build");
        File.WriteAllBytes("Build/" + saveName + ".png", tex.EncodeToPNG());
        Color32[] pixels = tex.GetPixels32();
        UnityEngine.Object.DestroyImmediate(tex);
        return pixels;
    }

    static void ProbeStereoInstanced(Camera cam, Material sourceMat, Light sun)
    {
        Check(SystemInfo.supports2DArrayTextures, "GPU supports Texture2DArray for SPI stereo");
        const int sw = 512, sh = 288;
        var origTarget = cam.targetTexture;
        var flatRt = new RenderTexture(sw, sh, 24, RenderTextureFormat.ARGB32);
        var colorArr = new RenderTexture(new RenderTextureDescriptor(sw, sh, RenderTextureFormat.ARGB32, 0)
        {
            dimension = TextureDimension.Tex2DArray, volumeDepth = 2, sRGB = true, msaaSamples = 1
        });
        colorArr.Create();
        var volArr = new RenderTexture(new RenderTextureDescriptor(sw, sh, RenderTextureFormat.ARGB32, 0)
        {
            dimension = TextureDimension.Tex2DArray, volumeDepth = 2, sRGB = false, msaaSamples = 1
        });
        volArr.Create();
        var depthArr = new RenderTexture(new RenderTextureDescriptor(sw, sh, RenderTextureFormat.RFloat, 0)
        {
            dimension = TextureDimension.Tex2DArray, volumeDepth = 2, sRGB = false, msaaSamples = 1
        });
        depthArr.Create();

        var stereoGpu = new WeatherRenderer();
        stereoGpu.Initialize(sourceMat);
        var matField = typeof(WeatherRenderer).GetField("material", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Material stereoMat = (Material)matField.GetValue(stereoGpu);

        try
        {
            // 1. Render flat 512x288 reference of Tempest deck + cells with standard WeatherRenderer
            cam.targetTexture = flatRt;
            cam.nearClipPlane = 10f;
            cam.farClipPlane = 50000f;
            cam.fieldOfView = 62f;
            cam.aspect = (float)sw / sh;
            cam.backgroundColor = new Color(0.27f, 0.53f, 0.78f);
            cam.transform.SetPositionAndRotation(new Vector3(0f, 4200f, 0f), Quaternion.Euler(-8f, 20f, 0f));

            var cfg = WutheringWindsConfig.CreateDefault();
            cfg.ApplyPreset(WutheringWindsConfig.PresetTempest);
            cfg.CloudQuality = 1;
            var field = new StormCellField();
            field.SyncAndStep(cam.transform.position, Vector3.forward * 160f, Vector3.zero, 0f, cfg);

            // Capture clear sky reference
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = flatRt;
            var tmpTex = new Texture2D(sw, sh, TextureFormat.RGB24, false);
            tmpTex.ReadPixels(new Rect(0, 0, sw, sh), 0, 0);
            tmpTex.Apply();
            Color32[] clearSky = tmpTex.GetPixels32();

            stereoGpu.Sync(cam, cfg, field, Vector3.zero, sun, 0f, false, 0f, Vector3.zero, 1f / 60f);
            cam.Render();
            RenderTexture.active = flatRt;
            tmpTex.ReadPixels(new Rect(0, 0, sw, sh), 0, 0);
            tmpTex.Apply();
            Color32[] flatRef = tmpTex.GetPixels32();
            File.WriteAllBytes("Build/StereoFlatRef.png", tmpTex.EncodeToPNG());
            RenderTexture.active = prevActive;
            UnityEngine.Object.DestroyImmediate(tmpTex);

            Check(Changed(clearSky, flatRef) > 25000, "SPI flat baseline draws visible storm clouds");

            // 2. Now run the SPI 2-instance DrawProcedural path with STEREO_INSTANCING_ON enabled
            Vector3 lx, ly, lz, lo, rx, ry, rz, ro;
            Check(WeatherRenderer.ComputeEyeBasis(cam.projectionMatrix, cam.worldToCameraMatrix, cam.transform.position, out lx, out ly, out lz, out lo),
                "compute Left eye basis matching flat camera");
            // Right eye looks 55 deg right and 20 deg down with asymmetric projection so clouds differ clearly
            Quaternion rightRot = Quaternion.Euler(14f, 75f, 0f);
            Matrix4x4 rightWorld = Matrix4x4.TRS(cam.transform.position + cam.transform.right * 0.064f, rightRot, Vector3.one);
            Matrix4x4 rightView = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * rightWorld.inverse;
            Check(WeatherRenderer.ComputeEyeBasis(cam.projectionMatrix, rightView, cam.transform.position, out rx, out ry, out rz, out ro),
                "compute Right eye basis with distinct stereo pose");

            stereoMat.SetVectorArray("_EyeRayX", new Vector4[] { lx, rx });
            stereoMat.SetVectorArray("_EyeRayY", new Vector4[] { ly, ry });
            stereoMat.SetVectorArray("_EyeRayZ", new Vector4[] { lz, rz });
            stereoMat.SetVectorArray("_EyePosOffset", new Vector4[] { lo, ro });
            stereoMat.SetVector("_WWCloudTexelSize", new Vector4(1f / sw, 1f / sh, sw, sh));
            stereoMat.EnableKeyword("STEREO_INSTANCING_ON");
            Shader.EnableKeyword("STEREO_INSTANCING_ON");

            float farRaw = SystemInfo.usesReversedZBuffer ? 0f : 1f;
            float n = cam.nearClipPlane, f = cam.farClipPlane;
            Vector4 zBufParams = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + f / n, 1f, (-1f + f / n) / f, 1f / f)
                : new Vector4(1f - f / n, f / n, (1f - f / n) / f, (f / n) / f);

            var cb = new CommandBuffer { name = "WW / SPI GPU Probe" };
            for (int slice = 0; slice < 2; slice++)
            {
                cb.SetRenderTarget(colorArr, 0, CubemapFace.Unknown, slice);
                cb.ClearRenderTarget(false, true, cam.backgroundColor);
                cb.SetRenderTarget(depthArr, 0, CubemapFace.Unknown, slice);
                cb.ClearRenderTarget(false, true, new Color(farRaw, farRaw, farRaw, 1f));
            }
            cb.SetGlobalTexture("_CameraDepthTexture", depthArr);
            cb.SetGlobalVector("_ZBufferParams", zBufParams);
            cb.SetGlobalVector("_ProjectionParams", new Vector4(-1f, n, f, 1f / f));
            cb.SetRenderTarget(volArr, 0, CubemapFace.Unknown, -1);
            cb.ClearRenderTarget(false, true, Color.clear);
            cb.DrawProcedural(Matrix4x4.identity, stereoMat, 0, MeshTopology.Triangles, 3, 2);
            cb.SetGlobalTexture("_WWCloudBuffer", volArr);
            cb.SetRenderTarget(colorArr, 0, CubemapFace.Unknown, -1);
            cb.DrawProcedural(Matrix4x4.identity, stereoMat, 1, MeshTopology.Triangles, 3, 2);
            Graphics.ExecuteCommandBuffer(cb);
            cb.Release();

            Color32[] leftEye = ReadSlice(colorArr, 0, "StereoLeft");
            Color32[] rightEye = ReadSlice(colorArr, 1, "StereoRight");

            int leftVsClear = Changed(clearSky, leftEye);
            int rightVsClear = Changed(clearSky, rightEye);
            int leftVsFlat = Changed(flatRef, leftEye);
            int leftVsRight = Changed(leftEye, rightEye);
            Debug.LogFormat("[WW GPU] SPI probe: left/clear={0}, right/clear={1}, left/flatDiff={2}, left/rightDiff={3}",
                leftVsClear, rightVsClear, leftVsFlat, leftVsRight);
            Check(leftVsClear > 25000, "SPI slice 0 (Left eye) renders volumetric clouds");
            Check(rightVsClear > 25000, "SPI slice 1 (Right eye) renders volumetric clouds");
            Check(leftVsFlat < sw * sh * 0.08f, "SPI slice 0 matches flat Blit orientation & clouds (diff=" + leftVsFlat + ")");
            Check(leftVsRight > 15000, "SPI slice 0 and slice 1 render distinct stereo eye views");

            // 3. Per-eye depth occlusion test: place a near opaque depth blocker in the TOP-RIGHT quadrant of Slice 0 ONLY
            var blockDepth = new Texture2D(sw, sh, TextureFormat.RFloat, false);
            var depthData = new float[sw * sh];
            float nearRaw = SystemInfo.usesReversedZBuffer ? 0.5f : 0.02f;
            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    bool topRight = (x >= sw / 2) && (y >= sh / 2);
                    depthData[y * sw + x] = topRight ? nearRaw : farRaw;
                }
            }
            blockDepth.SetPixelData(depthData, 0);
            blockDepth.Apply(false, false);
            Graphics.CopyTexture(blockDepth, 0, 0, depthArr, 0, 0);
            UnityEngine.Object.DestroyImmediate(blockDepth);

            var cb2 = new CommandBuffer { name = "WW / SPI Depth Probe" };
            for (int slice = 0; slice < 2; slice++)
            {
                cb2.SetRenderTarget(colorArr, 0, CubemapFace.Unknown, slice);
                cb2.ClearRenderTarget(false, true, cam.backgroundColor);
            }
            cb2.SetGlobalTexture("_CameraDepthTexture", depthArr);
            cb2.SetGlobalVector("_ZBufferParams", zBufParams);
            cb2.SetGlobalVector("_ProjectionParams", new Vector4(-1f, n, f, 1f / f));
            cb2.SetRenderTarget(volArr, 0, CubemapFace.Unknown, -1);
            cb2.ClearRenderTarget(false, true, Color.clear);
            cb2.DrawProcedural(Matrix4x4.identity, stereoMat, 0, MeshTopology.Triangles, 3, 2);
            cb2.SetGlobalTexture("_WWCloudBuffer", volArr);
            cb2.SetRenderTarget(colorArr, 0, CubemapFace.Unknown, -1);
            cb2.DrawProcedural(Matrix4x4.identity, stereoMat, 1, MeshTopology.Triangles, 3, 2);
            Graphics.ExecuteCommandBuffer(cb2);
            cb2.Release();

            Color32[] leftOccluded = ReadSlice(colorArr, 0, "StereoLeftDepth");
            Color32[] rightUnoccluded = ReadSlice(colorArr, 1, "StereoRightDepth");

            // Check top-right quadrant of Left eye is cleared back to sky color, while bottom-left stays clouded and Right eye is untouched!
            int topRightSkyMatch = 0, topRightTotal = 0;
            for (int y = sh / 2 + 8; y < sh - 8; y++)
            {
                for (int x = sw / 2 + 8; x < sw - 8; x++)
                {
                    int idx = y * sw + x;
                    topRightTotal++;
                    if (Math.Abs(leftOccluded[idx].r - clearSky[idx].r) + Math.Abs(leftOccluded[idx].g - clearSky[idx].g) + Math.Abs(leftOccluded[idx].b - clearSky[idx].b) <= 12)
                        topRightSkyMatch++;
                }
            }
            int rightDelta = Changed(rightEye, rightUnoccluded);
            Debug.LogFormat("[WW GPU] SPI depth occlusion: topRightCleared={0}/{1}, rightEyeUntouchedDiff={2}",
                topRightSkyMatch, topRightTotal, rightDelta);
            Check(topRightSkyMatch > topRightTotal * 0.90f, "SPI depth buffer occludes clouds cleanly in top-right quadrant (correct Y orientation)");
            Check(rightDelta < 50, "SPI Slice 0 depth blocker does not bleed into Slice 1 (true per-eye Tex2DArray depth sampling)");
        }
        finally
        {
            Shader.DisableKeyword("STEREO_INSTANCING_ON");
            if (stereoMat != null) stereoMat.DisableKeyword("STEREO_INSTANCING_ON");
            stereoGpu.Dispose();
            cam.targetTexture = origTarget;
            flatRt.Release();
            colorArr.Release();
            volArr.Release();
            depthArr.Release();
        }
    }
}
