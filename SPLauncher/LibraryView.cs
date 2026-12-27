using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SPLauncher
{
    internal sealed partial class Desk
    {
        string search="", historySearch="", feedback="";
        int sort, batch, historyBatch, group;
        bool trashOnly, listView;
        readonly Dictionary<string,Task<ImageSource>> previews=new Dictionary<string,Task<ImageSource>>();
        readonly SemaphoreSlim previewSlots=new SemaphoreSlim(2);
        static bool Includes(string input,string query) { return (input??"").Contains(query,StringComparison.OrdinalIgnoreCase); }
        static FrameworkElement Search(TextBox box,string hint)
        {
            box.ToolTip=hint;
            Describe(box,hint);
            var holder=Pad(T(hint,13,Muted),13);
            holder.IsHitTestVisible=false;
            var panel=new Grid();
            panel.Children.Add(box);panel.Children.Add(holder);
            void Update() { holder.Visibility=box.Text=="" ? Visibility.Visible:Visibility.Hidden; }
            box.TextChanged+=(s,e)=>Update();Update();
            return panel;
        }

        async Task<ImageSource> LoadPreview(Hangar lib,Craft craft)
        {
            await previewSlots.WaitAsync();
            try
            {
                return await Task.Run(()=>{
                    string file=lib.Preview(craft.Hash);
                    return File.Exists(file)?Preview.Photo(Disk.Read(file,12*1024*1024)):Preview.Plan(lib.ReadCurrent(craft));
                });
            }
            finally {previewSlots.Release();}
        }
        async void DrawImage(Image image,Craft craft)
        {
            if(craft.Hash==null || craft.Problem!=null)return;
            try
            {
                if(!cache.TryGetValue(craft.Hash,out var bitmap))
                {
                    if(!previews.TryGetValue(craft.Hash,out var job))
                        previews[craft.Hash]=job=LoadPreview(hangar,craft);
                    try {bitmap=await job;}
                    finally {if(previews.TryGetValue(craft.Hash,out var task) && task==job)previews.Remove(craft.Hash);}
                    // A photo pinned while the plan was rendering takes precedence.
                    if(cache.TryGetValue(craft.Hash,out var pinned))bitmap=pinned;
                    else
                    {
                        if(cache.Count>=72)cache.Clear();
                        cache[craft.Hash]=bitmap;
                    }
                }
                image.Source=bitmap;
            }
            catch(Exception ex) {image.ToolTip=ex.Message;}
        }
        Image Picture(Craft craft,double height)
        {
            var image=new Image {Height=height, Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Stretch };
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            DrawImage(image,craft);
            return image;
        }
        internal Button Tile(Craft c,bool small)
        {
            var photo=Picture(c,small?89:134);
            var title=T(c.Title,14,Bright,true);
            var text=Stack(!small && c.StockId ? (UIElement)Across(title,T("Stock ID",11,Mint)) : title,
                Pad(T(c.Problem!=null?"Unreadable":c.Orphan?"Backup only":c.Parts.ToString("N0")+" parts    ·    "+c.Modified.ToLocalTime().ToString("yyyy-MM-dd"),12,c.Orphan?Warning:Soft),0,3));
            var content=Stack(Box(photo,0,"#152634",6,"Transparent"),Pad(text,7,7,6,5));
            var b=Keyed(Btn(content,()=>Detail(c),"",c.Title+"\n"+c.Id+".xml"),"design"+c.Id);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Padding=new Thickness(5);b.Background=B(PanelColor);b.BorderBrush=B(Line);
            return Pad(b,6,0,6,12);
        }
        Button AircraftRow(Craft c)
        {
            string info=c.Problem!=null?"Unreadable":c.Orphan?"Backup only":c.Parts.ToString("N0")+" parts";
            var date=T(c.Modified.ToLocalTime().ToString("yyyy-MM-dd"),13,Soft);
            var parts=T(info,13,c.Healthy?Soft:Warning);
            parts.Width=111;
            var title=Stack(T(c.Title,14,Bright,true),T((c.StockId?"Stock ID   ·   ":"")+c.Id+".xml",12,Muted));
            var row=Across(title,Row(parts,date,Pad(IconText("\uE76C",Muted,14),24)));
            var b=Keyed(Btn(row,()=>Detail(c),"",c.Title+"\n"+c.Id+".xml"),"design"+c.Id);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Background=B(PanelColor);b.BorderBrush=B(Line);b.Padding=new Thickness(14,10,14,10);
            return Pad(b,0,0,0,6);
        }
        void Aircraft()
        {
            var query=Input(search);
            var order=Keyed(Btn(Row(IconText("\uE8CB",Soft),Pad(T(new[]{"Recent","Name","Parts"}[sort],13,Bright,true),8)),
                ()=>{sort=(sort+1)%3;batch=0;Draw();},"","Sort by recent, name or part count"),"sort");
            var layout=Keyed(Btn(IconText(listView?"\uECA5":"\uEA37",Soft,17),()=>{listView=!listView;Draw();},"",
                listView?"Show thumbnails":"Show a compact list"),"layout");
            var backup=Btn("Back up all",BackupAll,"accent");
            backup.IsEnabled=!running && !scanning && hangar.Items.Any(x=>x.Problem==null);
            page.Children.Add(Across(SearchField(query,"Search aircraft or save ID"),Row(order,Pad(layout,8),Pad(backup,8))));
            if(running) page.Children.Add(Pad(Para("Game running. Editing is locked. You can still pin a photo of the open design."),0,12));
            if(feedback!="")page.Children.Add(Pad(Para(feedback),0,10));
            Panel grid=listView?(Panel)Stack():new UniformGrid {Columns=3};
            var caption=T("",13,Soft);
            var prev=Btn(IconText("\uE76B"),()=>{batch--;Draw();},"flat","Previous page");
            var next=Btn(IconText("\uE76C"),()=>{batch++;Draw();},"flat","Next page");
            var filters=Filters(new[]{"All","Custom IDs","Stock IDs","Backups only"},group,
                value=>{group=value;batch=0;Draw();},"airFilter");
            page.Children.Add(Pad(Across(filters,Row(Pad(caption,0,0,12),prev,next)),0,12,0,12));
            page.Children.Add(listView?grid:Pad(grid,-6,0,-6));
            void ShowItems()
            {
                grid.Children.Clear();
                IEnumerable<Craft> matches=hangar.Items.Where(c=>Includes(c.Title,search)||Includes(c.Id,search));
                if(group==1)matches=matches.Where(c=>!c.StockId&&!c.Orphan);
                if(group==2)matches=matches.Where(c=>c.StockId&&!c.Orphan);
                if(group==3)matches=matches.Where(c=>c.Orphan);
                if(sort==1)matches=matches.OrderBy(c=>c.Title);
                if(sort==2)matches=matches.OrderByDescending(c=>c.Parts);
                var items=matches.ToList();
                int count=items.Count;
                batch=Math.Max(0,Math.Min(batch,Math.Max(0,(count-1)/12)));
                caption.Text=count==0?"No matching designs":(1+batch*12)+"–"+Math.Min(count,batch*12+12)+" of "+count+" items";
                prev.IsEnabled=batch>0;next.IsEnabled=(batch+1)*12<count;
                foreach(var c in items.Skip(12*batch).Take(12))grid.Children.Add(listView?AircraftRow(c):Tile(c,false));
            }
            query.TextChanged+=(s,e)=>{search=query.Text;batch=0;ShowItems();};ShowItems();
        }
        Window Dialog(string title,double width=540)
        {
            var dialog=new Window { Owner=this, ShowInTaskbar=false, Title=title, Width=width, SizeToContent=SizeToContent.Height,
                MaxHeight=SystemParameters.WorkArea.Height-34, Background=B(Base),Foreground=B(Bright),FontFamily=Sans,
                ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,UseLayoutRounding=true };
            DarkBar(dialog);
            return dialog;
        }
        void ContentFor(Window w,StackPanel content)
        {
            w.Content=new ScrollViewer { Content=Pad(content,23,20,23,22),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        }
        bool Confirm(string title,string body)
        {
            return MessageBox.Show(this,body,title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        }
        void Changed(string message)
        {
            feedback=message;hangar.Scan();Draw();
        }
        async void BackupAll()
        {
            if(scanning || running || !Confirm("Back up all designs","Save a local revision of every readable design and its game backup? Unchanged data is shared. No game files will be modified."))return;
            if(scanning || running)return;
            scanning=true;
            feedback="Saving local revisions…";
            Draw();
            int done=0,skipped=0;
            try
            {
                var items=hangar.Items.ToList();
                // Do not mutate the active history while the archive is on screen.
                var target=Library();
                await Task.Run(()=>{
                    foreach(var item in items)
                    {
                        if(item.Problem!=null){skipped++;continue;}
                        try {target.Save(item,"Backup");done++;}
                        catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException){skipped++;}
                    }
                });
                feedback=done+" items backed up. "+skipped+" skipped.";
            }
            catch(Exception ex){feedback="Backup stopped after "+done+" items. "+ex.Message;}
            finally {scanning=false;await RefreshData();}
        }
        void Detail(Craft c)
        {
            var d=Dialog("Aircraft details",575);
            var shot=Picture(c,198);
            var content=Stack(T(c.Title,23,Bright,true),Pad(Para("Save ID    "+c.Id+"    ·    "+c.Parts.ToString("N0")+" parts    ·    "+c.Modified.ToLocalTime().ToString("g")),0,4,0,13),
                Box(shot,0,"#152634"));
            if (c.StockId) content.Children.Add(Pad(Para("This ID matches a stock aircraft. Your local design may have been modified."),0,8));
            if(c.Problem!=null)
            {
                content.Children.Add(Pad(Para("Read failed. "+c.Problem),0,14));
                ContentFor(d,content); d.ShowDialog(); return;
            }
            var choose=Btn("Choose photo",()=>{
                var picker=new OpenFileDialog { Filter="Images|*.jpg;*.jpeg;*.png;*.bmp",Title="Choose an aircraft photo" };
                if(picker.ShowDialog(d)!=true)return;
                var photo=Preview.Photo(Disk.Read(picker.FileName,20*1024*1024));
                Pin(c,photo);shot.Source=photo;
            });
            var capture=Btn("Capture designer",async()=>{
                try
                {
                    var bmp=Preview.Photo(await Preview.Capture());
                    if(!d.IsVisible)return;
                    var view=Dialog("Check the current design"); view.Owner=d;
                    var ok=Btn("Pin to this revision",()=>{ Pin(c,bmp);shot.Source=bmp; view.Close(); },"accent");
                    ContentFor(view,Stack(Para("Is this the saved revision of "+c.Id+"? The designer may contain unsaved edits."),
                        Pad(new Image{Source=bmp,Height=235,Stretch=Stretch.Uniform},0,12,0,12),ok));
                    view.ShowDialog();
                }
                catch(Exception e) { MessageBox.Show(e.Message,"Designer capture"); }
            },"","Capture the currently open design with SPBridge. This never loads a different one.");
            capture.IsEnabled=running && !isolated;
            content.Children.Add(Pad(Row(choose,Pad(capture,8),Pad(Link("Versions",()=>{historySearch=c.Id;historyBatch=0;trashOnly=false;d.Close();Go(2);}),12)),0,10));
            content.Children.Add(Rule());
            if(c.Orphan)
            {
                var id=Input(c.Id+" recovered");
                Describe(id,"Recovered save ID");
                var recover=Btn("Recover as copy",()=>{ hangar.RecoverOrphan(c,id.Text);d.Close();Changed("Recovered "+id.Text+"."); },"accent");
                recover.IsEnabled=!running && !scanning;
                content.Children.Add(Para("The game backup has no matching XML. Recover it under a new save ID."));
                content.Children.Add(Pad(Across(id,recover),0,10));
            }
            else
            {
                var note=Input();
                var save=Btn("Save revision",()=>{
                    hangar.Save(c,"Manual",note.Text);d.Close();Changed("Saved a revision of "+c.Id+".");
                },"accent");
                var id=Input(c.Id+" copy");var name=Input(c.Title+" copy");
                Describe(id,"New save ID");Describe(name,"Display name");
                var copy=Btn("Create copy",()=>{
                    hangar.Copy(c,id.Text,name.Text);d.Close();search="";batch=0;sort=0;group=0;Changed("Created "+id.Text+".");
                });
                var remove=Btn(T("Move to trash",13,Red,true),()=>{
                    if(!Confirm("Move to launcher trash?","Remove this design and its paired .bak from the game?\n\n"+Path.Combine(hangar.Folder,c.Id+".xml")+
                        "\n\nA verified recovery copy will remain in Archive. Steam Cloud may sync this change."))return;
                    hangar.Trash(c);
                    d.Close();Changed("Moved "+c.Id+" to Archive.");
                },"flat");
                copy.IsEnabled=save.IsEnabled=remove.IsEnabled=!running && !scanning;
                content.Children.Add(Across(Search(note,"Revision note (optional)"),save));
                content.Children.Add(Rule());
                content.Children.Add(Across(Stack(T("New save ID",13,Soft),Pad(id,0,5)),Stack(T("Display name",13,Soft),Pad(name,0,5)),10,1));
                content.Children.Add(Pad(Across(copy,remove),0,13));
            }
            if(running)content.Children.Add(Pad(Para("Close the game before changing designs."),0,8));
            ContentFor(d,content);d.ShowDialog();Draw();
        }
        void Pin(Craft c,BitmapSource image)
        {
            hangar.ReadCurrent(c);
            Preview.Pin(hangar.Preview(c.Hash),image);
            cache[c.Hash]=image;
        }
        void RestoreDialog(Revision r)
        {
            var d=Dialog("Restore revision");
            var current=hangar.Items.FirstOrDefault(c=>c.Id==r.Id && c.Healthy);
            string target=hangar.Items.Any(c=>c.Id.Equals(r.Id,StringComparison.OrdinalIgnoreCase))?r.Id+" restored":r.Id;
            var id=Input(target);Describe(id,"Save ID for the restored design");
            var restore=Btn("Restore copy",()=>{
                hangar.Restore(r,id.Text);d.Close();Changed("Restored "+id.Text+".");
            },"accent");
            var content=Stack(T(r.Name,20,Bright,true),Pad(Para(r.Id+"    ·    "+r.Utc.ToLocalTime().ToString("g")),0,5,0,12),
                Para("Save under an unused ID. The archived display name is preserved."),Pad(Across(id,restore),0,10));
            if (r.Backup!=null) content.Children.Add(Pad(Btn("Recover paired .bak under this ID",()=>{
                hangar.Restore(r,id.Text,null,true);d.Close();Changed("Recovered game backup as "+id.Text+".");
            }),0,10));
            if(current!=null)
            {
                content.Children.Add(Rule());
                content.Children.Add(Btn(T("Replace original   ·   "+r.Id,13,Warning,true),()=>{
                    if(!Confirm("Replace current design?","Replace "+r.Id+".xml and its paired backup? The current state will be archived first."))return;
                    hangar.Restore(r,r.Id,current);d.Close();Changed("Restored original "+r.Id+".");
                }));
            }
            ContentFor(d,content);d.ShowDialog();
        }
        void Archive()
        {
            var box=Input(historySearch);
            var filter=Filters(new[]{"All revisions","Trash"},trashOnly?1:0,
                value=>{trashOnly=value==1;historyBatch=0;Draw();},"archive");
            page.Children.Add(Across(SearchField(box,"Search revisions, save IDs or notes"),filter));
            var info=T("",13,Soft);
            var back=Btn(IconText("\uE76B"),()=>{historyBatch--;Draw();},"flat","Previous page");
            var next=Btn(IconText("\uE76C"),()=>{historyBatch++;Draw();},"flat","Next page");
            page.Children.Add(Pad(Across(info,Row(back,next)),0,8,0,8));
            var list=Stack();page.Children.Add(list);
            void Filter()
            {
                var found=hangar.History.Where(r=>(!trashOnly || r.Kind=="Trash") &&
                    (Includes(r.Id,historySearch)||Includes(r.Name,historySearch)||Includes(r.Note,historySearch))).ToList();
                list.Children.Clear();
                historyBatch=Math.Max(0,Math.Min(historyBatch,Math.Max(0,(found.Count-1)/18)));
                back.IsEnabled=historyBatch>0;next.IsEnabled=(historyBatch+1)*18<found.Count;
                info.Text=found.Count==0 ? "No matching revisions":(historyBatch*18+1)+"–"+Math.Min((historyBatch+1)*18,found.Count)+" of "+found.Count+" revisions";
                if (!found.Any())
                    list.Children.Add(Box(Stack(T("Local history",18,Bright,true),
                        Pad(Para("Save a revision in Hangar or turn on automatic tracking in Settings. Deleting a design moves it here with its game backup."),0,7),
                        Pad(Link("Open hangar",()=>Go(1)),0,10))));
                foreach(var r in found.Skip(historyBatch*18).Take(18))
                {
                    var restore=Btn("Restore…",()=>RestoreDialog(r));
                    Describe(restore,"Restore "+r.Id,"Review restore options","restore"+r.Key);
                    restore.IsEnabled=!running && !scanning;
                    var left=Stack(T(r.Id,15,Bright,true),T(r.Utc.ToLocalTime().ToString("yyyy-MM-dd   HH:mm")+
                        (r.Backup!=null?"   + .bak":"")+"    ·    "+r.Hash.Substring(0,8),12,Soft));
                    if(!string.IsNullOrWhiteSpace(r.Note))left.Children.Add(Pad(T(r.Note,13,Mint),0,4));
                    if(r.Kind=="Trash" && hangar.Items.Any(i=>i.Id==r.Id))
                        left.Children.Add(T("ID is present in game. Check for a restored or synced copy.",12,Warning));
                    var kind=r.Kind=="Trash"?Badge("Trash",Warning,"#3B3127"):Badge(r.Kind,Soft,"#23364B");
                    list.Children.Add(Pad(Box(Across(left,Row(kind,Pad(restore,19))),14),0,0,0,7));
                }
            }
            box.TextChanged+=(s,e)=>{historySearch=box.Text;historyBatch=0;Filter();};Filter();
        }
    }
}
