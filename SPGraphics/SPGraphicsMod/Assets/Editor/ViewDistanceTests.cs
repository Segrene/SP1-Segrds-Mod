// ViewDistanceTests.cs - Editor batch unit tests for ViewDistanceMath and ViewDistance config/presets.
// Run via -executeMethod ViewDistanceTests.RunAll in batch mode.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using UnityEditor;
using UnityEngine;

public static partial class ViewDistanceTests
{
    static int passed;
    static int failed;
    static readonly List<string> failures = new List<string>();
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void RunAll()
    {
        passed = 0;
        failed = 0;
        failures.Clear();
        Run("CameraDepthOwnership",TestCameraDepthOwnership);
        Run("ReflectionCameraPair",TestReflectionCameraPair);
        Run("NearLightingPair",TestNearLightingPair);
        Run("LiveLensClip",TestLiveLensClip);
        Run("DxrProxyHierarchy",TestDxrProxyHierarchy);
        Run("SceneLayerMask",TestSceneLayerMask);
        Run("SplitLensReplacement",TestSplitLensReplacement);
        Run("Reconstruction",TestReconstruction);
        Run("ReconstructionRecovery",TestReconstructionRecovery);
        Run("SplitHistory",TestSplitHistory);
        Run("DxrOpaqueSlots",TestDxrOpaqueSlots);
        Run("DxrSceneEye",TestDxrSceneEye);
        Run("DxrSurfaceOrigin",TestDxrSurfaceOrigin);
        Run("DxrSeaVisibility",TestDxrSeaVisibility);
        Run("DxrLandMesh",TestDxrLandMesh);
        Run("PhotoDisplay",TestPhotoDisplay);
        Run("WavePacket",TestWavePacket);
        Run("LightingPresets",TestLightingPresets);

        Run("FogDensityAndDistanceMath", TestFogDensityAndDistanceMath);
        Run("FogDensitySmallValueTransitions", TestFogDensitySmallValueTransitions);
        Run("CameraFarClipGuards", TestCameraFarClipGuards);
        Run("ProximityGuardsAndClamps", TestProximityGuardsAndClamps);
        Run("ParsingFormattingAndButtonLabel", TestParsingFormattingAndButtonLabel);
        Run("ConfigRoundTripNonFiniteAndPresets", TestConfigRoundTripNonFiniteAndPresets);
        Run("GraphicsMigration", TestGraphicsMigration);
        Run("SettingsRecovery", TestSettingsRecovery);
        Run("ExternalSettingsRace", TestExternalSettingsRace);
        Run("TrialLighting", TestTrialLighting);
        Run("SiteFinishIdentity", TestSiteFinishIdentity);
        Run("SiteSpotShadows", TestSiteSpotShadows);
        Run("StripContact", TestStripContact);
        Run("MountedGuidance", TestMountedGuidance);
        Run("DistanceOwnership", TestDistanceOwnership);
        Run("RestoreIsolation", TestRestoreIsolation);
        Run("SceneOwnership", TestSceneOwnership);
        Run("ViewportHandoff", TestViewportHandoff);
        Run("EnhancedAssets", TestEnhancedAssets);
        Run("ContentPacks", TestContentPacks);
        Run("TrialRange", TestTrialRange);
        Run("NightExposure", TestNightExposure);
        Run("XrCameraRanges", TestXrCameraRanges);
        Run("DistantVisibility", TestDistantVisibility);
        Run("VrTabletMenu", TestVrTabletMenu);

        Debug.Log(string.Format("[ViewDistanceTests] finished: passed={0}, failed={1}", passed, failed));
        if (failed > 0)
        {
            foreach (string f in failures) Debug.LogError("[ViewDistanceTests] FAIL: " + f);
            EditorApplication.Exit(1);
        }
    }

