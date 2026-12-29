using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object=UnityEngine.Object;

// The live RTAS may be refitted, rebased, or destroyed while a still is
// accumulating. Copy the submitted proxies once. No component on a source
// aircraft, light, terrain, or camera is disabled to freeze the picture.
internal sealed partial class DxrTerrain
{
    sealed class FrozenScene : IDisposable
    {
        readonly Geometry geometry;
        readonly Dictionary<Mesh,Mesh> meshes=new Dictionary<Mesh,Mesh>();
        readonly Dictionary<Material,Material> materials=new Dictionary<Material,Material>();
        internal RayTracingAccelerationStructure Scene {get{return geometry.scene;}}
        internal FrozenScene(Shader hit){geometry=new Geometry(hit);}

        internal void Copy(MeshRenderer proxy,Mesh mesh,uint mask,uint id,uint slots,uint cutouts,int parents)
        {
            if(!proxy || !mesh)throw new InvalidOperationException("Lost a photo surface");
            if(!meshes.TryGetValue(mesh,out var shape))
            {
                shape=Object.Instantiate(mesh);
                shape.hideFlags=HideFlags.HideAndDontSave;
                meshes.Add(mesh,shape);
            }
            var layers=proxy.sharedMaterials;
            for(int i=0;i<layers.Length;i++)
            {
                var m=layers[i];
                if(!m)continue;
                if(!materials.TryGetValue(m,out var frozen))
                {
                    frozen=new Material(m){hideFlags=HideFlags.HideAndDontSave};
                    materials.Add(m,frozen);
                }
                layers[i]=frozen;
            }
            var t=proxy.transform;
            geometry.Add(shape,t.position,t.rotation,t.localScale,mask,id,layers,slots,cutouts,parents:parents,source:t);
        }

        public void Dispose()
        {
            geometry.Dispose();
            foreach(var m in materials.Values)TerrainLighting.ReleaseResource(m);
            foreach(var m in meshes.Values)TerrainLighting.ReleaseResource(m);
            meshes.Clear();
            materials.Clear();
        }
    }

    RayTracingAccelerationStructure SnapshotFlight(bool relative)
    {
        var frozen=new FrozenScene(hit);
        photo.snapshot=frozen;
        foreach(var tile in land)
            if(tile.used && tile.proxy)frozen.Copy(tile.proxy,tile.mesh,1,0,1,0,0);
        foreach(var entry in entries)
        {
            if(entry.suspended)continue;
            bool local=relative && entry.mobile;
            frozen.Copy(local?entry.relative:entry.proxy,entry.mesh,SceneMask(entry.mobile,local,entry.fixture),
                entry.InstanceId,entry.opaqueMask,entry.cutouts,entry.parents);
        }
        return frozen.Scene;
    }
}
