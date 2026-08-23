// =====================================================================================================
//  RobotArmGripper.cs
//  Hold-LMB, KINEMATIC pick / carry / release for the 3-DOF RobotArm rig, layered on top of
//  RobotArmCursorIK WITHOUT modifying it (there is no IK_PATCH.md - none is needed, see section 1).
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY (UnityEngine.Input.* throws here). No namespace.
//
//  Put this on the same GameObject as RobotArmCursorIK. Everything else resolves by BONE NAME, so the
//  prefab instance can be re-dragged, renamed and rescaled freely.
//
// -----------------------------------------------------------------------------------------------------
//  1. INTEGRATION WITH RobotArmCursorIK - TWO PUBLIC FIELDS, ZERO EDITS
// -----------------------------------------------------------------------------------------------------
//  The IK drives its FINGERTIP MIDPOINT to a point that it derives from the cursor. It owns
//  yaw / upperarm / forearm and nothing else. This component owns flo_1, flo_2, fup_1, fup_2 and the
//  two IK inputs that are already public:
//
//      ik.targetOverride  -> a Transform, read INSIDE the followCursor branch of the IK's
//                            UpdateTargetFromCursor(). Pointing it at a runtime transform steers the
//                            arm in FULL 3D without ever touching followCursor.
//      ik.tipClearance    -> the IK's aim height above the desk. ClampToDesk() floors the override
//                            point at deskHeight + tipClearance, so the two are written together and
//                            kept consistent to the millimetre; otherwise that floor silently eats
//                            any downward command.
//
//  ik.SetTarget() IS NEVER CALLED. It sets followCursor = false as a side effect, which permanently
//  kills cursor following - that is the trap this design routes around. targetOverride has no such
//  side effect, and if something else has turned followCursor off we turn it back on and warn once.
//
//  WHY targetOverride AND NOT "just tipClearance": the IK re-intersects the cursor ray at its OWN aim
//  height. Raising tipClearance while the mouse is still therefore slides the aim point sideways by
//  dh / tan(cameraPitch) = 0.279 * dh on this 74.4 deg camera - 28 mm per 100 mm of lift. A design
//  that writes only tipClearance cannot correct that, and its candidate test (a world-space horizontal
//  radius) silently stops matching anything once the hover height gets large. Here the cursor point is
//  computed ONCE by this component, at a FIXED plane (deskHeight + cursorPlaneClearance), and handed to
//  the arm through targetOverride. The XZ the operator points at is the XZ the fingertips grip at, at
//  every height: a descent is purely vertical and a lift cannot drag the prop out from under the
//  pointer.
//
//  THE POINT THE IK DRIVES IS NOT THE POINT THE JAW GRIPS AT. RobotArmCursorIK caches its fingertip
//  offset ONCE, in Awake, at the REST jaw pose (_tipInForeArm), and carries it rigidly on the forearm.
//  The moment the jaw moves, the LIVE midpoint of flo_2/fup_2 separates from it - on the shipped rig by
//  about 2.1 mm at full close, along the fingers. Because this component owns all three axes it
//  measures that offset live,
//        drift = JawMidpointWorld - ik.TipPosition
//  and commands  goal = desired - drift,  so the LIVE jaw midpoint lands on the commanded point in all
//  three axes. (A design that only writes tipClearance can compensate the vertical component and
//  nothing else; the horizontal residual then rotates with the arm's swivel and can never be removed.)
//  The correction is clamped and smoothed, and it is not a feedback loop: drift is a function of the
//  jaw angle and the arm's ORIENTATION, not of the commanded point.
//
//  EXECUTION ORDER  [DefaultExecutionOrder(100)], and the work is split deliberately:
//      Update()      - sense, input, candidate, state machine, servos, then DriveIK().
//                      All Updates run before all LateUpdates, so the two IK inputs written here are
//                      consumed by RobotArmCursorIK.LateUpdate IN THE SAME FRAME. No height lag.
//      LateUpdate()  - runs AFTER the IK has posed the arm this frame (order 100 > the IK's 0), which
//                      is requirement 6: the jaw is posed, the grip anchor is placed and the held prop
//                      is carried using the CURRENT frame's arm pose, so a carried prop never trails
//                      the gripper by a frame.
//  The one-frame-old quantities are the sensed jaw midpoint and the drift correction, both of which
//  are smooth and millimetre-scale.
//
// -----------------------------------------------------------------------------------------------------
//  2. THE JAW IS MEASURED AT AWAKE, NEVER HARDCODED
// -----------------------------------------------------------------------------------------------------
//  Step 1 - AXIS AND SIGN, per finger. Each proximal bone is rotated +p and -p degrees about each of
//  its three LOCAL axes and the SIGNED jaw opening is sampled, giving a central-difference derivative
//  d(opening)/d(degree) per axis. The axis with the largest |derivative| wins; the CLOSING SIGN is
//  minus the sign of that derivative, so +theta always closes whichever way the bone is authored.
//  A finger whose best derivative is below inertThreshold is marked INERT (sign 0, rate 0) and is never
//  written at all - better a one-sided jaw than a finger spinning about a fallback axis every frame.
//
//  Step 2 - THE OPENING TABLE. A linear rate measured at the rest pose is not good enough: extrapolated
//  to the ~32 deg needed to shut this jaw it is ~2 mm out at the closed end, which on a 20-70 mm prop
//  is the difference between a grip and a miss, and it makes close01 = 1 not actually shut the pads.
//  So the jaw is SWEPT: calibrationSamples poses from thetaMin to a headroomed estimate of full
//  closure, recording opening(theta), truncated at the first sample that stops narrowing or that has
//  effectively closed. That table and its exact piecewise-linear inverse are the whole jaw model.
//
//  The opening is measured as a SIGNED projection on the jaw axis captured at rest and carried in the
//  wrist's rotation (Transform.TransformDirection ignores scale, so the stored axis stays unit and the
//  projection stays in metres at any rig scale). A plain distance would turn back UP once the pads
//  cross, which would make the table non-invertible; the signed projection goes through zero instead.
//
//  flo_2 / fup_2 have no children and cannot change the opening, so they are driven as a cosmetic
//  fingertip curl at tipCurlRatio of the jaw angle. Their axis and sign are derived too, by picking the
//  pad's local axis most parallel in world space to the proximal joint's closing axis.
//
//  EVERY write is  bone.localRotation = restLocalRotation * Quaternion.AngleAxis(delta, localAxis),
//  with the rest rotation captured in Awake. Post-multiplying makes the delta act about the bone's OWN
//  local axis - identical to Transform.Rotate(..., Space.Self). No absolute Eulers anywhere: all four
//  of these bones carry non-identity authored rest rotations (flo_1 345.2, flo_2 23.1, fup_1 8.5,
//  fup_2 336.9 about X) and assigning absolutes shears the rig. Calibration restores the authored
//  rest pose on EVERY exit path, including the failure ones.
//
// -----------------------------------------------------------------------------------------------------
//  3. STATE MACHINE - the whole contract, in one table
// -----------------------------------------------------------------------------------------------------
//  state       tip height          jaw target            aim XZ                    leaves when
//  ---------------------------------------------------------------------------------------------------
//  Hover       hoverClearance      idleClose01 (open)    cursor (snap)             LMB down + candidate
//  Descending  graspClearance      width + approach      cursor, pulled <=          height + jaw reached
//                                                        maxLatchOffset at the prop  and tip within
//                                                                                   attachRadius
//  Closing     graspClearance      width - squeeze       same bounded latch        jaw reached -> Attach
//  Lifting     carryClearance      hold grip             cursor (blend)            carry height reached
//  Carrying    carryClearance      hold grip             cursor (snap)             LMB up
//  Lowering    placeClearance      hold grip             where LMB was released    place height reached
//              (recomputed LIVE)                                                   -> Detach
//  Opening     placeClearance      idleClose01 (open)    same                      jaw open
//  Retracting  hoverClearance      idleClose01 (open)    cursor (blend)            hover height reached
//
//  THE AIM LATCH IS BOUNDED. During Descending/Closing the aim is pulled towards the prop, because
//  100% raw cursor means the pads track every hand tremor through the ~0.5 s descend-and-close and the
//  attach predicate may simply never fire. But an unbounded latch is worse: the arm walks off to
//  wherever the candidate is and the assist reads as magnetic. Here the latch is clamped to
//  maxLatchOffset (35 mm) from the live cursor point, and the candidate search only ever accepts props
//  within maxLatchOffset + 0.9*attachRadius of the aim point, so a highlighted prop is ALWAYS one the
//  latch can reach. "Highlight it, then refuse it for 2.5 s, then lock the button out" is not a
//  reachable failure mode.
//
//  INTERRUPTION RULES - these are the point of an explicit machine:
//    * LMB released in Descending or Closing -> Retracting. Nothing was attached, nothing to restore.
//    * LMB released in Lifting               -> Lowering directly (skips Carrying): put it back down.
//    * LMB pressed again in Lowering         -> Lifting. The operator changed their mind mid-place.
//    * Candidate destroyed / disabled / taken before Attach -> Retracting, and this does NOT lock the
//      button out: it was not the operator's fault. Only the TIMEOUT aborts set the one-press-one-
//      attempt block, because those are the ones that would otherwise oscillate under a held button.
//    * HELD PROP DESTROYED -> ForgetHeld() drops the bookkeeping without touching the dead object.
//      HELD PROP SetActive(false) -> treated as lost and released properly (activeInHierarchy test),
//      so the machine cannot mime a carry and a place with an invisible object.
//    * CURSOR OUT OF REACH mid-grab: the height still converges, but the attach test also requires the
//      LIVE jaw midpoint to be within attachRadius of the prop horizontally. When the IK has clamped
//      the goal to its 0.717 m envelope that never becomes true, and graspTimeout aborts cleanly.
//    * A press landing in the ~0.2 s Opening window is honoured as soon as the jaw is open, the same
//      way Retracting does, so rapid place-then-repick is not silently dropped.
//    * EVERY transient state has a timeout that fails FORWARD. Only Hover and Carrying are steady.
//    * Component disabled / scene unloaded while holding -> the prop is released and fully restored,
//      and ik.tipClearance / ik.targetOverride are put back exactly as they were found in Awake. (An
//      earlier revision of this design left tipClearance at the carry height, which parks the arm
//      140 mm in the air AND skews the IK's cursor plane, with no way back short of an inspector edit.)
//
//  All three actuators (height, jaw, aim XZ) are Mathf/Vector3.SmoothDamp with an explicit dt and a
//  hard max-speed cap: critically damped, slew limited, frame-rate independent, and continuous across
//  every transition, because a transition only ever changes the TARGET, never the current value.
//
// -----------------------------------------------------------------------------------------------------
//  4. ATTACHMENT
// -----------------------------------------------------------------------------------------------------
//  The grip anchor is a runtime GameObject at the SCENE ROOT (identity scale) whose world pose is
//  written every LateUpdate. Root level matters: the arm root is uniformly scaled 0.18, and
//  SetParent(worldPositionStays: true) under a scaled parent rewrites the child's localScale to ~5.55
//  to compensate. Correct, but a trap the moment anyone edits the prop while held. At identity scale
//  the prop keeps its authored localScale.
//
//  While held, the anchor is WELDED to a wrist-local pose captured at the instant of attach, so the
//  residual jaw motion cannot translate the prop or pollute the release velocity. The reparented
//  transform is the RIGIDBODY's (Grabbable.BodyTransform), never blindly the marker's, so a Grabbable
//  on a child of the body carries the body instead of being torn off it.
//
//  isKinematic is forced true; the ORIGINAL isKinematic, useGravity, interpolation and detectCollisions
//  are all remembered and restored on release - nothing assumes a prop started non-kinematic, or with
//  gravity on, or with a Rigidbody at all (a collider-only prop is handled). On release the prop is
//  reparented to its ORIGINAL parent and handed the smoothed gripper linear + angular velocity, so it
//  can be thrown or placed naturally.
//
//  NO PER-FRAME ALLOCATIONS: structs only, one preallocated Collider[] for the overlap query, no LINQ,
//  no arrays built at runtime, and no string concatenation on any path that is not already behind
//  logStateChanges (Object.name allocates a managed string every read).
//  UnityEngine.Object.GetInstanceID() is OBSOLETE in this Unity version and appears nowhere.
// =====================================================================================================

