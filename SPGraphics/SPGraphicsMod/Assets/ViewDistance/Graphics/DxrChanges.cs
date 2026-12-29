using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Poll only the committed mesh slots and a bounded set of nearby excluded
// renderers. Scalar changes can relight the cache without rescanning the world.
internal sealed partial class DxrTerrain
{
    const int MaxHidden=256;
    readonly List<Renderer> hidden=new List<Renderer>();
    readonly List<Candidate> incomplete=new List<Candidate>();
    Bounds watchBox;
    bool watchLive;

    static bool ValidCandidateMesh(Mesh mesh)
    {
        return mesh && mesh.subMeshCount>=1 && mesh.subMeshCount<=32 && mesh.vertexCount>0;
    }

    bool Collectible(Bounds bounds,float distance,bool mobile,bool inBox,out bool small)
    {
        return InRange(bounds,distance,mobile,watchLive,out small) && (mobile || inBox);
    }

    // A pooled renderer may have changed parents since it was collected.
    // Only query the hierarchy when the two coverage tests disagree.
    bool InWatchRange(Renderer r,Vector3 eye)
    {
        var bounds=r.bounds;
        float distance=bounds.SqrDistance(eye);
        if(r is SkinnedMeshRenderer)
            return distance<=SkinRangeSquared && InRange(bounds,distance,true,watchLive,out _);
        bool inBox=bounds.Intersects(watchBox);
        bool scenery=Collectible(bounds,distance,false,inBox,out _);
        bool moving=Collectible(bounds,distance,true,inBox,out _);
        if(scenery==moving)return scenery;
        return r.GetComponentInParent<Rigidbody>() ? moving : scenery;
    }

    // Check the same world bounds and the same solid submeshes as Collect.
    // A zero-width mixed-topology mesh may have valid opaque triangles but
    // still cannot be registered. Do not request a refresh until it can.
    bool ReadySolid(Renderer r,MeshFilter filter,Vector3 eye,List<Material> slots=null)
    {
        if(!InWatchRange(r,eye))return false;
        Mesh mesh;
        if(r is SkinnedMeshRenderer skin)
        {
            mesh=skin.sharedMesh;
            if(mesh && mesh.vertexCount>MaxSkinSize)return false;
        }
        else
        {
            if(!filter && !r.TryGetComponent<MeshFilter>(out filter))return false;
            mesh=filter.sharedMesh;
        }
        if(!ValidCandidateMesh(mesh))return false;
        if(slots==null)r.GetSharedMaterials(traceSlots);
        uint solids=OpaqueMask(slots??traceSlots,mesh.subMeshCount,out _,out _);
        if(slots==null)traceSlots.Clear();
        return solids!=0 && TriangleCount(mesh,solids)>0;
    }

    static float WatchDistance(Renderer r,Vector3 eye)
    {
        var bounds=WatchBounds(r);
        return bounds.size.sqrMagnitude>0 ? bounds.SqrDistance(eye) : (r.transform.position-eye).sqrMagnitude;
    }

    void WatchIncomplete(MeshRenderer renderer,MeshFilter filter,Vector3 eye)
    {
        float distance=WatchDistance(renderer,eye);
        if(distance<=1600*1600)incomplete.Add(new Candidate{source=renderer,filter=filter,distance=distance});
    }

    bool MeshRestored(int mask,Vector3 eye)
    {
        for(int i=0;i<incomplete.Count;i++)
        {
            var slot=incomplete[i];
            var r=slot.source;
            if(!r || Hidden(r) || (mask & (1<<r.gameObject.layer))==0)continue;
            // The renderer may survive a pooled filter's destruction. Retry
            // only missing references on the bounded incomplete list.
            if(!slot.filter)
            {
                if(!r.TryGetComponent<MeshFilter>(out slot.filter))continue;
                incomplete[i]=slot;
            }
            if(ReadySolid(r,slot.filter,eye))return true;
        }
        return false;
    }

