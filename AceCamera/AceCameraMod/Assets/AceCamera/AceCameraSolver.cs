// AceCameraSolver.cs - Pure-math camera solver for AceCamera (Rigid & Dynamic profiles).
// Frame-rate independent exponential smoothing, gimbal-lock-free Swing-Twist attitude follow,
// Dynamic-only AoA velocity blending, speed/G dynamic FOV, auto-recenter, and spherical Target Hold.
// C# 7.3 / Unity 2022.3.9f1.
using System;
using UnityEngine;

public struct AceCameraInput
{
    public Vector3 CraftPosition;        // Rigidbody center or aircraft anchor
    public Vector3 FocalPosition;        // MainCockpit position (for CameraFocalPosition)
    public Quaternion CraftRotation;     // MainCockpit rotation
    public Vector3 AirVelocity;          // Velocity - WindVelocity (m/s)
    public Vector3 WorldVelocity;        // World velocity (m/s), for G differentiation
    public Vector3 Gravity;              // Usually Physics.gravity (0, -9.81, 0)
    public Vector3 ManualPanOffset;      // Pause-mode right-drag pan offset
    public Vector2 DeltaRotation;        // User look offset (deg: x=pitch, y=yaw)
    public float TargetDistance;         // Desired zoom distance (m)
    public float BaseFov;                // Game Settings.FieldOfView (deg)
    public bool UserLooking;             // True while dragging or look axis active
    public bool ForceRecenter;           // True on manual recenter press
    public bool TargetHoldRequested;     // True while Target Hold is active
    public bool HasTarget;               // Valid live or post-destruction aim point
    public Vector3 TargetPosition;       // World-space aim point
    public bool Paused;
    public float SimDt;                  // Physics step dt (0 when paused or render-only pass)
    public float WallDt;                 // Wall-clock dt (0 on render-only re-projection pass)
    public AceCameraProfile Profile;
}

public struct AceCameraOutput
{
    public Vector3 CameraPosition;
    public Quaternion CameraRotation;
    public Vector3 FocalPosition;
    public Vector3 LookAtReference;
    public Vector2 UpdatedDeltaRotation;
    public float CameraDistance;
    public float FieldOfView;
    public float VerticalG;
    public float Airspeed;
    public float AoaDegrees;
    public float PadlockBlend;
    public bool PadlockActive;
}

public class AceCameraSolver
{
    const float AoaSpeedFadeStart = 15f;
    const float AoaSpeedFadeFull = 45f;
    const float MaxAccelClamp = 600f;         // m/s^2 (~61 G), guards collision spikes while allowing high-G fighters
    const float TeleportJumpSq = 80f * 80f;   // m^2, snaps on reposition / respawn
    const float GFilterTau = 0.12f;           // s
    const float DistanceRate = 10f;           // 1/s
    const float SwaySmoothRate = 8f;          // 1/s

    bool initialized;
    Quaternion smoothedBaseRot = Quaternion.identity;
    Quaternion lastLocalBend;
    float smoothedDistance = 15f;
    float smoothedFov = 60f;
    Vector3 smoothedLocalSway = Vector3.zero;

    Vector3 prevWorldVel = Vector3.zero;
    Vector3 lastCraftPos = Vector3.zero;
    float smoothedVertG = 1f;
    float smoothedLatG = 0f;
    float smoothedFwdG = 0f;

    float recenterTimer = 0f;
    bool forceRecentering = false;

    // Target Hold (Padlock) state
    float padlockBlend = 0f;
    Quaternion padlockFrame = Quaternion.identity;
    Quaternion padlockAim = Quaternion.identity;
    Quaternion previousChaseFrame = Quaternion.identity;

    public bool IsInitialized { get { return initialized; } }
    public float CurrentVerticalG { get { return smoothedVertG; } }
    public float CurrentFov { get { return smoothedFov; } }
    public float PadlockBlend { get { return padlockBlend; } }

    public void Reset()
    {
        initialized = false;
        smoothedBaseRot = Quaternion.identity;
        lastLocalBend = default(Quaternion);
        smoothedDistance = 15f;
        smoothedFov = 60f;
        smoothedLocalSway = Vector3.zero;
        prevWorldVel = Vector3.zero;
        lastCraftPos = Vector3.zero;
        smoothedVertG = 1f;
        smoothedLatG = 0f;
        smoothedFwdG = 0f;
        recenterTimer = 0f;
        forceRecentering = false;
        padlockBlend = 0f;
    }

