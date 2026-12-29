using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

// The stock cameras share an LDR display but clear depth between lenses.
// Collect the two depth intervals before that clear. Only the final display
// pass sees UI-free stock colour after reconstruction and night exposure.
internal sealed class FlightFilm : IDisposable
{
    const CameraEvent Gather=CameraEvent.BeforeImageEffects;
    const CameraEvent Finish=CameraEvent.AfterImageEffects;
    static readonly int ScreenCopy=Shader.PropertyToID("_SPGFilmCopy");
    static readonly int Map=Shader.PropertyToID("_SPGFilmMap");
    static readonly int Tiling=Shader.PropertyToID("_SPGFilmST");
    static readonly int Emission=Shader.PropertyToID("_SPGFilmEmission");
    readonly Lens world=new Lens(),near=new Lens();
    readonly List<Material> materials=new List<Material>();
    MaterialPropertyBlock properties;
    readonly List<MeshRenderer> emitters=new List<MeshRenderer>();
    readonly Plane[] planes=new Plane[6];
    Light[] lights=new Light[64];
    Camera[] views=new Camera[12];
    internal Camera output;
    internal RenderTexture visibility;
    internal Func<Camera,RenderTexture> requestAir;
    internal RenderTexture air;
    internal bool supported,failed;
    internal int recorded=-1;
    float rescan;
    FilmSettings settings;
    bool planeOutput;
    LightingSun sun;
    ReconstructionPass reconstruction;
    FilmPass pass;
    CommandBuffer display,night;

    static void Free(ref RenderTexture t)
    {
        if(t)t.Release();
        TerrainLighting.ReleaseResource(t);
        t=null;
    }

    static void Ensure(ref RenderTexture t,int width,int height,string label)
    {
        if(t && t.width==width && t.height==height && t.IsCreated())return;
        Free(ref t);
        t=new RenderTexture(width,height,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear){
            name=label,wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Point,
            hideFlags=HideFlags.HideAndDontSave};
        if(!t.Create())throw new InvalidOperationException("Cannot allocate "+label);
    }

    sealed class Lens
    {
        internal Camera camera;
        internal RenderTexture light;
        internal int frame=-1,draws;
        internal bool hdr;
        readonly CameraDepthRequest request=new CameraDepthRequest();
        CommandBuffer commands;
        Material gather;

        internal void Attach(Camera cam,Shader shader,int w,int h)
        {
            if(camera!=cam || commands==null)
            {
                Detach();
                camera=cam;
                gather=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
                commands=new CommandBuffer{name="SPGraphics / Lens radiance"};
                cam.AddCommandBuffer(Gather,commands);
            }
            commands.Clear();
            request.Require(cam,DepthTextureMode.Depth);
            Ensure(ref light,w,h,"SPGraphics lens "+cam.name);
        }

        internal void Capture(FlightFilm owner)
        {
            var cb=commands;
            cb.Clear();
            var re=owner.reconstruction;
            hdr=this==owner.world && re!=null && re.camera==camera && re.recorded==Time.frameCount &&
                re.backend>=1 && re.backend<=4 &&
                camera.targetTexture && camera.targetTexture.format==RenderTextureFormat.ARGBHalf;
            gather.SetVector("_LightInput",new Vector4(hdr?1:0,light.width,light.height,0));
            if(hdr && owner.settings.Bloom)cb.Blit(BuiltinRenderTextureType.CameraTarget,light,gather,0);
            else cb.Blit(Texture2D.blackTexture,light,gather,0);
            draws=0;
            if(owner.settings.Bloom && owner.emitters.Count>0)
            {
                gather.SetVector("_LightView",camera.worldToCameraMatrix.GetRow(2));
                gather.SetMatrix("_LightMatrix",GL.GetGPUProjectionMatrix(camera.projectionMatrix,true)*camera.worldToCameraMatrix);
                cb.SetRenderTarget(light);
                GeometryUtility.CalculateFrustumPlanes(camera,owner.planes);
                foreach(var r in owner.emitters)
                {
                    if(!r || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy ||
                        (camera.cullingMask&(1<<r.gameObject.layer))==0 ||
                        !GeometryUtility.TestPlanesAABB(owner.planes,r.bounds))continue;
                    r.GetSharedMaterials(owner.materials);
                    for(int i=0;i<owner.materials.Count;i++)
                    {
                        var m=owner.materials[i];
                        if(!SourceMaterial(m))continue;
                        MaterialPropertyBlock props=null;
                        if(r.HasPropertyBlock())
                        {
                            if(owner.properties==null)owner.properties=new MaterialPropertyBlock();
                            props=owner.properties;
                            r.GetPropertyBlock(props,i);
                            if(props.isEmpty)r.GetPropertyBlock(props);
                        }
                        // Stock Standard converts its colour to linear before
                        // the forward pass. A property block supplies raw values.
                        Color c=props!=null && props.HasVector("_EmissionColor")?
                            (Color)props.GetVector("_EmissionColor"):m.GetColor("_EmissionColor").linear;
                        if(!(c.maxColorComponent>1))continue;
                        var scale=m.mainTextureScale;
                        var offset=m.mainTextureOffset;
                        var map=props!=null && props.HasTexture("_EmissionMap")?
                            props.GetTexture("_EmissionMap"):m.GetTexture("_EmissionMap");
                        if(map && map.dimension!=TextureDimension.Tex2D)continue;
                        cb.SetGlobalTexture(Map,map?map:Texture2D.whiteTexture);
                        cb.SetGlobalVector(Tiling,props!=null && props.HasVector("_MainTex_ST")?
                            props.GetVector("_MainTex_ST"):new Vector4(scale.x,scale.y,offset.x,offset.y));
                        cb.SetGlobalVector(Emission,c);
                        cb.DrawRenderer(r,gather,i,1);
                        draws++;
                    }
                }
                cb.SetGlobalTexture(Map,Texture2D.whiteTexture);
            }
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            frame=Time.frameCount;
        }

