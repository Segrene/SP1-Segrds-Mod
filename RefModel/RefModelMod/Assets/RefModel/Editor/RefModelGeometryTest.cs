// Batch-mode test for RefModel (model loading, line generation, rotation, folder scan, per-model cfg), no game needed.
// Usage: Unity -batchmode -executeMethod RefModelGeometryTest.Run -refmodelTest <file1> [<file2> ...] [-refmodelDir <RefModels folder>]
// Writes Build/geometry_test.txt and fails (exit code 1) when a check fails.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class RefModelGeometryTest
{
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    static int failures;
    static StringBuilder sb;

    static void Check(bool ok, string what)
    {
        sb.AppendLine("  " + (ok ? "OK   " : "FAIL ") + what);
        if (!ok) failures++;
    }

    static List<string> Args(string flag)
    {
        var r = new List<string>();
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (args[i] == flag)
                for (int k = i + 1; k < args.Length && !args[k].StartsWith("-"); k++) r.Add(args[k]);
        return r;
    }

    // 프로펠러 디스크 기울기: 기수 쪽 앞 0.8 m 안에서 가장 높은 점과 가장 낮은 점(위·아래 블레이드 끝)을 잇는 선이
    // 수직에서 얼마나 기울었는지(도). 기수가 들려 있으면 위 끝이 뒤로 가서 음수.
    static float PropTilt(List<Vector3> v, int count)
    {
        float maxZ = float.MinValue;
        for (int i = 0; i < count; i++) maxZ = Math.Max(maxZ, v[i].z);
        Vector3 top = new Vector3(0, float.MinValue, 0), bot = new Vector3(0, float.MaxValue, 0);
        for (int i = 0; i < count; i++)
        {
            Vector3 p = v[i];
            if (p.z < maxZ - 0.8f) continue;
            if (p.y > top.y) top = p;
            if (p.y < bot.y) bot = p;
        }
        return (float)(Math.Atan2(top.z - bot.z, top.y - bot.y) * 180.0 / Math.PI);
    }

    public static void Run()
    {
        sb = new StringBuilder();
        failures = 0;
        var files = Args("-refmodelTest");
        var dirs = Args("-refmodelDir");
        var sets = new[]
        {
            new KeyValuePair<string, RefLineParams>("all edges", new RefLineParams { EdgeAngle = 0f }),
            new KeyValuePair<string, RefLineParams>("edge 30", new RefLineParams { EdgeAngle = 30f }),
            new KeyValuePair<string, RefLineParams>("edge 30 + frames 0.35 |x|<0.62 + ribs 0.5 from 1.0 + profile",
                new RefLineParams { EdgeAngle = 30f, Frames = 0.35f, FrameWidth = 0.62f, Ribs = 0.5f, RibStart = 1f, Profile = true }),
            new KeyValuePair<string, RefLineParams>("same, pitch -11",
                new RefLineParams { EdgeAngle = 30f, Frames = 0.35f, FrameWidth = 0.62f, Ribs = 0.5f, RibStart = 1f, Profile = true, Pitch = -11f }),
        };

        foreach (var f in files) TestFile(f, sets);

        // 회전 부호 확인 (단위 벡터)
        sb.AppendLine("=== rotation sign convention");
        var nose = RefLines.Rotate(new[] { new Vector3(0, 0, 1), new Vector3(1, 0, 0) }, new RefLineParams { Pitch = 10f });
        Check(nose[0].y > 0.17f && nose[0].y < 0.18f, string.Format(IC, "pitch +10: nose (0,0,1) -> y {0:0.0000} (expect +0.1736)", nose[0].y));
        var yaw = RefLines.Rotate(new[] { new Vector3(0, 0, 1) }, new RefLineParams { Yaw = 10f });
        Check(yaw[0].x > 0.17f, string.Format(IC, "yaw +10: nose -> x {0:0.0000} (expect +0.1736, nose right)", yaw[0].x));
        var roll = RefLines.Rotate(new[] { new Vector3(1, 0, 0) }, new RefLineParams { Roll = 10f });
        Check(roll[0].y < -0.17f, string.Format(IC, "roll +10: right wing (1,0,0) -> y {0:0.0000} (expect -0.1736, right wing down)", roll[0].y));

        foreach (var d in dirs) TestFolder(d, sets);

        TestConfig();

        // 압축 glTF 는 거절해야 한다
        sb.AppendLine("=== compressed glTF rejection");
        try
        {
            string tmp = Path.Combine(Path.GetTempPath(), "refmodel_draco_test.gltf");
            File.WriteAllText(tmp, "{\"asset\":{\"version\":\"2.0\"},\"extensionsRequired\":[\"KHR_draco_mesh_compression\"],\"extensionsUsed\":[\"KHR_draco_mesh_compression\"]}");
            bool rejected = false;
            try { RefModelLoader.Load(tmp, false); } catch (NotSupportedException e) { rejected = true; sb.AppendLine("  message: " + e.Message); }
            Check(rejected, "draco gltf rejected");
            File.Delete(tmp);
        }
        catch (Exception e) { Check(false, "draco test " + e); }

        sb.AppendLine("failures " + failures);
        Directory.CreateDirectory("Build");
        File.WriteAllText(Path.Combine("Build", "geometry_test.txt"), sb.ToString());
        Debug.Log("[RefModelGeometryTest]\n" + sb);
        if (failures > 0) EditorApplication.Exit(1);
    }

    static void TestFile(string f, KeyValuePair<string, RefLineParams>[] sets)
    {
        sb.AppendLine("=== " + f);
        try
        {
            var g = RefModelLoader.Load(f, false);
            g.Prepare();
            sb.AppendLine(string.Format(IC, "  format {0}, raw verts {1}, welded {2}, faces {3}, tris {4}, unique edges {5}, explicit lines {6}",
                g.Format, g.Positions.Count, g.W.Length, g.FaceCount, g.Tris.Length / 3, g.EdgeA.Length, g.WLines.Length / 2));
            sb.AppendLine(string.Format(IC, "  read {0:0} ms, prepare {1:0} ms", g.LoadMs, g.PrepareMs));
            foreach (var kv in sets)
            {
                var r = RefLines.Build(g, kv.Value);
                sb.AppendLine(string.Format(IC, "  [{0}] lines {1} (edges {2}, frames {3}, ribs {4}, profile {5}, explicit {6}), {7:0} ms",
                    kv.Key, r.LineCount, r.EdgeLines, r.FrameLines, r.RibLines, r.ProfileLines, r.ExplicitLines, r.BuildMs));
                sb.AppendLine(string.Format(IC, "      bounds min ({0:0.###}, {1:0.###}, {2:0.###}) max ({3:0.###}, {4:0.###}, {5:0.###})",
                    r.Min.x, r.Min.y, r.Min.z, r.Max.x, r.Max.y, r.Max.z));
                bool idxOk = true;
                for (int i = 0; i < r.Indices.Count; i++) if (r.Indices[i] < 0 || r.Indices[i] >= r.Vertices.Count) { idxOk = false; break; }
                if (!idxOk) Check(false, "index out of range");
                if (g.Tris.Length > 0)
                    sb.AppendLine(string.Format(IC, "      propeller disc tilt {0:0.00} deg (0 = level)", PropTilt(r.Vertices, g.W.Length)));
            }
            Vector3 green, red, tail;
            if (g.NodePositions.TryGetValue("nav_green", out green) && g.NodePositions.TryGetValue("nav_red", out red))
                Check(green.x > 0f && red.x < 0f, string.Format(IC, "nav_green x {0:0.###} (right wing +x), nav_red x {1:0.###}", green.x, red.x));
            if (g.NodePositions.TryGetValue("nav_tail", out tail))
                Check(tail.z < 0f, string.Format(IC, "nav_tail z {0:0.###} (nose +z)", tail.z));
            if (g.Tris.Length > 0 && g.NodePositions.ContainsKey("nav_tail"))
            {
                float before = PropTilt(RefLines.Build(g, new RefLineParams()).Vertices, g.W.Length);
                float after = PropTilt(RefLines.Build(g, new RefLineParams { Pitch = -11f }).Vertices, g.W.Length);
                Check(before < -9f && before > -13f, string.Format(IC, "ground attitude: prop disc tilt {0:0.00} deg (expect about -11)", before));
                Check(Math.Abs(after) < 1.5f, string.Format(IC, "pitch -11: prop disc tilt {0:0.00} deg (expect about 0, level)", after));
            }
        }
        catch (Exception e) { Check(false, "load " + e); }
    }

    static void TestFolder(string d, KeyValuePair<string, RefLineParams>[] sets)
    {
        sb.AppendLine("=== folder scan " + d);
        var models = RefModelLoader.ListModels(d, 3);
        var names = RefModelLoader.DisplayNames(models);
        foreach (var m in models) sb.AppendLine("  " + m + "   -> shown as \"" + names[m] + "\"");
        int nested = 0;
        foreach (var m in models)
        {
            if (m.IndexOf('/') < 0) continue;
            nested++;
            string full = RefModelLoader.ToFullPath(d, m);
            Check(File.Exists(full), "ToFullPath exists: " + m);
            try
            {
                var g = RefModelLoader.Load(full, false);
                g.Prepare();
                var r = RefLines.Build(g, sets[3].Value);
                sb.AppendLine(string.Format(IC, "  loaded {0}: tris {1}, lines {2}, read {3:0} ms, prepare {4:0} ms, lines {5:0} ms",
                    m, g.Tris.Length / 3, r.LineCount, g.LoadMs, g.PrepareMs, r.BuildMs));
            }
            catch (Exception e) { Check(false, "load " + m + ": " + e.Message); }
        }
        Check(nested > 0, "found models in subfolders (" + nested + ")");
    }

    // 모델별 설정 왕복: 예전 형식 cfg -> 모델 A 에서 값 변경 -> 모델 B 로 전환 -> A 로 복귀 -> 값 복원, 저장 파일에 섹션.
    static void TestConfig()
    {
        sb.AppendLine("=== per-model cfg round trip");
        string tmp = Path.Combine(Path.GetTempPath(), "refmodel_cfg_test");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(Path.Combine(tmp, "Sub"));
        File.WriteAllText(Path.Combine(tmp, "a.obj"), "v 0 0 0\nv 1 0 0\nl 1 2\n");
        File.WriteAllText(Path.Combine(tmp, "Sub", "scene.gltf"), "{}");
        string cfg = Path.Combine(tmp, "refmodel.cfg");
        File.WriteAllText(cfg, "file = a.obj\nposition = 1, 2, 3\nrotation = 0, 0, 0\nscale = 2\nedgeangle = 25\ncolor = 1, 0, 0, 1\n");

        var go = new GameObject("RefModelCfgTest");
        try
        {
            var viewer = go.AddComponent<RefModelViewer>();
            var T = typeof(RefModelViewer);
            const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            Func<string, object> get = n => T.GetField(n, all).GetValue(viewer);
            Action<string, object> set = (n, v) => T.GetField(n, all).SetValue(viewer, v);
            Action<string, object[]> call = (n, a) => T.GetMethod(n, all).Invoke(viewer, a);

            set("dir", tmp); set("cfgPath", cfg);
            call("LoadConfig", new object[0]);
            Check((Vector3)get("position") == new Vector3(1, 2, 3) && (float)get("scale") == 2f && (float)get("edgeAngle") == 25f,
                "old-format cfg: global values become defaults for a.obj");
            set("rotation", new Vector3(-11, 0, 0));
            set("scale", 3f);
            call("LoadModel", new object[] { "Sub/scene.gltf" });
            Check((Vector3)get("rotation") == Vector3.zero && (float)get("scale") == 2f, "switch to Sub/scene.gltf: gets defaults (rotation 0, scale 2)");
            set("frames", 0.35f);
            call("LoadModel", new object[] { "a.obj" });
            Check((Vector3)get("rotation") == new Vector3(-11, 0, 0) && (float)get("scale") == 3f, "back to a.obj: rotation -11 and scale 3 restored");
            call("LoadModel", new object[] { "Sub/scene.gltf" });
            Check((float)get("frames") == 0.35f, "back to Sub/scene.gltf: frames 0.35 restored");
            string text = File.ReadAllText(cfg);
            Check(text.Contains("[model: a.obj]") && text.Contains("[model: Sub/scene.gltf]") && text.Contains("file = Sub/scene.gltf"),
                "saved cfg has [model: a.obj], [model: Sub/scene.gltf] and file = Sub/scene.gltf");
            Check(((Color)get("color")).r == 1f, "color stays global");
            // 다시 읽어도 같은 값
            call("LoadConfig", new object[0]);
            Check((float)get("frames") == 0.35f && (Vector3)get("rotation") == Vector3.zero, "reload cfg: current model (Sub/scene.gltf) values kept");
            sb.AppendLine("  --- saved cfg ---");
            foreach (var l in text.Split('\n')) if (l.Trim().Length > 0) sb.AppendLine("  | " + l.TrimEnd('\r'));
        }
        catch (Exception e) { Check(false, "cfg test " + e); }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
            try { Directory.Delete(tmp, true); } catch (Exception) { }
        }
    }
}
