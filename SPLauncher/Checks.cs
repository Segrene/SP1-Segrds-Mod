#if LAUNCHER_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SPLauncher
{
    internal static partial class Checks
    {
        static async Task LaunchTrial(Desk w, string mode, bool panel)
        {
            w.prefs.Api=mode;
            if(panel) w.prefs.Panel="Overview";
            w.Launch();
            var p=w.TestProcess;
            string path=Path.Combine(root,"App","Logs",w.prefs.LastLog);
            try
            {
                Assert(p!=null,"Game process created");
                for(int i=0;i<90 && !p.HasExited;i++)
                {
                    await Task.Delay(500);
                    w.session.Observe(path);
                    if (w.session.Device==mode && w.session.Clouds!="Unconfirmed") break;
                }
                await Task.Delay(3000);
                w.session.Observe(path);
                Assert(!p.HasExited && w.session.Device==mode,"Player selected "+mode);
                if(panel)
                {
                    var file=Path.Combine(Simulator.User,"ModUI2","session.json");
                    PanelReport report=null;
                    for(int i=0;i<30 && !p.HasExited;i++)
                    {
                        report=PanelReport.Read(file,p.Id,p.StartTime.ToUniversalTime());
                        if(report!=null && report.ids.Contains("SPUpscale") && report.scene=="Menu")break;
                        await Task.Delay(500);
                    }
                    Assert(report!=null && report.runtime.Contains("Direct3D"+mode.Substring(2)) &&
                        new[]{"SPGraphics","FlightHUD","WutheringWinds","WutheringTides","SPUpscale"}.All(report.ids.Contains),
                        "Live ModUI graphics, weather and HUD match game process");
                    w.section=4;
                }
                Blocked(()=>w.Launch(),"Duplicate launch rejected");
                w.Draw();
                await Task.Delay(150);
                Snapshot(w,mode);
            }
            finally
            {
                if (p!=null && !p.HasExited)
                {
                    p.Refresh();
                    if(!p.CloseMainWindow()) Record("No game window ready");
                    for(int i=0;i<60 && !p.HasExited;i++) await Task.Delay(500);
                }
            }
            Assert(p.HasExited && p.ExitCode==0,"Clean game exit");
            w.TestTick();
            while(w.TestScanning) await Task.Delay(100);
            Assert(w.TestProcess==null && !w.running,"Launch control rearmed");
        }
        static string root, log;
        static int n;
        static void Record(string text) { File.AppendAllText(log,text+"\n"); }
        static void Assert(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            Record("PASS "+message);n++;
        }
        static void Blocked(Action action,string label)
        {
            try { action(); } catch(Exception e) when(e is IOException || e is InvalidDataException || e is System.Xml.XmlException)
            {Assert(true,label);return;}
            throw new Exception("Not blocked: "+label);
        }
        static byte[] Sample(string name)
        {
            return Encoding.UTF8.GetBytes("<Aircraft name=\""+name+"\"><Assembly><Parts><Part id=\"1\" position=\"1,0,2\" /></Parts></Assembly></Aircraft>");
        }
        static void CompressedManifest()
        {
            string data=Path.Combine(root,"Compressed"),folder=Path.Combine(data,"Mods");
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"SPGraphics.spmod");
            const string xml="<ModManifest schema='1'><Mod name='SPGraphics' author='Segrene' versionMajor='2' versionMinor='5'/></ModManifest>";
            void Package(int offset,bool random)
            {
                using(var file=File.Create(path))
                {
                    file.Write(Encoding.ASCII.GetBytes("SimplePlanesCompressedModFileV001"));
                    using(var gzip=new GZipStream(file,CompressionLevel.Fastest))
                    {
                        var bytes=new byte[offset];
                        if(random)new Random(281).NextBytes(bytes);
                        gzip.Write(bytes);
                        gzip.Write(Encoding.UTF8.GetBytes(xml));
                    }
                }
            }
            // Force short gzip reads with incompressible data and split the XML across two scan blocks.
            Package(2*1024*1024-8,true);
            var package=Mod.Scan(data,Array.Empty<string>()).Single();
            Assert(package.Reason==null && package.Id=="SPGraphics" && package.Number==new Version(2,5) &&
                package.Author=="Segrene","Compressed manifest after short reads and across a block boundary");
            using(var file=File.OpenWrite(path))file.SetLength(file.Length/2);
            package=Mod.Scan(data,Array.Empty<string>()).Single();
            Assert(package.Number==null && package.Author==null,"Truncated gzip before the manifest remains unverified");
            Package(6*1024*1024,false);
            package=Mod.Scan(data,Array.Empty<string>()).Single();
            Assert(package.Number==null && package.Author==null,"Ignore a manifest beyond 6 MiB of decompressed data");
        }
        static void Trial()
        {
            string data=Path.Combine(root,"Fixture \uD55C\uAE00"),vault=Path.Combine(root,"Vault");
            Directory.CreateDirectory(data);
            bool busy=false;
            var h=new Hangar(data,vault,()=>busy);
            void Put(string name,byte[] bytes) { Disk.Write(Path.Combine(data,name),bytes,true); }
            byte[] a=Sample("Different Name"), bak=Sample("Old"), edit=Sample("New");
            Put("Design.xml",a);Put("Design.xml.bak",bak);Put("Other.xml.bak",bak);Put("__editor__.xml",edit);
            Put("Bad.xml",new byte[]{10,20,30});
            using(var ms=new MemoryStream())
            {
                using(var gzip=new GZipStream(ms,CompressionLevel.Fastest,true))gzip.Write(a);
                Put("Compressed.xml",ms.ToArray());
            }
            h.Scan();
            Assert(h.Items.Count==4 && h.Items.Count(item=>item.Healthy)==2 && h.Unreadable==1,"Reserved IDs, malformed files and gzip");
            var c=h.Items.Single(x=>x.Id=="Design");
            Assert(c.Name=="Different Name" && c.Parts==1,"ID independent from display name");
            busy=true;
            Blocked(()=>h.Trash(c),"Game running");
            busy=false;
            foreach (string invalid in new[]{"CON","__test__","../outside","x:stream","foo.","design","Other","X.xml","LPT1.log"})
                Blocked(()=>h.Copy(c,invalid,"Copy"),"Reserved or conflicting ID "+invalid);
            h.Copy(c,"Test \uD55C\uAE00","Copy");
            h.Scan();
            Assert(h.Items.Single(x=>x.Id=="Test \uD55C\uAE00").Name=="Copy","Unicode copy");
            h.RecoverOrphan(h.Items.Single(x=>x.Orphan),"Recovery");
            Assert(File.Exists(Path.Combine(data,"Other.xml.bak")),"Orphan stays untouched");
            var r=h.Save(c,"Manual","marker");
            Assert(h.Save(c,"Auto")==r,"No duplicate autosaves");
            Put("Design.xml",edit);
            Blocked(()=>h.Trash(c),"Stale design");
            h.Scan();
            c=h.Items.Single(x=>x.Id=="Design");
            Put("Design.xml.bak",edit);
            Blocked(()=>h.Trash(c),"Stale paired backup");
            Put("Design.xml.bak",bak);
            h.Restore(r,"Design",c);
            Assert(h.History[0].Kind=="Before restore","Save before replace");
            h.Scan();c=h.Items.Single(x=>x.Id=="Design");
            Assert(c.Hash==r.Hash && c.Backup==r.Backup,"Pair restored");
            h.Trash(c);h.Scan();
            Assert(h.Items.All(x=>x.Id!="Design") && h.History.First().Kind=="Trash","Recoverable deletion");
            h.Restore(h.History.First(),"Design");
            h.Restore(r,"GameBackup",null,true);
            h.Scan();
            Assert(h.Items.Any(x=>x.Id=="GameBackup"&&x.Hash==r.Backup),"Recover .bak separately");
            var blob=Directory.GetFiles(vault,r.Hash+".bin",SearchOption.AllDirectories).Single();
            File.WriteAllText(blob,"not a valid copy");
            Blocked(()=>h.Restore(r,"Corrupted"),"Corrupt archive rejected");
            Blocked(()=>h.Trash(c),"Unverified backup blocks deletion");
            Assert(File.ReadAllBytes(Path.Combine(data,"Design.xml")).SequenceEqual(a) &&
                File.ReadAllBytes(Path.Combine(data,"__editor__.xml")).SequenceEqual(edit),"Source and editor preserved");
            Blocked(()=>Craft.Parse(Encoding.UTF8.GetBytes("<!DOCTYPE Aircraft><Aircraft><Assembly/></Aircraft>")),"DTD rejected");
            CompressedManifest();
            var m=new Mod{Id="A",Author="Segrene",Number=new Version("1.9")};
            var registry=new Releases();
            var assets=new HashSet<string>{"A.spmod"};
            string json="{\"game\":\"SimplePlanes\",\"schema\":1,\"tag\":\"v1\",\"mods\":[{\"id\":\"A\",\"asset\":\"A.spmod\",\"version\":\"1.10\"}]}";
            registry.Versions=Releases.Validate(json,"v1",assets);
            Assert(registry.Newer(m),"1.10 after 1.9");
            m.Number=new Version("1.12");
            Assert(!registry.Newer(m),"Local ahead");
            m.Reason="Multiple copies";
            Assert(registry.Match(m)==null,"Skip ambiguous package");
            Blocked(()=>Releases.Validate(json,"v2",assets),"Tag mismatch");
            Blocked(()=>Releases.Validate(json,"v1",new HashSet<string>()),"Absent asset");
            string local=Path.Combine(root,"local.json");
            foreach(string invalid in new[]{"{","null","{\"Muted\":null}","{\"Api\":\"other\"}","{\"LastLog\":\"../out.log\"}"})
            {
                File.WriteAllText(local,invalid);
                var fallback=Preferences.Read(local,out bool kept);
                Assert(kept && !fallback.AutoVersions && !fallback.CheckOnline && fallback.Api=="Default" &&
                    File.ReadAllText(local)==invalid,"Preserve damaged preferences");
            }
            Disk.Save(local,new Preferences{Api="DX12",Panel="Overview",LastLog="new.log"});
            var read=Preferences.Read(local,out bool held);
            Assert(!held && read.Api=="DX12" && read.Panel=="Overview","Read saved launch preferences");
            File.WriteAllText(local,"{\"Versions\":{\"mods\":[null]}}");
            Blocked(()=>Releases.Read(local),"Ignore a damaged mod cache");
            var f=new Flight();
            string session=Path.Combine(root,"test.log");
            File.WriteAllText(session,"    Version: Direct3D 12 [level 12.1]\n[WW async] Submitted wea");
            f.Observe(session);
            File.AppendAllText(session,"ther\n[SPUpscale] NGX 1 valid=True Direct3D12 2560x1440 -> 3840x2160\n[WT DXR] terrain instances=12\n");
            f.Observe(session);
            Assert(f.Device=="DX12" && f.Rays.StartsWith("DXR") && f.Clouds=="Queue submitted" && f.Upscale.Contains("verified"),"Log fragment and feature detection");
            f.Feed("[WT DXR] Reflection only submitted, GI off, instances=55");
            Assert(f.Rays=="DXR reflections only","Standalone DXR is distinct from GI");
            File.AppendAllText(session,"[SPUpscale] DLSS unavailable | Native\n[WT DXR] Using heightfield: test\n[WW async] Using raster projection: test\n");
            f.Observe(session);
            Assert(f.Rays=="Heightfield" && f.Clouds=="Raster" && f.Upscale.StartsWith("Native"),"Runtime fallback wins");
            f.Feed("[SPGraphics] Standalone enabled=True quality=3 hardware=True");
            f.Feed("[SPGTemporal] Connected revision=5 stereo=False");
            Assert(f.Graphics=="Ultra · DXR requested" && f.Scaling=="Unconfirmed","Plugin presence and startup do not prove active upscaling");
            var next=f.Copy();
            next.Feed("[SPG trial] Ready Ultra12");
            Assert(next.Profile=="Ultra12" && f.Profile=="" && next.Events.Count!=f.Events.Count,"Incremental reader snapshots are independent");
            f.Feed("[SPGraphics] DLSS RR 1920x1080 -> 3840x2160 MainCamera");
            f.Feed("[SPGraphics] World pass DLSS RR 1920 x 1080 guides=True");
            Assert(f.Scaling=="DLSS RR · world pass" && f.Size=="1920x1080 → 3840x2160","World pass is not provider confirmation");
            foreach(string method in new[]{"DLSS RR","DLSS SR","FSR 3.1"})
            {
                f.Feed("[SPGTemporal] "+method+" active 1920x1080 -> 3840x2160");
                Assert(f.Scaling==method+" · active" && f.Size=="1920x1080 → 3840x2160" && f.Upscale.StartsWith("Native"),
                    "Independent SPGraphics activation for "+method);
            }
            f.Feed("[SPGTemporal] DLSS SR active 1000x1000 -> 2000x2000 eye=1 owner=-50");
            Assert(f.Scaling=="FSR 3.1 · active" && f.Vr.StartsWith("DLSS SR"),"Stereo evidence stays separate");
            f.Feed("[SPGraphics] Restoring world viewport (FSR 3.1). feature failed");
            Assert(f.Scaling=="Viewport restored" && f.Size=="","Clear resolution on viewport recovery");
            f.Feed("[SPGraphics] DLSS RR unavailable. Using DLSS SR. DX12=True bridge=False guidesReady=False");
            Assert(f.Scaling=="DLSS SR · fallback","Report selected fallback");
            f.Feed("[SPGraphics] NGX 1 valid=True Direct3D11 2560x1440 -> 3840x2160");
            Assert(f.Scaling=="DLSS SR · active" && f.Size.StartsWith("2560x1440"),"Standalone NGX confirmation");
            f.Feed("[SPGraphics] NGX 1 valid=False Direct3D11 2560x1440 -> 3840x2160");
            Assert(f.Scaling=="DLSS SR · unavailable" && f.Size=="","Discard failed NGX evidence");
            f.Feed("[SPGraphics] Standalone SPUpscale owns the viewport.");
            f.Feed("[WT DXR] Using cached GI: failure");
            Assert(f.Scaling=="External SPUpscale" && f.Rays=="Cached GI","Shared DXR status does not determine viewport ownership");
            f.Feed("[SPGraphics] Disable ViewDistance and restart. SPGraphics is inactive.");
            Assert(f.Graphics=="Inactive · mod conflict" && f.Scaling=="Inactive","Inactive SPGraphics clears viewport ownership");
            File.WriteAllText(session,"Version: Direct3D 11\n");
            f.Observe(session);
            Assert(f.Device=="DX11" && f.Rays=="Unconfirmed" && f.Scaling=="Unconfirmed" && f.Vr=="Unconfirmed" &&
                f.Graphics=="Unconfirmed" && f.Events.Count==1,"Log reset clears all evidence");
            var spg=new Mod{Id="SPGraphics",Enabled=true,Number=new Version(2,5)};
            var installed=new List<Mod>{spg};
            Assert(!BetaResults.Separate(new Mod{Id=spg.Id,Number=spg.Number,Enabled=true,Reason="Registration mismatch"}),
                "Flag an ambiguous beta package");
            var saved=SavedGraphics.Read(data,installed);
            Assert(saved.Range=="500%" && saved.Lighting=="High" && saved.Scaling=="Native","Standalone defaults");
            var options=Path.Combine("SPGraphics","graphics.json");
            Put(options,Encoding.UTF8.GetBytes("{\"enabled\":false,\"upscaler\":3,\"preset\":2}"));
            saved=SavedGraphics.Read(data,installed);
            Assert(saved.Lighting=="Off" && saved.Scaling=="DLSS RR · Performance","Saved lighting and upscaling are independent");
            foreach(var version in new[]{new Version(1,0),new Version(1,1),new Version(1,2),new Version(2,5),new Version(2,6),new Version(2,7)})
            {
                spg.Number=version;
                Assert(BetaResults.Verified(installed) && SavedGraphics.Read(data,installed).Scaling=="DLSS RR · Performance",
                    "Standalone settings and trial "+version);
            }
            foreach(var version in new[]{null,new Version(0,9),new Version(2,4),new Version(3,0)})
            {
                spg.Number=version;
                Assert(!BetaResults.Verified(installed) && SavedGraphics.Read(data,installed).Lighting=="Unverified",
                    "Reject unknown trial "+version);
            }
            spg.Number=new Version(1,2);
            Assert(!BetaResults.Verified(new[]{spg,new Mod{Id=spg.Id,Enabled=true,Reason="Duplicate"}}),
                "Never start trials with a duplicate registration");
            Put(options,Encoding.UTF8.GetBytes("{\"quality\":"));
            Assert(SavedGraphics.Read(data,installed).Lighting=="Unknown","Partial graphics file safely ignored");
            Put(Path.Combine("SPGraphics","spgraphics.cfg"),Encoding.UTF8.GetBytes("enabled = off\npercent = 230"));
            Assert(SavedGraphics.Read(data,installed).Range=="Stock","Distance respects the disabled option");
            installed.Add(new Mod{Id="ViewDistance",Enabled=true});
            Assert(SavedGraphics.Read(data,installed).Lighting=="Mod conflict","SPGraphics conflict stays visible");
            string fake=Path.Combine(root,"Steam library \uD55C\uAE00");
            Directory.CreateDirectory(Path.Combine(fake,"SimplePlanes_Data","Managed"));
            File.WriteAllText(Path.Combine(fake,"SimplePlanes.exe"),"");
            File.WriteAllText(Path.Combine(fake,"SimplePlanes_Data","Managed","Assembly-CSharp.dll"),"");
            foreach(string mode in new[]{"Default","DX11","DX12"})
            {
                var info=Simulator.StartInfo(fake,mode,session);
                Assert(info.ArgumentList.Last()==session && info.WorkingDirectory==fake &&
                    (mode=="Default"?info.ArgumentList.Count==2:info.ArgumentList[0]=="-force-d3d"+mode.Substring(2)),mode+" arguments and Unicode paths");
            }
            Blocked(()=>Simulator.StartInfo(fake,"-not-an-api",session),"Only supported launch flags");
            var beta=new BetaResults();
            Assert(!new Preferences().CheckOnline,"New profiles start offline");
            foreach(string trial in BetaResults.Modes)
            {
                var info=BetaResults.Prepare(fake,session,trial);
                string api=trial=="Ultra12"?"12":"11";
                Assert(info.ArgumentList[0]=="-force-d3d"+api && info.ArgumentList.Last()==trial,"Renderer for "+trial);
                beta.Begin(trial);
                var sample=new Flight();
                sample.Feed("Version: Direct3D "+api);
                sample.Feed("[SPG trial] Result "+trial+" 87.5 Raster user-private");
                beta.Observe(sample);
                Assert(beta.Score(trial)=="—","Reject unexpected data");
                sample.Feed("[SPG trial] Result "+trial+" 87.5 "+(trial=="Stock"?"Stock":"Raster"));
                beta.Observe(sample);
                Assert(beta.Score(trial)=="87.5 FPS","Read "+trial);
            }
            Assert(beta.Comment()=="Original (DX11) 87.5 FPS | DX11 Ultra 87.5 FPS | DX12 Ultra 87.5 FPS (Heightfield)"+Environment.NewLine+"Issues: ","Whitelisted scores and DX12 fallback");
            string comment=beta.Comment();
            string copied="";
            Assert(beta.Copy(v=>copied=v) && copied==comment,"Only the approved fields reach the clipboard callback");
            Assert(!beta.Copy(v=>throw new System.Runtime.InteropServices.COMException()) && beta.Comment()==comment,
                "Busy clipboard preserves trial results");
            beta.Begin(null);
            Assert(beta.Comment()==comment && beta.ResultPath("Ultra12")=="Heightfield" && beta.Path=="",
                "Ordinary launch preserves DX12 heightfield with the score");
            beta.Begin("Ultra11");
            Assert(beta.Comment().Contains("(Heightfield)") && beta.Score("Ultra11")=="—",
                "Retry only clears its own result");
            beta.Begin("Ultra12");
            Assert(!beta.Comment().Contains("Heightfield") && beta.ResultPath("Ultra12")=="","Retry clears the old DX12 path");
            File.WriteAllText(session,new string('x',8200));
            var longLine=new Flight{Device="DX12"};
            longLine.Observe(session);
            File.AppendAllText(session,"[SPG trial] Result Ultra12 77.7 DXR\n");
            longLine.Observe(session);
            Assert(longLine.Trial=="","Ignore suffixes of oversized log lines");
            var wrong=new Flight{Device="DX12"};
            wrong.Feed("[SPG trial] Ready Ultra11");
            wrong.Feed("[SPG trial] Result Ultra12 101.0 DXR");
            beta.Observe(wrong);
            Assert(beta.Rejected && beta.Score("Ultra12")=="—","Reject a mismatched trial identity");
            beta.Begin("Ultra12");
            var mixed=new Flight{Device="DX12"};
            mixed.Feed("[SPG trial] Blocked Mixed");
            mixed.Feed("[SPG trial] Result Ultra12 100.0 DXR");
            beta.Observe(mixed);
            Assert(beta.Rejected && beta.Score("Ultra12")=="—","Blocked and result in the same log poll");
            beta.Begin("Ultra12");
            beta.Observe(new Flight {Device="DX11",Trial="Result Ultra12 111.0 DXR"});
            Assert(beta.Score("Ultra12")=="—","Ignore a DX12 fallback");
            foreach(string blocked in new[]{"Result Ultra12 91.1 Mixed","Blocked Mixed","Blocked Distance","Blocked Terrain",
                "Blocked Owner","Blocked Lighting","Blocked Camera","Result Ultra12 87.5 Stock"})
            {
                beta.Begin("Ultra12");
                var sample=new Flight {Device="DX12"};
                sample.Feed("[SPG trial] "+blocked);
                beta.Observe(sample);
                string reason=beta.Message;
                if(blocked.EndsWith("Mixed"))Assert(reason.Contains("switched"),"Explain mixed runs");
                sample.Feed("[SPG trial] Result Ultra12 99.0 DXR");
                beta.Observe(sample);
                Assert(beta.Rejected && beta.Message==reason && beta.Score("Ultra12")=="—" &&
                    !beta.Comment().Contains("99.0"),"Discard broken run "+blocked);
            }
            beta.Begin("Ultra12");
            beta.Observe(new Flight{Device="DX12",Trial="Result Ultra12 87.5 Raster"});
            Assert(!beta.Rejected && beta.Path=="Heightfield" && beta.Score("Ultra12")=="87.5 FPS","Stable DX12 heightfield");
            beta.Begin("Ultra12");
            beta.Observe(new Flight{Device="DX12",Trial="Result Ultra12 79.0 DXR"});
            Assert(beta.Path=="DXR" && beta.Score("Ultra12")=="79.0 FPS" && !beta.Comment().Contains("Heightfield"),"Stable DXR");
            beta.Clear();
            Assert(!beta.Any && beta.Active==null && !beta.Comment().Contains("87.5"),"Clear beta readings");
            Blocked(()=>BetaResults.Prepare(fake,session,"-force-glcore"),"Whitelisted beta modes");
            Assert(BetaResults.Separate(new Mod{Id="SPGraphics",Enabled=true,Number=new Version(2,5)}) &&
                !BetaResults.Separate(new Mod{Id="ViewDistance",Enabled=true,Number=new Version(2,5)}),"Independent beta identity");
            Assert(Desk.ValidPanel("FlightHUD")=="FlightHUD" && Desk.ValidPanel("-force-d3d12")=="Closed","Only known ModUI pages");
            string status=Path.Combine(root,"session.json");
            var start=DateTime.UtcNow.AddMinutes(-1);
            File.WriteAllText(status,"{\"schema\":2,\"pid\":53,\"ids\":[\"FlightHUD\"],\"states\":[\"Cockpit\"]}");
            Assert(PanelReport.Read(status,53,start)?.states[0]=="Cockpit","Current ModUI session");
            Assert(PanelReport.Read(status,55,start)==null,"Ignore other process");
            File.SetLastWriteTimeUtc(status,DateTime.UtcNow.AddMinutes(-2));
            Assert(PanelReport.Read(status,53,start)==null,"Ignore stale report");
            File.WriteAllText(status,"{\"schema\":2,");
            Assert(PanelReport.Read(status,53,start)==null,"Partial writes unavailable");
            File.WriteAllText(status,"{\"schema\":2,\"pid\":53,\"ids\":[\"Wind\"],\"states\":[]}");
            Assert(PanelReport.Read(status,53,start)==null,"Mismatched rows unavailable");
        }
        static void Snapshot(Desk w,string label)
        {
            var element=(FrameworkElement)w.Content;w.UpdateLayout();element.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)element.ActualWidth,(int)element.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var f=File.Create(Path.Combine(root,label+".png"))) encoder.Save(f);
        }
        internal static int Run(Application app,string[] args)
        {
            root=Path.Combine(Environment.CurrentDirectory,"Temp","Launcher",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(root);log=Path.Combine(root,"check.txt");
            try
            {
                Trial();
                if(args.Contains("--gallery"))return Gallery(app);
                if(!args.Contains("--inspect")) {Record("DONE "+n);return 0;}
                var w=new Desk(Path.Combine(root,"App"),Simulator.User,true);
                w.WindowStartupLocation=WindowStartupLocation.Manual;w.Top=-30000;w.Left=-30000;w.ShowInTaskbar=false;w.ShowActivated=false;
                w.Width=1220;w.Height=840;
                w.Loaded+=async(s,e)=>{
                    try
                    {
                        await w.RefreshData();
                        Assert(Simulator.Valid(w.prefs.Game),"Steam path resolved");
                        Assert(w.hangar.Items.Any(i=>i.Healthy),"Read local library");
                        Record("Designs "+w.hangar.Items.Count+" bad "+w.hangar.Unreadable+" active "+w.mods.Count(m=>m.Enabled)+" listed "+w.mods.Count);
                        if(args.Contains("--online"))
                        {
                            await w.Check(false);
                            Record("Release "+w.releases.Tag+" catalog "+w.releases.Versions.mods.Count+" verified "+w.mods.Count(m=>w.releases.Match(m)!=null));
                            Assert(w.releases.Checked!=default(DateTime),"GitHub API reachable");
                        }
                        if(args.Contains("--dx12"))await LaunchTrial(w,"DX12",args.Contains("--panel"));
                        if(args.Contains("--dx11"))await LaunchTrial(w,"DX11",args.Contains("--panel"));
                        Record("Stock matches "+w.hangar.Items.Count(i=>i.StockId));
                        w.hangar.Items.RemoveAll(i=>!i.StockId);
                        if(args.Contains("--beta-preview"))
                        {
                            w.mods.Clear();
                            w.mods.Add(new Mod{Id="SPGraphics",Enabled=true,Number=new Version(1,2),Author="Segrene",Source="Local",FileName="SPGraphics.spmod"});
                        }
                        w.section=0;w.Draw();await Task.Delay(450);
                        for(int i=0;i<6;i++)
                        {
                            w.section=i;w.Draw();await Task.Delay(160);
                            Snapshot(w,"tab"+i);
                        }
                        w.Width=960;w.Height=660;w.section=0;w.Draw();await Task.Delay(200);Snapshot(w,"small");
                        Record("PASS screenshots");Record("DONE "+n);
                        app.Shutdown(0);
                    }
                    catch(Exception err) {Record(err.ToString());app.Shutdown(1);}
                };
                return app.Run(w);
            }
            catch(Exception err){ Record(err.ToString());return 1; }
        }
    }
}
#endif
