#if LAUNCHER_TEST
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml.Linq;

namespace SPLauncher
{
    // Synthetic local records only. No Steam discovery, game process, clipboard or network.
    internal static partial class Checks
    {
        static byte[] Design(string name,int variant)
        {
            var parts=new XElement("Parts");
            int next=0;
            void Part(int x,int z,XElement shape)
            {
                parts.Add(new XElement("Part",new XAttribute("id",++next),new XAttribute("position",x+",0,"+z),shape));
            }
            void Wing(int z,int x,int y,int sweep,int root,int tip)
            {
                Part(0,z,new XElement("Wing.State",new XAttribute("tipPosition",x+","+y+","+sweep),
                    new XAttribute("rootLeadingOffset",root),new XAttribute("rootTrailingOffset",root),
                    new XAttribute("tipLeadingOffset",tip),new XAttribute("tipTrailingOffset",tip)));
            }
            void Body(int x,int z,int front,int rear,int length)
            {
                Part(x,z,new XElement("Fuselage.State",new XAttribute("offset","0,0,"+length*2),
                    new XAttribute("frontScale",front+","+front),new XAttribute("rearScale",rear+","+rear)));
            }
            foreach(int s in new[]{-1,1})
            {
                Wing(0,s*(variant%2==0?11:16),1,-(variant%4)*2,3+variant%3,1);
                if(variant%3!=2)Wing(-9,s*5,0,-1,2,1);
                if(variant%2==1)Body(s*5,-1,4,3,7);
            }
            Wing(-9,0,5,-2,2,1);
            Body(0,8,0,7,8); Body(0,0,7,7,8); Body(0,-8,7,3,8);
            return Encoding.UTF8.GetBytes(new XElement("Aircraft",new XAttribute("name",name),
                new XElement("Assembly",parts)).ToString());
        }