        internal void Detach()
        {
            if(commands!=null)
            {
                if(camera)camera.RemoveCommandBuffer(Gather,commands);
                commands.Release();
                commands=null;
            }
            camera=null;
            frame=-1;
            request.Release();
            Free(ref light);
            TerrainLighting.ReleaseResource(gather);
            gather=null;
        }
    }

    // Only re-draw a known opaque emission model. The copied depth rejects
    // the hidden faces. Max blending avoids counting the HDR pixel twice.
    static bool SourceMaterial(Material m)
    {
        return m && m.shader && m.renderQueue<=2500 && m.IsKeywordEnabled("_EMISSION") &&
            (m.shader.name=="Standard" || m.shader.name=="Standard (Specular setup)");
    }

    void Scan()
    {
        if(Time.realtimeSinceStartup<rescan)return;
        rescan=Time.realtimeSinceStartup+1.5f;
        emitters.Clear();
        foreach(var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
        {
            if(!r || r.hideFlags!=HideFlags.None || !r.enabled || r.forceRenderingOff)continue;
            r.GetSharedMaterials(materials);
            foreach(var m in materials)if(SourceMaterial(m)){emitters.Add(r);break;}
        }
        materials.Clear();
    }

    void Project()
    {
        pass.ClearSources();
        var camera=world.camera;
        var eye=camera.transform.position;
        if(sun.Daylight>.001f && sun.SunDirection.y>0 && sun.SunVisibility>.001f)
        {
            var uv=camera.WorldToViewportPoint(eye+sun.SunDirection*5000);
            if(uv.z>0)
            {
                float power=3*Mathf.Clamp01(sun.Daylight*sun.SunVisibility);
                pass.Source(new Vector4(uv.x,uv.y,power,Mathf.Clamp(44/camera.fieldOfView,.3f,2)),
                    new Vector4(1,.86f,.68f,65504));
            }
        }
        int n=SPGraphics.CopyLocalLightsV1(lights);
        if(n>lights.Length)
        {
            lights=new Light[n];
            n=SPGraphics.CopyLocalLightsV1(lights);
        }
        for(int i=0;i<n;i++)
        {
            var lamp=lights[i];
            lights[i]=null;
            var p=lamp.transform.position;
            var v=eye-p;
            float range=lamp.range;
            float falloff=range*range/(range*range+v.sqrMagnitude);
            if(falloff<.001f)continue;
            var uv=camera.WorldToViewportPoint(p);
            if(uv.z<near.camera.nearClipPlane || uv.z>=camera.farClipPlane)continue;
            if(lamp.type==LightType.Spot)
            {
                float cos=Vector3.Dot(v.normalized,lamp.transform.forward);
                falloff*=Mathf.InverseLerp(Mathf.Cos(lamp.spotAngle*.5f*Mathf.Deg2Rad),
                    Mathf.Cos(lamp.innerSpotAngle*.5f*Mathf.Deg2Rad),cos);
            }
            var c=lamp.color.linear;
            float scale=c.maxColorComponent;
            float power=Mathf.Min(4,scale*falloff*lamp.intensity*.65f);
            if(power>.025f)
                pass.Source(new Vector4(uv.x,uv.y,power,.45f),new Vector4(c.r/scale,c.g/scale,c.b/scale,uv.z));
        }
    }

    internal static bool Desktop
    {
        get
        {
            var api=SystemInfo.graphicsDeviceType;
            return (api==GraphicsDeviceType.Direct3D11 || api==GraphicsDeviceType.Direct3D12) &&
                QualitySettings.activeColorSpace==ColorSpace.Linear &&
                SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf);
        }
    }

    Camera FinalView(Camera plane)
    {
        int count=Camera.allCamerasCount;
        if(count>views.Length)views=new Camera[count+4];
        count=Camera.GetAllCameras(views);
        Camera result=plane;
        for(int i=0;i<count;i++)
        {
            var c=views[i];
            views[i]=null;
            if(!c || c.targetTexture || c.stereoEnabled || c.targetDisplay!=plane.targetDisplay ||
                c.depth<=plane.depth || c.name!="ImageEffectsCamera")continue;
            result=c;
        }
        return result;
    }

