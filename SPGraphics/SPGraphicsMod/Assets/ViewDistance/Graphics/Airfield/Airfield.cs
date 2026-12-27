using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

// The stock airport has its own floating-origin transform. All authored
// fixtures are expressed in metres from its runway datum, not scene origin.
internal sealed partial class Airfield
{
    sealed class Replacement
    {
        internal Renderer renderer;
        internal int slot;
        internal Material original, current;
    }
    readonly List<Replacement> patches=new List<Replacement>();
    readonly List<Light> lights=new List<Light>();
    readonly List<Mesh> meshes=new List<Mesh>();
    GameObject root;
    Material emitters, galvanised;
    Transform site;
    Camera view;
    float lookup;
    bool finish, lamps, unavailable;
    SPGContentPack.Airport layout;
    readonly List<float> levels=new List<float>();
    internal int Materials { get {return patches.Count;} }
    internal MeshRenderer Housing {get;private set;}
    internal int Emitters { get;private set; }
    internal int Lights { get;private set; }
    internal float Power { get;private set; }

    internal void ResetFailure(){failedRays=unavailable=false;}

    internal void Update(SPGraphics owner,Camera camera,Vector3 origin,LightingSun sun,bool pbr,bool lighting,float power)
    {
        if(unavailable)return;
        try
        {
            var config=owner.Content?.airport;
            if(config==null)return;
            Vector3 relative=camera.transform.position+origin-config.datum;
            if((!pbr && !lighting) || relative.sqrMagnitude>config.distance*config.distance)
            {
                if(site || root || lamps || meshes.Count!=0 || patches.Count!=0)Release();
                return;
            }
            if(!site || !root || !site.gameObject.activeInHierarchy || finish!=pbr || lamps!=lighting ||
                (lighting && builtCross!=settings.crossLighting))
            {
                if(root || lamps || meshes.Count!=0 || patches.Count!=0)Release();
                if(Time.realtimeSinceStartup<lookup)return;
                lookup=Time.realtimeSinceStartup+1.5f;
                var go=GameObject.Find(config.root);
                if(!go || !go.transform.Find(config.guard))return;
                var rw=go.transform.Find(config.anchor);
                if(!rw || (rw.position+origin-config.datum).sqrMagnitude>4)return;
                layout=config;
                site=go.transform;
                finish=pbr;lamps=lighting;
                root=new GameObject("SPG Airport") {hideFlags=HideFlags.DontSave};
                root.transform.position=rw.position;
                root.transform.SetParent(site,true);
                if(finish)Bind(owner);
                if(lamps)
                {
                    Build(owner);
                    Camera.onPreCull+=Illuminate;
                }
                Debug.Log("[ViewDistance] "+config.label+" materials="+Materials+" beacons="+Emitters+" spots="+lights.Count);
                lookup=0;
            }
            // LightDirection follows the moon at night. Daylight is derived
            // from solar zenith and remains zero under a high moon.
            float sunUp=Mathf.Min(Mathf.InverseLerp(0.1f,0.95f,sun.Daylight),
                Mathf.InverseLerp(-0.095f,0.11f,sun.SunDirection.y));
            Power=lamps?(1-Mathf.SmoothStep(0,1,sunUp))*power:0;
            Vector3 anchor=root.transform.position;
            SyncAnchor();
            foreach(var b in patches)b.current.SetFloat("_Night",Power);
            if(emitters)emitters.SetFloat("_Night",Power);
            view=camera;
            // Publish the pool before the cockpit decides whether to attach.
            // Pre-cull callbacks can be re-registered in either order.
            if(lamps)Runway((focus?focus.position:camera.transform.position)-anchor);
        }
        catch(Exception e)
        {
            unavailable=true;
            Debug.LogWarning("[ViewDistance] Airport unavailable: "+e);
            Release();
        }
    }

    // A linked water provider can refresh the ray materials in Update,
    // after an origin shift and before our regular LateUpdate.
    Vector3 lastAnchor;
    bool anchored;
    internal void SyncAnchor()
    {
        if(!root)return;
        Vector3 anchor=root.transform.position;
        if(anchored && lastAnchor.Equals(anchor))return;
        foreach(var b in patches)if(b.current)b.current.SetVector("_Anchor",anchor);
        if(galvanised)galvanised.SetVector("_Anchor",anchor);
        lastAnchor=anchor;
        anchored=true;
    }

