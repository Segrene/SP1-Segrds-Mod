using System;
using UnityEngine;
using UnityEngine.Rendering;
using SgModUi;

[Serializable]
internal struct FilmSettings
{
    public bool lut,grain,bloom,flare;
    public int palette;
    public float mix,noise,glow,ghosts;
    public static FilmSettings Defaults
    {
        get {return new FilmSettings{palette=1,mix=70,noise=22,glow=28,ghosts=35};}
    }

    public void Clamp()
    {
        palette=Mathf.Clamp(palette,0,2);
        mix=Amount(mix);noise=Amount(noise);glow=Amount(glow);ghosts=Amount(ghosts);
    }
    static float Amount(float n){return float.IsNaN(n)||float.IsInfinity(n)?0:Mathf.Clamp(n,0,100);}
    internal bool Grade {get{return lut && palette!=0 && mix>0;}}
    internal bool Grain {get{return grain && noise>0;}}
    internal bool Bloom {get{return bloom && glow>0;}}
    internal bool Flare {get{return flare && ghosts>0;}}
    internal bool Active {get{return Grade || Grain || Bloom || Flare;}}
    static readonly string[] looks={"Neutral","Warm film","Cool film"};

    static bool AmountRow(string label,ref float value)
    {
        float next=Ui.SliderRow(label,value,0,100,value.ToString("0")+"%");
        if(Mathf.Approximately(next,value))return false;
        value=next;
        return true;
    }

    internal bool Draw(bool hdr,bool sources)
    {
        bool edited=Ui.Toggle(ref lut,"Color grading");
        if(lut)
        {
            edited|=Ui.Choice("Built-in LUT",ref palette,looks);
            if(palette!=0)edited|=AmountRow("LUT mix",ref mix);
        }
        edited|=Ui.Toggle(ref grain,"Film grain");
        if(grain)edited|=AmountRow("Grain",ref noise);
        if(hdr)
        {
            edited|=Ui.Toggle(ref bloom,"HDR bloom");
            if(bloom)edited|=AmountRow("Bloom",ref glow);
        }
        else Ui.Label("Bloom requires a verified HDR light source.");
        if(sources)
        {
            edited|=Ui.Toggle(ref flare,"Lens flare");
            if(flare)edited|=AmountRow("Flare",ref ghosts);
        }
        else Ui.Label("Lens flare requires light visibility.");
        return edited;
    }
}

// Shared display transform. Only the photo branch tone-maps. The flight
// source already includes stock camera effects and the night correction.
internal sealed class FilmPass : IDisposable
{
    readonly Material material;
    Texture3D lut;
    int palette;
    readonly Vector4[] lamps=new Vector4[4],tints=new Vector4[4];
    int count;
    static readonly int[] pyramid={
        Shader.PropertyToID("_SPGGlare0"),Shader.PropertyToID("_SPGGlare1"),
        Shader.PropertyToID("_SPGGlare2"),Shader.PropertyToID("_SPGGlare3")};

    internal FilmPass(Shader shader)
    {
        if(!shader || !shader.isSupported)throw new InvalidOperationException("Display shader unavailable");
        material=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
    }

    static Color Look(Color input,int look)
    {
        float y=input.r*.2126f+input.g*.7152f+input.b*.0722f;
        float toe=(1-y)*(1-y),mid=4*y*(1-y),high=y*y;
        Color split=look==1 ? new Color(.06f,-.006f,-.075f) : new Color(-.054f,.012f,.062f);
        Color shade=look==1 ? new Color(.015f,.026f,.052f) : new Color(.013f,.030f,.068f);
        Color c=Color.LerpUnclamped(new Color(y,y,y),input,look==1?.94f:.88f);
        c+=mid*(split+Color.white*(.065f*(y-.46f)))+toe*shade+high*(.25f*split);
        return new Color(Mathf.Clamp01(c.r),Mathf.Clamp01(c.g),Mathf.Clamp01(c.b),1);
    }

