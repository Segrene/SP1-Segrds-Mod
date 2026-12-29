using System;
using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using SgModUi;

// A still owns its camera, light and geometry until the final readback.
// Small captures retain the single dispatch with independent Z slices.
internal sealed partial class PathPhoto
{
    enum Phase { Idle, Queued, Accumulating, Reading, Encoding, Publishing }
    Phase stage;
    internal bool Busy { get { return stage!=Phase.Idle; } }
    internal bool Queued { get { return stage==Phase.Queued; } }
    internal bool Designer { get; private set; }
    internal bool Preview { get; private set; }
    internal Texture2D thumbnail;
    internal string Status { get; private set; }
    internal string Result { get; private set; }
    internal StockScene environment;
    internal int batch=8;
    internal int samplesPerFrame,sequence=71;
    internal int lightSampling;
    internal readonly RayLights lights=new RayLights();
    internal FilmSettings film;
    internal bool glass;
    internal int paneCount;
    DxrTerrain.PaneScene panes;
    internal Shader cinematic;
    internal int visibleSources;
    Color[] sources;
    int sourceOffset,grainSeed;
    internal IDisposable snapshot;
    internal Func<RayTracingAccelerationStructure> build;
    RayTracingAccelerationStructure frozen;
    internal bool Accumulate {get;private set;}
    internal int Completed {get;private set;}
    internal int Frames {get;private set;}
    internal long BufferBytes {get{return target!=null ? (long)target.count*target.stride : 0;}}
    internal string directory;
    internal Color[] linear;
    Camera lens;
    RayTracingShader rays;
    Matrix4x4 view,projection;
    int start,width,height,samples;
    float radius,focus,gain;
    Texture2D sky;
    ComputeBuffer target;
    int slices,step;
    Action<int> submit;
    AsyncGPUReadbackRequest transfer;
    bool reading;
    string pending,output;

    // Bound memory independently of the number of batches.
    internal static int ImageHeight(int size,float aspect)
    {
        return Mathf.RoundToInt(size/Mathf.Max(.1f,aspect));
    }

    internal static bool Fits(int size,float aspect,int count)
    {
        if(size<64 || size>3840 || count<1 || count>256 || (count & (count-1))!=0 ||
            !(aspect>0) || float.IsInfinity(aspect))return false;
        int h=ImageHeight(size,aspect);
        return h>=1 && h<=2160 && size*h<=3840*2160;
    }

    internal void Begin(Camera camera,RayTracingShader shader,StockScene stock,int size,int count,
        float aperture,float distance,float exposure,bool preview=false)
    {
        if(Busy || !camera || !shader || !Fits(size,camera.aspect,count))return;
        lens=camera;
        view=camera.worldToCameraMatrix;
        projection=camera.projectionMatrix;
        rays=shader;
        environment=stock;
        Designer=stock==null;
        Preview=preview;
        start=Time.frameCount;
        width=size;
        height=ImageHeight(size,camera.aspect);
        samples=count;
        Completed=Frames=0;
        Accumulate=!preview && (samplesPerFrame>0 || size>1280 || height>1280 ||
            samples>64 || (long)width*height*samples>20*1024*1024);
        int limit=Mathf.Clamp(8388608/(width*height),1,4);
        step=Accumulate ? Mathf.Clamp(samplesPerFrame>0?samplesPerFrame:limit,1,limit) : Mathf.Clamp(batch,8,16);
        radius=aperture;
        focus=distance;
        gain=Mathf.Pow(2,exposure);
        stage=Phase.Queued;
        Status="Waiting for the camera";
        if(!Preview)Result=null;
    }

    internal void CapturePanes(Shader hit,Transform root)
    {
        paneCount=0;
        if(!glass || !Queued || !root)return;
        panes=new DxrTerrain.PaneScene();
        panes.Capture(hit,root,lens.transform.position,Accumulate || !Designer);
        paneCount=panes.Count;
    }

