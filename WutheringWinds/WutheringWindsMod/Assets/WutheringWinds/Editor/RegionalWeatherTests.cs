using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class RegionalWeatherTests
{
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    // This is deliberately not named WorldWonders.NavigationApi. It must
    // never be discovered by a real weather client in an editor session.
    sealed class MapStub
    {
        public static MapStub Instance { get; } = new MapStub();
        public MapStub CurrentMap { get { return this; } }
        public MapStub SkyScript { get { return this; } }
        public string MapId { get; set; }
        public float LerpValue { get; set; }
        public static object CurrentLevel { get; set; }
        public static object Published;
        public static long Revision;
        public static int Origin;
        public static string Grid;
        public static bool Coast, Fault;

        public static bool TryGetNavigationV1(object level, out string map, out string grid,
            out int east, out int north, out int extent, out long revision)
        {
            if (Fault) throw new InvalidOperationException("Unavailable provider");
            map = "DefaultMap"; grid = Grid;
            east = Origin; north = 31000; extent = 323000; revision = Revision;
            return ReferenceEquals(Published,level);
        }

        public static bool TryGetRunwayV1(object level, long revision, int index, out string id,
            out string name, out Vector3 start, out Vector3 end, out float width, out string surface)
        {
            id = "maris-09-27"; name = "NEON MARIS 09/27"; width = 60; surface = "Asphalt";
            start = new Vector3(153900,8,23820);
            end = new Vector3(157500,8,23820);
            return Coast && index == 1 && revision == Revision && ReferenceEquals(Published,level);
        }
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Regional weather: " + message);
    }

    static void Connect(RegionalWeather client)
    {
        MapStub.CurrentLevel = MapStub.Published = new object();
        MapStub.Instance.MapId = "DefaultMap";
        MapStub.Instance.LerpValue = 1;
        MapStub.Revision = 73;
        MapStub.Origin = 18700;
        MapStub.Grid = "WW-NEEDLE-1";
        MapStub.Coast = true;
        MapStub.Fault = false;
        var t = typeof(MapStub);
        var bind = typeof(RegionalWeather).GetMethod("Bind",Private);
        Check((bool)bind.Invoke(client,new object[] {t,t,t,t}),"V1 binding");
    }

    // SP absolute eye position in metres, target and vertical field of view.
    static readonly Vector3[] Eyes = {
        new Vector3(18700,7800,181000), new Vector3(-88800,2850,33700),
        new Vector3(147700,580,23820), new Vector3(18700,3200,-169000), new Vector3(-40000,1900,10400)
    };
    static readonly Vector3[] Targets = {
        new Vector3(18700,15000,204000), new Vector3(-104800,3280,33700),
        new Vector3(155700,110,24620), new Vector3(18700,1800,-191000), new Vector3(-42000,370,20000)
    };
    static readonly float[] Angles = {50,32,28,42,36};

    public static void RunAll()
    {
        var client = new RegionalWeather();
        Connect(client);
        var eye = Eyes[2];
        Check(!client.Refresh(false,eye),"off");
        Check(client.Refresh(true,eye),"Maris");
        MapStub.Coast = false;
        Check(!client.Refresh(true,eye),"island-only revision");
        MapStub.Coast = true;
        MapStub.Revision = 0;
        Check(!client.Refresh(true,eye),"zero revision");
        MapStub.Revision = 74;
        MapStub.Instance.MapId = "Other";
        Check(!client.Refresh(true,eye),"wrong map");
        MapStub.Instance.MapId = "DefaultMap";
        MapStub.CurrentLevel = new object();
        Check(!client.Refresh(true,eye),"previous level");
        MapStub.Published = MapStub.CurrentLevel;
        Check(client.Refresh(true,eye),"new level and revision");
        MapStub.Grid = "WW-NEEDLE-2";
        Check(!client.Refresh(true,eye),"unknown grid");
        MapStub.Grid = "WW-NEEDLE-1";
        MapStub.Origin += 1;
        Check(!client.Refresh(true,eye),"wrong grid origin");
        MapStub.Origin -= 1;
        MapStub.Instance.LerpValue = float.NaN;
        Check(!client.Refresh(true,eye),"nonfinite daylight");
        MapStub.Instance.LerpValue = 1;
        Check(!client.Refresh(true,Eyes[0]),"no daytime aurora");
        Check(!client.Refresh(true,new Vector3(18700,800,31000)),"Needle Island is neutral");
        Check(!client.Refresh(true,new Vector3(float.NaN,0,23820)),"nonfinite eye");
        Check(!client.Refresh(true,new Vector3(155700,-3000,23820)),"underground");
        Check(!client.Refresh(true,new Vector3(155700,30000,23820)),"high-altitude cutoff");

        var select = typeof(RegionalWeather).GetMethod("Select",Private);
        for (int i = 0; i < Eyes.Length; i++)
        {
            MapStub.Instance.LerpValue = i == 0 ? 0 : 1;
            Check(client.Refresh(true,Eyes[i]),"active zone " + (i+1));
            var args = new object[] {Eyes[i],null,null};
            Check((int)select.Invoke(client,args) == i+1 && (float)args[2] > 0.99f,"zone identity " + (i+1));
            var shift = new Vector3(20000,1200,37000);
            var rebased = new object[] {(Eyes[i]-shift)+shift,null,null};
            Check((int)select.Invoke(client,rebased) == i+1 && (Vector3)args[1] == (Vector3)rebased[1],
                "origin shift " + (i+1));
        }
        var edge = new object[] {new Vector3(155700+33000,950,23820),null,null};
        Check((int)select.Invoke(client,edge) == 3 && Mathf.Abs((float)edge[2]-0.5f) < 0.001f,"smooth edge");
        Check(!client.Refresh(true,new Vector3(155700+42000,950,23820)),"outer boundary");
        MapStub.Fault = true;
        Check(!client.Refresh(true,eye),"provider exception");
        Connect(client);
        Check(client.Refresh(true,eye),"provider recovery");
        Debug.Log("[RegionalWeather] PASS map, session, navigation, optical zones and fallback");
    }

    static Color[] Read(RenderTexture target)
    {
        var previous = RenderTexture.active;
        var texture = new Texture2D(target.width,target.height,TextureFormat.RGBAFloat,false,true);
        try
        {
            RenderTexture.active = target;
            texture.ReadPixels(new Rect(0,0,target.width,target.height),0,0);
            return texture.GetPixels();
        }
        finally
        {
            RenderTexture.active = previous;
            Object.DestroyImmediate(texture);
        }
    }

    static int Changed(Color[] a, Color[] b = null)
    {
        int changed = 0;
        for (int i = 0; i < a.Length; i++)
        {
            Color delta = a[i] - (b == null ? Color.clear : b[i]);
            float error = Mathf.Abs(delta.r) + Mathf.Abs(delta.g) + Mathf.Abs(delta.b);
            Check(error < 100, "nonfinite colour");
            if (error > 0.01f) changed++;
        }
        return changed;
    }

    // Optional GPU check with no game, user settings, test assets or scene saves.
    // Use a real D3D11/12 device with the batch editor, without -nographics.
    public static void Render()
    {
        Check(Application.isBatchMode && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null,"batch GPU required");
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
        var cam = new GameObject("Regional weather probe").AddComponent<Camera>();
        var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var target = new RenderTexture(640,360,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
        var gpu = new WeatherRenderer();
        var bundle = AssetBundle.LoadFromFile("ModAssetBundles/StandaloneWindows64/wutheringwinds");
        float request = Shader.GetGlobalFloat("_WTMirrorRequest");
        try
        {
            cam.enabled = false;
            cam.targetTexture = target;
            cam.nearClipPlane = 8;
            cam.farClipPlane = 160000;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            blocker.transform.localScale = new Vector3(400,400,2);
            // Use the actual packaged variants. The editor can still be
            // compiling the source shaders when the first frame is rendered.
            Check(bundle,"Windows bundle required");
            var prefab = bundle.LoadAsset<GameObject>("Assets/_ModAssets_/WutheringWinds.prefab");
            gpu.Initialize(prefab.GetComponent<MeshRenderer>().sharedMaterial,
                bundle.LoadAsset<ComputeShader>("Assets/WutheringWinds/CloudProjection.compute"));
            Check(gpu.UltraSupported && gpu.CanCompute,"Ultra and mirror compute available");
            Connect((RegionalWeather)typeof(WeatherRenderer).GetField("regional",Private).GetValue(gpu));
            var cfg = WutheringWindsConfig.CreateDefault();
            cfg.ApplyPreset(WutheringWindsConfig.PresetClear);
            cfg.Enabled = true;
            cfg.CloudQuality = WutheringWindsConfig.Ultra;
            cfg.Aerial = cfg.SeaFog = 0;
            cfg.CloudDeckEnabled = cfg.Clouds3DEnabled = false;
            var field = new StormCellField();
            var motion = typeof(WeatherRenderer).GetMethod("Motion",Private);
            RenderTexture RequestMotion() => (RenderTexture)motion.Invoke(gpu,new object[] {cam,new Vector3[1]});
            Shader.SetGlobalFloat("_WTMirrorRequest",1);
            for (int i = 0; i < Eyes.Length; i++)
            {
                Vector3 eye = Eyes[i];
                MapStub.Instance.LerpValue = i == 0 ? 0 : 1;
                cam.fieldOfView = Angles[i];
                cam.transform.SetPositionAndRotation(Vector3.zero, Quaternion.LookRotation(Targets[i]-eye));
                blocker.SetActive(false);
                Color[] Shot(bool enabled, bool compute)
                {
                    cfg.RegionalWeather = enabled;
                    cfg.AsyncClouds = compute;
                    gpu.SerialCompute = compute && !gpu.AsyncAvailable;
                    gpu.Sync(cam,cfg,field,eye,null,0,false,0,Vector3.zero,0);
                    cam.Render();
                    return Read(target);
                }
                var empty = Shot(false,false);
                var visible = Shot(true,false);
                Check(!gpu.OwnsAir(cam),"regional overlays retain host atmosphere");
                Check(gpu.CloudMirror && gpu.CloudMirror.IsCreated(),"raster mirror exists");
                var mirror = Read(gpu.CloudMirror);
                // The previous owner (e.g. Tides) can remove its Depth flag
                // without replacing this camera or reattaching our volume.
                cam.depthTextureMode = DepthTextureMode.None;
                gpu.SetView(cam);
                bool reclaimed = (cam.depthTextureMode & DepthTextureMode.Depth) != 0;
                // Approximate the upscaler's pre-cull request, then move out
                // before pre-render. No cloud motion is valid for a local sky.
                var borrowed = RequestMotion();
                bool lent = borrowed != null;
                int pixels = Changed(visible,empty), reflected = Changed(mirror);
                Check(pixels > 100 && reflected > 8,"zone=" + (i+1) + " visible=" + pixels + " reflected=" + reflected);
                // Only the final lens moves. Its subject remains at Needle.
                // Entry, exit and re-entry must work without a physics tick.
                Vector3 outside = new Vector3(18700,900,31000)-eye;
                cam.transform.position = outside;
                cam.Render();
                Debug.Log("[RegionalWeather] depth=" + reclaimed + " localMotion=" + lent +
                    " motionAlive=" + (borrowed && borrowed.IsCreated()));
                Check(reclaimed && !lent, "camera depth recovery or late-cut motion lifetime");
                Check(!gpu.CloudsActive && !gpu.CloudMirror && Changed(Read(target),empty) < 10,
                    "late exit " + (i+1));
                gpu.Sync(cam,cfg,field,eye,null,0,false,0,Vector3.zero,0);
                Check(!gpu.CloudsActive,"no work at neutral eye");
                cam.transform.position = Vector3.zero;
                cam.Render();
                Check(gpu.CloudsActive && gpu.CloudMirror && Changed(Read(target),visible) < 10 &&
                    Changed(Read(gpu.CloudMirror),mirror) < 10,"late entry " + (i+1));
                cam.transform.position = outside;
                gpu.Sync(cam,cfg,field,eye,null,0,false,0,Vector3.zero,0);
                cam.transform.position = Vector3.zero;
                gpu.SetView(cam);
                cam.Render();
                Check(gpu.CloudsActive && Changed(Read(target),visible) < 10,"repeat cut " + (i+1));
                int count = gpu.ProjectionCount;
                Shot(true,true);
                Check(gpu.ProjectionCount > count,"compute projection submitted");
                int divergent = Changed(mirror,Read(gpu.CloudMirror));
                Check(divergent < mirror.Length/1000,"zone=" + (i+1) + " compute mismatch=" + divergent);
                blocker.transform.SetPositionAndRotation(cam.transform.forward*80,cam.transform.rotation);
                blocker.SetActive(true);
                var covered = Shot(true,false);
                int leaked = Changed(covered,Shot(false,false));
                Check(leaked < 10 && !gpu.CloudMirror && !gpu.CloudsActive,"zone=" + (i+1) + " cleanup / leaked=" + leaked);
                Debug.Log("[RegionalWeather] zone=" + (i+1) + " visible=" + pixels + " reflected=" + reflected +
                    " mismatched=" + divergent + " leaked=" + leaked);
            }
            // A real cloud deck still supplies a live moment to SPGraphics.
            cfg.CloudDeckEnabled = true;
            cfg.CloudDeckDensity = 70;
            gpu.Sync(cam,cfg,field,Eyes[0],null,0,false,0,Vector3.zero,0);
            var deck = RequestMotion();
            cam.Render();
            Check(deck && deck.IsCreated(),"regular cloud motion must survive render");
            cfg.CloudDeckEnabled = false;
            gpu.Sync(cam,cfg,field,Eyes[0],null,0,false,0,Vector3.zero,0);
            Check(!deck || !deck.IsCreated(),"inactive cloud motion cleanup");
            CheckRain(gpu,cam,target,field,cfg,blocker);
            Debug.Log("[RegionalWeather] PASS five regions, late cuts, occlusion, compute and cleanup");
        }
        finally
        {
            Shader.SetGlobalFloat("_WTMirrorRequest",request);
            gpu.Dispose();
            cam.targetTexture = null;
            target.Release();
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(blocker);
            Object.DestroyImmediate(cam.gameObject);
            if (bundle) bundle.Unload(false);
        }
    }

    static void CheckRain(WeatherRenderer gpu, Camera cam, RenderTexture target, StormCellField field,
        WutheringWindsConfig cfg, GameObject blocker)
    {
        var light = new GameObject("Low sun").AddComponent<Light>();
        light.type = LightType.Directional;
        light.transform.rotation = Quaternion.Euler(15,0,0);
        var shade = new Texture2D(1,1,TextureFormat.RGBAFloat,false,true);
        shade.SetPixel(0,0,new Color(8800,1,0,0));
        shade.Apply();
        var oldMap = Shader.GetGlobalTexture("_SPWorldSunV1");
        var oldEye = Shader.GetGlobalVector("_SPWorldSunEyeV1");
        var oldSlope = Shader.GetGlobalVector("_SPWorldSunSlopeV1");
        try
        {
            cam.fieldOfView = 65;
            cam.transform.rotation = Quaternion.Euler(-16,0,0);
            cfg.RainEnabled = true;
            cfg.RegionalWeather = cfg.LightMist = false;
            blocker.SetActive(false);
            Color[] Draw(float rain, float solar, bool compute = false)
            {
                cfg.AsyncClouds = compute;
                gpu.SerialCompute = compute && !gpu.AsyncAvailable;
                gpu.Sync(cam,cfg,field,Vector3.up*100,light,0,false,rain,Vector3.zero,0,0,solar);
                cam.Render();
                return Read(target);
            }
            Shader.SetGlobalVector("_SPWorldSunSlopeV1",Vector4.zero);
            var dry = Draw(0,1);
            Check(!gpu.CloudMirror && !gpu.CloudsActive,"dry fallthrough");
            Check(Changed(dry,Draw(1,0))==0,"the moon cannot trigger a solar bow");
            var sun = Draw(0.6f,1);
            Check(!gpu.OwnsAir(cam),"rainbow alone retains host atmosphere");
            int visible=Changed(sun,dry);
            Check(visible>500 && gpu.CloudMirror,"sun shower and reflected sky");
            var projected = Read(gpu.CloudMirror);
            int count = gpu.ProjectionCount;
            Draw(0.6f,1,true);
            int reflected=Changed(projected), divergent=Changed(projected,Read(gpu.CloudMirror));
            Check(reflected>100 && divergent<projected.Length/1000 && gpu.ProjectionCount>count,"rainbow compute parity");
            // At the apex blue is inside the primary arc and outside the secondary.
            Color Sample(float angle)
            {
                Vector3 screen=cam.WorldToScreenPoint(cam.transform.position+
                    Quaternion.Euler(15-angle,0,0)*Vector3.forward*2000);
                return sun[(int)screen.y*target.width+(int)screen.x];
            }
            var primaryRed=Sample(42.18f);
            var primaryBlue=Sample(40.58f);
            var secondRed=Sample(50.6f);
            var secondBlue=Sample(53.33f);
            Check(primaryRed.r>primaryRed.b && primaryBlue.b>primaryBlue.r &&
                secondRed.r>secondRed.b && secondBlue.b>secondBlue.r && secondBlue.b<primaryBlue.b,
                "band order and weaker secondary " + primaryRed + primaryBlue + secondRed + secondBlue);
            Shader.SetGlobalTexture("_SPWorldSunV1",shade);
            Shader.SetGlobalVector("_SPWorldSunEyeV1",new Vector4(0,100,0,1f/60000));
            Shader.SetGlobalVector("_SPWorldSunSlopeV1",new Vector4(0,-3.732f,8,1));
            int shaded=Changed(dry,Draw(0.6f,1));
            Check(shaded==0,"V1 terrain occlusion " + shaded);
            int reflectedLeak=Changed(Read(gpu.CloudMirror));
            Check(reflectedLeak==0,"V1 reflected rain occlusion "+reflectedLeak);
            Draw(0.6f,1,true);
            Check(Changed(Read(gpu.CloudMirror))==0,"reflected terrain occlusion after compute");
            Shader.SetGlobalVector("_SPWorldSunSlopeV1",Vector4.zero);
            blocker.transform.SetPositionAndRotation(cam.transform.forward*30,cam.transform.rotation);
            blocker.SetActive(true);
            var near=Draw(0.6f,1);
            cfg.Rainbows=false;
            int leaked=Changed(near,Draw(0.6f,1));
            Check(leaked<10 && !gpu.CloudMirror && !gpu.CloudsActive,"foreground occlusion and opt-out " + leaked);
            var mat=(Material)typeof(WeatherRenderer).GetField("material",Private).GetValue(gpu);
            Check(mat.GetVector("_WWBow")==Vector4.zero,"rainbow cleanup");
            cfg.Rainbows = cfg.LocalShowers = true;
            cfg.Aerial = 45;
            blocker.SetActive(false);
            Draw(0.6f,1);
            Check(gpu.OwnsAir(cam) && mat.GetVector("_WWBow").x>0.1f,"shared air and shower active");
            cam.transform.position += Vector3.right*300;
            gpu.SetView(cam);
            Check(mat.GetVector("_WWBow").x==0,"dry camera cut clears local rain");
            Debug.Log("[RainOptics] PASS visible="+visible+" reflected="+reflected+
                " mismatched="+divergent+" terrainLeak="+shaded+" foregroundLeak="+leaked+" mirrorLeak="+reflectedLeak);
        }
        finally
        {
            Shader.SetGlobalTexture("_SPWorldSunV1",oldMap);
            Shader.SetGlobalVector("_SPWorldSunEyeV1",oldEye);
            Shader.SetGlobalVector("_SPWorldSunSlopeV1",oldSlope);
            Object.DestroyImmediate(shade);
            Object.DestroyImmediate(light.gameObject);
        }
    }
}
