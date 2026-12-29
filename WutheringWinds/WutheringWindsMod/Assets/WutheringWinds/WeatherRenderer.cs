// Camera-local GPU weather for the built-in renderer. No global image-effect component.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

public sealed partial class WeatherRenderer : IDisposable
{
    const CameraEvent CloudsEvent = CameraEvent.BeforeForwardAlpha;
    const CameraEvent GlassEvent = CameraEvent.BeforeImageEffects;
    static readonly int VolumeRT = Shader.PropertyToID("_WWCloudBuffer");
    static readonly int LightRT = Shader.PropertyToID("_WWLightField");
    static readonly int SeaLight = Shader.PropertyToID("_WWSeaLight");
    static readonly int MirrorRT = Shader.PropertyToID("_WWMirror");
    static readonly int MirrorActive = Shader.PropertyToID("_WWMirrorActive");
    static readonly int MirrorRequest = Shader.PropertyToID("_WTMirrorRequest");
    bool mirrorAvailable, drawingMirror, computing;
    readonly CloudProjection projection = new CloudProjection();
    readonly SpgLocalLights lamps = new SpgLocalLights();
    readonly MistVisibility blockers = new MistVisibility();
    readonly RegionalWeather regional = new RegionalWeather();
    float mist;
    public int MistLights { get { return lamps.Count; } }
    internal bool MistLightingAvailable { get { return lamps.Available(); } }
    internal bool MistShadowsAvailable { get { return lamps.HasPublisher && blockers.Available(); } }
    public RenderTexture ProjectedLight { get; private set; }
    // Serial compute is a diagnostic control for comparing queue scheduling.
    public bool CanCompute { get { return projection.KernelsReady; } }
    public bool SerialCompute { get; set; }
    public bool AsyncAvailable { get { return projection.Available; } }
    public bool AsyncActive { get { return computing && !SerialCompute && (!stereo || (projection.Available && syncedConfig.AsyncClouds)); } }
    public int ProjectionCount { get { return projection.Submissions; } }
    public RenderTexture CloudMirror { get; private set; }
    const int LightSize = 768;
    const float LightSpan = 30720f;
    const int Ultra = WutheringWindsConfig.Ultra;
    static readonly int SceneRT = Shader.PropertyToID("_WWScene");
    static readonly int PropEyeRayX = Shader.PropertyToID("_EyeRayX");
    static readonly int PropEyeRayY = Shader.PropertyToID("_EyeRayY");
    static readonly int PropEyeRayZ = Shader.PropertyToID("_EyeRayZ");
    static readonly int PropEyePosOffset = Shader.PropertyToID("_EyePosOffset");
    static readonly int PropCloudTexelSize = Shader.PropertyToID("_WWCloudTexelSize");
    readonly Vector4[] centres = new Vector4[StormCellField.MaxCells], shapes = new Vector4[StormCellField.MaxCells];
    readonly Vector4[] flashes = new Vector4[StormCellField.MaxCells];
    readonly Vector4[] casters = new Vector4[StormCellField.MaxCells], casterShapes = new Vector4[StormCellField.MaxCells];
    readonly Vector4[] casterFlashes = new Vector4[StormCellField.MaxCells];
    readonly float[] mirrorDistances = new float[StormCellField.MaxCells];
    readonly Vector4[] eyeRayX = new Vector4[2], eyeRayY = new Vector4[2], eyeRayZ = new Vector4[2], eyePosOffset = new Vector4[2];
    readonly float[] distances = new float[StormCellField.MaxCells];
    readonly Plane[] planes = new Plane[6], planesRight = new Plane[6];
    Vector3 syncedPosition, syncedOrigin;
    Quaternion syncedRotation;
    WutheringWindsConfig syncedConfig;
    StormCellField syncedField;
    Light syncedSun;
    float syncedFlash;
    float sunlitRain, solarVisibility;
    bool replacesAir, mirrorRain;
    bool regionOnly, watchingRender;
    readonly CloudHorizon horizon = new CloudHorizon();
    readonly CanopyDrops drops = new CanopyDrops();
    Material material;
    Camera camera;
    CommandBuffer volume, glass;
    CommandBuffer publishLight, endLight;
    Vector4 seaLight;
    int width, height, quality;
    bool lightPass;
    public Vector2Int VolumeSize { get; private set; }
    public bool UltraSupported { get; private set; }
    public bool SunlightActive { get { return lightPass; } }
    bool stereo;
    bool multiPass;
    int stereoProjectionFrame = -1;
    int viewStamp=-1;
    Matrix4x4 lastPL,lastPR,lastVL,lastVR;
    Vector3 lastViewPosition;
    Quaternion lastViewRotation;
    float lastViewFar,lastViewFov,lastViewAspect;
    internal int reusedViews;
    bool addedDepth;
    bool failed;

