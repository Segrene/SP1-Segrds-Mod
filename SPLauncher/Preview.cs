using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Xml.Linq;

namespace SPLauncher
{
    internal static class Preview
    {
        public static BitmapSource Photo(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 768;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }
        public static void Pin(string file, BitmapSource bmp)
        {
            var encoder = new JpegBitmapEncoder { QualityLevel=92 };
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var output = new MemoryStream())
            {
                encoder.Save(output);
                Disk.Write(file,output.ToArray(),true);
            }
        }
        public static async Task<byte[]> Capture()
        {
            if (!Simulator.Running() || Simulator.Config("SPBridge","tcp","on")=="off")
                throw new IOException("Open a design in SimplePlanes with SPBridge TCP enabled.");
            var root = Path.Combine(Simulator.User,"SPBridge");
            int port = int.Parse(Simulator.Config("SPBridge","port","47615"),CultureInfo.InvariantCulture);
            var key = File.ReadAllText(Path.Combine(root,"token.txt")).Trim();
            string id = Guid.NewGuid().ToString("N");
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback,port,limit.Token);
                var msg = new {id, token=key, cmd="screenshot", args=new { view="iso", hide_ui=true, refmodel="hide", max_width=1024, format="jpg" }};
                var wire = client.GetStream();
                await wire.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg)+"\n"),limit.Token);
                using (var reader = new StreamReader(wire))
                using (var doc = JsonDocument.Parse(await reader.ReadLineAsync(limit.Token)))
                {
                    var reply = doc.RootElement;
                    if (!reply.GetProperty("ok").GetBoolean() || reply.GetProperty("id").GetString()!=id)
                        throw new IOException("SPBridge could not capture the current design.");
                    string path = Path.GetFullPath(reply.GetProperty("result").GetProperty("path").GetString());
                    if (!string.Equals(Path.GetDirectoryName(path),Path.Combine(root,"outbox","shots"),StringComparison.OrdinalIgnoreCase) ||
                        !Path.GetFileName(path).Contains(id) || !path.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Unexpected SPBridge image path.");
                    return Disk.Read(path,12*1024*1024);
                }
            }
        }

        static double N(string s, double fallback = 0)
        {
            double n;
            return double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out n) && Math.Abs(n)<100000 ? n : fallback;
        }
        static Vector3D V(XElement x, string attr, double fallback=0)
        {
            string[] a = ((string)x.Attribute(attr) ?? "").Split(',');
            return new Vector3D(N(a[0],fallback),N(a.ElementAtOrDefault(1),fallback),N(a.ElementAtOrDefault(2),fallback));
        }
        static Point Project(Vector3D v)
        {
            return new Point(v.Z*.81 + v.X*.586, v.X*.66 - v.Z*.478 - v.Y*.58);
        }
        static SolidColorBrush Ink(string color) { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); }
        // A small axonometric drawing. Position-only markers fill in unfamiliar mod parts.
        public static ImageSource Plan(byte[] data)
        {
            var xml = Craft.Parse(data);
            var marks = new Dictionary<string,Point>();
            var faces = new List<(Point[] vertices, int tone, double depth)>();
            var box = Rect.Empty;
            foreach (var part in xml.Descendants("Part").Take(12000))
            {
                Vector3D pos = V(part,"position"), rot=V(part,"rotation"), scale=V(part,"scale",1);
                var q = new Quaternion(new Vector3D(0,1,0),rot.Y) * new Quaternion(new Vector3D(1,0,0),rot.X)
                    * new Quaternion(new Vector3D(0,0,1),rot.Z);
                var m = Matrix3D.Identity;
                m.Scale(scale);
                m.Rotate(q);
                Point P(Vector3D local) { return Project(pos+m.Transform(local)); }
                var p = Project(pos);
                box.Union(p);
                marks[(string)part.Attribute("id") ?? ""] = p;
                var wing=part.Element("Wing.State");
                var body=part.Element("Fuselage.State");
                var z=new Vector3D(0,0,1);
                var x=new Vector3D(1,0,0);
                double depth=pos.Y + pos.X*.4 - pos.Z*.25;
                if (wing != null)
                {
                    var tip=V(wing,"tipPosition");
                    double Span(string attr) { return N((string)wing.Attribute(attr),.3); }
                    faces.Add((new[]{ P(z*Span("rootLeadingOffset")), P(tip+z*Span("tipLeadingOffset")),
                        P(tip-z*Span("tipTrailingOffset")),P(-z*Span("rootTrailingOffset")) },1,depth));
                }
                else if (body != null)
                {
                    // The XML stores the delta in half metres. Its forward end
                    // has negative lateral/vertical offsets and positive Z.
                    var off=V(body,"offset")*.25;
                    off.X=-off.X;off.Y=-off.Y;
                    var front=V(body,"frontScale")*.5;
                    var rear=V(body,"rearScale")*.5;
                    var up=new Vector3D(0,1,0);
                    faces.Add((new[]{ P(off+x*front.X*.5),P(-off+x*rear.X*.5),
                        P(-off-x*rear.X*.5),P(off-x*front.X*.5) },0,depth));
                    faces.Add((new[]{ P(off+up*front.Y*.5),P(-off+up*rear.Y*.5),
                        P(-off-up*rear.Y*.5),P(off-up*front.Y*.5) },2,depth+.01));
                }
            }
            foreach (var face in faces) foreach (var p in face.vertices) box.Union(p);
            if (box.IsEmpty) box=new Rect(0,0,1,1);
            double scale2=Math.Min(276/Math.Max(box.Width,.1),134/Math.Max(box.Height,.1));
            Point Fit(Point p) { return new Point(160+(p.X-box.X-box.Width/2)*scale2,85+(p.Y-box.Y-box.Height/2)*scale2); }
            var model = new DrawingGroup();
            var thin=new Pen(Ink("#658FADB9"),.8);
            var edge=new Pen(Ink("#C78DB6C6"),.8);
            var fills=new[]{Ink("#486777"),Ink("#548E9D"),Ink("#65839A")};
            var dot=Ink("#B5E0E4");
            using (var dc=model.Open())
            {
                dc.DrawRectangle(Ink("#152634"),null,new Rect(0,0,320,170));
                var grid = new Pen(Ink("#202F4859"),1);
                for(int i=0;i<320;i+=20) dc.DrawLine(grid,new Point(i,0),new Point(i,170));
                for(int i=5;i<170;i+=20) dc.DrawLine(grid,new Point(0,i),new Point(320,i));
                foreach (var link in xml.Descendants("Connection").Take(20000))
                {
                    Point a,b;
                    if (marks.TryGetValue((string)link.Attribute("partA") ?? "",out a) &&
                        marks.TryGetValue((string)link.Attribute("partB") ?? "",out b)) dc.DrawLine(thin,Fit(a),Fit(b));
                }
                foreach (var face in faces.OrderBy(f=>f.depth))
                {
                    var geom = new StreamGeometry();
                    using (var c=geom.Open())
                    {
                        c.BeginFigure(Fit(face.vertices[0]),true,true);
                        for (int i=1;i<4;i++) c.LineTo(Fit(face.vertices[i]),true,false);
                    }
                    dc.DrawGeometry(fills[face.tone],edge,geom);
                }
                double r=marks.Count>400 ? .65 : 1.25;
                foreach (var p in marks.Values) dc.DrawEllipse(dot,null,Fit(p),r,r);
            }
            var img = new DrawingImage(model);
            img.Freeze();
            return img;
        }
    }
}
