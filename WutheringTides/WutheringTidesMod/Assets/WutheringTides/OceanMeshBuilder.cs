// OceanMeshBuilder.cs - Builds a single-draw-call seamless concentric ocean grid mesh.
// Vertex positions store normalized grid coordinates in [-1, 1]; the GPU vertex shader expands
// inner rings smoothly around the camera and stretches outer rings cleanly to camera.farClipPlane.
// C# 7.3 / Unity 2022.3.9f1.
using UnityEngine;

public static class OceanMeshBuilder
{
    public static int GridResolutionForQuality(int quality)
    {
        if (quality <= WutheringTidesConfig.QualityFast) return 48;    // 2,401 verts / 4,608 tris
        if (quality == WutheringTidesConfig.QualityUltra) return 160; // Stereo surface, no screen-space pass
        if (quality >= WutheringTidesConfig.QualityHigh) return 112;  // 12,769 verts / 25,088 tris
        return 76;                                                    // 5,929 verts / 11,552 tris
    }

    // Mirrors Ocean.shader ExpandRingRadius(r, altScale, horizonRadius) for CPU tests & spacing checks.
    public static float EvaluateRingRadius(float r, float altScale, float horizonRadius)
    {
        r = Mathf.Clamp01(r);
        float innerMax = 3600f * altScale;
        if (r <= 0.74f)
        {
            float u = r / 0.74f;
            float u2 = u * u;
            float u5 = u2 * u2 * u;
            return (160f * u + 240f * u2 + 3200f * u5) * altScale;
        }
        float v = (r - 0.74f) / 0.26f;
        float span = Mathf.Max(0f, horizonRadius - innerMax);
        return innerMax + span * (0.06f * v + 0.94f * v * v * v);
    }

    public static Mesh BuildGrid(int segments)
    {
        segments = Mathf.Clamp(segments, 16, 160);
        int row = segments + 1;
        int vertCount = row * row;
        int triCount = segments * segments * 2;

        var verts = new Vector3[vertCount];
        var tris = new int[triCount * 3];

        float invSeg = 2f / segments;
        int vi = 0;
        for (int z = 0; z < row; z++)
        {
            float gz = -1f + z * invSeg;
            for (int x = 0; x < row; x++)
            {
                float gx = -1f + x * invSeg;
                verts[vi++] = new Vector3(gx, 0f, gz);
            }
        }

        int ti = 0;
        for (int z = 0; z < segments; z++)
        {
            int r0 = z * row;
            int r1 = r0 + row;
            for (int x = 0; x < segments; x++)
            {
                int i00 = r0 + x;
                int i10 = i00 + 1;
                int i01 = r1 + x;
                int i11 = i01 + 1;

                // Alternate diagonal orientation symmetrically around center to eliminate directional bias
                bool flip = ((x < segments / 2) ^ (z < segments / 2));
                if (!flip)
                {
                    tris[ti++] = i00;
                    tris[ti++] = i01;
                    tris[ti++] = i11;
                    tris[ti++] = i00;
                    tris[ti++] = i11;
                    tris[ti++] = i10;
                }
                else
                {
                    tris[ti++] = i00;
                    tris[ti++] = i01;
                    tris[ti++] = i10;
                    tris[ti++] = i10;
                    tris[ti++] = i01;
                    tris[ti++] = i11;
                }
            }
        }

        var mesh = new Mesh();
        mesh.name = "WT_OceanGrid_" + segments;
        mesh.vertices = verts;
        mesh.triangles = tris;
        // Large static bounds prevent frustum culling after vertex-shader horizon expansion
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(1400000f, 6000f, 1400000f));
        mesh.UploadMeshData(true);
        return mesh;
    }
}