    // The rendered pose can change after LateUpdate. Ignore reflection and
    // cache cameras so that their position cannot switch the floodlights off.
    void Illuminate(Camera camera)
    {
        if(camera!=view || !root)return;
        Lights=0;
        for(int i=0;i<lights.Count;i++)
        {
            var l=lights[i];
            if(!l)continue;
            float d=(camera.transform.position-l.transform.position).magnitude;
            float amount=Power*(1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(620,1500,d)));
            bool on=amount>0.003f;
            if(l.enabled!=on)l.enabled=on;
            if(on){l.intensity=amount*levels[i]; Lights++;}
        }
        UpdateLighting(camera);
    }

    void Bind(SPGraphics owner)
    {
        if(!owner.airfieldShader || !owner.airfieldShader.isSupported || !owner.paving)return;
        foreach(var r in site.GetComponentsInChildren<MeshRenderer>(true))
        {
            var list=r.sharedMaterials;
            bool changed=false;
            for(int j=0;j<list.Length;j++)
            {
                var src=list[j];
                if(!src)continue;
                string n=src.name.Replace(" (Instance)","");
                SPGContentPack.Rule rule=null;
                foreach(var item in layout.rules)
                    if(item.Matches(n,r.name)){rule=item;break;}
                if(rule==null || rule.role<0)continue;
                var m=new Material(owner.airfieldShader) {name="SPG "+n,hideFlags=HideFlags.HideAndDontSave};
                patches.Add(new Replacement{renderer=r,slot=j,original=src,current=m});
                m.SetFloat("_Finish",rule.role);
                m.SetFloat("_Metallic",rule.metallic);
                m.SetFloat("_Smoothness",rule.smoothness);
                if(rule.role==0)
                {
                    m.SetVector("_RunwayBounds",layout.bounds);
                    m.SetVector("_RunwayWear",layout.wear);
                    m.SetVector("_RunwayEdge",layout.edge);
                    m.SetVector("_RunwayTaxi",layout.taxi);
                    m.SetVector("_RunwayLanes",layout.lanes);
                    m.SetVector("_RunwayEdgeTint",layout.edgeTint);
                    m.SetVector("_RunwayTaxiTint",layout.taxiTint);
                }
                if(rule.role==2)m.SetVector("_GlassTint",layout.glassTint);
                m.SetTexture("_Paving",owner.paving);
                m.SetColor("_Color",src.HasProperty("_Color")?src.color:Color.white);
                if(src.HasProperty("_MainTex") && src.mainTexture)
                {
                    m.mainTexture=src.mainTexture;
                    m.mainTextureScale=src.mainTextureScale;
                    m.mainTextureOffset=src.mainTextureOffset;
                }
                list[j]=m;
                changed=true;
            }
            if(changed)r.sharedMaterials=list;
        }
    }

    void Spot(SPGContentPack.Spot definition)
    {
        var go=new GameObject(definition.name){hideFlags=HideFlags.DontSave};
        go.transform.SetParent(root.transform,false);
        go.transform.localPosition=definition.position;
        go.transform.localRotation=Quaternion.LookRotation(definition.aim-definition.position);
        var l=go.AddComponent<Light>();
        l.type=LightType.Spot;
        l.spotAngle=definition.angle;
        l.innerSpotAngle=definition.inner;
        l.shadows=LightShadows.None;
        l.renderMode=LightRenderMode.ForcePixel;
        l.color=SPGContentPack.Tint(definition.color);
        l.range=definition.range;
        l.enabled=false;
        lights.Add(l);
        levels.Add(builtCross?definition.crossPower:definition.power);
    }
    MeshRenderer Draw(string label,Geometry geometry,Material m,bool glow)
    {
        var go=new GameObject(label){hideFlags=HideFlags.DontSave,layer=20};
        go.transform.SetParent(root.transform,false);
        var mesh=geometry.Finish(label,glow);
        meshes.Add(mesh);
        go.AddComponent<MeshFilter>().sharedMesh=mesh;
        var r=go.AddComponent<MeshRenderer>();
        r.sharedMaterial=m;
        r.shadowCastingMode=ShadowCastingMode.Off;
        r.receiveShadows=false;
        r.lightProbeUsage=LightProbeUsage.Off;
        r.reflectionProbeUsage=ReflectionProbeUsage.Off;
        return r;
    }
    void Build(SPGraphics owner)
    {
        builtCross=settings.crossLighting;
        var glow=new Geometry();
        var metal=new Geometry();
        layout=owner.Content.airport;
        layout.fixtures.Draw(glow,metal,builtCross);
        foreach(var l in layout.fixtures.spots)
            if(!l.cross || builtCross)Spot(l);
        if(glow.Count>0 && owner.beaconShader && owner.beaconShader.isSupported)
        {
            emitters=new Material(owner.beaconShader){hideFlags=HideFlags.HideAndDontSave};
            Draw("SPG airfield lights",glow,emitters,true);
            Emitters=glow.Count/4;
        }
        if(metal.Count>0 && owner.airfieldShader && owner.airfieldShader.isSupported)
        {
            galvanised=new Material(owner.airfieldShader){hideFlags=HideFlags.HideAndDontSave};
            galvanised.SetFloat("_Finish",1);
            galvanised.SetFloat("_Metallic",layout.housingMetallic);
            galvanised.SetFloat("_Smoothness",layout.housingSmoothness);
            galvanised.SetTexture("_Paving",owner.paving);
            Housing=Draw("SPG light housings",metal,galvanised,false);
        }
    }

    public void Release()
    {
        if(lamps)Camera.onPreCull-=Illuminate;
        ReleaseLighting();
        Housing=null;
        lamps=false;
        anchored=false;
        view=null;
        if(root){root.SetActive(false);Object.Destroy(root);}
        foreach(var b in patches)
        {
            if(b.renderer)
            {
                var list=b.renderer.sharedMaterials;
                if(b.slot<list.Length && list[b.slot]==b.current)
                {
                    list[b.slot]=b.original;
                    b.renderer.sharedMaterials=list;
                }
            }
            if(b.current)Object.Destroy(b.current);
        }
        if(emitters)Object.Destroy(emitters);
        if(galvanised)Object.Destroy(galvanised);
        foreach(var mesh in meshes)if(mesh)Object.Destroy(mesh);
        patches.Clear();lights.Clear();levels.Clear();meshes.Clear();layout=null;
        root=null;site=null;emitters=null;galvanised=null;
        Emitters=Lights=0;
        Power=lookup=0;
    }

    internal sealed class Geometry
    {
        readonly List<Vector3> points=new List<Vector3>();
        readonly List<Vector4> coords=new List<Vector4>();
        readonly List<Color> colors=new List<Color>();
        readonly List<int> indices=new List<int>();
        public int Count { get{return points.Count;} }
        void Quad(Vector3 p,Vector3 a,Vector3 b,Color tint,float radius=0,float threshold=0)
        {
            int first=points.Count;
            for(int i=0;i<4;i++)
            {
                int x=i==0 || i==3?-1:1,y=i<2?-1:1;
                points.Add(p+a*x+b*y);
                colors.Add(tint);
                coords.Add(new Vector4(x,y,radius,threshold));
            }
            indices.Add(first); indices.Add(first+1); indices.Add(first+2);
            indices.Add(first); indices.Add(first+2); indices.Add(first+3);
        }
        internal void Bulb(Vector3 p,float radius,Color tint,float threshold=0)
        {
            Quad(p,Vector3.zero,Vector3.zero,tint,radius,threshold);
        }
        internal void Box(Vector3 p,Vector3 size,Color color)
        {
            Box(p,size,color,Quaternion.identity);
        }
        internal void Box(Vector3 p,Vector3 size,Color color,Quaternion rotation)
        {
            var x=rotation*Vector3.right*size.x*0.5f;
            var y=rotation*Vector3.up*size.y*0.5f;
            var z=rotation*Vector3.forward*size.z*0.5f;
            Quad(p+x,y,z,color);Quad(p-x,z,y,color);
            Quad(p+y,z,x,color);Quad(p-y,x,z,color);
            Quad(p+z,x,y,color);Quad(p-z,y,x,color);
        }
        internal Mesh Finish(string label,bool glow)
        {
            var m=new Mesh {name=label,hideFlags=HideFlags.HideAndDontSave};
            m.SetVertices(points);m.SetColors(colors);m.SetUVs(0,coords);m.SetTriangles(indices,0);
            if(!glow)m.RecalculateNormals();
            var b=m.bounds;b.Expand(30);m.bounds=b;
            return m;
        }
    }
}
