using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.NVIDIA;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

internal sealed class ReconstructionPass : IDisposable
{
    DepthTextureMode required;
    static readonly int SpatialTemp=Shader.PropertyToID("_SPGEasu");
    const CameraEvent Capture = CameraEvent.BeforeImageEffects;
    internal Camera camera;
    Camera present;
    GraphicsDevice device;
    DLSSContext context;
    GraphicsDeviceDebugView debug;
    Material inputs, spatial;
    internal bool fsr, native;
    internal int backend, qualityIndex, recorded=-1, guideFrame=-1;
    internal bool guides;
    internal RenderTexture diffuse, specular, normal;
    internal Vector2 jitter;
    internal bool reset;
    internal Matrix4x4 viewToClip,worldToView;
    internal CommandBuffer render;
    internal RenderTexture distance;
    internal TemporalBridge bridge;
    int missed;
    internal bool startingGuides;
    internal RenderTexture color, output, depth, motion;
    RenderTargetIdentifier[] eyeInputs;
    int eyeInputPass;
    internal RenderTexture opaque,reactive,composition;
    internal RenderTexture layer,cloud,farPaint;
    internal Transform aircraft;
    internal Func<Camera,Vector3[],RenderTexture> weather;
    internal Vector3 drift;
    internal int layerDraws,overlayDraws,farDraws;
    readonly Vector3[] travel=new Vector3[1];
    Vector3 lastTravel;
    Transform scanned;
    sealed class Rigid
    {
        public MeshRenderer source;
        public MeshFilter filter;
        public Matrix4x4 last;
        public int slot,frame;
        public bool body;
        public readonly MaterialPropertyBlock properties=new MaterialPropertyBlock();
    }
    readonly List<Rigid> parts=new List<Rigid>();
    readonly Dictionary<long,Rigid> tracked=new Dictionary<long,Rigid>();
    readonly List<MeshRenderer> scannedRenderers=new List<MeshRenderer>();
    float rescanAt;
    static readonly int BodyMotion=Shader.PropertyToID("_SPGBodyMotion");
    bool bodyMotion;
    readonly List<Material> slots=new List<Material>();
    readonly Plane[] frustum=new Plane[6];
    readonly MaterialPropertyBlock paintProperties=new MaterialPropertyBlock();
    internal Vector3 origin;
    internal object controller;
    object previousController;
    Vector3 previousOrigin;
    CommandBuffer snapshot;
    bool stereoInput,offscreenEye,attachedSnapshot;
    RenderTexture world;
    int width, height, frame, lastFrame;
    bool armed;
    readonly CameraDepthRequest depthRequest=new CameraDepthRequest();
    bool oldAA, oldTransparent, customProjection, jittered;
    Matrix4x4 oldProjection, oldNonJitter;
    Matrix4x4 previousVP;
    bool bound;
    Action<Exception> onError;
    bool pending;
    Vector3 lastPosition;
    SplitHistory splitHistory;
    Quaternion lastRotation;
    float lastFov, lastNear;
    static bool Alive(RenderTexture target) { return target && target.IsCreated(); }

    public bool Matches(Camera c)
    {
        return c==camera && width==c.pixelWidth && height==c.pixelHeight && (native || present) && TargetsReady(false);
    }

    // Stereo children use the XR target dimensions, not the parent camera's
    // pixelWidth. SR allocates its transparent pair on the first visible draw.
    internal bool TargetsReady(bool direct)
    {
        return camera && inputs && Alive(color) && (native || (Alive(output) && (direct || Alive(world)))) &&
            (required==DepthTextureMode.None || (Alive(depth) && Alive(motion))) &&
            ((backend<3 && ReferenceEquals(layer,null) && ReferenceEquals(opaque,null)) || (Alive(opaque) && Alive(layer))) &&
            (backend!=4 || (Alive(reactive) && Alive(composition))) &&
            (!guides || (Alive(farPaint) && Alive(diffuse) && Alive(normal) && Alive(specular) && Alive(distance))) &&
            (bridge==null || bridge.MatchesImages(this));
    }

    internal static float VerticalFov(Matrix4x4 projection,float fallback)
    {
        float y=Mathf.Abs(projection.m11);
        return y>1e-5f && !float.IsInfinity(y) && Mathf.Abs(projection.m33)<1e-5f ?
            2f*Mathf.Atan(1f/y) : fallback*Mathf.Deg2Rad;
    }