using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>Explicit gripper states. Reading this enum tells you exactly what the arm will do next.</summary>
public enum GripState
{
    /// <summary>Jaw open at hover height, cursor drives XZ, nearest fitting prop is highlighted.</summary>
    Hover = 0,
    /// <summary>LMB is down: descending onto the candidate, jaw pre-shaped to its width.</summary>
    Descending = 1,
    /// <summary>Jaw closing onto the candidate. Attaches when it reaches the grip width.</summary>
    Closing = 2,
    /// <summary>Prop attached, rising to carry height while the aim blends back to the cursor.</summary>
    Lifting = 3,
    /// <summary>Steady state with a prop held: cursor drives XZ at carry height.</summary>
    Carrying = 4,
    /// <summary>LMB released: descending to set the prop back down where the operator let go.</summary>
    Lowering = 5,
    /// <summary>Prop already detached and restored; the jaw is opening clear of it.</summary>
    Opening = 6,
    /// <summary>Empty jaw returning to hover height, aim blending back to the cursor.</summary>
    Retracting = 7,
}

[DisallowMultipleComponent]
[DefaultExecutionOrder(100)]   // AFTER RobotArmCursorIK (no order attribute = 0), in Awake AND LateUpdate
[AddComponentMenu("Robot Arm/Robot Arm Gripper")]
public class RobotArmGripper : MonoBehaviour
{
    // ========================================================================================= wiring
    [Header("Arm")]
    [Tooltip("The IK driver this gripper rides on. Auto-resolved from this GameObject, then its " +
             "parents, then its children.")]
    public RobotArmCursorIK ik;

    [Header("Gripper bones (auto-resolved BY NAME in Reset / OnValidate - never by path)")]
    [Tooltip("Rigid frame a held prop is welded to, and the frame the jaw axis is stored in. Leave " +
             "empty: it falls back to the proximal finger's own parent, which is the wrist by " +
             "construction.")]
    public Transform wristBone;
    [Tooltip("Lower jaw proximal joint (flo_1). One of the two bones that open and close the jaw.")]
    public Transform lowerProximal;
    [Tooltip("Lower jaw fingertip pad (flo_2). No children, so it cannot change the opening - it is " +
             "driven as a cosmetic curl only.")]
    public Transform lowerTip;
    [Tooltip("Upper jaw proximal joint (fup_1).")]
    public Transform upperProximal;
    [Tooltip("Upper jaw fingertip pad (fup_2).")]
    public Transform upperTip;

    [Header("Names used by the auto-resolver")]
    public string wristBoneName = "wrist";
    public string lowerProximalName = "flo_1";
    public string lowerTipName = "flo_2";
    public string upperProximalName = "fup_1";
    public string upperTipName = "fup_2";

    // ======================================================================================= heights
    [Header("Heights (metres above the desk surface - these are LIVE jaw-midpoint heights)")]
    [Tooltip("Jaw midpoint height while hovering with an empty jaw.")]
    [Range(0f, 0.2f)] public float hoverClearance = 0.100f;
    [Tooltip("Jaw midpoint height while carrying a prop.")]
    [Range(0f, 0.2f)] public float carryClearance = 0.140f;
    [Tooltip("Floor for the grasp height, so the fingertips cannot be driven into the tabletop when a " +
             "prop is very flat.")]
    [Range(0f, 0.1f)] public float minGraspClearance = 0.010f;
    [Tooltip("Ceiling for every commanded height. The IK's tipClearance field is [Range(0, 0.2)].")]
    [Range(0.02f, 0.2f)] public float maxTipClearance = 0.190f;
    [Tooltip("Gap left under a prop when it is set back down, so it settles instead of interpenetrating.")]
    [Range(0f, 0.02f)] public float placeGap = 0.002f;

    [Header("Height servo")]
    [Range(0.01f, 1f)] public float heightSmoothTime = 0.10f;
    [Tooltip("Hard cap on vertical jaw speed, m/s.")]
    public float maxVerticalSpeed = 0.60f;
    [Tooltip("How close the height has to be to its target before the machine calls it arrived.")]
    [Range(0.0005f, 0.02f)] public float heightTolerance = 0.004f;

    // ========================================================================================== jaw
    [Header("Jaw")]
    [Tooltip("Normalised close value used whenever the jaw is 'open'. 0 = the widest calibrated pose.")]
    [Range(0f, 1f)] public float idleClose01 = 0f;
    [Tooltip("Extra degrees per finger the jaw may open BEYOND its authored rest pose. 0 keeps the " +
             "rest pose as the widest opening, which is what the shipped rig wants.")]
    [Range(0f, 20f)] public float extraOpenDegrees = 0f;
    [Tooltip("Safety ceiling on the swept close angle per finger, degrees. The measured rig needs " +
             "about 32; this only ever clamps a mis-measurement.")]
    [Range(5f, 90f)] public float maxCloseAngleLimit = 60f;
    [Tooltip("The sweep stops at the first pose whose opening falls below this, so close01 = 1 shuts " +
             "the jaw without driving the two pads through each other.")]
    [Range(0f, 0.02f)] public float minOpening = 0.0015f;
    [Tooltip("How far the calibration sweep is allowed to reach past the linear estimate of full " +
             "closure. The sweep truncates itself, so this only has to be generous.")]
    [Range(1f, 3f)] public float sweepHeadroom = 1.35f;
    [Tooltip("Poses recorded by the calibration sweep. 48 gives ~0.9 deg resolution on this rig; the " +
             "table is interpolated, so the residual error is second order.")]
    [Range(8, 128)] public int calibrationSamples = 48;
    [Range(0.01f, 0.5f)] public float jawSmoothTime = 0.06f;
    [Tooltip("Hard cap on jaw speed in normalised close units per second.")]
    public float jawMaxSpeed = 3f;
    [Tooltip("How close the normalised jaw value has to be to its target before a state calls it done.")]
    [Range(0.002f, 0.2f)] public float jawTolerance = 0.03f;
    [Tooltip("How much wider than the prop the jaw is pre-shaped during the descent, metres.")]
    [Range(0f, 0.05f)] public float approachMargin = 0.012f;
    [Tooltip("How far PAST the prop's measured width the jaw closes, metres. Purely cosmetic - the " +
             "hold is kinematic - but it is what makes the grip read as a grip.")]
    [Range(0f, 0.01f)] public float squeeze = 0.0015f;
    [Tooltip("Fingertip pad curl as a fraction of the jaw angle. Cosmetic only; these bones have no " +
             "children and cannot change the opening.")]
    [Range(0f, 1.5f)] public float tipCurlRatio = 0.35f;
    [Tooltip("Probe amplitude used to find the hinge axis and sign in Awake, degrees. Central " +
             "difference, so the rig is put back exactly where it started.")]
    [Range(1f, 20f)] public float probeDegrees = 5f;
    [Tooltip("Probe all three local axes per finger and keep the most effective one. Turn off only to " +
             "force the fallback axis below.")]
    public bool autoDetectJawAxis = true;
    [Tooltip("Axis used when auto-detection is off. The shipped rig uses local X on both fingers - but " +
             "that is MEASURED, not assumed, whenever auto-detection is on.")]
    public Vector3 fallbackJawAxis = Vector3.right;
    [Tooltip("A finger whose best measured travel is below this (metres of opening per degree) is " +
             "treated as INERT and is never written. 1e-6 m/deg = 1 micron per degree.")]
    public float inertThreshold = 1e-6f;

    // ==================================================================================== candidates
    [Header("Candidate search (non-allocating)")]
    [Tooltip("Layers the overlap query looks at. The Grabbable component is ALSO required, so the " +
             "desk top and its four legs are ignored even with this left at Everything.")]
    public LayerMask grabbableMask = ~0;
    [Tooltip("Radius of the overlap sphere, metres. Centred on the AIM POINT at working height - the " +
             "place the arm is being driven to - not on the fingertips, so hovering 100 mm up still " +
             "finds props sitting on the desk.")]
    [Range(0.02f, 0.4f)] public float searchRadius = 0.090f;
    [Tooltip("Height above the desk the search sphere is centred at.")]
    [Range(0f, 0.2f)] public float searchHeightAboveDesk = 0.035f;
    [Tooltip("A prop is only a candidate if its width across the jaw is at most this fraction of the " +
             "widest calibrated opening.")]
    [Range(0.3f, 1f)] public float fitSafety = 0.92f;
    [Tooltip("How close the LIVE jaw midpoint has to be to the prop, horizontally, before the jaw is " +
             "allowed to close on it. This is the out-of-reach guard.")]
    [Range(0.005f, 0.1f)] public float attachRadius = 0.030f;
    [Tooltip("How far the aim is allowed to be pulled off the cursor towards the prop during the " +
             "descent. Bounds the assist so it reads as a nudge, not a magnet. It also bounds which " +
             "props may be highlighted at all, so a highlighted prop is always reachable.")]
    [Range(0f, 0.08f)] public float maxLatchOffset = 0.035f;
    [Tooltip("Maximum colliders considered per query. Preallocated once; never resized at runtime.")]
    [Range(4, 64)] public int maxOverlapResults = 16;

    // ======================================================================================= attach
    [Header("Attach / release")]
    [Tooltip("Turn off the held prop's collisions so a kinematic body dragged through the desk cannot " +
             "shove anything. The ORIGINAL value is restored on release.")]
    public bool disableCollisionsWhileHeld = true;
    [Tooltip("How much of the gripper's velocity a released prop keeps. 0 = place it dead.")]
    [Range(0f, 2f)] public float throwVelocityScale = 1f;
    public float maxThrowSpeed = 3f;
    [Range(0f, 2f)] public float throwSpinScale = 1f;
    public float maxThrowSpin = 20f;
    [Tooltip("Smoothing on the measured gripper velocity, seconds. Too short and one hitched frame " +
             "launches the prop across the room.")]
    [Range(0.005f, 0.3f)] public float velocitySmoothTime = 0.04f;

