using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using SgModUi;
using Object=UnityEngine.Object;

// Bind only the local aircraft's opaque palette. Keep decals, transparency,
// glass, effects and non-standard paint shaders on their original path.
internal sealed class AirframeFinish
{
    struct Slot { public Renderer r; public int index; public Material prior, replacement; }
    sealed class Wheel
    {
        public Component source;
        public Func<bool> grounded;
        public float radius;
    }
    readonly Dictionary<Material,Material> paints=new Dictionary<Material,Material>();
    readonly List<Slot> slots=new List<Slot>();
    readonly List<Wheel> wheels=new List<Wheel>();
    readonly List<Material> materials=new List<Material>();
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    PropertyInfo current,player,children,center;
    Type wheelType;
    FieldInfo contact;
    Transform root;
    Material shade;
    Mesh quad;
    bool finish,disabled;
    float next;
    internal Transform Focus {get;private set;}
    internal Transform Root {get{return root;}}
    internal int Parts {get{return slots.Count;}}
    internal int Contacts {get;private set;}
    internal Dictionary<Material,Material>.ValueCollection Paints {get{return paints.Values;}}

    // XR needs the mesh root without activating desktop paint or contact effects.
    internal Transform PlayerRoot(out Object craft)
    {
        if(current==null)
        {
            var level=GameUi.FindType("Assets.Scripts.Levels.LevelBase");
            current=level?.GetProperty("CurrentLevel",Flags);
            player=level?.GetProperty("PlayerControlledAircraft",Flags);
            var aircraft=GameUi.FindType("Assets.Scripts.Parts.AircraftScript");
            children=aircraft?.GetProperty("Children",Flags);
            center=aircraft?.GetProperty("OrientedCenterOfMassRigidBodies",Flags);
            wheelType=GameUi.FindType("WheelColliderSource");
            contact=wheelType?.GetField("_raycastHit",Flags);
        }
        var levelNow=current?.GetValue(null,null) as Object;
        craft=levelNow?player?.GetValue(levelNow,null) as Object:null;
        return craft?children?.GetValue(craft,null) as Transform:null;
    }

    internal void ResetFailure(){disabled=false;}

    internal void Update(SPGraphics host,bool paint)
    {
        if(disabled)return;
        try
        {
            var profile=host.Content?.aircraft;
            if(profile==null && host.Content?.airport==null && (host.Content==null || host.Content.sites.Length==0))
                return;
            paint&=profile!=null;
            if(!root || finish!=paint || Time.realtimeSinceStartup>=next)
            {
                var target=PlayerRoot(out var craft);
                if(!target){Release();return;}
                if(target!=root || paint!=finish)
                {
                    Release();
                    root=target;
                    finish=paint;
                    if(profile!=null)BindWheels();
                }
                Focus=center.GetValue(craft,null) as Transform;
                if(paint && host.aircraftPaint && host.aircraftPaint.isSupported && slots.Count==0)
                    BindPaint(host.aircraftPaint,profile);
                next=Time.realtimeSinceStartup+0.8f;
            }
            foreach(var pair in paints)
            {
                if(!pair.Key)continue;
                var m=pair.Value;
                if(m.mainTexture!=pair.Key.mainTexture)m.mainTexture=pair.Key.mainTexture;
                var scale=pair.Key.mainTextureScale;
                var offset=pair.Key.mainTextureOffset;
                if(m.mainTextureScale!=scale)m.mainTextureScale=scale;
                if(m.mainTextureOffset!=offset)m.mainTextureOffset=offset;
                var metal=pair.Key.GetTexture("_MetallicGlossMap");
                if(m.GetTexture("_MetallicGlossMap")!=metal)m.SetTexture("_MetallicGlossMap",metal);
            }
            Contacts=0;
        }
        catch(Exception ex) { Fail(ex); }
    }

    // Wait until the current frame's airfield meshes have been built or removed.
    internal void UpdateContacts(SPGraphics host,Camera camera,StockSites sites)
    {
        if(disabled || !Focus || !host.wheelShade || !host.wheelShade.isSupported ||
            (Focus.position-camera.transform.position).sqrMagnitude>=320*320)return;
        try
        {
            var profile=host.Content?.aircraft;
            if(profile!=null)DrawContacts(host.wheelShade,camera,profile.contactSize,sites);
        }
        catch(Exception ex) { Fail(ex); }
    }

