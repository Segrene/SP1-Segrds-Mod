using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;
using SgModUi;
using Object=UnityEngine.Object;

// Render only the far world offscreen. The game's near camera, controllers,
// tablet and compositor still render directly into the original XR targets.
internal sealed class StereoWorld : IDisposable
{
    internal readonly ReconstructionPass[] passes=new ReconstructionPass[2];
    internal readonly Camera[] eyes=new Camera[2];
    internal readonly RenderTexture[] frames=new RenderTexture[2];
    internal TerrainLighting lighting;
    readonly LightingProfile profile=VrProfile();
    internal static LightingProfile VrProfile()
    {
        return new LightingProfile {Quality=3, RayQuality=2, RayReflections=false,
            SharpReflections=false, SecondBounce=false};
    }
    internal static void UpdateRays(SPGraphics host,TerrainLighting lighting,LightingProfile profile,
        Camera source,float sea,Vector3 origin,LightingSun sun)
    {
        bool water=host.vrWaterFrame==Time.frameCount && host.vrWater && host.vrSea;
        profile.RayReflections=water;
        lighting.Update(source,sea,origin,sun,profile,water?host.vrSea:host.vrFilter,water?host.vrWater:null);
    }
    SPGraphics host;
    Camera source;
    Material present;
    CommandBuffer blit;
    Action<Camera,Camera,Camera> weather;
    bool weatherPending;
    float weatherRetry;
    Transform aircraft;
    float nextAircraft;
    int mask, frame=-1, width, height, preset, scale, presentPass;
    CameraClearFlags clear;
    internal static readonly string[] Outputs={"100%","85%","75%","67%"};
    internal string Dimensions { get; private set; }
    // Keep both eyes on identical, even-sized outputs without changing the
    // near camera, the compositor, or the runtime's swapchain dimensions.
    internal static int WorldSize(int size,int level)
    {
        if(level==0)return size;
        float ratio=level==1?.85f:level==2?.75f:2f/3f;
        return Mathf.Min(size,Mathf.Max(2,2*Mathf.RoundToInt(size*ratio*.5f)));
    }
    bool redirected, dlss, rt, rendering,blitRecorded,preview;
    internal int pairs;
    internal string error;
    internal int Left { get {return dlss?passes[0].bridge.draws:0;} }
    internal int Right { get {return dlss?passes[1].bridge.draws:0;} }
    internal int LeftResets { get {return dlss?passes[0].bridge.resets:0;} }
    internal int RightResets { get {return dlss?passes[1].bridge.resets:0;} }
    internal int Rays { get {return lighting==null?0:lighting.dxr.Frames;} }
    internal bool Live { get {return lighting!=null && lighting.dxr.LiveActive;} }
    internal bool Mirror { get {return lighting!=null && lighting.dxr.MirrorActive;} }
    internal bool Matches(Camera cam,bool sr,bool rays,int quality,int output)
    {
        return source==cam && dlss==sr && rt==rays && preset==quality && scale==output &&
            width==XRSettings.eyeTextureWidth && height==XRSettings.eyeTextureHeight &&
            eyes[0] && eyes[1] && frames[0] && frames[1] && frames[0].IsCreated() && frames[1].IsCreated() &&
            (!sr || (passes[0]!=null && passes[1]!=null && passes[0].TargetsReady(false) && passes[1].TargetsReady(false)));
    }