    // ========================================================================================== aim
    [Header("Aim (horizontal) control")]
    [Tooltip("Uncheck to leave the arm entirely to the IK and drive only the jaw - useful for A/B " +
             "testing this component against the bare IK.")]
    public bool driveArm = true;
    [Tooltip("Height the cursor ray is intersected at to produce the aim point. FIXED on purpose: it " +
             "is what stops the aim sliding sideways as the jaw is raised and lowered. Matching the " +
             "IK's own authored tipClearance (0.012) reproduces the bare IK's mapping exactly.")]
    [Range(0f, 0.2f)] public float cursorPlaneClearance = 0.012f;
    [Tooltip("Aim smoothing while the cursor is in direct control. Near zero: the IK's own 0.09 s " +
             "servo is the smoothing that matters.")]
    [Range(0.0005f, 0.1f)] public float aimSnapSmoothTime = 0.001f;
    [Tooltip("Aim smoothing while the aim is latched towards a prop.")]
    [Range(0.01f, 0.5f)] public float aimLatchSmoothTime = 0.10f;
    [Tooltip("Aim smoothing while handing control back to the cursor after a latch.")]
    [Range(0.01f, 1f)] public float aimBlendSmoothTime = 0.20f;
    [Tooltip("Hard cap on aim speed, m/s.")]
    public float aimMaxSpeed = 4f;
    [Tooltip("Correct for the offset between the point the IK drives (its fingertip cache is frozen at " +
             "the REST jaw pose) and the LIVE jaw midpoint. A few millimetres on this rig, in all " +
             "three axes. Leave on.")]
    public bool compensateTipDrift = true;
    [Range(0f, 0.05f)] public float maxTipDriftCompensation = 0.020f;
    [Range(0.01f, 0.5f)] public float tipDriftSmoothTime = 0.12f;

    // ===================================================================================== timeouts
    [Header("Timeouts (seconds) - every transient state fails FORWARD, so nothing can stick")]
    [Range(0.2f, 10f)] public float graspTimeout = 2.5f;
    [Range(0.2f, 10f)] public float closeTimeout = 1.5f;
    [Range(0.2f, 10f)] public float moveTimeout = 3.0f;
    [Tooltip("Delta time is clamped to this, matching the IK, so a frame hitch cannot teleport the jaw.")]
    public float maxDeltaTime = 0.1f;

    // ================================================================================== lifecycle/dbg
    [Header("Lifecycle and debug")]
    [Tooltip("Put the four finger bones back into their authored rest pose when this is disabled.")]
    public bool restoreRestPoseOnDisable = true;
    [Tooltip("Log every state transition with its reason, and the calibration result. Invaluable the " +
             "first time a grab misbehaves. Off by default: Object.name allocates.")]
    public bool logStateChanges = false;
    [Tooltip("Log the measured jaw table once at Awake even when state logging is off.")]
    public bool logCalibration = true;
    public bool drawGizmos = true;

    // ------------------------------------------------------ externally animated jaw (clip input)
    // One scalar is the whole jaw: the two fingers are always driven from a single close angle. An
    // AnimationClip therefore needs ONE curve here rather than sixteen quaternion component curves
    // bound to four finger bones. animJawOverride is not serialised - a scene must never load with
    // the jaw frozen out of the state machine's hands.
    [Header("Animated jaw (driven by an AnimationClip - see RobotArmCameraDock)")]
    [Tooltip("0 = fully open, 1 = fully closed. Only read while a clip is driving the gripper.")]
    [Range(0f, 1f)] public float animJaw01;
    [System.NonSerialized] public bool animJawOverride;

    /// <summary>
    /// Stands the state machine down without disabling the component. Disabling would release
    /// whatever is held and snap the fingers back to rest, which is the opposite of what a camera
    /// transition wants: the anchor keeps running underneath this so a carried prop still rides the
    /// arm through the whole move.
    /// </summary>
    [System.NonSerialized] public bool suspended;

    /// <summary>
    /// Replaces the camera-through-cursor ray as the source of the aim point. Only the XZ of this
    /// transform is read; the height stays the state machine's business.
    ///
    /// This is what lets the gripper keep working while the camera is docked ON the arm. There the
    /// cursor is locked and the camera rides the hand, so a screen ray would be both frozen and a
    /// feedback loop; RobotArmCameraDock points this at the desk spot the turret is aiming at instead,
    /// and every state below carries on exactly as it does with a mouse.
    /// </summary>
    [System.NonSerialized] public Transform cursorOverride;

    // ============================================================================ measured jaw model
    /// <summary>One driven finger. Everything in here is MEASURED at Awake.</summary>
    class Finger
    {
        public Transform prox, tip;
        public Quaternion proxRest, tipRest;
        public Vector3 proxAxis, tipAxis;
        public float proxSign;      // +1 / -1 = closing direction; 0 = INERT, never written
        public float tipSign;       // 0 = no curl
        public float metrePerDeg;   // |d(opening)/d(degree)| contributed by THIS finger at rest
    }

    readonly Finger[] _fingers = new Finger[2];

    Vector3 _jawAxisInFrame;      // unit, in AnchorFrame's rotation space; lower pad -> upper pad
    float[] _tabOpen;             // swept opening(theta), strictly decreasing
    int _tabCount;
    float _thetaMin, _thetaMax;   // degrees per finger at close01 = 0 and close01 = 1
    float _maxOpening;            // _tabOpen[0], metres

    // ================================================================================ runtime state
    GripState _state = GripState.Hover;
    float _stateTime;

    float _close01, _closeVel;
    float _clearance, _clearanceVel;
    Vector3 _aimPoint, _aimVel;       // y is always ik.WorkPlaneY; only XZ is meaningful
    Vector3 _latchPoint;              // y is always ik.WorkPlaneY
    Vector3 _cursorPoint;             // y is always ik.WorkPlaneY
    bool _hasCursorPoint;

    float _graspClearance, _placeClearance;
    float _approachClose01, _gripClose01, _grabWidth;

    Grabbable _candidate, _highlighted;

    Grabbable _held;
    Transform _heldTransform;
    Transform _heldOriginalParent;
    Rigidbody _heldBody;
    bool _heldWasKinematic, _heldUsedGravity, _heldDetectCollisions, _heldHadParent;
    RigidbodyInterpolation _heldInterpolation;
    Vector3 _heldAnchorLocalPos;
    Quaternion _heldAnchorLocalRot = Quaternion.identity;

    Transform _gripAnchor;            // runtime, scene root, identity scale
    Transform _aimTarget;             // runtime, fed to ik.targetOverride
    Transform _userOverride;          // whatever the operator had in ik.targetOverride before we ran

    Vector3 _prevAnchorPos, _gripVelocity, _gripAngularVelocity;
    Quaternion _prevAnchorRot = Quaternion.identity;
    bool _hasPrevAnchor;

    Vector3 _tipDrift, _tipDriftVel;  // JawMidpointWorld - ik.TipPosition, smoothed and clamped
    Collider[] _overlap;
    Camera _cam;                      // cached; never a per-frame Camera.main while one is resolved

    float _ikTipClearanceAtAwake;
    bool _ikStateCaptured;

    bool _gripHeld;
    bool _grabBlockedUntilRelease;
    bool _ready, _failed;
    bool _warnedNoMouse, _warnedNoCamera, _warnedFollowCursor, _warnedLostParent;

    // ======================================================================================== public
    public GripState State { get { return _state; } }
    /// <summary>Seconds spent in the current state. Every transient state has a timeout on this.</summary>
    public float StateTime { get { return _stateTime; } }
    /// <summary>Width across the jaw of the prop currently being grabbed or held, metres.</summary>
    public float GrabWidth { get { return _grabWidth; } }
    /// <summary>Commanded LIVE jaw-midpoint height above the desk, metres.</summary>
    public float TipClearance { get { return _clearance; } }
    public Grabbable Held { get { return _held; } }
    public Grabbable Candidate { get { return _candidate; } }

    /// <summary>Close angle per finger the animated jaw scalar asks for, degrees.</summary>
    public float AnimatedJawAngle { get { return Mathf.Lerp(_thetaMin, _thetaMax, Mathf.Clamp01(animJaw01)); } }

    /// <summary>
    /// Re-seeds every frozen smoother from the live rig. Call it when 'suspended' is cleared: while
    /// suspended the arm has been moved by something else, and resuming onto stale smoother state
    /// steps the arm and the jaw by however far the world moved underneath them.
    /// </summary>
    public void ResyncToRig()
    {
        if (!_ready || ik == null) return;

        Vector3 mid = JawMidpointWorld;
        _aimPoint = new Vector3(mid.x, ik.WorkPlaneY, mid.z);
        _latchPoint = _aimPoint;
        _cursorPoint = _aimPoint;
        _aimVel = Vector3.zero;

        _clearance = Mathf.Clamp(mid.y - ik.WorkPlaneY, MinTipClearance, maxTipClearance);
        _clearanceVel = 0f;

        if (animJawOverride) { _close01 = Mathf.Clamp01(animJaw01); _closeVel = 0f; }

        // The anchor's velocity estimate is differenced against last frame's pose. Across a suspend
        // that pose is meaningless, and feeding it to a throw would fling the prop across the room.
        _hasPrevAnchor = false;
    }
    public bool IsHolding { get { return _held != null; } }
    /// <summary>True once the jaw has been measured and the machine is running.</summary>
    public bool IsReady { get { return _ready && !_failed; } }

    /// <summary>Normalised jaw close value applied this frame. 0 = widest, 1 = shut.</summary>
    public float JawClose01 { get { return _close01; } }
    /// <summary>Jaw angle per finger, degrees, for the current close value.</summary>
    public float CloseAngleDegrees { get { return Mathf.Lerp(_thetaMin, _thetaMax, Mathf.Clamp01(_close01)); } }
    /// <summary>Swept jaw opening for the current close value, metres.</summary>
    public float JawSeparation { get { return OpeningAtClose(_close01); } }
    /// <summary>Widest opening this jaw can produce, metres. Measured from the rig at Awake.</summary>
    public float MaxJawSeparation { get { return _maxOpening; } }
    /// <summary>Widest prop this gripper will accept, metres (MaxJawSeparation * fitSafety).</summary>
    public float MaxGraspWidth { get { return _maxOpening * fitSafety; } }

    /// <summary>LIVE fingertip midpoint. NOT ik.TipPosition, which is frozen at the rest jaw pose.</summary>
    public Vector3 JawMidpointWorld
    {
        get
        {
            return (lowerTip != null && upperTip != null)
                 ? (lowerTip.position + upperTip.position) * 0.5f
                 : transform.position;
        }
    }

    /// <summary>
    /// Unit world direction the jaw opens along (lower pad -> upper pad), taken from the axis captured
    /// at rest and carried in the wrist frame. Stable under jaw motion, unlike the live pad-to-pad
    /// vector, and it is the axis the opening table and every width test are measured along.
    /// </summary>
    public Vector3 JawAxisWorld
    {
        get
        {
            Transform frame = AnchorFrame;
            if (frame == null || _jawAxisInFrame.sqrMagnitude < 0.5f) return Vector3.right;
            return frame.TransformDirection(_jawAxisInFrame);   // rotation only: stays unit at any scale
        }
    }

    /// <summary>
    /// The grip BUTTON as this component read it this frame - not the state machine, and not whether
    /// anything is actually held. Exposed for interactors that are driven by the claw but are not
    /// props: a cabinet door is opened by closing the jaw on its handle and pulling, and that handle
    /// is deliberately NOT a Grabbable (see PanelHandle), so it cannot learn the intent any other way.
    /// Reading the mouse a second time would desynchronise on the pause and blocked-grab rules that
    /// ReadGrip() applies here.
    /// </summary>
    public bool GripInputHeld { get { return _gripHeld; } }

    /// <summary>The anchor a held prop is parented to. Null before Awake.</summary>
    public Transform GripAnchor { get { return _gripAnchor; } }
    /// <summary>Smoothed gripper linear velocity, m/s - what a released prop is handed.</summary>
    public Vector3 GripperVelocity { get { return _gripVelocity; } }

