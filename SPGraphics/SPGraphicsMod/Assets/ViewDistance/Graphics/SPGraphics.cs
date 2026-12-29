using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using SgModUi;

[DefaultExecutionOrder(410)]
public sealed partial class SPGraphics : MonoBehaviour
{
    public const string Version=ViewDistance.Version;
    public Shader lighting, atmosphere, hit;
    public Shader cinematic,flightSources;
    readonly FlightFilm film=new FlightFilm();
    bool filmFold;
    public Shader airfieldShader, beaconShader;
    public Shader aircraftPaint, wheelShade;
    public Shader cockpitShader;
    public Shader structureShader;
    readonly StockSites sites=new StockSites();
    readonly List<MeshRenderer> housings=new List<MeshRenderer>();
    readonly TransientLights effects=new TransientLights();
    internal readonly CockpitLighting cockpit=new CockpitLighting();
    public RayTracingShader lampRays;
    internal readonly AirframeFinish airframe=new AirframeFinish();
    public TextAsset defaultPack,defaultStudio;
    public Texture2D defaultPaving,defaultBasalt;
    readonly SPGContentPacks packs=new SPGContentPacks();
    internal SPGContentPack Content {get;private set;}
    internal Texture2D paving {get{return Content?.Paving;}}
    internal Texture2D basalt {get{return Content?.Basalt;}}
    public RayTracingShader surfaceRays, nearSurfaceRays;
    public Shader surfaceComposite;
    public RayTracingShader glassRays,nearGlassRays;
    public RayTracingShader unifiedRays,nearUnifiedRays;
    public Shader glassPane;
    internal bool UsesGlass(Camera cam,Renderer r){return terrain.dxr.PaneManaged(cam,r);}
    internal readonly Airfield airport=new Airfield();
    Terrain cliff;
    float findLand;
    bool cliffActive;
    public RayTracingShader rays,materialRays,sunRays,waterRays,reflectionRays,photoRays;
    static SPGraphics instance;
    readonly TerrainLighting terrain=new TerrainLighting();
    SPGReconstruction reconstruction;
    internal Options settings { get { return options; } }
    Vector3 frameOrigin;
    int originFrame=-1;
    internal Vector3 ReconstructionOrigin()
    {
        // SR and FSR run independently of the lighting and sky passes.
        if(originFrame!=Time.frameCount && scene!=null && scene.ReadOrigin(out var offset))
        {
            frameOrigin=offset;
            originFrame=Time.frameCount;
        }
        return frameOrigin;
    }
    internal bool reconstructionReady { get { return isActiveAndEnabled && config!=null && !conflict; } }
    internal bool giReady { get { return Ready && materialRays && terrain.CanGuide; } }
    internal void BindReconstruction(ReconstructionPass pass){terrain.dxr.reconstruction=pass;}
    internal void CycleUpscale()
    {
        if(ViewDistance.Trial.Length!=0)return;
        if(options.upscaler==0){options.upscaler=1;options.preset=0;}
        else if(options.preset<2)options.preset++;
        else {options.upscaler=0;options.preset=0;}
        saveAt=Time.realtimeSinceStartup+0.4f;
    }

    // Caller-owned arrays allow a same-frame handoff across .spmod assemblies.
    // The consumer must schedule its GPU work after BeforeImageEffects.
    public static int FrameInputsV1(Camera view,Texture[] textures,Vector4[] data)
    {
        if(!instance || !instance.reconstruction || textures==null || textures.Length<6 ||
           data==null || data.Length<2)return 0;
        var pass=instance.reconstruction.pass;
        if(pass==null || pass.camera!=view || pass.recorded!=Time.frameCount)return 0;
        bool material=pass.guideFrame==Time.frameCount;
        textures[0]=pass.color;textures[1]=pass.depth;textures[2]=pass.motion;
        textures[3]=material?pass.diffuse:null;textures[4]=material?pass.specular:null;textures[5]=material?pass.normal:null;
        data[0]=new Vector4(pass.color.width,pass.color.height,pass.jitter.x,pass.jitter.y);
        data[1]=new Vector4(pass.output?pass.output.width:pass.color.width,pass.output?pass.output.height:pass.color.height,
            pass.reset?1:0,pass.backend);
        return 1|(pass.depth?2:0)|(material?4:0);
    }
    readonly LightingProfile waterSettings=new LightingProfile();
    readonly LightingProfile stock=new LightingProfile { Quality=3, RayQuality=3, RayReflections=false };
    StockScene scene;
    Material baseLight, air;
    Camera airCamera, waterCamera;
    CommandBuffer airPass;
    static readonly int SourceBuffer=Shader.PropertyToID("_SPGSourceBuffer");
    static readonly int ContactBuffer=Shader.PropertyToID("_SPGContactBuffer");
    static readonly int NightBuffer=Shader.PropertyToID("_SPGNightBuffer");
    const CameraEvent NightStage=CameraEvent.AfterImageEffects;
    Camera nightCamera,nightWorld;
    float nextNightLookup;
    CommandBuffer nightPass;
    bool nightHdr;
    bool contactActive;
    readonly CameraDepthRequest airDepth=new CameraDepthRequest();
    Camera nearContactCamera;
    CommandBuffer nearContactPass;
    Material nearContactMaterial;
    readonly CameraDepthRequest nearContactDepth=new CameraDepthRequest();
    bool nearContactFailed;
    bool olderTides, olderWinds, failed;
    SPGCleanup cleanup;
    Func<Camera,bool> cloudAir;
    int waterFrame=-1, waterSitesFrame=-1;
    // IMGUI processes pointer input before Tides submits this frame, but
    // repaints after LateUpdate. Hit-test the layout the player last saw.
    // The renderer must still reject packets from any other frame.
    bool panelWaterLinked, panelWaterCapture;
    Vector3 waterOrigin;
    float altitude,seaHeight;
    LightingSun currentSun;
    const CameraEvent AirStage=CameraEvent.BeforeForwardAlpha;
    public bool AirActive { get { return airPass!=null; } }
    public bool WaterLinked { get { return waterFrame==Time.frameCount; } }
    public bool WindsLinked { get; private set; }
    bool Ready { get { return isActiveAndEnabled && options.enabled && !failed && baseLight; } }

    // A cached DXR atlas can survive failure of the per-frame GI pass.
    // Only an all-heightfield run qualifies as the supported raster fallback.
    internal static bool TrialLightingValid(bool requestDxr,bool liveEnabled,bool active,bool canTrace,bool live)
    {
        return !requestDxr || (liveEnabled && (!active || (canTrace && live)));
    }

    internal string TrialFailure(Camera cam,bool requestDxr)
    {
        if(conflict || olderTides || WaterLinked || WindsLinked || packs.HasOverride ||
           !reconstruction || reconstruction.external)return "Owner";
        if(!Ready || !options.vanillaEnhanced || Content==null || options.upscaler!=0 ||
           options.surfaceReflections || options.hardware!=requestDxr)return "Lighting";
        var dxr=terrain.dxr;
        if(!options.indirect || options.quality!=3 || !terrain.PreparedFor(cam,stock) ||
            !TrialLightingValid(requestDxr,options.live,dxr.Active,dxr.CanTrace,dxr.LiveActive))return "Terrain";
        return null;
    }

