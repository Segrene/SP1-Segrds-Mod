using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

// Bind data-selected mesh slots and rigid fixtures to stationary or moving
// roots. Airfield owns the independent apron materials and ray atlas.
internal sealed class StockSites
{
    struct Slot { internal Renderer renderer; internal int index; internal Material original, replacement; }
    sealed class Site
    {
        internal Transform host;
        internal GameObject frame;
        internal readonly List<Slot> slots=new List<Slot>();
        // Renderer selectors can assign distinct roles to the same shared source.
        internal readonly Dictionary<(Material,int),Material> finishes=new Dictionary<(Material,int),Material>();
        internal readonly List<Light> lights=new List<Light>();
        internal readonly List<Mesh> meshes=new List<Mesh>();
        internal readonly List<GameObject> mounted=new List<GameObject>();
        internal int bulbs;
        internal bool ship;
        internal SPGContentPack.Site data;
        internal readonly List<float> powers=new List<float>();
        internal Material lamps;
        internal MeshRenderer stockLights;
        internal Light[] bay;
        internal TerrainCollider stripGround;
        internal MeshRenderer strip,housing;
        internal List<Vector3> stripVertices;
    }
    readonly List<Site> all=new List<Site>();
    internal void CollectLights(List<Light> dst)
    {
        foreach(var s in all)
        {
            if(!s.host)continue;
            dst.AddRange(s.lights);
            if(s.bay!=null)dst.AddRange(s.bay);
        }
    }
    readonly HashSet<Transform> seen=new HashSet<Transform>();
    readonly SiteSpotShadows shadows=new SiteSpotShadows();
    SPGraphics owner;
    Transform proximity,loader;
    float next;
    int flags;
    bool failed;
    internal int SurfaceCount {get;private set;}
    internal int NavalCount {get;private set;}
    internal int Emitters {get;private set;}
    internal int LocalLights {get;private set;}
    internal string Status {get{return "structures="+SurfaceCount+" naval="+NavalCount+" bulbs="+Emitters+" local="+LocalLights;}}

    internal void AppendHousings(List<MeshRenderer> list)
    {
        foreach(var site in all)
            if(site.housing)list.Add(site.housing);
    }

    int Role(string name,string obj,string root)
    {
        foreach(var r in owner.Content.materials)
            if(r.Matches(name,obj))return r.exceptRoot==root ? -1 : r.role;
        return -1;
    }

    void SetSurface(Material m,int role,bool vertex)
    {
        m.SetFloat("_Role",role);
        m.SetFloat("_Vertices",vertex?1:0);
        m.SetTexture("_Paving",owner.paving);
        m.SetVector("_FinishValues",owner.Content.finishes[role]);
        if(role==5)m.SetVector("_DeckValues",owner.Content.deck);
    }

    void Finish(Site s)
    {
        if(!owner.structureShader || !owner.structureShader.isSupported)return;
        foreach(var r in s.host.GetComponentsInChildren<Renderer>(true))
        {
            if(!(r is MeshRenderer || r is SkinnedMeshRenderer))continue;
            var materials=r.sharedMaterials;
            bool changed=false;
            for(int i=0;i<materials.Length;i++)
            {
                var m=materials[i];
                if(!m || !m.shader || m.renderQueue>=3000)continue;
                var n=m.name.Replace(" (Instance)","");
                int k=Role(n,r.name,s.host.name);
                if(k<0 || s.ship!=(k==5 || k==6))continue;
                Material target;
                if(!s.finishes.TryGetValue((m,k),out target))
                {
                    target=new Material(owner.structureShader){name="SPG "+n,hideFlags=HideFlags.HideAndDontSave};
                    s.finishes.Add((m,k),target);
                    SetSurface(target,k,m.shader.name==owner.Content.vertexShader);
                    target.SetColor("_Color",m.HasProperty("_Color")?m.color:Color.white);
                    if(m.HasProperty("_MainTex") && m.mainTexture)
                    {
                        target.mainTexture=m.mainTexture;
                        target.mainTextureScale=m.mainTextureScale;
                        target.mainTextureOffset=m.mainTextureOffset;
                    }
                    target.renderQueue=m.renderQueue;
                }
                s.slots.Add(new Slot{renderer=r,index=i,original=m,replacement=target});
                materials[i]=target;changed=true;
            }
            if(changed)r.sharedMaterials=materials;
        }
    }

