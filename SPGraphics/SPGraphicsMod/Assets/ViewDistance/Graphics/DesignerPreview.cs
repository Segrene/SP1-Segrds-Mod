using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using SgModUi;
using Jundroo.SimplePlanes.ModTools.Interfaces.Parts;

// Optional embedded Vanilla Enhanced data. The v1 external pack format
// remains unchanged. These lights and floor never become Unity scene objects.
[Serializable]
internal sealed class PhotoStudio
{
    public Vector3 keyDirection,rimDirection;
    public Color keyColor,zenith,horizon,floor;
    public float keyIntensity,keyRadius,rimIntensity,roughness;

    static bool Valid(Color c)
    {
        return c.r>=0 && c.g>=0 && c.b>=0 && c.maxColorComponent<=1;
    }

    public static PhotoStudio Read(string json)
    {
        try
        {
            var s=JsonUtility.FromJson<PhotoStudio>(json);
            if(s!=null && s.keyDirection.normalized.y>0 && s.rimDirection.normalized.y>0 &&
                s.keyIntensity>0 && s.keyIntensity<=8 && s.keyRadius>=1 && s.keyRadius<=45 &&
                s.rimIntensity>=0 && s.rimIntensity<=8 && s.roughness>=.05f && s.roughness<=1 &&
                Valid(s.keyColor) && Valid(s.zenith) && Valid(s.horizon) && Valid(s.floor))return s;
        }
        catch(ArgumentException){ }
        Debug.LogWarning("[SPGraphics] Invalid studio settings. Using editor light.");
        return null;
    }

    public Color Background(Vector3 direction,bool direct)
    {
        return Color.Lerp(horizon,zenith,Mathf.Sqrt(Mathf.Max(0,direction.y)));
    }
}

// No hooks on the editor camera. A separate, short-lived acceleration
// structure contains only the opaque palette of the active craft.
internal sealed partial class DxrTerrain
{
    internal sealed class DesignerScene : IDisposable
    {
        readonly Geometry geo;
        readonly Shader hit;
        struct Instance
        {
            public Transform source;
            public MeshRenderer proxy,renderer;
            public Mesh mesh;
            public uint mask;
            public int parents;
            public Matrix4x4 submitted;
        }
        readonly List<Instance> instances=new List<Instance>();
        internal int Parts { get; private set; }
        internal int Updates { get; private set; }

        internal DesignerScene(Shader hit){this.hit=hit;geo=new Geometry(hit);}
        public void Dispose(){geo.Dispose();}

        internal bool Moving()
        {
            foreach(var entry in instances)
                if(!entry.source || entry.submitted!=entry.source.localToWorldMatrix)return true;
            return false;
        }

        internal bool Reusable()
        {
            foreach(var entry in instances)
                if(!entry.source || !entry.proxy || ProxyParents(entry.source)>entry.parents)return false;
            return Parts>0;
        }

        internal void Build(Camera cam,List<MeshRenderer> parts,Dictionary<MeshRenderer,Material[]> originals)
        {
            var eye=cam.transform.position;
            var slots=new List<Material>();
            int triangles=0;
            foreach(var part in parts)
            {
                var filter=part.GetComponent<MeshFilter>();
                var mesh=filter ? filter.sharedMesh : null;
                if(!ValidCandidateMesh(mesh))continue;
                Material[] original;
                if(originals.TryGetValue(part,out original)){slots.Clear();slots.AddRange(original);}
                else part.GetSharedMaterials(slots);
                uint mask=0;
                for(int i=0;i<Mathf.Min(slots.Count,mesh.subMeshCount);i++)
                {
                    var mat=slots[i];
                    if(mat && mat.shader && mat.shader.name=="SimplePlanes/Part - Standard" && mat.renderQueue<=2500 &&
                        mat.HasProperty("_MainTex") && mat.HasProperty("_MetallicGlossMap"))mask|=1u<<i;
                }
                if(mask==0)continue;
                int count=TriangleCount(mesh,mask);
                if(count<=0)continue;
                if(++Parts>2048 || (triangles+=count)>MaxTriangles)
                    throw new InvalidOperationException("Designer photo geometry budget exceeded");
                var surfaces=geo.Surfaces(part,filter,mesh,null,mask,0,true,false,false,false,original);
                var t=part.transform;
                int parents=ProxyParents(t);
                var proxy=geo.Add(mesh,t.position-eye,t.rotation,t.lossyScale,1u,0,surfaces,mask,0,
                    parents:parents,source:t);
                instances.Add(new Instance{source=t,renderer=part,proxy=proxy,parents=parents,
                    mesh=mesh,mask=mask,submitted=t.localToWorldMatrix});
            }
            if(Parts==0)throw new InvalidOperationException("No opaque aircraft paint");
            geo.scene.Build();
        }

