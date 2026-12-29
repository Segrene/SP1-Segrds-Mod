// ModUI 2.0 | Desktop host. Every client carries a copy, but a session has
// one owner. Exchange BCL delegates and Unity references only across DLLs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using UnityEngine;

namespace SgModUi
{
    internal sealed class ModUi2 : MonoBehaviour
    {
        const string Channel = "Segrene.ModUI.Desktop.v2";
        static object[] bridge;
        internal static bool Connected { get { return bridge != null && bridge.Length>=3 && (bridge[0] as MonoBehaviour) && !GameUi.HmdActive; } }
        internal static bool Drawing;
        internal static Action<string,bool> Join(object[] entry)
        {
            if (!Application.isPlaying) return null;
            GameObject created=null;
            try
            {
                Validate(entry);
                var data=AppDomain.CurrentDomain.GetData(Channel);
                var target=data as object[];
                if(data!=null && (target==null || target.Length<3 || !(target[0] is MonoBehaviour)))
                    throw new InvalidOperationException("Unknown desktop bridge.");
                if(target==null || !(MonoBehaviour)target[0])
                {
                    created=new GameObject("ModUI 2");
                    DontDestroyOnLoad(created);
                    var host=created.AddComponent<ModUi2>();
                    target=new object[] { host, (Action<object[]>)host.Register, (Action<string,bool>)host.Show };
                }
                var register=target[1] as Action<object[]>;
                var show=target[2] as Action<string,bool>;
                if(register==null || show==null)throw new InvalidOperationException("Invalid desktop callbacks.");
                register(entry);
                if(created)AppDomain.CurrentDomain.SetData(Channel,target);
                bridge=target;
                return show;
            }
            catch (Exception e)
            {
                if(created)Destroy(created);
                Debug.LogWarning("[ModUI] Keeping original controls. " + e.Message);
                return null;
            }
        }

