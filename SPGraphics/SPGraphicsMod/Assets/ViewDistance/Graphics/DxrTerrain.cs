using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// Static geometry is sampled only when the world-locked lighting cache moves or expires.
// The source renderers, meshes and materials are never changed.
internal sealed partial class DxrTerrain
{
    const int MaxInstances = 192;
    const int MaxTriangles = 2000000;
    const uint MovingId = 1u<<23;
    // During reconciliation as many as 256 new proxies may coexist with
    // 256 previous ones. Never reuse one of their keys in the same frame.
    readonly bool[] occupied = new bool[513];
    RayTracingShader shader, shadows, seaRays, mirrorRays;
    Shader hit;
    RenderTexture light, surface;
    Vector3 cacheCentre;
    RenderTexture sunField;
    int sunUpdate;
    bool sunFailed;
    internal RenderTexture SunField { get { return sunField; } }
    bool validated, failed, reported, empty;
    public bool Active { get; private set; }
    public bool Lost { get { return Active && light != null && (!surface || !light.IsCreated() || !surface.IsCreated()); } }
    public int Instances { get; private set; }
    public int Triangles { get; private set; }
    public int Updates { get; private set; }
    public int Created { get; private set; }
    public int Reused { get; private set; }
    public int Retired { get; private set; }
    public int Prefetched { get; private set; }
    public int SurfaceSlots { get; private set; }

    public void Configure(RayTracingShader generation, Shader closestHit, RayTracingShader sunlight,
        RayTracingShader water, RayTracingShader reflections)
    {
        shader = generation;
        shadows = sunlight;
        seaRays = water;
        mirrorRays = reflections;
        hit = closestHit;
    }

