using System.Collections.Generic;
using UnityEngine;

// X and Z are global east and north. Y is altitude above sea level in metres.
public sealed class FlightRoute
{
    public const float Spacing = 500f;
    public const float HalfGate = 75f;
    public const int Limit = 64;
    public struct Gate
    {
        public Vector3 Center, Right, Up;
        public int Leg;
    }

    readonly List<Vector3> points = new List<Vector3>();
    readonly List<Vector3> path = new List<Vector3>();
    readonly List<Gate> gates = new List<Gate>();
    readonly List<float> pathDistance = new List<float>();
    // Each leg is indexed by its destination waypoint. Gate indices are global.
    readonly List<int> pathLeg = new List<int>();
    readonly int[] gateEnd = new int[Limit];
    readonly int[] gateProgress = new int[Limit];
    readonly bool[] visited = new bool[Limit];
    Vector3 previous;
    bool hasPrevious;
    public int PassedPoints { get; private set; }
    public int PassedGates { get; private set; }
    public bool PointPassed(int i) => visited[i];
    public bool GatePassed(int i) => i < gateProgress[gates[i].Leg];
    public bool SegmentPassed(int end)
    {
        int leg = pathLeg[end];
        return visited[leg] || pathDistance[end] <= gateProgress[leg] * Spacing;
    }
    public IReadOnlyList<Vector3> Points => points;
    public IReadOnlyList<Vector3> Path => path;
    public IReadOnlyList<Gate> Gates => gates;
    public float Length { get; private set; }

    public void Add(Vector3 p)
    {
        if (points.Count >= Limit) return;
        points.Add(p);
        Rebuild(points.Count - 1);
    }

    public void Move(int index, Vector3 p)
    {
        points[index] = p;
        Rebuild(index);
    }

    public void Remove(int index)
    {
        points.RemoveAt(index);
        Rebuild(index);
    }

    public void Clear()
    {
        points.Clear();
        Rebuild(0);
    }

    public void Restart() => ResetFrom(0);

    void ResetFrom(int changed)
    {
        hasPrevious = false;
        PassedPoints = PassedGates = 0;
        for (int i = 0; i < points.Count; i++)
        {
            if (i >= changed) visited[i] = false;
            if (visited[i]) PassedPoints++;
            if (i == 0) continue;
            // An edit can change the tangent of the preceding leg too.
            int start = gateEnd[i - 1];
            if (visited[i]) gateProgress[i] = gateEnd[i];
            else if (i >= changed - 1) gateProgress[i] = start;
            PassedGates += gateProgress[i] - start;
        }
    }

    void Advance(int leg, int end)
    {
        PassedGates += end - gateProgress[leg];
        gateProgress[leg] = end;
    }

    // Sweep between samples so a fast aircraft cannot jump over a waypoint.
    public void Track(Vector3 position)
    {
        if (PassedPoints == points.Count) return;
        Vector3 start = hasPrevious ? previous : position;
        previous = position;
        hasPrevious = true;
        Vector3 travel = position - start;
        float lengthSq = travel.sqrMagnitude;
        float from = 0;
        for (int i = 0; i < points.Count; i++)
        {
            if (visited[i]) continue;
            Vector3 to = points[i] - start;
            float t = lengthSq > 0 ? Mathf.Clamp(Vector3.Dot(to, travel) / lengthSq, from, 1) : 0;
            if ((to - travel * t).sqrMagnitude > HalfGate * HalfGate) continue;

            // Rejoin beyond a missed point on forward entry. Do not collect the
            // end of a loop at spawn, on reset or while flying it backwards.
            if (i > 0 && !visited[i - 1] && gateProgress[i] == gateEnd[i - 1] &&
                (to.sqrMagnitude <= HalfGate * HalfGate ||
                 Vector3.Dot(travel, points[i] - points[i - 1]) <= 0)) continue;
            from = t;
            visited[i] = true;
            PassedPoints++;
            if (i > 0) Advance(i, gateEnd[i]);
        }

        if (lengthSq == 0) return;
        // Test each leg independently. Missing its start must not disable its gates.
        for (int leg = 1; leg < points.Count; leg++)
        {
            for (int i = gateProgress[leg]; i < gateEnd[leg]; i++)
            {
                var gate = gates[i];
                Vector3 delta = gate.Center - start;
                if (delta.sqrMagnitude > 2 * lengthSq + 4 * HalfGate * HalfGate) continue;
                Vector3 normal = Vector3.Cross(gate.Right, gate.Up);
                float advance = Vector3.Dot(travel, normal);
                if (advance <= 0) continue;
                float t = Vector3.Dot(delta, normal) / advance;
                if (t < 0 || t > 1) continue;
                Vector3 hit = travel * t - delta;
                if (Mathf.Abs(Vector3.Dot(hit, gate.Right)) <= HalfGate &&
                    Mathf.Abs(Vector3.Dot(hit, gate.Up)) <= HalfGate)
                    Advance(leg, i + 1);
            }
        }
    }

    // Limit each shared tangent by the shorter leg. Level out at altitude
    // reversals and keep climbs and descents inside the two endpoint heights.
    Vector3 Tangent(int i)
    {
        if (i == 0) return points[1] - points[0];
        if (i == points.Count - 1) return points[i] - points[i - 1];
        Vector3 a = points[i] - points[i - 1], b = points[i + 1] - points[i];
        float slope = a.y * b.y > 0 ? Mathf.Sign(a.y) * Mathf.Min(Mathf.Abs(a.y), Mathf.Abs(b.y)) : 0;
        a.y = b.y = 0;
        var t = (a.normalized + b.normalized) * (0.5f * Mathf.Min(a.magnitude, b.magnitude));
        t.y = slope;
        return t;
    }

    void Rebuild(int changed)
    {
        pathLeg.Clear();
        path.Clear();
        pathDistance.Clear();
        gates.Clear();
        Length = 0;
        if (points.Count == 0) { Restart(); return; }
        pathLeg.Add(0);
        path.Add(points[0]);
        pathDistance.Add(0);
        float next = Spacing;
        Vector3 right = Vector3.right;
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 a = points[i - 1], delta = points[i] - a;
            gateEnd[i] = gates.Count;
            if (delta.sqrMagnitude < 0.01f) continue;
            Vector3 first = Tangent(i - 1), last = Tangent(i);
            int steps = Mathf.Clamp(Mathf.CeilToInt(delta.magnitude / 200f), 12, 96);
            for (int j = 1; j <= steps; j++)
            {
                float t = (float)j / steps, u = 1f - t;
                Vector3 p = j == steps ? points[i] :
                    a + delta * (t * t * (3 - 2 * t)) + (first * u - last * t) * (u * t);
                Vector3 prev = path[path.Count - 1], segment = p - prev;
                float length = segment.magnitude;
                if (length < 0.001f) continue;
                path.Add(p);
                Vector3 forward = segment / length;
                var side = Vector3.Cross(Vector3.up, forward);
                if (side.sqrMagnitude > 1e-6f) right = side.normalized;
                while (next <= Length + length)
                {
                    gates.Add(new Gate {
                        Leg = i, Center = prev + forward * (next - Length),
                        Right = right, Up = Vector3.Cross(forward, right).normalized
                    });
                    next += Spacing;
                }
                Length += length;
                pathDistance.Add(Length);
                pathLeg.Add(i);
            }
            gateEnd[i] = gates.Count;
        }
        ResetFrom(changed);
    }
}