    public void ApplyFloatingOriginShift(Vector3 delta)
    {
        if (!initialized) return;
        lastCraftPos += delta;
    }

    public AceCameraOutput Step(AceCameraInput input)
    {
        AceCameraProfile profile = input.Profile ?? AceCameraProfile.CreateRigidDefaults();

        Quaternion craftRot = NormalizeSafe(input.CraftRotation, Quaternion.identity);
        float targetDist = Mathf.Clamp(Sanitize(input.TargetDistance, 15f), 1.5f, 500f);
        float baseFov = Mathf.Clamp(Sanitize(input.BaseFov, 60f), 25f, 120f);
        float simDt = Mathf.Clamp(Sanitize(input.SimDt, 0f), 0f, 0.1f);
        float wallDt = Mathf.Clamp(Sanitize(input.WallDt, 0f), 0f, 0.1f);

        // Compute instantaneous AoA & airspeed
        float airspeed = input.AirVelocity.magnitude;
        float aoaDeg = ComputeAoaDegrees(craftRot, input.AirVelocity);

        // Compute target base orientation (attitude + configurable AoA velocity blending up to profile.AoaLimit)
        bool teleported = initialized && (input.CraftPosition - lastCraftPos).sqrMagnitude > TeleportJumpSq;
        if (teleported) lastLocalBend = default(Quaternion);
        Quaternion targetBaseRot = smoothedBaseRot;
        if (!initialized || teleported || (!input.Paused && simDt > 0.00001f))
            targetBaseRot = ComputeTargetBaseRotation(craftRot, input.AirVelocity, airspeed, profile,
                simDt, ref lastLocalBend);

        // Snap on first frame or large teleport (excluding floating origin shifts)
        if (!initialized || teleported)
        {
            initialized = true;
            smoothedBaseRot = targetBaseRot;
            smoothedDistance = targetDist;
            smoothedFov = baseFov;
            smoothedLocalSway = Vector3.zero;
            prevWorldVel = input.WorldVelocity;
            lastCraftPos = input.CraftPosition;
            smoothedVertG = 1f;
            smoothedLatG = 0f;
            smoothedFwdG = 0f;
            recenterTimer = 0f;
            forceRecentering = false;
            padlockBlend = 0f;
        }
        else
        {
            lastCraftPos = input.CraftPosition;
        }

        // 1. Update G-load filter on physics ticks
        if (simDt > 0.00001f && !input.Paused)
        {
            Vector3 accel = (input.WorldVelocity - prevWorldVel) / simDt;
            float aMag = accel.magnitude;
            if (aMag > MaxAccelClamp) accel *= MaxAccelClamp / aMag;
            Vector3 grav = input.Gravity.sqrMagnitude > 1f ? input.Gravity : new Vector3(0f, -9.81f, 0f);
            Vector3 properAccel = accel - grav;

            Vector3 craftUp = craftRot * Vector3.up;
            Vector3 craftRight = craftRot * Vector3.right;
            Vector3 craftFwd = craftRot * Vector3.forward;

            float rawVertG = Vector3.Dot(craftUp, properAccel) / 9.81f;
            float rawLatG = Vector3.Dot(craftRight, properAccel) / 9.81f;
            float rawFwdG = Vector3.Dot(craftFwd, properAccel) / 9.81f;

            float gAlpha = ExpAlpha(1f / GFilterTau, simDt);
            smoothedVertG = Mathf.Lerp(smoothedVertG, rawVertG, gAlpha);
            smoothedLatG = Mathf.Lerp(smoothedLatG, rawLatG, gAlpha);
            smoothedFwdG = Mathf.Lerp(smoothedFwdG, rawFwdG, gAlpha);
            prevWorldVel = input.WorldVelocity;
        }
        else if (!input.Paused)
        {
            // Keep prevWorldVel synced if simDt == 0 on render-only pass
        }

        // 2. Attitude smoothing via Swing-Twist (gimbal-lock-free)
        if (simDt > 0.00001f && !input.Paused)
        {
            float alphaPitchYaw = InertiaToAlpha(profile.Inertia, simDt);
            float alphaRoll = InertiaToAlpha(profile.RollInertia, simDt);
            smoothedBaseRot = StepSwingTwist(smoothedBaseRot, targetBaseRot, alphaPitchYaw, alphaRoll);
        }

        // 3. Distance smoothing
        if (wallDt > 0.00001f)
        {
            smoothedDistance = Mathf.Lerp(smoothedDistance, targetDist, ExpAlpha(DistanceRate, wallDt));
        }

        // 4. Target Hold intent (valid target check)
        Vector3 baseFocus = input.CraftPosition + input.ManualPanOffset;
        Vector3 rawToTarget = input.TargetPosition - baseFocus;
        bool validTarget = input.HasTarget && rawToTarget.sqrMagnitude > 1f;
        bool wantPadlock = profile.TargetHoldEnabled && input.TargetHoldRequested && validTarget;

        // 5. Auto-recenter of user look offset (_deltaRotation)
        Vector2 delta = new Vector2(
            Mathf.Clamp(Sanitize(input.DeltaRotation.x, profile.BasePitch), -89f, 89f),
            NormalizeAngle180(Sanitize(input.DeltaRotation.y, 0f)));

        if (input.ForceRecenter)
        {
            recenterTimer = 0f;
            forceRecentering = true;
        }

        if (input.UserLooking)
        {
            recenterTimer = profile.RecenterDelay;
            forceRecentering = false;
        }
        else if ((!input.Paused || forceRecentering) && !wantPadlock && (profile.AutoRecenter || forceRecentering) && wallDt > 0.00001f)
        {
            if (recenterTimer > 0f && !forceRecentering)
            {
                recenterTimer = Mathf.Max(0f, recenterTimer - wallDt);
            }
            else
            {
                Vector2 home = new Vector2(profile.BasePitch, 0f);
                float rate = Mathf.Max(0.5f, profile.RecenterSpeed);
                float a = ExpAlpha(rate, wallDt);
                delta.x = Mathf.Lerp(delta.x, home.x, a);
                delta.y = Mathf.Lerp(delta.y, 0f, a);
                if ((delta - home).sqrMagnitude < 0.0025f)
                {
                    delta = home;
                    forceRecentering = false;
                }
            }
        }

        // 6. Maneuver sway offset in local smoothed frame
        if (simDt > 0.00001f && !input.Paused)
        {
            Vector3 targetSway = Vector3.zero;
            if (profile.Sway > 0.001f)
            {
                float excessG = Mathf.Clamp(smoothedVertG - 1f, -4f, 8f);
                float latG = Mathf.Clamp(smoothedLatG, -3f, 3f);
                float fwdG = Mathf.Clamp(smoothedFwdG, -3f, 5f);
                float s = profile.Sway * smoothedDistance;
                float sx = -latG * 0.020f * s;
                float sy = -excessG * 0.015f * s;
                float sz = (-fwdG * 0.025f - Mathf.Abs(excessG) * 0.010f) * s;
                sz = Mathf.Clamp(sz, -0.35f * smoothedDistance, 0.25f * smoothedDistance);
                targetSway = new Vector3(sx, sy, sz);
            }
            smoothedLocalSway = Vector3.Lerp(smoothedLocalSway, targetSway, ExpAlpha(SwaySmoothRate, simDt));
        }

        // 7. Compute Chase pose
        Quaternion orbitRot = NormalizeSafe(smoothedBaseRot * Quaternion.Euler(delta.x, delta.y, 0f), smoothedBaseRot);
        Vector3 aimPoint = baseFocus + (smoothedBaseRot * Vector3.up) * profile.AimHeight;
        Vector3 chasePos = aimPoint - (orbitRot * Vector3.forward) * smoothedDistance + (smoothedBaseRot * smoothedLocalSway);
        Quaternion chaseRot = orbitRot;

        // 8. One orbit frame drives both the camera position and its line of sight.
        // Only the small framing offset is relative to this frame. Interpolating
        // world rotation separately can point away from the craft during a rear swing.
        Vector3 finalPos = chasePos;
        Quaternion finalRot = chaseRot;
        Vector3 lookAtRef = aimPoint;
        if (wantPadlock || padlockBlend > 0f)
        {
            Vector3 toFocus = baseFocus - chasePos;
            float chaseRadius = toFocus.magnitude;
            Quaternion chaseFrame = SafeLookRotation(toFocus, chaseRot * Vector3.up, chaseRot);
            Quaternion chaseAim = Quaternion.Inverse(chaseFrame) * chaseRot;
            if (padlockBlend == 0f)
            {
                padlockFrame = chaseFrame;
                padlockAim = chaseAim;
            }

            if (wallDt > 0.00001f)
            {
                float alpha = ExpAlpha(profile.TargetHoldSpeed, wallDt);
                Quaternion goalFrame = chaseFrame;
                Quaternion goalAim = chaseAim;
                if (wantPadlock)
                {
                    Vector3 dir = rawToTarget.normalized;
                    Vector3 desiredUp = (craftRot * Vector3.up) * 0.65f + Vector3.up * 0.35f;
                    Vector3 up = ComputeStableUp(desiredUp.normalized, dir, padlockFrame * Vector3.up, craftRot * Vector3.right);
                    float elev = profile.TargetHoldElevation;
                    goalFrame = Quaternion.LookRotation(dir, up) * Quaternion.AngleAxis(elev, Vector3.right);

                    // Aim 70% of the way from the craft to the target, in orbit space.
                    // A target switch now moves both through the same smoothed arc.
                    float range = rawToTarget.magnitude;
                    float rad = elev * Mathf.Deg2Rad;
                    float angle = Mathf.Atan2(range * Mathf.Sin(rad), smoothedDistance + range * Mathf.Cos(rad));
                    goalAim = Quaternion.AngleAxis(-0.7f * angle * Mathf.Rad2Deg, Vector3.right);
                }
                else
                {
                    // Follow ongoing aircraft motion while the remaining offset decays.
                    padlockFrame = chaseFrame * Quaternion.Inverse(previousChaseFrame) * padlockFrame;
                }

                padlockFrame = Quaternion.Slerp(padlockFrame, goalFrame, alpha);
                padlockAim = Quaternion.Slerp(padlockAim, goalAim, alpha);
                previousChaseFrame = chaseFrame;
                padlockBlend = Mathf.Lerp(padlockBlend, wantPadlock ? 1f : 0f, alpha);
                if (!wantPadlock && padlockBlend < 0.001f) padlockBlend = 0f;
                if (wantPadlock && padlockBlend > 0.999f) padlockBlend = 1f;
            }

            if (padlockBlend > 0f)
            {
                float radius = Mathf.Lerp(chaseRadius > 0.001f ? chaseRadius : smoothedDistance, smoothedDistance, padlockBlend);
                finalPos = baseFocus - (padlockFrame * Vector3.forward) * radius;
                finalRot = NormalizeSafe(padlockFrame * padlockAim, chaseRot);
                lookAtRef = Vector3.Lerp(aimPoint, baseFocus, padlockBlend);
            }
        }

        // 9. Dynamic FOV (high speed + high G)
        float speedStart = profile.SpeedFovStart;
        float speedFull = Mathf.Max(speedStart + 10f, profile.SpeedFovFull);
        float speedFactor = SmoothStep01(speedStart, speedFull, airspeed);
        float excessGMag = Mathf.Max(0f, Mathf.Abs(smoothedVertG) - 1.5f);
        float gFactor = Mathf.Clamp01(excessGMag / 7.5f);
        float targetFov = Mathf.Clamp(baseFov + speedFactor * profile.SpeedFovMax + gFactor * profile.GFovMax, 25f, 120f);

        if (wallDt > 0.00001f && !input.Paused)
        {
            smoothedFov = Mathf.Lerp(smoothedFov, targetFov, ExpAlpha(profile.FovSmooth, wallDt));
        }
        else if (input.Paused)
        {
            // Keep baseFov responsive if user edits game FOV setting while paused
            if (Mathf.Abs(smoothedFov - targetFov) > 25f) smoothedFov = targetFov;
        }

        return new AceCameraOutput
        {
            CameraPosition = finalPos,
            CameraRotation = finalRot,
            FocalPosition = input.FocalPosition,
            LookAtReference = lookAtRef,
            UpdatedDeltaRotation = delta,
            CameraDistance = smoothedDistance,
            FieldOfView = Mathf.Clamp(Sanitize(smoothedFov, baseFov), 25f, 120f),
            VerticalG = smoothedVertG,
            Airspeed = airspeed,
            AoaDegrees = aoaDeg,
            PadlockBlend = padlockBlend,
            PadlockActive = wantPadlock
        };
    }