    public bool Available
    {
        get
        {
            return !failed && shader && hit && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 &&
                SystemInfo.supportsRayTracing &&
                SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf) &&
                SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RGFloat) &&
                SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBFloat);
        }
    }

    static RenderTexture Target(int w, int h, RenderTextureFormat format, string name)
    {
        var rt = new RenderTexture(w,h,0,format,RenderTextureReadWrite.Linear)
        {
            name=name, enableRandomWrite=true, filterMode=FilterMode.Bilinear,
            wrapMode=TextureWrapMode.Clamp, hideFlags=HideFlags.HideAndDontSave
        };
        if (rt.Create()) return rt;
        TerrainLighting.ReleaseResource(rt);
        throw new InvalidOperationException("Cannot create " + name);
    }

    sealed partial class Geometry : IDisposable
    {
        public readonly RayTracingAccelerationStructure scene;
        readonly Material material;
        readonly GameObject root;
        public Geometry(Shader hit,bool proxiesOnly=false)
        {
            if(!proxiesOnly)scene = new RayTracingAccelerationStructure(new RayTracingAccelerationStructure.RASSettings(
                RayTracingAccelerationStructure.ManagementMode.Manual,
                RayTracingAccelerationStructure.RayTracingModeMask.Everything,-1));
            material = new Material(hit) { hideFlags=HideFlags.HideAndDontSave };
            root = new GameObject("WT DXR geometry") { hideFlags=HideFlags.HideAndDontSave };
            // Proxies already use atlas-relative coordinates. Moving this
            // parent on each rebase loses precision in every child transform.
            root.AddComponent<Jundroo.SimplePlanes.ModTools.IgnoreFloatingOrigin>().RepositionChildren=false;
        }

        public MeshRenderer Add(Mesh mesh, Vector3 pos, Quaternion rotation, Vector3 scale,
                                uint mask=1u, uint tint=0, Material[] surfaces=null,
                                uint opaqueMask=uint.MaxValue, uint cutouts=0, bool deforming=false, bool suspended=false,
                                int parents=0, Transform source=null)
        {
            var go = new GameObject("WT DXR proxy") { hideFlags=HideFlags.HideAndDontSave };
            go.transform.SetParent(ProxyParent(root.transform,parents),false);
            if(parents>0)SyncProxyChain(go.transform,source,parents,pos);
            else
            {
                go.transform.SetPositionAndRotation(pos,rotation);
                go.transform.localScale = scale;
            }
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            // Unity 2022 excludes disabled renderers even from a manual RTAS.
            renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            // Even fixed terrain shifts relative to the refreshed atlas centre.
            // The instance mask below still excludes moving parts from the static bake.
            renderer.rayTracingMode = deforming ? RayTracingMode.DynamicGeometry : RayTracingMode.DynamicTransform;
            var flags=Flags(mesh.subMeshCount,opaqueMask,cutouts);
            if(surfaces==null)
            {
                surfaces=new Material[flags.Length];
                for(int i=0;i<flags.Length;i++)surfaces[i]=material;
            }
            renderer.sharedMaterials=surfaces;
            scene?.AddInstance(renderer,flags,false,false,suspended ? 0u : mask,tint);
            return renderer;
        }

        internal static RayTracingSubMeshFlags[] Flags(int count,uint mask,uint cutouts)
        {
            var flags=new RayTracingSubMeshFlags[count];
            for(int i=0;i<count;i++)
            {
                if((mask & (1u<<i))==0)continue;
                flags[i]=RayTracingSubMeshFlags.Enabled;
                if((cutouts & (1u<<i))==0)flags[i]|=RayTracingSubMeshFlags.ClosestHitOnly;
            }
            return flags;
        }

        public bool Owns(MeshRenderer renderer)
        {
            return root && renderer.transform.IsChildOf(root.transform);
        }

        public void Bind(RayTracingShader generation, RenderTexture output)
        {
            scene.Build();
            generation.SetShaderPass("WTBounce");
            generation.SetAccelerationStructure("_WTScene",scene);
            generation.SetTexture("_WTResult",output);
        }

        public void Dispose()
        {
            scene?.Dispose();
            // A Terrain-to-Terrain restart may already have unloaded the scene.
            if (root)
            {
                root.SetActive(false);
                TerrainLighting.ReleaseResource(root);
            }
            foreach (var binding in bindings.Values) TerrainLighting.ReleaseResource(binding.hit);
            TerrainLighting.ReleaseResource(material);
        }
    }

    internal bool PathPayload {get;private set;}

    // One synchronous four-pixel read on first use only. An unsupported or stripped
    // hit/miss shader must not silently replace the heightfield with a black image.
    void Validate()
    {
        var previous = RenderTexture.active;
        var check = Target(4,1,RenderTextureFormat.ARGBFloat,"WT DXR check");
        var mesh = new Mesh { name="WT validation triangle" };
        var cpu = new Texture2D(4,1,TextureFormat.RGBAFloat,false,true);
        var probe=new Material(hit){hideFlags=HideFlags.HideAndDontSave};
        try
        {
            mesh.vertices = new[]{new Vector3(-1,0.5f,-1),new Vector3(0,0.5f,1),new Vector3(1,0.5f,-1)};
            mesh.triangles = new[]{0,1,2};
            var normal=new Vector3(.28f,.96f,0);
            mesh.normals=new[]{normal,normal,normal};
            probe.SetVector("_WTMaterial",new Vector4(1,0,0,0));
            probe.SetVector("_WTEmission",new Vector4(1,0,0,0));
            probe.SetVector("_WTReceiver",new Vector4(6,14,.35f,0));
            probe.SetFloat("_WTGloss",.87f);
            using (var geo = new Geometry(hit))
            {
                geo.Add(mesh,Vector3.zero,Quaternion.identity,Vector3.one,1,MovingId|502u,new[]{probe});
                geo.Bind(shader,check);
                RenderTexture.active = check;
                GL.Clear(false,true,Color.clear);
                RenderTexture.active = previous;
                shader.Dispatch("WTValidate",4,1,1);
                RenderTexture.active = check;
                cpu.ReadPixels(new Rect(0,0,4,1),0,0);
                Color a = cpu.GetPixel(0,0), b = cpu.GetPixel(1,0);
                if (!(Mathf.Abs(a.r-4.5f)<0.001f && a.b>0.99f && b.r==-1f))
                    throw new InvalidOperationException("Invalid triangle hit/miss: " + a + " / " + b);
                validated = true;
                var info=cpu.GetPixel(2,0);
                var values=cpu.GetPixel(3,0);
                PathPayload=info.r==6 && info.g==14 && Mathf.Abs(info.b-.35f)<.0001f && info.a==502 &&
                    Mathf.Abs(values.r-1)<.001f && Mathf.Abs(values.g-.96f)<.001f &&
                    values.b>.999f && Mathf.Abs(values.a-.13f)<.001f;
                Debug.Log("[SPGraphics] Unified payload="+PathPayload+" receiver="+info.ToString("F5")+
                    " emission, shading, face, roughness="+values.ToString("F5"));
                Debug.Log("[WT DXR] triangle hit=" + a.r + " normalY=" + a.b + " miss=" + b.r);
            }
        }
        finally
        {
            RenderTexture.active = previous;
            TerrainLighting.ReleaseResource(cpu);
            TerrainLighting.ReleaseResource(probe);
            TerrainLighting.ReleaseResource(mesh);
            check.Release();
            TerrainLighting.ReleaseResource(check);
        }
    }

    struct Candidate
    {
        public Mesh mesh;
        public MeshFilter filter;
        public Renderer source;
        public SkinPose skin;
        public bool mobile,beacon,fixture,masked;
        public uint tint, opaqueMask, cutouts;
        public int triangles;
        public float distance;
    }

    readonly List<Candidate> candidates = new List<Candidate>();
    readonly List<Candidate> fixtureCandidates=new List<Candidate>();
    readonly List<MeshRenderer> mirrorFixtures=new List<MeshRenderer>();

    // Explicit producer references only. Unity excludes DontSave objects
    // from a normal scan. Never import the entire transient render scene.
    internal void SetFixtures(List<MeshRenderer> sources,int mask)
    {
        int count=0;
        foreach(var r in sources)
        {
            if(!r || Hidden(r) || (mask & (1<<r.gameObject.layer))==0)continue;
            if(count==mirrorFixtures.Count)
            {
                mirrorFixtures.Add(r);
                Dirty=true;
            }
            else if(mirrorFixtures[count]!=r)
            {
                mirrorFixtures[count]=r;
                Dirty=true;
            }
            count++;
        }
        if(count<mirrorFixtures.Count)
        {
            mirrorFixtures.RemoveRange(count,mirrorFixtures.Count-count);
            Dirty=true;
        }
    }
    readonly List<Material> traceSlots = new List<Material>(8);

    static int SlotMode(Material m,string shaderName)
    {
        if(!m || m.renderQueue>2500 || shaderName==null || shaderName=="Jundroo/DoNothingShader")return 0;
        string type=m.GetTag("RenderType",false,"");
        if(type=="Transparent" || type=="Background" || (shaderName=="Standard" &&
            (m.IsKeywordEnabled("_ALPHABLEND_ON") || m.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON"))))return 0;
        return (type=="TransparentCutout" || m.IsKeywordEnabled("_ALPHATEST_ON")) && m.HasProperty("_Cutoff") ? 2 : 1;
    }

    // The hidden inside of a canopy uses an opaque queue even though it draws
    // nothing. Either side can be slot zero. Keep real opaque siblings intact.
    static uint OpaqueMask(List<Material> slots, int count, out Material first, out uint cutouts)
    {
        first=null;
        cutouts=0;
        uint mask=0;
        for(int i=0;i<count && i<slots.Count;i++)
        {
            var m=slots[i];
            if(!m || !m.shader || m.renderQueue>2500)continue;
            int mode=SlotMode(m,m.shader.name);
            if(mode==0)continue;
            if(mode==2)cutouts|=1u<<i;
            if(mask==0)first=m;
            mask|=1u<<i;
        }
        return mask;
    }

    // Keep the renderer, not its current LOD mesh or transform. Use the same
    // broad scene snapshot as GI, before it is narrowed to the RTAS radius.
    readonly List<MeshRenderer> distant=new List<MeshRenderer>();
    void Catalogue(MeshRenderer[] renderers)
    {
        distant.Clear();
        if(reconstruction==null || !reconstruction.guides)return;
        foreach(var r in renderers)
        {
            if(!r || !r.gameObject.activeInHierarchy || r.isPartOfStaticBatch || r.shadowCastingMode==ShadowCastingMode.ShadowsOnly)continue;
            var size=r.bounds.size;
            if(Mathf.Max(size.x,size.z)<60)continue;
            var mat=r.sharedMaterial;
            if(!mat || !mat.shader || mat.renderQueue>2500)continue;
            string shader=mat.shader.name;
            if(shader=="WorldWonders/Coast" || shader=="WorldWonders/Needle" ||
               shader=="WorldWonders/Garden" || shader=="SimplePlanes/Vertex Colored")distant.Add(r);
        }
    }
    MeshRenderer[] snapshot;
    int snapshotCount;
    Vector3 snapshotCentre;
    float snapshotTime, snapshotExtent;
    bool narrowed;

    // Separate Unity's scene search from the overhead camera and the GI dispatch.
    // Only reject distant objects here. Recheck eligibility, mesh and transform at
    // commit, in the current floating origin. Keep the current RTAS live throughout.
    public void Prefetch(Vector3 centre, Vector3 offset, float extent)
    {
        if (snapshot==null)
        {
            snapshot=Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include,FindObjectsSortMode.None);
            Catalogue(snapshot);
            snapshotCount=snapshot.Length;
            snapshotCentre=centre;
            snapshotExtent=extent;
            snapshotTime=Time.realtimeSinceStartup;
            narrowed=false;
            return;
        }
        if (narrowed) return;
        var box=new Bounds(snapshotCentre-offset+Vector3.up*4000,
            new Vector3(2*snapshotExtent+512,10912,2*snapshotExtent+512));
        int n=0;
        foreach (var r in snapshot)
            if (r && !(sceneGeometry!=null && sceneGeometry.Owns(r)) &&
                (!r.enabled || !r.gameObject.activeInHierarchy || box.Intersects(r.bounds) || r.GetComponentInParent<Rigidbody>())) snapshot[n++]=r;
        snapshotCount=n;
        narrowed=true;
    }

    void Collect(Vector3 localCentre, float extent, Camera cam, Renderer water, bool includeLive)
    {
        candidates.Clear();
        knownMobile.Clear();
        discoverAfter=Time.realtimeSinceStartup+.75f;
        int mask=cam.cullingMask;
        Vector3 eye=cam.transform.position;
        watchLive=includeLive;
        watchBox=new Bounds(localCentre+Vector3.up*4000,new Vector3(2*extent,10400,2*extent));
        ResetWatch(mask,eye);
        beaconPairs.Clear();
        if(includeLive)ScanBeacons(eye,mask,true);
        var renderers=snapshot;
        int count=snapshotCount;
        snapshot=null;
        if (renderers==null)
        {
            renderers=Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include,FindObjectsSortMode.None);
            Catalogue(renderers);
            count=renderers.Length;
        }
        else Prefetched++;
        int waterLayer=LayerMask.NameToLayer("Water");
        fixtureCandidates.Clear();
        int extras=includeLive && WantsSurfaces ? mirrorFixtures.Count : 0;
        for (int index=0;index<count+extras;index++)
        {
            bool fixture=index>=count;
            var r=fixture ? mirrorFixtures[index-count] : renderers[index];
            if(!fixture && extras!=0 && mirrorFixtures.Contains(r))continue;
            if (!r || sceneGeometry.Owns(r) || knownMobile.Contains(r)) continue;
            if (r==water || r.isPartOfStaticBatch)continue;
            bool masked=(mask & (1<<r.gameObject.layer))==0;
            // A renderer can return to a visible layer without a camera-mask
            // change. Only nearby static solids share the hidden shortlist.
            if(masked && !Hidden(r) && r.bounds.SqrDistance(eye)>1600*1600)continue;
            var filter=r.GetComponent<MeshFilter>();
            var mesh=filter ? filter.sharedMesh : null;
            if (!ValidCandidateMesh(mesh))
            {
                WatchIncomplete(r,filter,eye);
                continue;
            }
            var bounds=WatchBounds(r);
            float distance=bounds.SqrDistance(eye);
            bool inBox=bounds.Intersects(watchBox);
            if(!inBox && (!includeLive || distance>4000*4000))continue;
            if(bounds.size.sqrMagnitude==0 && TriangleCount(mesh,uint.MaxValue)==0)
            {
                WatchIncomplete(r,filter,eye);
                continue;
            }
            bool mobile=r.GetComponentInParent<Rigidbody>(true)!=null;
            if(masked && (mobile || distance>1600*1600))continue;
            // Static terrain is sea-relative. Moving objects are eye-relative,
            // even when the camera and aircraft are above the atlas ceiling.
            if(!Collectible(bounds,distance,mobile,inBox,out bool small))continue;
            // Stock water and its underwater backdrop follow the camera.
            // Neither is a fixed solid or a source of terrain shadow.
            if(r.gameObject.layer==waterLayer && mesh.name=="waterPlaneMesh")continue;
            r.GetSharedMaterials(traceSlots);
            uint opaqueMask=OpaqueMask(traceSlots,mesh.subMeshCount,out _,out uint cutouts);
            if(opaqueMask==0 && distance<=1600*1600)
            {
                // A masked renderer may also be transparent. Its slot watch
                // waits for both exclusions to clear, in either order.
                if(masked || Hidden(r))hidden.Remove(r);
                excludedCandidates.Add(new Candidate{source=r,filter=filter,mesh=mesh,mobile=mobile,masked=masked,distance=distance});
            }
            if(opaqueMask==0)continue;
            if(masked || Hidden(r))
            {
                RememberHidden(r);
                continue;
            }
            int triangles=TriangleCount(mesh,opaqueMask);
            if(triangles==0)
            {
                WatchIncomplete(r,filter,eye);
                continue;
            }
            if(mobile)knownMobile.Add(r);
            var pool=fixture ? fixtureCandidates : candidates;
            pool.Add(new Candidate { mesh=mesh, filter=filter, source=r, mobile=mobile, fixture=fixture,
                triangles=triangles, opaqueMask=opaqueMask, cutouts=cutouts,
                tint=mobile || small ? sceneGeometry.FirstTint(r,traceSlots,opaqueMask) : 0,
                distance=distance });
        }
        knownSkins.Clear();
        if(includeLive)ScanSkins(eye,mask,true);
        traceSlots.Clear();
        FinishWatch(eye);
        candidates.Sort((a,b)=>a.distance.CompareTo(b.distance));
    }

    // Reconcile the selected renderers against the last committed set. A change
    // of mesh, mask, submesh layout or packed material ID requires a new instance.
    void Reconcile(Vector3 localCentre, bool materials)
    {
        foreach (var go in retiredObjects) TerrainLighting.ReleaseResource(go);
        retiredObjects.Clear();
        Array.Clear(occupied,0,occupied.Length);
        shapes.Begin();
        int nextKey=1;
        foreach (var entry in entries)
        {
            previous.Add(entry.source,entry);
            occupied[entry.motionKey]=true;
        }
        entries.Clear();
        int mobile=0;
        SurfaceSlots=0;
        foreach (var c in candidates)
        {
            Entry entry;
            previous.TryGetValue(c.source,out entry);
            bool deforming=c.skin!=null || c.source.rayTracingMode==RayTracingMode.DynamicGeometry ||
                (entry!=null && entry.mesh==c.mesh && (entry.deforming || !entry.meshBounds.Equals(c.mesh.bounds)));
            var shape=shapes.Watch(c.mesh,entry!=null && entry.mesh==c.mesh ? entry.shape : null,!c.mobile && !deforming);
            deforming|=shape!=null && shape.promoted;
            var slots=sceneGeometry.Surfaces(c.source,c.filter,c.mesh,entry?.surfaces,c.opaqueMask,c.cutouts,materials,c.mobile,deforming,c.beacon);
            if (slots!=null) SurfaceSlots+=slots.Length;
            bool bound=(materials || c.cutouts==0) && sceneGeometry.FullyBound(slots,c.opaqueMask);
            uint tint=bound ? 0 : c.tint;
            bool suspended=c.beacon && Hidden(c.source);
            int parents=ProxyParents(c.source.transform);
            if (entry!=null && (!entry.suspended || c.beacon) && entry.beacon==c.beacon && entry.fixture==c.fixture &&
                entry.parents>=parents &&
                entry.surfaces==slots && entry.mesh==c.mesh && entry.mobile==c.mobile && entry.deforming==deforming &&
                entry.opaqueMask==c.opaqueMask && entry.cutouts==c.cutouts &&
                entry.tint==tint && entry.SameLayout(c.mesh,c.triangles))
            {
                previous.Remove(c.source);
                SyncTransform(entry,localCentre);
                if(c.beacon)sceneGeometry.SetHidden(entry,suspended);
                Reused++;
            }
            else
            {
                var t=c.source.transform;
                // Palette and painted materials resolve their colour in the
                // hit shader, leaving the low bits of InstanceID free. A
                // uniform tint needs those bits. Reject history in that case.
                int key=0;
                uint id=tint;
                if(c.mobile)
                {
                    if(bound && !c.fixture)
                    {
                        while(occupied[nextKey])nextKey++;
                        key=nextKey++;
                        id=(uint)key;
                    }
                    id|=MovingId;
                }
                var proxy=sceneGeometry.Add(c.mesh,t.position-localCentre,t.rotation,t.lossyScale,SceneMask(c.mobile,false,c.fixture),id,slots,c.opaqueMask,c.cutouts,
                    deforming,suspended,parents:parents,source:t);
                entry=new Entry { source=c.source, proxy=proxy, mobile=c.mobile, mesh=c.mesh, surfaces=slots,
                    beacon=c.beacon, fixture=c.fixture, suspended=suspended, parents=parents,
                    opaqueMask=c.opaqueMask, cutouts=c.cutouts, deforming=deforming, meshBounds=c.mesh.bounds,
                    tint=tint, motionKey=key };
                entry.RecordLayout(c.mesh,c.triangles);
                Created++;
            }
            entry.skin=c.skin;
            entry.shape=shape;
            sceneGeometry.TrackEntry(entry);
            entries.Add(entry);
            Triangles+=c.triangles;
            if (c.mobile) mobile++;
        }
        foreach (var stale in previous.Values) Retire(stale);
        TrimSkins();
        sceneGeometry.TrimBindings();
        previous.Clear();
        candidates.Clear();
        MovingCount=mobile;
        Dirty=false;
    }

    public bool Refresh(Vector3 centre, Vector3 offset, float extent, Camera cam, Renderer water, RenderTexture atlas,
                        Material apply, float range, int quality, Vector3 sun, bool includeLive, bool materials, float daylight)
    {
        Active = false;
        Instances = Triangles = 0;
        try
        {
            if (!Available) return false;
            if (!validated) Validate();
            var localCentre=centre-offset;
            // Drop stale snapshots after pauses, teleports and unplanned changes.
            if (Dirty || snapshotExtent!=extent || Time.realtimeSinceStartup-snapshotTime>0.12f ||
                (centre-snapshotCentre).sqrMagnitude>128*128) snapshot=null;
            Collect(localCentre,extent,cam,water,includeLive);
            SyncLand(localCentre,extent,cam);
            SelectGeometry();
            if (candidates.Count==0 && landInstances==0)
            {
                if (!empty) Debug.Log("[WT DXR] No nearby geometry. " +
                    (quality>0 ? "Using heightfield." : "Using standard reflections."));
                empty=true;
                return false;
            }
            empty=false;
            // Retain the same bounded list for range changes at ResetWatch.
            Reconcile(localCentre,materials);
            var geo=sceneGeometry;
            // Keep the absolute grid origin for later material-only relights.
            cacheCentre=centre;
            ConfigureGI(quality,atlas,apply,extent,range,sun,daylight);
            // Camera-relative transforms share the mobile geometry and budgets.
            Instances=entries.Count+landInstances;
            if (Instances==0 || geo.scene.GetInstanceCount()==0) throw new InvalidOperationException("Empty terrain acceleration structure");
            Active=true;
            Updates++;
            int size=light ? light.width : 0;
            int samples=quality==3 ? 24 : quality==2 ? 16 : 8;
            if (quality>0 && !reported)
            {
                Debug.Log("[WT DXR] terrain instances="+Instances+" triangles="+Triangles+" bytes="+geo.scene.GetSize()+
                    " grid="+size+" spp="+samples+" centre="+localCentre+" extent="+extent);
                reported=true;
            }
        }
        catch (Exception ex)
        {
            failed=true;
            Release();
            Debug.LogWarning("[WT DXR] " + (quality>0 ? "Using heightfield: " : "Using standard reflections: ") + ex);
        }
        return Active;
    }

    // Off and Ultra share the same colour atlas and acceleration structure.
    public void ConfigureGI(int quality, RenderTexture atlas, Material apply, float extent, float range, Vector3 sun, float daylight)
    {
        if(Active && relight)
        {
            Relights++;
            if(recast)sunUpdate=-1;
        }
        relight=recast=Repaint=false;
        nextRelight=Time.realtimeSinceStartup+.20f;
        int size = quality==3 ? 512 : quality==2 ? 320 : 192;
        int samples = quality==3 ? 24 : quality==2 ? 16 : 8;
        if (quality==0)
        {
            Free(ref light);
            Free(ref surface);
            if (!Active) sceneGeometry.scene.Build();
            return;
        }
        else if (!light || light.width!=size || !light.IsCreated() || !surface || !surface.IsCreated())
        {
            Free(ref light);
            Free(ref surface);
            light = Target(size,size,RenderTextureFormat.ARGBHalf,"WT DXR indirect");
            surface = Target(size,size,RenderTextureFormat.RGFloat,"WT DXR receivers");
        }
        sceneGeometry.Bind(shader,light);
        shader.SetVector("_WTMap",new Vector4(2*extent,range,samples,atlas.width));
        shader.SetVector("_WTLightDir",sun.normalized);
        float cell=2*extent/size;
        shader.SetVector("_WTCellOrigin",new Vector4(Mathf.Round(cacheCentre.x/cell),Mathf.Round(cacheCentre.z/cell),0,0));
        shader.SetVector("_WTEye",new Vector4(0,0,0,daylight));
        shader.SetInt("_WTGamma",QualitySettings.activeColorSpace == ColorSpace.Gamma ? 1 : 0);
        shader.SetTexture("_WTLight",atlas);
        shader.SetTexture("_WTSurface",surface);
        shader.Dispatch("WTIrradiance",size,size,1);
        apply.SetTexture("_DxrIndirect",light);
        apply.SetTexture("_DxrSurface",surface);
    }

    // Shares the existing static scene and its refresh cadence, including
    // reflection-only mode. No second hierarchy, camera or CPU readback.
    public void UpdateSun(bool enabled, Vector3 sun, float extent, int size)
    {
        if (!Active || !enabled || !shadows || sunFailed || sun.y<=0.065f)
        {
            Free(ref sunField);
            return;
        }
        if (sunField && sunField.IsCreated() && sunField.width==size && sunUpdate==Updates) return;
        try
        {
            if (!Size(sunField,size,size))
            {
                Free(ref sunField);
                sunField=Target(size,size,RenderTextureFormat.RGFloat,"WT world sun");
            }
            shadows.SetShaderPass("WTBounce");
            shadows.SetAccelerationStructure("_WTScene",sceneGeometry.scene);
            shadows.SetVector("_WTMap",new Vector4(2*extent,0,0,0));
            shadows.SetVector("_WTLightDir",sun.normalized);
            shadows.SetTexture("_WTSunOut",sunField);
            shadows.Dispatch("WTWorldSun",size,size,1);
            sunUpdate=Updates;
        }
        catch (Exception ex)
        {
            sunFailed=true;
            Free(ref sunField);
            Debug.LogWarning("[WT DXR] Shared sunlight disabled: "+ex);
        }
    }

    internal void ResetFailure()
    {
        if(failed || sunFailed || frameFailed || historyFailed)Dirty=true;
        failed=sunFailed=frameFailed=historyFailed=false;
        ResetSurfaceFailures();
    }

    public void Release(){ReleaseResources(false);}

    internal void Fallback(bool attempted)
    {
        ReleaseResources(attempted && empty && Available && landInstances==0);
    }

    void ReleaseResources(bool keepEmpty)
    {
        ClearMist();
        mistCamera=null;
        mistFrame=-1;
        if(!keepEmpty)empty=false;
        Active=false;
        SurfaceSlots=0;
        // A new scene may have a different device state or valid meshes.
        frameFailed=historyFailed=false;
        ReleaseSurfaces();
        beaconPairs.Clear();
        Free(ref sunField);
        DisposeScene(keepEmpty);
        ReleaseFrame();
        Instances=Triangles=0;
        if (light) { light.Release(); TerrainLighting.ReleaseResource(light); }
        if (surface) { surface.Release(); TerrainLighting.ReleaseResource(surface); }
        light=surface=null;
    }
}
