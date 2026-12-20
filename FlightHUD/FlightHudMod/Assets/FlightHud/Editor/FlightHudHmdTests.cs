// VR headset (HMD) mode: profile, projection, mesh painter, GPU draw from OnPreCull, VR tablet menu.
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

public static partial class FlightHudTests
{
    static object Prop(object obj, string key) => obj.GetType().GetProperty(key, Flags).GetValue(obj);

    static void CheckHmd(FlightHud hud)
    {
        CheckHmdProfile(hud);
        CheckHmdProjection(hud);
        CheckHmdPainter(hud);
        CheckHmdMapPointer(hud);
        CheckHmdGpu(hud);
        CheckHmdOverlay(hud);
        CheckHmdMenu(hud);
    }

    static void CheckHmdProfile(FlightHud hud)
    {
        string path = (string)Read(hud, "cfgPath");
        File.WriteAllText(path, "[external]\ncolspread = 0.4\n[cockpit]\nfadeedges = false\n");
        Call(hud, "LoadConfig");
        object head = Read(hud, "hmd");
        Check(!(bool)Read(head, "DrawBehind") && !(bool)Read(head, "AvoidGameUi") && (bool)Read(head, "FadeEdges") &&
            !(bool)Read(head, "KeepMarkers") && Mathf.Approximately((float)Read(head, "ColSpread"), 0.24f) &&
            Mathf.Approximately((float)Read(head, "TapeY"), 0.26f) && Mathf.Approximately((float)Read(head, "HmdFov"), 70f) &&
            Mathf.Approximately((float)Read(head, "HmdDistance"), 20f), "VR profile defaults when the cfg has no [hmd]");
        Check(!(bool)Read(Read(hud, "cockpit"), "FadeEdges") && Mathf.Approximately((float)Read(Read(hud, "external"), "ColSpread"), 0.4f),
            "flat profiles unaffected by the VR profile");

        File.WriteAllText(path, "[external]\ncolspread = 0.4\n[hmd]\nhmdfov = 84\nhmddistance = 12.5\nfadeedges = false\nhudscale = 1.3\nminimap = false\n");
        Call(hud, "LoadConfig");
        Call(hud, "SaveConfig");
        string saved = File.ReadAllText(path);
        Call(hud, "LoadConfig");
        head = Read(hud, "hmd");
        Check(saved.Contains("[hmd]") && Mathf.Approximately((float)Read(head, "HmdFov"), 84f) &&
            Mathf.Approximately((float)Read(head, "HmdDistance"), 12.5f) && !(bool)Read(head, "FadeEdges") &&
            Mathf.Approximately((float)Read(head, "HudScale"), 1.3f) && !(bool)Read(head, "Minimap") &&
            (bool)Read(Read(hud, "external"), "Minimap") && (bool)Read(Read(hud, "external"), "FadeEdges"),
            "VR profile round trip (hmdfov, hmddistance, fadeedges)");
        File.WriteAllText(path, "[hmd]\nhmdfov = 500\nhmddistance = -3\n");
        Call(hud, "LoadConfig");
        head = Read(hud, "hmd");
        Check(Mathf.Approximately((float)Read(head, "HmdFov"), 100f) && Mathf.Approximately((float)Read(head, "HmdDistance"), 2f),
            "VR profile values clamped");

        Set(hud, "cockpitView", true);
        Set(hud, "hmdView", true);
        Check(ReferenceEquals(Prop(hud, "cfg"), Read(hud, "hmd")), "VR headset uses the VR profile");
        Set(hud, "hmdView", false);
        Check(ReferenceEquals(Prop(hud, "cfg"), Read(hud, "cockpit")), "flat first person keeps the cockpit profile");
        Set(hud, "cockpitView", false);
        File.WriteAllText(path, "");
        Call(hud, "LoadConfig");
    }

    // Pixels of the virtual screen, placed on the plane in front of the head, must point where the projection said.
    static void CheckHmdProjection(FlightHud hud)
    {
        var headGo = new GameObject("HMD test head");
        try
        {
            headGo.transform.SetPositionAndRotation(new Vector3(120f, 830f, -45f), Quaternion.Euler(-14f, 213f, 27f));
            Call(hud, "EnsureHmdProjection", headGo.transform, 70f);
            var proj = (Camera)Read(hud, "hmdProj");
            Check(proj != null && !proj.enabled && proj.pixelWidth == 2520 && proj.pixelHeight == 1800 &&
                Mathf.Approximately(proj.fieldOfView, 70f) && proj.stereoTargetEye == StereoTargetEyeMask.None,
                "virtual HMD projection surface (2520x1800, 70 deg, no stereo, not rendering)");
            Check(proj.transform.position == headGo.transform.position && Quaternion.Angle(proj.transform.rotation, headGo.transform.rotation) < 0.001f,
                "virtual projection follows the head pose");

            var mesh = Read(hud, "hmdMesh");
            float d = 20f, tanY = Mathf.Tan(35f * Mathf.Deg2Rad), tanX = tanY * proj.aspect;
            Call(mesh, "Begin", (float)proj.pixelWidth, (float)proj.pixelHeight, tanX * d, tanY * d, d, false);
            var dirs = new[]
            {
                headGo.transform.forward,
                headGo.transform.rotation * Quaternion.Euler(20f, -30f, 0f) * Vector3.forward,
                headGo.transform.rotation * Quaternion.Euler(-31f, 40f, 0f) * Vector3.forward,
                headGo.transform.rotation * Quaternion.Euler(5f, 41f, 0f) * Vector3.forward,
            };
            foreach (var dir in dirs)
            {
                Vector3 p = proj.WorldToScreenPoint(headGo.transform.position + dir * 5000f);
                Call(mesh, "AddVertex", p.x, p.y);
            }
            Matrix4x4 m = Matrix4x4.TRS(headGo.transform.position, headGo.transform.rotation, Vector3.one);
            float worst = 0f;
            for (int i = 0; i < dirs.Length; i++)
            {
                Vector3 world = m.MultiplyPoint3x4((Vector3)Call(mesh, "Position", i));
                worst = Mathf.Max(worst, Vector3.Angle(world - headGo.transform.position, dirs[i]));
                // The submesh ordering scale keeps directions: scaled points stay on the same ray.
                Vector3 scaled = (m * Matrix4x4.Scale(Vector3.one * 0.992f)).MultiplyPoint3x4((Vector3)Call(mesh, "Position", i));
                worst = Mathf.Max(worst, Vector3.Angle(scaled - headGo.transform.position, dirs[i]));
            }
            Check(worst < 0.01f, "HUD plane points along the projected world directions (max " + worst.ToString("0.0000") + " deg)");

            Set(hud, "hmdView", true);
            Set(hud, "cockpitView", true);
            object head = Read(hud, "hmd");
            Set(head, "HudScale", 1f);
            Set(hud, "H", 1800f);
            float s70 = (float)Call(hud, "HmdScale", 70f), s90 = (float)Call(hud, "HmdScale", 90f);
            float deg70 = s70 * 70f / 1800f, deg90 = s90 * 90f / 1800f;
            Check(Mathf.Abs(deg70 - 0.06f) < 1e-4f && Mathf.Abs(deg90 - 0.06f) < 1e-4f, "HUD unit stays 0.06 deg when the HUD area changes");
            Set(hud, "hmdView", false);
            Set(hud, "cockpitView", false);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(headGo);
        }
    }

