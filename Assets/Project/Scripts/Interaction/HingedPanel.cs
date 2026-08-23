// =====================================================================================================
//  HingedPanel.cs
//  One swinging panel: a cabinet door, a fridge door, a lid. Owns nothing but an angle.
//  Unity 6000.5 / URP. No namespace (matches Grabbable.cs / RobotArmGripper.cs).
//
//  WHY THE COMPONENT SITS ON A PIVOT AND NOT ON THE DOOR
//  ----------------------------------------------------
//  An imported door mesh has its origin wherever the artist left it - for Holodilnik_Dverca_01 that is
//  the middle of the panel, not the hinge edge. Rotating that transform swings the door about its own
//  centre and half of it sweeps through the fridge. So the SETUP (LabInteractionBuilder) inserts an
//  empty parent placed exactly on the hinge line and puts this component there; the door hangs off it
//  unchanged. Every angle here is therefore a plain localRotation about a local axis, with no offset
//  arithmetic anywhere - which is also why it survives the door being re-imported at a new scale.
//
//  THE CLOSED POSE IS SERIALISED, NOT SAMPLED IN Awake
//  --------------------------------------------------
//  Sampling "closed" at Awake means the closed pose is whatever the scene was saved with. Leave a door
//  half open in the editor, press play, and that half-open pose silently becomes the new zero - the
//  door can then never be shut, and the error compounds every time the scene is saved. closedLocalRot
//  is captured ONCE, when the pivot is built (or from the Capture Closed context menu), and is the only
//  reference pose this component ever uses.
//
//  NO PHYSICS, NO JOINTS
//  ---------------------
//  A HingeJoint would need a Rigidbody on the door, which would need the door to be dynamic, which
//  would let the tracked robot shove it through the wall the first time it clips a corner. The claw is
//  the only thing allowed to move a panel (see PanelHandle), so the angle is driven directly and the
//  door's collider stays on a static, kinematic transform.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("Lab/Hinged Panel")]
public class HingedPanel : MonoBehaviour
{
    // ------------------------------------------------------------------------------------- geometry
    [Header("Hinge")]
    [Tooltip("Rotation axis in THIS pivot's local space. Vector3.up for a normal upright door; the " +
             "sign of openAngle decides which way it swings, so this can stay +up for both leaves of " +
             "a double cabinet.")]
    public Vector3 hingeAxisLocal = Vector3.up;

    [Tooltip("Degrees from closed at full open. NEGATIVE swings the other way. |value| under ~5 makes " +
             "the panel effectively fixed.")]
    public float openAngle = 100f;

    // ------------------------------------------------------------------------------------ behaviour
    [Header("Motion")]
    [Tooltip("Fastest the panel is allowed to swing, deg/s. Caps how hard the claw can whip a door " +
             "when the operator throws the cursor across the room.")]
    [Range(30f, 720f)] public float maxSpeed = 240f;

    [Tooltip("Seconds to ease onto the angle the claw is asking for. 0 is instant and reads as rigid; " +
             "a little lag reads as weight.")]
    [Range(0f, 0.5f)] public float smoothTime = 0.06f;

    [Tooltip("Angle below which the panel counts as shut, degrees. Contents of a StorageContainer are " +
             "unreachable while every one of its doors is inside this band.")]
    [Range(0f, 30f)] public float shutBand = 4f;

    // -------------------------------------------------------------------------------------- blocking
    [Header("Obstruction")]
    [Tooltip("Stall against anything standing in the way instead of sweeping through it. THIS IS NOT " +
             "COSMETIC. TrackedChassisMotor does not depenetrate - it only refuses to ENTER an " +
             "overlapping pose - so a door that swings through the parked robot leaves it overlapping, " +
             "every candidate pose then fails, and the machine is frozen where it stands. A door that " +
             "simply stops against the hull cannot create that state in the first place.")]
    public bool stopAgainstObstacles = true;

    [Tooltip("Layers a swinging panel is stopped by.")]
    public LayerMask blockerMask = ~0;

    [Tooltip("Buffer size for the sweep test. Raise it if the warning fires.")]
    [Range(4, 32)] public int maxBlockerResults = 12;

    // ------------------------------------------------------------------------------------ reference
    [SerializeField, HideInInspector]
    Quaternion closedLocalRot = Quaternion.identity;

    [SerializeField, HideInInspector]
    bool hasClosedRot;

