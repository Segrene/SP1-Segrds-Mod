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

    static void ProbeHorizon(Camera cam, WeatherRenderer gpu, Light sun)
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.ApplyPreset(WutheringWindsConfig.PresetClear);
        cfg.Clouds3DEnabled = true;
        cfg.CloudQuality = WutheringWindsConfig.Ultra;
        cfg.CloudDeckEnabled = cfg.StormTower = false;
        cfg.CloudRangeKm = 32;
        cfg.CloudCellCount = 6;
        cfg.CloudRadiusM = 800;
        cfg.CloudShadowStrength = cfg.SunShaftStrength = cfg.SeaFog = 0;
        var field = new StormCellField();
        var predicted = StormCellField.Tile(3,-8,StormCellField.TileSize(cfg.CloudCellCount),cfg);
        Vector3 eye = predicted.AbsCenter - Vector3.forward*22000;
        cam.transform.SetPositionAndRotation(eye,Quaternion.identity);
        field.SyncAndStep(eye,Vector3.forward*470,Vector3.zero,0,cfg);
        // Isolate the precomputed horizon from every simulated cell.
        for (int i=0;i<field.Cells.Length;i++) field.Cells[i].Visibility = 0;
        Color32[] Shot(string name)
        {
            gpu.Sync(cam,cfg,field,Vector3.zero,sun,0,false,0,Vector3.zero,0);
            return Capture(cam,"Horizon"+name);
        }
        cfg.DistantClouds = false;
        var clear = Shot("Off");
        cfg.DistantClouds = true;
        var far = Shot("On");
        Check(Changed(clear,far)>4000,"sparse daytime horizon renders beyond local cells");
        var origin = new Vector3(21000,50,-19000);
        cam.transform.position -= origin;
        gpu.Sync(cam,cfg,field,origin,sun,0,false,0,Vector3.zero,0);
        Check(Changed(far,Capture(cam,"HorizonShift"))<300,"sparse horizon survives origin rebase");
        cam.transform.position = eye;
        cfg.CloudRangeKm = 16;
        Check(Changed(far,Shot("Short"))>200,"cloud range adjusts far population");
        cfg.CloudCellCount = 24;
        cfg.CloudRangeKm = 40;
        cfg.CloudRadiusM = 2200;
        var horizon = new CloudHorizon();
        var material = new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/WutheringWinds/Weather.shader"));
        try
        {
            for(int i=0;i<6;i++)
            {
                var pos = eye + Vector3.right*(i*15000);
                horizon.Sync(material,field,cfg,pos,50000);
                horizon.Sync(material,field,cfg,pos+Vector3.forward*200,50000);
                Check(horizon.MaxSector < CloudHorizon.Capacity && horizon.Candidates>900 &&
                    horizon.Rebuilds == i+1, "dense sector capacity and cached movement " + i);
            }
        }
        finally
        {
            horizon.Dispose();
            UnityEngine.Object.DestroyImmediate(material);
        }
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

    static Color[] ReadField(RenderTexture target)
    {
        var previous=RenderTexture.active;
        var tex=new Texture2D(target.width,target.height,TextureFormat.RGBAFloat,false,true);
        try
        {
            RenderTexture.active=target;
            tex.ReadPixels(new Rect(0,0,target.width,target.height),0,0);
            return tex.GetPixels();
        }
        finally
        {
            RenderTexture.active=previous;
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }

    static void CompareField(Color[] a, Color[] b, string label)
    {
        double delta=0, energy=0;
        int outliers=0;
        for (int i=0;i<a.Length;i++)
        {
            float error=0;
            for(int j=0;j<4;j++)
            {
                float d=Mathf.Abs(a[i][j]-b[i][j])/Mathf.Max(1,Mathf.Abs(a[i][j]));
                error=Mathf.Max(d,error);
                delta+=d;
            }
            energy+=a[i].r+a[i].a;
            if (error>0.01f) outliers++;
        }
        delta/=a.Length*4;
        Debug.Log("[WW GPU] "+label+" delta="+delta+" outliers="+outliers+" energy="+energy);
        Check(energy>1 && delta<0.0005 && outliers<a.Length/1000,label+" matches raster");
    }

    static void ProbeUltra(Camera cam, WeatherRenderer gpu, Light sun)
    {
        var cfg = WutheringWindsConfig.CreateDefault();
        cfg.ApplyPreset(WutheringWindsConfig.PresetShowers);
        cfg.CloudQuality = WutheringWindsConfig.Ultra;
        cfg.Clouds3DEnabled = true;
        cfg.CloudDeckEnabled = cfg.DistantClouds = cfg.StormTower = false;
        cfg.SeaFog = cfg.SunShaftStrength = cfg.CloudShadowStrength = 0;
        var field = new StormCellField();
        field.SyncAndStep(Vector3.zero, Vector3.forward * 150, Vector3.zero, 0, cfg);
        for (int i=0; i<field.Cells.Length; i++) field.Cells[i].Visibility = 0;
        field.Cells[0] = new StormCell { AbsCenter = new Vector3(0,1600,1600), BaseAlt = 1200,
            TopAlt = 2000, Radius = 480, Visibility = 1, Seed = 54 };
        Vector3 offset = Vector3.zero;
        var oldSun = sun.transform.rotation;
        sun.transform.rotation = Quaternion.Euler(45,180,0);
        var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
        ground.transform.localScale = new Vector3(5000,2,5000);
        // Built-in camera depth needs a ShadowCaster pass on the receiver.
        var mat = new Material(Shader.Find("Standard")) { color = Color.gray };
        ground.GetComponent<Renderer>().sharedMaterial = mat;
        Color32[] Shot(string name)
        {
            gpu.Sync(cam,cfg,field,offset,sun,0,false,0,Vector3.zero,0);
            return Capture(cam,"Ultra" + name);
        }
        try
        {
            cam.transform.SetPositionAndRotation(new Vector3(0,800,0),Quaternion.Euler(90,0,0));
            var unlit = Shot("NoShadow");
            cfg.Aerial=0;
            var near=Shot("AirNearOff");
            cfg.Aerial=150;
            var nearAir=Shot("AirNearOn");
            cam.transform.position=new Vector3(0,6800,0);
            cfg.Clouds3DEnabled=false;
            var distantAir=Shot("AirFarOn");
            cfg.Aerial=0;
            var vacuum=Shot("AirFarOff");
            Check(Changed(distantAir,vacuum)>50000 && Changed(distantAir,vacuum)>Changed(nearAir,near),
                "aerial perspective grows with path length in cloud-free air");
            cam.transform.position=new Vector3(0,800,0);
            cfg.Clouds3DEnabled=true;
            cfg.Aerial=100;
            Shot("AirReturn");
            Check(gpu.UltraSupported && gpu.VolumeSize == new Vector2Int(Width,Height), "Ultra uses full small target");
            // The mirrored cloud elevation rises as the virtual eye descends.
            float Elevation()
            {
                cam.Render();
                Check(gpu.CloudMirror && gpu.CloudMirror.IsCreated(), "reflected sky allocated on demand");
                var save = RenderTexture.active;
                RenderTexture.active = gpu.CloudMirror;
                var tex = new Texture2D(1024,256,TextureFormat.RGBA32,false);
                tex.ReadPixels(new Rect(0,0,1024,256),0,0);
                tex.Apply();
                float sum = 0, weight = 0;
                File.WriteAllBytes("Build/Mirror"+cam.transform.position.y+".png",tex.EncodeToPNG());
                var pixels = tex.GetPixels32();
                for (int i=0;i<pixels.Length;i++)
                {
                    weight += pixels[i].r;
                    sum += (i/1024) * pixels[i].r;
                }
                RenderTexture.active = save;
                UnityEngine.Object.DestroyImmediate(tex);
                return sum / Mathf.Max(1,weight) / 256;
            }
            try
            {
                Shader.SetGlobalFloat("_WTMirrorRequest",1);
                float low = Elevation();
                cam.transform.position += Vector3.up * 1600;
                gpu.Sync(cam,cfg,field,offset,sun,0,false,0,Vector3.zero,0);
                float highAngle = Elevation();
                Debug.Log("[WW GPU] Mirrored cloud elevation " + low + " to " + highAngle);
                Check(low > 0.7f && highAngle > low+0.04f && Shader.GetGlobalFloat("_WWMirrorActive")==0,
                    "offscreen mirror uses reflected altitude and cleans up");
            }
            finally
            {
                cam.transform.position = new Vector3(0,800,0);
                Shader.SetGlobalFloat("_WTMirrorRequest",0);
            }
            cfg.CloudShadowStrength = 80;
            var shadow = Shot("Shadow");
            Check(!gpu.CloudMirror,"mirror released when the ocean stops requesting it");
            Check(Shader.GetGlobalVector("_WWSeaLight") == Vector4.zero, "no sea-light state escapes the camera");
            Debug.Log("[WW GPU] Ground before=" + Brightness(unlit) + " after=" + Brightness(shadow)
                + " changed=" + Changed(unlit,shadow));
            Check(Brightness(shadow) < Brightness(unlit)-3 && Changed(unlit,shadow) > 25000,
                "offscreen cloud casts on opaque ground");
            offset = new Vector3(2600,110,7200);
            cam.transform.position -= offset;
            ground.transform.position -= offset;
            Check(Changed(shadow,Shot("Rebased")) < 100, "projected light survives floating origin shift");
            cam.transform.position += offset;
            ground.transform.position += offset;
            offset = Vector3.zero;
            field.Cells[0].AbsCenter.x += 850;
            Check(Changed(shadow,Shot("Advection")) > 25000, "shadow follows a moving cell");
            field.Cells[0].AbsCenter.x -= 850;
            sun.enabled = false;
            var night = Shot("NoSun");
            cfg.CloudShadowStrength = 0;
            Check(Changed(night,Shot("Night")) < 100, "disabled sun removes projected shadow");
            sun.enabled = true;
            ground.SetActive(false);
            cam.transform.SetPositionAndRotation(new Vector3(0,200,-1650),Quaternion.Euler(-13,0,0));
            var noRays = Shot("NoShafts");
            cfg.SunShaftStrength = 100;
            var rays = Shot("Shafts");
            Check(Changed(noRays,rays) > 15000 && Brightness(rays) > Brightness(noRays), "sun shafts add light in clear air");
            // Shift the optical centre one physical pixel. Reindex the old
            // image so both measurements follow the same world rays but the
            // dither uses different pixels. Keep the visible cloud body out
            // of the lower band, which measures only the shaft march.
            double Shift(string label,bool stable)
            {
                cfg.MultiScatter=stable;
                var projection=cam.projectionMatrix;
                try
                {
                    var earlier=Shot(label+"A");
                    var next=projection;
                    next.m02+=2f/Width;
                    cam.projectionMatrix=next;
                    var later=Shot(label+"B");
                    long total=0,energy=0;
                    int count=0;
                    for(int y=Height/4;y<Height*45/100;y++)
                        for(int x=Width/5;x<Width*4/5;x++)
                        {
                            int at=x+Width*y;
                            var a=earlier[at+1];
                            var b=later[at];
                            var c=noRays[at+1];
                            total+=Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b);
                            energy+=Math.Abs(a.r-c.r)+Math.Abs(a.g-c.g)+Math.Abs(a.b-c.b);
                            count+=3;
                        }
                    Debug.Log("[WW GPU] "+label+" aligned MAE="+(double)total/count+
                        " contribution="+(double)energy/count);
                    Check(energy>count,"non-empty shaft band "+label);
                    return (double)total/count;
                }
                finally {cam.projectionMatrix=projection;cfg.MultiScatter=true;}
            }
            double noise=Shift("ShaftLegacy",false),stableNoise=Shift("ShaftPaired",true);
            Check(stableNoise<noise*.8,"paired sun samples reduce one-pixel shimmer");
            var ridge=new Texture2D(1,1,TextureFormat.RGBAFloat,false,true);
            try
            {
                ridge.SetPixel(0,0,new Color(2100,1,0,0));
                ridge.Apply();
                Shader.SetGlobalTexture("_SPWorldSunV1",ridge);
                Shader.SetGlobalVector("_SPWorldSunEyeV1",new Vector4(0,200,0,1f/16000));
                Shader.SetGlobalVector("_SPWorldSunSlopeV1",new Vector4(0,1,6,1));
                var blocked=Shot("Ridge");
                Check(Changed(rays,blocked)>10000 && Brightness(blocked)<Brightness(rays),
                    "terrain between the air column and the sun suppresses shafts");
                Shader.SetGlobalVector("_SPWorldSunEyeV1",new Vector4(0,2500,0,1f/16000));
                var above=Shot("Above");
                // The lower part of the frustum still crosses the shade below
                // the ridge. Upward rays stay entirely above it.
                int half=Width*Height/2;
                var skyA=new Color32[half];
                var skyB=new Color32[half];
                Array.Copy(rays,half,skyA,0,half);
                Array.Copy(above,half,skyB,0,half);
                Check(Changed(skyA,skyB)<100 && Changed(rays,above)>10000,
                    "only descending rays can enter terrain shade from above");
            }
            finally
            {
                Shader.SetGlobalVector("_SPWorldSunSlopeV1",Vector4.zero);
                Shader.SetGlobalVector("_SPWorldSunEyeV1",Vector4.zero);
                Shader.SetGlobalTexture("_SPWorldSunV1",Texture2D.blackTexture);
                UnityEngine.Object.DestroyImmediate(ridge);
            }
            Check(Changed(rays,Shot("Alone"))<100,"no terrain provider restores standalone rendering");
            cfg.CloudDeckEnabled = true;
            cfg.CloudDeckDensity = 65;
            cfg.CloudDeckBaseAltM = 3200;
            cfg.CloudDeckTopAltM = 5200;
            Check(Changed(rays,Shot("Deck")) > 30000, "Ultra deck and cell lighting");
            cfg.MultiScatter=false;
            var basic=Shot("Single");
            cfg.MultiScatter=true;
            var multi=Shot("Multiple");
            Debug.Log("[WW GPU] Cloud orders delta="+Changed(basic,multi)+" brightness="+Brightness(basic)+" -> "+Brightness(multi));
            Check(Changed(basic,multi)>5000 && Brightness(multi)>Brightness(basic),
                "higher scattering orders light the shaded cloud");
            gpu.Sync(cam,cfg,field,offset,sun,0,false,0,Vector3.zero,0,0,1);
            var bounce=Capture(cam,"UltraReturn");
            Debug.Log("[WW GPU] Lower cloud return delta="+Changed(multi,bounce)+
                " brightness="+Brightness(multi)+" -> "+Brightness(bounce));
            Check(Brightness(bounce)>Brightness(multi) && Changed(multi,bounce)>1000,
                "sunlit ground return lifts the lower cloud");
            cfg.CloudShadowStrength=70;
            cfg.DistantClouds=true;
            Shader.SetGlobalFloat("_WTMirrorRequest",1);
            try
            {
                cfg.AsyncClouds=false;
                var raster=Shot("Raster");
                var shadowMap=ReadField(gpu.ProjectedLight);
                Check(Array.Exists(shadowMap, c=>c.g>100f), "sunlight stores cloud altitude in metres");
                var reflected=ReadField(gpu.CloudMirror);
                int submissions=gpu.ProjectionCount;
                cfg.AsyncClouds=true;
                // A single-threaded editor may lack an async queue even on DX12.
                bool dx12=SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D12;
                gpu.SerialCompute=dx12 && !gpu.AsyncAvailable;
                Debug.Log("[WW GPU] device="+SystemInfo.graphicsDeviceType+" kernels="+gpu.CanCompute+
                    " async="+gpu.AsyncAvailable+" serial="+gpu.SerialCompute);
                var asyncImage=Shot("Async");
                Check(gpu.AsyncActive==gpu.AsyncAvailable && gpu.ProjectionCount==submissions+(dx12 ? 1 : 0),
                    "one compute submission on DX12, raster on DX11");
                CompareField(shadowMap,ReadField(gpu.ProjectedLight),"Sun projection");
                CompareField(reflected,ReadField(gpu.CloudMirror),"Cloud mirror");
                Check(Changed(raster,asyncImage)<100,"unchanged final image with both projections");
                Check(Shader.GetGlobalVector("_WWSeaLight")==Vector4.zero && Shader.GetGlobalFloat("_WWMirrorActive")==0,
                    "async bindings end with the camera");
                gpu.SerialCompute=false;
                cfg.AsyncClouds=false;
                Check(Changed(raster,Shot("RasterReturn"))<100 && !gpu.AsyncActive,"immediate raster opt-out");
                cfg.AsyncClouds=true;
                Shot("Resume");
                Check(gpu.AsyncActive==gpu.AsyncAvailable,"projection resumes on device");
                cfg.DistantClouds=false;
                Shot("LocalOnly");
                Check(gpu.CloudMirror && gpu.AsyncActive==gpu.AsyncAvailable,
                    "mirror remains active when distant cloud LOD is disabled");
                Shader.SetGlobalFloat("_WTMirrorRequest",2);
                Shot("SharpMirror");
                Check(gpu.CloudMirror.width==2048 && gpu.CloudMirror.height==512,
                    "high-resolution sky requested over both projection paths");
                Shader.SetGlobalFloat("_WTMirrorRequest",1);
                Shot("NormalMirror");
                Check(gpu.CloudMirror.width==1024,"legacy mirror size restored");
            }
            finally
            {
                Shader.SetGlobalFloat("_WTMirrorRequest",0);
            }
            if(SystemInfo.supportedRenderTargetCount>=2 && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf))
            {
                var request=typeof(WeatherRenderer).GetMethod("Motion",System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic);
                var travel=new Vector3[1];
                var plain=Shot("NoMotion");
                var depth=request.Invoke(gpu,new object[]{cam,travel}) as RenderTexture;
                Check(depth && depth.IsCreated() && depth.width==gpu.VolumeSize.x && travel[0]==field.DeckTravel,
                    "motion follows the current cloud volume");
                var dual=Capture(cam,"UltraMotion");
                int changes=Changed(plain,dual),samples=0;
                foreach(var m in ReadField(depth))
                {
                    if(!(m.r>=0 && m.r<=14600 && m.g>=0 && m.g<=1))throw new Exception("Invalid cloud moment");
                    if(m.g>.1f && m.r>1)samples++;
                }
                Debug.Log("[WW GPU] motion changed="+changes+" samples="+samples);
                Check(changes<100 && samples>1000,"MRT preserves volume orientation and colour");
                cfg.CloudQuality=2;
                Shot("MotionStop");
                Check(!depth && request.Invoke(gpu,new object[]{cam,travel})==null,"High releases temporal cloud target");
            }
            cfg.CloudQuality = 2;
            var high = Shot("High");
            Check(!gpu.AsyncActive && !gpu.ProjectedLight && !gpu.CloudMirror,"High removes async resources");
            cfg.SunShaftStrength = cfg.CloudShadowStrength = 0;
            Check(Changed(high,Shot("HighAgain")) < 100 && cam.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length == 1,
                "Ultra switches to High without leaking effects or passes");
            // A camera controller can move in a later cull callback after weather.Sync().
            cam.transform.rotation = Quaternion.Euler(-33,89,0);
            var late = Capture(cam, "LatePose");
            Check(Changed(late,high) > 5000 && Changed(late,Shot("SyncedPose")) < 100,
                "late camera pose matches the next synchronized draw");
        }
        finally
        {
            gpu.Detach();
            sun.enabled = true;
            sun.transform.rotation = oldSun;
            UnityEngine.Object.DestroyImmediate(ground);
            UnityEngine.Object.DestroyImmediate(mat);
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
        var compute=bundle.LoadAsset<ComputeShader>("Assets/WutheringWinds/CloudProjection.compute");
        Check(compute!=null,"Windows bundle contains both cloud projection kernels");
        gpu.Initialize(source,compute);
        Check(gpu.AsyncAvailable==(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D12 &&
            SystemInfo.supportsAsyncCompute && SystemInfo.supportsGraphicsFence &&
            SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf)),
            "async support matches device, output and fence capabilities");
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
        ProbeHorizon(cam, gpu, light);
        ProbeStormSky(cam, gpu, light);
        ProbeLowSky(cam, gpu, light);
        ProbeMist(cam, gpu, light);
        ProbeUltra(cam, gpu, light);
        Check(!ShaderUtil.ShaderHasError(source.shader), "Ultra shader has no errors");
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