    static void Node(Site s,Vector3 position,Quaternion rotation)
    {
        var go=s.frame=new GameObject("SPG fixtures"){hideFlags=HideFlags.DontSave};
        go.transform.SetPositionAndRotation(position,rotation);
        go.transform.SetParent(s.host,true);
    }
    static MeshRenderer Draw(Site site,Mesh mesh,Material material,bool receiveShadows=false,Transform anchor=null)
    {
        site.meshes.Add(mesh);
        var go=new GameObject(mesh.name){hideFlags=HideFlags.DontSave,layer=20};
        if(anchor)site.mounted.Add(go);
        go.transform.SetParent(anchor?anchor:site.frame.transform,false);
        go.AddComponent<MeshFilter>().sharedMesh=mesh;
        var r=go.AddComponent<MeshRenderer>();
        r.sharedMaterial=material;
        r.shadowCastingMode=ShadowCastingMode.Off;
        r.receiveShadows=receiveShadows;r.lightProbeUsage=LightProbeUsage.Off;r.reflectionProbeUsage=ReflectionProbeUsage.Off;
        return r;
    }
    static void Mount(Site site,Dictionary<string,Airfield.Geometry> moving)
    {
        // The source transform owns motion and scale. Keep one local mesh per part.
        foreach(var pair in moving)
        {
            var part=site.host.Find(pair.Key);
            if(!part || !part.GetComponent<MeshRenderer>())continue;
            Draw(site,pair.Value.Finish("SPG local guidance",true),site.lamps,false,part);
            site.bulbs+=pair.Value.Count/4;
        }
    }
    static void AddLight(Site s,Vector3 p,Vector3 aim,Color tint,float range,float power,
        float angle,float inner,string label)
    {
        var lamp=Spot(s,label,p,tint,range,angle,inner);
        lamp.transform.localRotation=Quaternion.LookRotation(aim-p);
        s.lights.Add(lamp);
        s.powers.Add(power);
    }
    static Light Spot(Site site,string name,Vector3 p,Color tint,float range,float angle,float inner)
    {
        var lamp=new GameObject(name){hideFlags=HideFlags.DontSave};
        lamp.transform.SetParent(site.frame.transform,false);
        lamp.transform.localPosition=p;
        lamp.transform.localRotation=Quaternion.Euler(90,0,0);
        var l=lamp.AddComponent<Light>();
        l.enabled=false;l.type=LightType.Spot;l.range=range;l.spotAngle=angle;l.innerSpotAngle=inner;
        l.color=tint;l.renderMode=LightRenderMode.ForcePixel;
        // PropWash and the hull share Default. Keep real spots on aircraft,
        // and illuminate the ship itself in its material, once per pixel.
        if(site.ship)l.cullingMask=LayerMask.GetMask("Aircraft","AircraftCollisionOnly","AircraftCollisionNone");
        return l;
    }
    // Per-renderer attachments follow the measured bounds of the loaded mesh.
    // Rows and static meshes are already in the data pack's local frame.
    void Attach(Site s,Airfield.Geometry g)
    {
        var frame=s.frame.transform;
        bool warned=false;
        foreach(var r in s.host.GetComponentsInChildren<MeshRenderer>(true))
        foreach(var rule in owner.Content.attachments)
        {
            if(Array.IndexOf(rule.names,r.name)<0)continue;
            // Authored and mesh-derived lights share the same site budget.
            // Keep pairs intact even when only one slot remains.
            bool pair=rule.rangeScale>0;
            if(!SPGContentPack.CanAttach(g.Count/4,s.lights.Count,pair))
            {
                if(!warned)Debug.LogWarning("[SPGraphics] Site light limit reached. Extra attachments skipped.");
                warned=true;
                continue;
            }
            Vector3 center=frame.InverseTransformPoint(r.bounds.center);
            center.y+=rule.height;
            if(pair)
            {
                float span=r.bounds.extents.y>rule.split?rule.longSpan:rule.shortSpan;
                var side=frame.InverseTransformDirection(r.transform.right);
                for(int i=-1;i<=1;i+=2)
                {
                    var p=center+side*(span*i);
                    var tint=SPGContentPack.Tint(i<0?rule.color:rule.opposite);
                    float range=span*rule.rangeScale;
                    g.Bulb(p,range>17?rule.radius:rule.smallRadius,tint);
                    AddLight(s,p,p+Vector3.down,tint,range,rule.power,rule.angle,rule.inner,"SPG downlight");
                }
            }
            else g.Bulb(center+Vector3.up*r.bounds.extents.y,rule.radius,SPGContentPack.Tint(rule.color));
        }
    }