        // A completed preview may be kept while the next pose is rendered.
        // Never modify an instance before the preceding readback finishes.
        internal void Submit(PathPhoto photo,Camera cam,Light key,Light fill,PhotoStudio studio)
        {
            bool changed=false;
            float floor=float.PositiveInfinity;
            for(int i=0;i<instances.Count;i++)
            {
                var entry=instances[i];
                var t=entry.source;
                if(studio!=null)floor=Mathf.Min(floor,entry.renderer.bounds.min.y);
                if(entry.submitted.Equals(t.localToWorldMatrix))continue;
                var location=t.position-cam.transform.position;
                var target=entry.proxy.transform;
                if(entry.parents>0)SyncProxyChain(target,t,entry.parents,location);
                else
                {
                    target.SetPositionAndRotation(location,t.rotation);
                    target.localScale=t.lossyScale;
                }
                geo.scene.UpdateInstanceTransform(entry.proxy);
                entry.submitted=t.localToWorldMatrix;
                instances[i]=entry;
                changed=true;
            }
            if(changed){geo.scene.Build();Updates++;}
            var scene=geo.scene;
            if(photo.Accumulate)
            {
                var frozen=new FrozenScene(hit);
                photo.snapshot=frozen;
                foreach(var entry in instances)
                    frozen.Copy(entry.proxy,entry.mesh,1u,0,entry.mask,0,entry.parents);
                scene=frozen.Scene;
            }
            var p=cam.projectionMatrix;
            Vector3 x=cam.transform.right/p.m00,y=cam.transform.up/p.m11;
            Vector3 z=cam.transform.forward+x*p.m02+y*p.m12;
            if(studio!=null)
            {
                var rim=studio.rimDirection.normalized;
                photo.Render(scene,Vector3.zero,Vector4.zero,x,y,z,cam.farClipPlane,cam.nearClipPlane,
                    studio.keyDirection,studio.keyColor.linear*studio.keyIntensity,
                    new Vector4(rim.x,rim.y,rim.z,studio.rimIntensity*Mathf.PI),studio.Background,
                    studio,floor-cam.transform.position.y-.003f);
                return;
            }
            var bottom=fill ? -fill.transform.forward : Vector3.zero;
            var secondary=new Vector4(bottom.x,bottom.y,bottom.z,fill ? fill.intensity*fill.color.linear.grayscale*Mathf.PI : 0);
            var up=RenderSettings.ambientSkyColor;
            var down=RenderSettings.ambientGroundColor;
            photo.Render(scene,Vector3.zero,Vector4.zero,x,y,z,cam.farClipPlane,cam.nearClipPlane,
                -key.transform.forward,key.color.linear*key.intensity,secondary,(d,direct)=>Color.Lerp(down,up,d.y*.5f+.5f));
        }
    }
}

