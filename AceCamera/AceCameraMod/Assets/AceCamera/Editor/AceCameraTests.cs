// AceCameraTests.cs - Editor batch unit tests for AceCameraConfig and AceCameraSolver.
// Run via: unity run "AceCamera\AceCameraMod" --editor-version 2022.3.9f1 -- -executeMethod AceCameraTests.RunAll
// C# 7.3 / Unity 2022.3.9f1.
using Assets.Game.Weapons;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public static partial class AceCameraTests
{
    static int passed;
    static int failed;
    static readonly List<string> failures = new List<string>();

    public static void RunAll()
    {
        passed = 0;
        failed = 0;
        failures.Clear();

        Run("ConfigRoundTripAndProfileIsolation", TestConfigRoundTripAndProfileIsolation);
        Run("ProfileAddRemoveRenameAndGuards", TestProfileAddRemoveRenameAndGuards);
        Run("AutoRecenterDelayShortestWrapAndPause", TestAutoRecenterDelayShortestWrapAndPause);
        Run("RigidZeroInertiaExactLock", TestRigidZeroInertiaExactLock);
        Run("SwingTwistGimbalLockFreeAtPolesAndInverted", TestSwingTwistGimbalLockFreeAtPolesAndInverted);
        Run("IndependentPitchYawAndRollInertia", TestIndependentPitchYawAndRollInertia);
        Run("AoaBlendLimitUpTo180AndSpeedFade", TestAoaBlendLimitUpTo180AndSpeedFade);
        Run("DynamicFovSpeedAndHighG", TestDynamicFovSpeedAndHighG);
        Run("TargetHoldFramingSphericalSwingAndLostTarget", TestTargetHoldFramingSphericalSwingAndLostTarget);
        Run("FloatingOriginNoSnapVsTeleportSnap", TestFloatingOriginNoSnapVsTeleportSnap);
        Run("ZeroDtReapplyIsIdempotent", TestZeroDtReapplyIsIdempotent);
        Run("ChaseIdentityMathReproducesExactPose", TestChaseIdentityMathReproducesExactPose);
        Run("LegacyProfileMigration", TestLegacyProfileMigration);
        Run("TargetKeyHoldTapHoldAndTabShiftPreservation", TestTargetKeyHoldTapHoldAndTabShiftPreservation);
        Run("RejectNonFiniteConfig", TestRejectNonFiniteConfig);
        Run("RestartKeepsSingleCamera", TestRestartKeepsSingleCamera);
        Run("ManualViewCycle", TestManualViewCycle);
        Run("HeadRecovery", TestHeadRecovery);
        Run("PadlockFrameContinuity", TestPadlockFrameContinuity);
        Run("PadlockAfterDeath", TestPadlockAfterDeath);
        Run("AirWreckMotion", TestAirWreckMotion);
        Run("PadlockCancellation", TestPadlockCancellation);
        Run("VelocityTailSlideContinuity", TestVelocityTailSlideContinuity);
        Run("ExternalWeatherMotion", TestExternalWeatherMotion);
        Run("LevelHorizon", TestLevelHorizon);
        Run("VrTabletMenu", TestVrTabletMenu);

        Debug.Log(string.Format("[AceCameraTests] finished: passed={0}, failed={1}", passed, failed));
        if (failed > 0)
        {
            foreach (string f in failures) Debug.LogError("[AceCameraTests] FAIL: " + f);
            EditorApplication.Exit(1);
        }
    }

    static void TestExternalWeatherMotion()
    {
        var pose = Quaternion.Euler(10f, 123f, -16f);
        var kick = new Vector3(0f, 20f, 0f);
        Quaternion full = AceCameraSolver.ApplyExternalMotion(pose, kick, 0f, false, false);
        Quaternion held = AceCameraSolver.ApplyExternalMotion(pose, kick, 1f, false, false);
        Quaternion look = AceCameraSolver.ApplyExternalMotion(pose, kick, 0f, true, false);
        CheckNear(Quaternion.Angle(pose, full), 3f, 0.01f, "motion capped");
        CheckNear(Quaternion.Angle(pose, held), 0.66f, 0.02f, "padlock attenuation");
        CheckNear(Quaternion.Angle(pose, look), 1.35f, 0.02f, "manual attenuation");
        Check(AceCameraSolver.ApplyExternalMotion(pose, Vector3.forward, 0f, false, true) == pose, "level horizon rejects roll");
        Check(AceCameraSolver.ApplyExternalMotion(pose, new Vector3(float.NaN, float.PositiveInfinity, 0), 0, false, false) == pose, "bad data ignored");
        Check(AceCameraSolver.ApplyExternalMotion(pose, kick, 0f, false, false) == full, "repeat callback does not integrate");
    }

    static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Debug.Log("[AceCameraTests] PASS: " + name);
        }
        catch (Exception e)
        {
            failed++;
            failures.Add(name + ": " + e.Message);
        }
    }

    static void Check(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    static void CheckNear(float actual, float expected, float tol, string msg)
    {
        if (float.IsNaN(actual) || float.IsInfinity(actual) || Mathf.Abs(actual - expected) > tol)
            throw new Exception(string.Format("{0} (expected {1}, got {2}, tol {3})", msg, expected, actual, tol));
    }

    static bool IsFinite(Vector3 v)
    {
        return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
               !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
    }

    static bool IsFinite(Quaternion q)
    {
        return !float.IsNaN(q.x) && !float.IsNaN(q.y) && !float.IsNaN(q.z) && !float.IsNaN(q.w);
    }

    static AceCameraInput MakeBaseInput(AceCameraProfile profile)
    {
        return new AceCameraInput
        {
            CraftPosition = Vector3.zero,
            FocalPosition = Vector3.zero,
            CraftRotation = Quaternion.identity,
            AirVelocity = new Vector3(0f, 0f, 150f),
            WorldVelocity = new Vector3(0f, 0f, 150f),
            Gravity = new Vector3(0f, -9.81f, 0f),
            ManualPanOffset = Vector3.zero,
            DeltaRotation = new Vector2(profile.BasePitch, 0f),
            TargetDistance = 20f,
            BaseFov = 60f,
            UserLooking = false,
            ForceRecenter = false,
            TargetHoldRequested = false,
            HasTarget = false,
            TargetPosition = Vector3.zero,
            Paused = false,
            SimDt = 0.01f,
            WallDt = 0.01f,
            Profile = profile
        };
    }

    static void TestRejectNonFiniteConfig()
    {
        var errors = new List<string>();
        AceCameraConfigIO.Parse(new[] {
            "uiscale = Infinity", "buttonpos = NaN, 0.5", "targetkeyholdtime = NaN",
            "[profile1]", "aimheight = NaN", "inertia = -Infinity", "fovsmooth = NaN",
            "basepitch = 12.5"
        }, out var common, out var profiles, out var version, errors.Add);
        Check(errors.Count == 6, "invalid numbers must be reported individually: " + errors.Count);
        Check(profiles[0].UiScale == 0f && profiles[0].ButtonPos == new Vector2(-1f, -1f), "invalid UI values");
        CheckNear(profiles[0].TargetKeyHoldTime, 0.22f, 0.001f, "invalid hold threshold");
        CheckNear(profiles[0].AimHeight, 0.75f, 0.001f, "invalid aim height");
        CheckNear(profiles[0].BasePitch, 12.5f, 0.001f, "valid line after bad values");
        var output = new AceCameraSolver().Step(MakeBaseInput(profiles[0]));
        Check(IsFinite(output.CameraPosition) && IsFinite(output.CameraRotation), "invalid camera pose");
    }

    // Simulate the reflected game types without loading SimplePlanes in the editor.
    sealed class Manager
    {
        public readonly List<Controller> Controllers = new List<Controller>();
        public Controller Chase { get; private set; }
        public Manager()
        {
            Chase = new Controller(this, true, 20f, () => null, null);
            Controllers.Add(Chase);
        }
    }

    sealed class Controller
    {
        public string Name { get; set; }
        public bool IsActive { get; set; }
        public Func<Transform> Track;
        public Vector2 Delta = Vector2.zero;
        public float Distance;
        public Controller(Manager manager, bool center, float distance, Func<Transform> track, Func<Rigidbody> body)
        {
            Track = track;
            Distance = distance;
            Name = "Chase View";
            IsActive = true;
        }
    }

    static void TestRestartKeepsSingleCamera()
    {
        var go = new GameObject("AceCameraRestartTest");
        go.SetActive(false);
        try
        {
            var mod = go.AddComponent<AceCamera>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(AceCamera);
            Action<string, object> set = (name, value) => type.GetField(name, flags).SetValue(mod, value);
            set("pCamMgrChase", typeof(Manager).GetProperty("Chase"));
            set("fCamMgrControllers", typeof(Manager).GetField("Controllers"));
            set("pCtrlIsActive", typeof(Controller).GetProperty("IsActive"));
            set("pCtrlName", typeof(Controller).GetProperty("Name"));
            set("fChaseTransformToTrack", typeof(Controller).GetField("Track"));
            set("fInterTargetDist", typeof(Controller).GetField("Distance"));
            set("fInterDeltaRot", typeof(Controller).GetField("Delta"));
            set("ctorChasePublic5", typeof(Controller).GetConstructors()[0]);
            var common = new AceCameraCommon();
            set("common", common);
            var manager = new Manager();
            Action inject = () => type.GetMethod("EnsureInjected", flags).Invoke(mod, new object[] { manager });
            inject();
            Check(manager.Controllers.Count == 2, "initial registration failed");
            Controller original = manager.Controllers[1];
            type.GetMethod("OnLevelReset", flags).Invoke(mod, new object[] { null, EventArgs.Empty });
            inject();
            Check(manager.Controllers.Count == 2 && manager.Controllers[1] == original, "duplicate on restart");
            common.Enabled = false;
            inject();
            Check(!original.IsActive && manager.Chase.IsActive, "disable left a stale camera");
            manager = new Manager();
            common.Enabled = true;
            inject();
            Check(manager.Controllers.Count == 2 && manager.Controllers[1] != original, "stale controller on new manager");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    class ViewStub
    {
        public string Name => GetType().Name;
        public bool IsActive { get; set; } = true;
    }
    sealed class FlyByCameraController : ViewStub { }
    sealed class CockpitCameraController : ViewStub { }
    sealed class ChaseCameraController : ViewStub { }

    sealed class CameraManagerScript
    {
        public List<ViewStub> List = new List<ViewStub> {
            new FlyByCameraController(), new CockpitCameraController(), new ChaseCameraController(), new ViewStub()
        };
        public ViewStub Current;
        public delegate void Handler(ViewStub oldView, ViewStub newView);
        public event Handler SwitchedToNewViewMode;
        public ViewStub GetCurrentCockpitCamera() => List[1];
        public void SelectCamera(ViewStub v, bool save, bool announce)
        {
            var old = Current;
            Current = v;
            SwitchedToNewViewMode?.Invoke(old, v);
        }
        public void SwitchToNextViewMode() => SelectCamera(List[1], true, true);
        public void SwitchToPreviousViewMode() => SelectCamera(List[1], true, true);
        public void Update(bool previous)
        {
            if (previous) SwitchToPreviousViewMode(); else SwitchToNextViewMode();
        }
        public void UpdateCamera() => SwitchToNextViewMode();
    }

    static void TestManualViewCycle()
    {
        var go = new GameObject("Manual view test");
        try
        {
            var mod = go.AddComponent<AceCamera>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(AceCamera);
            void Set(string name, object value) => type.GetField(name, flags).SetValue(mod, value);
            var mgr = new CameraManagerScript();
            var mt = mgr.GetType();
            Set("reflected", true);
            Set("hookedCamMgr", mgr);
            Set("aceController", mgr.List[3]);
            Set("tCamMgr", mt);
            Set("tCamCtrl", typeof(ViewStub));
            Set("pCtrlName", typeof(ViewStub).GetProperty("Name"));
            Set("pCtrlIsActive", typeof(ViewStub).GetProperty("IsActive"));
            Set("fCamMgrControllers", mt.GetField("List"));
            Set("mCamMgrSelectCamera", mt.GetMethod("SelectCamera"));
            var cfg = new AceCameraCommon();
            cfg.SkipViews.Add("CockpitCameraController");
            Set("common", cfg);
            type.GetMethod("RefreshViews", flags).Invoke(mod, new object[] { mgr });
            mgr.Current = mgr.List[0];
            mgr.Update(false);
            Check(mgr.Current == mgr.List[2], "manual next skips cockpit");
            mgr.Update(true);
            Check(mgr.Current == mgr.List[0], "manual previous skips cockpit");
            mgr.UpdateCamera();
            Check(mgr.Current == mgr.List[1], "auto selection ignores skips");
            mgr.SelectCamera(mgr.List[1], true, false);
            Check(mgr.Current == mgr.List[1] && mgr.List[1].IsActive, "direct selection remains available");
            cfg.SkipViews.UnionWith(new[] { "FlyByCameraController", "ChaseCameraController", "ace" });
            mgr.Update(true);
            Check(mgr.Current == mgr.List[1], "bounded fallback when all skipped");
            type.GetMethod("ReleaseViewHooks", flags).Invoke(mod, null);
            cfg.SkipViews.Remove("FlyByCameraController");
            mgr.Update(true);
            Check(mgr.Current == mgr.List[1], "unsubscribed on shutdown");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    static void TestHeadRecovery()
    {
        var go = new GameObject("Head recovery");
        go.SetActive(false);
        try
        {
            var mod = go.AddComponent<AceCamera>();
            var cam = go.AddComponent<Camera>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(AceCamera);
            void Set(string name, object value) => type.GetField(name, flags).SetValue(mod, value);
            var offset = Quaternion.Euler(1, 2, 3);
            Set("savedHead", Quaternion.identity);
            Set("renderedHead", offset);
            Set("headTransform", go.transform);
            go.transform.rotation = offset;
            Set("mainFov", 65f);
            Set("writtenMain", 70f);
            Set("headMain", cam);
            cam.fieldOfView = 70f;
            type.GetMethod("RestoreHead", flags).Invoke(mod, null);
            Check(go.transform.rotation == Quaternion.identity && cam.fieldOfView == 65f, "restores pose and zoom");
            Set("headTransform", go.transform);
            Set("headMain", cam);
            go.transform.rotation = Quaternion.Euler(0, 90, 0);
            cam.fieldOfView = 45f;
            type.GetMethod("RestoreHead", flags).Invoke(mod, null);
            Check(go.transform.rotation != Quaternion.identity && cam.fieldOfView == 45f, "external pose edits survive");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    sealed class TestTarget : ITarget
    {
        public bool IsDead { get; set; }
        public bool Removed;
        public Vector3 Point;
        public Vector3 Position => Removed ? throw new MissingReferenceException() : Point;
        public Vector3 AngularVelocity => Vector3.zero;
        public Vector3 Speed;
        public Vector3 Velocity => Speed;
        public float MaxVisibleRange => 0f;
        public TargetType Type = TargetType.Ground;
        public TargetType TargetType => Type;
        public bool IsLocked => false;
        public bool IsLost => true;
        public void Alert(bool locked) { }
    }

    static void TestAirWreckMotion()
    {
        foreach (float step in new[] { 0.01f, 0.02f, 0.05f })
        {
            var tracker = new PadlockTarget();
            var origin = Vector3.forward * 400f;
            var speed = new Vector3(220f, 5f, 0f);
            var air = new TestTarget { Point = origin, Type = TargetType.Air, Speed = speed };
            Vector3 point;
            tracker.Resolve(air, Vector3.zero, true, 3f, step, step, out point);
            air.IsDead = true;
            air.Speed = Vector3.up * 600f;
            air.Point += Vector3.up * 80f;
            tracker.Resolve(null, Vector3.zero, true, 3f, 0f, 0f, out point);
            Check(point == origin, "paused death moved air aim");
            Vector3 shift = Vector3.left * 5000f;
            tracker.ApplyFloatingOriginShift(shift);
            for (int i = 1; i <= Mathf.RoundToInt(0.6f / step); i++)
            {
                float t = i * step;
                Vector3 expected = origin + speed * t + 0.5f * Physics.gravity * t * t;
                air.Point = shift + expected + Vector3.up * (80f + 150f * t);
                Check(tracker.Resolve(null, shift, true, 3f, step, step, out point), "lost air wreck");
                Check((point - shift - expected).magnitude < 0.04f, "followed ejected part or lost momentum");
                Vector3 previous = point;
                tracker.Resolve(null, shift, true, 3f, 0f, 0f, out point);
                Check(point == previous, "render-only callback advanced air aim");
            }
            // A nearby, plausible wreck can still correct the estimate.
            Vector3 prior = point;
            air.Point = prior + speed * step + Vector3.up * 3f;
            tracker.Resolve(null, shift, true, 3f, step, step, out point);
            Check(point.y > prior.y && point.y < air.Point.y, "nearby air wreck correction was lost or snapped");
            air.Removed = true;
            Vector3 moved = shift + Vector3.up * 25f;
            Vector3 last = point - shift;
            tracker.Resolve(null, moved, true, 3f, step, step, out point);
            Check((point - moved - last).magnitude < 0.001f, "air direction fallback drifted");
        }
    }

    static void TestPadlockAfterDeath()
    {
        var tracker = new PadlockTarget();
        var first = new TestTarget { Point = Vector3.back * 500f };
        var next = new TestTarget { Point = Vector3.forward * 500f };
        var focus = Vector3.zero;
        Vector3 pos;
        Check(tracker.Resolve(first, focus, true, 3f, 0f, 0f, out pos), "live target");
        first.IsDead = true;
        first.Point += Vector3.right * 30f;
        Check(tracker.Resolve(next, focus, true, 3f, 0.1f, 0.1f, out pos) && pos == first.Point,
            "same-frame automatic selection stole the wreck");
        Vector3 shift = Vector3.left * 5000f;
        tracker.ApplyFloatingOriginShift(shift);
        focus += shift;
        first.Point += shift + Vector3.down * 15f;
        Check(tracker.Resolve(null, focus, true, 3f, 0.1f, 0.1f, out pos) && pos == first.Point,
            "wreck lost across origin shift");
        Vector3 offset = pos - focus;
        first.Removed = true;
        focus += Vector3.right * 50f;
        Check(tracker.Resolve(null, focus, true, 3f, 0.1f, 0.1f, out pos) && pos - focus == offset,
            "missing transform must keep last world direction");
        for (int i = 0; i < 100; i++)
            Check(tracker.Resolve(next, focus, true, 3f, 0f, 0f, out pos) && tracker.AfterDeath, "paused timer advanced");
        for (int i = 0; i < 26; i++)
            Check(tracker.Resolve(next, focus, true, 3f, 0.1f, 0.1f, out pos) && pos - focus == offset, "expired early");
        Check(tracker.Resolve(next, focus, true, 3f, 0.11f, 0.11f, out pos) && pos == next.Point && !tracker.AfterDeath,
            "did not resume live selection");
        next.IsDead = true;
        Check(tracker.Resolve(null, focus, true, 0.5f, 0.1f, 0.1f, out pos), "lost last kill");
        Check(!tracker.Resolve(null, focus, true, 0.5f, 0.4f, 0.4f, out pos), "no replacement should end tracking");
        Check(!tracker.Resolve(next, focus, true, 3f, 0f, 0f, out pos), "dead target rearmed tracking");
    }

    static void TestPadlockCancellation()
    {
        var tracker = new PadlockTarget();
        var focus = Vector3.zero;
        var target = new TestTarget { Point = Vector3.right * 300f };
        var next = new TestTarget { Point = Vector3.left * 300f };
        Vector3 pos;
        tracker.Resolve(target, focus, true, 3f, 0f, 0f, out pos);
        Check(!tracker.Resolve(null, focus, true, 3f, 0f, 0f, out pos), "live deselection delayed");
        tracker.Resolve(target, focus, true, 3f, 0f, 0f, out pos);
        Check(tracker.Resolve(next, focus, true, 3f, 0f, 0f, out pos) && pos == next.Point, "live switch delayed");
        next.IsDead = true;
        Check(!tracker.Resolve(null, focus, true, 0f, 0f, 0f, out pos), "zero duration ignored");
        tracker.Resolve(target, focus, true, 3f, 0f, 0f, out pos);
        target.IsDead = true;
        target.Point = Vector3.one * float.NaN;
        Check(tracker.Resolve(null, focus, true, 3f, 0f, 0f, out pos) && pos == Vector3.right * 300f,
            "invalid wreck position leaked");
        Check(!tracker.Resolve(null, focus, false, 3f, 0f, 0f, out pos) && !tracker.AfterDeath, "release delayed");
        Check(!tracker.Resolve(null, focus, true, 3f, 0f, 0f, out pos), "release left stale tracking");
        next.IsDead = false;
        tracker.Resolve(next, focus, true, 3f, 0f, 0f, out pos);
        next.IsDead = true;
        tracker.Resolve(null, focus, true, 3f, 0f, 0f, out pos);
        tracker.Reset();
        Check(!tracker.Resolve(null, focus, true, 3f, 0f, 0f, out pos), "view reset left stale tracking");
    }

    static void TestPadlockFrameContinuity()
    {
        foreach (int hz in new[] { 30, 60, 100, 144 })
        {
            var solver = new AceCameraSolver();
            var input = MakeBaseInput(AceCameraProfile.CreateRigidDefaults());
            input.SimDt = input.WallDt = 1f / hz;
            var prev = solver.Step(input);
            foreach (Vector3 target in new[] {
                Vector3.back * 500f, Vector3.zero, new Vector3(50f, 0f, -500f),
                Vector3.forward * 500f, Vector3.back * 500f, Vector3.up * 500f, Vector3.zero
            })
            {
                input.TargetPosition = target;
                input.HasTarget = input.TargetHoldRequested = target != Vector3.zero;
                for (int i = 0; i < hz; i++)
                {
                    var current = solver.Step(input);
                    var forward = current.CameraRotation * Vector3.forward;
                    float offAxis = Vector3.Angle(forward, input.CraftPosition - current.CameraPosition);
                    Check(offAxis < 30f, "craft outside frame: " + offAxis + " deg at " + hz + " Hz");
                    float step = Quaternion.Angle(prev.CameraRotation, current.CameraRotation);
                    Check(step < 2100f / hz, "camera snapped " + step + " deg at " + hz + " Hz");
                    prev = current;
                }
                if (input.HasTarget)
                    Check(Vector3.Angle(prev.CameraRotation * Vector3.forward, target - prev.CameraPosition) < 5f,
                        "target did not settle in frame");
                else
                    Check(prev.PadlockBlend == 0f && prev.CameraPosition.z < -15f, "failed to return to chase");
            }
        }
    }

    static void TestVelocityTailSlideContinuity()
    {
        var profile = AceCameraProfile.CreateVelocityDefaults();
        profile.Inertia = profile.RollInertia = profile.BasePitch = 0f;
        var input = MakeBaseInput(profile);
        var solver = new AceCameraSolver();
        input.AirVelocity = new Vector3(0.01f, 0f, -150f);
        var first = solver.Step(input);
        foreach (var offset in new[] { Vector3.zero, Vector3.left, Vector3.down, Vector3.right, Vector3.up })
        {
            input.AirVelocity = Vector3.back * 150f + offset * 0.01f;
            var output = solver.Step(input);
            Check(Quaternion.Angle(first.CameraRotation, output.CameraRotation) < 0.1f, "roll flipped near reverse flight");
            Check(Vector3.Angle(output.CameraRotation * Vector3.forward, input.AirVelocity) < 0.05f, "lost velocity alignment");
        }

        // A continuous turn around the tail must not move the roll discontinuity
        // to the edge of the region where the previous frame is used.
        for (int angle = 174; angle <= 180; angle++)
        {
            solver.Reset();
            var prev = Quaternion.identity;
            Vector3 velocity = Quaternion.AngleAxis(angle, Vector3.right) * Vector3.forward * 150f;
            for (int azimuth = 0; azimuth <= 360; azimuth++)
            {
                input.AirVelocity = Quaternion.AngleAxis(azimuth, Vector3.forward) * velocity;
                var rotation = solver.Step(input).CameraRotation;
                if (azimuth > 0)
                    Check(Quaternion.Angle(prev, rotation) < 5f, "roll jump around tail at " + angle);
                Check(Vector3.Angle(rotation * Vector3.forward, input.AirVelocity) < 0.05f, "heading drift at " + angle);
                prev = rotation;
            }
        }

        input.AirVelocity = Vector3.back * 150f;
        profile.AoaLimit = 35f;
        var capped = solver.Step(input);
        CheckNear(Vector3.Angle(Vector3.forward, capped.CameraRotation * Vector3.forward),
            35f, 0.1f, "cap changed during reverse flight");
        input.AirVelocity = Vector3.back * 30f;
        var faded = solver.Step(input);
        CheckNear(Vector3.Angle(Vector3.forward, faded.CameraRotation * Vector3.forward),
            17.5f, 0.1f, "speed fade during reverse flight");
    }

    static void TestLevelHorizon()
    {
        Check(!new AceCameraProfile().LevelHorizon, "leveling should be opt-in");
        foreach (float pitch in new[] { -90f, -65f, 0f, 40f, 90f })
        foreach (float roll in new[] { -160f, 0f, 42f, 90f, 180f })
        {
            var source = Quaternion.Euler(pitch, 50f, roll);
            var level = AceCameraSolver.LevelRoll(source, Vector3.forward);
            Check(Vector3.Distance(level * Vector3.forward, source * Vector3.forward) < 0.001f, "changed aim");
            CheckNear((level * Vector3.right).y, 0f, 0.001f, "banked horizon");
            if (Mathf.Abs(pitch) < 90f) Check((level * Vector3.up).y > 0f, "inverted horizon");
            else Check((level * Vector3.right).z > 0.99f, "unstable vertical view");
        }
    }

    static void TestConfigRoundTripAndProfileIsolation()
    {
        Check(!new AceCameraCommon().CockpitMotion, "stock cockpit motion is opt-in");
        var c = new AceCameraCommon { Enabled = true, StartInAce = true, CockpitMotion = true, HeadFov = 8.5f };
        c.SkipViews.Add("FlyByCameraController");
        c.SkipViews.Add("cam03");
        c.HeadViews.Add("cam01");
        var ps = AceCameraConfigIO.CreateDefaultProfiles();
        ps[2].LevelHorizon = true;
        ps[2].KeyTargetHold = KeyCode.Mouse3;
        ps[2].KeyProfile = KeyCode.KeypadDivide;
        ps[2].TargetKeyHoldEnabled = false;
        ps[2].TargetKeyHoldTime = 0.34f;
        ps[0].Inertia = 0.08f;
        ps[0].RecenterSpeed = 12.5f;
        ps[0].AoaBlend = 0.25f;
        ps[0].AoaLimit = 20f;

        ps[1].Inertia = 0.55f;
        ps[1].RecenterSpeed = 4.0f;
        ps[1].AoaBlend = 0.65f;
        ps[1].AoaLimit = 50f;
        ps[1].GFovMax = 11.5f;
        ps[1].TargetHoldToggle = true;
        ps[1].TargetAfterDeath = 4.5f;

        ps[2].AoaBlend = 1.0f;
        ps[2].AoaLimit = 180f;
        ps[2].Inertia = 0.30f;

        int addedIdx;
        Check(AceCameraConfigIO.AddProfile(ps, 2, out addedIdx), "add 4th profile");
        ps[addedIdx].Name = "Cobra Cam";
        ps[addedIdx].Inertia = 0.22f;
        ps[addedIdx].AoaLimit = 135f;
        c.ActiveProfile = addedIdx;

        string serialized = AceCameraConfigIO.Serialize("1.1", c, ps);
        AceCameraCommon c2;
        List<AceCameraProfile> ps2;
        string ver;
        var errs = new List<string>();
        AceCameraConfigIO.Parse(serialized.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None), out c2, out ps2, out ver, errs.Add);

        Check(errs.Count == 0, "parse errors: " + string.Join("; ", errs.ToArray()));
        Check(ver == "1.1", "version mismatch: " + ver);
        Check(ps2.Count == 4, "4 profiles must survive round-trip, got " + ps2.Count);
        Check(c2.SkipViews.SetEquals(c.SkipViews) && c2.HeadViews.SetEquals(c.HeadViews), "per-view lists");
        Check(c2.StartInAce && c2.CockpitMotion && c2.HeadFov == 8.5f, "startup and first-person settings");
        Check(c2.ActiveProfile == 3, "active profile index mismatch");
        Check(!ps2[0].LevelHorizon && ps2[2].LevelHorizon && ps2[3].LevelHorizon, "horizon setting lost");
        Check(ps2[3].KeyTargetHold == KeyCode.Mouse3, "target hold key mismatch (M4 = Mouse3)");
        Check(ps2[3].KeyProfile == KeyCode.KeypadDivide, "key_profile mismatch");
        Check(!ps2[3].TargetKeyHoldEnabled, "targetkeyhold mismatch");
        CheckNear(ps2[3].TargetKeyHoldTime, 0.34f, 0.001f, "targetkeyholdtime mismatch");
        Check(ps2[0].Name == "Rigid", "p1 name");
        CheckNear(ps2[0].Inertia, 0.08f, 0.001f, "p1 inertia");
        CheckNear(ps2[0].AoaBlend, 0.25f, 0.001f, "p1 aoablend preserved on all profiles");
        CheckNear(ps2[0].AoaLimit, 20f, 0.01f, "p1 aoalimit");
        Check(ps2[1].Name == "Dynamic", "p2 name");
        CheckNear(ps2[1].Inertia, 0.55f, 0.001f, "p2 inertia");
        CheckNear(ps2[1].AoaBlend, 0.65f, 0.001f, "p2 aoablend");
        CheckNear(ps2[1].AoaLimit, 50f, 0.01f, "p2 aoalimit");
        CheckNear(ps2[1].GFovMax, 11.5f, 0.001f, "p2 gfov");
        Check(ps2[1].TargetHoldToggle && !ps2[0].TargetHoldToggle, "target hold toggle isolation");
        Check(ps2[1].TargetAfterDeath == 4.5f && ps2[0].TargetAfterDeath == 3f, "after-death duration isolation");
        Check(ps2[2].Name == "Velocity", "p3 name");
        CheckNear(ps2[2].AoaBlend, 1.0f, 0.001f, "p3 aoablend");
        CheckNear(ps2[2].AoaLimit, 180f, 0.01f, "p3 aoalimit 180");
        Check(ps2[3].Name == "Cobra Cam", "p4 custom name");
        CheckNear(ps2[3].Inertia, 0.22f, 0.001f, "p4 inertia");
        CheckNear(ps2[3].AoaLimit, 135f, 0.01f, "p4 aoalimit");

        // Deleting profiles down to 1 must NOT resurrect deleted profiles on reload
        var single = new List<AceCameraProfile> { ps[3].Copy() };
        string singleSer = AceCameraConfigIO.Serialize("1.1", new AceCameraCommon { ActiveProfile = 0 }, single);
        AceCameraConfigIO.Parse(singleSer.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None), out c2, out ps2, out ver, errs.Add);
        Check(ps2.Count == 1 && ps2[0].Name == "Cobra Cam", "single profile must stay count=1 after reload");

        // Named active profile lookup in manually edited cfg
        string[] byName = { "profile = Cobra Cam", "[profile1]", "name = Rigid", "[profile2]", "name = Cobra Cam", "aoalimit = 160" };
        AceCameraConfigIO.Parse(byName, out c2, out ps2, out ver, errs.Add);
        Check(ps2.Count == 2 && c2.ActiveProfile == 1, "named profile selection must match index 1");
        CheckNear(ps2[1].AoaLimit, 160f, 0.01f, "named profile settings");

        Check(errs.Count == 0, "profile reload errors");
    }

    static void TestLegacyProfileMigration()
    {
        AceCameraCommon c2;
        List<AceCameraProfile> ps2;
        string ver;
        var errs = new List<string>();
        // Legacy [rigid] / [dynamic] cfg compatibility
        string[] legacy = { "style = dynamic", "[rigid]", "inertia = 0.05", "[dynamic]", "inertia = 0.70", "aoablend = 0.80" };
        AceCameraConfigIO.Parse(legacy, out c2, out ps2, out ver, errs.Add);
        Check(ps2.Count == 2, "legacy 2-section cfg keeps 2 profiles");
        Check(c2.ActiveProfile == 1, "legacy style=dynamic maps to Dynamic");
        Check(ps2[0].Name == "Rigid" && ps2[1].Name == "Dynamic", "legacy section names");
        CheckNear(ps2[0].Inertia, 0.05f, 0.001f, "legacy [rigid] inertia");
        CheckNear(ps2[1].Inertia, 0.70f, 0.001f, "legacy [dynamic] inertia");
        CheckNear(ps2[1].AoaBlend, 0.80f, 0.001f, "legacy [dynamic] aoablend");

        // Previous build [profile1..3] without name key gets default Rigid/Dynamic/Velocity names
        string[] prev3 = { "profile = 3", "[profile1]", "inertia = 0.11", "[profile2]", "inertia = 0.44", "[profile3]", "aoalimit = 180" };
        AceCameraConfigIO.Parse(prev3, out c2, out ps2, out ver, errs.Add);
        Check(ps2.Count == 3 && c2.ActiveProfile == 2, "prev 3-slot cfg migration");
        Check(ps2[0].Name == "Rigid" && ps2[1].Name == "Dynamic" && ps2[2].Name == "Velocity", "prev 3-slot default names");

        string[] old = { "enabled = false", "profile = 2", "levelhorizon = true", "key_menu = F7",
            "key_button = F8", "key_view = V", "key_recenter = R", "key_profile = F6", "button = false",
            "buttonpos = 0.3,0.4", "uiscale = 1.2", "targetkeyholdtime = 0.36",
            "[profile1]", "[profile2]", "levelhorizon = false", "key_menu = F2", "button = true" };
        AceCameraConfigIO.Parse(old, out c2, out ps2, out ver, errs.Add);
        Check(!c2.Enabled && c2.ActiveProfile == 1 && ps2[0].LevelHorizon && !ps2[1].LevelHorizon, "legacy horizon defaults");
        Check(!ps2[0].ShowButton && ps2[1].ShowButton && ps2[0].KeyMenu == KeyCode.F7 && ps2[1].KeyMenu == KeyCode.F2, "profile overrides");
        string upgraded = AceCameraConfigIO.Serialize("1.1", c2, ps2);
        Check(!upgraded.Substring(0, upgraded.IndexOf("[profile1]", StringComparison.Ordinal)).Contains("levelhorizon"), "global horizon key");
        AceCameraConfigIO.Parse(upgraded.Split('\n'), out c2, out ps2, out ver, errs.Add);
        Check(ps2[1].KeyView == KeyCode.V && ps2[0].KeyButton == KeyCode.F8 &&
            ps2[1].KeyRecenter == KeyCode.R && ps2[0].KeyProfile == KeyCode.F6, "profile hotkeys");
        Check(ps2[1].ButtonPos == new Vector2(0.3f, 0.4f) && ps2[0].UiScale == 1.2f, "profile UI");
        ps2[0].CopyMotionFrom(AceCameraProfile.CreateVelocityDefaults());
        Check(ps2[0].LevelHorizon && ps2[0].KeyMenu == KeyCode.F7 && ps2[0].AoaLimit == 180, "preset should retain preferences");
        Check(errs.Count == 0, "legacy config errors");

        // Default slot is index 0 (Rigid defaults)
        var freshCommon = new AceCameraCommon();
        Check(freshCommon.ActiveProfile == 0, "default slot must be index 0");
    }

    static void TestProfileAddRemoveRenameAndGuards()
    {
        var list = AceCameraConfigIO.CreateDefaultProfiles();
        Check(list.Count == 3, "starts with 3 starter profiles");

        // Adding copies selected profile settings and assigns unique name
        list[1].Inertia = 0.63f;
        int idx;
        Check(AceCameraConfigIO.AddProfile(list, 1, out idx), "add profile copy");
        Check(idx == 3 && list.Count == 4, "new index is 3");
        Check(list[idx].Name == "Profile 1", "first generated name is Profile 1, got " + list[idx].Name);
        CheckNear(list[idx].Inertia, 0.63f, 0.001f, "added profile inherits source settings");

        // Applying preset via CopySettingsFrom preserves custom name
        list[idx].Name = "My Jet";
        list[idx].CopySettingsFrom(AceCameraProfile.CreateVelocityDefaults());
        Check(list[idx].Name == "My Jet", "preset load preserves profile name");
        CheckNear(list[idx].AoaLimit, 180f, 0.01f, "preset load applies AoA limit");

        // Name sanitization strips cfg-breaking characters and trims length
        Check(AceCameraProfile.SanitizeName("  [F-22] #fast\n ", "Fallback") == "F-22 fast", "sanitize strips brackets/hash/newline");
        Check(AceCameraProfile.SanitizeName("###[]", "Fallback") == "Fallback", "sanitize uses fallback when empty");
        Check(AceCameraProfile.SanitizeName("1234567890123456789012345", "Fallback").Length == AceCameraProfile.MaxNameLength, "sanitize caps length");

        // Removing adjusts active index cleanly and refuses to remove last remaining profile
        int active = 3;
        Check(AceCameraConfigIO.RemoveProfile(list, 1, ref active), "remove index before active");
        Check(list.Count == 3 && active == 2 && list[active].Name == "My Jet", "active shifted down to keep same profile");

        Check(AceCameraConfigIO.RemoveProfile(list, 2, ref active), "remove active at tail");
        Check(list.Count == 2 && active == 1, "active clamped to new tail");

        Check(AceCameraConfigIO.RemoveProfile(list, 0, ref active), "remove down to 1");
        Check(list.Count == 1 && active == 0, "1 profile left");

        Check(!AceCameraConfigIO.RemoveProfile(list, 0, ref active), "cannot remove last remaining profile");
        Check(list.Count == 1, "count stays 1");

        // MaxProfiles cap guard
        while (list.Count < AceCameraCommon.MaxProfiles)
        {
            Check(AceCameraConfigIO.AddProfile(list, 0, out idx), "fill up to MaxProfiles");
        }
        Check(!AceCameraConfigIO.AddProfile(list, 0, out idx), "must reject add past MaxProfiles");
        Check(list.Count == AceCameraCommon.MaxProfiles, "count capped at MaxProfiles");
    }

    static void TestAutoRecenterDelayShortestWrapAndPause()
    {
        var profile = AceCameraProfile.CreateRigidDefaults();
        profile.BasePitch = 8f;
        profile.RecenterDelay = 0.4f;
        profile.RecenterSpeed = 8f;

        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);

        // User drags to yaw = 350 deg (which wraps to -10 deg -> should move toward 0 via +direction, not spin 350 deg)
        inp.UserLooking = true;
        inp.DeltaRotation = new Vector2(25f, 350f);
        var o = solver.Step(inp);
        CheckNear(o.UpdatedDeltaRotation.y, -10f, 0.01f, "yaw wrap 350 -> -10");

        // Release look: during delay (0.30s < 0.40s), angle must stay unchanged
        inp.UserLooking = false;
        for (int i = 0; i < 30; i++)
        {
            inp.DeltaRotation = o.UpdatedDeltaRotation;
            o = solver.Step(inp);
        }
        CheckNear(o.UpdatedDeltaRotation.y, -10f, 0.05f, "must wait during recenter delay");

        // While paused, auto-recenter must NOT move camera
        inp.Paused = true;
        inp.SimDt = 0f;
        for (int i = 0; i < 100; i++)
        {
            inp.DeltaRotation = o.UpdatedDeltaRotation;
            o = solver.Step(inp);
        }
        CheckNear(o.UpdatedDeltaRotation.y, -10f, 0.05f, "must not auto-recenter while paused");

        // Unpause and advance 1.0s -> should converge cleanly to (8, 0)
        inp.Paused = false;
        inp.SimDt = 0.01f;
        for (int i = 0; i < 120; i++)
        {
            inp.DeltaRotation = o.UpdatedDeltaRotation;
            o = solver.Step(inp);
        }
        CheckNear(o.UpdatedDeltaRotation.x, 8f, 0.06f, "pitch recentered to BasePitch");
        CheckNear(o.UpdatedDeltaRotation.y, 0f, 0.06f, "yaw recentered to 0");
    }

    static void TestRigidZeroInertiaExactLock()
    {
        var profile = AceCameraProfile.CreateRigidDefaults();
        profile.Inertia = 0f;
        profile.RollInertia = 0f;
        profile.Sway = 0f;
        profile.BasePitch = 0f;
        profile.AimHeight = 0f;

        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);
        inp.DeltaRotation = Vector2.zero;
        solver.Step(inp);

        Quaternion targetRot = Quaternion.Euler(35f, 70f, -120f);
        inp.CraftRotation = targetRot;
        var o = solver.Step(inp);
        float angleErr = Quaternion.Angle(o.CameraRotation, targetRot);
        Check(angleErr < 0.01f, "zero inertia should lock immediately, err=" + angleErr);
    }

    static void TestSwingTwistGimbalLockFreeAtPolesAndInverted()
    {
        var profile = AceCameraProfile.CreateDynamicDefaults();
        profile.Inertia = 0.35f;
        profile.RollInertia = 0.45f;
        profile.AoaBlend = 0f;
        profile.BasePitch = 0f;

        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);
        inp.DeltaRotation = Vector2.zero;

        // Pitch straight up through +90 deg into inverted loop + continuous roll
        Quaternion rot = Quaternion.identity;
        var prevRot = Quaternion.identity;
        for (int i = 0; i < 400; i++)
        {
            rot = rot * Quaternion.AngleAxis(-1.2f, Vector3.right) * Quaternion.AngleAxis(1.8f, Vector3.forward);
            inp.CraftRotation = rot;
            inp.AirVelocity = rot * Vector3.forward * 180f;
            inp.WorldVelocity = inp.AirVelocity;
            var o = solver.Step(inp);
            Check(IsFinite(o.CameraPosition) && IsFinite(o.CameraRotation), "NaN at pole/loop step " + i);
            if (i > 0)
            {
                float stepJump = Quaternion.Angle(prevRot, o.CameraRotation);
                Check(stepJump < 15f, "sudden gimbal flip detected: jump=" + stepJump + " at step " + i);
            }
            prevRot = o.CameraRotation;
        }
    }

    static void TestIndependentPitchYawAndRollInertia()
    {
        // Fast pitch/yaw (inertia 0.05), slow roll (rollInertia 0.85)
        var profile = AceCameraProfile.CreateDynamicDefaults();
        profile.Inertia = 0.05f;
        profile.RollInertia = 0.85f;
        profile.AoaBlend = 0f;
        profile.BasePitch = 0f;

        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);
        inp.DeltaRotation = Vector2.zero;
        solver.Step(inp);

        // Apply simultaneous 30 deg yaw and 60 deg roll
        inp.CraftRotation = Quaternion.Euler(0f, 30f, 60f);
        for (int i = 0; i < 5; i++) solver.Step(inp);
        var o = solver.Step(inp);

        // Forward vector should already be close to target forward, while up vector still lags in roll
        float fwdErr = Vector3.Angle(o.CameraRotation * Vector3.forward, inp.CraftRotation * Vector3.forward);
        float upErr = Vector3.Angle(o.CameraRotation * Vector3.up, inp.CraftRotation * Vector3.up);
        Check(fwdErr < 8f, "pitch/yaw should converge quickly, fwdErr=" + fwdErr);
        Check(upErr > 20f, "roll should lag noticeably when RollInertia is high, upErr=" + upErr);
    }

    static void TestAoaBlendLimitUpTo180AndSpeedFade()
    {
        // Aircraft pitched up 20 deg while flying horizontally -> 20 deg AoA
        Quaternion pitchedUp = Quaternion.Euler(-20f, 0f, 0f);
        Vector3 levelVel = new Vector3(0f, 0f, 150f);

        // 1. AoaBlend = 0 or AoaLimit = 0 -> locked to aircraft nose
        var zeroBlend = AceCameraProfile.CreateRigidDefaults();
        zeroBlend.AoaBlend = 0f;
        zeroBlend.AoaLimit = 180f;
        Quaternion qZeroBlend = AceCameraSolver.ComputeTargetBaseRotation(pitchedUp, levelVel, 150f, zeroBlend);
        Check(Quaternion.Angle(qZeroBlend, pitchedUp) < 0.001f, "AoaBlend=0 must not deflect");

        var zeroLim = AceCameraProfile.CreateDynamicDefaults();
        zeroLim.AoaBlend = 1f;
        zeroLim.AoaLimit = 0f;
        Quaternion qZeroLim = AceCameraSolver.ComputeTargetBaseRotation(pitchedUp, levelVel, 150f, zeroLim);
        Check(Quaternion.Angle(qZeroLim, pitchedUp) < 0.001f, "AoaLimit=0 must not deflect");

        // 2. AoaBlend = 0.5, AoaLimit = 35 deg on 20 deg AoA -> 10 deg deflection
        var midProf = AceCameraProfile.CreateDynamicDefaults();
        midProf.AoaBlend = 0.5f;
        midProf.AoaLimit = 35f;
        Quaternion qMid = AceCameraSolver.ComputeTargetBaseRotation(pitchedUp, levelVel, 150f, midProf);
        CheckNear(Quaternion.Angle(pitchedUp, qMid), 10f, 0.2f, "50% of 20 deg should deflect 10 deg");

        // 3. AoaLimit caps camera deflection: 50% of 90 deg = 45 deg, capped to AoaLimit=35 deg
        Quaternion cobra90 = Quaternion.Euler(-90f, 0f, 0f);
        Quaternion qCapped = AceCameraSolver.ComputeTargetBaseRotation(cobra90, levelVel, 150f, midProf);
        CheckNear(Quaternion.Angle(cobra90, qCapped), 35f, 0.2f, "camera deflection must cap at AoaLimit=35 deg");

        // 4. Full velocity-vector tracking: AoaBlend=100%, AoaLimit=180 deg follows 90 deg Cobra and 180 deg tail-slide cleanly
        var velProf = AceCameraProfile.CreateVelocityDefaults();
        Quaternion qCobraFull = AceCameraSolver.ComputeTargetBaseRotation(cobra90, levelVel, 150f, velProf);
        Check(Vector3.Angle(qCobraFull * Vector3.forward, levelVel.normalized) < 0.1f, "100%/180 deg must align with velocity vector at 90 deg AoA");

        Vector3 backwardVel = new Vector3(0f, 0f, -150f);
        Quaternion qTailSlide = AceCameraSolver.ComputeTargetBaseRotation(Quaternion.identity, backwardVel, 150f, velProf);
        Check(IsFinite(qTailSlide), "180 deg tail-slide must stay finite");
        Check(Vector3.Angle(qTailSlide * Vector3.forward, backwardVel.normalized) < 0.1f, "100%/180 deg must align with velocity vector at 180 deg antipodal AoA");

        // 5. Low speed (< 15 m/s) fades AoA blend to 0
        Quaternion qLow = AceCameraSolver.ComputeTargetBaseRotation(pitchedUp, new Vector3(0f, 0f, 10f), 10f, velProf);
        Check(Quaternion.Angle(qLow, pitchedUp) < 0.001f, "Low speed must fade AoA blend to 0");
    }

    static void TestDynamicFovSpeedAndHighG()
    {
        var profile = AceCameraProfile.CreateDynamicDefaults();
        profile.SpeedFovMax = 12f;
        profile.SpeedFovStart = 100f;
        profile.SpeedFovFull = 300f;
        profile.GFovMax = 8f;
        profile.FovSmooth = 15f;

        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);
        inp.BaseFov = 60f;
        inp.AirVelocity = new Vector3(0f, 0f, 350f);
        inp.WorldVelocity = new Vector3(0f, 0f, 350f);

        // Steady high speed (350 m/s >= 300), 1G -> should reach ~72 deg
        AceCameraOutput o = default(AceCameraOutput);
        for (int i = 0; i < 80; i++) o = solver.Step(inp);
        CheckNear(o.FieldOfView, 72f, 0.5f, "high speed FOV should converge to 60+12=72");

        // Now accelerate upward at +8G (proper accel = +9G total -> excessG = 7.5 -> full +8 deg G FOV => 80 deg)
        for (int i = 0; i < 120; i++)
        {
            inp.WorldVelocity += new Vector3(0f, 8f * 9.81f * inp.SimDt, 0f);
            inp.AirVelocity = new Vector3(0f, 0f, 350f);
            o = solver.Step(inp);
        }
        CheckNear(o.FieldOfView, 80f, 0.8f, "high speed + 9G FOV should converge to 60+12+8=80");
    }

    static void TestTargetHoldFramingSphericalSwingAndLostTarget()
    {
        var profile = AceCameraProfile.CreateRigidDefaults();
        profile.TargetHoldEnabled = true;
        profile.TargetHoldSpeed = 10f;
        profile.TargetHoldElevation = 10f;

        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);
        inp.TargetDistance = 20f;
        solver.Step(inp);

        // Put target directly BEHIND aircraft (-Z, 180 deg antipodal swing!)
        inp.HasTarget = true;
        inp.TargetPosition = new Vector3(0f, 0f, -500f);
        inp.TargetHoldRequested = true;

        float minRadius = float.MaxValue;
        AceCameraOutput o = default(AceCameraOutput);
        for (int i = 0; i < 80; i++)
        {
            o = solver.Step(inp);
            Check(IsFinite(o.CameraPosition) && IsFinite(o.CameraRotation), "NaN during 180 deg padlock swing");
            float r = (o.CameraPosition - inp.CraftPosition).magnitude;
            if (r < minRadius) minRadius = r;
        }

        // Spherical swing MUST keep radius near 20 m (never cut through fuselage near 0!)
        Check(minRadius > 17f, "antipodal padlock clipped toward fuselage! minRadius=" + minRadius);
        Check(o.PadlockBlend > 0.99f, "padlock should fully engage, blend=" + o.PadlockBlend);

        // Camera should now be in front of craft (+Z) looking toward -Z (target)
        Check(o.CameraPosition.z > 15f, "padlock camera should orbit opposite target, z=" + o.CameraPosition.z);
        Vector3 camFwd = o.CameraRotation * Vector3.forward;
        Check(camFwd.z < -0.95f, "padlock camera should look toward target (-Z), fwd=" + camFwd);

        // Target dies / lost -> smoothly returns to chase view (padlockBlend -> 0)
        inp.HasTarget = false;
        for (int i = 0; i < 100; i++) o = solver.Step(inp);
        Check(o.PadlockBlend < 0.01f, "padlock should disengage smoothly when target lost");
        Check(o.CameraPosition.z < -15f, "camera should return behind aircraft (-Z), z=" + o.CameraPosition.z);
    }

    static void TestFloatingOriginNoSnapVsTeleportSnap()
    {
        var profile = AceCameraProfile.CreateDynamicDefaults();
        profile.Inertia = 0.6f;
        profile.RollInertia = 0.6f;
        profile.AoaBlend = 0f;
        profile.BasePitch = 0f;

        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);
        inp.DeltaRotation = Vector2.zero;
        solver.Step(inp);

        // Rotate aircraft 40 deg; solver lags behind
        inp.CraftRotation = Quaternion.Euler(0f, 40f, 0f);
        var before = solver.Step(inp);
        float lagBefore = Quaternion.Angle(before.CameraRotation, inp.CraftRotation);
        Check(lagBefore > 20f, "precondition: camera should lag behind craft");

        // Floating origin shifts by 2000 m -> must NOT trigger teleport snap!
        Vector3 shift = new Vector3(-2000f, 0f, 0f);
        solver.ApplyFloatingOriginShift(shift);
        inp.CraftPosition += shift;
        inp.FocalPosition += shift;
        var afterShift = solver.Step(inp);
        float lagAfterShift = Quaternion.Angle(afterShift.CameraRotation, inp.CraftRotation);
        Check(lagAfterShift > 15f, "floating origin shift must not falsely snap camera, lag=" + lagAfterShift);

        // Real teleport (500 m jump WITHOUT floating origin shift) -> MUST snap cleanly
        inp.CraftPosition += new Vector3(0f, 0f, 500f);
        inp.FocalPosition += new Vector3(0f, 0f, 500f);
        var afterTeleport = solver.Step(inp);
        float lagAfterTeleport = Quaternion.Angle(afterTeleport.CameraRotation, inp.CraftRotation);
        Check(lagAfterTeleport < 0.05f, "real teleport should snap camera cleanly, lag=" + lagAfterTeleport);
    }

    static void TestZeroDtReapplyIsIdempotent()
    {
        var profile = AceCameraProfile.CreateDynamicDefaults();
        var solver = new AceCameraSolver();
        var inp = MakeBaseInput(profile);
        inp.CraftRotation = Quaternion.Euler(-15f, 25f, 40f);
        inp.HasTarget = true;
        inp.TargetPosition = new Vector3(200f, 50f, -400f);
        inp.TargetHoldRequested = true;

        AceCameraOutput first = default(AceCameraOutput);
        for (int i = 0; i < 20; i++) first = solver.Step(inp);

        // Re-apply pass (Update / LateUpdate with simDt = 0, wallDt = 0) must produce identical output
        inp.SimDt = 0f;
        inp.WallDt = 0f;
        inp.DeltaRotation = first.UpdatedDeltaRotation;
        AceCameraOutput second = solver.Step(inp);
        AceCameraOutput third = solver.Step(inp);

        Check((second.CameraPosition - first.CameraPosition).magnitude < 1e-5f, "zero-dt reapply shifted position");
        Check(Quaternion.Angle(second.CameraRotation, first.CameraRotation) < 1e-4f, "zero-dt reapply shifted rotation");
        CheckNear(second.FieldOfView, first.FieldOfView, 1e-4f, "zero-dt reapply shifted FOV");
        Check((third.CameraPosition - first.CameraPosition).magnitude < 1e-5f, "repeated zero-dt reapply drifted");
    }

    // Verifies that ChaseCameraController.Update() lines 64-85 evaluate identically to our
    // finalPos and finalRot when _deltaRotation = (0,0) and dummyAnchor is configured by ResolveAnchorCallback.
    static void TestChaseIdentityMathReproducesExactPose()
    {
        Quaternion[] testRots =
        {
            Quaternion.identity,
            Quaternion.Euler(7.5f, 0f, 0f),
            Quaternion.Euler(-89.5f, 35f, 120f),
            Quaternion.Euler(89.5f, -140f, 180f),
            Quaternion.AngleAxis(-90f, Vector3.right),
            Quaternion.AngleAxis(180f, Vector3.forward) * Quaternion.Euler(22f, -65f, 15f),
            AceCameraSolver.LevelRoll(Quaternion.Euler(-45f, 30f, 110f), Vector3.right)
        };
        Vector3[] testPositions =
        {
            new Vector3(0f, 100f, -20f),
            new Vector3(1234.5f, 3600.2f, -890.1f)
        };
        Vector3[] testPans =
        {
            Vector3.zero,
            new Vector3(1.5f, -0.8f, 2.2f)
        };

        for (int r = 0; r < testRots.Length; r++)
        {
            Quaternion finalRot = testRots[r];
            Vector3 finalPos = testPositions[r % testPositions.Length];
            Vector3 panOffset = testPans[r % testPans.Length];
            float dist = 18.5f;
            float num = 0.016f;

            // Setup as in ResolveAnchorCallback
            Vector3 finalUp = finalRot * Vector3.up;
            Quaternion sharedRot = finalRot;
            float sharedDist = dist;
            Vector3 cameraUp = finalUp;
            Vector3 anchorPos = finalPos + (finalRot * Vector3.forward) * dist - panOffset;
            Quaternion anchorRot = finalRot;
            Vector2 deltaRot = Vector2.zero;

            // Simulate ChaseCameraController.Update() lines 64-85 verbatim
            Quaternion b = anchorRot * Quaternion.Euler(deltaRot.x, deltaRot.y, 0f);
            sharedRot = Quaternion.Slerp(sharedRot, b, 3f * num);
            Vector3 position = anchorPos + panOffset;
            Vector3 camPos = position - sharedRot * Vector3.forward * sharedDist;
            cameraUp = Vector3.Lerp(cameraUp, anchorRot * Vector3.up, 3f * num);
            Quaternion camRot = Quaternion.LookRotation((position - camPos).normalized, cameraUp);

            float posErr = (camPos - finalPos).magnitude;
            float rotErr = Quaternion.Angle(camRot, finalRot);
            Check(posErr < 1e-3f, "Chase identity pos mismatch at case " + r + ": err=" + posErr);
            Check(rotErr < 1e-2f, "Chase identity rot mismatch at case " + r + ": err=" + rotErr);
        }
    }

    static void TestTargetKeyHoldTapHoldAndTabShiftPreservation()
    {
        var sm = new TargetKeyHoldState();
        const float thresh = 0.22f;

        // 1. Short tap of NextTarget (0.08 s < 0.22 s) -> must NOT fire on press, must fire NextTarget on release, must NOT emit toggle pulse
        var o = sm.Update(true, false, true, false, thresh, 0.02f);
        Check(!o.FireNextTarget && !o.TargetHoldActive && !o.ToggleTargetHold && o.SuppressPreviousTarget, "press start");
        for (int i = 0; i < 4; i++)
        {
            o = sm.Update(true, false, true, false, thresh, 0.02f);
            Check(!o.FireNextTarget && !o.TargetHoldActive && !o.ToggleTargetHold, "short hold should not engage yet");
        }
        o = sm.Update(true, false, false, false, thresh, 0.02f);
        Check(o.FireNextTarget && !o.TargetHoldActive && !o.ToggleTargetHold && !o.SuppressPreviousTarget, "short tap must fire NextTarget on release");

        // 2. Long hold of NextTarget (Tab) -> emits ToggleTargetHold ONCE at >= 0.22 s, engages TargetHold,
        //    survives Shift press (Rewired flips NextTarget=false, PreviousTarget=true), survives Shift release
        //    (PreviousTarget=false, NextTarget=true), and does NOT fire NextTarget on release
        int togglePulses = 0;
        sm.Update(true, false, true, false, thresh, 0.02f);
        for (int i = 0; i < 15; i++)
        {
            o = sm.Update(true, false, true, false, thresh, 0.02f);
            if (o.ToggleTargetHold) togglePulses++;
        }
        Check(togglePulses == 1, "long hold must emit ToggleTargetHold exactly once per press, got " + togglePulses);
        Check(o.TargetHoldActive && !o.FireNextTarget && o.SuppressPreviousTarget, "long hold must engage padlock");

        // Left Shift pressed while still holding Tab: Rewired drops NextTarget (false) and asserts PreviousTarget (true)
        for (int i = 0; i < 10; i++)
        {
            o = sm.Update(true, false, false, true, thresh, 0.02f);
            Check(o.TargetHoldActive && !o.ToggleTargetHold && o.SuppressPreviousTarget && !o.FireNextTarget, "Tab+Shift must preserve hold without double-toggling");
        }

        // Left Shift released while still holding Tab: Rewired flips back to NextTarget (true), PreviousTarget (false)
        for (int i = 0; i < 5; i++)
        {
            o = sm.Update(true, false, true, false, thresh, 0.02f);
            Check(o.TargetHoldActive && !o.ToggleTargetHold && !o.FireNextTarget, "releasing Shift while still holding Tab preserves hold");
        }

        // Release Tab (or Steam Overlay closes and Rewired reports both false) -> disengages cleanly without firing NextTarget
        o = sm.Update(true, false, false, false, thresh, 0.02f);
        Check(!o.TargetHoldActive && !o.ToggleTargetHold && !o.FireNextTarget && !o.SuppressPreviousTarget, "long hold release must NOT switch target");

        // Immediate next tap (e.g. gamepad or Tab right after Steam Overlay closes) works on the very first press
        sm.Update(true, false, true, false, thresh, 0.02f);
        o = sm.Update(true, false, false, false, thresh, 0.02f);
        Check(o.FireNextTarget && !o.TargetHoldActive, "first tap after release must fire NextTarget immediately");

        // 2b. Second long hold (simulating Toggle OFF) emits exactly one more ToggleTargetHold pulse without switching target;
        //     short tap while toggled ON switches target without emitting ToggleTargetHold
        bool toggled = true;
        sm.Update(true, false, true, false, thresh, 0.02f);
        for (int i = 0; i < 3; i++)
        {
            o = sm.Update(true, false, true, false, thresh, 0.02f);
            if (o.ToggleTargetHold) toggled = !toggled;
        }
        o = sm.Update(true, false, false, false, thresh, 0.02f);
        Check(o.FireNextTarget && toggled, "short tap while toggled ON switches target and keeps toggle ON");

        sm.Update(true, false, true, false, thresh, 0.02f);
        for (int i = 0; i < 14; i++)
        {
            o = sm.Update(true, false, true, false, thresh, 0.02f);
            if (o.ToggleTargetHold) toggled = !toggled;
        }
        o = sm.Update(true, false, false, false, thresh, 0.02f);
        Check(!toggled && !o.FireNextTarget, "second long hold toggles OFF without switching target");

        // 3. Idle Shift+Tab (nextTargetDown=false, prevTargetDown=true from idle) must NOT engage or suppress PreviousTarget
        o = sm.Update(true, false, false, true, thresh, 0.02f);
        Check(!o.TargetHoldActive && !o.FireNextTarget && !o.SuppressPreviousTarget, "idle Shift+Tab must pass through to PreviousTarget");

        // 4. Gamepad hold works identically and releases cleanly
        sm.Update(true, false, true, false, thresh, 0.02f);
        for (int i = 0; i < 12; i++) o = sm.Update(true, false, true, false, thresh, 0.02f);
        Check(o.TargetHoldActive && !o.FireNextTarget, "gamepad hold engages cleanly");
        o = sm.Update(true, false, false, false, thresh, 0.02f);
        Check(!o.TargetHoldActive && !o.FireNextTarget && !o.SuppressPreviousTarget, "gamepad hold release does not switch target");

        // 5. Blocked (paused / UI dialog) cancels active hold cleanly without firing NextTarget
        sm.Update(true, false, true, false, thresh, 0.02f);
        o = sm.Update(true, true, true, false, thresh, 0.02f);
        Check(!o.TargetHoldActive && !o.FireNextTarget && !o.SuppressPreviousTarget, "blocked state resets cleanly");
    }
}