        static void Layout(Desk w,string label)
        {
            w.UpdateLayout();
            var controls=w.TestControls().Where(c=>c.IsVisible).ToList();
            int badNames=controls.Count(c=>string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)));
            int clipped=controls.Count(c=>{
                double left=c.TranslatePoint(new Point(),w).X;
                return c.ActualWidth<5 || left< -1 || left+c.ActualWidth>w.ActualWidth+1;
            });
            Assert(controls.Count>6 && badNames==0 && clipped==0,label+" controls named and inside window, missing="+badNames+", clipped="+clipped);
        }
        static void Exercise(Desk w)
        {
            Control Find(string id){return w.TestControls().Single(c=>AutomationProperties.GetAutomationId(c)==id);}
            void Click(string id)
            {
                var b=(Button)Find(id);
                if(!b.IsEnabled)throw new Exception("Disabled button "+id);
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                w.UpdateLayout();
            }
            int Designs(){return w.TestControls().Count(c=>AutomationProperties.GetAutomationId(c).StartsWith("design"));}
            w.section=1;w.Draw();w.UpdateLayout();
            Assert(Designs()==9,"All designs visible");
            var q=(TextBox)Find("search1");
            q.Text="Vector";
            Assert(Designs()==1,"Search filters aircraft");
            FocusManager.SetFocusedElement(w,q);
            q.Select(2,3);
            w.Draw();w.UpdateLayout();
            var after=(TextBox)Find("search1");
            Assert(after.Text=="Vector" && after.SelectionStart==2 && after.SelectionLength==3 &&
                FocusManager.GetFocusedElement(w)==after,"Search selection and logical focus survive redraw");
            Click("layout");
            Assert(Designs()==1,"Compact list keeps aircraft search");
            ((TextBox)Find("search1")).Clear();
            Click("airFilter3");
            Assert(Designs()==0,"Backup filter excludes current designs");
            Click("airFilter0");Click("layout");
            Assert(Designs()==9,"Return to all designs");
            Click("nav3");
            var filter=(TextBox)Find("search3");
            filter.Text="Winds";
            Assert(w.section==3 && filter.Text=="Winds","Navigation targets the mod search page");
            Click("modFilter1");
            Assert(((TextBox)Find("search3")).Text=="Winds","Mod filters keep the query");
            ((TextBox)Find("search3")).Clear();
            Click("modFilter0");
            Click("nav4");
            filter=(TextBox)Find("search4");
            filter.Text="World pass";
            Assert(w.session.Events.Count(s=>s.Contains("World pass"))==1 && w.session.Scaling=="DLSS RR · active",
                "Filtering events leaves the full session record untouched");
            filter.Clear();
            Click("nav0");
            Click("apiDX11");
            Assert(w.prefs.Api=="DX11" && Preferences.Read(Path.Combine(root,"App","settings.json"),out _).Api=="DX11",
                "Renderer persisted to the isolated profile");
            Click("apiDX12");
            Click("panelOverview");
            Assert(w.prefs.Panel=="Overview","ModUI launch choice");
            Click("panelClosed");
        }
        static int Gallery(Application app)
        {
            using(var image=Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Flight.jpg")).Stream)
            using(var bytes=new MemoryStream())
            {
                image.CopyTo(bytes);
                Record("FLIGHT "+Disk.Hash(bytes.ToArray()));
            }
            string home=Path.Combine(root,"App"), data=Path.Combine(root,"Synthetic");
            string game=Path.Combine(root,"Steam library \uD55C\uAE00"), logName="2026-12-26_09-31-12-126.log";
            Disk.Save(Path.Combine(home,"settings.json"),new Preferences {Game=game,Api="DX12",LastLog=logName,Requested="DX12"});
            void Write(string file,string body) {Disk.Write(file,Encoding.UTF8.GetBytes(body));}
            Write(Path.Combine(home,"Logs",logName),"    Version: Direct3D 12 [level 12.1]\n"+
                "[SPGraphics] Standalone enabled=True quality=3 hardware=True\n"+
                "[WT DXR] terrain instances=12 triangles=120000\n"+
                "[SPGraphics] DLSS RR 1920x1080 -> 3840x2160 MainCamera\n"+
                "[SPGraphics] World pass DLSS RR 1920 x 1080 guides=True\n"+
                "[SPGTemporal] DLSS RR active 1920x1080 -> 3840x2160\n");
            Write(Path.Combine(data,"SPGraphics","graphics.json"),"{\"enabled\":true,\"upscaler\":3,\"quality\":3,\"preset\":2}");
            foreach(string mod in new[]{"SPGraphics","WutheringWinds","AceCamera","FlightHUD","WutheringTides"})
            {
                var version=mod=="SPGraphics"?"versionMajor='2' versionMinor='5'":"versionMajor='1' versionMinor='2'";
                Write(Path.Combine(data,"Mods",mod+".spmod"),"SimplePlanesModHeader".PadRight(33)+
                    "<ModManifest schema='1'><Mod name='"+mod+"' author='Segrene' "+version+"/></ModManifest>");
            }
            new XElement("Settings",new XElement("EnabledMod",new XAttribute("name","SPGraphics"),
                new XAttribute("path",Path.Combine(data,"Mods","SPGraphics.spmod")),new XAttribute("version","2.5")))
                .Save(Path.Combine(data,"Settings.xml"));
            var names=new[]{"Vector X","Windlass","Heron","Cirrus","Northstar","Quill","Orion","Tern","Harrier"};
            for(int i=0;i<names.Length;i++)
            {
                var file=Path.Combine(data,"AircraftDesigns",names[i]+".xml");
                Disk.Write(file,Design(names[i],i));
                File.SetLastWriteTimeUtc(file,new DateTime(2026,12,22-i,5,0,0,DateTimeKind.Utc));
            }
            var lib=new Hangar(Path.Combine(data,"AircraftDesigns"),home,()=>false,game);
            lib.Scan();
            foreach(var craft in lib.Items.Take(3))lib.Save(craft,"Manual","Wing sweep revision");
            var w=new Desk(home,data,true,true)
            {
                WindowStartupLocation=WindowStartupLocation.Manual,Top=-30000,Left=-30000,ShowInTaskbar=false,
                ShowActivated=false,Width=1260,Height=880
            };
            w.Loaded+=async(s,e)=>{
                try
                {
                    await w.RefreshData();
                    Assert(w.hangar.Items.Count==names.Length && w.mods.Count(BetaResults.Separate)==1,"Isolated gallery inventory");
                    Assert(w.graphics.Scaling=="DLSS RR · Performance" && w.session.Scaling=="DLSS RR · active","Saved and observed data in different sources");
                    Blocked(()=>w.Launch(),"Preview cannot launch the game");
                    var saved=w.graphics;
                    string api=w.prefs.Api;
                    w.graphics=SavedGraphics.Read(Path.Combine(data,"Defaults"),w.mods);
                    w.prefs.Api="Default";
                    w.section=0;w.Draw();await Task.Delay(180);Snapshot(w,"start");
                    Assert(!w.beta.Any && w.graphics.Scaling=="Native" && w.graphics.Lighting=="High" && w.graphics.Range=="500%",
                        "Flight deck documentation starts with default preferences and no sample scores");
                    w.graphics=saved;w.prefs.Api=api;
                    foreach(string sample in new[]{"Stock 112.3 Stock","Ultra11 89.7 Raster","Ultra12 77.5 DXR"})
                    {
                        string mode=sample.Split(' ')[0];
                        w.beta.Begin(mode);
                        w.beta.Observe(new Flight{Device=BetaResults.Api(mode),Trial="Result "+sample});
                    }
                    w.beta.Begin(null);
                    for(int size=0;size<2;size++)
                    {
                        if(size==1){w.Width=w.MinWidth;w.Height=w.MinHeight;await Task.Delay(100);}
                        for(int i=0;i<6;i++)
                        {
                            w.section=i;w.Draw();await Task.Delay(70);
                            string label=(size==0?"tab":"small")+i;
                            Snapshot(w,label);
                            Layout(w,label);
                        }
                    }
                    Exercise(w);
                    w.Width=1090;w.Height=700;await Task.Delay(80);w.Draw();Snapshot(w,"breakpoint");Layout(w,"Navigation breakpoint");
                    w.Width=1260;w.Height=880;w.prefs.Failed=true;w.prefs.Api="DX11";w.section=0;
                    w.beta.Begin("Ultra12");
                    w.beta.Observe(new Flight{Device="DX12",Trial="Result Ultra12 73.4 Raster"});
                    w.mods.First(m=>m.Id=="FlightHUD").Enabled=true;
                    w.Draw();await Task.Delay(140);Snapshot(w,"fallback");
                    Assert(!w.TestControls().Any(c=>AutomationProperties.GetName(c)=="Select DX11"),
                        "No duplicate DX11 recommendation");
                    w.mods.First(m=>m.Id=="SPGraphics").Reason="Registration mismatch";
                    w.Draw();w.UpdateLayout();
                    Assert(w.TestControls().Count(c=>AutomationProperties.GetAutomationId(c).StartsWith("trial") && !c.IsEnabled)==3,
                        "Ambiguous packages cannot launch comparisons");
                    Assert(w.TestText().Contains("registration mismatches"),"Comparison block includes a registration remedy");
                    w.mods.Add(new Mod{Id="ViewDistance",Enabled=true});
                    w.Draw();
                    Assert(w.TestText().Contains("Disable ViewDistance"),"Comparison block includes a ViewDistance remedy");
                    w.mods.Clear();w.beta.Clear();w.prefs.LastLog="";w.prefs.Failed=false;
                    w.section=4;w.Draw();w.UpdateLayout();Snapshot(w,"empty");
                    Assert(!w.TestControls().Any(c=>AutomationProperties.GetAutomationId(c).StartsWith("trial")),
                        "No beta controls without package or scores");
                    string brokenHome=Path.Combine(root,"Broken");
                    string damaged=Path.Combine(brokenHome,"settings.json");
                    Write(damaged,"{");
                    var broken=new Desk(brokenHome,data,true,true);
                    await broken.RefreshData();
                    var select=(Button)broken.TestControls().Single(c=>AutomationProperties.GetAutomationId(c)=="apiDX12");
                    select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(broken.prefs.Api=="DX12" && broken.TestText().Contains("file is preserved") &&
                        File.ReadAllText(damaged)=="{","Damaged settings stay intact even after a renderer change");
                    broken.Close();
                    Record("PASS screenshots");Record("DONE "+n);
                    app.Shutdown(0);
                }
                catch(Exception err){Record(err.ToString());app.Shutdown(1);}
            };
            return app.Run(w);
        }
    }
}
#endif