    internal bool Matches(Camera camera)
    {
        return lens && lens==camera && lens.isActiveAndEnabled && !lens.orthographic &&
            !lens.stereoEnabled && !lens.targetTexture && lens.worldToCameraMatrix==view &&
            lens.projectionMatrix==projection && (Designer || Time.timeScale==0);
    }

    void SkyMap(Func<Vector3,bool,Color> sample)
    {
        const int w=64,h=32;
        sky=new Texture2D(w,h,TextureFormat.RGBAHalf,false,true)
        {
            hideFlags=HideFlags.HideAndDontSave,wrapModeU=TextureWrapMode.Repeat,
            wrapModeV=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear
        };
        var map=new Color[w*h];
        for(int j=0;j<h;j++)
        {
            float a=((j+.5f)/h-.5f)*Mathf.PI, r=Mathf.Cos(a);
            for(int i=0;i<w;i++)
            {
                float b=((i+.5f)/w-.5f)*2*Mathf.PI;
                var dir=new Vector3(r*Mathf.Cos(b),Mathf.Sin(a),r*Mathf.Sin(b));
                map[i+j*w]=sample(dir,false).linear;
            }
        }
        sky.SetPixels(map);
        sky.Apply(false,true);
    }

    static Vector4 With(Vector3 v,float w){return new Vector4(v.x,v.y,v.z,w);}

    internal void Render(RayTracingAccelerationStructure scene,Vector3 eye,Vector4 local,Vector3 x,Vector3 y,
        Vector3 z,float reach,float near,Vector3 sun,Color light,Vector4 fill,Func<Vector3,bool,Color> skySample,
        PhotoStudio studio=null,float floorHeight=0)
    {
        SkyMap(skySample);
        CaptureSea();
        CaptureAtmosphere(scene,eye,local,x,y,z,reach,near);
        lights.Capture(lens.transform.position,!Designer && lightSampling>=0);
        int estimator=lightSampling;
        slices=Accumulate ? 1 : (samples+step-1)/step;
        sourceOffset=film.Flare ? width*height*slices : 0;
        visibleSources=0;
        target=new ComputeBuffer(width*height*slices+(film.Flare?2*(1+RayLights.Limit):0),16);
        float disk=studio!=null ? Mathf.Cos(studio.keyRadius*Mathf.Deg2Rad) : Designer ? .995f : .9999893f;
        Color floor=studio!=null ? studio.floor.linear : Color.black;
        int seed=sequence;
        grainSeed=seed;
        float roughness=studio!=null && floorHeight<-.001f ? studio.roughness : 0;
        submit=first=>
        {
            using(var cb=new CommandBuffer{name="SPGraphics / Still photo"})
            {
                cb.SetRayTracingShaderPass(rays,"WTBounce");
                cb.SetRayTracingAccelerationStructure(rays,"_WTScene",frozen??scene);
                DxrTerrain.PaneScene.Bind(cb,rays,panes,lens.transform.position);
                lights.Bind(cb,rays,estimator);
                BindSea(cb,false);
                cb.SetRayTracingTextureParam(rays,"_PTEnvironment",sky);
                cb.SetRayTracingTextureParam(rays,"_PTAtmosphere",airImage?(Texture)airImage:Texture2D.blackTexture);
                cb.SetRayTracingVectorParam(rays,"_PTEye",With(eye,reach));
                cb.SetRayTracingVectorParam(rays,"_SPGRelativeEye",local);
                cb.SetRayTracingVectorParam(rays,"_PTX",x);
                cb.SetRayTracingVectorParam(rays,"_PTY",y);
                cb.SetRayTracingVectorParam(rays,"_PTZ",With(z,.002f));
                cb.SetRayTracingVectorParam(rays,"_PTLens",new Vector4(radius,focus,Mathf.Max(.001f,near),
                    roughness));
                cb.SetRayTracingVectorParam(rays,"_PTFloor",new Vector4(floor.r,floor.g,floor.b,floorHeight));
                cb.SetRayTracingVectorParam(rays,"_PTSun",With(sun.normalized,disk));
                cb.SetRayTracingVectorParam(rays,"_PTBeam",light*(.5f/(1-disk)));
                cb.SetRayTracingVectorParam(rays,"_PTFill",fill);
                // Z selects a disjoint ordinal range with immutable parameters.
                // Reading and updating the same batch constants between DXR
                // dispatches could replay part of one range on Unity 2022.
                cb.SetRayTracingBufferParam(rays,"_PTSum",target);
                cb.SetRayTracingVectorParam(rays,"_PTBatch",new Vector4(samples,step,4,seed));
                cb.SetRayTracingVectorParam(rays,"_PTProgress",new Vector4(first,Accumulate?1:0,sourceOffset,Atmospheric?1:0));
                cb.DispatchRays(rays,"SPGPhoto",(uint)width,(uint)height,(uint)slices,null);
                Graphics.ExecuteCommandBuffer(cb);
            }
        };
        if(Accumulate || build!=null)
        {
            frozen=scene;
            stage=Phase.Accumulating;
            Status="Preparing a still frame";
            return;
        }
        panes?.Attach(scene);
        Dispatch();
    }

