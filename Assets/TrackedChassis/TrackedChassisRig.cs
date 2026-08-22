// =====================================================================================================
//  TrackedChassisRig.cs
//  Measures the imported TrackedChassis FBX and publishes its geometry in metres.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY.
//
//  WHY THIS EXISTS
//  ---------------
//  The shipped FBX is NOT in Unity convention and the README numbers do not match what Unity actually
//  imports. Measured on the raw asset at scale 1:
//
//      overall bounds      (0.0452, 0.0284, 0.0152)   <- README claims 4.6 x 2.85 x 1.5 m, i.e. 100x
//      length  -> local X  Drive at x +0.0175, Idler at x -0.0175
//      width   -> local Y  L side y +0.0105, R side y -0.0105
//      height  -> local Z  road wheels z 0.0039, return rollers z 0.0100, hull top z 0.0152
//
//  That is raw Blender Z-up / X-forward with no axis conversion, at 1/100 scale. Rather than encode a
//  hand-derived correction quaternion - easy to get wrong by one sign and impossible to notice until
//  the tracks run backwards - this component MEASURES the model frame from its own parts:
//
//      forward = Drive centroid          - Idler centroid
//      up      = return-roller centroid  - road-wheel centroid   (orthogonalised against forward)
//      right   = up x forward
//
//  Everything else - radii, track gauge, belt pitch, ground drop - is measured too. Nothing is
//  hardcoded, so rescaling the prefab or re-exporting the FBX with different units changes no code.
//
//  SIDES ARE GEOMETRIC, NOT NOMINAL. A part is left or right by the sign of its offset along the
//  measured right axis, never by its _L / _R name. The corrective rotation that brings a right-handed
//  Blender frame into left-handed Unity can mirror the model, and then every _L part sits visually on
//  the right - differential steering would be inverted and the cause would be invisible in the code.
//
//  A DISC AXIS is the axis whose two PERPENDICULAR extents are most nearly EQUAL, not the thinnest
//  axis. The return rollers measure 0.0020 x 0.0030 x 0.0020: the thinnest axis is X or Z, but the
//  real spin axis is Y. The equal-perpendiculars test gets all three wheel types right.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[DefaultExecutionOrder(-300)]   // before the motor (-200), the belt animator (-150) and the arm IK (0)
public class TrackedChassisRig : MonoBehaviour
{
    // ------------------------------------------------------------------ wiring

    [Tooltip("Root of the imported FBX subtree. Leave empty to search this object children for the " +
             "part names (Drive_*, Idler_*, RoadWheel_*, Return_*, TrackLinks_*).")]
    public Transform modelRoot;

    [Tooltip("Log the measured rig once on Awake. Useful after re-importing or rescaling the model.")]
    public bool logOnAwake = false;

    // ------------------------------------------------------------------ measured data

    public class Wheel
    {
        public Transform t;
        public Quaternion restLocalRot;
        public Vector3 axisLocal;     // unit, the disc spin axis in ITS OWN local space
        public float radius;          // world metres
        public int side;              // -1 left, +1 right, 0 centre
        public float angleDeg;        // accumulated, wrapped to [0, 360)
    }

    public class Belt
    {
        public Transform holder;
        public Transform[] links;
        public Vector3[] pos;         // rest localPosition, in holder space
        public Quaternion[] rot;      // rest localRotation
        public float[] arc;           // cumulative WORLD arc length from link 0; arc[0] = 0, length n+1
        public float loopLength;      // world metres, full closed loop
        public int side;              // -1 left, +1 right
        public float travel;          // world metres, wrapped into [0, loopLength)
    }

    readonly List<Wheel> _wheels = new List<Wheel>();
    readonly List<Belt> _belts = new List<Belt>();

    public IList<Wheel> Wheels { get { return _wheels; } }
    public IList<Belt> Belts { get { return _belts; } }

    /// <summary>Unit forward of the MODEL, expressed in this component transform space.</summary>
    public Vector3 ModelForwardLocal { get { return _fwdLocal; } }
    public Vector3 ModelUpLocal { get { return _upLocal; } }
    public Vector3 ModelRightLocal { get { return _rightLocal; } }

