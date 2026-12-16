using System;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

public static partial class FlightHudTests
{
    static void CheckMarkers(FlightHud hud, Camera camera)
    {
        var type = typeof(FlightHudMarkerFixture);
        object outside = Read(hud, "external");
        Check((bool)Read(outside, "KeepMarkers"), "markers default on for older configs");
        Set(outside, "KeepMarkers", false);
        Call(hud, "SaveConfig");
        Call(hud, "LoadConfig");
        outside = Read(hud, "external");
        Check(!(bool)Read(outside, "KeepMarkers") && (bool)Read(Read(hud, "cockpit"), "KeepMarkers"),
            "marker setting saved per view");
        Set(hud, "pUiHidden", type.GetProperty("Hidden"));
        Set(hud, "pAnyDialogs", type.GetProperty("Dialog"));
        Set(hud, "mainCam", camera);
        Set(hud, "cockpitT", hud.transform);
        Set(hud, "haveData", true);
        bool Show() => (bool)Call(hud, "ShowStockMarkers");
        FlightHudMarkerFixture.Hidden = true;
        Check(!Show(), "marker opt-out");
        Set(outside, "KeepMarkers", true);
        Check(Show(), "hidden UI permits stock markers");
        Set(outside, "HideWithUi", true);
        Check(!Show(), "hide with UI takes priority");
        Set(outside, "HideWithUi", false);
        FlightHudMarkerFixture.Dialog = true;
        Check(!Show(), "no markers over dialogs");
        FlightHudMarkerFixture.Dialog = false;
        Set(Read(hud, "common"), "HudOn", false);
        Check(!Show(), "HUD switch suppresses markers");
        Set(Read(hud, "common"), "HudOn", true);

        var root = new GameObject("Stock UI");
        var old = RenderTexture.active;
        var surface = RenderTexture.GetTemporary(160, 80, 0);
        var capture = new Texture2D(160, 80, TextureFormat.RGB24, false);
        try
        {
            var ui = root.AddComponent<Camera>();
            ui.enabled = false;
            ui.targetTexture = surface;
            ui.orthographic = true;
            ui.orthographicSize = 40;
            ui.aspect = 2;
            var control = root.AddComponent<FlightHudMarkerFixture>();
            control._uiCamera = ui;
            control._targetBoxes.Add(control);
            FlightHudMarkerFixture Widget(float x)
            {
                var go = new GameObject("Widget");
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = new Vector3(x - 80, 0, 2);
                var w = go.AddComponent<FlightHudMarkerFixture>();
                for (int i = 0; i < 4; i++)
                {
                    w.geometry.verts.buffer[i] = new Vector3(i < 2 ? -6 : 6, i == 0 || i == 3 ? -6 : 6, 0);
                    w.geometry.cols.buffer[i] = Color.green;
                }
                return w;
            }
            control._sprite = Widget(20);
            var name = Widget(60);
            control._nameLabel = name;
            control._distanceLabel = Widget(100);
            control._gunAimReticle = Widget(140);
            object mirror = Activator.CreateInstance(typeof(FlightHud).GetNestedType("StockMarkers", BindingFlags.NonPublic),
                new object[] { type, type, type, type });
            Set(mirror, "owner", control);
            Set(mirror, "predictor", control);
            Set(hud, "stockMarkers", mirror);
            Set(hud, "W", 160f);
            Set(hud, "H", 80f);
            int Mask()
            {
                RenderTexture.active = surface;
                GL.Clear(true, true, Color.black);
                Call(hud, "DrawStockMarkers");
                capture.ReadPixels(new Rect(0, 0, 160, 80), 0, 0);
                capture.Apply();
                int mask = 0;
                for (int i = 0; i < 4; i++)
                    if (capture.GetPixel(20 + i * 40, 40).g > 0.8f) mask |= 1 << i;
                return mask;
            }
            Check(Mask() == 15 && !ui.enabled, "box, name, range and lead drawn with UI camera still off");
            name.gameObject.SetActive(false);
            control._distanceLabel.enabled = false;
            Check(Mask() == 9, "inactive labels stay hidden");
            name.gameObject.SetActive(true);
            name.isVisible = false;
            control._gunAimReticle.enabled = false;
            Check(Mask() == 1, "invisible name and disabled lead stay hidden");
            control._offscreenArrowSprite = Widget(60);
            control._offscreenLabel = Widget(100);
            Check(Mask() == 7, "stock off-screen arrow and its label");
            control._offscreenArrowSprite.enabled = control._offscreenLabel.enabled = false;
            var counts = new object[] { 0L, 0L };
            void Add(string typeName, int count, bool armed)
            {
                var fixture = Widget(0);
                fixture._modifier = fixture;
                fixture.CountermeasureType = typeName;
                fixture.IsArmed = armed;
                fixture.Ammo = count;
                control._countermeasureDispensers.Add(fixture);
            }
            Call(mirror, "Counts", counts);
            Check((long)counts[0] == -1 && (long)counts[1] == -1, "no dispenser rows when absent");
            Add("Flares", 3, true);
            Add("Flares", 7, true);
            Add("Chaff", 0, true);
            Add("Chaff", 32, false);
            Call(mirror, "Counts", counts);
            Check((long)counts[0] == 10 && (long)counts[1] == 0, "separate active counts including empty chaff");
            var labels = (System.Collections.IList)Read(hud, "lbls");
            labels.Clear();
            Set(hud, "W", 1920f);
            Set(hud, "H", 1080f);
            var mode = Jundroo.SimplePlanes.ModTools.Interfaces.Targeting.TargetingSystemMode.AirToAir;
            var group = new Group("MSL", mode, 4);
            Call(hud, "BuildWeaponPanel", mode, new[] { group }, group, Color.green);
            Check(labels.Count == 6 && (string)Read(labels[0], "S") == "MSL" &&
                (string)Read(labels[2], "S") == "FLR" && (string)Read(labels[3], "S") == "10" &&
                (string)Read(labels[4], "S") == "CHAFF" && (string)Read(labels[5], "S") == "0",
                "countermeasures below existing weapon rows");
            Set(hud, "W", 160f);
            Set(hud, "H", 80f);
            ui.enabled = true;
            Check(Mask() == 0, "no duplicates with active UI camera");
            ui.enabled = false;
            FlightHudMarkerFixture.Hidden = false;
            Check(Mask() == 0, "F9 restore leaves no residual overlay");
            FlightHudMarkerFixture.Hidden = true;
            control._targetBoxes.Clear();
            control._gunAimReticle.enabled = true;
            Check(Mask() == 8, "live list update and second UI hide");

            // Both stock messages reuse a single label. Swap its geometry without replacing the widget.
            var warning = Widget(60);
            control._lockWarning = warning;
            Check(Mask() == 10, "F9 warning beside lead without target boxes");
            Set(hud, "guiScript", control);
            control._uiCamera = null;
            Check(Mask() == 2 && !ui.enabled, "warning uses the disabled GUI camera without a box or lead camera");
            for (int i = 0; i < 4; i++) warning.geometry.verts.buffer[i] += Vector3.right * 40f;
            Check(Mask() == 4, "changed lock label geometry replaces the previous message");
            warning.gameObject.SetActive(false);
            Check(Mask() == 0, "cleared lock message disappears immediately");
            warning.gameObject.SetActive(true);
            warning.isVisible = false;
            Check(Mask() == 0, "hidden warning widget is skipped");
            warning.isVisible = true;
            ui.enabled = true;
            Check(Mask() == 0, "no duplicate warning while GUI camera is enabled");
            ui.enabled = false;
            FlightHudMarkerFixture.Hidden = false;
            Check(Mask() == 0, "F9 restore removes mirrored warning");
            FlightHudMarkerFixture.Hidden = true;
            Set(outside, "KeepMarkers", false);
            Check(Mask() == 0, "marker opt-out also hides warning");
            Set(outside, "KeepMarkers", true);
            Check(Mask() == 4 && warning.isActiveAndEnabled && !ui.enabled, "warning returns without changing stock UI");
            control._uiCamera = ui;
            control._lockWarning = null;
            Check(Mask() == 8, "other markers survive missing warning widget");
            var dial = Widget(80);
            dial.transform.localRotation = Quaternion.Euler(0, 0, 35f);
            var side = Widget(64);
            Set(hud, "panel", control);
            Set(hud, "panelCamera", ui);
            Set(hud, "compass", dial.transform);
            Set(hud, "panelWidgets", new Component[] { dial, side });
            Set(hud, "corners", type.GetProperty("worldCorners"));
            Set(hud, "widgetVisible", type.GetProperty("isVisible"));
            Set(hud, "hasVertices", type.GetProperty("hasVertices"));
            var lines = (System.Collections.IList)Read(hud, "topSegs");
            lines.Clear();
            Call(hud, "Line", new Vector2(30, 40), new Vector2(120, 40), 1f, Color.green, true);
            var far = (System.Collections.IList)Read(hud, "farSegs");
            int uncut = far.Count;
            Call(hud, "ClipInstruments");
            Check(far.Count == uncut, "no instrument mask in screenshot mode");
            FlightHudMarkerFixture.Hidden = false;
            ui.enabled = true;
            Call(hud, "ClipInstruments");
            Check(Mathf.Abs((float)Read(hud, "ballRadius") - 6f) < 0.01f &&
                (bool)Call(hud, "IntersectsPanel", new Vector2(64, 40), 0f), "rotated navball and side widget bounds");
            side.transform.localPosition += Vector3.down * 25f;
            Call(hud, "ClipInstruments");
            Check(!(bool)Call(hud, "IntersectsPanel", new Vector2(64, 40), 0f) &&
                (bool)Call(hud, "IntersectsPanel", new Vector2(64, 15), 0f), "mask follows moving instruments");
            far.Clear();
        }
        finally
        {
            FlightHudMarkerFixture.Hidden = false;
            RenderTexture.active = old;
            Object.DestroyImmediate(root);
            RenderTexture.ReleaseTemporary(surface);
            Object.DestroyImmediate(capture);
            Object.DestroyImmediate((Material)Read(hud, "markerMaterial"));
            Set(hud, "markerMaterial", null);
            Set(hud, "stockMarkers", null);
            Set(hud, "W", 1920f);
            Set(hud, "H", 1080f);
        }
    }
}
