// WaveBuoyancy.cs - Pure deterministic delta-buoyancy math for vessels/seaplanes riding 3D waves.
// Zero cost above sea level: only parts within wave-height band of SeaLevel invoke this math.
// C# 7.3 / Unity 2022.3.9f1.
using System.Collections.Generic;
using UnityEngine;

public static class WaveBuoyancyMath
{
    // Returns 0..1 submerged fraction of a vertical collider span [minY, maxY] below waterY.
    public static float SubmergedFraction(float minY, float maxY, float waterY)
    {
        float height = maxY - minY;
        if (height <= 1e-4f) return minY <= waterY ? 1f : 0f;
        if (minY >= waterY) return 0f;
        if (maxY <= waterY) return 1f;
        return Mathf.Clamp01((waterY - minY) / height);
    }

    // Computes incremental world-space impulse (N*s) to add on top of SP1's vanilla flat-water BuoyancyForce.
    // Guarantees exact zero impulse when waveHeight == 0, and smoothly damps vertical oscillation in crests.
    public static Vector3 ComputeDeltaWaveImpulse(
        float boundsMinY,
        float boundsMaxY,
        float flatWaterY,
        float waveHeightM,
        Vector3 waveNormal,
        Vector3 bodyVelocity,
        float vanillaFullBuoyantImpulse,
        float partMassKg,
        float strengthScale,
        float fixedDeltaTime)
    {
        if (strengthScale <= 0.001f || vanillaFullBuoyantImpulse <= 0f || fixedDeltaTime <= 0f)
            return Vector3.zero;

        float subVanilla = SubmergedFraction(boundsMinY, boundsMaxY, flatWaterY);
        float subWave = SubmergedFraction(boundsMinY, boundsMaxY, flatWaterY + waveHeightM);
        float deltaSub = subWave - subVanilla;

        if (Mathf.Abs(deltaSub) < 1e-4f && subWave <= 0.001f)
            return Vector3.zero;

        // Vertical buoyancy delta relative to SP1's flat sea-level baseline
        float deltaUp = deltaSub * vanillaFullBuoyantImpulse * strengthScale;

        // Gentle vertical heave damping when riding inside an elevated wave crest above flat sea level
        float dampY = 0f;
        if (subWave > 0.02f && subVanilla < 0.02f)
        {
            float safeMass = Mathf.Max(0.5f, partMassKg);
            dampY = -bodyVelocity.y * safeMass * Mathf.Clamp01(subWave) * Mathf.Clamp(fixedDeltaTime * 2.2f, 0f, 0.25f);
        }

        // Subtle horizontal wave-slope sliding impulse so floating craft rock & drift organically on swells
        float slopeGain = subWave * vanillaFullBuoyantImpulse * 0.24f * strengthScale;
        float horizX = waveNormal.x * slopeGain;
        float horizZ = waveNormal.z * slopeGain;

        return new Vector3(horizX, deltaUp + dampY, horizZ);
    }
}

public struct ShipWaveTarget
{
    public float HeaveMeters;
    public float PitchXDeg;   // Unity local +X Euler (negative = bow UP, positive = bow DOWN)
    public float RollZDeg;    // Unity local +Z Euler (positive = starboard UP, negative = port UP)
}

