// RefModelGeometry.cs - RefModel 의 모델 읽기(OBJ, glTF/GLB)와 선 생성(특징선, 단면선).
// Unity 엔진 호출 없이 순수 C# (Vector3 구조체만 사용) 이라 백그라운드 스레드에서 돌린다.
// 좌표: 결과는 SP/Unity 좌표 (x 오른쪽, y 위, z 앞). 오른손 좌표계 파일(일반 OBJ, glTF)은 x 를 뒤집는다.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public class RefLineParams
{
    public float EdgeAngle = 30f;   // 특징선 각도(도). 0 이하 = 모든 모서리
    public float Frames = 0f;       // Z 단면 간격(m). 0 = 끔
    public float FrameWidth = 0f;   // Z 단면은 |x| < FrameWidth 인 선분만. 0 = 제한 없음
    public float Ribs = 0f;         // X 단면 간격(m). 0 = 끔
    public float RibStart = 1f;     // 첫 X 단면 위치 |x|
    public bool Profile = false;    // 중심선(x≈0) 단면
    // 모델 회전(도, 항공 관례): Pitch + = 기수 위, Yaw + = 기수 오른쪽, Roll + = 오른쪽 날개 아래.
    // Transform 이 아니라 정점에 구워서, 단면(프레임·리브)이 회전 후에도 SP 축에 수직이 되게 한다.
    public float Pitch = 0f, Yaw = 0f, Roll = 0f;
    public bool HasRotation { get { return Pitch != 0f || Yaw != 0f || Roll != 0f; } }
}

public class RefLineSet
{
    public readonly List<Vector3> Vertices = new List<Vector3>();
    public readonly List<int> Indices = new List<int>();
    public int ExplicitLines, EdgeLines, FrameLines, RibLines, ProfileLines;
    public Vector3 Min, Max;   // 회전 후 범위
    public double BuildMs;
    public int LineCount { get { return Indices.Count / 2; } }
}

public class RefGeometry
{
    // 읽은 그대로의 데이터 (SP 좌표)
    public readonly List<Vector3> Positions = new List<Vector3>();
    public readonly List<int> FaceIndices = new List<int>();
    public readonly List<int> FaceStart = new List<int>();
    public readonly List<int> FaceSize = new List<int>();
    public readonly List<int> Lines = new List<int>();
    public readonly Dictionary<string, Vector3> NodePositions = new Dictionary<string, Vector3>();
    public string Format = "";
    public double LoadMs;

    // Prepare() 결과 (파일당 한 번)
    public bool Prepared;
    public double PrepareMs;
    public Vector3[] W;          // 위치로 용접한 정점
    public int[] WLines;         // 명시적 선 (용접 인덱스)
    public int[] Tris;           // 부채꼴 삼각분할 (용접 인덱스), 단면용
    public int[] EdgeA, EdgeB;   // 고유 모서리
    public float[] EdgeDot;      // 인접한 두 면 법선의 내적 (면이 2개일 때)
    public byte[] EdgeFaces;     // 인접 면 수 (255 까지)
    public Vector3 Min, Max;
    public int FaceCount { get { return FaceStart.Count; } }

    public void AddFace(List<int> idx)
    {
        FaceStart.Add(FaceIndices.Count);
        FaceSize.Add(idx.Count);
        FaceIndices.AddRange(idx);
    }

    public void AddTri(int a, int b, int c)
    {
        FaceStart.Add(FaceIndices.Count);
        FaceSize.Add(3);
        FaceIndices.Add(a); FaceIndices.Add(b); FaceIndices.Add(c);
    }

    // 64비트 섞기 (splitmix64 마무리 단계). long 의 기본 해시(lo ^ hi)는 모서리 키에서 충돌이 심해 매우 느리다.
    static int Mix(long v)
    {
        unchecked
        {
            ulong x = (ulong)v;
            x ^= x >> 30; x *= 0xbf58476d1ce4e5b9UL;
            x ^= x >> 27; x *= 0x94d049bb133111ebUL;
            x ^= x >> 31;
            return (int)x ^ (int)(x >> 32);
        }
    }

    sealed class LongComparer : IEqualityComparer<long>
    {
        public bool Equals(long a, long b) { return a == b; }
        public int GetHashCode(long v) { return Mix(v); }
    }

    struct WeldKey : IEquatable<WeldKey>
    {
        public long X, Y, Z;
        public bool Equals(WeldKey o) { return X == o.X && Y == o.Y && Z == o.Z; }
        public override bool Equals(object o) { return o is WeldKey && Equals((WeldKey)o); }
        public override int GetHashCode() { unchecked { return Mix(X * 0x1E3779B97F4A7C15L ^ Y * 0x632BE59BD9B4E019L ^ Z * 0x3C6EF372FE94F82AL); } }
    }

