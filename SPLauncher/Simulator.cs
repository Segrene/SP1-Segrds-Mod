using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.Win32;

namespace SPLauncher
{
    internal sealed class Preferences
    {
        public string Panel = "Closed";
        public string Game = "", Api = "Default", LastLog = "", Requested = "";
        public bool AutoVersions, CheckOnline, Failed;
        public List<string> Muted = new List<string>();

        internal static Preferences Read(string file,out bool preserve)
        {
            preserve=false;
            if(!File.Exists(file))return new Preferences();
            try
            {
                var value=JsonSerializer.Deserialize<Preferences>(Disk.Read(file,1024*1024),Disk.Json);
                if(value==null || value.Game==null || value.LastLog==null || value.Requested==null ||
                    value.Muted==null || value.Muted.Any(x=>x==null) ||
                    (value.Api!="Default" && value.Api!="DX11" && value.Api!="DX12") ||
                    value.LastLog!=Path.GetFileName(value.LastLog) ||
                    (value.LastLog!="" && (!value.LastLog.EndsWith(".log",StringComparison.OrdinalIgnoreCase) ||
                        value.LastLog.IndexOfAny(Path.GetInvalidFileNameChars())>=0)))
                    throw new InvalidDataException();
                value.Panel=Desk.ValidPanel(value.Panel);
                return value;
            }
            catch(Exception e) when(e is IOException || e is UnauthorizedAccessException || e is JsonException ||
                e is InvalidDataException || e is ArgumentException)
            {
                preserve=true;
                return new Preferences();
            }
        }
    }