    // Lines, labels and the map go through the same calls as the flat GL path and land in the mesh.
    static void CheckHmdPainter(FlightHud hud)
    {
        var mesh = Read(hud, "hmdMesh");
        Call(mesh, "Begin", 2520f, 1800f, 10f, 7f, 20f, true);
        Call(mesh, "SetColor", new Color(0.5f, 0.2f, 1f, 0.7f));
        Call(mesh, "AddVertex", 0f, 0f);
        Color linear = (Color)Call(mesh, "VertexColor", 0);
        Set(mesh, "LinearInput", true);
        Call(mesh, "SetColor", new Color(0.5f, 0.2f, 1f, 0.7f));
        Call(mesh, "AddVertex", 2520f, 1800f);
        Color raw = (Color)Call(mesh, "VertexColor", 1);
        Vector3 corner = (Vector3)Call(mesh, "Position", 1), origin = (Vector3)Call(mesh, "Position", 0);
        Check(Mathf.Abs(linear.r - Mathf.GammaToLinearSpace(0.5f)) < 1e-4f && Mathf.Approximately(linear.a, 0.7f) &&
            Mathf.Approximately(raw.r, 0.5f), "sRGB HUD colors linearised for linear eye buffers, pre-linear route ink kept");
        Check(origin == new Vector3(-10f, -7f, 20f) && corner == new Vector3(10f, 7f, 20f), "virtual pixels map onto the HUD plane edges");

        var headGo = new GameObject("HMD test head");
        // 2026-12-19 in-game log: 85,596 "doesn't have a texture property '_MainTex'" lines from reading the line material's texture.
        int textureWarnings = 0;
        Application.LogCallback watch = (message, stack, kind) => { if (message.Contains("doesn't have a texture property")) textureWarnings++; };
        Application.logMessageReceived += watch;
        try
        {
            Call(hud, "EnsureHmdProjection", headGo.transform, 70f);
            var proj = (Camera)Read(hud, "hmdProj");
            Set(hud, "projCam", proj);
            Set(hud, "W", (float)proj.pixelWidth);
            Set(hud, "H", (float)proj.pixelHeight);
            Set(hud, "S", 1.5f);
            Set(hud, "hmdView", true);
            Set(hud, "cockpitView", true);
            var far = (IList)Read(hud, "farSegs");
            var top = (IList)Read(hud, "topSegs");
            var labels = (IList)Read(hud, "lbls");
            far.Clear();
            top.Clear();
            labels.Clear();
            ((IList)Read(hud, "routeSegs")).Clear();
            ((IList)Read(hud, "routeLabels")).Clear();
            Set(hud, "mapVisible", false);
            Call(hud, "Line", new Vector2(1000f, 900f), new Vector2(1520f, 900f), 3f, Color.green, true);
            Call(hud, "Line", new Vector2(1260f, 600f), new Vector2(1260f, 700f), 3f, Color.green, false);
            Call(hud, "Label", new Vector2(1260f, 1000f), "ALT 4250", 24, TextAnchor.MiddleCenter, Color.green, false, 0f);
            Call(hud, "Label", new Vector2(900f, 1000f), "1234567890 KT", 24, TextAnchor.MiddleLeft, Color.green, false, 60f);
            Call(hud, "PaintHmd", 20f);
            int vertices = (int)Prop(mesh, "VertexCount"), batches = (int)Prop(mesh, "BatchCount");
            Check(vertices > 0 && vertices % 4 == 0 && batches == 2 && !(bool)Call(mesh, "BatchIsFont", 0) && (bool)Call(mesh, "BatchIsFont", 1),
                "lines then labels in two mesh batches (" + vertices + " vertices)");
            int glyphQuads = (int)Call(mesh, "BatchQuads", 1);
            Check(glyphQuads % 5 == 0 && glyphQuads >= 5 * "ALT4250".Length,
                "label glyphs with four outline copies (" + glyphQuads + " quads)");
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < vertices; i++)
            {
                float z = ((Vector3)Call(mesh, "Position", i)).z;
                minZ = Mathf.Min(minZ, z);
                maxZ = Mathf.Max(maxZ, z);
            }
            Check(Mathf.Approximately(minZ, 20f) && Mathf.Approximately(maxZ, 20f), "every HUD vertex on the 20 m plane");
            var fontMat = (Material)Call(mesh, "BatchMaterial", 1);
            var lineMat = (Material)Call(mesh, "BatchMaterial", 0);
            Check(fontMat.GetInt("unity_GUIZTestMode") == (int)CompareFunction.Always && fontMat.renderQueue == 3000 &&
                fontMat.GetVector("_TextureSampleAdd") == new Vector4(1f, 1f, 1f, 0f) && lineMat.GetVector("_TextureSampleAdd") == Vector4.zero &&
                fontMat.mainTexture == ((Font)Call(hud, "BuiltinFont")).material.mainTexture,
                "UI/Default materials: always on top, transparent queue, alpha-only font atlas");

            // The cell-fitted label shrinks or truncates like the flat FitCell.
            labels.Clear();
            far.Clear();
            top.Clear();
            Call(hud, "Label", new Vector2(900f, 1000f), "1234567890 KT", 24, TextAnchor.MiddleLeft, Color.green, false, 60f);
            Call(hud, "PaintHmd", 20f);
            float minX = float.MaxValue, maxX = float.MinValue;
            int count = (int)Prop(mesh, "VertexCount");
            for (int i = count * 4 / 5; i < count; i++)
            {
                float x = ((Vector3)Call(mesh, "Position", i)).x;
                minX = Mathf.Min(minX, x);
                maxX = Mathf.Max(maxX, x);
            }
            float pixels = (maxX - minX) / (2f * Mathf.Tan(35f * Mathf.Deg2Rad) * proj.aspect * 20f) * proj.pixelWidth;
            Check(pixels <= 62f, "fixed cell width respected (" + pixels.ToString("0.0") + " px of 60)");

            // Map background (chart quad, range bar) through the same painter.
            labels.Clear();
            far.Clear();
            top.Clear();
            Set(hud, "terrainFailed", true);
            Call(hud, "LayoutMap", Vector2.zero);
            Set(hud, "mapVisible", true);
            Call(hud, "PaintHmd", 20f);
            Check((int)Prop(mesh, "VertexCount") >= 8 && (int)Prop(mesh, "BatchCount") >= 1, "minimap background in the HUD mesh");
            Set(hud, "mapVisible", false);
            Set(hud, "terrainFailed", false);
            Set(hud, "hmdView", false);
            Set(hud, "cockpitView", false);
            labels.Clear();
            far.Clear();
            top.Clear();
        }
        finally
        {
            Application.logMessageReceived -= watch;
            UnityEngine.Object.DestroyImmediate(headGo);
        }
        Check(textureWarnings == 0, "HMD painting reads no missing material texture (" + textureWarnings + " warnings)");
    }

    // Graphics.DrawMesh issued from the camera's own OnPreCull must render in that camera, on top of nearer geometry, in batch order.
    static void CheckHmdGpu(FlightHud hud)
    {
        var camGo = new GameObject("HMD GPU camera");
        var wall = GameObject.CreatePrimitive(PrimitiveType.Quad);
        var target = new RenderTexture(256, 256, 24);
        var wallMat = new Material(Shader.Find("Unlit/Color")) { color = Color.blue };
        var second = new Texture2D(2, 2) { name = "HMD test white" };
        var capture = new Texture2D(256, 256, TextureFormat.RGB24, false);
        Camera.CameraCallback hook = null;
        try
        {
            target.Create();
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.targetTexture = target;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.fieldOfView = 60f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            camGo.transform.SetPositionAndRotation(new Vector3(3f, 40f, -7f), Quaternion.Euler(6f, 35f, 0f));
            wall.transform.SetPositionAndRotation(camGo.transform.position + camGo.transform.forward * 2f, camGo.transform.rotation);
            wall.transform.localScale = Vector3.one * 6f;
            wall.GetComponent<Renderer>().sharedMaterial = wallMat;
            second.SetPixels(new[] { Color.white, Color.white, Color.white, Color.white });
            second.Apply();

            var mesh = Read(hud, "hmdMesh");
            float d = 20f, tanY = Mathf.Tan(35f * Mathf.Deg2Rad), tanX = tanY * 1.4f;
            Call(mesh, "Begin", 2520f, 1800f, tanX * d, tanY * d, d, QualitySettings.activeColorSpace == ColorSpace.Linear);
            void Rect(Texture tex, Color c, float x0, float y0, float x1, float y1)
            {
                Call(mesh, "Use", tex, false);
                Call(mesh, "SetColor", c);
                Call(mesh, "BeginQuads");
                Call(mesh, "AddVertex", x0, y0);
                Call(mesh, "AddVertex", x0, y1);
                Call(mesh, "AddVertex", x1, y1);
                Call(mesh, "AddVertex", x1, y0);
            }
            Rect(Texture2D.whiteTexture, Color.green, 1000f, 700f, 1520f, 1100f);
            Rect(second, Color.red, 1200f, 850f, 1320f, 950f);
            Matrix4x4 head = Matrix4x4.TRS(camGo.transform.position, camGo.transform.rotation, Vector3.one);
            int drawn = 0;
            hook = c =>
            {
                if (c != cam) return;
                drawn++;
                Call(mesh, "Submit", head, c, 0);
            };
            Camera.onPreCull += hook;
            cam.Render();
            Camera.onPreCull -= hook;
            hook = null;
            RenderTexture.active = target;
            capture.ReadPixels(new Rect(0, 0, 256, 256), 0, 0);
            capture.Apply();
            RenderTexture.active = null;

            Vector2 Pixel(float x, float y)
            {
                Vector3 local = new Vector3((x / 2520f * 2f - 1f) * tanX * d, (y / 1800f * 2f - 1f) * tanY * d, d);
                Vector3 sp = cam.WorldToScreenPoint(head.MultiplyPoint3x4(local));
                return new Vector2(sp.x, sp.y);
            }
            Color At(Vector2 p) => capture.GetPixel(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y));
            Color center = At(Pixel(1260f, 900f)), green = At(Pixel(1060f, 760f)), outside = At(new Vector2(8f, 8f));
            Check(drawn == 1, "OnPreCull hook ran once for the render");
            Check(center.r > 0.6f && center.g < 0.3f && center.b < 0.3f, "later batch drawn over the earlier one (center " + center + ")");
            Check(green.g > 0.6f && green.r < 0.3f && green.b < 0.3f, "HUD drawn over nearer opaque geometry (" + green + ")");
            Check(outside.b > 0.6f && outside.g < 0.3f, "rest of the view untouched (" + outside + ")");
        }
        finally
        {
            if (hook != null) Camera.onPreCull -= hook;
            RenderTexture.active = null;
            UnityEngine.Object.DestroyImmediate(camGo);
            UnityEngine.Object.DestroyImmediate(wall);
            UnityEngine.Object.DestroyImmediate(wallMat);
            UnityEngine.Object.DestroyImmediate(second);
            UnityEngine.Object.DestroyImmediate(capture);
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            Read(hud, "hmdMesh").GetType().GetMethod("Clear").Invoke(Read(hud, "hmdMesh"), null);
        }
    }

    // Near the ground the game ends the cockpit camera at 0.4 m. The HUD must stay at its set distance (focus)
    // and still draw there, through the overlay shader that ignores the clip planes.
    static void CheckHmdOverlay(FlightHud hud)
    {
        var shader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/FlightHud/FlightHudHmd.shader");
        Check(shader != null && !UnityEditor.ShaderUtil.ShaderHasError(shader) && shader.isSupported && shader.name == "Hidden/FlightHUD/HmdOverlay",
            "HMD overlay shader compiles");
        bool stereo = false;
        var data = shader != null ? UnityEditor.ShaderUtil.GetShaderData(shader) : null;
        if (data != null && data.ActiveSubshader != null)
        {
            var pass = data.ActiveSubshader.GetPass(0);
            var v = pass.CompileVariant(UnityEditor.Rendering.ShaderType.Vertex, new[] { "STEREO_INSTANCING_ON" },
                UnityEditor.Rendering.ShaderCompilerPlatform.D3D, UnityEditor.BuildTarget.StandaloneWindows64, false);
            var f = pass.CompileVariant(UnityEditor.Rendering.ShaderType.Fragment, new[] { "STEREO_INSTANCING_ON" },
                UnityEditor.Rendering.ShaderCompilerPlatform.D3D, UnityEditor.BuildTarget.StandaloneWindows64, false);
            stereo = v.Success && f.Success && shader.keywordSpace.FindKeyword("STEREO_INSTANCING_ON").isValid;
        }
        Check(stereo, "HMD overlay shader has a single-pass instanced stereo variant (D3D11)");

        var camGo = new GameObject("HMD overlay camera");
        var target = new RenderTexture(256, 256, 24);
        var capture = new Texture2D(256, 256, TextureFormat.RGB24, false);
        var mesh = Read(hud, "hmdMesh");
        Camera.CameraCallback hook = null;
        try
        {
            target.Create();
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.targetTexture = target;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.fieldOfView = 60f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 0.4f;   // CameraScript: PlaneCamera far = max(0.4, main near) on the ground
            camGo.transform.SetPositionAndRotation(new Vector3(-12f, 3f, 25f), Quaternion.Euler(-4f, 120f, 0f));

            Set(hud, "hmdView", true);
            Set(hud, "cockpitView", true);
            object head = Read(hud, "hmd");
            Set(head, "HmdDistance", 20f);
            Set(hud, "hmdShaderLooked", false);
            float withShader = (float)Call(hud, "HmdPlaneDistance", cam);
            Check(Mathf.Approximately(withShader, 20f) && Prop(mesh, "Overlay") is Shader s && s.name == "Hidden/FlightHUD/HmdOverlay",
                "HUD stays at 20 m when the cockpit camera ends at 0.4 m");
            Set(hud, "hmdShader", null);
            Set(hud, "hmdShaderLooked", true);
            float without = (float)Call(hud, "HmdPlaneDistance", cam);
            Check(Mathf.Abs(without - 0.36f) < 1e-4f && Prop(mesh, "Overlay") == null, "without the shader the HUD falls back inside the camera range (0.36 m)");
            Set(hud, "hmdShaderLooked", false);

            float d = 20f, tanY = Mathf.Tan(35f * Mathf.Deg2Rad), tanX = tanY * 1.4f;
            Matrix4x4 headM = Matrix4x4.TRS(camGo.transform.position, camGo.transform.rotation, Vector3.one);
            int Render(Shader overlay, bool testStroke = false, bool testText = false)
            {
                mesh.GetType().GetProperty("Overlay").SetValue(mesh, overlay);
                Call(mesh, "Begin", 2520f, 1800f, tanX * d, tanY * d, d, QualitySettings.activeColorSpace == ColorSpace.Linear);
                Call(mesh, "Use", Texture2D.whiteTexture, false);
                Call(mesh, "SetColor", Color.green);
                Call(mesh, "BeginQuads");
                if (testText)
                {
                    var labels = (IList)Read(hud, "lbls");
                    labels.Clear();
                    Call(hud, "Label", new Vector2(1260, 900), "ALT 4250", 84, TextAnchor.MiddleCenter, Color.green, false, 0f);
                    Set(hud, "hmdPaint", true);
                    try { Call(hud, "EmitLabels", labels, (int)typeof(FlightHud).GetField("LabelsAll",
                        BindingFlags.NonPublic | BindingFlags.Static).GetRawConstantValue()); }
                    finally { Set(hud, "hmdPaint", false); labels.Clear(); }
                }
                else if (testStroke)
                {
                    Set(hud, "hmdPaint", true);
                    try { Call(hud, "Quad", new Vector2(900, 700), new Vector2(1620, 1100), 11f, Color.green, Color.green, 0f, 0f); }
                    finally { Set(hud, "hmdPaint", false); }
                }
                else
                {
                    Call(mesh, "AddVertex", 900f, 600f);
                    Call(mesh, "AddVertex", 900f, 1200f);
                    Call(mesh, "AddVertex", 1620f, 1200f);
                    Call(mesh, "AddVertex", 1620f, 600f);
                }
                hook = c => { if (c == cam) Call(mesh, "Submit", headM, c, 0); };
                Camera.onPreCull += hook;
                cam.Render();
                Camera.onPreCull -= hook;
                hook = null;
                RenderTexture.active = target;
                capture.ReadPixels(new Rect(0, 0, 256, 256), 0, 0);
                capture.Apply();
                RenderTexture.active = null;
                int green = 0;
                foreach (var px in capture.GetPixels32())
                    if (px.g > 150 && px.r < 80 && px.b < 80) green++;
                return green;
            }
            int clipped = Render(null), drawn = Render(shader);
            Check(clipped == 0, "UI/Default HUD at 20 m is cut by the 0.4 m far plane (" + clipped + " px)");
            Check(drawn > 3000, "overlay shader draws the 20 m HUD through the 0.4 m camera (" + drawn + " px)");
            int stroke = Render(shader, true);
            int edge = 0;
            foreach (var px in capture.GetPixels32()) if (px.g > 5 && px.g < 245) edge++;
            Check(stroke > 100 && stroke < 450 && edge > 50, "HMD stroke has core and antialiased edges: " + stroke + "/" + edge);
            int glyphs = Render(shader, testText: true);
            Check(glyphs > 50 && glyphs < 650, "HMD shader samples the font atlas through the cockpit clip: " + glyphs);

            // Two synthetic eyes, 64 mm apart. A near stroke must shift much
            // farther than a distant one, even through the cockpit far clip.
            camGo.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Call(hud, "EnsureHmdProjection", camGo.transform, 70f);
            Camera proj = (Camera)Read(hud, "hmdProj");
            Set(hud, "projCam", proj);
            Set(hud, "W", 2520f);
            Set(hud, "H", 1800f);
            Set(hud, "S", 1.5f);
            Set(hud, "camPos", Vector3.zero);
            Set(hud, "camFwd", Vector3.forward);
            Set(hud, "routeVisible", true);
            Call(hud, "ClearFrame");
            Set(hud, "mapVisible", false);
            var lines = (IList)Read(hud, "routeSegs");
            var wp = (IList)Read(hud, "routeLabels");
            var route = (FlightRoute)Read(hud, "route");
            route.Clear();
            route.Add(new Vector3(20f, 0f, 400f));
            route.Add(new Vector3(-50f, 0f, 1600f));
            Call(hud, "BuildRoute");
            Call(hud, "RouteStroke", new Vector2(100, 200), new Vector2(300, 200), 2f, Color.cyan, 0f, 0f);
            Call(hud, "PaintHmd", 20f);
            int strokeVerts = (int)Call(mesh, "BatchQuads", 0) * 4;
            float Z(int i) => ((Vector3)Call(mesh, "Position", i)).z;
            int last = (int)Prop(mesh, "VertexCount") - 1;
            Check(wp.Count == 2 && last > strokeVerts && Mathf.Abs(Z(strokeVerts) - 400f) < 0.01f &&
                Mathf.Abs(Z(last) - 1600f) < 0.01f && Mathf.Abs(Z(strokeVerts - 5) - 1600f) < 0.01f &&
                Mathf.Abs(Z(strokeVerts - 1) - 20f) < 0.01f, "waypoint labels and rings at 400/1600 m, map still at 20 m");
            route.Clear();
            wp.Clear();
            lines.Clear();
            float edgeX = tanX * 10f;
            Call(hud, "RouteLine", new Vector3(-2f * edgeX, 0f, 10f), new Vector3(0f, 0f, 100f), Color.green, 2f);
            Call(hud, "PaintHmd", 20f);
            Check(Mathf.Abs(Z(0) - 1f / 0.055f) < 0.01f && Mathf.Abs(Z(2) - 100f) < 0.01f,
                "screen-clipped route uses reciprocal depth for both endpoints");
            lines.Clear();
            Call(hud, "RouteLine", new Vector3(0, 0.2f, 2f), new Vector3(0, 0.6f, 2f), Color.green, 16f);
            Call(hud, "RouteLine", new Vector3(0, -60f, 200f), new Vector3(0, -20f, 200f), Color.green, 16f);
            Call(hud, "PaintHmd", 20f);
            Vector2 Eye(float x)
            {
                camGo.transform.position = Vector3.right * x;
                hook = c => { if (c == cam) Call(mesh, "Submit", Matrix4x4.identity, c, 0); };
                Camera.onPreCull += hook;
                cam.Render();
                Camera.onPreCull -= hook;
                hook = null;
                RenderTexture.active = target;
                capture.ReadPixels(new Rect(0, 0, 256, 256), 0, 0);
                capture.Apply();
                RenderTexture.active = null;
                Color32[] pixels = capture.GetPixels32();
                Vector2 sum = Vector2.zero, weight = Vector2.zero;
                for (int i = 0; i < pixels.Length; i++)
                {
                    int k = i >= 128 * 256 ? 0 : 1;
                    sum[k] += pixels[i].g * (i % 256);
                    weight[k] += pixels[i].g;
                }
                return new Vector2(sum.x / weight.x, sum.y / weight.y);
            }
            Vector2 disparity = Eye(-0.032f) - Eye(0.032f);
            Check(Mathf.Abs(disparity.x - 7.09f) < 0.5f && Mathf.Abs(disparity.y) < 0.5f,
                "64 mm eye pair, world stroke disparity at 2/200 m (px): " + disparity.ToString("F3"));
            lines.Clear();
        }
        finally
        {
            if (hook != null) Camera.onPreCull -= hook;
            RenderTexture.active = null;
            mesh.GetType().GetProperty("Overlay").SetValue(mesh, null);
            Call(mesh, "Clear");
            Set(hud, "hmdView", false);
            Set(hud, "cockpitView", false);
            Set(hud, "hmdShaderLooked", false);
            UnityEngine.Object.DestroyImmediate(camGo);
            UnityEngine.Object.DestroyImmediate(capture);
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
        }
    }

    static void CheckTabletNavigation(FlightHud hud, Camera cam, Transform tablet, Action syncWindow)
    {
        var route = (FlightRoute)Read(hud, "route");
        var head = Read(hud, "hmd");
        object savedRange = Read(head, "MapRange"), savedUp = Read(head, "MapHeadingUp");
        object savedDirty = Read(hud, "saveAt");
        bool wasHmd = (bool)Read(hud, "hmdView");
        var tabs = new System.Collections.Generic.List<object>();
        try
        {
            Set(hud, "hmdView", true);
            Set(head, "MapRange", 10f);
            Set(head, "MapHeadingUp", true);
            Set(hud, "navPlayer", Vector2.zero);
            Set(hud, "worldCenter", Vector2.zero);
            Set(hud, "metresPerPixel", 40f);
            Set(hud, "routeVisible", true);
            route.Clear();
            Call(hud, "FocusWaypoint", -1);
            Call(hud, "MountNavigation", tablet, false);
            syncWindow();
            var n = Read(hud, "nav");
            var buttons = (UnityEngine.UI.Button[])Read(n, "Keys");
            var pages = (UnityEngine.UI.Button[])Read(n, "PagesKeys");
            var edit = (UnityEngine.UI.Button[])Read(n, "Edit");
            var surface = (RectTransform)Read(n, "Surface");
            var panel = tablet.Find("SgModUi_VrWin_464855/Panel");
            void Press(UnityEngine.UI.Button b)
            {
                if (!b.isActiveAndEnabled || !b.interactable) throw new Exception("Inactive tablet key: " + b.name);
                b.onClick.Invoke();
            }
            Check(buttons.Length == 10 && surface.gameObject.activeInHierarchy && !panel.gameObject.activeSelf,
                "MAP owns both banks of five keys and hides the open settings panel");
            Press(buttons[0]);
            Press(buttons[3]);
            Check((float)Read(head, "MapRange") == 20f && !(bool)Read(head, "MapHeadingUp"), "MAP changes the HMD scale and orientation");
            Press(buttons[2]);
            Check((float)Read(head, "MapRange") == 0f, "automatic range can be selected on the tablet");
            Press(pages[1]);
            Canvas.ForceUpdateCanvases();
            var handle = tablet.Find("Frame/Header/Handle").GetComponent<RectTransform>();
            Check(handle.rect.width >= 148f && handle.GetComponentInChildren<UnityEngine.UI.Text>().preferredWidth < handle.rect.width - 32,
                "drag handle title fits with all three pages mounted");
            var trigger = surface.GetComponent<UnityEngine.EventSystems.EventTrigger>();
            void Fire(UnityEngine.EventSystems.EventTriggerType kind, float x, float y)
            {
                var e = new UnityEngine.EventSystems.PointerEventData(null);
                e.pointerCurrentRaycast = new UnityEngine.EventSystems.RaycastResult {
                    gameObject = surface.gameObject, worldPosition = surface.TransformPoint(new Vector3(x, -y, 0)) };
                foreach (var item in trigger.triggers) if (item.eventID == kind) item.callback.Invoke(e);
            }
            void Gesture(float x, float y, float u, float v)
            {
                Fire(UnityEngine.EventSystems.EventTriggerType.PointerDown, x, y);
                Fire(UnityEngine.EventSystems.EventTriggerType.Drag, u, v);
                Fire(UnityEngine.EventSystems.EventTriggerType.PointerUp, u, v);
                Call(hud, "PaintNavigation");
            }
            Gesture(296, 168, 300, 170);
            Check(route.Points.Count == 1 && Mathf.Abs(route.Points[0].x + 2000) < 0.1f &&
                Mathf.Abs(route.Points[0].z - 2000) < 0.1f, "WORLD converts a tracked hit to global XZ and ignores small hand tremor");
            Gesture(296, 142, 296, 142);
            Check(route.Points.Count == 1 && (int)Read(hud, "selectedWp") == 0, "touching a waypoint label selects instead of adding");
            Gesture(296, 168, 316, 118);
            Check(route.Points.Count == 1 && Mathf.Abs(route.Points[0].x + 1200) < 0.1f &&
                Mathf.Abs(route.Points[0].z - 4000) < 0.1f, "drag edits the existing point, preserving the route");
            Gesture(316, 118, 740, 170);
            Check(Mathf.Abs(route.Points[0].x + 1200) < 0.1f, "release outside the tablet cancels a waypoint move");
            Gesture(400, 320, 360, 340);
            Vector2 center = (Vector2)Read(hud, "worldCenter");
            Check(route.Points.Count == 1 && (center - new Vector2(1600, 800)).magnitude < 0.1f, "pan does not add a waypoint");
            Press(buttons[4]);
            Gesture(500, 100, 502, 103);
            Check(route.Points.Count == 1, "pan lock prevents accidental placement");
            Press(buttons[5]);
            float alt = route.Points[1].y;
            Press(edit[5]);
            Check(route.Points.Count == 2 && Mathf.Abs(route.Points[1].x - 1600f) < 0.1f && route.Points[1].y == alt + 100f,
                "crosshair placement and altitude step update the live flight plan");
            Gesture(276, 138, 241, 160);
            Check((int)Read(hud, "selectedWp") == 1 && route.Points.Count == 2,
                "panning across another point keeps the current edit selection");
            Press(edit[0]);
            Press(buttons[0]);
            Check((int)Read(hud, "selectedWp") == 0 && (float)Read(hud, "metresPerPixel") < 40f, "waypoint selection and zoom");
            Press(buttons[8]);
            Check(route.Points.Count == 2, "delete requires confirmation");
            Press(buttons[8]);
            Check(route.Points.Count == 1, "confirmed deletion removes only one point");
            Press(buttons[9]);
            Press(pages[0]);
            Press(pages[1]);
            Press(buttons[9]);
            Check(route.Points.Count == 1, "switching pages cancels pending clear");
            Press(buttons[9]);
            Check(route.Points.Count == 0, "confirmed clear removes route");
            Press(buttons[4]);
            Press(pages[2]);
            syncWindow();
            Check(panel.gameObject.activeInHierarchy && !surface.gameObject.activeInHierarchy,
                "MOD restores the active settings window");
            var scroll = panel.Find("BodyArea").GetComponent<UnityEngine.UI.ScrollRect>();
            var keys = tablet.Find("Frame/ScrollKeys");
            Canvas.ForceUpdateCanvases();
            Press(keys.Find("Key0").GetComponent<UnityEngine.UI.Button>());
            Press(keys.Find("Key2").GetComponent<UnityEngine.UI.Button>());
            float lower = scroll.verticalNormalizedPosition;
            Press(keys.Find("Key1").GetComponent<UnityEngine.UI.Button>());
            Check(lower < 0.99f && scroll.verticalNormalizedPosition > lower, "MOD side keys scroll the selected settings window");
            Press(keys.Find("Key0").GetComponent<UnityEngine.UI.Button>());
            var size = tablet.Find("Frame/Header/Size").GetComponent<UnityEngine.UI.Button>();
            Press(size);
            Check(Mathf.Approximately(tablet.localScale.x, 1.15f), "enlarged control targets scale with the tablet");
            Press(size);
            Press(size);
            Check(Mathf.Approximately(tablet.localScale.x, 1f), "compact / normal / large size cycle");

            var directory = tablet.Find("Frame/Screen/Home/Directory").GetComponent<UnityEngine.UI.ScrollRect>();
            var display = tablet.Find("Frame/DisplayKeys");
            var dim = tablet.Find("Dimming").GetComponent<UnityEngine.UI.Image>();
            var list = keys.Find("List").GetComponent<UnityEngine.UI.Button>();
            void Display(string key) => Press(display.Find(key).GetComponent<UnityEngine.UI.Button>());
            Display("Night");
            Check(dim.gameObject.activeInHierarchy && !dim.raycastTarget && dim.color.a > 0.5f &&
                dim.canvas.sortingOrder > panel.GetComponentInParent<Canvas>().sortingOrder,
                "night dimmer covers settings without consuming pointer hits");
            float dark = dim.color.a;
            Display("Brighter");
            Check(dim.color.a < dark, "brightness step up");
            for (int i = 0; i < 10; i++) Display("Darker");
            Check(dim.color.a > dark && dim.color.a < 0.99f, "minimum brightness remains readable");
            Press(pages[1]);
            syncWindow();
            Check(dim.gameObject.activeInHierarchy && surface.gameObject.activeInHierarchy &&
                !display.gameObject.activeInHierarchy && !keys.gameObject.activeInHierarchy,
                "WORLD keeps dimming and both navigation key banks");
            Press(pages[2]);
            syncWindow();
            Display("Day");
            Check(!dim.gameObject.activeInHierarchy, "DAY restores unfiltered colours");
            Press(list);
            syncWindow();
            Display("Help");
            Check(!directory.isActiveAndEnabled && tablet.Find("Frame/Screen/Home/Help").gameObject.activeInHierarchy,
                "help replaces the mod list");
            Press(list);
            syncWindow();
            Check(directory.isActiveAndEnabled && !panel.gameObject.activeInHierarchy, "LIST returns from help");

            // Slots are ordering hints. Even a second mod at slot 1 must not
            // replace the HUD entry. Use the legacy one-argument constructor.
            int[] ids = { 100, 55, 27, 12, 1, 48, 25, 77, 10, 8, 31, 6 };
            foreach (int id in ids)
            {
                object entry = Activator.CreateInstance(Read(hud, "btn").GetType(), new object[] { id });
                tabs.Add(entry);
                Call(entry, "SyncVr", true, "Additional mod " + id, false, false, 1f);
            }
            Canvas.ForceUpdateCanvases();
            var content = directory.content;
            Check(directory.verticalScrollbar.gameObject.activeInHierarchy && content.childCount == 13 && content.GetChild(0).name == "Tab_01" && content.GetChild(1).name == "Tab_01"
                && content.GetChild(12).name == "Tab_100" && content.rect.height > directory.viewport.rect.height * 2,
                "13 stable rows, numeric slot order and duplicate slots");
            Press(keys.Find("Key2").GetComponent<UnityEngine.UI.Button>());
            Check(directory.verticalNormalizedPosition < 0.99f && directory.verticalNormalizedPosition > 0.01f,
                "DOWN scrolls the directory by less than one page");
            Press(keys.Find("Key3").GetComponent<UnityEngine.UI.Button>());
            var last = (RectTransform)content.GetChild(12);
            float bottom = directory.viewport.InverseTransformPoint(last.TransformPoint(last.rect.min)).y;
            Check(Mathf.Abs(bottom - directory.viewport.rect.yMin) < 5f, "END exposes the entire last item");
            Press(last.GetComponent<UnityEngine.UI.Button>());
            Check((int)Call(tabs[0], "SyncVr", true, "Additional mod 100", false, false, 1f) == 1,
                "last directory item requests its window");
            Press(keys.Find("Key0").GetComponent<UnityEngine.UI.Button>());
            Press(keys.Find("Key2").GetComponent<UnityEngine.UI.Button>());
            float position = directory.verticalNormalizedPosition;
            var hudRow = content.GetChild(0).GetComponent<UnityEngine.UI.Button>();
            // Restore a nonzero scroll position after opening a visible mod.
            var other = content.Find("Tab_27").GetComponent<UnityEngine.UI.Button>();
            Press(other);
            Call(tabs[2], "SyncVr", true, "Additional mod 27", true, true, 1f);
            var tempWindow = Activator.CreateInstance(Read(hud, "win").GetType(), new object[] { 0x100027, "Additional mod 27" });
            try
            {
                Set(tempWindow, "Open", true);
                GUI.WindowFunction empty = id => { };
                Call(tempWindow, "SyncVr", empty, true, 1f, 27);
                syncWindow();
                Check(!directory.isActiveAndEnabled, "opening an entry hides the directory");
                Press(list);
                Call(tempWindow, "SyncVr", empty, true, 1f, 27);
                Canvas.ForceUpdateCanvases();
                Check(directory.isActiveAndEnabled && Mathf.Abs(position - directory.verticalNormalizedPosition) < 0.005f,
                    "LIST restores a nonzero position after opening settings");
            }
            finally { Call(tempWindow, "DestroyVr"); }
            Press(keys.Find("Key0").GetComponent<UnityEngine.UI.Button>());
            Press(hudRow);
            Call(Read(hud, "btn"), "SyncVr", true, "HUD", true, true, 1f);
            syncWindow();
            Check(panel.gameObject.activeInHierarchy && !directory.isActiveAndEnabled, "selecting HUD restores full-width settings");
            // A different kit assembly owns a different selection token, even for slot 1.
            var state = tablet.parent.Find("State");
            Transform selection = null;
            for (int i = 0; i < state.childCount; i++)
                if (state.GetChild(i).name.StartsWith("Sel_", StringComparison.Ordinal)) selection = state.GetChild(i);
            string oldSelection = selection.name;
            selection.name = "Sel_foreign_01";
            syncWindow();
            Check(!panel.gameObject.activeInHierarchy, "same slot selected by a different DLL leaves the HUD hidden");
            selection.name = oldSelection;
            syncWindow();
            Press(list);
            syncWindow();
            Canvas.ForceUpdateCanvases();
            Check(directory.verticalNormalizedPosition > 0.99f, "LIST returns to the previous position");
            Press(keys.Find("Key2").GetComponent<UnityEngine.UI.Button>());
            Press(pages[0]);
            Press(pages[2]);
            syncWindow();
            Canvas.ForceUpdateCanvases();
            Check(Mathf.Abs(position - directory.verticalNormalizedPosition) < 0.005f, "directory position survives map round trip");
            Press(keys.Find("Key0").GetComponent<UnityEngine.UI.Button>());
            foreach (var entry in tabs) Call(entry, "DestroyVr");
            tabs.Clear();
            Check(!directory.verticalScrollbar.gameObject.activeInHierarchy && content.childCount == 1,
                "unregistering mods hides the unused scroll rail");
            Press(hudRow);
            Call(Read(hud, "btn"), "SyncVr", true, "HUD", true, true, 1f);
            syncWindow();

            object Register(int slot, string label, string title, bool enabled = true)
            {
                object b = Activator.CreateInstance(Read(hud, "btn").GetType(), new object[] { slot, title });
                tabs.Add(b);
                Call(b, "SyncVr", true, label, enabled, false, 1f);
                return b;
            }
            Register(0, "VD", "ViewDistance");
            Register(6, "ACE", "AceCamera");
            Register(7, "WW", "WutheringWinds");
            Register(8, "WT", "WutheringTides", false);
            Press(list);
            syncWindow();
            Canvas.ForceUpdateCanvases();
            Check(!directory.verticalScrollbar.gameObject.activeInHierarchy && content.rect.height <= directory.viewport.rect.height,
                "five named mods fit without a scroll bar");
            object sixth = Register(9, "LOG", "Flight Recorder");
            Canvas.ForceUpdateCanvases();
            Check(directory.verticalScrollbar.gameObject.activeInHierarchy && content.rect.height > directory.viewport.rect.height,
                "the sixth mod enables scrolling");
            Call(sixth, "SyncVr", false, "LOG", true, false, 1f);
            Check(!directory.verticalScrollbar.gameObject.activeInHierarchy, "hiding the sixth row reclaims the scroll rail");
            Press(hudRow);
            Call(Read(hud, "btn"), "SyncVr", true, "HUD", true, true, 1f);
            syncWindow();

            // Artificial terrain and example mods only. No game maps or live settings.
            string preview = Environment.GetEnvironmentVariable("SP_TABLET_PREVIEW");
            if (!string.IsNullOrEmpty(preview))
            {
                RenderTabletPreview(hud, tablet, cam, pages, syncWindow, preview, () =>
                {
                    Call(sixth, "SyncVr", true, "LOG", true, false, 1f);
                    Register(10, "NAV", "Navigation Radio");
                    Register(11, "FUEL", "Fuel Monitor");
                });
            }
        }
        finally
        {
            foreach (var tab in tabs) Call(tab, "DestroyVr");
            Call(hud, "ReleaseNavigation");
            route.Clear();
            Call(hud, "FocusWaypoint", -1);
            Set(hud, "metresPerPixel", 0f);
            Set(hud, "hmdView", wasHmd);
            Set(hud, "saveAt", savedDirty);
            Set(head, "MapRange", savedRange);
            Set(head, "MapHeadingUp", savedUp);
        }
    }

    static void RenderTabletPreview(FlightHud hud, Transform tablet, Camera cam, UnityEngine.UI.Button[] pages, Action syncWindow, string dir, Action addMods)
    {
        var data = new TerrainData { heightmapResolution = 257, size = new Vector3(36000, 3000, 36000) };
        var grid = new float[257, 257];
        for (int y = 0; y < 257; y++)
        for (int x = 0; x < 257; x++)
        {
            float u = (x - 128) / 128f, v = (y - 128) / 128f;
            float n = Mathf.PerlinNoise(x * 0.038f, y * 0.038f) + 0.37f * Mathf.PerlinNoise(x * 0.108f, y * 0.108f);
            float d = Mathf.Min(new Vector2(u + 0.28f, v * 0.74f).magnitude,
                new Vector2(u - 0.39f, v * 1.42f - 0.25f).magnitude + 0.13f);
            grid[y, x] = Mathf.Clamp01(0.49f + n * 0.42f - d * 1.08f);
        }
        data.SetHeights(0, 0, grid);
        var tile = Terrain.CreateTerrainGameObject(data);
        tile.transform.position = new Vector3(-18000, -1190, -18000);
        var chart = Activator.CreateInstance(typeof(FlightHud).GetNestedType("TerrainChart", BindingFlags.NonPublic), new object[] { 768, true });
        var target = RenderTexture.GetTemporary(1560, 1160, 24);
        var old = RenderTexture.active;
        var copy = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        var oldPos = cam.transform.position;
        var oldRot = cam.transform.rotation;
        try
        {
            for (int i = 0; i < 48; i++) Call(chart, "Tick", Vector2.zero, 13000f, Vector3.zero, (float?)0f, i / 60f);
            Set(hud, "worldChart", chart);
            Set(hud, "heading", 34f);
            Set(hud, "alt", 1280f);
            Set(hud, "gsH", 155f);
            Set(Read(hud, "hmd"), "MapRange", 10f);
            Set(Read(hud, "hmd"), "MapHeadingUp", false);
            Set(hud, "metresPerPixel", 46f);
            Set(hud, "worldCenter", Vector2.zero);
            var route = (FlightRoute)Read(hud, "route");
            foreach (var p in new[] { new Vector3(-9700, 800, -5820), new Vector3(-4800, 1200, 1760),
                new Vector3(3150, 1600, 5530), new Vector3(8120, 850, -1820) }) route.Add(p);
            Call(hud, "FocusWaypoint", 2);
            cam.enabled = false;
            cam.transform.SetPositionAndRotation(tablet.position - tablet.forward, tablet.rotation);
            cam.targetTexture = target;
            cam.orthographic = true;
            cam.orthographicSize = 0.164f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color32(25, 32, 37, 255);
            cam.cullingMask = 1 << tablet.Find("Frame").gameObject.layer;
            string[] shots = { "MAP", "WORLD", "MOD", "List", "Night", "NightMap", "Scroll" };
            for (int i = 0; i < shots.Length; i++)
            {
                if (i < 3) pages[i].onClick.Invoke();
                if (i == 3) tablet.Find("Frame/ScrollKeys/List").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
                if (i == 4) tablet.Find("Frame/DisplayKeys/Night").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
                if (i == 5) pages[0].onClick.Invoke();
                if (i == 6)
                {
                    pages[2].onClick.Invoke();
                    tablet.Find("Frame/DisplayKeys/Day").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
                    addMods();
                    Canvas.ForceUpdateCanvases();
                    tablet.Find("Frame/ScrollKeys/Key3").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
                    // EditMode renders immediately, without ScrollRect.LateUpdate.
                    var directory = tablet.Find("Frame/Screen/Home/Directory").GetComponent<UnityEngine.UI.ScrollRect>();
                    directory.Rebuild(UnityEngine.UI.CanvasUpdate.PostLayout);
                    Check(directory.verticalScrollbar.value < 0.01f, "preview scrollbar follows the last row");
                }
                Call(Read(hud, "btn"), "SyncVr", true, "HUD", true, true, 1f);
                syncWindow();
                Canvas.ForceUpdateCanvases();
                cam.Render();
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                copy.Apply();
                File.WriteAllBytes(Path.Combine(dir, shots[i] + ".png"), copy.EncodeToPNG());
                if (i == 1)
                {
                    Quaternion side = tablet.rotation * Quaternion.Euler(16, -38, -6);
                    cam.transform.SetPositionAndRotation(tablet.position - side * Vector3.forward, side);
                    cam.orthographicSize = 0.213f;
                    cam.Render();
                    RenderTexture.active = target;
                    copy.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    copy.Apply();
                    File.WriteAllBytes(Path.Combine(dir, "Angle.png"), copy.EncodeToPNG());
                    cam.transform.SetPositionAndRotation(tablet.position - tablet.forward, tablet.rotation);
                    cam.orthographicSize = 0.164f;
                }
            }
        }
        finally
        {
            RenderTexture.active = old;
            cam.transform.SetPositionAndRotation(oldPos, oldRot);
            cam.targetTexture = null;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.DestroyImmediate(copy);
            UnityEngine.Object.DestroyImmediate(tile);
            UnityEngine.Object.DestroyImmediate(data);
            UnityEngine.Object.DestroyImmediate((Texture2D)Read(chart, "Texture"));
            Set(hud, "worldChart", null);
        }
    }

    // Kit 1.10 VR tablet: the HUD tab and the VR profile menu.
    static void CheckHmdMenu(FlightHud hud)
    {
        var asm = typeof(FlightHud).Assembly;
        var gameUi = asm.GetType("SgModUi.GameUi", true);
        var fVr = gameUi.GetField("VrOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        var fCam = gameUi.GetField("VrCameraOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
        var camGo = new GameObject("HMD menu camera");
        object win = Read(hud, "win"), btn = Read(hud, "btn");
        FieldInfo fMenu = null;
        GameObject menuGo = null;
        try
        {
            var cam = camGo.AddComponent<Camera>();
            fVr.SetValue(null, (bool?)true);
            fCam.SetValue(null, cam);
            var draw = (GUI.WindowFunction)Delegate.CreateDelegate(typeof(GUI.WindowFunction), hud, typeof(FlightHud).GetMethod("DrawMenuWindow", Flags));
            int Tab(bool open) => (int)btn.GetType().GetMethod("SyncVr").Invoke(btn, new object[] { true, "HUD", true, open, 1f });
            void Window() => win.GetType().GetMethod("SyncVr").Invoke(win, new object[] { draw, true, 1f, 1 });

            Check(Tab(false) == 0, "HUD tab joins the VR tablet");
            var root = GameObject.Find("SgModUi_VrTabletRoot");
            Transform tablet = root != null ? root.transform.Find("SgModUi_VrTablet") : null;
            Transform tab = tablet != null ? tablet.Find("Frame/Screen/Home/Directory/Viewport/Content/Tab_01") : null;
            Check(tab != null, "Tab_01 (FlightHUD slot) on the tablet");
            win.GetType().GetField("Open").SetValue(win, true);
            Window();
            Window();
            Transform canvas = tablet.Find("SgModUi_VrWin_464855");
            Check(canvas != null && canvas.GetComponent<Canvas>() != null, "FlightHUD menu on the tablet screen");
            Check((int)Read(hud, "menuTab") == 2, "VR menu edits the VR profile");
            var texts = canvas.GetComponentsInChildren<UnityEngine.UI.Text>(true);
            bool fov = false, distance = false, behind = false, title = false;
            foreach (var t in texts)
            {
                if (t.text.StartsWith("HUD area")) fov = true;
                if (t.text.StartsWith("Distance")) distance = true;
                if (t.text.Contains("Lines behind the aircraft")) behind = true;
                if (t.text.Contains("Show HUD in the VR headset")) title = true;
            }
            var profile = Read(hud, "hmd");
            float oldRange = (float)Read(profile, "MapRange");
            bool oldHeading = (bool)Read(profile, "MapHeadingUp");
            Set(profile, "MapRange", 10f);
            Window();
            foreach (var b in canvas.GetComponentsInChildren<UnityEngine.UI.Button>(false))
            {
                var text = b.GetComponentInChildren<UnityEngine.UI.Text>();
                if (text != null && (text.text == "Range +" || text.text == (oldHeading ? "Heading up" : "North up"))) b.onClick.Invoke();
            }
            Window();
            Check((float)Read(profile, "MapRange") == 20f && (bool)Read(profile, "MapHeadingUp") != oldHeading,
                "pinned VR range and orientation control the headset map");
            Set(profile, "MapRange", oldRange);
            Set(profile, "MapHeadingUp", oldHeading);
            float oldFov = (float)Read(profile, "HmdFov"), oldDepth = (float)Read(profile, "HmdDistance");
            // Layout fold holds the VR sliders; open it and rebuild.
            if (!fov)
            {
                typeof(FlightHud).GetField("foldLayout", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, true);
                Window();
                Window();
                foreach (var t in canvas.GetComponentsInChildren<UnityEngine.UI.Text>(true))
                {
                    if (t.text.StartsWith("HUD area")) fov = true;
                    if (t.text.StartsWith("Distance")) distance = true;
                }
                typeof(FlightHud).GetField("foldLayout", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, false);
            }
            Check((float)Read(profile, "HmdFov") == oldFov && (float)Read(profile, "HmdDistance") == oldDepth,
                "expanding Layout preserves HMD field of view and focus");
            Check(title && fov && distance && !behind, "VR menu: headset toggle, HUD area and distance sliders, no flat-only depth option");

            var frameRt = tablet.Find("Frame").GetComponent<RectTransform>();
            Check(Mathf.Abs(frameRt.rect.height - 628f) < 0.5f && Mathf.Abs(canvas.GetComponent<RectTransform>().rect.height - 522f) < 0.5f,
                "landscape frame with 522 px of settings height");

            CheckTabletNavigation(hud, cam, tablet, Window);

            // Hidden in flight: the MOD TABLET button shows only above the open VR menu (B button ring).
            var shared = asm.GetType("SgModUi.VrTabletShared", true);
            fMenu = shared.GetField("FlightMenuOverrideForTests", BindingFlags.Static | BindingFlags.NonPublic);
            var fCloses = shared.GetField("FlightMenuClosesForTests", BindingFlags.Static | BindingFlags.NonPublic);
            fCloses.SetValue(null, 0);
            menuGo = new GameObject("Fake VR menu");
            menuGo.transform.SetPositionAndRotation(new Vector3(0.12f, -0.3f, 0.45f), Quaternion.Euler(12f, -20f, 3f));
            var menuCanvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            menuCanvasGo.transform.SetParent(menuGo.transform, false);
            menuCanvasGo.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            menuCanvasGo.transform.localScale = Vector3.one * 0.0002f;
            var ringGo = new GameObject("Ring", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            ringGo.transform.SetParent(menuCanvasGo.transform, false);
            ringGo.GetComponent<RectTransform>().sizeDelta = new Vector2(1000f, 1000f);
            ringGo.AddComponent<UnityEngine.UI.Button>();
            var decoration = new GameObject("Oversized background", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            decoration.transform.SetParent(menuCanvasGo.transform, false);
            decoration.GetComponent<RectTransform>().sizeDelta = new Vector2(2000f, 2400f);
            Transform menuOpen = null;
            fMenu.SetValue(null, (Func<Transform>)(() => menuOpen));
            Transform pill = root.transform.Find("Pill"), dock = root.transform.Find("Dock");
            tablet.Find("Frame/Header/BtnHide").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Tab(true);
            Check(!tablet.gameObject.activeSelf && pill != null && !pill.gameObject.activeSelf, "hidden in flight: no MOD TABLET button while the VR menu is closed");
            menuOpen = menuGo.transform;
            Tab(true);
            Vector3 expect = menuCanvasGo.transform.TransformPoint(new Vector3(0f, 500f, 0f)) + menuCanvasGo.transform.up * (0.008f + 28f * 0.0006f);
            Check(pill.gameObject.activeSelf && (pill.position - expect).magnitude < 0.001f &&
                Quaternion.Angle(pill.rotation, menuCanvasGo.transform.rotation) < 0.05f,
                "MOD TABLET button just above the open VR menu ring, facing the same way (off by " + (pill.position - expect).magnitude.ToString("0.0000") + " m)");
            pill.Find("BtnShow").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Check(tablet.gameObject.activeSelf && !pill.gameObject.activeSelf && (int)fCloses.GetValue(null) == 1 &&
                (tablet.localPosition - dock.localPosition).sqrMagnitude < 1e-8f,
                "the button brings the tablet back at the dock and closes the VR menu");
        }
        finally
        {
            try
            {
                win.GetType().GetMethod("DestroyVr").Invoke(win, null);
                btn.GetType().GetMethod("DestroyVr").Invoke(btn, null);
            }
            finally
            {
                win.GetType().GetField("Open").SetValue(win, false);
                fVr.SetValue(null, null);
                fCam.SetValue(null, null);
                if (fMenu != null) fMenu.SetValue(null, null);
                if (menuGo != null) UnityEngine.Object.DestroyImmediate(menuGo);
                Set(hud, "menuTab", 0);
                UnityEngine.Object.DestroyImmediate(camGo);
            }
        }
        Check(GameObject.Find("SgModUi_VrTabletRoot") == null, "VR tablet torn down");
    }
}
