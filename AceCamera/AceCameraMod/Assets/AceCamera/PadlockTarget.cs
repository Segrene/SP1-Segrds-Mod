using Assets.Game.Weapons;
using System;
using UnityEngine;

// The game can remove a dead target and select its replacement in one update.
// Retain only the target actually framed by the camera, independent of weapon selection.
public sealed class PadlockTarget
{
    ITarget tracked;
    Vector3 lastPosition;
    Vector3 lastOffset;
    Vector3? airVelocity;
    float elapsed;
    public bool AfterDeath { get; private set; }

    public void Reset()
    {
        tracked = null;
        airVelocity = null;
        elapsed = 0f;
        AfterDeath = false;
    }

    public void ApplyFloatingOriginShift(Vector3 delta)
    {
        lastPosition += delta;
    }

    static bool Dead(ITarget target)
    {
        try { return target.IsDead; }
        catch (MissingReferenceException) { return true; }
        catch (NullReferenceException) { return true; }
    }

    static bool TryPosition(ITarget target, out Vector3 position)
    {
        position = Vector3.zero;
        try { position = target.Position; }
        catch (MissingReferenceException) { return false; }
        catch (NullReferenceException) { return false; }
        return position.sqrMagnitude < float.PositiveInfinity;
    }

    public static bool TryLivePosition(ITarget target, out Vector3 position)
    {
        position = Vector3.zero;
        return target != null && !Dead(target) && TryPosition(target, out position);
    }

    static Vector3? ReadAirVelocity(ITarget target)
    {
        try
        {
            if (target.TargetType != TargetType.Air) return null;
            Vector3 velocity = target.Velocity;
            if (velocity.sqrMagnitude < float.PositiveInfinity) return velocity;
        }
        catch (MissingReferenceException) { }
        catch (NullReferenceException) { }
        return null;
    }

    // The tracked cockpit may break away. Predict from the last live velocity,
    // then let nearby wreck positions correct the estimate without a camera kick.
    Vector3 AirWreckPosition(Vector3 measured, float simDt)
    {
        Vector3 velocity = airVelocity.Value;
        Vector3 deltaV = Physics.gravity * simDt;
        Vector3 predicted = lastPosition + (velocity + 0.5f * deltaV) * simDt;
        airVelocity = velocity + deltaV;
        // Allow for an aircraft-sized offset and 20 ms of position sampling skew.
        float tolerance = 8f + 0.02f * velocity.magnitude;
        if ((measured - predicted).sqrMagnitude > tolerance * tolerance) return predicted;
        return Vector3.Lerp(predicted, measured, 1f - Mathf.Exp(-8f * simDt));
    }

    public bool Resolve(ITarget selected, Vector3 focus, bool requested, float duration, float dt, float simDt, out Vector3 position)
    {
        position = Vector3.zero;
        if (!requested)
        {
            Reset();
            return false;
        }

        if (!AfterDeath && tracked != null && Dead(tracked))
            AfterDeath = true;

        if (AfterDeath)
        {
            elapsed += dt;
            if (elapsed < duration)
            {
                if (tracked != null && TryPosition(tracked, out var wreck))
                {
                    float maxStep = 100f + 2000f * dt;
                    if (airVelocity.HasValue)
                        wreck = AirWreckPosition(wreck, simDt);
                    else if ((wreck - lastPosition).sqrMagnitude > maxStep * maxStep)
                        tracked = null;

                    if (tracked != null && (wreck - focus).sqrMagnitude > 1f)
                    {
                        lastPosition = wreck;
                        lastOffset = wreck - focus;
                    }
                    else tracked = null;
                }
                else tracked = null;
                position = focus + lastOffset;
                return true;
            }
            Reset();
        }

        if (!TryLivePosition(selected, out position) || (position - focus).sqrMagnitude <= 1f)
        {
            Reset();
            return false;
        }
        Vector3? velocity = ReadAirVelocity(selected);
        // Smooth the last few physics ticks in case the impact precedes IsDead.
        airVelocity = tracked == selected && airVelocity.HasValue && velocity.HasValue
            ? Vector3.Lerp(airVelocity.Value, velocity.Value, 1f - Mathf.Exp(-25f * simDt))
            : velocity;
        tracked = selected;
        lastPosition = position;
        lastOffset = position - focus;
        return true;
    }
}
