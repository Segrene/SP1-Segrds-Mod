// Batch-mode helpers for setting up the FlightHUD scene and building the mod
// with the SimplePlanes ModTools mod builder, without the GUI save dialog.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class FlightHudBatch
{
    const string ScenePath = "Assets/FlightHud/FlightHud.unity";
    const string ObjectName = "FlightHud";
    const string ModName = "FlightHUD";   // the game finds the Workshop item by this name; do not change after publishing
    const string ModAuthor = "Segrene";
    const string ModDescription = "v" + FlightHud.Version + " - Flight HUD with optional WutheringWinds weather radar and lightning effects, automatic FT label hiding, terrain minimap, World Map route planner, 3D guidance and combat displays.";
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
        Debug.Log("[FlightHudBatch] Standalone API compatibility: " + PlayerSettings.GetApiCompatibilityLevel(BuildTargetGroup.Standalone));

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var go = new GameObject(ObjectName);
        go.AddComponent<FlightHud>();

        // Always-on mod: PersistentObject lives across scenes (the HUD itself only draws in flight).
        var persistentType = FindType("Jundroo.SimplePlanes.ModTools.PersistentObject");
        if (persistentType == null) throw new Exception("PersistentObject type not found");
        go.AddComponent(persistentType);
        Debug.Log("[FlightHudBatch] Added components: FlightHud, " + persistentType.FullName);

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        if (!EditorSceneManager.SaveScene(scene, ScenePath)) throw new Exception("Scene save failed");
        AssetDatabase.SaveAssets();
        Debug.Log("[FlightHudBatch] Scene saved: " + ScenePath);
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

    /// <summary>Steam Workshop info written to the mod manifest (ModBuilderWindow "Steam Workshop Info" section).</summary>
    class SteamInfo
    {
        public string Title;
        public string Visibility;   // Jundroo.ModTools.Core.SteamVisibility: Public, FriendsOnly, Private
        public string PreviewPath;  // relative to the project directory
        public string Language;
        public string Tags;         // comma separated
        public string Description;
    }

    const string WorkshopTitle = "FlightHUD";
    const string WorkshopPreviewPath = "Workshop/preview.jpg";
    const string WorkshopDescriptionPath = "Workshop/description.txt";
    // SimplePlanes ModPageScript.AutoUpdateTags knows: Parts, Maps, Levels, Gameplay, Utility, Miscellaneous.
    const string WorkshopTags = "Utility";

    /// <summary>Normal Windows build to Build\FlightHUD.spmod (copied to the Mods folder by hand).</summary>
    /// <summary>Setup() then BuildMod() in one editor run.</summary>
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

    /// <summary>
    /// Same as the ModBuilderWindow "Save Mod (Steam Workshop)" button (CompleteAndSaveMod(Steam, false)),
    /// saving to the default location the GUI suggests: Mods\FlightHUD.spmod (+ .SteamWorkshop, .PreviewImage, -info).
    /// This replaces the normal Windows FlightHUD.spmod in the Mods folder. Nothing is uploaded; publishing is done in game.
    /// Visibility is taken from "-workshopVisibility Public|FriendsOnly|Private" (default Public), because the game
    /// applies it to the Workshop item on every publish/update.
    /// </summary>
    public static void BuildWorkshopMod()
    {
        // The Steam variant always contains Windows64 + OSX bundles; the GUI hides the button without Mac support.
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX))
            throw new Exception("Mac Build Support (Mono) is not installed for this Unity editor. 'Save Mod (Steam Workshop)' builds Windows + macOS bundles and requires it. Install it in Unity Hub (Installs > " + Application.unityVersion + " > Add modules > Mac Build Support (Mono)) and run again.");
        if (System.Diagnostics.Process.GetProcessesByName("SimplePlanes").Length > 0)
            throw new Exception("SimplePlanes is running; close it so the mod file in the Mods folder can be replaced.");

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
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var go = GameObject.Find(ObjectName);
        if (go == null) throw new Exception("Scene object not found: " + ObjectName);

        // VR headset overlay shader travels with the saved object (disabled MeshRenderer carrier).
        FlightHudAssets.Attach(go);
        if (!EditorSceneManager.SaveScene(go.scene, ScenePath)) throw new Exception("Scene save failed");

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
        Debug.Log("[FlightHudBatch] OpenXR settings for Standalone: " + (standaloneXr != null ? "ok" : "missing"));
        AssetDatabase.SaveAssets();

        // OnEnable -> Initialize (loads plugins and any existing mod manifest).
        var win = ScriptableObject.CreateInstance(winType);

        Set(win, winType, "_modName", ModName);
        Set(win, winType, "_modAuthor", ModAuthor);
        Set(win, winType, "_modDescription", ModDescription);
        // SimplePlanes reads only major and minor from the manifest.
        var version = new Version(FlightHud.Version);
        Set(win, winType, "_modVersionMajor", version.Major);
        Set(win, winType, "_modVersionMinor", version.Minor);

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
            Debug.Log("[FlightHudBatch] Steam info: title=" + steam.Title + ", visibility=" + steam.Visibility + ", tags=" + steam.Tags + ", preview=" + steam.PreviewPath + ", description " + steam.Description.Length + " chars");
        }

        // "Start Creating Mod" button.
        Call(win, winType, "StartCreatingMod");
        Debug.Log("[FlightHudBatch] Mod started, in work = " + Get(win, winType, "_modInWork"));

        // "Save Selected Scene Objects" button. Drop the earlier manifest entry first: in batch mode ModTools cancels its
        // "Overwrite Existing Objects?" dialog and would keep the old exported prefab (without the HMD shader carrier).
        var objects = (IList)Get(win, winType, "_gameObjects");
        for (int i = objects.Count - 1; i >= 0; i--)
            if ((string)objects[i].GetType().GetField("Name").GetValue(objects[i]) == ObjectName)
                objects.RemoveAt(i);
        Selection.activeGameObject = go;
        Call(win, winType, "SaveSelectedSceneObjects");
        var saved = (IEnumerable)Get(win, winType, "_gameObjects");
        Debug.Log("[FlightHudBatch] Saved game objects: " + string.Join(", ", saved.Cast<object>().Select(o => o.GetType().GetField("Name").GetValue(o))));
        var prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/_ModAssets_" }).Select(AssetDatabase.GUIDToAssetPath).ToArray();
        var deps = AssetDatabase.GetDependencies(prefabs);
        Debug.Log("[FlightHudBatch] Exported prefabs: " + string.Join(", ", prefabs) + "; HMD shader included: " + deps.Contains(FlightHudAssets.ShaderPath));
        if (!deps.Contains(FlightHudAssets.ShaderPath)) throw new Exception("HMD overlay shader missing from the exported prefab");

        // "Save Mod (...)" == CompleteAndSaveMod(platform, ...), reproduced without SaveFilePanel.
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

        Debug.Log("[FlightHudBatch] Saving mod: " + savePath);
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
            // Read by the game (LoadedMod): the build id must match the manifest, the preview must be < 1 MB.
            File.WriteAllText(savePath + ".SteamWorkshop", Get(win, winType, "_buildId").ToString());
            File.Copy(Path.GetFullPath(steam.PreviewPath), savePath + ".PreviewImage", true);
        }

        string infoExt = plugins.Select(p => (string)pluginBase.GetProperty("ModFileExtensionStandalone", All).GetValue(p) + "-info")
                                .FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "mod-info";
        string infoPath = savePath.Remove(savePath.LastIndexOf('.') + 1) + infoExt;
        File.WriteAllText(infoPath, ModName);

        Debug.Log("[FlightHudBatch] Mod saved: " + savePath + " (" + new FileInfo(savePath).Length + " bytes), info: " + infoPath);
        UnityEngine.Object.DestroyImmediate(win);
    }
}