    internal void Begin(SPGraphics owner,Camera cam,Shader inputs,bool sr,bool rays,int quality,int output)
    {
        host=owner;source=cam;dlss=sr;rt=rays;preset=quality;
        width=XRSettings.eyeTextureWidth;
        height=XRSettings.eyeTextureHeight;
        scale=output;
        if(width<256 || height<256 || !inputs || !inputs.isSupported)throw new NotSupportedException("XR targets");
        var winds=GameUi.FindType("WutheringWinds");
        if(winds!=null)
        {
            var method=winds.GetMethod("StereoWorldV1");
            if(method==null)throw new NotSupportedException("Update WutheringWinds for VR reconstruction");
            weather=(Action<Camera,Camera,Camera>)Delegate.CreateDelegate(typeof(Action<Camera,Camera,Camera>),method);
        }
        if(rt)lighting=owner.CreateVrLighting();
        for(int i=0;i<2;i++)
        {
            var go=new GameObject("SPG XR world "+i){hideFlags=HideFlags.HideAndDontSave};
            var eye=eyes[i]=go.AddComponent<Camera>();
            eye.enabled=false;
            eye.stereoTargetEye=StereoTargetEyeMask.None;
            eye.allowMSAA=false;
            eye.allowHDR=true;
            eye.renderingPath=RenderingPath.Forward;
            eye.depthTextureMode=DepthTextureMode.Depth;
            eye.useOcclusionCulling=false;
            eye.aspect=(float)width/height;
            if(sr)
            {
                var pass=passes[i]=new ReconstructionPass();
                pass.Begin(eye,inputs,null,null,1,preset,false,null,i+1,WorldSize(width,scale),WorldSize(height,scale));
                frames[i]=pass.output;
            }
            else
            {
                frames[i]=new RenderTexture(width,height,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                    {name="SPG XR native "+i,hideFlags=HideFlags.HideAndDontSave};
                if(!frames[i].Create())throw new InvalidOperationException("XR allocation failed");
                eye.targetTexture=frames[i];
            }
        }
        if(dlss)
            Debug.Log("[SPG XR] Paired DLSS submission="+TemporalBridge.Pair(passes[0].bridge,passes[1].bridge));
        present=new Material(inputs){hideFlags=HideFlags.HideAndDontSave};
        presentPass=present.FindPass("XR_PRESENT");
        if(presentPass<0)throw new InvalidOperationException("Missing XR presentation shader");
        Dimensions="DLSS "+eyes[0].targetTexture.width+"x"+eyes[0].targetTexture.height+
            " > "+frames[0].width+"x"+frames[0].height;
        present.SetTexture("_SPGRight",frames[1]);
        blit=new CommandBuffer{name="SPGraphics / Stereo world"};
        source.AddCommandBuffer(CameraEvent.BeforeImageEffects,blit);
        Camera.onPreCull+=Before;
        Camera.onPostRender+=After;
        Debug.Log("[SPG XR] World "+eyes[0].targetTexture.width+"x"+eyes[0].targetTexture.height+
            " -> "+frames[0].width+"x"+frames[0].height+" XR="+width+"x"+height+" DLSS="+sr+" RT="+rt);
    }

    internal static void SyncCulling(Camera source,Camera left,Camera right)
    {
        var distances=source.layerCullDistances;
        left.layerCullDistances=distances;
        right.layerCullDistances=distances;
        left.layerCullSpherical=right.layerCullSpherical=source.layerCullSpherical;
    }

    void Pose(int index)
    {
        var c=eyes[index];
        var eye=(Camera.StereoscopicEye)index;
        var v=source.GetStereoViewMatrix(eye);
        var inv=v.inverse;
        c.transform.SetPositionAndRotation(inv.GetColumn(3),Quaternion.LookRotation(-inv.GetColumn(2),inv.GetColumn(1)));
        c.nearClipPlane=source.nearClipPlane;
        c.farClipPlane=source.farClipPlane;
        c.fieldOfView=source.fieldOfView;
        c.cullingMask=source.cullingMask;
        c.clearFlags=source.clearFlags;
        c.backgroundColor=source.backgroundColor;
        c.worldToCameraMatrix=v;
        c.projectionMatrix=source.GetStereoProjectionMatrix(eye);
    }

    Vector3 origin;
    internal void Update(object controller,Func<Camera,Vector3[],RenderTexture> motion)
    {
        Restore();
        if(error!=null)throw new InvalidOperationException(error);
        if(!host.vrScene.Read(out origin,out var sea,out var sun))
            throw new InvalidOperationException("Missing world origin");
        if(dlss && Time.realtimeSinceStartup>=nextAircraft)
        {
            aircraft=host.airframe.PlayerRoot(out _);
            nextAircraft=Time.realtimeSinceStartup+.5f;
        }
        for(int i=0;i<2;i++)
        {
            // Lighting needs a preliminary pose. SR alone only uses the final XR pose.
            if(rt)Pose(i);
            if(dlss)
            {
                passes[i].origin=origin;passes[i].controller=controller;
                passes[i].aircraft=aircraft;passes[i].weather=motion;
            }
        }
        if(rt)
        {
            UpdateRays(host,lighting,profile,eyes[0],sea,origin,sun);
            if(lighting.Active)lighting.SetPartner(eyes[1]);
        }
    }

    void Before(Camera cam)
    {
        if(cam!=source || rendering || redirected || error!=null)return;
        if(source.cullingMask==0)
        {
            blit.Clear();
            blitRecorded=false;
            return;
        }
        rendering=true;
        var previous=RenderTexture.active;
        try
        {
            if(frame!=Time.frameCount)SyncCulling(source,eyes[0],eyes[1]);
            Pose(0);Pose(1);
            Vector3 l=eyes[0].transform.position,r=eyes[1].transform.position;
            float separation=(r-l).magnitude;
            if(!(separation>.025f && separation<.12f))throw new InvalidOperationException("Invalid eye separation "+separation);
            mask=source.cullingMask;
            clear=source.clearFlags;
            redirected=true;
            if(weather!=null && Time.realtimeSinceStartup>=weatherRetry)
            {
                // The provider may have moved some commands before throwing.
                // Always balance a partial attachment, including during disposal.
                if(weatherPending)RestoreWeather();
                if(!weatherPending)
                {
                    weatherPending=true;
                    try{weather(source,eyes[0],eyes[1]);}
                    catch(Exception ex){PauseWeather(ex);RestoreWeather();}
                }
            }
            if(frame!=Time.frameCount)
            {
                for(int i=0;i<2;i++)
                {
                    if(dlss)passes[i].RenderEye();
                    else eyes[i].Render();
                }
                frame=Time.frameCount;
                pairs++;
                if(pairs==8 || pairs==120)Debug.Log("[SPG XR] pairs="+pairs+" DLSS="+Left+"/"+Right+
                    " GI="+Live+" mirror="+Mirror+" ray passes="+Rays+" ipd="+separation);
            }
            present.SetVector("_SPGHead",(l+r)*.5f);
            present.SetVector("_SPGEyeAxis",r-l);
            // On startup present the independently rendered inputs until both
            // NGX contexts have reported at least one successful evaluation.
            bool warm=dlss && (Left==0 || Right==0);
            // Eye outputs are stable for this StereoWorld lifetime. Only the
            // material's head pose changes on a normal frame.
            if(!blitRecorded || warm!=preview)
            {
                blit.Clear();
                present.SetTexture("_SPGRight",warm?passes[1].color:frames[1]);
                blit.Blit(warm?passes[0].color:frames[0],BuiltinRenderTextureType.CameraTarget,present,presentPass);
                preview=warm;
                blitRecorded=true;
            }
            // The eye cameras already rendered the sky. Only depth needs clearing
            // on the source before presenting the full-screen pair.
            if(clear==CameraClearFlags.Skybox)source.clearFlags=CameraClearFlags.Depth;
            source.cullingMask=0;
        }
        catch(Exception ex)
        {
            error=ex.Message;
            Debug.LogWarning("[SPG XR] World failed: "+ex);
            blit.Clear();
            Restore();
        }
        finally{RenderTexture.active=previous;rendering=false;}
    }

    void After(Camera cam){if(cam==source && !rendering)Restore();}
    void Restore()
    {
        if(!redirected)return;
        redirected=false;
        if(source){source.cullingMask=mask;source.clearFlags=clear;}
        RestoreWeather();
    }

    void PauseWeather(Exception ex)
    {
        if(Time.realtimeSinceStartup>=weatherRetry)
            Debug.LogWarning("[SPG XR] Weather unavailable: "+ex.Message);
        weatherRetry=Time.realtimeSinceStartup+2f;
    }

    void RestoreWeather()
    {
        if(!weatherPending)return;
        try{weather(source,null,null);weatherPending=false;}
        catch(Exception ex){PauseWeather(ex);}
    }

    public void Dispose()
    {
        Camera.onPreCull-=Before;
        Camera.onPostRender-=After;
        Restore();
        RestoreWeather();
        if(blit!=null)
        {
            if(source)source.RemoveCommandBuffer(CameraEvent.BeforeImageEffects,blit);
            blit.Release();
        }
        if(lighting!=null)lighting.Release();
        if(present)Object.Destroy(present);
        for(int i=0;i<2;i++)
        {
            if(eyes[i])eyes[i].targetTexture=null;
            if(passes[i]!=null)passes[i].Dispose();
            else if(frames[i])Object.Destroy(frames[i]);
            if(eyes[i])Object.Destroy(eyes[i].gameObject);
        }
    }
}

// DX12 Multi Pass only. Reuse the game's world camera and expand its
// sub-rectangle separately in each eye before the native near pass.
internal sealed class DirectWorld : IDisposable
{
    internal static readonly string[] Scales={"Native","75%","50%","37.5%"};
    internal readonly string Status;
    readonly Camera world,near;
    readonly Rect area;
    readonly int level,width,height;
    readonly CommandBuffer resolve;
    static readonly Rect Full=new Rect(0,0,1,1);

