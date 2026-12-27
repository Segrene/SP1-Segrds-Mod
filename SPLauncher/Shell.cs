using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Threading;

namespace SPLauncher
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var app = new Application();
#if LAUNCHER_TEST
            return Checks.Run(app,args);
#else
            using (var mutex = new Mutex(true,@"Local\SPLauncher.SP1.instance",out var first))
            {
                if (!first) { MessageBox.Show("SPLauncher is already open.","SPLauncher"); return 0; }
                try
                {
                    app.DispatcherUnhandledException += (s,e) => { e.Handled=true; MessageBox.Show(e.Exception.Message,"SPLauncher"); };
                    return app.Run(new Desk(Simulator.Home,Simulator.User,false));
                }
                catch (Exception e) { MessageBox.Show(e.Message,"SPLauncher"); return 1; }
            }
#endif
        }
    }

    internal sealed partial class Desk : Window
    {
        const string Base="#0D141E", PanelColor="#151F2C", Line="#263446", Bright="#F2F7FB",
            Soft="#B4C6D8", Muted="#92A9BE", Mint="#6CE5C9", Dark="#09282B", Warning="#FFD193", Red="#FF9D9B", Blue="#92CAFF";
        static readonly FontFamily Sans=new FontFamily("Segoe UI Variable Text, Segoe UI");
        static readonly FontFamily Symbols=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static readonly BrushConverter Paint=new BrushConverter();
        static readonly Dictionary<string,SolidColorBrush> colors=new Dictionary<string,SolidColorBrush>();
        static SolidColorBrush B(string code)
        {
            if(colors.TryGetValue(code,out var brush))return brush;
            brush=(SolidColorBrush)Paint.ConvertFromString(code);
            brush.Freeze();colors[code]=brush;return brush;
        }
        static readonly ControlTemplate ButtonFace=(ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>
 <Grid>
  <Border Background='{TemplateBinding Background}' CornerRadius='7' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'/>
  <Border Name='hover' CornerRadius='7' IsHitTestVisible='False'/>
  <ContentPresenter Margin='{TemplateBinding Padding}' VerticalAlignment='Center' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/>
 </Grid>
 <ControlTemplate.Triggers>
  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hover' Property='Background' Value='#18B7FCF3'/></Trigger>
  <Trigger Property='IsPressed' Value='True'><Setter TargetName='hover' Property='Background' Value='#284B8392'/></Trigger>
  <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='hover' Property='BorderBrush' Value='#D2FFF7'/><Setter TargetName='hover' Property='BorderThickness' Value='2'/></Trigger>
  <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.68'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>");
        static TextBlock T(string text, double size=14, string color=Bright, bool bold=false)
        {
            return new TextBlock { Text=text, FontFamily=Sans, FontSize=size, Foreground=B(color),
                FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming=TextTrimming.CharacterEllipsis, VerticalAlignment=VerticalAlignment.Center };
        }
        static TextBlock Para(string text)
        {
            var t=T(text,13,Soft); t.TextWrapping=TextWrapping.Wrap; t.LineHeight=20; return t;
        }
        static TextBlock IconText(string glyph, string color=Soft, double size=16)
        {
            var t=T(glyph,size,color); t.FontFamily=Symbols; t.TextTrimming=TextTrimming.None; return t;
        }
        static U Pad<U>(U e, double left=0, double top=0, double right=0, double bottom=0) where U:FrameworkElement
        { e.Margin=new Thickness(left,top,right,bottom); return e; }
        static StackPanel Stack(params UIElement[] items)
        {
            var panel=new StackPanel();
            foreach(var item in items) if(item!=null) panel.Children.Add(item);
            return panel;
        }
        static StackPanel Row(params UIElement[] items)
        {
            var p=Stack(items);p.Orientation=Orientation.Horizontal;return p;
        }
        static Grid Across(FrameworkElement left, FrameworkElement right, double space=12, double proportion=0)
        {
            var g=new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(space)});
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=proportion<=0 ? GridLength.Auto : new GridLength(proportion,GridUnitType.Star)});
            Grid.SetColumn(right,2);g.Children.Add(left);g.Children.Add(right);return g;
        }
        static Border Box(UIElement item, double pad=18, string color=PanelColor, double radius=10, string edge=Line)
        {
            return new Border { Background=B(color), BorderBrush=B(edge), BorderThickness=new Thickness(edge=="Transparent"?0:1),
                CornerRadius=new CornerRadius(radius), Padding=new Thickness(pad), Child=item };
        }
        static Border Badge(string text, string color=Mint, string bg="#173637")
        {
            var b=Box(T(text,12,color,true),0,bg,5,"Transparent");
            b.Padding=new Thickness(9,4,9,5); b.VerticalAlignment=VerticalAlignment.Center;b.HorizontalAlignment=HorizontalAlignment.Left;return b;
        }
        static Button Btn(object content, Action action, string style="", string tip=null)
        {
            bool primary=style=="accent", active=style=="selected", transparent=style=="flat";
            var b=new Button { Template=ButtonFace, Background=B(primary?Mint:active?"#1C3C41":transparent?"Transparent":"#202F40"),
                BorderBrush=B(primary||transparent||active?"Transparent":"#324358"), BorderThickness=new Thickness(1),
                Foreground=B(primary?Dark:active?Mint:Bright), FontFamily=Sans, FontWeight=FontWeights.SemiBold, FontSize=13,
                Cursor=System.Windows.Input.Cursors.Hand, Content=content, ToolTip=tip,
                Padding=new Thickness(13,8,13,9),HorizontalContentAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center };
            Describe(b,content as string ?? TextLabel(content as DependencyObject),tip);
            b.Click+=(s,e)=>{ try { action(); } catch(Exception ex){ MessageBox.Show(Window.GetWindow(b) ?? Application.Current.MainWindow,ex.Message,"SPLauncher",MessageBoxButton.OK,MessageBoxImage.Warning); } };
            return b;
        }
        static TextBox Input(string initial="")
        {
            return new TextBox { Template=FieldFace,FontFamily=Sans, Background=B("#0F1925"),Foreground=B(Bright),Text=initial, BorderBrush=B("#374B60"),
                CaretBrush=B(Mint),SelectionBrush=B("#397671"),FontSize=14,Padding=new Thickness(11,8,11,8),MaxLength=256,
                VerticalContentAlignment=VerticalAlignment.Center,MinHeight=38 };
        }
        static UIElement Rule() { return Pad(new Border{ Background=B(Line), Height=1 },0,12,0,12); }
        static Grid Heading(string label, FrameworkElement button)
        { return Pad(Across(T(label,18,Bright,true),button),0,0,0,12); }
        static Button Link(string label,Action clicked)
        {
            var b=Btn(Row(T(label,13,Mint,true),Pad(IconText("\uE76C",Mint,11),7)),clicked,"flat");
            b.Padding=new Thickness(7,4,4,5);return b;
        }

        readonly string home, user, prefsFile, releaseFile;
        readonly bool testing, isolated, preservePrefs;
        bool gameInstalled;
        string settingsNotice="";
        internal SavedGraphics graphics=new SavedGraphics();
        internal Preferences prefs;
        internal Releases releases;
        internal Hangar hangar;
        internal List<Mod> mods=new List<Mod>();
        readonly Dictionary<string,ImageSource> cache=new Dictionary<string,ImageSource>();
        readonly StackPanel side=new StackPanel(), page=new StackPanel();
        readonly ScrollViewer scroll=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        readonly DispatcherTimer watch=new DispatcherTimer { Interval=TimeSpan.FromSeconds(2) };
        readonly string[] sections={"Flight deck","Hangar","Archive","Mods","Session","Settings"};
        readonly string[] icons={"\uE80F","\uE709","\uE81C","\uE74C","\uE9D9","\uE713"};
        internal Flight session=new Flight();
        internal int section;
        internal bool running;
        bool scanning, checking, ready;
        string warning="", onlineError="";
        Process launched;