    // 정점 용접 (UV·법선 이음매로 갈라진 정점을 합침) + 모서리 인접 정보 계산.
    public void Prepare()
    {
        var sw = Stopwatch.StartNew();
        int n = Positions.Count;
        Min = Max = n > 0 ? Positions[0] : Vector3.zero;
        for (int i = 1; i < n; i++) { Min = Vector3.Min(Min, Positions[i]); Max = Vector3.Max(Max, Positions[i]); }
        Vector3 ext = Max - Min;
        double q = Math.Max(ext.x, Math.Max(ext.y, ext.z)) * 1e-5;
        if (q <= 0) q = 1e-6;

        var map = new Dictionary<WeldKey, int>(n);
        var remap = new int[n];
        var w = new List<Vector3>(n);
        for (int i = 0; i < n; i++)
        {
            Vector3 p = Positions[i];
            var key = new WeldKey { X = (long)Math.Round(p.x / q), Y = (long)Math.Round(p.y / q), Z = (long)Math.Round(p.z / q) };
            int id;
            if (!map.TryGetValue(key, out id)) { id = w.Count; map[key] = id; w.Add(p); }
            remap[i] = id;
        }
        W = w.ToArray();

        var wl = new List<int>(Lines.Count);
        for (int i = 0; i + 1 < Lines.Count; i += 2)
        {
            int a = remap[Lines[i]], b = remap[Lines[i + 1]];
            if (a != b) { wl.Add(a); wl.Add(b); }
        }

        var edgeIndex = new Dictionary<long, int>(FaceIndices.Count, new LongComparer());
        var ea = new List<int>(); var eb = new List<int>(); var ef = new List<byte>();
        var en = new List<Vector3>(); var ed = new List<float>();
        var tris = new List<int>(FaceIndices.Count);
        var poly = new List<int>(8);
        for (int f = 0; f < FaceStart.Count; f++)
        {
            poly.Clear();
            int s = FaceStart[f], c = FaceSize[f];
            for (int k = 0; k < c; k++)
            {
                int v = remap[FaceIndices[s + k]];
                if (poly.Count == 0 || poly[poly.Count - 1] != v) poly.Add(v);
            }
            while (poly.Count > 1 && poly[0] == poly[poly.Count - 1]) poly.RemoveAt(poly.Count - 1);
            if (poly.Count < 3) continue; // 용접 후 퇴화한 면은 버린다 (선으로 남기면 이웃 모서리와 겹치는 잡선이 된다)

            // Newell 법선
            double nx = 0, ny = 0, nz = 0;
            for (int k = 0; k < poly.Count; k++)
            {
                Vector3 a = W[poly[k]], b = W[poly[(k + 1) % poly.Count]];
                nx += (a.y - b.y) * (a.z + b.z);
                ny += (a.z - b.z) * (a.x + b.x);
                nz += (a.x - b.x) * (a.y + b.y);
            }
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            bool hasN = len > 1e-20;
            Vector3 nrm = hasN ? new Vector3((float)(nx / len), (float)(ny / len), (float)(nz / len)) : Vector3.zero;

            for (int k = 1; k + 1 < poly.Count; k++) { tris.Add(poly[0]); tris.Add(poly[k]); tris.Add(poly[k + 1]); }

            for (int k = 0; k < poly.Count; k++)
            {
                int a = poly[k], b = poly[(k + 1) % poly.Count];
                if (a == b) continue;
                int lo = a < b ? a : b, hi = a < b ? b : a;
                long key = ((long)lo << 32) | (uint)hi;
                int ei;
                if (!edgeIndex.TryGetValue(key, out ei))
                {
                    ei = ea.Count; edgeIndex[key] = ei;
                    ea.Add(lo); eb.Add(hi); ef.Add(0); en.Add(Vector3.zero); ed.Add(1f);
                }
                int cnt = ef[ei];
                if (cnt == 0) en[ei] = nrm;
                else if (cnt == 1)
                {
                    Vector3 m = en[ei];
                    // 법선을 모르는 면(퇴화)이 끼면 매끈한 것으로 본다
                    ed[ei] = (hasN && m != Vector3.zero) ? Vector3.Dot(m, nrm) : 1f;
                }
                if (cnt < 255) ef[ei] = (byte)(cnt + 1);
            }
        }

        WLines = wl.ToArray();
        Tris = tris.ToArray();
        EdgeA = ea.ToArray(); EdgeB = eb.ToArray(); EdgeFaces = ef.ToArray(); EdgeDot = ed.ToArray();
        Prepared = true;
        PrepareMs = sw.Elapsed.TotalMilliseconds;
    }
}

public static class RefLines
{
    const int MaxPlanes = 4000;

