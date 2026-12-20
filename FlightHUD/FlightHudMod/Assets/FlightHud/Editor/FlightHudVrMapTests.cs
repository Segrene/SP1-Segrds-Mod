// Runways on moving ships (USS Beast) and the VR minimap pointer.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

public static partial class FlightHudTests
{
    static void SetStatic(string key, object value) =>
        typeof(FlightHud).GetField(key, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).SetValue(null, value);

    static void CheckMovingRunways(FlightHud hud)
    {
        var airports = (IList)Read(hud, "airports");
        var airportType = typeof(FlightHud).GetNestedType("Airport", BindingFlags.NonPublic);
        MethodInfo anchor = typeof(FlightHud).GetMethod("AnchorSite", Flags);
        var ship = new GameObject("Test carrier");
        var other = new GameObject("Test destroyer");
        try
        {
            // The game's USS Beast catapult start: the location and the ships it repositions (resources.assets, SP1 1.12).
            var site = new Vector3(10134.15f, 30.72898f, 8998.243f);
            var siteRot = new Vector3(0.2512384f, 9.122328E-05f, 0.0007561248f);
            var objects = new object[]
            {
                new { Id = "CarrierLarge", Position = new Vector3(10128.9f, 1.7f, 8916.437f), Rotation = Vector3.zero },
                new { Id = "Destroyer1", Position = new Vector3(10648.8f, -1.886185f, 8877.377f), Rotation = Vector3.zero },
                new { Id = "Destroyer2", Position = new Vector3(9609f, -1.893539f, 8877.376f), Rotation = Vector3.zero },
            };
            ship.transform.SetPositionAndRotation(new Vector3(10128.9f, 1.7f, 8916.437f), Quaternion.identity);
            other.transform.position = new Vector3(10648.8f, -1.886185f, 8877.377f);
            string asked = null;
            SetStatic("DynamicTransformForTests", new Func<string, Transform>(id =>
            {
                asked = id;
                return id == "CarrierLarge" ? ship.transform : id == "Destroyer1" ? other.transform : null;
            }));

            object Anchor(IEnumerable list, Vector3 pos, Vector3 rot)
            {
                object a = Activator.CreateInstance(airportType);
                Set(a, "Position", new Vector2(pos.x, pos.z));
                Set(a, "Heading", rot.y);
                Set(a, "Name", "USS BEAST");
                var args = new object[] { list, pos, rot, a };
                anchor.Invoke(hud, args);
                return args[3];
            }
            Vector2 Pos(int i) => (Vector2)Read(airports[i], "Position");
            float Heading(int i) => (float)Read(airports[i], "Heading");
            bool Hidden(int i) => (bool)Read(airports[i], "Hidden");

            airports.Clear();
            airports.Add(Anchor(objects, site, siteRot));
            Check(asked == "CarrierLarge" && ReferenceEquals(Read(airports[0], "Anchor"), ship.transform),
                "catapult runway rides the carrier, not the destroyers");
            Call(hud, "TrackAirports");
            Check((Pos(0) - new Vector2(site.x, site.z)).magnitude < 0.01f && Mathf.Abs(Mathf.DeltaAngle(Heading(0), 0f)) < 0.1f && !Hidden(0),
                "carrier at its saved pose: runway at the saved start location");

            // Under way: 8 m/s north for ten minutes.
            ship.transform.position += new Vector3(0f, 0f, 4800f);
            Call(hud, "TrackAirports");
            Check((Pos(0) - new Vector2(site.x, site.z + 4800f)).magnitude < 0.01f, "runway follows the carrier every frame (4.8 km)");

            // Pushed off its course by a large force: shoved sideways, turned and heeled. No path prediction, only the real pose.
            ship.transform.SetPositionAndRotation(new Vector3(9000f, -0.5f, 15000f), Quaternion.Euler(4f, -63f, 9f));
            Call(hud, "TrackAirports");
            Vector3 local = Quaternion.Inverse(Quaternion.identity) * (site - new Vector3(10128.9f, 1.7f, 8916.437f));
            Vector3 expected = ship.transform.position + ship.transform.rotation * local;
            Vector3 fwd = ship.transform.rotation * (Quaternion.Euler(siteRot) * Vector3.forward);
            float expectedHeading = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            Check((Pos(0) - new Vector2(expected.x, expected.z)).magnitude < 0.01f && Mathf.Abs(Mathf.DeltaAngle(Heading(0), expectedHeading)) < 0.1f &&
                Mathf.Abs(Mathf.DeltaAngle(Heading(0), -63f)) < 1f,
                "carrier knocked off its course: runway keeps its place and heading on the deck (" + Heading(0).ToString("0.0") + " deg)");

            ship.SetActive(false);
            Call(hud, "TrackAirports");
            Check(Hidden(0), "sunk carrier (inactive): runway hidden");
            ship.SetActive(true);
            Call(hud, "TrackAirports");
            Check(!Hidden(0), "carrier back: runway shown again");

            // Runway drawing uses the tracked place.
            Set(hud, "W", 600f);
            Set(hud, "H", 600f);
            Set(hud, "S", 2f);
            Set(hud, "heading", 0f);
            Set(hud, "cockpitT", hud.transform);
            Call(hud, "LayoutMap", new Vector2(expected.x, expected.z - 500f));
            var labels = (IList)Read(hud, "lbls");
            var segments = (IList)Read(hud, "topSegs");
            labels.Clear();
            segments.Clear();
            Call(hud, "DrawAirports");
            Check(labels.Count == 1 && (string)Read(labels[0], "S") == "USS BEAST" && segments.Count == 2, "moving runway drawn on the minimap");
            ship.SetActive(false);
            Call(hud, "TrackAirports");
            labels.Clear();
            segments.Clear();
            Call(hud, "DrawAirports");
            Check(labels.Count == 0 && segments.Count == 0, "hidden runway not drawn");
            ship.SetActive(true);

            Set(hud, "nextMapStarts", 1e9f);
            UnityEngine.Object.DestroyImmediate(ship);
            ship = null;
            Call(hud, "TrackAirports");
            Check(Hidden(0) && (float)Read(hud, "nextMapStarts") < 1e8f, "carrier destroyed: runway hidden, start list read again soon");

            // Not on a ship: no dynamic objects, or none close to the start location.
            airports.Clear();
            object plain = Anchor(null, new Vector3(100f, 10f, 200f), new Vector3(0f, 90f, 0f));
            Check(Read(plain, "Anchor") == null && !(bool)Read(plain, "Hidden"), "runway without moving objects stays fixed");
            var far = new object[] { new { Id = "Destroyer1", Position = new Vector3(400f, 0f, 200f), Rotation = Vector3.zero } };
            asked = null;
            object distant = Anchor(far, new Vector3(100f, 10f, 200f), Vector3.zero);
            Check(Read(distant, "Anchor") == null && asked == null, "ships farther than 200 m are not the runway's ship");
            var missing = new object[] { new { Id = "CarrierLarge", Position = new Vector3(110f, 2f, 160f), Rotation = Vector3.zero } };
            SetStatic("DynamicTransformForTests", new Func<string, Transform>(id => null));
            object gone = Anchor(missing, new Vector3(100f, 30f, 200f), Vector3.zero);
            Check(Read(gone, "Anchor") == null && (bool)Read(gone, "Hidden"), "listed ship missing from the scene: runway hidden");
        }
        finally
        {
            SetStatic("DynamicTransformForTests", null);
            airports.Clear();
            ((IList)Read(hud, "lbls")).Clear();
            ((IList)Read(hud, "topSegs")).Clear();
            if (ship != null) UnityEngine.Object.DestroyImmediate(ship);
            UnityEngine.Object.DestroyImmediate(other);
        }
    }