    void Dispatch()
    {
        submit(Completed);
        Frames++;
        Completed=Math.Min(samples,Completed+step*slices);
        if(Completed<samples)
        {
            Status="Accumulating "+Completed+" / "+samples+" samples per pixel";
            return;
        }
        transfer=AsyncGPUReadback.Request(target);
        reading=true;
        stage=Phase.Reading;
        Status="Rendering "+samples+" samples per pixel";
    }

    static byte Encode(float x)
    {
        // Display transform only after normalising the linear sum.
        x=Mathf.Min(x,10000);
        float mapped=(x*(2.51f*x+.03f))/(x*(2.43f*x+.59f)+.14f);
        return (byte)Mathf.RoundToInt(255*Mathf.LinearToGammaSpace(Mathf.Clamp01(mapped)));
    }

    static void ValidatePixel(Color sum,int count,float exposure)
    {
        if(count<1 || !(exposure>0) || float.IsInfinity(exposure) ||
            sum.a!=count || !(sum.r>=0 && sum.g>=0 && sum.b>=0) ||
            float.IsInfinity(sum.r+sum.g+sum.b))throw new InvalidDataException("Invalid path samples");
    }

    internal static Color32 Display(Color sum,int count,float exposure)
    {
        ValidatePixel(sum,count,exposure);
        float k=exposure/count;
        return new Color32(Encode(sum.r*k),Encode(sum.g*k),Encode(sum.b*k),255);
    }

    Color32[] Resolve()
    {
        if(film.Active && (film.Grade || film.Grain || film.Bloom || visibleSources>0))
        {
            for(int i=0;i<linear.Length;i++)ValidatePixel(linear[i],samples,gain);
            using(var pass=new FilmPass(cinematic))
            {
                if(sources!=null)for(int i=0;i<sources.Length;i+=2)pass.Source(sources[i],sources[i+1]);
                return pass.Still(film,linear,width,height,gain/samples,grainSeed);
            }
        }
        var pixels=new Color32[linear.Length];
        for(int i=0;i<linear.Length;i++)pixels[i]=Display(linear[i],samples,gain);
        return pixels;
    }

    void EncodeImage()
    {
        var pixels=Resolve();
        if(Preview)
        {
            ClearPreview();
            thumbnail=new Texture2D(width,height,TextureFormat.RGBA32,false,false)
                {hideFlags=HideFlags.HideAndDontSave,name="SPGraphics designer preview"};
            thumbnail.SetPixels32(pixels);
            thumbnail.Apply(false,false);
            return;
        }
        var png=new Texture2D(width,height,TextureFormat.RGBA32,false,true);
        try
        {
            png.SetPixels32(pixels);
            png.Apply(false,false);
            var data=png.EncodeToPNG();
            if(data==null || data.Length<32)throw new InvalidDataException("Empty PNG");
            string dir=directory ?? Path.Combine(Application.persistentDataPath,"SPGraphics","Photos");
            Directory.CreateDirectory(dir);
            output=Path.Combine(dir,"SPG-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N").Substring(0,6)+".png");
            using(var f=new FileStream(output+".part",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                pending=output+".part";
                f.Write(data,0,data.Length);
            }
        }
        finally {TerrainLighting.ReleaseResource(png);}
    }