    [Serializable]
    internal sealed class Options
    {
        public bool enabled, hardware;
        public bool vanillaEnhanced=true, surfaceReflections;
        public bool indirect=true, live=true, second=true, materials=true;
        public bool denoise=true, temporal=true;
        public int upscaler, preset;
        public bool guides;
        public bool vrDlss, vrRays, vrDirect, vrSliced;
        public bool desktopSliced, desktopTogether, vrTogether;
        public int vrPreset=1, vrOutput, vrRaster;
        public bool contacts=true;
        public bool airportPbr=true, airportLights=true, cliffDetail=true;
        public bool naval=true, groundDetail=true, burnerLight=true, blastLight=true;
        public bool aircraftPbr=true, wheelContacts=true, lampShadows=true, runwayLights=true;
        public bool crossLighting=true;
        public bool runwayShadows=true,cockpitGlass=true,instruments=true,labelGlow=true;
        public bool panelShield=true;
        public float cabinPower=100;
        public float lampPower=100;
        public float nightDepth=100;
        public float shade=65, spill=50;
        public int quality=2;
        public float aerial=100, shafts=75, bounce=100, occlusion=65;
        public bool photoGlass,flightGlass,photoWeather,photoWater;
        public bool unifiedPT;

        // SP1's player can drop nested mod-defined types from JsonUtility
        // even when the same data round-trips in the editor. Keep the file
        // flat and pass independent value snapshots to the renderers.
        public bool photoLut,photoGrain,photoBloom,photoFlare;
        public bool flightLut,flightGrain,flightBloom,flightFlare;
        public int photoPalette,flightPalette;
        public float photoMix,photoNoise,photoGlow,photoGhosts;
        public float flightMix,flightNoise,flightGlow,flightGhosts;

        public Options() { photoFilm=flightFilm=FilmSettings.Defaults; }

        internal FilmSettings photoFilm
        {
            get { return new FilmSettings {
                lut=photoLut,grain=photoGrain,bloom=photoBloom,flare=photoFlare,palette=photoPalette,
                mix=photoMix,noise=photoNoise,glow=photoGlow,ghosts=photoGhosts }; }
            set
            {
                photoLut=value.lut;photoGrain=value.grain;photoBloom=value.bloom;photoFlare=value.flare;
                photoPalette=value.palette;photoMix=value.mix;photoNoise=value.noise;
                photoGlow=value.glow;photoGhosts=value.ghosts;
            }
        }

        internal FilmSettings flightFilm
        {
            get { return new FilmSettings {
                lut=flightLut,grain=flightGrain,bloom=flightBloom,flare=flightFlare,palette=flightPalette,
                mix=flightMix,noise=flightNoise,glow=flightGlow,ghosts=flightGhosts }; }
            set
            {
                flightLut=value.lut;flightGrain=value.grain;flightBloom=value.bloom;flightFlare=value.flare;
                flightPalette=value.palette;flightMix=value.mix;flightNoise=value.noise;
                flightGlow=value.glow;flightGhosts=value.ghosts;
            }
        }

        internal bool DrawFilm(bool flight)
        {
            var settings=flight?flightFilm:photoFilm;
            if(!settings.Draw(true,true))return false;
            if(flight)flightFilm=settings;else photoFilm=settings;
            return true;
        }

        static float Safe(float value, float fallback, float max)
        {
            return float.IsNaN(value) || float.IsInfinity(value) ? fallback : Mathf.Clamp(value,0,max);
        }
        internal static Options Defaults(bool separate,string trial)
        {
            bool ultra=trial=="Ultra11" || trial=="Ultra12";
            return new Options { enabled=separate && trial!="Stock", quality=ultra?3:2, hardware=trial=="Ultra12" };
        }

        // All option fields are values. Preserve unrelated knobs, including
        // the user's aircraft finish, VR settings and upscaler quality.
        internal Options Preset(int level)
        {
            if(level<0 || level>2)throw new ArgumentOutOfRangeException(nameof(level));
            var value=(Options)MemberwiseClone();
            value.upscaler=0;
            value.enabled=value.vanillaEnhanced=level!=0;
            value.hardware=value.surfaceReflections=level==2;
            if(value.enabled)
            {
                value.indirect=value.live=value.materials=true;
                value.quality=level==2 ? 3 : 2;
            }
            return value;
        }

        internal static Options Load(string path,string legacy,out bool preserve)
        {
            preserve=false;
            try {return Read(path,legacy);}
            catch(Exception e)
            {
                preserve=true;
                Debug.LogWarning("[SPGraphics] Cannot read graphics settings. Using defaults and preserving the file. "+e.Message);
                return Defaults(legacy==null,"");
            }
        }

