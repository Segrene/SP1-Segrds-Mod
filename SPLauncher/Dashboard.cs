using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ellipse=System.Windows.Shapes.Ellipse;

namespace SPLauncher
{
    internal sealed partial class Desk
    {
        internal void Launch(string trial=null)
        {
            if (isolated) throw new IOException("Preview profiles cannot start the game.");
            if (Simulator.Running() || launched!=null) throw new IOException("SimplePlanes is already running.");
            if (scanning) throw new IOException("Please wait for the local scan.");
            if (!Simulator.Valid(prefs.Game)) {gameInstalled=false;Go(5);return;}
            string folder=Path.Combine(home,"Logs");
            Directory.CreateDirectory(folder);
            string name=DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff")+".log";
            if(trial!=null && (!BetaResults.Verified(mods) || mods.Any(m=>m.Enabled && m.Id=="ViewDistance")))
                throw new IOException("Enable one supported SPGraphics package and disable ViewDistance first.");
            var info=trial==null ? Simulator.StartInfo(prefs.Game,prefs.Api,Path.Combine(folder,name)) :
                BetaResults.Prepare(prefs.Game,Path.Combine(folder,name),trial);
            info.ArgumentList.Add("-spModUI");
            info.ArgumentList.Add(trial==null?ValidPanel(prefs.Panel):"Closed");
            launched=Process.Start(info);
            if (launched==null) throw new IOException("The game could not be started.");
            beta.Begin(trial);
            prefs.LastLog=name; prefs.Requested=trial==null?prefs.Api:BetaResults.Api(trial); prefs.Failed=false;
            session=new Flight();eventQuery="";running=true;SavePrefs();Go(4);
        }

        static readonly Lazy<BitmapImage> FlightPhoto=new Lazy<BitmapImage>(()=>{
            try
            {
                var photo=new BitmapImage();
                photo.BeginInit();
                photo.UriSource=new Uri("pack://application:,,,/Assets/Flight.jpg");
                photo.CacheOption=BitmapCacheOption.OnLoad;
                photo.EndInit();
                photo.Freeze();
                return photo;
            }
            catch(Exception){return null;} // The renderer and launch controls must remain available.
        });