internal sealed class DesignerPreview
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    PropertyInfo current,aircraft,controller,camera,tool,ghost;
    FieldInfo selection;
    readonly List<MeshRenderer> sources=new List<MeshRenderer>();
    readonly List<Material> slots=new List<Material>();
    MaterialPropertyBlock block;
    readonly List<MeshRenderer> parts=new List<MeshRenderer>();
    readonly HashSet<IPartScript> scanned=new HashSet<IPartScript>();
    readonly Dictionary<MeshRenderer,Material[]> originals=new Dictionary<MeshRenderer,Material[]>();
    DxrTerrain.DesignerScene geometry;
    Camera lens;
    public Camera Camera {get{return lens;}}
    Component craft;
    int signature;
    Matrix4x4 view,projection;
    float since,lastScan,lastRender;
    public bool enabled,useStudio;
    public PhotoStudio lighting;
    public int draws=-100,partCount;
    public string reason;
    public bool Active {get{return lens || geometry!=null || craft;}}
    bool resolved,attempted;

    void Resolve()
    {
        if(resolved)return;
        var designer=GameUi.FindType("Assets.Game.Design.Designer");
        current=designer?.GetProperty("Current",Flags);
        aircraft=designer?.GetProperty("Aircraft",Flags);
        controller=designer?.GetProperty("CameraController",Flags);
        camera=controller?.PropertyType.GetProperty("Camera",Flags);
        tool=designer?.GetProperty("MovePartTool",Flags);
        selection=tool?.PropertyType.GetField("_selectedTransform",Flags);
        ghost=designer?.GetProperty("GhostViewEnabled",Flags);
        resolved=true;
    }

    string ReadEditor(out Camera cam,out Component body)
    {
        cam=null;
        body=null;
        Resolve();
        var edit=current?.GetValue(null,null);
        if(edit==null || selection==null)return "Designer controls unavailable.";
        var view=controller?.GetValue(edit,null);
        if(view!=null)cam=camera?.GetValue(view,null) as Camera;
        body=aircraft?.GetValue(edit,null) as Component;
        if(!body || !cam || !cam.isActiveAndEnabled || cam.stereoEnabled || cam.targetTexture ||
            cam.orthographic || (cam.cullingMask&(1<<21))==0 || (bool)(ghost?.GetValue(edit,null) ?? false))
            return "Use a perspective view with solid parts.";
        var move=tool.GetValue(edit,null);
        // The panel itself uses the left button. A press on Capture must
        // not destroy the thumbnail and move the button before mouse-up.
        if(move==null || (selection.GetValue(move) as Transform) ||
            Input.GetMouseButton(1) || Input.GetMouseButton(2))
            return "Finish editing to refresh the preview.";
        return null;
    }

    // Re-resolve the current craft, including after stock undo/redo. Never
    // scan the whole scene for paint, reference models, tools or overlays.
    int Inspect(Component body)
    {
        body.GetComponentsInChildren(false,sources);
        parts.Clear();
        scanned.Clear();
        originals.Clear();
        int hash=17;
        foreach(var r in sources)
        {
            if(!r || !r.enabled || r.forceRenderingOff || r.gameObject.layer!=21 ||
                r.shadowCastingMode==ShadowCastingMode.ShadowsOnly)continue;
            var owner=r.GetComponentInParent<IPartScript>();
            if(owner==null)continue;
            if(scanned.Add(owner))
            {
                // Stock selection, collision and disconnected overlays can
                // replace all shared materials. Read the saved paint directly.
                var paintScript=owner.PartMaterialScript;
                var maps=paintScript!=null && (paintScript.IsHighlighted || paintScript.IsSelected ||
                    paintScript.IsDisconnected || paintScript.FoundAttachPoint || paintScript.IsCollidingInDesigner)
                    ? paintScript.RendererMaps : null;
                if(maps!=null)foreach(var map in maps)
                    if(map.Renderer && map.OriginalMaterials!=null && !map.ExcludeFromMeshCombine)
                        originals[map.Renderer]=map.OriginalMaterials;
                var paint=owner.Part?.MaterialIds;
                if(paint!=null)foreach(int id in paint)hash=Combine(hash,id);
            }
            Material[] original;
            if(originals.TryGetValue(r,out original)){slots.Clear();slots.AddRange(original);}
            else r.GetSharedMaterials(slots);
            bool keep=false;
            foreach(var m in slots)
            {
                if(!m || !m.shader || m.shader.name!="SimplePlanes/Part - Standard" || m.renderQueue>2500)continue;
                keep=true;
                hash=Combine(hash,m.GetInstanceID());
                hash=TextureKey(hash,m.mainTexture);
                if(m.HasProperty("_MetallicGlossMap"))hash=TextureKey(hash,m.GetTexture("_MetallicGlossMap"));
                if(m.HasProperty("_Color"))hash=Combine(hash,m.color.GetHashCode());
            }
            if(!keep)continue;
            if(r.HasPropertyBlock())
            {
                if(block==null)block=new MaterialPropertyBlock();
                r.GetPropertyBlock(block);
                hash=Combine(hash,block.GetColor("_Color").GetHashCode());
                hash=TextureKey(hash,block.GetTexture("_MainTex"));
                hash=TextureKey(hash,block.GetTexture("_MetallicGlossMap"));
            }
            var filter=r.GetComponent<MeshFilter>();
            var mesh=filter ? filter.sharedMesh : null;
            if(!mesh)continue;
            hash=Combine(hash,mesh.GetInstanceID());
            hash=Combine(hash,mesh.vertexCount);
            hash=Combine(hash,mesh.bounds.GetHashCode());
            hash=Combine(hash,r.GetInstanceID());
            parts.Add(r);
        }
        slots.Clear();
        sources.Clear();
        scanned.Clear();
        return hash;
    }

    static int Combine(int key,int value){return unchecked((key*397)^value);}
    static int TextureKey(int key,Texture texture)
    {
        return texture ? Combine(Combine(key,texture.GetInstanceID()),(int)texture.updateCount) : key;
    }

    void Release()
    {
        geometry?.Dispose();
        geometry=null;
    }

    public void Reset(PathPhoto photo,bool disable)
    {
        if(photo.Designer && photo.Busy)photo.Cancel();
        Release();
        photo.ClearPreview();
        lens=null;
        craft=null;
        attempted=false;
        partCount=signature=0;
        parts.Clear();
        scanned.Clear();
        originals.Clear();
        slots.Clear();
        sources.Clear();
        block?.Clear();
        if(disable)enabled=false;
    }

    public bool Check(PathPhoto photo,bool force)
    {
        Camera cam;
        Component body;
        reason=ReadEditor(out cam,out body);
        if(reason!=null)
        {
            Reset(photo,false);
            return false;
        }
        float now=Time.realtimeSinceStartup;
        bool same=cam==lens && body==craft && view==cam.worldToCameraMatrix && projection==cam.projectionMatrix;
        // Inspect tracks paint, mesh identity and visibility, never the
        // continuously animated transforms of the nozzle or flight controls.
        bool accumulating=photo.Designer && photo.Busy && photo.Accumulate;
        if(!force && same && !accumulating && (photo.Busy || now-lastScan<.2f))
        {
            if(parts.Count==0)reason="No opaque aircraft paint in this view.";
            return reason==null;
        }
        int key=Inspect(body);
        if(!same || signature!=key)
        {
            if(photo.Designer && photo.Busy)photo.Cancel();
            Release();
            photo.ClearPreview();
            attempted=false;
            lens=cam;
            craft=body;
            view=cam.worldToCameraMatrix;
            projection=cam.projectionMatrix;
            signature=key;
            since=now;
        }
        lastScan=now;
        if(parts.Count==0)reason="No opaque aircraft paint in this view.";
        return reason==null;
    }

    public void RefreshLook()
    {
        attempted=false;
        since=Time.realtimeSinceStartup;
    }

    public bool Due
    {
        get
        {
            float now=Time.realtimeSinceStartup;
            return !attempted ? now-since>=.2f :
                geometry!=null && now-lastRender>=.15f && geometry.Moving();
        }
    }

    public bool Submit(PathPhoto photo,Shader hit,RayTracingShader rays,bool preview,int size,int spp,float radius,float focus,float exposure,bool refresh)
    {
        if(photo.Busy && (!photo.Designer || !photo.Preview))return false;
        if(!Check(photo,true))return false;
        if(photo.Busy)photo.Cancel();
        // Explicit captures re-read in-place mesh edits (including UV-only
        // changes that preserve the bounds and the Unity object identity).
        if(geometry!=null && (refresh || !preview || !geometry.Reusable()))Release();
        Light primary=null,secondary=null;
        if(lighting==null)foreach(var source in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
        {
            if(!source.isActiveAndEnabled || source.type!=LightType.Directional ||
                (source.cullingMask&(1<<21))==0 || source.name=="WingGizmoLight")continue;
            if(source.transform.forward.y<0)
            {
                if(!primary || primary.intensity<source.intensity)primary=source;
            }
            else if(!secondary || secondary.intensity<source.intensity)secondary=source;
        }
        if(!primary && lighting==null)throw new InvalidOperationException("No designer key light");
        attempted=true;
        photo.Begin(lens,rays,null,preview?416:size,preview?8:spp,radius,focus,exposure,preview);
        if(!photo.Queued)return false;
        if(geometry==null)
        {
            geometry=new DxrTerrain.DesignerScene(hit);
            geometry.Build(lens,parts,originals);
        }
        photo.CapturePanes(hit,craft.transform);
        geometry.Submit(photo,lens,primary,secondary,lighting);
        lastRender=Time.realtimeSinceStartup;
        partCount=geometry.Parts;
        return true;
    }

    public void Poll(PathPhoto photo)
    {
        if(photo.Designer && photo.Busy)photo.Tick();
    }
}

