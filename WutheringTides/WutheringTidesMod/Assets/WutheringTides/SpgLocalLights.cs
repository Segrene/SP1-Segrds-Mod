using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using Snapshot = System.Tuple<int, float, int, UnityEngine.Light[]>;

// New hosts publish the active emitters. Retain the legacy discovery for
// older hosts only. Never modify a borrowed light, pack or camera.
internal sealed class SpgLocalLights
{
    const int Capacity = 6;
    const string Channel = "Segrene.SPGraphics.LocalLights.v1";
    const float Interval = 0.2f;
    static readonly int CountId = Shader.PropertyToID("_SgLampCount");
    static readonly int PositionId = Shader.PropertyToID("_SgLampPos");
    static readonly int ConeId = Shader.PropertyToID("_SgLampCone");
    static readonly int FluxId = Shader.PropertyToID("_SgLampFlux");
    readonly Vector4[] positions = new Vector4[Capacity];
    readonly Vector4[] cones = new Vector4[Capacity];
    readonly Vector4[] flux = new Vector4[Capacity];
    readonly float[] weights = new float[Capacity + 1];
    readonly Light[] best = new Light[Capacity];
    readonly Plane[] planes = new Plane[6];
    Func<int> status;
    Func<Light[], int> copy;
    Light[] staging;
    internal bool Published { get; private set; }
    internal bool HasPublisher { get { return copy != null; } }
    internal int ActiveCount { get { return snapshot?.Item3 ?? 0; } }
    internal Light Source(int slot) { return best[slot]; }
    float probeAt;
    Snapshot snapshot;
    public int Count { get; private set; }
    internal float Reach { get; private set; }
    // Borrowed by the water renderer to find companion beacons on a ship.
    // A new reference denotes a pool rescan. Entries beyond size are null.
    internal Light[] Pool { get { return snapshot?.Item4; } }
    internal Vector3 Position(int slot) { return positions[slot]; }

    bool Selected()
    {
        if (status == null)
        {
            if (!Application.isPlaying || Time.realtimeSinceStartup < probeAt) return false;
            probeAt = Time.realtimeSinceStartup + 4;
            var provider = SgModUi.GameUi.FindType("SPGraphics");
            var method = provider?.GetMethod("ContentStatusV1", BindingFlags.Public | BindingFlags.Static,
                null, Type.EmptyTypes, null);
            if (method == null || method.ReturnType != typeof(int)) return false;
            var api = provider.GetMethod("CopyLocalLightsV1", BindingFlags.Public | BindingFlags.Static);
            copy = api != null && api.ReturnType == typeof(int) ?
                Delegate.CreateDelegate(typeof(Func<Light[], int>), api, false) as Func<Light[], int> : null;
            // Only a host without the API uses the 1.0/1.1 scene search.
            if (api != null && copy == null) return false;
            status = Delegate.CreateDelegate(typeof(Func<int>), method, false) as Func<int>;
        }
        return status != null && (status() & 4) != 0;
    }

    internal bool Available()
    {
        try { return Selected(); }
        catch (Exception)
        {
            status = null;
            copy = null;
            probeAt = Time.realtimeSinceStartup + 5;
            return false;
        }
    }

    static bool Owned(Light lamp)
    {
        if (!lamp || lamp.renderMode != LightRenderMode.ForcePixel ||
            (lamp.gameObject.hideFlags & HideFlags.DontSaveInBuild) == 0 || !lamp.gameObject.scene.IsValid()) return false;
        var parent = lamp.transform.parent;
        if (lamp.type == LightType.Spot)
            return parent && (parent.name == "SPG Airport" || parent.name == "SPG fixtures") && lamp.name != "SPG bay light";
        if (lamp.type != LightType.Point) return false;
        return parent ? parent.name == "SPG Airport" && lamp.name == "SPG runway spill" :
            lamp.name == "SPG reheat" || lamp.name == "SPG flash";
    }

    static bool Same(Snapshot item, int scene, Light[] data, int count)
    {
        if (item == null || item.Item1 != scene || item.Item3 != count ||
            item.Item4 == null || item.Item4.Length != count) return false;
        for (int i = 0; i < count; i++) if (!ReferenceEquals(item.Item4[i], data[i])) return false;
        return true;
    }

    bool ReadPublished(int scene)
    {
        if (staging == null) staging = new Light[64];
        try
        {
            int n = copy(staging);
            if (n > staging.Length && n <= 4096)
            {
                staging = new Light[n];
                n = copy(staging);
            }
            if (n < 0 || n > staging.Length) return false;
            if (n == 0) { snapshot = null; return true; }
            // Re-read the live list on each bind. Share its immutable membership
            // between the two mods while values on the Unity objects can change.
            if (Published && Same(snapshot, scene, staging, n)) return true;
            var domain = AppDomain.CurrentDomain;
            var recent = (domain.GetData(Channel + ".active") as WeakReference)?.Target as Snapshot;
            if (Same(recent, scene, staging, n)) { snapshot = recent; return true; }
            var lights = new Light[n];
            Array.Copy(staging, lights, n);
            snapshot = Tuple.Create(scene, Time.unscaledTime, n, lights);
            domain.SetData(Channel + ".active", new WeakReference(snapshot));
            return true;
        }
        catch (Exception) { return false; }
        finally { Array.Clear(staging, 0, staging.Length); }
    }

