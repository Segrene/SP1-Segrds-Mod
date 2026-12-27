using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace SPLauncher
{
    internal sealed partial class Desk
    {
        internal static readonly string VersionLabel=typeof(Desk).Assembly.GetName().Version.ToString(3);
        readonly Border rail=new Border();
        readonly StackPanel footer=new StackPanel();
        bool compact, narrow;
        TextBox searchBox;
        int drawnSection=-1;
        static TextBlock Mono(string value,double size=12,string color=Soft)
        {
            var t=T(value,size,color,true);
            t.FontFamily=new FontFamily("Cascadia Mono, Consolas");
            return t;
        }
        static Border Notice(string message,FrameworkElement action=null)
        {
            var body=Para(message);
            body.Foreground=B(Warning);
            var row=new DockPanel();
            var icon=Pad(IconText("\uE7BA",Warning),0,0,11);
            row.Children.Add(icon);
            if(action!=null){DockPanel.SetDock(action,Dock.Right);row.Children.Add(Pad(action,12));}
            row.Children.Add(body);
            return Box(row,12,"#2B2823",8,"#5E4931");
        }

        static readonly ControlTemplate FieldFace=(ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='TextBox'>
 <Border Name='frame' CornerRadius='7' BorderThickness='1' BorderBrush='#394F66' Background='#0D1723'>
  <ScrollViewer Name='PART_ContentHost' Focusable='False' VerticalAlignment='Center'/>
 </Border>
 <ControlTemplate.Triggers>
  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#66849E'/></Trigger>
  <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#6CE5C9'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>");
        FrameworkElement SearchField(TextBox box,string title)
        {
            searchBox=Keyed(box,"search"+section);
            Describe(box,title,"Ctrl+F to focus. Escape to clear.");
            AutomationProperties.SetAcceleratorKey(box,"Ctrl+F");
            box.ToolTip=title+"   ·   Ctrl+F";
            box.Padding=new Thickness(35,8,40,8);
            var g=new Grid();
            var glyph=Pad(IconText("\uE721",Muted,15),12);
            glyph.HorizontalAlignment=HorizontalAlignment.Left;
            var hint=Pad(T(title,13,Muted),36,0,55);
            var key=Pad(Mono("Ctrl F",11,Muted),0,0,12);
            key.HorizontalAlignment=HorizontalAlignment.Right;
            glyph.IsHitTestVisible=hint.IsHitTestVisible=key.IsHitTestVisible=false;
            var clear=Btn(IconText("\uE711",Soft,12),()=>{box.Clear();box.Focus();},"flat","Clear search   ·   Esc");
            clear.Padding=new Thickness(8);clear.Margin=new Thickness(3);
            clear.HorizontalAlignment=HorizontalAlignment.Right;
            g.Children.Add(box);g.Children.Add(glyph);g.Children.Add(hint);g.Children.Add(key);g.Children.Add(clear);
            void Update()
            {
                bool empty=box.Text.Length==0;
                hint.Visibility=empty?Visibility.Visible:Visibility.Hidden;
                key.Visibility=empty && !narrow?Visibility.Visible:Visibility.Hidden;
                clear.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
            }
            box.TextChanged+=(o,e)=>Update();Update();
            return g;
        }
        StackPanel Filters(string[] labels,int selected,Action<int> select,string id)
        {
            var picks=Row();
            for(int i=0;i<labels.Length;i++)
            {
                int key=i;
                bool chosen=i==selected;
                var pick=Keyed(Btn(labels[i],()=>select(key),chosen?"selected":"flat"),id+i);
                pick.Padding=new Thickness(narrow?9:13,7,narrow?9:13,8);
                if(chosen)AutomationProperties.SetItemStatus(pick,"Selected");
                picks.Children.Add(pick);
            }
            return picks;
        }
        static string TextLabel(DependencyObject root)
        {
            if(root==null)return "";
            if(root is TextBlock t)return t.FontFamily==Symbols?"":t.Text;
            return string.Join(" ",LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
                .Select(TextLabel).Where(s=>!string.IsNullOrWhiteSpace(s)));
        }
        static void Describe(FrameworkElement e,string name,string hint=null,string id=null)
        {
            AutomationProperties.SetName(e,string.IsNullOrEmpty(name)?hint??"":name);
            if(!string.IsNullOrEmpty(hint))AutomationProperties.SetHelpText(e,hint);
            if(id!=null)AutomationProperties.SetAutomationId(e,id);
        }
        static T Keyed<T>(T control,string id) where T:Control
        {
            AutomationProperties.SetAutomationId(control,id);
            return control;
        }
        static IEnumerable<Control> ControlsIn(DependencyObject root)
        {
            if(root is Button || root is TextBox){yield return (Control)root;yield break;}
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var c in ControlsIn(child))yield return c;
        }
#if LAUNCHER_TEST
        internal List<Control> TestControls(){return ControlsIn(this).ToList();}
        internal string TestText(){return TextLabel(page);}
#endif
        static string ControlKey(Control control)
        {
            string id=AutomationProperties.GetAutomationId(control);
            return id!=""?id:AutomationProperties.GetName(control);
        }
        // Replacing the page must not send a keyboard user to the first item on every poll.
        (string key,int index,int start,int length) RememberFocus()
        {
            bool same=section==drawnSection;
            drawnSection=section;
            var current=(IsActive?Keyboard.FocusedElement:FocusManager.GetFocusedElement(this)) as Control;
            if(current==null || Window.GetWindow(current)!=this)return default;
            if(!same)return ("nav"+section,0,0,0);
            var input=current as TextBox;
            string key=ControlKey(current);
            if(key=="")return default;
            int index=ControlsIn(this).TakeWhile(c=>c!=current).Count(c=>ControlKey(c)==key);
            return (key,index,input?.SelectionStart??0,input?.SelectionLength??0);
        }
        void RestoreFocus((string key,int index,int start,int length) focus)
        {
            if(string.IsNullOrEmpty(focus.key))return;
            var target=ControlsIn(this).Where(c=>ControlKey(c)==focus.key).Skip(focus.index).FirstOrDefault();
            if(target==null || !target.IsEnabled)return;
            if(IsActive)target.Focus();
            else FocusManager.SetFocusedElement(this,target);
            if(target is TextBox t)t.Select(focus.start,focus.length);
        }
        void Shortcuts(object sender,KeyEventArgs e)
        {
            Key k=e.Key==Key.System?e.SystemKey:e.Key;
            var mods=Keyboard.Modifiers;
            if(mods==ModifierKeys.Alt && k>=Key.D1 && k<=Key.D6)Go(k-Key.D1);
            else if(mods==ModifierKeys.None && k==Key.F5)
            { if(!scanning)_=RefreshData(); }
            else if(mods==ModifierKeys.Control && k==Key.F)
            {
                if(searchBox==null && ready)Go(1);
                if(searchBox!=null){searchBox.BringIntoView();searchBox.Focus();searchBox.SelectAll();}
            }
            else if(mods==ModifierKeys.None && k==Key.Escape && searchBox!=null && searchBox.IsKeyboardFocused)
                searchBox.Clear();
            else if(mods==ModifierKeys.Control && k==Key.Enter && section==0 && ready && !scanning && !e.IsRepeat)
            {
                try {if(running)Go(4);else Launch();}
                catch(Exception ex){MessageBox.Show(this,ex.Message,"SPLauncher",MessageBoxButton.OK,MessageBoxImage.Warning);}
            }
            else return;
            e.Handled=true;
        }
        void BuildShell()
        {
            // Keep the full hit area of the track even when the scroll indicator is thin.
            scroll.Resources[typeof(ScrollBar)]=(Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ScrollBar'>
 <Setter Property='Width' Value='13'/>
 <Setter Property='Template'>
  <Setter.Value>
   <ControlTemplate TargetType='ScrollBar'>
    <Track Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True'>
     <Track.DecreaseRepeatButton>
      <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/>
     </Track.DecreaseRepeatButton>
     <Track.Thumb>
      <Thumb MinHeight='28'>
       <Thumb.Template>
        <ControlTemplate TargetType='Thumb'>
         <Border Background='Transparent'><Border Name='grip' CornerRadius='3' Margin='4,5,3,5' Background='#40566B'/></Border>
         <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='grip' Property='Background' Value='#8FAABD'/></Trigger>
          <Trigger Property='IsDragging' Value='True'><Setter TargetName='grip' Property='Background' Value='#6CE5C9'/></Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate>
       </Thumb.Template>
      </Thumb>
     </Track.Thumb>
     <Track.IncreaseRepeatButton>
      <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/>
     </Track.IncreaseRepeatButton>
    </Track>
   </ControlTemplate>
  </Setter.Value>
 </Setter>
</Style>");
            var shell=new DockPanel { Background=B(Base) };
            var nav=new DockPanel();
            DockPanel.SetDock(footer,Dock.Bottom);
            nav.Children.Add(footer);nav.Children.Add(side);
            rail.Background=B("#101A26");
            rail.BorderBrush=B(Line);
            rail.BorderThickness=new Thickness(0,0,1,0);
            rail.Child=nav;
            DockPanel.SetDock(rail,Dock.Left);
            shell.Children.Add(rail);
            page.MaxWidth=1360;
            scroll.Content=page;
            shell.Children.Add(scroll);
            Content=shell;
            void Layout(double width)
            {
                bool small=width<1090, tight=width<(small?980:1140);
                if(!double.IsNaN(rail.Width) && compact==small && narrow==tight)return;
                compact=small;
                narrow=tight;
                rail.Width=small?74:208;
                page.Margin=small?new Thickness(17,15,17,22):new Thickness(27,20,23,26);
                if(IsLoaded)Draw();
            }
            Layout(Width);
            SizeChanged+=(s,e)=>{if(e.WidthChanged)Layout(e.NewSize.Width);};
            PreviewKeyDown+=Shortcuts;
        }

        void Nav()
        {
            side.Children.Clear();footer.Children.Clear();
            var mark=new Image {Source=Icon,Height=40,Width=40};
            var logo=Row(mark);
            if(!compact)logo.Children.Add(Pad(T("SPLauncher",20,Bright,true),9));
            logo.ToolTip="SPLauncher "+VersionLabel;
            side.Children.Add(Pad(logo,compact?16:20,22,0,24));
            void Section(StackPanel panel,int i)
            {
                bool current=section==i;
                string text=sections[i], tip=text+"   ·   Alt+"+(i+1);
                var ink=current?Mint:Soft;
                var icon=IconText(icons[i],ink,18);
                icon.Width=22;icon.TextAlignment=TextAlignment.Center;
                var item=Row(icon);
                if(!compact)
                {
                    item.Children.Add(Pad(T(text,15,current?Mint:Bright,current),13));
                    if(i==3 && Updates>0)item.Children.Add(Pad(Badge(Updates.ToString()),10));
                }
                var b=Btn(item,()=>Go(i),current?"selected":"flat",tip);
                Describe(b,text,tip,"nav"+i);
                AutomationProperties.SetItemStatus(b,current?"Current page":"");
                AutomationProperties.SetAcceleratorKey(b,"Alt+"+(i+1));
                b.Padding=new Thickness(compact?0:16,0,0,0);
                b.Height=44;
                b.HorizontalContentAlignment=compact?HorizontalAlignment.Center:HorizontalAlignment.Left;
                var g=new Grid();
                g.Children.Add(b);
                if(current)g.Children.Add(new Border{Width=3,Height=22,CornerRadius=new CornerRadius(2),
                    Background=B(Mint),HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false});
                panel.Children.Add(Pad(g,12,0,12,5));
            }
            for(int i=0;i<5;i++)
            {
                if(i==3)side.Children.Add(Pad(new Border{Height=1,Background=B(Line)},22,10,22,15));
                Section(side,i);
            }
            if(!compact)
            {
                bool local=section==2 || section==3 || section==4 && !string.IsNullOrEmpty(prefs.LastLog);
                var find=Btn(Row(IconText("\uE721",Muted,15),Pad(T(local?"Filter page":"Find aircraft",13,Soft),10),Pad(Mono("Ctrl F",11,Muted),12)),
                    ()=>{if(!local)Go(1);if(searchBox!=null){searchBox.BringIntoView();searchBox.Focus();searchBox.SelectAll();}},
                    "flat",local?"Filter this page":"Search the hangar");
                find.IsEnabled=ready;
                find.Padding=new Thickness(7,9,7,10);
                footer.Children.Add(Pad(find,10,0,10,10));
            }
            Section(footer,5);
            if(!compact)footer.Children.Add(Pad(T("v"+VersionLabel+"    /    Windows",12,Muted),30,10,0,20));
            else footer.Children.Add(new Border {Height=12});
        }
        void Header()
        {
            var refresh=Keyed(Btn(IconText("\uE72C",Soft,16),async()=>await RefreshData(),"","Refresh local data   ·   F5"),"refresh");
            refresh.IsEnabled=!scanning;
            refresh.Padding=new Thickness(9);
            AutomationProperties.SetAcceleratorKey(refresh,"F5");
            bool valid=gameInstalled;
            string state=scanning?"Reading files":running?"Game running":valid?"Ready to launch":"Select game folder";
            var label=T(state,13,scanning?Soft:running?Blue:valid?Mint:Warning,true);
            AutomationProperties.SetLiveSetting(label,AutomationLiveSetting.Polite);
            var status=Row(IconText("\uEA3B",scanning?Soft:running?Blue:valid?Mint:Warning,9),Pad(label,8,0,18),refresh);
            page.Children.Add(Pad(Across(T(sections[section],narrow?24:28,Bright,true),status),0,0,0,narrow?13:18));
        }
    }
}