    // Remember individual eligible renderers, never a whole hierarchy just
    // because its Rigidbody passed a broad distance test. A hidden or distant
    // sibling may enter range without a new Rigidbody being created.
    readonly HashSet<MeshRenderer> knownMobile=new HashSet<MeshRenderer>();
    readonly List<MeshRenderer> newRenderers=new List<MeshRenderer>();
    readonly List<Candidate> excludedCandidates=new List<Candidate>();
    float discoverAfter;

    static bool InRange(Bounds bounds,float distance,bool mobile,bool includeLive,out bool small,bool beacon=false)
    {
        float width=Mathf.Max(bounds.size.x,bounds.size.z);
        small=width<30f || bounds.size.y<.25f;
        if((small || beacon) && (!includeLive || (!beacon && width<.28f) || distance>1600*1600))return false;
        return !mobile || (includeLive && distance<=4000*4000);
    }

    static int TriangleCount(Mesh mesh,uint mask)
    {
        int sum=0;
        for(int i=0;i<mesh.subMeshCount;i++)
        {
            if((mask & (1u<<i))==0)continue;
            if(mesh.GetTopology(i)!=MeshTopology.Triangles)return 0;
            uint count=mesh.GetIndexCount(i)/3;
            if(count>MaxTriangles-sum)return 0;
            sum+=(int)count;
        }
        return sum;
    }

    internal bool NewMobile(Camera camera)
    {
        float now=Time.realtimeSinceStartup;
        if((!Active && !empty) || now<discoverAfter)return false;
        Vector3 eye=camera.transform.position;
        int mask=camera.cullingMask,waterLayer=LayerMask.NameToLayer("Water");
        // A tracked renderer may change physics parent without changing
        // its mesh or material. Check the hierarchy on the discovery clock.
        bool found=false;
        foreach(var entry in entries)
        {
            if(!entry.source || entry.suspended || entry.skin!=null)continue;
            if((entry.source.GetComponentInParent<Rigidbody>()!=null)!=entry.mobile)
            {
                discoverAfter=now+.75f;
                return Dirty=true;
            }
        }
        foreach(var body in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if(!body || (body.position-eye).sqrMagnitude>4000*4000)continue;
            body.GetComponentsInChildren(false,newRenderers);
            foreach(var renderer in newRenderers)
            {
                // Match FindObjectsByType's exclusion of transient renderers.
                if(!renderer || knownMobile.Contains(renderer) || Hidden(renderer) || renderer.isPartOfStaticBatch ||
                   (renderer.hideFlags & HideFlags.DontSave)==HideFlags.DontSave ||
                   (mask & (1<<renderer.gameObject.layer))==0 || renderer.GetComponentInParent<Rigidbody>()!=body)continue;
                var bounds=renderer.bounds;
                if(!InRange(bounds,bounds.SqrDistance(eye),true,true,out _))continue;
                var filter=renderer.GetComponent<MeshFilter>();
                var mesh=filter ? filter.sharedMesh : null;
                if(!mesh || mesh.subMeshCount<1 || mesh.subMeshCount>32 ||
                   (renderer.gameObject.layer==waterLayer && mesh.name=="waterPlaneMesh"))continue;
                renderer.GetSharedMaterials(traceSlots);
                uint solids=OpaqueMask(traceSlots,mesh.subMeshCount,out _,out _);
                if(solids==0 || TriangleCount(mesh,solids)==0)continue;
                found=true;
                break;
            }
            if(found)break;
        }
        newRenderers.Clear();
        if(!found)found=ScanBeacons(eye,mask,false);
        if(!found)found=ScanSkins(eye,mask,false);
        traceSlots.Clear();
        discoverAfter=now+Mathf.Clamp((Time.realtimeSinceStartup-now)*500f,.75f,2f);
        if(found)Dirty=true;
        return found;
    }

    static bool Hidden(Renderer r)
    {
        return !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy ||
            r.shadowCastingMode==ShadowCastingMode.ShadowsOnly;
    }

