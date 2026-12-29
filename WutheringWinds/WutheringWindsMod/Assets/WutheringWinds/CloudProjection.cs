using System;
using UnityEngine;
using UnityEngine.Rendering;

// The light field and virtual sky only read the weather snapshot. Neither
// requires the opaque scene depth used by the main volume pass.
internal sealed class CloudProjection : IDisposable
{
    static readonly int[] Globals = {
        Shader.PropertyToID("_Deck"), Shader.PropertyToID("_Travel"),
        Shader.PropertyToID("_WWOptics"), Shader.PropertyToID("_WWBelow"), Shader.PropertyToID("_WWReturn"),
        Shader.PropertyToID("_WWRegion"), Shader.PropertyToID("_WWRegionEye"),
        Shader.PropertyToID("_Sun"), Shader.PropertyToID("_LightGrid"),
        Shader.PropertyToID("_Light"), Shader.PropertyToID("_Shade"), Shader.PropertyToID("_GapLight"),
        Shader.PropertyToID("_HorizonEye"), Shader.PropertyToID("_HorizonShape"),
        Shader.PropertyToID("_HorizonLayer"), Shader.PropertyToID("_HorizonLOD")
    };
    static readonly int Noise = Shader.PropertyToID("_Noise");
    static readonly int Table = Shader.PropertyToID("_HorizonTable");
    static readonly int Count = Shader.PropertyToID("_CasterCount");
    static readonly int Cells = Shader.PropertyToID("_Casters");
    static readonly int Shapes = Shader.PropertyToID("_CasterShapes");
    static readonly int Flashes = Shader.PropertyToID("_CasterFlashes");
    static readonly int Darkness = Shader.PropertyToID("_Darkness");
    static readonly int SunMap = Shader.PropertyToID("_SunMap");
    static readonly int CloudMap = Shader.PropertyToID("_CloudMap");
    ComputeShader shader;
    CommandBuffer work;
    int sun, sky;
    bool reported;
    public bool Available { get; private set; }
    internal bool KernelsReady { get { return shader != null; } }
    public int Submissions { get; private set; }

    public void Initialize(ComputeShader asset)
    {
        var api=SystemInfo.graphicsDeviceType;
        if (!asset || (api!=GraphicsDeviceType.Direct3D12 && api!=GraphicsDeviceType.Direct3D11) ||
            !SystemInfo.supportsComputeShaders ||
            !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf)) return;
        try
        {
            if (!asset.HasKernel("SunTransmission") || !asset.HasKernel("MirroredClouds")) return;
            sun=asset.FindKernel("SunTransmission");
            sky=asset.FindKernel("MirroredClouds");
            if (!asset.IsSupported(sun) || !asset.IsSupported(sky)) return;
            shader=asset;
            Available=api==GraphicsDeviceType.Direct3D12 && SystemInfo.supportsAsyncCompute && SystemInfo.supportsGraphicsFence;
        }
        catch (Exception e) { Disable(e); }
    }

    public void Disable(Exception e)
    {
        shader=null;
        Available=false;
        Debug.LogWarning("[WW async] Using raster projection: "+e.Message);
    }

    public void Submit(Material material, Texture table, Vector4[] centres, Vector4[] shapes, Vector4[] flashes, RenderTexture light,
                       RenderTexture mirror, CommandBuffer publish, bool serial)
    {
        if (work==null) work=new CommandBuffer { name="WW / Ultra weather projections" };
        work.Clear();
        work.SetExecutionFlags(serial ? CommandBufferExecutionFlags.None : CommandBufferExecutionFlags.AsyncCompute);
        if (!serial)
        {
            // The previous camera must be done sampling our targets, and any
            // updated horizon table must have been uploaded before it is read.
            var inputs=Graphics.CreateGraphicsFence(GraphicsFenceType.AsyncQueueSynchronisation,
                SynchronisationStageFlags.AllGPUOperations);
            work.WaitOnAsyncGraphicsFence(inputs);
        }
        foreach (int id in Globals) work.SetComputeVectorParam(shader,id,material.GetVector(id));
        work.SetComputeIntParam(shader,Count,material.GetInt(Count));
        work.SetComputeVectorArrayParam(shader,Cells,centres);
        work.SetComputeVectorArrayParam(shader,Shapes,shapes);
        var noise=material.GetTexture(Noise);
        if (light)
        {
            work.SetComputeTextureParam(shader,sun,Noise,noise);
            work.SetComputeTextureParam(shader,sun,SunMap,light);
            work.DispatchCompute(shader,sun,(light.width+7)/8,(light.height+7)/8,1);
        }
        if (mirror)
        {
            work.SetComputeFloatParam(shader,Darkness,material.GetFloat(Darkness));
            work.SetComputeVectorArrayParam(shader,Flashes,flashes);
            // The horizon table is a runtime uniform, not a ShaderLab texture property.
            work.SetComputeTextureParam(shader,sky,Noise,noise);
            work.SetComputeTextureParam(shader,sky,Table,table ? table : Texture2D.blackTexture);
            work.SetComputeTextureParam(shader,sky,CloudMap,mirror);
            work.DispatchCompute(shader,sky,(mirror.width+7)/8,(mirror.height+7)/8,1);
        }
        if (serial) Graphics.ExecuteCommandBuffer(work);
        else
        {
            var ready=work.CreateGraphicsFence(GraphicsFenceType.AsyncQueueSynchronisation,
                SynchronisationStageFlags.ComputeProcessing);
            publish.WaitOnAsyncGraphicsFence(ready);
            Graphics.ExecuteCommandBufferAsync(work,ComputeQueueType.Default);
            if (!reported)
            {
                Debug.Log("[WW async] Submitted weather projection before opaque rendering.");
                reported=true;
            }
        }
        Submissions++;
    }

    public void Dispose()
    {
        if (work!=null) work.Release();
        work=null;
        shader=null;
        Available=false;
    }
}