    /// <summary>Rotation taking the measured model frame onto this transform own axes. Apply its
    /// INVERSE to the model subtree and the model ends up Y-up, +Z forward.</summary>
    public Quaternion ModelToLocal { get { return _modelToLocal; } }

    /// <summary>Distance between the two track centre planes, world metres. Drives differential steering.</summary>
    public float TrackGauge { get { return _gauge; } }

    /// <summary>Sprocket centre to idler centre along forward, world metres.</summary>
    public float WheelBase { get { return _wheelBase; } }

    /// <summary>Model extents along (right, up, forward), world metres.</summary>
    public Vector3 HullSize { get { return _hullSize; } }

    /// <summary>Distance from this transform origin DOWN to the lowest point of the model, world
    /// metres. Positive means the model hangs below the origin.</summary>
    public float GroundDrop { get { return _groundDrop; } }

    public bool IsReady { get { return _ready; } }

    Vector3 _fwdLocal = Vector3.forward, _upLocal = Vector3.up, _rightLocal = Vector3.right;
    Quaternion _modelToLocal = Quaternion.identity;
    float _gauge, _wheelBase, _groundDrop;
    Vector3 _hullSize;
    bool _ready;

    // ------------------------------------------------------------------ lifecycle

    void Awake() { Measure(); }

    /// <summary>Re-measure from the live hierarchy. Safe to call from an editor tool.</summary>
    public bool Measure()
    {
        _wheels.Clear();
        _belts.Clear();
        _ready = false;

        Transform root = modelRoot != null ? modelRoot : transform;

        var drives = new List<Transform>();
        var idlers = new List<Transform>();
        var roads = new List<Transform>();
        var returns = new List<Transform>();
        var holders = new List<Transform>();

        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            string n = t.name;
            if (n.StartsWith("Drive")) drives.Add(t);
            else if (n.StartsWith("Idler")) idlers.Add(t);
            else if (n.StartsWith("RoadWheel")) roads.Add(t);
            else if (n.StartsWith("Return")) returns.Add(t);
            else if (n.StartsWith("TrackLinks")) holders.Add(t);
        }

        if (drives.Count == 0 || idlers.Count == 0)
        {
            Debug.LogError("[TrackedChassisRig] no Drive_*/Idler_* parts under '" + root.name +
                           "'. Nothing measured.", this);
            return false;
        }

        // ---- the model own frame, from its own parts ---------------------------------------------
        Vector3 driveC = CentroidWorld(drives);
        Vector3 idlerC = CentroidWorld(idlers);
        Vector3 fwdW = driveC - idlerC;
        if (fwdW.sqrMagnitude < 1e-12f)
        {
            Debug.LogError("[TrackedChassisRig] sprockets and idlers are coincident - cannot measure forward.", this);
            return false;
        }
        fwdW.Normalize();

        Vector3 upW;
        if (returns.Count > 0 && roads.Count > 0) upW = CentroidWorld(returns) - CentroidWorld(roads);
        else upW = transform.up;
        upW -= fwdW * Vector3.Dot(upW, fwdW);                       // orthogonalise against forward
        if (upW.sqrMagnitude < 1e-12f) upW = transform.up - fwdW * Vector3.Dot(transform.up, fwdW);
        upW.Normalize();

        Vector3 rightW = Vector3.Cross(upW, fwdW).normalized;       // left-handed Unity: up x fwd = right

        _fwdLocal = transform.InverseTransformDirection(fwdW);
        _upLocal = transform.InverseTransformDirection(upW);
        _rightLocal = transform.InverseTransformDirection(rightW);
        _modelToLocal = Quaternion.LookRotation(_fwdLocal, _upLocal);

        Vector3 centreW = (driveC + idlerC) * 0.5f;

        // ---- wheels -------------------------------------------------------------------------------
        AddWheels(drives, rightW, centreW);
        AddWheels(idlers, rightW, centreW);
        AddWheels(roads, rightW, centreW);
        AddWheels(returns, rightW, centreW);

        _wheelBase = Vector3.Dot(driveC - idlerC, fwdW);

