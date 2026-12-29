using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed partial class DxrTerrain
{
    // BakeMesh runs on the CPU. Bound the cost independently of the shared
    // triangle budget, and only bake selected instances, never the bind pose.
    const int MaxSkins=16,MaxSkinVertices=65536,MaxSkinSize=16384;
    const float SkinRangeSquared=1600f*1600f;
    readonly HashSet<SkinnedMeshRenderer> knownSkins=new HashSet<SkinnedMeshRenderer>();
    readonly List<SkinPose> poses=new List<SkinPose>();

    sealed class SkinPose
    {
        public readonly SkinnedMeshRenderer renderer;
        public readonly Mesh original,mesh;
        public bool used;
        int sampleFrame=-1;
        bool valid;

        public SkinPose(SkinnedMeshRenderer r)
        {
            renderer=r;
            original=r.sharedMesh;
            mesh=new Mesh {name="SPGraphics posed surface",hideFlags=HideFlags.HideAndDontSave};
            mesh.MarkDynamic();
        }

        public bool Sample()
        {
            if(!renderer || !mesh || !original || renderer.sharedMesh!=original ||
                original.vertexCount>MaxSkinSize)return false;
            if(sampleFrame==Time.frameCount)return valid;
            sampleFrame=Time.frameCount;
            valid=false;
            try
            {
                // The proxy chain already applies the renderer's world scale.
                // Sample before hashing so a change inside fixed bounds also
                // rebuilds the moving BLAS and invalidates rigid motion history.
                renderer.BakeMesh(mesh,false);
                valid=mesh.vertexCount==original.vertexCount && mesh.subMeshCount==original.subMeshCount;
            }
            catch(UnityException){return false;}
            return valid;
        }
    }

    bool ScanSkins(Vector3 eye,int mask,bool collect)
    {
        foreach(var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None))
        {
            if(!r || knownSkins.Contains(r))continue;
            var mesh=r.sharedMesh;
            if(!ValidCandidateMesh(mesh) || mesh.vertexCount>MaxSkinSize)continue;
            if(Hidden(r) || (mask & (1<<r.gameObject.layer))==0)
            {
                // A rebuild during a blink must not drop a known surface until
                // the next scene-wide discovery. No pose work while hidden.
                if(collect && WatchDistance(r,eye)<=SkinRangeSquared)RememberHidden(r);
                continue;
            }
            var bounds=r.bounds;
            float distance=bounds.SqrDistance(eye);
            if(distance>SkinRangeSquared || !InRange(bounds,distance,true,true,out _))continue;
            r.GetSharedMaterials(traceSlots);
            uint solids=OpaqueMask(traceSlots,mesh.subMeshCount,out _,out uint cutouts);
            int triangles=solids==0 ? 0 : TriangleCount(mesh,solids);
            if(triangles==0)continue;
            if(!collect)return true;
            knownSkins.Add(r);
            candidates.Add(new Candidate {source=r,mesh=mesh,mobile=true,distance=distance,
                triangles=triangles,opaqueMask=solids,cutouts=cutouts,
                tint=sceneGeometry.FirstTint(r,traceSlots,solids)});
        }
        return false;
    }

    SkinPose SelectSkin(SkinnedMeshRenderer r)
    {
        SkinPose pose=null;
        foreach(var cached in poses)
            if(cached.renderer==r && cached.original==r.sharedMesh && cached.mesh){pose=cached;break;}
        if(pose==null)poses.Add(pose=new SkinPose(r));
        if(!pose.Sample())return null;
        pose.used=true;
        return pose;
    }

    // The normal and camera-relative instances share one owned mesh.
    // Retire both instances before releasing their snapshot.
    void TrimSkins()
    {
        for(int i=poses.Count-1;i>=0;i--)
        {
            if(poses[i].used){poses[i].used=false;continue;}
            TerrainLighting.ReleaseResource(poses[i].mesh);
            poses.RemoveAt(i);
        }
    }

    void ReleaseSkins()
    {
        foreach(var pose in poses)TerrainLighting.ReleaseResource(pose.mesh);
        poses.Clear();
        knownSkins.Clear();
    }

    // The CPU mesh can change without a bounds or identity change even while
    // time is stopped. Share one snapshot per source, never per painted slot.
    sealed class Shape
    {
        public bool promoted, changed;
        public int frame=-1, bytes, users, coldBytes;
        Hash128 previous;
        bool initialized;

        public void Sample(Mesh mesh)
        {
            if(frame==Time.frameCount)return;
            frame=Time.frameCount;
            // Keep the native buffers read-only and dispose the view before
            // any Unity mutation. No per-vertex managed copies or boxing.
            Hash128 current=default;
            using(var view=Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var data=view[0];
                for(int i=0;i<data.vertexBufferCount;i++)
                    current.Append(data.GetVertexData<byte>(i));
                current.Append(data.GetIndexData<byte>());
                for(int i=0;i<data.subMeshCount;i++)
                {
                    var part=data.GetSubMesh(i);
                    current.Append(part.indexStart);
                    current.Append(part.indexCount);
                    current.Append(part.baseVertex);
                }
            }
            changed=initialized && previous!=current;
            promoted|=changed;
            initialized=true;
            previous=current;
        }
    }

    sealed class ShapeReader
    {
        // Limit the raw data inspected per pass. GPU-writable meshes and
        // larger DynamicGeometry keep the conservative update policy.
        readonly Dictionary<Mesh,Shape> shared=new Dictionary<Mesh,Shape>();
        int remaining,staticRemaining;
        public void Begin()
        {
            shared.Clear();
            remaining=12*1024*1024;
            staticRemaining=4*1024*1024;
        }

        public static bool Readable(Mesh mesh)
        {
            return mesh.isReadable && mesh.vertexBufferTarget==GraphicsBuffer.Target.Vertex &&
                mesh.indexBufferTarget==GraphicsBuffer.Target.Index;
        }

        public void Forget(Mesh mesh,Shape value)
        {
            if(value==null || --value.users!=0)return;
            shared.Remove(mesh);
            remaining+=value.bytes;
            staticRemaining+=value.coldBytes;
        }

        public Shape Watch(Mesh mesh,Shape previous,bool stationary)
        {
            if(shared.TryGetValue(mesh,out var value))
            {
                value.users++;
                return value;
            }
            if(!Readable(mesh) || mesh.vertexCount>65536)return null;
            long size=0;
            using(var view=Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var data=view[0];
                size=data.GetIndexData<byte>().Length;
                for(int i=0;i<data.vertexBufferCount;i++)size+=data.GetVertexData<byte>(i).Length;
            }
            // Reserve at least 8 MiB for mobile and explicitly animated meshes.
            if(size>remaining || size>4*1024*1024 || (stationary && size>staticRemaining))return null;
            var current=previous ?? new Shape();
            current.users=1;
            current.bytes=(int)size;
            current.coldBytes=stationary ? current.bytes : 0;
            remaining-=current.bytes;
            staticRemaining-=current.coldBytes;
            current.Sample(mesh);
            shared.Add(mesh,current);
            return current;
        }
    }
    readonly ShapeReader shapes=new ShapeReader();
}