    // ----------------------------------------------------------------------------------- live state
    float _angle;          // degrees from closed, always between 0 and openAngle inclusive
    float _target;
    float _vel;

    Collider[] _own;                   // this panel's own colliders, never an obstruction
    Collider[] _sweep;                 // preallocated query buffer
    HashSet<Collider> _baseline;       // whatever the panel already touches WHEN SHUT
    bool _baselined;
    bool _warnedBufferFull;

    // ========================================================================================= public
    /// <summary>Degrees from the closed pose. Signed the same way as openAngle.</summary>
    public float Angle { get { return _angle; } }

    /// <summary>0 = shut, 1 = at openAngle. Direction-agnostic, so a left and a right leaf agree.</summary>
    public float Open01
    {
        get { return (Mathf.Abs(openAngle) < 1e-3f) ? 0f : Mathf.Clamp01(_angle / openAngle); }
    }

    /// <summary>True while the panel is inside shutBand of closed.</summary>
    public bool IsShut { get { return Mathf.Abs(_angle) <= shutBand; } }

    /// <summary>The pose the panel returns to at angle 0. Set by the builder, not by the scene state.</summary>
    public Quaternion ClosedLocalRotation { get { return hasClosedRot ? closedLocalRot : transform.localRotation; } }

    /// <summary>World-space hinge axis, normalised. The axis the claw's drag is measured about.</summary>
    public Vector3 AxisWorld
    {
        get
        {
            Vector3 a = transform.TransformDirection(hingeAxisLocal);
            return (a.sqrMagnitude > 1e-8f) ? a.normalized : Vector3.up;
        }
    }

    /// <summary>World point the hinge line passes through.</summary>
    public Vector3 OriginWorld { get { return transform.position; } }

    /// <summary>
    /// Ask for an angle. Clamped into [0, openAngle] and approached at maxSpeed - callers may pass a
    /// wildly out-of-range value every frame (the claw does, whenever the operator drags past the
    /// stop) and it is this method's job to make that harmless.
    /// </summary>
    public void RequestAngle(float degrees)
    {
        float lo = Mathf.Min(0f, openAngle);
        float hi = Mathf.Max(0f, openAngle);
        _target = Mathf.Clamp(degrees, lo, hi);
    }

    /// <summary>Ask for a normalised opening. 0 shuts the panel, 1 opens it fully.</summary>
    public void RequestOpen01(float t) { RequestAngle(openAngle * Mathf.Clamp01(t)); }

    /// <summary>Jump straight to an angle with no easing. For scene setup and cutscenes.</summary>
    public void SnapToAngle(float degrees)
    {
        float lo = Mathf.Min(0f, openAngle);
        float hi = Mathf.Max(0f, openAngle);
        _angle = _target = Mathf.Clamp(degrees, lo, hi);
        _vel = 0f;
        Apply();
    }

    /// <summary>
    /// Re-read the current pose as "closed". Call it from the builder once the pivot is placed, or by
    /// hand after nudging a door in the editor - never at runtime, or the door loses its zero.
    /// </summary>
    [ContextMenu("Capture Closed Pose")]
    public void CaptureClosedPose()
    {
        closedLocalRot = transform.localRotation;
        hasClosedRot = true;
        _angle = _target = 0f;
        _vel = 0f;
    }

    // ========================================================================================= unity
    void Awake()
    {
        // A pivot built by LabInteractionBuilder always has this; a hand-added component on an
        // already-square door does not, and its current pose is the only sane zero available.
        if (!hasClosedRot) CaptureClosedPose();
        else SnapToAngle(0f);
    }

    void LateUpdate()
    {
        if (GamePause.IsPaused) return;

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        if (!_baselined) CaptureBaseline();

        float next = (smoothTime > 1e-4f)
                   ? Mathf.SmoothDamp(_angle, _target, ref _vel, smoothTime, maxSpeed, dt)
                   : Mathf.MoveTowards(_angle, _target, maxSpeed * dt);

        if (Mathf.Abs(next - _angle) < 1e-4f) return;   // already there: nothing to test, nothing to do

        // Try the new angle for real, then take it back if something is standing there. Posing the
        // transform and querying is exact - reproducing the swept box arithmetic by hand would have to
        // agree with Unity's own collider maths on every hinge orientation, and would drift the first
        // time a door is re-imported at a different scale.
        float prevAngle = _angle;
        Quaternion prevRot = transform.localRotation;

        _angle = next;
        Apply();

        if (stopAgainstObstacles && IsObstructed())
        {
            _angle = prevAngle;
            transform.localRotation = prevRot;
            _vel = 0f;
            // Stop ASKING for the blocked angle too, or the panel grinds against the obstacle every
            // frame and springs open the instant it moves away, which reads as the door being alive.
            _target = prevAngle;
        }
    }