    public void Begin(Camera cam, Shader shader, Shader spatialShader, GraphicsDevice gpu, int mode, int preset, bool materials, Action<Exception> failure,
        int eye=0,int eyeWidth=0,int eyeHeight=0,bool direct=false)
    {
        onError = failure;
        camera = cam;
        device = gpu;
        width = eye==0 ? cam.pixelWidth : eyeWidth;
        height = eye==0 ? cam.pixelHeight : eyeHeight;
        backend=mode;
        qualityIndex=preset;
        guides=materials;
        native=mode==0;
        fsr=mode==2;
        required=guides || mode==1 || mode>=3 ? DepthTextureMode.Depth|DepthTextureMode.MotionVectors : DepthTextureMode.None;
        int w=width,h=height;
        DLSSQuality quality=DLSSQuality.MaximumQuality;
        bool useBridge=mode>=3 || (mode==1 && gpu==null);
        if(mode==1 && !useBridge)
        {
            quality = preset == 0 ? DLSSQuality.MaximumQuality :
                preset == 1 ? DLSSQuality.Balanced : DLSSQuality.MaximumPerformance;
            OptimalDLSSSettingsData opt;
            if (!device.GetOptimalSettings((uint)width, (uint)height, quality, out opt)
                || opt.outRenderWidth == 0 || opt.outRenderHeight == 0 || opt.outRenderWidth > width || opt.outRenderHeight > height)
                throw new NotSupportedException("No DLSS resolution for " + width + "x" + height);

            w = (int)opt.outRenderWidth; h = (int)opt.outRenderHeight;
        }
        if(useBridge)
        {
            float ratio=preset==0?1.5f:preset==1?(mode==4?1.7f:1f/.58f):2f;
            w=Mathf.RoundToInt(width/ratio);h=Mathf.RoundToInt(height/ratio);
        }
        if(fsr)
        {
            float ratio=preset==0?1.5f:preset==1?1.7f:2f;
            w=Mathf.RoundToInt(width/ratio);h=Mathf.RoundToInt(height/ratio);
            spatial=new Material(spatialShader){hideFlags=HideFlags.HideAndDontSave};
            spatial.SetVector("_Dimensions",new Vector4(w,h,width,height));
            spatial.SetFloat("_Stops",1.0f);
        }
        inputs=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
        inputs.SetVector("_SPGSourceUV",new Vector4(1,1,0,0));
        if(!native && !direct)world=Target("Color",w,h,RenderTextureFormat.ARGBHalf,24);
        color=Target("Input",w,h,RenderTextureFormat.ARGBHalf);
        if(required!=DepthTextureMode.None)
        {
            depth=Target("Depth",w,h,RenderTextureFormat.RFloat);
            motion=Target("Motion",w,h,RenderTextureFormat.RGHalf);
        }
        if(guides)
        {
            startingGuides=true;
            farPaint=Target("Distant paint",w,h,RenderTextureFormat.ARGBHalf,24);
            diffuse=Target("Diffuse and linear depth",w,h,RenderTextureFormat.ARGBHalf,0,true);
            normal=Target("World normal and roughness",w,h,RenderTextureFormat.ARGBHalf,0,true);
            specular=Target("Specular and hit distance",w,h,RenderTextureFormat.ARGBHalf,0,true);
            distance=Target("Specular hit distance",w,h,RenderTextureFormat.RFloat,0,true);
            startingGuides=false;
        }
        if(!native)output=Target(SPGReconstruction.Methods[mode],width,height,RenderTextureFormat.ARGBHalf,0,!fsr);
        render=new CommandBuffer {name=mode>=3?"SPGraphics Temporal":fsr?"SPGraphics FSR1":native?"SPGraphics Guides":"SPUpscale DLSS"};
        stereoInput=eye!=0;
        offscreenEye=stereoInput && !direct;
        if(mode>=3)
        {
            CreateLayers(w,h);
            cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,snapshot);
            attachedSnapshot=true;
            if(mode==4)
            {
                reactive=Target("FSR reactive",w,h,RenderTextureFormat.R8);
                composition=Target("FSR composition",w,h,RenderTextureFormat.R8);
                inputs.SetTexture("_SPGVelocity",motion);
                inputs.SetTexture("_SPGReactive",reactive);
            }
        }
        if(useBridge)bridge=new TemporalBridge(this,eye);
        if(direct)return; // The XR stack owns the two events and its render targets.
        if(mode==1 && !useBridge)
        {
            var init = new DLSSCommandInitializationData {
                inputRTWidth = (uint)w, inputRTHeight = (uint)h, outputRTWidth = (uint)width,
                outputRTHeight = (uint)height, quality = quality
            };
            init.SetFlag(DLSSFeatureFlags.DepthInverted, SystemInfo.usesReversedZBuffer);
            init.SetFlag(DLSSFeatureFlags.IsHDR, QualitySettings.activeColorSpace == ColorSpace.Linear);
            init.SetFlag(DLSSFeatureFlags.MVLowRes, true);
            debug = device.CreateDebugView();
            context = device.CreateFeature(render, init);
            if (context == null) throw new InvalidOperationException("Could not create DLSS context");
            Graphics.ExecuteCommandBuffer(render);
            render.Clear();
        }
        camera.AddCommandBuffer(Capture, render);
        depthRequest.Require(camera,required);
        oldNonJitter = camera.nonJitteredProjectionMatrix;
        bound = true;
        if(eye!=0)
        {
            // One fullscreen triangle per eye, with all three inputs at the
            // same resolution. Leave other backends and desktop passes alone.
            eyeInputPass=inputs.FindPass("XR_INPUTS");
            if(eyeInputPass>=0 && SystemInfo.supportedRenderTargetCount>=3)
            {
                eyeInputs=new RenderTargetIdentifier[]{color,depth,motion};
                inputs.SetTexture("_MainTex",world);
            }
            camera.targetTexture=world;
            return;
        }

