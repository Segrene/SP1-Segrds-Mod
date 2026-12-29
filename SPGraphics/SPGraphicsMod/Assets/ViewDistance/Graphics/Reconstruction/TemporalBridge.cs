using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// One blittable packet per rendered world frame. The native render event receives
// an opaque sequence number, never a pointer into managed memory.
internal sealed class TemporalBridge : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Packet
    {
        public int owner,method,quality,reset,w,h,ow,oh;
        public float jitterX,jitterY,nearClip,farClip,fov,ms;
        public Matrix4x4 view,projection;
        public IntPtr color,depth,motion,output,diffuse,specular,normal,distance,opaque;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Status { public int owner,draws,resets,error; }

    const string Library="SPGTemporal";
    [DllImport(Library)] static extern IntPtr SPGConnect(int size,out int eventId);
    [DllImport(Library)] static extern ulong SPGRevision();
    [DllImport(Library)] static extern uint SPGCapabilities();
    [DllImport(Library)] static extern IntPtr SPGQueue(ref Packet packet);
    [DllImport(Library)] static extern int SPGPairVersion();
    [DllImport(Library)] static extern IntPtr SPGQueuePair(ref Packet left,ref Packet right);
    TemporalBridge leftEye;
    bool defer;
    internal static bool Pair(TemporalBridge left,TemporalBridge right)
    {
        // Benchmark only. Early left-eye submission preserves GPU overlap.
        if(Environment.GetEnvironmentVariable("SPG_LAB_PAIRED")!="1")return false;
        if(left.slot!=1 || right.slot!=2)return false;
        try {if(SPGPairVersion()!=1)return false;}
        catch(EntryPointNotFoundException){return false;}
        left.defer=true;
        right.leftEye=left;
        return true;
    }
    [DllImport(Library)] static extern void SPGRead(out Status status);
    [DllImport(Library)] static extern int SPGReadEye(int slot,out Status status);
    [Flags]
    internal enum Routes { None=0, Fsr=1, Sr=2, Rr=4, Stereo=8 }
    static Routes routes;
    internal static bool Supports(Routes required)
    {
        // Do not start a second NVIDIA session when Unity already has one.
        // Reading device does not load or initialize NVUnityPlugin.
        return Available && (routes & required)==required &&
            ((required & (Routes.Sr|Routes.Rr|Routes.Stereo))==0 || UnityEngine.NVIDIA.GraphicsDevice.device==null);
    }
    internal static bool StereoAvailable {get{return Supports(Routes.Sr|Routes.Stereo);}}

    // The public 1.0 binary and source builds expose a stub returning zero
    // for eye 1. Older private desktop bridges predate the eye query entirely.
    internal static int DecodeRoutes(uint capabilities,ulong revision,int eye)
    {
        if(capabilities!=0)
        {
            if((capabilities>>16)!=1)return 0;
            var flags=(Routes)(capabilities&15);
            if(eye!=1 || (flags&Routes.Sr)==0)flags&=~Routes.Stereo;
            return (int)flags;
        }
        if(revision==0xA13FD98C4FF5F69DUL || eye==0)return (int)Routes.Fsr;
        return (int)(Routes.Sr|Routes.Rr|Routes.Fsr|(eye==1?Routes.Stereo:Routes.None));
    }

    // Revision and eye queries are optional additions to the desktop ABI.
    // Identify the loaded module, including legacy installations, once.
    static void DescribeConnection()
    {
        ulong revision=0;
        uint capabilities=0;
        int eye=-1;
        try { revision=SPGRevision(); }
        catch(EntryPointNotFoundException) { }
        try { Status status;eye=SPGReadEye(1,out status); }
        catch(EntryPointNotFoundException) { }
        try { capabilities=SPGCapabilities(); }
        catch(EntryPointNotFoundException) { }
        routes=(Routes)DecodeRoutes(capabilities,revision,eye);
        if((routes & (Routes.Sr|Routes.Rr))!=0)
        {
            try { idleRequest=SPGIdleV1();idleSupported=true; }
            catch(EntryPointNotFoundException) { } // Legacy integrated bridge.
        }
        Debug.Log("[SPGTemporal] Connected revision="+(revision==0?"legacy":revision.ToString("X16"))+
            " stereo="+StereoAvailable+" routes="+routes);
    }
    [DllImport(Library)] static extern int SPGPending();
    [DllImport(Library)] static extern uint SPGIdleV1();
    [DllImport(Library)] static extern void SPGProvider(System.Text.StringBuilder name,int size);

    static IntPtr collector;
    static int collectId,collectAfter;
    static bool idleSupported,firstCollect;
    static uint idleRequest;

    // Never send a new event to a legacy or shared provider. Zero here
    // means stop polling and must not reach the desktop release callback.
    internal static long CollectionKey(bool idle,bool first,uint request,uint acknowledged,bool pending)
    {
        if(idle)return first || acknowledged!=request ? long.MinValue | request : 0;
        return first || pending ? -1 : 0;
    }

    internal static void Collect(bool external,bool immediate=false)
    {
        if(collector==IntPtr.Zero || (!immediate && Time.frameCount<collectAfter))return;
        // SPGPending may still be zero while the release is queued. Always
        // emit the first collection after it, in the same render stream.
        bool idle=idleSupported && !external && UnityEngine.NVIDIA.GraphicsDevice.device==null;
        var key=CollectionKey(idle,firstCollect,idleRequest,
            idle && !firstCollect ? SPGIdleV1() : 0,!idle && !firstCollect && SPGPending()!=0);
        if(key==0){collector=IntPtr.Zero;return;}
        using(var cmd=new CommandBuffer {name="SPGraphics collect completed contexts"})
        {
            cmd.IssuePluginEventAndData(collector,collectId,new IntPtr(key));
            Graphics.ExecuteCommandBuffer(cmd);
        }
        firstCollect=false;
        collectAfter=Time.frameCount+4;
    }

    static int nextOwner;
    static bool? available;
    internal static void RetryConnection()
    {
        if(available==false)available=null;
    }
    internal static bool Available
    {
        get
        {
            if(!available.HasValue)
            {
                int id;
                try {available=SPGConnect(Marshal.SizeOf(typeof(Packet)),out id)!=IntPtr.Zero;}
                catch(DllNotFoundException){available=false;}
                catch(EntryPointNotFoundException){available=false;}
                catch(BadImageFormatException){available=false;}
                if(available==true)DescribeConnection();
            }
            return available.Value;
        }
    }
    Packet packet;
    IntPtr callback;
    int eventId,submitted,lastFrame=-1;
    internal int draws,resets;

    struct Binding
    {
        internal RenderTexture image;
        internal IntPtr resource;
    }
    readonly Binding[] bindings;
    int bound;
    IntPtr Ptr(RenderTexture texture)
    {
        var p=texture.GetNativeTexturePtr();
        if(p==IntPtr.Zero)throw new InvalidOperationException("DX12 texture unavailable");
        bindings[bound++]=new Binding{image=texture,resource=p};
        return p;
    }

    // LateUpdate also checks the packet against the current camera targets.
    // Recheck allocations just before queueing. A released texture can regain
    // the same Unity render buffer and updateCount with a new D3D12 resource.
    internal void ValidateSubmission()
    {
        for(int i=0;i<bound;i++)
        {
            var image=bindings[i].image;
            if(!image || !image.IsCreated())throw new InvalidOperationException("Lost temporal input");
            if(image.GetNativeTexturePtr()!=bindings[i].resource)
                throw new InvalidOperationException("Reallocated temporal input");
        }
    }

    readonly int slot;
    internal TemporalBridge(ReconstructionPass pass,int eye=0)
    {
        var required=pass.backend==4 ? Routes.Fsr : pass.backend==3 ? Routes.Rr : Routes.Sr;
        if(!Supports(required) || (eye!=0 && !StereoAvailable))
            throw new NotSupportedException("Unsupported temporal route: "+required);
        slot=eye;
        bindings=new Binding[pass.backend==3?9:pass.backend==4?6:4];
        callback=SPGConnect(Marshal.SizeOf(typeof(Packet)),out eventId);
        if(callback==IntPtr.Zero)throw new NotSupportedException("SPGTemporal DX12 interface unavailable");
        packet.owner=++nextOwner;
        packet.method=pass.backend;packet.quality=pass.qualityIndex;
        packet.w=pass.color.width;packet.h=pass.color.height;
        packet.ow=pass.output.width;packet.oh=pass.output.height;
        packet.color=Ptr(pass.color);packet.depth=Ptr(pass.depth);
        packet.motion=Ptr(pass.motion);packet.output=Ptr(pass.output);
        if(pass.backend==3)
        {
            packet.diffuse=Ptr(pass.diffuse);packet.specular=Ptr(pass.specular);
            packet.normal=Ptr(pass.normal);packet.distance=Ptr(pass.distance);
            packet.opaque=Ptr(pass.opaque);
        }
        else if(pass.backend==4)
        {
            packet.diffuse=Ptr(pass.reactive);packet.specular=Ptr(pass.composition);
        }
    }
    // A RenderTexture can regain IsCreated without retaining its old D3D12
    // allocation. Do not enqueue a packet from a previous allocation.
    internal bool MatchesImages(ReconstructionPass pass)
    {
        return packet.color==pass.color.GetNativeTexturePtr() && packet.depth==pass.depth.GetNativeTexturePtr() &&
            packet.motion==pass.motion.GetNativeTexturePtr() && packet.output==pass.output.GetNativeTexturePtr() &&
            (pass.backend!=3 || (packet.diffuse==pass.diffuse.GetNativeTexturePtr() &&
                packet.specular==pass.specular.GetNativeTexturePtr() && packet.normal==pass.normal.GetNativeTexturePtr() &&
                packet.distance==pass.distance.GetNativeTexturePtr() && packet.opaque==pass.opaque.GetNativeTexturePtr())) &&
            (pass.backend!=4 || (packet.diffuse==pass.reactive.GetNativeTexturePtr() &&
                packet.specular==pass.composition.GetNativeTexturePtr()));
    }

    internal void Check()
    {
        Status state;
        if(slot==0)SPGRead(out state);
        else if(SPGReadEye(slot,out state)!=1)throw new InvalidOperationException("Stereo DLSS status unavailable");
        if(state.owner==packet.owner)
        {
            if(state.error!=0)throw new InvalidOperationException("Temporal provider error 0x"+state.error.ToString("X8"));
            if(draws==0 && state.draws>0)
            {
                Debug.Log("[SPGTemporal] "+SPGReconstruction.Methods[packet.method]+" active "+packet.w+"x"+packet.h+" -> "+packet.ow+"x"+packet.oh+(slot==0?"":" eye="+slot+" owner="+packet.owner));
                if(packet.method==4)
                {
                    var name=new System.Text.StringBuilder(128);
                    SPGProvider(name,name.Capacity);
                    Debug.Log("[SPGTemporal] Provider "+name);
                }
            }
            draws=state.draws;resets=state.resets;
        }
        if(submitted-draws>12)throw new InvalidOperationException("Temporal provider stalled");
    }

    internal void Record(ReconstructionPass pass,CommandBuffer cmd)
    {
        var cam=pass.camera;
        packet.reset=pass.reset || lastFrame!=Time.frameCount-1 ? 1 : 0;
        // The native FSR 3.1 provider negates its input on dispatch. It
        // must see the displacement used by ApplyJitter in both axes.
        var offset=pass.backend==4 ? -pass.jitter : pass.jitter;
        packet.jitterX=offset.x;packet.jitterY=offset.y;
        packet.nearClip=cam.nearClipPlane;packet.farClip=cam.farClipPlane;
        packet.fov=ReconstructionPass.VerticalFov(pass.viewToClip,cam.fieldOfView);
        packet.ms=Mathf.Clamp(Time.unscaledDeltaTime*1000,1,100);
        packet.view=pass.worldToView;packet.projection=pass.viewToClip;
        if(defer){lastFrame=Time.frameCount;return;}
        ValidateSubmission();
        IntPtr token;
        if(leftEye!=null)
        {
            if(leftEye.lastFrame!=Time.frameCount)throw new InvalidOperationException("Missing left-eye input");
            leftEye.ValidateSubmission();
            token=SPGQueuePair(ref leftEye.packet,ref packet);
        }
        else
        {
            var submission=packet;
            submission.method|=slot<<8;
            token=SPGQueue(ref submission);
        }
        if(token==IntPtr.Zero)throw new InvalidOperationException("Temporal queue unavailable");
        cmd.IssuePluginEventAndData(callback,eventId,token);
        if(leftEye!=null)leftEye.submitted++;
        lastFrame=Time.frameCount;
        submitted++;
    }

    public void Dispose()
    {
        if(callback==IntPtr.Zero)return;
        using(var cmd=new CommandBuffer {name="SPGraphics release temporal context"})
        {
            cmd.IssuePluginEventAndData(callback,eventId,slot==0?IntPtr.Zero:new IntPtr(-1-slot));
            Graphics.ExecuteCommandBuffer(cmd);
        }
        collector=callback;collectId=eventId;collectAfter=Time.frameCount+4;
        firstCollect=true;
        idleRequest=unchecked(idleRequest+1);
        callback=IntPtr.Zero;
    }
}