    internal void Tick()
    {
        if(!Busy)return;
        try
        {
            if(!Matches(lens)){Cancel();return;}
            if(Queued)
            {
                if(Time.frameCount-start>8)Fail(new TimeoutException("Camera did not render"));
                return;
            }
            if(stage==Phase.Accumulating)
            {
                if(Frames==0)
                {
                    if(build!=null){frozen=build();build=null;}
                    if(paneCount>0)panes.Attach(frozen);
                    else if(snapshot!=null)frozen.Build();
                    if(frozen.GetInstanceCount()==0)throw new InvalidOperationException("Empty photo geometry");
                }
                Dispatch();
                return;
            }
            if(stage==Phase.Reading)
            {
                if(!transfer.done)return;
                reading=false;
                if(transfer.hasError)throw new InvalidOperationException("GPU readback failed");
                var data=transfer.GetData<Color>();
                if(data.Length!=target.count)throw new InvalidDataException("Photo dimensions changed");
                linear=new Color[width*height];
                if(sourceOffset>0)
                {
                    sources=new Color[data.Length-sourceOffset];
                    for(int i=0;i<sources.Length;i+=2)
                    {
                        sources[i]=data[sourceOffset+i];
                        sources[i+1]=data[sourceOffset+i+1];
                        if(sources[i].b>0)visibleSources++;
                    }
                }
                if(slices==1 && sourceOffset==0)data.CopyTo(linear);
                else for(int j=0;j<slices;j++)
                    for(int i=0;i<linear.Length;i++)linear[i]+=data[i+j*linear.Length];
                stage=Phase.Encoding;
                Status="Encoding PNG";
                return;
            }
            if(stage==Phase.Encoding)
            {
                EncodeImage();
                if(Preview)
                {
                    Status="Preview ready";
                    Finish();
                    return;
                }
                stage=Phase.Publishing;
                Status="Finishing PNG";
                return;
            }
            File.Move(pending,output);
            pending=null;
            Result=output;
            Status="Saved "+Path.GetFileName(output);
            Debug.Log("[SPGraphics] Photo "+width+"x"+height+" spp="+samples+" -> "+Result);
            Finish();
        }
        catch(Exception e){Fail(e);}
    }

    internal void ClearPreview()
    {
        TerrainLighting.ReleaseResource(thumbnail);
        thumbnail=null;
    }

    internal void Cancel()
    {
        Status="Capture cancelled";
        Finish();
    }

    internal void Fail(Exception e)
    {
        Status="Capture failed. Check the game log.";
        Debug.LogWarning("[SPGraphics] Photo failed. "+e.Message);
        Finish();
    }

    void Finish()
    {
        stage=Phase.Idle;
        try
        {
            if(reading && !transfer.done)transfer.WaitForCompletion();
            else if(Accumulate && Frames>0 && Completed<samples && target!=null)
                AsyncGPUReadback.Request(target,16,0).WaitForCompletion();
        }
        catch(Exception e){Debug.LogWarning("[SPGraphics] Photo transfer. "+e.Message);}
        reading=false;
        if(pending!=null)
        {
            try {File.Delete(pending);}
            catch(Exception e){Debug.LogWarning("[SPGraphics] Photo cleanup. "+e.Message);}
        }
        output=pending=null;
        linear=null;
        sources=null;
        environment=null;
        lens=null;
        rays=null;
        submit=null;
        ClearAir();
        ClearSea();
        lights.Dispose();
        panes?.Dispose();
        panes=null;
        build=null;
        snapshot?.Dispose();
        snapshot=null;
        frozen=null;
        target?.Release();
        TerrainLighting.ReleaseResource(sky);
        target=null;
        sky=null;
    }
}

