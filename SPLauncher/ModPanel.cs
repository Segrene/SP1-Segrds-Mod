using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;

namespace SPLauncher
{
    internal sealed class PanelReport
    {
        public int schema {get;set;}
        public int pid {get;set;}
        public string runtime {get;set;}
        public string scene {get;set;}
        public string extras {get;set;}
        public string[] ids {get;set;}
        public string[] states {get;set;}

        // A partial write, old process or stale heartbeat must never be shown as live.
        public static PanelReport Read(string file,int id,DateTime started)
        {
            try
            {
                var f=new FileInfo(file);
                if(!f.Exists || f.Length>16384 || f.LastWriteTimeUtc<started ||
                    DateTime.UtcNow-f.LastWriteTimeUtc>TimeSpan.FromSeconds(8))return null;
                var r=JsonSerializer.Deserialize<PanelReport>(File.ReadAllText(file));
                if(r==null || r.schema!=2 || r.pid!=id || id<=0 || r.ids==null || r.states==null ||
                    r.ids.Length!=r.states.Length || r.ids.Length>64 || r.ids.Any(string.IsNullOrEmpty) ||
                    r.states.Any(s=>s==null) || r.ids.Distinct().Count()!=r.ids.Length)return null;
                return r;
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
            catch(JsonException){return null;}
        }
    }

    internal sealed partial class Desk
    {
        readonly StackPanel instruments=new StackPanel();
        static readonly string[] pages={"Closed","Overview","Quick","SPGraphics","FlightHUD","WutheringWinds","WutheringTides","SPUpscale","AceCamera"};
        static readonly string[] titles={"Closed","Overview","Quick","Graphics","HUD","Weather","Water","DLSS","Camera"};
        internal static string ValidPanel(string value){return pages.Contains(value)?value:"Closed";}
        void StartupPanel()
        {
            bool duplicate=mods.Any(m=>m.Enabled && m.Id=="ViewDistance") && mods.Any(m=>m.Enabled && m.Id=="SPGraphics");
            var picks=new WrapPanel();
            for(int i=0;i<pages.Length;i++)
            {
                string key=pages[i];
                bool chosen=ValidPanel(prefs.Panel)==key;
                bool enabled=i<3 || mods.Any(m=>m.Enabled && (m.Id==key || (key=="SPGraphics" && m.Id=="ViewDistance")));
                string hint=enabled?"Open "+titles[i]+" on the next regular launch":
                    key+" is not enabled. ModUI will open Overview if available.";
                if(key=="Closed")hint="Keep ModUI closed on the next regular launch";
                var b=Btn(T(titles[i],13,chosen?Mint:enabled?Bright:Muted,true),
                    ()=>{prefs.Panel=key;SavePrefs();Draw();},chosen?"selected":"flat",hint);
                Describe(b,"ModUI "+titles[i],hint,"panel"+key);
                AutomationProperties.SetItemStatus(b,chosen?"Selected":enabled?"":"Module not enabled");
                b.Margin=new Thickness(0,0,6,4);
                picks.Children.Add(b);
            }
            string tip=duplicate?"Enable only one. To try the SPGraphics beta, disable ViewDistance and restart.":
                "F8 opens Mods in game. Dimmed modules open Overview when unavailable. Quick uses your pinned actions.";
            var info=Para(tip);info.Foreground=B(duplicate?Warning:Soft);
            page.Children.Add(Pad(Box(Stack(Heading("ModUI 2",Mono("NEXT REGULAR LAUNCH",12,Mint)),picks,
                Pad(info,0,5))),0,0,0,17));
        }
        void RefreshInstruments()
        {
            if(launched==null || launched.HasExited)return;
            var r=PanelReport.Read(Path.Combine(user,"ModUI2","session.json"),launched.Id,launched.StartTime.ToUniversalTime());
            instruments.Children.Clear();
            if(r==null)
            {
                instruments.Children.Add(Para("Waiting for ModUI 2. Live readings require a compatible mod and an active desktop session."));
                return;
            }
            instruments.Children.Add(Across(T(r.runtime,14,Bright,true),Badge(r.scene??"Game")));
            var grid=new UniformGrid {Columns=2};
            for(int i=0;i<r.ids.Length;i++)
                grid.Children.Add(Pad(Box(Stack(T(r.ids[i],12,Soft),Pad(T(r.states[i],15,Bright,true),0,5)),13,"#101A26"),4,4,4,4));
            instruments.Children.Add(Pad(grid,-4,11,-4));
            if(!string.IsNullOrWhiteSpace(r.extras))instruments.Children.Add(Pad(Para("Loaded    "+r.extras),0,8));
        }
        void ShowInstruments()
        {
            if(launched==null)return;
            if(instruments.Parent is Panel old)old.Children.Remove(instruments);
            RefreshInstruments();
            page.Children.Add(Pad(Box(Stack(Heading("ModUI 2",Badge("SESSION")),instruments)),0,0,0,16));
        }
    }
}
