using System;
using UnityEngine;
using UnityEngine.NVIDIA;
using UnityEngine.Rendering;
using SgModUi;

// Run after the flight camera, weather, ocean and HUD choose their targets.
[DefaultExecutionOrder(31980)]
public sealed class SPGReconstruction : MonoBehaviour
{
    public Shader inputs, spatial;
    SPGraphics host;
    System.Reflection.PropertyInfo manager,controller;
    GraphicsDevice device;
    internal ReconstructionPass pass;
    internal StereoWorld stereo;
    internal DirectWorld direct;
    internal DirectSR inline;
    readonly AircraftProbe aircraftProbe=new AircraftProbe();
    float playerPoll;
    bool stereoFailed;
    internal bool VrRetry {get{return stereoFailed;}}
    internal string VrStatus {get;private set;}="Native VR";
    Func<Camera,Vector3[],RenderTexture> cloudMotion;
    internal bool external;
    SPGCleanup cleanup;
    volatile bool assembliesChanged;

    void OnEnable()
    {
        AppDomain.CurrentDomain.AssemblyLoad+=AssemblyChanged;
        assembliesChanged=true;
    }

    // AssemblyLoad may be raised by a worker thread. Unity state and the
    // viewport are inspected only on the main thread, before scheduling.
    void AssemblyChanged(object sender,AssemblyLoadEventArgs args){assembliesChanged=true;}