internal sealed partial class DxrTerrain
{
    internal PathPhoto photo;

    void SubmitPhoto(Camera camera,Vector3 eye,Vector3 x,Vector3 y,Vector3 z,float extent)
    {
        // Keep failures isolated from the live GI, reflection and guide passes.
        try
        {
            if(!photo.Matches(camera)){photo.Cancel();return;}
            LightingSun sky;
            float sea;
            Vector3 origin;
            if(!photo.environment.Read(out origin,out sea,out sky))throw new InvalidOperationException("No daylight data");
            Color light;
            var sample=photo.environment.Atmosphere(out light);
            foreach(var tile in land)if(tile.used && tile.layers)BindLand(tile.layers,tile.data);
            var near=FlightCameraPair.FindPlane(camera);
            var local=SurfaceEye(camera.transform.position);
            // Register copies outside Unity's render callbacks. The next
            // LateUpdate runs before the live proxies are advanced again.
            if(photo.Accumulate || photo.paneCount>0 || (photo.captureAir && photo.requestAir!=null) ||
                (photo.water!=null && photo.water.Current(camera)))photo.build=()=>SnapshotFlight(local.w!=0);
            photo.Render(sceneGeometry.scene,eye,local,x,y,z,extent,
                near && near.isActiveAndEnabled ? Mathf.Min(near.nearClipPlane,camera.nearClipPlane) : camera.nearClipPlane,
                sky.SunDirection,light,Vector4.zero,sample);
        }
        catch(Exception e){photo.Fail(e);}
    }
}

public sealed partial class SPGraphics
{
    readonly PathPhoto photo=new PathPhoto();
    static readonly string[] photoSpp={"16","32","64","128","256"};
    static readonly string[] photoWidths={"640","960","1280","1920","3840*"};
    int photoLevel,photoSize;
    int PhotoWidth {get{return photoSize==4?3840:photoSize==3?1920:640+320*photoSize;}}
    int PhotoSamples {get{return 16<<photoLevel;}}
    float aperture,focusDistance=16f,photoExposure;

    string PhotoDevice(bool linked=false)
    {
        if(!photoRays || GameUi.HmdActive || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D12 ||
            !SystemInfo.supportsRayTracing || !SystemInfo.supportsAsyncGPUReadback)
            return "Requires desktop DX12 with ray tracing.";
        if(!Ready)return "Enable Core lighting under Lighting.";
        if(!linked && !options.hardware)return "Enable hardware rays under Lighting.";
        return null;
    }

    internal static bool WaterPhotoReady(LightingProfile settings)
    {
        return settings.Quality==LightingProfile.QualityUltra && settings.PreferDXR &&
            settings.RayQuality>0 && settings.LiveGI && settings.MaterialGI;
    }

    string PhotoBlock(Camera cam)
    {
        return FlightPhotoBlock(cam,panelWaterLinked);
    }

    string FlightPhotoBlock(Camera cam,bool linked)
    {
        string reason=PhotoDevice(linked);
        if(reason!=null)return reason;
        if(!GameUi.InLevel || GameUi.InDesigner)return "Open a flight to take a photo.";
        if(linked)
        {
            if(!WaterPhotoReady(waterSettings))
                return "Enable Ultra, DXR, terrain GI, Live GI and materials in Tides.";
        }
        else if(!options.indirect || !options.live || !options.materials)
            return "Enable terrain lighting, Live GI and materials.";
        if(options.upscaler!=0)return "Choose Native under Output before capture.";
        if(!cam || cam.orthographic || cam.stereoEnabled || cam.targetTexture || !terrain.dxr.LiveActive)
            return "Waiting for a live DXR camera.";
        if(Time.timeScale!=0)return "Pause the flight to take a photo.";
        return null;
    }

