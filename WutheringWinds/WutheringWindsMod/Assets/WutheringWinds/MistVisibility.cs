using System;
using System.Reflection;
using UnityEngine;

// Ultra desktop only. A V1 map is valid for one camera and one lighting pass.
// SPGraphics owns the acceleration structure. Winds owns the output texture.
internal sealed class MistVisibility
{
    const int Side=192;
    static readonly int Size=Shader.PropertyToID("_WWMistSize");
    static readonly int Depth=Shader.PropertyToID("_WWMistDepth");
    readonly Light[] emitters=new Light[6];
    Func<Camera,Light[],int,RenderTexture,Action,bool> trace;
    internal RenderTexture Map {get;private set;}
    internal bool Active {get;private set;}
    float nextProbe, retryAt;
    int lastUse;
    Material waiting;
    readonly Action complete;
    internal MistVisibility(){complete=Ready;}

    void Ready()
    {
        if(!waiting || !Map || !Map.IsCreated())return;
        lastUse=Time.frameCount;
        waiting.SetTexture(Depth,Map);
        waiting.SetFloat(Size,Side);
        Active=true;
        waiting=null;
    }
    internal bool Available()
    {
        if(!SystemInfo.supportsRayTracing ||
            SystemInfo.graphicsDeviceType!=UnityEngine.Rendering.GraphicsDeviceType.Direct3D12)return false;
        try
        {
            if(trace==null)
            {
                if(Time.realtimeSinceStartup<nextProbe)return false;
                nextProbe=Time.realtimeSinceStartup+5;
                var host=SgModUi.GameUi.FindType("SPGraphics");
                var api=host?.GetMethod("TraceMistV1",BindingFlags.Public|BindingFlags.Static,null,
                    new[]{typeof(Camera),typeof(Light[]),typeof(int),typeof(RenderTexture),typeof(Action)},null);
                if(api==null || api.ReturnType!=typeof(bool))return false;
                trace=Delegate.CreateDelegate(typeof(Func<Camera,Light[],int,RenderTexture,Action,bool>),api,false)
                    as Func<Camera,Light[],int,RenderTexture,Action,bool>;
            }
            // Reflection-only frames can still trace mist without terrain GI.
            // Let the host accept the current camera when Bind submits the request.
            return trace!=null;
        }
        catch(Exception)
        {
            trace=null;
            nextProbe=Time.realtimeSinceStartup+5;
            return false;
        }
    }

    public void Bind(Material material,Camera camera,SpgLocalLights lamps,bool enabled)
    {
        waiting=null;
        Active=false;
        material.SetFloat(Size,0);
        if(!enabled || lamps.Count==0 || !lamps.Published || camera.stereoEnabled || !Available())
        {
            Release(material);
            return;
        }
        if(Time.realtimeSinceStartup<retryAt)return;
        try
        {
            if(!Map || !Map.IsCreated())
            {
                Release(material);
                Map=new RenderTexture(Side,Side*6,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                {
                    name="WW mist blockers",hideFlags=HideFlags.HideAndDontSave,enableRandomWrite=true,
                    filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp
                };
                if(!Map.Create())throw new InvalidOperationException("Mist depth target");
                lastUse=Time.frameCount;
            }
            for(int i=0;i<lamps.Count;i++)emitters[i]=lamps.Source(i);
            waiting=material;
            if(!trace(camera,emitters,lamps.Count,Map,complete))
            {
                waiting=null;
                if(Time.frameCount-lastUse>90)
                {
                    Release(material);
                    retryAt=Time.realtimeSinceStartup+2;
                }
            }
        }
        catch(Exception error)
        {
            trace=null;
            nextProbe=Time.realtimeSinceStartup+20;
            Debug.LogWarning("[WutheringWinds] Mist shadow fallback. "+error.Message);
            Release(material);
        }
        finally {Array.Clear(emitters,0,emitters.Length);}
    }

    internal void Release(Material material)
    {
        waiting=null;
        Active=false;
        if(!Map)return;
        if(material)
        {
            material.SetFloat(Size,0);
            material.SetTexture(Depth,null);
        }
        Map.Release();
        if(Application.isPlaying)UnityEngine.Object.Destroy(Map);
        else UnityEngine.Object.DestroyImmediate(Map);
        Map=null;
    }
}