    internal static bool Stack(Camera c,Camera n)
    {
        return c && n && c!=n && n.isActiveAndEnabled && n.stereoEnabled && n.rect==Full &&
            !c.targetTexture && !n.targetTexture && n.depth>c.depth &&
            n.clearFlags==CameraClearFlags.Depth && n.actualRenderingPath==RenderingPath.Forward &&
            c.actualRenderingPath==RenderingPath.Forward && XRSettings.renderViewportScale==1f &&
            c.stereoTargetEye==StereoTargetEyeMask.Both && n.stereoTargetEye==StereoTargetEyeMask.Both;
    }
    internal static bool Compatible(Camera c,Camera n)
    {
        return Stack(c,n) && c.rect==Full && XRSettings.eyeTextureWidth>=512 && XRSettings.eyeTextureHeight>=512;
    }
    internal bool Matches(Camera c,Camera n,int choice)
    {
        return choice==level && world==c && near==n && Stack(c,n) && c.rect==area &&
            width==XRSettings.eyeTextureWidth && height==XRSettings.eyeTextureHeight;
    }
    internal DirectWorld(Camera c,Camera n,int choice)
    {
        world=c;near=n;level=choice;
        width=XRSettings.eyeTextureWidth;height=XRSettings.eyeTextureHeight;
        float ratio=choice==1?.75f:choice==2?.5f:.375f;
        int w=2*Mathf.RoundToInt(width*ratio*.5f),h=2*Mathf.RoundToInt(height*ratio*.5f);
        area=new Rect(0,0,(float)w/width,(float)h/height);
        Status="Linear "+w+"x"+h+" / native cockpit";
        resolve=new CommandBuffer{name="SPGraphics / World before cockpit"};
        try
        {
            Stretch(resolve,area,width,height,RenderTextureFormat.ARGB32);
            n.AddCommandBuffer(CameraEvent.BeforeForwardOpaque,resolve);
            c.rect=area;
        }
        catch{Dispose();throw;}
    }
    internal static void Stretch(CommandBuffer cb,Rect area,int width,int height,RenderTextureFormat format)
    {
        int temp=Shader.PropertyToID("_SPGDirectWorld");
        cb.GetTemporaryRT(temp,Mathf.Max(1,Mathf.RoundToInt(width*area.width)),
            Mathf.Max(1,Mathf.RoundToInt(height*area.height)),0,FilterMode.Bilinear,format);
        // DX12 inverts the reduced camera rectangle. Use an intermediate
        // to avoid sampling the target that the near pass is writing.
        cb.Blit(BuiltinRenderTextureType.CameraTarget,temp,
            new Vector2(area.width,-area.height),new Vector2(area.x,area.yMax));
        cb.Blit(temp,BuiltinRenderTextureType.CameraTarget);
        cb.ReleaseTemporaryRT(temp);
    }

