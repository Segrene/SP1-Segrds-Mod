using System;
using System.Collections.Generic;
using UnityEngine;

// Version 1 contains values only. No type, callback, shader or file named
// by a provider is loaded. All supported operations live in the renderer.
#pragma warning disable 0649 // Populated from the versioned manifest.
[Serializable]
internal sealed class SPGContentPack
{
    [Serializable] internal sealed class SkyProfile { public float aerial,shafts,night; }
    [Serializable] internal sealed class TerrainProfile
    {
        public string shaderPrefix;
        public string[] ice,sand;
    }
    [Serializable] internal sealed class AircraftProfile
    {
        public string paintShader,canopy,glassShader,bulb,bulbShader;
        public int palette;
        public string[] dials;
        public Vector4 gloss;
        public Vector3 tint,contactSize,dialColor;
        public float dialDay,dialNight,dialRange,bulbDay,bulbNight;
    }
    [Serializable] internal sealed class EffectProfile
    {
        public string core;
        public Vector3 idle,hot,flash,embers;
        public Vector4 jet,blast;
    }
    [Serializable] internal sealed class Rule
    {
        public string material,renderer,exceptRoot;
        public bool prefix,rendererPrefix;
        public int role;
        public float metallic,smoothness;
        internal bool Matches(string name,string obj)
        {
            if(prefix?!name.StartsWith(material,StringComparison.Ordinal):name!=material)return false;
            return string.IsNullOrEmpty(renderer) ||
                (rendererPrefix?obj.StartsWith(renderer,StringComparison.Ordinal):obj==renderer);
        }
    }
    [Serializable] internal sealed class Attachment
    {
        public string[] names;
        public Vector3 color,opposite;
        public float height,radius,shortSpan,longSpan,split,rangeScale,smallRadius,power,angle,inner;
    }
    [Serializable] internal struct Bulb
    {
        public string anchor;
        public Vector3 position,color,step;
        public float radius,threshold;
        public int count;
        public bool cross;
    }
    [Serializable] internal struct Box
    {
        public Vector3 position,size,color,step;
        public Quaternion rotation;
        public int count;
        public bool cross;
    }
    [Serializable] internal struct Spot
    {
        public string name;
        public Vector3 position,aim,color;
        public float range,angle,inner,power,crossPower;
        public bool cross;
    }
    [Serializable] internal sealed class Fixtures
    {
        public Bulb[] bulbs;
        public Box[] boxes;
        public Spot[] spots;

        internal Dictionary<string,Airfield.Geometry> Draw(Airfield.Geometry glow,Airfield.Geometry metal,bool cross)
        {
            Dictionary<string,Airfield.Geometry> moving=null;
            foreach(var b in bulbs)
            {
                if(b.cross && !cross)continue;
                var batch=glow;
                if(b.anchor!=null)
                {
                    if(moving==null)moving=new Dictionary<string,Airfield.Geometry>(StringComparer.Ordinal);
                    if(!moving.TryGetValue(b.anchor,out batch))
                        moving.Add(b.anchor,batch=new Airfield.Geometry());
                }
                for(int i=0;i<Math.Max(1,b.count);i++)
                    batch.Bulb(b.position+b.step*i,b.radius,Tint(b.color),b.threshold);
            }
            foreach(var b in boxes)
                if(!b.cross || cross)
                    for(int i=0;i<Math.Max(1,b.count);i++)
                        metal.Box(b.position+b.step*i,b.size,Tint(b.color),
                            b.rotation.Equals(default(Quaternion))?Quaternion.identity:b.rotation);
            return moving;
        }
    }
    [Serializable] internal sealed class Bay
    {
        public Vector3 start,minimum,maximum,white,amber;
        public Vector3 interiorMin,interiorMax;
        public float floorBounce;
        public Vector4 striping;
        public float spacingX,spacingZ,fadeX,fadeZ,range,power,angle,inner;
        public int columns,rows;
    }
    [Serializable] internal sealed class Strip
    {
        public string terrain;
        public Vector3 color;
        public float halfWidth,halfLength,waviness,frequency,lift,maxSlope;
    }
    [Serializable] internal sealed class Site
    {
        public string root,hull,guard,rendererGuard,hide;
        public Vector3 position,exclude;
        public bool absolute,useBay,useEarth;
        public float heading,excludeRadius;
        public int housing;
        public Fixtures fixtures;
        public Strip earth;
        public Bay bay;
        public Vector3 approach;
    }
    [Serializable] internal sealed class Row
    {
        public float start,step,x,y,range,power,near,far;
        public int count,warningCount;
        public Vector3 color,warning;
        internal Color At(int i)
        {
            return Tint(i<warningCount || i>=count-warningCount?warning:color);
        }
    }
    [Serializable] internal sealed class Airport
    {
        public string root,anchor,guard,label;
        public Vector3 datum,glassTint;
        public Vector4 bounds,wear,edge,taxi,lanes,edgeTint,taxiTint,pool;
        public float distance,shadowY,housingMetallic,housingSmoothness;
        public Row center,side,threshold;
        public Fixtures fixtures;
        public Rule[] rules;
    }

