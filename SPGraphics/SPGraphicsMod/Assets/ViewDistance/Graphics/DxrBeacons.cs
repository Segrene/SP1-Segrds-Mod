using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

internal sealed partial class DxrTerrain
{
    const int MaxMovingInstances=256;
    const int MaxBeaconPairs=32;

    // A stock light swaps two opaque meshes. Only its actual component
    // references qualify for the size exception. The camera-facing additive
    // halo and unrelated small meshes retain the normal scene policy.
    sealed class BeaconFields
    {
        internal readonly Type type;
        internal readonly FieldInfo lit, dark;

        internal BeaconFields(string name)
        {
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            type=SgModUi.GameUi.FindType("Assets.Scripts.Parts.Modifiers."+name);
            lit=type?.GetField("_litMeshRenderer",fields);
            dark=type?.GetField("_unlitMeshGameObject",fields);
        }
    }

    static readonly BeaconFields[] beaconFields={
        new BeaconFields("BeaconLightScript"),new BeaconFields("LightScript")
    };

    struct BeaconPair
    {
        internal Candidate lit,dark;
        internal float distance;
    }
    readonly List<BeaconPair> beaconPairs=new List<BeaconPair>();

    bool BeaconCandidate(MeshRenderer r,Vector3 eye,int mask,out Candidate result)
    {
        result=default;
        if(!r || r.isPartOfStaticBatch || (mask&(1<<r.gameObject.layer))==0 ||
            (r.hideFlags&HideFlags.DontSave)==HideFlags.DontSave)return false;
        var filter=r.GetComponent<MeshFilter>();
        var mesh=filter ? filter.sharedMesh : null;
        if(!mesh || mesh.vertexCount==0 || mesh.subMeshCount!=1)return false;
        var bounds=WatchBounds(r);
        float distance=bounds.SqrDistance(eye);
        if(!InRange(bounds,distance,true,true,out _,true))return false;
        r.GetSharedMaterials(traceSlots);
        if(OpaqueMask(traceSlots,1,out _,out uint cutouts)!=1 || cutouts!=0)return false;
        int triangles=TriangleCount(mesh,1);
        if(triangles==0)return false;
        result=new Candidate{source=r,filter=filter,mesh=mesh,mobile=true,beacon=true,
            distance=distance,triangles=triangles,opaqueMask=1,tint=sceneGeometry!=null ? sceneGeometry.FirstTint(r,traceSlots,1) : 0};
        return true;
    }

    // Run only at collection or on the existing mobile discovery clock.
    // Remember even pairs outside the budget so a blinking light cannot
    // trigger repeated full refreshes while waiting for a free slot.
    bool ScanBeacons(Vector3 eye,int mask,bool collect)
    {
        foreach(var fields in beaconFields)
        {
            if(fields.lit==null || fields.dark==null)continue;
            foreach(var script in Object.FindObjectsByType(fields.type,FindObjectsSortMode.None))
            {
                if(!script)continue;
                var lit=fields.lit.GetValue(script) as MeshRenderer;
                var unlit=fields.dark.GetValue(script) as GameObject;
                if(!lit || !unlit || (collect && knownMobile.Contains(lit)))continue;
                var dark=unlit.GetComponent<MeshRenderer>();
                if(!dark || lit==dark || (Hidden(lit) && Hidden(dark)))continue;
                if(collect ? knownMobile.Contains(dark) : knownMobile.Contains(lit) && knownMobile.Contains(dark))continue;
                var body=lit.GetComponentInParent<Rigidbody>(true);
                if(!body || body!=dark.GetComponentInParent<Rigidbody>(true))continue;
                if(!BeaconCandidate(lit,eye,mask,out var a) || !BeaconCandidate(dark,eye,mask,out var b))continue;
                if(!collect)return true;
                knownMobile.Add(lit);
                knownMobile.Add(dark);
                hidden.Remove(lit);
                hidden.Remove(dark);
                beaconPairs.Add(new BeaconPair{lit=a,dark=b,distance=Mathf.Min(a.distance,b.distance)});
            }
        }
        return false;
    }

    // Keep the original nearest-first selection for all ordinary geometry.
    // Use remaining mobile and triangle capacity for complete pairs only.
    void SelectGeometry()
    {
        int accepted=0,solid=landInstances,mobile=0,total=Triangles,skinVertices=0,skinCount=0;
        for(int i=0;i<candidates.Count;i++)
        {
            var c=candidates[i];
            if(c.mobile ? mobile>=MaxMovingInstances : solid>=MaxInstances)continue;
            if(total+c.triangles>MaxTriangles)continue;
            if(c.source is SkinnedMeshRenderer skin)
            {
                if(skinCount>=MaxSkins || c.mesh.vertexCount>MaxSkinVertices-skinVertices)continue;
                // Failed bakes cost CPU time and temporary mesh storage too.
                skinCount++;
                skinVertices+=c.mesh.vertexCount;
                var pose=SelectSkin(skin);
                if(pose==null || TriangleCount(pose.mesh,c.opaqueMask)!=c.triangles)continue;
                c.skin=pose;
                c.mesh=pose.mesh;
            }
            candidates[accepted++]=c;
            total+=c.triangles;
            if(c.mobile)mobile++;else solid++;
        }
        if(accepted<candidates.Count)candidates.RemoveRange(accepted,candidates.Count-accepted);
        beaconPairs.Sort((a,b)=>a.distance.CompareTo(b.distance));
        int count=0;
        foreach(var pair in beaconPairs)
        {
            if(count>=MaxBeaconPairs || mobile+2>MaxMovingInstances)break;
            int cost=pair.lit.triangles+pair.dark.triangles;
            if(total+cost>MaxTriangles)continue;
            candidates.Add(pair.lit);
            candidates.Add(pair.dark);
            total+=cost;
            mobile+=2;
            count++;
        }
        beaconPairs.Clear();

        // Authored housings must never displace a caster, receiver, terrain
        // tile or beacon pair. Only leftover capacity may be used.
        fixtureCandidates.Sort((a,b)=>a.distance.CompareTo(b.distance));
        foreach(var c in fixtureCandidates)
        {
            if(c.mobile ? mobile>=MaxMovingInstances : solid>=MaxInstances)continue;
            if(total+c.triangles>MaxTriangles)continue;
            candidates.Add(c);
            total+=c.triangles;
            if(c.mobile)mobile++;else solid++;
        }
        fixtureCandidates.Clear();
    }
}