    // ---------------- Math Helpers (internal for unit tests) ----------------

    // Apply once to a freshly solved pose, never to the previous frame or look input.
    public static Quaternion ApplyExternalMotion(Quaternion pose, Vector3 degrees, float padlock,
        bool looking, bool levelHorizon)
    {
        degrees.x = Mathf.Clamp(Sanitize(degrees.x, 0f), -3f, 3f);
        degrees.y = Mathf.Clamp(Sanitize(degrees.y, 0f), -3f, 3f);
        degrees.z = levelHorizon ? 0f : Mathf.Clamp(Sanitize(degrees.z, 0f), -4f, 4f);
        if (degrees.sqrMagnitude < 1e-9f) return pose;
        float gain = Mathf.Lerp(1f, 0.22f, Mathf.Clamp01(padlock)) * (looking ? 0.45f : 1f);
        return pose * Quaternion.Euler(degrees * gain);
    }

    public static float ExpAlpha(float rate, float dt)
    {
        if (dt <= 0f || rate <= 0f) return 0f;
        return 1f - Mathf.Exp(-rate * dt);
    }

    // Maps inertia 0..1 to frame-rate independent smoothing alpha.
    // 0 -> instant lock (alpha = 1); 0.5 -> omega 10/s; 1.0 -> omega 2.5/s.
    public static float InertiaToAlpha(float inertia, float dt)
    {
        float clamped = Mathf.Clamp01(inertia);
        if (clamped <= 0.001f) return 1f;
        float omega = 40f * Mathf.Pow(2.5f / 40f, clamped);
        return ExpAlpha(omega, dt);
    }

