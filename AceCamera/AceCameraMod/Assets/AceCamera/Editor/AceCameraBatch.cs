// Batch-mode helpers for setting up the AceCamera scene and building the mod
// with the SimplePlanes ModTools mod builder, without the GUI save dialog.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class AceCameraBatch
{
    const string ScenePath = "Assets/AceCamera/AceCamera.unity";
    const string ObjectName = "AceCamera";
    const string ModName = "AceCamera";
    const string ModAuthor = "Segrene";
    const string ModDescription = "Start flights in Ace Camera and customize manual view cycling. Includes optional first-person motion, chase profiles, horizon leveling, auto-recenter, speed/G dynamic FOV and Target Hold padlock.";
    const int ModVersionMajor = 1;
    const int ModVersionMinor = 6;
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    const string WorkshopTitle = "AceCamera";
    const string WorkshopPreviewPath = "Workshop/preview.jpg";
    const string WorkshopDescriptionPath = "Workshop/description.txt";
    const string WorkshopTags = "Utility";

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
        Debug.Log("[AceCameraBatch] Standalone API compatibility: " + PlayerSettings.GetApiCompatibilityLevel(BuildTargetGroup.Standalone));

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var go = new GameObject(ObjectName);
        go.AddComponent<AceCamera>();

        var persistentType = FindType("Jundroo.SimplePlanes.ModTools.PersistentObject");
        if (persistentType == null) throw new Exception("PersistentObject type not found");
        go.AddComponent(persistentType);
        Debug.Log("[AceCameraBatch] Added components: AceCamera, " + persistentType.FullName);

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        if (!EditorSceneManager.SaveScene(scene, ScenePath)) throw new Exception("Scene save failed");
        AssetDatabase.SaveAssets();
        Debug.Log("[AceCameraBatch] Scene saved: " + ScenePath);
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

    class SteamInfo
    {
        public string Title;
        public string Visibility;
        public string PreviewPath;
        public string Language;
        public string Tags;
        public string Description;
    }

    public static void SetupAndBuild()
    {
        Setup();
        BuildMod();
    }

    public static void BuildMod()
    {
        string outDir = Path.GetFullPath("Build");
        Directory.CreateDirectory(outDir);
        // Optional local multi-platform bundle, without Workshop metadata or installation.
        bool includeMac = Array.IndexOf(Environment.GetCommandLineArgs(), "-includeMac") >= 0;
        var targets = includeMac
            ? new[] { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneOSX }
            : new[] { BuildTarget.StandaloneWindows64 };
        BuildAndSave("Windows", targets, outDir, null);
    }

    public static void BuildWorkshopMod()
    {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX))
            throw new Exception("Mac Build Support (Mono) is not installed for this Unity editor.");
        if (System.Diagnostics.Process.GetProcessesByName("SimplePlanes").Length > 0)
            throw new Exception("SimplePlanes is running; close it before building Workshop output.");

        string modsDir = Environment.ExpandEnvironmentVariables(@"%userprofile%\appdata\locallow\Jundroo\SimplePlanes\Mods");
        if (!Directory.Exists(modsDir)) throw new Exception("Mods folder not found: " + modsDir);

        string descriptionFile = Path.GetFullPath(WorkshopDescriptionPath);
        if (!File.Exists(descriptionFile)) throw new Exception("Workshop description not found: " + descriptionFile);
        string previewFile = Path.GetFullPath(WorkshopPreviewPath);
        if (!File.Exists(previewFile)) throw new Exception("Workshop preview not found: " + previewFile);
        if (new FileInfo(previewFile).Length >= 1024 * 1024) throw new Exception("Workshop preview must be smaller than 1 MB: " + previewFile);

        string visibility = "Public";
        var args = Environment.GetCommandLineArgs();
        int vi = Array.IndexOf(args, "-workshopVisibility");
        if (vi >= 0 && vi + 1 < args.Length) visibility = args[vi + 1];

        var steam = new SteamInfo
        {
            Title = WorkshopTitle,
            Visibility = visibility,
            PreviewPath = WorkshopPreviewPath,
            Language = "English",
            Tags = WorkshopTags,
            Description = File.ReadAllText(descriptionFile),
        };
        BuildAndSave("Steam", new[] { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneOSX }, modsDir, steam);
    }

    static void BuildAndSave(string platformName, BuildTarget[] buildTargets, string outDir, SteamInfo steam)
    {
        if (!File.Exists(ScenePath)) Setup();
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var go = GameObject.Find(ObjectName);
        if (go == null) throw new Exception("Scene object not found: " + ObjectName);

        var winType = FindType("Jundroo.ModTools.Editor.ModBuilderWindow");
        var platformType = FindType("Jundroo.ModTools.Core.ModTargetPlatform");
        var pluginBase = FindType("Jundroo.ModTools.Editor.ModBuilderWindowPlugin");
        if (winType == null || platformType == null || pluginBase == null) throw new Exception("ModTools editor types not found");

        var openXrPkgSettings = FindType("UnityEditor.XR.OpenXR.OpenXRPackageSettings");
        if (openXrPkgSettings != null)
        {
            var getOrCreate = openXrPkgSettings.GetMethod("GetOrCreateInstance", All);
            if (getOrCreate != null) getOrCreate.Invoke(null, null);
        }
        var openXrSettings = FindType("UnityEngine.XR.OpenXR.OpenXRSettings");
        var getForGroup = openXrSettings != null ? openXrSettings.GetMethod("GetSettingsForBuildTargetGroup", All) : null;
        var standaloneXr = getForGroup != null ? getForGroup.Invoke(null, new object[] { BuildTargetGroup.Standalone }) : null;
        Debug.Log("[AceCameraBatch] OpenXR settings for Standalone: " + (standaloneXr != null ? "ok" : "missing"));
        AssetDatabase.SaveAssets();

        var win = ScriptableObject.CreateInstance(winType);

        Set(win, winType, "_modName", ModName);
        Set(win, winType, "_modAuthor", ModAuthor);
        Set(win, winType, "_modDescription", ModDescription);
        Set(win, winType, "_modVersionMajor", ModVersionMajor);
        Set(win, winType, "_modVersionMinor", ModVersionMinor);

        if (steam != null)
        {
            var visibilityType = FindType("Jundroo.ModTools.Core.SteamVisibility");
            if (visibilityType == null) throw new Exception("SteamVisibility type not found");
            Set(win, winType, "_steamTitle", steam.Title);
            Set(win, winType, "_steamVisibility", Enum.Parse(visibilityType, steam.Visibility));
            Set(win, winType, "_steamPreviewPath", steam.PreviewPath);
            Set(win, winType, "_steamLanguage", steam.Language);
            Set(win, winType, "_steamTags", steam.Tags);
            Set(win, winType, "_steamDescription", steam.Description);
            Debug.Log("[AceCameraBatch] Steam info: title=" + steam.Title + ", visibility=" + steam.Visibility + ", tags=" + steam.Tags + ", preview=" + steam.PreviewPath + ", description " + steam.Description.Length + " chars");
        }

        Call(win, winType, "StartCreatingMod");
        Debug.Log("[AceCameraBatch] Mod started, in work = " + Get(win, winType, "_modInWork"));

        Selection.activeGameObject = go;
        Call(win, winType, "SaveSelectedSceneObjects");
        var saved = (IEnumerable)Get(win, winType, "_gameObjects");
        Debug.Log("[AceCameraBatch] Saved game objects: " + string.Join(", ", saved.Cast<object>().Select(o => o.GetType().GetField("Name").GetValue(o))));

        var platform = Enum.Parse(platformType, platformName);
        if (!(bool)Call(win, winType, "ValidateModName") || !(bool)Call(win, winType, "ValidateAuthorName") || !(bool)Call(win, winType, "ValidateVersionNumber"))
            throw new Exception("Mod info validation failed");
        if (steam != null && !(bool)Call(win, winType, "ValidateSteamInfo"))
            throw new Exception("Steam Workshop info validation failed");

        string ext = (string)Call(win, winType, "GetModFileExtension", platform);
        string savePath = Path.Combine(outDir, ModName + "." + ext);

        var plugins = ((IEnumerable)Get(win, winType, "_plugins")).Cast<object>().ToList();
        foreach (var p in plugins) Call(p, pluginBase, "OnCompleteAndSaveStarted");
        Set(win, winType, "_buildId", Guid.NewGuid());

        Debug.Log("[AceCameraBatch] Saving mod: " + savePath);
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

        if (steam != null)
        {
            File.WriteAllText(savePath + ".SteamWorkshop", Get(win, winType, "_buildId").ToString());
            File.Copy(Path.GetFullPath(steam.PreviewPath), savePath + ".PreviewImage", true);
        }

        string infoExt = plugins.Select(p => (string)pluginBase.GetProperty("ModFileExtensionStandalone", All).GetValue(p) + "-info")
                                .FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "mod-info";
        string infoPath = savePath.Remove(savePath.LastIndexOf('.') + 1) + infoExt;
        File.WriteAllText(infoPath, ModName);

        Debug.Log("[AceCameraBatch] Mod saved: " + savePath + " (" + new FileInfo(savePath).Length + " bytes), info: " + infoPath);
        UnityEngine.Object.DestroyImmediate(win);
    }
}