        internal static Options Read(string path, string legacy)
        {
            bool migrate=legacy!=null && !File.Exists(path) && File.Exists(legacy);
            var result=migrate ? new Options { enabled=true, hardware=true, quality=3, shafts=0 } : Defaults(legacy==null,"");
            string source=migrate ? legacy : path;
            if(File.Exists(source))
            {
                string json=File.ReadAllText(source).Trim();
                if(json.Length<2 || json[0]!='{' || json[json.Length-1]!='}')
                    throw new InvalidDataException("Expected a JSON object");
                JsonUtility.FromJsonOverwrite(json,result);
            }
            result.aerial=Safe(result.aerial,100,150);
            result.shafts=Safe(result.shafts,0,150);
            result.bounce=Safe(result.bounce,100,150);
            result.occlusion=Safe(result.occlusion,65,100);
            result.shade=Safe(result.shade,65,100);
            result.lampPower=Safe(result.lampPower,100,150);
            result.nightDepth=Safe(result.nightDepth,100,100);
            result.cabinPower=Safe(result.cabinPower,100,150);
            result.spill=Safe(result.spill,50,100);
            result.quality=Mathf.Clamp(result.quality,1,3);
            var photo=result.photoFilm;
            var flight=result.flightFilm;
            photo.Clamp();
            flight.Clamp();
            result.photoFilm=photo;
            result.flightFilm=flight;
            if(result.upscaler<0 || result.upscaler>4)result.upscaler=0;
            result.preset=Mathf.Clamp(result.preset,0,2);
            result.vrPreset=Mathf.Clamp(result.vrPreset,0,2);
            result.vrOutput=Mathf.Clamp(result.vrOutput,0,StereoWorld.Outputs.Length-1);
            if(result.vrRaster<0 || result.vrRaster>=DirectWorld.Scales.Length)result.vrRaster=0;
            return result;
        }
    }
    Options options=new Options(),beforePreset;
    static readonly string[] tiers={"Fast","High","Ultra"};
    string config;
    bool advanced, conflict, preserveConfig;
    float saveAt=-1;
    internal bool Enabled { get { return Ready; } }
    internal string DesktopStatus
    {
        get
        {
            if(conflict || failed || !baseLight)return "Unavailable";
            if(!Ready)return "Original";
            if(terrain.Failed)return "Terrain error";
            if(terrain.dxr.Active)return "DXR";
            if(terrain.Active)return "Heightfield";
            return AirActive?"Air / contacts":"Core idle";
        }
    }
    internal void ToggleEnhanced()
    {
        if(ViewDistance.Trial.Length!=0)return;
        if(!baseLight || conflict || !isActiveAndEnabled)return;
        if(failed){RetryLighting();return;}
        options.enabled=!options.enabled;
        if(options.enabled)RetryLighting();
        saveAt=Time.realtimeSinceStartup+.4f;
    }
    // Only a user retry or leaving the level clears a persistent fault.
    // An unavailable device must not cause an exception loop every frame.
    bool enteredLevel;
    void RetryLighting()
    {
        failed=false;
        nearContactFailed=false;
        terrain.ResetFailure();
        ResetContentFailure();
    }
    void ResetContentFailure()
    {
        airport.ResetFailure();
        sites.ResetFailure();
        cockpit.ResetFailure();
        effects.ResetFailure();
        airframe.ResetFailure();
    }
    internal int LayoutKey
    {
        get
        {
            return (options.enabled?1:0) | (options.indirect?2:0) | (options.hardware?4:0) |
                   (advanced?8:0) | (panelWaterLinked?16:0) | (WindsLinked?32:0) |
                   (options.desktopSliced?64:0) | (options.contacts?128:0) | (options.airportLights?256:0) |
                   (options.upscaler<<9) | (options.denoise?1<<12:0) | (options.instruments || options.labelGlow?1<<13:0) |
                   (options.runwayLights?1<<14:0) | (options.runwayShadows?1<<15:0) | (options.aircraftPbr?1<<16:0) |
                   (options.naval?1<<17:0) | (options.live?1<<18:0) | (terrain.dxr.LiveActive?1<<19:0) |
                   (terrain.Active?1<<20:0) | (airport.RayLamps>0?1<<21:0) | (failed?1<<22:0) |
                   (reconstruction && reconstruction.Fallback!=null?1<<23:0) |
                   (options.vrSliced?1<<24:0) | (options.vrDlss?1<<25:0) | (options.vrRays?1<<26:0) |
                   (GameUi.HmdActive?1<<27:0) | (reconstruction && reconstruction.external?1<<28:0) |
                   (options.vanillaEnhanced?1<<29:0) | (options.surfaceReflections?1<<30:0) |
                   (terrain.Failed?int.MinValue:0);
        }
    }
    internal int ProviderLayout
    {
        get
        {
            var pack=packs.Preview(options.vanillaEnhanced);
            int rows=(aircraftFold?1<<14:0) | (airportFold?1<<15:0) | (worldFold?1<<16:0) | (contactFold?1<<17:0) |
                (packs.HasDefault?1:0) | (packs.HasOverride?2:0) | (terrain.dxr.SurfaceFailed?4:0) |
                (reconstruction && reconstruction.VrRetry?8:0) | (olderTides?16:0) |
                (terrain.dxr.NearSurfaceFailed?8192:0) | (filmFold?1<<18:0) |
                (options.flightLut?1<<19:0) | (options.flightGrain?1<<20:0) |
                (options.flightBloom?1<<21:0) | (options.flightFlare?1<<22:0) |
                (options.flightPalette==0?1<<23:0) | (options.unifiedPT?1<<24:0);
            if(pack==null)return rows;
            // A provider can replace its manifest without changing owner.
            return rows | (pack.useAircraft?32:0) | (pack.useEffects?64:0) | (pack.useAirport?128:0) |
                (pack.useSites?256:0) | (pack.useTerrain?512:0) | (pack.Sky.aerial>0?1024:0) |
                (pack.Sky.shafts>0?2048:0) | (pack.Sky.night>0?4096:0);
        }
    }
    internal void ResetOptions()
    {
        if(conflict)return;
        beforePreset=null;
        options=Options.Defaults(ViewDistance.Separate,ViewDistance.Trial);
        advanced=false;
        Save();
    }
    internal void LoadOptions()
    {
        if(config==null || conflict)return;
        beforePreset=null;
        saveAt=-1;
        preserveConfig=false;
        options=ViewDistance.Trial.Length!=0 ? Options.Defaults(true,ViewDistance.Trial) :
            Options.Load(config,ViewDistance.Separate ? null : Path.Combine(Application.persistentDataPath,"SPGraphics","settings.json"),out preserveConfig);
    }

    void Awake()
    {
        if(instance && instance!=this) { Destroy(this); return; }
        instance=this;
        if(!transform.parent)DontDestroyOnLoad(gameObject);
    }

