using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed partial class DxrTerrain
{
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
