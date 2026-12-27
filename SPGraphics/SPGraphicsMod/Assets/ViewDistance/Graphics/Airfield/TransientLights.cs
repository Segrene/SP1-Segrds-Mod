using System;
using System.Collections.Generic;
using System.Reflection;
using SgModUi;
using UnityEngine;
using Object=UnityEngine.Object;

// Visual only. Source particles, force, heat and engine inputs belong to the game.
internal sealed class TransientLights
{
    struct Jet {internal Component engine;internal ParticleSystem plume;}
    struct Pulse
    {
        internal Component source;
        internal ParticleSystem core;
        internal float born,scale,lastAge;
        internal bool stopped;
        internal void Start(float now,float age)
        {
            born=now-age;
            lastAge=age;
            scale=Mathf.Clamp(Mathf.Sqrt(Mathf.Abs(core.main.startSize.constantMax)*0.2f),0.72f,2.6f);
            stopped=false;
        }
    }
    readonly List<Jet> jets=new List<Jet>();
    readonly List<Pulse> flashes=new List<Pulse>();
    readonly Light[] pool=new Light[8];
    readonly float[] best=new float[8];
    Type engine,explosion,breakup;
    SPGContentPack.EffectProfile profile;
    FieldInfo plume,percent;
    Transform craft;
    const float FlashInterval=0.082f;
    float nextJet,nextFlash,nextBreakup;
    bool failed;
    internal int Burners {get;private set;}
    internal int Blasts {get;private set;}
    internal Light[] Pool {get{return pool;}}

    void Detect(Type type,float now)
    {
        if(type==null)return;
        foreach(Component c in Object.FindObjectsByType(type,FindObjectsSortMode.None))
        {
            if(!c || !c.gameObject.activeInHierarchy)continue;
            bool seen=false;
            foreach(var f in flashes)if(c==f.source){seen=true;break;}
            if(seen)continue;
            var ps=c.GetComponentInChildren<ParticleSystem>();
            if(type==explosion)
                foreach(var system in c.GetComponentsInChildren<ParticleSystem>())
                    if(system.name.IndexOf(profile.core,StringComparison.OrdinalIgnoreCase)>=0){ps=system;break;}
            if(!ps || (!ps.isPlaying && ps.particleCount==0))continue;
            var pulse=new Pulse {source=c,core=ps};
            pulse.Start(now,ps.time);
            flashes.Add(pulse);
        }
    }

    // Keep the first scan immediate. When both timers are due, let the
    // second search run one frame later, unless it is already overdue or
    // a frame spans the entire interval. Never shorten either interval.
    void ScanFlashes(float now,float dt)
    {
        bool first=now>=nextFlash;
        bool second=now>=nextBreakup && (!first || nextBreakup<=0 ||
            nextBreakup<nextFlash || dt>=FlashInterval);
        if(first){nextFlash=now+FlashInterval;Detect(explosion,now);}
        if(second){nextBreakup=now+FlashInterval;Detect(breakup,now);}
    }

    void Submit(int first,Vector3 pos,Color tint,float range,float power,Vector3 eye)
    {
        float d=(eye-pos).sqrMagnitude;
        if(d>1800*1800 || power<0.008f)return;
        float score=power*range/(4+d);
        int slot=first;
        for(int j=first+1;j<first+4;j++)if(best[j]<best[slot])slot=j;
        if(score<=best[slot])return;
        best[slot]=score;
        var lamp=pool[slot];
        if(!lamp)
        {
            var go=new GameObject(first==0?"SPG reheat":"SPG flash"){hideFlags=HideFlags.HideAndDontSave};
            pool[slot]=lamp=go.AddComponent<Light>();
            lamp.type=LightType.Point;
            lamp.shadows=LightShadows.None;
            lamp.renderMode=LightRenderMode.ForcePixel;
        }
        lamp.transform.position=pos;
        lamp.color=tint;
        lamp.range=range;
        lamp.intensity=power;
        lamp.enabled=true;
    }

    internal void ResetFailure(){failed=false;}