    // A disabled renderer can report an empty world-space AABB. Use its
    // mesh only for coarse discovery until the renderer becomes visible.
    static Bounds WatchBounds(Renderer r)
    {
        var bounds=r.bounds;
        if(!Hidden(r) || r is SkinnedMeshRenderer)return bounds;
        var filter=r.GetComponent<MeshFilter>();
        if(!filter || !filter.sharedMesh)return bounds;
        var local=filter.sharedMesh.bounds;
        var m=r.transform.localToWorldMatrix;
        var size=local.size;
        return new Bounds(m.MultiplyPoint3x4(local.center),new Vector3(
            Mathf.Abs(m.m00)*size.x+Mathf.Abs(m.m01)*size.y+Mathf.Abs(m.m02)*size.z,
            Mathf.Abs(m.m10)*size.x+Mathf.Abs(m.m11)*size.y+Mathf.Abs(m.m12)*size.z,
            Mathf.Abs(m.m20)*size.x+Mathf.Abs(m.m21)*size.y+Mathf.Abs(m.m22)*size.z));
    }

    void RememberHidden(Renderer r)
    {
        if(r && !hidden.Contains(r))hidden.Add(r);
    }

    void FinishWatch(Vector3 eye)
    {
        if(hidden.Count>MaxHidden)
        {
            hidden.Sort((a,b)=>WatchDistance(a,eye).CompareTo(WatchDistance(b,eye)));
            hidden.RemoveRange(MaxHidden,hidden.Count-MaxHidden);
        }
        incomplete.Sort((a,b)=>a.distance.CompareTo(b.distance));
        if(incomplete.Count>MaxHidden)incomplete.RemoveRange(MaxHidden,incomplete.Count-MaxHidden);
        // Preserve the previously watched visible-layer slots under pressure.
        excludedCandidates.Sort((a,b)=>a.masked!=b.masked ? (a.masked ? 1 : -1) : a.distance.CompareTo(b.distance));
        if(excludedCandidates.Count>MaxHidden)
            excludedCandidates.RemoveRange(MaxHidden,excludedCandidates.Count-MaxHidden);
        for(int i=0;i<excludedCandidates.Count;i++)
        {
            var c=excludedCandidates[i];
            c.source.GetSharedMaterials(traceSlots);
            sceneGeometry.Observe(c.source,c.filter,c.mesh,traceSlots,c.mobile,false,true);
        }
        traceSlots.Clear();
    }

    // An empty scene has no acceleration structure or material bindings.
    // Retain the bounded transparent shortlist until the next collection.
    bool FirstSolid(int mask,Vector3 eye)
    {
        foreach(var c in excludedCandidates)
        {
            var r=c.source;
            if(!r || Hidden(r) || (mask & (1<<r.gameObject.layer))==0)continue;
            if(ReadySolid(r,c.filter,eye))return true;
        }
        return false;
    }

    // A static cutout, emitter or reflector also contributes to the coarse
    // light cache. Coalesce animated changes without rescanning the scene.
    bool relight, recast;
    internal bool Repaint { get; private set; }
    float nextRelight;
    internal int Relights { get; private set; }
    internal bool RelightDue { get { return Active && relight && Time.realtimeSinceStartup>=nextRelight; } }

    // Keep the cause of a scheduled bake inspectable without retaining
    // removed renderers or writing to the player log.
    internal int RelightSource { get; private set; }
    internal string RelightCause { get; private set; }

    void QueueRelight(bool silhouettes,Renderer source,string cause)
    {
        if(!relight)
        {
            RelightSource=source.GetInstanceID();
            RelightCause=cause;
        }
        relight=true;
        recast|=silhouettes;
        Repaint|=silhouettes;
    }

    // A different object can trigger a collection while an earlier candidate
    // is away. Carry only previously shortlisted renderers into the existing
    // nearest-first hidden budget. Never search the scene for distant arrivals.
    void KeepDistant(List<Candidate> previousWatch,Vector3 eye)
    {
        foreach(var c in previousWatch)
        {
            var r=c.source;
            if(r && WatchDistance(r,eye)>1600*1600 && !InWatchRange(r,eye))RememberHidden(r);
        }
        previousWatch.Clear();
    }

