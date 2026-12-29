using System;
using System.Reflection;
using SgModUi;
using UnityEngine;

// A read-only WorldWonders client. Positions come from the final viewing
// camera in SP metres, not from the aircraft or a rebased scene transform.
public sealed class RegionalWeather
{
    const int East = 18700, North = 31000;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly int Region = Shader.PropertyToID("_WWRegion");
    static readonly int RegionEye = Shader.PropertyToID("_WWRegionEye");

    // WW east, north, full-strength radius and outer radius, in metres.
    // Disjoint outer discs allow a single small uniform packet per eye pair.
    static readonly Vector4[] Zones = {
        new Vector4(0,167000,55000,90000),        // Star Pass
        new Vector4(-123500,2700,27000,40000),    // eastern Vesper isle
        new Vector4(137000,-7180,24000,42000),    // Maris 09/27
        new Vector4(0,-222000,38000,62000),       // lava lake
        new Vector4(-60700,-11000,15000,20000)    // Caldera
    };

    delegate bool NavigationV1(object level, out string map, out string grid, out int x, out int z,
        out int extent, out long revision);
    delegate bool RunwayV1(object level, long revision, int index, out string id, out string name,
        out Vector3 start, out Vector3 end, out float width, out string surface);

    NavigationV1 navigation;
    RunwayV1 runway;
    PropertyInfo currentLevel, game, map, mapId, environment, sky, sunlight;
    float retryAt, daylight;
    bool valid;

    static Type FindMap()
    {
        Type found = null;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            Type api;
            try { api = assembly.GetType("WorldWonders.NavigationApi", false); }
            catch (Exception) { continue; }
            if (api == null) continue;
            if (found != null && found != api) return null;
            found = api;
        }
        return found;
    }

    bool Bind(Type api, Type levelType, Type gameType, Type environmentType)
    {
        navigation = null;
        const BindingFlags exported = BindingFlags.Static | BindingFlags.Public;
        var nav = api?.GetMethod("TryGetNavigationV1", exported);
        var strip = api?.GetMethod("TryGetRunwayV1", exported);
        if (nav == null || strip == null) return false;
        currentLevel = levelType?.GetProperty("CurrentLevel", Static);
        game = gameType?.GetProperty("Instance", Static);
        map = gameType?.GetProperty("CurrentMap", Instance);
        mapId = map?.PropertyType.GetProperty("MapId", Instance);
        environment = environmentType?.GetProperty("Instance", Static);
        sky = environmentType?.GetProperty("SkyScript", Instance);
        sunlight = sky?.PropertyType.GetProperty("LerpValue", Instance);
        if (currentLevel == null || game == null || mapId == null || environment == null ||
            sunlight?.PropertyType != typeof(float)) return false;
        runway = Delegate.CreateDelegate(typeof(RunwayV1), strip, false) as RunwayV1;
        if (runway == null) return false;
        navigation = Delegate.CreateDelegate(typeof(NavigationV1), nav, false) as NavigationV1;
        return navigation != null;
    }

    static bool Alive(object item)
    {
        return item != null && (!(item is UnityEngine.Object obj) || obj != null);
    }

    bool Current()
    {
        object level = currentLevel.GetValue(null, null);
        if (!Alive(level) || !navigation(level, out string id, out string grid, out int x, out int z,
            out int extent, out long generation) || id != "DefaultMap" || grid != "WW-NEEDLE-1" ||
            x != East || z != North || extent != 323000 || generation <= 0) return false;
        object host = game.GetValue(null, null);
        var active = Alive(host) ? map.GetValue(host, null) : null;
        if (!Alive(active) || mapId.GetValue(active, null) as string != id) return false;

        // Earlier island-only maps also use WW-NEEDLE-1. Confirm the coastal
        // revision and its location instead of comparing a mod version string.
        if (!runway(level, generation, 1, out string key, out _, out Vector3 start, out Vector3 end,
            out _, out _) || key != "maris-09-27" || start != new Vector3(East+135200,8,North-7180) ||
            end != new Vector3(East+138800,8,North-7180)) return false;

        object manager = environment.GetValue(null, null);
        var dome = Alive(manager) ? sky.GetValue(manager, null) : null;
        if (!Alive(dome)) return false;
        // The scene's directional light can represent the moon at night.
        daylight = (float)sunlight.GetValue(dome, null);
        return daylight >= 0 && daylight <= 1;
    }

    // Called by the flight renderer before it decides whether to keep the
    // volume attached. A clear preset may have no other volume to draw.
    public bool Refresh(bool enabled, Vector3 eye)
    {
        valid = false;
        if (!enabled) return false;
        try
        {
            if (navigation == null)
            {
                if (Time.unscaledTime < retryAt) return false;
                retryAt = Time.unscaledTime + 3;
                Type api = FindMap();
                if (api == null || !Bind(api, GameUi.FindType("Assets.Scripts.Levels.LevelBase"),
                    GameUi.FindType("Assets.Game.Game"), GameUi.FindType("Assets.Game.EnvironmentManager"))) return false;
            }
            valid = Current();
        }
        catch (Exception)
        {
            // A broken optional provider must not detach the weather renderer.
            navigation = null;
            retryAt = Time.unscaledTime + 3;
        }
        return Covers(eye);
    }

    internal bool MapActive { get { return valid; } }
    internal bool Covers(Vector3 eye) { return valid && Select(eye, out _, out _) != 0; }

    int Select(Vector3 eye, out Vector3 local, out float weight)
    {
        local = Vector3.zero;
        weight = 0;
        if (!(eye.y > -10 && eye.y < 60000)) return 0;
        for (int i = 0; i < Zones.Length; i++)
        {
            Vector4 zone = Zones[i];
            Vector3 relative = new Vector3(eye.x-East-zone.x, eye.y, eye.z-North-zone.y);
            float distance2 = relative.x*relative.x + relative.z*relative.z;
            if (!(distance2 < zone.w*zone.w)) continue;
            float fade = 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(zone.z,zone.w,Mathf.Sqrt(distance2)));
            fade *= Mathf.SmoothStep(0,1,Mathf.InverseLerp(-10,0,eye.y));
            if (i == 0)
            {
                fade *= 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.02f,0.55f,daylight));
                fade *= 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(35000,60000,eye.y));
            }
            else fade *= 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(18000,30000,eye.y));
            if (fade < 0.0001f) return 0;
            weight = fade;
            local = relative * 0.001f;
            return i+1;
        }
        return 0;
    }

    public void Clear(Material material)
    {
        // Clear only the draw. Refresh owns map validity, including when a
        // second camera pose crosses the boundary during the same frame.
        if (!material) return;
        material.SetVector(Region, Vector4.zero);
        material.SetVector(RegionEye, Vector4.zero);
    }

    // SetView may run again after a camera cut. Recompute the final eye
    // without reusing a local position from a different floating origin.
    public bool Apply(Material material, Vector3 eye)
    {
        Vector4 field = Vector4.zero, offset = Vector4.zero;
        if (valid)
        {
            int id = Select(eye, out Vector3 local, out float weight);
            if (id != 0)
            {
                field = new Vector4(id, weight, daylight, Time.time);
                offset = new Vector4(local.x, local.y, local.z, QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
            }
        }
        material.SetVector(Region, field);
        material.SetVector(RegionEye, offset);
        return field.x != 0;
    }
}