    void Palette(int look)
    {
        if(palette==look && (look==0 || lut))return;
        TerrainLighting.ReleaseResource(lut);
        lut=null;
        palette=look;
        if(look==0)return;
        lut=new Texture3D(32,32,32,TextureFormat.RGBAHalf,false){
            name="SPGraphics built-in LUT",hideFlags=HideFlags.HideAndDontSave,
            wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
        var cells=new Color[32*32*32];
        for(int z=0;z<32;z++)
            for(int y=0;y<32;y++)
                for(int x=0;x<32;x++)
                    cells[x+32*(y+32*z)]=Look(new Color(x/31f,y/31f,z/31f),look);
        lut.SetPixels(cells);
        lut.Apply(false,true);
        material.SetTexture("_CinemaLut",lut);
    }

    internal void ClearSources(){count=0;}

    internal void Source(Vector4 lamp,Vector4 tint)
    {
        if(!(lamp.z>0 && lamp.x>=0 && lamp.x<=1 && lamp.y>=0 && lamp.y<=1))return;
        int slot=count;
        while(slot>0 && lamps[slot-1].z<lamp.z)
        {
            if(slot<lamps.Length){lamps[slot]=lamps[slot-1];tints[slot]=tints[slot-1];}
            slot--;
        }
        if(slot>=lamps.Length)return;
        lamps[slot]=lamp;
        tints[slot]=tint;
        count=Math.Min(count+1,lamps.Length);
    }

    internal void Record(CommandBuffer cb,FilmSettings film,RenderTargetIdentifier src,
        RenderTargetIdentifier dst,RenderTargetIdentifier hdr,int w,int h,float factor,bool still,float seed,
        RenderTexture world=null,RenderTexture plane=null,RenderTexture visibility=null,bool flip=false,RenderTexture air=null)
    {
        Palette(film.Grade?film.palette:0);
        material.SetFloat("_FilmFlip",flip?1:0);
        material.SetFloat("_FilmWeather",air && air.IsCreated()?1:0);
        material.SetTexture("_FilmAir",air);
        material.SetVector("_FilmControls",new Vector4(film.Grade?film.mix*.01f:0,film.Grain?film.noise*.01f:0,
            film.Bloom?film.glow*.01f:0,film.Flare?film.ghosts*.01f:0));
        material.SetVector("_FilmImage",new Vector4(factor,still?1:0,(float)w/h,seed));
        bool project=film.Flare || (!still && film.Bloom);
        material.SetInt("_FilmCount",project?count:0);
        if(project && count>0)
        {
            material.SetVectorArray("_FilmSource",lamps);
            material.SetVectorArray("_FilmTint",tints);
        }
        if(!still && project)
        {
            material.SetTexture("_FilmNear",plane);
            material.SetTexture("_FilmVisibility",visibility);
            cb.Blit(world,visibility,material,3);
        }
        if(film.Bloom)
        {
            for(int i=0;i<pyramid.Length;i++)
            {
                cb.GetTemporaryRT(pyramid[i],Math.Max(1,w>>(i+1)),Math.Max(1,h>>(i+1)),0,
                    FilterMode.Bilinear,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
                if(i==0)cb.Blit(hdr,pyramid[i],material,0);
                else cb.Blit(pyramid[i-1],pyramid[i],material,1);
            }
        }
        cb.Blit(src,dst,material,2);
        if(film.Bloom)foreach(int id in pyramid)
        {
            cb.SetGlobalTexture(id,Texture2D.blackTexture);
            cb.ReleaseTemporaryRT(id);
        }
    }

    internal Color32[] Still(FilmSettings film,Color[] pixels,int w,int h,float factor,float seed)
    {
        var active=RenderTexture.active;
        Texture2D input=null,result=null;
        RenderTexture output=null;
        try
        {
            input=new Texture2D(w,h,TextureFormat.RGBAFloat,false,true){
                wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
            input.SetPixelData(pixels,0);
            input.Apply(false,true);
            output=RenderTexture.GetTemporary(w,h,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            using(var commands=new CommandBuffer{name="SPGraphics / Photograph"})
            {
                Record(commands,film,input,output,input,w,h,factor,true,seed);
                Graphics.ExecuteCommandBuffer(commands);
            }
            result=new Texture2D(w,h,TextureFormat.RGBA32,false,true);
            RenderTexture.active=output;
            result.ReadPixels(new Rect(0,0,w,h),0,0,false);
            return result.GetPixels32();
        }
        finally
        {
            RenderTexture.active=active;
            if(output)RenderTexture.ReleaseTemporary(output);
            TerrainLighting.ReleaseResource(input);
            TerrainLighting.ReleaseResource(result);
        }
    }

    public void Dispose()
    {
        TerrainLighting.ReleaseResource(lut);
        TerrainLighting.ReleaseResource(material);
    }
}
