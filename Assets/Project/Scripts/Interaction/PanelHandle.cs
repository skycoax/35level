// =====================================================================================================
//  PanelHandle.cs
//  The grab point on a door. Closing the jaw near it latches the door to the claw; dragging then swings
//  the door about its hinge until the grip is let go.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY. No namespace.
//
//  WHY THIS IS NOT A Grabbable
//  ---------------------------
//  Grabbable + RobotArmGripper is a DESK protocol, and a door breaks all three of its assumptions:
//
//    * RobotArmGripper.FindCandidate() only ever looks in a sphere centred on
//      (aimPoint.xz, ik.WorkPlaneY + searchHeightAboveDesk). The work plane is the arm's tabletop.
//      A fridge handle sits ~1.7 m up and a cabinet handle ~0.6 m; neither is ever inside that sphere,
//      so a Grabbable on a door would simply never be offered as a candidate.
//    * The grab sequence DESCENDS onto the prop and then LIFTS it. A door cannot be lifted; it is
//      constrained to one degree of freedom about a hinge that the gripper knows nothing about.
//    * Attach() reparents the prop under the grip anchor and forces its Rigidbody kinematic. Doing
//      that to a door tears it off its own pivot.
//
//  So the door is driven from the OUTSIDE instead: this component watches the live jaw midpoint and
//  the grip button (RobotArmGripper.GripInputHeld) and does its own, much smaller, latch. Nothing in
//  the gripper's state machine is touched, and the claw stays free to pick up real props.
//
//  THE DRAG IS RELATIVE, WHICH IS WHY IT DOES NOT DRIFT
//  ---------------------------------------------------
//  The obvious mapping - "angle of the jaw about the hinge" - needs the handle's exact rest bearing,
//  and is off by that error the instant the mesh is re-imported or the pivot is nudged. Instead the
//  radial direction from the hinge axis to the jaw is sampled ONCE at latch, together with the door's
//  angle at that moment, and every later frame asks only for the SIGNED ANGLE BETWEEN the latch radial
//  and the live one. Absolute (it is measured from the latch sample, not integrated frame to frame, so
//  it cannot accumulate), independent of where the handle actually sits, and correct for a hinge at any
//  orientation.
//
//  THE REACH TEST IS A CYLINDER, NOT A SPHERE
//  ------------------------------------------
//  The jaw cannot go where it likes. RobotArmCursorIK confines it to a band between the work plane and
//  maxTipClearance above it - driving the shipped rig that is y 0.32 .. 0.51, while the counter handles
//  sit at 0.62 and the fridge handle at 0.71. Judged on straight-line distance every one of those doors
//  is permanently unopenable. Judged on a cylinder - tight in plan view, slack in height - the claw
//  parked directly under a handle counts as being at it, which is what the operator sees anyway. See
//  verticalTolerance.
//
//  RISING EDGE, NOT LEVEL
//  ----------------------
//  Latching on "grip is held AND jaw is near" would snatch the door the moment the operator carried a
//  prop past it with the button down. The latch needs a FRESH press while in range, and refuses while
//  the claw is holding anything.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("Lab/Panel Handle")]
[DefaultExecutionOrder(200)]   // after RobotArmGripper (100) has posed the jaw this frame
public class PanelHandle : MonoBehaviour
{
    // -------------------------------------------------------------------------------------- wiring
    [Header("Wiring (left empty, found automatically)")]
    [Tooltip("The panel this handle swings. Left empty, the nearest HingedPanel up the hierarchy.")]
    public HingedPanel panel;

    [Tooltip("Left empty, the first RobotArmGripper in the scene, re-resolved if it is replaced.")]
    public RobotArmGripper gripper;

    [Tooltip("The point the claw has to reach. Left empty, this transform. Put it ON the handle mesh - " +
             "reach is measured from here, not from the door's origin.")]
    public Transform grabPoint;

    // ----------------------------------------------------------------------------------- behaviour
    [Header("Reach")]
    [Tooltip("How close the jaw midpoint has to be IN PLAN VIEW, in metres, for a fresh grip press to " +
             "latch. Height is judged separately - see verticalTolerance.")]
    [Range(0.02f, 0.5f)] public float latchRadius = 0.10f;