public sealed partial class SPGraphics
{
    readonly DesignerPreview designer=new DesignerPreview();
    PhotoStudio studio;
    bool HasStudio {get{return studio!=null && packs.HasDefault && options.vanillaEnhanced && !packs.HasOverride;}}

    void SyncStudio()
    {
        var light=HasStudio && designer.useStudio ? studio : null;
        if(light==designer.lighting)return;
        designer.Reset(photo,false);
        designer.lighting=light;
    }

    bool StartDesigner(bool preview)
    {
        return RenderDesigner(preview,true);
    }

    bool RenderDesigner(bool preview,bool refresh)
    {
        if(!designer.enabled || !GameUi.InDesigner || PhotoDevice()!=null)return false;
        try
        {
            SyncStudio();
            if(!photo.Busy || photo.Preview)SetPhotoFilm();
            return designer.Submit(photo,hit,photoRays,preview,PhotoWidth,PhotoSamples,aperture,focusDistance,photoExposure,refresh);
        }
        catch(Exception e){DesignerFailed(e);return false;}
    }

    void DesignerFailed(Exception error)
    {
        designer.Reset(photo,true);
        designer.reason="Preview stopped. Check the game log.";
        Debug.LogWarning("[SPGraphics] Designer preview stopped. "+error.Message);
    }