    // R = Ry(yaw) * Rx(-pitch) * Rz(-roll), 행 우선 3x3. Unity 좌표(x 오른쪽, y 위, z 앞)에서
    // Rx(+a) 는 기수를 내리고 Rz(+a) 는 오른쪽 날개를 올리므로 pitch, roll 은 부호를 뒤집어 항공 관례에 맞춘다.
    public static double[] RotationMatrix(float pitch, float yaw, float roll)
    {
        double a = -pitch * Math.PI / 180.0, b = yaw * Math.PI / 180.0, c = -roll * Math.PI / 180.0;
        double ca = Math.Cos(a), sa = Math.Sin(a), cb = Math.Cos(b), sb = Math.Sin(b), cc = Math.Cos(c), sc = Math.Sin(c);
        double[] rx = { 1, 0, 0, 0, ca, -sa, 0, sa, ca };
        double[] ry = { cb, 0, sb, 0, 1, 0, -sb, 0, cb };
        double[] rz = { cc, -sc, 0, sc, cc, 0, 0, 0, 1 };
        return Mul3(ry, Mul3(rx, rz));
    }

    static double[] Mul3(double[] a, double[] b)
    {
        var r = new double[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                r[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
        return r;
    }

    public static Vector3[] Rotate(Vector3[] src, RefLineParams p)
    {
        if (!p.HasRotation) return src;
        double[] m = RotationMatrix(p.Pitch, p.Yaw, p.Roll);
        var dst = new Vector3[src.Length];
        for (int i = 0; i < src.Length; i++)
        {
            Vector3 v = src[i];
            dst[i] = new Vector3(
                (float)(m[0] * v.x + m[1] * v.y + m[2] * v.z),
                (float)(m[3] * v.x + m[4] * v.y + m[5] * v.z),
                (float)(m[6] * v.x + m[7] * v.y + m[8] * v.z));
        }
        return dst;
    }

    public static RefLineSet Build(RefGeometry g, RefLineParams p)
    {
        if (!g.Prepared) g.Prepare();
        var sw = Stopwatch.StartNew();
        var r = new RefLineSet();
        Vector3[] W = Rotate(g.W, p);
        Vector3 min = g.Min, max = g.Max;
        if (p.HasRotation && W.Length > 0)
        {
            min = max = W[0];
            for (int i = 1; i < W.Length; i++) { min = Vector3.Min(min, W[i]); max = Vector3.Max(max, W[i]); }
        }
        r.Min = min; r.Max = max;
        r.Vertices.AddRange(W);

        r.Indices.AddRange(g.WLines);
        r.ExplicitLines = g.WLines.Length / 2;

        float cosT = p.EdgeAngle <= 0f ? 2f : (float)Math.Cos(p.EdgeAngle * Math.PI / 180.0);
        for (int e = 0; e < g.EdgeA.Length; e++)
        {
            bool keep = p.EdgeAngle <= 0f || g.EdgeFaces[e] != 2 || g.EdgeDot[e] < cosT;
            if (!keep) continue;
            r.Indices.Add(g.EdgeA[e]); r.Indices.Add(g.EdgeB[e]);
            r.EdgeLines++;
        }

        Vector3 ext = max - min;
        if (p.Frames > 0f && ext.z / p.Frames < MaxPlanes)
            r.FrameLines = CutPlanes(g.Tris, W, r, 2, p.Frames, 0f, false, p.FrameWidth);
        if (p.Ribs > 0f && Math.Max(Math.Abs(min.x), Math.Abs(max.x)) / p.Ribs < MaxPlanes)
            r.RibLines = CutPlanes(g.Tris, W, r, 0, p.Ribs, Math.Max(0f, p.RibStart), true, 0f);
        if (p.Profile)
        {
            float eps = Math.Max(ext.x * 1.2e-4f, 1e-5f);
            r.ProfileLines = CutSingle(g.Tris, W, r, 0, eps);
        }
        r.BuildMs = sw.Elapsed.TotalMilliseconds;
        return r;
    }

    // axis 방향으로 spacing 간격의 평면들. symmetric 이면 ±(start + n*spacing), 아니면 k*spacing.
    static int CutPlanes(int[] t, Vector3[] W, RefLineSet r, int axis, float spacing, float start, bool symmetric, float xLimit)
    {
        int count = 0;
        Vector3 a, b;
        for (int i = 0; i + 2 < t.Length; i += 3)
        {
            Vector3 p0 = W[t[i]], p1 = W[t[i + 1]], p2 = W[t[i + 2]];
            float lo = Math.Min(p0[axis], Math.Min(p1[axis], p2[axis]));
            float hi = Math.Max(p0[axis], Math.Max(p1[axis], p2[axis]));
            if (!symmetric)
            {
                int k0 = (int)Math.Ceiling(lo / spacing), k1 = (int)Math.Floor(hi / spacing);
                for (int k = k0; k <= k1; k++)
                {
                    if (!Seg(p0, p1, p2, axis, k * spacing, out a, out b)) continue;
                    if (xLimit > 0f && (Math.Abs(a.x) >= xLimit || Math.Abs(b.x) >= xLimit)) continue;
                    Add(r, a, b); count++;
                }
            }
            else
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    // 이 쪽(side)에서 평면 위치 c = side * (start + n*spacing), n >= 0
                    float sLo = side > 0 ? lo : -hi, sHi = side > 0 ? hi : -lo;
                    int n0 = Math.Max(0, (int)Math.Ceiling((sLo - start) / spacing));
                    int n1 = (int)Math.Floor((sHi - start) / spacing);
                    for (int n = n0; n <= n1; n++)
                    {
                        float c = side * (start + n * spacing);
                        if (start == 0f && n == 0 && side < 0) continue; // x = 0 평면 중복 방지
                        if (!Seg(p0, p1, p2, axis, c, out a, out b)) continue;
                        Add(r, a, b); count++;
                    }
                }
            }
        }
        return count;
    }

