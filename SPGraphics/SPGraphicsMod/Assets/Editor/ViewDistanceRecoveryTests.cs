using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object=UnityEngine.Object;

public static partial class ViewDistanceTests
{
    // Capture only the exact injected warnings. Unrelated output still reaches
    // the batch log and the package verification step.
    sealed class ExpectedWarnings : ILogHandler, IDisposable
    {
        readonly ILogHandler prior=Debug.unityLogger.logHandler;
        internal readonly List<string> seen=new List<string>();
        public ExpectedWarnings(){Debug.unityLogger.logHandler=this;}
        public void Dispose(){Debug.unityLogger.logHandler=prior;}
        public void LogException(Exception error,Object context){prior.LogException(error,context);}
        public void LogFormat(LogType type,Object context,string format,params object[] args)
        {
            var message=string.Format(format,args);
            if(type==LogType.Warning)
            {
                if(message.StartsWith("[ViewDistance] Disabled after error: System.Exception: fail-fixture",StringComparison.Ordinal))
                {seen.Add("original");return;}
                foreach(var stage in new[]{"sites","camera"})
                {
                    if(!message.StartsWith("[SPGraphics] Cleanup failed in "+stage+": System.NullReferenceException",StringComparison.Ordinal))continue;
                    seen.Add(stage);
                    return;
                }
            }
            prior.LogFormat(type,context,format,args);
        }
    }

    static void TestRestoreIsolation()
    {
        var root=new GameObject("SPG release fault");
        root.SetActive(false);
        var water=new GameObject("SPG retained water");
        try
        {
            using(var log=new ExpectedWarnings())
            {
                var sg=root.AddComponent<SPGraphics>();
                Set(sg,"sites",null);
                Set(sg,"waterFrame",123);
                Call(sg,"Fail",new Exception("fail-fixture"));
                Call(sg,"StopFrame");
                Check((int)Read(sg,"waterFrame")==-1 && (bool)Read(sg,"failed"),"Release skipped after an early fault");
                var vd=root.AddComponent<ViewDistance>();
                Set(vd,"waterTr",water.transform);
                Call(vd,"ScaleWater",5f);
                var cams=(IDictionary)Read(vd,"cams");
                cams.Add(root.AddComponent<Camera>(),null);
                Call(vd,"RestoreAll",false);
                Call(vd,"RestoreAll",false);
                Check(water.transform.localScale==Vector3.one && (bool)Read(vd,"modEnabled"),"Interrupted distance recovery");
                Check(string.Join(",",log.seen.ToArray())=="original,sites,camera","Original error must precede one warning per stage");
            }
        }
        finally { Object.DestroyImmediate(root);Object.DestroyImmediate(water); }
    }

    static Component testWater;
    static void TestSceneOwnership()
    {
        var root=new GameObject("SPG scene ownership");
        root.SetActive(false);
        var source=new GameObject("Water A");
        var next=new GameObject("Water B");
        var data=new TerrainData { heightmapResolution=33 };
        try
        {
            var vd=root.AddComponent<ViewDistance>();
            Set(vd,"percent",500f);
            Set(vd,"waterType",typeof(ViewDistanceTests));
            Set(vd,"fWaterInst",typeof(ViewDistanceTests).GetField("testWater",BindingFlags.NonPublic|BindingFlags.Static));
            source.transform.localScale=new Vector3(8,3,12);
            testWater=source.transform;
            Call(vd,"ApplyWater");
            Check(source.transform.localScale==new Vector3(40,3,60),"Initial water multiplier");
            testWater=null;
            Call(vd,"ApplyWater");
            Check(source.transform.localScale==new Vector3(8,3,12),"Water detached during singleton gap");
            testWater=source.transform;
            Call(vd,"ApplyWater");
            Check(source.transform.localScale==new Vector3(40,3,60),"Water must not compound after a gap");
            source.transform.localScale=new Vector3(7,5,60);
            testWater=next.transform;
            Call(vd,"ApplyWater");
            Check(source.transform.localScale==new Vector3(7,5,12),"Respect an external resize and restore only owned axes");
            Check(next.transform.localScale==new Vector3(5,1,5),"New water owner");
            var tile=root.AddComponent<Terrain>();
            tile.terrainData=data;
            tile.treeDistance=250;
            var tracked=(IDictionary)Read(vd,"terrains");
            var rec=Activator.CreateInstance(tracked.GetType().GetGenericArguments()[1],true);
            tracked.Add(tile,rec);
            Call(vd,"ApplyTerrain",tile,rec,5f);
            CheckNear(tile.treeDistance,1250,.01f,"Tree multiplier");
            testWater=null;
            Call(vd,"RestoreAll",false);
            Call(vd,"ResetSceneTracks");
            CheckNear(tile.treeDistance,250,.01f,"Inactive tile restored before clearing history");
            Check(next.transform.localScale==Vector3.one,"Missing water singleton during restart");
            rec=Activator.CreateInstance(rec.GetType(),true);
            Call(vd,"ApplyTerrain",tile,rec,5f);
            CheckNear(tile.treeDistance,1250,.01f,"Retained tile must not compound after restart");
        }
        finally
        {
            testWater=null;
            Object.DestroyImmediate(root);Object.DestroyImmediate(data);
            Object.DestroyImmediate(source);Object.DestroyImmediate(next);
        }
    }

    static void TestViewportHandoff()
    {
        var root=new GameObject("SPG viewport handoff");
        root.SetActive(false);
        var re=root.AddComponent<SPGReconstruction>();
        try
        {
            var sg=root.AddComponent<SPGraphics>();
            Set(sg,"reconstruction",re);
            var layout=typeof(SPGraphics).GetProperty("LayoutKey",Flags);
            int before=(int)layout.GetValue(sg,null);
            Call(re,"Choose",31);
            Call(re,"CheckViewportOwner","SPGNoSuchViewport");
            Check(!(bool)Read(re,"external") && (int)Read(re,"selection")==31,"Unexpected viewport owner");
            Call(re,"AssemblyChanged",null,new AssemblyLoadEventArgs(typeof(ViewDistanceTests).Assembly));
            Check((bool)Read(re,"assembliesChanged") && !(bool)Read(re,"external"),"Assembly event touched the viewport");
            Call(re,"CheckViewportOwner",typeof(ViewDistanceTests).FullName);
            Check((bool)Read(re,"external") && (int)Read(re,"selection")==-1,"Late viewport owner missed");
            Check((((int)layout.GetValue(sg,null)^before)&(1<<28))!=0,"Viewport owner did not invalidate the panel");
        }
        finally { Object.DestroyImmediate(root); }
    }
}
