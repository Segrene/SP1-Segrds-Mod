using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;
using Pack=SPGContentPack;
using Object=UnityEngine.Object;

public sealed partial class SPGraphics
{
    // Main thread only. Across mod assemblies use UnityEngine types and a
    // versioned manifest. The provider retains its textures until handoff.
    public static bool RegisterContentPackV1(Object owner,string json,Texture2D paving,Texture2D basalt)
    {
        return instance && !instance.conflict && instance.packs.Register(owner,json,paving,basalt);
    }

    public static bool UnregisterContentPackV1(Object owner)
    {
        return instance && instance.packs.Unregister(owner);
    }

    // Bits 0/1 report available built-in/external data. Bits 2/3 describe the
    // most recent host handoff, which happens on the next eligible frame.
    public static int ContentStatusV1()
    {
        var h=instance;
        if(!h || h.conflict)return 0;
        return (h.packs.HasDefault?1:0) | (h.packs.HasOverride?2:0) |
            (h.Content!=null?4:0) | (h.Content!=null && h.Content.External?8:0);
    }
    public static string ContentNameV1(){return instance && !instance.conflict ? instance.Content?.Name ?? "" : "";}
    public static bool WaterFinishActiveV1(){return instance && instance.scene!=null && instance.scene.WaterActive;}
}

// A single replacement is intentional. Two providers must never own the
// same material slot. Validation finishes before the previous pack is retired.
public sealed class SPGContentPacks
{
    SPGContentPack embedded, replacement;
    Object owner;
    public bool HasDefault {get{return embedded!=null && embedded.Available;}}
    public bool HasOverride {get{return owner && replacement!=null && replacement.Available;}}

    internal void Load(TextAsset file,Texture2D paving,Texture2D basalt)
    {
        embedded=null;
        if(!file)return;
        try {embedded=Read(file.text,paving,basalt);}
        catch(Exception e){Debug.LogWarning("[SPGraphics] Embedded content unavailable. "+e.Message);}
    }
    public static bool Validate(string json,Texture2D paving,Texture2D basalt,out string error)
    {
        try {Read(json,paving,basalt);error=null;return true;}
        catch(Exception e){error=e.Message;return false;}
    }
    static SPGContentPack Read(string json,Texture2D paving,Texture2D basalt)
    {
        var data=SPGContentJson.Parse(json);
        data.Bind(paving,basalt);
        return data;
    }

    internal bool Register(Object provider,string json,Texture2D paving,Texture2D basalt)
    {
        if(!provider || (HasOverride && owner!=provider))return false;
        SPGContentPack next;
        try {next=Read(json,paving,basalt);}
        catch(Exception e){Debug.LogWarning("[SPGraphics] Content rejected. "+e.Message);return false;}
        next.External=true;
        replacement=next;
        owner=provider;
        return true;
    }
    internal bool Unregister(Object provider)
    {
        if(!provider || owner!=provider)return false;
        replacement=null;
        owner=null;
        return true;
    }
    internal SPGContentPack Select(bool useVanilla)
    {
        if(!HasOverride){replacement=null;owner=null;}
        return Preview(useVanilla);
    }
    internal SPGContentPack Preview(bool useVanilla)
    {
        return HasOverride ? replacement : useVanilla && HasDefault ? embedded : null;
    }
}

// Runtime-loaded mod types do not reliably round-trip nested profiles through
// Unity's serializer. Read the closed v1 schema directly in both environments.
// Input supplies field values only. It cannot choose a CLR type or constructor.
internal sealed class SPGContentJson
{
    sealed class Record
    {
        internal readonly Func<object> create;
        internal readonly Dictionary<string,FieldInfo> fields=new Dictionary<string,FieldInfo>(StringComparer.Ordinal);
        internal Record(Type type,Func<object> factory)
        {
            create=factory;
            foreach(var f in type.GetFields(BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly))
                fields.Add(f.Name,f);
        }
    }

    static readonly Dictionary<Type,Record> records=new Dictionary<Type,Record>();
    static void Allow<T>(Func<T> factory)
    {
        records.Add(typeof(T),new Record(typeof(T),()=>factory()));
    }
    static SPGContentJson()
    {
        Allow(()=>new Pack());
        Allow(()=>new Pack.SkyProfile());
        Allow(()=>new Pack.TerrainProfile());
        Allow(()=>new Pack.AircraftProfile());
        Allow(()=>new Pack.EffectProfile());
        Allow(()=>new Pack.Rule());
        Allow(()=>new Pack.Attachment());
        Allow(()=>new Pack.Bulb());
        Allow(()=>new Pack.Box());
        Allow(()=>new Pack.Spot());
        Allow(()=>new Pack.Fixtures());
        Allow(()=>new Pack.Bay());
        Allow(()=>new Pack.Strip());
        Allow(()=>new Pack.Site());
        Allow(()=>new Pack.Row());
        Allow(()=>new Pack.Airport());
        Allow(()=>new Vector3());
        Allow(()=>new Vector4());
        Allow(()=>new Quaternion());
    }