    static int CutSingle(int[] t, Vector3[] W, RefLineSet r, int axis, float c)
    {
        int count = 0;
        Vector3 a, b;
        for (int i = 0; i + 2 < t.Length; i += 3)
            if (Seg(W[t[i]], W[t[i + 1]], W[t[i + 2]], axis, c, out a, out b)) { Add(r, a, b); count++; }
        return count;
    }

    static void Add(RefLineSet r, Vector3 a, Vector3 b)
    {
        int i = r.Vertices.Count;
        r.Vertices.Add(a); r.Vertices.Add(b);
        r.Indices.Add(i); r.Indices.Add(i + 1);
    }

    // 삼각형과 평면(axis = c)의 교선. 부호가 바뀌는 두 변의 교점.
    static bool Seg(Vector3 p0, Vector3 p1, Vector3 p2, int axis, float c, out Vector3 a, out Vector3 b)
    {
        float d0 = p0[axis] - c, d1 = p1[axis] - c, d2 = p2[axis] - c;
        a = b = Vector3.zero;
        int n = 0;
        Cross(p0, p1, d0, d1, ref n, ref a, ref b);
        Cross(p1, p2, d1, d2, ref n, ref a, ref b);
        Cross(p2, p0, d2, d0, ref n, ref a, ref b);
        return n == 2 && (a - b).sqrMagnitude > 1e-14f;
    }

    static void Cross(Vector3 p, Vector3 q, float dp, float dq, ref int n, ref Vector3 a, ref Vector3 b)
    {
        if ((dp < 0f) == (dq < 0f)) return;
        float t = dp / (dp - dq);
        Vector3 x = p + (q - p) * t;
        if (n == 0) a = x; else if (n == 1) b = x;
        n++;
    }
}

public static class RefModelLoader
{
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    public static bool IsModelFile(string path)
    {
        string e = Path.GetExtension(path).ToLowerInvariant();
        return e == ".obj" || e == ".gltf" || e == ".glb";
    }

    // RefModels 아래 모델 파일을 하위 폴더까지 찾는다. 결과는 '/' 구분 상대 경로 (예: "Spitfire/scene.gltf").
    public static List<string> ListModels(string root, int maxDepth)
    {
        var list = new List<string>();
        if (Directory.Exists(root)) Collect(root, "", 0, maxDepth, list);
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    static void Collect(string abs, string rel, int depth, int maxDepth, List<string> list)
    {
        if (list.Count >= 2000) return;
        string[] files, dirs;
        try { files = Directory.GetFiles(abs); dirs = Directory.GetDirectories(abs); }
        catch (Exception) { return; }
        foreach (var f in files)
            if (IsModelFile(f)) list.Add(rel + Path.GetFileName(f));
        if (depth >= maxDepth) return;
        foreach (var d in dirs) Collect(d, rel + Path.GetFileName(d) + "/", depth + 1, maxDepth, list);
    }

    // '/' 구분 상대 경로 → OS 경로
    public static string ToFullPath(string root, string rel)
    {
        return Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
    }

    // 목록 표시 이름: 폴더 안에 모델이 하나뿐이면 "폴더/ (확장자)", 아니면 상대 경로 그대로.
    public static Dictionary<string, string> DisplayNames(List<string> models)
    {
        var perDir = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in models)
        {
            int s = m.LastIndexOf('/');
            string d = s >= 0 ? m.Substring(0, s) : "";
            int c; perDir.TryGetValue(d, out c); perDir[d] = c + 1;
        }
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in models)
        {
            int s = m.LastIndexOf('/');
            string d = s >= 0 ? m.Substring(0, s) : "";
            if (d.Length > 0 && perDir[d] == 1) names[m] = d + "/  (" + Path.GetExtension(m).TrimStart('.').ToLowerInvariant() + ")";
            else names[m] = m;
        }
        return names;
    }

    // mirrorX 는 cfg 의 mirrorx (모델을 좌우 반전).
    public static RefGeometry Load(string path, bool mirrorX)
    {
        var sw = Stopwatch.StartNew();
        string e = Path.GetExtension(path).ToLowerInvariant();
        RefGeometry g;
        if (e == ".obj") g = LoadObj(path, mirrorX);
        else if (e == ".gltf" || e == ".glb") g = RefGltf.Load(path, !mirrorX);
        else throw new NotSupportedException("unsupported file type " + e + " (use .obj, .gltf or .glb)");
        g.LoadMs = sw.Elapsed.TotalMilliseconds;
        return g;
    }

    static float F(string s) { return float.Parse(s, NumberStyles.Float, IC); }

    // OBJ: v, f(다각형), l(선). "# refmodel-coords: sp" 주석이 있으면 이미 SP 좌표(x 를 뒤집지 않음).
    static RefGeometry LoadObj(string path, bool mirrorX)
    {
        var g = new RefGeometry { Format = "obj" };
        bool spCoords = false;
        var ids = new List<int>(8);
        foreach (var raw in File.ReadLines(path))
        {
            if (raw.Length < 2) continue;
            if (raw[0] == '#')
            {
                if (raw.IndexOf("refmodel-coords: sp", StringComparison.OrdinalIgnoreCase) >= 0) spCoords = true;
                continue;
            }
            var p = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) continue;
            if (p[0] == "v" && p.Length >= 4)
            {
                g.Positions.Add(new Vector3(F(p[1]), F(p[2]), F(p[3])));
            }
            else if (p[0] == "l" || p[0] == "f")
            {
                ids.Clear();
                for (int i = 1; i < p.Length; i++)
                {
                    string t = p[i];
                    int slash = t.IndexOf('/');
                    if (slash >= 0) t = t.Substring(0, slash);
                    int k = int.Parse(t, IC);
                    int id = k > 0 ? k - 1 : g.Positions.Count + k;
                    if (id < 0 || id >= g.Positions.Count) throw new FormatException("OBJ index out of range: " + raw);
                    ids.Add(id);
                }
                if (p[0] == "l")
                {
                    for (int i = 0; i + 1 < ids.Count; i++) { g.Lines.Add(ids[i]); g.Lines.Add(ids[i + 1]); }
                }
                else if (ids.Count >= 3) g.AddFace(ids);
                else if (ids.Count == 2) { g.Lines.Add(ids[0]); g.Lines.Add(ids[1]); }
            }
        }
        bool flip = spCoords == mirrorX;
        if (flip)
            for (int i = 0; i < g.Positions.Count; i++) { var v = g.Positions[i]; v.x = -v.x; g.Positions[i] = v; }
        g.Format = spCoords ? "obj (sp coords)" : "obj";
        return g;
    }
}