    void CheckViewportOwner(string typeName)
    {
        assembliesChanged=false;
        if(external)return;
        foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if(assembly.IsDynamic)continue;
            try { if(assembly.GetType(typeName,false)==null)continue; }
            catch(Exception ex)
            {
                cleanup.Failed("viewport provider lookup",ex);
                continue;
            }
            external=true;
            Debug.Log("[SPGraphics] Standalone SPUpscale owns the viewport.");
            ReleaseViewport();
            break;
        }
    }
    // 0 is the optional guide producer. 1..4 are the four providers.
    // 5 is the shared camera path, which must not blacklist any provider.
    const int Shared=5;
    readonly float[] retry=new float[Shared+1];
    int selection=-1;
    Exception pendingError;

    void Choose(int value)
    {
        if(selection==value)return;
        selection=value;
        Array.Clear(retry,0,retry.Length);
        lastFallback=-1;
        Fallback=null;
        TemporalBridge.RetryConnection();
    }

    bool Available(int index)
    {
        float deadline=retry[index];
        return deadline==0 || (deadline>0 && Time.realtimeSinceStartup>=deadline);
    }

    void DeferFailure(Exception error)
    {
        if(pendingError==null)pendingError=error;
    }
    int lastFallback=-1;
    internal string Fallback { get; private set; }
    internal static readonly string[] Methods={"Native","DLSS SR","FSR 1","DLSS RR","FSR 3.1"};
    internal static readonly string[] Presets={"Quality","Balanced","Performance"};

    void Start()
    {
        host=GetComponent<SPGraphics>();
        var wind=GameUi.FindType("WutheringWinds")?.GetMethod("CloudMotionV1");
        if(wind!=null)cloudMotion=Delegate.CreateDelegate(typeof(Func<Camera,Vector3[],RenderTexture>),wind,false)
            as Func<Camera,Vector3[],RenderTexture>;
        var managerType=GameUi.FindType("Assets.Scripts.Levels.Camera.CameraManagerScript");
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        manager=managerType?.GetProperty("Instance",flags);
        controller=managerType?.GetProperty("Controller",flags);
        CheckViewportOwner("SPUpscale");
    }

    internal string Status
    {
        get
        {
            if(external)return "Standalone SPUpscale";
            if(pass==null)
            {
                if(!host || host.settings.upscaler==0)return "Native";
                if(!D3D || GraphicsSettings.currentRenderPipeline)return "Native (unsupported renderer)";
                if(!GameUi.InLevel || GameUi.InDesigner)return "Waiting for flight";
                if(!Available(Shared) || !Available(host.settings.upscaler))
                    return "Native (provider error)";
                if(!inputs || !inputs.isSupported)return "Native (inputs unsupported)";
                return Fallback!=null ? "Native (fallback)" : "Waiting for world camera";
            }
            return Methods[pass.backend]+" "+pass.color.width+" x "+pass.color.height+
                (pass.backend!=host.settings.upscaler?" (fallback)":"");
        }
    }

    internal static int Select(int requested,bool dlss,bool fsr)
    {
        if(requested==1 && dlss)return 1;
        return requested!=0 && fsr ? 2 : 0;
    }

    internal static int Resolve(int requested,bool sr,bool spatial,bool rr,bool temporal)
    {
        if(requested==3 && rr)return 3;
        if(requested==4 && temporal)return 4;
        return Select(requested==3?1:requested,sr,spatial);
    }

    string ExplainFallback(int request,bool dx12,bool nvidia,bool connected,bool canGuide)
    {
        if(!Available(request))return "Provider failed or is retrying.";
        if((request==3 || request==4) && !dx12)return "Requires DX12 with motion vectors and linear HDR buffers.";
        if((request==1 || request==3) && !nvidia)return "Requires a supported NVIDIA GPU.";
        if(request==3 && !canGuide)return "DXR guides unavailable.";
        if(request==3)return connected?"This bridge cannot run RR.":"RR bridge unavailable.";
        if(request==4)return connected?"FSR runtime unavailable.":"FSR bridge or AMD runtime missing.";
        return "Unsupported device or shader.";
    }

    static bool D3D
    {
        get { return Application.platform==RuntimePlatform.WindowsPlayer &&
            (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D11 ||
             SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D12); }
    }

    GraphicsDevice Open()
    {
        if(!NVUnityPlugin.IsLoaded() && !NVUnityPlugin.Load())throw new NotSupportedException("NVUnityPlugin missing");
        var gpu=GraphicsDevice.device ?? GraphicsDevice.CreateGraphicsDevice();
        if(gpu==null || !gpu.IsFeatureAvailable(GraphicsDeviceFeature.DLSS))throw new NotSupportedException("No DLSS SR");
        return gpu;
    }

    void StopDirect()
    {
        if(direct==null)return;
        var old=direct;direct=null;
        try { old.Dispose(); } catch(Exception e) { cleanup.Failed("direct VR",e); }
    }

    void StopStereo()
    {
        StopDirect();
        if(inline!=null)
        {
            var previous=inline;inline=null;
            try { previous.Dispose(); } catch(Exception e) { cleanup.Failed("direct SR",e); }
        }
        if(stereo==null)return;
        var old=stereo;stereo=null;
        try { old.Dispose(); } catch(Exception e) { cleanup.Failed("stereo",e); }
    }

    void StereoUpdate()
    {
        var cfg=host.settings;
        aircraftProbe.Sync(cfg.vrSliced && SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D12,cfg.vrTogether);
        bool raster=!cfg.vrDlss && !cfg.vrRays && cfg.vrRaster!=0;
        if(!raster && !cfg.vrDlss && !cfg.vrRays)
        {StopStereo();stereoFailed=false;VrStatus="Native VR";return;}
        if(!raster)StopDirect();
        if(stereoFailed)return;
        var cam=GameUi.ActiveMainCamera;
        if(!cam || !cam.isActiveAndEnabled || !cam.stereoEnabled || cam.orthographic ||
            cam.cullingMask==0 || cam.gameObject.scene.name=="Transition" || host.vrScene==null ||
            UnityEngine.XR.XRSettings.stereoRenderingMode!=UnityEngine.XR.XRSettings.StereoRenderingMode.MultiPass ||
            SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D12 || !SystemInfo.usesReversedZBuffer ||
            QualitySettings.activeColorSpace!=ColorSpace.Linear)
        {StopStereo();VrStatus="Native VR (requires DX12 Multi Pass)";return;}
        if(raster)
        {
            var near=GameUi.ActivePlaneCamera;
            if(direct!=null && direct.Matches(cam,near,cfg.vrRaster))return;
            StopStereo();
            if(!DirectWorld.Compatible(cam,near))
            {VrStatus="Native VR (incompatible camera stack)";return;}
            direct=new DirectWorld(cam,near,cfg.vrRaster);
            VrStatus=direct.Status;
            return;
        }
        bool capable=SystemInfo.graphicsDeviceVendorID==0x10de && SystemInfo.supportsMotionVectors &&
            SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf);
        bool sr=cfg.vrDlss && capable && TemporalBridge.StereoAvailable;
        bool rt=cfg.vrRays && SystemInfo.supportsRayTracing && host.rays && host.hit;
        if(!sr && !rt)
        {
            StopStereo();
            VrStatus=!cfg.vrDlss?"Native VR (DXR unavailable)":capable?
                "Native VR (stereo DLSS plugin required)":"Native VR (DLSS unsupported)";
            return;
        }
        int output=sr?cfg.vrOutput:0;
        if(sr && cfg.vrDirect)
        {
            var near=GameUi.ActivePlaneCamera;
            if(inline==null || !inline.Matches(cam,near,cfg.vrPreset,output,rt))
            {
                StopStereo();
                if(!DirectWorld.Compatible(cam,near)){VrStatus="Native VR (incompatible camera stack)";return;}
                inline=new DirectSR();
                inline.Begin(host,cam,near,inputs,cfg.vrPreset,output,rt);
            }
            var managerObject=manager?.GetValue(null,null) as UnityEngine.Object;
            inline.Update(managerObject?controller?.GetValue(managerObject,null):null,cloudMotion);
            VrStatus=(inline.Left>0 && inline.Right>0?inline.Status:"DLSS starting")+(inline.Live?(inline.Mirror?" + DXR GI / water":" + DXR GI"):
                cfg.vrRays?" / DXR inactive":"");
            return;
        }
        if(inline!=null)StopStereo();
        if(stereo!=null && !stereo.Matches(cam,sr,rt,cfg.vrPreset,output))StopStereo();
        if(stereo==null)
        {
            stereo=new StereoWorld();
            stereo.Begin(host,cam,inputs,sr,rt,cfg.vrPreset,output);
        }
        var owner=manager?.GetValue(null,null) as UnityEngine.Object;
        stereo.Update(owner?controller?.GetValue(owner,null):null,cloudMotion);
        VrStatus=(sr?(stereo.Left>0 && stereo.Right>0?stereo.Dimensions:"DLSS starting"):cfg.vrDlss?"DLSS unavailable":"Native VR")+
            (stereo.Live?(stereo.Mirror?" + DXR GI / water":" + DXR GI"):cfg.vrRays?" / DXR inactive":"");
    }

    void LateUpdate()
    {
        if(assembliesChanged)CheckViewportOwner("SPUpscale");
        TemporalBridge.Collect(external);
        if(external)return;
        if(pendingError!=null)
        {
            var error=pendingError;
            pendingError=null;
            Fail(error,pass==null?Shared:pass.backend);
        }
        if(host && host.reconstructionReady && D3D && GameUi.InLevel && GameUi.HmdActive &&
            !GameUi.InDesigner && !GraphicsSettings.currentRenderPipeline)
        {
            Choose(-1);
            StopPass();
            try{StereoUpdate();}
            catch(Exception ex)
            {
                stereoFailed=true;
                VrStatus="Native VR (effect stopped)";
                Debug.LogWarning("[SPG XR] Native fallback: "+ex);
                StopStereo();
            }
            return;
        }
        StopStereo();
        bool desktop=host && host.reconstructionReady && host.settings.desktopSliced &&
            D3D && GameUi.InLevel && !GameUi.HmdActive && !GameUi.InDesigner && !GraphicsSettings.currentRenderPipeline;
        aircraftProbe.Sync(desktop,desktop && host.settings.desktopTogether);
        stereoFailed=false;
        if(!host || !host.reconstructionReady || !D3D || !GameUi.InLevel ||
            GameUi.HmdActive || GameUi.InDesigner || GraphicsSettings.currentRenderPipeline)
        { Choose(-1);StopPass();return; }
        int stage=Shared;
        try
        {
            var cfg=host.settings;
            if((Input.GetKeyDown(KeyCode.KeypadDivide) || Input.GetKeyDown(KeyCode.Backslash)) &&
               Application.isFocused && !Keys.Blocked())host.CycleUpscale();
            Choose(cfg.upscaler*16+cfg.preset*2+(cfg.guides?1:0));
            if(!Available(Shared))return;
            bool velocity=SystemInfo.supportsMotionVectors &&
                SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat) &&
                SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf);
            bool uav=SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf);
            bool dx12=velocity && uav && SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D12 &&
                SystemInfo.usesReversedZBuffer && QualitySettings.activeColorSpace==ColorSpace.Linear;
            bool nvidia=SystemInfo.graphicsDeviceVendorID==0x10de;
            bool canGuide=Available(0) && dx12 && host.giReady;
            bool connected=dx12 && (cfg.upscaler==1 || cfg.upscaler>=3) && TemporalBridge.Available;
            int method=Resolve(cfg.upscaler,Available(1) && velocity && uav && nvidia,
                Available(2) && spatial && spatial.isSupported,
                Available(3) && canGuide && nvidia && connected && TemporalBridge.Supports(TemporalBridge.Routes.Rr),
                Available(4) && connected && TemporalBridge.Supports(TemporalBridge.Routes.Fsr));
            // An FSR-only bridge must leave both an explicit SR selection
            // and RR's SR fallback on the Unity device.
            bool plugin=method>=3 || (method==1 && connected && TemporalBridge.Supports(TemporalBridge.Routes.Sr));
            bool guides=method==3 || (cfg.guides && canGuide);
            int fallback=method==cfg.upscaler?-1:cfg.upscaler*Methods.Length+method;
            if(lastFallback!=fallback)
            {
                lastFallback=fallback;
                Fallback=null;
                if(fallback>=0)
                {
                    Fallback=Methods[cfg.upscaler]+" unavailable. Using "+Methods[method]+". "+
                        ExplainFallback(cfg.upscaler,dx12,nvidia,connected,canGuide);
                    Debug.LogWarning("[SPGraphics] "+Fallback+" DX12="+dx12+" bridge="+connected+" guidesReady="+canGuide);
                }
            }
            if((method==0 && !guides) || !inputs || !inputs.isSupported)
            { StopPass();return; }
            var camera=GameUi.ActiveMainCamera;
            if(pass!=null)pass.Restore();
            if(!camera || !camera.isActiveAndEnabled || camera.stereoEnabled || camera.orthographic ||
                camera.targetTexture || camera.cullingMask==0 || camera.rect!=new Rect(0,0,1,1) ||
                camera.pixelWidth<256 || camera.pixelHeight<256 || camera.gameObject.scene.name=="Transition")
            { StopPass();return; }
            if(pass!=null && (!pass.Matches(camera) || pass.backend!=method ||
               (method==1 && (pass.bridge!=null)!=plugin) ||
               pass.qualityIndex!=cfg.preset || pass.guides!=guides))StopPass();
            if(pass==null)
            {
                stage=method;
                if(method==1 && !plugin && device==null)device=Open();
                pass=new ReconstructionPass();
                pass.Begin(camera,inputs,spatial,plugin?null:device,method,cfg.preset,guides,DeferFailure);
                stage=Shared;
                host.BindReconstruction(pass);
                Debug.Log("[SPGraphics] World pass "+Status+" guides="+guides);
            }
            pass.origin=host.ReconstructionOrigin();
            if(host.airframe.Root)pass.aircraft=host.airframe.Root;
            else if((method==1 || method>=3) && Time.unscaledTime>=playerPoll)
            {
                playerPoll=Time.unscaledTime+0.5f;
                pass.aircraft=host.airframe.PlayerRoot(out _);
            }
            pass.weather=cloudMotion;
            var owner=manager?.GetValue(null,null) as UnityEngine.Object;
            pass.controller=owner ? controller?.GetValue(owner,null) : null;
            stage=method;
            pass.Schedule();
        }
        catch(Exception error){Fail(error,pass!=null && pass.startingGuides ? 0 : stage);}
    }

    void Fail(Exception error,int index)
    {
        // Retry one transient failure. A second fault stays in fallback
        // until the user changes selection or leaves the level.
        retry[index]=retry[index]==0 ? Time.realtimeSinceStartup+3 : -1;
        string source=index==Shared?"camera":index==0?"guides":Methods[index];
        Debug.LogWarning("[SPGraphics] Restoring world viewport ("+source+"). "+error);
        StopPass();
    }

    void StopPass()
    {
        // The previous pass owned its target. Poll before the new pass renders.
        playerPoll=0;
        pendingError=null;
        if(pass==null)return;
        var old=pass;pass=null;
        try { if(host)host.BindReconstruction(null); } catch(Exception e) { cleanup.Failed("world binding",e); }
        try { old.Dispose(); } catch(Exception e) { cleanup.Failed("world pass",e); }
    }

    void ReleaseViewport()
    {
        Choose(-1);
        aircraftProbe.Restore();
        StopStereo();
        StopPass();
    }

    void OnDisable()
    {
        AppDomain.CurrentDomain.AssemblyLoad-=AssemblyChanged;
        ReleaseViewport();
        CollectOnExit();
    }
    void OnApplicationQuit()
    {
        // Give the render thread an ordered release and poll before teardown.
        // Never cancel the user's quit or block here waiting for a frame.
        ReleaseViewport();
        CollectOnExit();
    }
    void CollectOnExit()
    {
        try { TemporalBridge.Collect(external,true); }
        catch(Exception e) { cleanup.Failed("temporal collection",e); }
    }
    void OnDestroy(){ReleaseViewport();}
}