    void SetPhotoFilm()
    {
        photo.film=options.photoFilm;
        photo.glass=options.photoGlass;
        photo.captureAir=options.photoWeather;
        photo.water=options.photoWater ? waves : null;
        photo.cinematic=cinematic;
    }

    bool StartPhoto()
    {
        var cam=GameUi.ActiveMainCamera;
        if(photo.Busy || PhotoBlock(cam)!=null)return false;
        SetPhotoFilm();
        photo.Begin(cam,photoRays,scene,PhotoWidth,PhotoSamples,aperture,focusDistance,photoExposure);
        try {photo.CapturePanes(hit,options.photoGlass?airframe.PlayerRoot(out _):null);}
        catch(Exception e){photo.Fail(e);}
        return photo.Queued;
    }

    void UpdatePhoto()
    {
        if(designer.enabled || designer.Active)UpdateDesigner();
        if(photo.Designer)return;
        if(!photo.Busy)return;
        var cam=GameUi.ActiveMainCamera;
        if(FlightPhotoBlock(cam,WaterLinked)!=null || !photo.Matches(cam))photo.Cancel();
        else photo.Tick();
    }

    void DrawPhoto()
    {
        Ui.Label("Path tracing   /   Experimental");
        bool editing=GameUi.InDesigner;
        if(editing)
        {
            if(!DrawDesigner())return;
        }
        else Ui.Label("Aircraft and scenery. No HUD.");
        if(photo.Busy && !photo.Preview)
        {
            Ui.Label(photo.Status);
            if(Ui.Button("Cancel capture"))photo.Cancel();
            return;
        }
        var reason=editing ? designer.reason : PhotoBlock(GameUi.ActiveMainCamera);
        var lens=editing ? designer.Camera : GameUi.ActiveMainCamera;
        if(reason==null && lens && !PathPhoto.Fits(PhotoWidth,lens.aspect,PhotoSamples))
            reason="Choose a smaller width for this aspect ratio.";
        GUILayout.BeginHorizontal();
        if(editing && Ui.Button("Refresh preview"))StartDesigner(true);
        if(reason!=null)Ui.Label(reason);
        else if(Ui.Button("Capture PNG   /   "+PhotoWidth+" px wide"))
        {
            if(editing)StartDesigner(false);
            else StartPhoto();
        }
        GUILayout.EndHorizontal();
        Ui.Choice("Width (px)",ref photoSize,photoWidths);
        Ui.Choice("Samples per pixel",ref photoLevel,photoSpp);
        if(photoSize==4)Ui.Label("* 4K is experimental and can take a while.");
        photoExposure=Ui.SliderRow("Exposure",photoExposure,-3,3,photoExposure.ToString("0.0")+" EV");
        aperture=Ui.SliderRow("Lens radius",aperture,0,.15f,(1000*aperture).ToString("0")+" mm");
        if(aperture>0)focusDistance=Ui.SliderRow("Focus",focusDistance,1,100,focusDistance.ToString("0.0")+" m");
        if(photo.Preview && editing && photo.Result!=null)Ui.Label("Saved "+Path.GetFileName(photo.Result));
        else if(!photo.Preview && !string.IsNullOrEmpty(photo.Status))Ui.Label(photo.Status);
        Ui.Label("Saved under SimplePlanes / SPGraphics / Photos");
        Ui.Label("Photographic effects");
        bool weatherChanged=!editing && photo.requestAir!=null &&
            Ui.Toggle(ref options.photoWeather,"Capture clouds and haze (Winds Ultra)");
        if(!editing && panelWaterLinked)
        {
            if(panelWaterCapture)
                weatherChanged|=Ui.Toggle(ref options.photoWater,"Capture water (Tides Ultra)");
            else Ui.Label("Sea capture requires WutheringTides 1.18 Ultra.");
        }
        if(weatherChanged | Ui.Toggle(ref options.photoGlass,"Trace aircraft glass") | options.DrawFilm(false))
        {
            saveAt=Time.realtimeSinceStartup+.4f;
            if(editing)designer.RefreshLook();
        }
    }
}