    void Start()
    {
        reconstruction=GetComponent<SPGReconstruction>();
        // A 0.x development package has a separate static singleton. Only one
        // assembly may own the camera passes and the Tides lighting buffers.
        foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if(assembly==typeof(SPGraphics).Assembly || assembly.IsDynamic)continue;
            if(assembly.GetType("SPGraphics",false)==null)continue;
            conflict=true;
            Debug.LogWarning("[ViewDistance] Separate graphics package detected. Integrated renderer inactive.");
            return;
        }
        config=Path.Combine(Application.persistentDataPath,ViewDistance.Separate?"SPGraphics":"ViewDistance","graphics.json");
        LoadOptions();
        scene=new StockScene();
        packs.Load(defaultPack,defaultPaving,defaultBasalt);
        if(defaultStudio)studio=PhotoStudio.Read(defaultStudio.text);
        if(ViewDistance.Separate)Debug.Log("[SPGraphics] Standalone enabled="+options.enabled+" quality="+options.quality+" hardware="+options.hardware);
        if(!lighting || !lighting.isSupported)
        {
            Debug.LogWarning("[ViewDistance] Unsupported graphics shaders");
            return;
        }
        baseLight=new Material(lighting) { hideFlags=HideFlags.HideAndDontSave };
        terrain.nearLighting=lighting;
        if(atmosphere && atmosphere.isSupported)air=new Material(atmosphere) { hideFlags=HideFlags.HideAndDontSave };
        terrain.dxr.Configure(rays,hit,sunRays,waterRays,reflectionRays);
        terrain.dxr.ConfigureSurfaces(surfaceRays,nearSurfaceRays,surfaceComposite);
        terrain.dxr.unifiedRays=unifiedRays;
        terrain.dxr.nearUnifiedRays=nearUnifiedRays;
        terrain.dxr.pathFilter=lighting;
        terrain.dxr.materialRays=materialRays;
        terrain.dxr.photo=photo;
        terrain.dxr.airfield=airport;
        Debug.Log("[ViewDistance] "+Version+" device="+SystemInfo.graphicsDeviceType+" hardware="+terrain.dxr.Available+
            " defaultPack="+packs.HasDefault+" surfaceReflections="+options.surfaceReflections);
    }

    bool resolved;
    void Resolve()
    {
        var tides=GameUi.FindType("WutheringTides");
        var winds=GameUi.FindType("WutheringWinds");
        olderTides=tides!=null && tides.GetProperty("SupportsGraphicsV1")==null;
        var method=winds?.GetMethod("SuppliesAtmosphereV1");
        cloudAir=method==null ? null : Delegate.CreateDelegate(typeof(Func<Camera,bool>),method,false) as Func<Camera,bool>;
        olderWinds=winds!=null && cloudAir==null;
        ConnectWeather(winds);
        resolved=true;
    }

    internal Material vrSea,vrFilter;
    internal Renderer vrWater;
    internal StockScene vrScene { get { return scene; } }
    internal int vrWaterFrame=-1;
    internal TerrainLighting CreateVrLighting()
    {
        var item=new TerrainLighting();
        item.dxr.Configure(rays,hit,sunRays,waterRays,reflectionRays);
        item.dxr.denoiser=baseLight;
        item.dxr.temporal=false;
        vrFilter=baseLight;
        return item;
    }

    internal void DrawVrSettings()
    {
        if(!reconstruction || !reconstructionReady || reconstruction.external ||
            SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D12)return;
        Ui.Label("DX12 VR  /  Experimental");
        bool change=Ui.Toggle(ref options.vrDlss,"VR DLSS Super Resolution");
        Ui.Label("VR upscaling may not improve FPS.");
        change|=Ui.Toggle(ref options.vrSliced,"Spread aircraft reflections over frames");
        if(options.vrSliced)
        {
            change|=Ui.Toggle(ref options.vrTogether,"Capture all six faces together");
            Ui.Label(options.vrTogether?"Less lag, periodic cost spikes.":"Lowest peak cost. Moving reflections can lag or split.");
        }
        if(options.vrDlss)
        {
            change|=Ui.Choice("VR preset",ref options.vrPreset,SPGReconstruction.Presets);
            change|=Ui.Choice("World output",ref options.vrOutput,StereoWorld.Outputs);
        }
        change|=Ui.Toggle(ref options.vrRays,"VR DXR lighting and water");
        if(options.vrDlss)
            change|=Ui.Toggle(ref options.vrDirect,"DLSS on XR camera (experimental)");
        if(!options.vrDlss && !options.vrRays)
            change|=Ui.Choice("World scale (linear)",ref options.vrRaster,DirectWorld.Scales);
        Ui.Label(reconstruction.VrStatus);
        if(reconstruction.VrRetry)
        {
            Ui.Label("Turn off VR DLSS and VR DXR.");
            Ui.Label("Set World scale to Native to retry.");
        }
        if(change)saveAt=Time.realtimeSinceStartup+.4f;
    }

    // No direct CLR dependency between mods. Tides calls this in Update
    // before syncing its reflection material. LateUpdate supplies stock frames.
    public static object SubmitWaterV1(Camera cam, Material surface, Renderer water, Vector4[] packet)
    {
        var host=instance;
        if(!host || GraphicsSettings.currentRenderPipeline)return null;
        if(GameUi.HmdActive)
        {
            if(cam && cam.stereoEnabled && surface && water && packet!=null && packet.Length==7 &&
                packet[0].x==3 && packet[0].w>0 && packet[1].w>0)
            {
                host.vrSea=surface;host.vrWater=water;
                host.vrWaterFrame=Time.frameCount;
            }
            else {host.vrWaterFrame=-1;host.vrSea=null;host.vrWater=null;}
            return null;
        }
        if(!host.Ready)return null;
        if(!cam || packet==null)
        {
            host.waterFrame=-1;
            host.waterCamera=null;
            host.terrain.Release();
            return null;
        }
        if(packet.Length!=7 || !surface || !water || cam.stereoEnabled || GameUi.HmdActive)return null;
        try
        {
            host.SelectContent();
            var profile=host.waterSettings;
            profile.Read(packet);
            var sun=new LightingSun { SunDirection=packet[5], Daylight=packet[5].w, SunVisibility=packet[6].x };
            host.terrain.dxr.denoiser=host.options.denoise?host.baseLight:null;
            host.terrain.dxr.temporal=host.options.temporal;
            host.waterOrigin=packet[4];
            // A provider may move the origin, switch daylight or rebuild the
            // airport before LateUpdate. Bind that same state to DXR now.
            if(host.Content!=null && GameUi.InLevel && !GameUi.InDesigner && cam.isActiveAndEnabled &&
                !cam.orthographic && cam.cullingMask!=0 && cam.gameObject.scene.name!="Transition")
            {
                host.airport.SetLighting(host,host.options,host.airframe.Focus,host.terrain.dxr,profile);
                host.UpdateSites(cam,host.waterOrigin,sun);
                host.waterSitesFrame=Time.frameCount;
            }
            host.terrain.dxr.unifiedRequested=host.options.unifiedPT && profile.LiveGI && profile.RayQuality>0;
            host.terrain.dxr.ReflectSurfaces=host.options.surfaceReflections || host.terrain.dxr.unifiedRequested;
            host.terrain.Update(cam,packet[4].w,packet[4],sun,profile,surface,water);
            host.waterCamera=cam;
            host.waterFrame=Time.frameCount;
            host.currentSun=sun;
            host.altitude=cam.transform.position.y-packet[4].w;
            host.seaHeight=packet[4].w;
            return host.terrain;
        }
        catch(Exception e) { host.Fail(e); return null; }
    }

    public static int LightingStatusV1() { return instance ? instance.terrain.Status() : 0; }

    void SelectContent()
    {
        var next=packs.Select(options.vanillaEnhanced);
        if(Content==next)return;
        // Restore the old owner's materials before collecting a fresh scene.
        // A changed pack invalidates the cached terrain atlas and RT materials.
        StopFrame();
        ResetContentFailure();
        Content=next;
    }

    void UpdateSites(Camera cam,Vector3 offset,LightingSun sun)
    {
        frameOrigin=offset;
        originFrame=Time.frameCount;
        if(Content==null)return;
        sites.Update(this,cam,offset,sun,options);
        airport.Update(this,cam,offset,sun,options.airportPbr,options.airportLights,options.lampPower*0.01f);
        housings.Clear();
        if(options.surfaceReflections && terrain.dxr.Available)
        {
            sites.AppendHousings(housings);
            if(airport.Housing)housings.Add(airport.Housing);
        }
        terrain.dxr.SetFixtures(housings,cam.cullingMask);
    }

    void LateUpdate()
    {
        if(saveAt>=0 && Time.realtimeSinceStartup>=saveAt)Save();
        UpdatePhoto();
        bool level=GameUi.InLevel;
        if(!Ready || !level || GameUi.InDesigner || GameUi.HmdActive)
        {
            StopFrame();
            if(enteredLevel && !level){enteredLevel=false;RetryLighting();}
            return;
        }
        enteredLevel=true;
        try
        {
            if(!resolved)Resolve();
            if(!WaterLinked)SelectContent();
            Camera cam=WaterLinked ? waterCamera : GameUi.ActiveMainCamera;
            if(!cam || !cam.isActiveAndEnabled || cam.stereoEnabled || cam.orthographic ||
               cam.cullingMask==0 || cam.gameObject.scene.name=="Transition" || GraphicsSettings.currentRenderPipeline)
            {
                StopFrame();
                return;
            }
            WindsLinked=olderWinds || (cloudAir!=null && cloudAir(cam));
            scene.ApplyWater(Content,WaterLinked || olderTides);
            if(Content!=null)
            {
                airframe.Update(this,options.aircraftPbr);
                airport.SetLighting(this,options,airframe.Focus,terrain.dxr,WaterLinked?waterSettings:stock);
            }
            if(!WaterLinked)
            {
                Vector3 offset;
                float sea;
                if(!scene.Read(out offset,out sea,out currentSun)) { StopFrame(); return; }
                altitude=cam.transform.position.y-sea;
                seaHeight=sea;
                UpdateSites(cam,offset,currentSun);
                stock.RayQuality=options.indirect ? options.quality : 0;
                stock.PreferDXR=options.hardware;
                stock.WorldSun=WindsLinked || (Content!=null && options.aerial>0 && Content.Sky.aerial>0);
                stock.LiveGI=options.live || options.unifiedPT;
                stock.SecondBounce=options.second;
                terrain.dxr.denoiser=options.denoise?baseLight:null;
                terrain.dxr.temporal=options.temporal;
                stock.MaterialGI=options.materials;
                stock.RayBounce=options.bounce;
                stock.RayOcclusion=options.occlusion;
                terrain.dxr.unifiedRequested=options.unifiedPT && options.indirect;
                terrain.dxr.ReflectSurfaces=options.surfaceReflections || terrain.dxr.unifiedRequested;
                if(olderTides)terrain.Release();
                else terrain.Update(cam,sea,offset,currentSun,stock,baseLight,null);
            }
            else
            {
                // The provider already supplied a valid sun and origin. An
                // unavailable stock sky must not tear down that same site.
                if(!scene.ReadOrigin(out var offset))offset=waterOrigin;
                if(waterSitesFrame!=Time.frameCount || !waterOrigin.Equals(offset))
                    UpdateSites(cam,offset,currentSun);
            }
            terrain.dxr.UpdateGlass(this,cam,options.flightGlass && !olderTides &&
                (WaterLinked?waterSettings.PreferDXR:options.hardware));
            bool contacts=!WaterLinked && !olderTides && options.contacts && (options.shade>0 || options.spill>0)
                && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf);
            bool rock=Content!=null && (options.groundDetail || options.cliffDetail) && basalt && FindCliff(cam);
            bool sky=Content!=null && !WindsLinked &&
                (options.aerial*Content.Sky.aerial>0 || options.shafts*Content.Sky.shafts>0);
            if(air && (rock || sky || (contacts && !WindsLinked)))AttachAir(cam,contacts && !WindsLinked,rock,sky);
            else DetachAir();
            if(Content!=null)
            {
                if(options.wheelContacts)airframe.UpdateContacts(this,cam,sites);
                if(air)UpdateNight(cam,currentSun.Daylight,options.nightDepth*Content.Sky.night);
                cockpit.Update(this,cam,options,currentSun);
                effects.Update(this,cam,airframe.Root,options);
            }
            waves.Update(WaterLinked?cam:null,terrain,lighting,lampRays);
            panelWaterLinked=WaterLinked;
            panelWaterCapture=panelWaterLinked && waves.Current(cam);
            film.Update(cam,options.flightFilm,cinematic,flightSources,currentSun,terrain.dxr.reconstruction,nightPass);
        }
        catch(Exception e) { Fail(e); }
    }

    // TOD's light direction follows the moon after sunset; the daylight
    // factor still tracks the solar zenith in overcast weather.
    internal static float NightWeight(float daylight,float percent)
    {
        float t=Mathf.InverseLerp(0.70f,0.025f,daylight);
        return Mathf.SmoothStep(0,1,t)*Mathf.Clamp01(percent*0.01f);
    }

    void UpdateNight(Camera cam,float daylight,float percent)
    {
        float weight=NightWeight(daylight,percent);
        if(!(weight>0.0001f)){DetachNight();return;}
        // SP1 composites the world, optional upscale output and near camera
        // before Beautify. Applying exposure before its contrast curve clips
        // the shadow range. The separate overlay cameras render afterwards.
        air.SetFloat("_NightWeight",weight);
        if(nightWorld==cam && nightCamera && nightCamera.isActiveAndEnabled && !nightCamera.stereoEnabled &&
           nightHdr==nightCamera.allowHDR && Time.realtimeSinceStartup<nextNightLookup)return;
        DetachNight();
        // Camera.main may be the world camera. Only scan on a scene/camera
        // change, or occasionally while waiting for the effects camera.
        nightWorld=cam;
        nightCamera=cam;
        nextNightLookup=Time.realtimeSinceStartup+2;
        foreach(var candidate in Camera.allCameras)
        {
            if(candidate.stereoEnabled || candidate.depth<=cam.depth || candidate.targetDisplay!=cam.targetDisplay)continue;
            string name=candidate.name;
            if(name=="ImageEffectsCamera")
            {
                nightCamera=candidate;
                nextNightLookup=float.PositiveInfinity;
                break;
            }
            if(name=="SPUpscale Output")nightCamera=candidate;
        }
        nightHdr=nightCamera.allowHDR;
        nightPass=new CommandBuffer {name="SPGraphics / Night exposure"};
        nightPass.GetTemporaryRT(NightBuffer,-1,-1,0,FilterMode.Point,
            nightHdr?RenderTextureFormat.DefaultHDR:RenderTextureFormat.Default);
        nightPass.Blit(BuiltinRenderTextureType.CameraTarget,NightBuffer);
        nightPass.Blit(NightBuffer,BuiltinRenderTextureType.CameraTarget,air,4);
        nightPass.ReleaseTemporaryRT(NightBuffer);
        nightCamera.AddCommandBuffer(NightStage,nightPass);
    }
    void DetachNight()
    {
        if(nightPass==null)return;
        if(nightCamera)nightCamera.RemoveCommandBuffer(NightStage,nightPass);
        nightPass.Release();
        nightPass=null;
        nightCamera=null;
        nightWorld=null;
    }

    bool FindCliff(Camera cam)
    {
        if(Time.realtimeSinceStartup>=findLand)
        {
            findLand=Time.realtimeSinceStartup+1.5f;
            cliff=null;
            foreach(var t in Terrain.activeTerrains)
            {
                if(!t || !t.terrainData)continue;
                Vector3 p=cam.transform.position-t.transform.position;
                Vector3 size=t.terrainData.size;
                if(p.x>=0 && p.x<size.x && p.z>=0 && p.z<size.z && Content.Ground(t,out icy,out sandy))
                {
                    cliff=t;
                    break;
                }
            }
        }
        return cliff && cliff.isActiveAndEnabled && cliff.terrainData && cliff.terrainData.heightmapTexture;
    }
    bool skyActive,icy,sandy;
    static void RecordContacts(CommandBuffer pass,Material material)
    {
        pass.GetTemporaryRT(ContactBuffer,-2,-2,0,FilterMode.Point,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
        pass.GetTemporaryRT(SourceBuffer,-2,-2,0,FilterMode.Bilinear,RenderTextureFormat.Default);
        pass.Blit(BuiltinRenderTextureType.CurrentActive,SourceBuffer);
        pass.Blit(SourceBuffer,ContactBuffer,material,1);
        pass.ReleaseTemporaryRT(SourceBuffer);
        pass.Blit(ContactBuffer,BuiltinRenderTextureType.CameraTarget,material,2);
        pass.ReleaseTemporaryRT(ContactBuffer);
    }

    // CameraPlane keeps the finished world colour and clears only depth.
    // Run contacts after its own opaque lighting, without replaying air or cliffs.
    void BindNearContacts(Camera world)
    {
        if(nearContactFailed)return;
        try
        {
            BindContactPair(world,FlightCameraPair.FindPlane(world));
        }
        catch(Exception e)
        {
            nearContactFailed=true;
            DetachNearContacts();
            Debug.LogWarning("[SPGraphics] Near contact lighting disabled. "+e.Message);
        }
    }

    void BindContactPair(Camera world,Camera plane)
    {
        if(!FlightCameraPair.Lighting(world,plane))
        {
            DetachNearContacts();
            return;
        }
        if(nearContactCamera!=plane || nearContactPass==null || !nearContactMaterial)
        {
            DetachNearContacts();
            nearContactCamera=plane;
            nearContactMaterial=new Material(atmosphere) { hideFlags=HideFlags.HideAndDontSave };
            nearContactPass=new CommandBuffer { name="SPGraphics / Near contact lighting" };
            RecordContacts(nearContactPass,nearContactMaterial);
            plane.AddCommandBuffer(AirStage,nearContactPass);
        }
        nearContactDepth.Require(plane,DepthTextureMode.Depth);
    }

    void DetachNearContacts()
    {
        if(nearContactPass!=null)
        {
            if(nearContactCamera)nearContactCamera.RemoveCommandBuffer(AirStage,nearContactPass);
            nearContactPass.Release();
            nearContactPass=null;
        }
        nearContactDepth.Release();
        if(nearContactMaterial)TerrainLighting.ReleaseResource(nearContactMaterial);
        nearContactMaterial=null;
        nearContactCamera=null;
    }

    void AttachAir(Camera cam,bool contacts,bool rock,bool sky)
    {
        if(cam!=airCamera || contactActive!=contacts || cliffActive!=rock || skyActive!=sky)
        {
            DetachAir();
            airCamera=cam;
            skyActive=sky;
            airPass=new CommandBuffer { name="SPGraphics / Aerial perspective" };
            contactActive=contacts;
            cliffActive=rock;
            if(rock)airPass.Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CameraTarget,air,3);
            if(contacts)RecordContacts(airPass,air);
            if(skyActive)airPass.Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CameraTarget,air,0);
            cam.AddCommandBuffer(AirStage,airPass);
            if(reconstruction && reconstruction.pass!=null)reconstruction.pass.AfterAirAttached(cam);
            Camera.onPreRender+=PrepareAir;
        }
        airDepth.Require(cam,DepthTextureMode.Depth);
        if(contacts)BindNearContacts(cam);
    }

    void PrepareAir(Camera cam)
    {
        bool near=cam==nearContactCamera;
        var material=near ? nearContactMaterial : air;
        if(!material || (!near && cam!=airCamera))return;
        var p=cam.projectionMatrix;
        var x=cam.transform.right/p.m00;
        var y=cam.transform.up/p.m11;
        material.SetVector("_AirX",x);
        material.SetVector("_AirY",y);
        material.SetVector("_AirZ",cam.transform.forward+x*p.m02+y*p.m12);
        material.SetVector("_Pixels",new Vector4(1f/cam.pixelWidth,1f/cam.pixelHeight,cam.pixelWidth/2,cam.pixelHeight/2));
        material.SetVector("_Contact",new Vector4(options.shade*.01f,options.spill*.01f,
            options.quality==1?6:options.quality==2?10:16,cam.pixelHeight*0.5f*p.m11));
        if(near)return;
        Vector3 sun=currentSun.SunDirection;
        air.SetVector("_Sun",sun);
        if(cliffActive)PrepareGround(cam);
        if(!skyActive || Content==null)return;
        var uv=cam.WorldToViewportPoint(cam.transform.position+sun*1000f);
        float strength=uv.z>0 && sun.y>0 ? options.shafts*Content.Sky.shafts*0.01f*currentSun.SunVisibility : 0;
        air.SetVector("_Shafts",new Vector4(uv.x,uv.y,strength,cam.aspect));
        air.SetVector("_LightGrid",new Vector4(0,0,0,altitude));
        air.SetVector("_WWOptics",new Vector4(0,options.aerial*Content.Sky.aerial*0.01f,currentSun.Daylight,0));
    }

    void PrepareGround(Camera cam)
    {
        if(cliff && cliff.terrainData)
        {
            var relative=cam.transform.position-cliff.transform.position;
            var bounds=cliff.terrainData.size;
            if(relative.x<0 || relative.z<0 || relative.x>=bounds.x || relative.z>=bounds.z)
            {
                findLand=0;
                if(!FindCliff(cam)){air.SetVector("_Earth",Vector4.zero);return;}
            }
            var data=cliff.terrainData;
            var size=data.size;
            float texel=1f/data.heightmapResolution;
            var eye=cam.transform.position-cliff.transform.position;
            air.SetVector("_LandEye",eye);
            air.SetVector("_LandBounds",new Vector4(0,0,1/size.x,1/size.z));
            air.SetVector("_LandScale",new Vector4(0,size.y*(65535f/32766f),1-texel,texel*0.5f));
            air.SetTexture("_Stone",basalt);
            air.SetTexture("_Grit",paving);
            air.SetVector("_Earth",new Vector4(options.groundDetail?1:0, options.cliffDetail?1:0, icy?1:sandy?2:0,cliff.transform.position.y-seaHeight));
            air.SetTexture("_LandHeight",data.heightmapTexture);
        }
        else air.SetVector("_Earth",Vector4.zero);
    }

    void DetachAir()
    {
        DetachNearContacts();
        if(airPass==null)return;
        Camera.onPreRender-=PrepareAir;
        if(airCamera)
        {
            airCamera.RemoveCommandBuffer(AirStage,airPass);
        }
        airDepth.Release();
        airPass.Release();
        if(air && cliffActive)
        {
            air.SetTexture("_Stone",null);
            air.SetTexture("_Grit",null);
            air.SetTexture("_LandHeight",null);
        }
        contactActive=false;
        airPass=null;
        airCamera=null;
    }

    void StopFrame()
    {
        if(photo.Busy && !photo.Designer)photo.Cancel();
        // These are independent owners. One stale Unity object must not keep
        // the other command buffers, lights or material overrides attached.
        try { sites.Release(); } catch(Exception e) { cleanup.Failed("sites",e); }
        try { effects.Release(); } catch(Exception e) { cleanup.Failed("effects",e); }
        try { cockpit.Release(); } catch(Exception e) { cleanup.Failed("cockpit",e); }
        try { airframe.Release(); } catch(Exception e) { cleanup.Failed("airframe",e); }
        try { airport.Release(); } catch(Exception e) { cleanup.Failed("airport",e); }
        try { scene?.ReleaseWater(); } catch(Exception e) { cleanup.Failed("water finish",e); }
        Content=null;
        housings.Clear();
        terrain.dxr.SetFixtures(housings,0);
        cliff=null;
        findLand=0;
        try { waves.Dispose(); } catch(Exception e) { cleanup.Failed("water lighting",e); }
        try { terrain.Release(); } catch(Exception e) { cleanup.Failed("terrain lighting",e); }
        try { DetachAir(); } catch(Exception e) { cleanup.Failed("atmosphere",e); }
        try { film.Dispose(); } catch(Exception e) { cleanup.Failed("flight film",e); }
        try { DetachNight(); } catch(Exception e) { cleanup.Failed("night",e); }
        waterFrame=-1;
        waterSitesFrame=-1;
        panelWaterLinked=panelWaterCapture=false;
        waterCamera=null;
        WindsLinked=false;
    }
    void Fail(Exception e)
    {
        failed=true;
        Debug.LogWarning("[ViewDistance] Disabled after error: "+e);
        StopFrame();
    }
    internal void StandDown()
    {
        // A late package conflict is permanent until restart. An ordinary
        // Core lighting toggle still allows registration of a content pack.
        conflict=true;
        enabled=false;
    }
    void OnDisable()
    {
        if(photo.Busy)photo.Cancel();
        designer.Reset(photo,true);
        StopFrame();
        if(saveAt>=0 && instance==this)Save();
    }
    void OnDestroy()
    {
        if(instance==this)instance=null;
        if(baseLight)Destroy(baseLight);
        if(air)Destroy(air);
    }
    void Save()
    {
        saveAt=-1;
        if(config==null || ViewDistance.Trial.Length!=0 || beforePreset!=null)return;
        try
        {
            SPGSettingsFile.Write(config,JsonUtility.ToJson(options,true),preserveConfig);
            preserveConfig=false;
        }
        catch(Exception e) { Debug.LogWarning("[ViewDistance] Cannot save settings: "+e.Message); }
    }

    bool aircraftFold=true, worldFold, airportFold, contactFold;

    bool PresetsAvailable
    {
        get
        {
            return !conflict && !GameUi.HmdActive && !panelWaterLinked && !olderTides &&
                ViewDistance.Trial.Length==0 && !packs.HasOverride && packs.HasDefault &&
                reconstruction && !reconstruction.external && baseLight;
        }
    }

    bool CanUseRays
    {
        get{return SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Direct3D12 &&
            SystemInfo.supportsRayTracing;}
    }

    bool TryPreset(int level)
    {
        if(!PresetsAvailable || (level==2 && !CanUseRays) || level<0 || level>2)return false;
        if(beforePreset==null)
        {
            if(saveAt>=0)Save();
            beforePreset=options;
        }
        options=beforePreset.Preset(level);
        if(options.enabled)RetryLighting();
        return true;
    }

    void EndPreset(bool keep)
    {
        if(beforePreset==null)return;
        var original=beforePreset;
        beforePreset=null;
        saveAt=-1;
        if(keep)Save();
        else
        {
            options=original;
            if(options.enabled)RetryLighting();
        }
    }

    void DrawPresets(int page)
    {
        if(page==1 && PresetsAvailable)
        {
            Ui.Label("Try lighting with Native output");
            GUILayout.BeginHorizontal();
            if(Ui.Button("Core off"))TryPreset(0);
            if(Ui.Button("Enhanced"))TryPreset(1);
            if(CanUseRays && Ui.Button("Ray traced"))TryPreset(2);
            GUILayout.EndHorizontal();
        }
        if(beforePreset==null)return;
        Ui.Label("Temporary graphics settings. Keep to save changes.");
        GUILayout.BeginHorizontal();
        if(Ui.Button("Keep settings"))EndPreset(true);
        if(Ui.Button("Restore previous"))EndPreset(false);
        GUILayout.EndHorizontal();
    }

    internal void DrawSettings(int page)
    {
        if(conflict)
        {
            Ui.Label("Only one graphics package can run at a time.");
            return;
        }
        DrawPresets(page);
        if(page==5){ DrawPhoto();return; }
        bool change=false;
        if(page==3)
        {
            change=DrawOutput();
        }
        else
        {
            if(failed || !baseLight)
            {
                Ui.Label("Core lighting unavailable. Check the log.");
                if(failed && baseLight && Ui.Button("Retry lighting"))RetryLighting();
            }
            else
            {
                if((page==1 || !options.enabled) && Ui.Toggle(ref options.enabled,"Core lighting"))
                {
                    change=true;
                    if(options.enabled)RetryLighting();
                }
                if(!options.enabled)
                    Ui.Label("Core and assets are off. Output and range remain available.");
                else if(page==1)change|=DrawLighting();
                else if(page==2)change|=DrawReflections();
                else if(page==4)change|=DrawAssets();
            }
            // The stock aircraft probe is independent of Core.
            if(page==2)change|=DrawProbeSettings();
        }
        if(change)saveAt=Time.realtimeSinceStartup+0.4f;
    }

    bool DrawOutput()
    {
        bool change=false;
        if(reconstruction && !GameUi.HmdActive)
        {
            if(reconstruction.external)Ui.Label("Upscaling: standalone SPUpscale");
            else
            {
                change|=Ui.Choice("Upscaling",ref options.upscaler,SPGReconstruction.Methods);
                if(options.upscaler!=0)change|=Ui.Choice("Preset",ref options.preset,SPGReconstruction.Presets);
                Ui.Label("World output  /  "+reconstruction.Status);
                if(reconstruction.Fallback!=null)Ui.Label(reconstruction.Fallback);
                if(options.upscaler==3)Ui.Label("RR needs live DXR GI and a separate RR bridge.");
                if(options.upscaler==4)Ui.Label("FSR 3.1 needs DX12 and both plugin DLLs.");
            }
        }
        if(options.upscaler==3 && !panelWaterLinked && (!options.hardware || !options.live || !options.indirect || !options.enabled))
            Ui.Label("Enable Core, hardware rays and Live GI under Lighting.");
        return change;
    }

    bool DrawProbeSettings()
    {
        bool change=false;
        if(reconstruction && !reconstruction.external && !GameUi.HmdActive)
        {
            change|=Ui.Toggle(ref options.desktopSliced,"Spread aircraft reflections over frames");
            if(options.desktopSliced)
            {
                change|=Ui.Toggle(ref options.desktopTogether,"Capture all six faces together");
                Ui.Label(options.desktopTogether?"Less lag, periodic cost spikes.":"Lowest peak cost. Moving reflections can lag or split.");
            }
        }
        return change;
    }

    bool DrawLighting()
    {
        bool change=false;
        if(!air)Ui.Label("Atmosphere and contact lighting unavailable.");
        if(terrain.Failed)
        {
            Ui.Label("Terrain lighting stopped. Check the log.");
            if(Ui.Button("Retry terrain lighting"))terrain.ResetFailure();
        }
        if(panelWaterLinked || olderTides)Ui.Label("Water and lighting: WutheringTides");
        else
        {
            change|=Ui.Toggle(ref options.indirect,"Terrain and building lighting");
            if(Ui.Toggle(ref options.hardware,"Prefer hardware rays (DX12)"))
            {
                change=true;
                if(options.hardware)
                {
                    terrain.ResetFailure();
                    airport.ResetFailure();
                }
            }
            if(options.indirect)
            {
                int tier=options.quality-1;
                if(Ui.Choice("Quality",ref tier,tiers)) { options.quality=tier+1; change=true; }
                if(terrain.Active)
                {
                    if(!terrain.dxr.Active)Ui.Label("Heightfield lighting active");
                    else if(options.live && !terrain.dxr.CanTrace)
                    {
                        Ui.Label("Cached DXR only. Live lighting stopped.");
                        if(Ui.Button("Retry live lighting"))terrain.ResetFailure();
                    }
                    else Ui.Label(terrain.dxr.LiveActive?"Live DXR active":"Cached DXR active");
                }
                else if(!terrain.Failed)Ui.Label(GameUi.InLevel?"Terrain lighting inactive.":"Terrain lighting waits for flight.");
                if(Ui.Fold(ref advanced,"Indirect light and shadows"))
                {
                    if(options.hardware)
                    {
                        change|=Ui.Toggle(ref options.live,"Live GI");
                        change|=Ui.Toggle(ref options.second,"Second diffuse bounce");
                        change|=Ui.Toggle(ref options.materials,"GI surface materials");
                        if(options.surfaceReflections)Ui.Label("RT reflections always read materials.");
                    }
                    change|=Ui.Range("Diffuse light",ref options.bounce,0,150,5,options.bounce.ToString("0")+"%");
                    change|=Ui.Range("Occlusion",ref options.occlusion,0,100,5,options.occlusion.ToString("0")+"%");
                }
            }
        }
        if(Ui.Fold(ref filmFold,"Flight post-processing"))
        {
            if(!FlightFilm.Desktop || GameUi.HmdActive)Ui.Label("Requires desktop DX11 or DX12.");
            else
            {
                change|=options.DrawFilm(true);
                if(film.failed)Ui.Label("Effects stopped. Turn all off to retry.");
                else if(options.flightFilm.Active && !film.output)Ui.Label("Waiting for compatible flight cameras.");
                else if((options.flightFilm.Bloom || options.flightFilm.Flare) && !film.supported)
                    Ui.Label("Waiting for world and aircraft depth.");
            }
        }
        change|=Ui.Toggle(ref options.unifiedPT,"Unified PT (Experimental)");
        if(options.unifiedPT)
        {
            if(terrain.dxr.UnifiedActive)Ui.Label("Unified lighting active. Output settings are unchanged.");
            else if(terrain.dxr.Active && !terrain.dxr.PathPayload)Ui.Label("Ray data check failed. Using regular lighting.");
            else Ui.Label(panelWaterLinked?"Requires Ultra, DXR and Live GI in Tides.":"Requires terrain lighting and desktop DX12 hardware rays.");
        }
        if(!terrain.dxr.UnifiedActive && (terrain.dxr.LiveActive || (!panelWaterLinked && options.hardware && options.indirect && options.live)))
        {
            change|=Ui.Toggle(ref options.denoise,"Denoise live GI");
            if(options.denoise)change|=Ui.Toggle(ref options.temporal,"Accumulate GI across frames");
            if(reconstruction && !reconstruction.external && options.upscaler!=3)
                change|=Ui.Toggle(ref options.guides,"Export DXR guides (experimental)");
        }
        if(!WindsLinked && !panelWaterLinked && !olderTides && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) &&
           Ui.Fold(ref contactFold,"Contact shadows and color bleed"))
        {
            change|=Ui.Toggle(ref options.contacts,"Contact lighting");
            if(options.contacts)
            {
                change|=Ui.Range("Contact shadows",ref options.shade,0,100,5,options.shade.ToString("0")+"%");
                change|=Ui.Range("Color bleed",ref options.spill,0,100,5,options.spill.ToString("0")+"%");
            }
        }
        return change;
    }

    bool DrawReflections()
    {
        bool change=false;
        change|=Ui.Toggle(ref options.surfaceReflections,"Opaque RT reflections");
        if(options.surfaceReflections)
        {
            if(terrain.dxr.SurfaceFailed)
                Ui.Label("RT reflections stopped. Check the log.");
            else if(!terrain.dxr.Available || !terrain.dxr.SurfaceReady)
                Ui.Label("Requires DX12 with supported DXR.");
            else if(olderTides)Ui.Label("Requires an updated WutheringTides.");
            else if(panelWaterLinked && (!waterSettings.PreferDXR || waterSettings.Quality!=3))
                Ui.Label("Select Ultra and DXR in Tides.");
            else if(!panelWaterLinked && !options.hardware)Ui.Label("Enable hardware rays under Lighting.");
            else if(terrain.dxr.SurfaceActive && terrain.dxr.NearSurfaceFailed)
                Ui.Label("World reflections active.");
            else Ui.Label(terrain.dxr.SurfaceActive?"Opaque reflections active.":
                GameUi.InLevel?"Waiting for the DXR scene.":"Reflections wait for flight.");
            if(terrain.dxr.NearSurfaceFailed && !terrain.dxr.SurfaceFailed)
                Ui.Label("Near-camera reflections stopped. Check the log.");
            if((terrain.dxr.SurfaceFailed || terrain.dxr.NearSurfaceFailed) && Ui.Button("Retry RT reflections"))
                terrain.ResetFailure();
        }
        change|=Ui.Toggle(ref options.flightGlass,"Aircraft glass reflections and refraction");
        if(options.flightGlass)
        {
            if(terrain.dxr.GlassFailed)Ui.Label("Glass stopped. Toggle it off and on to retry.");
            else if(!terrain.dxr.CanTrace)Ui.Label("Requires a desktop DX12 flight with hardware rays.");
            else Ui.Label("Tracked aircraft windows   "+terrain.dxr.GlassCount);
        }
        return change;
    }

    bool DrawAssets()
    {
        bool change=false;
        if(packs.HasDefault)change|=Ui.Toggle(ref options.vanillaEnhanced,"Vanilla Enhanced assets");
        var pack=packs.Preview(options.vanillaEnhanced);
        if(packs.HasOverride)Ui.Label("External pack  /  "+pack.Name);
        if(pack==null)
        {
            Ui.Label(packs.HasDefault?"Stock assets active.":"Core only. No content pack installed.");
            return change;
        }
        if((pack.useAircraft || pack.useEffects) && Ui.Fold(ref aircraftFold,"Aircraft and cockpit"))
        {
            if(pack.useEffects)
            {
                change|=Ui.Toggle(ref options.burnerLight,"Afterburner lights");
                change|=Ui.Toggle(ref options.blastLight,"Explosion lights");
            }
            if(pack.useAircraft)
            {
                change|=Ui.Toggle(ref options.aircraftPbr,"Player aircraft PBR paint");
                change|=Ui.Toggle(ref options.wheelContacts,"Landing gear contact shadows");
                change|=Ui.Toggle(ref options.cockpitGlass,"Canopy reflections");
                change|=Ui.Toggle(ref options.instruments,"Cockpit instruments and indicators");
                change|=Ui.Toggle(ref options.labelGlow,"Funky Trees display glow");
                if(options.instruments || options.labelGlow)
                    change|=Ui.Range("Cockpit glow",ref options.cabinPower,0,150,5,options.cabinPower.ToString("0")+"%");
            }
        }
        if((pack.useAirport || pack.useSites) && Ui.Fold(ref airportFold,"Airports and ships"))
        {
            if(pack.useAirport || pack.useSites)
                change|=Ui.Toggle(ref options.airportPbr,"Airport PBR surfaces");
            if(pack.useSites)change|=Ui.Toggle(ref options.naval,"Carrier deck and ship lighting");
            if(pack.useAirport || pack.useSites)
                change|=Ui.Toggle(ref options.airportLights,"Airport night lights");
            if(pack.useAirport && options.airportLights)
            {
                change|=Ui.Toggle(ref options.crossLighting,"Hangar cross lighting");
                change|=Ui.Toggle(ref options.runwayLights,"Nearby runway lights");
                if(options.runwayLights)change|=Ui.Toggle(ref options.runwayShadows,"Runway light shadows");
                if(pack.useAircraft && options.runwayLights && options.runwayShadows && options.aircraftPbr)
                    change|=Ui.Toggle(ref options.panelShield,"Shield cockpit panel");
            }
            if(options.airportLights)
            {
                if(Ui.Toggle(ref options.lampShadows,"Floodlight shadows"))
                {
                    change=true;
                    if(options.lampShadows)airport.ResetFailure();
                }
                if(airport.RayLamps>0)Ui.Label("DXR local shadows: "+airport.RayLamps);
            }
            if(((pack.useAirport || pack.useSites) && options.airportLights) || (pack.useSites && options.naval))
                change|=Ui.Range("Lamp power",ref options.lampPower,0,150,5,options.lampPower.ToString("0")+"%");
        }
        if((pack.useTerrain || pack.Sky.aerial>0 || pack.Sky.shafts>0 || pack.Sky.night>0) &&
           Ui.Fold(ref worldFold,"Terrain and atmosphere"))
        {
            if(WindsLinked)Ui.Label("Atmosphere provided by WutheringWinds.");
            if(pack.useTerrain)
            {
                change|=Ui.Toggle(ref options.groundDetail,"Grass, beaches and snow");
                change|=Ui.Toggle(ref options.cliffDetail,"Rock detail on steep slopes");
            }
            if(!WindsLinked && pack.Sky.aerial>0)
                change|=Ui.Range("Aerial perspective",ref options.aerial,0,150,5,options.aerial.ToString("0")+"%");
            if(!WindsLinked && pack.Sky.shafts>0)
                change|=Ui.Range("Sun shafts",ref options.shafts,0,150,5,options.shafts.ToString("0")+"%");
            if(pack.Sky.night>0)
                change|=Ui.Range("Darker nights",ref options.nightDepth,0,100,5,options.nightDepth.ToString("0")+"%");
        }
        return change;
    }
}

// Both files are local to the mod directory. Commit the new bytes with
// a single same-volume operation and keep unreadable originals intact.
internal static class SPGSettingsFile
{
    internal static void Write(string path,string text,bool preserve)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string id=Guid.NewGuid().ToString("N");
        string temp=path+"."+id+".tmp";
        bool owned=false;
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                owned=true;
                byte[] buffer=new System.Text.UTF8Encoding(false).GetBytes(text);
                stream.Write(buffer,0,buffer.Length);
                stream.Flush(true);
            }
            if(File.Exists(path))File.Replace(temp,path,preserve ? path+"."+id+".bak" : null);
            else File.Move(temp,path);
        }
        finally
        {
            if(owned && File.Exists(temp))File.Delete(temp);
        }
    }
}