    void Apply()
    {
        Vector3 axis = (hingeAxisLocal.sqrMagnitude > 1e-8f) ? hingeAxisLocal.normalized : Vector3.up;
        transform.localRotation = ClosedLocalRotation * Quaternion.AngleAxis(_angle, axis);
    }

    // =================================================================================== obstruction
    /// <summary>
    /// Whatever the panel is already touching while SHUT - the carcass it hangs on, the frame, the
    /// floor under a low cabinet - is not an obstruction, it is the furniture. Recording it once at
    /// the closed pose is what lets the sweep test use a plain "hit anything?" rule without a
    /// hand-maintained ignore list that would go stale every time a cabinet is rebuilt.
    /// </summary>
    void CaptureBaseline()
    {
        _baselined = true;
        _own = GetComponentsInChildren<Collider>(true);
        _sweep = new Collider[Mathf.Max(4, maxBlockerResults)];
        _baseline = new HashSet<Collider>();

        float keep = _angle;
        Quaternion keepRot = transform.localRotation;

        _angle = 0f;
        Apply();
        CollectOverlaps(_baseline);

        _angle = keep;
        transform.localRotation = keepRot;
    }

    bool IsObstructed()
    {
        return CollectOverlaps(null);
    }

    /// <summary>
    /// Overlap every own BoxCollider at the CURRENT pose. With a sink, records what was hit and always
    /// returns false; without one, returns true on the first hit that is neither ours nor baseline.
    /// </summary>
    bool CollectOverlaps(HashSet<Collider> sink)
    {
        if (_own == null || _sweep == null) return false;

        for (int i = 0; i < _own.Length; i++)
        {
            BoxCollider box = _own[i] as BoxCollider;
            if (box == null || box.isTrigger) continue;      // the builder only ever fits boxes

            Transform bt = box.transform;
            Vector3 centre = bt.TransformPoint(box.center);
            Vector3 half = Vector3.Scale(box.size * 0.5f, AbsScale(bt.lossyScale));

            int n = Physics.OverlapBoxNonAlloc(centre, half, _sweep, bt.rotation,
                                               blockerMask.value, QueryTriggerInteraction.Ignore);
            if (n > _sweep.Length)
            {
                n = _sweep.Length;
                if (!_warnedBufferFull)
                {
                    _warnedBufferFull = true;
                    Debug.LogWarning("[HingedPanel] sweep filled its " + _sweep.Length +
                                     " collider buffer on '" + name + "'; raise maxBlockerResults.", this);
                }
            }

            for (int k = 0; k < n; k++)
            {
                Collider hit = _sweep[k];
                if (hit == null) continue;
                if (hit.transform.IsChildOf(transform)) continue;        // ourselves and the leaf

                if (sink != null) { sink.Add(hit); continue; }
                if (_baseline != null && _baseline.Contains(hit)) continue;
                return true;
            }
        }
        return false;
    }

    static Vector3 AbsScale(Vector3 s)
    {
        return new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
    }

    // ======================================================================================== gizmos
    void OnDrawGizmosSelected()
    {
        Vector3 o = OriginWorld;
        Vector3 a = AxisWorld;

        Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.9f);
        Gizmos.DrawLine(o - a * 0.25f, o + a * 0.25f);

        // The swept arc, drawn from the closed pose so it reads even while the door stands open.
        Quaternion closed = transform.parent != null
                          ? transform.parent.rotation * ClosedLocalRotation
                          : ClosedLocalRotation;
        Vector3 radial = closed * Vector3.forward * 0.3f;

        Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.5f);
        const int steps = 12;
        Vector3 prev = o + radial;
        for (int i = 1; i <= steps; i++)
        {
            float t = openAngle * i / steps;
            Vector3 p = o + Quaternion.AngleAxis(t, a) * radial;
            Gizmos.DrawLine(prev, p);
            prev = p;
        }
        Gizmos.DrawLine(o, o + radial);
        Gizmos.DrawLine(o, prev);
    }
}
