using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

internal sealed partial class DxrTerrain
{
    // Never infer glass from the transparent queue alone. Cockpit dials,
    // particles, discs, glyphs and gizmos also use that queue.
    internal static bool WindowName(string name)
    {
        return name!=null && (name.IndexOf("Window",StringComparison.OrdinalIgnoreCase)>=0 ||
            name.IndexOf("Glass",StringComparison.OrdinalIgnoreCase)>=0 ||
            name.IndexOf("Windscreen",StringComparison.OrdinalIgnoreCase)>=0 ||
            name.IndexOf("Windshield",StringComparison.OrdinalIgnoreCase)>=0);
    }

    internal static int PaneLayer(string shader)
    {
        switch(shader)
        {
            case "Custom/TransparentPartShaderAboveWater": return 1;
            case "Custom/TransparentPartShaderAboveWaterZWrite": return 2;
            default: return 0;
        }
    }

    internal sealed class PaneScene : IDisposable
    {
        internal sealed class Entry
        {
            internal MeshRenderer source,proxy;
            internal MeshFilter filter;
            internal Mesh original,copy;
            internal Material[] slots;
            internal Material coating,paint;
            internal int parents,faces,index;
            internal Color tint;
            internal Texture palette;
        }

        readonly List<Entry> panes=new List<Entry>();
        readonly List<Material> scratch=new List<Material>(4);
        Geometry geometry;
        RayTracingAccelerationStructure target;
        Vector3 anchor;
        internal Transform root;
        internal int Count {get{return panes.Count;}}
        internal List<Entry> Panes {get{return panes;}}

        internal void Capture(Shader hit,Transform craft,Vector3 eye,bool freeze)
        {
            root=craft;
            anchor=eye;
            if(!root || !hit)return;
            foreach(var r in craft.GetComponentsInChildren<MeshRenderer>(false))
            {
                if(!r.enabled || r.forceRenderingOff || r.gameObject.layer!=21 || !WindowName(r.name) ||
                    r.shadowCastingMode==ShadowCastingMode.ShadowsOnly)continue;
                var filter=r.GetComponent<MeshFilter>();
                var shape=filter?filter.sharedMesh:null;
                if(!shape || shape.subMeshCount>16 || shape.vertexCount>200000)continue;
                var slots=r.sharedMaterials;
                int inside=-1,outside=-1,faces=0;
                for(int i=0;i<slots.Length && i<shape.subMeshCount;i++)
                {
                    var m=slots[i];
                    if(!m || !m.shader || m.renderQueue<=2500 || !m.HasProperty("_Color") ||
                        m.color.a<=.001f || m.color.a>=.999f || shape.GetTopology(i)!=MeshTopology.Triangles)continue;
                    int layer=PaneLayer(m.shader.name);
                    if(layer==0)continue;
                    if(layer==1)inside=i;else outside=i;
                    faces|=1<<i;
                }
                if(faces==0)continue;
                // The two stock submeshes are opposite windings of a single
                // sheet. Front and rear canopies have opposite slot orders.
                int index=outside>=0?outside:inside;
                var paint=slots[index];
                var entry=new Entry{source=r,slots=slots,faces=faces,index=index,original=shape,filter=filter,
                    paint=paint,tint=paint.color,palette=paint.mainTexture};
                panes.Add(entry);
                if(geometry==null)geometry=new Geometry(hit,true);
                if(freeze)
                {
                    shape=entry.copy=Object.Instantiate(shape);
                    shape.hideFlags=HideFlags.HideAndDontSave;
                }
                var coating=entry.coating=new Material(hit){hideFlags=HideFlags.HideAndDontSave};
                coating.SetVector("_WTBaseTint",entry.tint);
                coating.SetVector("_WTMaterial",new Vector4(1,entry.palette?1:0,0,0));
                if(entry.palette)coating.SetTexture("_WTPartColour",entry.palette);
                var materials=new Material[shape.subMeshCount];
                for(int i=0;i<materials.Length;i++)materials[i]=coating;
                var t=r.transform;
                entry.parents=ProxyParents(t);
                entry.proxy=geometry.Add(shape,t.position-eye,t.rotation,t.lossyScale,128u,0,materials,1u<<index,
                    parents:entry.parents,source:t);
                if(panes.Count>=64)break;
            }
        }

        // One shader table per dispatch. Keeping panes and opaque surfaces
        // in different TLASes in the same dispatch can alias hit records.
        internal void Attach(RayTracingAccelerationStructure owner)
        {
            if(Count==0)return;
            if(target!=null)throw new InvalidOperationException("Pane scene already attached");
            target=owner;
            foreach(var e in panes)
                target.AddInstance(e.proxy,Geometry.Flags(e.original.subMeshCount,1u<<e.index,0),false,false,128u,0);
            target.Build();
        }

        internal bool Sync(Vector3 eye)
        {
            bool changed=false;
            foreach(var e in panes)
            {
                if(!e.source || !e.source.enabled || !e.source.gameObject.activeInHierarchy || e.source.forceRenderingOff ||
                    !e.filter || e.filter.sharedMesh!=e.original || !e.paint || e.paint.color!=e.tint ||
                    e.paint.mainTexture!=e.palette || !e.source.transform.IsChildOf(root))return false;
                e.source.GetSharedMaterials(scratch);
                if(scratch.Count!=e.slots.Length)return false;
                for(int i=0;i<scratch.Count;i++)if(scratch[i]!=e.slots[i])return false;
                var t=e.source.transform;
                if(!SyncProxyChain(e.proxy.transform,t,e.parents,t.position-eye))continue;
                target.UpdateInstanceTransform(e.proxy);
                changed=true;
            }
            anchor=eye;
            if(changed)target.Build();
            return true;
        }

        internal static void Bind(CommandBuffer cb,RayTracingShader rays,PaneScene panes,Vector3 eye)
        {
            bool valid=panes!=null && panes.target!=null;
            Vector3 delta=valid?eye-panes.anchor:Vector3.zero;
            cb.SetRayTracingVectorParam(rays,"_SPGGlassEye",new Vector4(delta.x,delta.y,delta.z,valid?panes.Count:0));
        }

        public void Dispose()
        {
            if(target!=null)
            {
                foreach(var e in panes)if(e.proxy)target.RemoveInstance(e.proxy);
                target.Build();
                target=null;
            }
            geometry?.Dispose();
            geometry=null;
            foreach(var entry in panes)
            {
                TerrainLighting.ReleaseResource(entry.coating);
                TerrainLighting.ReleaseResource(entry.copy);
            }
            root=null;
            panes.Clear();
            scratch.Clear();
        }
    }
}