    void ResetWatch(int mask,Vector3 eye)
    {
        for(int i=hidden.Count-1;i>=0;i--)
        {
            var r=hidden[i];
            if(!r || (!Hidden(r) && (mask & (1<<r.gameObject.layer))!=0 && InWatchRange(r,eye)))hidden.RemoveAt(i);
        }
        KeepDistant(incomplete,eye);
        KeepDistant(excludedCandidates,eye);
        // Keep prior hidden entries even if absent from the prefetched set.
        foreach(var entry in entries)
            if(!entry.beacon && entry.source && (Hidden(entry.source) || (mask & (1<<entry.source.gameObject.layer))==0))RememberHidden(entry.source);
        if(sceneGeometry==null)sceneGeometry=new Geometry(hit);
        sceneGeometry.BeginWatch();
    }

    internal bool SyncSurfaces(Camera camera,Vector3 localCentre)
    {
        if(!Active && !empty)return false;
        int mask=camera.cullingMask;
        var eye=camera.transform.position;
        watchBox.center=localCentre+Vector3.up*4000;
        foreach(var r in hidden)
            if(r && !Hidden(r) && (mask & (1<<r.gameObject.layer))!=0 && ReadySolid(r,null,eye))return Dirty=true;
        if(MeshRestored(mask,eye) || (empty && FirstSolid(mask,eye)))return Dirty=true;
        if(Active && sceneGeometry!=null && !sceneGeometry.UpdateSurfaces(this,eye,mask,localCentre))Dirty=true;
        return Dirty;
    }

    sealed partial class Geometry
    {
        struct Layout
        {
            public Entry entry;
            public Renderer owner;
            public MeshFilter filter;
            public Mesh mesh;
            public int start,count,submeshes;
            public Bounds bounds;
            public bool mobile,deforming,excluded,small;
        }

        struct Slot
        {
            public Material source;
            public Shader shader;
            public int mode;
            public Binding binding;
            public uint atlasTint;
            public Texture atlasMap;
            public uint atlasRevision;
            public Vector4 atlasTransform;

            public bool ChangeAtlas(Material mat,MaterialPropertyBlock props,uint tint)
            {
                var map=mat.HasProperty("_BaseMap") ? Map(mat,props,"_BaseMap") :
                    mat.HasProperty("_MainTex") ? Map(mat,props,"_MainTex") : null;
                uint number=map ? map.updateCount : 0;
                Vector4 transform=Vector4.zero;
                if(map)
                {
                    bool alt=mat.HasProperty("_BaseMap");
                    string key=alt ? "_BaseMap" : "_MainTex";
                    string uniform=alt ? "_BaseMap_ST" : "_MainTex_ST";
                    if(props!=null && props.HasVector(uniform))transform=props.GetVector(uniform);
                    else
                    {
                        var scale=mat.GetTextureScale(key);
                        var offset=mat.GetTextureOffset(key);
                        transform=new Vector4(scale.x,scale.y,offset.x,offset.y);
                    }
                }
                if(atlasTint==tint && ReferenceEquals(map,atlasMap) && atlasRevision==number &&
                    atlasTransform.Equals(transform))return false;
                atlasTransform=transform;
                atlasTint=tint;
                atlasMap=map;
                atlasRevision=number;
                return true;
            }
            public string shaderName;
            public bool Changed(Material m,Dictionary<Material,int> types)
            {
                if(!m)return mode!=0;
                if(m!=source || m.shader!=shader)
                    return mode!=0 || SlotMode(m,m.shader ? m.shader.name : null)!=0;
                if(!types.TryGetValue(m,out int current))
                {
                    current=SlotMode(m,shaderName);
                    types.Add(m,current);
                }
                return mode!=current;
            }
        }

        readonly List<Layout> layouts=new List<Layout>();
        readonly List<Slot> observed=new List<Slot>();
        readonly Dictionary<Material,int> frameTypes=new Dictionary<Material,int>();
        int slotStart, excluded;
        ulong revision;