    /// <summary>Drop whatever is held right now, fully restoring it. Safe to call at any time.</summary>
    public void ForceRelease()
    {
        if (_held != null) Detach();
        else ForgetHeld();
        if (_state != GripState.Hover) SetState(GripState.Retracting, "ForceRelease");
    }

    // ========================================================================================= setup
    void Reset() { AutoResolve(); }

    void OnValidate()
    {
        // No Camera / scene lookups here: OnValidate also runs on PREFAB ASSETS, where a scene
        // reference is silently discarded and the prefab is dirtied on the way.
        AutoResolve();
        ClampInspectorValues();
    }

    void ClampInspectorValues()
    {
        maxTipClearance = Mathf.Clamp(maxTipClearance, 0.02f, 0.2f);
        hoverClearance = Mathf.Clamp(hoverClearance, 0f, maxTipClearance);
        carryClearance = Mathf.Clamp(carryClearance, 0f, maxTipClearance);
        minGraspClearance = Mathf.Clamp(minGraspClearance, 0f, maxTipClearance);
        if (carryClearance < hoverClearance) carryClearance = hoverClearance;

        maxVerticalSpeed = Mathf.Max(0.01f, maxVerticalSpeed);
        jawMaxSpeed = Mathf.Max(0.01f, jawMaxSpeed);
        aimMaxSpeed = Mathf.Max(0.05f, aimMaxSpeed);
        maxThrowSpeed = Mathf.Max(0f, maxThrowSpeed);
        maxThrowSpin = Mathf.Max(0f, maxThrowSpin);
        maxDeltaTime = Mathf.Clamp(maxDeltaTime, 0.005f, 1f);
        maxOverlapResults = Mathf.Clamp(maxOverlapResults, 4, 64);
        calibrationSamples = Mathf.Clamp(calibrationSamples, 8, 128);
        sweepHeadroom = Mathf.Clamp(sweepHeadroom, 1f, 3f);
        inertThreshold = Mathf.Max(0f, inertThreshold);
        if (fallbackJawAxis.sqrMagnitude < 1e-6f) fallbackJawAxis = Vector3.right;
    }

    void AutoResolve()
    {
        if (ik == null) ik = GetComponent<RobotArmCursorIK>();
        if (ik == null) ik = GetComponentInParent<RobotArmCursorIK>();
        if (ik == null) ik = GetComponentInChildren<RobotArmCursorIK>();

        Transform root = (ik != null) ? ik.transform : transform;
        if (wristBone == null) wristBone = FindDeep(root, wristBoneName);
        if (lowerProximal == null) lowerProximal = FindDeep(root, lowerProximalName);
        if (lowerTip == null) lowerTip = FindDeep(root, lowerTipName);
        if (upperProximal == null) upperProximal = FindDeep(root, upperProximalName);
        if (upperTip == null) upperTip = FindDeep(root, upperTipName);
    }

    /// <summary>Allocation-free recursive, case-insensitive name search (GetComponentsInChildren allocates).</summary>
    static Transform FindDeep(Transform root, string boneName)
    {
        if (root == null || string.IsNullOrEmpty(boneName)) return null;
        if (string.Equals(root.name, boneName, System.StringComparison.OrdinalIgnoreCase)) return root;
        int n = root.childCount;
        for (int i = 0; i < n; i++)
        {
            Transform found = FindDeep(root.GetChild(i), boneName);
            if (found != null) return found;
        }
        return null;
    }

    void Awake()
    {
        AutoResolve();
        ClampInspectorValues();

        if (ik == null)
        {
            FailHard("no RobotArmCursorIK found on this object, its parents or its children");
            return;
        }
        if (lowerProximal == null || lowerTip == null || upperProximal == null || upperTip == null)
        {
            FailHard("missing a gripper bone - need '" + lowerProximalName + "', '" + lowerTipName +
                     "', '" + upperProximalName + "' and '" + upperTipName + "'");
            return;
        }

        // The rigid frame the jaw axis and the held prop are expressed in. The proximal finger's own
        // parent IS the wrist by construction, so this is correct even on a renamed rig.
        if (wristBone == null) wristBone = lowerProximal.parent;
        if (wristBone == null) wristBone = ik.foreArmBone;
        if (wristBone == null)
        {
            FailHard("no rigid frame above the fingers - '" + wristBoneName + "' is missing and the " +
                     "proximal finger has no parent");
            return;
        }

        if (!CalibrateJaw()) return;                 // FailHard already called inside, rig restored

        _overlap = new Collider[maxOverlapResults];

        // Runtime helpers. Root level, identity scale, never serialised into the scene.
        _gripAnchor = new GameObject("[RobotArmGripper] GripAnchor").transform;
        _gripAnchor.gameObject.hideFlags = HideFlags.DontSave;
        _aimTarget = new GameObject("[RobotArmGripper] AimTarget").transform;
        _aimTarget.gameObject.hideFlags = HideFlags.DontSave;

        // Remember the IK inputs EXACTLY as we found them, so OnDisable can hand them back. Leaving
        // tipClearance at a carry height would park the arm 140 mm up AND skew the IK's cursor plane.
        _userOverride = ik.targetOverride;
        if (_userOverride == _aimTarget) _userOverride = null;
        _ikTipClearanceAtAwake = ik.tipClearance;
        _ikStateCaptured = true;

        _state = GripState.Hover;
        _stateTime = 0f;
        _close01 = Mathf.Clamp01(idleClose01);
        _clearance = Mathf.Clamp(ik.tipClearance, MinTipClearance, maxTipClearance);
        _graspClearance = minGraspClearance;
        _placeClearance = minGraspClearance;

        Vector3 mid = JawMidpointWorld;
        _aimPoint = new Vector3(mid.x, ik.WorkPlaneY, mid.z);
        _latchPoint = _aimPoint;
        _cursorPoint = _aimPoint;

        _gripAnchor.SetPositionAndRotation(mid, wristBone.rotation);
        _prevAnchorPos = mid;
        _prevAnchorRot = wristBone.rotation;
        _hasPrevAnchor = false;

        _ready = true;
    }

    void OnDisable()
    {
        // Release anything held BEFORE the anchor goes away, so the prop is never left parented to a
        // destroyed transform. Skipped during application quit / scene unload, where reparenting,
        // rescaling and waking a Rigidbody mid-teardown is both pointless and noisy.
        if (_held != null && gameObject.scene.isLoaded) Detach();
        else ForgetHeld();

        SetHighlight(null);

        // Hand the IK back exactly what we borrowed. BOTH fields, not just the override.
        if (ik != null && _ikStateCaptured)
        {
            if (ik.targetOverride == _aimTarget) ik.targetOverride = _userOverride;
            ik.tipClearance = _ikTipClearanceAtAwake;
        }

        if (restoreRestPoseOnDisable && _ready) RestoreFingerRest();
    }

    void OnDestroy()
    {
        DestroyHelper(_gripAnchor);
        DestroyHelper(_aimTarget);
        _gripAnchor = null;
        _aimTarget = null;
    }

    static void DestroyHelper(Transform t)
    {
        if (t == null) return;
        if (Application.isPlaying) Destroy(t.gameObject);
        else DestroyImmediate(t.gameObject);
    }

    // ============================================================================== jaw calibration
    /// <summary>
    /// Measure the live rig. Nothing about the jaw is hardcoded: the hinge axis, the closing sign and
    /// the full opening(theta) curve all come out of probes, so a rescaled, mirrored or re-authored
    /// gripper calibrates itself. The authored rest pose is restored on EVERY exit path.
    /// </summary>
    bool CalibrateJaw()
    {
        _fingers[0] = new Finger { prox = lowerProximal, tip = lowerTip };
        _fingers[1] = new Finger { prox = upperProximal, tip = upperTip };

        for (int i = 0; i < 2; i++)
        {
            Finger f = _fingers[i];
            f.proxRest = f.prox.localRotation;
            f.tipRest = f.tip.localRotation;
            f.proxAxis = fallbackJawAxis.normalized;
            f.tipAxis = fallbackJawAxis.normalized;
            f.proxSign = 0f;
            f.tipSign = 0f;
            f.metrePerDeg = 0f;
        }

        // ---- the jaw axis, captured at rest and stored in the wrist's rotation -----------------------
        Vector3 span = upperTip.position - lowerTip.position;
        float restDist = span.magnitude;
        if (!(restDist > 1e-4f))
        {
            FailHard("the two fingertip pads are at the same position (separation " +
                     restDist.ToString("F5") + " m) - the jaw cannot be measured");
            return false;
        }
        // TransformDirection / InverseTransformDirection are rotation-only, so this survives the 0.18
        // root scale and stays unit length.
        _jawAxisInFrame = wristBone.InverseTransformDirection(span / restDist).normalized;

        float restOpening = MeasureOpening();       // == restDist to floating point precision

        // ---- axis + closing sign per finger, by central difference -----------------------------------
        float probe = Mathf.Clamp(probeDegrees, 1f, 20f);
        CalibrateFinger(_fingers[0], probe);
        CalibrateFinger(_fingers[1], probe);
        RestoreFingerRest();

        float ratePair = _fingers[0].metrePerDeg + _fingers[1].metrePerDeg;
        if (!(ratePair > 1e-7f))
        {
            FailHard("neither '" + lowerProximalName + "' nor '" + upperProximalName + "' changes the " +
                     "jaw opening about ANY of its local axes - these are probably not the jaw joints");
            return false;
        }

        // ---- sweep the opening table ------------------------------------------------------------------
        // The linear rate is only a seed for HOW FAR to sweep; the swept table itself is the model.
        _thetaMin = -Mathf.Max(0f, extraOpenDegrees);
        float linearFullClose = restOpening / ratePair;
        float thetaTop = Mathf.Clamp(linearFullClose * sweepHeadroom, _thetaMin + 1f, maxCloseAngleLimit);

        int n = Mathf.Clamp(calibrationSamples, 8, 128) + 1;
        if (_tabOpen == null || _tabOpen.Length < n) _tabOpen = new float[n];

        // PASS 1 - find where the USABLE travel ends: the first pose whose opening has dropped below
        // minOpening, or that has stopped narrowing (the pads have crossed and the signed projection
        // turns back, which would make the table non-invertible).
        float step = (thetaTop - _thetaMin) / (n - 1);
        float thetaEnd = _thetaMin;
        bool closedOut = false;
        float prev = MeasureOpeningAt(_thetaMin);
        for (int i = 1; i < n; i++)
        {
            float theta = _thetaMin + step * i;
            float open = MeasureOpeningAt(theta);
            if (open < minOpening) { thetaEnd = theta; closedOut = true; break; }
            if (open >= prev - 1e-7f) break;                 // stopped narrowing: keep the last good one
            prev = open;
            thetaEnd = theta;
        }

        // Bisect the final interval so close01 = 1 lands EXACTLY on minOpening rather than wherever the
        // sweep resolution happened to put it. Without this the fully-closed pose is up to one sample
        // step short of shut - 2.5 mm on this rig at 48 samples - and "how closed is closed" would
        // depend on calibrationSamples, which is not something a tuning knob should decide.
        if (closedOut)
        {
            float lo = thetaEnd - step;      // last pose still at or above minOpening
            float hi = thetaEnd;             // first pose below it
            for (int b = 0; b < 24; b++)
            {
                float mid = 0.5f * (lo + hi);
                if (MeasureOpeningAt(mid) >= minOpening) lo = mid; else hi = mid;
            }
            thetaEnd = lo;
        }

        if (thetaEnd <= _thetaMin + 1e-4f)
        {
            RestoreFingerRest();
            FailHard("the jaw sweep produced no usable travel - the opening did not narrow past the " +
                     "first sample");
            return false;
        }

        // PASS 2 - the table proper, uniformly spaced over [thetaMin, thetaEnd], so close01 maps
        // LINEARLY to theta and the table index is exactly close01 * (count - 1).
        float tableStep = (thetaEnd - _thetaMin) / (n - 1);
        _thetaMax = thetaEnd;
        _tabCount = n;
        for (int i = 0; i < n; i++)
            _tabOpen[i] = MeasureOpeningAt(_thetaMin + tableStep * i);

        // Hand the rig back exactly as we found it BEFORE any early-out, then measure the pad curl from
        // the true rest pose.
        RestoreFingerRest();

        // Strict monotonicity is what makes CloseForOpening unambiguous. Pass 1 should guarantee it,
        // but enforce it rather than trust it - a float tie anywhere would break the inverse. Truncating
        // keeps the uniform spacing, so thetaMax just moves back by the same number of steps.
        for (int i = 0; i < _tabCount - 1; i++)
        {
            if (_tabOpen[i + 1] >= _tabOpen[i]) { _tabCount = i + 1; break; }
        }
        if (_tabCount < 2 || _tabOpen[0] - _tabOpen[_tabCount - 1] < 1e-4f)
        {
            FailHard("the jaw sweep produced no usable travel - the opening did not narrow past the " +
                     "first sample");
            return false;
        }
        _thetaMax = _thetaMin + tableStep * (_tabCount - 1);   // uniform spacing survives the truncation
        _maxOpening = _tabOpen[0];

        CalibrateTipCurl(_fingers[0]);
        CalibrateTipCurl(_fingers[1]);
        RestoreFingerRest();

        if (logCalibration || logStateChanges)
        {
            Debug.Log("[RobotArmGripper] Jaw calibrated on '" + name + "': " +
                      (_maxOpening * 1000f).ToString("F1") + " mm at " + _thetaMin.ToString("F1") +
                      " deg -> " + (_tabOpen[_tabCount - 1] * 1000f).ToString("F1") + " mm at " +
                      _thetaMax.ToString("F1") + " deg/finger over " + _tabCount + " samples; mean " +
                      ((_maxOpening - _tabOpen[_tabCount - 1]) /
                       Mathf.Max(1e-4f, _thetaMax - _thetaMin) * 1000f).ToString("F2") +
                      " mm/deg for the pair; close signs " + _fingers[0].proxSign.ToString("F0") + "/" +
                      _fingers[1].proxSign.ToString("F0") + "; max grasp width " +
                      (MaxGraspWidth * 1000f).ToString("F1") + " mm.", this);
        }
        return true;
    }