    public void Dispose()
    {
        if(world && world.rect==area)world.rect=Full;
        if(near)near.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque,resolve);
        resolve.Dispose();
    }
}

// In Multi Pass the world pair is complete before the near pair starts.
// Consume depth and velocity on the world camera while they still belong to
// the current eye. Resolve color on that eye's native target before the HUD.
internal sealed class DirectSR : IDisposable
{
    internal readonly ReconstructionPass[] passes=new ReconstructionPass[2];
    readonly Matrix4x4[] lenses=new Matrix4x4[2];
    readonly CommandBuffer capture=new CommandBuffer{name="SPGraphics / XR guides"};
    readonly CommandBuffer opaque=new CommandBuffer{name="SPGraphics / XR before transparency"};
    RenderTexture snapshotCloud;
    bool snapshotBound;
    readonly LightingProfile profile=StereoWorld.VrProfile();
    internal TerrainLighting lighting;
    internal int Rays {get{return lighting==null?0:lighting.dxr.Frames;}}
    internal bool Live {get{return lighting!=null && lighting.dxr.LiveActive;}}
    internal bool Mirror {get{return lighting!=null && lighting.dxr.MirrorActive;}}
    SPGraphics host;
    Transform aircraft;
    float nextAircraft;
    readonly CommandBuffer resolve=new CommandBuffer{name="SPGraphics / XR temporal"};
    Camera world,near;
    int w,h,preset,scale,frame=-1,sent,started,sample;
    Rect rect;
    readonly CameraDepthRequest depthRequest=new CameraDepthRequest();
    Vector2 jitter;
    Vector3 origin;
    object controller;
    string problem;
    bool projecting,attached;
    Func<Camera,Vector3[],RenderTexture> weather;
    internal int pairs;
    internal int Left {get{return passes[0].bridge.draws;}}
    internal int Right {get{return passes[1].bridge.draws;}}
    internal string Status {get;private set;}
    internal bool Matches(Camera c,Camera n,int q,int level,bool rt)
    {
        return c==world && n==near && c.rect==rect && q==preset && level==scale && rt==(lighting!=null) &&
            XRSettings.eyeTextureWidth==w && XRSettings.eyeTextureHeight==h && DirectWorld.Stack(c,n) &&
            passes[0]!=null && passes[1]!=null && passes[0].TargetsReady(true) && passes[1].TargetsReady(true);
    }