    internal static class Simulator
    {
        public static readonly string User = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "LocalLow", "Jundroo", "SimplePlanes");
        public static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPLauncher", "SP1");
        public static bool Running()
        {
            var games = Process.GetProcessesByName("SimplePlanes");
            foreach (var game in games) game.Dispose();
            return games.Length > 0;
        }
        public static IEnumerable<string> Libraries()
        {
            var root = (string)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null)
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam");
            var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(root) };
            string file = Path.Combine(root,"steamapps","libraryfolders.vdf");
            if (File.Exists(file))
                foreach (Match m in Regex.Matches(File.ReadAllText(file), "\"path\"\\s*\"([^\"]+)\""))
                {
                    var path = m.Groups[1].Value.Replace(@"\\",@"\");
                    if (Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\")) libs.Add(Path.GetFullPath(path));
                }
            return libs.Select(x=>Path.Combine(x,"steamapps"));
        }
        public static bool Valid(string folder)
        {
            return !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder) &&
                File.Exists(Path.Combine(folder, "SimplePlanes.exe")) &&
                File.Exists(Path.Combine(folder, "SimplePlanes_Data", "Managed", "Assembly-CSharp.dll"));
        }
        public static string FindGame(IEnumerable<string> libraries)
        {
            return libraries.Select(x=>Path.Combine(x,"common","SimplePlanes")).FirstOrDefault(Valid) ?? "";
        }
        // Read resource names only. A stock ID can refer to a user-modified design.
        public static HashSet<string> StockIds(string game)
        {
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(!Valid(game)) return ids;
            try
            {
                var bytes=Disk.Read(Path.Combine(game,"SimplePlanes_Data","globalgamemanagers"),16*1024*1024);
                const string prefix="data/aircraftdesigns/";
                var text=Encoding.Latin1.GetString(bytes);
                int pos=4;
                while ((pos=text.IndexOf(prefix,pos,StringComparison.Ordinal))>=0)
                {
                    int len=BitConverter.ToInt32(bytes,pos-4);
                    if(len>prefix.Length && len<256 && pos+len<=bytes.Length)
                        ids.Add(Encoding.UTF8.GetString(bytes,pos+prefix.Length,len-prefix.Length));
                    pos+=prefix.Length;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return ids;
        }
        public static ProcessStartInfo StartInfo(string game, string api, string log)
        {
            if (!Valid(game)) throw new DirectoryNotFoundException("Select the SimplePlanes installation in Settings.");
            var info = new ProcessStartInfo(Path.Combine(game,"SimplePlanes.exe"))
            {
                WorkingDirectory = game, UseShellExecute = false
            };
            if (api == "DX12" || api == "DX11") info.ArgumentList.Add("-force-d3d"+api.Substring(2));
            else if (api != "Default") throw new InvalidDataException("Unknown graphics API.");
            info.ArgumentList.Add("-logFile");
            info.ArgumentList.Add(log);
            return info;
        }
        public static string Config(string id,string key,string fallback,string data=null,Dictionary<string,string[]> cache=null)
        {
            string[] lines;
            if(cache==null || !cache.TryGetValue(id,out lines))
            {
                string path=Path.Combine(data??User,id,id.ToLowerInvariant()+".cfg");
                lines=File.Exists(path)?Encoding.UTF8.GetString(Disk.Read(path,262144)).TrimStart('\uFEFF').Split('\n'):Array.Empty<string>();
                if(cache!=null)cache[id]=lines;
            }
            foreach(string row in lines)
            {
                var pair=row.Split('#')[0].Split(new[]{'='},2);
                if(pair.Length==2 && pair[0].Trim().Equals(key,StringComparison.OrdinalIgnoreCase))return pair[1].Trim();
            }
            return fallback;
        }
    }

    // Saved preferences are evidence of intent only. Read them during a scan, never while drawing.
    internal sealed class SavedGraphics
    {
        public string Range="Not enabled", Lighting="Not enabled", Scaling="Not enabled";
        public string External="Not enabled", Water="Not enabled", Clouds="Not enabled";
        public bool HasExternal;
        static readonly string[] methods={"Native","DLSS SR","FSR 1","DLSS RR","FSR 3.1"};
        static readonly string[] presets={"Quality","Balanced","Performance"};
        internal static readonly string[] Tiers={"Off","Fast","High","Ultra"};
        public static SavedGraphics Read(string data,List<Mod> mods)
        {
            var result=new SavedGraphics();
            bool Active(string id) { return mods.Any(m=>m.Id==id && m.Enabled); }
            var configs=new Dictionary<string,string[]>();
            string Config(string id,string key,string fallback) {return Simulator.Config(id,key,fallback,data,configs);}
            bool Off(string id,string key)
            {
                string value=Config(id,key,"true").ToLowerInvariant();
                return value=="false" || value=="off" || value=="0" || value=="no";
            }
            string Pull(Func<string> read)
            {
                try { return read(); }
                catch(Exception e) when(e is IOException || e is UnauthorizedAccessException){ return "Unknown"; }
            }
            var active=mods.FirstOrDefault(BetaResults.Separate)??mods.FirstOrDefault(m=>m.Enabled && m.Id=="ViewDistance");
            if(Active("SPGraphics") && Active("ViewDistance"))
                result.Range=result.Lighting=result.Scaling="Mod conflict";
            else if(Active("SPGraphics") && !BetaResults.Verified(mods))
                result.Range=result.Lighting=result.Scaling="Unverified";
            else if(active!=null)
            {
                bool separate=BetaResults.Separate(active);
                result.Range=Pull(()=>Off(active.Id,"enabled")?"Stock":Config(active.Id,"percent",separate?"500":"100")+"%");
                if(separate || (active.Number!=null && active.Number.Major>=2))
                    result.ReadOptions(data,active.Id,separate);
            }
            result.HasExternal=Active("SPUpscale");
            if(result.HasExternal)
                result.External=Pull(()=>{
                    string mode=Path.Combine(data,"SPUpscale","mode.cfg");
                    return File.Exists(mode)?Encoding.UTF8.GetString(Disk.Read(mode,4096)).TrimStart('\uFEFF').Trim():"Native";
                });
            const string tides="WutheringTides", winds="WutheringWinds";
            if(Active(tides))result.Water=Pull(()=>{
                bool separate=mods.Any(m=>m.Id==tides && m.Enabled && m.Number!=null && m.Number>=new Version(1,7));
                string gi=Config(tides,"terrain_rtgi","Unknown");
                bool mirror=!Off(tides,"dxr_reflections") && Config(tides,"reflection_strength","100")!="0";
                return Off(tides,"enabled") || Config(tides,"quality","")!="Ultra" || Off(tides,"prefer_dxr")?"Off":
                    gi=="Off"?(separate && mirror?"DXR reflections only":"Off"):
                    separate?(mirror?"DXR + GI ":"GI only / ")+gi:"DXR / "+gi;
            });
            if(Active(winds))result.Clouds=Pull(()=>{
                bool supported=mods.Any(m=>m.Id==winds && m.Enabled && m.Number!=null && m.Number>=new Version(1,6));
                return !supported?"Unavailable":Off(winds,"enabled") || Config(winds,"cloud_quality","")!="3" ||
                    Off(winds,"async_clouds")?"Off":"Ultra / DX12";
            });
            return result;
        }

        void ReadOptions(string data,string id,bool separate)
        {
            string file=Path.Combine(data,id,"graphics.json");
            string legacy=Path.Combine(data,"SPGraphics","settings.json");
            bool migrated=!separate && !File.Exists(file) && File.Exists(legacy);
            if(migrated)file=legacy;
            bool enabled=separate || migrated;
            int quality=migrated?3:2, method=0, preset=0;
            try
            {
                if(File.Exists(file))
                using(var options=JsonDocument.Parse(Encoding.UTF8.GetString(Disk.Read(file,65536)).TrimStart('\uFEFF')))
                {
                    var root=options.RootElement;
                    if(root.TryGetProperty("enabled",out var e))enabled=e.GetBoolean();
                    if(root.TryGetProperty("quality",out var q))quality=Math.Clamp(q.GetInt32(),1,3);
                    if(root.TryGetProperty("upscaler",out var m))method=m.GetInt32();
                    if(root.TryGetProperty("preset",out var p))preset=Math.Clamp(p.GetInt32(),0,2);
                }
                Lighting=Tiers[enabled?quality:0];
                Scaling=method<=0 || method>=methods.Length?methods[0]:methods[method]+" · "+presets[preset];
            }
            catch(Exception e) when(e is JsonException || e is IOException || e is UnauthorizedAccessException ||
                e is InvalidOperationException || e is FormatException)
            { Lighting=Scaling="Unknown"; }
        }
    }

    // Incremental log reader. The renderer and all observations belong to this file only.
    internal sealed class Flight
    {
        public string Trial="", Profile="";
        public string Device = "Waiting", Upscale = "Unconfirmed", Rays = "Unconfirmed", Clouds = "Unconfirmed";
        public string Graphics="Unconfirmed", Scaling="Unconfirmed", Size="", Vr="Unconfirmed";
        public List<string> Events {get;private set;} = new List<string>();
        const string Method=@"(Native|DLSS SR|FSR 1|DLSS RR|FSR 3\.1)";
        const string Dimensions=@"([0-9]{1,5}x[0-9]{1,5}) -> ([0-9]{1,5}x[0-9]{1,5})";
        static readonly Regex active=new Regex(@"^\[SPGTemporal\] "+Method+" active "+Dimensions+@"( eye=[12] owner=-?[0-9]+)?$");
        static readonly Regex prepared=new Regex(@"^\[SPGraphics\] "+Method+" "+Dimensions+@" ");
        static readonly Regex pass=new Regex(@"^\[SPGraphics\] World pass "+Method+@" (\d+) x (\d+)( \(fallback\))? guides=");
        static readonly Regex fallback=new Regex(@"^\[SPGraphics\] "+Method+@" unavailable\. Using "+Method+@"\.");
        static readonly Regex ngx=new Regex(@"^\[SPGraphics\] NGX \S+ valid=(True|False) Direct3D(?:11|12) "+Dimensions+@"$");
        static readonly Regex startup=new Regex(@"^\[SPGraphics\] Standalone enabled=(True|False) quality=([123]) hardware=(True|False)");
        void ReadGraphics(string line)
        {
            Match m;
            if((m=active.Match(line)).Success)
            {
                if(m.Groups[4].Success) { Vr=m.Groups[1].Value+" · eye submitted"; return; }
                Scaling=m.Groups[1].Value+" · active";
                Size=m.Groups[2].Value+" → "+m.Groups[3].Value;
            }
            else if((m=ngx.Match(line)).Success)
            {
                Scaling=m.Groups[1].Value=="True"?"DLSS SR · active":"DLSS SR · unavailable";
                Size=m.Groups[1].Value=="True"?m.Groups[2].Value+" → "+m.Groups[3].Value:"";
            }
            else if((m=fallback.Match(line)).Success)
            {
                Scaling=m.Groups[2].Value+" · fallback";
                Size="";
            }
            else if((m=prepared.Match(line)).Success)
            {
                Scaling=m.Groups[1].Value+" · prepared";
                Size=m.Groups[2].Value+" → "+m.Groups[3].Value;
            }
            else if((m=pass.Match(line)).Success)
            {
                string method=m.Groups[1].Value;
                string input=m.Groups[2].Value+"x"+m.Groups[3].Value;
                if(!Scaling.StartsWith(method+" · ",StringComparison.Ordinal) || !Size.StartsWith(input+" → ",StringComparison.Ordinal))Size=input;
                Scaling=method+(m.Groups[4].Success?" · fallback pass":" · world pass");
            }
            else if(line.StartsWith("[SPGraphics] Restoring world viewport (",StringComparison.Ordinal))
            { Scaling="Viewport restored"; Size=""; }
            else if(line.StartsWith("[SPGraphics] Standalone SPUpscale owns the viewport.",StringComparison.Ordinal))
            { Scaling="External SPUpscale"; Size=""; }
            else if(line.StartsWith("[SPGraphics] Disable ViewDistance and restart. SPGraphics is inactive.",StringComparison.Ordinal))
            { Graphics="Inactive · mod conflict"; Scaling="Inactive"; Size=""; }
            else if((m=startup.Match(line)).Success)
                Graphics=m.Groups[1].Value=="True"?SavedGraphics.Tiers[int.Parse(m.Groups[2].Value)]+" · "+(m.Groups[3].Value=="True"?"DXR requested":"raster requested"):"Lighting off";
            else if(line.StartsWith("[SPG XR] Native fallback:",StringComparison.Ordinal))Vr="Native VR · fallback";
            else if(line.StartsWith("[SPG XR] World failed:",StringComparison.Ordinal))Vr="World pass failed";
        }
        internal Flight Copy()
        {
            var copy=(Flight)MemberwiseClone();
            copy.Events=new List<string>(Events);
            return copy;
        }
        public int Changes;
        long offset;
        string pending = "";
        public void Feed(string line)
        {
            if(line.Length==0 || (line[0]!='[' && line.IndexOf("Version:",StringComparison.Ordinal)<0))return;
            var previous=(Device,Upscale,Rays,Clouds,Trial,Graphics,Scaling,Size,Vr);
            if(line.StartsWith("[SPGraphics] ",StringComparison.Ordinal) || line.StartsWith("[SPGTemporal] ",StringComparison.Ordinal)
                || line.StartsWith("[SPG XR] ",StringComparison.Ordinal))ReadGraphics(line);
            if(line.StartsWith("[SPG trial] ",StringComparison.Ordinal))
            {
                var status=line.Substring("[SPG trial] ".Length).Trim();
                if(status.StartsWith("Ready ",StringComparison.Ordinal) && BetaResults.Modes.Contains(status.Substring(6)))
                    Profile=status.Substring(6);
                // A failure must survive a later line in the same poll.
                if(!Trial.StartsWith("Blocked",StringComparison.Ordinal))
                    Trial=status.StartsWith("Incompatible") || status.StartsWith("Enhanced profile unavailable")?"Blocked":status;
            }
            var api = Regex.Match(line, @"^\s*Version:\s*Direct3D (11|12)\b");
            if (api.Success) Device = "DX" + api.Groups[1].Value;
            if (line.StartsWith("[SPUpscale]"))
            {
                if (line.Contains("valid=True")) Upscale = "DLSS verified  ·  "+line.Split(' ').FirstOrDefault(x=>Regex.IsMatch(x,@"^\d+x\d+$"));
                else if (line.Contains("Native") || line.Contains("valid=False") || line.Contains("Exception")) Upscale = "Native / fallback";
                else if (line.StartsWith("[SPUpscale] DLSS ")) Upscale = "Requested";
            }
            if (line.StartsWith("[WT DXR]"))
            {
                if (line.Contains("Reflection only submitted")) Rays = "DXR reflections only";
                else if (line.Contains("standard reflections")) Rays = "Standard reflections";
                else if (line.Contains("Using cached GI:")) Rays = "Cached GI";
                else if (line.Contains("No nearby geometry.")) Rays = "No nearby geometry";
                else if (line.Contains("supported=False")) Rays = "DXR unavailable";
                else if (line.Contains("heightfield",StringComparison.OrdinalIgnoreCase)) Rays = "Heightfield";
                else if (Regex.IsMatch(line,@"terrain instances=[1-9]")) Rays = "DXR terrain built";
                else if (line.Contains("triangle hit=")) Rays = "Ray test logged";
                else if (line.Contains("supported=True")) Rays = "Supported";
            }
            if (line.StartsWith("[WW async]"))
            {
                if (line.Contains("available=False") || line.Contains("Using raster")) Clouds = "Raster";
                else if (line.Contains("Submitted weather")) Clouds = "Queue submitted";
                else if (line.Contains("available=True")) Clouds = "Supported";
            }
            if (previous!=(Device,Upscale,Rays,Clouds,Trial,Graphics,Scaling,Size,Vr))
            {
                Changes++;
                Events.Add(line.Trim().Substring(0,Math.Min(165,line.Trim().Length)));
                if (Events.Count > 60) Events.RemoveAt(0);
            }
        }
        public void Observe(string file)
        {
            if (!File.Exists(file)) return;
            using (var f = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                if (f.Length == offset) return;
                if (f.Length < offset)
                {
                    offset=0; pending=""; Events.Clear(); Device="Waiting"; Trial=Profile=Size="";
                    Upscale=Rays=Clouds=Graphics=Scaling=Vr="Unconfirmed";
                    Changes++;
                }
                f.Position = offset;
                using (var reader = new StreamReader(f))
                {
                    var buf = new char[8192];
                    int n;
                    while ((n = reader.Read(buf,0,buf.Length)) > 0)
                    {
                        var lines = (pending + new string(buf,0,n)).Split('\n');
                        for (int i=0;i<lines.Length-1;i++)
                            if(lines[i].Length<=4096)Feed(lines[i].TrimEnd('\r'));
                        pending=lines.Last();
                        if(pending.Length>4096)pending=pending.Substring(0,4097);
                    }
                    offset = f.Position;
                }
            }
        }
    }
}