    void Fail(Exception ex)
    {
        disabled=true;
        Release();
        Debug.LogWarning("[ViewDistance] Aircraft finish disabled: "+ex);
    }

    void BindPaint(Shader shader,SPGContentPack.AircraftProfile profile)
    {
        foreach(var r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            r.GetSharedMaterials(materials);
            bool changed=false;
            for(int i=0;i<materials.Count;i++)
            {
                var src=materials[i];
                if(!src || !src.shader || src.shader.name!=profile.paintShader || src.renderQueue>2500 ||
                    !src.HasProperty("_MetallicGlossMap"))continue;
                var paint=src.mainTexture;
                var metal=src.GetTexture("_MetallicGlossMap");
                if(!paint || !metal || paint.width!=profile.palette || paint.height!=profile.palette ||
                    metal.width!=profile.palette || metal.height!=profile.palette)continue;
                Material m;
                if(!paints.TryGetValue(src,out m))
                {
                    m=new Material(shader){name="SPG paint",hideFlags=HideFlags.HideAndDontSave};
                    m.mainTexture=paint;
                    m.SetColor("_Color",SPGContentPack.Tint(profile.tint));
                    m.SetVector("_PaintGloss",profile.gloss);
                    m.SetTexture("_MetallicGlossMap",metal);
                    paints.Add(src,m);
                }
                slots.Add(new Slot{r=r,index=i,prior=src,replacement=m});
                materials[i]=m;
                changed=true;
            }
            if(changed)r.SetSharedMaterials(materials);
        }
        materials.Clear();
    }

    void BindWheels()
    {
        if(contact==null)return;
        var check=wheelType.GetProperty("IsGrounded",Flags)?.GetGetMethod(true);
        var radius=wheelType.GetField("WheelRadius",Flags);
        if(check==null || radius==null)return;
        foreach(var w in root.GetComponentsInChildren(wheelType,true))
        {
            wheels.Add(new Wheel{source=w,grounded=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),w,check),
                radius=Mathf.Clamp((float)radius.GetValue(w),0.10f,2.5f)});
        }
    }

    void DrawContacts(Shader shader,Camera cam,Vector3 size,StockSites sites)
    {
        foreach(var w in wheels)
        {
            if(!w.source || !w.source.gameObject.activeInHierarchy || !w.grounded())continue;
            var hit=(RaycastHit)contact.GetValue(w.source);
            var t=w.source.transform;
            if(hit.normal.sqrMagnitude<0.5f || (hit.point-t.position).sqrMagnitude>100)continue;
            var along=Vector3.Cross(t.right,hit.normal);
            if(along.sqrMagnitude<0.0001f)continue;
            if(!quad)
            {
                shade=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
                quad=new Mesh{name="SPG tire contact",hideFlags=HideFlags.HideAndDontSave};
                quad.vertices=new[]{new Vector3(-1,0,-1),new Vector3(-1,0,1),new Vector3(1,0,1),new Vector3(1,0,-1)};
                quad.triangles=new[]{0,1,2,0,2,3};
                quad.RecalculateBounds();
            }
            var matrix=Matrix4x4.TRS(sites.ContactPoint(hit)+hit.normal*0.012f,Quaternion.LookRotation(along,hit.normal),
                size*w.radius);
            Graphics.DrawMesh(quad,matrix,shade,20,cam,0,null,ShadowCastingMode.Off,false,null,LightProbeUsage.Off);
            Contacts++;
        }
    }

    internal void Release()
    {
        foreach(var s in slots)
        {
            if(!s.r)continue;
            s.r.GetSharedMaterials(materials);
            if(s.index<materials.Count && materials[s.index]==s.replacement)
            {
                materials[s.index]=s.prior;
                s.r.SetSharedMaterials(materials);
            }
        }
        slots.Clear();materials.Clear();wheels.Clear();
        foreach(var p in paints)if(p.Value)Object.Destroy(p.Value);
        paints.Clear();
        if(quad)Object.Destroy(quad);
        if(shade)Object.Destroy(shade);
        root=Focus=null;shade=null;quad=null;next=0;Contacts=0;
    }
}