        public void BeginWatch()
        {
            layouts.Clear();
            observed.Clear();
            frameTypes.Clear();
            excluded=0;
        }

        public void Observe(Renderer r,MeshFilter filter,Mesh mesh,List<Material> sources,bool mobile,bool deforming,bool skipped)
        {
            if(skipped && excluded++>=MaxHidden)return;
            slotStart=observed.Count;
            // Keep empty slots in tracked layouts. Adding or removing only
            // trailing transparent materials does not change the ray mask.
            int count=skipped ? Mathf.Min(sources.Count,mesh.subMeshCount) : mesh.subMeshCount;
            var size=r.bounds.size;
            layouts.Add(new Layout { owner=r,filter=filter,mesh=mesh,start=slotStart,count=count,submeshes=mesh.subMeshCount,
                bounds=mesh.bounds,mobile=mobile,deforming=deforming,excluded=skipped,
                small=!mobile && (Mathf.Max(size.x,size.z)<30f || size.y<.25f) });
            for(int i=0;i<count;i++)
            {
                var m=i<sources.Count ? sources[i] : null;
                var name=m && m.shader ? m.shader.name : null;
                var s=new Slot { source=m,shader=m ? m.shader : null,shaderName=name,mode=SlotMode(m,name) };
                observed.Add(s);
            }
        }

        public void TrackEntry(Entry entry)
        {
            int index=layouts.Count-1;
            var layout=layouts[index];
            layout.entry=entry;
            layouts[index]=layout;
            if(entry.mobile)return;
            // Large unbound surfaces have neither a hit binding nor a packed
            // ID. Their contribution is read entirely from the overhead atlas.
            for(int i=0;i<layout.count;i++)
            {
                var slot=observed[layout.start+i];
                if(slot.binding!=null || (entry.opaqueMask&(1u<<i))==0)continue;
                var props=layout.owner.HasPropertyBlock() ? Properties(layout.owner,i) : null;
                slot.ChangeAtlas(slot.source,props,Tint(slot.source,props));
                observed[layout.start+i]=slot;
            }
        }

        public bool SetHidden(Entry entry,bool hidden)
        {
            if(entry.suspended==hidden)return false;
            // Preserve the instance, shared hit material and velocity key. A
            // zero mask removes it from all rays without a new world capture.
            scene.UpdateInstanceMask(entry.proxy,hidden ? 0u : SceneMask(entry.mobile,false,entry.fixture));
            if(entry.relative)scene.UpdateInstanceMask(entry.relative,hidden ? 0u : SceneMask(true,true,entry.fixture));
            entry.suspended=hidden;
            entry.motionFrame=-1;
            return true;
        }

        void Track(int index, Binding binding)
        {
            var slot=observed[slotStart+index];
            if(!binding.used)binding.affectsStatic=false;
            binding.affectsStatic|=!layouts[layouts.Count-1].mobile;
            slot.binding=binding;
            observed[slotStart+index]=slot;
        }