    /// <summary>
    /// Probe all three LOCAL axes of one proximal bone and keep the most effective. The closing sign is
    /// minus the sign of the winning derivative, so +theta always narrows the jaw. A finger with no
    /// measurable effect is marked INERT and is then never written by ApplyJawRaw - rotating it about a
    /// fallback axis every frame would deform the mesh for no benefit.
    /// </summary>
    void CalibrateFinger(Finger f, float probe)
    {
        Vector3 bestAxis = fallbackJawAxis.normalized;
        float bestDeriv = 0f;

        int axisCount = autoDetectJawAxis ? 3 : 1;
        for (int a = 0; a < axisCount; a++)
        {
            Vector3 axis = autoDetectJawAxis ? AxisFromIndex(a) : bestAxis;

            // Setting localRotation updates the children's world transforms immediately, so reading
            // .position straight afterwards is exact - no Physics.SyncTransforms needed.
            f.prox.localRotation = f.proxRest * Quaternion.AngleAxis(probe, axis);
            float sPlus = MeasureOpening();

            f.prox.localRotation = f.proxRest * Quaternion.AngleAxis(-probe, axis);
            float sMinus = MeasureOpening();

            float deriv = (sPlus - sMinus) / (2f * probe);       // metres of opening per degree
            if (Mathf.Abs(deriv) > Mathf.Abs(bestDeriv)) { bestDeriv = deriv; bestAxis = axis; }
        }

        f.prox.localRotation = f.proxRest;
        f.proxAxis = bestAxis;

        if (Mathf.Abs(bestDeriv) <= inertThreshold)
        {
            f.proxSign = 0f;        // INERT: skipped in ApplyJawRaw, contributes nothing to the rate
            f.tipSign = 0f;
            f.metrePerDeg = 0f;
            return;
        }

        f.proxSign = (bestDeriv > 0f) ? -1f : 1f;   // THE SIGN IS DERIVED, never assumed
        f.metrePerDeg = Mathf.Abs(bestDeriv);
    }

    /// <summary>
    /// The pads have no children, so no probe can measure them against the jaw opening. Their curl axis
    /// is instead the local axis most parallel, IN WORLD SPACE, to the proximal joint's closing axis -
    /// which is pose-invariant, because the pad is a child of that joint.
    /// </summary>
    void CalibrateTipCurl(Finger f)
    {
        if (f == null || f.tip == null || f.prox == null || f.proxSign == 0f) return;

        Vector3 closeAxisWorld = f.prox.rotation * (f.proxAxis * f.proxSign);
        if (closeAxisWorld.sqrMagnitude < 1e-8f) return;
        closeAxisWorld.Normalize();

        Vector3 bestAxis = f.proxAxis;
        float bestDot = 0f;
        for (int a = 0; a < 3; a++)
        {
            Vector3 axis = AxisFromIndex(a);
            float d = Vector3.Dot((f.tip.rotation * axis).normalized, closeAxisWorld);
            if (Mathf.Abs(d) > Mathf.Abs(bestDot)) { bestDot = d; bestAxis = axis; }
        }
        f.tipAxis = bestAxis;
        f.tipSign = (bestDot >= 0f) ? 1f : -1f;
    }

    static Vector3 AxisFromIndex(int i)
    {
        return (i == 0) ? Vector3.right : (i == 1) ? Vector3.up : Vector3.forward;
    }

    /// <summary>
    /// SIGNED jaw opening in metres, projected on the rest jaw axis carried by the wrist. Signed rather
    /// than a distance so the sweep can detect the pads crossing instead of seeing the separation turn
    /// back upwards; projected on a fixed axis so it means the same thing at every jaw angle.
    /// </summary>
    float MeasureOpening()
    {
        Vector3 axis = wristBone.TransformDirection(_jawAxisInFrame);
        return Vector3.Dot(upperTip.position - lowerTip.position, axis);
    }

    /// <summary>
    /// Pose the jaw at theta and read the opening back. Calibration only. Writing localRotation flushes
    /// the children's world transforms immediately, so the read straight afterwards is exact.
    /// During calibration every tipSign is still 0, so the pads themselves stay in their authored pose
    /// - and their ORIGINS, which is what MeasureOpening reads, do not depend on their own rotation
    /// either way.
    /// </summary>
    float MeasureOpeningAt(float thetaDeg)
    {
        ApplyJawRaw(thetaDeg);
        return MeasureOpening();
    }

    void RestoreFingerRest()
    {
        for (int i = 0; i < 2; i++)
        {
            Finger f = _fingers[i];
            if (f == null) continue;
            if (f.prox != null) f.prox.localRotation = f.proxRest;
            if (f.tip != null) f.tip.localRotation = f.tipRest;
        }
    }

    // ==================================================================================== jaw model
    /// <summary>Jaw opening in metres at a normalised close value. Piecewise linear on the swept table.</summary>
    public float OpeningAtClose(float close01)
    {
        if (_tabCount < 2) return _maxOpening;
        float f = Mathf.Clamp01(close01) * (_tabCount - 1);
        int i = (int)f;
        if (i >= _tabCount - 1) return _tabOpen[_tabCount - 1];
        return Mathf.Lerp(_tabOpen[i], _tabOpen[i + 1], f - i);
    }

    /// <summary>
    /// Exact inverse of the table: the normalised close that produces this opening. The table is
    /// strictly decreasing by construction, so a forward scan is unambiguous.
    /// </summary>
    public float CloseForOpening(float opening)
    {
        if (_tabCount < 2) return 0f;
        if (opening >= _tabOpen[0]) return 0f;
        if (opening <= _tabOpen[_tabCount - 1]) return 1f;

        for (int i = 0; i < _tabCount - 1; i++)
        {
            float a = _tabOpen[i], b = _tabOpen[i + 1];
            if (opening <= a && opening > b)
            {
                float denom = a - b;
                float t = (denom > 1e-9f) ? (a - opening) / denom : 0f;
                return (i + t) / (_tabCount - 1);
            }
        }
        return 1f;
    }

    float MinTipClearance
    {
        // The IK's transient floor guard uses deskHeight + deskClearance. Commanding an aim height at
        // or below that floor makes the guard fight the servo, so it is a hard lower bound here.
        get { return Mathf.Max(0.001f, (ik != null ? ik.deskClearance : 0f) + 0.001f); }
    }

    /// <summary>Rigid frame above the fingers: the wrist. Resolved in Awake, never null once ready.</summary>
    Transform AnchorFrame { get { return (wristBone != null) ? wristBone : transform; } }

    // ============================================================ main loop: INPUTS to the IK (Update)
    // All Updates run before all LateUpdates, so everything DriveIK() writes here is consumed by
    // RobotArmCursorIK.LateUpdate IN THIS SAME FRAME.
    void Update()
    {
        if (!ValidateForFrame() || suspended) return;

        float dt = Time.deltaTime;
        if (dt > maxDeltaTime) dt = maxDeltaTime;

        // ---- 1. sense. The jaw was posed and the anchor placed at the end of LAST frame's LateUpdate,
        //         after the IK had posed the arm, so these are a coherent snapshot.
        Vector3 tipMid = JawMidpointWorld;
        Vector3 jawAxis = JawAxisWorld;
        _hasCursorPoint = TryGetCursorPoint(out _cursorPoint);

        // ---- 2. input
        bool grip = ReadGripButton();

        // ---- 3. candidate tracking (frozen once a target has been committed to)
        UpdateCandidate(jawAxis);

        // ---- 4. the place height is a LIVE measurement: the welded prop tilts as the shoulder and the
        //         elbow pitch through the descent, so freezing it on state entry mis-places the prop.
        //         ONLY while Lowering - by Opening the prop is already detached, and recomputing there
        //         would fall through to the graspClearance fallback and step the arm mid-place.
        if (_state == GripState.Lowering) _placeClearance = ComputePlaceClearance();

        // ---- 5. transitions, tested against the CURRENT state's targets
        float targetClearance, targetClose01, aimSmooth;
        Vector3 aimGoal;
        ResolveTargets(out targetClearance, out targetClose01, out aimGoal, out aimSmooth);

        _stateTime += dt;
        Step(grip, tipMid, targetClearance, targetClose01, jawAxis);

        // ---- 6. integrate towards the (possibly new) state's targets
        ResolveTargets(out targetClearance, out targetClose01, out aimGoal, out aimSmooth);
        if (dt > 0f)
        {
            _clearance = Mathf.SmoothDamp(_clearance, targetClearance, ref _clearanceVel,
                                          heightSmoothTime, maxVerticalSpeed, dt);
            _close01 = Mathf.SmoothDamp(_close01, targetClose01, ref _closeVel,
                                        jawSmoothTime, jawMaxSpeed, dt);
            _aimPoint = Vector3.SmoothDamp(_aimPoint, aimGoal, ref _aimVel, aimSmooth, aimMaxSpeed, dt);
        }
        _clearance = Mathf.Clamp(_clearance, MinTipClearance, maxTipClearance);
        _close01 = Mathf.Clamp01(_close01);
        _aimPoint.y = ik.WorkPlaneY;

        // ---- 7. hand the IK its two inputs, in time for its own LateUpdate this frame
        DriveIK();
    }