    internal void Update(Camera camera,FilmSettings options,Shader shader,Shader gather,
        LightingSun light,ReconstructionPass re,CommandBuffer nightPass)
    {
        if(!options.Active){Dispose();failed=false;return;}
        if(failed)return;
        try
        {
            var plane=FlightCameraPair.FindPlane(camera);
            if(!Desktop || !shader || !shader.isSupported || !DxrTerrain.Paired(camera,plane) ||
                plane.targetTexture || camera.rect!=new Rect(0,0,1,1) || plane.rect!=camera.rect)
            {
                Dispose();
                return;
            }
            var last=FinalView(plane);
            if(!last || last.pixelWidth<=0 || last.pixelHeight<=0){Dispose();return;}
            bool collect=options.Bloom || options.Flare;
            supported=FlightCameraPair.Lighting(camera,plane) && gather && gather.isSupported;
            if(!supported){options.bloom=false;options.flare=false;collect=false;}
            if(!options.Active){Dispose();return;}
            if(pass==null)
            {
                pass=new FilmPass(shader);
                Camera.onPreRender+=Prepare;
            }
            if(output!=last || display==null || night!=nightPass)
            {
                RemoveDisplay();
                output=last;
                night=nightPass;
                display=new CommandBuffer{name="SPGraphics / Flight film"};
                output.AddCommandBuffer(Finish,display);
            }
            display.Clear();
            planeOutput=last==plane;
            settings=options;
            sun=light;
            reconstruction=re;
            air=null;
            if(collect && requestAir!=null)
            {
                try {air=requestAir(camera);}
                catch(Exception e){Debug.LogWarning("[SPGraphics] Lens atmosphere unavailable. "+e.Message);}
            }
            if(collect)
            {
                float scale=Mathf.Min(1,Mathf.Min(1920f/last.pixelWidth,1080f/last.pixelHeight));
                int w=Mathf.Max(1,Mathf.RoundToInt(last.pixelWidth*scale));
                int h=Mathf.Max(1,Mathf.RoundToInt(last.pixelHeight*scale));
                world.Attach(camera,gather,w,h);
                near.Attach(plane,gather,w,h);
                Ensure(ref visibility,w,h,"SPGraphics visible radiance");
                if(options.Bloom)Scan();
            }
            else ReleaseInputs();
        }
        catch(Exception e){Fail(e);}
    }

    void Prepare(Camera c)
    {
        if(!c || (c!=output && c!=world.camera && c!=near.camera))return;
        try
        {
            // Only a direct D3D back-buffer copy is upside down. Even when
            // the plane is last, MSAA or an earlier resolve can leave Unity
            // drawing into an intermediate. Inspect the bound target each
            // frame, before capturing the lens inputs. Never flip those inputs.
            bool flip=planeOutput && !RenderTexture.active;
            if(c==world.camera)world.Capture(this);
            if(c==near.camera)near.Capture(this);
            if(c!=output)return;
            display.Clear();
            var film=settings;
            if(film.Bloom || film.Flare)
            {
                if(world.frame==Time.frameCount && near.frame==Time.frameCount &&
                    FlightCameraPair.Lighting(world.camera,near.camera))Project();
                else {film.bloom=false;film.flare=false;}
            }
            if(!film.Active)return;
            var target=BuiltinRenderTextureType.CameraTarget;
            display.GetTemporaryRT(ScreenCopy,-1,-1,0,FilterMode.Point,
                c.allowHDR?RenderTextureFormat.DefaultHDR:RenderTextureFormat.Default);
            display.Blit(target,ScreenCopy);
            RenderTargetIdentifier hdr=visibility?new RenderTargetIdentifier(visibility):new RenderTargetIdentifier(ScreenCopy);
            pass.Record(display,film,ScreenCopy,target,hdr,c.pixelWidth,c.pixelHeight,1,false,
                Time.frameCount&1023,world.light,near.light,visibility,flip,air);
            display.ReleaseTemporaryRT(ScreenCopy);
            display.SetRenderTarget(target);
            recorded=Time.frameCount;
        }
        catch(Exception e){Fail(e);}
    }

    void Fail(Exception e)
    {
        failed=true;
        Dispose();
        Debug.LogWarning("[SPGraphics] Flight film stopped. Toggle off to retry. "+e);
    }

    void RemoveDisplay()
    {
        if(display!=null)
        {
            if(output)output.RemoveCommandBuffer(Finish,display);
            display.Release();
            display=null;
        }
        output=null;
        night=null;
    }

    void ReleaseInputs()
    {
        if(!visibility && world.camera==null && near.camera==null && emitters.Count==0)return;
        world.Detach();
        near.Detach();
        Free(ref visibility);
        materials.Clear();
        properties=null;
        emitters.Clear();
        rescan=0;
    }

    public void Dispose()
    {
        if(pass==null && display==null && !visibility)return;
        Camera.onPreRender-=Prepare;
        RemoveDisplay();
        ReleaseInputs();
        air=null;
        pass?.Dispose();
        pass=null;
        reconstruction=null;
        supported=false;
        recorded=-1;
    }
}
