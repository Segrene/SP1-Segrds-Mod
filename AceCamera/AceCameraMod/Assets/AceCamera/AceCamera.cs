// AceCamera.cs - Ace Combat 8 style third-person flight camera mod for SimplePlanes. v1.3
//
// Architecture (zero-fight native hook):
//   - Injects a dedicated "Ace Camera" ChaseCameraController instance right after Chase View in
//     CameraManagerScript._cameraControllers (with centerOnRigidBody: false and our own Func<Transform> callback).
//   - Every time CameraManagerScript.UpdateCamera() runs (both in PostFixedUpdate at 100 Hz and in LateUpdate
//     when Paused or on >100 fps 0-FixedUpdate frames), ChaseCameraController.Update() invokes our callback
//     right after base.Update() processes native mouse/wheel/Rewired inputs.
//   - Inside that callback we consume the incremental look input from _deltaRotation (resetting it to zero),
//     step AceCameraSolver, sync SharedCameraRotation / SharedCameraDistance / _cameraUp / FOV, and return an
//     anchor Transform positioned so ChaseCameraController's remaining lines evaluate as an exact identity to
//     our finalPos and finalRot. Vanilla never overwrites CameraTransform even for a single frame, so
//     CameraScript, TargetBoxScript, TOD_Camera, FlightHUD, MainCamera, and CameraPlane stay 100% locked in sync.
//
// UI / cfg:
//   Shared ModUi.cs (Kit 1.10, internal SgModUi). Screen button on left bar slot 6 (drag to move, Insert hides all).
//   VR headset (1.6): the menu is the "ACE" tab of the shared VR mod tablet instead of the screen button and window.
//   Settings: %USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\AceCamera\acecamera.cfg (live reload within 1 s).
//   All UI text, cfg comments, and logs are English only. C# 7.3 / Unity 2022.3.9f1.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Assets.Game.Weapons;
using Jundroo.SimplePlanes.ModTools;
using Jundroo.SimplePlanes.ModTools.Events;
using Jundroo.SimplePlanes.ModTools.Input;
using Jundroo.SimplePlanes.ModTools.Interfaces;
using Jundroo.SimplePlanes.ModTools.Interfaces.Targeting;
using UnityEngine;
using SgModUi;

[DefaultExecutionOrder(500)]
public partial class AceCamera : MonoBehaviour
{
    public const string Version = "1.6";
    public const string ViewModeName = "Ace Camera";
    const int TerrainLayerMask = 1048576; // 1 << 20 (same as InteractiveCameraController.ForceCameraAboveTerrain)
    const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly CultureInfo IC = CultureInfo.InvariantCulture;
    static AceCamera instance;

    // ---------------- Settings & persistence ----------------
    AceCameraCommon common = new AceCameraCommon();
    List<AceCameraProfile> profiles = AceCameraConfigIO.CreateDefaultProfiles();
    string cfgVersion = "";
    string dir, cfgPath;
    float saveAt = -1f;
    CfgWatcher watcher;

    void EnsureProfilesNonEmpty()
    {
        if (profiles == null || profiles.Count == 0)
        {
            profiles = AceCameraConfigIO.CreateDefaultProfiles();
            common.ActiveProfile = 0;
        }
    }

    int ActiveSlot
    {
        get
        {
            EnsureProfilesNonEmpty();
            return Mathf.Clamp(common.ActiveProfile, 0, profiles.Count - 1);
        }
    }

    AceCameraProfile ActiveProfile
    {
        get
        {
            EnsureProfilesNonEmpty();
            return profiles[ActiveSlot];
        }
    }

    // ---------------- Solver & runtime state ----------------
    readonly AceCameraSolver solver = new AceCameraSolver();
    AceCameraOutput lastOutput;
    bool hasLastOutput;

    Transform dummyAnchor;
    object hookedCamMgr;
    object aceController;
    Func<Transform> realTrackFn;
    Func<Rigidbody> realBodyFn;

    bool restoredDefaultThisLevel;
    bool wasAceSelected;
    bool prevTargetHoldKeyDown;
    bool targetHoldToggledOn;
    readonly PadlockTarget padlockTarget = new PadlockTarget();
    readonly TargetKeyHoldState targetKeyHold = new TargetKeyHoldState();
    bool targetKeyHoldActive;
    bool nextTargetDisabledByUs;
    bool prevTargetDisabledByUs;
    bool pendingManualRecenter;
    Vector2 userDelta = new Vector2(7.5f, 0f);

    int fixedTickCounter;
    int lastSolvedFixedTick = -1;
    float lastWallRealtime = -1f;
    float lastAppliedFov = -1f;
    Vector3 lastCamRight = Vector3.right;
    int fixedCallbacks, lateCallbacks;

    bool floatingOriginSubbed;
    bool levelEventsSubbed;
    string lastTargetName = "";
    string lastErrorNote = "";

    // ---------------- UI (SgModUi Kit 1.6) ----------------
    readonly ModWindow win = new ModWindow(0x4143414D, "AceCamera " + Version) { Width = 360f };
    readonly ScreenButton btn = new ScreenButton(6, "AceCamera");            // 0 VD, 1 HUD, 6 AceCamera
    readonly Toast toast = new Toast("AceCamera", 6);
    readonly NguiBlocker blocker = new NguiBlocker("AceCamera", 2);
    Rect menuOpenRect, buttonRect;
    float drawnScale = 1f;

    int menuFoldSig = -1;
    bool shrinkMenu;
    bool foldCamera = true;
    bool foldFollow = true;
    bool foldRecenter = true;
    bool foldFov = false;
    bool foldTarget = false;
    bool foldAdvanced = false;

    bool profileDropdownOpen;
    Vector2 profileScroll;
    bool renamingProfile;
    string renameDraft = "";
    bool focusRenamePending;
    bool confirmDeleteProfile;
    bool layoutDropdownOpen;
    bool layoutRenaming;
    bool layoutConfirmDelete;
    int layoutProfileCount;
    GUIStyle dropdownBtnStyle;
    GUIStyle dropdownArrowStyle;
    GUIStyle dropdownItemStyle;
    GUIStyle dropdownBoxStyle;

    static readonly string[] PresetLabels = { "Rigid", "Dynamic", "Velocity" };
    static readonly string[] TargetModeNames = { "Hold", "Toggle" };
    static readonly string[] TargetKeyLabels = { "N", "Mid", "M4", "M5", "None" };
    static readonly KeyCode[] TargetKeyChoices = { KeyCode.N, KeyCode.Mouse2, KeyCode.Mouse3, KeyCode.Mouse4, KeyCode.None };

    // ---------------- Reflection cache ----------------
    bool reflected;
    string reflectionMissing = "";

    PropertyInfo pCurrentLevel, pPlayerAircraft;
    PropertyInfo pPaused, pConsoleOpen;
    PropertyInfo pGameInstance, pGameSettings, pSettingsFov;
    PropertyInfo pGameInputsInstance, pNextViewInput, pGameInputId;

    Type tCamMgr, tCamCtrl, tInteractiveCtrl, tChaseCtrl;
    PropertyInfo pCamMgrInstance, pCamMgrChase, pCamMgrController, pCamMgrCamTransform;
    PropertyInfo pCamMgrSharedDist, pCamMgrSharedRot, pCamMgrXrMgr;
    FieldInfo fCamMgrControllers;
    MethodInfo mCamMgrSetFov, mCamMgrSelectCamera, mCamMgrSwitchToViewMode;
    PropertyInfo pXrCamerasEnabled;

    PropertyInfo pCtrlName, pCtrlIsActive, pCtrlAutoSwitchWater;
    MethodInfo mCtrlSetAutoSwitchWater;
    FieldInfo fCtrlAutoSwitchWaterBacking;

    FieldInfo fInterDeltaRot, fInterTargetDist, fInterTargetPosOffset, fInterTouching;
    PropertyInfo pInterLookLR, pInterLookUD;

    ConstructorInfo ctorChasePublic5;
    FieldInfo fChaseCameraUp, fChaseTransformToTrack, fChaseTransformBody;