public static class ShipWaveMath
{
    // Computes 5-point hydrostatic heave, pitch, and roll for a large ship/carrier hull footprint.
    // Longer hulls bridge short chop and couple predominantly with long ocean swells.
    public static ShipWaveTarget EvaluateHullTarget(
        WaveFieldSolver solver,
        double centerAbsX,
        double centerAbsZ,
        float headingYawDeg,
        float hullLengthM,
        float hullWidthM,
        bool isCarrier,
        float motionScale)
    {
        var t = new ShipWaveTarget();
        if (solver == null || motionScale <= 0.001f || solver.MaxWaveAmplitude < 0.02f)
            return t;

        float len = Mathf.Clamp(hullLengthM, 20f, 400f);
        float wid = Mathf.Clamp(hullWidthM, 8f, 120f);
        float halfL = len * 0.42f;
        float halfW = wid * 0.42f;

        float yawRad = headingYawDeg * Mathf.Deg2Rad;
        float fwdX = Mathf.Sin(yawRad);
        float fwdZ = Mathf.Cos(yawRad);
        float rightX = fwdZ;
        float rightZ = -fwdX;

        float hMid = solver.SampleHeight(centerAbsX, centerAbsZ);
        float hBow = solver.SampleHeight(centerAbsX + (double)fwdX * halfL, centerAbsZ + (double)fwdZ * halfL);
        float hStern = solver.SampleHeight(centerAbsX - (double)fwdX * halfL, centerAbsZ - (double)fwdZ * halfL);
        float hStbd = solver.SampleHeight(centerAbsX + (double)rightX * halfW, centerAbsZ + (double)rightZ * halfW);
        float hPort = solver.SampleHeight(centerAbsX - (double)rightX * halfW, centerAbsZ - (double)rightZ * halfW);

        // Weighted hull heave averages across keel and beam.
        // Heavy carriers are noticeably steadier on deck; destroyers keep lively storm pitching/rolling.
        float rawHeave = 0.40f * hMid + 0.15f * (hBow + hStern + hStbd + hPort);
        float heaveGain = (isCarrier ? 0.54f : 0.86f) * motionScale;

        // Unity left-handed rotation signs:
        //   +X rotation pitches bow DOWN, so hBow > hStern => negative PitchXDeg (bow UP)
        //   +Z rotation lifts starboard UP, so hStbd > hPort => positive RollZDeg (starboard UP)
        float rawPitchXDeg = -Mathf.Atan2(hBow - hStern, 2f * halfL) * Mathf.Rad2Deg;
        float rawRollZDeg = Mathf.Atan2(hStbd - hPort, 2f * halfW) * Mathf.Rad2Deg;

        // Hydrodynamic roll/pitch response (carriers calmer for landings; destroyers keep full storm drama)
        float pitchGain = (isCarrier ? 0.62f : 1.15f) * motionScale;
        float rollGain = (isCarrier ? 0.68f : 1.30f) * motionScale;

        float maxHeave = isCarrier ? 5.0f : 10.0f;
        float maxPitch = isCarrier ? 5.5f : 15.0f;
        float maxRoll = isCarrier ? 7.5f : 22.0f;

        t.HeaveMeters = Mathf.Clamp(rawHeave * heaveGain, -maxHeave, maxHeave);
        t.PitchXDeg = Mathf.Clamp(rawPitchXDeg * pitchGain, -maxPitch, maxPitch);
        t.RollZDeg = Mathf.Clamp(rawRollZDeg * rollGain, -maxRoll, maxRoll);
        return t;
    }

    // Smooth PD controller yielding PhysX linear Y velocity & world pitch/roll angular velocity (yaw untouched).
    public static void ComputeSmoothPhysicsDrive(
        float currentY,
        float targetY,
        float currentVelY,
        Quaternion currentRot,
        float currentYawDeg,
        float targetPitchXDeg,
        float targetRollZDeg,
        Vector3 currentAngVel,
        bool isCarrier,
        float dt,
        out float outVelY,
        out Vector3 outAngVel)
    {
        float kpY = isCarrier ? 1.45f : 2.65f;
        float maxVy = isCarrier ? 3.6f : 8.0f;
        float desiredVy = Mathf.Clamp((targetY - currentY) * kpY, -maxVy, maxVy);
        float velBlend = 1f - Mathf.Exp(-Mathf.Max(0f, dt) * (isCarrier ? 2.6f : 5.0f));
        outVelY = Mathf.Lerp(currentVelY, desiredVy, velBlend);

        Quaternion targetRot = Quaternion.Euler(0f, currentYawDeg, 0f)
                             * Quaternion.Euler(targetPitchXDeg, 0f, targetRollZDeg);
        Quaternion dq = targetRot * Quaternion.Inverse(currentRot);
        float angleDeg;
        Vector3 axis;
        dq.ToAngleAxis(out angleDeg, out axis);
        if (angleDeg > 180f) angleDeg -= 360f;

        Vector3 desiredAngVel = Vector3.zero;
        if (Mathf.Abs(angleDeg) > 0.01f && axis.sqrMagnitude > 1e-6f && !float.IsNaN(axis.x))
        {
            float kpRot = isCarrier ? 1.35f : 2.55f;
            float maxRadPerSec = isCarrier ? 0.22f : 0.62f;
            float radPerSec = Mathf.Clamp(angleDeg * Mathf.Deg2Rad * kpRot, -maxRadPerSec, maxRadPerSec);
            desiredAngVel = axis.normalized * radPerSec;
            desiredAngVel.y = 0f; // Never steer ship yaw off course
        }

        float angBlend = 1f - Mathf.Exp(-Mathf.Max(0f, dt) * (isCarrier ? 2.8f : 5.2f));
        outAngVel = Vector3.Lerp(currentAngVel, desiredAngVel, angBlend);
        outAngVel.y = 0f;
    }
}