// Only schedule the stock aircraft manager's active real-time probe.
internal sealed class AircraftProbe
{
    ReflectionProbe probe;
    ReflectionProbeTimeSlicingMode original,applied;
    float retry;
    bool unavailable;
    SPGCleanup cleanup;
    internal void Sync(bool enabled,bool together)
    {
        if(!enabled){Restore();return;}
        if(unavailable)return;
        var target=together?ReflectionProbeTimeSlicingMode.AllFacesAtOnce:ReflectionProbeTimeSlicingMode.IndividualFaces;
        if(probe && probe.isActiveAndEnabled && probe.mode==ReflectionProbeMode.Realtime &&
            probe.refreshMode==ReflectionProbeRefreshMode.EveryFrame)
        {
            if(applied!=target && probe.timeSlicingMode==applied)
            {
                probe.timeSlicingMode=target;
                applied=target;
            }
            return;
        }
        if(probe)Restore();
        if(Time.unscaledTime<retry)return;
        Restore();
        retry=Time.unscaledTime+2;
        try
        {
            var type=GameUi.FindType("Assets.Scripts.Parts.ReflectionProbeManagerScript");
            var field=type?.GetField("DynamicProbe");
            if(field==null){unavailable=true;return;}
            var manager=UnityEngine.Object.FindObjectOfType(type);
            var item=manager?field.GetValue(manager) as ReflectionProbe:null;
            if(!item || !item.isActiveAndEnabled || item.mode!=ReflectionProbeMode.Realtime ||
                item.refreshMode!=ReflectionProbeRefreshMode.EveryFrame)return;
            probe=item;
            original=item.timeSlicingMode;
            item.timeSlicingMode=applied=target;
            Debug.Log("[SPGraphics] Aircraft reflection "+original+" -> "+item.timeSlicingMode);
        }
        catch(Exception ex)
        {
            unavailable=true;
            Debug.LogWarning("[SPG XR] Cannot schedule aircraft reflection: "+ex);
            Restore();
        }
    }
    internal void Restore()
    {
        if(!probe){probe=null;return;}
        retry=0;
        try
        {
            if(probe.timeSlicingMode==applied)probe.timeSlicingMode=original;
            probe=null;
        }
        catch(Exception e) { cleanup.Failed("aircraft probe",e); }
    }
}