    public static Quaternion ComputeTargetBaseRotation(
        Quaternion craftRot,
        Vector3 airVelocity,
        float airspeed,
        AceCameraProfile profile)
    {
        Quaternion localBend = default(Quaternion);
        return ComputeTargetBaseRotation(craftRot, airVelocity, airspeed, profile, 0f, ref localBend);
    }

    static Quaternion ComputeTargetBaseRotation(
        Quaternion craftRot, Vector3 airVelocity, float airspeed, AceCameraProfile profile,
        float dt, ref Quaternion localBend)
    {
        Quaternion previous = localBend;
        localBend = default(Quaternion);
        if (profile == null || profile.AoaBlend <= 0.001f || profile.AoaLimit <= 0.01f)
            return craftRot;

        float speedWeight = SmoothStep01(AoaSpeedFadeStart, AoaSpeedFadeFull, airspeed);
        if (speedWeight <= 0.0001f || airspeed <= 0.001f)
            return craftRot;

        Vector3 noseDir = craftRot * Vector3.forward;
        Vector3 velDir = airVelocity / airspeed;
        Vector3 cross = Vector3.Cross(noseDir, velDir);
        float crossMag = cross.magnitude;
        float angle = Mathf.Atan2(crossMag, Vector3.Dot(noseDir, velDir)) * Mathf.Rad2Deg;
        if (angle < 0.001f) return craftRot;

        float maxDeg = Mathf.Clamp(profile.AoaLimit, 0f, 180f);
        float blendAngle = Mathf.Min(angle * Mathf.Clamp01(profile.AoaBlend), maxDeg) * speedWeight;
        Vector3 axis = crossMag > 1e-6f ? cross / crossMag : craftRot * Vector3.right;
        Quaternion desired = Quaternion.AngleAxis(blendAngle, axis) * craftRot;

        // The cross product has no unique axis at the tail. Transport the last
        // aircraft-relative orientation, correcting roll at a bounded speed
        // instead of interpolating between two potentially opposite roll angles.
        const float rearCone = 165f;
        if (angle > rearCone)
        {
            bool hasPrevious = Quaternion.Dot(previous, previous) > 0.5f;
            if (!hasPrevious && angle >= 179f)
                previous = Quaternion.AngleAxis(blendAngle, Vector3.right);

            if (hasPrevious || angle >= 179f)
            {
                Quaternion carried = craftRot * previous;
                // At full velocity blend the heading must follow velocity exactly.
                // Reduce the constraint for partial blends where the heading itself
                // can be ambiguous on opposite sides of the tail.
                float align = SmoothStep01(140f, 160f, blendAngle);
                Quaternion aligned = SafeLookRotation(desired * Vector3.forward, carried * Vector3.up, desired);
                // Reapply the current cap and low-speed fade even when the
                // turn plane is frozen. A profile change must take effect here.
                Vector3 plane = new Vector3(previous.x, previous.y, 0f);
                if (previous.w < 0f) plane = -plane;
                if (plane.sqrMagnitude < 1e-8f) plane = Vector3.right;
                Quaternion limited = craftRot * Quaternion.AngleAxis(blendAngle, plane);
                carried = Quaternion.Slerp(limited, aligned, align);
                float rate = 360f * (1f - SmoothStep01(175f, 179f, angle));
                rate /= Mathf.Max(0.001f, SmoothStep01(rearCone, 175f, angle));
                desired = Quaternion.RotateTowards(carried, desired, rate * dt);
            }
        }
        localBend = Quaternion.Inverse(craftRot) * desired;
        return NormalizeSafe(desired, craftRot);
    }

