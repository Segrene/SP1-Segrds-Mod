// Windows-only build for the standalone SPGraphics 1.2 mod.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class ViewDistanceBatch
{
    const string ScenePath = "Assets/ViewDistance/ViewDistance.unity";
    const string ModName = "SPGraphics";
    static string ObjectName { get { return ModName; } }
    const string ModAuthor = "Segrene";
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    static Type FindType(string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType(fullName, false);
            if (t != null) return t;
        }
        return null;
    }

    public static void Setup()
    {
        PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Standalone, ApiCompatibilityLevel.NET_Unity_4_8);
        Debug.Log("[ViewDistanceBatch] Standalone API compatibility: " + PlayerSettings.GetApiCompatibilityLevel(BuildTargetGroup.Standalone));

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var go = new GameObject(ObjectName);
        go.AddComponent<ViewDistance>();
        var host = go.AddComponent<SPGraphics>();
        const string assets = "Assets/ViewDistance/Graphics/";
        var scale=go.AddComponent<SPGReconstruction>();
        scale.inputs=AssetDatabase.LoadAssetAtPath<Shader>(assets+"Reconstruction/Inputs.shader");
        scale.spatial=AssetDatabase.LoadAssetAtPath<Shader>(assets+"Reconstruction/Spatial.shader");
        if(!scale.inputs || !scale.spatial)throw new Exception("Missing reconstruction shaders");
        host.lighting = AssetDatabase.LoadAssetAtPath<Shader>(assets + "Lighting.shader");
        host.atmosphere = AssetDatabase.LoadAssetAtPath<Shader>(assets + "Atmosphere.shader");
        host.cinematic = AssetDatabase.LoadAssetAtPath<Shader>(assets + "Cinematic.shader");
        host.flightSources=AssetDatabase.LoadAssetAtPath<Shader>(assets+"FlightSources.shader");
        if(!host.cinematic || !host.flightSources)throw new Exception("Missing SPGraphics Cinematic shader");
        host.airfieldShader = AssetDatabase.LoadAssetAtPath<Shader>(assets + "Airfield/Airfield.shader");
        host.beaconShader = AssetDatabase.LoadAssetAtPath<Shader>(assets + "Airfield/Beacon.shader");
        host.aircraftPaint = AssetDatabase.LoadAssetAtPath<Shader>(assets+"Airfield/Paint.shader");
        host.wheelShade = AssetDatabase.LoadAssetAtPath<Shader>(assets+"Airfield/Contact.shader");
        host.cockpitShader = AssetDatabase.LoadAssetAtPath<Shader>(assets+"Airfield/Cockpit.shader");
        if(!host.cockpitShader)throw new Exception("Missing cockpit shader");
        host.structureShader = AssetDatabase.LoadAssetAtPath<Shader>(assets+"Airfield/Structure.shader");
        if(!host.structureShader)throw new Exception("Missing stock structure shader");
        host.lampRays = AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"Airfield/Flood.raytrace");
        if(!host.aircraftPaint || !host.wheelShade || !host.lampRays)throw new Exception("Missing local lighting assets");
        if (!host.airfieldShader || !host.beaconShader)
            throw new Exception("Missing airfield materials");
        const string pack=assets+"VanillaEnhanced/";
        if(Directory.Exists(pack))
        {
            host.defaultPack=AssetDatabase.LoadAssetAtPath<TextAsset>(pack+"Pack.json");
            host.defaultStudio=AssetDatabase.LoadAssetAtPath<TextAsset>(pack+"Studio.json");
            host.defaultPaving=AssetDatabase.LoadAssetAtPath<Texture2D>(pack+"Apron.png");
            host.defaultBasalt=AssetDatabase.LoadAssetAtPath<Texture2D>(pack+"Basalt.png");
            if(!host.defaultPack || !host.defaultStudio || !host.defaultPaving || !host.defaultBasalt)
                throw new Exception("Incomplete Vanilla Enhanced asset pack");
            if(!SPGContentPacks.Validate(host.defaultPack.text,host.defaultPaving,host.defaultBasalt,out var error))
                throw new Exception("Invalid Vanilla Enhanced assets: "+error);
        }
        Debug.Log("[ViewDistanceBatch] Content: "+(host.defaultPack?"Core + Vanilla Enhanced":"Core"));
        host.surfaceRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"SurfaceReflections.raytrace");
        host.nearSurfaceRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"NearReflections.raytrace");
        host.surfaceComposite=AssetDatabase.LoadAssetAtPath<Shader>(assets+"SurfaceReflections.shader");
        host.glassRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"Glass.raytrace");
        host.nearGlassRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"NearGlass.raytrace");
        host.glassPane=AssetDatabase.LoadAssetAtPath<Shader>(assets+"GlassPane.shader");
        host.unifiedRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"Unified.raytrace");
        host.nearUnifiedRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"NearUnified.raytrace");
        if(!host.unifiedRays || !host.nearUnifiedRays || host.nearUnifiedRays==host.unifiedRays)
            throw new Exception("Missing SPGraphics Unified PT shaders");
        if(!host.glassRays || !host.nearGlassRays || host.nearGlassRays==host.glassRays || !host.glassPane)
            throw new Exception("Missing SPGraphics glass shaders");
        if(!host.surfaceRays || !host.nearSurfaceRays || host.nearSurfaceRays==host.surfaceRays || !host.surfaceComposite)
            throw new Exception("Missing opaque reflection shaders");
        host.hit = AssetDatabase.LoadAssetAtPath<Shader>(assets + "TerrainHit.shader");
        host.rays = AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets + "TerrainGI.raytrace");
        host.waterRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"WaterGI.raytrace");
        host.reflectionRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"WaterReflections.raytrace");
        host.sunRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"WorldShadow.raytrace");
        host.materialRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"Reconstruction/Materials.raytrace");
        host.photoRays=AssetDatabase.LoadAssetAtPath<UnityEngine.Experimental.Rendering.RayTracingShader>(assets+"PathPhoto.raytrace");
        if(!host.photoRays)throw new Exception("Missing SPGraphics PathPhoto.raytrace in "+assets);
        if (!host.lighting || !host.atmosphere || !host.hit || !host.rays || !host.sunRays || !host.waterRays || !host.reflectionRays || !host.materialRays)
            throw new Exception("Missing SPGraphics lighting shaders. Check Lighting.shader, Atmosphere.shader, TerrainHit.shader, TerrainGI.raytrace, WaterGI.raytrace, WaterReflections.raytrace, WorldShadow.raytrace and Reconstruction/Materials.raytrace in " + assets);

        // Always-on mod: PersistentObject lives across flight and designer scenes.
        var persistentType = FindType("Jundroo.SimplePlanes.ModTools.PersistentObject");
        if (persistentType == null) throw new Exception("PersistentObject type not found");
        go.AddComponent(persistentType);
        Debug.Log("[ViewDistanceBatch] Added components: ViewDistance, " + persistentType.FullName);

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        if (!EditorSceneManager.SaveScene(scene, ScenePath)) throw new Exception("Scene save failed");
        AssetDatabase.SaveAssets();
        Debug.Log("[ViewDistanceBatch] Scene saved: " + ScenePath);
    }

    static object Call(object target, Type t, string name, params object[] args)
    {
        var m = t.GetMethods(All).First(x => x.Name == name && x.GetParameters().Length == args.Length);
        return m.Invoke(m.IsStatic ? null : target, args);
    }

    static void Set(object target, Type t, string name, object value)
    {
        var f = t.GetField(name, All);
        if (f == null) throw new Exception("Field not found: " + name);
        f.SetValue(f.IsStatic ? null : target, value);
    }

    static object Get(object target, Type t, string name)
    {
        var f = t.GetField(name, All);
        return f.GetValue(f.IsStatic ? null : target);
    }

    public static void BuildStandalone()
    {
        if (PlayerSettings.colorSpace != ColorSpace.Linear)
            throw new InvalidOperationException("Set the project color space to Linear.");
        if (FindType("Jundroo.ModTools.Editor.ModBuilderWindow") == null)
            throw new InvalidOperationException("Import SimplePlanes_ModTools.unitypackage first.");
        ViewDistanceTests.RunAll();
        string outDir = Path.GetFullPath("Build");
        Directory.CreateDirectory(outDir);
        BuildAndSave("Windows", new[] { BuildTarget.StandaloneWindows64 }, outDir);
        const string notices = "FidelityFX-FSR-NOTICES.txt";
        File.Copy(notices, Path.Combine(outDir, notices), true);
    }

    static void BuildAndSave(string platformName, BuildTarget[] buildTargets, string outDir)
    {
        Setup();

        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var go = GameObject.Find(ObjectName);
        if (go == null) throw new Exception("Scene object not found: " + ObjectName);

        var winType = FindType("Jundroo.ModTools.Editor.ModBuilderWindow");
        var platformType = FindType("Jundroo.ModTools.Core.ModTargetPlatform");
        var pluginBase = FindType("Jundroo.ModTools.Editor.ModBuilderWindowPlugin");
        if (winType == null || platformType == null || pluginBase == null) throw new Exception("ModTools editor types not found");

        // The SimplePlanes plugin's UpdateXRRendering() expects OpenXR settings for Standalone to exist.
        // In the GUI they are created when XR Plug-in Management is first opened; create them here.
        var openXrPkgSettings = FindType("UnityEditor.XR.OpenXR.OpenXRPackageSettings");
        if (openXrPkgSettings != null)
        {
            var getOrCreate = openXrPkgSettings.GetMethod("GetOrCreateInstance", All);
            if (getOrCreate != null) getOrCreate.Invoke(null, null);
        }
        var openXrSettings = FindType("UnityEngine.XR.OpenXR.OpenXRSettings");
        var getForGroup = openXrSettings != null ? openXrSettings.GetMethod("GetSettingsForBuildTargetGroup", All) : null;
        var standaloneXr = getForGroup != null ? getForGroup.Invoke(null, new object[] { BuildTargetGroup.Standalone }) : null;
        Debug.Log("[ViewDistanceBatch] OpenXR settings for Standalone: " + (standaloneXr != null ? "ok" : "missing"));
        AssetDatabase.SaveAssets();

        // OnEnable -> Initialize (loads plugins and any existing mod manifest).
        var win = ScriptableObject.CreateInstance(winType);

        Set(win, winType, "_modName", ModName);
        Set(win, winType, "_modAuthor", ModAuthor);
        Set(win, winType, "_modDescription",
            "View distance, lighting and ray-traced reflections for Windows x64. Disable ViewDistance before enabling SPGraphics.");
        var version = new Version(ViewDistance.Version);
        Set(win, winType, "_modVersionMajor", version.Major);
        Set(win, winType, "_modVersionMinor", version.Minor);

        // "Start Creating Mod" button.
        Call(win, winType, "StartCreatingMod");
        Debug.Log("[ViewDistanceBatch] Mod started, in work = " + Get(win, winType, "_modInWork"));

        // Remove the old entry before saving. Batch mode cannot confirm an overwrite.
        var entries = (IList)Get(win, winType, "_gameObjects");
        for (int i = entries.Count - 1; i >= 0; --i)
            if ((string)entries[i].GetType().GetField("Name").GetValue(entries[i]) == ObjectName)
                entries.RemoveAt(i);
        Selection.activeGameObject = go;
        Call(win, winType, "SaveSelectedSceneObjects");
        string exported = File.ReadAllText("Assets/_ModAssets_/"+ObjectName+".prefab");
        foreach (string typeName in new[] { "ViewDistance", "SPGraphics", "SPGReconstruction" })
            if (!exported.Contains("ScriptType: " + typeName + ", "+ModName+"-Assembly-CSharp"))
                throw new Exception("Incomplete "+ModName+" prefab: " + typeName);
        var saved = (IEnumerable)Get(win, winType, "_gameObjects");
        Debug.Log("[ViewDistanceBatch] Saved game objects: " + string.Join(", ", saved.Cast<object>().Select(o => o.GetType().GetField("Name").GetValue(o))));

        // "Save Mod (...)" == CompleteAndSaveMod(platform, ...), reproduced without SaveFilePanel.
        var platform = Enum.Parse(platformType, platformName);
        if (!(bool)Call(win, winType, "ValidateModName") || !(bool)Call(win, winType, "ValidateAuthorName") || !(bool)Call(win, winType, "ValidateVersionNumber"))
            throw new Exception("Mod info validation failed");

        string ext = (string)Call(win, winType, "GetModFileExtension", platform);
        string savePath = Path.Combine(outDir, ModName + "." + ext);

        var plugins = ((IEnumerable)Get(win, winType, "_plugins")).Cast<object>().ToList();
        foreach (var p in plugins) Call(p, pluginBase, "OnCompleteAndSaveStarted");
        Set(win, winType, "_buildId", Guid.NewGuid());

        Debug.Log("[ViewDistanceBatch] Saving mod: " + savePath);
        string bundlePath = Path.Combine("ModAssetBundles", ModName + "." + ext);
        bool built = (bool)Call(win, winType, "BuildAssetBundles", bundlePath, buildTargets, true);
        if (!built) throw new Exception("BuildAssetBundles failed");

        bool handled = false;
        foreach (var p in plugins)
        {
            handled = (bool)Call(p, pluginBase, "SaveMod", bundlePath, savePath, platform);
            if (handled) break;
        }
        if (!handled) File.Copy(bundlePath, savePath, true);

        string infoExt = plugins.Select(p => (string)pluginBase.GetProperty("ModFileExtensionStandalone", All).GetValue(p) + "-info")
                                .FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "mod-info";
        string infoPath = savePath.Remove(savePath.LastIndexOf('.') + 1) + infoExt;
        File.WriteAllText(infoPath, ModName);

        Debug.Log("[ViewDistanceBatch] Mod saved: " + savePath + " (" + new FileInfo(savePath).Length + " bytes), info: " + infoPath);
        UnityEngine.Object.DestroyImmediate(win);
    }
}