        // ---- belts --------------------------------------------------------------------------------
        foreach (Transform h in holders)
        {
            Belt b = BuildBelt(h, rightW, centreW);
            if (b != null) _belts.Add(b);
        }

        // ---- gauge: distance between the two track centre planes ----------------------------------
        _gauge = 0f;
        if (_belts.Count >= 2)
        {
            float l = 0f, r = 0f; int nl = 0, nr = 0;
            foreach (Belt b in _belts)
            {
                float d = Vector3.Dot(BeltCentroidWorld(b) - centreW, rightW);
                if (b.side < 0) { l += d; nl++; } else { r += d; nr++; }
            }
            if (nl > 0 && nr > 0) _gauge = Mathf.Abs(r / nr - l / nl);
        }
        if (_gauge <= 1e-4f)
        {
            float mn = float.MaxValue, mx = float.MinValue;
            foreach (Transform t in drives)
            {
                float d = Vector3.Dot(t.position - centreW, rightW);
                mn = Mathf.Min(mn, d); mx = Mathf.Max(mx, d);
            }
            _gauge = Mathf.Max(0f, mx - mn);
        }

        // ---- hull extents in the measured frame, and the ground drop ------------------------------
        Bounds wb = new Bounds();
        bool first = true;
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (first) { wb = r.bounds; first = false; } else wb.Encapsulate(r.bounds);
        }
        if (!first)
        {
            float ex = 0f, ey = 0f, ez = 0f;
            Vector3 e = wb.extents;
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 c = new Vector3(e.x * sx, e.y * sy, e.z * sz);
                        ex = Mathf.Max(ex, Mathf.Abs(Vector3.Dot(c, rightW)));
                        ey = Mathf.Max(ey, Mathf.Abs(Vector3.Dot(c, upW)));
                        ez = Mathf.Max(ez, Mathf.Abs(Vector3.Dot(c, fwdW)));
                    }
            _hullSize = new Vector3(ex * 2f, ey * 2f, ez * 2f);
            _groundDrop = Vector3.Dot(transform.position - wb.min, upW);
        }

        _ready = true;
        if (logOnAwake) LogRig();
        return true;
    }

    // ------------------------------------------------------------------ measurement helpers

    static Vector3 CentroidWorld(List<Transform> ts)
    {
        Vector3 s = Vector3.zero;
        for (int i = 0; i < ts.Count; i++) s += ts[i].position;
        return ts.Count > 0 ? s / ts.Count : Vector3.zero;
    }

    Vector3 BeltCentroidWorld(Belt b)
    {
        Vector3 s = Vector3.zero;
        for (int i = 0; i < b.pos.Length; i++) s += b.holder.TransformPoint(b.pos[i]);
        return b.pos.Length > 0 ? s / b.pos.Length : b.holder.position;
    }

    void AddWheels(List<Transform> ts, Vector3 rightW, Vector3 centreW)
    {
        foreach (Transform t in ts)
        {
            Vector3 axisLocal;
            float radius;
            if (!MeasureDisc(t, out axisLocal, out radius)) continue;

            float d = Vector3.Dot(t.position - centreW, rightW);
            _wheels.Add(new Wheel
            {
                t = t,
                restLocalRot = t.localRotation,
                axisLocal = axisLocal,
                radius = radius,
                side = Mathf.Abs(d) < 1e-5f ? 0 : (d < 0f ? -1 : 1),
                angleDeg = 0f,
            });
        }
    }

    /// <summary>
    /// A wheel is a disc: its spin axis is the local axis whose two PERPENDICULAR extents are most
    /// nearly equal, and its radius is half their mean. Picking the thinnest axis instead is wrong for
    /// the return rollers, which are longer along their axis than they are wide.
    /// </summary>
    static bool MeasureDisc(Transform t, out Vector3 axisLocal, out float radius)
    {
        axisLocal = Vector3.up;
        radius = 0f;

        MeshFilter mf = t.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null) return false;

        Vector3 s = mf.sharedMesh.bounds.size;
        if (s.x <= 0f || s.y <= 0f || s.z <= 0f) return false;

        // world length of each unit local axis, so a scaled model still reports metres
        float wx = t.TransformVector(Vector3.right).magnitude;
        float wy = t.TransformVector(Vector3.up).magnitude;
        float wz = t.TransformVector(Vector3.forward).magnitude;

        float[] ext = { s.x * wx, s.y * wy, s.z * wz };
        Vector3[] ax = { Vector3.right, Vector3.up, Vector3.forward };

        int best = 1;
        float bestErr = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            float a = ext[(i + 1) % 3], b = ext[(i + 2) % 3];
            float m = (a + b) * 0.5f;
            if (m <= 1e-9f) continue;
            float err = Mathf.Abs(a - b) / m;          // relative mismatch of the perpendicular pair
            if (err < bestErr) { bestErr = err; best = i; }
        }

        axisLocal = ax[best];
        radius = (ext[(best + 1) % 3] + ext[(best + 2) % 3]) * 0.25f;   // half the mean diameter
        return radius > 1e-6f;
    }

    Belt BuildBelt(Transform holder, Vector3 rightW, Vector3 centreW)
    {
        int n = holder.childCount;
        if (n < 2) return null;

        var links = new List<Transform>(n);
        for (int i = 0; i < n; i++) links.Add(holder.GetChild(i));
        links.Sort((a, b) => string.CompareOrdinal(a.name, b.name));

        Belt belt = new Belt();
        belt.holder = holder;
        belt.links = links.ToArray();
        belt.pos = new Vector3[n];
        belt.rot = new Quaternion[n];
        for (int i = 0; i < n; i++)
        {
            belt.pos[i] = belt.links[i].localPosition;
            belt.rot[i] = belt.links[i].localRotation;
        }

        // Cumulative WORLD arc length around the closed chain. Uniform pitch is the common case, but
        // measuring the real segments costs nothing and survives a non-uniform export.
        belt.arc = new float[n + 1];
        belt.arc[0] = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector3 d = belt.pos[(i + 1) % n] - belt.pos[i];
            belt.arc[i + 1] = belt.arc[i] + holder.TransformVector(d).magnitude;
        }
        belt.loopLength = belt.arc[n];
        if (belt.loopLength <= 1e-6f) return null;

        Vector3 c = Vector3.zero;
        for (int i = 0; i < n; i++) c += holder.TransformPoint(belt.pos[i]);
        c /= n;
        belt.side = Vector3.Dot(c - centreW, rightW) < 0f ? -1 : 1;

        return belt;
    }

    // ------------------------------------------------------------------ diagnostics

    public void LogRig()
    {
        int wl = 0, wr = 0;
        foreach (Wheel w in _wheels) { if (w.side < 0) wl++; else if (w.side > 0) wr++; }

        string s = "[TrackedChassisRig] '" + name + "'\n";
        s += "  model frame in local space: fwd " + F(_fwdLocal) + "  up " + F(_upLocal) + "  right " + F(_rightLocal) + "\n";
        s += "  hull (right,up,fwd) = " + _hullSize.x.ToString("F3") + " x " + _hullSize.y.ToString("F3")
           + " x " + _hullSize.z.ToString("F3") + " m\n";
        s += "  gauge " + _gauge.ToString("F4") + " m   wheelbase " + _wheelBase.ToString("F4")
           + " m   ground drop " + _groundDrop.ToString("F4") + " m\n";
        s += "  wheels " + _wheels.Count + " (L " + wl + " / R " + wr + ")   belts " + _belts.Count + "\n";
        foreach (Belt b in _belts)
            s += "    belt side " + (b.side < 0 ? "L" : "R") + "  links " + b.links.Length
               + "  loop " + b.loopLength.ToString("F4") + " m  pitch "
               + (b.loopLength / b.links.Length).ToString("F4") + " m\n";
        foreach (Wheel w in _wheels)
            s += "    wheel " + w.t.name + "  r " + w.radius.ToString("F4") + "  axis " + F(w.axisLocal)
               + "  side " + (w.side < 0 ? "L" : w.side > 0 ? "R" : "C") + "\n";
        Debug.Log(s, this);
    }

    static string F(Vector3 v)
    {
        return "(" + v.x.ToString("F3") + ", " + v.y.ToString("F3") + ", " + v.z.ToString("F3") + ")";
    }
}