    // ---------------- Lifecycle ----------------

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(this); return; }
        instance = this;
        if (transform.parent == null) DontDestroyOnLoad(gameObject);
        EnsureDummyAnchor();
    }

    void EnsureDummyAnchor()
    {
        if (dummyAnchor != null) return;
        var go = new GameObject("AceCameraAnchor");
        go.transform.SetParent(transform, false);
        dummyAnchor = go.transform;
    }

    void Start()
    {
        dir = Path.Combine(Application.persistentDataPath, "AceCamera");
        cfgPath = Path.Combine(dir, "acecamera.cfg");
        bool fresh = false;
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            fresh = !File.Exists(cfgPath);
        }
        catch (Exception e) { Show("folder error: " + e.Message); }

        watcher = new CfgWatcher(cfgPath);
        if (LoadConfig() && (fresh || cfgVersion != Version || common.LegacyPreferences)) SaveConfig();
        SubscribeEvents();
    }

    void OnEnable()
    {
        SubscribeEvents();
        if (instance == this) StartCoroutine(RestoreAfterRender());
    }

    void OnDisable()
    {
        StopAllCoroutines();
        ReleaseViewHooks();
        RestoreGameTargetInputs();
        UnsubscribeEvents();
        btn.DestroyVr();
        win.DestroyVr();
        GameKeyboard.Release();
    }

    void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
        {
            RestoreGameTargetInputs();
            prevTargetHoldKeyDown = false;
        }
    }

    void OnDestroy()
    {
        if (instance != this) return;
        RestoreGameTargetInputs();
        UnsubscribeEvents();
        if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); }
        blocker.Destroy();
        btn.DestroyVr();
        win.DestroyVr();
        GameKeyboard.Release();
        instance = null;
    }

    void Show(string msg) { toast.Show(msg, 4f); }
    void MarkDirty() { saveAt = Time.realtimeSinceStartup + 0.5f; }
    void FlushSave() { if (saveAt >= 0f) { saveAt = -1f; SaveConfig(); } }

    void SubscribeEvents()
    {
        try
        {
            var gw = SgServices.Instance.GameWorld;
            if (!floatingOriginSubbed && gw != null)
            {
                gw.FloatingOriginChanged += OnFloatingOriginChanged;
                floatingOriginSubbed = true;
            }
        }
        catch (Exception) { }

        try
        {
            var gs = SgServices.Instance.GameState;
            if (!levelEventsSubbed && gs != null)
            {
                gs.LevelExited += OnLevelReset;
                gs.LevelRestarted += OnLevelReset;
                levelEventsSubbed = true;
            }
        }
        catch (Exception) { }
    }

    void UnsubscribeEvents()
    {
        if (floatingOriginSubbed)
        {
            try
            {
                var gw = SgServices.Instance.GameWorld;
                if (gw != null) gw.FloatingOriginChanged -= OnFloatingOriginChanged;
            }
            catch (Exception) { }
            floatingOriginSubbed = false;
        }

        if (levelEventsSubbed)
        {
            try
            {
                var gs = SgServices.Instance.GameState;
                if (gs != null)
                {
                    gs.LevelExited -= OnLevelReset;
                    gs.LevelRestarted -= OnLevelReset;
                }
            }
            catch (Exception) { }
            levelEventsSubbed = false;
        }
    }

    void OnFloatingOriginChanged(object sender, FloatingOriginChangedEventArgs e)
    {
        if (e == null) return;
        Vector3 delta = e.OldFloatingOriginOffset - e.NewFloatingOriginOffset;
        solver.ApplyFloatingOriginShift(delta);
        padlockTarget.ApplyFloatingOriginShift(delta);
    }

    void OnLevelReset(object sender, EventArgs e)
    {
        // LevelRestarted can arrive after the new manager's first Update.
        // Keep its registration until EnsureInjected sees a different manager.
        ResetFlightState();
    }

    void ResetSessionState()
    {
        ReleaseViewHooks();
        hookedCamMgr = null;
        aceController = null;
        realTrackFn = null;
        realBodyFn = null;
        restoredDefaultThisLevel = false;
        ResetFlightState();
    }

    void ResetFlightState()
    {
        ResetHead();
        RestoreGameTargetInputs();
        wasAceSelected = false;
        targetHoldToggledOn = false;
        prevTargetHoldKeyDown = false;
        targetKeyHoldActive = false;
        pendingManualRecenter = false;
        lastSolvedFixedTick = fixedTickCounter;
        lastWallRealtime = -1f;
        lastAppliedFov = -1f;
        lastCamRight = Vector3.right;
        fixedCallbacks = lateCallbacks = 0;
        hasLastOutput = false;
        solver.Reset();
        padlockTarget.Reset();
    }

    void RestoreGameTargetInputs()
    {
        targetKeyHold.Reset();
        targetKeyHoldActive = false;
        if (!nextTargetDisabledByUs && !prevTargetDisabledByUs) return;
        try
        {
            IGameInputs gi = SgServices.Instance.GameInputs;
            if (gi != null)
            {
                if (nextTargetDisabledByUs && gi.NextTarget != null) gi.NextTarget.Enabled = true;
                if (prevTargetDisabledByUs && gi.PreviousTarget != null) gi.PreviousTarget.Enabled = true;
            }
        }
        catch (Exception) { }
        nextTargetDisabledByUs = false;
        prevTargetDisabledByUs = false;
    }

    // ---------------- Config I/O ----------------

    bool LoadConfig()
    {
        try
        {
            if (watcher != null) watcher.Mark();
            if (!File.Exists(cfgPath))
            {
                common = new AceCameraCommon();
                profiles = AceCameraConfigIO.CreateDefaultProfiles();
                cfgVersion = "";
                return true;
            }

            string[] lines = File.ReadAllLines(cfgPath);
            AceCameraCommon c;
            List<AceCameraProfile> loaded;
            string ver;
            AceCameraConfigIO.Parse(lines, out c, out loaded, out ver, Show);
            common = c;
            profiles = loaded;
            cfgVersion = ver;
            ShareScreenPrefs(ActiveProfile);
            profileDropdownOpen = false;
            renamingProfile = false;
            confirmDeleteProfile = false;
            SyncControllerEnabledState();
            return true;
        }
        catch (Exception e)
        {
            Show("cfg read failed: " + e.Message);
            return false;
        }
    }

    void SaveConfig()
    {
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            EnsureProfilesNonEmpty();
            common.ActiveProfile = Mathf.Clamp(common.ActiveProfile, 0, profiles.Count - 1);
            for (int i = 0; i < profiles.Count; i++) profiles[i].Clamp("Profile " + (i + 1));
            string text = AceCameraConfigIO.Serialize(Version, common, profiles);
            File.WriteAllText(cfgPath, text, new UTF8Encoding(false));
            cfgVersion = Version;
            common.LegacyPreferences = false;
            if (watcher != null) watcher.Mark();
        }
        catch (Exception e)
        {
            Show("cfg save failed: " + e.Message);
        }
    }

    // ---------------- Reflection setup ----------------

    void EnsureReflected()
    {
        if (reflected) return;
        reflected = true;
        var missing = new List<string>();

        Type tLevel = GameUi.FindType("Assets.Scripts.Levels.LevelBase");
        if (tLevel != null)
        {
            pCurrentLevel = tLevel.GetProperty("CurrentLevel", AnyStatic);
            pPlayerAircraft = tLevel.GetProperty("PlayerControlledAircraft", AnyInst);
        }
        if (pCurrentLevel == null || pPlayerAircraft == null) missing.Add("LevelBase");

        Type tPause = GameUi.FindType("Assets.Scripts.Levels.PauseManager");
        if (tPause != null) pPaused = tPause.GetProperty("Paused", AnyStatic);

        Type tConsole = GameUi.FindType("Assets.Scripts.Startup.SimplePlanesDevConsoleScript");
        if (tConsole != null) pConsoleOpen = tConsole.GetProperty("IsConsoleOpen", AnyStatic);

        Type tGame = GameUi.FindType("Assets.Game.Game");
        if (tGame != null)
        {
            pGameInstance = tGame.GetProperty("Instance", AnyStatic);
            pGameSettings = tGame.GetProperty("Settings", AnyInst);
        }
        Type tSettings = GameUi.FindType("Assets.Game.Settings.GameSettings");
        if (tSettings != null) pSettingsFov = tSettings.GetProperty("FieldOfView", AnyInst);

        Type tInputs = GameUi.FindType("Assets.Game.Input.GameInputs");
        if (tInputs != null)
        {
            pGameInputsInstance = tInputs.GetProperty("Instance", AnyStatic);
            pNextViewInput = tInputs.GetProperty("NextView", AnyInst);
            if (pNextViewInput != null)
                pGameInputId = pNextViewInput.PropertyType.GetProperty("Id", AnyInst);
        }

        tCamMgr = GameUi.FindType("Assets.Scripts.Levels.Camera.CameraManagerScript");
        if (tCamMgr != null)
        {
            pCamMgrInstance = tCamMgr.GetProperty("Instance", AnyStatic);
            pCamMgrChase = tCamMgr.GetProperty("ChaseCamera", AnyInst);
            pCamMgrController = tCamMgr.GetProperty("Controller", AnyInst);
            pCamMgrCamTransform = tCamMgr.GetProperty("CameraTransform", AnyInst);
            pCamMgrSharedDist = tCamMgr.GetProperty("SharedCameraDistance", AnyInst);
            pCamMgrSharedRot = tCamMgr.GetProperty("SharedCameraRotation", AnyInst);
            pCamMgrXrMgr = tCamMgr.GetProperty("XRCameraManager", AnyInst);
            if (pCamMgrXrMgr != null)
                pXrCamerasEnabled = pCamMgrXrMgr.PropertyType.GetProperty("XrCamerasEnabled", AnyInst);
            fCamMgrControllers = tCamMgr.GetField("_cameraControllers", AnyInst);
            mCamMgrSetFov = tCamMgr.GetMethod("SetCameraFov", AnyInst, null, new[] { typeof(float) }, null);
            mCamMgrSwitchToViewMode = tCamMgr.GetMethod("SwitchToViewMode", AnyInst, null, new[] { typeof(string), typeof(bool), typeof(bool) }, null);
        }
        if (tCamMgr == null || pCamMgrInstance == null || fCamMgrControllers == null || pCamMgrController == null)
            missing.Add("CameraManagerScript");

        tCamCtrl = GameUi.FindType("Assets.Scripts.Levels.Camera.CameraController");
        if (tCamCtrl != null)
        {
            pCtrlName = tCamCtrl.GetProperty("Name", AnyInst);
            pCtrlIsActive = tCamCtrl.GetProperty("IsActive", AnyInst);
            pCtrlAutoSwitchWater = tCamCtrl.GetProperty("AutoSwitchWhenBelowWater", AnyInst);
            if (pCtrlAutoSwitchWater != null) mCtrlSetAutoSwitchWater = pCtrlAutoSwitchWater.GetSetMethod(true);
            fCtrlAutoSwitchWaterBacking = tCamCtrl.GetField("<AutoSwitchWhenBelowWater>k__BackingField", AnyInst);
            if (tCamMgr != null)
                mCamMgrSelectCamera = tCamMgr.GetMethod("SelectCamera", AnyInst, null, new[] { tCamCtrl, typeof(bool), typeof(bool) }, null);
        }
        if (tCamCtrl == null || pCtrlName == null || pCtrlIsActive == null) missing.Add("CameraController");

        tInteractiveCtrl = GameUi.FindType("Assets.Scripts.Levels.Camera.InteractiveCameraController");
        if (tInteractiveCtrl != null)
        {
            fInterDeltaRot = tInteractiveCtrl.GetField("_deltaRotation", AnyInst);
            fInterTargetDist = tInteractiveCtrl.GetField("_targetDistance", AnyInst);
            fInterTargetPosOffset = tInteractiveCtrl.GetField("_targetPositionOffset", AnyInst);
            fInterTouching = tInteractiveCtrl.GetField("_touching", AnyInst);
            pInterLookLR = tInteractiveCtrl.GetProperty("CameraLookLeftRightAxis", AnyInst);
            pInterLookUD = tInteractiveCtrl.GetProperty("CameraLookUpDownAxis", AnyInst);
        }
        if (tInteractiveCtrl == null || fInterDeltaRot == null || fInterTargetDist == null)
            missing.Add("InteractiveCameraController");

        tChaseCtrl = GameUi.FindType("Assets.Scripts.Levels.Camera.ChaseCameraController");
        if (tChaseCtrl != null)
        {
            fChaseCameraUp = tChaseCtrl.GetField("_cameraUp", AnyInst);
            fChaseTransformToTrack = tChaseCtrl.GetField("_transformToTrack", AnyInst);
            fChaseTransformBody = tChaseCtrl.GetField("_transformBody", AnyInst);
            if (tCamMgr != null)
            {
                ctorChasePublic5 = tChaseCtrl.GetConstructor(AnyInst, null,
                    new[] { tCamMgr, typeof(bool), typeof(float), typeof(Func<Transform>), typeof(Func<Rigidbody>) }, null);
            }
        }
        if (tChaseCtrl == null || ctorChasePublic5 == null || fChaseTransformToTrack == null)
            missing.Add("ChaseCameraController");

        reflectionMissing = string.Join(", ", missing.ToArray());
        if (reflectionMissing.Length > 0)
            Show("game internals not found: " + reflectionMissing);
    }

    static bool Alive(object o)
    {
        if (o == null) return false;
        var u = o as UnityEngine.Object;
        return !ReferenceEquals(u, null) ? u != null : true;
    }

    object GetCameraManager()
    {
        EnsureReflected();
        if (pCamMgrInstance == null) return null;
        try
        {
            object m = pCamMgrInstance.GetValue(null, null);
            return Alive(m) ? m : null;
        }
        catch (Exception) { return null; }
    }

    IAircraftScript GetPlayerAircraft()
    {
        EnsureReflected();
        if (pCurrentLevel == null || pPlayerAircraft == null) return null;
        try
        {
            object lvl = pCurrentLevel.GetValue(null, null);
            if (!Alive(lvl)) return null;
            object a = pPlayerAircraft.GetValue(lvl, null);
            return Alive(a) ? a as IAircraftScript : null;
        }
        catch (Exception) { return null; }
    }

    bool IsGamePaused()
    {
        if (pPaused != null)
        {
            try
            {
                object v = pPaused.GetValue(null, null);
                if (v is bool) return (bool)v;
            }
            catch (Exception) { }
        }
        return Time.timeScale <= 0.0001f;
    }

    bool IsDevConsoleOpen()
    {
        if (pConsoleOpen != null)
        {
            try
            {
                object v = pConsoleOpen.GetValue(null, null);
                if (v is bool) return (bool)v;
            }
            catch (Exception) { }
        }
        return false;
    }

    float GetGameBaseFov()
    {
        if (pGameInstance != null && pGameSettings != null && pSettingsFov != null)
        {
            try
            {
                object g = pGameInstance.GetValue(null, null);
                object s = g != null ? pGameSettings.GetValue(g, null) : null;
                object f = s != null ? pSettingsFov.GetValue(s, null) : null;
                if (f is float && (float)f > 10f && (float)f < 150f) return (float)f;
            }
            catch (Exception) { }
        }
        return 60f;
    }

    bool IsXrActive(object camMgr)
    {
        if (camMgr == null || pCamMgrXrMgr == null || pXrCamerasEnabled == null) return false;
        try
        {
            object xr = pCamMgrXrMgr.GetValue(camMgr, null);
            object en = Alive(xr) ? pXrCamerasEnabled.GetValue(xr, null) : null;
            return en is bool && (bool)en;
        }
        catch (Exception) { return false; }
    }

    string GetNextViewPrefKey()
    {
        if (pGameInputsInstance == null || pNextViewInput == null || pGameInputId == null) return null;
        try
        {
            object gi = pGameInputsInstance.GetValue(null, null);
            object nv = gi != null ? pNextViewInput.GetValue(gi, null) : null;
            return nv != null ? pGameInputId.GetValue(nv, null) as string : null;
        }
        catch (Exception) { return null; }
    }

    // ---------------- View mode injection ----------------

    void EnsureInjected(object camMgr)
    {
        if (!Alive(camMgr))
        {
            if (hookedCamMgr != null) ResetSessionState();
            return;
        }

        if (!ReferenceEquals(camMgr, hookedCamMgr))
        {
            ResetSessionState();
            hookedCamMgr = camMgr;
        }

        if (aceController != null)
        {
            SyncControllerEnabledState();
            return;
        }

        if (reflectionMissing.Length > 0) return;

        try
        {
            EnsureDummyAnchor();
            var list = fCamMgrControllers.GetValue(camMgr) as IList;
            object chase = pCamMgrChase != null ? pCamMgrChase.GetValue(camMgr, null) : null;
            if (list == null || list.Count == 0 || chase == null) return; // CameraManagerScript.Start() hasn't populated yet

            var trackFn = fChaseTransformToTrack.GetValue(chase) as Func<Transform>;
            var bodyFn = fChaseTransformBody != null ? fChaseTransformBody.GetValue(chase) as Func<Rigidbody> : null;
            if (trackFn == null) return;
            if (bodyFn == null) bodyFn = () => null;

            realTrackFn = trackFn;
            realBodyFn = bodyFn;

            float startDist = 18f;
            object rawDist = fInterTargetDist.GetValue(chase);
            if (rawDist is float && (float)rawDist >= 1.5f) startDist = (float)rawDist;

            // Pass centerOnRigidBody: false and our ResolveAnchorCallback as _transformToTrack so
            // ChaseCameraController.Update() invokes our solver synchronously inside CameraManagerScript.UpdateCamera().
            // We still pass realBodyFn so ChaseCameraController.AngularVelocity works accurately.
            Func<Transform> anchorCallback = ResolveAnchorCallback;
            object ctrl = ctorChasePublic5.Invoke(new object[] { camMgr, false, startDist, anchorCallback, realBodyFn });
            if (ctrl == null) return;

            pCtrlName.SetValue(ctrl, ViewModeName, null);
            pCtrlIsActive.SetValue(ctrl, common.Enabled, null);
            DisableAutoSwitchBelowWater(ctrl);
            fInterDeltaRot.SetValue(ctrl, Vector2.zero);
            userDelta = new Vector2(ActiveProfile.BasePitch, 0f);

            int chaseIdx = list.IndexOf(chase);
            if (chaseIdx >= 0 && chaseIdx + 1 <= list.Count)
                list.Insert(chaseIdx + 1, ctrl);
            else
                list.Add(ctrl);

            aceController = ctrl;

            // Optional flight startup override never writes the game default.
            if (!restoredDefaultThisLevel && common.Enabled && !IsXrActive(camMgr))
            {
                restoredDefaultThisLevel = true;
                string prefKey = GetNextViewPrefKey();
                if (!IsSpecialView(camMgr) && (common.StartInAce || (!string.IsNullOrEmpty(prefKey) && PlayerPrefs.GetString(prefKey, "") == ViewModeName)))
                {
                    SelectAceCamera(camMgr, false, false);
                }
            }
        }
        catch (Exception e)
        {
            lastErrorNote = "inject failed: " + e.Message;
            Show(lastErrorNote);
        }
    }

    void DisableAutoSwitchBelowWater(object ctrl)
    {
        try
        {
            if (mCtrlSetAutoSwitchWater != null)
                mCtrlSetAutoSwitchWater.Invoke(ctrl, new object[] { false });
            else if (fCtrlAutoSwitchWaterBacking != null)
                fCtrlAutoSwitchWaterBacking.SetValue(ctrl, false);
        }
        catch (Exception) { }
    }

    void SyncControllerEnabledState()
    {
        if (aceController == null || pCtrlIsActive == null) return;
        try
        {
            pCtrlIsActive.SetValue(aceController, common.Enabled, null);
            if (!common.Enabled && Alive(hookedCamMgr) && IsAceCameraSelected(hookedCamMgr))
            {
                if (!IsXrActive(hookedCamMgr) && mCamMgrSetFov != null) mCamMgrSetFov.Invoke(hookedCamMgr, new object[] { GetGameBaseFov() });
                if (mCamMgrSwitchToViewMode != null)
                    mCamMgrSwitchToViewMode.Invoke(hookedCamMgr, new object[] { "Chase View", true, false });
                wasAceSelected = false;
                solver.Reset();
                padlockTarget.Reset();
            }
        }
        catch (Exception) { }
    }

    void SelectAceCamera(object camMgr, bool saveAsDefault, bool displayMessage)
    {
        if (!Alive(camMgr) || aceController == null || !common.Enabled) return;
        try
        {
            if (mCamMgrSelectCamera != null)
                mCamMgrSelectCamera.Invoke(camMgr, new object[] { aceController, saveAsDefault, displayMessage });
            else if (mCamMgrSwitchToViewMode != null)
                mCamMgrSwitchToViewMode.Invoke(camMgr, new object[] { ViewModeName, displayMessage, saveAsDefault });
        }
        catch (Exception e)
        {
            lastErrorNote = "select failed: " + e.Message;
        }
    }

    bool IsAceCameraSelected(object camMgr)
    {
        if (!Alive(camMgr) || aceController == null || pCamMgrController == null) return false;
        try
        {
            return ReferenceEquals(pCamMgrController.GetValue(camMgr, null), aceController);
        }
        catch (Exception) { return false; }
    }

    // ---------------- Physics tick counter & Frame Update ----------------

    void FixedUpdate()
    {
        // Always runs before PhysX and WaitForFixedUpdate in Unity's PlayerLoop, letting
        // ResolveAnchorCallback distinguish PostFixedUpdate calls from 0-FixedUpdate / Paused LateUpdate calls.
        fixedTickCounter++;
    }

    void Update()
    {
        RestoreHead();
        GameKeyboard.Update();

        if (saveAt >= 0f && Time.realtimeSinceStartup >= saveAt)
        {
            saveAt = -1f;
            SaveConfig();
        }
        if (watcher != null && watcher.Changed() && saveAt < 0f)
        {
            if (LoadConfig()) Show("cfg reloaded");
        }

        HandleHotkeys();

        if (!GameUi.InLevel)
        {
            if (hookedCamMgr != null) ResetSessionState();
            return;
        }

        object camMgr = GetCameraManager();
        EnsureInjected(camMgr);
        RefreshViews(camMgr);

        if (wasAceSelected && (!Alive(camMgr) || !IsAceCameraSelected(camMgr)))
        {
            wasAceSelected = false;
            targetHoldToggledOn = false;
            lastAppliedFov = -1f;
            lastWallRealtime = -1f;
            solver.Reset();
            padlockTarget.Reset();
        }

        UpdateTargetHoldInput(camMgr);
    }

    void LateUpdate()
    {
        ApplyHead();
        if (GameUi.HmdActive)
        {
            // VR (Kit 1.8): the ACE tab of the shared VR tablet instead of the screen button and window
            blocker.HideAll();
            bool showUi = !GameUi.HideModUi;
            float s = UiScale;
            if (btn.SyncVr(showUi && ActiveProfile.ShowButton, "ACE", common.Enabled, win.Open, s) == ScreenButton.Clicked) ToggleMenu();
            bool wasOpen = win.Open;
            win.SyncVr(DrawMenuWindow, showUi, s, btn.Slot);
            if (wasOpen && !win.Open) MenuClosed();
            toast.SyncVr();
            return;
        }
        btn.DestroyVr();
        win.DestroyVr();
        blocker.Set(0, menuOpenRect.width > 0f, menuOpenRect, drawnScale);
        blocker.Set(1, buttonRect.width > 0f, buttonRect, drawnScale);
    }

    void HandleHotkeys()
    {
        if (!Application.isFocused || Keys.Blocked()) return;

        AceCameraProfile bindings = ActiveProfile;
        if (Keys.Pressed(bindings.KeyButton))
        {
            bindings.ShowButton = !bindings.ShowButton;
            ShareScreenPrefs(bindings);
            MarkDirty();
            // Insert hides the open menu with the button and brings it back (Kit 1.6)
            bool wasOpen = win.Open;
            win.FollowButton(bindings.ShowButton);
            if (wasOpen && !win.Open) MenuClosed();
        }
        if (Keys.Pressed(bindings.KeyMenu))
        {
            ToggleMenu();
        }
        if (Keys.Pressed(bindings.KeyProfile) && profiles.Count > 1)
        {
            SetActiveProfileSlot((ActiveSlot + 1) % profiles.Count, true);
        }
        if (GameUi.InLevel && common.Enabled && Keys.Pressed(bindings.KeyView))
        {
            object camMgr = GetCameraManager();
            EnsureInjected(camMgr);
            SelectAceCamera(camMgr, true, true);
        }
        if (GameUi.InLevel && common.Enabled && Keys.Pressed(bindings.KeyRecenter))
        {
            pendingManualRecenter = true;
        }
    }

    bool HasAliveTarget()
    {
        IAircraftScript aircraft = GetPlayerAircraft();
        if (aircraft == null) return false;
        ITargetingSystem ts = aircraft.TargetingSystem;
        ITarget t = ts != null ? ts.CurrentTarget : null;
        return PadlockTarget.TryLivePosition(t, out _);
    }

    void UpdateTargetHoldInput(object camMgr)
    {
        bool uiBlocked = GUIUtility.keyboardControl != 0 || GameUi.NguiTyping || GameUi.DialogOpen || GameUi.MenuOpen || IsDevConsoleOpen();
        bool inAce = common.Enabled && IsAceCameraSelected(camMgr);
        bool toggleMode = ActiveProfile.TargetHoldToggle;
        // Resolve clears the toggle only after any post-destruction tracking ends.
        if (!inAce || !ActiveProfile.TargetHoldEnabled || !toggleMode)
        {
            targetHoldToggledOn = false;
        }

        // 1. Dedicated padlock key (N / Mid / M4 / M5 / custom KeyCode)
        if (!inAce || !ActiveProfile.TargetHoldEnabled || uiBlocked || ActiveProfile.KeyTargetHold == KeyCode.None)
        {
            prevTargetHoldKeyDown = false;
        }
        else
        {
            bool down = Input.GetKey(ActiveProfile.KeyTargetHold);
            if (toggleMode && down && !prevTargetHoldKeyDown)
            {
                if (targetHoldToggledOn) targetHoldToggledOn = false;
                else if (HasAliveTarget()) targetHoldToggledOn = true;
            }
            prevTargetHoldKeyDown = down;
        }

        // 2. Game Next-Target key tap/hold intercept (short tap = NextTarget, long hold = Target Hold / toggle)
        if (!Application.isFocused || !inAce || !ActiveProfile.TargetHoldEnabled)
        {
            RestoreGameTargetInputs();
            return;
        }

        IGameInputs gi = null;
        try { gi = SgServices.Instance.GameInputs; } catch (Exception) { }
        IGameInput nextIn = gi != null ? gi.NextTarget : null;
        IGameInput prevIn = gi != null ? gi.PreviousTarget : null;
        if (!ActiveProfile.TargetKeyHoldEnabled)
        {
            RestoreGameTargetInputs();
            if (!uiBlocked && ((nextIn != null && nextIn.GetButtonDownIfEnabled()) ||
                               (prevIn != null && prevIn.GetButtonDownIfEnabled())))
                padlockTarget.Reset();
            return;
        }
        if (nextIn == null)
        {
            RestoreGameTargetInputs();
            return;
        }

        // Guard against 1-frame latch: only disable NextTarget on a frame where it isn't currently held down.
        if (!nextTargetDisabledByUs)
        {
            if (!nextIn.Enabled || nextIn.GetButton()) return;
            nextIn.Enabled = false;
            nextTargetDisabledByUs = true;
        }
        else if (nextIn.Enabled)
        {
            nextIn.Enabled = false;
        }

        bool paused = IsGamePaused();
        bool prevTargetDown = prevIn != null && prevIn.GetButton();
        TargetKeyHoldOutput keyOut = targetKeyHold.Update(
            true,
            uiBlocked || paused,
            nextIn.GetButton(),
            prevTargetDown,
            ActiveProfile.TargetKeyHoldTime,
            Time.unscaledDeltaTime);

        if (toggleMode)
        {
            targetKeyHoldActive = false;
            if (keyOut.ToggleTargetHold)
            {
                if (targetHoldToggledOn) targetHoldToggledOn = false;
                else if (HasAliveTarget()) targetHoldToggledOn = true;
            }
        }
        else
        {
            targetKeyHoldActive = keyOut.TargetHoldActive;
        }

        // Tab + Left Shift hold preservation: suppress Rewired's Shift+Tab -> PreviousTarget while Tab hold is active.
        if (prevIn != null)
        {
            if (keyOut.SuppressPreviousTarget)
            {
                if (prevIn.Enabled)
                {
                    prevIn.Enabled = false;
                    prevTargetDisabledByUs = true;
                }
            }
            else if (prevTargetDisabledByUs)
            {
                prevIn.Enabled = true;
                prevTargetDisabledByUs = false;
            }
        }

        if (keyOut.FireNextTarget || (!uiBlocked && !paused && !keyOut.SuppressPreviousTarget &&
                                      prevIn != null && prevIn.GetButtonDownIfEnabled()))
            padlockTarget.Reset();

        if (keyOut.FireNextTarget)
        {
            IAircraftScript aircraft = GetPlayerAircraft();
            if (aircraft != null && aircraft.TargetingSystem != null)
            {
                try { aircraft.TargetingSystem.NextTarget(); } catch (Exception) { }
            }
        }
    }

    void SetActiveProfileSlot(int nextSlot, bool announce)
    {
        EnsureProfilesNonEmpty();
        nextSlot = Mathf.Clamp(nextSlot, 0, profiles.Count - 1);
        confirmDeleteProfile = false;
        if (common.ActiveProfile == nextSlot) return;
        common.ActiveProfile = nextSlot;
        renamingProfile = false;
        if (!ActiveProfile.TargetHoldToggle) targetHoldToggledOn = false;
        if (!ActiveProfile.AutoRecenter) userDelta.x = ActiveProfile.BasePitch;
        MarkDirty();
        if (announce) Show("Profile: " + ActiveProfile.Name);
    }

    void AddNewProfile()
    {
        EnsureProfilesNonEmpty();
        int newIdx;
        if (!AceCameraConfigIO.AddProfile(profiles, ActiveSlot, out newIdx))
        {
            Show("max " + AceCameraCommon.MaxProfiles + " profiles reached");
            return;
        }
        common.ActiveProfile = newIdx;
        profileDropdownOpen = false;
        confirmDeleteProfile = false;
        renamingProfile = false;
        if (!ActiveProfile.TargetHoldToggle) targetHoldToggledOn = false;
        if (!ActiveProfile.AutoRecenter) userDelta.x = ActiveProfile.BasePitch;
        MarkDirty();
        Show("Added: " + ActiveProfile.Name);
    }

    void RemoveActiveProfile()
    {
        EnsureProfilesNonEmpty();
        if (profiles.Count <= 1) return;
        string removedName = ActiveProfile.Name;
        int active = ActiveSlot;
        if (!AceCameraConfigIO.RemoveProfile(profiles, active, ref active)) return;
        common.ActiveProfile = active;
        profileDropdownOpen = false;
        confirmDeleteProfile = false;
        renamingProfile = false;
        if (!ActiveProfile.TargetHoldToggle) targetHoldToggledOn = false;
        if (!ActiveProfile.AutoRecenter) userDelta.x = ActiveProfile.BasePitch;
        MarkDirty();
        Show("Removed: " + removedName);
    }

    void ApplyPresetToActiveSlot(AceCameraPreset preset)
    {
        EnsureProfilesNonEmpty();
        AceCameraProfile target = ActiveProfile;
        target.CopyMotionFrom(AceCameraProfile.CreatePreset(preset));
        profileDropdownOpen = false;
        confirmDeleteProfile = false;
        if (!target.TargetHoldToggle) targetHoldToggledOn = false;
        if (!target.AutoRecenter) userDelta.x = target.BasePitch;
        MarkDirty();
        Show(target.Name + " <- " + PresetLabels[(int)preset]);
    }

    // ---------------- Native callback invoked inside ChaseCameraController.Update() ----------------

    // Optional, pull-based motion. A provider returns local angular offsets (degrees)
    // for the current pose. No cross-mod references or persistent camera offsets.
    Func<Quaternion, Vector3> weatherMotion;
    float nextWeatherProbe;

    Vector3 ReadWeatherMotion(Quaternion frame)
    {
        try
        {
            if (weatherMotion == null && Time.realtimeSinceStartup >= nextWeatherProbe)
            {
                nextWeatherProbe = Time.realtimeSinceStartup + 5f;
                Type provider = GameUi.FindType("WutheringWinds");
                var sample = provider?.GetMethod("SampleCameraMotion", BindingFlags.Static | BindingFlags.Public,
                    null, new[] { typeof(Quaternion) }, null);
                if (sample != null && sample.ReturnType == typeof(Vector3))
                    weatherMotion = (Func<Quaternion, Vector3>)Delegate.CreateDelegate(typeof(Func<Quaternion, Vector3>), sample);
            }
            return weatherMotion != null ? weatherMotion(frame) : Vector3.zero;
        }
        catch (Exception e)
        {
            weatherMotion = null;
            nextWeatherProbe = Time.realtimeSinceStartup + 10f;
            lastErrorNote = "Weather motion: " + e.Message;
            return Vector3.zero;
        }
    }

    Transform ResolveAnchorCallback()
    {
        EnsureDummyAnchor();
        Transform realTf = realTrackFn != null ? realTrackFn() : null;
        if (realTf == null || !Alive(hookedCamMgr) || aceController == null)
        {
            return realTf != null ? realTf : dummyAnchor;
        }

        try
        {
            // Detect fresh entry into Ace Camera
            if (!wasAceSelected)
            {
                wasAceSelected = true;
                solver.Reset();
                padlockTarget.Reset();
                lastAppliedFov = -1f;
                lastSolvedFixedTick = fixedTickCounter;
                lastWallRealtime = Time.realtimeSinceStartup;
                targetHoldToggledOn = false;
                userDelta = new Vector2(ActiveProfile.BasePitch, 0f);
                fInterDeltaRot.SetValue(aceController, Vector2.zero);
            }

            // Pull incremental user look input accumulated by InteractiveCameraController since last callback
            Vector2 inputDelta = (Vector2)fInterDeltaRot.GetValue(aceController);
            fInterDeltaRot.SetValue(aceController, Vector2.zero);

            bool deltaMoved = inputDelta.sqrMagnitude > 1e-6f;
            if (deltaMoved)
            {
                userDelta.x = Mathf.Clamp(userDelta.x + inputDelta.x, -89f, 89f);
                userDelta.y = AceCameraSolver.NormalizeAngle180(userDelta.y + inputDelta.y);
            }

            Rigidbody rb = realBodyFn != null ? realBodyFn() : null;
            Vector3 craftPos = rb != null ? rb.transform.position : realTf.position;
            Quaternion craftRot = realTf.rotation;

            IAircraftScript aircraft = GetPlayerAircraft();
            Vector3 worldVel = rb != null ? rb.velocity : Vector3.zero;
            Vector3 airVel = worldVel;
            if (aircraft != null)
            {
                worldVel = aircraft.Velocity;
                airVel = aircraft.Velocity - aircraft.WindVelocity;
            }

            float targetDist = (float)fInterTargetDist.GetValue(aceController);
            Vector3 panOffset = fInterTargetPosOffset != null ? (Vector3)fInterTargetPosOffset.GetValue(aceController) * 0.5f : Vector3.zero;
            bool touching = fInterTouching != null && (bool)fInterTouching.GetValue(aceController);
            float lookLR = pInterLookLR != null ? (float)pInterLookLR.GetValue(aceController, null) : 0f;
            float lookUD = pInterLookUD != null ? (float)pInterLookUD.GetValue(aceController, null) : 0f;
            bool userLooking = touching || Mathf.Abs(lookLR) > 0.001f || Mathf.Abs(lookUD) > 0.001f || deltaMoved;

            var selected = aircraft?.TargetingSystem?.CurrentTarget;

            bool uiBlocked = GUIUtility.keyboardControl != 0 || GameUi.NguiTyping || GameUi.DialogOpen || GameUi.MenuOpen || IsDevConsoleOpen();
            bool keyDown = !uiBlocked && ActiveProfile.KeyTargetHold != KeyCode.None && Input.GetKey(ActiveProfile.KeyTargetHold);
            bool targetHoldReq = ActiveProfile.TargetHoldToggle
                ? targetHoldToggledOn
                : (keyDown || targetKeyHoldActive);

            bool paused = IsGamePaused();
            int pendingTicks = fixedTickCounter - lastSolvedFixedTick;
            float simDt = 0f;
            if (pendingTicks > 0)
            {
                lastSolvedFixedTick = fixedTickCounter;
                if (!paused) simDt = Mathf.Clamp(pendingTicks * Time.fixedDeltaTime, 0f, 0.1f);
                fixedCallbacks++;
            }
            else
            {
                lateCallbacks++;
            }

            float nowRt = Time.realtimeSinceStartup;
            float wallDt = lastWallRealtime >= 0f ? Mathf.Clamp(nowRt - lastWallRealtime, 0f, 0.1f) : Time.unscaledDeltaTime;
            lastWallRealtime = nowRt;

            bool hasTarget = padlockTarget.Resolve(selected, craftPos + panOffset,
                ActiveProfile.TargetHoldEnabled && targetHoldReq, ActiveProfile.TargetAfterDeath,
                paused ? 0f : wallDt, simDt, out var targetPos);
            if (!hasTarget) targetHoldToggledOn = false;
            lastTargetName = padlockTarget.AfterDeath ? "Destroyed" : hasTarget ? selected.TargetType.ToString() : "";

            var input = new AceCameraInput
            {
                CraftPosition = craftPos,
                FocalPosition = realTf.position,
                CraftRotation = craftRot,
                AirVelocity = airVel,
                WorldVelocity = worldVel,
                Gravity = Physics.gravity,
                ManualPanOffset = panOffset,
                DeltaRotation = userDelta,
                TargetDistance = targetDist,
                BaseFov = GetGameBaseFov(),
                UserLooking = userLooking,
                ForceRecenter = pendingManualRecenter,
                TargetHoldRequested = targetHoldReq,
                HasTarget = hasTarget,
                TargetPosition = targetPos,
                Paused = paused,
                SimDt = simDt,
                WallDt = wallDt,
                Profile = ActiveProfile
            };
            pendingManualRecenter = false;

            AceCameraOutput output = solver.Step(input);
            lastOutput = output;
            hasLastOutput = true;
            userDelta = output.UpdatedDeltaRotation;

            // Apply terrain & sea clearance with slightly larger margin than vanilla's 0.50 m
            // so ChaseCameraController's ForceCameraAboveTerrain(position) stays a clean no-op.
            Vector3 finalPos = output.CameraPosition;
            Quaternion finalRot = output.CameraRotation;
            ApplyTerrainAndSeaClearance(craftPos, output.LookAtReference, ref finalPos, ref finalRot);
            bool xr = IsXrActive(hookedCamMgr) || GameUi.HmdActive;
            if (!paused && !xr)
                finalRot = AceCameraSolver.ApplyExternalMotion(finalRot, ReadWeatherMotion(finalRot),
                    output.PadlockBlend, userLooking, ActiveProfile.LevelHorizon);
            if (ActiveProfile.LevelHorizon)
            {
                Transform camTf = pCamMgrCamTransform != null ? pCamMgrCamTransform.GetValue(hookedCamMgr, null) as Transform : null;
                Vector3 prevRight = camTf != null ? camTf.right : lastCamRight;
                finalRot = AceCameraSolver.LevelRoll(finalRot, prevRight);
            }
            lastCamRight = finalRot * Vector3.right;

            float dist = Mathf.Max(output.CameraDistance, 1.5f);
            Vector3 finalUp = finalRot * Vector3.up;

            // Configure ChaseCameraController state + dummyAnchor so lines 64-85 of ChaseCameraController.Update()
            // evaluate identically to CameraTransform.position = finalPos and CameraTransform.rotation = finalRot:
            //   _deltaRotation == (0,0)  => b = dummyAnchor.rotation == finalRot
            //   SharedCameraRotation == finalRot => Slerp(finalRot, finalRot, 3*dt) == finalRot
            //   SharedCameraDistance == dist
            //   dummyAnchor.position = finalPos + finalRot*forward*dist - panOffset
            //     => position = finalPos + finalRot*forward*dist
            //     => CameraTransform.position = position - finalRot*forward*dist == finalPos
            //   _cameraUp == finalUp, dummyAnchor.up == finalUp => Lerp(finalUp, finalUp, 3*dt) == finalUp
            //   CameraTransform.LookAt(position, finalUp) == finalRot
            if (pCamMgrSharedDist != null) pCamMgrSharedDist.SetValue(hookedCamMgr, dist, null);
            if (pCamMgrSharedRot != null) pCamMgrSharedRot.SetValue(hookedCamMgr, finalRot, null);
            if (fChaseCameraUp != null) fChaseCameraUp.SetValue(aceController, finalUp);

            dummyAnchor.position = finalPos + (finalRot * Vector3.forward) * dist - panOffset;
            dummyAnchor.rotation = finalRot;

            // Apply dynamic FOV synchronously to both MainCamera and CameraPlane
            if (xr) lastAppliedFov = -1f;
            else if (mCamMgrSetFov != null && (lastAppliedFov < 0f || Mathf.Abs(output.FieldOfView - lastAppliedFov) > 0.01f))
            {
                mCamMgrSetFov.Invoke(hookedCamMgr, new object[] { output.FieldOfView });
                lastAppliedFov = output.FieldOfView;
            }

            return dummyAnchor;
        }
        catch (Exception e)
        {
            lastErrorNote = "callback error: " + e.Message;
            return realTf;
        }
    }

    void ApplyTerrainAndSeaClearance(Vector3 craftPos, Vector3 lookRef, ref Vector3 camPos, ref Quaternion camRot)
    {
        bool pushed = false;

        // Sea level floor (+0.55 m margin > CameraManagerScript's +0.50 m)
        try
        {
            float? seaLevel = SgServices.Instance.GameWorld.FloatingOriginSeaLevel;
            if (seaLevel.HasValue)
            {
                float minY = seaLevel.Value + 0.55f;
                if (camPos.y < minY)
                {
                    camPos.y = minY;
                    pushed = true;
                }
            }
        }
        catch (Exception) { }

        // Terrain raycast from aircraft anchor toward camera (+0.65 m margin > vanilla +0.50 m)
        Vector3 offset = (camPos - new Vector3(0f, 0.55f, 0f)) - craftPos;
        float dist = offset.magnitude;
        if (dist > 0.5f)
        {
            RaycastHit hit;
            if (Physics.Raycast(craftPos, offset / dist, out hit, dist, TerrainLayerMask, QueryTriggerInteraction.Ignore))
            {
                camPos = hit.point + Vector3.up * 0.65f;
                pushed = true;
            }
        }

        if (pushed)
        {
            Vector3 toLook = lookRef - camPos;
            if (toLook.sqrMagnitude > 0.01f)
            {
                Vector3 up = camRot * Vector3.up;
                Vector3 projUp = up - toLook.normalized * Vector3.Dot(up, toLook.normalized);
                if (projUp.sqrMagnitude < 1e-4f) projUp = Vector3.up;
                camRot = Quaternion.LookRotation(toLook.normalized, projUp.normalized);
            }
        }
    }

    // ---------------- UI ----------------

    float UiScale { get { return Ui.Scale(ActiveProfile.UiScale); } }

    // The screen button (position, visibility) and the UI size are one setting for the whole mod, so switching
    // profiles never moves or hides the button. The cfg still stores them in every profile section (same values).
    void ShareScreenPrefs(AceCameraProfile from)
    {
        if (from == null || profiles == null) return;
        for (int i = 0; i < profiles.Count; i++)
        {
            AceCameraProfile p = profiles[i];
            if (p == null || ReferenceEquals(p, from)) continue;
            p.UiScale = from.UiScale;
            p.ShowButton = from.ShowButton;
            p.ButtonPos = from.ButtonPos;
        }
    }

    void ToggleMenu()
    {
        win.Toggle();
        if (!win.Open) MenuClosed();
    }

    void MenuClosed()
    {
        profileDropdownOpen = false;
        renamingProfile = false;
        confirmDeleteProfile = false;
        FlushSave();
    }

    void EnsureDropdownStyles()
    {
        if (dropdownBtnStyle == null)
        {
            dropdownBtnStyle = new GUIStyle(GUI.skin.button)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };
            dropdownBtnStyle.padding = new RectOffset(8, 22, dropdownBtnStyle.padding.top, dropdownBtnStyle.padding.bottom);
        }
        if (dropdownArrowStyle == null)
        {
            dropdownArrowStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter
            };
        }
        if (dropdownItemStyle == null)
        {
            dropdownItemStyle = new GUIStyle(GUI.skin.button)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };
            dropdownItemStyle.padding = new RectOffset(8, 8, 3, 3);
            dropdownItemStyle.margin = new RectOffset(2, 2, 1, 1);
        }
        if (dropdownBoxStyle == null)
        {
            dropdownBoxStyle = new GUIStyle(GUI.skin.box);
            dropdownBoxStyle.padding = new RectOffset(4, 4, 4, 4);
            dropdownBoxStyle.margin = new RectOffset((int)Ui.ChoiceLabelWidth + 4, 4, 2, 4);
        }
    }

    void OnGUI()
    {
        GUI.depth = -10;
        float s = UiScale;
        drawnScale = s;
        menuOpenRect = buttonRect = new Rect();
        if (GameUi.HideModUi) return;
        if (GameUi.HmdActive) return;   // VR: the menu is on the tablet (LateUpdate)

        Matrix4x4 oldMatrix = Ui.PushScale(s);
        float w = Screen.width / s, h = Screen.height / s;

        if (ActiveProfile.ShowButton)
        {
            btn.Pos = ActiveProfile.ButtonPos;
            string label = common.Enabled
                ? ("CAM " + (ActiveSlot + 1))
                : "CAM";
            int r = btn.Draw(label, common.Enabled, win.Open, w, h);
            ActiveProfile.ButtonPos = btn.Pos;
            if (r == ScreenButton.Clicked) ToggleMenu();
            else if (r == ScreenButton.Moved)
            {
                ShareScreenPrefs(ActiveProfile);
                if (!win.Open) win.Unplace();   // reopen beside the moved button
                MarkDirty();
            }
            buttonRect = btn.Rect;
        }

        if (shrinkMenu && Event.current.type == EventType.Layout)
        {
            shrinkMenu = false;
            win.Rect.height = 10f;
        }

        menuOpenRect = win.Draw(
            DrawMenuWindow,
            ActiveProfile.ShowButton ? btn.Rect : new Rect(),
            new Vector2(Mathf.Round(w * 0.5f - win.Width * 0.5f), 60f),
            w, h);

        GUI.matrix = oldMatrix;
        toast.Draw(s);
    }

    bool MenuToggle(bool v, string label)
    {
        if (Ui.Toggle(ref v, label)) MarkDirty();
        return v;
    }

    float MenuRange(string label, float value, float min, float max, float step, string shown)
    {
        float v = value;
        if (Ui.Range(label, ref v, min, max, step, shown)) MarkDirty();
        return v;
    }

    void DrawMenuWindow(int id)
    {
        bool vr = Ui.VrMode;   // VR tablet: drawn outside OnGUI (no Event.current, GUI.skin or GUI.FocusControl)
        if (!vr) EnsureDropdownStyles();
        EnsureProfilesNonEmpty();

        if (vr || Event.current.type == EventType.Layout)
        {
            layoutDropdownOpen = profileDropdownOpen;
            layoutRenaming = renamingProfile;
            layoutConfirmDelete = confirmDeleteProfile && profiles.Count > 1;
            layoutProfileCount = profiles.Count;
        }

        bool prevEnabled = common.Enabled;
        common.Enabled = MenuToggle(common.Enabled, "Ace Camera view mode enabled");
        if (common.Enabled != prevEnabled) SyncControllerEnabledState();

        if (vr) DrawVrProfileBar();
        else DrawProfileBar();

        // Sections scroll when the window would be taller than the screen; the footer stays visible.
        win.BeginBody();

        DrawViewSettings();

        // One-click preset loader into current profile (keeps profile name)
        Ui.BeginRow();
        Ui.Label("Preset", Ui.ChoiceLabelWidth);
        if (Ui.Button("Rigid")) ApplyPresetToActiveSlot(AceCameraPreset.Rigid);
        if (Ui.Button("Dynamic")) ApplyPresetToActiveSlot(AceCameraPreset.Dynamic);
        if (Ui.Button("Velocity")) ApplyPresetToActiveSlot(AceCameraPreset.Velocity);
        Ui.EndRow();

        DrawProfileSections(vr);
    }

    // Flat screen: profile dropdown + Add (+), Rename (Ren), Remove (-), the inline bars and the quick switch.
    void DrawProfileBar()
    {
        AceCameraProfile headerProfile = ActiveProfile;
        GUILayout.BeginHorizontal();
        GUILayout.Label("Profile", GUILayout.Width(Ui.ChoiceLabelWidth));
        if (GUILayout.Button(headerProfile.Name, dropdownBtnStyle, GUILayout.ExpandWidth(true)))
        {
            profileDropdownOpen = !profileDropdownOpen;
            if (profileDropdownOpen)
            {
                renamingProfile = false;
                confirmDeleteProfile = false;
            }
            GUI.FocusControl(null);
        }
        Rect dropBtnRect = GUILayoutUtility.GetLastRect();
        if (Event.current.type == EventType.Repaint && dropBtnRect.width > 18f)
        {
            Rect arrowRect = new Rect(dropBtnRect.xMax - 20f, dropBtnRect.y, 18f, dropBtnRect.height);
            GUI.Label(arrowRect, profileDropdownOpen ? "^" : "v", dropdownArrowStyle);
        }

        bool prevGuiEnabled = GUI.enabled;
        GUI.enabled = prevGuiEnabled && profiles.Count < AceCameraCommon.MaxProfiles;
        if (GUILayout.Button("+", GUILayout.Width(26f)))
        {
            AddNewProfile();
            GUI.FocusControl(null);
        }
        GUI.enabled = prevGuiEnabled;

        if (GUILayout.Toggle(renamingProfile, "Ren", "Button", GUILayout.Width(36f)) != renamingProfile)
        {
            renamingProfile = !renamingProfile;
            if (renamingProfile)
            {
                renameDraft = ActiveProfile.Name;
                focusRenamePending = true;
                profileDropdownOpen = false;
                confirmDeleteProfile = false;
            }
            else
            {
                GUI.FocusControl(null);
            }
        }

        GUI.enabled = prevGuiEnabled && profiles.Count > 1;
        if (GUILayout.Toggle(confirmDeleteProfile, "-", "Button", GUILayout.Width(26f)) != confirmDeleteProfile)
        {
            confirmDeleteProfile = !confirmDeleteProfile;
            if (confirmDeleteProfile)
            {
                profileDropdownOpen = false;
                renamingProfile = false;
            }
            GUI.FocusControl(null);
        }
        GUI.enabled = prevGuiEnabled;
        GUILayout.EndHorizontal();

        // Expanded dropdown list (uses Layout-snapshotted flags/count to keep IMGUI control trees matched)
        if (layoutDropdownOpen)
        {
            GUILayout.BeginVertical(dropdownBoxStyle);
            bool useScroll = layoutProfileCount > 6;
            if (useScroll)
            {
                profileScroll = GUILayout.BeginScrollView(profileScroll, false, false, GUILayout.Height(148f));
            }
            int curSlot = ActiveSlot;
            int drawCount = Mathf.Min(layoutProfileCount, profiles.Count);
            for (int i = 0; i < drawCount; i++)
            {
                bool isCur = i == curSlot;
                Color prevCol = GUI.contentColor;
                if (isCur) GUI.contentColor = Ui.SelectedText;
                string itemLabel = (isCur ? "> " : "  ") + profiles[i].Name;
                if (GUILayout.Button(itemLabel, dropdownItemStyle, GUILayout.ExpandWidth(true)))
                {
                    SetActiveProfileSlot(i, false);
                    profileDropdownOpen = false;
                    GUI.FocusControl(null);
                }
                GUI.contentColor = prevCol;
            }
            if (useScroll)
            {
                GUILayout.EndScrollView();
            }
            GUILayout.EndVertical();
        }

        // Inline rename bar
        if (layoutRenaming)
        {
            Event ev = Event.current;
            bool esc = ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape;
            bool committed = Ui.TextEntry("AceCameraProfileName", "Name", ref renameDraft, Ui.ChoiceLabelWidth);
            if (esc)
            {
                renamingProfile = false;
                GUI.FocusControl(null);
                ev.Use();
            }
            else if (committed)
            {
                string nextName = AceCameraProfile.SanitizeName(renameDraft, "Profile " + (ActiveSlot + 1));
                ActiveProfile.Name = nextName;
                renamingProfile = false;
                MarkDirty();
                Show("Renamed: " + nextName);
            }
            if (renamingProfile && focusRenamePending && ev.type == EventType.Repaint)
            {
                focusRenamePending = false;
                GUI.FocusControl("AceCameraProfileName");
            }
        }

        // Inline remove confirmation bar
        if (layoutConfirmDelete)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Remove \"" + ActiveProfile.Name + "\"?", GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Remove", GUILayout.Width(64f)))
            {
                RemoveActiveProfile();
                GUI.FocusControl(null);
            }
            if (GUILayout.Button("Cancel", GUILayout.Width(58f)))
            {
                confirmDeleteProfile = false;
                GUI.FocusControl(null);
            }
            GUILayout.EndHorizontal();
        }

        // Quick switch button in flight
        if (GameUi.InLevel && common.Enabled && Alive(hookedCamMgr) && aceController != null)
        {
            bool selected = IsAceCameraSelected(hookedCamMgr);
            GUILayout.BeginHorizontal();
            if (selected)
            {
                string status = "In Ace Camera (" + ActiveProfile.Name + ")";
                if (hasLastOutput)
                    status += string.Format(IC, "  FOV {0:0.0} | {1:0.0} G", lastOutput.FieldOfView, lastOutput.VerticalG);
                GUILayout.Label(status);
            }
            else
            {
                if (GUILayout.Button("Switch to Ace Camera"))
                {
                    SelectAceCamera(hookedCamMgr, true, true);
                }
            }
            GUILayout.EndHorizontal();
        }
    }

    // VR tablet: the same profile controls as rows of laser buttons (no IMGUI styles, focus or key events).
    void DrawVrProfileBar()
    {
        Ui.BeginRow();
        Ui.Label("Profile", Ui.ChoiceLabelWidth);
        if (Ui.Button(ActiveProfile.Name + (profileDropdownOpen ? "   ^" : "   v"), profileDropdownOpen, 0f, true))
        {
            profileDropdownOpen = !profileDropdownOpen;
            if (profileDropdownOpen)
            {
                renamingProfile = false;
                confirmDeleteProfile = false;
            }
        }
        if (Ui.FixedButton("+", 40f, false, profiles.Count < AceCameraCommon.MaxProfiles)) AddNewProfile();
        if (Ui.FixedButton("Ren", 52f, renamingProfile))
        {
            renamingProfile = !renamingProfile;
            if (renamingProfile)
            {
                renameDraft = ActiveProfile.Name;
                profileDropdownOpen = false;
                confirmDeleteProfile = false;
            }
        }
        if (Ui.FixedButton("-", 40f, confirmDeleteProfile, profiles.Count > 1))
        {
            confirmDeleteProfile = !confirmDeleteProfile;
            if (confirmDeleteProfile)
            {
                profileDropdownOpen = false;
                renamingProfile = false;
            }
        }
        Ui.EndRow();

        if (profileDropdownOpen)
        {
            bool useScroll = profiles.Count > 6;
            if (useScroll) Ui.BeginScroll(ref profileScroll, 200f);
            int curSlot = ActiveSlot;
            for (int i = 0; i < profiles.Count; i++)
            {
                bool isCur = i == curSlot;
                if (Ui.Button((isCur ? "> " : "   ") + profiles[i].Name, isCur, 30f, true))
                {
                    SetActiveProfileSlot(i, false);
                    profileDropdownOpen = false;
                    break;
                }
            }
            if (useScroll) Ui.EndScroll();
        }

        if (renamingProfile && Ui.TextEntry("AceCameraProfileName", "Name", ref renameDraft, Ui.ChoiceLabelWidth))
        {
            string nextName = AceCameraProfile.SanitizeName(renameDraft, "Profile " + (ActiveSlot + 1));
            ActiveProfile.Name = nextName;
            renamingProfile = false;
            MarkDirty();
            Show("Renamed: " + nextName);
        }

        if (confirmDeleteProfile && profiles.Count > 1)
        {
            Ui.BeginRow();
            Ui.Label("Remove \"" + ActiveProfile.Name + "\"?");
            if (Ui.FixedButton("Remove", 84f)) RemoveActiveProfile();
            if (Ui.FixedButton("Cancel", 76f)) confirmDeleteProfile = false;
            Ui.EndRow();
        }

        if (GameUi.InLevel && common.Enabled && Alive(hookedCamMgr) && aceController != null)
        {
            if (IsAceCameraSelected(hookedCamMgr))
            {
                string status = "In Ace Camera (" + ActiveProfile.Name + ")";
                if (hasLastOutput)
                    status += string.Format(IC, "  {0:0.0} G", lastOutput.VerticalG);
                Ui.Label(status);
            }
            else if (Ui.Button("Switch to Ace Camera"))
            {
                SelectAceCamera(hookedCamMgr, true, true);
            }
        }
    }

    void DrawProfileSections(bool vr)
    {
        AceCameraProfile p = ActiveProfile;
        if (Ui.Fold(ref foldCamera, "Camera"))
        {
            p.LevelHorizon = MenuToggle(p.LevelHorizon, "Keep Horizon Level");
        }

        if (Ui.Fold(ref foldFollow, "Follow & Inertia"))
        {
            p.Inertia = MenuRange("Inertia", p.Inertia * 100f, 0f, 100f, 1f, Mathf.RoundToInt(p.Inertia * 100f) + "%") * 0.01f;
            p.RollInertia = MenuRange("Roll lag", p.RollInertia * 100f, 0f, 100f, 1f, Mathf.RoundToInt(p.RollInertia * 100f) + "%") * 0.01f;
            p.Sway = MenuRange("G sway", p.Sway * 100f, 0f, 100f, 5f, Mathf.RoundToInt(p.Sway * 100f) + "%") * 0.01f;
            p.AoaBlend = MenuRange("AoA blend", p.AoaBlend * 100f, 0f, 100f, 5f, Mathf.RoundToInt(p.AoaBlend * 100f) + "%") * 0.01f;
            p.AoaLimit = MenuRange("AoA limit", p.AoaLimit, 0f, 180f, 5f, p.AoaLimit.ToString("0", IC) + " deg");
            float prevPitch = p.BasePitch;
            p.BasePitch = MenuRange("Base pitch", p.BasePitch, -15f, 30f, 0.5f, p.BasePitch.ToString("0.0", IC) + " deg");
            if (!Mathf.Approximately(prevPitch, p.BasePitch) && !p.AutoRecenter)
            {
                userDelta.x = p.BasePitch;
            }
            p.AimHeight = MenuRange("Aim height", p.AimHeight, -3f, 5f, 0.25f, p.AimHeight.ToString("0.00", IC) + " m");
        }

        if (Ui.Fold(ref foldRecenter, "Auto-Recenter"))
        {
            p.AutoRecenter = MenuToggle(p.AutoRecenter, "Auto-recenter behind aircraft");
            p.RecenterDelay = MenuRange("Delay", p.RecenterDelay, 0f, 3f, 0.1f, p.RecenterDelay.ToString("0.0", IC) + " s");
            p.RecenterSpeed = MenuRange("Speed", p.RecenterSpeed, 1f, 20f, 0.5f, p.RecenterSpeed.ToString("0.0", IC));
        }

        if (!vr && Ui.Fold(ref foldFov, "Dynamic FOV"))
        {
            p.SpeedFovMax = MenuRange("Speed FOV", p.SpeedFovMax, 0f, 30f, 0.5f, "+" + p.SpeedFovMax.ToString("0.0", IC) + " deg");
            p.GFovMax = MenuRange("High-G FOV", p.GFovMax, 0f, 25f, 0.5f, "+" + p.GFovMax.ToString("0.0", IC) + " deg");
            p.FovSmooth = MenuRange("FOV smooth", p.FovSmooth, 1f, 15f, 0.5f, p.FovSmooth.ToString("0.0", IC));
            p.SpeedFovStart = MenuRange("Speed min", p.SpeedFovStart, 30f, 400f, 10f, p.SpeedFovStart.ToString("0", IC) + " m/s");
            float minFull = p.SpeedFovStart + 20f;   // same floor as AceCameraProfile.Clamp
            if (p.SpeedFovFull < minFull) p.SpeedFovFull = minFull;
            p.SpeedFovFull = MenuRange("Speed max", p.SpeedFovFull, minFull, 900f, 10f, p.SpeedFovFull.ToString("0", IC) + " m/s");
        }

        if (Ui.Fold(ref foldTarget, "Target Hold (Padlock)"))
        {
            p.TargetHoldEnabled = MenuToggle(p.TargetHoldEnabled, "Track selected target");
            string nextHoldLabel = p.TargetHoldToggle
                ? "Next-target key hold (tap=switch, hold=toggle)"
                : "Next-target key hold (tap=switch, hold=track)";
            p.TargetKeyHoldEnabled = MenuToggle(p.TargetKeyHoldEnabled, nextHoldLabel);
            if (p.TargetKeyHoldEnabled)
            {
                p.TargetKeyHoldTime = MenuRange("Hold time", p.TargetKeyHoldTime, 0.10f, 0.50f, 0.02f, p.TargetKeyHoldTime.ToString("0.00", IC) + " s");
            }

            int keyIdx = Array.IndexOf(TargetKeyChoices, p.KeyTargetHold);
            if (Ui.Choice("Key", ref keyIdx, TargetKeyLabels) && keyIdx >= 0 && keyIdx < TargetKeyChoices.Length)
            {
                p.KeyTargetHold = TargetKeyChoices[keyIdx];
                MarkDirty();
            }
            if (keyIdx < 0)
            {
                Ui.Label("  Custom key (cfg): " + Keys.Label(p.KeyTargetHold));
            }

            int modeIdx = p.TargetHoldToggle ? 1 : 0;
            if (Ui.Choice("Mode", ref modeIdx, TargetModeNames))
            {
                p.TargetHoldToggle = modeIdx == 1;
                targetHoldToggledOn = false;
                MarkDirty();
            }

            p.TargetHoldSpeed = MenuRange("Track spd", p.TargetHoldSpeed, 2f, 20f, 0.5f, p.TargetHoldSpeed.ToString("0.0", IC));
            p.TargetHoldElevation = MenuRange("Elevation", p.TargetHoldElevation, 0f, 25f, 1f, p.TargetHoldElevation.ToString("0", IC) + " deg");
            p.TargetAfterDeath = MenuRange("After kill", p.TargetAfterDeath, 0f, 10f, 0.5f, p.TargetAfterDeath.ToString("0.0", IC) + " s");
        }

        if (Ui.Fold(ref foldAdvanced, "Advanced"))
        {
            // VR tablet: no UI size or screen button position
            if (!vr && Ui.ScaleRow(ref p.UiScale)) { ShareScreenPrefs(p); MarkDirty(); }
            bool showButton = MenuToggle(p.ShowButton, vr ? "Show ACE in the tablet mod list" : "Screen button (drag to move)");
            if (showButton != p.ShowButton) { p.ShowButton = showButton; ShareScreenPrefs(p); }
            Ui.BeginRow();
            if (!vr && Ui.Button("Reset button pos"))
            {
                p.ButtonPos = new Vector2(-1f, -1f);
                ShareScreenPrefs(p);
                win.Unplace();
                MarkDirty();
            }
            if (Ui.Button("Dump info")) WriteDiagnosticDump();
            Ui.EndRow();

            Ui.Label("Keys: Target Hold " + KeyDisplay(p.KeyTargetHold)
                + (p.TargetKeyHoldEnabled ? " + NextTarget hold" : "")
                + ", Buttons " + KeyDisplay(p.KeyButton)
                + (p.KeyProfile != KeyCode.None ? ", Profile " + KeyDisplay(p.KeyProfile) : "")
                + (p.KeyView != KeyCode.None ? ", View " + KeyDisplay(p.KeyView) : "")
                + (p.KeyRecenter != KeyCode.None ? ", Recenter " + KeyDisplay(p.KeyRecenter) : ""));
        }

        win.EndBody();

        switch (Ui.Footer(true, true))
        {
            case Ui.FooterDefaults:
            {
                // Keep the shared screen button and UI size; restore the rest of this profile.
                AceCameraProfile cur = ActiveProfile;
                float keepScale = cur.UiScale;
                bool keepButton = cur.ShowButton;
                Vector2 keepPos = cur.ButtonPos;
                cur.CopySettingsFrom(AceCameraProfile.CreateDefaultByName(cur.Name));
                cur.UiScale = keepScale;
                cur.ShowButton = keepButton;
                cur.ButtonPos = keepPos;
                if (!cur.TargetHoldToggle) targetHoldToggledOn = false;
                if (!cur.AutoRecenter) userDelta.x = cur.BasePitch;
                MarkDirty();
                Show(cur.Name + " defaults restored");
                break;
            }
            case Ui.FooterReload:
                FlushSave();
                if (LoadConfig()) Show("cfg reloaded");
                break;
            case Ui.FooterClose:
                profileDropdownOpen = false;
                renamingProfile = false;
                confirmDeleteProfile = false;
                win.Close();
                FlushSave();
                break;
        }

        int foldSig = (foldFollow ? 1 : 0) | (foldRecenter ? 2 : 0) | (foldFov ? 4 : 0) |
                      (foldTarget ? 8 : 0) | (foldAdvanced ? 16 : 0) |
                      (foldCamera ? 32 : 0) | (ActiveProfile.TargetKeyHoldEnabled ? 64 : 0) |
                      (profileDropdownOpen ? 128 : 0) |
                      (renamingProfile ? 256 : 0) |
                      (confirmDeleteProfile ? 512 : 0) |
                      (Mathf.Min(profiles.Count, 7) << 10) | (foldViews ? 8192 : 0);
        if (foldSig != menuFoldSig)
        {
            if (menuFoldSig >= 0) shrinkMenu = true;
            menuFoldSig = foldSig;
        }
        ModWindow.DragBar();
    }

    static string KeyDisplay(KeyCode k)
    {
        switch (k)
        {
            case KeyCode.Mouse2: return "MidClick";
            case KeyCode.Mouse3: return "Mouse4";
            case KeyCode.Mouse4: return "Mouse5";
            default: return Keys.Label(k);
        }
    }

    // ---------------- Diagnostics dump ----------------

    void WriteDiagnosticDump()
    {
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string dumpPath = Path.Combine(dir, "acecamera_dump.txt");
            var sb = new StringBuilder();
            sb.AppendLine("AceCamera " + Version + " diagnostic dump (native _transformToTrack hook)");
            sb.AppendLine("InLevel: " + GameUi.InLevel + ", Paused: " + IsGamePaused());
            sb.AppendLine("Enabled: " + common.Enabled + ", Profile: " + ActiveProfile.Name + " (" + (ActiveSlot + 1) + "/" + profiles.Count + "), LevelHorizon: " + ActiveProfile.LevelHorizon);
            sb.AppendLine("Reflection missing: " + (reflectionMissing.Length > 0 ? reflectionMissing : "(none)"));
            sb.AppendLine("Last error: " + (lastErrorNote.Length > 0 ? lastErrorNote : "(none)"));
            sb.AppendLine("Hooked CameraManager: " + Alive(hookedCamMgr) + ", AceController: " + (aceController != null));
            sb.AppendLine("Weather motion provider bound: " + (weatherMotion != null));
            sb.AppendLine("Selected: " + IsAceCameraSelected(hookedCamMgr) + ", BaseFov: " + GetGameBaseFov().ToString("0.0", IC));
            sb.AppendLine(string.Format(IC, "Callbacks: fixed={0}, late={1}, nextIntercept={2}, prevSuppressed={3}",
                fixedCallbacks, lateCallbacks, nextTargetDisabledByUs, prevTargetDisabledByUs));

            if (Alive(hookedCamMgr) && fCamMgrControllers != null)
            {
                var list = fCamMgrControllers.GetValue(hookedCamMgr) as IList;
                object cur = pCamMgrController != null ? pCamMgrController.GetValue(hookedCamMgr, null) : null;
                sb.AppendLine("Controllers (" + (list != null ? list.Count : 0) + "):");
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        object c = list[i];
                        string n = pCtrlName != null ? (pCtrlName.GetValue(c, null) as string ?? "?") : "?";
                        bool act = pCtrlIsActive != null && (bool)pCtrlIsActive.GetValue(c, null);
                        sb.AppendLine(string.Format(IC, "  [{0}] {1} ({2}) active={3}{4}",
                            i, n, c.GetType().Name, act, ReferenceEquals(c, cur) ? "  <-- CURRENT" : ""));
                    }
                }
            }

            if (hasLastOutput)
            {
                sb.AppendLine(string.Format(IC, "Last solver: pos={0} dist={1:0.00} fov={2:0.00} g={3:0.00} tas={4:0.0} aoa={5:0.0} padlock={6:0.00} active={7} target={8}",
                    lastOutput.CameraPosition, lastOutput.CameraDistance, lastOutput.FieldOfView,
                    lastOutput.VerticalG, lastOutput.Airspeed, lastOutput.AoaDegrees,
                    lastOutput.PadlockBlend, lastOutput.PadlockActive, lastTargetName));
                sb.AppendLine("User deltaRotation: " + userDelta);
            }

            sb.AppendLine("Blocker:");
            sb.Append(blocker.Describe());
            File.WriteAllText(dumpPath, sb.ToString(), new UTF8Encoding(false));
            Show("dump saved: acecamera_dump.txt");
        }
        catch (Exception e)
        {
            Show("dump failed: " + e.Message);
        }
    }
}

public class AceCameraServiceProvider : SimplePlanesModServiceProvider
{
    static AceCameraServiceProvider instance;
    public static AceCameraServiceProvider Instance { get { return instance ?? (instance = new AceCameraServiceProvider()); } }
}
