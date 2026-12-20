// Ships FlightHudHmd.shader in the mod: ModTools exports only what the saved scene object references,
// so the FlightHud object carries a disabled MeshRenderer whose material uses the shader.
using System;
using UnityEditor;
using UnityEngine;

internal static class FlightHudAssets
{
    public const string ShaderPath = "Assets/FlightHud/FlightHudHmd.shader";
    public const string MaterialPath = "Assets/FlightHud/FlightHudHmd.mat";

    internal static Material Load()
    {
        AssetDatabase.ImportAsset(ShaderPath, ImportAssetOptions.ForceUpdate);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        if (shader == null || ShaderUtil.ShaderHasError(shader) || !shader.isSupported)
            throw new Exception("FlightHUD HMD shader unavailable or failed to compile: " + ShaderPath);

        var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (material == null)
        {
            material = new Material(shader) { name = "FlightHudHmd" };
            AssetDatabase.CreateAsset(material, MaterialPath);
        }
        else if (material.shader != shader)
        {
            material.shader = shader;
            EditorUtility.SetDirty(material);
        }
        AssetDatabase.SaveAssets();
        return material;
    }

    internal static void Attach(GameObject root)
    {
        var carrier = root.GetComponent<MeshRenderer>();
        if (carrier == null) carrier = root.AddComponent<MeshRenderer>();
        carrier.enabled = false;
        carrier.sharedMaterial = Load();
    }

    /// <summary>After BuildMod: the built Windows bundle carries the shader with its single-pass instanced stereo variant.</summary>
    public static void VerifyBundle()
    {
        var bundle = AssetBundle.LoadFromFile("ModAssetBundles/StandaloneWindows64/flighthud");
        if (bundle == null) throw new Exception("built Windows AssetBundle not found");
        try
        {
            var prefab = bundle.LoadAsset<GameObject>("Assets/_ModAssets_/FlightHud.prefab");
            var carrier = prefab != null ? prefab.GetComponent<MeshRenderer>() : null;
            var shader = carrier != null && carrier.sharedMaterial != null ? carrier.sharedMaterial.shader : null;
            bool ok = shader != null && shader.name == "Hidden/FlightHUD/HmdOverlay" && !carrier.enabled
                && shader.keywordSpace.FindKeyword("STEREO_INSTANCING_ON").isValid;
            Debug.Log("[FlightHudAssets] bundle carrier: " + (carrier != null) + ", enabled " + (carrier != null && carrier.enabled)
                + ", shader " + (shader != null ? shader.name : "none") + ", stereo keyword " + (shader != null && shader.keywordSpace.FindKeyword("STEREO_INSTANCING_ON").isValid)
                + " => " + (ok ? "OK" : "FAILED"));
            if (!ok) throw new Exception("HMD overlay shader missing or incomplete in the built bundle");
        }
        finally
        {
            bundle.Unload(true);
        }
    }
}
