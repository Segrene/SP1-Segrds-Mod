// OceanAssets.cs - Bakes a seamless 256x256 tileable ocean detail texture (capillary normals,
// lacy cellular foam, wind-streak noise) and attaches Ocean.mat to the mod prefab carrier.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using UnityEditor;
using UnityEngine;

internal static class OceanAssets
{
    const string Root = "Assets/WutheringTides/";
    const int Size = 256;

    static float Hash2(int x, int y, int period, int seed)
    {
        int mx = ((x % period) + period) % period;
        int my = ((y % period) + period) % period;
        uint h = unchecked((uint)(mx * 73856093 ^ my * 19349663 ^ period * 83492791 ^ seed * 2654435761u));
        h = unchecked((h ^ (h >> 16)) * 0x7feb352du);
        h = unchecked((h ^ (h >> 15)) * 0x846ca68bu);
        return ((h ^ (h >> 16)) & 65535u) / 65535f;
    }

    static float Smooth(float t) { return t * t * (3f - 2f * t); }

    static float TileValueNoise(float u, float v, int period, int seed)
    {
        float px = u * period;
        float py = v * period;
        int x0 = Mathf.FloorToInt(px);
        int y0 = Mathf.FloorToInt(py);
        float fx = Smooth(px - x0);
        float fy = Smooth(py - y0);

        float c00 = Hash2(x0, y0, period, seed);
        float c10 = Hash2(x0 + 1, y0, period, seed);
        float c01 = Hash2(x0, y0 + 1, period, seed);
        float c11 = Hash2(x0 + 1, y0 + 1, period, seed);

        float a = c00 + (c10 - c00) * fx;
        float b = c01 + (c11 - c01) * fx;
        return a + (b - a) * fy;
    }

    static float TileFbm(float u, float v, int basePeriod, int octaves, int seed)
    {
        float sum = 0f;
        float amp = 0.5f;
        float norm = 0f;
        int period = basePeriod;
        for (int i = 0; i < octaves; i++)
        {
            sum += TileValueNoise(u, v, period, seed + i * 31) * amp;
            norm += amp;
            amp *= 0.5f;
            period *= 2;
        }
        return sum / norm;
    }

    // Tileable cellular edge distance for organic lacy sea foam bubbles
    static float TileWorleyFoam(float u, float v, int cells, int seed)
    {
        float px = u * cells;
        float py = v * cells;
        int cx = Mathf.FloorToInt(px);
        int cy = Mathf.FloorToInt(py);
        float d1 = 9f;
        float d2 = 9f;

        // Full-cell jitter removes the preferred spacing of neighbouring bubbles.
        // Include a second ring so the second nearest point also crosses seams.
        for (int oy = -2; oy <= 2; oy++)
        {
            for (int ox = -2; ox <= 2; ox++)
            {
                int gx = cx + ox;
                int gy = cy + oy;
                float rx = gx + Hash2(gx, gy, cells, seed);
                float ry = gy + Hash2(gx, gy, cells, seed + 17);
                float dx = rx - px;
                float dy = ry - py;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                if (d < d1)
                {
                    d2 = d1;
                    d1 = d;
                }
                else if (d < d2)
                {
                    d2 = d;
                }
            }
        }
        // Bright ridge along cell borders gives frothy web-like sea foam
        float edge = Mathf.Clamp01(1f - (d2 - d1) * 2.6f);
        return edge;
    }

