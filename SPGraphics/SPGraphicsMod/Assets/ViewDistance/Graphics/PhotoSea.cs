using System;
using UnityEngine;
using UnityEngine.Rendering;

public sealed partial class TerrainLighting
{
    // Shutter-time patch of the water-free atlas. Its coverage matches
    // the shadow texture and it is never touched by a later live refresh.
    internal void CopyPhotoBed(Shader shader,Vector3 eye,RenderTexture result)
    {
        // The shared terrain material can belong to Tides. Only the
        // SPGraphics shader owns this pass.
        var copy=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
        try
        {
            if(!BindSeaFloor(copy))throw new InvalidOperationException("Sea floor unavailable");
            copy.SetTexture("_BeamAlbedo",atlas,RenderTextureSubElement.Color);
            copy.SetVector("_BeamEye",eye);
            int pass=copy.FindPass("SPG_PHOTO_BED");
            if(pass<0)throw new InvalidOperationException("Missing photo seabed shader");
            using(var cb=new CommandBuffer{name="SPGraphics / Still seabed"})
            {
                cb.Blit(Texture2D.blackTexture,result,copy,pass);
                Graphics.ExecuteCommandBuffer(cb);
            }
        }
        finally {ReleaseResource(copy);}
    }
}

internal sealed partial class PathPhoto
{
    static readonly Vector4[] emptyWave=new Vector4[WaveLighting.Packet];
    internal WaveLighting water;
    internal bool WaterCaptured {get;private set;}
    internal float WavePhase {get;private set;}
    int waterFrame;
    float waterGain;
    ComputeBuffer seaPacket;
    RenderTexture seaLight,seaBed;
    Exception waterFailure;

    void CaptureSea()
    {
        WaterCaptured=!Designer && water!=null && water.Current(lens) && water.data[0].y>water.data[0].w+.02f;
        waterFailure=null;
        waterGain=0;
        WavePhase=0;
        // Bind a valid buffer for all DXR variants, including the studio.
        seaPacket=new ComputeBuffer(WaveLighting.Packet,16);
        if(!WaterCaptured)
        {
            seaPacket.SetData(emptyWave);
            return;
        }
        seaPacket.SetData(water.data);
        WavePhase=water.data[16].y;
        seaBed=WaveLighting.Target("SPGraphics still seabed",512,512,RenderTextureFormat.ARGBHalf,false);
        water.CopyBed(seaBed);
        waterGain=WaveLighting.Direct(water.data);
        if(waterGain<=0 || Mathf.Abs(water.data[0].y-water.data[0].w)>650)
        {
            waterGain=0;
            return;
        }
        // GI prepares this request before AfterForwardOpaque. The sea
        // shadow pass for this exact eye must finish before its copy.
        waterFrame=Time.frameCount;
        Camera.onPostRender+=SealSea;
    }

    void SealSea(Camera cam)
    {
        if(cam!=lens)return;
        Camera.onPostRender-=SealSea;
        try
        {
            var light=water.sunlight;
            if(!light || waterFrame!=Time.frameCount || water.recorded!=waterFrame || !water.Current(cam))
                throw new InvalidOperationException("No matching sunlight for the sea");
            seaLight=WaveLighting.Target("SPGraphics still sea sunlight",light.width,light.height,light.format,false);
            Graphics.CopyTexture(light,seaLight);
        }
        catch(Exception e){waterFailure=e;}
    }

    void BindSea(CommandBuffer cb,bool rangeOnly)
    {
        if(!rangeOnly && waterGain>0 && (waterFailure!=null || !seaLight))
            throw waterFailure??new InvalidOperationException("Sea light capture was interrupted");
        cb.SetRayTracingBufferParam(rays,"_SPGWaveFrame",seaPacket);
        cb.SetRayTracingVectorParam(rays,"_PTSea",new Vector4(WaterCaptured?1:0,waterGain,0,0));
        if(rangeOnly)return;
        cb.SetRayTracingTextureParam(rays,"_PTSeaLight",seaLight?(Texture)seaLight:Texture2D.blackTexture);
        cb.SetRayTracingTextureParam(rays,"_PTSeaBed",seaBed?(Texture)seaBed:Texture2D.blackTexture);
    }

    void ClearSea()
    {
        Camera.onPostRender-=SealSea;
        seaPacket?.Release();
        seaPacket=null;
        WaveLighting.Free(ref seaLight);
        WaveLighting.Free(ref seaBed);
        waterFailure=null;
        water=null;
    }
}