    static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Debug.Log("[ViewDistanceTests] PASS: " + name);
        }
        catch (Exception e)
        {
            failed++;
            failures.Add(name + ": " + e.Message);
        }
    }

    static void Check(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    static void CheckNear(float actual, float expected, float tol, string msg)
    {
        if (float.IsNaN(actual) || float.IsInfinity(actual) || Mathf.Abs(actual - expected) > tol)
            throw new Exception(string.Format("{0} (expected {1}, got {2}, tol {3})", msg, expected, actual, tol));
    }

    static object Read(object obj, string field) { return obj.GetType().GetField(field, Flags).GetValue(obj); }
    static void Set(object obj, string field, object val) { obj.GetType().GetField(field, Flags).SetValue(obj, val); }
    static object Call(object obj, string method, params object[] args) { return obj.GetType().GetMethod(method, Flags).Invoke(obj, args); }

    static void TestCameraDepthOwnership()
    {
        var type=typeof(SPGraphics).Assembly.GetType("CameraDepthRequest",true);
        var first=Activator.CreateInstance(type,true);
        var second=Activator.CreateInstance(type,true);
        var a=new GameObject("SPG depth A").AddComponent<Camera>();
        var b=new GameObject("SPG depth B").AddComponent<Camera>();
        var depth=DepthTextureMode.Depth;
        var motion=DepthTextureMode.MotionVectors;
        var other=DepthTextureMode.DepthNormals;
        try
        {
            foreach(var initial in new[]{DepthTextureMode.None,depth,motion,other,depth|motion|other})
            for(int order=0;order<4;order++)
            {
                a.depthTextureMode=initial;
                var original=a.depthTextureMode;
                var one=(order&1)==0 ? depth : depth|motion;
                var two=(order&1)==0 ? depth|motion : depth;
                Call(first,"Require",a,one);
                Call(first,"Require",a,one);
                Call(second,"Require",a,two);
                Check(a.depthTextureMode==(original|depth|motion),"all depth bits set "+initial+"/"+order+" observed="+a.depthTextureMode);
                a.depthTextureMode|=other;
                Call((order&2)==0?first:second,"Release");
                var remaining=(order&2)==0 ? two : one;
                Check(a.depthTextureMode==(original|remaining|other),"cross-release ownership "+initial+"/"+order+" original="+original+" observed="+a.depthTextureMode);
                Call(first,"Release");Call(second,"Release");
                Check(a.depthTextureMode==(original|other),"preserve external depth requests "+initial+"/"+order+" original="+original+" observed="+a.depthTextureMode);
            }
            a.depthTextureMode=b.depthTextureMode=DepthTextureMode.None;
            Call(first,"Require",a,depth);
            Call(first,"Require",b,depth|motion);
            Check(a.depthTextureMode==0 && b.depthTextureMode==(depth|motion),"camera switch");
            Call(first,"Require",b,DepthTextureMode.None);
            Check(b.depthTextureMode==0,"tier zero");
            Call(first,"Require",a,depth);
            UnityEngine.Object.DestroyImmediate(a.gameObject);
            Call(first,"Release");
        }
        finally
        {
            Call(first,"Release");Call(second,"Release");
            if(a)UnityEngine.Object.DestroyImmediate(a.gameObject);
            if(b)UnityEngine.Object.DestroyImmediate(b.gameObject);
        }
    }

    static void TestReflectionCameraPair()
    {
        var type=typeof(SPGraphics).Assembly.GetType("DxrTerrain",true);
        var dxr=Activator.CreateInstance(type,true);
        const string path="Assets/ViewDistance/Graphics/";
        var worldRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(path+"SurfaceReflections.raytrace");
        var nearRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(path+"NearReflections.raytrace");
        Check(worldRays && nearRays && worldRays!=nearRays,"independent ray generation assets");
        Call(dxr,"ConfigureSurfaces",worldRays,nearRays,AssetDatabase.LoadAssetAtPath<Shader>(path+"SurfaceReflections.shader"));
        var world=new GameObject("SPG world").AddComponent<Camera>();
        var a=new GameObject("SPG near A").AddComponent<Camera>();
        var b=new GameObject("SPG near B").AddComponent<Camera>();
        var stage=UnityEngine.Rendering.CameraEvent.AfterForwardOpaque;
        var depth=DepthTextureMode.Depth;
        var other=DepthTextureMode.DepthNormals;
        try
        {
            world.depth=0;
            a.depth=b.depth=1;
            a.depthTextureMode=other;
            b.depthTextureMode=depth;
            Call(dxr,"BindSurfaces",world);
            Call(dxr,"BindPlaneSurfaces",world,a);
            Call(dxr,"BindPlaneSurfaces",world,a);
            var main=Read(dxr,"worldSurfaces");
            var near=Read(dxr,"planeSurfaces");
            Check(world.GetCommandBuffers(stage).Length==1 && a.GetCommandBuffers(stage).Length==1 &&
                a.depthTextureMode==(depth|other),"single near depth and command");
            Check(!ReferenceEquals(Read(main,"apply"),Read(near,"apply")) &&
                !ReferenceEquals(Read(main,"commands"),Read(near,"commands")),"independent reflection events");
            Set(main,"frame",Time.frameCount);
            Set(near,"frame",Time.frameCount);
            Call(dxr,"BeginSurfaces",a);
            Check((int)Read(main,"frame")==Time.frameCount && (int)Read(near,"frame")==-1,"independent timestamps");
            Set(near,"frame",Time.frameCount);
            Call(dxr,"BeginSurfaces",world);
            Check((int)Read(main,"frame")==-1 && (int)Read(near,"frame")==-1,"clear stale near commands");
            Call(dxr,"BindPlaneSurfaces",world,b);
            Check(a.GetCommandBuffers(stage).Length==0 && a.depthTextureMode==other &&
                b.GetCommandBuffers(stage).Length==1,"replace plane only");
            Set(near,"failed",true);
            Call(dxr,"BindSurfaces",world);
            Check(b.GetCommandBuffers(stage).Length==0 && world.GetCommandBuffers(stage).Length==1 &&
                !(bool)Read(main,"failed"),"near failure leaves world attached");
            Call(dxr,"ResetFailure");
            Call(dxr,"BindPlaneSurfaces",world,b);
            Check(!(bool)Read(near,"failed") && b.GetCommandBuffers(stage).Length==1,"retry near reflections");
            b.enabled=false;
            Call(dxr,"BindPlaneSurfaces",world,b);
            Check(b.GetCommandBuffers(stage).Length==0 && b.depthTextureMode==depth,"preserve external depth");
            a.depth=-1;
            Call(dxr,"BindPlaneSurfaces",world,a);
            Check(a.GetCommandBuffers(stage).Length==0,"skip reversed order");
            a.depth=1;
            Call(dxr,"BindPlaneSurfaces",world,a);
            UnityEngine.Object.DestroyImmediate(a.gameObject);
            Call(dxr,"BindPlaneSurfaces",world,null);
            Check(Read(near,"commands")==null && world.GetCommandBuffers(stage).Length==1,"destroyed lens");
            Call(dxr,"ReleaseSurfaces");
            Check(world.GetCommandBuffers(stage).Length==0,"detach world");
        }
        finally
        {
            Call(dxr,"ReleaseSurfaces");
            if(a)UnityEngine.Object.DestroyImmediate(a.gameObject);
            if(b)UnityEngine.Object.DestroyImmediate(b.gameObject);
            if(world)UnityEngine.Object.DestroyImmediate(world.gameObject);
        }
    }

    static void TestNearLightingPair()
    {
        const string path="Assets/ViewDistance/Graphics/";
        var lighting=AssetDatabase.LoadAssetAtPath<Shader>(path+"Lighting.shader");
        var atmosphere=AssetDatabase.LoadAssetAtPath<Shader>(path+"Atmosphere.shader");
        Check(lighting && atmosphere && !ShaderUtil.ShaderHasError(lighting) &&
            !ShaderUtil.ShaderHasError(atmosphere),"near lighting shaders");
        var host=new GameObject("SPG paired lighting");
        host.SetActive(false);
        var spg=host.AddComponent<SPGraphics>();
        spg.atmosphere=atmosphere;
        var terrain=Read(spg,"terrain");
        Set(terrain,"nearLighting",lighting);
        var world=new GameObject("SPG lighting world").AddComponent<Camera>();
        var a=new GameObject("SPG lighting A").AddComponent<Camera>();
        var b=new GameObject("SPG lighting B").AddComponent<Camera>();
        var opaque=UnityEngine.Rendering.CameraEvent.AfterForwardOpaque;
        var alpha=UnityEngine.Rendering.CameraEvent.BeforeForwardAlpha;
        const DepthTextureMode depth=DepthTextureMode.Depth,other=DepthTextureMode.DepthNormals;
        Action<Camera> gi=c=>Call(terrain,"BindLightPair",world,c);
        Action<Camera> contacts=c=>Call(spg,"BindContactPair",world,c);
        void Verify(Camera cam,bool live,bool contact,DepthTextureMode expected)
        {
            var first=cam.GetCommandBuffers(opaque);
            var second=cam.GetCommandBuffers(alpha);
            Check(first.Length==(live?1:0) && (!live || first[0].name=="SPGraphics / Near live lighting"),
                "GI at opaque stage "+cam.name);
            Check(second.Length==(contact?1:0) && (!contact || second[0].name=="SPGraphics / Near contact lighting"),
                "contacts before transparency "+cam.name);
            Check(cam.depthTextureMode==expected,"near lighting depth "+cam.name+" "+cam.depthTextureMode);
        }
        try
        {
            world.depth=0;
            a.depth=b.depth=1;
            a.clearFlags=b.clearFlags=CameraClearFlags.Depth;
            a.farClipPlane=b.farClipPlane=world.nearClipPlane=100;
            a.depthTextureMode=other;
            b.depthTextureMode=depth;
            // Creation and release order are independent of rendering order.
            for(int order=0;order<4;order++)
            {
                var first=(order&1)==0?gi:contacts;
                var second=(order&1)==0?contacts:gi;
                first(a);second(a);
                var light=Read(terrain,"planeMaterial") as Material;
                var contact=Read(spg,"nearContactMaterial") as Material;
                Check(light && light.shader==lighting && light.FindPass("SPG_NEAR_LIVE")>=0 &&
                    contact && contact.shader==atmosphere && light!=contact,"independent near materials");
                gi(a);contacts(a);
                Verify(a,true,true,depth|other);
                Check(light==Read(terrain,"planeMaterial") as Material &&
                    contact==Read(spg,"nearContactMaterial") as Material,"repeat bind reuses materials");
                bool giFirst=(order&2)==0;
                (giFirst?gi:contacts)(null);
                Verify(a,!giFirst,giFirst,depth|other);
                (giFirst?contacts:gi)(null);
                Verify(a,false,false,other);
                Check(!light && !contact,"release near materials");
            }
            gi(a);contacts(a);
            gi(b);
            Verify(a,false,true,depth|other);
            Verify(b,true,false,depth);
            contacts(b);
            Verify(a,false,false,other);
            Verify(b,true,true,depth);
            b.clearFlags=CameraClearFlags.Nothing;
            gi(b);contacts(b);
            Verify(b,false,false,depth);
            a.farClipPlane=10;
            gi(a);contacts(a);
            Verify(a,false,false,other);
            a.farClipPlane=world.nearClipPlane;
            gi(a);contacts(a);
            UnityEngine.Object.DestroyImmediate(a.gameObject);
            gi(null);contacts(null);
            Check(Read(terrain,"planeLight")==null && Read(spg,"nearContactPass")==null,"destroyed lighting lens");
            Verify(world,false,false,DepthTextureMode.None);
        }
        finally
        {
            Call(terrain,"ReleasePlaneLight");
            Call(spg,"DetachNearContacts");
            if(a)UnityEngine.Object.DestroyImmediate(a.gameObject);
            if(b)UnityEngine.Object.DestroyImmediate(b.gameObject);
            UnityEngine.Object.DestroyImmediate(world.gameObject);
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    static void TestFogDensityAndDistanceMath()
    {
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 100f, -1f), 1f, 1e-5f, "100% same");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 200f, -1f), 0.5f, 1e-5f, "200% same");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 50f, -1f), 2f, 1e-5f, "50% same");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 100f, 0f), 0f, 1e-5f, "fog off -> density 0");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 100f, 400f), 0.25f, 1e-5f, "independent fog 400%");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(false, true, 200f, 0f), 1f, 1e-5f, "mod off restores 1");
        CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, false, 200f, 0f), 1f, 1e-5f, "doFog false restores 1");

        CheckNear(ViewDistanceMath.EffectiveFogDistanceScale(true, true, 100f, 0f), 100f, 1e-4f, "fog off linear distance scale");
        CheckNear(ViewDistanceMath.EffectiveFogDistanceScale(true, true, 200f, -1f), 2f, 1e-4f, "200% linear distance scale");
        CheckNear(ViewDistanceMath.EffectiveFogDistanceScale(false, true, 200f, 0f), 1f, 1e-4f, "disabled linear distance scale");
    }

    static void TestFogDensitySmallValueTransitions()
    {
        // SP1 40 km default exponential-squared fog density is ~6.5873e-5.
        const float baseD = 6.5873e-5f;
        float d500 = baseD / 5f;     // 1.3175e-5
        float d1000 = baseD / 10f;   // 6.5873e-6
        float d10000 = baseD / 100f; // 6.5873e-7

        Check(!ViewDistanceMath.Same(d500, d1000), "500% vs 1000% fog density must differ");
        Check(!ViewDistanceMath.Same(d1000, 0f), "1000% vs Off fog density must differ");
        Check(!ViewDistanceMath.Same(0f, d1000), "Off vs 1000% fog density must differ");
        Check(!ViewDistanceMath.Same(d10000, 0f), "10000% vs Off fog density must differ");
        Check(ViewDistanceMath.Same(d1000, d1000), "identical small fog density matches");

        float origDensity = RenderSettings.fogDensity;
        float origStart = RenderSettings.fogStartDistance;
        float origEnd = RenderSettings.fogEndDistance;
        var go = new GameObject("ViewDistanceFogTransitionTest");
        go.SetActive(false);
        try
        {
            RenderSettings.fogDensity = baseD;
            var vd = go.AddComponent<ViewDistance>();
            Set(vd, "doLod", false);
            Set(vd, "doShadow", false);
            Set(vd, "doFog", true);
            Set(vd, "modEnabled", true);

            Call(vd, "SetFogPercent", 500f, false);
            CheckNear(RenderSettings.fogDensity, d500, 1e-8f, "apply 500% fog");
            Call(vd, "SetFogPercent", 1000f, false);
            CheckNear(RenderSettings.fogDensity, d1000, 1e-8f, "500% -> 1000% fog");
            Call(vd, "SetFogPercent", 0f, false);
            CheckNear(RenderSettings.fogDensity, 0f, 1e-9f, "1000% -> Off fog");
            Call(vd, "SetFogPercent", 1000f, false);
            CheckNear(RenderSettings.fogDensity, d1000, 1e-8f, "Off -> 1000% fog");
            Call(vd, "SetFogPercent", 500f, false);
            CheckNear(RenderSettings.fogDensity, d500, 1e-8f, "1000% -> 500% fog");
            Call(vd, "SetFogPercent", -1f, false);
            CheckNear(RenderSettings.fogDensity, baseD, 1e-8f, "restore Same (100%) fog");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
            RenderSettings.fogDensity = origDensity;
            RenderSettings.fogStartDistance = origStart;
            RenderSettings.fogEndDistance = origEnd;
        }
    }

    static void TestCameraFarClipGuards()
    {
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 2f, true, true, 1000000f, 5000f), 80000f, 1f, "cam 200%");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 50f, true, true, 1000000f, 5000f), 1000000f, 1f, "cam maxFar cap");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 0.25f, true, true, 1000000f, 5000f), 10000f, 1f, "cam 25%");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 0.05f, true, true, 1000000f, 5000f), 5000f, 1f, "cam minFarFloor");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 100f, 0.05f, true, true, 1000000f, 5000f), 10000f, 1f, "cam near*100 floor");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(3000f, 0.1f, 0.5f, true, true, 1000000f, 5000f), 3000f, 1f, "cam below floor keeps base");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 2f, false, true, 1000000f, 5000f), 40000f, 1f, "mod off keeps base");
        CheckNear(ViewDistanceMath.ComputeCameraFarClip(40000f, 0.1f, 2f, true, false, 1000000f, 5000f), 40000f, 1f, "doCamera off keeps base");
    }

    static void TestProximityGuardsAndClamps()
    {
        float s, a, u;

        // Standard island (20/35/45 km) at 200% -> 40/70/90 km
        ViewDistanceMath.ComputeProximitySquared(
            20000f * 20000f, 35000f * 35000f, 45000f * 45000f,
            2f, true, true, false, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(s), 40000f, 1f, "island 200% sync");
        CheckNear(Mathf.Sqrt(a), 70000f, 1f, "island 200% async");
        CheckNear(Mathf.Sqrt(u), 90000f, 1f, "island 200% unload");

        // Terrain tiles must NEVER shrink below 100%, but may still expand above 100%
        ViewDistanceMath.ComputeProximitySquared(
            30000f * 30000f, 45000f * 45000f, 55000f * 55000f,
            0.5f, true, true, true, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 55000f, 1f, "terrain never shrinks below 100%");

        ViewDistanceMath.ComputeProximitySquared(
            30000f * 30000f, 45000f * 45000f, 55000f * 55000f,
            2f, true, true, true, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 110000f, 1f, "terrain expands above 100%");

        // Excluded easter egg must not expand, but may shrink
        ViewDistanceMath.ComputeProximitySquared(
            5000f * 5000f, 8000f * 8000f, 10000f * 10000f,
            3f, true, true, false, true, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 10000f, 1f, "excluded never expands");

        ViewDistanceMath.ComputeProximitySquared(
            5000f * 5000f, 8000f * 8000f, 10000f * 10000f,
            0.5f, true, true, false, true, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 5000f, 1f, "excluded allowed to shrink");

        // Shrinking a short object (3/4/5 km) at 25% respects minUnloadFloor=3000 m
        ViewDistanceMath.ComputeProximitySquared(
            3000f * 3000f, 4000f * 4000f, 5000f * 5000f,
            0.25f, true, true, false, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 3000f, 1f, "minUnloadFloor protects short object");

        // Preserve native ranges already below minUnloadFloor
        ViewDistanceMath.ComputeProximitySquared(
            500f * 500f, 1000f * 1000f, 2000f * 2000f,
            0.5f, true, true, false, false, 500000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 2000f, 1f, "native range below unload floor stays unchanged");

        // Expanding caps proportionally at maxLoad=150 km
        ViewDistanceMath.ComputeProximitySquared(
            15000f * 15000f, 40000f * 40000f, 50000f * 50000f,
            5f, true, true, false, false, 150000f, 3000f,
            out s, out a, out u);
        CheckNear(Mathf.Sqrt(u), 150000f, 1f, "maxLoad cap on unload");
        CheckNear(Mathf.Sqrt(s), 45000f, 1f, "maxLoad cap scales sync proportionally");
    }

    static void TestNightExposure()
    {
        var f=typeof(SPGraphics).GetMethod("NightWeight",BindingFlags.Static|BindingFlags.NonPublic);
        Func<float,float,float> exposure=(day,pct)=>(float)f.Invoke(null,new object[]{day,pct});
        Check(exposure(1,100)==0 && exposure(0,0)==0 && exposure(0,100)==1,"night endpoints");
        Check(Mathf.Abs(exposure(0,50)-0.5f)<0.001f,"night strength");
        for(int i=1;i<=100;i++)
            Check(exposure(i/100f,100)<=exposure((i-1)/100f,100),"monotonic twilight");
        var shader=AssetDatabase.LoadAssetAtPath<Shader>("Assets/ViewDistance/Graphics/Atmosphere.shader");
        var m=new Material(shader);
        try { Check(m.FindPass("NIGHT")==4,"night stage index"); }
        finally { UnityEngine.Object.DestroyImmediate(m); }
    }
    static void TestLightingPresets()
    {
        var type=typeof(SPGraphics).GetNestedType("Options",BindingFlags.NonPublic);
        var previous=Activator.CreateInstance(type,true);
        Set(previous,"vrPreset",2);
        Set(previous,"upscaler",4);
        Set(previous,"aircraftPbr",false);
        Set(previous,"live",false);
        Set(previous,"materials",false);
        string saved=JsonUtility.ToJson(previous);
        for(int level=0;level<3;level++)
        {
            var next=Call(previous,"Preset",level);
            Check(!ReferenceEquals(previous,next) && saved==JsonUtility.ToJson(previous),"unchanged preset source");
            Check((bool)Read(next,"enabled")== (level!=0) && (bool)Read(next,"hardware")== (level==2) &&
                (bool)Read(next,"surfaceReflections")== (level==2) && (int)Read(next,"upscaler")==0,"explicit rays only");
            Check((int)Read(next,"vrPreset")==2 && !(bool)Read(next,"aircraftPbr"),"unrelated options preserved");
            if(level==2)Check((bool)Read(next,"live") && (bool)Read(next,"materials"),"photo lighting");
        }
    }

    static void TestWavePacket()
    {
        var type=typeof(SPGraphics).Assembly.GetType("WaveLighting",true);
        var waves=Activator.CreateInstance(type,true);
        var camera=new GameObject("Wave test eye").AddComponent<Camera>();
        var direct=type.GetMethod("Direct",BindingFlags.Static|BindingFlags.NonPublic);
        try
        {
            var packet=new Vector4[24];
            camera.transform.position=new Vector3(0,5,0);
            packet[0]=new Vector4(0,5,0,0);
            packet[1]=new Vector4(1,.7f,1,0);
            packet[2]=new Vector4(.6f,.8f,0,1);
            packet[3]=new Vector4(1,1,1,.5f);
            packet[6].w=.25f;
            packet[8]=new Vector4(0,1,.25f,.3f);
            packet[16]=new Vector4(.5f,.2f,12.56f,3);
            Check((bool)Call(waves,"Submit",camera,packet),"valid wave packet");
            CheckNear((float)direct.Invoke(null,new object[]{packet}),.35f,.00001f,"daylight transmission");
            packet[16].y=3;
            CheckNear(((Vector4[])Read(waves,"data"))[16].y,.2f,.00001f,"owned wave snapshot");
            packet[2].w=0;
            Check((float)direct.Invoke(null,new object[]{packet})==0,"no reflection from a high moon");
            packet[2].w=1;
            packet[6].w=0;
            Check((float)direct.Invoke(null,new object[]{packet})==0,"no focus on flat water");
            Check(!(bool)Call(waves,"Submit",camera,new Vector4[7]) && (int)Read(waves,"frame")==-1,
                "legacy water data cannot revive a stale wave packet");
            packet[8].x=1;
            Check(!(bool)Call(waves,"Submit",camera,packet),"reject unnormalised wave axis");
            packet[8].x=0;
            packet[16].y=float.NaN;
            Check(!(bool)Call(waves,"Submit",camera,packet),"reject nonfinite phase");
            packet[16].y=0;
            packet[0].x=10;
            Check(!(bool)Call(waves,"Submit",camera,packet),"reject other camera");
        }
        finally
        {
            ((IDisposable)waves).Dispose();
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
        }
    }

    static void TestPhotoDisplay()
    {
        var method=typeof(SPGraphics).Assembly.GetType("PathPhoto",true)
            .GetMethod("Display",BindingFlags.NonPublic|BindingFlags.Static);
        var display=(Func<Color,int,float,Color32>)Delegate.CreateDelegate(typeof(Func<Color,int,float,Color32>),method);
        var reference=display(new Color(0f,.5f,10f,1f),1,1f);
        Check(reference.r==0 && reference.g>120 && reference.g<255 && reference.b==255 && reference.a==255,"display curve");
        Check(display(new Color(0f,8,160,16),16,1).Equals(reference),"sum before display");
        Check(display(new Color(0f,2,40,8),8,2).Equals(reference),"linear exposure");
        Action<Color,int,float> invalid=(c,n,gain)=>{
            try{display(c,n,gain);}
            catch(System.IO.InvalidDataException){return;}
            throw new Exception("Accepted invalid photo");
        };
        invalid(Color.clear,0,1);
        invalid(Color.white,8,1);
        invalid(Color.white,1,float.NaN);
        invalid(new Color(0,float.PositiveInfinity,0),1,1);
        invalid(new Color(-1,1,1),1,1);
        invalid(new Color(0,0,float.NaN),1,1);
        var fits=(Func<int,float,int,bool>)Delegate.CreateDelegate(typeof(Func<int,float,int,bool>),
            method.DeclaringType.GetMethod("Fits",BindingFlags.NonPublic|BindingFlags.Static));
        Check(fits(1280,16f/9f,16) && fits(960,16f/9f,32) && fits(640,16f/9f,64),"supported photo sizes");
        Check(fits(1280,16f/9f,64) && fits(1920,16f/9f,256) && fits(3840,16f/9f,256),"accumulated sizes");
        Check(!fits(3840,4f/3f,64) && !fits(640,float.NaN,16) && !fits(640,.1f,16) &&
            !fits(640,16f/9f,15) && !fits(1920,16f/9f,512) && !fits(4096,2,16),"bounded photo dispatch");
        var film=AssetDatabase.LoadAssetAtPath<Shader>("Assets/ViewDistance/Graphics/Cinematic.shader");
        var source=AssetDatabase.LoadAssetAtPath<Shader>("Assets/ViewDistance/Graphics/FlightSources.shader");
        Check(film && !ShaderUtil.ShaderHasError(film) && film.passCount==4 &&
            source && !ShaderUtil.ShaderHasError(source) && source.passCount==2,"flight and photo display passes");
        var area=AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/ViewDistance/Graphics/VanillaEnhanced/Studio.json");
        if(area)
        {
            var parse=typeof(SPGraphics).Assembly.GetType("PhotoStudio",true).GetMethod("Read");
            Check(parse.Invoke(null,new object[]{area.text})!=null,"embedded studio");
        }
    }

    static void TestDxrLandMesh()
    {
        var method=typeof(SPGraphics).Assembly.GetType("DxrTerrain")
            .GetMethod("LandMesh",BindingFlags.Static|BindingFlags.NonPublic);
        var data=new TerrainData { heightmapResolution=257, size=new Vector3(512,100,256) };
        Mesh a=null,b=null,coarse=null;
        try
        {
            var h=new float[257,257];
            for(int z=0;z<=256;z++)
            for(int x=0;x<=256;x++)h[z,x]=(z+2*x)/1024f;
            data.SetHeights(0,0,h);
            data.SetHoles(3,2,new bool[1,1]);
            a=(Mesh)method.Invoke(null,new object[]{data,0,0,1,-5});
            b=(Mesh)method.Invoke(null,new object[]{data,128,0,1,-5});
            coarse=(Mesh)method.Invoke(null,new object[]{data,0,0,2,-5});
            Check(a.GetIndexCount(0)==128*128*6-6 && b.GetIndexCount(0)==128*128*6,"terrain hole mask");
            Check(coarse.GetIndexCount(0)==a.GetIndexCount(0),"hole retained at coarse sampling");
            var va=a.vertices;
            var vb=b.vertices;
            for(int z=0;z<=128;z++)Check(va[z*129+128]==vb[z*129],"shared heightfield seam");
            Check((va[64*129+128]-new Vector3(256,31.25f,64)).magnitude<.01f,"height axes and scale");
            var tri=a.triangles;
            Check(tri[0]==0 && tri[2]==130 && tri[3]==0 && tri[4]==130,"terrain height interpolation diagonal");
            Check(Vector3.Cross(va[tri[1]]-va[tri[0]],va[tri[2]]-va[tri[0]]).y>0,"terrain normal");
            Check((Mesh)method.Invoke(null,new object[]{data,0,0,1,40})==null,"submerged tile");
            data.SetHoles(0,0,new bool[128,128]);
            Check((Mesh)method.Invoke(null,new object[]{data,0,0,1,-5})==null,"empty tile");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(a);
            UnityEngine.Object.DestroyImmediate(b);
            UnityEngine.Object.DestroyImmediate(coarse);
            UnityEngine.Object.DestroyImmediate(data);
        }
    }

    static void TestDxrSeaVisibility()
    {
        var method=typeof(SPGraphics).Assembly.GetType("DxrTerrain")
            .GetMethod("SeaVisible",BindingFlags.NonPublic|BindingFlags.Static);
        var grid=new Vector4(-384,-384,3,1f/768);
        Func<Vector3,Vector3,Vector3,Vector3,bool> visible=(eye,x,y,z)=>
            (bool)method.Invoke(null,new object[]{eye,x,y,z,grid});
        Check(!visible(Vector3.up*510,Vector3.right,Vector3.up*.5f,Vector3.forward),"high horizon");
        Check(!visible(Vector3.up*180,Vector3.right,Vector3.forward,Vector3.up),"overhead");
        // Every constructed ray passes through a valid receiver. Include
        // rolled asymmetric eyes and points close to the grid boundary.
        var rng=new System.Random(419);
        Func<float> signed=()=>2f*(float)rng.NextDouble()-1;
        for(int i=0;i<1024;i++)
        {
            var q=Quaternion.Euler(signed()*90,signed()*180,signed()*180);
            var x=q*Vector3.right*(1.2f+signed());
            var y=q*Vector3.up*(1.2f+signed());
            var z=q*Vector3.forward+x*(signed()*.4f)+y*(signed()*.4f);
            Vector3 ray=z+x*(i%2==0?signed():1)+y*(i%3==0?signed():-1);
            var target=new Vector3(signed()*376,signed()*3.99f,signed()*376);
            Check(visible(target-ray*(1+500*(signed()+1)),x,y,z),"lost sea receiver "+i);
        }
    }

    static void TestDxrSceneEye()
    {
        var method=typeof(SPGraphics).Assembly.GetType("TerrainLighting")
            .GetMethod("SceneEye",BindingFlags.NonPublic|BindingFlags.Static);
        var position=new Vector3(31.009f,-.011f,16.027f);
        var local=new Vector3(20,-4,40);
        foreach(float d in new[]{0f,524288f,-524288f,1048576f})
        {
            var offset=new Vector3(d,0,-d);
            var actual=(Vector3)method.Invoke(null,new object[]{position,offset,offset+local});
            Check(Vector3.Distance(actual,position-local)<.00001f,"camera sub-texel precision");
        }
        var snap=typeof(SPGraphics).Assembly.GetType("TerrainLighting")
            .GetMethod("CacheCentre",BindingFlags.NonPublic|BindingFlags.Static);
        foreach(int quality in new[]{0,1,2,3})
        {
            int colour=quality==1 ? 512 : quality==2 ? 1024 : 1536;
            int rays=quality==1 ? 192 : quality==2 ? 320 : 512;
            foreach(float width in new[]{6000f,9600f,12800f})
            foreach(float sign in new[]{-1f,1f})
            {
                var eye=new Vector3(sign*14537.5f,1620,-sign*59037.5f);
                var before=(Vector3)snap.Invoke(null,new object[]{eye,-16f,width*.5f,quality,colour,true});
                var travel=new Vector3(2,0,-3)*(width/64);
                var after=(Vector3)snap.Invoke(null,new object[]{eye+travel,-16f,width*.5f,quality,colour,true});
                Check(before.y==-16f && (after-before-travel).sqrMagnitude<.00001f,"coherent world cache travel");
                foreach(float axis in new[]{before.x,before.z,after.x,after.z})
                foreach(int size in new[]{colour,rays})
                {
                    float index=axis/(width/size);
                    Check(Mathf.Abs(index-Mathf.Round(index))<.002f,"whole cache texels");
                }
                float step=width/colour;
                var fallback=(Vector3)snap.Invoke(null,new object[]{eye,-16f,width*.5f,quality,colour,false});
                var oldGrid=new Vector3(Mathf.Round(eye.x/step)*step,-16f,Mathf.Round(eye.z/step)*step);
                Check(fallback.Equals(oldGrid),"heightfield retains its own grid quality="+quality+
                      " width="+width+" actual="+fallback.ToString("F6")+" expected="+oldGrid.ToString("F6"));
            }
        }
    }

    static void TestDxrSurfaceOrigin()
    {
        var method=typeof(SPGraphics).Assembly.GetType("DxrTerrain")
            .GetMethod("RelativeSurfaces",BindingFlags.NonPublic|BindingFlags.Static);
        var use=(Func<Vector3,bool,bool>)Delegate.CreateDelegate(typeof(Func<Vector3,bool,bool>),method);
        foreach(var axis in new[]{Vector3.up,Vector3.right,Vector3.back})
        {
            Check(!use(axis*511.9f,false) && use(axis*512f,false),"relative surface activation");
            Check(use(axis*256f,true) && !use(axis*255.9f,true),"relative surface release");
            Check(use(axis*7400f,false) && use(-axis*7400f,false),"signed scene extent");
        }
        Check(!use(Vector3.one*320f,false) && use(Vector3.one*320f,true),"surface frame hysteresis");
        var dxr=Activator.CreateInstance(method.DeclaringType,true);
        var mask=method.DeclaringType.GetMethod("SceneMask",BindingFlags.Static|BindingFlags.NonPublic);
        foreach(bool fixture in new[]{false,true})
        for(int i=0;i<3;i++)
            Check((uint)mask.Invoke(null,new object[]{i>0,i==2,fixture})==(1u<<(i+(fixture?3:0))),
                  "receiver and fixture visibility masks");
        var anchor=new Vector3(128,7400,-256);
        Set(dxr,"surfaceOrigin",anchor);
        Check((Vector4)Call(dxr,"SurfaceEye",anchor)==Vector4.zero,"incomplete mask uses atlas");
        Set(dxr,"relativeReady",true);
        Check((Vector4)Call(dxr,"SurfaceEye",anchor)==new Vector4(0,0,0,1),"RR shares world origin");
        var near=anchor+new Vector3(.125f,-.25f,.5f);
        Check((Vector4)Call(dxr,"SurfaceEye",near)==new Vector4(.125f,-.25f,.5f,1),"near lens relative eye");
    }

    static void TestDxrOpaqueSlots()
    {
        var method=typeof(SPGraphics).Assembly.GetType("DxrTerrain")
            .GetMethod("OpaqueMask",BindingFlags.NonPublic|BindingFlags.Static);
        var solid=new Material(Shader.Find("Unlit/Color")) { renderQueue=2500 };
        var glass=new Material(solid) { renderQueue=3001 };
        try
        {
            var slots=new List<Material>{glass,solid,null,glass};
            var args=new object[]{slots,4,null,0u};
            Check((uint)method.Invoke(null,args)==2u && (Material)args[2]==solid,"glass before solid");
            slots.Reverse();
            Check((uint)method.Invoke(null,args)==4u && (Material)args[2]==solid,"slot order changed");
            slots[2]=glass;
            Check((uint)method.Invoke(null,args)==0 && (Material)args[2]==null,"empty and glass only");
            slots[0]=solid;
            args[1]=32;
            Check((uint)method.Invoke(null,args)==1u,"missing slots");
            while(slots.Count<31)slots.Add(null);
            slots.Add(solid);
            Check((uint)method.Invoke(null,args)==0x80000001u && (uint)args[3]==0,"last submesh");
            var cutout=new Material(Shader.Find("Standard")) { renderQueue=2450 };
            try
            {
                slots[31]=cutout;
                cutout.EnableKeyword("_ALPHATEST_ON");
                Check((uint)method.Invoke(null,args)==0x80000001u && (uint)args[3]==0x80000000u,"cutout only in last slot");
                cutout.DisableKeyword("_ALPHATEST_ON");
                cutout.SetOverrideTag("RenderType","TransparentCutout");
                Check((uint)method.Invoke(null,args)==0x80000001u && (uint)args[3]==0x80000000u,"cutout tag");
                cutout.SetOverrideTag("RenderType","Transparent");
                Check((uint)method.Invoke(null,args)==1u && (uint)args[3]==0,"early transparent excluded");
            }
            finally { UnityEngine.Object.DestroyImmediate(cutout); }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(solid);
            UnityEngine.Object.DestroyImmediate(glass);
        }
    }

    static void TestSplitHistory()
    {
        var history=typeof(SPGReconstruction).Assembly.GetType("ReconstructionPass",true)
            .GetNestedType("SplitHistory",BindingFlags.NonPublic);
        var apply=(Func<int,bool,float,float,Vector3,float,float,float,bool,bool>)Delegate.CreateDelegate(
            typeof(Func<int,bool,float,float,Vector3,float,float,float,bool,bool>),
            Activator.CreateInstance(history),history.GetMethod("Update"));
        bool Update(int method,bool stereo,float prior,float next,Vector3 move,
                    float rotationDot,float fovDelta,float seconds,bool linked=true)
            => apply(method,stereo,prior,next,move,rotationDot,fovDelta,seconds,linked);
        const float dt=1f/60;
        bool Cut(int method,bool stereo,float prior,float next,Vector3 move)
        {
            Update(method,stereo,prior,prior,move,1,0,dt);
            return Update(method,stereo,prior,next,move,1,0,dt);
        }
        var up=new Vector3(2.9f,1.25f,0);
        foreach(int method in new[]{0,1,2,3,4})
        {
            Check(!Cut(method,false,1f,2f,Vector3.zero),"existing split tolerance");
            Check(Cut(method,true,3f,4.25f,up),"stereo split");
            Check(Cut(method,false,3f,4.25f,up)==(method!=4),"low climb");
            Check(Cut(method,false,4.25f,3f,-up)==(method!=4),"low descent");
            Check(Cut(method,false,10f,100f,up),"high split");
            Check(Cut(method,false,3f,4.25f,Vector3.zero),"lens jump");
            Check(Cut(method,false,3f,4.25f,-up),"opposite direction");
            Check(Cut(method,false,3f,4.25f,new Vector3(5,1.25f,0)),"short camera cut");
        }
        Check(!Cut(4,false,.7f,1.75f,up),"lower clamp");
        Check(!Cut(4,false,8f,10f,Vector3.up*2),"upper clamp");
        Check(!Cut(4,false,3f,5.4f,new Vector3(3.75f,2.4f,0)),"fast climb");
        Check(Cut(4,false,3f,5.51f,Vector3.up*2.51f),"abrupt split");
        Check(Cut(4,false,3f,5.4f,new Vector3(3.82f,2.4f,0)),"excess travel");
        Check(Cut(4,false,9f,10.25f,up),"custom range");
        Check(Cut(4,false,.1f,1.35f,up),"custom near");
        Check(Cut(4,false,.7f,1.75f,Vector3.up*.06f),"negligible movement");

        bool Pair(Vector3 previous,Vector3 move,float roll=1,float zoom=0,float clock=dt)
        {
            Update(4,false,3,3,previous,1,0,dt);
            return Update(4,false,3,4.25f,move,roll,zoom,clock);
        }
        Check(Pair(up,up,Mathf.Cos(15f*Mathf.Deg2Rad)),"30 degree turn");
        Check(Pair(up,up,zoom:1),"simultaneous zoom");
        Check(Pair(Vector3.zero,up),"instant teleport");
        Check(Pair(-up,up),"travel reversal");
        Check(Pair(up,up,clock:0),"paused clock");
        Check(Pair(up,up,clock:dt*1.5f),"sudden deceleration");
        Check(!Pair(up/1.5f,up,clock:dt*1.5f),"constant speed");
        Check(Pair(up/3,up,clock:dt*3),"long frame");
        Check(Update(4,false,3,4.25f,up,1,0,dt),"after long frame");

        var flat=Vector3.forward*3.2f;
        Update(4,false,.4f,.7f,flat,1,0,dt);
        Check(!Update(4,false,.7f,1.75f,flat,1,0,dt),"downhill start");
        Check(!Update(4,false,1.75f,3,flat,1,0,dt),"sustained downhill");
        Check(!Update(4,false,3,1.75f,flat,1,0,dt),"uphill transition");
        Check(!Update(4,false,1.75f,.7f,flat,1,0,dt),"sustained uphill");
        Update(4,false,3,3.3f,flat,1,0,dt);
        Check(!Update(4,false,3.3f,4.76f,flat,1,0,dt),"grade transition");
        Check(!Update(4,false,4.76f,6.1f,flat,1,0,dt),"regular grade");
        Check(Update(4,false,6.1f,7.8f,flat,1,0,dt),"steep slope");
        Check(Update(4,false,7.8f,6.6f,flat,1,0,dt,false),"unpaired clip change");
        Check(Update(4,false,6.6f,5.4f,flat,1,0,dt),"previous unpaired frame");
        Check(!Update(4,false,5.4f,4.2f,flat,1,0,dt),"stack restored");
        Update(4,false,2,2.4f,flat,1,0,0);
        Check(Update(4,false,2.4f,3.5f,flat,1,0,dt),"previous pause");

        var rise=Vector3.up*2.4f;
        Check(!Cut(4,false,8.5f,10f,rise),"clipped ascent");
        Check(!Cut(4,false,10f,8.5f,-rise),"clipped descent");
        Check(!Cut(4,false,.4f,1.6f,rise),"leaving lower band");
        Check(!Cut(4,false,1.6f,.4f,-rise),"entering lower band");
        Check(Cut(4,false,8.5f,10f,-rise),"wrong sign at upper band");
        Check(Cut(4,false,.4f,1.6f,-rise),"wrong sign at lower band");
    }

    static void TestReconstructionRecovery()
    {
        var asm=typeof(SPGReconstruction).Assembly;
        const BindingFlags sf=BindingFlags.Static|BindingFlags.NonPublic;
        var fov=(Func<Matrix4x4,float,float>)Delegate.CreateDelegate(typeof(Func<Matrix4x4,float,float>),
            asm.GetType("ReconstructionPass",true).GetMethod("VerticalFov",sf));
        var lens=Matrix4x4.Perspective(53,1.6f,.1f,54000);
        lens.m02=.085f;
        Check(Mathf.Abs(fov(lens,92)*Mathf.Rad2Deg-53)<.001f,"Projection lens must override camera FOV");
        lens.m11=float.NaN;
        Check(Mathf.Abs(fov(lens,60)*Mathf.Rad2Deg-60)<.001f,"FOV fallback");
        var world=new GameObject("World").AddComponent<Camera>();
        var left=new GameObject("Eye A").AddComponent<Camera>();
        var right=new GameObject("Eye B").AddComponent<Camera>();
        try
        {
            var sync=(Action<Camera,Camera,Camera>)Delegate.CreateDelegate(typeof(Action<Camera,Camera,Camera>),
                asm.GetType("StereoWorld",true).GetMethod("SyncCulling",sf));
            var distances=new float[32];
            foreach(bool spherical in new[]{true,false})
            {
                distances[9]=spherical?730:80;
                world.layerCullDistances=distances;
                world.layerCullSpherical=spherical;
                sync(world,left,right);
                foreach(var eye in new[]{left,right})
                    Check(eye.layerCullDistances[9]==distances[9] && eye.layerCullSpherical==spherical,"Eye cull distance");
            }
            var re=world.gameObject.AddComponent<SPGReconstruction>();
            Call(re,"Choose",30);
            var retry=(float[])re.GetType().GetField("retry",Flags).GetValue(re);
            retry[1]=-1;
            Call(re,"Choose",30);
            Check(!(bool)Call(re,"Available",1) && (bool)Call(re,"Available",0) &&
                (bool)Call(re,"Available",3) && (bool)Call(re,"Available",4),"Provider isolation");
            Call(re,"Choose",0);
            Check((bool)Call(re,"Available",1),"Mode change retries providers");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(world.gameObject);
            UnityEngine.Object.DestroyImmediate(left.gameObject);
            UnityEngine.Object.DestroyImmediate(right.gameObject);
        }
    }

    static void TestReconstruction()
    {
        const string path="Assets/ViewDistance/Graphics/Reconstruction/";
        var caps=(Func<uint,ulong,int,int>)Delegate.CreateDelegate(typeof(Func<uint,ulong,int,int>),
            typeof(SPGReconstruction).Assembly.GetType("TemporalBridge").GetMethod("DecodeRoutes",BindingFlags.Static|BindingFlags.NonPublic));
        Check(caps(0,0xA13FD98C4FF5F69DUL,-1)==1 && caps(0,0,0)==1 &&
            caps(0,0,-1)==7 && caps(0,0,1)==15,"legacy routes");
        Check(caps(0x10001,0,0)==1 && caps(0x1000f,0,1)==15 && caps(0x1000f,0,0)==7 &&
            caps(0x10009,0,1)==1 && caps(0x10000,0,1)==0 && caps(0x2000f,0,1)==0,"bridge capability version and eye isolation");
        var collect=(Func<bool,bool,uint,uint,bool,long>)Delegate.CreateDelegate(typeof(Func<bool,bool,uint,uint,bool,long>),
            typeof(SPGReconstruction).Assembly.GetType("TemporalBridge").GetMethod("CollectionKey",BindingFlags.Static|BindingFlags.NonPublic));
        Check(collect(false,true,1,0,false)==-1 && collect(false,false,1,0,true)==-1 &&
            collect(false,false,1,0,false)==0,"Legacy collection always follows the queued release");
        Check(collect(true,true,2,2,false)==long.MinValue+2 && collect(true,false,2,1,false)==long.MinValue+2 &&
            collect(true,false,2,2,false)==0,"Idle collection requires an acknowledgement for the latest release");
        Check(collect(true,true,uint.MaxValue,0,false)==long.MinValue+uint.MaxValue &&
            collect(true,true,0,uint.MaxValue,false)==long.MinValue,"Idle collection cannot alias a draw, release or legacy poll");
        var size=(Func<int,int,int>)Delegate.CreateDelegate(typeof(Func<int,int,int>),
            typeof(SPGReconstruction).Assembly.GetType("StereoWorld").GetMethod("WorldSize",BindingFlags.Static|BindingFlags.NonPublic));
        Check(size(2496,0)==2496 && size(2688,0)==2688 && size(2496,2)==1872 &&
              size(2688,2)==2016 && size(2496,3)==1664 && size(2688,3)==1792 &&
              size(2496,1)==2122 && size(2688,1)==2284,"Stereo output sizes");
        foreach(string name in new[]{"Spatial","Inputs"})
        {
            var shader=AssetDatabase.LoadAssetAtPath<Shader>(path+name+".shader");
            Check(shader && !ShaderUtil.ShaderHasError(shader) && shader.passCount==(name=="Inputs"?11:2),name);
            if(name=="Inputs")
            {
                var material=new Material(shader);
                try {Check(material.FindPass("XR_PRESENT")==9 && material.FindPass("XR_INPUTS")==10,"Stereo pass order");}
                finally {UnityEngine.Object.DestroyImmediate(material);}
            }
        }
        var pick=(Func<int,bool,bool,int>)Delegate.CreateDelegate(typeof(Func<int,bool,bool,int>),
            typeof(SPGReconstruction).GetMethod("Select",BindingFlags.Static|BindingFlags.NonPublic));
        Check(pick(0,true,true)==0 && pick(1,true,true)==1 && pick(1,false,true)==2 &&
            pick(1,false,false)==0 && pick(2,true,false)==0 && pick(2,true,true)==2,"provider priority");
        Check(SPGraphics.FrameInputsV1(null,null,null)==0,"missing frame");
        var resolve=(Func<int,bool,bool,bool,bool,int>)Delegate.CreateDelegate(typeof(Func<int,bool,bool,bool,bool,int>),
            typeof(SPGReconstruction).GetMethod("Resolve",BindingFlags.Static|BindingFlags.NonPublic));
        Check(resolve(3,true,true,true,true)==3 && resolve(3,true,true,false,true)==1 &&
            resolve(3,false,true,false,false)==2 && resolve(4,true,true,false,true)==4 &&
            resolve(4,true,true,true,false)==2 && resolve(4,true,false,true,false)==0,"temporal fallback");
        foreach(string rayFile in new[]{"TerrainGI.raytrace","WaterGI.raytrace","WaterReflections.raytrace","WorldShadow.raytrace","Reconstruction/Materials.raytrace","PathPhoto.raytrace","Glass.raytrace","NearGlass.raytrace","Unified.raytrace","NearUnified.raytrace"})
        {
            var file="Assets/ViewDistance/Graphics/"+rayFile;
            int slots=0;
            var outputs=file;
            if(rayFile.EndsWith("Glass.raytrace"))
            {
                Check(System.IO.File.ReadAllText(file).Contains("#include \"GlassTrace.hlsl\""),"shared glass outputs");
                outputs="Assets/ViewDistance/Graphics/GlassTrace.hlsl";
            }
            if(rayFile.EndsWith("Unified.raytrace"))
            {
                Check(System.IO.File.ReadAllText(file).Contains("#include \"UnifiedTrace.hlsl\""),"unified lighting");
                outputs="Assets/ViewDistance/Graphics/UnifiedTrace.hlsl";
                Check(System.IO.File.ReadAllText(outputs).Contains("#include \"SurfaceTrace.hlsl\""),"path outputs");
                foreach(var line in System.IO.File.ReadAllLines("Assets/ViewDistance/Graphics/SurfaceTrace.hlsl"))
                    if(line.TrimStart().StartsWith("RWTexture2D<"))slots+=line.Split(',').Length;
            }
            foreach(var line in System.IO.File.ReadAllLines(outputs))
                if(line.TrimStart().StartsWith("RWTexture2D<") || line.TrimStart().StartsWith("RWStructuredBuffer<"))
                    slots+=line.Split(',').Length;
            Check(slots>0 && slots<=8 && AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(file),
                rayFile+" ray tracing UAV budget");
        }
    }
    static void TestEnhancedAssets()
    {
        const string path="Assets/ViewDistance/Graphics/";
        Check(AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(
            path+"SurfaceReflections.raytrace")!=null,"opaque DXR shader");
        var composite=new Material(AssetDatabase.LoadAssetAtPath<Shader>(path+"SurfaceReflections.shader"));
        try
        {
            var names=new[]{"DEPTH","APPLY","REMOVE","FLOOR"};
            for(int i=0;i<names.Length;i++)
                Check(composite.FindPass("SPG_SURFACE_"+names[i])==i,"opaque reflection pass "+names[i]);
        }
        finally {UnityEngine.Object.DestroyImmediate(composite);}
        var lighting=AssetDatabase.LoadAssetAtPath<Shader>(path+"Lighting.shader");
        Check(lighting && !ShaderUtil.ShaderHasError(lighting),"lighting shader");
        var method=typeof(SPGraphics).Assembly.GetType("DxrTerrain").GetMethod("NextPhase",BindingFlags.NonPublic|BindingFlags.Static);
        var next=(Func<int,bool,int>)Delegate.CreateDelegate(typeof(Func<int,bool,int>),method);
        int phase=0;
        for(int i=0;i<65664;i++)
        {
            phase=next(phase,true);
            if(phase!=1+i%64)throw new Exception("Live GI sampling stopped at frame "+i);
        }
        Check(next(phase,false)==0,"reset GI sequence on cut");
        for(int i=0;i<64;i++)
        {
            Check(next(phase,false)==0,"near GI stays fixed during repeated history rejection");
            phase=next(phase,true);
        }
        var filter=new Material(lighting);
        try { Check(filter.FindPass("SPG_FILTER")>=0 && filter.FindPass("SPG_TEMPORAL")>=0,"live GI filter passes"); }
        finally { UnityEngine.Object.DestroyImmediate(filter); }
        Check(lighting && lighting.FindPropertyIndex("_MainTex")>=0, "heightfield GI has a blit input");
        var airfield=AssetDatabase.LoadAssetAtPath<Shader>(path+"Airfield/Airfield.shader");
        Check(airfield && airfield.FindPropertyIndex("_Paving")>=0 && airfield.FindPropertyIndex("_Night")>=0, "paving and light controls");
        Check(AssetDatabase.LoadAssetAtPath<Shader>(path+"Airfield/Beacon.shader")!=null, "beacon shader");
        var paint=AssetDatabase.LoadAssetAtPath<Shader>(path+"Airfield/Paint.shader");
        Check(paint && paint.FindPropertyIndex("_MainTex")>=0 && paint.FindPropertyIndex("_MetallicGlossMap")>=0,
            "player paint palette and metallic atlas");
        Check(AssetDatabase.LoadAssetAtPath<Shader>(path+"Airfield/Contact.shader")!=null, "grounded wheel shader");
        var cabin=AssetDatabase.LoadAssetAtPath<Shader>(path+"Airfield/Cockpit.shader");
        foreach(string n in new[]{"Airfield/Structure","Airfield/Paint","Airfield/Beacon","Airfield/Airfield",
                                    "Airfield/Contact","TerrainHit","Atmosphere","SurfaceReflections","GlassPane"})
        {
            var surface=AssetDatabase.LoadAssetAtPath<Shader>(path+n+".shader");
            Check(surface && !ShaderUtil.ShaderHasError(surface),"surface shader "+n);
        }
        Check(cabin && !ShaderUtil.ShaderHasError(cabin) && cabin.FindPropertyIndex("_Environment")>=0,"canopy and display shader");
        var passes=new[]{"DIAL","DYNAMIC_LABEL","SPREAD","COMPOSITE","INSIDE_GLASS"};
        var film=new Material(cabin);
        try
        {
            for(int i=0;i<passes.Length;i++)Check(film.FindPass(passes[i])==i,"cockpit pass "+passes[i]);
        }
        finally{UnityEngine.Object.DestroyImmediate(film);}
        Check(AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(
            path+"Airfield/Flood.raytrace")!=null, "local DXR lighting");
    }

    static void TestContentPacks()
    {
        const string path="Assets/ViewDistance/Graphics/VanillaEnhanced/";
        const string sky="{\"version\":1,\"name\":\"Sky Test\",\"sky\":{\"aerial\":0.45,\"shafts\":0.33,\"night\":0.5}}";
        var packs=new SPGContentPacks();
        var limit=typeof(SPGraphics).Assembly.GetType("SPGContentPack",true)
            .GetMethod("CanAttach",BindingFlags.NonPublic|BindingFlags.Static);
        var attach=(Func<int,int,bool,bool>)Delegate.CreateDelegate(typeof(Func<int,int,bool,bool>),limit);
        Check(attach(8190,30,true) && !attach(8191,30,true) && !attach(8190,31,true) &&
            attach(8191,32,false) && !attach(8192,0,false),"Count every site attachment and preserve light pairs");
        Check(!packs.HasDefault && !packs.HasOverride && Call(packs,"Select",true)==null,"Core must work without assets");
        Check(SPGContentPacks.Validate(sky,null,null,out var error),"Standalone sky profile: "+error);
        Check(SPGContentPacks.Validate("\uFEFF"+sky.Replace("0.45","4.5e-1"),null,null,out error),"UTF-8 BOM and exponents");
        foreach(var bad in new[]{"","{}","[]",sky.Replace(":1,",":2,"),sky.Replace("0.45","-1"),sky.Replace("Sky Test","<test>"),
            "{\"version\":1,\"name\":\"Empty\"}",sky+"{}",sky.Replace("0.45","00.45"),sky.Replace("0.45","1e100"),
            sky.Replace("0.45","0.45,\"aerial\":1"),sky.Replace("0.45","0.45,\"extra\":1"),sky.Replace("Sky Test","\\ud800"),
            sky.Replace("Sky Test","Bad\\nName"),sky.Substring(0,sky.Length-1)})
            Check(!SPGContentPacks.Validate(bad,null,null,out error),"Reject invalid content");
        foreach(var section in new[]{"useTerrain","useAircraft","useEffects","useAirport","useSites","water"})
            Check(!SPGContentPacks.Validate(sky.Replace("\"name\"","\""+section+"\":true,\"name\""),null,null,out error),
                "Reject incomplete "+section);
        var owner=new GameObject("External content");
        var other=new GameObject("Another provider");
        try
        {
            Check((bool)Call(packs,"Register",owner,sky,null,null) && packs.HasOverride,"Register replacement");
            var selected=Call(packs,"Select",false);
            Check(selected!=null && !(bool)Call(packs,"Register",other,sky,null,null) &&
                !(bool)Call(packs,"Unregister",other) && selected==Call(packs,"Select",true),"Retain the current owner");
            Check((bool)Call(packs,"Unregister",owner) && Call(packs,"Select",false)==null,"Unregister");
            Check((bool)Call(packs,"Register",owner,sky,null,null),"Register again");
            UnityEngine.Object.DestroyImmediate(owner);
            Check(!packs.HasOverride && Call(packs,"Select",true)==null,"Retire destroyed owner");
        }
        finally
        {
            if(owner)UnityEngine.Object.DestroyImmediate(owner);
            UnityEngine.Object.DestroyImmediate(other);
        }
        if(!Directory.Exists(path))return;
        foreach(var file in Directory.GetFiles(path,"*",SearchOption.AllDirectories))
        {
            string ext=Path.GetExtension(file);
            Check(ext==".json" || ext==".png" || ext==".meta","Asset-only directory: "+file);
        }
        var manifest=AssetDatabase.LoadAssetAtPath<TextAsset>(path+"Pack.json");
        var paving=AssetDatabase.LoadAssetAtPath<Texture2D>(path+"Apron.png");
        var basalt=AssetDatabase.LoadAssetAtPath<Texture2D>(path+"Basalt.png");
        Check(manifest && SPGContentPacks.Validate(manifest.text,paving,basalt,out error),"Embedded assets: "+error);
        Check(!SPGContentPacks.Validate(manifest.text,null,null,out error),"Missing embedded textures");
        Call(packs,"Load",manifest,paving,basalt);
        Check(packs.HasDefault && Call(packs,"Select",false)==null && Call(packs,"Select",true)!=null,"Select embedded assets");
        int bays=0;
        foreach(var site in (Array)Read(Call(packs,"Select",true),"sites"))
        {
            object bay=Read(site,"bay");
            if(bay==null)continue;
            ++bays;
            var outer=(Vector3)Read(bay,"white");
            var centre=(Vector3)Read(bay,"amber");
            float bounce=(float)Read(bay,"floorBounce");
            Check((string)Read(site,"hull")=="CarrierBase" && outer==centre &&
                outer.x==outer.y && outer.y==outer.z && outer.x>0f,"Neutral carrier bay rows");
            Check(bounce>0f && bounce<=0.15f,"Bounded carrier floor bounce");
            var rows=(Array)Read(Read(site,"fixtures"),"bulbs");
            foreach(string part in new[]{"FrontElevator","MidElevator","RearElevator"})
            {
                var points=new HashSet<Vector3>();
                int blue=0,amber=0;
                foreach(var row in rows)
                {
                    if((string)Read(row,"anchor")!=part)continue;
                    var tint=(Vector3)Read(row,"color");
                    var step=(Vector3)Read(row,"step");
                    var first=(Vector3)Read(row,"position");
                    for(int i=0;i<Math.Max(1,(int)Read(row,"count"));i++)
                    {
                        var p=first+step*i;
                        Check(points.Add(p) && p.x>.3f && p.x<17.8f && p.z>-12f && p.z<12.5f,
                            "Unique local platform footprint "+part);
                        CheckNear(p.y-(part=="RearElevator"?1.667f:0f),.05f,.015f,"Height over platform "+part);
                        if(tint.z>tint.x && Mathf.Abs(p.z)>11 && p.x<16)blue++;
                        if(tint.x>tint.z && p.x>16)amber++;
                    }
                }
                Check(points.Count==19 && blue==10 && amber==9,"Open entry and transverse end row on "+part);
            }
        }
        Check(bays==1,"Exactly one carrier bay profile");
        string original=manifest.text;
        var field=new System.Text.RegularExpressions.Regex("\"floorBounce\"\\s*:\\s*[0-9.]+,");
        Check(field.IsMatch(original) && SPGContentPacks.Validate(field.Replace(original,""),paving,basalt,out error) &&
            !SPGContentPacks.Validate(field.Replace(original,"\"floorBounce\":0.4,"),paving,basalt,out error),
            "Older packs can omit floor bounce. Reject overbright values");
        foreach(string name in new[]{"Apron","Basalt"})
        {
            var tex=AssetDatabase.LoadAssetAtPath<Texture2D>(path+name+".png");
            Check(tex && tex.width>=1024 && tex.height>=1024 && tex.mipmapCount>1 &&
                tex.wrapMode==TextureWrapMode.Repeat && tex.anisoLevel>=4, "surface import "+name);
        }
    }

    static void TestTrialRange()
    {
        var go=new GameObject("SPG trial range");
        try
        {
            var vd=go.AddComponent<ViewDistance>();
            var camera=go.AddComponent<Camera>();
            camera.farClipPlane=40000;
            Set(vd,"percent",500f);
            var apply=typeof(ViewDistance).GetMethod("ApplyCamera",Flags,null,new[]{typeof(Camera),typeof(bool)},null);
            Check(!(bool)Call(vd,"TrialRangeApplied",camera),"Reject a camera without an applied range");
            apply.Invoke(vd,new object[]{camera,true});
            Check((bool)Call(vd,"TrialRangeApplied",camera),"Accept a rendered 500% camera");
            camera.farClipPlane=40000;
            Check(!(bool)Call(vd,"TrialRangeApplied",camera),"Reject overwritten far clip");
            apply.Invoke(vd,new object[]{camera,true});
            Set(vd,"percent",100f);
            Check(!(bool)Call(vd,"TrialRangeApplied",camera),"Reject a changed range");
            Set(vd,"percent",500f);
            Set(vd,"modEnabled",false);
            Check(!(bool)Call(vd,"TrialRangeApplied",camera),"Reject disabled distance");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    static void TestSettingsRecovery()
    {
        const BindingFlags sf=BindingFlags.Static|BindingFlags.NonPublic;
        var asm=typeof(SPGraphics).Assembly;
        var load=typeof(SPGraphics).GetNestedType("Options",BindingFlags.NonPublic).GetMethod("Load",sf);
        var write=(Action<string,string,bool>)Delegate.CreateDelegate(typeof(Action<string,string,bool>),
            asm.GetType("SPGSettingsFile",true).GetMethod("Write",sf));
        string dir=Path.Combine(Application.temporaryCachePath,Guid.NewGuid().ToString("N"));
        var go=new GameObject("SPG settings backup");
        go.SetActive(false);
        Directory.CreateDirectory(dir);
        try
        {
            string file=Path.Combine(dir,"graphics.json");
            const string damage="{\"enabled\":false,";
            // Keep the schema compatible with the standalone player's mod
            // serializer. A round-trip of two equally incomplete JSON strings
            // does not prove that the actual controls survived.
            write(file,"{\"photoLut\":true,\"photoPalette\":9,\"photoMix\":101,\"photoNoise\":-3,"+
                "\"flightFlare\":true,\"flightGlow\":42,\"flightGhosts\":67,\"vrPreset\":0}",false);
            var values=new object[]{file,null,false};
            object first=load.Invoke(null,values);
            var still=first.GetType().GetProperty("photoFilm",Flags);
            var live=first.GetType().GetProperty("flightFilm",Flags);
            var a=still.GetValue(first,null);
            var b=live.GetValue(first,null);
            Check(!(bool)values[2] && (bool)Read(a,"lut") && (int)Read(a,"palette")==2 &&
                (float)Read(a,"mix")==100 && (float)Read(a,"noise")==0 && (float)Read(a,"glow")==28 &&
                !(bool)Read(a,"flare") && (bool)Read(b,"flare") && !(bool)Read(b,"lut") &&
                (float)Read(b,"ghosts")==67 && (float)Read(b,"glow")==42,"Film defaults and bounds");
            Set(a,"noise",17f);Set(b,"noise",38f);
            still.SetValue(first,a,null);live.SetValue(first,b,null);
            var text=JsonUtility.ToJson(first,true);
            Check(text.Contains("\"photoNoise\"") && text.Contains("\"flightNoise\""),"Flat film fields");
            write(file,text,false);
            object second=load.Invoke(null,values);
            Check(!(bool)values[2] && JsonUtility.ToJson(still.GetValue(second,null))==JsonUtility.ToJson(a) &&
                JsonUtility.ToJson(live.GetValue(second,null))==JsonUtility.ToJson(b) && (int)Read(second,"vrPreset")==0,
                "Film settings round trip");
            write(file,damage,false);
            foreach(var legacy in new[]{null,Path.Combine(dir,"legacy.json")})
            {
                var args=new object[]{file,legacy,false};
                object options=load.Invoke(null,args);
                Check((bool)args[2] && (bool)Read(options,"enabled")== (legacy==null) &&
                    (int)Read(options,"quality")==2 && File.ReadAllText(file)==damage,"Corrupt settings defaults");
            }
            write(file,"{}",true);
            write(file,"{\"quality\":1}",false);
            var backups=Directory.GetFiles(dir,"graphics.json.*.bak");
            Check(backups.Length==1 && File.ReadAllText(backups[0])==damage &&
                File.ReadAllText(file)=="{\"quality\":1}" && Directory.GetFiles(dir,"*.tmp").Length==0,
                "Atomic save must preserve damaged input once");
            var vd=go.AddComponent<ViewDistance>();
            string cfg=Path.Combine(dir,"viewdistance.cfg");
            const string old="# ViewDistance 1.13\npercent = 350\nenabled = typo\n";
            write(cfg,old,false);
            Set(vd,"cfgPath",cfg);
            Call(vd,"LoadConfig");
            Check((float)Read(vd,"percent")==350f && (bool)Read(vd,"modEnabled") && File.ReadAllText(cfg)==old,
                "Invalid boolean is isolated, backup is deferred");
            Call(vd,"SaveConfig");
            backups=Directory.GetFiles(dir,"viewdistance.cfg.*.bak");
            Check(backups.Length==1 && File.ReadAllText(backups[0])==old,"Preserve legacy cfg on first save");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
            foreach(var file in Directory.GetFiles(dir))File.Delete(file);
            Directory.Delete(dir);
        }
    }

    static void TestExternalSettingsRace()
    {
        string dir=Path.Combine(Application.temporaryCachePath,Guid.NewGuid().ToString("N"));
        string file=Path.Combine(dir,"spgraphics.cfg");
        var go=new GameObject("SPG concurrent settings edit");
        go.SetActive(false);
        Directory.CreateDirectory(dir);
        try
        {
            var vd=go.AddComponent<ViewDistance>();
            Set(vd,"cfgPath",file);
            Call(vd,"SaveConfig");
            string baseline=File.ReadAllText(file);
            var stamp=File.GetLastWriteTimeUtc(file);
            Call(vd,"LoadConfig");
            Call(vd,"SaveSoon");
            string external=baseline+"\npercent = 350\n# external edit\n";
            File.WriteAllText(file,external);
            File.SetLastWriteTimeUtc(file,stamp);
            Call(vd,"SaveConfig");
            Check(File.ReadAllText(file)==external && (float)Read(vd,"percent")==350f,
                "Pending UI save discarded an external edit with the same timestamp");
            Set(vd,"percent",425f);
            Call(vd,"SaveConfig");
            Call(vd,"LoadConfig");
            Check((float)Read(vd,"percent")==425f,"Menu saves must resume after conflict");
            Set(vd,"cfgBaseline",null);
            File.WriteAllText(file,external);
            using (File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                Call(vd,"LoadConfig");
                Call(vd,"SaveConfig");
            }
            Call(vd,"SaveConfig");
            Check(File.ReadAllText(file)==external && (float)Read(vd,"percent")==350f,
                "A locked initial read must never overwrite an existing file");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
            foreach(var path in Directory.GetFiles(dir))File.Delete(path);
            Directory.Delete(dir);
        }
    }

    static void TestSiteSpotShadows()
    {
        var sites=Activator.CreateInstance(typeof(SPGraphics).Assembly.GetType("StockSites",true),true);
        var pool=Read(sites,"shadows");
        var root=new GameObject("SPG land spot selection");
        var lamps=new Light[8];
        var quality=QualitySettings.shadows;
        var distance=QualitySettings.shadowDistance;
        var resolution=QualitySettings.shadowResolution;
        var camera=new Vector3(18,10,0);
        var view=new GameObject("Site observer").AddComponent<Camera>();
        view.enabled=false;
        view.transform.SetParent(root.transform,false);
        Transform focus=root.transform;
        Action<ShadowQuality,float> step=(mode,dt)=>{
            view.transform.position=camera;
            Call(pool,"Begin",mode,view,focus);
            foreach(var lamp in lamps)if(lamp)Call(pool,"Consider",lamp);
            Call(pool,"Commit",dt);
            int count=0;
            foreach(var lamp in lamps)if(lamp && lamp.shadows!=LightShadows.None)count++;
            Check(count<=3,"Site spot budget exceeded during a handoff");
        };
        try
        {
            for(int i=0;i<lamps.Length;i++)
            {
                var go=new GameObject("Site lamp "+i);
                go.transform.SetParent(root.transform,false);
                go.transform.localPosition=Vector3.up*10;
                go.transform.localRotation=Quaternion.Euler(90,0,0);
                var lamp=lamps[i]=go.AddComponent<Light>();
                lamp.type=LightType.Spot;lamp.spotAngle=54;lamp.range=20;
                lamp.color=Color.white;lamp.intensity=i<4 ? 4-i : 10;
            }
            lamps[4].transform.position=Vector3.up*22;
            lamps[5].transform.rotation=Quaternion.Euler(-90,0,0);
            lamps[6].cullingMask=0;
            lamps[7].enabled=false;
            step(ShadowQuality.All,0.2f);
            for(int i=0;i<lamps.Length;i++)
                Check(lamps[i].shadows==(i<3?LightShadows.Soft:LightShadows.None),"Site spot selection "+i);
            CheckNear(lamps[2].shadowStrength,0.87f,0.001f,"Full site spot");
            lamps[3].intensity=2.2f;
            step(ShadowQuality.All,0.2f);
            Check(lamps[3].shadows==LightShadows.None,"Small score change displaced an active map");
            lamps[3].intensity=3;
            step(ShadowQuality.All,0.04f);
            Check(lamps[3].shadows==LightShadows.None && lamps[2].shadowStrength>0 &&
                lamps[2].shadowStrength<0.87f,"Outgoing spot must fade first");
            step(ShadowQuality.All,0.08f);
            Check(lamps[2].shadows==LightShadows.None && lamps[3].shadows==LightShadows.Soft &&
                lamps[3].shadowStrength>0 && lamps[3].shadowStrength<0.87f,"Incoming spot should fade in");
            step(ShadowQuality.HardOnly,0.2f);
            Check(lamps[3].shadows==LightShadows.Hard,"Hard shadow quality");
            lamps[0].enabled=false;
            lamps[1].cullingMask=0;
            step(ShadowQuality.HardOnly,0.001f);
            Check(lamps[0].shadows==LightShadows.None && lamps[1].shadows==LightShadows.None,
                "Inactive or masked spot retained a map");
            step(ShadowQuality.Disable,0);
            foreach(var l in lamps)Check(l.shadows==LightShadows.None,"Disabled site spot retained a map");
            camera=Vector3.right*210;
            step(ShadowQuality.All,0.2f);
            Check(lamps[2].shadowStrength>0 && lamps[2].shadowStrength<0.87f,"Camera distance taper");
            camera=Vector3.right*260;
            step(ShadowQuality.All,0.2f);
            Check(lamps[2].shadows==LightShadows.None,"Distant camera");
            focus=null;camera=Vector3.zero;
            step(ShadowQuality.All,0.2f);
            Check(lamps[2].shadows==LightShadows.Soft,"Camera fallback with no aircraft");
            foreach(var lamp in lamps)lamp.enabled=false;
            var tripod=lamps[0];
            tripod.enabled=true;
            camera=new Vector3(13,2,-12);
            view.transform.rotation=Quaternion.LookRotation(-camera);
            step(ShadowQuality.All,0.2f);
            Check(tripod.shadows==LightShadows.Soft,"Visible off-axis beam without centre hit");
            view.transform.rotation=Quaternion.LookRotation(camera);
            step(ShadowQuality.All,0.2f);
            Check(tripod.shadows==LightShadows.None,"Off-screen beam retained a map");
            tripod.range=40;tripod.intensity=2.8f;
            tripod.transform.position=new Vector3(25.67053f,3.36881f,-494.7882f);
            tripod.transform.LookAt(new Vector3(12,0,-486));
            var craft=new GameObject("Site receiver");
            focus=craft.transform;
            focus.SetParent(root.transform,false);
            focus.localPosition=new Vector3(0,2.5f,-478.3f);
            camera=focus.position+new Vector3(-19,2,10);
            step(ShadowQuality.All,0.2f);
            Check(tripod.shadows==LightShadows.Soft && tripod.shadowStrength>0.8f,"Bandit tripod sight line");
            Call(sites,"Release");
            Check(tripod.shadows==LightShadows.None && tripod.shadowStrength==0,"Site cleanup");
            Check(quality==QualitySettings.shadows && resolution==QualitySettings.shadowResolution &&
                distance==QualitySettings.shadowDistance,"Changed global shadow quality");
        }
        finally
        {
            Call(sites,"Release");
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    static void TestStripContact()
    {
        var type=typeof(SPGraphics).Assembly.GetType("StockSites",true);
        var vertices=new List<Vector3>();
        for(int row=0;row<=120;row++)
        for(int x=-3;x<=3;x++)
            vertices.Add(new Vector3(x*(row==61?2:1),.045f,(row-60)*10));
        int i=60*7+3;
        vertices[i]=new Vector3(0,.05f,0);
        vertices[i+1]=new Vector3(1,.15f,0);
        vertices[i+7]=new Vector3(0,.25f,10);
        vertices[i+8]=new Vector3(2,.55f,10);
        var sample=(Func<List<Vector3>,Vector3,float>)Delegate.CreateDelegate(
            typeof(Func<List<Vector3>,Vector3,float>),type.GetMethod("StripHeight",BindingFlags.Static|BindingFlags.NonPublic));
        float Height(float x,float z,float y=0){return sample(vertices,new Vector3(x,y,z));}
        CheckNear(Height(.5f,5),.225f,1e-5f,"Widening strip, upper triangle");
        CheckNear(Height(1.25f,5),.325f,1e-5f,"Widening strip, lower triangle");
        CheckNear(Height(1,5),.30f,1e-5f,"Shared diagonal");
        CheckNear(Height(1,0),.15f,1e-5f,"Shared vertex");
        CheckNear(Height(.5f,5,.4f),.4f,1e-5f,"Never lower a contact");
        CheckNear(Height(-1,-502),.045f,1e-5f,"Flat runway");
        CheckNear(Height(-2.9f,-502),0,1e-5f,"Frayed side");
        CheckNear(Height(0,590),0,1e-5f,"Frayed end");
        CheckNear(Height(4,50),0,1e-5f,"Outside width");
        CheckNear(Height(0,-610),0,1e-5f,"Outside length");

        var terrain=new TerrainData {heightmapResolution=33,size=new Vector3(100,20,100)};
        var land=new GameObject("SPG test surface");
        var strip=new GameObject("SPG test strip");
        try
        {
            var ground=land.AddComponent<TerrainCollider>();
            ground.terrainData=terrain;
            var renderer=strip.AddComponent<MeshRenderer>();
            strip.transform.SetPositionAndRotation(new Vector3(50,0,50),Quaternion.Euler(0,211.6f,0));
            var sites=Activator.CreateInstance(type,true);
            var site=Activator.CreateInstance(type.GetNestedType("Site",BindingFlags.NonPublic),true);
            ((System.Collections.IList)Read(sites,"all")).Add(site);
            Set(site,"stripGround",ground);
            Set(site,"strip",renderer);
            Set(site,"stripVertices",vertices);
            var ray=new Ray(strip.transform.TransformPoint(new Vector3(.5f,2,5)),Vector3.down);
            Physics.SyncTransforms();
            Check(ground.Raycast(ray,out var hit,5),"Terrain contact fixture");
            Vector3 Point(){return (Vector3)Call(sites,"ContactPoint",hit);}
            var result=Point();
            CheckNear(result.y,.225f,1e-4f,"Actual terrain collider and rotated strip");
            Check(result.x==hit.point.x && result.z==hit.point.z,"Wheel contact must not slide");
            renderer.enabled=false;
            Check(Point()==hit.point,"Disabled strip");
            renderer.enabled=true;
            renderer.forceRenderingOff=true;
            Check(Point()==hit.point,"Hidden strip");
            renderer.forceRenderingOff=false;
            Set(site,"stripGround",null);
            Check(Point()==hit.point,"Different terrain");
            Set(site,"stripGround",ground);
            var deck=strip.AddComponent<BoxCollider>();
            deck.center=new Vector3(0,-.5f,0);
            deck.size=new Vector3(20,1,20);
            Physics.SyncTransforms();
            Check(deck.Raycast(ray,out hit,5) && Point()==hit.point,"Deck keeps the physics contact");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(strip);
            UnityEngine.Object.DestroyImmediate(land);
            UnityEngine.Object.DestroyImmediate(terrain);
        }
    }

    static void TestMountedGuidance()
    {
        const string fixedRow="{\"radius\":0.5}";
        const string movingRow="{\"anchor\":\"Platform\",\"radius\":0.5,\"count\":2,\"step\":{\"x\":3,\"y\":0,\"z\":0}}";
        const string finish="{\"x\":0,\"y\":0,\"z\":0,\"w\":0}";
        string Profile(string rows,string selector="hull")
        {
            string[] finishes=new string[11];
            for(int i=0;i<finishes.Length;i++)finishes[i]=finish;
            return "{\"version\":1,\"name\":\"Rows\",\"useSites\":true,\"vertexShader\":\"v\","+
                "\"materials\":[],\"attachments\":[],\"finishes\":["+string.Join(",",finishes)+"],"+
                "\"sites\":[{\""+selector+"\":\"Body\",\"fixtures\":{\"bulbs\":["+rows+"]}}]}";
        }
        var tex=Texture2D.whiteTexture;
        Check(SPGContentPacks.Validate(Profile(fixedRow),tex,null,out var error),"Legacy rows: "+error);
        string full=movingRow+",{\"radius\":1,\"count\":8190}";
        Check(SPGContentPacks.Validate(Profile(full),tex,null,out error) &&
            !SPGContentPacks.Validate(Profile(full+","+fixedRow),tex,null,out error),"Shared fixture budget");
        string many=movingRow;
        for(int i=0;i<32;i++)many+=","+movingRow.Replace("Platform","Part"+i);
        foreach(var bad in new[]{Profile(many),Profile(movingRow,"root"),Profile(movingRow.Replace("Platform","Body/Child")),
            Profile(movingRow.Replace("Platform","..")),Profile(movingRow.Replace("\"count\":2","\"threshold\":2"))})
            Check(!SPGContentPacks.Validate(bad,tex,null,out error),"Reject unsupported local guidance");

        var host=new GameObject("SPG mounted guidance test");
        host.SetActive(false);
        var root=new GameObject("Ship");
        var sites=Activator.CreateInstance(typeof(SPGraphics).Assembly.GetType("StockSites",true),true);
        try
        {
            new GameObject("Body").transform.SetParent(root.transform,false);
            var part=new GameObject("Platform").transform;
            part.SetParent(root.transform,false);
            part.localScale=new Vector3(1.5f,1.5f,1.509f);
            part.gameObject.AddComponent<MeshRenderer>();
            var sg=host.AddComponent<SPGraphics>();
            sg.beaconShader=AssetDatabase.LoadAssetAtPath<Shader>("Assets/ViewDistance/Graphics/Airfield/Beacon.shader");
            Check(sg.beaconShader && sg.beaconShader.isSupported,"Beacon shader unavailable");
            var packs=new SPGContentPacks();
            string rows=fixedRow+","+movingRow+","+movingRow.Replace("\"x\":3","\"x\":5")+
                ","+movingRow.Replace("Platform","Missing");
            Check((bool)Call(packs,"Register",host,Profile(rows),tex,null),"Register local rows");
            typeof(SPGraphics).GetProperty("Content",Flags).SetValue(sg,Call(packs,"Select",false),null);
            Set(sites,"owner",sg);
            Call(sites,"Visit",root.transform,Vector3.zero,true);
            Call(sites,"Visit",root.transform,Vector3.zero,true);
            var all=(System.Collections.IList)Read(sites,"all");
            Check(all.Count==1 && (int)Read(all[0],"bulbs")==5 &&
                ((System.Collections.IList)Read(all[0],"mounted")).Count==1,"Skip missing parts, group rows and track ownership");
            var lamp=part.Find("SPG local guidance");
            var deck=root.transform.Find("SPG fixtures/SPG guidance");
            Check(lamp && deck && part.childCount==1 && !lamp.GetComponent<Collider>() && !lamp.GetComponent<Light>() &&
                lamp.GetComponent<MeshRenderer>().sharedMaterial==deck.GetComponent<MeshRenderer>().sharedMaterial,
                "One local mesh uses deck dimming and has no physics or extra lights");
            var v=lamp.GetComponent<MeshFilter>().sharedMesh.vertices;
            Check(v.Length==16 && deck.GetComponent<MeshFilter>().sharedMesh.vertexCount==4,"Keep local and fixed rows separate");
            root.transform.SetPositionAndRotation(new Vector3(40,5,-100),Quaternion.Euler(0,35,0));
            var before=deck.position;
            part.localPosition=new Vector3(3,-10,5);
            Check((lamp.TransformPoint(v[4])-part.TransformPoint(Vector3.right*3)).sqrMagnitude<1e-6f &&
                deck.position==before,"Local bulb follows its scaled part while fixed guidance stays on deck");
        }
        finally
        {
            // Edit mode requires immediate disposal of the temporary scene and generated assets.
            UnityEngine.Object.DestroyImmediate(root);
            foreach(var site in (System.Collections.IList)Read(sites,"all"))
            {
                foreach(var mesh in (List<Mesh>)Read(site,"meshes"))if(mesh)UnityEngine.Object.DestroyImmediate(mesh);
                var lamps=(Material)Read(site,"lamps");
                if(lamps)UnityEngine.Object.DestroyImmediate(lamps);
            }
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    static void TestSiteFinishIdentity()
    {
        var root=new GameObject("SPG role and host handoff");
        root.SetActive(false);
        var sg=root.AddComponent<SPGraphics>();
        sg.structureShader=AssetDatabase.LoadAssetAtPath<Shader>("Assets/ViewDistance/Graphics/Airfield/Structure.shader");
        Check(sg.structureShader && sg.structureShader.isSupported,"Site shader unavailable");
        var source=new Material(sg.structureShader){name="Shared"};
        var created=new HashSet<Material>();
        try
        {
            var asm=typeof(SPGraphics).Assembly;
            var packType=asm.GetType("SPGContentPack",true);
            object pack=Activator.CreateInstance(packType,true);
            var ruleType=packType.GetNestedType("Rule",BindingFlags.NonPublic);
            var rules=Array.CreateInstance(ruleType,3);
            var renderers=new MeshRenderer[3];
            for(int i=0;i<3;i++)
            {
                var child=new GameObject("Mesh"+i);
                child.transform.SetParent(root.transform,false);
                var renderer=renderers[i]=child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial=source;
                var rule=Activator.CreateInstance(ruleType,true);
                Set(rule,"material","Shared");
                Set(rule,"renderer",child.name);
                Set(rule,"role",i==1?3:2);
                rules.SetValue(rule,i);
            }
            Set(pack,"materials",rules);
            Set(pack,"finishes",new Vector4[11]);
            typeof(SPGraphics).GetProperty("Content",Flags).SetValue(sg,pack,null);
            var binding=asm.GetType("StockSites",true);
            var manager=Activator.CreateInstance(binding,true);
            Set(manager,"owner",sg);
            var site=Activator.CreateInstance(binding.GetNestedType("Site",BindingFlags.NonPublic),true);
            Set(site,"host",root.transform);
            Call(manager,"Finish",site);
            foreach(var renderer in renderers)created.Add(renderer.sharedMaterial);
            Check(created.Count==2 && !created.Contains(source) &&
                renderers[0].sharedMaterial.GetFloat("_Role")==2 && renderers[1].sharedMaterial.GetFloat("_Role")==3 &&
                renderers[0].sharedMaterial==renderers[2].sharedMaterial,"Shared source must cache finishes by role");
            Call(sg,"StandDown");
            Check((bool)Read(sg,"conflict") && !sg.enabled,"Retired graphics host must reject new registrations");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
            foreach(var mat in created)if(mat && mat!=source)UnityEngine.Object.DestroyImmediate(mat);
            UnityEngine.Object.DestroyImmediate(source);
        }
    }

    static void TestTrialLighting()
    {
        var valid=(Func<bool,bool,bool,bool,bool,bool>)Delegate.CreateDelegate(
            typeof(Func<bool,bool,bool,bool,bool,bool>),typeof(SPGraphics).GetMethod("TrialLightingValid",
                BindingFlags.Static|BindingFlags.NonPublic));
        Check(valid(false,true,false,false,false) && valid(true,true,false,false,false) &&
              valid(true,true,true,true,true),"Stock raster, pure heightfield and live DXR");
        Check(!valid(true,true,true,false,false) && !valid(true,true,true,true,false) &&
              !valid(true,false,true,true,false) && !valid(true,true,true,false,true),
              "Failed or disabled live GI must invalidate the score");

        var photo=(Func<LightingProfile,bool>)Delegate.CreateDelegate(typeof(Func<LightingProfile,bool>),
            typeof(SPGraphics).GetMethod("WaterPhotoReady",BindingFlags.Static|BindingFlags.NonPublic));
        var tides=new LightingProfile {Quality=LightingProfile.QualityUltra,RayQuality=1};
        Check(photo(tides),"Linked photos use Tides lighting even if the stock DXR switch was off");
        tides.MaterialGI=false;
        Check(!photo(tides),"Linked photos need material GI");
        tides.MaterialGI=true; tides.LiveGI=false;
        Check(!photo(tides),"Linked photos need live GI");
        tides.LiveGI=true; tides.PreferDXR=false;
        Check(!photo(tides),"Linked photos need DXR");
        tides.PreferDXR=true; tides.RayQuality=0;
        Check(!photo(tides),"Reflection-only lighting cannot feed a photo");
        tides.RayQuality=1; tides.Quality=LightingProfile.QualityHigh;
        Check(!photo(tides),"Linked photos require Ultra");
    }

    static void TestDistanceOwnership()
    {
        var go=new GameObject("SPG ownership");
        go.SetActive(false);
        var density=RenderSettings.fogDensity;
        try
        {
            var vd=go.AddComponent<ViewDistance>();
            var track=Read(vd,"fogDensity");
            Set(vd,"modEnabled",false);
            Set(track,"has",true);
            Set(track,"baseV",.024f);
            RenderSettings.fogDensity=.006f;
            Set(track,"setV",RenderSettings.fogDensity);
            Call(vd,"ApplyNow");
            CheckNear(RenderSettings.fogDensity,.024f,1e-5f,"Owned fog restored");
            Check(!(bool)Read(track,"has"),"Disabled mod must give up fog ownership");
            RenderSettings.fogDensity=.042f;
            Call(vd,"ApplyNow");
            CheckNear(RenderSettings.fogDensity,.042f,1e-5f,"Disabled mod leaves external fog alone");
            var sg=go.AddComponent<SPGraphics>();
            var settings=Read(sg,"options");
            var layout=typeof(SPGraphics).GetProperty("LayoutKey",Flags);
            foreach(var toggle in new[]{"desktopSliced","denoise","runwayLights","runwayShadows","naval","aircraftPbr","live","vanillaEnhanced","surfaceReflections"})
            {
                int before=(int)layout.GetValue(sg,null);
                Set(settings,toggle,!(bool)Read(settings,toggle));
                Check((int)layout.GetValue(sg,null)!=before,"Layout must reflect "+toggle);
            }
            var path=(Func<string,int,int,string>)Delegate.CreateDelegate(typeof(Func<string,int,int,string>),
                typeof(SPGTrial).GetMethod("SamplePath",BindingFlags.Static|BindingFlags.NonPublic));
            Check(path("Ultra12",1,30)=="Mixed" && path("Ultra12",30,30)=="DXR" &&
                  path("Ultra11",0,30)=="Raster" && path("Stock",0,30)=="Stock","Mixed DXR must be reported");
        }
        finally
        {
            RenderSettings.fogDensity=density;
            UnityEngine.Object.DestroyImmediate(go);
        }
    }

    static void TestGraphicsMigration()
    {
        var options = typeof(SPGraphics).GetNestedType("Options", BindingFlags.NonPublic);
        var read = options.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic);
        string folder = System.IO.Path.Combine(Application.temporaryCachePath, Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        string current = System.IO.Path.Combine(folder, "graphics.json");
        string legacy = System.IO.Path.Combine(folder, "settings.json");
        Func<object> load = () => read.Invoke(null, new object[] { current, legacy });
        try
        {
            var o = load();
            Check(!(bool)Read(o, "enabled"), "VD users opt in");
            Check(!System.IO.File.Exists(current), "no implicit write on startup");
            System.IO.File.WriteAllText(legacy, "{\"enabled\":true,\"bounce\":35,\"holdRefills\":true}");
            var fresh=read.Invoke(null,new object[]{current,null});
            Check((bool)Read(fresh,"enabled") && (int)Read(fresh,"quality")==2 && !(bool)Read(fresh,"hardware")
                && (int)Read(fresh,"upscaler")==0, "independent SPGraphics starts on High");
            Check(ViewDistanceMath.OptimalPercent==500 && !System.IO.File.Exists(current), "500 percent default without legacy writes");
            o = load();
            Check((bool)Read(o, "enabled") && (int)Read(o, "quality")==3 && (float)Read(o, "shafts")==0f &&
                (float)Read(o, "bounce")==35f && !JsonUtility.ToJson(o).Contains("holdRefills"), "discard obsolete traffic preference");
            Check((bool)Read(o,"airportPbr") && (bool)Read(o,"airportLights") && (bool)Read(o,"cliffDetail") &&
                (float)Read(o,"lampPower")==100f, "legacy enhanced defaults");
            System.IO.File.WriteAllText(current, "{\"enabled\":false,\"quality\":9,\"shafts\":999,\"lampPower\":555,\"airportLights\":false}");
            o = load();
            Check(!(bool)Read(o,"airportLights") && (float)Read(o,"lampPower")==150f, "lamp override and clamp");
            Check((bool)Read(o,"lampShadows") && (bool)Read(o,"crossLighting") && (bool)Read(o,"wheelContacts") &&
                (bool)Read(o,"aircraftPbr") && (bool)Read(o,"runwayLights"), "missing 2.3 keys receive defaults");
            Check((bool)Read(o,"runwayShadows") && (bool)Read(o,"instruments") && (bool)Read(o,"cockpitGlass") &&
                (bool)Read(o,"labelGlow") && (float)Read(o,"cabinPower")==100f,"missing 2.4 keys receive defaults");
            foreach(string opt in new[]{"naval","groundDetail","burnerLight","blastLight","panelShield"})
                Check((bool)Read(o,opt),"missing 2.5 option "+opt);
            Check((float)Read(o,"nightDepth")==100f,"legacy night default");
            Check((bool)Read(o,"denoise") && (bool)Read(o,"temporal"),"legacy live GI filter default");
            Check((int)Read(o,"upscaler")==0 && !(bool)Read(o,"guides"),"legacy native rendering");
            Check(!(bool)Read(o, "enabled") &&
                (int)Read(o, "quality")==3 && (float)Read(o, "shafts")==150f, "current settings take priority and clamp");
            System.IO.File.WriteAllText(current,"{\"labelGlow\":false,\"cabinPower\":210,\"runwayShadows\":false}");
            o=load();
            Check(!(bool)Read(o,"labelGlow") && !(bool)Read(o,"runwayShadows") && (float)Read(o,"cabinPower")==150f,
                "independent display and shadow controls, clamped gain");
            System.IO.File.WriteAllText(current,"{\"nightDepth\":-1}");
            Check((float)Read(load(),"nightDepth")==0,"night minimum");
        }
        finally
        {
            System.IO.File.Delete(current);
            System.IO.File.Delete(legacy);
            System.IO.Directory.Delete(folder);
        }
    }

    static void TestParsingFormattingAndButtonLabel()
    {
        Check(!ViewDistanceMath.Same(float.NaN, float.NaN), "Same rejects NaN");
        Check(!ViewDistanceMath.Same(float.PositiveInfinity, float.PositiveInfinity), "Same rejects Infinity");
        Check(ViewDistanceMath.Same(1000f, 1000.001f), "Same accepts tiny relative diff");

        CheckNear(ViewDistanceMath.ParseFogPercent("same"), -1f, 1e-4f, "fog same");
        CheckNear(ViewDistanceMath.ParseFogPercent("auto"), -1f, 1e-4f, "fog auto");
        CheckNear(ViewDistanceMath.ParseFogPercent("off"), 0f, 1e-4f, "fog off");
        CheckNear(ViewDistanceMath.ParseFogPercent("clear"), 0f, 1e-4f, "fog clear");
        CheckNear(ViewDistanceMath.ParseFogPercent("300%"), 300f, 1e-4f, "fog 300%");
        CheckNear(ViewDistanceMath.ParseFogPercent("5"), ViewDistanceMath.MinPercent, 1e-4f, "fog clamps min");
        CheckNear(ViewDistanceMath.ParseFogPercent("99999"), ViewDistanceMath.MaxPercent, 1e-4f, "fog clamps max");

        Check(ViewDistanceMath.FormatFogPercentCfg(-1f) == "-1", "format fog -1");
        Check(ViewDistanceMath.FormatFogPercentCfg(0f) == "0", "format fog 0");
        Check(ViewDistanceMath.FormatFogPercentCfg(500f) == "500", "format fog 500");

        Check(ViewDistanceMath.ButtonLabel(false, 200f, -1f, true) == "SPG off", "off label");
        Check(ViewDistanceMath.ButtonLabel(true, 100f, -1f, true) == "SPG 100%", "100% label");
        Check(ViewDistanceMath.ButtonLabel(true, 100f, 0f, true) == "SPG Clear", "clear label");
        Check(ViewDistanceMath.ButtonLabel(true, 200f, 0f, true) == "SPG 200%*", "custom fog off label");
        Check(ViewDistanceMath.ButtonLabel(true, 150f, 1000f, true) == "SPG 150%*", "custom fog % label");
        Check(ViewDistanceMath.ButtonLabel(true, 100f, 0f, false) == "SPG 100%", "doFog false hides Clear/*");
    }

    static void TestConfigRoundTripNonFiniteAndPresets()
    {
        var go = new GameObject("ViewDistanceTest");
        go.SetActive(false);
        try
        {
            var vd = go.AddComponent<ViewDistance>();
            Check((bool)Call(vd, "IsVanillaPreset") && !(bool)Call(vd, "IsOptimalPreset"), "starts at vanilla preset");

            // Optimal preset sets 500% + fog same (-1), enables core toggles, and preserves doLod/doShadow
            Set(vd, "modEnabled", false);
            Set(vd, "doFog", false);
            Set(vd, "doLod", false);
            Set(vd, "doShadow", true);
            Set(vd, "fogPercent", 1000f);
            Call(vd, "ApplyOptimalPreset", false);
            Check((bool)Read(vd, "modEnabled") && (bool)Call(vd, "IsOptimalPreset") && !(bool)Call(vd, "IsVanillaPreset"), "optimal preset active");
            CheckNear((float)Read(vd, "percent"), 500f, 1e-4f, "optimal percent");
            CheckNear((float)Read(vd, "fogPercent"), -1f, 1e-4f, "optimal fogPercent follows distance");
            CheckNear(ViewDistanceMath.EffectiveFogDensityMultiplier(true, true, 500f, -1f), 0.2f, 1e-5f, "optimal effective fog matches 500%");
            Check(!(bool)Read(vd, "doLod") && (bool)Read(vd, "doShadow"), "optimal preserves doLod and doShadow");

            Set(vd, "doCamera", false);
            Check(!(bool)Call(vd, "IsOptimalPreset"), "disabling core toggle leaves optimal preset");
            Call(vd, "ApplyVanillaPreset", false);
            Check((bool)Call(vd, "IsVanillaPreset"), "vanilla preset active");

            // Config round-trip
            Set(vd, "percent", 250f);
            Set(vd, "fogPercent", 0f);
            Set(vd, "minFarFloor", 7500f);
            Set(vd, "minUnloadFloor", 4500f);
            Set(vd, "doShadow", true);
            Set(vd, "proxExclude", new[] { "Cthulhu", "BrownPearl", "CustomEgg" });
            string text = (string)Call(vd, "FormatConfig");

            var go2 = new GameObject("ViewDistanceTestReload");
            go2.SetActive(false);
            try
            {
                var vd2 = go2.AddComponent<ViewDistance>();
                int bad = 0;
                Action<string> onBad = _ => bad++;
                Call(vd2, "LoadConfigLines", text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None), onBad);
                Check(bad == 0, "round-trip had bad lines: " + bad);
                CheckNear((float)Read(vd2, "percent"), 250f, 1e-4f, "percent round-trip");
                CheckNear((float)Read(vd2, "fogPercent"), 0f, 1e-4f, "fogpercent=0 round-trip");
                CheckNear((float)Read(vd2, "minFarFloor"), 7500f, 1e-4f, "minfarfloor round-trip");
                CheckNear((float)Read(vd2, "minUnloadFloor"), 4500f, 1e-4f, "minunloadfloor round-trip");
                Check((bool)Read(vd2, "doShadow"), "shadow round-trip");

                // Reject non-finite values
                Call(vd2, "LoadConfigLines", new[]
                {
                    "percent = NaN",
                    "percent = Infinity",
                    "maxfar = -Infinity",
                    "uiscale = NaN",
                    "minfarfloor = NaN",
                    "minunloadfloor = Infinity",
                    "buttonpos = NaN, 0.5"
                }, onBad);
                Check(bad == 7, "expected 7 bad non-finite lines, got " + bad);
                CheckNear((float)Read(vd2, "percent"), 250f, 1e-4f, "percent preserved after NaN/Inf");
                CheckNear((float)Read(vd2, "minFarFloor"), 7500f, 1e-4f, "minfarfloor preserved after NaN");

                // Legacy hotkeys and steps are ignored cleanly and omitted on save; only key_button remains
                int legacyBad = 0;
                Action<string> onLegacyBad = _ => legacyBad++;
                Call(vd2, "LoadConfigLines", new[]
                {
                    "key_menu = Home",
                    "key_window = F7",
                    "key_up = PageUp",
                    "key_down = PageDown",
                    "key_reset = End",
                    "steps = 50, 100, 200",
                    "key_button = Insert"
                }, onLegacyBad);
                Check(legacyBad == 0, "legacy hotkey lines ignored cleanly");
                Check((KeyCode)Read(vd2, "keyButton") == KeyCode.Insert, "key_button preserved");
                string savedText = (string)Call(vd2, "FormatConfig");
                Check(savedText.Contains("key_button = Insert"), "key_button written");
                Check(!savedText.Contains("key_menu") && !savedText.Contains("key_up") && !savedText.Contains("key_down")
                    && !savedText.Contains("key_reset") && !savedText.Contains("steps ="), "removed hotkeys omitted from cfg");

                // Named fog aliases
                int aliasBad = 0;
                Action<string> onAliasBad = _ => aliasBad++;
                Call(vd2, "LoadConfigLines", new[] { "fogpercent = same" }, onAliasBad);
                CheckNear((float)Read(vd2, "fogPercent"), -1f, 1e-4f, "fogpercent=same");
                Call(vd2, "LoadConfigLines", new[] { "fogpercent = clear" }, onAliasBad);
                CheckNear((float)Read(vd2, "fogPercent"), 0f, 1e-4f, "fogpercent=clear");
                Call(vd2, "LoadConfigLines", new[] { "fogpercent = 300%" }, onAliasBad);
                CheckNear((float)Read(vd2, "fogPercent"), 300f, 1e-4f, "fogpercent=300%");
                Check(aliasBad == 0, "fog aliases had bad lines");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go2);
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
        }
    }
}
