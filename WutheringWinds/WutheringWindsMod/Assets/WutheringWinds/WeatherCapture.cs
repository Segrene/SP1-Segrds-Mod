using UnityEngine;
using UnityEngine.Rendering;

// The live opacity preview is borrowed for the requesting camera only.
// The still is written once to two client-owned images (range in, RGBA out).
public sealed partial class WeatherRenderer
{
    int maskRequest=-1;
    RenderTexture transmission;
    CommandBuffer picture;
    Camera pictureCamera;
    int pictureFrame;
    static readonly int PhotoSize=Shader.PropertyToID("_WWPhotoSize");
    static readonly int PhotoRange=Shader.PropertyToID("_WWPhotoRange");

    bool DesktopUltra(Camera cam)
    {
        return cam && cam==camera && volume!=null && !stereo && !cam.stereoEnabled && material &&
            quality==Ultra && syncedConfig!=null && syncedConfig.Enabled &&
            QualitySettings.activeColorSpace==ColorSpace.Linear;
    }

    // The lower layer receives diffuse return from the surface and a
    // bounded, local upward glow from the same humid light volumes.
    void LowerLight(Camera cam)
    {
        Vector3 origin=Vector3.zero;
        Color tint=Color.black;
        float weight=0;
        if(!stereo && syncedConfig.MultiScatter && solarVisibility<.5f)
        {
            for(int i=0;i<lamps.Count;i++)
            {
                var lamp=lamps.Source(i);
                if(!lamp)continue;
                float w=Mathf.Min(lamp.intensity,24)*Mathf.Min(lamp.range,120)*.01f;
                origin+=w*(lamp.transform.position-cam.transform.position);
                tint+=lamp.color.linear*w;
                weight+=w;
            }
        }
        if(weight>0)
        {
            origin/=weight;
            tint*=mist*(1-2*solarVisibility)*.045f/(weight+2);
        }
        material.SetVector("_WWBelow",new Vector4(origin.x,origin.y,origin.z,syncedConfig.MultiScatter?1:0));
        material.SetVector("_WWReturn",new Vector4(tint.r,tint.g,tint.b,solarVisibility));
    }

    internal RenderTexture Mask(Camera cam)
    {
        if(!DesktopUltra(cam))return null;
        maskRequest=Time.frameCount;
        if(!transmission || !transmission.IsCreated())
        {
            FreeTarget(transmission);
            transmission=Target("WW lens atmosphere",512,Mathf.Clamp(Mathf.RoundToInt(512/cam.aspect),64,1024),false,false);
            RecordMono(VolumeSize,lightPass);
        }
        return transmission;
    }

    internal bool Capture(Camera cam,RenderTexture range,RenderTexture target)
    {
        if(!DesktopUltra(cam) || cam.targetTexture || moments || !range || !target || !target.IsCreated() ||
            !range.IsCreated() || range.width!=target.width || range.height!=target.height ||
            target.format!=RenderTextureFormat.ARGBHalf || range.format!=RenderTextureFormat.RFloat ||
            picture!=null)return false;
        // Use the ordinary volume shader with a pinhole depth pass from
        // the photo TLAS. Its opaque range includes the near aircraft.
        picture=new CommandBuffer{name="WW / Photo atmosphere"};
        pictureCamera=cam;
        pictureFrame=Time.frameCount;
        try
        {
            picture.SetGlobalVector(PhotoSize,new Vector4(target.width,target.height,1,0));
            picture.SetGlobalTexture(PhotoRange,range);
            picture.Blit(Texture2D.blackTexture,target,material,0);
            picture.SetGlobalVector(PhotoSize,Vector4.zero);
            picture.SetGlobalTexture(PhotoRange,Texture2D.blackTexture);
            picture.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            cam.AddCommandBuffer(CloudsEvent,picture);
            Camera.onPostRender+=FinishPicture;
            return true;
        }
        catch {EndPicture();throw;}
    }

    void FinishPicture(Camera cam)
    {
        if(cam==pictureCamera)EndPicture();
    }

    void EndPicture()
    {
        if(picture==null)return;
        Camera.onPostRender-=FinishPicture;
        if(pictureCamera)pictureCamera.RemoveCommandBuffer(CloudsEvent,picture);
        picture.Release();
        picture=null;
        pictureCamera=null;
    }

    void RemoveCaptures()
    {
        EndPicture();
        FreeTarget(transmission);
        transmission=null;
        maskRequest=-1;
    }
}