    static void Interior(Site s)
    {
        var b=s.data.bay;
        s.bay=new Light[4];
        for(int i=0;i<s.bay.Length;i++)
            s.bay[i]=Spot(s,"SPG bay light",Vector3.zero,SPGContentPack.Tint(b.white),b.range,b.angle,b.inner);
        foreach(var m in s.finishes.Values)
        {
            m.SetVector("_BayStart",b.start+s.data.position);
            // Pass unmodified pack values. Match vertex paint in both colour spaces.
            m.SetVector("_BayOuter",b.white);
            m.SetVector("_BayCentre",b.amber);
            m.SetFloat("_BayFloorBounce",b.floorBounce);
            m.SetVector("_BayGrid",new Vector4(b.spacingX,b.spacingZ,b.columns-1,b.rows-1));
            m.SetVector("_BayMin",b.interiorMin);
            m.SetVector("_BayMax",b.interiorMax);
            m.SetVector("_BayStriping",b.striping);
        }
    }

    static int BayLights(Site s,Transform focus,float power)
    {
        var b=s.data.bay;
        var p=focus?s.frame.transform.InverseTransformPoint(focus.position):Vector3.zero;
        bool inside=focus && power>0 && p.y<b.maximum.y && p.y>b.minimum.y &&
            p.x>b.minimum.x && p.x<b.maximum.x && p.z>b.minimum.z && p.z<b.maximum.z;
        int x0=Mathf.FloorToInt((p.x-b.start.x)/b.spacingX),z0=Mathf.FloorToInt((p.z-b.start.z)/b.spacingZ);
        int active=0;
        for(int j=0;j<s.bay.Length;j++)
        {
            var l=s.bay[j];
            int col=x0+(j&1),row=z0+(j>>1);
            if(!inside || col<0 || col>=b.columns || row<0 || row>=b.rows)
            {
                if(l.enabled)l.enabled=false;
                continue;
            }
            var v=b.start+new Vector3(col*b.spacingX,0,row*b.spacingZ);
            float x=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(b.fadeX,b.spacingX,Mathf.Abs(v.x-p.x)));
            float z=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(b.fadeZ,b.spacingZ,Mathf.Abs(v.z-p.z)));
            l.transform.localPosition=v;
            l.color=SPGContentPack.Tint(col==b.columns/2?b.amber:b.white);
            l.intensity=power*b.power*x*z;
            l.enabled=l.intensity>0.006f;
            if(l.enabled)active++;
        }
        return active;
    }

    void Build(Site s,Airfield.Geometry g,Vector3 shift,Transform hull,bool finish,bool lights,
        out Dictionary<string,Airfield.Geometry> moving)
    {
        moving=null;
        var data=s.data;
        if(!string.IsNullOrEmpty(data.guard) && !s.host.Find(data.guard))return;
        if(!string.IsNullOrEmpty(data.rendererGuard))
        {
            var part=s.host.Find(data.rendererGuard);
            if(!part || !part.GetComponent<Renderer>())return;
        }
        if(hull)Node(s,hull.position+hull.rotation*data.position,hull.rotation);
        else Node(s,data.absolute?data.position-shift:s.host.position,Quaternion.Euler(0,data.heading,0));
        if(finish && data.earth!=null)PackedEarth(s,data.earth);
        if(!lights || (data.excludeRadius>0 &&
            (s.host.position+shift-data.exclude).sqrMagnitude<data.excludeRadius*data.excludeRadius))return;
        var metal=new Airfield.Geometry();
        moving=data.fixtures.Draw(g,metal,false);
        foreach(var l in data.fixtures.spots)
            AddLight(s,l.position,l.aim,SPGContentPack.Tint(l.color),l.range,l.power,l.angle,l.inner,l.name);
        if(!hull && data.earth==null)Attach(s,g);
        if(!owner.structureShader || !owner.structureShader.isSupported)return;
        if(metal.Count>0)
        {
            var mat=new Material(owner.structureShader){name="SPG fittings",hideFlags=HideFlags.HideAndDontSave};
            SetSurface(mat,data.housing,true);
            s.finishes.Add((mat,-1),mat);
            s.housing=Draw(s,metal.Finish(s.ship?"SPG overhead racks":"SPG field tripods",false),mat);
        }
        if(data.bay!=null)Interior(s);
    }

    void PackedEarth(Site s,SPGContentPack.Strip data)
    {
        if(!owner.structureShader || !owner.structureShader.isSupported)return;
        // Conform a narrow dirt surface to the
        // stock height field. Never add a collider or alter terrain data.
        Terrain t=null;
        foreach(var candidate in Terrain.activeTerrains)
            if(candidate.name==data.terrain){t=candidate;break;}
        if(!t)return;
        var frame=s.frame.transform;
        var verts=new List<Vector3>();var index=new List<int>();var uv=new List<Vector2>();
        for(int z=0;z<=120;z++)
        for(int x=-3;x<=3;x++)
        {
            float edge=x/3f;
            var p=new Vector3(edge*(data.halfWidth+data.waviness*Mathf.Sin(data.frequency*z)),0,(z-60)*(data.halfLength/60));
            var global=frame.TransformPoint(p);
            p.y=t.SampleHeight(global)+t.transform.position.y-global.y+data.lift;
            if(Mathf.Abs(p.y)>data.maxSlope)return;
            int i=verts.Count;
            verts.Add(p);uv.Add(new Vector2(edge,(z-60)/60f));
            if(z>0 && x>-3)index.AddRange(new[]{i-8,i-1,i,i-8,i,i-7});
        }
        var mesh=new Mesh{name="SPG earth",hideFlags=HideFlags.DontSave};
        mesh.SetVertices(verts);mesh.SetUVs(0,uv);mesh.SetTriangles(index,0);mesh.RecalculateNormals();
        var mat=new Material(owner.structureShader){name="SPG dirt",hideFlags=HideFlags.HideAndDontSave};
        SetSurface(mat,8,false);mat.SetColor("_Color",SPGContentPack.Tint(data.color));
        s.finishes.Add((mat,-1),mat);
        // The strip blends into the terrain. Both sides of its cutout must receive the same shadow.
        s.strip=Draw(s,mesh,mat,true);
        s.stripGround=t.GetComponent<TerrainCollider>();
        s.stripVertices=verts;
    }

    // Intersect the two triangles emitted by PackedEarth at a fixed local Z.
    // Row widths can differ. The diagonal runs from lower left to upper right.
    static float StripHeight(List<Vector3> vertices,Vector3 p)
    {
        float length=vertices[vertices.Count-1].z;
        // Structure.shader clips the ragged perimeter using texture samples.
        // Only lift contacts on the part guaranteed to be opaque for all wear.
        if(length<=0 || Mathf.Abs(p.z)>0.95f*length)return p.y;
        int row=7*Mathf.FloorToInt(60*(1+p.z/length));
        float t=Mathf.InverseLerp(vertices[row].z,vertices[row+7].z,p.z);
        float lower=vertices[row+6].x,upper=vertices[row+13].x;
        if(Mathf.Min(lower,upper)<=0 || Mathf.Abs(p.x)>0.82f*Mathf.Min(lower,upper))return p.y;
        int i=row+Mathf.FloorToInt(3*(1+p.x/Mathf.Lerp(lower,upper,t)));
        var diagonal=Vector3.Lerp(vertices[i],vertices[i+8],t);
        int side=p.x<diagonal.x?i:i+1;
        var edge=Vector3.Lerp(vertices[side],vertices[side+7],t);
        float u=Mathf.InverseLerp(diagonal.x,edge.x,p.x);
        return Mathf.Max(p.y,Mathf.Lerp(diagonal.y,edge.y,u));
    }

    internal Vector3 ContactPoint(RaycastHit hit)
    {
        var point=hit.point;
        var ground=hit.collider as TerrainCollider;
        if(!ground)return point;
        foreach(var s in all)
        {
            var strip=s.strip;
            if(s.stripGround!=ground || !strip || !strip.enabled || strip.forceRenderingOff ||
                !strip.gameObject.activeInHierarchy)continue;
            var frame=strip.transform;
            var local=frame.InverseTransformPoint(point);
            float height=StripHeight(s.stripVertices,local);
            if(height>local.y)point.y=frame.TransformPoint(new Vector3(local.x,height,local.z)).y;
        }
        return point;
    }

    void Visit(Transform root,Vector3 shift,bool ship)
    {
        if(!root || !root.gameObject.activeInHierarchy || seen.Contains(root))return;
        var n=root.name;
        Transform hull=null;
        SPGContentPack.Site data=null;
        foreach(var candidate in owner.Content.sites)
        {
            if(ship)
            {
                if(string.IsNullOrEmpty(candidate.hull))continue;
                hull=root.Find(candidate.hull);
                if(!hull)continue;
            }
            else if(candidate.root!=n)continue;
            data=candidate;
            break;
        }
        if(data==null)return;
        var s=new Site{host=root,ship=ship,data=data};
        seen.Add(root);all.Add(s);
        var g=new Airfield.Geometry();
        bool finish=ship || (flags&1)!=0;
        if(finish)Finish(s);
        Build(s,g,shift,hull,finish,ship || (flags&2)!=0,out var moving);
        if(s.frame && (g.Count>0 || moving!=null) && owner.beaconShader && owner.beaconShader.isSupported)
        {
            s.lamps=new Material(owner.beaconShader){hideFlags=HideFlags.HideAndDontSave};
            s.lamps.SetFloat("_Naval",ship?1:0);
            s.lamps.SetVector("_Approach",data.approach);
            if(g.Count>0)Draw(s,g.Finish("SPG guidance",true),s.lamps);
            s.bulbs=g.Count/4;
            if(moving!=null)Mount(s,moving);
            if(g.Count>0 && !string.IsNullOrEmpty(data.hide))
            {
                // RunwayLightsScript owns the day/night active state. Suppress
                // only the original emissive mesh while replacement lights exist.
                var group=root.Find(data.hide);
                var stock=group?group.GetComponent<MeshRenderer>():null;
                if(stock && !stock.forceRenderingOff)
                {
                    s.stockLights=stock;
                    stock.forceRenderingOff=true;
                }
            }
        }
        Debug.Log("[ViewDistance] Site "+n+" slots="+s.slots.Count+" bulbs="+s.bulbs+" lights="+s.lights.Count);
    }
    internal void ResetFailure(){failed=false;}

    internal void Update(SPGraphics host,Camera cam,Vector3 shift,LightingSun sun,SPGraphics.Options cfg)
    {
        if(failed || host.Content==null || host.Content.sites.Length==0)return;
        try
        {
            int mode=(cfg.airportPbr?1:0)|(cfg.airportLights?2:0)|(cfg.naval?4:0);
            if(flags!=mode)Release();
            flags=mode;owner=host;
            if(flags==0)return;
            if(next<=Time.realtimeSinceStartup)
            {
                next=Time.realtimeSinceStartup+1.4f;
                for(int j=all.Count-1;j>=0;j--)
                {
                    var s=all[j];
                    if(s.host && s.host.gameObject.activeInHierarchy)continue;
                    Clear(s);seen.Remove(s.host);all.RemoveAt(j);
                }
                if(!proximity)proximity=GameObject.Find("ProximityLoadedObjects")?.transform;
                if(proximity && (flags&3)!=0)
                    for(int i=0;i<proximity.childCount;i++)Visit(proximity.GetChild(i),shift,false);
                if(!loader)loader=GameObject.Find("LevelLoader")?.transform;
                if(loader && cfg.naval)
                for(int j=0;j<loader.childCount;j++)
                {
                    var level=loader.GetChild(j);
                    for(int i=0;i<level.childCount;i++)Visit(level.GetChild(i),shift,true);
                }
            }
            float day=Mathf.Min(Mathf.InverseLerp(0.1f,0.95f,sun.Daylight),Mathf.InverseLerp(-0.095f,0.11f,sun.SunDirection.y));
            float night=(1-Mathf.SmoothStep(0,1,day))*cfg.lampPower*0.01f;
            shadows.Begin(cfg.airportLights && cfg.lampShadows && night>0.006f ? QualitySettings.shadows : ShadowQuality.Disable,
                cam,host.airframe.Focus);
            SurfaceCount=NavalCount=Emitters=LocalLights=0;
            foreach(var s in all)
            {
                if(!s.host)continue;
                if(s.ship)NavalCount+=s.slots.Count;else SurfaceCount+=s.slots.Count;
                Emitters+=s.bulbs;
                float gain=(cfg.airportLights || s.ship)?night:0;
                if(s.lamps)s.lamps.SetFloat("_Night",gain);
                foreach(var m in s.finishes.Values)m.SetFloat("_Night",gain);
                for(int i=0;i<s.lights.Count;i++)
                {
                    var l=s.lights[i];
                    if(!l)continue;
                    float d=(l.transform.position-cam.transform.position).sqrMagnitude;
                    float k=gain*(1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(500*500,1250*1250,d)));
                    bool on=k>0.006f;
                    if(l.enabled!=on)l.enabled=on;
                    if(on){l.intensity=k*s.powers[i];LocalLights++;}
                    if(on && !s.ship)shadows.Consider(l);
                }
                if(s.ship && s.lights.Count==2)DeckLights(s);
                if(s.bay!=null)
                {
                    float power=cfg.lampPower*0.01f;
                    foreach(var m in s.finishes.Values)m.SetFloat("_BayPower",power);
                    LocalLights+=BayLights(s,host.airframe.Focus,power);
                }
            }
            shadows.Commit(Time.unscaledDeltaTime);
        }
        catch(Exception ex){failed=true;Release();Debug.LogWarning("[ViewDistance] Scenery disabled: "+ex);}
    }

    static void DeckLights(Site s)
    {
        for(int i=0;i<2;i++)
        {
            var l=s.lights[i];
            Vector4 source=Vector4.zero;
            Color light=Color.clear;
            if(l && l.enabled && l.cullingMask!=0)
            {
                source=l.transform.position;
                source.w=1/(l.range*l.range);
                light=l.color.linear*l.intensity;
            }
            foreach(var m in s.finishes.Values)
            {
                m.SetVector(i==0?"_WarmSpot":"_CoolSpot",source);
                m.SetVector(i==0?"_WarmFlux":"_CoolFlux",light);
            }
        }
    }

    static void Clear(Site s)
    {
        s.housing=null;
        if(s.stockLights)s.stockLights.forceRenderingOff=false;
        foreach(var go in s.mounted)
            if(go){go.SetActive(false);Object.Destroy(go);}
        if(s.frame){s.frame.SetActive(false);Object.Destroy(s.frame);}
        foreach(var slot in s.slots)
        {
            if(!slot.renderer)continue;
            var a=slot.renderer.sharedMaterials;
            if(slot.index>=a.Length || a[slot.index]!=slot.replacement)continue;
            a[slot.index]=slot.original;slot.renderer.sharedMaterials=a;
        }
        foreach(var m in s.finishes.Values)if(m)Object.Destroy(m);
        foreach(var m in s.meshes)if(m)Object.Destroy(m);
        if(s.lamps)Object.Destroy(s.lamps);
    }
    internal void Release()
    {
        shadows.Release();
        foreach(var s in all)Clear(s);
        all.Clear();seen.Clear();flags=0;next=0;loader=proximity=null;
        SurfaceCount=NavalCount=Emitters=LocalLights=0;
    }
}