    void UpdateDesigner()
    {
        try
        {
            if(!GameUi.InDesigner || !designer.enabled || PhotoDevice()!=null)
            {
                designer.Reset(photo,true);
                return;
            }
            bool visible=Time.frameCount-designer.draws<=2;
            if(!visible && (!photo.Busy || photo.Preview)){designer.Reset(photo,false);return;}
            SyncStudio();
            if(!designer.Check(photo,false))return;
            designer.Poll(photo);
            if(visible && !photo.Busy && designer.Due)RenderDesigner(true,false);
        }
        catch(Exception e){DesignerFailed(e);}
    }

    bool DrawDesigner()
    {
        string device=PhotoDevice();
        if(device!=null){Ui.Label(device);return false;}
        Ui.Toggle(ref designer.enabled,"Designer preview   /   Opaque paint");
        if(!designer.enabled)
        {
            if(designer.reason!=null)Ui.Label(designer.reason);
            return false;
        }
        designer.draws=Time.frameCount;
        if(HasStudio)Ui.Toggle(ref designer.useStudio,"Studio lighting and floor");
        var box=GUILayoutUtility.GetRect(280,190,GUILayout.ExpandWidth(true));
        if(photo.thumbnail)GUI.DrawTexture(box,photo.thumbnail,ScaleMode.ScaleToFit);
        else GUI.Label(box,photo.Preview && photo.Busy ? photo.Status : "Waiting for a still perspective view.");
        return true;
    }
}
