using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using SgModUi;

// Optional second packet. SubmitWaterV1 retains the original seven vectors.
public sealed partial class SPGraphics
{
    readonly WaveLighting waves=new WaveLighting();
    public static bool SubmitWaveFieldV1(Camera camera,Material ocean,Vector4[] values)
    {
        var host=instance;
        return host && host.Ready && !host.conflict && !GameUi.HmdActive && host.WaterLinked &&
            host.waterCamera==camera && camera && !camera.stereoEnabled && !camera.orthographic &&
            host.terrain.AcceptsOcean(camera,ocean) && host.waves.Submit(camera,values);
    }
}

internal sealed partial class DxrTerrain
{
    // Test the two legs of the reflected beam against the *current* TLAS.
    // Omit optical proxy lights and transparent panes from the blocker mask.
    internal bool CheckSea(Camera source,RayTracingShader shader,RenderTexture dst,Vector3 origin,
        Vector3 x,Vector3 y,Vector3 z,float near,float far,Vector3 sun,float sea)
    {
        if(!Active || frameFailed || source!=mistCamera || mistFrame!=Time.frameCount ||
            !shader || sceneGeometry==null || sceneGeometry.scene==null || Instances==0)return false;
        var eye=origin-mistCentre;
        shader.SetShaderPass("WTBounce");
        shader.SetAccelerationStructure("_WTScene",sceneGeometry.scene);
        shader.SetTexture("_LampAtlas",dst);
        shader.SetVector("_SeaCamera",new Vector4(eye.x,eye.y,eye.z,origin.y-sea));
        shader.SetVector("_SeaBasisX",new Vector4(x.x,x.y,x.z,near));
        shader.SetVector("_SeaBasisY",new Vector4(y.x,y.y,y.z,Mathf.Min(650,far)));
        shader.SetVector("_SeaBasisZ",z);
        shader.SetVector("_SeaSun",sun.normalized);
        shader.Dispatch("SeaVisibility",dst.width,dst.height,1);
        return true;
    }
}

internal sealed class WaveLighting : IDisposable
{
    internal const int Packet=24;
    internal readonly Vector4[] data=new Vector4[Packet];
    readonly Vector4[] a=new Vector4[8],b=new Vector4[8];
    internal int frame=-1,recorded=-1;
    internal RenderTexture sunlight;
    Camera source;
    TerrainLighting scene;
    RayTracingShader query;
    Shader lighting;
    const CameraEvent Stage=CameraEvent.AfterForwardOpaque;
    bool attached,failed;
    readonly Lens world=new Lens(),near=new Lens();

    // Packet 0: eye, Y of sea. 1: count, intensity, roughness, foam.
    // 2-3: sun axis and daylight, colour and visibility. 4-5: ripple
    // and macro offsets. 6-7: deep colour, crest bound, scatter, storm.
    // 8..15 and 16..23 are the exact A/B vectors sent to the grid.
    internal bool Submit(Camera cam,Vector4[] values)
    {
        frame=-1;
        if(values==null || values.Length!=Packet)return false;
        foreach(var item in values)
            for(int i=0;i<4;i++)if(!(Mathf.Abs(item[i])<1e7f))return false;
        int n=(int)values[1].x;
        Vector3 axis=values[2];
        if(n<1 || n>8 || values[1].x!=n || Mathf.Abs(axis.sqrMagnitude-1)>.01f ||
            values[1].y<0 || values[1].y>1.5f || values[1].z<0 || values[1].z>2 ||
            values[2].w<0 || values[2].w>1 || values[3].w<0 || values[3].w>1 ||
            values[6].w<0 || ((Vector3)values[0]-cam.transform.position).sqrMagnitude>.001f)return false;
        for(int i=0;i<n;i++)
        {
            var dir=values[8+i];
            if(Mathf.Abs(dir.x*dir.x+dir.y*dir.y-1)>.02f || dir.z<0 ||
                dir.w<0 || dir.w>1 || values[16+i].x<=0 || values[16+i].z<=0)return false;
        }
        Array.Copy(values,data,Packet);
        Array.Copy(data,8,a,0,8);
        Array.Copy(data,16,b,0,8);
        frame=Time.frameCount;
        return true;
    }

    internal bool Current(Camera cam)
    {
        return frame==Time.frameCount && source==cam && cam &&
            ((Vector3)data[0]-cam.transform.position).sqrMagnitude<.001f;
    }

    internal static float Direct(Vector4[] v)
    {
        if(v[2].y<=.04f || v[2].w<=.01f || v[3].w<=.001f || v[6].w<=.00001f)return 0;
        return v[1].y*v[3].w*Mathf.Clamp01((v[2].y-.04f)*8);
    }

    internal void CopyBed(RenderTexture target)
    {
        scene.CopyPhotoBed(lighting,data[0],target);
    }

    internal static void Free(ref RenderTexture target)
    {
        if(target)target.Release();
        TerrainLighting.ReleaseResource(target);
        target=null;
    }

    internal static RenderTexture Target(string name,int w,int h,RenderTextureFormat format,bool write)
    {
        var rt=new RenderTexture(w,h,0,format,RenderTextureReadWrite.Linear)
        {
            hideFlags=HideFlags.HideAndDontSave,name=name,enableRandomWrite=write,
            wrapMode=TextureWrapMode.Clamp,filterMode=write?FilterMode.Point:FilterMode.Bilinear
        };
        if(rt.Create())return rt;
        Free(ref rt);
        throw new InvalidOperationException(name);
    }