        FrameworkElement Hero()
        {
            double height=narrow?211:252;
            var hero=new Grid {Height=height,ClipToBounds=true};
            var background=new Border {CornerRadius=new CornerRadius(14),Background=B("#112339")};
            hero.Children.Add(background);
            var photo=FlightPhoto.Value;
            if(photo!=null)
            {
                // Size by height so that neither a narrow rail nor a wide desktop crops the aircraft.
                var artwork=new ImageBrush(photo) {Stretch=Stretch.UniformToFill,
                    Viewbox=new Rect(.004,.208,.957,.558),ViewboxUnits=BrushMappingMode.RelativeToBoundingBox};
                var fade=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,0)};
                fade.GradientStops.Add(new GradientStop(Colors.Transparent,0));
                fade.GradientStops.Add(new GradientStop(B("#19FFFFFF").Color,narrow?.31:.20));
                fade.GradientStops.Add(new GradientStop(B("#95FFFFFF").Color,narrow?.39:.31));
                fade.GradientStops.Add(new GradientStop(Colors.White,narrow?.51:.44));
                hero.Children.Add(new Border{CornerRadius=new CornerRadius(14),Background=artwork,OpacityMask=fade,
                    Width=height*3.05,HorizontalAlignment=HorizontalAlignment.Right});
            }
            hero.Children.Add(new Border {CornerRadius=new CornerRadius(14),BorderBrush=B("#5266ADCA"),BorderThickness=new Thickness(1)});
            var choices=Row();
            foreach(string text in new[]{"Default","DX11","DX12"})
            {
                bool selected=prefs.Api==text;
                string tip=text=="Default"?"Use the game's default renderer":"Use "+text+" for regular launches from SPLauncher";
                var b=Btn(T(text,13,selected?Mint:Bright,true),()=>{prefs.Api=text;SavePrefs();Draw();},selected?"selected":"flat",tip);
                Describe(b,text+" renderer",tip,"api"+text);
                AutomationProperties.SetItemStatus(b,selected?"Selected":"");
                b.Width=narrow?72:82;b.Padding=new Thickness(4,6,4,7);
                if(selected){b.BorderBrush=B("#527E82");b.Background=B("#213F4A");}
                choices.Children.Add(b);
            }
            var pick=Box(choices,3,"#C6091624",9,"#51697D");
            pick.HorizontalAlignment=HorizontalAlignment.Left;
            string caption=running?"View session":gameInstalled?"Launch game":"Locate game";
            var icon=IconText(running?"\uE9D9":"\uE768",Dark,17);
            var launch=Btn(Row(icon,Pad(T(caption,16,Dark,true),12)),()=>{if(running)Go(4);else Launch();},"accent",
                "Ctrl+Enter   ·   "+caption);
            Describe(launch,caption,"Uses the renderer selected above.","launch");
            AutomationProperties.SetAcceleratorKey(launch,"Ctrl+Enter");
            launch.IsEnabled=!scanning || running;
            launch.Height=narrow?42:47;launch.Width=(narrow?72:82)*3+8;
            launch.HorizontalAlignment=HorizontalAlignment.Left;
            var title=T("SimplePlanes",narrow?34:43,Bright,true);
            title.FontFamily=new FontFamily("Segoe UI Variable Display, Segoe UI");
            var controls=Stack(title,Pad(Mono("GAME RENDERER",12,"#BAE6EA"),1,narrow?9:15,0,7),
                pick,Pad(launch,0,narrow?9:12));
            controls.VerticalAlignment=VerticalAlignment.Center;
            controls.HorizontalAlignment=HorizontalAlignment.Left;
            hero.Children.Add(Pad(controls,narrow?22:31,-4));
            return hero;
        }
        void Deck()
        {
            if(prefs.Failed && !running)
            {
                bool tried=prefs.Api=="DX11" || session.Device=="DX11" || prefs.Requested=="DX11";
                var action=tried?Link("Review session",()=>Go(4)):
                    Btn("Select DX11",()=>{prefs.Api="DX11";prefs.Failed=false;SavePrefs();Draw();});
                var dismiss=Btn(IconText("\uE711",Soft,13),()=>{prefs.Failed=false;SavePrefs();Draw();},"flat","Dismiss exit warning");
                page.Children.Add(Pad(Notice("The previous game exited unexpectedly."+(tried?"":" Try DirectX 11 on the next launch."),
                    Row(action,dismiss)),0,0,0,14));
            }
            page.Children.Add(Pad(Hero(),0,0,0,16));
            BetaCard(false);
            Grid Stat(string glyph,string name,string value)
            {
                var icon=IconText(glyph,Muted,15);
                var label=Pad(T(name,13,Soft),9);
                var left=Row(icon,label);
                var right=T(value,13,value=="Not enabled"?Muted:Bright,true);
                right.HorizontalAlignment=HorizontalAlignment.Right;
                right.ToolTip=value;
                right.MaxWidth=narrow?152:222;
                return Pad(Across(left,right,6),0,4,0,6);
            }
            var saved=Stack(Heading("Saved graphics",Link("Session",()=>Go(4))),
                Stat("\uE7C1",narrow?"Range":"View distance",graphics.Range),
                Stat("\uE706",narrow?"Lighting":"Core lighting",graphics.Lighting),
                Stat("\uE7F4","SPGraphics",graphics.Scaling));
            if(graphics.HasExternal)saved.Children.Add(Stat("\uE8B9","SPUpscale",graphics.External));
            if(graphics.Water!="Not enabled")saved.Children.Add(Stat("\uE81E","Water lighting",graphics.Water));
            if(graphics.Clouds!="Not enabled")saved.Children.Add(Stat("\uE753","Async clouds",graphics.Clouds));
            int active=mods.Count(m=>m.Enabled);
            string state=checking?"Checking GitHub…":releases.Checked==default(DateTime)?"Updates not checked":
                Updates>0?Updates+" updates available":releases.Versions.mods.Count==0?"Release available to review":"No new updates";
            var stack=Stack(Heading("Installed mods",Link("Manage",()=>Go(3))),
                Row(T(active.ToString(),30,Mint,true),Pad(T("enabled",13,Soft),7,9,21),T(mods.Count.ToString(),30,Bright,true),Pad(T("listed",13,Soft),7,9)),
                Pad(Row(IconText(Updates>0?"\uEA8F":"\uE895",Updates>0?Mint:Muted),Pad(T(state,13,Updates>0?Mint:Soft),9)),0,10));
            page.Children.Add(Pad(Across(Box(saved,narrow?14:18),Box(stack,narrow?14:18),14,narrow?.87:.89),0,0,0,16));
            StartupPanel();
            page.Children.Add(Heading("Recent aircraft",Link("Open hangar",()=>Go(1))));
            int columns=narrow?3:4;
            var recents=new UniformGrid {Columns=columns,Rows=1};
            foreach(var c in hangar.Items.Where(x=>x.Healthy).Take(columns))recents.Children.Add(Tile(c,true));
            page.Children.Add(recents.Children.Count>0?(UIElement)Pad(recents,-6,0,-6):Para("Save a design in SimplePlanes to see it here."));
        }
        string eventQuery="";
        void Session()
        {
            bool live=launched!=null && running;
            bool watching=live && beta.Active!=null;
            if(watching)BetaCard(true);
            ShowInstruments();
            if(string.IsNullOrEmpty(prefs.LastLog))
            {
                page.Children.Add(Pad(Box(Stack(T("No flight recorded",18,Bright,true),
                    Pad(Para("Launch SimplePlanes from the flight deck to see the renderer and graphics events here."),0,8),
                    Pad(Link("Go to flight deck",()=>Go(0)),0,12))),0,0,0,16));
                if(!watching)BetaCard(true);
                return;
            }
            string file=Path.GetFileName(prefs.LastLog);
            string name=Path.GetFileNameWithoutExtension(file);
            string title=live?"Current session":"Last recorded session";
            if(DateTime.TryParseExact(name,"yyyy-MM-dd_HH-mm-ss-fff",System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,out var date))name=date.ToString("yyyy-MM-dd   HH:mm:ss");
            var label=prefs.Failed?Badge("Unexpected exit",Warning,"#3B3127"):Badge(name,Soft,"#213348");
            var summary=Stack(Heading(title,label));
            if(running && !live)summary.Children.Add(Pad(Notice("The running game was started outside this session. Showing the previous launch log."),0,0,0,11));
            bool confirmed=session.Device!="Waiting";
            bool mismatch=confirmed && (prefs.Requested=="DX11" || prefs.Requested=="DX12") && prefs.Requested!=session.Device;
            var cards=new UniformGrid{Columns=3};
            void Metric(string description,string value,string detail,string color=Bright)
            {
                var text=T(value,narrow?15:18,color,true);
                text.TextWrapping=TextWrapping.Wrap;
                text.ToolTip=value;
                var foot=T(detail,12,Soft);foot.TextWrapping=TextWrapping.Wrap;
                cards.Children.Add(Pad(Box(Stack(T(description,13,Soft),Pad(text,0,7,0,5),foot),
                    narrow?11:15,"#101B29",8,"#2E4155"),5,0,5,0));
            }
            Metric("Graphics device",confirmed?session.Device:"No device event","Requested   "+prefs.Requested,
                mismatch?Warning:confirmed?Mint:Soft);
            Metric("SPGraphics · desktop",session.Scaling,session.Size==""?"No size reported":session.Size,
                session.Scaling.EndsWith("active")?Mint:session.Scaling.Contains("fallback")?Warning:Bright);
            Metric("Terrain / DXR",session.Rays,"Shared graphics log");
            summary.Children.Add(Pad(cards,-5,0,-5,12));
            if(mismatch)summary.Children.Add(Pad(Notice("The game used a different renderer from the one requested."),0,0,0,10));
            if(session.Profile!="")
            {
                int index=Array.IndexOf(BetaResults.Modes,session.Profile);
                if(index>=0)summary.Children.Add(Pad(Across(T("Temporary comparison",13,Soft),
                    T(BetaResults.Titles[index],13,Mint,true)),0,3,0,5));
            }
            void Detail(string key,string value)
            {
                if(value!="Unconfirmed")summary.Children.Add(Pad(Across(T(key,13,Soft),T(value,13,Bright,true)),0,3,0,5));
            }
            Detail("SPGraphics · startup request",session.Graphics);
            Detail("SPGraphics · VR",session.Vr);
            Detail("External SPUpscale",session.Upscale);
            Detail("WutheringWinds · clouds",session.Clouds);
            summary.Children.Add(Para("These are events from this log. A prepared pass or a terrain build does not confirm a running upscaler. Features without a log entry may be inactive or unavailable."));
            page.Children.Add(Pad(Box(summary),0,0,0,16));
            if(!watching)BetaCard(true);
            var open=Link("Open log folder",()=>Open(Path.Combine(home,"Logs")));
            open.IsEnabled=Directory.Exists(Path.Combine(home,"Logs"));
            var events=Stack(Heading("Graphics log",open));
            var query=Input(eventQuery);
            var list=Stack();
            events.Children.Add(Pad(SearchField(query,"Filter graphics events"),0,0,0,8));
            events.Children.Add(list);
            void Filter()
            {
                list.Children.Clear();
                foreach(string line in session.Events.AsEnumerable().Reverse().Where(s=>Includes(s,eventQuery)))
                {
                    var item=Para(line);item.FontFamily=new FontFamily("Consolas");
                    item.Foreground=B(line.StartsWith("[SPGTemporal]")?Mint:Soft);
                    list.Children.Add(Pad(item,0,3,0,3));
                }
                if(list.Children.Count==0)list.Children.Add(Para(session.Events.Count>0?"No matching event.":
                    File.Exists(Path.Combine(home,"Logs",file))?"No graphics events reported yet.":"The log file is unavailable."));
            }
            query.TextChanged+=(s,e)=>{eventQuery=query.Text;Filter();};
            Filter();
            page.Children.Add(Box(events));
        }

        void Settings()
        {
            var browse=Btn("Browse…",()=>{
                var dialog=new OpenFileDialog { Filter="SimplePlanes|SimplePlanes.exe",Title="Choose SimplePlanes.exe" };
                if (dialog.ShowDialog(this)!=true) return;
                string dir=Path.GetDirectoryName(dialog.FileName);
                if (!Simulator.Valid(dir)) throw new InvalidDataException("Select the game folder with SimplePlanes_Data.");
                prefs.Game=dir;gameInstalled=true;SavePrefs();_=RefreshData();
            });
            browse.IsEnabled=!scanning;
            var path=T(string.IsNullOrWhiteSpace(prefs.Game)?"Game folder missing":prefs.Game,13,Soft);path.ToolTip=prefs.Game;
            page.Children.Add(Box(Stack(T("SimplePlanes installation",18,Bright,true),Pad(Across(path,browse),0,10),
                Rule(),Para("The renderer selection is saved in SPLauncher. Steam launch options and game binaries stay unchanged. Each launch writes a separate log."))));
            FrameworkElement Toggle(string title,string caption,bool enabled,Action action)
            {
                var knob=new Ellipse{Fill=B(enabled?Dark:Bright),Height=14,Width=14,
                    HorizontalAlignment=enabled?HorizontalAlignment.Right:HorizontalAlignment.Left,Margin=new Thickness(4)};
                var track=new Border{Width=40,Height=22,CornerRadius=new CornerRadius(11),
                    Background=B(enabled?Mint:"#43586E"),Child=knob};
                var b=Btn(Row(Pad(T(enabled?"On":"Off",13,enabled?Mint:Soft,true),0,0,10),track),
                    ()=>{action();SavePrefs();Draw();},"flat");b.Padding=new Thickness(8);
                b.IsEnabled=!scanning;
                Describe(b,title+" "+(enabled?"on":"off"),caption,title);
                return Across(Stack(T(title,15,Bright,true),Pad(Para(caption),0,4)),b,22);
            }
            page.Children.Add(Pad(Box(Stack(
                Toggle("Check GitHub for updates","Check the public SP1 release once a day when the launcher opens. No mods are downloaded.",prefs.CheckOnline,()=>prefs.CheckOnline=!prefs.CheckOnline),
                Rule(),Toggle("Track aircraft revisions","Keep new snapshots on refresh, startup and game exit. Unchanged data is shared. History stays on this PC.",prefs.AutoVersions,
                ()=>{prefs.AutoVersions=!prefs.AutoVersions; if(prefs.AutoVersions) _=RefreshData();}),
                Rule(),Across(T("Dismissed updates   ·   "+prefs.Muted.Count,14,Soft),Btn("Reset",()=>{prefs.Muted.Clear();SavePrefs();Draw();})))),0,16));
            var openDesigns=Btn("Open aircraft folder",()=>Open(hangar.Folder));
            openDesigns.IsEnabled=Directory.Exists(hangar.Folder);
            page.Children.Add(Pad(Box(Stack(T("Local storage",18,Bright,true),Pad(Para(home),0,8),
                Pad(Row(Btn("Open launcher data",()=>Open(home)),Pad(openDesigns,10)),0,12),
                Rule(),Para("SPLauncher "+VersionLabel+"   ·   SimplePlanes 1   ·   Windows"))),0,16));
            Grid Shortcut(string name,string keys){return Pad(Across(T(name,13,Soft),Mono(keys,13,Mint)),0,5,0,5);}
            page.Children.Add(Pad(Box(Stack(T("Keyboard shortcuts",18,Bright,true),
                Pad(Shortcut("Switch pages","Alt + 1–6"),0,12,0,5),
                Shortcut("Find or filter","Ctrl + F"),Shortcut("Clear search","Esc"),
                Shortcut("Refresh local data","F5"),Shortcut("Launch from the flight deck","Ctrl + Enter"))),0,16));
        }

        string modQuery="";
        int modFilter;
        void ModList()
        {
            var check=Btn(checking?"Checking…":"Check now",async()=>await Check(true),"accent");
            check.IsEnabled=!checking;
            string title=releases.Tag==""?"GitHub releases":releases.Tag+"    ·    "+Updates+" new updates";
            string status=releases.Checked==default(DateTime)?"No saved result": "Checked "+releases.Checked.ToLocalTime().ToString("g")+
                (releases.Versions.mods.Count==0?"    ·    No version catalog":"    ·    "+releases.Versions.mods.Count+" published mods");
            var top=Stack(Across(Stack(T(title,18,Bright,true),Pad(T(status,13,Soft),0,5)),
                Row(Pad(Btn("Release notes",()=>Open(releases.Link)),0,0,10),check)));
            if(onlineError!="")top.Children.Add(Pad(Para(onlineError),0,9));
            top.Children.Add(Pad(Para("Notifications only. Versions are compared with the stable SP1 release when package and registration details agree."),0,10));
            page.Children.Add(Box(top));
            var query=Input(modQuery);
            var filters=Filters(new[]{"All","Enabled","Inactive","Updates"},modFilter,value=>{modFilter=value;Draw();},"modFilter");
            page.Children.Add(Pad(Across(SearchField(query,"Find a mod or source"),filters),0,16,0,12));
            var count=T("",13,Soft);
            page.Children.Add(Pad(Across(count,Badge(mods.Count(x=>x.Enabled)+" enabled")),0,0,0,10));
            var list=Stack();
            page.Children.Add(list);
            void Filter()
            {
                list.Children.Clear();
                foreach(var m in mods.OrderByDescending(x=>releases.Newer(x)).ThenByDescending(x=>x.Enabled).ThenBy(x=>x.Id))
                {
                    if(!Includes(m.Id,modQuery) && !Includes(m.Source,modQuery))continue;
                    var entry=releases.Match(m);
                    bool newer=releases.Newer(m);
                    if((modFilter==1 && !m.Enabled) || (modFilter==2 && m.Enabled) || (modFilter==3 && !newer))continue;
                    string key=m.Id+"@"+entry?.version;
                    bool muted=prefs.Muted.Contains(key);
                    string missing=m.Number==null?"Unverified":releases.Checked==default(DateTime)?"Not checked":"Not tracked";
                    string label=entry==null ? m.Reason ?? missing :
                        newer ? (muted?"Dismissed":"Update  "+entry.version) : new Version(entry.version)==m.Number?"Current":"Local ahead";
                    var end=Row();
                    if(newer)
                    {
                        var change=Link(muted?"Notify":"Dismiss",()=>{
                            if(muted)prefs.Muted.Remove(key);else prefs.Muted.Add(key);
                            SavePrefs();Draw();
                        });
                        Describe(change,(muted?"Notify me about ":"Dismiss update for ")+m.Id,null,"notify"+key);
                        end.Children.Add(change);
                        string link=m.Source=="Workshop" && !string.IsNullOrEmpty(entry.workshopId) && entry.workshopId.All(char.IsDigit)?
                            "https://steamcommunity.com/sharedfiles/filedetails/?id="+entry.workshopId:releases.Link;
                        var open=Btn(label,()=>Open(link),muted?"":"selected","Open release information in your browser");
                        Describe(open,"View "+m.Id+" "+entry.version,"Opens a browser, does not install the update");
                        end.Children.Add(open);
                    }
                    else end.Children.Add(T(label,13,entry!=null?Mint:m.Reason!=null?Warning:Muted));
                    end.MinWidth=narrow?147:186;
                    var version=T(m.VersionLabel=="—"?"—":"v"+m.VersionLabel,13,Soft);version.Width=81;
                    var source=T(m.Source,13,Soft);source.Width=narrow?75:100;
                    var name=Stack(T(m.Id,14,Bright,true),T(m.Enabled?"Enabled":"Inactive",12,m.Enabled?Mint:Muted));
                    var row=Across(name,Row(source,version,end));
                    row.ToolTip=m.FileName ?? m.Reason;
                    list.Children.Add(Pad(Box(row,13),0,0,0,6));
                }
                count.Text=list.Children.Count+" of "+mods.Count+" installed and registered mods";
                if(list.Children.Count==0)list.Children.Add(Box(Para(mods.Count==0?
                    "No mods found. Enable a mod in SimplePlanes and refresh this page.":"No mods match the filter.")));
            }
            query.TextChanged+=(s,e)=>{modQuery=query.Text;Filter();};
            Filter();
        }
    }
}