    public bool CloudsActive { get { return volume != null; } }
    public bool OwnsAir(Camera cam) { return cam && camera==cam && volume!=null && quality==Ultra && replacesAir; }
    public bool GlassActive { get { return glass != null; } }
    public bool StereoActive { get { return volume != null && stereo; } }
    public bool Supported { get { return material != null && !failed; } }

    public void Initialize(Material source, ComputeShader compute = null)
    {
        if (source == null || source.shader == null || !source.shader.isSupported ||
            source.passCount < 3 || source.GetTexture("_Noise") == null || !SystemInfo.supports3DTextures ||
            SystemInfo.graphicsShaderLevel < 35 || GraphicsSettings.currentRenderPipeline != null) return;
        material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
        projection.Initialize(compute);
        UltraSupported = source.passCount >= 4 && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf);
    }

    RenderTexture moments;
    // Offscreen XR eyes must not share a depth moment or a jittered ray basis.
    sealed class MotionEye
    {
        internal Material lens;
        internal Camera attached;
        internal CommandBuffer pass;
        internal RenderTexture depth;
        internal void Detach()
        {
            if(attached)attached.RemoveCommandBuffer(CloudsEvent,pass);
            attached=null;
        }
        internal void Release()
        {
            Detach();
            if(pass!=null)pass.Release();
            pass=null;
            if(lens)ReleaseObject(lens);
            lens=null;
            FreeTarget(depth);
            depth=null;
        }
    }
    readonly MotionEye[] motionEyes={new MotionEye(),new MotionEye()};
    RenderTexture StereoMotion(Camera cam,Vector3[] travel)
    {
        int index=cam==leftWorld?0:cam==rightWorld?1:-1;
        if(index<0 || !multiPass || !ComputeEyeBasis(cam.projectionMatrix,cam.worldToCameraMatrix,
            camera.transform.position,out var x,out var y,out var z,out var off))return null;
        var eye=motionEyes[index];
        try
        {
            if(!eye.depth || !eye.depth.IsCreated() || eye.depth.width!=VolumeSize.x || eye.depth.height!=VolumeSize.y)
            {
                eye.Release();
                eye.depth=new RenderTexture(VolumeSize.x,VolumeSize.y,0,RenderTextureFormat.RGHalf,RenderTextureReadWrite.Linear)
                {
                    name="WW XR depth moment "+index,hideFlags=HideFlags.HideAndDontSave,
                    filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp
                };
                if(!eye.depth.Create())throw new InvalidOperationException("XR cloud depth");
                eye.lens=new Material(material){hideFlags=HideFlags.HideAndDontSave};
                eye.pass=new CommandBuffer{name="WW / XR cloud motion "+index};
                eye.pass.GetTemporaryRT(VolumeRT,VolumeSize.x,VolumeSize.y,0,FilterMode.Bilinear,
                    RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
                eye.pass.SetRenderTarget(new RenderTargetIdentifier[]{VolumeRT,eye.depth},BuiltinRenderTextureType.None);
                eye.pass.DrawProcedural(Matrix4x4.identity,eye.lens,0,MeshTopology.Triangles,3);
                eye.pass.Blit(VolumeRT,BuiltinRenderTextureType.CameraTarget,eye.lens,1);
                eye.pass.ReleaseTemporaryRT(VolumeRT);
            }
            var lens=eye.lens;
            lens.CopyPropertiesFromMaterial(material);
            lens.EnableKeyword("WW_MOTION");
            lens.SetVectorArray("_Cells",centres);
            lens.SetVectorArray("_Shape",shapes);
            lens.SetVectorArray("_Flashes",flashes);
            lens.SetVector("_WWHead",Vector4.zero);
            lens.SetVector("_RayX",x);
            lens.SetVector("_RayY",y);
            lens.SetVector("_RayZ",z);
            lens.SetVector("_WWMotionEye",off);
            travel[0]=syncedField.DeckTravel;
            requested=Time.frameCount;
            if(eye.attached!=cam)
            {
                eye.Detach();
                cam.AddCommandBuffer(CloudsEvent,eye.pass);
                eye.attached=cam;
                cam.RemoveCommandBuffer(CloudsEvent,volume);
            }
            return eye.depth;
        }
        catch(Exception failure)
        {
            eye.Release();
            motionUnavailable=true;
            Debug.LogWarning("[WutheringWinds] XR cloud motion disabled: "+failure.Message);
            return null;
        }
    }
    int requested=-1;
    bool motionUnavailable;
    internal RenderTexture Motion(Camera cam,Vector3[] travel)
    {
        bool direct=stereo && multiPass && cam && cam==camera && !cam.targetTexture;
        // A local sky can leave the view between SPG's pre-cull request
        // and our pre-render callback. It has no moving cloud deck to lend.
        if (regionOnly || motionUnavailable || !cam || volume==null || quality!=Ultra ||
            syncedField==null || syncedConfig==null || (!cam.targetTexture && !direct) || travel==null || travel.Length==0 ||
            SystemInfo.supportedRenderTargetCount<2 || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf))
            return null;
        if(stereo && !direct)return StereoMotion(cam,travel);
        if(cam!=camera)return null;
        var rt=cam.targetTexture;
        // On the XR camera each eye consumes the scratch texture before the next eye starts.
        var size=direct?VolumeSize:syncedConfig.ScaleClouds && rt.name=="SPUpscale Color"
            ? UpscaledCloudSize(rt.width,rt.height,Screen.width,Screen.height) : CloudSize(cam.pixelWidth,cam.pixelHeight,Ultra);
        travel[0]=syncedField.DeckTravel;
        requested=Time.frameCount;
        if (moments && moments.IsCreated() && moments.width==size.x && moments.height==size.y) return moments;
        volume.Clear();
        FreeTarget(moments);
        moments=new RenderTexture(size.x,size.y,0,RenderTextureFormat.RGHalf,RenderTextureReadWrite.Linear)
        {
            name="WW cloud depth moment",hideFlags=HideFlags.HideAndDontSave,
            filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp
        };
        if(!moments.Create()){FreeTarget(moments);moments=null;motionUnavailable=true;}
        RecordMono(size,lightPass);
        return moments;
    }

    void RemoveClouds()
    {
        RestoreStereoWorld();
        RemoveCaptures();
        foreach(var eye in motionEyes)eye.Release();
        if (volume == null) return;
        blockers.Release(material);
        lamps.Clear(material);
        regional.Clear(material);
        if (material) material.SetVector("_WWBow",Vector4.zero);
        RemoveLightBinding();
        VolumeSize = Vector2Int.zero;
        lightPass = false;
        if (camera != null)
        {
            camera.RemoveCommandBuffer(CloudsEvent, volume);
            if (addedDepth && camera.depthTextureMode == DepthTextureMode.Depth)
                camera.depthTextureMode = DepthTextureMode.None;
        }
        addedDepth = false;
        volume.Release();
        volume = null;
        FreeTarget(moments);
        moments=null;
        material.DisableKeyword("WW_MOTION");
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
        WatchRender(false);
        regionOnly = false;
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
        projection.Dispose();
        drops.Dispose();
        horizon.Dispose();
        if (material != null) ReleaseObject(material);
        material = null;
    }

    public static Vector2Int CloudSize(int w, int h, int mode)
    {
        float limit = mode == Ultra ? 2560f : mode == 2 ? 1280f : 896f;
        float scale = Mathf.Min(mode == Ultra ? 1f : mode == 2 ? 0.75f : 0.5f,
            limit / Mathf.Max(1, Mathf.Max(w, h)));
        return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(w * scale)), Mathf.Max(1, Mathf.RoundToInt(h * scale)));
    }

    void RemoveLightBinding()
    {
        if (publishLight == null) return;
        if (camera != null)
        {
            camera.RemoveCommandBuffer(LightEvent, publishLight);
            camera.RemoveCommandBuffer(CameraEvent.AfterEverything, endLight);
        }
        publishLight.Release();
        endLight.Release();
        publishLight = endLight = null;
        stereoProjectionFrame = -1;
        drawingMirror = computing = false;
        FreeTarget(CloudMirror);
        FreeTarget(ProjectedLight);
        ProjectedLight = CloudMirror = null;
    }

    static void ReleaseObject(UnityEngine.Object resource)
    {
        if (Application.isPlaying) UnityEngine.Object.Destroy(resource);
        else UnityEngine.Object.DestroyImmediate(resource);
    }

    static void FreeTarget(RenderTexture rt)
    {
        if (!rt) return;
        rt.Release();
        ReleaseObject(rt);
    }

    static RenderTexture Target(string name, int width, int height, bool repeat, bool compute)
    {
        var rt = new RenderTexture(width,height,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
        {
            name=name, hideFlags=HideFlags.HideAndDontSave, enableRandomWrite=compute,
            wrapModeU=repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
            wrapModeV=TextureWrapMode.Clamp, filterMode=FilterMode.Bilinear
        };
        if (rt.Create()) return rt;
        FreeTarget(rt);
        throw new InvalidOperationException("Could not create " + name);
    }

    void RecordMono(Vector2Int size, bool lighting)
    {
        volume.Clear();
        VolumeSize = size;
        lightPass = lighting;
        volume.GetTemporaryRT(VolumeRT, size.x, size.y, 0, FilterMode.Bilinear,
            quality == Ultra ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        if(moments)
        {
            material.EnableKeyword("WW_MOTION");
            volume.SetRenderTarget(new RenderTargetIdentifier[]{VolumeRT,moments},BuiltinRenderTextureType.None);
            volume.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,3);
        }
        else
        {
            material.DisableKeyword("WW_MOTION");
            volume.Blit(Texture2D.blackTexture, VolumeRT, material, 0);
        }
        if(transmission)volume.Blit(VolumeRT,transmission);
        volume.Blit(VolumeRT, BuiltinRenderTextureType.CameraTarget, material, 1);
        volume.ReleaseTemporaryRT(VolumeRT);
        RemoveLightBinding();
    }

    void PublishSeaLight(bool mirror)
    {
        bool useCompute = quality==Ultra && syncedConfig.AsyncClouds &&
            (SerialCompute ? CanCompute : projection.Available);
        try { Publish(mirror,useCompute); }
        catch (Exception e) when (useCompute)
        {
            RemoveLightBinding();
            projection.Disable(e);
            Publish(mirror,false);
        }
    }

    // In stereo the ocean samples the world-space sky while drawing its opaque surface.
    // The opaque ocean also receives projected sunlight in the shallows.
    // Both field producers use weather data, independent of camera depth.
    const CameraEvent LightEvent = CameraEvent.BeforeForwardOpaque;

    Camera leftWorld,rightWorld;
    void MoveWorld(Camera dst,bool add)
    {
        if(!dst)return;
        if(add)
        {
            dst.AddCommandBuffer(CloudsEvent,volume);
            if(publishLight==null)return;
            dst.AddCommandBuffer(LightEvent,publishLight);
            dst.AddCommandBuffer(CameraEvent.AfterEverything,endLight);
        }
        else
        {
            if(dst==motionEyes[0].attached)motionEyes[0].Detach();
            else if(dst==motionEyes[1].attached)motionEyes[1].Detach();
            else dst.RemoveCommandBuffer(CloudsEvent,volume);
            if(publishLight==null)return;
            dst.RemoveCommandBuffer(LightEvent,publishLight);
            dst.RemoveCommandBuffer(CameraEvent.AfterEverything,endLight);
        }
    }

    void RestoreStereoWorld()
    {
        if(ReferenceEquals(leftWorld,null))return;
        MoveWorld(leftWorld,false);
        MoveWorld(rightWorld,false);
        MoveWorld(camera,true);
        leftWorld=rightWorld=null;
    }

    // SPGraphics renders two offscreen world views before the native near camera.
    // Keep the shared projection and move only this module's camera commands.
    public void StereoWorld(Camera source,Camera left,Camera right)
    {
        RestoreStereoWorld();
        if(!left || !right || !multiPass || !stereo || camera!=source || volume==null)return;
        if(quality!=Ultra)SetView(source);
        PrepareStereo(source);
        leftWorld=left;rightWorld=right;
        MoveWorld(camera,false);
        MoveWorld(left,true);
        MoveWorld(right,true);
    }

    void WatchRender(bool enabled)
    {
        if (enabled == watchingRender) return;
        watchingRender = enabled;
        if (enabled) Camera.onPreRender += PrepareCamera;
        else Camera.onPreRender -= PrepareCamera;
    }

    // On a clear day a regional effect can be the only reason to draw.
    // Keep the cheap pose check alive outside its range. A fly-by or photo
    // camera can cross the entire map between Sync and the last cull callback.
    void PrepareCamera(Camera cam)
    {
        if (cam != camera || !cam || syncedConfig == null) return;
        if (regionOnly)
        {
            if (!regional.Covers(cam.transform.position + syncedOrigin))
            {
                if (volume != null) RemoveClouds();
                return;
            }
            if (volume == null) SetView(cam);
        }
        if (stereo) PrepareStereo(cam);
        else PrepareMono(cam);
    }

    void PrepareStereo(Camera cam)
    {
        if (cam!=camera || leftWorld || volume==null || syncedConfig==null || quality!=Ultra) return;
        try
        {
            SetView(cam);
            if (multiPass && stereoProjectionFrame == Time.frameCount && publishLight != null) return;
            Publish(mirrorAvailable && Shader.GetGlobalFloat(MirrorRequest)>0f, true);
            stereoProjectionFrame = Time.frameCount;
        }
        catch (Exception e)
        {
            RemoveLightBinding();
            projection.Disable(e);
            material.SetVector("_SunEffects",Vector4.zero);
        }
    }

    void Publish(bool mirror, bool useCompute)
    {
        int mirrorWidth=Shader.GetGlobalFloat(MirrorRequest)>1.5f ? 2048 : 1024;
        if (mirror != drawingMirror || useCompute != computing || (CloudMirror && CloudMirror.width!=mirrorWidth) ||
            (CloudMirror && !CloudMirror.IsCreated()) || (ProjectedLight && !ProjectedLight.IsCreated()))
            RemoveLightBinding();
        if (!lightPass && !mirror) return;
        if (publishLight == null)
        {
            drawingMirror = mirror;
            computing = useCompute;
            publishLight = new CommandBuffer { name = "WW / Sunlight and cloud reflections" };
            endLight = new CommandBuffer { name = "WW / Release sea lighting" };
            camera.AddCommandBuffer(LightEvent, publishLight);
            camera.AddCommandBuffer(CameraEvent.AfterEverything, endLight);
            if (lightPass)
            {
                endLight.SetGlobalVector(SeaLight, Vector4.zero);
                endLight.SetGlobalTexture(LightRT, Texture2D.blackTexture);
                ProjectedLight=Target("WW Projected sunlight",LightSize,LightSize,false,computing);
            }
            if (mirror)
            {
                endLight.SetGlobalFloat(MirrorActive, 0f);
                endLight.SetGlobalTexture(MirrorRT, Texture2D.blackTexture);
                CloudMirror=Target("WW Reflected sky",mirrorWidth,mirrorWidth/4,true,computing);
            }
        }
        publishLight.Clear();
        if (computing)
            projection.Submit(material,horizon.Table,casters,casterShapes,casterFlashes,ProjectedLight,CloudMirror,publishLight,
                SerialCompute || (stereo && (!syncedConfig.AsyncClouds || !projection.Available)));
        if (lightPass)
        {
            if (!computing) publishLight.Blit(Texture2D.blackTexture, ProjectedLight, material, 3);
            publishLight.SetGlobalTexture(LightRT,ProjectedLight);
            publishLight.SetGlobalVector(SeaLight, seaLight);
        }
        if (mirror)
        {
            if (!computing) publishLight.Blit(Texture2D.blackTexture, CloudMirror, material, 4);
            if (mirrorRain)
            {
                publishLight.SetRenderTarget(CloudMirror,RenderBufferLoadAction.Load,RenderBufferStoreAction.Store);
                publishLight.Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CurrentActive,material,5);
            }
            publishLight.SetGlobalTexture(MirrorRT, CloudMirror);
            publishLight.SetGlobalFloat(MirrorActive, 1f);
        }
    }

    public static Vector2Int UpscaledCloudSize(int w, int h, int outputWidth, int outputHeight)
    {
        var full = CloudSize(outputWidth, outputHeight, Ultra);
        return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(w * (float)full.x / Mathf.Max(1, outputWidth))),
            Mathf.Max(1, Mathf.RoundToInt(h * (float)full.y / Mathf.Max(1, outputHeight))));
    }

    // Upscalers may bind a smaller target and jitter the lens in onPreCull.
    // Use the final input size, never Screen.width or the previous frame's lens.
    void PrepareMono(Camera cam)
    {
        if (cam != camera || volume == null || syncedConfig == null) return;
        if (quality == Ultra)
        {
            var rt = cam.targetTexture;
            var size = syncedConfig.ScaleClouds && rt && rt.name == "SPUpscale Color"
                ? UpscaledCloudSize(rt.width, rt.height, Screen.width, Screen.height)
                : CloudSize(cam.pixelWidth, cam.pixelHeight, Ultra);
            if(transmission && maskRequest!=Time.frameCount)
            {
                volume.Clear();
                FreeTarget(transmission);
                transmission=null;
                RecordMono(size,lightPass);
            }
            if(moments && (requested!=Time.frameCount || size!=VolumeSize))
            {
                volume.Clear();
                FreeTarget(moments);
                moments=null;
                RecordMono(size,lightPass);
            }
            else if (size != VolumeSize) RecordMono(size, lightPass);
        }
        // A late camera controller can still change the pose after our cull callback.
        if (cam.transform.position != syncedPosition || cam.transform.rotation != syncedRotation)
            SetView(cam);
        // SPGraphics finishes the airfield light pool in pre-cull. Use its final
        // positions and intensities, even if a camera controller just cut views.
        lamps.Bind(material, cam, quality == Ultra ? mist : 0, false, 0);
        blockers.Bind(material,cam,lamps,syncedConfig.MistShadows);
        if(quality==Ultra)LowerLight(cam);
        PublishSeaLight(quality == Ultra && mirrorAvailable && Shader.GetGlobalFloat(MirrorRequest) > 0f);
        Vector3 x, y, z, offset;
        if (ComputeEyeBasis(cam.projectionMatrix, cam.worldToCameraMatrix, cam.transform.position, out x, out y, out z, out offset))
        {
            material.SetVector("_RayX", x);
            material.SetVector("_RayY", y);
            material.SetVector("_RayZ", z);
        }
    }

    void EnsureDepth()
    {
        if ((camera.depthTextureMode & DepthTextureMode.Depth) != 0) return;
        camera.depthTextureMode |= DepthTextureMode.Depth;
        addedDepth = true;
    }

    void AddClouds()
    {
        EnsureDepth();
        volume = new CommandBuffer { name = stereo ? "WW / Cloud volume (SPI)" : "WW / Cloud volume" };
        material.SetVector("_WWHead", Vector4.zero);
        if (quality == Ultra) material.EnableKeyword("WW_ULTRA");
        else material.DisableKeyword("WW_ULTRA");
        if (stereo)
        {
            bool ultra=quality==Ultra;
            float scale = Mathf.Min(ultra ? 0.55f : quality == 2 ? 0.45f : 0.35f,
                (ultra ? 960f : quality == 2 ? 640f : 512f) / Mathf.Max(1, Mathf.Max(width, height)));
            int rtW = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            int rtH = Mathf.Max(1, Mathf.RoundToInt(height * scale));
            VolumeSize = new Vector2Int(rtW, rtH);
            if (multiPass)
            {
                // Each eye executes this buffer against its own depth and color target.
                volume.name = "WW / Cloud volume (Multi Pass)";
                RecordMono(VolumeSize, false);
            }
            else RecordInstanced(rtW, rtH, ultra);
        }
        else
        {
            RecordMono(CloudSize(width, height, quality), false);
        }
        camera.AddCommandBuffer(CloudsEvent, volume);
    }

    void RecordInstanced(int rtW, int rtH, bool ultra)
    {
            var desc = new RenderTextureDescriptor(rtW, rtH, ultra ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32, 0)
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
        if (cam != camera || !cam) return;
        if (volume == null)
        {
            if (!regionOnly || !regional.Covers(cam.transform.position + syncedOrigin)) return;
            try
            {
                AddClouds();
                UpdateField(cam.transform.position + syncedOrigin, syncedConfig, syncedField, syncedSun, syncedFlash, 0);
            }
            catch (Exception e)
            {
                failed = true;
                Detach();
                Debug.LogWarning("[WutheringWinds] Using legacy visuals: " + e);
                return;
            }
        }
        // Another effect may have removed its depth request since Sync.
        // Reacquire before culling, including cached stereo poses.
        EnsureDepth();
        Transform t = camera.transform;
        if(multiPass && stereo)
        {
            var pl=cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
            var pr=cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right);
            var vl=cam.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
            var vr=cam.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
            // Both rays are uploaded together. A late pose or lens change must invalidate them.
            if(viewStamp==Time.frameCount && lastViewPosition.Equals(t.position) && lastViewRotation.Equals(t.rotation)
                && lastViewFar==cam.farClipPlane && lastViewFov==cam.fieldOfView && lastViewAspect==cam.aspect
                && pl.Equals(lastPL) && pr.Equals(lastPR) && vl.Equals(lastVL) && vr.Equals(lastVR))
            {reusedViews++;return;}
            lastPL=pl;lastPR=pr;lastVL=vl;lastVR=vr;lastViewPosition=t.position;lastViewRotation=t.rotation;
            lastViewFar=cam.farClipPlane;lastViewFov=cam.fieldOfView;lastViewAspect=cam.aspect;
            viewStamp=Time.frameCount;
        }
        float slope = Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
        Vector3 monoX = t.right * (slope * camera.aspect);
        Vector3 monoY = t.up * slope;
        Vector3 monoZ = t.forward;
        if (stereo)
        {
            Vector3 lx, ly, lz, lo, rx, ry, rz, ro;
            if (!ComputeEyeBasis(multiPass?lastPL:camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left),
                    multiPass?lastVL:camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left), t.position, out lx, out ly, out lz, out lo))
            {
                lx = monoX; ly = monoY; lz = monoZ; lo = Vector3.zero;
            }
            if (!ComputeEyeBasis(multiPass?lastPR:camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right),
                    multiPass?lastVR:camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right), t.position, out rx, out ry, out rz, out ro))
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
            if (multiPass)
            {
                var midpoint=t.position+0.5f*(lo+ro);
                material.SetVector("_WWHead",new Vector4(midpoint.x,midpoint.y,midpoint.z,1f));
            }
        }
        material.SetVector("_RayX", monoX);
        material.SetVector("_RayY", monoY);
        material.SetVector("_RayZ", monoZ);
        material.SetFloat("_Far", Mathf.Min(160000f, camera.farClipPlane));
        if (syncedField != null && (t.position != syncedPosition || t.rotation != syncedRotation))
        {
            Vector3 eye = t.position + syncedOrigin;
            float shade = StormFieldSolver.ViewExtinction(eye, syncedField, syncedConfig, out _, out float above);
            if (t.position != syncedPosition)
            {
                float coverage = syncedConfig.LocalShowers ?
                    (syncedConfig.Clouds3DEnabled ? syncedField.ShowerCoverage(eye) : 0f) : 1f;
                float rain = coverage*(1-above)*syncedConfig.Intensity*syncedConfig.RainIntensity*0.0001f;
                UpdateMoisture(syncedConfig,rain,shade);
            }
            UpdateField(eye, syncedConfig, syncedField, syncedSun, syncedFlash, shade);
        }
    }

    void UpdateMoisture(WutheringWindsConfig cfg, float rain, float darkness)
    {
        float wet = cfg.RainEnabled ? Mathf.Clamp01(rain) : 0;
        sunlitRain = quality == Ultra && cfg.Rainbows ? Mathf.Min(wet*2.5f,1f) * solarVisibility : 0;
        float humidity = Mathf.Clamp01(cfg.SeaFog * 0.01f + wet * 0.64f + darkness * 0.65f);
        mist = quality == Ultra && !stereo && cfg.LightMist ? humidity : 0;
    }

    public void Sync(Camera cam, WutheringWindsConfig cfg, StormCellField field, Vector3 origin, Light sun,
        float flash, bool cockpit, float rain, Vector3 airVelocity, float dt, float darkness = 0f, float solar = 0f)
    {
        // A skipped camera may miss onPostRender. Never replay a still pass
        // against a later frame's weather or a released SPGraphics target.
        if (picture != null && pictureFrame != Time.frameCount) EndPicture();
        if (!Supported || cam == null || !cfg.Enabled || cam.orthographic)
        {
            Detach();
            return;
        }
        bool wantStereo = false;
        bool separate = false;
        if (cam.stereoEnabled)
        {
            separate = XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.MultiPass;
            if (!separate && (!SystemInfo.supports2DArrayTextures || XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.SinglePassInstanced))
            {
                // Double-wide and unsupported array formats fall back to classic clouds.
                Detach();
                return;
            }
            wantStereo = true;
        }
        try
        {
            int mode = cfg.CloudQuality == Ultra && (!UltraSupported || (wantStereo && !CanCompute)) ? 2 : cfg.CloudQuality;
            if (cam != camera || width != cam.pixelWidth || height != cam.pixelHeight || quality != mode || stereo != wantStereo || multiPass != separate)
            {
                Detach();
                camera = cam;
                width = cam.pixelWidth;
                height = cam.pixelHeight;
                quality = mode;
                stereo = wantStereo;
                multiPass = separate;
            }
            bool deck = cfg.CloudDeckEnabled && cfg.CloudDeckDensity > 0.5f;
            // Switching SR off can leave the original XR camera and quality
            // unchanged. Drop the two borrowed buffers after a missed frame.
            if(stereo && Time.frameCount-requested>1 && (motionEyes[0].depth || motionEyes[1].depth))
                foreach(var eye in motionEyes)eye.Release();
            if(multiPass && moments && Time.frameCount-requested>1)
            {
                volume.Clear();FreeTarget(moments);moments=null;
                RecordMono(VolumeSize,lightPass);
            }
            bool regionalActive = regional.Refresh(quality == Ultra && cfg.RegionalWeather, cam.transform.position + origin);
            solarVisibility = Mathf.Clamp01(solar);
            UpdateMoisture(cfg,rain,darkness);
            // Local overlays do not replace the host's aerial perspective.
            // Keep SPGraphics' ownership stable across regional boundaries.
            replacesAir = cfg.SeaFog > 0f || deck || (quality==Ultra && cfg.Aerial>0) ||
                (cfg.Clouds3DEnabled && field.Cells.Length > 0);
            bool regular = quality > 0 && (replacesAir || sunlitRain>0.001f ||
                (mist > 0.001f && lamps.Available()));
            regionOnly = !regular && regional.MapActive;
            WatchRender(regular || regionOnly);
            if (regular || regionOnly)
            {
                syncedOrigin = origin;
                syncedField = field;
                syncedConfig = cfg;
                syncedSun = sun;
                syncedFlash = flash;
                viewStamp=-1;
                if (regular || regionalActive || volume != null)
                {
                    if (volume == null) AddClouds();
                    UpdateField(cam.transform.position + origin, cfg, field, sun, flash, darkness);
                    SetView(cam);
                }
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
        bool distant = horizon.Sync(material, field, cfg, eye, camera.farClipPlane);
        int count = 0, casterCount = 0;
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
                float fade = field.Visibility(c);
                if (!c.Tower && distant)
                {
                    Vector3 delta = c.AbsCenter - field.PlayerCenter;
                    float d = Mathf.Sqrt(delta.x*delta.x+delta.z*delta.z);
                    float blend = Mathf.InverseLerp(field.DetailEnd*0.65f,field.DetailEnd,d);
                    fade *= 1f-Mathf.SmoothStep(0f,1f,blend);
                }
                if (fade <= 0.001f) continue;
                Vector4 centre = new Vector4(offset.x, offset.y, offset.z, 1f / c.Radius);
                Vector4 shape = new Vector4(2f / (c.TopAlt - c.BaseAlt), (c.Seed & 65535) / 65536f, fade, c.FlashGlow);
                // A cloud outside the camera frustum can shade the visible ground.
                if (quality == Ultra)
                {
                    // Front-to-back for the virtual eye, independent of the
                    // real camera frustum. Sun transmission is order independent.
                    float d2 = (offset + Vector3.up*(2*eye.y)).sqrMagnitude;
                    int j = casterCount++;
                    while (j>0 && mirrorDistances[j-1]>d2)
                    {
                        mirrorDistances[j]=mirrorDistances[j-1];
                        casters[j]=casters[j-1];
                        casterShapes[j]=casterShapes[j-1];
                        casterFlashes[j]=casterFlashes[j-1];
                        j--;
                    }
                    mirrorDistances[j]=d2;
                    casters[j]=centre;
                    casterShapes[j]=shape;
                    casterFlashes[j]=c.FlashOffset;
                }
                // The GPU ray test extends the ellipsoid by sqrt(1.33).
                Vector3 size = new Vector3(2f * c.Radius, c.TopAlt - c.BaseAlt, 2f * c.Radius);
                var bounds = new Bounds(syncedPosition + offset, size * 1.16f);
                if (dualPlanes)
                {
                    if (!GeometryUtility.TestPlanesAABB(planes, bounds) && !GeometryUtility.TestPlanesAABB(planesRight, bounds)) continue;
                }
                else if (!GeometryUtility.TestPlanesAABB(planes, bounds)) continue;
                float distance = offset.magnitude;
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
                centres[i] = centre;
                flashes[i] = c.FlashOffset;
                shapes[i] = shape;
            }
        }
        material.SetInt("_Count", count);
        material.SetInt("_Steps", stereo ? (quality == Ultra ? 52 : quality == 2 ? 36 : 24) : (quality == Ultra ? 68 : quality == 2 ? 52 : 32));
        material.SetVectorArray("_Cells", centres);
        material.SetVectorArray("_Shape", shapes);
        material.SetVectorArray("_Flashes", flashes);
        material.SetFloat("_Darkness", darkness);
        material.SetVector("_Deck", new Vector4(cfg.CloudDeckBaseAltM - eye.y, cfg.CloudDeckTopAltM - eye.y,
            deck ? cfg.CloudDeckDensity * 0.01f * (1f - veil) : 0f, flash));
        material.SetVector("_Travel", eye - field.DeckTravel);
        material.SetVector("_Sun", sun != null ? -sun.transform.forward : Vector3.up);
        float daylight = sun != null ? Mathf.Clamp01(sun.intensity) : 0.83f;
        float storm = cfg.SkyStormOverride ? Mathf.Clamp01(cfg.Intensity * 0.01f) : 0f;
        if (quality == Ultra)
        {
            if(stereo)LowerLight(camera);
            float elevation = sun && sun.isActiveAndEnabled ? -sun.transform.forward.y : 0f;
            material.SetVector("_WWOptics",new Vector4(cfg.MultiScatter ? 1f : 0f,cfg.Aerial*0.01f,
                elevation>0 ? daylight : 0f,storm));
            // TOD attenuates its single light across the entire overcast. Apply
            // local cloud extinction once, retaining daylight through the gaps.
            float gain = Mathf.Lerp(daylight, Mathf.Clamp01(daylight * 5),storm) *
                         Mathf.InverseLerp(0.065f, 0.22f, elevation);
            bool active = (casterCount > 0 || deck) && gain > 0.001f &&
                (cfg.CloudShadowStrength > 0 || cfg.SunShaftStrength > 0);
            if (active != lightPass)
            {
                if (stereo) { RemoveLightBinding(); lightPass=active; }
                else RecordMono(VolumeSize, active);
            }
            // Snap the projected sea-level grid in absolute space. Origin rebases
            // and camera motion must not drag the pattern over the terrain.
            float pitch = LightSpan / LightSize;
            var grid = new Vector4(Mathf.Round(eye.x / pitch) * pitch - eye.x,
                Mathf.Round(eye.z / pitch) * pitch - eye.z, LightSpan, eye.y);
            material.SetVector("_LightGrid", grid);
            seaLight = new Vector4(grid.x,grid.y,1f / LightSpan,cfg.CloudShadowStrength * gain * 0.01f);
            material.SetVector("_GapLight",new Vector4(1f,0.94f,0.84f,storm * gain * (1f-darkness)));
            material.SetVector("_SunEffects", active ? new Vector4(cfg.CloudShadowStrength * gain * 0.01f,
                cfg.SunShaftStrength * gain * 0.01f, cfg.CloudBaseAltM, cfg.CloudTopAltM) : Vector4.zero);
            bool regionalSky = regional.Apply(material, eye);
            float bow = sunlitRain * Mathf.InverseLerp(0.025f,0.15f,elevation) * Mathf.Clamp01(daylight*2) *
                (1f-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.12f,0.77f,darkness))) *
                (1f-Mathf.SmoothStep(0,1,Mathf.InverseLerp(3000,7000,eye.y)));
            if (deck) bow *= Mathf.Clamp01(1f-cfg.CloudDeckDensity*0.012f);
            material.SetVector("_WWBow",new Vector4(bow,eye.y,active?1f:0f,
                QualitySettings.activeColorSpace == ColorSpace.Linear ? 1f : 0f));
            mirrorRain = bow>0.001f && material.passCount>=6;
            mirrorAvailable = (casterCount > 0 || deck || distant || regionalSky || mirrorRain) && material.passCount >= 5;
            if (active || mirrorAvailable)
            {
                material.SetInt("_CasterCount", casterCount);
                material.SetVectorArray("_Casters", casters);
                material.SetVectorArray("_CasterShapes", casterShapes);
                material.SetVectorArray("_CasterFlashes", casterFlashes);
            }
        }
        Color tint = sun != null ? Color.Lerp(Color.white, sun.color, 0.5f) : Color.white;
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
