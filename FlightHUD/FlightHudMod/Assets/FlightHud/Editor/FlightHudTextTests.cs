// 1.23 flat text renderer: glyph quads in the OnGUI layer and depth-tested far labels in the camera layer.
using System;
using System.Collections;
using UnityEngine;

public static partial class FlightHudTests
{
    static void CheckFlatText(FlightHud hud)
    {
        var labels = (IList)Read(hud, "lbls");
        object common = Read(hud, "common");
        Set(hud, "hmdView", false);
        Set(hud, "cockpitView", false);
        Set(hud, "mapVisible", false);
        Set(hud, "fadeActive", false);
        Set(common, "ClassicText", false);

        // classictext round trip (common setting, default off)
        Set(common, "ClassicText", true);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        common = Read(hud, "common");
        Check((bool)Read(common, "ClassicText"), "classictext saved and loaded");
        Set(common, "ClassicText", false);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        common = Read(hud, "common");
        Check(!(bool)Read(common, "ClassicText"), "1.23 text renderer is the default");

        const int w = 640, h = 360;
        var surface = RenderTexture.GetTemporary(w, h, 0);
        var capture = new Texture2D(w, h, TextureFormat.RGB24, false);
        var old = RenderTexture.active;
        try
        {
            Set(hud, "W", (float)w);
            Set(hud, "H", (float)h);
            Set(hud, "S", 1f);
            labels.Clear();
            Call(hud, "Label", new Vector2(100f, 180f), "ALT 4250", 24, TextAnchor.MiddleLeft, Color.green, false, 0f);
            Call(hud, "Label", new Vector2(540f, 180f), "TAS 412", 24, TextAnchor.MiddleRight, Color.green, false, 0f);
            Call(hud, "Label", new Vector2(320f, 300f), "N", 24, TextAnchor.MiddleCenter, Color.green, true, 0f);
            Check(labels.Count == 3, "three labels queued");

            void Render(int farFrame)
            {
                Set(hud, "farLabelsDrawnFrame", farFrame);
                RenderTexture.active = surface;
                GL.Clear(true, true, new Color(0.5f, 0.5f, 0.5f));
                Call(hud, "DrawLabelsFlat");
                capture.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                capture.Apply();
                RenderTexture.active = old;
            }
            // Bounds of the green text and of the dark outline inside a region.
            bool Bounds(RectInt r, bool dark, out RectInt box)
            {
                int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
                for (int y = r.yMin; y < r.yMax; y++)
                    for (int x = r.xMin; x < r.xMax; x++)
                    {
                        Color c = capture.GetPixel(x, y);
                        bool hit = dark ? c.r < 0.25f && c.g < 0.25f && c.b < 0.25f : c.g > 0.75f && c.r < 0.4f;
                        if (!hit) continue;
                        x0 = Mathf.Min(x0, x); y0 = Mathf.Min(y0, y); x1 = Mathf.Max(x1, x); y1 = Mathf.Max(y1, y);
                    }
                box = x0 <= x1 ? new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1) : new RectInt();
                return x0 <= x1;
            }

            Render(-1);
            RectInt left, right, north, outline;
            Check(Bounds(new RectInt(60, 140, 240, 80), false, out left) && left.xMin >= 99 && left.xMin <= 104 &&
                Mathf.Abs(left.center.y - 180f) <= 4f && left.width > 60, "MiddleLeft text starts at its anchor and centers on it (" + left + ")");
            Check(Bounds(new RectInt(340, 140, 240, 80), false, out right) && right.xMax >= 536 && right.xMax <= 541 &&
                Mathf.Abs(right.center.y - 180f) <= 4f, "MiddleRight text ends at its anchor (" + right + ")");
            Check(Bounds(new RectInt(280, 260, 80, 80), false, out north) && Mathf.Abs(north.center.x - 320f) <= 2f &&
                Mathf.Abs(north.center.y - 300f) <= 4f, "MiddleCenter text centers on its anchor (" + north + ")");
            Check(Bounds(new RectInt(60, 140, 240, 80), true, out outline) && outline.xMin < left.xMin && outline.xMax > left.xMax,
                "dark outline around the text");
            Render(Time.frameCount);
            RectInt none;
            Check(!Bounds(new RectInt(280, 260, 80, 80), false, out none) && Bounds(new RectInt(60, 140, 240, 80), false, out left),
                "far labels already drawn in the camera layer are not drawn again on screen");
        }
        finally
        {
            RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(surface);
            UnityEngine.Object.DestroyImmediate(capture);
        }

        CheckFarTextDepth(hud);
        labels.Clear();
        Set(hud, "farLabelsDrawnFrame", -1);
    }

    // Far labels in the camera layer are cut only where nearer geometry (the aircraft) covers them.
    static void CheckFarTextDepth(FlightHud hud)
    {
        const int size = 256;
        var labels = (IList)Read(hud, "lbls");
        var camGo = new GameObject("Far text camera");
        var wall = GameObject.CreatePrimitive(PrimitiveType.Quad);
        var target = new RenderTexture(size, size, 24);
        var wallMat = new Material(Shader.Find("Unlit/Color")) { color = Color.blue };
        var capture = new Texture2D(size, size, TextureFormat.RGB24, false);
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
            cam.farClipPlane = 1000f;
            camGo.transform.SetPositionAndRotation(new Vector3(0f, 50f, 0f), Quaternion.Euler(0f, 20f, 0f));
            // The wall covers only the left half of the view, 3 m away.
            wall.transform.rotation = camGo.transform.rotation;
            wall.transform.position = camGo.transform.position + camGo.transform.forward * 3f - camGo.transform.right * 2.5f;
            wall.transform.localScale = new Vector3(5f, 6f, 1f);
            wall.GetComponent<Renderer>().sharedMaterial = wallMat;

            Set(hud, "W", (float)size);
            Set(hud, "H", (float)size);
            Set(hud, "S", 1f);
            labels.Clear();
            Call(hud, "Label", new Vector2(128f, 128f), "WWWWWWWW", 28, TextAnchor.MiddleCenter, Color.green, true, 0f);
            float depth = 10f;
            hook = c => { if (c == cam) Call(hud, "DrawCameraLabels", c, depth); };
            Camera.onPostRender += hook;

            int Green(int x0, int x1)
            {
                int n = 0;
                for (int y = 110; y < 146; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        Color c = capture.GetPixel(x, y);
                        if (c.g > 0.6f && c.b < 0.4f) n++;
                    }
                return n;
            }
            void Shot()
            {
                cam.Render();
                var old = RenderTexture.active;
                RenderTexture.active = target;
                capture.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                capture.Apply();
                RenderTexture.active = old;
            }

            Shot();
            int behindLeft = Green(60, 124), behindRight = Green(132, 196);
            depth = 1.5f;
            Shot();
            int frontLeft = Green(60, 124), frontRight = Green(132, 196);
            Check(behindRight > 40 && behindLeft == 0, "far text behind the wall is hidden only where the wall is (" + behindLeft + " / " + behindRight + " px)");
            Check(frontLeft > 40 && frontRight > 40, "the same text in front of the wall is whole (" + frontLeft + " / " + frontRight + " px)");
        }
        finally
        {
            if (hook != null) Camera.onPostRender -= hook;
            UnityEngine.Object.DestroyImmediate(camGo);
            UnityEngine.Object.DestroyImmediate(wall);
            UnityEngine.Object.DestroyImmediate(wallMat);
            UnityEngine.Object.DestroyImmediate(capture);
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