    sealed class Lens
    {
        internal Camera camera;
        internal CommandBuffer commands;
        internal Material mat;
        internal RenderTexture hits;
        internal bool hardware;
        readonly CameraDepthRequest depth=new CameraDepthRequest();
        internal void Attach(Camera cam,Shader lighting)
        {
            if(!cam || camera!=cam || commands==null)
            {
                Release();
                if(!cam)return;
                camera=cam;
                mat=new Material(lighting){hideFlags=HideFlags.HideAndDontSave};
                commands=new CommandBuffer{name="SPGraphics / Water caustics"};
                cam.AddCommandBuffer(Stage,commands);
            }
            commands.Clear();
            depth.Require(cam,DepthTextureMode.Depth);
        }
        internal void Release()
        {
            if(camera && commands!=null)camera.RemoveCommandBuffer(Stage,commands);
            commands?.Release();
            commands=null;
            camera=null;
            depth.Release();
            TerrainLighting.ReleaseResource(mat);
            mat=null;
            hardware=false;
            Free(ref hits);
        }
    }

    internal void Update(Camera cam,TerrainLighting terrain,Shader shader,RayTracingShader rays)
    {
        if(!cam || frame!=Time.frameCount || !shader || !FlightFilm.Desktop)
        {
            Dispose();
            return;
        }
        source=cam;
        scene=terrain;
        lighting=shader;
        query=rays;
        if(failed || Direct(data)<=0 || Mathf.Abs(cam.transform.position.y-data[0].w)>650)
        {
            Detach();
            return;
        }
        try
        {
            if(!sunlight || !sunlight.IsCreated())
            {
                Free(ref sunlight);
                sunlight=Target("SPGraphics water sunlight",384,384,RenderTextureFormat.RHalf,false);
            }
            world.Attach(cam,shader);
            var plane=FlightCameraPair.FindPlane(cam);
            near.Attach(FlightCameraPair.Lighting(cam,plane)?plane:null,shader);
            if(!attached){Camera.onPreRender+=Draw;attached=true;}
        }
        catch(Exception e){Fail(e);}
    }

    void Draw(Camera cam)
    {
        if(!cam || (cam!=world.camera && cam!=near.camera))return;
        var view=cam==world.camera ? world : near;
        var cb=view.commands;
        cb.Clear();
        view.hardware=false;
        if(!Current(world.camera) || Direct(data)<=0 || !sunlight ||
            (view==near && (recorded!=Time.frameCount || !FlightCameraPair.Lighting(world.camera,cam))))return;
        try
        {
            var mat=view.mat;
            var proj=cam.projectionMatrix;
            var t=cam.transform;
            var x=t.right/proj.m00;
            var y=t.up/proj.m11;
            var z=t.forward+x*proj.m02+y*proj.m12;
            mat.SetVector("_BeamX",x);
            mat.SetVector("_BeamY",y);
            mat.SetVector("_BeamZ",z);
            mat.SetVector("_BeamEye",data[0]);
            mat.SetVector("_BeamLight",data[2]);
            mat.SetVector("_BeamTint",data[3]);
            mat.SetVector("_BeamControl",new Vector4(Direct(data),data[1].z,data[1].w,data[6].w));
            mat.SetVectorArray("_WaveA",a);
            mat.SetVectorArray("_WaveB",b);
            mat.SetInt("_WaveCount",(int)data[1].x);
            mat.SetVector("_RippleOffsets",data[4]);
            if(view==world)
            {
                if(!scene.BindSeaFloor(mat))return;
                cb.Blit(Texture2D.blackTexture,sunlight,mat,mat.FindPass("SPG_WAVE_SUN"));
                recorded=Time.frameCount;
            }
            if(scene.dxr.Active)
            {
                float scale=Mathf.Min(1,960f/Mathf.Max(cam.pixelWidth,cam.pixelHeight));
                int w=Mathf.Max(1,Mathf.RoundToInt(cam.pixelWidth*scale)),h=Mathf.Max(1,Mathf.RoundToInt(cam.pixelHeight*scale));
                if(!view.hits || !view.hits.IsCreated() || view.hits.width!=w || view.hits.height!=h)
                {
                    Free(ref view.hits);
                    view.hits=Target("SPGraphics reflected sun visibility",w,h,RenderTextureFormat.ARGBHalf,true);
                }
                view.hardware=scene.dxr.CheckSea(source,query,view.hits,t.position,x,y,z,cam.nearClipPlane,
                    cam.farClipPlane,data[2],data[0].w);
                if(!view.hardware)return;
                mat.SetTexture("_BeamHits",view.hits);
            }
            else Free(ref view.hits);
            mat.SetFloat("_BeamDXR",view.hardware?1:0);
            mat.SetTexture("_BeamSun",sunlight);
            cb.Blit(Texture2D.blackTexture,BuiltinRenderTextureType.CameraTarget,mat,mat.FindPass("SPG_WAVE_CAUSTICS"));
        }
        catch(Exception e){Fail(e);}
    }

    void Fail(Exception e)
    {
        failed=true;
        Debug.LogWarning("[SPGraphics] Water caustics unavailable. "+e.Message);
        Detach();
    }

    void Detach()
    {
        if(attached)Camera.onPreRender-=Draw;
        attached=false;
        world.Release();
        near.Release();
        Free(ref sunlight);
        recorded=-1;
    }

    public void Dispose()
    {
        if(attached || sunlight || world.commands!=null || near.commands!=null)Detach();
        failed=false;
        frame=-1;
        source=null;
        scene=null;
        lighting=null;
        query=null;
    }
}