    public int version;
    public string name,vertexShader;
    // Omitted sky coefficients are zero. All other profiles are opt-in.
    public bool useTerrain,useAircraft,useEffects,useAirport,useSites;
    public SkyProfile sky;
    public bool water;
    public Vector3 waterSpecular;
    public TerrainProfile terrain;
    public AircraftProfile aircraft;
    public EffectProfile effects;
    public Airport airport;
    public Rule[] materials;
    public Vector4[] finishes;
    public Vector4 deck;
    public Site[] sites;
    public Attachment[] attachments;

    internal bool External;
    internal Texture2D Paving,Basalt;
    internal string Name {get{return name;}}
    internal SkyProfile Sky {get{return sky;}}
    internal bool Available {get{return ((sites.Length==0 && airport==null && terrain==null) || Paving) &&
                                           (terrain==null || Basalt);}}
    internal static Color Tint(Vector3 rgb){return new Color(rgb.x,rgb.y,rgb.z);}
    internal bool Ground(Terrain t,out bool icy,out bool sandy)
    {
        icy=sandy=false;
        if(terrain==null || !t || !t.materialTemplate || !t.materialTemplate.shader ||
           !t.materialTemplate.shader.name.StartsWith(terrain.shaderPrefix,StringComparison.Ordinal))return false;
        string target=t.name;
        foreach(var token in terrain.ice)if(target.IndexOf(token,StringComparison.OrdinalIgnoreCase)>=0){icy=true;break;}
        foreach(var token in terrain.sand)if(target.IndexOf(token,StringComparison.OrdinalIgnoreCase)>=0){sandy=true;break;}
        return true;
    }

    static void Check(bool ok,string section)
    {
        if(!ok)throw new ArgumentException("Invalid content section: "+section);
    }
    static bool Bounded(float x,float max=1000000){return x>=-max && x<=max;}
    static bool Positive(float x,float max=10000){return x>0 && x<=max;}
    static bool Valid(Vector3 v){return Bounded(v.x) && Bounded(v.y) && Bounded(v.z);}
    static bool Valid(Vector4 v){return Valid((Vector3)v) && Bounded(v.w);}
    static bool Colour(Vector3 v){return v.x>=0 && v.y>=0 && v.z>=0 && v.x<=4 && v.y<=4 && v.z<=4;}
    static bool Text(string s){return !string.IsNullOrWhiteSpace(s) && s.Length<=160;}
    static void Names(string[] items,string label)
    {
        Check(items!=null,label+" is missing");
        Check(items.Length<=64,label+" has too many selectors");
        foreach(var item in items)Check(Text(item),label+" contains an empty selector");
    }
    static void Rules(Rule[] items,int max)
    {
        Check(items!=null && items.Length<=256,"material list");
        foreach(var item in items)Check(item!=null && Text(item.material) && item.role>=-1 && item.role<=max &&
            item.metallic>=0 && item.metallic<=1 && item.smoothness>=0 && item.smoothness<=1,"material");
    }
    internal const int MaxBulbs=8192, MaxSpots=32;
    internal static bool CanAttach(int bulbs,int spots,bool pair)
    {
        return bulbs<=MaxBulbs-(pair?2:1) && (!pair || spots<=MaxSpots-2);
    }

