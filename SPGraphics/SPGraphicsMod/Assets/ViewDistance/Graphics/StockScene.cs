using System;
using System.Reflection;
using SgModUi;
using UnityEngine;

// Resolve game types once. The mod does not hold a reference to the previous
// level or assume that the scene's local water plane is at world Y=0.
internal sealed class StockScene
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    readonly PropertyInfo world, origin, level, environment, sky, direction, daylight, visibility;
    readonly FieldInfo waterInstance,specular;
    Component water;
    Color original,applied;
    float nextWater;
    bool ownsWater,waterFailed;
    internal bool WaterActive {get{return ownsWater && water;}}

    internal StockScene()
    {
        var w=GameUi.FindType("Assets.Game.GameWorld");
        var e=GameUi.FindType("Assets.Game.EnvironmentManager");
        var t=GameUi.FindType("TOD_Sky");
        var surface=GameUi.FindType("TasharenWater");
        waterInstance=surface?.GetField("instance",All);
        specular=surface?.GetField("mSpecular",All);
        world=w?.GetProperty("Instance",All);
        origin=w?.GetProperty("FloatingOriginOffset",All);
        level=w?.GetProperty("SeaLevel",All);
        environment=e?.GetProperty("Instance",All);
        sky=e?.GetProperty("SkyScript",All);
        direction=t?.GetProperty("LightDirection",All);
        daylight=t?.GetProperty("LerpValue",All);
        visibility=t?.GetProperty("SunVisibility",All);
    }

    // The stock renderer writes its own specular input during every render.
    // Preserve that ownership, including the game's streaming-water override.
    // A competing writer keeps its change until the next renderer or pack.
    internal void ApplyWater(SPGContentPack content,bool provided)
    {
        if(content==null || !content.water || provided)
        {
            if(!ReferenceEquals(water,null))ReleaseWater();
            return;
        }
        if(waterFailed || waterInstance==null || specular?.FieldType!=typeof(Color) ||
            Time.unscaledTime<nextWater)return;
        nextWater=Time.unscaledTime+0.5f;
        try
        {
            var target=waterInstance.GetValue(null) as Component;
            var renderer=target?target.GetComponent<Renderer>():null;
            if(!target || !renderer || !renderer.enabled || !target.gameObject.activeInHierarchy)
            {
                if(!ReferenceEquals(water,null))ReleaseWater();
                return;
            }
            if(target==water)
            {
                if(ownsWater && !applied.Equals((Color)specular.GetValue(target)))ownsWater=false;
                return;
            }
            ReleaseWater();
            water=target;
            original=(Color)specular.GetValue(water);
            applied=SPGContentPack.Tint(content.waterSpecular);
            applied.a=original.a;
            specular.SetValue(water,applied);
            ownsWater=true;
        }
        catch(Exception e)
        {
            waterFailed=true;
            Debug.LogWarning("[SPGraphics] Water finish unavailable. "+e.Message);
        }
    }
    internal void ReleaseWater()
    {
        try
        {
            if(ownsWater && water && applied.Equals((Color)specular.GetValue(water)))
                specular.SetValue(water,original);
        }
        finally {ownsWater=false;water=null;nextWater=0;}
    }

    internal Func<Vector3,bool,Color> Atmosphere(out Color radiance)
    {
        var e=environment?.GetValue(null,null);
        var t=e!=null ? sky?.GetValue(e,null) as UnityEngine.Object : null;
        if(!t)throw new InvalidOperationException("Sky unavailable");
        var type=t.GetType();
        radiance=((Color)type.GetProperty("LightColor",All).GetValue(t,null)).linear*
            (float)type.GetProperty("LightIntensity",All).GetValue(t,null);
        return (Func<Vector3,bool,Color>)Delegate.CreateDelegate(typeof(Func<Vector3,bool,Color>),t,"SampleAtmosphere");
    }

    internal bool ReadOrigin(out Vector3 offset)
    {
        offset=Vector3.zero;
        var w=world?.GetValue(null,null);
        if(w==null || origin==null)return false;
        offset=(Vector3)origin.GetValue(w,null);
        return true;
    }

    internal bool Read(out Vector3 offset, out float sea, out LightingSun sun)
    {
        offset=Vector3.zero;
        sea=0;
        sun=default(LightingSun);
        var w=world?.GetValue(null,null);
        var e=environment?.GetValue(null,null);
        var t=e!=null ? sky?.GetValue(e,null) as UnityEngine.Object : null;
        if (!t || w==null || origin==null || direction==null || daylight==null) return false;
        offset=(Vector3)origin.GetValue(w,null);
        sea=(float)(level?.GetValue(w,null) ?? 0f)-offset.y;
        var v=(Vector3)direction.GetValue(t,null);
        if(v.sqrMagnitude<0.01f)return false;
        sun.SunDirection=v.normalized;
        sun.Daylight=Mathf.Clamp01((float)daylight.GetValue(t,null));
        sun.SunVisibility=Mathf.Clamp01((float)(visibility?.GetValue(t,null) ?? sun.Daylight));
        return true;
    }
}