// glTF 2.0 (.gltf + .bin / data URI, .glb). 압축 확장(Draco, meshopt, quantization)과 sparse accessor 는 지원하지 않는다.
public static class RefGltf
{
    class Ctx
    {
        public Dictionary<string, object> Root;
        public List<object> Accessors, Views, Nodes, Meshes;
        public byte[][] Buffers;
        public RefGeometry G;
        public bool FlipX;
    }

    public static RefGeometry Load(string path, bool flipX)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string json = null;
        byte[] glbBin = null;
        if (bytes.Length >= 12 && bytes[0] == (byte)'g' && bytes[1] == (byte)'l' && bytes[2] == (byte)'T' && bytes[3] == (byte)'F')
        {
            uint version = BitConverter.ToUInt32(bytes, 4);
            if (version != 2) throw new NotSupportedException("GLB version " + version + " not supported (need glTF 2.0)");
            int off = 12;
            while (off + 8 <= bytes.Length)
            {
                int len = BitConverter.ToInt32(bytes, off);
                uint type = BitConverter.ToUInt32(bytes, off + 4);
                off += 8;
                if (len < 0 || off + len > bytes.Length) throw new FormatException("GLB chunk out of range");
                if (type == 0x4E4F534A && json == null) json = Encoding.UTF8.GetString(bytes, off, len);
                else if (type == 0x004E4942 && glbBin == null) { glbBin = new byte[len]; Buffer.BlockCopy(bytes, off, glbBin, 0, len); }
                off += len;
            }
            if (json == null) throw new FormatException("GLB has no JSON chunk");
        }
        else
        {
            json = Encoding.UTF8.GetString(bytes);
            if (json.Length > 0 && json[0] == '\uFEFF') json = json.Substring(1);
        }

        var root = RefJson.Parse(json) as Dictionary<string, object>;
        if (root == null) throw new FormatException("glTF JSON root is not an object");
        var asset = Obj(root, "asset");
        string ver = asset != null ? Str(asset, "version") : null;
        if (ver != null && !ver.StartsWith("2")) throw new NotSupportedException("glTF version " + ver + " not supported (need 2.0)");
        foreach (var x in List(root, "extensionsRequired"))
        {
            string ext = x as string ?? "";
            string l = ext.ToLowerInvariant();
            if (l.Contains("draco") || l.Contains("meshopt") || l.Contains("quantization"))
                throw new NotSupportedException("compressed glTF (" + ext + ") is not supported. Re-export without mesh compression.");
        }

        var ctx = new Ctx
        {
            Root = root, FlipX = flipX,
            Accessors = List(root, "accessors"), Views = List(root, "bufferViews"),
            Nodes = List(root, "nodes"), Meshes = List(root, "meshes"),
            G = new RefGeometry { Format = Path.GetExtension(path).ToLowerInvariant() == ".glb" ? "glb" : "gltf" }
        };