    // A free hand's pointer ray meets the HUD plane at the range bar: cursor, highlighted cell, trigger press sets the range.
    static void CheckHmdMapPointer(FlightHud hud)
    {
        var headGo = new GameObject("HMD map pointer head");
        var pointers = new ArrayList();
        Type pointerType = typeof(FlightHud).GetNestedType("VrPointer", BindingFlags.NonPublic);
        try
        {
            headGo.transform.SetPositionAndRotation(new Vector3(40f, 900f, -12f), Quaternion.Euler(-8f, 128f, 6f));
            Transform head = headGo.transform;
            Call(hud, "EnsureHmdProjection", head, 70f);
            var proj = (Camera)Read(hud, "hmdProj");
            Set(hud, "W", (float)proj.pixelWidth);
            Set(hud, "H", (float)proj.pixelHeight);
            Set(hud, "S", 1.5f);
            Set(hud, "hmdView", true);
            Set(hud, "cockpitView", true);
            Set(hud, "hmdDepth", 20f);
            Set(hud, "worldOpen", false);
            object profile = Read(hud, "hmd");
            Set(profile, "Minimap", true);
            Set(profile, "MapRange", 10f);
            Call(hud, "LayoutMap", Vector2.zero);
            Set(hud, "mapVisible", true);
            float W = proj.pixelWidth, H = proj.pixelHeight;

            Check((int)Prop(hud, "RangeCellCount") == 7, "VR range bar has the seven range cells (no mouse-only W)");
            Rect bar = (Rect)Call(hud, "RangeBar");
            Rect last = (Rect)Call(hud, "RangeCell", 6);
            Check(Mathf.Abs(last.xMax - bar.xMax) < 0.01f, "VR range cells fill the bar");

            Vector3 OnPlane(Vector2 gui)
            {
                float sy = Mathf.Tan(35f * Mathf.Deg2Rad) * 20f, sx = sy * proj.aspect;
                var local = new Vector3((gui.x / W * 2f - 1f) * sx, ((H - gui.y) / H * 2f - 1f) * sy, 20f);
                return head.TransformPoint(local);
            }
            Vector3 hand = head.TransformPoint(new Vector3(0.22f, -0.38f, 0.32f));
            object Aim(Vector2 gui, bool pressed, bool busy = false, bool onUi = false, int side = 1)
            {
                object p = Activator.CreateInstance(pointerType);
                Set(p, "Side", side);
                Set(p, "Origin", hand);
                Set(p, "Direction", (OnPlane(gui) - hand).normalized);
                Set(p, "Pressed", pressed);
                Set(p, "Busy", busy);
                Set(p, "OnGameUi", onUi);
                return p;
            }
            SetStatic("VrPointersForTests", pointers);
            var top = (IList)Read(hud, "topSegs");
            int Hover() => (int)Read(hud, "vrMapHover");
            bool Cursor() => (bool)Read(hud, "vrMapCursor");
            float Range() => (float)Read(profile, "MapRange");
            void Frame(object p)
            {
                pointers.Clear();
                pointers.Add(p);
                top.Clear();
                Call(hud, "VrMapPointer", head);
            }

            Rect cell20 = (Rect)Call(hud, "RangeCell", 4);
            Frame(Aim(cell20.center, false));
            Check(Hover() == 4 && Cursor() && top.Count > 0 && Range() == 10f, "pointing at 20 km: cell highlighted, cursor drawn, range unchanged");
            Frame(Aim(cell20.center, true));
            int clicks = (int)Read(hud, "vrMapClicks");
            Check(Range() == 20f && clicks == 1, "trigger press on the cell sets 20 km");
            Frame(Aim(((Rect)Call(hud, "RangeCell", 1)).center, true));
            Check(Range() == 20f && (int)Read(hud, "vrMapClicks") == 1 && Hover() == 1, "held trigger dragged to another cell does not click again");
            Frame(Aim(((Rect)Call(hud, "RangeCell", 1)).center, false));
            Frame(Aim(((Rect)Call(hud, "RangeCell", 0)).center, true));
            Check(Range() == 0f, "AUTO cell");

            Vector2 mapCenter = (Vector2)Read(Read(hud, "map"), "Center");
            Frame(Aim(new Vector2(mapCenter.x, H - mapCenter.y), false));
            Check(Cursor() && Hover() == -1, "cursor over the map itself, no cell");
            Frame(Aim(new Vector2(W * 0.5f, H * 0.4f), false));
            Check(!Cursor() && Hover() == -1 && top.Count == 0, "pointing elsewhere: no cursor");
            Frame(Aim(cell20.center, false, busy: true));
            Frame(Aim(cell20.center, true, busy: true));
            Check(!Cursor() && Hover() == -1 && Range() == 0f, "hand holding the stick or throttle is ignored (trigger fires weapons)");
            Frame(Aim(cell20.center, false, onUi: true));
            Frame(Aim(cell20.center, true, onUi: true));
            Check(!Cursor() && Range() == 0f, "pointer on the tablet or kneeboard is left to the game UI");
            Frame(Aim(cell20.center, false, side: 0));
            Set(hud, "worldOpen", true);
            Frame(Aim(cell20.center, true, side: 0));
            Set(hud, "worldOpen", false);
            Check(!Cursor() && Range() == 0f, "no minimap clicks while the map is not shown");

            // The highlighted cell is drawn in white on the bar.
            Frame(Aim(cell20.center, false));
            top.Clear();
            var labels = (IList)Read(hud, "lbls");
            labels.Clear();
            Call(hud, "DrawRangeBar", new Color(0.35f, 1f, 0.45f, 0.9f));
            int white = 0;
            foreach (var seg in top)
            {
                Vector2 a = (Vector2)Read(seg, "A");
                Color c = (Color)Read(seg, "CA");
                if (c == Color.white && a.x > cell20.xMin && a.x < cell20.xMax) white++;
            }
            Check(white == 4 && labels.Count == 7 && (Color)Read(labels[4], "C") == Color.white && (string)Read(labels[4], "S") == "20",
                "pointed cell outlined and labelled in white");

            Set(hud, "hmdView", false);
            Check((int)Prop(hud, "RangeCellCount") == 8, "flat range bar keeps the World Map cell");
        }
        finally
        {
            SetStatic("VrPointersForTests", null);
            Set(hud, "hmdView", false);
            Set(hud, "cockpitView", false);
            Set(hud, "mapVisible", false);
            Set(hud, "vrMapHover", -1);
            Set(Read(hud, "hmd"), "MapRange", 10f);
            ((IList)Read(hud, "topSegs")).Clear();
            ((IList)Read(hud, "lbls")).Clear();
            UnityEngine.Object.DestroyImmediate(headGo);
        }
    }
}