    // Gimbal-lock-free Swing-Twist step around local Z axis (roll).
    // rel = swing * twist where twist is pure roll around local Z and swing has zero Z twist.
    public static Quaternion StepSwingTwist(Quaternion current, Quaternion target, float alphaSwing, float alphaTwist)
    {
        Quaternion rel = NormalizeSafe(Quaternion.Inverse(current) * target, Quaternion.identity);
        if (rel.w < 0f) rel = Negate(rel);

        float twistMag = Mathf.Sqrt(rel.z * rel.z + rel.w * rel.w);
        Quaternion twist;
        if (twistMag > 1e-6f)
        {
            twist = new Quaternion(0f, 0f, rel.z / twistMag, rel.w / twistMag);
            if (twist.w < 0f) twist = Negate(twist);
        }
        else
        {
            twist = Quaternion.identity;
        }

        Quaternion swing = NormalizeSafe(rel * Quaternion.Inverse(twist), Quaternion.identity);
        if (swing.w < 0f) swing = Negate(swing);

        Quaternion stepSwing = alphaSwing >= 0.9999f ? swing : Quaternion.Slerp(Quaternion.identity, swing, Mathf.Clamp01(alphaSwing));
        Quaternion stepTwist = alphaTwist >= 0.9999f ? twist : Quaternion.Slerp(Quaternion.identity, twist, Mathf.Clamp01(alphaTwist));
        return NormalizeSafe(current * stepSwing * stepTwist, target);
    }