    // ======================================= main loop: OUTPUTS that need the posed arm (LateUpdate)
    // Order 100 > the IK's 0, so the arm has already been posed for THIS frame. Requirement 6.
    void LateUpdate()
    {
        if (!ValidateForFrame()) return;

        float dt = Time.deltaTime;
        if (dt > maxDeltaTime) dt = maxDeltaTime;

        // The jaw comes from the clip while one owns it, and from the state machine otherwise.
        ApplyJawRaw(animJawOverride ? AnimatedJawAngle : CloseAngleDegrees);

        // The anchor runs even while suspended: a prop picked up before the camera transition began
        // has to keep riding the arm through it, or it is left hanging in mid-air.
        UpdateAnchor(dt);

        // The drift compensator writes ik.tipClearance, which is the state machine's business. With
        // the state machine stood down there is nothing for it to correct, and it would only leave a
        // modified tipClearance behind for whatever resumes next.
        if (!suspended) UpdateTipDrift(dt);
    }

    bool ValidateForFrame()
    {
        if (_failed || !_ready) return false;
        if (ik == null) { FailHard("the RobotArmCursorIK was destroyed at runtime"); return false; }
        if (lowerProximal == null || lowerTip == null || upperProximal == null || upperTip == null ||
            wristBone == null)
        {
            FailHard("a gripper bone was destroyed at runtime");
            return false;
        }
        return true;
    }

    // ======================================================================================== input
    bool ReadGripButton()
    {
        // Same contract as an unplugged mouse: hold, do not release. Pausing must not drop a prop.
        if (GamePause.IsPaused) return _gripHeld;

        Mouse mouse = Mouse.current;
        if (mouse == null)
        {
            if (!_warnedNoMouse)
            {
                _warnedNoMouse = true;
                Debug.LogWarning("[RobotArmGripper] No mouse device present; the grip button is held at " +
                                 "its last known state so an unplugged mouse cannot drop a carried prop.",
                                 this);
            }
            return _gripHeld;   // hold, do not release
        }
        _warnedNoMouse = false;
        _gripHeld = mouse.leftButton.isPressed;
        return _gripHeld;
    }

    /// <summary>
    /// Cursor -> a point on a FIXED horizontal plane, returned with y == deskHeight (only XZ is used).
    /// Deliberately NOT ik.CursorTarget: that is intersected at the IK's LIVE aim height, so it slides
    /// sideways by 0.279 * dh every time the jaw changes height on this 74.4 deg camera. Read-only with
    /// respect to the IK, and the camera is cached rather than re-resolved every frame.
    /// </summary>
    bool TryGetCursorPoint(out Vector3 point)
    {
        point = _aimPoint;

        // A driver-supplied cursor wins: while the camera is docked the turret aims the arm and there
        // is no screen cursor to read. Then an operator-supplied override, exactly as on the bare IK.
        Transform src = (cursorOverride != null) ? cursorOverride : _userOverride;
        if (src != null)
        {
            Vector3 o = src.position;
            if (!IsFinite(o)) return false;
            point = new Vector3(o.x, ik.WorkPlaneY, o.z);
            return true;
        }

        // Track the IK's camera field if it has one; otherwise resolve once and keep it. Camera.main is
        // a scene search, so it must not run every frame while a camera is already known.
        if (ik.targetCamera != null) _cam = ik.targetCamera;
        else if (_cam == null || !_cam.isActiveAndEnabled) _cam = Camera.main;

        if (_cam == null)
        {
            if (!_warnedNoCamera)
            {
                _warnedNoCamera = true;
                Debug.LogWarning("[RobotArmGripper] No camera assigned on the IK and no Camera.main " +
                                 "found; the aim point holds its last value and keeps retrying.", this);
            }
            return false;
        }
        _warnedNoCamera = false;

        Mouse mouse = GamePause.IsPaused ? null : Mouse.current;
        if (mouse == null) return false;

        Vector2 screen = mouse.position.ReadValue();
        // Non-finite screen coordinates survive every geometric test below and end up inside
        // Quaternion.AngleAxis, which then logs "input Quaternion is invalid" every frame.
        if (!IsFinite(screen.x) || !IsFinite(screen.y)) return false;

        Ray ray = _cam.ScreenPointToRay(new Vector3(screen.x, screen.y, 0f));
        float planeY = ik.WorkPlaneY + cursorPlaneClearance;
        float denom = ray.direction.y;
        if (denom > -1e-5f && denom < 1e-5f) return false;                  // parallel to the desk
        float t = (planeY - ray.origin.y) / denom;
        // Share the IK's own ray budget so the two can never diverge.
        if (!IsFinite(t) || t <= 0f || t > ik.maxRayDistance) return false; // behind the camera / absurd
        Vector3 hit = ray.origin + ray.direction * t;
        if (!IsFinite(hit)) return false;

        point = new Vector3(hit.x, ik.WorkPlaneY, hit.z);
        return true;
    }

    // ==================================================================================== candidates
    void UpdateCandidate(Vector3 jawAxis)
    {
        switch (_state)
        {
            case GripState.Hover:
            case GripState.Retracting:
            case GripState.Opening:
                _candidate = FindCandidate(jawAxis);
                break;

            case GripState.Descending:
            case GripState.Closing:
                // Frozen: this IS the grab target. Only its validity is re-checked, in Step().
                break;

            default:
                _candidate = null;   // Lifting / Carrying / Lowering: hands are full
                break;
        }
        SetHighlight(_candidate);
    }

    /// <summary>
    /// How far off the cursor a prop may be and still be selectable. Bounded by what the descent latch
    /// can actually close, so a highlighted prop is ALWAYS one the gripper can reach - "highlight it,
    /// then time out on it" is not a reachable failure mode.
    /// </summary>
    float SelectableRadius
    {
        get { return Mathf.Min(searchRadius, maxLatchOffset + attachRadius * 0.9f); }
    }

    /// <summary>
    /// Nearest grabbable to the AIM POINT that fits inside the jaw. One non-allocating overlap query
    /// into a preallocated buffer; the Grabbable filter is what excludes Workbench/Table/Top and the
    /// four legs regardless of the layer mask.
    /// </summary>
    Grabbable FindCandidate(Vector3 jawAxis)
    {
        if (_overlap == null) return null;

        // Centred on the point the arm is being driven to, at working height - not at the fingertips,
        // which may be 100 mm up. This is also exactly the point the operator is pointing at, so what
        // highlights is what is under the cursor.
        Vector3 centre = new Vector3(_aimPoint.x, ik.WorkPlaneY + searchHeightAboveDesk, _aimPoint.z);

        int n = Physics.OverlapSphereNonAlloc(centre, searchRadius, _overlap,
                                              grabbableMask.value, QueryTriggerInteraction.Collide);
        if (n > _overlap.Length) n = _overlap.Length;

        float maxOpening = MaxGraspWidth;
        float rr = SelectableRadius;
        float rr2 = rr * rr;

        Grabbable best = null;
        float bestD2 = float.MaxValue;

        for (int i = 0; i < n; i++)
        {
            Grabbable g = Grabbable.FromCollider(_overlap[i]);
            if (g == null || !g.CanBeGrabbed) continue;
            if (g == _held) continue;

            float w = g.WidthAlong(jawAxis);
            if (w <= 0f || w > maxOpening) continue;

            Vector3 p = g.GripPointWorld;
            float dx = p.x - centre.x, dz = p.z - centre.z;
            float d2 = dx * dx + dz * dz;               // ranked in plan view: this is a desk task
            if (d2 > rr2) continue;                     // the overlap sphere is 3D; this test is not
            if (d2 < bestD2) { bestD2 = d2; best = g; }
        }
        return best;
    }

    void SetHighlight(Grabbable g)
    {
        if (_highlighted == g) return;
        if (_highlighted != null) _highlighted.SetHighlighted(false);
        _highlighted = g;
        if (_highlighted != null) _highlighted.SetHighlighted(true);
    }

    // ================================================================================ state machine
    /// <summary>
    /// The single transition table. Nothing else in this file changes _state.
    /// Every branch is either a guard (something went wrong -> fail forward) or an arrival test.
    /// </summary>
    void Step(bool grip, Vector3 tipMid, float targetClearance, float targetClose01, Vector3 jawAxis)
    {
        bool heightReached = Mathf.Abs(_clearance - targetClearance) <= heightTolerance;
        bool jawReached = Mathf.Abs(_close01 - targetClose01) <= jawTolerance;

        if (!grip) _grabBlockedUntilRelease = false;
        bool canStartGrab = grip && !_grabBlockedUntilRelease && _candidate != null && _candidate.CanBeGrabbed;

        switch (_state)
        {
            // ---------------------------------------------------------------------------- Hover
            case GripState.Hover:
                if (canStartGrab) BeginGrab(jawAxis);
                break;

            // ----------------------------------------------------------------------- Descending
            case GripState.Descending:
                if (!grip) { AbortToRetract("LMB released during the descent", false); break; }
                if (_candidate == null || !_candidate.CanBeGrabbed)
                {
                    // Destroyed / disabled / taken by someone else. NOT the operator's fault, so the
                    // button is not locked out - another prop may be grabbed immediately.
                    AbortToRetract("the candidate stopped being grabbable", false);
                    break;
                }

                RefreshGraspPlan(jawAxis);              // the prop may have been nudged; track it
                if (_stateTime > graspTimeout)
                {
                    // The usual cause is a prop outside the arm's 0.717 m reach: the height converges
                    // but the fingertips never actually arrive over it. Timeouts DO lock the button
                    // out, or an unreachable prop under a held button oscillates forever.
                    AbortToRetract("timed out getting the fingertips over the prop", true);
                    break;
                }
                if (heightReached && jawReached &&
                    HorizontalDistance(tipMid, _candidate.GripPointWorld) <= attachRadius)
                    SetState(GripState.Closing, "over the prop at grasp height");
                break;

            // -------------------------------------------------------------------------- Closing
            case GripState.Closing:
                if (!grip) { AbortToRetract("LMB released while closing", false); break; }
                if (_candidate == null || !_candidate.CanBeGrabbed)
                {
                    AbortToRetract("the candidate stopped being grabbable", false);
                    break;
                }

                if (jawReached || _stateTime > closeTimeout)
                {
                    // Re-check the geometry: the prop could have been shoved in the last few frames.
                    if (HorizontalDistance(tipMid, _candidate.GripPointWorld) <= attachRadius * 1.5f &&
                        Attach(_candidate))
                        SetState(GripState.Lifting, "attached");
                    else
                        AbortToRetract("the prop left the jaw before the attach", _stateTime > closeTimeout);
                }
                break;

            // -------------------------------------------------------------------------- Lifting
            case GripState.Lifting:
                if (!VerifyHeld()) break;
                if (!grip) { SetState(GripState.Lowering, "LMB released during the lift"); break; }
                // AimSettled as well as the height: Carrying hands XZ straight back to the cursor, and
                // entering it before the blend has caught up would step the IK goal.
                if ((heightReached && AimSettled) || _stateTime > moveTimeout)
                    SetState(GripState.Carrying, "at carry height");
                break;

            // ------------------------------------------------------------------------- Carrying
            case GripState.Carrying:
                if (!VerifyHeld()) break;
                if (!grip) SetState(GripState.Lowering, "LMB released");
                break;

            // ------------------------------------------------------------------------- Lowering
            case GripState.Lowering:
                if (!VerifyHeld()) break;
                if (grip) { SetState(GripState.Lifting, "LMB pressed again - picking it back up"); break; }
                if (heightReached || _stateTime > moveTimeout)
                {
                    Detach();
                    SetState(GripState.Opening, "prop set down");
                }
                break;

            // -------------------------------------------------------------------------- Opening
            case GripState.Opening:
                // The prop is already detached and restored, so nothing here can strand it. Accepting a
                // press as soon as the jaw is open (like Retracting) is what stops a press landing in
                // this ~0.2 s window from being silently dropped during rapid place-then-repick.
                if (canStartGrab && jawReached) { BeginGrab(jawAxis); break; }
                if (jawReached || _stateTime > moveTimeout) SetState(GripState.Retracting, "jaw clear");
                break;

            // ----------------------------------------------------------------------- Retracting
            case GripState.Retracting:
                if (canStartGrab && jawReached) { BeginGrab(jawAxis); break; }
                if ((heightReached && AimSettled) || _stateTime > moveTimeout)
                    SetState(GripState.Hover, "back at hover height");
                break;
        }
    }