    static void Layout(Fixtures f,bool primary,bool ship=false)
    {
        Check(f!=null,"fixtures");
        f.bulbs=f.bulbs ?? Array.Empty<Bulb>();
        f.boxes=f.boxes ?? Array.Empty<Box>();
        f.spots=f.spots ?? Array.Empty<Spot>();
        Check(f.spots.Length<=MaxSpots,"spot count");
        // Each bulb emits four vertices, each housing emits 24. Keep both
        // batches within the default 16-bit mesh index format.
        int count=0;
        HashSet<string> anchors=null;
        foreach(var b in f.bulbs)
        {
            Check(Valid(b.position) && Valid(b.step) && Colour(b.color) && Positive(b.radius,100) &&
                Bounded(b.threshold,2) && b.count>=0 && b.count<=MaxBulbs,"bulb");
            count+=Math.Max(1,b.count);
            Check(count<=MaxBulbs,"bulb count");
            if(b.anchor!=null)
            {
                // Local rows share the site budget. Bound the separate renderer count too.
                Check(ship && Text(b.anchor) && b.anchor.IndexOf('/')<0 && b.anchor!="." && b.anchor!=".." &&
                    !b.cross && b.threshold==0,"bulb anchor");
                if(anchors==null)anchors=new HashSet<string>(StringComparer.Ordinal);
                anchors.Add(b.anchor);
                Check(anchors.Count<=32,"bulb anchor count");
            }
        }
        count=0;
        foreach(var b in f.boxes)
        {
            var q=b.rotation;
            Check(Valid(b.position) && Valid(b.step) && Colour(b.color) && Positive(b.size.x) &&
                Positive(b.size.y) && Positive(b.size.z) && b.count>=0 && b.count<=2600 &&
                (q.Equals(default(Quaternion)) || Mathf.Abs(Quaternion.Dot(q,q)-1)<.001f),"housing");
            count+=Math.Max(1,b.count);
            Check(count<=2600,"housing count");
        }
        foreach(var l in f.spots)
        {
            Vector3 axis=l.aim-l.position;
            Check(Text(l.name) && Valid(l.position) && Valid(l.aim) && axis.sqrMagnitude>1e-6f &&
                (!primary || Vector3.Cross(axis.normalized,Vector3.forward).sqrMagnitude>1e-6f) &&
                Colour(l.color) && Positive(l.range,2000) && Positive(l.angle,175) && l.inner>=0 &&
                l.inner<=l.angle && Positive(l.power,100) && (!primary || Positive(l.crossPower,100)),"spot");
        }
    }
    static void ValidateRow(Row row)
    {
        Check(row!=null && Positive(row.step) && row.count>0 && row.count<=8192 &&
            row.warningCount>=0 && row.warningCount<=row.count && Bounded(row.start) &&
            Bounded(row.x) && Bounded(row.y) && Bounded(row.near) && Bounded(row.far) && Colour(row.color) && Colour(row.warning) &&
            Positive(row.range,500) && Positive(row.power,100),"light row");
    }

