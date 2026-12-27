using System;
using System.Reflection;
using UnityEngine;
using Object=UnityEngine.Object;

public static partial class ViewDistanceTests
{
    static void TestDxrProxyHierarchy()
    {
        var type=typeof(SPGraphics).Assembly.GetType("DxrTerrain",true);
        const BindingFlags methods=BindingFlags.Static|BindingFlags.NonPublic;
        var count=(Func<Transform,int>)Delegate.CreateDelegate(typeof(Func<Transform,int>),type.GetMethod("ProxyParents",methods));
        var parent=(Func<Transform,int,Transform>)Delegate.CreateDelegate(
            typeof(Func<Transform,int,Transform>),type.GetMethod("ProxyParent",methods));
        var owner=(Func<Transform,int,GameObject>)Delegate.CreateDelegate(
            typeof(Func<Transform,int,GameObject>),type.GetMethod("ProxyOwner",methods));
        var sync=(Func<Transform,Transform,int,Vector3,bool>)Delegate.CreateDelegate(
            typeof(Func<Transform,Transform,int,Vector3,bool>),type.GetMethod("SyncProxyChain",methods));
        var scene=new GameObject("SPG transform test").transform;
        var proxies=new GameObject("SPG test proxy root").transform;
        Transform Child(Transform root)
        {
            var child=new GameObject("SPG test part").transform;
            child.SetParent(root,false);
            return child;
        }
        try
        {
            scene.SetPositionAndRotation(new Vector3(12,7418,-42),Quaternion.Euler(5,30,15));
            var part=Child(scene);
            var joint=Child(part);
            var mesh=Child(joint);
            part.localScale=new Vector3(2,1,1);
            joint.localPosition=new Vector3(.5f,1,0);
            mesh.localPosition=new Vector3(.2f,.6f,.1f);
            Check(count(mesh)==0,"aligned nonuniform scale needs no extra node");
            joint.localRotation=Quaternion.Euler(0,0,-26.56505f);
            mesh.localRotation=Quaternion.Euler(0,12,0);
            int n=count(mesh);
            Check(n==2,"rotated wing needs two local transforms");
            var atlas=Child(parent(proxies,n));
            var local=Child(parent(proxies,n));
            void Verify(Transform proxy,Vector3 origin)
            {
                Vector3 p=mesh.position-origin;
                sync(proxy,mesh,n,p);
                Check((proxy.position-p).sqrMagnitude<1e-9f,"relative translation");
                foreach(var v in new[]{Vector3.right,Vector3.up,Vector3.forward,new Vector3(1,-2,3)})
                {
                    var expected=mesh.localToWorldMatrix.MultiplyVector(v);
                    var actual=proxy.localToWorldMatrix.MultiplyVector(v);
                    Check((expected-actual).sqrMagnitude<1e-9f,"proxy linear transform");
                }
            }
            Verify(atlas,Vector3.zero);
            Verify(local,scene.position);
            joint.localRotation=Quaternion.Euler(0,0,18);
            Verify(atlas,Vector3.zero);
            Verify(local,scene.position);
            mesh.SetParent(scene,false);
            Check(count(mesh)==0,"detached part no longer sheared");
            Verify(local,scene.position);
            Verify(atlas,Vector3.zero);
            Object.DestroyImmediate(owner(local,n));
            Check(!local && atlas && proxies.childCount==1 && mesh,"retire local chain alone");
            Object.DestroyImmediate(owner(atlas,n));
            Check(!atlas && proxies.childCount==0 && mesh,"retire atlas chain alone");

            var lower=Child(scene);
            var wheel=Child(lower);
            wheel.localPosition=new Vector3(.18f,-.42f,.07f);
            float BasisError(Matrix4x4 candidate)
            {
                var source=wheel.localToWorldMatrix;
                float worst=0;
                foreach(var axis in new[]{Vector3.right,Vector3.up,Vector3.forward})
                    worst=Mathf.Max(worst,(source.MultiplyVector(axis)-candidate.MultiplyVector(axis)).magnitude);
                return worst;
            }
            void CheckMirror(Vector3 scale,float yaw)
            {
                lower.localScale=scale;
                wheel.localRotation=Quaternion.Euler(0,yaw,0);
                // All these poses have orthogonal columns. The old test
                // stopped at the wheel and always submitted this single TRS.
                var basis=wheel.localToWorldMatrix;
                var x=basis.MultiplyVector(Vector3.right);
                var y=basis.MultiplyVector(Vector3.up);
                var z=basis.MultiplyVector(Vector3.forward);
                Check(Mathf.Abs(Vector3.Dot(x,y))<1e-5f && Mathf.Abs(Vector3.Dot(x,z))<1e-5f &&
                    Mathf.Abs(Vector3.Dot(y,z))<1e-5f,"orthogonal mirror control");
                float before=BasisError(Matrix4x4.TRS(Vector3.zero,wheel.rotation,wheel.lossyScale));
                int links=count(wheel);
                var proxy=Child(parent(proxies,links));
                Vector3 p=wheel.position-scene.position;
                sync(proxy,wheel,links,p);
                float after=BasisError(proxy.localToWorldMatrix);
                Debug.Log("[ViewDistanceTests] DXR basis scale="+scale+" yaw="+yaw+
                    " oldParents=0 oldMax="+before.ToString("G9")+" parents="+links+" newMax="+after.ToString("G9"));
                Check(before<=1e-5f || links>0,"a lossy mirror needs local transforms");
                Check(after<=1e-5f && (proxy.position-p).sqrMagnitude<1e-9f,"mirrored wheel basis and position");
                if(scale==Vector3.one)Check(links==0,"ordinary rotation stays flat");
                if(links>0)
                {
                    wheel.localRotation=Quaternion.identity;
                    sync(proxy,wheel,links,p);
                    Check(BasisError(proxy.localToWorldMatrix)<=1e-5f,"aligned wheel reuses its chain");
                }
                Object.DestroyImmediate(owner(proxy,links));
            }
            CheckMirror(Vector3.one,45);
            CheckMirror(new Vector3(-1,1,1),0);
            CheckMirror(new Vector3(-1,1,1),45);
            CheckMirror(new Vector3(-1,-1,1),45);
            Check(proxies.childCount==0,"retire mirror controls");
        }
        finally {Object.DestroyImmediate(proxies.gameObject);Object.DestroyImmediate(scene.gameObject);}
    }