    void DiscoverLegacy()
    {
        // Both mods ship their own assembly. Share only BCL / Unity types and
        // hold no static strong references to scene lights once both detach.
        // Refresh in unscaled time. SPG creates flash slots on first use.
        float now = Time.unscaledTime;
        int scene = SceneManager.GetActiveScene().handle;
        if (Published) snapshot = null;
        Published = false;
        if (Fresh(snapshot, scene, now)) return;
        var domain = AppDomain.CurrentDomain;
        var weak = domain.GetData(Channel) as WeakReference;
        var recent = weak?.Target as Snapshot;
        if (Fresh(recent, scene, now)) { snapshot = recent; return; }
        // Include inactive pool members and DontSave objects. Drop unrelated scene assets.
        var found = Resources.FindObjectsOfTypeAll<Light>();
        int size = 0;
        foreach (var lamp in found)
            if (Owned(lamp)) found[size++] = lamp;
        Array.Clear(found, size, found.Length - size);
        snapshot = new Snapshot(scene, now, size, found);
        domain.SetData(Channel, new WeakReference(snapshot));
    }

    static bool Fresh(Snapshot value, int scene, float now)
    {
        return value != null && value.Item1 == scene && value.Item4 != null && value.Item3 >= 0 &&
            value.Item3 <= value.Item4.Length && now >= value.Item2 && now - value.Item2 < Interval;
    }

    public void Clear(Material material)
    {
        if (material) material.SetInt(CountId, 0);
        Count = 0;
        Reach = 0;
        snapshot = null;
        Published = false;
        Array.Clear(best, 0, Capacity);
    }

    public void Bind(Material material, Camera camera, float gain, bool ocean, float seaLevel)
    {
        try
        {
            if (!material || !(gain > 0) || !camera || camera.stereoEnabled || camera.orthographic || !Selected())
            {
                if (Count != 0 || snapshot != null || Published) Clear(material);
                return;
            }
            if (HasPublisher)
            {
                // A failed or unavailable publisher may be shutting down. Never
                // rediscover its old lights or retain its previous membership.
                if (!ReadPublished(SceneManager.GetActiveScene().handle)) { Clear(material); return; }
                Published = true;
            }
            else DiscoverLegacy();
            var eye = camera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            Array.Clear(weights, 0, weights.Length);
            Array.Clear(best, 0, Capacity);
            for (int i = 0; i < ActiveCount; i++)
            {
                var lamp = snapshot.Item4[i];
                if (!lamp || !lamp.isActiveAndEnabled || lamp.cullingMask == 0 ||
                    !(lamp.intensity > 0.001f && lamp.intensity < 10000) || !(lamp.range > 0.1f && lamp.range < 2000)) continue;
                // Keep enclosed carrier bay lighting in photos, outside the
                // sea and mist selection as in the original airfield path.
                if (Published && lamp.name == "SPG bay light") continue;
                var pos = lamp.transform.position;
                float radius = lamp.range;
                // Distant mirror images can be seen beyond the diffuse light's radius.
                float reach = ocean ? radius * 4 : radius;
                if (ocean && (pos.y <= seaLevel || pos.y - seaLevel >= reach)) continue;
                float distance = (pos - eye).sqrMagnitude;
                if (!(distance < 1500 * 1500) ||
                    !GeometryUtility.TestPlanesAABB(planes, new Bounds(pos, Vector3.one * (2 * reach)))) continue;
                float score = lamp.intensity * lamp.color.maxColorComponent * radius * radius / (distance + radius * radius);
                if (!(score > weights[Capacity])) continue;
                int slot = Capacity;
                while (slot > 0 && score > weights[slot - 1])
                {
                    weights[slot] = weights[slot - 1];
                    if (slot < Capacity) best[slot] = best[slot - 1];
                    slot--;
                }
                if (slot < Capacity) best[slot] = lamp;
                weights[slot] = score;
            }
            Count = 0;
            Reach = 0;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            for (int i = 0; i < Capacity && best[i]; i++)
            {
                var lamp = best[i];
                var p = lamp.transform.position - eye;
                float r = lamp.range;
                var dir = lamp.transform.forward;
                bool spot = lamp.type == LightType.Spot;
                float outer = spot ? Mathf.Cos(lamp.spotAngle * Mathf.Deg2Rad * 0.5f) : -2f;
                float inner = spot ? Mathf.Cos(lamp.innerSpotAngle * Mathf.Deg2Rad * 0.5f) : -1f;
                var color = linear ? lamp.color.linear : lamp.color;
                // Fade the weakest contender at the selection boundary to avoid popping.
                float blend = Mathf.Clamp(4 * (1 - weights[Capacity] / weights[i]), 0.18f, 1f);
                float distance = p.magnitude;
                Reach = Mathf.Max(Reach, distance + r * 4f);
                float fade = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(700, 1500, distance));
                color *= Mathf.Min(32, lamp.intensity) * gain * blend * fade;
                positions[i] = new Vector4(p.x, p.y, p.z, r);
                cones[i] = new Vector4(dir.x, dir.y, dir.z, outer);
                flux[i] = new Vector4(color.r, color.g, color.b, 1 / Mathf.Max(0.001f, inner - outer));
                Count++;
            }
            material.SetInt(CountId, Count);
            if (Count == 0) return;
            material.SetVectorArray(PositionId, positions);
            material.SetVectorArray(ConeId, cones);
            material.SetVectorArray(FluxId, flux);
        }
        catch (Exception)
        {
            // A disappearing or incompatible optional provider must not stop the renderer.
            Clear(material);
            status = null;
            copy = null;
            probeAt = Time.realtimeSinceStartup + 5;
        }
    }
}