        var bufs = List(root, "buffers");
        ctx.Buffers = new byte[bufs.Count][];
        string dir = Path.GetDirectoryName(Path.GetFullPath(path));
        for (int i = 0; i < bufs.Count; i++)
        {
            var b = bufs[i] as Dictionary<string, object>;
            string uri = b != null ? Str(b, "uri") : null;
            if (uri == null)
            {
                if (glbBin == null) throw new FormatException("buffer " + i + " has no uri and no GLB BIN chunk");
                ctx.Buffers[i] = glbBin;
            }
            else if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = uri.IndexOf(',');
                if (comma < 0 || uri.IndexOf(";base64", 0, comma, StringComparison.OrdinalIgnoreCase) < 0) throw new FormatException("unsupported data URI in buffer " + i);
                ctx.Buffers[i] = Convert.FromBase64String(uri.Substring(comma + 1));
            }
            else
            {
                string file = Path.Combine(dir, Uri.UnescapeDataString(uri).Replace('/', Path.DirectorySeparatorChar));
                ctx.Buffers[i] = File.ReadAllBytes(file);
            }
        }

        // 장면의 루트 노드들 (scene 이 없으면 부모가 없는 노드 전부)
        var roots = new List<int>();
        var scenes = List(root, "scenes");
        if (scenes.Count > 0)
        {
            int si = Int(root, "scene", 0);
            if (si < 0 || si >= scenes.Count) si = 0;
            foreach (var x in List(scenes[si] as Dictionary<string, object>, "nodes")) roots.Add(ToInt(x));
        }
        else
        {
            var isChild = new bool[ctx.Nodes.Count];
            foreach (var n in ctx.Nodes) foreach (var c in List(n as Dictionary<string, object>, "children")) { int ci = ToInt(c); if (ci >= 0 && ci < isChild.Length) isChild[ci] = true; }
            for (int i = 0; i < isChild.Length; i++) if (!isChild[i]) roots.Add(i);
        }
        if (roots.Count == 0 && ctx.Meshes.Count > 0) throw new FormatException("glTF scene has no nodes");

        foreach (int r in roots) Visit(ctx, r, Identity(), 0);
        return ctx.G;
    }

    static void Visit(Ctx ctx, int ni, double[] parent, int depth)
    {
        if (ni < 0 || ni >= ctx.Nodes.Count || depth > 64) return;
        var n = ctx.Nodes[ni] as Dictionary<string, object>;
        if (n == null) return;
        double[] m = Mul(parent, LocalMatrix(n));
        string name = Str(n, "name");
        if (!string.IsNullOrEmpty(name) && !ctx.G.NodePositions.ContainsKey(name))
            ctx.G.NodePositions[name] = ToSp(ctx, m[12], m[13], m[14]);
        object meshObj;
        if (n.TryGetValue("mesh", out meshObj)) AddMesh(ctx, ToInt(meshObj), m);
        foreach (var c in List(n, "children")) Visit(ctx, ToInt(c), m, depth + 1);
    }

    static Vector3 ToSp(Ctx ctx, double x, double y, double z)
    {
        return new Vector3((float)(ctx.FlipX ? -x : x), (float)y, (float)z);
    }

    static void AddMesh(Ctx ctx, int mi, double[] m)
    {
        if (mi < 0 || mi >= ctx.Meshes.Count) return;
        var mesh = ctx.Meshes[mi] as Dictionary<string, object>;
        double det = m[0] * (m[5] * m[10] - m[9] * m[6]) - m[4] * (m[1] * m[10] - m[9] * m[2]) + m[8] * (m[1] * m[6] - m[5] * m[2]);
        bool swap = det < 0;
        foreach (var po in List(mesh, "primitives"))
        {
            var prim = po as Dictionary<string, object>;
            if (prim == null) continue;
            var attrs = Obj(prim, "attributes");
            object posAcc;
            if (attrs == null || !attrs.TryGetValue("POSITION", out posAcc)) continue;
            var exts = Obj(prim, "extensions");
            float[] pos = ReadPositions(ctx, ToInt(posAcc), exts);
            int vcount = pos.Length / 3;
            var G = ctx.G;
            int baseIndex = G.Positions.Count;
            for (int i = 0; i < vcount; i++)
            {
                double x = pos[i * 3], y = pos[i * 3 + 1], z = pos[i * 3 + 2];
                G.Positions.Add(ToSp(ctx,
                    m[0] * x + m[4] * y + m[8] * z + m[12],
                    m[1] * x + m[5] * y + m[9] * z + m[13],
                    m[2] * x + m[6] * y + m[10] * z + m[14]));
            }
            int[] idx;
            object ia;
            if (prim.TryGetValue("indices", out ia) && ia != null) idx = ReadIndices(ctx, ToInt(ia));
            else { idx = new int[vcount]; for (int i = 0; i < vcount; i++) idx[i] = i; }
            for (int i = 0; i < idx.Length; i++) if (idx[i] < 0 || idx[i] >= vcount) throw new FormatException("glTF index out of range");

            int mode = Int(prim, "mode", 4);
            switch (mode)
            {
                case 4: // TRIANGLES
                    for (int i = 0; i + 2 < idx.Length; i += 3) Tri(G, baseIndex, idx[i], idx[i + 1], idx[i + 2], swap);
                    break;
                case 5: // TRIANGLE_STRIP
                    for (int i = 0; i + 2 < idx.Length; i++)
                        if ((i & 1) == 0) Tri(G, baseIndex, idx[i], idx[i + 1], idx[i + 2], swap);
                        else Tri(G, baseIndex, idx[i + 1], idx[i], idx[i + 2], swap);
                    break;
                case 6: // TRIANGLE_FAN
                    for (int i = 1; i + 1 < idx.Length; i++) Tri(G, baseIndex, idx[0], idx[i], idx[i + 1], swap);
                    break;
                case 1: // LINES
                    for (int i = 0; i + 1 < idx.Length; i += 2) { G.Lines.Add(baseIndex + idx[i]); G.Lines.Add(baseIndex + idx[i + 1]); }
                    break;
                case 2: // LINE_LOOP
                case 3: // LINE_STRIP
                    for (int i = 0; i + 1 < idx.Length; i++) { G.Lines.Add(baseIndex + idx[i]); G.Lines.Add(baseIndex + idx[i + 1]); }
                    if (mode == 2 && idx.Length > 2) { G.Lines.Add(baseIndex + idx[idx.Length - 1]); G.Lines.Add(baseIndex + idx[0]); }
                    break;
            }
        }
    }

    static void Tri(RefGeometry g, int b, int i0, int i1, int i2, bool swap)
    {
        if (swap) g.AddTri(b + i0, b + i2, b + i1); else g.AddTri(b + i0, b + i1, b + i2);
    }

    static int CompSize(int t)
    {
        switch (t)
        {
            case 5120: case 5121: return 1;
            case 5122: case 5123: return 2;
            case 5125: case 5126: return 4;
        }
        throw new NotSupportedException("glTF componentType " + t);
    }

    // accessor 와 bufferView 를 따라 바이트 위치를 구한다.
    static void Locate(Ctx ctx, int ai, int comps, out byte[] buf, out int start, out int stride, out int count, out int ctype)
    {
        if (ai < 0 || ai >= ctx.Accessors.Count) throw new FormatException("glTF accessor " + ai + " missing");
        var a = ctx.Accessors[ai] as Dictionary<string, object>;
        if (a.ContainsKey("sparse")) throw new NotSupportedException("glTF sparse accessors are not supported");
        count = Int(a, "count", 0);
        ctype = Int(a, "componentType", 0);
        object bvo;
        if (!a.TryGetValue("bufferView", out bvo) || bvo == null)
            throw new NotSupportedException("glTF accessor without data (compressed mesh?). Re-export without mesh compression.");
        var bv = ctx.Views[ToInt(bvo)] as Dictionary<string, object>;
        int bi = Int(bv, "buffer", 0);
        buf = ctx.Buffers[bi];
        int elem = CompSize(ctype) * comps;
        stride = Int(bv, "byteStride", 0);
        if (stride <= 0) stride = elem;
        start = Int(bv, "byteOffset", 0) + Int(a, "byteOffset", 0);
        if (count > 0 && (start < 0 || start + (long)(count - 1) * stride + elem > buf.Length)) throw new FormatException("glTF accessor " + ai + " out of buffer range");
    }

    static float[] ReadPositions(Ctx ctx, int ai, Dictionary<string, object> primExt)
    {
        var a = ctx.Accessors[ai] as Dictionary<string, object>;
        if (primExt != null && (primExt.ContainsKey("KHR_draco_mesh_compression")) && (!a.ContainsKey("bufferView")))
            throw new NotSupportedException("Draco-compressed glTF is not supported. Re-export without mesh compression.");
        string type = Str(a, "type");
        if (type != "VEC3") throw new FormatException("glTF POSITION must be VEC3");
        byte[] buf; int start, stride, count, ctype;
        Locate(ctx, ai, 3, out buf, out start, out stride, out count, out ctype);
        if (ctype != 5126) throw new NotSupportedException("quantized glTF positions (componentType " + ctype + ") are not supported. Re-export with float positions.");
        var r = new float[count * 3];
        for (int i = 0; i < count; i++)
        {
            int o = start + i * stride;
            r[i * 3] = BitConverter.ToSingle(buf, o);
            r[i * 3 + 1] = BitConverter.ToSingle(buf, o + 4);
            r[i * 3 + 2] = BitConverter.ToSingle(buf, o + 8);
        }
        return r;
    }

    static int[] ReadIndices(Ctx ctx, int ai)
    {
        byte[] buf; int start, stride, count, ctype;
        Locate(ctx, ai, 1, out buf, out start, out stride, out count, out ctype);
        var r = new int[count];
        for (int i = 0; i < count; i++)
        {
            int o = start + i * stride;
            switch (ctype)
            {
                case 5121: r[i] = buf[o]; break;
                case 5123: r[i] = BitConverter.ToUInt16(buf, o); break;
                case 5125: r[i] = (int)BitConverter.ToUInt32(buf, o); break;
                default: throw new NotSupportedException("glTF index componentType " + ctype);
            }
        }
        return r;
    }

    // 열 우선(column-major) 4x4 행렬
    static double[] Identity() { return new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }; }

    static double[] Mul(double[] a, double[] b)
    {
        var r = new double[16];
        for (int c = 0; c < 4; c++)
            for (int row = 0; row < 4; row++)
            {
                double s = 0;
                for (int k = 0; k < 4; k++) s += a[k * 4 + row] * b[c * 4 + k];
                r[c * 4 + row] = s;
            }
        return r;
    }

    static double[] LocalMatrix(Dictionary<string, object> n)
    {
        var mat = List(n, "matrix");
        if (mat.Count == 16)
        {
            var r = new double[16];
            for (int i = 0; i < 16; i++) r[i] = ToDouble(mat[i]);
            return r;
        }
        double[] t = Vec(n, "translation", 3, 0), q = Vec(n, "rotation", 4, 0), s = Vec(n, "scale", 3, 1);
        if (!n.ContainsKey("rotation")) q[3] = 1;
        double x = q[0], y = q[1], z = q[2], w = q[3];
        // R * S, 열 우선
        return new double[]
        {
            (1 - 2 * (y * y + z * z)) * s[0], (2 * (x * y + z * w)) * s[0], (2 * (x * z - y * w)) * s[0], 0,
            (2 * (x * y - z * w)) * s[1], (1 - 2 * (x * x + z * z)) * s[1], (2 * (y * z + x * w)) * s[1], 0,
            (2 * (x * z + y * w)) * s[2], (2 * (y * z - x * w)) * s[2], (1 - 2 * (x * x + y * y)) * s[2], 0,
            t[0], t[1], t[2], 1
        };
    }

    static double[] Vec(Dictionary<string, object> n, string key, int len, double def)
    {
        var r = new double[len];
        for (int i = 0; i < len; i++) r[i] = def;
        var l = List(n, key);
        for (int i = 0; i < len && i < l.Count; i++) r[i] = ToDouble(l[i]);
        return r;
    }

    static readonly List<object> Empty = new List<object>();
    static List<object> List(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o is List<object> ? (List<object>)o : Empty; }
    static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) ? o as Dictionary<string, object> : null; }
    static string Str(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) ? o as string : null; }
    static int Int(Dictionary<string, object> d, string k, int def) { object o; return d != null && d.TryGetValue(k, out o) && o is double ? (int)(double)o : def; }
    static int ToInt(object o) { return o is double ? (int)(double)o : -1; }
    static double ToDouble(object o) { return o is double ? (double)o : 0.0; }
}