        // Swapping a compatible mesh only invalidates this instance. Keep its
        // materials, instance ID and budgets. A layout or vertex input change
        // still takes the full collection path before any ray is dispatched.
        bool Rebind(DxrTerrain owner,ref Layout layout,Mesh mesh,Vector3 eye)
        {
            var e=layout.entry;
            if(!mesh || mesh.subMeshCount!=layout.submeshes ||
                TriangleCount(mesh,e.opaqueMask)!=e.triangles ||
                mesh.HasVertexAttribute(VertexAttribute.TexCoord0)!=e.mesh.HasVertexAttribute(VertexAttribute.TexCoord0) ||
                mesh.HasVertexAttribute(VertexAttribute.Color)!=e.mesh.HasVertexAttribute(VertexAttribute.Color) ||
                (layout.owner.GetComponentInParent<Rigidbody>()!=null)!=e.mobile)return false;
            var bounds=layout.owner.bounds;
            var distance=bounds.SqrDistance(eye);
            if(!InRange(bounds,distance,e.mobile,true,out bool small,e.beacon) || (!e.mobile && small!=layout.small))return false;
            var flags=Flags(layout.submeshes,e.opaqueMask,e.cutouts);
            scene.RemoveInstance(e.proxy);
            e.proxy.GetComponent<MeshFilter>().sharedMesh=mesh;
            scene.AddInstance(e.proxy,flags,false,false,e.suspended ? 0u : SceneMask(e.mobile,false,e.fixture),e.InstanceId);
            if(e.relative)
            {
                scene.RemoveInstance(e.relative);
                e.relative.GetComponent<MeshFilter>().sharedMesh=mesh;
                scene.AddInstance(e.relative,flags,false,false,e.suspended ? 0u : SceneMask(true,true,e.fixture),e.InstanceId);
            }
            owner.shapes.Forget(e.mesh,e.shape);
            e.shape=owner.shapes.Watch(mesh,null,!e.mobile && !e.deforming);
            e.RecordLayout(mesh,e.triangles);
            e.mesh=layout.mesh=mesh;
            e.meshBounds=layout.bounds=mesh.bounds;
            e.motionFrame=-1;
            if(!e.mobile)owner.QueueRelight(true,layout.owner,"mesh");
            return true;
        }

