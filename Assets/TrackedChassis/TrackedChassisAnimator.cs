// =====================================================================================================
//  TrackedChassisAnimator.cs
//  Spins the wheels and crawls the two belts of the tracked chassis.
//  Unity 6000.5 / URP. Reads its geometry from TrackedChassisRig and its speeds from TrackedChassisMotor.
//
//  WHAT CHANGED FROM THE VERSION SHIPPED WITH THE MODEL, AND WHY
//  ------------------------------------------------------------
//  * ONE speed became TWO. The old component drove both belts from a single public float, so the
//    tracks stayed locked together and the vehicle could not visibly turn - a tracked machine steers
//    by running its belts at DIFFERENT speeds, counter-rotating them to spin on the spot. Each belt
//    now takes its own surface speed from the motor.
//
//  * Sides are geometric. The old component never looked at sides at all; anything that did would have
//    keyed off the _L / _R names, which is unsafe here because the corrective rotation for this FBX can
//    mirror the model. TrackedChassisRig assigns sides by measured position instead.
//
//  * The wheel axis is measured, not guessed. The old default of (0,0,1) is wrong for this FBX - the
//    discs spin about their local Y - and the README asked the user to discover that by trial. The rig
//    measures each disc axis and radius off its mesh bounds.
//
//  * Wheels are posed, not nudged. The old code called Transform.Rotate every frame, which accumulates
//    quantisation error forever and cannot be rewound. Each wheel now keeps a wrapped angle and is
//    written as restLocalRotation * AngleAxis(angle, axis) - the same post-multiply-on-rest discipline
//    the arm rig uses, and the reason a wrong-looking pose can always be traced to one number.
//
//  * travel is wrapped into [0, loopLength). The old accumulator grew without bound, so after a few
//    minutes of driving the float lost the precision that the sub-link interpolation needs and the
//    belt visibly stepped.
//
//  * Links are indexed by ARC LENGTH, not by link number. Equivalent while the pitch is uniform (it is,
//    0.1595 m), but it costs nothing and stops a non-uniform re-export from bunching the links up.
//
//  BELT DIRECTION IS MEASURED TOO. Whether increasing link index runs forward or backward along the top
//  of the loop depends on how the ring was authored, and getting it wrong makes the track crawl against
//  the wheels. Rather than expose the old invertTrackDirection tick-box and ask the user to guess, the
//  component weighs each segment by how high it sits in the loop: if the upper run advances forward
//  with increasing index, the sign is +1.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(TrackedChassisRig))]
[DefaultExecutionOrder(-150)]   // after the motor (-200), before the arm IK (0)
public class TrackedChassisAnimator : MonoBehaviour
{
    [Header("Source")]
    [Tooltip("Left empty, found on this object. With no motor at all the component falls back to " +
             "manualSpeed, so the model can still be spun up on its own for a look.")]
    public TrackedChassisMotor motor;

    [Tooltip("Used only when there is no motor: drives both belts at this speed, in m/s.")]
    public float manualSpeed = 0f;

    [Header("Options")]
    [Tooltip("Multiplies belt and wheel motion. 1 is physically right - anything else is a cheat for " +
             "readability on a small model.")]
    public float visualSpeedScale = 1f;

    [Tooltip("Flip if the track crawls against the wheels. The direction is measured, so this should " +
             "never be needed; it is here because a re-export could break the assumption.")]
    public bool invertTrackDirection = false;

    [Tooltip("Put every wheel and link back on its rest pose when the component is switched off.")]
    public bool restoreOnDisable = true;

    [Header("Debug")]
    public bool logOnAwake = false;

    TrackedChassisRig _rig;
    int[] _beltSign;          // per belt: +1 if increasing index runs forward along the upper run
    float[] _wheelSign;       // per wheel: +1 if a positive spin about its axis rolls the hull forward
    bool _ready;

    // ------------------------------------------------------------------ lifecycle

    void Awake()
    {
        _rig = GetComponent<TrackedChassisRig>();
        if (motor == null) motor = GetComponent<TrackedChassisMotor>();
        Rebuild();
    }

    void OnEnable() { if (!_ready) Rebuild(); }

    void OnDisable()
    {
        if (!restoreOnDisable || !_ready || _rig == null) return;

        foreach (TrackedChassisRig.Wheel w in _rig.Wheels)
        {
            if (w.t == null) continue;
            w.angleDeg = 0f;
            w.t.localRotation = w.restLocalRot;
        }
        foreach (TrackedChassisRig.Belt b in _rig.Belts)
        {
            b.travel = 0f;
            for (int i = 0; i < b.links.Length; i++)
            {
                if (b.links[i] == null) continue;
                b.links[i].localPosition = b.pos[i];
                b.links[i].localRotation = b.rot[i];
            }
        }
    }