    [Tooltip("Extra vertical slack on top of latchRadius, metres. THE ARM CANNOT REACH MOST HANDLES " +
             "WITHOUT THIS. Driving, RobotArmCursorIK confines the jaw to a band running from the work " +
             "plane (RobotDriveMode.workPlaneAboveMount above the arm mount) to maxTipClearance above " +
             "it - on the shipped rig that is y 0.32..0.51, while a counter handle sits at 0.62 and a " +
             "fridge handle at 0.71. A spherical reach test would make those doors permanently " +
             "unopenable even with the claw parked directly underneath them. Latching on a CYLINDER " +
             "instead - tight in plan, generous in height - reads the same to the operator (the claw " +
             "is at the handle) without retuning the arm's whole work volume, which is shared with " +
             "every desk task.")]
    [Range(0f, 1f)] public float verticalTolerance = 0.30f;

    [Tooltip("How far the jaw may stray before the door is let go. Must be larger than latchRadius or " +
             "the door drops the instant it starts to move away from the claw.")]
    [Range(0.05f, 1f)] public float releaseRadius = 0.32f;

    [Tooltip("Refuse to latch while the claw is carrying a prop. Off lets the operator open a door " +
             "with something already in the jaw, which reads as wrong on a two-finger gripper.")]
    public bool requireEmptyJaw = true;

    // ----------------------------------------------------------------------------------- highlight
    [Header("Hover highlight (cosmetic)")]
    public bool allowHighlight = true;

    [Tooltip("Renderers tinted while the handle is in reach. Left empty, every renderer under the " +
             "panel - i.e. the whole door lights up, which is what makes it readable at 3 m.")]
    public Renderer[] highlightRenderers;

    [Tooltip("Multiplied into the base colour through a shared MaterialPropertyBlock, so no material " +
             "instances are created and nothing leaks into the asset.")]
    public Color highlightMultiply = new Color(1.45f, 1.45f, 1.1f, 1f);

    // --------------------------------------------------------------------------------------- debug
    [Header("Debug")]
    public bool drawGizmos = true;

    // ================================================================================== live state
    static MaterialPropertyBlock s_block;
    static readonly int s_baseColorId = Shader.PropertyToID("_BaseColor");
    static readonly int s_colorId = Shader.PropertyToID("_Color");

    Renderer[] _tinted;
    Color[] _restColors;
    int[] _colorProp;
    bool _highlighted;

    bool _latched;
    bool _prevGrip;
    float _latchAngle;          // panel angle at the instant of the latch
    Vector3 _latchRadial;       // unit radial from the hinge axis to the jaw, at the latch

    // ===================================================================================== public
    /// <summary>True while the claw is dragging this panel.</summary>
    public bool IsLatched { get { return _latched; } }

    /// <summary>The point the claw has to reach, in world space.</summary>
    public Vector3 GrabPointWorld { get { return (grabPoint != null ? grabPoint : transform).position; } }

    /// <summary>Let go right now. Safe at any time.</summary>
    public void ForceRelease() { _latched = false; }

    // ====================================================================================== setup
    void Reset()
    {
        panel = GetComponentInParent<HingedPanel>();
        grabPoint = transform;
    }

    void Awake()
    {
        if (panel == null) panel = GetComponentInParent<HingedPanel>();
        if (grabPoint == null) grabPoint = transform;
        BuildHighlightCache();
    }

    void OnDisable()
    {
        _latched = false;
        SetHighlighted(false);
    }

    void BuildHighlightCache()
    {
        _tinted = (highlightRenderers != null && highlightRenderers.Length > 0)
                ? highlightRenderers
                : (panel != null ? panel.GetComponentsInChildren<Renderer>(true) : GetComponentsInChildren<Renderer>(true));

        _restColors = new Color[_tinted.Length];
        _colorProp = new int[_tinted.Length];
        for (int i = 0; i < _tinted.Length; i++)
        {
            Material m = _tinted[i] != null ? _tinted[i].sharedMaterial : null;
            if (m == null) continue;
            if (m.HasProperty(s_baseColorId)) { _colorProp[i] = s_baseColorId; _restColors[i] = m.GetColor(s_baseColorId); }
            else if (m.HasProperty(s_colorId)) { _colorProp[i] = s_colorId; _restColors[i] = m.GetColor(s_colorId); }
        }
    }