// Stock carrier/destroyer wake particles are sea-surface effects drawn at the transparent queue.
// That queue runs after WutheringWinds' cloud volume (CameraEvent.BeforeForwardAlpha), so the
// wakes showed through clouds when seen from above. While the opaque WT ocean replaces vanilla
// water, each wake renderer gets a material copy at the AlphaTest queue: drawn after the ocean
// (Geometry+5) and before the clouds, so clouds cover wakes the same way they cover the sea.
public sealed class ShipWakeSorter
{
    public const int WakeQueue = 2450;

    sealed class Rec
    {
        public Renderer Ren;
        public Material Original, Copy, OriginalTrail, TrailCopy;
    }

    readonly List<Rec> recs = new List<Rec>(8);

    public int Count { get { return recs.Count; } }

    public bool Track(Renderer r)
    {
        if (r == null) return false;
        for (int i = 0; i < recs.Count; i++)
            if (recs[i].Ren == r) return false;

        var rec = new Rec { Ren = r };
        rec.Copy = Lowered(r.sharedMaterial);
        if (rec.Copy != null)
        {
            rec.Original = r.sharedMaterial;
            r.sharedMaterial = rec.Copy;
        }
        var psr = r as ParticleSystemRenderer;
        if (psr != null)
        {
            rec.TrailCopy = Lowered(psr.trailMaterial);
            if (rec.TrailCopy != null)
            {
                rec.OriginalTrail = psr.trailMaterial;
                psr.trailMaterial = rec.TrailCopy;
            }
        }
        if (rec.Copy == null && rec.TrailCopy == null) return false;
        recs.Add(rec);
        return true;
    }

    // Drops renderers that were destroyed or whose material the game replaced since Track().
    public void Prune()
    {
        for (int i = recs.Count - 1; i >= 0; i--)
        {
            Rec rec = recs[i];
            var psr = rec.Ren as ParticleSystemRenderer;
            bool alive = rec.Ren != null
                && (rec.Copy == null || rec.Ren.sharedMaterial == rec.Copy)
                && (rec.TrailCopy == null || (psr != null && psr.trailMaterial == rec.TrailCopy));
            if (alive) continue;
            Put(rec);
            recs.RemoveAt(i);
        }
    }

    public void Restore()
    {
        for (int i = 0; i < recs.Count; i++) Put(recs[i]);
        recs.Clear();
    }

    static Material Lowered(Material m)
    {
        if (m == null || m.renderQueue <= 2500) return null;
        return new Material(m) { name = m.name + " (WT wake)", renderQueue = WakeQueue };
    }

    static void Put(Rec rec)
    {
        if (rec.Ren != null)
        {
            if (rec.Copy != null && rec.Ren.sharedMaterial == rec.Copy) rec.Ren.sharedMaterial = rec.Original;
            var psr = rec.Ren as ParticleSystemRenderer;
            if (psr != null && rec.TrailCopy != null && psr.trailMaterial == rec.TrailCopy) psr.trailMaterial = rec.OriginalTrail;
        }
        Release(rec.Copy);
        Release(rec.TrailCopy);
    }

    static void Release(Material m)
    {
        if (m == null) return;
        if (Application.isPlaying) Object.Destroy(m);
        else Object.DestroyImmediate(m);
    }
}