        if(native){Camera.onPreCull+=BeforeCamera;return;}
        // Present between the world and near cameras. Stock effects and UI keep the native viewport.
        var go = new GameObject("SPUpscale Output") { hideFlags = HideFlags.HideAndDontSave };
        present = go.AddComponent<Camera>();
        present.depth = cam.depth + 0.25f;
        present.clearFlags = CameraClearFlags.SolidColor;
        present.backgroundColor = Color.black;
        present.cullingMask = 0;
        present.allowHDR = false;
        present.allowMSAA = cam.allowMSAA;
        present.useOcclusionCulling = false;
        present.stereoTargetEye = StereoTargetEyeMask.None;
        var screen = go.AddComponent<SPGOutput>();
        screen.frame = output;
        screen.material = inputs;
        screen.resolveEdges=mode==4;
        Camera.onPreCull += BeforeCamera;
        AfterGuidesAttached(cam);
        Debug.Log("[SPGraphics] " + SPGReconstruction.Methods[mode] + " " + w + "x" + h + " -> " + width + "x" + height + " " + cam.name);
    }

    static RenderTexture Target(string name, int w, int h, RenderTextureFormat format, int z = 0, bool rw = false)
    {
        var rt = new RenderTexture(w,h,z,format,RenderTextureReadWrite.Linear) {
            name = "SPUpscale " + name, hideFlags = HideFlags.HideAndDontSave, enableRandomWrite = rw,
            wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        if (!rt.Create()) { Object.Destroy(rt); throw new InvalidOperationException("Cannot allocate " + name); }
        return rt;
    }

    internal static float Halton(int i, int radix)
    {
        float x = 0, weight = 1;
        while (i > 0) { weight /= radix; x += weight * (i % radix); i /= radix; }
        return x;
    }

    // Unity view space looks down -Z. Adding to m02/m12 therefore moves an
    // image point in the opposite direction. Report that displacement to DLSS
    // in input pixels, before the plugin's existing Y-axis conversion.
    internal static Vector2 ApplyJitter(ref Matrix4x4 projection, int sample, int w, int h, bool fsr31=false)
    {
        var offset = new Vector2(0.5f - Halton(sample, 2), 0.5f - Halton(sample, 3));
        // Use the unmirrored Halton sequence for FSR's image offset.
        if(fsr31)offset=-offset;
        projection.m02 -= 2f * offset.x / w;
        projection.m12 -= 2f * offset.y / h;
        return offset;
    }

    internal void RenderEye()
    {
        bridge.Check();
        depthRequest.Require(camera,required);
        camera.allowMSAA=false;
        Prepare();
        camera.Render();
    }

    internal void DirectRect(Rect rect)
    {
        inputs.SetVector("_SPGSourceUV",new Vector4(rect.width,-rect.height,rect.x,rect.yMax));
    }

    internal void DirectColor(CommandBuffer cb)
    {
        cb.Blit(BuiltinRenderTextureType.CameraTarget,color,inputs,3);
    }

    // Winds needs the request before rendering. Its movement, however,
    // belongs to the current eye's reset decision made in DirectInputs.
    RenderTexture nextCloud;
    float nextCloudAttempt;
    RenderTexture CloudMotion(Func<Camera,Vector3[],RenderTexture> provider)
    {
        if(provider==null || Time.realtimeSinceStartup<nextCloudAttempt)return null;
        try
        {
            var result=provider(camera,travel);
            return result && result.IsCreated() ? result : null;
        }
        catch(Exception e)
        {
            // One optional weather input must not disable the temporal backend.
            nextCloudAttempt=Time.realtimeSinceStartup+2;
            Debug.LogWarning("[SPGraphics] Cloud motion unavailable: "+e.Message);
            return null;
        }
    }
    internal void DirectClouds(Func<Camera,Vector3[],RenderTexture> provider)
    {
        nextCloud=CloudMotion(provider);
    }

    internal void DirectInputs(CommandBuffer cb,CommandBuffer beforeAlpha,Matrix4x4 lens,Matrix4x4 raster,
        Matrix4x4 view,Vector2 offset,
        Vector3 worldOrigin,object current)
    {
        bridge.Check();
        var delta=worldOrigin-previousOrigin;
        var pos=camera.transform.position;
        var rotation=camera.transform.rotation;
        reset=recorded<0 || recorded!=Time.frameCount-1 || current!=previousController ||
            (pos-lastPosition+delta).sqrMagnitude>10000 || Mathf.Abs(Quaternion.Dot(rotation,lastRotation))<.94f ||
            Mathf.Abs(lens.m00-lastFov)>.05f || Mathf.Abs(camera.nearClipPlane-lastNear)>1;
        previousOrigin=origin=worldOrigin;lastPosition=pos;lastRotation=rotation;previousController=current;
        lastFov=lens.m00;lastNear=camera.nearClipPlane;
        worldToView=view;viewToClip=GL.GetGPUProjectionMatrix(lens,false);jitter=offset;
        inputs.SetVector("_DepthAB",new Vector4(viewToClip.m22,viewToClip.m23,1f/color.width,1f/color.height));
        var vp=viewToClip*view;
        inputs.SetMatrix("_PreviousClip",reset?Matrix4x4.identity:previousVP*Matrix4x4.Translate(delta)*vp.inverse);
        inputs.SetFloat("_Rebased",delta.sqrMagnitude>1?1:0);
        inputs.SetFloat("_ResetMotion",reset?1:0);
        frame++;
        inputs.SetMatrix("_RasterVP",GL.GetGPUProjectionMatrix(raster,false)*view);
        GeometryUtility.CalculateFrustumPlanes(raster*view,frustum);
        ApplyClouds(previousVP,nextCloud);
        Layers(vp,previousVP,cb,beforeAlpha,delta);
        if(layerDraws>0)cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        previousVP=vp;
        cb.Blit(Texture2D.blackTexture,depth,inputs,0);
        if(layerDraws>0)cb.Blit(BuiltinRenderTextureType.CameraTarget,motion,inputs,1);
        else cb.Blit(Texture2D.blackTexture,motion,inputs,1);
        if(bodyMotion)cb.ReleaseTemporaryRT(BodyMotion);
        cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        recorded=Time.frameCount;
    }

    public void Schedule()
    {
        if(bridge!=null)bridge.Check();
        if (context!=null && frame == 24)
        {
            device.UpdateDebugView(debug);
            bool ready = false;
            // A previous mode can have the same output size while its feature is retiring.
            foreach (var info in debug.dlssFeatureInfos)
                if (info.validFeature && info.initData.quality == context.initData.quality &&
                    info.initData.inputRTWidth == color.width && info.initData.inputRTHeight == color.height &&
                    info.initData.outputRTWidth == width && info.initData.outputRTHeight == height &&
                    info.execData.subrectWidth == color.width && info.execData.subrectHeight == color.height)
                    ready = true;
            Debug.Log("[SPGraphics] NGX " + debug.ngxVersion + " valid=" + ready + " " + SystemInfo.graphicsDeviceType +
                " " + color.width + "x" + color.height + " -> " + width + "x" + height);
            if (!ready) throw new InvalidOperationException("DLSS feature not active");
        }
        oldAA = camera.allowMSAA;
        jittered = false;
        oldTransparent = camera.useJitteredProjectionMatrixForTransparentRendering;
        depthRequest.Require(camera,required);
        if(native){pending=true;return;}
        armed = true;
        camera.allowMSAA = false;
        // Unity chooses the render buffers before culling. Leave targetTexture unset
        // until SP1 and its camera observers have chosen world distances and layers.
        camera.SetTargetBuffers(world.colorBuffer, world.depthBuffer);
        pending = true;
    }

    void CreateLayers(int w,int h,bool direct=false)
    {
        layer=Target("Independent motion",w,h,RenderTextureFormat.ARGBHalf,24);
        layer.filterMode=FilterMode.Point;
        inputs.SetTexture("_SPGLayer",layer);
        opaque=Target("Before transparency",w,h,RenderTextureFormat.ARGBHalf);
        inputs.SetTexture("_SPGOpaque",opaque);
        if(direct)return;
        snapshot=new CommandBuffer{name="SPGraphics before transparency"};
        snapshot.Blit(BuiltinRenderTextureType.CameraTarget,opaque,inputs,3);
        snapshot.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    // Names describe the stock prefab role. Cache by object, not by its
    // ancestry: a reparent still sees the new chain on the next survey.
    Dictionary<Transform,int> roles=new Dictionary<Transform,int>();
    Dictionary<Transform,int> priorRoles=new Dictionary<Transform,int>();
    readonly Dictionary<Shader,string> shaderNames=new Dictionary<Shader,string>();
    string ShaderName(Shader shader)
    {
        if(!shaderNames.TryGetValue(shader,out var name))shaderNames[shader]=name=shader.name;
        return name;
    }

    int Role(Transform part)
    {
        if(roles.TryGetValue(part,out var role))return role;
        if(!priorRoles.TryGetValue(part,out role))
        {
            var name=part.name;
            if(name.IndexOf("PropBlur",StringComparison.OrdinalIgnoreCase)>=0)role|=1;
            if(name.IndexOf("Propeller",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.IndexOf("Blade",StringComparison.OrdinalIgnoreCase)>=0)role|=2;
        }
        roles.Add(part,role);
        return role;
    }

    void ScanParts()
    {
        tracked.Clear();
        if(aircraft && scanned==aircraft)
            foreach(var item in parts)
                if(item.source)tracked[((long)item.source.GetInstanceID()<<32)|(uint)item.slot]=item;
        var old=priorRoles;priorRoles=roles;roles=old;
        roles.Clear();
        if(!aircraft || scanned!=aircraft){priorRoles.Clear();shaderNames.Clear();}
        scanned=aircraft;
        rescanAt=Time.realtimeSinceStartup+.75f;
        parts.Clear();
        if(!aircraft)return;
        // Preserve every eligible slot's history even when culled. A fixed
        // prefix drops visible surfaces on larger aircraft at origin changes.
        aircraft.GetComponentsInChildren(false,scannedRenderers);
        foreach(var r in scannedRenderers)
        {
            if(!r || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy ||
               r.isPartOfStaticBatch || r.shadowCastingMode==ShadowCastingMode.ShadowsOnly)continue;
            int kind=0;
            for(var t=r.transform;t && t!=aircraft;t=t.parent)kind|=Role(t);
            bool blade=(kind&2)!=0,blur=(kind&1)!=0;
            var filter=r.GetComponent<MeshFilter>();
            if(!filter || !filter.sharedMesh)continue;
            r.GetSharedMaterials(slots);
            int count=Mathf.Min(slots.Count,filter.sharedMesh.subMeshCount);
            for(int j=0;j<count;j++)
            {
                var m=slots[j];
                var shader=m?m.shader:null;
                if(!shader)continue;
                var name=ShaderName(shader);
                if(name=="Jundroo/DoNothingShader")continue;
                bool body=!blade && !blur && m.renderQueue<=2500 &&
                    !name.StartsWith("Custom/TransparentPartShader",StringComparison.Ordinal);
                long id=((long)r.GetInstanceID()<<32)|(uint)j;
                if(!tracked.TryGetValue(id,out var item) || item.source!=r || item.filter!=filter)
                    item=new Rigid{source=r,filter=filter,slot=j,frame=-1};
                item.body=body;
                item.properties.SetFloat("_LayerKind",body?2:blade && !blur && m.renderQueue<=2500?1:0);
                parts.Add(item);
            }
        }
        // Keep the overlay and opaque draws contiguous. Their motion can
        // coexist at a pixel, even when the overlay is almost transparent.
        parts.Sort((a,b)=>a.body.CompareTo(b.body));
        slots.Clear();
        scannedRenderers.Clear();
        tracked.Clear();
    }

    // Contacts and cliff detail can reattach the air pass while RR/FSR keep
    // the same opaque snapshot. Capture the finished opaque scene in both
    // inputs or the air pass itself will look like a transparent surface.
    internal void AfterAirAttached(Camera cam)
    {
        if(camera!=cam || !attachedSnapshot || stereoInput || backend<3)return;
        camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,snapshot);
        camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,snapshot);
    }

    void Layers(Matrix4x4 vp,Matrix4x4 old,CommandBuffer commands,CommandBuffer beforeAlpha=null,Vector3 shift=default(Vector3))
    {
        if(scanned!=aircraft || (!scanned && parts.Count!=0) ||
            (aircraft && Time.realtimeSinceStartup>=rescanAt))ScanParts();
        bodyMotion=false;
        bool lazy=stereoInput || backend==1;
        if(lazy && attachedSnapshot)
        {
            camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,snapshot);
            attachedSnapshot=false;
        }
        if(!lazy)
        {
            commands.SetRenderTarget(layer);
            commands.ClearRenderTarget(true,true,Color.clear);
        }
        layerDraws=overlayDraws=0;
        float scale=Mathf.Max(Mathf.Abs(viewToClip.m00),Mathf.Abs(viewToClip.m11));
        var eye=camera.transform.position;
        foreach(var item in parts)
        {
            var r=item.source;
            if(!r || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy || !item.filter ||
                (camera.cullingMask & (1<<r.gameObject.layer))==0)continue;
            var mesh=item.filter.sharedMesh;
            if(!mesh || mesh.subMeshCount<=item.slot)continue;
            var model=r.localToWorldMatrix;
            // Ordinary opaque motion already comes from Unity. Supply its
            // rigid velocity at a rebase or when tracking a fast part could
            // exceed the camera-motion tolerance and turn it into scenery.
            bool draw=!reset && item.frame==frame-1;
            if(draw)draw=GeometryUtility.TestPlanesAABB(frustum,r.bounds);
            // Direct XR also rejects engine vectors outside the shader's
            // tolerance. Apply the desktop bound there. Manual eye cameras
            // need a tighter bound even during a smooth chase.
            if(draw && item.body && shift.sqrMagnitude<=1)
            {
                var centre=mesh.bounds.center;
                var travel=model.MultiplyPoint3x4(centre)+shift-item.last.MultiplyPoint3x4(centre);
                // The centre of a propeller can be stationary even as the
                // tips travel quickly. Bound the additional linear motion.
                var e=mesh.bounds.extents;
                Vector3 x=(model.GetColumn(0)-item.last.GetColumn(0))*e.x;
                Vector3 y=(model.GetColumn(1)-item.last.GetColumn(1))*e.y;
                Vector3 z=(model.GetColumn(2)-item.last.GetColumn(2))*e.z;
                float swing=x.sqrMagnitude+y.sqrMagnitude+z.sqrMagnitude;
                float bound=swing<1e-10f ? travel.sqrMagnitude : 2*travel.sqrMagnitude+6*swing;
                float limit=offscreenEye ? .000004f : .0004f;
                draw=bound*scale*scale>limit*r.bounds.SqrDistance(eye);
            }
            if(draw)
            {
                if(lazy && !item.body && overlayDraws==0)
                {
                    if(!layer)CreateLayers(color.width,color.height,beforeAlpha!=null);
                    commands.SetRenderTarget(layer);
                    commands.ClearRenderTarget(true,true,Color.clear);
                    // The XR cloud buffer is attached to this eye for the duration
                    // of Render(). Capture after it so clouds cannot activate glass.
                    if(beforeAlpha!=null)
                    {
                        beforeAlpha.Blit(BuiltinRenderTextureType.CameraTarget,opaque,inputs,3);
                        beforeAlpha.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                    }
                    else
                    {
                        camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,snapshot);
                        attachedSnapshot=true;
                    }
                }
                if(item.body && !bodyMotion)
                {
                    // Draw the opaque layer once, only on frames that need it.
                    // The shader limits valid screen velocity to +/- 0.48.
                    commands.GetTemporaryRT(BodyMotion,color.width,color.height,24,FilterMode.Point,
                        RenderTextureFormat.RGHalf,RenderTextureReadWrite.Linear);
                    commands.SetRenderTarget(BodyMotion);
                    commands.ClearRenderTarget(true,true,new Color(2,2,0,0));
                    bodyMotion=true;
                }
                // Both object matrices already contain their own frame's floating origin.
                item.properties.SetMatrix("_OldObject",old*item.last);
                item.properties.SetMatrix("_NowObject",vp*model);
                commands.DrawMesh(mesh,model,inputs,item.slot,6,item.properties);
                layerDraws++;
                if(!item.body)overlayDraws++;
            }
            item.frame=frame;
            item.last=model;
        }
        inputs.SetFloat("_HasLayer",overlayDraws>0?1:0);
        inputs.SetFloat("_HasBodyMotion",bodyMotion?1:0);
    }

    void ApplyClouds(Matrix4x4 old,RenderTexture current)
    {
        bool changed=!ReferenceEquals(cloud,current);
        // The provider can attach a new cloud pass without a motion
        // texture (for example below Ultra). Keep the copy last then too.
        if(changed || (weather!=null && !current))AfterAirAttached(camera);
        cloud=current;
        drift=!changed && cloud && !reset ? travel[0]-lastTravel : Vector3.zero;
        lastTravel=travel[0];
        if(drift.sqrMagnitude>10000)drift=Vector3.zero;
        inputs.SetVector("_CloudDeltaClip",old*new Vector4(drift.x,drift.y,drift.z,0));
        inputs.SetTexture("_SPGCloudMoment",cloud);
        inputs.SetFloat("_HasCloud",cloud?1:0);
    }

    internal void DrawDistant(List<MeshRenderer> surfaces)
    {
        farDraws=0;
        render.SetRenderTarget(farPaint);
        render.ClearRenderTarget(true,true,Color.clear);
        foreach(var r in surfaces)
        {
            if(farDraws>=160)break;
            if(!r || !r.enabled || !r.gameObject.activeInHierarchy || r.forceRenderingOff ||
               (camera.cullingMask & (1<<r.gameObject.layer))==0)continue;
            var bounds=r.bounds;
            if(bounds.SqrDistance(camera.transform.position)>60000f*60000f || !GeometryUtility.TestPlanesAABB(frustum,bounds))continue;
            var filter=r.GetComponent<MeshFilter>();
            var mesh=filter?filter.sharedMesh:null;
            if(!mesh || !mesh.HasVertexAttribute(VertexAttribute.Color))continue;
            var mat=r.sharedMaterial;
            var source=mat?mat.shader:null;
            if(!source)continue;
            string shader=ShaderName(source);
            bool coast=shader=="WorldWonders/Coast",needle=shader=="WorldWonders/Needle";
            if(!coast && !needle && shader!="WorldWonders/Garden" && shader!="SimplePlanes/Vertex Colored")continue;
            bool city=coast && mat.GetFloat("_City")>.5f;
            paintProperties.Clear();
            paintProperties.SetVector("_PaintMode",new Vector4(coast?1:needle?2:shader=="WorldWonders/Garden"?3:0,city?1:0,0,0));
            var map=city?mat.GetTexture("_Field"):needle?mat.mainTexture:null;
            if(map)paintProperties.SetTexture("_PaintMap",map);
            var grain=coast?mat.GetTexture("_Grain"):null;
            paintProperties.SetTexture("_GrainMap",grain?grain:Texture2D.grayTexture);
            render.DrawMesh(mesh,r.localToWorldMatrix,inputs,0,7,paintProperties);
            farDraws++;
        }
        render.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    struct SplitHistory
    {
        Vector3 lastMove;
        float lastSeconds;
        bool wasPaired;

        public bool Update(int method,bool stereo,float prior,float next,Vector3 move,
            float rotationDot,float fovDelta,float seconds,bool paired)
        {
            bool keep=Mathf.Abs(next-prior)<=1f || (method==4 && !stereo && wasPaired && paired &&
                prior>=.4f && prior<=10f && next>=.4f && next<=10f &&
                Mathf.Abs(next-prior)<=2.5f && move.sqrMagnitude<=4.5f*4.5f &&
                rotationDot>=.999f && fovDelta<=.5f && Continuous(prior,next,move,seconds));
            lastMove=move;
            lastSeconds=seconds;
            wasPaired=paired;
            return !keep;
        }

        bool Continuous(float prior,float next,Vector3 move,float seconds)
        {
            if(!(seconds>0 && lastSeconds>0))return false;
            float ratio=seconds/lastSeconds;
            if(!(ratio>=.5f && ratio<=2f && (move-lastMove*ratio).sqrMagnitude<=1f))return false;

            // AGL changes with the ground under the camera. Bound its grade
            // by 1 in 2. At .4/.7 and 10 m the split saturates, so only the
            // excess on the unclamped side implies a change of ground height.
            float fall=next-prior-move.y;
            if(prior<=.7f || next==10f)fall=Mathf.Max(0,fall);
            if(next<=.7f || prior==10f)fall=Mathf.Min(0,fall);
            return Mathf.Abs(fall)<=.5f || fall*fall<=.25f*(move.x*move.x+move.z*move.z);
        }
    }

    bool SplitCut(Camera plane,Vector3 move,float rotationDot,float fovDelta,float seconds)
    {
        return splitHistory.Update(backend,stereoInput,lastNear,camera.nearClipPlane,move,
            rotationDot,fovDelta,seconds,FlightCameraPair.Lighting(camera,plane));
    }

    void Prepare()
    {
        oldProjection = camera.projectionMatrix;
        float fov=VerticalFov(oldProjection,camera.fieldOfView)*Mathf.Rad2Deg;
        var pos = camera.transform.position;
        var rot = camera.transform.rotation;
        Vector3 shift=origin-previousOrigin;
        previousOrigin=origin;
        Vector3 move=pos-lastPosition+shift;
        float rotationDot=Mathf.Abs(Quaternion.Dot(lastRotation,rot));
        float fovDelta=Mathf.Abs(lastFov-fov);
        bool cut = frame == 0 || controller!=previousController || Time.frameCount != lastFrame + 1 ||
            move.sqrMagnitude>10000 || rotationDot<.94f || fovDelta>3f;
        if(cut)splitHistory=default;
        // SP can replace CameraPlane without replacing the world camera or
        // recreating the FSR context. Evaluate the current link before culling.
        else cut=SplitCut(backend==4 && !stereoInput ? FlightCameraPair.FindPlane(camera) : null,
            move,rotationDot,fovDelta,Time.deltaTime);
        previousController=controller;
        lastFrame = Time.frameCount;
        lastPosition = pos;
        lastRotation = rot;
        lastFov = fov;
        lastNear = camera.nearClipPlane;
        int sample = (frame++ & 31) + 1;
        // Compare projections in the SAME viewport. The rounded internal
        // target may have a different aspect from the screen. Assigning its
        // automatic lens to the screen would freeze future FOV/clip changes.
        if(!native)
        {
            if(context!=null || bridge!=null)
            {
                camera.ResetProjectionMatrix();
                customProjection=camera.projectionMatrix!=oldProjection;
                if(customProjection)camera.projectionMatrix=oldProjection;
                jittered=true;
            }
            camera.targetTexture = world;
        }
        if (!native && frame == 3) Debug.Log("[SPGraphics] World viewport " + camera.pixelWidth + "x" + camera.pixelHeight + " target=" + camera.targetTexture + " far=" + camera.farClipPlane + " z=" + oldProjection.m22.ToString("F8") + " commands=" + camera.commandBufferCount);
        viewToClip=GL.GetGPUProjectionMatrix(oldProjection,false);
        worldToView=camera.worldToCameraMatrix;
        reset=cut;
        jitter=Vector2.zero;
        if(context!=null || bridge!=null)
        {
            camera.nonJitteredProjectionMatrix = oldProjection;
            var p = oldProjection;
            jitter = ApplyJitter(ref p, sample, color.width, color.height, backend==4);
            camera.projectionMatrix = p;
            camera.useJitteredProjectionMatrixForTransparentRendering = true;
        }

        // Compare Unity's velocity to camera-only motion in non-jittered UV space.
        // Map the new local coordinate system to the previous one on a rebase.
        Matrix4x4 vp = GL.GetGPUProjectionMatrix(oldProjection, false) * camera.worldToCameraMatrix;
        inputs.SetMatrix("_PreviousClip", cut ? Matrix4x4.identity : previousVP * Matrix4x4.Translate(shift) * vp.inverse);
        inputs.SetFloat("_Rebased",shift.sqrMagnitude>1f?1:0);
        render.Clear();
        if(backend>=3 || guides || backend==1)
        {
            inputs.SetVector("_DepthAB",new Vector4(viewToClip.m22,viewToClip.m23,1f/color.width,1f/color.height));
            inputs.SetMatrix("_RasterVP",GL.GetGPUProjectionMatrix(camera.projectionMatrix,false)*worldToView);
            GeometryUtility.CalculateFrustumPlanes(camera,frustum);
        }
        if(backend>=3 || backend==1)
        {
            ApplyClouds(previousVP,CloudMotion(weather));
            Layers(vp,previousVP,render,null,shift);
        }
        previousVP = vp;
        if(eyeInputs!=null)
        {
            inputs.SetFloat("_ResetMotion",cut?1:0);
            render.SetRenderTarget(eyeInputs,BuiltinRenderTextureType.None);
            render.DrawProcedural(Matrix4x4.identity,inputs,eyeInputPass,MeshTopology.Triangles,3);
        }
        else if(native)render.Blit(BuiltinRenderTextureType.CameraTarget,color,inputs,3);
        else render.Blit(world,color,inputs,3);
        if(depth && eyeInputs==null)
        {
            inputs.SetFloat("_ResetMotion",cut?1:0);
            render.Blit(Texture2D.blackTexture, depth, inputs, 0);
            render.Blit(color, motion, inputs, 1);
            if(backend==4)
            {
                render.Blit(color,reactive,inputs,4);
                render.Blit(color,composition,inputs,5);
            }
        }
        if(bodyMotion)render.ReleaseTemporaryRT(BodyMotion);
        if(fsr)
        {
            render.GetTemporaryRT(SpatialTemp,width,height,0,FilterMode.Point,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
            render.Blit(color,SpatialTemp,spatial,0);
            render.Blit(SpatialTemp,output,spatial,1);
            render.ReleaseTemporaryRT(SpatialTemp);
        }
        if(context!=null)
        {
            context.executeData.mvScaleX = -color.width;
            context.executeData.mvScaleY = -color.height;
            context.executeData.subrectWidth = (uint)color.width;
            context.executeData.subrectHeight = (uint)color.height;
            context.executeData.jitterOffsetX = jitter.x;
            context.executeData.jitterOffsetY = jitter.y;
            context.executeData.preExposure = 1;
            context.executeData.invertYAxis = 1;
            context.executeData.reset = cut ? 1 : 0;
            var textures = new DLSSTextureTable { colorInput = color, colorOutput = output, depth = depth, motionVectors = motion };
            device.ExecuteDLSS(render, context, textures);
        }
        if(bridge!=null && backend!=3)bridge.Record(this,render);
        recorded=Time.frameCount;
        render.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    // The DXR callback appends the guides after the scene depth copy.
    internal void EndGuides()
    {
        // A rejected provider submission is not a fault in the DXR producer.
        // Resolve this frame spatially and retire the pass outside rendering.
        try
        {
            if(backend==3)bridge.Record(this,render);
            guideFrame=Time.frameCount;
        }
        catch(Exception e)
        {
            recorded=-1;
            render.Blit(color,output);
            onError(e);
        }
        render.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    // The guide producer is reattached when GI changes size. Keep the
    // missing-guide check behind it even if the RR pass itself survives.
    internal void AfterGuidesAttached(Camera cam)
    {
        if(cam!=camera || backend!=3 || stereoInput)return;
        Camera.onPreRender-=CheckGuides;
        Camera.onPreRender+=CheckGuides;
    }

    void CheckGuides(Camera cam)
    {
        if(cam!=camera || recorded!=Time.frameCount)return;
        if(guideFrame==Time.frameCount){missed=0;return;}
        render.Blit(color,output);
        render.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        if(++missed>=10)onError(new InvalidOperationException("Missing live DXR guides"));
    }

    // Earlier observers (ViewDistance, weather, ocean) need to see a screen camera.
    void BeforeCamera(Camera c)
    {
        if (c == present) Restore();
        if (!pending || c != camera) return;
        pending = false;
        try { Prepare(); }
        catch (Exception e)
        {
            // Keep the in-flight color path alive. The owner retires this
            // context at the next LateUpdate, outside camera callbacks.
            recorded=-1;
            render.Clear();
            if(!native && world && output)
            {
                render.Blit(world,output);
                render.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }
            onError(e);
        }
    }

    public void Restore()
    {
        if (!armed) return;
        armed = false;
        if (!camera) return;
        if (!camera.targetTexture || camera.targetTexture == world) camera.targetTexture = null;
        camera.allowMSAA = oldAA;
        camera.useJitteredProjectionMatrixForTransparentRendering = oldTransparent;
        if(jittered)
        {
            if(customProjection)camera.projectionMatrix=oldProjection;
            else camera.ResetProjectionMatrix();
            jittered=false;
        }
    }

    public void Dispose()
    {
        Camera.onPreCull -= BeforeCamera;
        Camera.onPreRender -= CheckGuides;
        shaderNames.Clear();
        SPGCleanup cleanup=default;
        try { Restore(); } catch(Exception e) { cleanup.Failed("camera target",e); }
        try { depthRequest.Release(); } catch(Exception e) { cleanup.Failed("camera depth",e); }
        try { if(bound && camera)camera.nonJitteredProjectionMatrix=oldNonJitter; }
        catch(Exception e) { cleanup.Failed("camera projection",e); }
        if(present)
        {
            present.enabled=false;
            Object.Destroy(present.gameObject);
        }
        if(render!=null)
        {
            try { if(camera)camera.RemoveCommandBuffer(Capture,render); }
            catch(Exception e) { cleanup.Failed("capture binding",e); }
            try
            {
                if(context!=null)
                {
                    render.Clear();
                    device.DestroyFeature(render,context);
                    Graphics.ExecuteCommandBuffer(render);
                }
            }
            catch(Exception e) { cleanup.Failed("DLSS context",e); }
            try { render.Release(); } catch(Exception e) { cleanup.Failed("capture buffer",e); }
        }
        if(snapshot!=null)
        {
            try { if(camera && attachedSnapshot)camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,snapshot); }
            catch(Exception e) { cleanup.Failed("snapshot binding",e); }
            try { snapshot.Release(); } catch(Exception e) { cleanup.Failed("snapshot buffer",e); }
        }
        try { if(bridge!=null)bridge.Dispose(); } catch(Exception e) { cleanup.Failed("temporal context",e); }
        try { if(debug!=null)device.DeleteDebugView(debug); } catch(Exception e) { cleanup.Failed("debug view",e); }
        Object.Destroy(opaque);
        Object.Destroy(layer);
        Object.Destroy(farPaint);
        Object.Destroy(reactive);
        Object.Destroy(composition);
        Object.Destroy(distance);
        Object.Destroy(inputs);
        Object.Destroy(spatial);
        Object.Destroy(diffuse);
        Object.Destroy(normal);
        Object.Destroy(specular);
        Object.Destroy(color);
        Object.Destroy(world);
        Object.Destroy(depth);
        Object.Destroy(motion);
        Object.Destroy(output);
    }
}