// 최소 JSON 파서: object → Dictionary<string, object>, array → List<object>, number → double, string, bool, null.
public static class RefJson
{
    public static object Parse(string s)
    {
        int i = 0;
        object v = Value(s, ref i);
        Ws(s, ref i);
        if (i != s.Length) throw new FormatException("JSON: trailing data at " + i);
        return v;
    }

    static void Ws(string s, ref int i) { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r')) i++; }

    static object Value(string s, ref int i)
    {
        Ws(s, ref i);
        if (i >= s.Length) throw new FormatException("JSON: unexpected end");
        char c = s[i];
        if (c == '{')
        {
            var d = new Dictionary<string, object>();
            i++; Ws(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i);
                string key = Str(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("JSON: ':' expected at " + i);
                i++;
                d[key] = Value(s, ref i);
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                throw new FormatException("JSON: ',' or '}' expected at " + i);
            }
        }
        if (c == '[')
        {
            var l = new List<object>();
            i++; Ws(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(Value(s, ref i));
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return l; }
                throw new FormatException("JSON: ',' or ']' expected at " + i);
            }
        }
        if (c == '"') return Str(s, ref i);
        if (Lit(s, ref i, "true")) return true;
        if (Lit(s, ref i, "false")) return false;
        if (Lit(s, ref i, "null")) return null;
        int st = i;
        while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
        if (st == i) throw new FormatException("JSON: unexpected '" + c + "' at " + i);
        return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    static bool Lit(string s, ref int i, string lit)
    {
        if (string.CompareOrdinal(s, i, lit, 0, lit.Length) != 0) return false;
        i += lit.Length;
        return true;
    }

    static string Str(string s, ref int i)
    {
        if (i >= s.Length || s[i] != '"') throw new FormatException("JSON: string expected at " + i);
        i++;
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '"') return sb.ToString();
            if (c != '\\') { sb.Append(c); continue; }
            if (i >= s.Length) break;
            char e = s[i++];
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    if (i + 4 > s.Length) throw new FormatException("JSON: bad \\u escape");
                    sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: throw new FormatException("JSON: bad escape \\" + e);
            }
        }
        throw new FormatException("JSON: unterminated string");
    }
}
