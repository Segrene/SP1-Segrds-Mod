using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using SgModUi;

// One optional, local desktop sample per launch. Only aggregate results enter the player log.
public sealed class SPGTrial : MonoBehaviour
{
    internal static string Parse(string[] args)
    {
        int i=Array.IndexOf(args,"-spgTrial");
        if(i<0 || i+1>=args.Length)return "";
        string mode=args[i+1];
        return mode=="Stock" || mode=="Ultra11" || mode=="Ultra12" ? mode : "";
    }

    internal static bool OtherDistance()
    {
        foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if(asm.IsDynamic || asm==typeof(ViewDistance).Assembly)continue;
            if(asm.GetType("ViewDistance",false)!=null)return true;
        }
        return false;
    }

    SPGraphics graphics;
    ViewDistance distance;
    Camera world;
    int rendered=-1;
    string invalid;
    bool hardware;
    volatile bool checkOwner=true;
    void AssemblyChanged(object sender,AssemblyLoadEventArgs args){checkOwner=true;}
    double warmup=-1, start=-1;
    int frames;
    string mode;
    int rayFrames;
    internal static string SamplePath(string profile,int dxr,int count)
    {
        if(profile=="Stock")return "Stock";
        if(dxr==0)return "Raster";
        return dxr==count ? "DXR" : "Mixed";
    }
    void Start()
    {
        mode=ViewDistance.Trial;
        distance=GetComponent<ViewDistance>();
        graphics=GetComponent<SPGraphics>();
        var api=mode=="Ultra12"?GraphicsDeviceType.Direct3D12:GraphicsDeviceType.Direct3D11;
        if(mode.Length==0 || OtherDistance() || SystemInfo.graphicsDeviceType!=api)
        {
            Debug.LogWarning("[SPG trial] Incompatible renderer or ViewDistance enabled");
            enabled=false;
            return;
        }
        AppDomain.CurrentDomain.AssemblyLoad+=AssemblyChanged;
        if(mode!="Stock")Camera.onPostRender+=Observe;
        Debug.Log("[SPG trial] Ready "+mode);
    }

    void OnDisable()
    {
        AppDomain.CurrentDomain.AssemblyLoad-=AssemblyChanged;
        Camera.onPostRender-=Observe;
    }

    void Observe(Camera cam)
    {
        if(!world || cam!=world)return;
        rendered=Time.frameCount;
        invalid=!distance || !distance.TrialRangeApplied(cam) ? "Distance" :
            !graphics ? "Lighting" : graphics.TrialFailure(cam,mode=="Ultra12");
        hardware=invalid==null && graphics.DesktopStatus=="DXR";
    }

    void Update()
    {
        if(checkOwner)
        {
            checkOwner=false;
            if(OtherDistance() || GameUi.FindType("SPUpscale")!=null ||
               GameUi.FindType("WutheringTides")!=null || GameUi.FindType("WutheringWinds")!=null)
            {
                Debug.LogWarning("[SPG trial] Blocked Owner");
                enabled=false;
                return;
            }
        }
        if(mode=="Stock" && ((distance && distance.isActiveAndEnabled) || (graphics && graphics.isActiveAndEnabled)))
        {
            Debug.LogWarning("[SPG trial] Blocked Lighting");
            enabled=false;
            return;
        }
        world=GameUi.ActiveMainCamera;
        if(!GameUi.InLevel || GameUi.InDesigner || GameUi.HmdActive || Time.timeScale<=0f ||
           !Application.isFocused || !world)
        {
            if(warmup>=0)Debug.Log("[SPG trial] Waiting");
            warmup=start=-1;
            return;
        }
        double now=Time.realtimeSinceStartupAsDouble;
        if(warmup<0)
        {
            warmup=now;
            Debug.Log("[SPG trial] Warmup");
        }
        if(now-warmup<10)return;
        // Count the frame that actually rendered between the two clock reads.
        if(mode!="Stock" && (rendered!=Time.frameCount-1 || invalid!=null))
        {
            Debug.LogWarning("[SPG trial] Blocked "+(rendered!=Time.frameCount-1 ? "Camera" : invalid));
            enabled=false;
            return;
        }
        if(start<0)
        {
            start=now;
            frames=0;
            rayFrames=0;
            Debug.Log("[SPG trial] Sampling");
            return;
        }
        if(mode!="Stock" && hardware)rayFrames++;
        frames++;
        if(now-start<20)return;
        string path=SamplePath(mode,rayFrames,frames);
        Debug.Log("[SPG trial] DXR frames "+rayFrames+"/"+frames);
        if(path=="Mixed")Debug.LogWarning("[SPG trial] Blocked Mixed");
        else Debug.Log("[SPG trial] Result "+mode+" "+(frames/(now-start)).ToString("F1",CultureInfo.InvariantCulture)+" "+path);
        enabled=false;
    }
}