#if LAUNCHER_TEST
        internal Process TestProcess { get { return launched; } }
        internal void TestTick() { Tick(); }
        internal bool TestScanning { get { return scanning; } }
#endif

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int key, ref int value, int size);
        static void DarkBar(Window w)
        {
            w.SourceInitialized+=(s,e)=> { int on=1; DwmSetWindowAttribute(new WindowInteropHelper(w).Handle,20,ref on,4); };
        }
        public Desk(string appHome,string data,bool test,bool isolated=false)
        {
            home=appHome; user=data; testing=test; this.isolated=isolated;
            Directory.CreateDirectory(home);
            prefsFile=Path.Combine(home,"settings.json");
            releaseFile=Path.Combine(home,"releases.json");
            prefs=Preferences.Read(prefsFile,out preservePrefs);
            if(preservePrefs)settingsNotice="Launcher settings could not be read. The file is preserved. Changes apply only until you close the launcher.";
            try { releases=Releases.Read(releaseFile); }
            catch { releases=new Releases(); onlineError="Saved release data is unavailable."; }
            hangar=Library();
            running=GameRunning();
            Title="SPLauncher"; Icon=BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Launcher.ico"));
            Background=B(Base); FontFamily=Sans; Foreground=B(Bright); UseLayoutRounding=true;
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            WindowStartupLocation=WindowStartupLocation.CenterScreen;
            Width=Math.Min(1260,SystemParameters.WorkArea.Width-32);
            Height=Math.Min(888,SystemParameters.WorkArea.Height-32);
            MinWidth=800; MinHeight=540;
            DarkBar(this);
            BuildShell();
            watch.Tick+=(s,e)=>Tick();
            if (!testing)
            {
                Loaded+=async(s,e)=>{
                    await RefreshData();
                    watch.Start();
                    if (prefs.CheckOnline && DateTime.UtcNow-releases.Checked>=TimeSpan.FromDays(1)) await Check(false);
                };
                Closed+=(s,e)=>{watch.Stop(); if(launched!=null) launched.Dispose();};
            }
        }
        bool GameRunning() {return !isolated && Simulator.Running();}
        Hangar Library() { return new Hangar(Path.Combine(user,"AircraftDesigns"),home,GameRunning,prefs.Game); }
        void SavePrefs()
        {
            if(preservePrefs)return;
            try {Disk.Save(prefsFile,prefs);settingsNotice="";}
            catch(Exception e) when(e is IOException || e is UnauthorizedAccessException)
            {settingsNotice="Launcher settings could not be saved. Changes apply to this session only.";}
        }
        internal async Task RefreshData()
        {
            if(scanning)return;
            scanning=true;
            Draw();
            try
            {
                string selected=prefs.Game;
                bool track=prefs.AutoVersions;
                var inventory=await Task.Run(()=>{
                    var notes=new List<string>();
                    string[] libraries=Array.Empty<string>();
                    if(!isolated)
                    {
                        try {libraries=Simulator.Libraries().ToArray();}
                        catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                        {notes.Add("Steam libraries could not be read. Select the game folder in Settings.");}
                    }
                    string game=string.IsNullOrEmpty(selected)?Simulator.FindGame(libraries):selected;
                    var lib=new Hangar(Path.Combine(user,"AircraftDesigns"),home,GameRunning,game);
                    lib.Scan();
                    if(track && !GameRunning())
                    {
                        foreach(var item in lib.Items.Where(c=>c.Healthy))
                        {
                            try {lib.Save(item,"Auto");}
                            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
                            {notes.Add("Automatic revisions stopped. "+ex.Message);break;}
                        }
                    }
                    if(lib.Unreadable>0)notes.Add(lib.Unreadable+" unreadable files were left untouched.");
                    List<Mod> found;
                    try {found=Mod.Scan(user,libraries);}
                    catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException || ex is InvalidDataException)
                    {
                        found=new List<Mod>();
                        notes.Add("Mod registration is unavailable. Refresh after the game finishes saving.");
                    }
                    return (library:lib,items:found,profile:SavedGraphics.Read(user,found),game,
                        installed:Simulator.Valid(game),note:string.Join(" ",notes));
                });
                hangar=inventory.library;mods=inventory.items;graphics=inventory.profile;
                if(prefs.Game==selected){prefs.Game=inventory.game;gameInstalled=inventory.installed;}
                warning=inventory.note;
                ready=true;
            }
            catch(Exception ex) {warning="Refresh failed. "+ex.Message;}
            finally
            {
                try {await Observe();}
                finally {scanning=false;Draw();}
            }
        }
        internal async Task Check(bool manual)
        {
            if (checking || isolated) return;
            checking=true; onlineError="";
            if(manual) Draw();
            try { releases=await releases.Check(releaseFile); }
            catch (Exception ex) { onlineError="Offline or unavailable. "+ex.Message; }
            finally
            {
                checking=false;
                if(section==0 || section==3)Draw();
                else {var focus=RememberFocus();Nav();RestoreFocus(focus);}
            }
        }
        readonly SemaphoreSlim logReader=new SemaphoreSlim(1,1);
        async Task Observe()
        {
            if(string.IsNullOrEmpty(prefs.LastLog))return;
            // Do not drop the exit sample when a refresh and a timer read overlap.
            await logReader.WaitAsync();
            try
            {
                var previous=session;
                var snapshot=previous.Copy();
                string file=Path.Combine(home,"Logs",Path.GetFileName(prefs.LastLog));
                await Task.Run(()=>snapshot.Observe(file));
                if(previous!=session)return;
                session=snapshot;
                beta.Observe(snapshot);
            }
            catch(Exception e) when(e is IOException || e is UnauthorizedAccessException)
            {warning="The launch log is unavailable. Refresh to retry.";}
            finally {logReader.Release();}
        }
        bool polling;
        async void Tick()
        {
            if(polling)return;
            polling=true;
            try
            {
                bool before=running;
                running=GameRunning();
                bool exited=launched!=null && launched.HasExited;
                if(exited)
                {
                    prefs.Failed=launched.ExitCode!=0;
                    launched.Dispose(); launched=null; SavePrefs();
                }
                if(exited || before!=running)
                {
                    if(!running && !scanning){await RefreshData();return;}
                    if(exited)await Observe();
                    Draw();
                }
                if(running && launched!=null)
                {
                    int n=session.Changes; await Observe();
                    if((section==4 || section==0) && session.Changes!=n) Draw();
                    else if(section==4) RefreshInstruments();
                }
            }
            finally {polling=false;}
        }
        static void Open(string link) { Process.Start(new ProcessStartInfo(link){UseShellExecute=true}); }
        void Go(int target)
        {
            section=target;scroll.ScrollToTop();Draw();
        }
        int Updates { get { return mods.Count(m=>releases.Newer(m) && !prefs.Muted.Contains(m.Id+"@"+releases.Match(m).version)); } }
        internal void Draw()
        {
            var focus=RememberFocus();
            DrawPage();
            RestoreFocus(focus);
        }
        void DrawPage()
        {
            Nav();
            page.Children.Clear();
            searchBox=null;
            Header();
            if(settingsNotice.Length>0)page.Children.Add(Pad(Notice(settingsNotice),0,0,0,12));
            if(warning.Length>0)page.Children.Add(Pad(Notice(warning),0,0,0,12));
            if(!ready && warning=="") {page.Children.Add(Para("Reading aircraft and installed mods…"));return;}
            switch(section)
            {
                case 0: Deck();break;
                case 1: Aircraft();break;
                case 2: Archive();break;
                case 3: ModList();break;
                case 4: Session();break;
                case 5: Settings();break;
            }
        }
    }
}