    internal void Update(SPGraphics host,Camera camera,Transform player,SPGraphics.Options o)
    {
        if(failed)return;
        profile=host.Content?.effects;
        if(profile==null || (!o.burnerLight && !o.blastLight)){Release();return;}
        try
        {
            if(engine==null)
            {
                engine=GameUi.FindType("Assets.Scripts.Parts.Modifiers.JetEngineAfterburningScript");
                var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                plume=engine.GetField("_afterburningSmokeSystem",flags);
                percent=engine.GetField("_afterBurnerPercent",flags);
                explosion=GameUi.FindType("Assets.Scripts.Explosions.ExplosionBaseScript");
                breakup=GameUi.FindType("Assets.Scripts.Airport.ExplosionScript");
            }
            float now=Time.time;
            var eye=camera.transform.position;
            Array.Clear(best,0,best.Length);
            if(o.burnerLight && (now>=nextJet || player!=craft))
            {
                craft=player;
                nextJet=now+1.25f;
                jets.Clear();
                foreach(Component c in Object.FindObjectsByType(engine,FindObjectsSortMode.None))
                {
                    var ps=plume?.GetValue(c) as ParticleSystem;
                    if(ps)jets.Add(new Jet{engine=c,plume=ps});
                }
            }
            if(o.burnerLight)foreach(var jet in jets)
            {
                var ps=jet.plume;
                if(!jet.engine || !ps || !ps.gameObject.activeInHierarchy || !ps.emission.enabled ||
                   (ps.transform.position-eye).sqrMagnitude>600*600)continue;
                float gain=Mathf.Clamp01((float)percent.GetValue(jet.engine));
                var p=ps.transform;
                float scale=Mathf.Clamp(Mathf.Abs(p.lossyScale.x),0.45f,2);
                var axis=p.forward;
                var tint=Color.Lerp(SPGContentPack.Tint(profile.idle),SPGContentPack.Tint(profile.hot),gain);
                Submit(0,p.position+axis*scale*(0.35f+1.1f*gain),tint,scale*(profile.jet.x+profile.jet.y*gain),
                    gain*(profile.jet.z+profile.jet.w*Mathf.Sin(89*now+p.position.x)),eye);
            }
            if(o.blastLight)ScanFlashes(now,Time.deltaTime);
            for(int i=flashes.Count-1;i>=0;i--)
            {
                var f=flashes[i];
                if(!f.source || !f.core || !f.source.gameObject.activeInHierarchy || !o.blastLight)
                {flashes.RemoveAt(i);continue;}
                // A reused source can stop and play again between updates.
                // A looping effect wrapping its clock is still the same pulse.
                var ps=f.core;
                bool playing=ps.isPlaying;
                if(!playing && !ps.isPaused && ps.particleCount==0)
                {
                    f.stopped=true;
                    flashes[i]=f;
                    continue;
                }
                float age=ps.time;
                if(playing && (f.stopped || (age+0.0001f<f.lastAge && !ps.main.loop)))
                    f.Start(now,age);
                f.lastAge=age;
                flashes[i]=f;
                float t=(now-f.born)/profile.blast.w;
                if(t>=1 || t<0)continue;
                float v=1-t;
                Submit(4,f.core.transform.position+Vector3.up*(0.75f+1.8f*t)*f.scale,
                    Color.Lerp(SPGContentPack.Tint(profile.flash),SPGContentPack.Tint(profile.embers),Mathf.Clamp01(3*t)),
                    (profile.blast.x+profile.blast.y*t)*f.scale,profile.blast.z*v*v*v,eye);
            }
            Burners=Blasts=0;
            for(int j=0;j<pool.Length;j++)
                if(best[j]>0){if(j<4)Burners++;else Blasts++;}
                else if(pool[j])pool[j].enabled=false;
        }
        catch(Exception e){failed=true;Release();Debug.LogWarning("[ViewDistance] Effect lighting disabled: "+e);}
    }
    internal void Release()
    {
        for(int i=0;i<pool.Length;i++)if(pool[i])
        {
            pool[i].enabled=false;
            Object.Destroy(pool[i].gameObject);
            pool[i]=null;
        }
        craft=null;profile=null;jets.Clear();flashes.Clear();Burners=Blasts=0;nextJet=nextFlash=nextBreakup=0;
    }
}