    readonly string source;
    int at;
    SPGContentJson(string json)
    {
        source=json;
        if(source[0]=='\uFEFF')at++;
    }
    internal static Pack Parse(string json)
    {
        if(string.IsNullOrWhiteSpace(json))throw new FormatException("Content manifest is empty.");
        if(json.Length>1024*1024)throw new FormatException("Content manifest exceeds 1,048,576 characters.");
        var reader=new SPGContentJson(json);
        var result=(Pack)reader.Read(typeof(Pack),"manifest");
        reader.Space();
        if(reader.at!=json.Length)throw reader.Error("Unexpected trailing content");
        return result;
    }

    FormatException Error(string message)
    {
        return new FormatException(message+" at character "+at+".");
    }
    char Peek {get{return at<source.Length ? source[at] : '\0';}}
    void Space()
    {
        while(Peek==' ' || Peek=='\t' || Peek=='\r' || Peek=='\n')at++;
    }
    bool Take(char c)
    {
        if(Peek!=c)return false;
        at++;
        return true;
    }
    void Expect(char c,string label)
    {
        if(!Take(c))throw Error("Expected '"+c+"' in "+label);
    }

    object Read(Type type,string label)
    {
        Space();
        if(type==typeof(string))return Text(label);
        if(type==typeof(bool))
        {
            if(string.CompareOrdinal(source,at,"true",0,4)==0){at+=4;return true;}
            if(string.CompareOrdinal(source,at,"false",0,5)==0){at+=5;return false;}
            throw Error("Expected a boolean for "+label);
        }
        if(type==typeof(int) || type==typeof(float))return Number(type==typeof(int),label);
        if(type.IsArray)return Items(type.GetElementType(),label);

        Record record;
        if(!records.TryGetValue(type,out record))throw Error("Unsupported field "+label);
        Expect('{',label);
        Space();
        object result=record.create();
        var keys=new HashSet<string>(StringComparer.Ordinal);
        if(!Take('}'))
        {
            while(true)
            {
                string key=Text(label);
                FieldInfo field;
                if(!record.fields.TryGetValue(key,out field))throw Error("Unknown field in "+label);
                if(!keys.Add(key))throw Error("Duplicate field "+key);
                Space();
                Expect(':',key);
                field.SetValue(result,Read(field.FieldType,key));
                Space();
                if(Take('}'))break;
                Expect(',',label);
                Space();
            }
        }
        if((type==typeof(Vector3) || type==typeof(Vector4) || type==typeof(Quaternion)) &&
            keys.Count!=record.fields.Count)throw Error("Incomplete vector for "+label);
        return result;
    }

    object Items(Type element,string label)
    {
        if(element!=typeof(string) && !records.ContainsKey(element))throw Error("Unsupported list "+label);
        int max=element==typeof(Pack.Bulb)?8192:element==typeof(Pack.Box)?2600:
            element==typeof(Pack.Rule)?256:64;
        Expect('[',label);
        Space();
        var values=new List<object>();
        if(!Take(']'))
        {
            while(true)
            {
                if(values.Count>=max)throw Error("Too many entries in "+label);
                values.Add(Read(element,label));
                Space();
                if(Take(']'))break;
                Expect(',',label);
            }
        }
        Array result=Array.CreateInstance(element,values.Count);
        for(int i=0;i<values.Count;i++)result.SetValue(values[i],i);
        return result;
    }

    string Text(string label)
    {
        Expect('"',label);
        var text=new StringBuilder();
        while(!Take('"'))
        {
            if(Peek<' ')throw Error("Invalid or unterminated string in "+label);
            char c=source[at++];
            if(c=='\\')
            {
                switch(Peek)
                {
                    case '"':case '/':case '\\':c=source[at++];break;
                    case 'u':
                        at++;
                        ushort code;
                        if(at+4>source.Length || !ushort.TryParse(source.Substring(at,4),NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture,out code))throw Error("Invalid Unicode escape in "+label);
                        c=(char)code;
                        at+=4;
                        break;
                    default:throw Error("Invalid escape or control character in "+label);
                }
            }
            if(char.IsControl(c) || text.Length>=160)throw Error("Invalid or oversized string in "+label);
            text.Append(c);
        }
        var value=text.ToString();
        if(string.IsNullOrWhiteSpace(value))throw Error("Empty string in "+label);
        for(int i=0;i<value.Length;i++)
        {
            if(!char.IsSurrogate(value[i]))continue;
            if(!char.IsSurrogatePair(value,i))throw Error("Invalid Unicode in "+label);
            i++;
        }
        return value;
    }

    void Digits(string label)
    {
        int start=at;
        while(Peek>='0' && Peek<='9')at++;
        if(at==start)throw Error("Expected a number in "+label);
    }
    object Number(bool integer,string label)
    {
        int start=at;
        Take('-');
        if(!Take('0'))Digits(label);
        if(!integer)
        {
            if(Take('.'))Digits(label);
            if(Take('e') || Take('E'))
            {
                if(!Take('-'))Take('+');
                Digits(label);
            }
        }
        if(at-start>64)throw Error("Number is too long in "+label);
        var number=source.Substring(start,at-start);
        if(integer)
        {
            int i;
            if(int.TryParse(number,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out i))return i;
        }
        else
        {
            float f;
            if(float.TryParse(number,NumberStyles.Float,CultureInfo.InvariantCulture,out f) &&
                !float.IsInfinity(f) && !float.IsNaN(f))return f;
        }
        throw Error("Number is out of range in "+label);
    }
}