    internal void Begin(SPGraphics graphics,Camera c,Camera n,Shader shader,int q,int level,bool rt)
    {
        host=graphics;
        if(rt)
        {
            lighting=host.CreateVrLighting();
            lighting.xrWorld=true;
        }
        world=c;near=n;preset=q;scale=level;
        w=XRSettings.eyeTextureWidth;h=XRSettings.eyeTextureHeight;
        int ow=StereoWorld.WorldSize(w,scale),oh=StereoWorld.WorldSize(h,scale);
        for(int i=0;i<2;i++)
        {
            passes[i]=new ReconstructionPass();
            passes[i].Begin(c,shader,null,null,1,q,false,null,i+1,ow,oh,true);
        }
        var src=passes[0].color;
        rect=new Rect(0,0,(float)src.width/w,(float)src.height/h);
        foreach(var pass in passes)pass.DirectRect(rect);
        depthRequest.Require(c,DepthTextureMode.Depth|DepthTextureMode.MotionVectors);
        c.rect=rect;
        attached=true;
        c.AddCommandBuffer(CameraEvent.BeforeImageEffects,capture);
        n.AddCommandBuffer(CameraEvent.BeforeForwardOpaque,resolve);
        Application.onBeforeRender+=Prepare;
        Camera.onPreRender+=Record;
        Camera.onPostRender+=After;
        started=Time.frameCount;
        Status="XR DLSS "+src.width+"x"+src.height+" > "+ow+"x"+oh;
    }

    internal void Update(object owner,Func<Camera,Vector3[],RenderTexture> provider)
    {
        Restore();
        if(problem!=null)throw new InvalidOperationException(problem);
        if(Time.frameCount-started>30 && (pairs==0 || Left==0 || Right==0))
            throw new InvalidOperationException("XR DLSS pair unavailable");
        if(!host.vrScene.Read(out origin,out var sea,out var sun))throw new InvalidOperationException("Missing XR origin");
        if(Time.realtimeSinceStartup>=nextAircraft)
        {
            aircraft=host.airframe.PlayerRoot(out _);
            nextAircraft=Time.realtimeSinceStartup+.5f;
        }
        foreach(var pass in passes)pass.aircraft=aircraft;
        controller=owner;weather=provider;
        depthRequest.Require(world,DepthTextureMode.Depth|DepthTextureMode.MotionVectors);
        if(lighting!=null)StereoWorld.UpdateRays(host,lighting,profile,world,sea,origin,sun);
    }