    bool AimSettled
    {
        get
        {
            if (!_hasCursorPoint) return true;
            float dx = _aimPoint.x - _cursorPoint.x, dz = _aimPoint.z - _cursorPoint.z;
            return dx * dx + dz * dz < 1e-4f;   // within 10 mm
        }
    }

    /// <summary>
    /// Returns false (and falls to Retracting) if the held prop has vanished under us. A prop that has
    /// been SetActive(false) counts as lost too: without that test the machine mimes a carry and a
    /// place with an invisible object and then leaves it parented to the anchor.
    /// </summary>
    bool VerifyHeld()
    {
        if (_held != null && _heldTransform != null && _heldTransform.gameObject.activeInHierarchy)
            return true;

        if (_heldTransform != null) Detach();   // the prop still exists: restore it fully
        else ForgetHeld();                      // the prop itself is gone: drop the bookkeeping only

        AbortToRetract("the held prop was destroyed or deactivated", false);
        return false;
    }

    void BeginGrab(Vector3 jawAxis)
    {
        RefreshGraspPlan(jawAxis);
        // Object.name allocates a managed string on every read, so it stays behind the log flag.
        if (logStateChanges && _candidate != null)
            Debug.Log("[RobotArmGripper] LMB down on '" + _candidate.name + "', width " +
                      (_grabWidth * 1000f).ToString("F1") + " mm.", this);
        SetState(GripState.Descending, "LMB down on a candidate");
    }

    /// <summary>
    /// Fail forward to Retracting. blockUntilRelease is TRUE only for timeouts: those are the aborts
    /// that would otherwise oscillate Descending -> timeout -> Descending under a held button. An abort
    /// because the prop was destroyed or disabled is not the operator's fault and must not lock every
    /// other prop out until the button is released.
    /// </summary>
    void AbortToRetract(string reason, bool blockUntilRelease)
    {
        if (_held != null) Detach();     // never leave a prop parented to the anchor on an abort
        if (blockUntilRelease && _gripHeld) _grabBlockedUntilRelease = true;
        SetState(GripState.Retracting, reason);
    }

    /// <summary>Every call site passes a string LITERAL, so nothing is built unless logging is on.</summary>
    void SetState(GripState next, string reason)
    {
        if (next == _state) return;
        GripState from = _state;
        _state = next;
        _stateTime = 0f;
        _aimVel = Vector3.zero;          // a stale snap-mode velocity would overshoot a smoothed state

        switch (next)
        {
            case GripState.Lowering:
                // Put it down exactly where the operator let go, and stop the cursor dragging it.
                _latchPoint = _aimPoint;
                _placeClearance = ComputePlaceClearance();
                break;

            case GripState.Opening:
                _latchPoint = _aimPoint;
                break;
        }

        if (logStateChanges)
            Debug.Log("[RobotArmGripper] " + from + " -> " + next + "  (" + reason + ")", this);
    }

    /// <summary>Latch point, grasp height and the two jaw targets for the current candidate.</summary>
    void RefreshGraspPlan(Vector3 jawAxis)
    {
        Grabbable g = _candidate;
        if (g == null) return;

        Vector3 grip = g.GripPointWorld;
        _latchPoint = new Vector3(grip.x, ik.WorkPlaneY, grip.z);
        _graspClearance = Mathf.Clamp(grip.y - ik.WorkPlaneY, minGraspClearance, maxTipClearance);

        _grabWidth = g.WidthAlong(jawAxis);
        _approachClose01 = CloseForOpening(_grabWidth + approachMargin);
        _gripClose01 = CloseForOpening(Mathf.Max(minOpening, _grabWidth - squeeze));
        if (_gripClose01 < _approachClose01) _gripClose01 = _approachClose01;
    }

    /// <summary>
    /// Height that puts the held prop's lowest point placeGap above the desk. Derived from the LIVE jaw
    /// midpoint, because the commanded value IS a jaw-midpoint clearance - the grip anchor is welded to
    /// a wrist-local pose captured at attach and is not the same point. Recomputed every frame during
    /// Lowering: the welded prop tilts as the shoulder and elbow pitch through the descent.
    /// </summary>
    float ComputePlaceClearance()
    {
        if (_held == null || _heldTransform == null) return _graspClearance;
        float minY, maxY;
        _held.GetWorldHeightSpan(out minY, out maxY);
        float jawAboveBottom = JawMidpointWorld.y - minY;   // rigid while held, so this is not a loop
        if (!IsFinite(jawAboveBottom)) return _graspClearance;
        return Mathf.Clamp(placeGap + jawAboveBottom, minGraspClearance, maxTipClearance);
    }

    /// <summary>
    /// The descent assist, BOUNDED. Pulling the aim all the way onto the prop reads as magnetic and
    /// lets the arm walk searchRadius away from the pointer; using the raw cursor makes the pads track
    /// every tremor through the descend-and-close and can miss the attach test entirely. So the latch
    /// is clamped to maxLatchOffset from the live cursor point - and the candidate filter never offers
    /// anything the clamp cannot close.
    /// </summary>
    Vector3 BoundedLatchGoal()
    {
        Vector3 cursor = _hasCursorPoint ? _cursorPoint : _aimPoint;
        Vector3 d = _latchPoint - cursor;
        d.y = 0f;
        float m = d.magnitude;
        if (m > maxLatchOffset && m > 1e-6f) return cursor + d * (maxLatchOffset / m);
        return _latchPoint;
    }

    void ResolveTargets(out float clearance, out float close01, out Vector3 aimGoal, out float aimSmooth)
    {
        Vector3 cursor = _hasCursorPoint ? _cursorPoint : _aimPoint;
        float idle = Mathf.Clamp01(idleClose01);

        switch (_state)
        {
            case GripState.Descending:
                clearance = _graspClearance; close01 = _approachClose01;
                aimGoal = BoundedLatchGoal(); aimSmooth = aimLatchSmoothTime; break;

            case GripState.Closing:
                clearance = _graspClearance; close01 = _gripClose01;
                aimGoal = BoundedLatchGoal(); aimSmooth = aimLatchSmoothTime; break;

            case GripState.Lifting:
                clearance = carryClearance; close01 = _gripClose01;
                aimGoal = cursor; aimSmooth = aimBlendSmoothTime; break;

            case GripState.Carrying:
                clearance = carryClearance; close01 = _gripClose01;
                aimGoal = cursor; aimSmooth = aimSnapSmoothTime; break;

            // Lowering / Opening latch to where the button was RELEASED - unbounded on purpose, so the
            // prop is set down where the operator let go instead of being dragged by later mouse
            // movement. The offset starts at zero, so it is never a surprise.
            case GripState.Lowering:
                clearance = _placeClearance; close01 = _gripClose01;
                aimGoal = _latchPoint; aimSmooth = aimLatchSmoothTime; break;

            case GripState.Opening:
                clearance = _placeClearance; close01 = idle;
                aimGoal = _latchPoint; aimSmooth = aimLatchSmoothTime; break;

            case GripState.Retracting:
                clearance = hoverClearance; close01 = idle;
                aimGoal = cursor; aimSmooth = aimBlendSmoothTime; break;

            default:   // Hover
                clearance = hoverClearance; close01 = idle;
                aimGoal = cursor; aimSmooth = aimSnapSmoothTime; break;
        }

        clearance = Mathf.Clamp(clearance, MinTipClearance, maxTipClearance);
        close01 = Mathf.Clamp01(close01);
        aimGoal.y = ik.WorkPlaneY;
    }

    // ==================================================================================== jaw output
    /// <summary>
    /// The ONLY writes to the gripper bones. rest * AngleAxis(delta, LOCAL axis) - post-multiplied, so
    /// the delta acts about the bone's own axis exactly like Transform.Rotate(..., Space.Self). Never
    /// an absolute Euler: all four of these bones carry non-identity authored rest rotations, and
    /// assigning absolutes has already sheared this rig once.
    /// An INERT finger (proxSign == 0) is skipped entirely and left in its authored pose.
    /// </summary>
    void ApplyJawRaw(float thetaDeg)
    {
        if (!IsFinite(thetaDeg)) return;

        for (int i = 0; i < 2; i++)
        {
            Finger f = _fingers[i];
            if (f == null || f.proxSign == 0f) continue;

            if (f.prox != null)
                f.prox.localRotation = f.proxRest * Quaternion.AngleAxis(thetaDeg * f.proxSign, f.proxAxis);

            if (f.tip != null)
            {
                // The pads have no children, so this cannot change the opening - it only bends the
                // skinned mesh into a fingertip curl.
                bool curl = tipCurlRatio != 0f && f.tipSign != 0f;
                f.tip.localRotation = curl
                    ? f.tipRest * Quaternion.AngleAxis(thetaDeg * tipCurlRatio * f.tipSign, f.tipAxis)
                    : f.tipRest;
            }
        }
    }

    // ======================================================================= anchor / held transform
    void UpdateAnchor(float dt)
    {
        if (_gripAnchor == null) return;

        Transform frame = AnchorFrame;
        Vector3 pos;
        Quaternion rot;

        if (_held != null && _heldTransform != null && frame != null)
        {
            // Welded to the wrist at the pose captured on attach, so residual jaw motion cannot
            // translate the prop or leak into the release velocity.
            pos = frame.TransformPoint(_heldAnchorLocalPos);
            rot = frame.rotation * _heldAnchorLocalRot;
        }
        else
        {
            pos = JawMidpointWorld;
            rot = (frame != null) ? frame.rotation : transform.rotation;
        }

        if (!IsFinite(pos)) return;
        _gripAnchor.SetPositionAndRotation(pos, rot);

        if (dt > 1e-5f && _hasPrevAnchor)
        {
            float k = 1f - Mathf.Exp(-dt / Mathf.Max(1e-4f, velocitySmoothTime));   // frame-rate independent

            Vector3 rawV = (pos - _prevAnchorPos) / dt;
            if (IsFinite(rawV)) _gripVelocity = Vector3.Lerp(_gripVelocity, rawV, k);

            Quaternion dq = rot * Quaternion.Inverse(_prevAnchorRot);
            float ang; Vector3 axis;
            dq.ToAngleAxis(out ang, out axis);
            if (ang > 180f) ang -= 360f;
            Vector3 rawW = Vector3.zero;
            if (IsFinite(axis) && axis.sqrMagnitude > 1e-8f && IsFinite(ang))
                rawW = axis.normalized * (ang * Mathf.Deg2Rad / dt);
            if (IsFinite(rawW)) _gripAngularVelocity = Vector3.Lerp(_gripAngularVelocity, rawW, k);
        }

        _prevAnchorPos = pos;
        _prevAnchorRot = rot;
        _hasPrevAnchor = true;
    }