        sealed class Module
        {
            internal string id, name, version, quick, status, terms;
            internal MonoBehaviour owner;
            internal GUI.WindowFunction draw;
            internal Func<string> sample;
            internal Action toggle;
            internal Action<bool> select;
            internal Vector2 scroll;
            internal Func<bool> available;
            internal bool companion, warned, drawFailed;
        }
        readonly List<Module> modules = new List<Module>();
        readonly List<string> pins = new List<string>();
        readonly NguiBlocker blocker = new NguiBlocker("ModUI2", 3);
        Module current;
        string query = "", error = "", runtime = "", extras = "", directory, initial = "";
        bool opened, hidden, quick, started, suppress, needFocusClear;
        float lastSample = -1, lastSent = -1, scale = 1, size = 1, saveAt = -1;
        Rect toolbar, panel, strip;
        // Save positions as a fraction of the available travel, not pixels. The
        // designer, focused controls and library can each live on a different edge.
        const int Bar=0, Library=1, Focus=2, Designer=3;
        static readonly string[] positionKeys={"bar","library","focus","designer"};
        readonly Vector2[] positions={-Vector2.one,-Vector2.one,-Vector2.one,-Vector2.one};
        static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
        const float BaseOpacity=.90f;
        float opacity=BaseOpacity;
        bool compact, compactDesigner=true, minimized;
        bool InDesignerPanel { get {return current!=null && current.id=="RefModel";} }
        bool Focused { get {return current!=null && (InDesignerPanel?compactDesigner:compact);} }
        int LayoutSlot { get {return !opened?Bar:!Focused?Library:InDesignerPanel?Designer:Focus;} }
        int capture, moving=-1;
        bool dragged, cancelDrag;
        Vector2 press, origin;
        float pressScale;
        int pressAction;
        Vector2 listScroll;
        int frames;
        float seconds;
        string fps = "Measuring";
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        bool reporting;
        int process, writing;
        static readonly string[] modes = { "Native", "Quality", "Balanced", "Performance" };
        string mode = "";
        MonoBehaviour upscale;
        FieldInfo modeField, failedField, passField;
        MethodInfo changeMode;
        Type modeType;
        string reportPath;
        void Awake()
        {
            directory = Path.Combine(Application.persistentDataPath,"ModUI2");
            reportPath = Path.Combine(directory,"session.json");
            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory,"desktop.cfg");
                if (File.Exists(path))
                {
                    foreach (var row in File.ReadAllLines(path))
                    {
                        if (row.StartsWith("pin=") && row.Length>4 && !pins.Contains(row.Substring(4))) pins.Add(row.Substring(4));
                        if (row=="size=large") size=1.18f;
                        if (row=="size=small") size=.86f;
                        if (row=="quick=1") quick=true;
                        ReadLayout(row);
                    }
                }
                else { pins.Add("FlightHUD"); pins.Add("SPGraphics"); pins.Add("WutheringWinds"); }
                var args=Environment.GetCommandLineArgs();
                int i=Array.IndexOf(args,"-spModUI");
                if (i>=0 && i+1<args.Length)
                {
                    initial=args[i+1];
                    using(var p=System.Diagnostics.Process.GetCurrentProcess()) process=p.Id;
                    reporting=true;
                }
            }
            catch (Exception e) { Debug.LogWarning("[ModUI] Preferences: "+e.Message); }
            Debug.Log("[ModUI] Desktop 2.0 ready");
        }
        static void Validate(object[] x)
        {
            if(x==null || x.Length<11 || string.IsNullOrEmpty(x[0] as string) || !(x[1] as MonoBehaviour) ||
               !(x[2] is string) || !(x[4] is GUI.WindowFunction) || !(x[5] is Func<string>))
                throw new ArgumentException("Invalid desktop entry.");
        }
        void Register(object[] x)
        {
            Validate(x);
            string id=(string)x[0];
            var owner=(MonoBehaviour)x[1];
            var old=Find(id);
            if(old!=null && old.owner && !old.companion && old.owner!=owner)
                throw new InvalidOperationException("Duplicate module "+id);
            var m = new Module { id=id, owner=owner, name=(string)x[2], version=(string)x[3],
                draw=(GUI.WindowFunction)x[4], sample=(Func<string>)x[5], quick=(string)x[6],
                toggle=(Action)x[7], select=(Action<bool>)x[8], available=(Func<bool>)x[9],
                terms=(id+" "+x[2]+" "+x[6]+" "+x[10]).ToLowerInvariant(), status="Starting" };
            if(old!=null)
            {
                if(current==old)Select(null);
                modules.Remove(old);
            }
            modules.Add(m);
            modules.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.name,b.name));
            lastSample=-1;
            Debug.Log("[ModUI] Registered "+id+" "+m.version);
        }
        Module Find(string id)
        {
            for(int i=0;i<modules.Count;i++) if(modules[i].id==id)return modules[i];
            return null;
        }
        static void Notify(Module m,bool value)
        {
            if(m==null || !m.owner)return;
            try {m.select?.Invoke(value);}
            catch(ExitGUIException){throw;}
            catch(Exception e){Warn(m,e);}
        }
        static void Warn(Module m,Exception e)
        {
            if(m.warned)return;
            m.warned=true;
            Debug.LogWarning("[ModUI] "+m.id+" callback failed. "+e.Message);
        }
        void Select(Module m)
        {
            if(current!=m)
            {
                Notify(current,false);
                current=m;
                minimized=false;
                if(m!=null)m.drawFailed=false;
                Notify(current,true);
            }
            error="";
            needFocusClear=true;
        }
        void Show(string id,bool on)
        {
            if(!on && id!="" && (current==null || current.id!=id))return;
            if(on)hidden=false;
            opened=on;
            minimized=false;
            query="";
            Select(on ? Find(id) : null);
        }
        // Keep absent modules in saved order. Only the first four live actions are shown.
        const int PinLimit=4;
        int ActivePins(string before=null)
        {
            int n=0;
            foreach(var id in pins)
            {
                if(id==before)break;
                var m=Find(id);
                if(m!=null && m.owner && m.toggle!=null && ++n>=PinLimit)break;
            }
            return n;
        }
        void TogglePin(Module m)
        {
            if (m.toggle==null)return;
            if(!pins.Remove(m.id))
            {
                if(ActivePins()>=PinLimit){error="Four shortcuts pinned. Unpin one to make room.";return;}
                pins.Add(m.id);
                quick=true;
            }
            error="";
            SaveSoon();
        }
        static bool Number(string text,out float value)
        {
            return float.TryParse(text,NumberStyles.Float,Invariant,out value) &&
                !float.IsNaN(value) && !float.IsInfinity(value);
        }
        void ReadLayout(string row)
        {
            int split=row.IndexOf('=');
            if(split<1)return;
            string key=row.Substring(0,split),value=row.Substring(split+1);
            if(value=="0" || value=="1")
            {
                if(key=="compact"){compact=value=="1";return;}
                if(key=="compactDesigner"){compactDesigner=value=="1";return;}
            }
            if(key=="opacity")
            {
                if(Number(value,out float alpha))opacity=Mathf.Clamp(alpha,.45f,.98f);
                return;
            }
            int slot=Array.IndexOf(positionKeys,key);
            if(slot<0)return;
            var pair=value.Split(',');
            if(pair.Length==2 && Number(pair[0],out float x) && Number(pair[1],out float y))
                positions[slot]=new Vector2(Mathf.Clamp01(x),Mathf.Clamp01(y));
        }
        void WriteLayout(List<string> lines)
        {
            lines.Add("opacity="+opacity.ToString("0.00",Invariant));
            lines.Add("compact="+(compact?"1":"0"));
            lines.Add("compactDesigner="+(compactDesigner?"1":"0"));
            for(int i=0;i<positions.Length;i++)
            {
                Vector2 p=positions[i];
                if(p.x>=0)lines.Add(positionKeys[i]+"="+p.x.ToString("0.######",Invariant)+","+p.y.ToString("0.######",Invariant));
            }
        }
        void ResetLayout()
        {
            for(int i=0;i<positions.Length;i++)positions[i]=-Vector2.one;
            compact=minimized=false;
            compactDesigner=true;
            opacity=BaseOpacity;
            ChangeScale(1);
            needFocusClear=true;
        }
        void SaveSoon(){saveAt=Time.realtimeSinceStartup+.35f;}
        void Save()
        {
            saveAt=-1;
            try
            {
                var lines=new List<string>{"size="+(size>1?"large":size<1?"small":"normal"),"quick="+(quick?"1":"0")};
                WriteLayout(lines);
                foreach(var pin in pins)lines.Add("pin="+pin);
                File.WriteAllLines(Path.Combine(directory,"desktop.cfg"),lines.ToArray());
            }
            catch(Exception e){Debug.LogWarning("[ModUI] Cannot save: "+e.Message);}
        }
        void ChangeScale(float value){size=value;SaveSoon();}
        void ToggleQuick(){quick=!quick;SaveSoon();}
        void RunAction(Module m)
        {
            if(m==null || !m.owner || m.toggle==null)return;
            try {m.toggle(); lastSample=-1;error="";}
            catch(Exception e){error="Action unavailable. "+e.Message;Debug.LogException(e);}
        }
        // Older tools own their data and lifecycle. Expose read-only status,
        // or hand off to the designer instead of duplicating their editors.
        void Companion(string id,string type,string field,string terms,string about)
        {
            var t=GameUi.FindType(type);
            if(t==null || Find(id)!=null)return;
            var owner=t.GetField(field,All)?.GetValue(null) as MonoBehaviour;
            if(!owner){extras+=id+"   ";return;}
            var island=t.GetField("island",All);
            var failed=t.GetField("failed",All);
            var handled=t.GetField("handled",All);
            var native=t.GetField("win",All)?.GetValue(owner);
            var open=native?.GetType().GetField("Open",All);
            var m=new Module {companion=true,id=id,name=id,owner=owner,terms=(id+" "+terms).ToLowerInvariant(),
                version=Convert.ToString(t.GetField("Version",All)?.GetValue(null)),status="Loaded"};
            m.sample=()=>{
                if(!owner.isActiveAndEnabled || true.Equals(failed?.GetValue(owner)))return "Inactive";
                if(id=="WorldWonders")return (island?.GetValue(owner) as GameObject)?"Terrain loaded":"Map standby";
                if(id=="SPBridge")return handled!=null?"Commands handled: "+handled.GetValue(owner):"Loaded";
                return GameUi.InDesigner?"Designer":"Designer only";
            };
            m.draw=_=>{
                Ui.Label(about);
                if(id=="SPExporter" && GameUi.InDesigner && open!=null && Ui.Button("Open SPExporter in designer"))
                {
                    open.SetValue(native,true);
                    Show("",false);
                }
            };
            modules.Add(m);
        }
        // A Kit 1 ViewDistance button can coexist with the host of a third mod.
        static bool LegacyDistance()
        {
            foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
                if(!asm.IsDynamic && asm.GetType("ViewDistance",false)!=null && asm.GetType(typeof(ModUi2).FullName,false)==null)
                    return true;
            return false;
        }
        bool legacyDistance;
        volatile bool checkDistance;
        // The event can run on a loader thread. Query assemblies in Update only.
        void AssemblyChanged(object sender, AssemblyLoadEventArgs args){checkDistance=true;}
        void Discover()
        {
            AppDomain.CurrentDomain.AssemblyLoad+=AssemblyChanged;
            checkDistance=true;
            extras="";
            Companion("WorldWonders","WorldWonders.WorldHost","owner","terrain islands scenery",
                "Terrain loads with the map. Choose a starting location in the flight menu.");
            Companion("SPBridge","SPBridge","instance","tools service",
                "Local automation service. Connection settings stay in the bridge configuration.");
            Companion("SPExporter","SPExporter","instance","export designer ac8",
                "Use the designer to edit aircraft data and export models.");
            modules.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.name,b.name));
            var t=GameUi.FindType("SPUpscale");
            if(t==null || upscale || Find("SPUpscale")!=null)return;
            upscale=t.GetField("owner",All)?.GetValue(null) as MonoBehaviour;
            modeField=t.GetField("mode",All);
            changeMode=t.GetMethod("Change",All);
            failedField=t.GetField("failed",All);
            passField=t.GetField("pass",All);
            modeType=modeField?.FieldType;
            if(!upscale || modeType==null || !modeType.IsEnum || changeMode==null)return;
            modules.Add(new Module{companion=true,id="SPUpscale",name="SPUpscale",owner=upscale,
                version=Convert.ToString(t.GetField("Version",All)?.GetValue(null)), terms="spupscale dlss resolution quality performance balanced native",
                draw=DrawUpscale,sample=UpscaleStatus,quick="Cycle DLSS",toggle=()=>SetMode((Array.IndexOf(modes,mode)+1)%4)});
            modules.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.name,b.name));
        }
        string UpscaleStatus()
        {
            mode=modeField.GetValue(upscale).ToString();
            if(true.Equals(failedField?.GetValue(upscale)))return "Unavailable / native";
            if(mode=="Native")return mode;
            return "DLSS "+mode+(passField?.GetValue(upscale)==null?" / idle":" / active");
        }
        void SetMode(int index)
        {
            if(!upscale || !Enum.IsDefined(modeType,modes[index]))return;
            changeMode.Invoke(upscale,new object[]{Enum.Parse(modeType,modes[index]),true});
            lastSample=-1;
        }
        void DrawUpscale(int id)
        {
            Ui.Label("Render resolution");
            int i=Array.IndexOf(modes,mode);
            if(Ui.Choice("",ref i,modes))SetMode(i);
            GUILayout.Space(14);
            Ui.Label("Quality keeps more detail. Performance lowers GPU cost.");
            Ui.Label("Native disables upscaling. Changes are saved immediately.");
        }
        void Update()
        {
            float now=Time.realtimeSinceStartup;
            if(saveAt>=0 && now>=saveAt)Save();
            GameKeyboard.Update();
            if(!started && now>1 && modules.Count>0)
            {
                started=true;
                try {Discover();}catch(Exception e){Debug.LogWarning("[ModUI] Discovery: "+e.Message);}
                if(initial=="Quick")quick=true;
                else if(initial=="Closed")quick=false;
                else if(initial!="" && initial!="Closed")Show(initial,true);
            }
            if(checkDistance)
            {
                checkDistance=false;
                try {legacyDistance=LegacyDistance();}
                catch(Exception e){Debug.LogWarning("[ModUI] Distance discovery: "+e.Message);}
            }
            if(GameUi.HmdActive)
            {
                if(opened)Show("",false);
                return;
            }
            if(!suppress && !GameUi.DialogOpen && Application.isFocused && !GameUi.NguiTyping)
            {
                if(Input.GetKeyDown(KeyCode.F8) && !Keys.ModifierHeld())Show("",!opened || hidden);
                if(Input.GetKeyDown(KeyCode.Insert) && !Keys.ModifierHeld())hidden=!hidden;
            }
            for(int i=modules.Count-1;i>=0;i--)
            {
                var m=modules[i];
                if(!m.owner){if(current==m)Select(null); modules.RemoveAt(i);continue;}
            }
            if(modules.Count==0 && opened)Show("",false);
            frames++;
            if(now-seconds>=1)
            {
                fps=Mathf.RoundToInt(frames/(now-seconds))+" FPS";frames=0;seconds=now;
            }
            if(now>=lastSample+.4f)
            {
                lastSample=now;
                runtime=SystemInfo.graphicsDeviceType+"    /    "+Screen.width+" x "+Screen.height+"    /    "+fps;
                foreach(var m in modules)
                {
                    try { m.status=m.sample(); }
                    catch { m.status="Unavailable"; }
                }
                if(reporting && now-lastSent>=2f){ lastSent=now; Send(); }
            }
        }
        // A false result hides the entire desktop, e.g. for FlightHUD's full-screen map.
        bool Suppressed()
        {
            if(GameUi.HideModUi || GameUi.HmdActive || modules.Count==0)return true;
            foreach(var m in modules)
            {
                if(!m.owner || m.available==null)continue;
                try {if(!m.available())return true;}
                catch(ExitGUIException){throw;}
                catch(Exception e){Warn(m,e);}
            }
            return false;
        }
        bool wasVisible;
        void LateUpdate()
        {
            suppress=Suppressed();
            bool show=!hidden && !suppress;
            if(wasVisible && !show)needFocusClear=true;
            wasVisible=show;
            if(show)
            {
                Place();
                if(moving>=0)GameUi.SignalUiInteraction();
            }
            blocker.Set(0,show,toolbar,scale);
            blocker.Set(1,show && opened,panel,scale);
            blocker.Set(2,show && quick && !opened,strip,scale);
        }
        [Serializable] sealed class Report
        {
            public int schema=2,pid;
            public string runtime,scene,extras;
            public string[] ids,states;
        }
        void Send()
        {
            if(Interlocked.CompareExchange(ref writing,1,0)!=0)return;
            var r=new Report{pid=process,runtime=runtime,scene=GameUi.InDesigner?"Designer":GameUi.InLevel?"Flight":"Menu",
                extras=extras,ids=new string[modules.Count],states=new string[modules.Count]};
            for(int i=0;i<modules.Count;i++){r.ids[i]=modules[i].id;r.states[i]=modules[i].status;}
            string json=JsonUtility.ToJson(r), path=reportPath;
            ThreadPool.QueueUserWorkItem(_=>{
                try {File.WriteAllText(path,json);}
                catch(IOException){} catch(UnauthorizedAccessException){}
                finally{Interlocked.Exchange(ref writing,0);}
            });
        }
        void OnDestroy()
        {
            AppDomain.CurrentDomain.AssemblyLoad-=AssemblyChanged;
            ReleaseDrag();
            if(saveAt>=0)Save();
            Select(null);
            GameKeyboard.Release();
            blocker.Destroy();
            if(bridge!=null && ReferenceEquals(bridge[0],this))
            {
                if(ReferenceEquals(AppDomain.CurrentDomain.GetData(Channel),bridge))AppDomain.CurrentDomain.SetData(Channel,null);
                bridge=null;
            }
            if(skin)Destroy(skin);
            foreach(var texture in textures)if(texture)Destroy(texture);
        }

        static readonly Color Ink=new Color32(13,22,33,255), Mint=new Color32(105,230,196,255),
            Text=new Color32(242,247,251,255), Quiet=new Color32(188,205,220,255),
            Fill=new Color32(132,167,201,40), Over=new Color32(138,185,226,73),
            Line=new Color32(198,222,244,39), Selected=new Color32(101,227,195,42);
        readonly List<Texture2D> textures=new List<Texture2D>();
        GUISkin skin;
        GUIStyle title, normal, muted, caption, active, selected, action, plain, key, brand;

        // Nine-sliced corner masks are created once per host. Buttons and fields
        // stay crisp at the same logical radius as both sizes of the panel.
        Texture2D Tile(Color c)
        {
            const int d=16;
            var t=new Texture2D(d,d,TextureFormat.RGBA32,false)
                {hideFlags=HideFlags.HideAndDontSave,wrapMode=TextureWrapMode.Clamp};
            for(int y=0;y<d;y++)
                for(int x=0;x<d;x++)
                {
                    float dx=Mathf.Max(0,Mathf.Abs(x-7.5f)-2),dy=Mathf.Max(0,Mathf.Abs(y-7.5f)-2);
                    var p=c;p.a*=Mathf.Clamp01(6.5f-Mathf.Sqrt(dx*dx+dy*dy));
                    t.SetPixel(x,y,p);
                }
            t.Apply(false,true);
            textures.Add(t);
            return t;
        }
        static GUIStyle LabelStyle(int font,Color color,bool bold=false)
        {
            var s=new GUIStyle(GUIStyle.none){fontSize=font,fontStyle=bold?FontStyle.Bold:FontStyle.Normal,
                padding=new RectOffset(),alignment=TextAnchor.MiddleLeft,clipping=TextClipping.Clip,wordWrap=false};
            s.normal.textColor=color;
            return s;
        }
        static void Paint(GUIStyleState state,Texture2D bg,Color text)
        {
            state.background=bg;
            state.textColor=text;
        }
        static void Surface(GUIStyle s,Texture2D flat,Texture2D hover,Texture2D mark)
        {
            s.border=new RectOffset(6,6,6,6);
            Paint(s.normal,flat,Text);Paint(s.hover,hover,Color.white);
            Paint(s.focused,hover,Text);Paint(s.active,mark,Ink);
            Paint(s.onNormal,mark,Ink);Paint(s.onHover,mark,Ink);
            Paint(s.onFocused,mark,Ink);Paint(s.onActive,mark,Ink);
        }
        void Styles()
        {
            if(skin)return;
            skin=Instantiate(GUI.skin);
            skin.hideFlags=HideFlags.HideAndDontSave;
            var flat=Tile(Fill);var hover=Tile(Over);var mark=Tile(Mint);
            skin.label.fontSize=14;
            skin.label.normal.textColor=Text;
            skin.label.alignment=TextAnchor.MiddleLeft;
            skin.label.padding=new RectOffset(4,4,5,5);
            skin.label.margin=new RectOffset(2,2,2,2);
            var field=skin.textField;
            field.fontSize=14;field.alignment=TextAnchor.MiddleLeft;
            field.padding=new RectOffset(10,10,7,7);
            field.margin=new RectOffset(2,2,2,2);
            field.border=new RectOffset(6,6,6,6);
            var input=Tile(new Color32(1,9,19,135));
            var editing=Tile(new Color32(37,86,102,220));
            Paint(field.normal,input,Text);Paint(field.hover,hover,Text);
            Paint(field.focused,editing,Text);Paint(field.active,editing,Text);
            skin.settings.cursorColor=Mint;
            skin.settings.selectionColor=new Color32(44,125,147,255);
            var b=skin.button;
            b.fontSize=14;b.padding=new RectOffset(7,7,7,7);
            b.margin=new RectOffset(2,2,2,2);b.clipping=TextClipping.Clip;
            Surface(b,flat,hover,mark);
            var track=skin.horizontalSlider;
            track.fixedHeight=6;track.margin=new RectOffset(6,6,12,12);
            // The 14-unit thumb starts at the padded top of the 6-unit rail.
            track.padding=new RectOffset(0,0,-4,-4);
            Surface(track,hover,hover,hover);
            track.border=new RectOffset(3,3,3,3);
            var handle=skin.horizontalSliderThumb;
            handle.fixedWidth=14;handle.fixedHeight=14;
            Surface(handle,mark,Tile(Text),mark);
            var thumb=Tile(new Color32(161,193,217,180));
            var rail=skin.verticalScrollbar;
            rail.fixedWidth=10;rail.padding=new RectOffset();rail.margin=new RectOffset(6,0,0,0);
            Surface(rail,flat,flat,flat);
            rail.border=new RectOffset(4,4,4,4);
            var grip=skin.verticalScrollbarThumb;
            grip.fixedWidth=10;grip.fixedHeight=0;grip.padding=new RectOffset(0,0,10,10);
            Surface(grip,thumb,mark,mark);
            grip.border=new RectOffset(4,4,6,6);
            skin.verticalScrollbarUpButton=new GUIStyle(GUIStyle.none);
            skin.verticalScrollbarDownButton=new GUIStyle(GUIStyle.none);
            title=LabelStyle(20,Text,true);normal=LabelStyle(14,Text,true);
            brand=LabelStyle(18,Text,true);muted=LabelStyle(13,Quiet);
            caption=LabelStyle(12,Quiet,true);
            key=LabelStyle(12,Quiet,true);key.alignment=TextAnchor.MiddleCenter;
            action=new GUIStyle(b){fontSize=13,fontStyle=FontStyle.Bold,padding=new RectOffset(4,4,0,0)};
            selected=new GUIStyle(action);
            Paint(selected.normal,mark,Ink);Paint(selected.hover,mark,Ink);Paint(selected.focused,mark,Ink);
            active=new GUIStyle(normal);active.normal.textColor=Mint;
            plain=new GUIStyle(GUIStyle.none){border=new RectOffset(6,6,6,6)};
            plain.hover.background=hover;plain.active.background=flat;
        }
        static Rect R(float x,float y,float w,float h){return new Rect(x,y,w,h);}
        static void Box(Rect r,Color color,float radius=0,float border=0)
        {
            if(Event.current.type==EventType.Repaint)
                GUI.DrawTexture(r,Texture2D.whiteTexture,ScaleMode.StretchToFill,true,0,color,border,radius);
        }
        void Sheet(Rect r)
        {
            Color c=Ink;c.a=opacity;
            Box(r,c,12);
            Box(r,Line,12,1);
        }
        static void Label(float x,float y,float w,string text,GUIStyle style)
        {GUI.Label(R(x,y,w,24),text,style);}
        bool Button(float x,float y,float w,string text,bool sel=false)
        {return GUI.Button(R(x,y,w,32),text,sel?selected:action);}
        static void Handle(float x,float y)
        {
            for(int i=0;i<6;i++)Box(R(x+5*(i%2),y+5*(i/2),2.5f,2.5f),Quiet,1);
        }

        // Drawn in the client's assembly, including clients of an older host.
        // Build from the active skin so the client's controls follow that host.
        static GUISkin rowSkin;
        static GUIStyle foldRow,toggleRow;
        internal static bool ControlRow(string label,bool on,bool fold)
        {
            if(!rowSkin || rowSkin!=GUI.skin)
            {
                rowSkin=GUI.skin;
                foldRow=new GUIStyle(rowSkin.button){alignment=TextAnchor.MiddleLeft,fontStyle=FontStyle.Bold,
                    padding=new RectOffset(10,36,7,7),wordWrap=true};
                toggleRow=new GUIStyle(rowSkin.label){alignment=TextAnchor.MiddleLeft,
                    padding=new RectOffset(5,50,6,6),wordWrap=true};
            }
            var style=fold?foldRow:toggleRow;
            var content=new GUIContent(label ?? "");
            var r=GUILayoutUtility.GetRect(content,style,GUILayout.MinHeight(32),GUILayout.ExpandWidth(true));
            if(!fold && GUI.enabled && r.Contains(Event.current.mousePosition))Box(r,Fill,6);
            bool pressed=GUI.Button(r,content,style);
            float y=Mathf.Round(r.center.y);
            if(fold)
            {
                Box(R(r.xMax-24,y-1,12,2),Text);
                if(!on)Box(R(r.xMax-19,y-6,2,12),Text);
            }
            else
            {
                Box(R(r.xMax-39,y-9,34,18),on?Mint:(Color)new Color32(106,128,148,255),9);
                Box(R(r.xMax-(on?20:36),y-6,12,12),on?Ink:Text,6);
            }
            return pressed;
        }

        // Recompute from normalized travel on resize, DPI changes and pin changes.
        // The same rectangles drive the NGUI blockers and the IMGUI hit targets.
        static Vector2 Travel(Rect area,float w,float h)
        {
            return new Vector2(Mathf.Max(1,w-area.width),Mathf.Max(1,h-area.height));
        }
        Rect Placed(int slot,float w,float h,float width,float height,float x,float y)
        {
            var area=R(x,y,width,height);
            Vector2 travel=Travel(area,w,h),p=positions[slot];
            if(p.x>=0)area.position=Vector2.Scale(travel,p);
            area.x=Mathf.Clamp(Mathf.Round(area.x),0,travel.x);
            area.y=Mathf.Clamp(Mathf.Round(area.y),0,travel.y);
            return area;
        }
        void Place()
        {
            int slot=LayoutSlot;
            float width=slot==Bar?174:slot==Designer?432:slot==Focus?676:900;
            float height=slot==Bar?40:slot==Designer?478:slot==Focus?518:580;
            float sw=Mathf.Max(1,Screen.width),sh=Mathf.Max(1,Screen.height),auto=Ui.AutoScale();
            scale=Mathf.Min(auto*size,Mathf.Min(sw/(opened?width+24:456),sh/(opened?height+24:584)));
            float w=sw/scale,h=sh/scale;
            toolbar=panel=strip=new Rect();
            if(!opened)
            {
                float x=legacyDistance?Mathf.Min(w-254,Mathf.Ceil(178*auto/scale)):14;
                toolbar=Placed(Bar,w,h,width,height,x,h*.09f);
                if(quick)
                {
                    float qh=44+54*ActivePins();
                    float qy=toolbar.yMax+6+qh<=h?toolbar.yMax+6:toolbar.y-6-qh;
                    strip=R(Mathf.Min(toolbar.x,w-236),qy,236,qh);
                }
                return;
            }
            if(minimized){width=332;height=44;}
            float right=slot==Designer?96:16;
            panel=Placed(slot,w,h,width,height,slot==Library?(w-width)*.5f:w-width-right,(h-height)*.5f);
        }
        void ReleaseDrag()
        {
            if(moving<0)return;
            if(GUIUtility.hotControl==capture)GUIUtility.hotControl=0;
            if(dragged)SaveSoon();
            moving=-1;capture=0;dragged=false;cancelDrag=false;
        }
        void OnApplicationFocus(bool focused)
        {
            if(!focused && moving>=0)cancelDrag=true;
        }
        void Drag()
        {
            // Take one stable ID before module GUI controls. The launcher is
            // clickable across both labels and draggable across its entire width.
            int id=GUIUtility.GetControlID(0x53474d32,FocusType.Passive);
            var e=Event.current;
            if(moving>=0 && (capture!=id || GUIUtility.hotControl!=id ||
                LayoutSlot!=moving || !Mathf.Approximately(scale,pressScale) || cancelDrag))
                ReleaseDrag();
            Rect bounds=opened?panel:toolbar;
            if(opened)
            {
                bounds.height=minimized?44:64;
                bounds.width-=minimized?124:217;
            }
            switch(e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if(e.button!=0 || GUIUtility.hotControl!=0 || !bounds.Contains(e.mousePosition))return;
                    GUI.FocusControl(null);
                    GUIUtility.hotControl=capture=id;
                    moving=LayoutSlot;dragged=false;
                    press=e.mousePosition;origin=bounds.position;pressScale=scale;
                    pressAction=opened?0:press.x-toolbar.x<112?1:2;
                    e.Use();
                    break;
                case EventType.MouseDrag:
                case EventType.MouseUp:
                    if(moving<0 || e.button!=0)return;
                    bool up=e.type==EventType.MouseUp;
                    Vector2 delta=e.mousePosition-press;
                    if(delta.sqrMagnitude*pressScale*pressScale>36)dragged=true;
                    if(dragged)
                    {
                        var travel=Travel(opened?panel:toolbar,Screen.width/scale,Screen.height/scale);
                        var p=origin+delta;
                        positions[moving]=new Vector2(Mathf.Clamp01(p.x/travel.x),Mathf.Clamp01(p.y/travel.y));
                        Place();
                    }
                    if(up)
                    {
                        int click=dragged || !bounds.Contains(e.mousePosition)?0:pressAction;
                        ReleaseDrag();
                        if(click==1)Show("",true);
                        if(click==2)ToggleQuick();
                    }
                    e.Use();
                    break;
                case EventType.Ignore:
                    ReleaseDrag();
                    break;
            }
        }
        void OnGUI()
        {
            if(needFocusClear){GUI.FocusControl(null);needFocusClear=false;}
            if(suppress || GameUi.HideModUi || GameUi.HmdActive || hidden || modules.Count==0)
            {
                ReleaseDrag();
                return;
            }
            Place();
            var previous=GUI.skin;
            int depth=GUI.depth;
            var old=Ui.PushScale(scale);
            try
            {
                Styles();
                GUI.depth=-150;
                GUI.skin=skin;
                var e=Event.current;
                if(opened && e.type==EventType.KeyDown && e.keyCode==KeyCode.Escape)
                {
                    if(!minimized && !Focused && query!=""){query="";listScroll=Vector2.zero;GUI.FocusControl(null);}
                    else Show("",false);
                    ReleaseDrag();
                    e.Use();
                    return;
                }
                bool wasOpen=opened;
                Drag();
                if(wasOpen!=opened)return;
                if(opened)
                {
                    Sheet(panel);
                    GUI.BeginGroup(panel);
                    try{DrawPanel();}
                    finally{GUI.EndGroup();}
                    Consume(panel);
                }
                else
                {
                    DrawToolbar();
                    Consume(toolbar);
                    if(quick && strip.height>0)DrawQuick();
                }
            }
            finally{GUI.skin=previous;GUI.matrix=old;GUI.depth=depth;}
        }
        static void Consume(Rect r)
        {
            var e=Event.current;
            if((e.isMouse || e.type==EventType.ScrollWheel) && r.Contains(e.mousePosition))e.Use();
        }
        void DrawToolbar()
        {
            Sheet(toolbar);
            float x=toolbar.x,y=toolbar.y;
            Handle(x+10,y+14);
            var mods=R(x+22,y+4,86,32);
            var pin=R(x+116,y+4,54,32);
            Vector2 mouse=Event.current.mousePosition;
            if(mods.Contains(mouse))Box(mods,Over,7);
            if(pin.Contains(mouse) || quick)Box(pin,quick?Selected:Over,7);
            Label(x+28,y+8,49,"Mods",normal);
            Box(R(x+73,y+10,28,20),Fill,5);
            GUI.Label(R(x+73,y+10,28,20),"F8",key);
            Box(R(x+111,y+9,1,22),Line);
            Label(x+122,y+8,48,"Quick",quick?active:normal);
        }
        void DrawQuick()
        {
            int n=ActivePins(),shown=0;
            Sheet(strip);
            GUI.BeginGroup(strip);
            try
            {
                Label(14,9,210,n==0?"Pin shortcuts in Mods":"SHORTCUTS",caption);
                float y=36;
                foreach(var id in pins)
                {
                    var m=Find(id);
                    if(m==null || !m.owner || m.toggle==null)continue;
                    var row=R(8,y,220,51);
                    Box(row,Fill,7);
                    if(GUI.Button(row,"",plain))RunAction(m);
                    Label(18,y+3,200,m.quick,normal);
                    Label(18,y+23,200,m.status,muted);
                    y+=54;
                    if(++shown>=n)break;
                }
            }
            finally{GUI.EndGroup();}
            Consume(strip);
        }
        void ToggleFocus()
        {
            if(InDesignerPanel)compactDesigner=!compactDesigner;
            else compact=!compact;
            needFocusClear=true;
            SaveSoon();
        }
        void DrawPanel()
        {
            float width=panel.width;
            if(minimized)
            {
                Handle(14,16);
                Label(34,10,169,current!=null?current.name:"ModUI",normal);
                if(Button(208,6,66,"Restore")){minimized=false;needFocusClear=true;}
                if(Button(280,6,46,"Close"))Show("",false);
                return;
            }
            bool focus=Focused;
            float left=focus?0:218;
            var m=current;
            if(!focus)
            {
                Sidebar();
                if(current!=m)return;
            }
            else Handle(13,26);
            float x=focus?31:left+18;
            float textWidth=width-x-220;
            Label(x,9,textWidth,m!=null?m.name:"Overview",title);
            string summary=m==null?runtime:focus?m.status:"v"+m.version+"    /    "+m.status;
            Label(x,33,textWidth,summary,muted);
            if(m!=null && Button(width-210,16,72,focus?"All mods":"Focus"))
            {ToggleFocus();return;}
            if(Button(width-132,16,54,"Min")){minimized=true;needFocusClear=true;return;}
            if(Button(width-72,16,60,"Close")){Show("",false);return;}
            Box(R(left+16,64,width-left-32,1),Line);
            if(m==null)Overview();
            else if(m.owner)ModulePanel(m,left);
            if(opened)Footer();
        }
        void Sidebar()
        {
            Box(R(217,14,1,panel.height-80),Line);
            Handle(16,26);
            Label(36,20,130,"ModUI",brand);
            Box(R(165,20,36,24),Fill,5);
            GUI.Label(R(165,20,36,24),"F8",key);
            GUI.SetNextControlName("modSearch");
            string filter=GUI.TextField(R(16,66,query==""?185:149,32),query,40);
            bool focused=GUI.GetNameOfFocusedControl()=="modSearch";
            if(focused)GameKeyboard.MarkTyping();
            if(query=="" && !focused)Label(26,70,170,"Find a mod or feature",muted);
            if(query!="" && Button(169,66,32,"X")){filter="";GUI.FocusControl(null);}
            if(query!=filter){query=filter;listScroll=Vector2.zero;}
            if(Button(16,108,185,"Overview",current==null)){Select(null);query="";listScroll=Vector2.zero;}
            int count=0;
            string term=query.Trim().ToLowerInvariant();
            foreach(var m in modules)if(m.terms.Contains(term))count++;
            float rowHeight=count>9?35:count>7?39:50;
            listScroll=GUI.BeginScrollView(R(10,151,204,355),listScroll,R(0,0,187,Mathf.Max(351,count*rowHeight)));
            float y=0;
            foreach(var m in modules)
            {
                if(!m.terms.Contains(term))continue;
                var row=R(4,y,182,rowHeight-2);
                if(current==m)
                {
                    Box(row,Selected,7);
                    Box(R(4,y+7,3,row.height-14),Mint,1);
                }
                if(GUI.Button(row,"",plain))Select(m);
                if(rowHeight<40)Label(14,y+(row.height-24)*.5f,166,m.name,current==m?active:normal);
                else
                {
                    Label(14,y+3,166,m.name,current==m?active:normal);
                    Label(14,y+22,166,m.status,muted);
                }
                y+=rowHeight;
            }
            if(count==0)Label(8,4,178,"No matching mods",muted);
            GUI.EndScrollView();
        }
        void Footer()
        {
            float width=panel.width,y=panel.height-44;
            Box(R(16,y-13,width-32,1),Line);
            if(Button(14,y,33,"S",size<1))ChangeScale(.86f);
            if(Button(51,y,52,"Auto",size==1))ChangeScale(1);
            if(Button(107,y,33,"L",size>1))ChangeScale(1.18f);
            Label(155,y+4,55,"Opacity",muted);
            float next=GUI.HorizontalSlider(R(211,y+13,77,6),opacity,.45f,.98f);
            if(!Mathf.Approximately(next,opacity)){opacity=next;SaveSoon();}
            Label(297,y+4,38,Mathf.RoundToInt(opacity*100)+"%",normal);
            if(Button(width-93,y,79,"Reset UI")){ResetLayout();return;}
            if(width>500)
            {
                if(Button(width-170,y,71,"Quick",quick))ToggleQuick();
                string hint=error!=""?error:width>700?"Drag the title to move    /    Insert to hide    /    Esc to close":"Drag title to move";
                Label(353,y+4,width-530,hint,muted);
            }
        }
        Vector2 overviewScroll;
        void Overview()
        {
            string scene=GameUi.InDesigner?"DESIGNER":GameUi.InLevel?"FLIGHT":"MAIN MENU";
            Label(236,75,490,scene+"    /    "+modules.Count+" MODS",caption);
            float stride=modules.Count>8?73:91;
            overviewScroll=GUI.BeginScrollView(R(236,110,648,371),overviewScroll,R(0,0,628,Mathf.Max(365,((modules.Count+1)/2)*stride)));
            for(int i=0;i<modules.Count;i++)
            {
                var m=modules[i];
                float x=(i%2)*317,y=(i/2)*stride;
                var card=R(x,y,309,stride-8);
                Box(card,Fill,8);
                if(GUI.Button(card,"",plain))Select(m);
                float top=y+(card.height-48)*.5f;
                Label(x+14,top,211,m.name,normal);
                Label(x+14,top+23,281,m.status,muted);
                bool pin=pins.Contains(m.id) && m.toggle!=null;
                if(pin)Box(R(x+227,top,72,24),Selected,5);
                GUI.Label(R(x+227,top,72,24),pin?(ActivePins(m.id)<PinLimit?"PINNED":"WAITING"):"OPEN",key);
            }
            GUI.EndScrollView();
            Label(236,485,644,extras!=""?"Loaded   /   "+extras:"Open a mod to change its settings or pin a shortcut to Quick.",muted);
        }
        void ModulePanel(Module m,float left)
        {
            float x=left+(Focused?16:18),y=76;
            if(!InDesignerPanel || !Focused)
            {
                if(m.toggle!=null)
                {
                    if(Button(x,y,224,m.quick))RunAction(m);
                    bool pinned=pins.Contains(m.id);
                    if(Button(x+232,y,102,pinned?"Unpin":"Pin to Quick",pinned))TogglePin(m);
                }
                if(Focused && Button(panel.width-142,y,124,"Overview")){Select(null);return;}
                y+=39;
            }
            float bodyWidth=panel.width-2*x+left;
            GUILayout.BeginArea(R(x,y,bodyWidth,panel.height-y-66));
            try
            {
                m.scroll=GUILayout.BeginScrollView(m.scroll,false,false);
                bool enabled=GUI.enabled;
                Color color=GUI.color,fg=GUI.contentColor,bg=GUI.backgroundColor;
                try
                {
                    if(m.drawFailed)GUILayout.Label("Controls unavailable. Reopen the module to retry.");
                    else m.draw(0);
                }
                catch(ExitGUIException){throw;}
                catch(Exception e)
                {
                    m.drawFailed=true;
                    Warn(m,e);
                    needFocusClear=true;
                }
                finally
                {
                    GUI.enabled=enabled;
                    GUI.color=color;GUI.contentColor=fg;GUI.backgroundColor=bg;
                    GUILayout.EndScrollView();
                }
            }
            finally{GUILayout.EndArea();}
        }
    }
}