        public bool UpdateSurfaces(DxrTerrain owner,Vector3 eye,int mask,Vector3 localCentre)
        {
            bool masksChanged=false;
            revision++;
            frameTypes.Clear();
            for(int index=0;index<layouts.Count;index++)
            {
                var layout=layouts[index];
                var r=layout.owner;
                // Excluded transparent renderers can blink every frame without
                // affecting any ray. Only a transition to a solid slot matters.
                if(!r)
                {
                    if(layout.excluded)continue;
                    return false;
                }
                if((mask & (1<<r.gameObject.layer))==0)
                {
                    if(layout.excluded)continue;
                    return false;
                }
                bool hidden=Hidden(r);
                if(!layout.excluded)
                {
                    if(!layout.mesh || (!layout.filter && layout.entry.skin==null))return false;
                    // A joint can start rotating after collection. Grow its
                    // proxy outside camera callbacks and keep the extra nodes
                    // when the joint passes through an aligned pose again.
                    if(!hidden && ProxyParents(r.transform)>layout.entry.parents)return false;
                    if(layout.entry.suspended!=hidden)
                    {
                        if(!hidden)
                        {
                            if(layout.entry.skin==null && (r.GetComponentInParent<Rigidbody>()!=null)!=layout.mobile)return false;
                            owner.SyncTransform(layout.entry,localCentre);
                        }
                        SetHidden(layout.entry,hidden);
                        masksChanged=true;
                        if(!layout.mobile)owner.QueueRelight(true,r,"visibility");
                    }
                }
                if(hidden)continue;
                if(layout.excluded)
                {
                    // Transparent-only mesh replacement does not change the
                    // acceleration structure. Inspect the *current* slots.
                    var filter=layout.filter ? layout.filter : r.GetComponent<MeshFilter>();
                    var mesh=filter ? filter.sharedMesh : null;
                    if(!mesh || mesh.subMeshCount<1 || mesh.subMeshCount>32)continue;
                    r.GetSharedMaterials(sourceSlots);
                    bool changed=Mathf.Min(sourceSlots.Count,mesh.subMeshCount)!=layout.count;
                    for(int i=0;!changed && i<layout.count;i++)
                    {
                        // Do not resolve a replacement shader's name while the
                        // renderer is still out of range.
                        var prior=observed[layout.start+i];
                        changed=prior.source!=sourceSlots[i] || prior.Changed(sourceSlots[i],frameTypes);
                    }
                    if(changed && owner.ReadySolid(r,filter,eye,sourceSlots))return false;
                    continue;
                }
                if(layout.entry.skin!=null)
                {
                    if(!layout.entry.skin.Sample() || r.bounds.SqrDistance(eye)>SkinRangeSquared)return false;
                }
                else if(layout.filter.sharedMesh!=layout.mesh)
                {
                    if(!Rebind(owner,ref layout,layout.filter.sharedMesh,eye))return false;
                    layouts[index]=layout;
                    masksChanged=true;
                }
                if(!layout.entry.SameLayout(layout.mesh,TriangleCount(layout.mesh,layout.entry.opaqueMask)) ||
                    (!layout.deforming &&
                    (r.rayTracingMode==UnityEngine.Experimental.Rendering.RayTracingMode.DynamicGeometry ||
                    !layout.mesh.bounds.Equals(layout.bounds))))return false;
                var shape=layout.entry.shape;
                if(shape!=null)
                {
                    if(!ShapeReader.Readable(layout.mesh))return false;
                    shape.Sample(layout.mesh);
                    if(shape.changed)layout.entry.motionFrame=-1;
                    if(shape.promoted && !layout.deforming)return false;
                    if(shape.changed && !layout.mobile)owner.QueueRelight(true,r,"dynamicMesh");
                }
                r.GetSharedMaterials(sourceSlots);
                bool overrides=false, checkedBlock=false;
                // The simplified path packs a single tint into the instance
                // ID. It still needs live updates without a full recollection.
                bool packed=layout.entry.tint!=0;
                for(int i=0;i<layout.count;i++)
                {
                    var slot=observed[layout.start+i];
                    var next=i<sourceSlots.Count ? sourceSlots[i] : null;
                    var b=slot.binding;
                    if(slot.Changed(next,frameTypes))
                    {
                        // Standard owns a per-slot hit material. Swapping its
                        // source can keep the acceleration structure and masks
                        // if the shader, alpha path and instance tint agree.
                        if(b==null || b.shared || slot.shaderName!="Standard" || !next ||
                            next.shader!=slot.shader || SlotMode(next,slot.shaderName)!=slot.mode ||
                            layout.entry.tint!=0)return false;
                        b.source=slot.source=next;
                        observed[layout.start+i]=slot;
                    }
                    if((layout.entry.opaqueMask&(1u<<i))==0)continue;
                    if(!checkedBlock)
                    {
                        overrides=r.HasPropertyBlock();
                        if(overrides)r.GetPropertyBlock(perObject);
                        checkedBlock=true;
                    }
                    var props=overrides ? Properties(r,i) : null;
                    uint tint=packed || (b==null && !layout.mobile) ? Tint(next,props) : 0;
                    if(packed)
                    {
                        packed=false;
                        var e=layout.entry;
                        if(e.tint!=tint)
                        {
                            e.tint=tint;
                            scene.UpdateInstanceID(e.proxy,e.InstanceId);
                            if(e.relative)scene.UpdateInstanceID(e.relative,e.InstanceId);
                            masksChanged=true;
                        }
                    }
                    if(b==null)
                    {
                        if(!layout.mobile && slot.ChangeAtlas(next,props,tint))
                        {
                            observed[layout.start+i]=slot;
                            owner.QueueRelight(false,r,"atlasTint");
                            owner.Repaint=true;
                        }
                        continue;
                    }
                    if(b.shared && overrides)return false;
                    if(b.revision==revision)continue;
                    b.revision=revision;
                    var previous=b.values;
                    if(Apply(b,props,b.vertex) && b.affectsStatic)
                    {
                        var nextValues=b.values;
                        bool silhouette=b.cutout && (!previous.clip.Equals(nextValues.clip) ||
                            previous.tint.w!=nextValues.tint.w || (nextValues.clip.y>0 &&
                            (!previous.uv.Equals(nextValues.uv) || !ReferenceEquals(previous.map,nextValues.map) ||
                             previous.colourRevision!=nextValues.colourRevision)));
                        owner.QueueRelight(silhouette,r,"material");
                        if(!b.detailed)owner.Repaint=true;
                    }
                }
            }
            sourceSlots.Clear();
            if(masksChanged)scene.Build();
            return true;
        }
    }
}