    /// <summary>
    /// The offset between the point RobotArmCursorIK actually drives and the LIVE jaw midpoint.
    /// The IK caches its fingertip offset once, in Awake, at the REST jaw pose and carries it rigidly
    /// on the forearm; the moment the jaw moves the two separate (about 2.1 mm at full close on the
    /// shipped rig, mostly along the fingers). This is a pure function of the jaw angle and the arm's
    /// orientation - NOT of the commanded point - so measuring it and subtracting it in DriveIK is
    /// stable rather than a feedback loop. Clamped and smoothed regardless.
    /// </summary>
    void UpdateTipDrift(float dt)
    {
        if (!compensateTipDrift || ik == null || !ik.IsReady)
        {
            _tipDrift = Vector3.zero;
            _tipDriftVel = Vector3.zero;
            return;
        }

        Vector3 raw = JawMidpointWorld - ik.TipPosition;
        if (!IsFinite(raw)) return;
        float m = raw.magnitude;
        if (m > maxTipDriftCompensation && m > 1e-9f) raw *= maxTipDriftCompensation / m;

        _tipDrift = (dt > 0f)
            ? Vector3.SmoothDamp(_tipDrift, raw, ref _tipDriftVel, tipDriftSmoothTime, 0.5f, dt)
            : raw;
    }

    // ===================================================================================== IK inputs
    void DriveIK()
    {
        if (!driveArm || ik == null || !ik.IsReady || !ik.enabled || _aimTarget == null) return;

        // targetOverride is only honoured inside the IK's followCursor branch. Note we NEVER call
        // ik.SetTarget(), which would switch followCursor off permanently.
        if (!ik.followCursor)
        {
            if (!_warnedFollowCursor)
            {
                _warnedFollowCursor = true;
                Debug.LogWarning("[RobotArmGripper] RobotArmCursorIK.followCursor was off (SetTarget() " +
                                 "turns it off). Re-enabling it: this gripper steers the arm through " +
                                 "targetOverride, which is only read while followCursor is on.", this);
            }
            ik.followCursor = true;
        }

        if (ik.targetOverride != _aimTarget) ik.targetOverride = _aimTarget;

        // Where the LIVE jaw midpoint should end up...
        float wanted = Mathf.Clamp(_clearance, MinTipClearance, maxTipClearance);
        Vector3 desired = new Vector3(_aimPoint.x, ik.WorkPlaneY + wanted, _aimPoint.z);

        // ...minus the offset between it and the point the IK actually drives. All three axes, which is
        // only possible because this design owns XZ through targetOverride as well as the height.
        Vector3 goal = desired - _tipDrift;

        // The IK's ClampToDesk() floors the override at deskHeight + tipClearance, so the two writes
        // MUST agree or that floor silently eats the compensation.
        float commanded = Mathf.Clamp(goal.y - ik.WorkPlaneY, MinTipClearance, maxTipClearance);
        ik.tipClearance = commanded;
        _aimTarget.position = new Vector3(goal.x, ik.WorkPlaneY + commanded, goal.z);
    }

    // ====================================================================== attach / detach / restore
    bool Attach(Grabbable g)
    {
        if (g == null || _gripAnchor == null) return false;

        // Move the RIGIDBODY's transform, not necessarily the marker's: on a prop whose Grabbable sits
        // on a child, reparenting the child alone tears the mesh off its own body while this component
        // freezes and later restores that body.
        Transform t = g.BodyTransform;
        if (t == null) return false;

        _heldBody = g.Body;
        _heldOriginalParent = t.parent;
        _heldHadParent = _heldOriginalParent != null;

        if (_heldBody != null)
        {
            // Remember EVERYTHING - a prop is allowed to have started kinematic, or without gravity.
            _heldWasKinematic = _heldBody.isKinematic;
            _heldUsedGravity = _heldBody.useGravity;
            _heldInterpolation = _heldBody.interpolation;
            _heldDetectCollisions = _heldBody.detectCollisions;

            if (!_heldBody.isKinematic)
            {
                _heldBody.linearVelocity = Vector3.zero;     // Unity 6: .velocity is obsolete
                _heldBody.angularVelocity = Vector3.zero;
            }
            _heldBody.isKinematic = true;
            _heldBody.interpolation = RigidbodyInterpolation.None;   // it is transform-driven now
            if (disableCollisionsWhileHeld) _heldBody.detectCollisions = false;
        }

        // Place the anchor on the live jaw midpoint FIRST, so the weld pose captured below is taken at
        // the instant of the grab rather than from wherever the anchor happened to be.
        Transform frame = AnchorFrame;
        _gripAnchor.SetPositionAndRotation(JawMidpointWorld, frame.rotation);

        // The anchor is at the scene root with identity scale, so this cannot rescale the prop the way
        // parenting under the 0.18-scaled arm would.
        t.SetParent(_gripAnchor, true);   // worldPositionStays: the world pose is preserved exactly

        _held = g;
        _heldTransform = t;
        g.Holder = this;
        g.SetHighlighted(false);
        if (_highlighted == g) _highlighted = null;
        _candidate = null;

        _heldAnchorLocalPos = frame.InverseTransformPoint(_gripAnchor.position);
        _heldAnchorLocalRot = Quaternion.Inverse(frame.rotation) * _gripAnchor.rotation;

        g.OnGrabbed(this);
        return true;
    }

    void Detach()
    {
        Grabbable g = _held;
        Transform t = _heldTransform;
        Rigidbody rb = _heldBody;
        Transform originalParent = _heldOriginalParent;
        bool hadParent = _heldHadParent;

        _held = null;
        _heldTransform = null;
        _heldBody = null;
        _heldOriginalParent = null;
        _heldHadParent = false;

        if (t != null)
        {
            // originalParent == null while the prop DID have one means that parent was destroyed while
            // the prop was held. Putting it at the scene root is the only sane restore.
            if (hadParent && originalParent == null && !_warnedLostParent)
            {
                _warnedLostParent = true;
                Debug.LogWarning("[RobotArmGripper] The original parent of a held prop was destroyed " +
                                 "while it was held; releasing it to the scene root instead.", this);
            }
            t.SetParent(originalParent, true);   // worldPositionStays: the world pose is preserved
        }

        if (rb != null)
        {
            rb.detectCollisions = _heldDetectCollisions;
            rb.interpolation = _heldInterpolation;
            rb.isKinematic = _heldWasKinematic;
            rb.useGravity = _heldUsedGravity;

            // Only a dynamic body can be handed a velocity; writing one to a kinematic body is a no-op
            // at best and an error at worst.
            if (!_heldWasKinematic)
            {
                Vector3 v = _gripVelocity * throwVelocityScale;
                if (v.magnitude > maxThrowSpeed) v = v.normalized * maxThrowSpeed;
                Vector3 w = _gripAngularVelocity * throwSpinScale;
                if (w.magnitude > maxThrowSpin) w = w.normalized * maxThrowSpin;
                if (IsFinite(v)) rb.linearVelocity = v;
                if (IsFinite(w)) rb.angularVelocity = w;
                rb.WakeUp();
            }
        }

        if (g != null)
        {
            g.Holder = null;
            g.OnReleased(this);
        }
    }

    /// <summary>The held prop was destroyed: drop the bookkeeping without touching the dead object.</summary>
    void ForgetHeld()
    {
        if (_held != null) _held.Holder = null;
        _held = null;
        _heldTransform = null;
        _heldBody = null;
        _heldOriginalParent = null;
        _heldHadParent = false;
    }

    // ======================================================================================== helpers
    static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    static bool IsFinite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }
    static bool IsFinite(Vector3 v) { return IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z); }

    void FailHard(string reason)
    {
        if (_failed) return;
        _failed = true;
        _ready = false;
        Debug.LogError("[RobotArmGripper] " + reason + ". Component disabled on '" + name + "'.", this);
        enabled = false;
    }

    // ========================================================================================= gizmos
    void OnDrawGizmos()
    {
        if (!drawGizmos) return;

        if (lowerTip != null && upperTip != null)
        {
            Vector3 a = lowerTip.position, b = upperTip.position;
            Vector3 mid = (a + b) * 0.5f;

            // The jaw itself: green when open, red as it closes.
            float t = Application.isPlaying ? _close01 : 0f;
            Gizmos.color = Color.Lerp(new Color(0.3f, 1f, 0.4f, 1f), new Color(1f, 0.3f, 0.25f, 1f), t);
            Gizmos.DrawLine(a, b);
            Gizmos.DrawWireSphere(a, 0.006f);
            Gizmos.DrawWireSphere(b, 0.006f);
            Gizmos.DrawWireSphere(mid, 0.004f);

            if (Application.isPlaying && ik != null && _ready)
            {
                // Search volume and the (smaller) selectable radius, flattened to the working height.
                Vector3 centre = new Vector3(_aimPoint.x, ik.WorkPlaneY + searchHeightAboveDesk, _aimPoint.z);
                Gizmos.color = new Color(0.4f, 0.7f, 1f, 0.35f);
                Gizmos.DrawWireSphere(centre, searchRadius);
                Gizmos.color = new Color(0.4f, 0.7f, 1f, 0.7f);
                DrawFlatCircle(centre, SelectableRadius, 36);

                // Commanded aim point and the height band it is being driven through.
                Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.9f);
                Vector3 aim = new Vector3(_aimPoint.x, ik.WorkPlaneY, _aimPoint.z);
                Gizmos.DrawLine(aim, aim + Vector3.up * _clearance);
                Gizmos.DrawWireCube(aim, new Vector3(0.02f, 0.0005f, 0.02f));

                // The residual between what the IK drives and where the jaw really is.
                Gizmos.color = new Color(0.9f, 0.3f, 1f, 0.8f);
                Gizmos.DrawLine(ik.TipPosition, mid);
            }
        }

        if (!Application.isPlaying) return;

        if (_candidate != null)
        {
            Gizmos.color = new Color(1f, 0.55f, 0.1f, 1f);
            Vector3 p = _candidate.GripPointWorld;
            Gizmos.DrawWireSphere(p, 0.010f);
            if (lowerTip != null && upperTip != null) Gizmos.DrawLine(JawMidpointWorld, p);
        }

        if (_held != null && _gripAnchor != null)
        {
            Gizmos.color = new Color(1f, 0.25f, 0.8f, 1f);
            Gizmos.DrawWireCube(_gripAnchor.position, Vector3.one * 0.012f);
            Gizmos.DrawRay(_gripAnchor.position, _gripVelocity * 0.1f);
        }
    }

    static void DrawFlatCircle(Vector3 centre, float radius, int segments)
    {
        if (radius <= 1e-4f || segments < 3) return;
        float step = Mathf.PI * 2f / segments;
        Vector3 prev = centre + new Vector3(radius, 0f, 0f);
        for (int i = 1; i <= segments; i++)
        {
            float a = i * step;
            Vector3 p = centre + new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius);
            Gizmos.DrawLine(prev, p);
            prev = p;
        }
    }
}