    static void BakeOceanDetail(Texture2D tex)
    {
        var heights = new float[Size * Size];
        var pixels = new Color32[Size * Size];

        // Pass 1: seamless multi-octave capillary wave heightfield
        for (int y = 0; y < Size; y++)
        {
            float v = y / (float)Size;
            for (int x = 0; x < Size; x++)
            {
                float u = x / (float)Size;
                float h = 0.45f * TileFbm(u, v, 4, 4, 101)
                        + 0.35f * TileFbm(u + 0.37f, v + 0.19f, 8, 3, 211)
                        + 0.20f * TileValueNoise(u, v, 32, 307);
                heights[y * Size + x] = h;
            }
        }

        // Pass 2: central-difference seamless normals (RG), lacy foam web (B), wind streaks (A)
        const float NormalGain = 5.4f;
        for (int y = 0; y < Size; y++)
        {
            float v = y / (float)Size;
            int ym = (y - 1 + Size) % Size;
            int yp = (y + 1) % Size;
            for (int x = 0; x < Size; x++)
            {
                float u = x / (float)Size;
                int xm = (x - 1 + Size) % Size;
                int xp = (x + 1) % Size;

                float dhdx = (heights[y * Size + xp] - heights[y * Size + xm]) * NormalGain;
                float dhdy = (heights[yp * Size + x] - heights[ym * Size + x]) * NormalGain;
                Vector3 n = new Vector3(-dhdx, -dhdy, 1f).normalized;

                // Distort the foam domain independently from the normal map.
                // Integer periods preserve the wrap at both texture borders.
                float s = u + (TileFbm(u,v,4,3,823) - 0.5f) * 0.16f;
                float t = v + (TileFbm(u,v,5,3,997) - 0.5f) * 0.16f;
                float worley = TileWorleyFoam(s, t, 13, 419) * 0.62f + TileWorleyFoam(s + 0.23f, t + 0.61f, 29, 521) * 0.38f;
                float fbmFoam = TileFbm(u, v, 6, 4, 613);
                float foam = Mathf.Clamp01(worley * 0.58f + fbmFoam * 0.62f - 0.12f);

                // Anisotropic stretched noise along V (2:1 integer wrap ratio -> 100% seamless) for wind streaks
                float streak = TileFbm(u * 2f, v, 4, 3, 733) * 0.65f + fbmFoam * 0.35f;

                byte r = (byte)Mathf.Clamp(Mathf.RoundToInt((n.x * 0.5f + 0.5f) * 255f), 0, 255);
                byte g = (byte)Mathf.Clamp(Mathf.RoundToInt((n.y * 0.5f + 0.5f) * 255f), 0, 255);
                byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(foam * 255f), 0, 255);
                byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(streak) * 255f), 0, 255);
                pixels[y * Size + x] = new Color32(r, g, b, a);
            }
        }

        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Trilinear;
        tex.anisoLevel = 4;
        tex.SetPixels32(pixels);
        tex.Apply(true, false);
    }

    internal static Material Load()
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(Root + "Ocean.shader");
        if (shader == null || ShaderUtil.ShaderHasError(shader))
            throw new Exception("Ocean shader unavailable or failed to compile");

        // Update the existing asset in place so its GUID and prefab references
        // stay intact even after the generator changes.
        const string path = Root + "OceanDetail.asset";
        Texture2D detail = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        bool create = detail == null;
        if (create) detail = new Texture2D(Size, Size, TextureFormat.RGBA32, true, true);
        BakeOceanDetail(detail);
        if (create) AssetDatabase.CreateAsset(detail, path);
        else EditorUtility.SetDirty(detail);

        Material material = AssetDatabase.LoadAssetAtPath<Material>(Root + "Ocean.mat");
        if (material == null)
        {
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, Root + "Ocean.mat");
        }

        if (material.shader != shader || material.GetTexture("_DetailTex") != detail)
        {
            material.shader = shader;
            material.SetTexture("_DetailTex", detail);
            EditorUtility.SetDirty(material);
        }

        AssetDatabase.SaveAssets();
        return material;
    }

    // Native MeshRenderer carrier ensures Ocean.shader and OceanDetail.asset survive ModTools export.
    internal static void Attach(GameObject root)
    {
        var carrier = root.GetComponent<MeshRenderer>();
        if (carrier == null) carrier = root.AddComponent<MeshRenderer>();
        carrier.enabled = false;
        carrier.sharedMaterial = Load();
    }
}