    /// <summary>Re-measure the rig and recompute the direction signs. Safe to call from an editor tool.</summary>
    public void Rebuild()
    {
        _ready = false;
        if (_rig == null) _rig = GetComponent<TrackedChassisRig>();
        if (_rig == null) return;
        if (!_rig.IsReady && !_rig.Measure()) return;

        Vector3 fwdW = transform.TransformDirection(_rig.ModelForwardLocal).normalized;
        Vector3 upW = transform.TransformDirection(_rig.ModelUpLocal).normalized;
        Vector3 rightW = transform.TransformDirection(_rig.ModelRightLocal).normalized;

        // ---- which way does a positive spin roll this wheel forward? ----
        // A wheel whose world axis points to the vehicle right rolls forward on a POSITIVE rotation:
        // Unity Rx(+90) carries +Y onto +Z, i.e. the top of the wheel travels forward.
        _wheelSign = new float[_rig.Wheels.Count];
        for (int i = 0; i < _rig.Wheels.Count; i++)
        {
            TrackedChassisRig.Wheel w = _rig.Wheels[i];
            Vector3 axisW = w.t != null ? w.t.TransformDirection(w.axisLocal).normalized : rightW;
            _wheelSign[i] = Vector3.Dot(axisW, rightW) >= 0f ? 1f : -1f;
        }

        // ---- does increasing link index run forward along the UPPER run? ----
        // Weight every segment by how far above the loop centre it sits, so the lower run - which moves
        // the other way - subtracts instead of cancelling the measurement out by accident.
        _beltSign = new int[_rig.Belts.Count];
        for (int i = 0; i < _rig.Belts.Count; i++)
        {
            TrackedChassisRig.Belt b = _rig.Belts[i];
            int n = b.links.Length;

            float meanH = 0f;
            for (int j = 0; j < n; j++) meanH += Vector3.Dot(b.holder.TransformPoint(b.pos[j]), upW);
            meanH /= n;

            float score = 0f;
            for (int j = 0; j < n; j++)
            {
                Vector3 a = b.holder.TransformPoint(b.pos[j]);
                Vector3 c = b.holder.TransformPoint(b.pos[(j + 1) % n]);
                float h = (Vector3.Dot(a, upW) + Vector3.Dot(c, upW)) * 0.5f - meanH;
                score += h * Vector3.Dot(c - a, fwdW);
            }
            _beltSign[i] = score >= 0f ? 1 : -1;
        }

        _ready = true;

        if (logOnAwake)
        {
            string s = "[TrackedChassisAnimator] '" + name + "' belts:";
            for (int i = 0; i < _rig.Belts.Count; i++)
                s += " [" + (_rig.Belts[i].side < 0 ? "L" : "R") + " sign " + _beltSign[i] + "]";
            Debug.Log(s, this);
        }
    }

    // ------------------------------------------------------------------ frame

    void Update()
    {
        if (!_ready || _rig == null) return;

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        float vL, vR;
        if (motor != null) { vL = motor.LeftTrackSpeed; vR = motor.RightTrackSpeed; }
        else { vL = manualSpeed; vR = manualSpeed; }

        vL *= visualSpeedScale;
        vR *= visualSpeedScale;

        // One NaN would poison travel permanently: every link localPosition becomes NaN, the meshes
        // vanish, and nothing in the log points at the frame it happened. Drop the bad frame instead.
        if (!Finite(vL) || !Finite(vR)) return;

        // ---- wheels ----
        for (int i = 0; i < _rig.Wheels.Count; i++)
        {
            TrackedChassisRig.Wheel w = _rig.Wheels[i];
            if (w.t == null || w.radius <= 1e-6f) continue;

            float v = w.side < 0 ? vL : w.side > 0 ? vR : (vL + vR) * 0.5f;
            w.angleDeg = Mathf.Repeat(w.angleDeg + _wheelSign[i] * (v / w.radius) * Mathf.Rad2Deg * dt, 360f);
            w.t.localRotation = w.restLocalRot * Quaternion.AngleAxis(w.angleDeg, w.axisLocal);
        }

        // ---- belts ----
        for (int i = 0; i < _rig.Belts.Count; i++)
        {
            TrackedChassisRig.Belt b = _rig.Belts[i];
            float v = b.side < 0 ? vL : vR;

            int sign = _beltSign[i] * (invertTrackDirection ? -1 : 1);
            b.travel = Mathf.Repeat(b.travel + sign * v * dt, b.loopLength);

            PoseBelt(b);
        }
    }

    /// <summary>
    /// Every link takes the pose the loop has at its own rest arc plus travel. Because the arc table is
    /// cumulative and the lookup is a binary search, a non-uniform link pitch stays correct and the cost
    /// is one log2(n) probe per link rather than a scan.
    /// </summary>
    static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

    static void PoseBelt(TrackedChassisRig.Belt b)
    {
        int n = b.links.Length;
        float loop = b.loopLength;

        for (int i = 0; i < n; i++)
        {
            Transform t = b.links[i];
            if (t == null) continue;

            float target = Mathf.Repeat(b.arc[i] + b.travel, loop);

            // arc has n+1 entries, arc[0] = 0 and arc[n] = loop, so target always lands in a segment
            int lo = 0, hi = n;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (b.arc[mid] <= target) lo = mid; else hi = mid;
            }

            float seg = b.arc[lo + 1] - b.arc[lo];
            float f = seg > 1e-9f ? (target - b.arc[lo]) / seg : 0f;

            int a = lo % n;
            int c = (lo + 1) % n;
            t.localPosition = Vector3.Lerp(b.pos[a], b.pos[c], f);
            t.localRotation = Quaternion.Slerp(b.rot[a], b.rot[c], f);
        }
    }
}