    internal void Bind(Texture2D paving,Texture2D basalt)
    {
        Check(version==1,"unsupported or missing version");
        Check(Text(name) && name.Length<=64 && name.IndexOfAny(new[]{'<','>','\r','\n','\t'})<0,"invalid or missing name");
        sky=sky ?? new SkyProfile();
        Check(sky.aerial>=0 && sky.aerial<=2 && sky.shafts>=0 && sky.shafts<=2 &&
            sky.night>=0 && sky.night<=2,"sky");
        Check(!water || (Colour(waterSpecular) && waterSpecular.sqrMagnitude>0),"missing or invalid waterSpecular");
        Check(useTerrain || useAircraft || useEffects || useAirport || useSites || water ||
            sky.aerial>0 || sky.shafts>0 || sky.night>0,"no active content");
        if(!useTerrain)terrain=null;
        if(!useAircraft)aircraft=null;
        if(!useEffects)effects=null;
        if(!useAirport)airport=null;
        if(!useSites)
        {
            sites=Array.Empty<Site>();
            materials=null;
            attachments=null;
            finishes=null;
        }
        Check(!useTerrain || terrain!=null,"missing terrain profile");
        Check(!useAircraft || aircraft!=null,"missing aircraft profile");
        Check(!useEffects || effects!=null,"missing effects profile");
        Check(!useAirport || airport!=null,"missing airport profile");
        Check(!useSites || (sites!=null && sites.Length>0),"missing or empty sites");
        if(terrain!=null)
        {
            Check(Text(terrain.shaderPrefix),"missing terrain.shaderPrefix");
            Names(terrain.ice,"terrain.ice");Names(terrain.sand,"terrain.sand");
        }
        if(aircraft!=null)
        {
            var a=aircraft;
            Check(Text(a.paintShader) && a.palette>0 && a.palette<=4096 && Text(a.canopy) &&
                Text(a.glassShader) && Text(a.bulb) && Text(a.bulbShader) && Colour(a.tint) &&
                Valid(a.gloss) && a.gloss.z>=0 && a.gloss.z<=a.gloss.w && a.gloss.w<=1 &&
                Valid(a.contactSize) && Positive(a.contactSize.x) && Positive(a.contactSize.z) &&
                Colour(a.dialColor) && Positive(a.dialRange,20) && Bounded(a.dialDay,10) &&
                Bounded(a.dialNight,10) && Bounded(a.bulbDay,10) && Bounded(a.bulbNight,10),"aircraft");
            Names(a.dials,"aircraft.dials");
        }
        if(effects!=null)Check(Text(effects.core) && Colour(effects.hot) && Colour(effects.idle) &&
            Colour(effects.flash) && Colour(effects.embers) && Valid(effects.jet) && Valid(effects.blast) &&
            Positive(effects.jet.x,500) && Positive(effects.jet.x+effects.jet.y,500) &&
            Positive(effects.jet.z,100) && Bounded(effects.jet.w,effects.jet.z) &&
            Positive(effects.blast.x,500) && Positive(effects.blast.x+effects.blast.y,500) &&
            Positive(effects.blast.z,100) && Positive(effects.blast.w,10),"effects");
        if(airport!=null)
        {
            var a=airport;
            Check(Text(a.root) && Text(a.anchor) && Text(a.guard) && Text(a.label) && Valid(a.datum) &&
                Valid(a.bounds) && a.bounds.x<a.bounds.y && a.bounds.z<a.bounds.w && Valid(a.edge) &&
                Positive(a.edge.z) && Valid(a.taxi) && Positive(a.taxi.z) && Valid(a.lanes) &&
                Valid(a.wear) && Positive(a.wear.z) && Valid(a.edgeTint) && Valid(a.taxiTint) &&
                Valid(a.pool) && Bounded(a.shadowY) && Positive(a.distance,100000) && Colour(a.glassTint) &&
                a.housingMetallic>=0 && a.housingMetallic<=1 && a.housingSmoothness>=0 &&
                a.housingSmoothness<=1,"airport");
            Layout(a.fixtures,true);Rules(a.rules,2);
            ValidateRow(a.center);ValidateRow(a.side);ValidateRow(a.threshold);
            Check(a.threshold.near<a.threshold.far,"threshold");
        }
        if(sites.Length>0)
        {
            Check(sites.Length<=64 && Text(vertexShader) && finishes!=null && finishes.Length==11 &&
                deck.x>=0 && deck.x<=4 && deck.y>=0 && deck.y<=1 && deck.z>=0 && deck.z<=1 &&
                deck.w>=0 && deck.w<=4 && attachments!=null && attachments.Length<=32,"sites");
            Rules(materials,10);
            foreach(var v in finishes)Check(Valid(v) && v.x>=0 && v.x<=4 && v.y>=0 &&
                v.y<=1 && v.z>=0 && v.z<=1,"finish");
            foreach(var r in attachments)
            {
                Check(r!=null && Colour(r.color) && Colour(r.opposite) && Bounded(r.height) &&
                    Bounded(r.shortSpan) && Bounded(r.longSpan) && Bounded(r.split) &&
                    Bounded(r.rangeScale,100) && Positive(r.radius,100) && (r.rangeScale==0 ||
                    (Positive(r.rangeScale,100) && Positive(r.smallRadius,100) && Positive(r.power,100) &&
                    Positive(r.angle,175) && r.inner>=0 && r.inner<=r.angle &&
                    Positive(r.shortSpan*r.rangeScale,2000) && Positive(r.longSpan*r.rangeScale,2000))),"attachment");
                Names(r.names,"attachments.names");
            }
            foreach(var s in sites)
            {
                Check(s!=null && (Text(s.root)!=Text(s.hull)) && Valid(s.position) && Bounded(s.heading) &&
                    Valid(s.exclude) && Bounded(s.excludeRadius) && s.housing>=0 && s.housing<=10 &&
                    Valid(s.approach),"site");
                Layout(s.fixtures,false,Text(s.hull));
                if(!s.useEarth)s.earth=null;
                if(!s.useBay)s.bay=null;
                Check(!s.useEarth || s.earth!=null,"terrain strip");
                Check(!s.useBay || s.bay!=null,"interior lighting");
                var e=s.earth;
                if(e!=null)Check(Text(e.terrain) && Colour(e.color) && Positive(e.halfWidth) &&
                    Positive(e.halfLength) && Bounded(e.waviness) && Bounded(e.frequency) &&
                    Bounded(e.lift) && Positive(e.maxSlope),"terrain strip");
                var b=s.bay;
                if(b!=null)Check(Valid(b.start) && Valid(b.minimum) && Valid(b.maximum) && Colour(b.white) &&
                    Colour(b.amber) && Valid(b.interiorMin) && Valid(b.interiorMax) && Valid(b.striping) &&
                    Positive(b.spacingX) && Positive(b.spacingZ) && b.fadeX>=0 && b.fadeX<b.spacingX &&
                    b.fadeZ>=0 && b.fadeZ<b.spacingZ && b.columns>0 && b.columns<=256 && b.rows>0 &&
                    b.rows<=256 && Positive(b.range) && Positive(b.power,100) && Positive(b.angle,175) &&
                    b.floorBounce>=0 && b.floorBounce<=0.15f &&
                    b.inner>=0 && b.inner<=b.angle,"interior lighting");
            }
        }
        Paving=useSites || useAirport || useTerrain ? paving : null;
        Basalt=useTerrain ? basalt : null;
        Check(!(useSites || useAirport || useTerrain) || Paving,"missing paving texture");
        Check(!useTerrain || Basalt,"missing basalt texture");
    }
}
#pragma warning restore 0649