    static void TestLiveLensClip()
    {
        var method=typeof(SPGraphics).Assembly.GetType("DxrTerrain",true)
            .GetMethod("LiveNear",BindingFlags.Static|BindingFlags.NonPublic);
        var clip=(Func<Camera,Camera,bool,Vector4>)Delegate.CreateDelegate(
            typeof(Func<Camera,Camera,bool,Vector4>),method);
        var world=new GameObject("SPG guide world").AddComponent<Camera>();
        var close=new GameObject("SPG guide plane").AddComponent<Camera>();
        try
        {
            world.depth=0;
            close.depth=1;
            close.clearFlags=CameraClearFlags.Depth;
            close.nearClipPlane=.1f;
            foreach(float split in new[]{.4f,10f,100f})
            {
                world.nearClipPlane=close.farClipPlane=split;
                var shared=clip(world,close,false);
                var rr=clip(world,close,true);
                CheckNear(shared.x,.1f,1e-6f,"shared guide starts at the close lens");
                CheckNear(rr.x,split,1e-6f,"RR world starts at the world lens");
                CheckNear(rr.y,.1f,1e-6f,"RR close guide starts at the close lens");
                CheckNear(clip(world,null,false).x,split,1e-6f,"unpaired world clip");
            }
            close.nearClipPlane=.22f;
            CheckNear(clip(world,close,false).x,.22f,1e-6f,"changed close clip");
            close.farClipPlane=10;
            CheckNear(clip(world,close,false).x,100,1e-6f,"mismatched split");
            close.farClipPlane=100;
            close.enabled=false;
            CheckNear(clip(world,close,false).x,100,1e-6f,"disabled close lens");
        }
        finally {Object.DestroyImmediate(close.gameObject);Object.DestroyImmediate(world.gameObject);}
    }

    static void TestSceneLayerMask()
    {
        var type=typeof(SPGraphics).Assembly.GetType("DxrTerrain",true);
        bool Dirty(object scene) => (bool)type.GetProperty("Dirty",Flags).GetValue(scene,null);
        const int initial=1<<21;
        int expanded=initial|(1<<31);
        foreach(bool add in new[]{true,false})
        {
            var scene=Activator.CreateInstance(type,true);
            int old=add?initial:expanded,current=add?expanded:initial;
            Call(scene,"CheckLayers",old,old);
            Check(!Dirty(scene),"stable mask must not trigger collection");
            Call(scene,"CheckLayers",old,current);
            Check(Dirty(scene),add?"added static layer":"removed static layer");
            Call(scene,"CheckLayers",current,current);
            Check(Dirty(scene),"mask check must not clear pending work");
        }
    }

    static void TestSplitLensReplacement()
    {
        var pass=Activator.CreateInstance(typeof(SPGReconstruction).Assembly.GetType("ReconstructionPass",true),true);
        var world=new GameObject("SPG history world").AddComponent<Camera>();
        var a=new GameObject("SPG history A").AddComponent<Camera>();
        var b=new GameObject("SPG history B").AddComponent<Camera>();
        try
        {
            Set(pass,"camera",world);
            Set(pass,"backend",4);
            world.depth=0;
            a.depth=b.depth=1;
            a.clearFlags=b.clearFlags=CameraClearFlags.Depth;
            bool Cut(Camera plane,float previous,float next)
            {
                Set(pass,"lastNear",previous);
                world.nearClipPlane=next;
                return (bool)Call(pass,"SplitCut",plane,new Vector3(2.9f,1.25f,0),1f,0f,1f/60);
            }
            a.farClipPlane=3f;
            b.farClipPlane=4.25f;
            Check(!Cut(a,3f,3f),"warm initial split");
            a.enabled=false;
            Check(!Cut(b,3f,4.25f),"replacement lens permits a continuous climb");
            b.farClipPlane=5.5f;
            Check(Cut(a,4.25f,5.5f),"disabled replacement must not reuse the former pair");
            Check(!Cut(b,5.5f,5.5f),"warm replacement split");
            b.farClipPlane=6.75f;
            Check(Cut(null,5.5f,6.75f),"detached lens must not inherit the last range");
        }
        finally
        {
            Object.DestroyImmediate(b.gameObject);
            Object.DestroyImmediate(a.gameObject);
            Object.DestroyImmediate(world.gameObject);
        }
    }
}