    // ======================================================================================= drive
    void LateUpdate()
    {
        if (panel == null) { SetHighlighted(false); return; }

        if (GamePause.IsPaused)
        {
            // Do NOT drop the door: a pause in the middle of a drag should resume the drag, not slam
            // the door shut. Just stop reading input and stop moving.
            _prevGrip = false;
            return;
        }

        if (gripper == null || !gripper.isActiveAndEnabled)
        {
            gripper = FindFirstObjectByType<RobotArmGripper>(FindObjectsInactive.Exclude);
            if (gripper == null) { _latched = false; SetHighlighted(false); return; }
        }

        Vector3 jaw = gripper.JawMidpointWorld;
        bool inReach = WithinCylinder(jaw, latchRadius);
        bool stillHeld = WithinCylinder(jaw, releaseRadius);

        bool grip = gripper.GripInputHeld;
        bool freshPress = grip && !_prevGrip;
        _prevGrip = grip;

        if (_latched)
        {
            // Let go on button release, on the claw walking away, or on the claw deciding to grab a
            // real prop mid-drag (which it may: this component never blocks the gripper).
            if (!grip || !stillHeld || (requireEmptyJaw && gripper.IsHolding))
            {
                _latched = false;
            }
            else
            {
                DriveFromJaw(jaw);
            }
        }
        else
        {
            bool jawFree = !requireEmptyJaw || !gripper.IsHolding;
            if (inReach && jawFree && freshPress) Latch(jaw);
        }

        SetHighlighted(allowHighlight && (_latched || (inReach && (!requireEmptyJaw || !gripper.IsHolding))));
    }

    /// <summary>
    /// Reach test: a CYLINDER standing on the handle, tight in plan and slack in height. See the
    /// verticalTolerance tooltip for why a sphere puts most of this scene's handles out of reach.
    /// </summary>
    bool WithinCylinder(Vector3 jaw, float radius)
    {
        Vector3 h = GrabPointWorld;
        float dx = jaw.x - h.x, dz = jaw.z - h.z;
        if (dx * dx + dz * dz > radius * radius) return false;
        return Mathf.Abs(jaw.y - h.y) <= radius + verticalTolerance;
    }

    void Latch(Vector3 jaw)
    {
        Vector3 radial = RadialFromAxis(jaw);
        if (radial.sqrMagnitude < 1e-6f) return;   // jaw is sitting ON the hinge line: no lever arm

        _latchRadial = radial.normalized;
        _latchAngle = panel.Angle;
        _latched = true;
    }

    void DriveFromJaw(Vector3 jaw)
    {
        Vector3 radial = RadialFromAxis(jaw);
        if (radial.sqrMagnitude < 1e-6f) return;   // degenerate this frame; hold the last request

        float delta = Vector3.SignedAngle(_latchRadial, radial.normalized, panel.AxisWorld);
        panel.RequestAngle(_latchAngle + delta);
    }

    /// <summary>Component of (p - hinge origin) perpendicular to the hinge axis. Zero on the axis.</summary>
    Vector3 RadialFromAxis(Vector3 p)
    {
        return Vector3.ProjectOnPlane(p - panel.OriginWorld, panel.AxisWorld);
    }

    // =================================================================================== highlight
    void SetHighlighted(bool on)
    {
        if (on == _highlighted) return;
        _highlighted = on;
        if (_tinted == null || _colorProp == null) return;

        if (s_block == null) s_block = new MaterialPropertyBlock();

        for (int i = 0; i < _tinted.Length; i++)
        {
            Renderer r = _tinted[i];
            if (r == null || _colorProp[i] == 0) continue;

            if (on)
            {
                s_block.Clear();
                Color c = _restColors[i];
                s_block.SetColor(_colorProp[i], new Color(c.r * highlightMultiply.r,
                                                          c.g * highlightMultiply.g,
                                                          c.b * highlightMultiply.b,
                                                          c.a));
                r.SetPropertyBlock(s_block);
            }
            else
            {
                r.SetPropertyBlock(null);
            }
        }
    }

    // ====================================================================================== gizmos
    void OnDrawGizmosSelected()
    {
        if (!drawGizmos) return;

        Vector3 h = GrabPointWorld;

        // Boxes, not spheres: the reach test is a cylinder and a sphere gizmo would lie about the
        // vertical slack that makes these handles reachable at all.
        Gizmos.color = _latched ? new Color(1f, 0.55f, 0.15f, 1f) : new Color(0.35f, 1f, 0.55f, 0.9f);
        Gizmos.DrawWireCube(h, new Vector3(latchRadius * 2f,
                                           (latchRadius + verticalTolerance) * 2f,
                                           latchRadius * 2f));

        Gizmos.color = new Color(0.35f, 1f, 0.55f, 0.22f);
        Gizmos.DrawWireCube(h, new Vector3(releaseRadius * 2f,
                                           (releaseRadius + verticalTolerance) * 2f,
                                           releaseRadius * 2f));
    }
}
