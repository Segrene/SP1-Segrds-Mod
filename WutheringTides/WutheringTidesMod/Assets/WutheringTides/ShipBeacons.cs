using System;
using System.Collections.Generic;
using UnityEngine;

// SPGraphics 1.0 draws navigation lights as additive billboards. They have
// no Light component and do not appear in an opaque SSR or DXR source.
// Accept only the known, readable quad layout. Never duplicate the mesh.
internal sealed class ShipBeacons
{
    const int Limit = 8;
    static readonly int CountId = Shader.PropertyToID("_WTBeaconCount");
    static readonly int Places = Shader.PropertyToID("_WTBeaconPos");
    static readonly int Colours = Shader.PropertyToID("_WTBeaconLight");
    static readonly int Night = Shader.PropertyToID("_Night");
    static readonly int Naval = Shader.PropertyToID("_Naval");

    sealed class Group
    {
        internal MeshRenderer Renderer;
        internal Material Material;
        internal Mesh Mesh;
        internal readonly List<Vector3> Points = new List<Vector3>();
        internal readonly List<Color> Tints = new List<Color>();
        internal readonly List<Vector4> Corners = new List<Vector4>();

        internal bool Read(MeshRenderer renderer, Material mat)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = filter ? filter.sharedMesh : null;
            if (!mesh || !mesh.isReadable || mesh.name != "SPG guidance" || mesh.vertexCount < 4 ||
                mesh.vertexCount > 8192 || (mesh.vertexCount & 3) != 0) return false;
            mesh.GetVertices(Points);
            mesh.GetColors(Tints);
            mesh.GetUVs(0, Corners);
            if (Points.Count != Tints.Count || Points.Count != Corners.Count) return false;
            for (int i = 0; i < Points.Count; i += 4)
                if (Points[i] != Points[i+1] || Points[i] != Points[i+2] || Points[i] != Points[i+3] ||
                    !(Corners[i].z > 0 && Corners[i].z < 16) || Corners[i].x != -1 || Corners[i+2].x != 1)
                    return false;
            Renderer = renderer;
            Material = mat;
            Mesh = mesh;
            return true;
        }
    }

    Light[] known;
    readonly List<Group> ships = new List<Group>();
    readonly float[] scores = new float[Limit+1];
    readonly Vector4[] points = new Vector4[Limit], energy = new Vector4[Limit];
    public int Count { get; private set; }
    internal float Reach { get; private set; }

    // A downlight may also have a visible bulb. Reflect the bulb once but
    // retain the cone's diffuse contribution to whitecaps at that location.
    internal int MatchedSpots(SpgLocalLights lamps)
    {
        int mask = 0;
        for (int i = 0; i < lamps.Count; i++)
            for (int j = 0; j < Count; j++)
                if ((lamps.Position(i) - (Vector3)points[j]).sqrMagnitude < 0.01f)
                {
                    mask |= 1 << i;
                    break;
                }
        return mask;
    }

    void Refresh(Light[] pool)
    {
        if (known == pool) return;
        known = pool;
        ships.RemoveAll(g => !g.Renderer || !g.Material || !g.Mesh || g.Renderer.sharedMaterial != g.Material);
        foreach (var lamp in pool)
        {
            if (!lamp) continue;
            var frame = lamp.transform.parent;
            if (!frame || frame.name != "SPG fixtures") continue;
            var child = frame.Find("SPG guidance");
            if (!child || (child.gameObject.hideFlags & HideFlags.DontSaveInBuild) == 0) continue;
            var renderer = child.GetComponent<MeshRenderer>();
            if (!renderer) continue;
            bool found = false;
            foreach (var ship in ships) if (ship.Renderer == renderer) { found = true; break; }
            if (found) continue;
            var mat = renderer.sharedMaterial;
            if (!mat || !mat.shader || mat.shader.name != "Hidden/SPGraphics/Beacon" ||
                mat.GetFloat(Naval) < 0.5f) continue;
            var group = new Group();
            if (group.Read(renderer, mat)) ships.Add(group);
        }
    }

    public void Clear(Material material)
    {
        if (Count > 0 && material) material.SetInt(CountId, 0);
        Count = 0;
        Reach = 0;
        known = null;
        ships.Clear();
    }

    public void Bind(Material material, Camera cam, Light[] pool, float seaY, float gain)
    {
        if (!material || pool == null || !cam || cam.transform.position.y <= seaY || !(gain > 0))
        {
            if (known != null) Clear(material);
            return;
        }
        try
        {
            Refresh(pool);
            Array.Clear(scores, 0, scores.Length);
            Vector3 eye = cam.transform.position;
            Matrix4x4 view = cam.projectionMatrix * cam.worldToCameraMatrix;
            foreach (Group ship in ships)
            {
                if (!ship.Renderer || !ship.Renderer.enabled || ship.Renderer.forceRenderingOff ||
                    !ship.Renderer.gameObject.activeInHierarchy || !ship.Material || !ship.Mesh ||
                    (cam.cullingMask & (1 << ship.Renderer.gameObject.layer)) == 0) continue;
                float night = ship.Material.GetFloat(Night);
                if (!(night > 0.001f) || (ship.Renderer.transform.position-eye).sqrMagnitude > 1250*1250) continue;
                Matrix4x4 model = ship.Renderer.localToWorldMatrix;
                Vector3 observer = ship.Renderer.worldToLocalMatrix.MultiplyPoint3x4(eye);
                for (int i = 0; i < ship.Points.Count; i += 4)
                {
                    var pos = ship.Points[i];
                    var bulb = ship.Corners[i];
                    // Do not turn directional approach indicators into omnidirectional signals.
                    if (Mathf.Abs(bulb.w) > 0.5f) continue;
                    float side = pos.x * (observer.x - pos.x);
                    if (side < 0 && Mathf.Abs(pos.x) > 1f) continue;
                    Vector3 world = model.MultiplyPoint3x4(pos);
                    Vector3 delta = world - eye;
                    float h = world.y - seaY;
                    if (!(h > 0.1f && h < 100f) || delta.sqrMagnitude > 900*900) continue;
                    Vector4 mirrored = view * new Vector4(world.x, world.y - 2*h, world.z, 1);
                    if (mirrored.w < 0.5f) continue;
                    float edge = Mathf.Max(Mathf.Abs(mirrored.x), Mathf.Abs(mirrored.y)) / mirrored.w;
                    if (!(edge < 1.45f)) continue;
                    float fade = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1f,1.45f,edge));
                    fade *= 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(360f,900f,delta.magnitude));
                    var tint = ship.Tints[i];
                    float score = bulb.z * fade * tint.maxColorComponent * night / (80f + delta.sqrMagnitude);
                    if (!(score > scores[Limit])) continue;
                    int slot = Limit;
                    while (slot > 0 && score > scores[slot-1])
                    {
                        scores[slot] = scores[slot-1];
                        if (slot < Limit) { points[slot] = points[slot-1]; energy[slot] = energy[slot-1]; }
                        slot--;
                    }
                    scores[slot] = score;
                    if (slot == Limit) continue;
                    points[slot] = new Vector4(delta.x, delta.y, delta.z, bulb.z);
                    energy[slot] = (Vector4)(tint * (gain * Mathf.Min(4,night) * fade));
                }
            }
            Count = 0;
            Reach = 0;
            while (Count < Limit && scores[Count] > 0)
            {
                energy[Count] *= Mathf.Clamp(5*(1-scores[Limit]/scores[Count]), 0.2f, 1f);
                Reach = Mathf.Max(Reach, ((Vector3)points[Count]).magnitude + 600f);
                Count++;
            }
            material.SetInt(CountId, Count);
            if (Count == 0) return;
            material.SetVectorArray(Places, points);
            material.SetVectorArray(Colours, energy);
        }
        catch (Exception) { Clear(material); }
    }
}