    public static float ComputeAoaDegrees(Quaternion craftRot, Vector3 airVelocity)
    {
        if (airVelocity.sqrMagnitude < 1f) return 0f;
        Vector3 localVel = Quaternion.Inverse(craftRot) * airVelocity;
        return Mathf.Atan2(-localVel.y, localVel.z) * Mathf.Rad2Deg;
    }

    public static float NormalizeAngle180(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg < -180f) deg += 360f;
        return deg;
    }

    static float SmoothStep01(float edge0, float edge1, float x)
    {
        if (edge1 <= edge0) return x >= edge1 ? 1f : 0f;
        float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

    static Vector3 ComputeStableUp(Vector3 desiredUp, Vector3 forward, Vector3 prevUp, Vector3 fallbackRight)
    {
        Vector3 proj = desiredUp - forward * Vector3.Dot(desiredUp, forward);
        if (proj.sqrMagnitude > 1e-4f) return proj.normalized;

        proj = prevUp - forward * Vector3.Dot(prevUp, forward);
        if (proj.sqrMagnitude > 1e-4f) return proj.normalized;

        proj = Vector3.up - forward * Vector3.Dot(Vector3.up, forward);
        if (proj.sqrMagnitude > 1e-4f) return proj.normalized;

        proj = fallbackRight - forward * Vector3.Dot(fallbackRight, forward);
        if (proj.sqrMagnitude > 1e-4f) return proj.normalized;

        return Vector3.Cross(forward, Vector3.right).normalized;
    }

    // Preserve framing after terrain clearance. At vertical pitch the horizon
    // has no unique direction, so carry the previous screen right axis through.
    public static Quaternion LevelRoll(Quaternion rotation, Vector3 previousRight)
    {
        Vector3 forward = rotation * Vector3.forward;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        if (right.sqrMagnitude < 1e-6f)
        {
            right = Vector3.ProjectOnPlane(previousRight, forward);
            if (right.sqrMagnitude < 1e-6f) right = Vector3.right;
        }
        return Quaternion.LookRotation(forward, Vector3.Cross(forward, right.normalized));
    }

    static Quaternion SafeLookRotation(Vector3 forward, Vector3 up, Quaternion fallback)
    {
        if (forward.sqrMagnitude < 1e-6f) return fallback;
        Vector3 f = forward.normalized;
        Vector3 u = ComputeStableUp(up, f, Vector3.up, Vector3.right);
        return NormalizeSafe(Quaternion.LookRotation(f, u), fallback);
    }

    static Quaternion NormalizeSafe(Quaternion q, Quaternion fallback)
    {
        float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        if (float.IsNaN(m) || float.IsInfinity(m) || m < 1e-6f) return fallback;
        return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
    }

    static Quaternion Negate(Quaternion q)
    {
        return new Quaternion(-q.x, -q.y, -q.z, -q.w);
    }

    static float Sanitize(float v, float fallback)
    {
        return float.IsNaN(v) || float.IsInfinity(v) ? fallback : v;
    }
}

