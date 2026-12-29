using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

public sealed partial class SPGraphics
{
    void ConnectWeather(Type winds)
    {
        var still=winds?.GetMethod("CaptureAtmosphereV1",new[]{typeof(Camera),typeof(RenderTexture),typeof(RenderTexture)});
        photo.requestAir=still==null?null:Delegate.CreateDelegate(typeof(Func<Camera,RenderTexture,RenderTexture,bool>),
            still,false) as Func<Camera,RenderTexture,RenderTexture,bool>;
        var view=winds?.GetMethod("LensAtmosphereV1",new[]{typeof(Camera)});
        film.requestAir=view==null?null:Delegate.CreateDelegate(typeof(Func<Camera,RenderTexture>),view,false)
            as Func<Camera,RenderTexture>;
    }
}

internal sealed partial class PathPhoto
{
    internal Func<Camera,RenderTexture,RenderTexture,bool> requestAir;
    internal bool captureAir;
    RenderTexture rangeImage,airImage;
    internal bool Atmospheric {get;private set;}

    void ClearAir()
    {
        foreach(var image in new[]{rangeImage,airImage})
        {
            if(!image)continue;
            image.Release();
            TerrainLighting.ReleaseResource(image);
        }
        rangeImage=airImage=null;
    }

    void CaptureAtmosphere(RayTracingAccelerationStructure scene,Vector3 eye,Vector4 local,Vector3 x,
        Vector3 y,Vector3 z,float reach,float near)
    {
        Atmospheric=false;
        if(Designer || requestAir==null || !captureAir || QualitySettings.activeColorSpace!=ColorSpace.Linear)return;
        try
        {
            rangeImage=new RenderTexture(width,height,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear)
            {
                name="SPGraphics still range",enableRandomWrite=true,hideFlags=HideFlags.HideAndDontSave,
                wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Point
            };
            airImage=new RenderTexture(width,height,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
            {
                name="SPGraphics still atmosphere",hideFlags=HideFlags.HideAndDontSave,
                wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear
            };
            if(!rangeImage.Create() || !airImage.Create())throw new InvalidOperationException("Photo weather targets");
            using(var cb=new CommandBuffer{name="SPGraphics / Photo range"})
            {
                cb.SetRayTracingShaderPass(rays,"WTBounce");
                cb.SetRayTracingAccelerationStructure(rays,"_WTScene",scene);
                BindSea(cb,true);
                cb.SetRayTracingTextureParam(rays,"_PTStillRange",rangeImage);
                cb.SetRayTracingVectorParam(rays,"_PTEye",With(eye,reach));
                cb.SetRayTracingVectorParam(rays,"_SPGRelativeEye",local);
                cb.SetRayTracingVectorParam(rays,"_PTX",x);
                cb.SetRayTracingVectorParam(rays,"_PTY",y);
                cb.SetRayTracingVectorParam(rays,"_PTZ",With(z,near));
                cb.DispatchRays(rays,"PhotoRange",(uint)width,(uint)height,1,null);
                cb.SetRenderTarget(airImage);
                cb.ClearRenderTarget(false,true,Color.clear);
                Graphics.ExecuteCommandBuffer(cb);
            }
            Atmospheric=requestAir(lens,rangeImage,airImage);
        }
        catch(Exception e){Debug.LogWarning("[SPGraphics] Photo weather unavailable. "+e.Message);}
        if(!Atmospheric)ClearAir();
    }
}