// One budget across all land sites. The primary airport owns its own ray
// atlas and ship lighting uses a separate hull pass.
internal sealed class SiteSpotShadows
{
    struct Candidate { internal Light light; internal float score,strength; internal bool direct; }
    const int Limit=3;
    readonly Candidate[] best=new Candidate[Limit];
    readonly Light[] active=new Light[Limit];
    readonly Plane[] frustum=new Plane[6];
    Camera view;
    bool planesReady;
    LightShadows mode;
    Vector3 eye,target;
    float focusWeight;

    internal void Begin(ShadowQuality quality,Camera camera,Transform focus)
    {
        Array.Clear(best,0,Limit);
        mode=quality==ShadowQuality.Disable ? LightShadows.None :
            quality==ShadowQuality.HardOnly ? LightShadows.Hard : LightShadows.Soft;
        view=camera;planesReady=false;
        eye=camera.transform.position;
        target=focus?focus.position:eye;
        focusWeight=focus?Fade((target-eye).magnitude,175,250):0;
    }

    static float Fade(float distance,float start,float end)
    {
        return 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(start,end,distance));
    }

    static float Weight(Vector3 v,Vector3 axis,float range,float cone,out float fade)
    {
        fade=0;
        float d=v.magnitude;
        if(d>=range || d<0.001f)return 0;
        float aim=Vector3.Dot(axis,v)/d;
        // Keep the shadow through the bright part of the beam. Taper
        // at the cone edge and at the limit of the light's actual range.
        float a=Mathf.InverseLerp(cone,1,aim);
        float r=d/range;
        fade=Mathf.SmoothStep(0,1,a*6)*Fade(r,0.8f,1);
        return fade*a/(1+19*r*r);
    }

    // A wing can intercept a visible beam even if both the aircraft
    // centre and eye are outside. Test the furthest point of the spherical
    // sector along each frustum normal, without allocating or scanning parts.
    bool Visible(Vector3 p,Vector3 axis,float range,float cone)
    {
        if(!planesReady)
        {
            GeometryUtility.CalculateFrustumPlanes(view,frustum);
            planesReady=true;
        }
        float sine=Mathf.Sqrt(Mathf.Max(0,1-cone*cone));
        foreach(var plane in frustum)
        {
            float distance=plane.GetDistanceToPoint(p);
            if(distance>=0)continue;
            float c=Vector3.Dot(axis,plane.normal);
            float reach=c>=cone ? 1 : c*cone+sine*Mathf.Sqrt(Mathf.Max(0,1-c*c));
            if(distance+range*reach<0)return false;
        }
        return true;
    }

    internal void Consider(Light l)
    {
        if(mode==LightShadows.None || !l || !l.isActiveAndEnabled || l.cullingMask==0)return;
        var p=l.transform.position;
        float distance=(eye-p).magnitude;
        float near=Fade(distance,175,250);
        if(near<=0)return;
        var axis=l.transform.forward;
        float cone=Mathf.Cos(l.spotAngle*Mathf.Deg2Rad*0.5f);
        float craft=Weight(target-p,axis,l.range,cone,out float bodyFade)*focusWeight;
        float camera=Weight(eye-p,axis,l.range,cone,out float eyeFade);
        float weight=Mathf.Max(craft,camera*0.5f);
        float fade=Mathf.Max(bodyFade*focusWeight,eyeFade);
        bool direct=weight>0;
        // Use only spare slots for nearby beams visible off-axis.
        float side=Fade(distance,55,95);
        if(side>fade && Visible(p,axis,l.range,cone))
        {
            fade=side;
            if(!direct)weight=side/(1+distance*distance/(l.range*l.range));
        }
        float score=near*l.intensity*l.color.grayscale*weight;
        if(l.shadows!=LightShadows.None)score*=1.2f;
        float strength=0.87f*near*fade;
        if(strength<0.001f || score<=0)return;
        for(int i=0;i<Limit;i++)if(direct!=best[i].direct ? direct : score>best[i].score)
        {
            for(int j=Limit-1;j>i;j--)best[j]=best[j-1];
            best[i]=new Candidate{light=l,score=score,strength=strength,direct=direct};
            break;
        }
    }

    static void Stop(Light l)
    {
        if(!l)return;
        l.shadowStrength=0;
        l.shadows=LightShadows.None;
    }

    internal void Commit(float seconds)
    {
        // Retire a displaced map before assigning its slot. Even while the
        // rankings change there are never more than three shadow casters.
        float step=seconds*8;
        for(int i=0;i<Limit;i++)
        {
            var l=active[i];
            if(!l)continue;
            float strength=0;
            for(int j=0;j<Limit;j++)if(best[j].light==l)
            {
                strength=best[j].strength;
                best[j]=default(Candidate);
                break;
            }
            bool live=mode!=LightShadows.None && l.isActiveAndEnabled && l.cullingMask!=0;
            float next=live?Mathf.MoveTowards(l.shadowStrength,strength,step):0;
            if(next<=0){Stop(l);active[i]=null;continue;}
            if(l.shadows!=mode)l.shadows=mode;
            l.shadowStrength=next;
        }
        for(int i=0;i<Limit;i++)
        {
            var l=best[i].light;
            if(!l)continue;
            for(int j=0;j<Limit;j++)if(!active[j])
            {
                active[j]=l;
                l.shadowBias=0.028f;l.shadowNormalBias=0.2f;
                l.shadowNearPlane=Mathf.Min(0.55f,l.range*0.05f);
                l.shadowStrength=Mathf.Min(best[i].strength,step);
                l.shadows=mode;
                break;
            }
        }
    }

    internal void Release()
    {
        foreach(var l in active)Stop(l);
        view=null;
        Array.Clear(active,0,Limit);
        Array.Clear(best,0,Limit);
    }
}