public struct TargetKeyHoldOutput
{
    public bool TargetHoldActive;       // true while long-hold padlock is active (Hold mode)
    public bool ToggleTargetHold;       // true on the single frame a press crosses holdThreshold (Toggle mode)
    public bool FireNextTarget;         // true on short-tap release
    public bool SuppressPreviousTarget; // true while tracking a press (prevents Tab + Shift firing PreviousTarget)
}

// Pure state machine for Ace Combat style Next-Target tap/hold behavior:
//   - Short tap (< holdThreshold): fires NextTarget on release.
//   - Long hold (>= holdThreshold): engages Target Hold (or emits ToggleTargetHold pulse) without changing target on release.
//   - Tab + Shift preservation via Rewired PreviousTarget: if NextTarget press transitions to PreviousTarget
//     (e.g. Left Shift pressed while holding Tab), keeps hold alive and suppresses PreviousTarget until released.
//     Avoids UnityEngine.Input.GetKey(KeyCode.Tab), which can stick true when Steam Overlay swallows WM_KEYUP.
public class TargetKeyHoldState
{
    bool tracking;
    bool holdEngaged;
    float heldSeconds;

    public bool IsTracking { get { return tracking; } }
    public bool IsHoldEngaged { get { return holdEngaged; } }

    public void Reset()
    {
        tracking = false;
        holdEngaged = false;
        heldSeconds = 0f;
    }

    public TargetKeyHoldOutput Update(
        bool enabled,
        bool blocked,
        bool nextTargetDown,
        bool prevTargetDown,
        float holdThreshold,
        float dt)
    {
        var result = new TargetKeyHoldOutput();
        if (!enabled || blocked)
        {
            Reset();
            return result;
        }

        dt = Mathf.Clamp(dt, 0f, 0.1f);
        holdThreshold = Mathf.Clamp(holdThreshold, 0.05f, 1.0f);

        if (!tracking)
        {
            if (nextTargetDown)
            {
                tracking = true;
                holdEngaged = false;
                heldSeconds = 0f;
            }
        }
        else
        {
            bool stillDown = nextTargetDown || prevTargetDown;
            if (stillDown)
            {
                heldSeconds += dt;
                if (!holdEngaged && heldSeconds >= holdThreshold)
                {
                    holdEngaged = true;
                    result.ToggleTargetHold = true;
                }
            }
            else
            {
                if (!holdEngaged)
                {
                    result.FireNextTarget = true;
                }
                Reset();
                return result;
            }
        }

        result.TargetHoldActive = tracking && holdEngaged;
        result.SuppressPreviousTarget = tracking;
        return result;
    }
}