    // Unity has latched the first eye by Camera.onPreCull. Set both lenses
    // together, before the XR camera stack starts rendering either eye.
    void Prepare()
    {
        var c=world;
        if(!c || !c.isActiveAndEnabled || problem!=null || frame==Time.frameCount)return;
        try
        {
            frame=Time.frameCount;sent=0;
            int index=(sample++ & 31)+1;
            for(int i=0;i<2;i++)
            {
                var eye=(Camera.StereoscopicEye)i;
                var p=lenses[i]=c.GetStereoProjectionMatrix(eye);
                c.CopyStereoDeviceProjectionMatrixToNonJittered(eye);
                jitter=ReconstructionPass.ApplyJitter(ref p,index,passes[i].color.width,passes[i].color.height);
                projecting=true;
                c.SetStereoProjectionMatrix(eye,p);
                passes[i].DirectClouds(weather);
            }
        }
        catch(Exception e){Fail(e);}
    }

    void Record(Camera c)
    {
        if(problem!=null || (c!=world && c!=near))return;
        var cb=c==world?capture:resolve;
        cb.Clear();
        try
        {
            int i=(int)c.stereoActiveEye;
            if(i>1 || frame!=Time.frameCount)throw new InvalidOperationException("XR eye order changed");
            var pass=passes[i];
            if(c==world)
            {
                opaque.Clear();
                var eye=(Camera.StereoscopicEye)i;
                pass.DirectInputs(cb,opaque,lenses[i],c.GetStereoProjectionMatrix(eye),c.GetStereoViewMatrix(eye),
                    jitter,origin,controller);
                // Winds may rebuild the cloud pass on the frame after a viewport
                // change. Always snapshot after that pass, never the unlit sky.
                if(pass.overlayDraws>0 && (!snapshotBound || !ReferenceEquals(snapshotCloud,pass.cloud) ||
                    (weather!=null && !pass.cloud)))
                {
                    if(snapshotBound)c.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,opaque);
                    c.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,opaque);
                    snapshotBound=true;
                    snapshotCloud=pass.cloud;
                }
                return;
            }
            if(pass.recorded!=frame || (sent & (1<<i))!=0)throw new InvalidOperationException("XR guide mismatch");
            pass.DirectColor(cb);
            pass.bridge.Record(pass,cb);
            cb.Blit(Left>0 && Right>0?pass.output:pass.color,BuiltinRenderTextureType.CameraTarget);
            sent|=1<<i;
            if(sent==3)pairs++;
        }
        catch(Exception e){Fail(e);}
    }
    void After(Camera c)
    {
        if(c==world && c.stereoActiveEye==Camera.MonoOrStereoscopicEye.Right)Restore();
    }
    void Restore()
    {
        if(projecting && world)world.ResetStereoProjectionMatrices();
        projecting=false;
    }
    void Fail(Exception e)
    {
        problem=e.Message;
        opaque.Clear();capture.Clear();resolve.Clear();Restore();
        // The eye may have been rendered into the reduced viewport already.
        // Leave a spatial copy for both near callbacks until the next update.
        if(attached && near && world && world.rect==rect)
            DirectWorld.Stretch(resolve,rect,w,h,RenderTextureFormat.ARGBHalf);
    }
    public void Dispose()
    {
        Application.onBeforeRender-=Prepare;Camera.onPreRender-=Record;Camera.onPostRender-=After;
        Restore();
        if(lighting!=null)lighting.Release();
        if(attached && world)
        {
            if(snapshotBound)world.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,opaque);
            world.RemoveCommandBuffer(CameraEvent.BeforeImageEffects,capture);
            if(world.rect==rect)world.rect=new Rect(0,0,1,1);
        }
        depthRequest.Release();
        if(attached && near)near.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque,resolve);
        opaque.Release();capture.Release();resolve.Release();
        foreach(var pass in passes)if(pass!=null)pass.Dispose();
    }
}
