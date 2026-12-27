using UnityEngine;

internal sealed partial class DxrTerrain
{
    // Rotating a child of a nonuniformly scaled aircraft part can shear
    // the mesh. A single rotation and lossyScale cannot encode that basis.
    // Mirror only the affected part of the transform chain. No extra mesh,
    // renderer, instance ID or ray mask is needed.
    const int MaxProxyParents=8;

    static bool Skewed(Vector3 a,Vector3 b)
    {
        float d=Vector3.Dot(a,b);
        return d*d>1e-10f*a.sqrMagnitude*b.sqrMagnitude;
    }

    // Reflection and a child's rotation need not commute. Even orthogonal
    // world axes can disagree with the rotation and signed scale Unity returns.
    // Compare the three actual TRS columns, including their signs. A determinant
    // test alone misses two flipped axes. Ignore translation and roundoff.
    static bool SameAxis(Vector3 actual,float x,float y,float z)
    {
        return (actual-new Vector3(x,y,z)).sqrMagnitude<=1e-10f*actual.sqrMagnitude;
    }

    static bool ProxyBasis(Transform source)
    {
        var m=source.localToWorldMatrix;
        var x=new Vector3(m.m00,m.m10,m.m20);
        var y=new Vector3(m.m01,m.m11,m.m21);
        var z=new Vector3(m.m02,m.m12,m.m22);
        if(Skewed(x,y) || Skewed(y,z) || Skewed(z,x))return false;
        var trs=Matrix4x4.TRS(Vector3.zero,source.rotation,source.lossyScale);
        return SameAxis(x,trs.m00,trs.m10,trs.m20) &&
            SameAxis(y,trs.m01,trs.m11,trs.m21) &&
            SameAxis(z,trs.m02,trs.m12,trs.m22);
    }

    static int ProxyParents(Transform source)
    {
        int count=0;
        while(source && count<MaxProxyParents && !ProxyBasis(source))
        {
            source=source.parent;
            if(source)count++;
        }
        return count;
    }

    // Only collection and relative-frame registration may allocate nodes.
    // Every link belongs to one proxy and is retired with that renderer.
    static Transform ProxyParent(Transform root,int count)
    {
        for(int i=0;i<count;i++)
        {
            var go=new GameObject("SPG DXR part transform") { hideFlags=HideFlags.HideAndDontSave };
            go.transform.SetParent(root,false);
            root=go.transform;
        }
        return root;
    }

    static GameObject ProxyOwner(Transform leaf,int count)
    {
        for(int i=0;i<count;i++)leaf=leaf.parent;
        return leaf.gameObject;
    }

    // Copy only the linear transforms. The top node carries the renderer's
    // actual position in the chosen frame. This avoids replaying large parent
    // translations after a rebase. Spare nodes are identities after detachment.
    static bool SyncProxyChain(Transform leaf,Transform source,int count,Vector3 position)
    {
        bool changed=false;
        // Kept nodes may outlive the original pose or hierarchy. Collapse at
        // the first safe basis, never at an arbitrary new mirrored ancestor.
        int collapse=Mathf.Min(count,ProxyParents(source));
        for(int i=0;i<=count;i++)
        {
            bool top=i==count;
            var p=top ? position : Vector3.zero;
            var q=!source ? Quaternion.identity : i==collapse ? source.rotation : source.localRotation;
            var s=!source ? Vector3.one : i==collapse ? source.lossyScale : source.localScale;
            if(!leaf.localPosition.Equals(p) || !leaf.localRotation.Equals(q) || !leaf.localScale.Equals(s))
            {
                leaf.SetLocalPositionAndRotation(p,q);
                leaf.localScale=s;
                changed=true;
            }
            if(top)break;
            leaf=leaf.parent;
            source=source && i<collapse ? source.parent : null;
        }
        return changed;
    }
}
