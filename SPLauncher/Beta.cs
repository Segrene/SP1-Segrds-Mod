using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SPLauncher
{
    // Only three whitelisted numeric readings can reach the clipboard.
    internal sealed class BetaResults
    {
        internal static readonly string[] Modes={"Stock","Ultra11","Ultra12"};
        internal static readonly string[] Titles={"Original · DX11","Ultra · DX11","Ultra · DX12"};
        readonly Dictionary<string,(string fps,string path)> scores=new Dictionary<string,(string,string)>();
        internal string Active {get;private set;}
        internal string Message {get;private set;}="";
        internal string Path { get { return ResultPath(Active); } }
        internal string ResultPath(string mode) {return mode!=null && scores.TryGetValue(mode,out var n)?n.path:"";}
        internal int Count { get { return scores.Count; } }
        internal bool Rejected {get;private set;}
        public string Score(string mode) {return scores.TryGetValue(mode,out var n)?n.fps+" FPS":"—";}
        public bool Any {get{return scores.Count>0;}}
        internal double Value(string mode)
        {
            return scores.TryGetValue(mode,out var item)?double.Parse(item.fps,CultureInfo.InvariantCulture):0;
        }
        internal static bool Separate(Mod m)
        {
            // Standalone releases and integrated lab builds use separate
            // numbering. Early 2.x prototypes lack the trial protocol.
            return m.Enabled && m.Id=="SPGraphics" && m.Reason==null && m.Number!=null &&
                (m.Number.Major==1 || (m.Number.Major==2 && m.Number.Minor>=5));
        }
        internal static bool Verified(IEnumerable<Mod> mods)
        {
            var enabled=mods.Where(m=>m.Enabled && m.Id=="SPGraphics").Take(2).ToArray();
            return enabled.Length==1 && Separate(enabled[0]);
        }
        internal static string Api(string mode)
        {
            if(!Modes.Contains(mode))throw new System.IO.InvalidDataException("Unknown beta profile");
            return mode=="Ultra12"?"DX12":"DX11";
        }
        internal static ProcessStartInfo Prepare(string game,string log,string mode)
        {
            var info=Simulator.StartInfo(game,Api(mode),log);
            info.ArgumentList.Add("-spgTrial");
            info.ArgumentList.Add(mode);
            return info;
        }
        internal void Begin(string mode)
        {
            if(mode!=null){Api(mode);scores.Remove(mode);}
            Active=mode;
            Rejected=false;
            Message=mode==null?"":"Load the same flight and keep the game in focus.";
        }
        internal void Clear(){scores.Clear();Begin(null);}
        void Reject(string reason)
        {
            scores.Remove(Active);
            Rejected=true;
            switch(reason)
            {
                case "Mixed":Message="DXR and heightfield lighting switched during the run. Retry with a stable lighting path.";break;
                case "Renderer":Message="Renderer mismatch. Check the launch settings.";break;
                case "Camera":Message="The world camera stopped rendering. Retry in a steady flight view.";break;
                case "Distance":Message="View distance did not stay at 500%. Retry with the default trial settings.";break;
                case "Terrain":Message="Ultra terrain lighting stopped. Check the Graphics panel and retry.";break;
                case "Owner":Message="Another provider took over. Enable only SPGraphics and retry.";break;
                case "Lighting":Message="Core lighting or Vanilla Enhanced was unavailable. Check the Graphics panel and retry.";break;
                default:Message="Profile unavailable. Check the renderer and enabled mods.";break;
            }
        }
        internal void Observe(Flight flight)
        {
            if(Active==null || Rejected)return;
            if(flight.Device!="Waiting" && flight.Device!=Api(Active))
            {
                Reject("Renderer");
                return;
            }
            if(flight.Profile!="" && flight.Profile!=Active){Reject("Profile");return;}
            if(flight.Trial=="Warmup")Message="Warming up for 10 seconds.";
            if(flight.Trial=="Waiting")Message="Paused. Resume the flight and keep the game in focus.";
            if(flight.Trial=="Sampling")Message="Measuring 20 seconds of flight.";
            if(flight.Trial=="Blocked" || flight.Trial.StartsWith("Blocked ",StringComparison.Ordinal))
            {
                Reject(flight.Trial.Length>8 ? flight.Trial.Substring(8) : "");
                return;
            }
            if(flight.Device!=Api(Active))return;
            var m=Regex.Match(flight.Trial,@"\AResult (Stock|Ultra11|Ultra12) ([0-9]{1,5}\.[0-9]) (Stock|Raster|DXR|Mixed)\z");
            if(!m.Success || m.Groups[1].Value!=Active)return;
            string path=m.Groups[3].Value;
            if(path=="Mixed"){Reject("Mixed");return;} // Older 2.5 logs included a number.
            if((Active=="Stock")!=(path=="Stock") || (Active=="Ultra11" && path=="DXR")){Reject("Profile");return;}
            scores[Active]=(m.Groups[2].Value,path=="Raster"?"Heightfield":path);
            Message="Recorded "+Score(Active)+" · "+Path+". Close the game before the next run.";
        }
        internal bool Copy(Action<string> write)
        {
            try {write(Comment());return true;}
            catch(ExternalException){return false;}
        }
        internal string Comment()
        {
            return "Original (DX11) "+Score("Stock")+" | DX11 Ultra "+Score("Ultra11")+
                " | DX12 Ultra "+Score("Ultra12")+(ResultPath("Ultra12")=="Heightfield"?" (Heightfield)":"")+Environment.NewLine+"Issues: ";
        }
    }

    internal sealed partial class Desk
    {
        internal readonly BetaResults beta=new BetaResults();
        void BetaCard(bool sessionPage)
        {
            bool listed=mods.Any(m=>m.Enabled && m.Id=="SPGraphics");
            if(!listed && !beta.Any && beta.Active==null)return;
            bool conflict=mods.Any(m=>m.Enabled && m.Id=="ViewDistance");
            bool verified=BetaResults.Verified(mods);
            bool other=mods.Any(m=>m.Enabled && m.Id!="SPGraphics");
            string reason=conflict?"Disable ViewDistance in the game and restart before testing.":
                !verified?"Enable one verified SPGraphics 1.x or 2.5+ development package. Check for duplicate files or registration mismatches.":
                !gameInstalled?"Select the game folder in Settings to run comparisons.":"";
            string note=reason!=""?reason:other?"Other mods are enabled. For comparable results, run SPGraphics alone.":"";
            bool canLaunch=reason=="" && !running && !scanning;
            var label=Row(T("SPGraphics",19,Bright,true),Pad(Badge(verified?"v"+mods.First(BetaResults.Separate).VersionLabel:"CHECK"),10));
            var count=Mono(beta.Count+" / 3",13,beta.Count>0?Mint:Soft);
            var card=Stack(Across(label,Row(T(narrow?"Desktop":"Desktop benchmark",13,Soft),Pad(count,15))));
            if(note!="")card.Children.Add(Pad(Notice(note),0,10,0,2));
            string how=sessionPage && running?"Keep the game in focus. Return here after 30 seconds of flight.":
                "Same flight, camera and weather. Warm up for 10 s, then measure for 20 s. Keep the launcher open.";
            card.Children.Add(Pad(Para(how),0,7,0,13));
            var choices=new UniformGrid{Columns=3};
            double max=Math.Max(1,BetaResults.Modes.Max(beta.Value));
            for(int i=0;i<BetaResults.Modes.Length;i++)
            {
                string mode=BetaResults.Modes[i];
                string title=BetaResults.Titles[i],path=beta.ResultPath(mode);
                bool active=beta.Active==mode && running;
                bool done=path!="";
                string status=done?path:active?"Running…":beta.Active==mode?"Retry":"Start run";
                string ink=done?path=="Heightfield" && mode=="Ultra12"?Warning:Mint:active?Blue:Soft;
                var tag=Mono("0"+(i+1),12,ink);
                var head=Across(Row(tag,Pad(T(title,narrow?13:14,Bright,true),narrow?7:10)),
                    IconText(done?"\uE73E":active?"\uE916":"\uE768",done?ink:Soft,14));
                var score=T(beta.Score(mode),narrow?17:22,done?Bright:Muted,true);
                var result=Across(score,T(status,12,ink,true),5);
                var bar=new Grid{Height=3};
                bar.Children.Add(new Border{Background=B("#33485A"),CornerRadius=new CornerRadius(2)});
                if(done)
                {
                    double ratio=beta.Value(mode)/max;
                    var track=new Grid();
                    track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ratio,GridUnitType.Star)});
                    track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-ratio,GridUnitType.Star)});
                    track.Children.Add(new Border{Background=B(ink),CornerRadius=new CornerRadius(2)});
                    bar.Children.Add(track);
                }
                var body=Stack(head,Pad(result,0,narrow?6:9,0,9),bar);
                string hint=canLaunch?(done?"Repeat this run and replace its result.":"Start a one-time comparison."):
                    running?"Close the game before the next run.":reason==""?"Wait for the local scan.":reason;
                var item=Btn(body,()=>Launch(mode),active?"selected":"",hint);
                item.Padding=new Thickness(narrow?10:14,12,narrow?10:14,13);
                item.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                item.Background=B(active?"#1B3940":"#101B29");
                item.BorderBrush=B(active?"#418F83":"#34495E");
                item.IsEnabled=canLaunch;
                ToolTipService.SetShowOnDisabled(item,true);
                Describe(item,title+"   "+beta.Score(mode)+"   "+status,hint,"trial"+mode);
                item.Margin=new Thickness(5,0,5,0);
                choices.Children.Add(item);
            }
            card.Children.Add(Pad(choices,-5,0,-5,11));
            string prompt=beta.Active!=null && (running || beta.Rejected)?beta.Message:
                !running && beta.Active!=null && beta.Path==""?"No complete sample. Retry in a steady flight view.":
                running?"Close SimplePlanes before starting a comparison.":
                "Each run uses temporary settings. Your regular renderer and graphics preferences stay unchanged.";
            var text=Para(prompt);
            if(beta.Rejected)text.Foreground=B(Warning);
            AutomationProperties.SetLiveSetting(text,AutomationLiveSetting.Polite);
            if(beta.Any)
            {
                var copy=Btn("Copy FPS only",()=>{
                    bool ok=beta.Copy(Clipboard.SetText);
                    text.Text=ok?"Copied FPS, any DX12 heightfield note and a blank issues line. Nothing was posted.":
                        "Clipboard busy. Try copying the results again.";
                    text.Foreground=B(ok?Mint:Warning);
                },"selected","Copies only the three FPS fields, the DX12 heightfield label when needed and a blank issues line.");
                var clear=Btn("Clear",()=>{beta.Clear();Draw();},"flat","Clear comparison results. Session logs stay on disk.");
                clear.IsEnabled=!running;
                card.Children.Add(Across(text,Row(copy,Pad(clear,5))));
            }
            else card.Children.Add(text);
            page.Children.Add(Pad(Box(card,narrow?14:18),0,0,0,16));
        }
    }
}
