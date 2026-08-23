// =====================================================================================================
//  RobotArmCursorIK.cs
//  Procedural "robot arm follows the mouse cursor" driver for the 3-DOF RobotArm rig.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY. No Animation Rigging, no other packages.
//
//  Attach to the "RobotArm" GameObject (the prefab instance root). The three driven bones are
//  auto-resolved by name; nothing else in the scene has to be set up.
//
// -----------------------------------------------------------------------------------------------------
//  1. WHAT THE RIG ACTUALLY IS
// -----------------------------------------------------------------------------------------------------
//  Measured live on this rig (root yawed 90.5 deg, uniform scale 0.176):
//
//      yaw       local +Y  ->  world (0, 1, 0)          swivel about world up
//      upperarm  local +X  ->  world (-1, 0, 0.008)     shoulder pitch, +angle raises the tip
//      forearm   local +X  ->  world (-1, 0, 0.008)     elbow pitch,    +angle raises the tip
//
//  Both pitch axes are the SAME horizontal world axis, and the shoulder pivot sits exactly ON the
//  swivel axis. That makes the arm a textbook decoupled 3-DOF chain: the swivel picks a vertical
//  plane, and inside that plane the shoulder and elbow form a planar 2-link problem. No iteration is
//  needed and none is used - the solve is closed form (one atan2 plus two acos) and exact.
//
//  The wrist and the four finger bones are NEVER written by this component, so the whole gripper is a
//  RIGID body welded to the forearm. Link 2 of the two-link solve is therefore elbow -> FINGERTIP
//  (measured 0.40898 m), NOT elbow -> wrist (0.2795 m). Solving to the wrist and "adding the overhang
//  afterwards" is the single most common way to get this rig wrong: it undershoots every target by
//  ~13 cm. Rotating the forearm carries the entire rigid offset vector, so using its full length is
//  exact, not an approximation.
//
//  Everything below is re-measured from the live rig in Awake. Nothing is hardcoded. The numbers this
//  reproduces on the shipped rig, for cross-checking in the console/inspector:
//
//      L1 (shoulder -> elbow, in-plane)    0.29316 m
//      L2 (elbow -> fingertip, in-plane)   0.40898 m
//      rest shoulder plane angle  phi1     58.033 deg
//      rest forearm  plane angle  phi2    -36.281 deg
//      rest elbow bend (phi1 - phi2)       94.314 deg
//      fingertip lateral offset            0.00413 m   (see section 3)
//      max fingertip reach from shoulder   0.70213 m   (0.69862 after reachSafety)
//
//  Feeding the REST FINGERTIP back in as the target reproduces those rest angles to 3 decimals, i.e.
//  the solver leaves the authored pose untouched, which is the cheapest possible sanity check.
//
// -----------------------------------------------------------------------------------------------------
//  2. HOW ROTATIONS ARE APPLIED  (the bug that has already bitten this project once)
// -----------------------------------------------------------------------------------------------------
//  Every bone here carries a non-identity authored rest rotation (upperarm 328/180/0,
//  forearm 274.3/180/180, ...). Assigning absolute Euler angles - or writing Transform.rotation -
//  destroys the rig. The ONLY writes this component performs are:
//
//      bone.localRotation = restLocalRotation * Quaternion.AngleAxis(delta, boneLocalAxis);
//
//  restLocalRotation is captured once in Awake. POST-multiplying makes the delta act about the bone's
//  OWN local axis - it is identical to Transform.Rotate(..., Space.Self) - so the world axis the bone
//  actually turns about is exactly (restWorldRotation * localAxis), which is what the measured DOF
//  table above lists. Only .localRotation, .rotation and .position are ever read; no matrices, no
//  TransformVector, no TransformPoint on the solve path. The 90.5 deg root yaw and the 0.176 uniform
//  scale therefore need no special handling at all - they are carried inside the rest rotations and
//  inside the world positions we measure, with zero assumptions about either.
//
//  The elbow's local delta is the part people get wrong. The forearm is a CHILD of the upper arm and
//  the two share a world hinge axis, so the forearm's world plane angle is
//      phi2 = restPhi2 + dShoulder + dElbowLocal.
//  Substituting phi2 = phi1 - bend and dShoulder = phi1 - restPhi1 gives
//      dElbowLocal = restBend - bend          (NOT phi2 - restPhi2, which double-counts the shoulder).
//
// -----------------------------------------------------------------------------------------------------
//  3. THE FINGERTIP IS NOT IN THE ARM PLANE  (4.13 mm, and it is cancelled exactly)
// -----------------------------------------------------------------------------------------------------
//  The gripper is mounted off-axis: the fingertip midpoint sits 4.13 mm to the SIDE of the
//  shoulder/elbow plane (the elbow itself is in-plane to under 0.01 mm). Both pitch rotations happen
//  about axes parallel to n, and a rotation preserves the component along its own axis, while the
//  swivel carries n around with the plane. So for EVERY pose the solver can produce, the fingertip is
//
//      shoulder + r * f + h * up + lateral * n            (lateral is a rig constant)
//
//  With n sitting exactly 90 deg clockwise of f in azimuth, the fingertip's bearing TRAILS the arm
//  plane's bearing by atan2(lateral, r). The fix is one term: aim the PLANE at
//
//      planeAzimuth = targetAzimuth + atan2(lateral, sqrt(rho^2 - lateral^2))
//
//  and the constant 4 mm miss becomes 0.000 mm. (Verified: at the rest fingertip this lead evaluates
//  to 0.4880 deg and the rest plane azimuth is 0.4585 deg off the target bearing - they cancel to a
//  yaw of exactly 0, i.e. the untouched rest pose.) An iterative solver CANNOT absorb this if its yaw
//  is set absolutely from a bearing, because the required lead varies with the tip's in-plane radius
//  (2.365 deg at r = 0.10, 0.343 deg at r = 0.69); that is a permanent few-mm lateral miss.
//
// -----------------------------------------------------------------------------------------------------
//  4. YAW CONTINUITY  (the number one motion defect on an arm like this)
// -----------------------------------------------------------------------------------------------------
//  This camera looks down at 74.4 deg and its lower frustum edge lands at z = -0.667, BEHIND the arm
//  pivot at z = -0.555. So a plain horizontal mouse sweep along the bottom of the screen crosses
//  directly behind the base every single time. Three things are wrong there and all three are avoided:
//
//    * A bare Vector3.SignedAngle + Mathf.Clamp flips the goal from +100 to -100 as the cursor crosses
//      the antipode: a 200 deg command discontinuity, which even a slew limiter can only turn into a
//      one-second sweep of the whole workspace through the pedestal sector.
//    * Unwrapping the goal against the SMOOTHED yaw (yawGoal = yawCur + DeltaAngle(yawCur, raw))
//      creates a huge dead sector: parked at -100, a cursor at bearing +95 resolves to -265, clamps
//      back to -100, and the arm sits pinned at its limit ignoring a perfectly reachable target.
//    * Parking at "whichever limit is nearest" without a tie-break sends a cold-started arm 210 deg
//      the wrong way, because |0 - 105| == |0 - (-105)| and a strict '<' silently picks the min.
//
//  What this component does instead: the bearing is computed ABSOLUTELY (a pure function of the
//  target). Inside the sector it is used unchanged. Outside the sector the goal parks at whichever
//  limit the PREVIOUS GOAL is already nearest - and when that is a tie, the side the bearing itself is
//  actually on wins. The result is continuous at the sector edges, holds one side across the whole
//  rear blind strip, and cold-starts on the correct side. Measured on the strip behind the base
//  (z = -0.66, x swept from -0.40 to +0.40, which is the case that breaks a plain clamp): the goal
//  holds -100.000 across every sample, step size 0.000 deg.
//
//  ONE large traversal remains, and it is correct rather than a defect. If the cursor travels all the
//  way around the blind strip and RE-ENTERS the sector on the far side, the goal moves from one limit
//  to the other in a single step (measured 199.998 deg, at x = 0.686 on the front edge). The arm has
//  to go there - the cursor is now at a genuinely reachable point 200 deg away - and the slew limiter
//  turns it into a ~1.1 s sweep THROUGH THE FRONT (yaw 0), not through the pedestal, precisely because
//  the servo interpolates the scalar rather than the angle. It also cannot chatter: once released, the
//  previous goal sits at that limit, so stepping back out parks on the same side again.
//
//  Note the servo uses Mathf.SmoothDamp and NOT Mathf.SmoothDampAngle: these are bounded plane angles,
//  never wrapped values. SmoothDampAngle would take the short ANGULAR route from +100 to -100, i.e.
//  straight through 180 and the pedestal. Plain SmoothDamp correctly goes through 0.
//
// -----------------------------------------------------------------------------------------------------
//  5. SOLVER / SERVO SEPARATION
// -----------------------------------------------------------------------------------------------------
//  Solve() is a pure function of (conditioned target, previous GOAL angles). It never reads the
//  smoothed angles, so the same cursor position always produces the same pose regardless of where the
//  cursor has been. The servo state (_cur*, _vel*) is kept in separate fields and only ever chases the
//  goal. That separation is what stops a solver and a smoother buzzing against each other.
//
// -----------------------------------------------------------------------------------------------------
//  6. WORKSPACE CONDITIONING  (why the tip always lands exactly on the goal)
// -----------------------------------------------------------------------------------------------------
//  Before solving, the cursor point is pulled into the workspace the arm can genuinely serve:
//    - clamped to the desk rectangle,
//    - floored at the aim height (deskHeight + tipClearance) - the SAME height the cursor ray is
//      intersected at, so the point under the cursor and the point the tip reaches are one point and
//      there is no parallax between them,
//    - pushed OUT of the inner dead zone, whose radius is derived LIVE from elbowMaxBend rather than
//      being a magic number: with the bend capped at B the fingertip can never get closer to the
//      shoulder than sqrt(L1^2 + L2^2 - 2*L1*L2*cos(180-B)). At the default B = 145 deg that is
//      0.2383 m from the shoulder, i.e. a 0.229 m horizontal dead zone at desk height. That hole is
//      real physics, not a solver artefact: inside it the arm holds the closest pose it can and keeps
//      tracking the cursor's BEARING. Raising elbowMaxBend shrinks the hole (160 deg -> 0.153 m) at
//      the cost of folding the forearm back towards the upper arm; the value is live-tunable and the
//      dead zone follows it immediately.
//    - trimmed to the outer reach limit.
//  The conditioned goal is then exactly reachable, so the fingertip lands on it to floating-point
//  precision on every in-sector target and the residual gizmo line has zero length.
//
// -----------------------------------------------------------------------------------------------------
//  7. OUT OF REACH
// -----------------------------------------------------------------------------------------------------
//  Most of this desk is outside the ~0.70 m reach, so this is the common case, not a corner case.
//  Only the DISTANCE is ever clamped; the direction always comes from the true target, so the arm
//  simply straightens and keeps pointing. Two styles are offered because they trade differently:
//    PointAtTarget (default) - scale the offset radially. Pointing error 0 deg; at the far desk
//        corners the fully extended fingertip ends up ~37 mm above the tabletop, because a straight
//        arm of fixed length physically cannot be both at maximum radius and at desk height.
//    LayFlatOnDesk           - keep the target's HEIGHT and trim only its horizontal distance. The
//        fingertip skims the tabletop and the plan-view bearing is still exact, at the cost of ~3 deg
//        of elevation error against the line of sight from the shoulder.
//  Both are continuous in the target, so the goal never jumps at the reach boundary.
//
// -----------------------------------------------------------------------------------------------------
//  8. DESK FLOOR GUARD
// -----------------------------------------------------------------------------------------------------
//  Aiming above the tabletop is not enough on its own: the moment a joint limit or the yaw clamp
//  bites, the pose stops landing on the goal and the fingertip can end up under the desk. The guard is
//  closed form - the whole arm is swung about the shoulder (which does not change the elbow bend, so
//  nothing pops) by exactly the shortfall:
//      gamma    = atan2(tipH, tipR)              current plane angle of shoulder -> fingertip
//      gammaMin = asin(floorHeight / |tip|)      smallest legal one
//      lift     = the minimal signed rotation that puts gamma inside [gammaMin, 180 - gammaMin]
//  It runs TWICE, on two different floors:
//    * on the GOAL, at the aim height, so the servo's target is always legal;
//    * on the SMOOTHED pose about to be written, at deskHeight + deskClearance (strictly BELOW the aim
//      height), so it catches transients where the three joints de-synchronise under their different
//      rate caps - and, because its floor is lower than the goal's, it is completely inert in steady
//      state and can never fight the servo. That is what a stepped "nudge it up 2 degrees and kill the
//      velocity" loop gets wrong: with an illegal goal it limit-cycles at 2 deg with the cursor
//      standing still.
//
// -----------------------------------------------------------------------------------------------------
//  9. ROBUSTNESS
// -----------------------------------------------------------------------------------------------------
//    * Missing Camera.main or Mouse.current: warn ONCE, hold the last target, retry every frame. These
//      are recoverable (camera spawned later, additive load, mouse unplugged) and must never disable
//      the component permanently.
//    * Missing bone or degenerate link length: log ONCE in Awake and set enabled = false. No
//      NullReferenceException spam.
//    * Non-finite screen coordinates and non-finite intersections are rejected. NaN survives both the
//      "ray parallel to the plane" and "t <= 0" tests and would end up inside Quaternion.AngleAxis,
//      which then spams "input Quaternion is invalid" every frame and hides the whole rig.
//    * Camera.main is resolved in Reset() and in Awake() and lazily per frame - but never in
//      OnValidate(), which also runs on PREFAB ASSETS where a scene reference is silently discarded.
//    * Zero per-frame allocation: structs only, no LINQ, no arrays, no string building, and a single
//      non-allocating Physics.Raycast in collider mode (RaycastAll would allocate AND would let the
//      SphereCollider on Workbench/Mouse/Body hijack the target).
// -----------------------------------------------------------------------------------------------------
//  10. VERIFICATION  (offline simulation of this exact algorithm against the measured rig numbers)
// -----------------------------------------------------------------------------------------------------
//    rest fingertip fed back in as the target   -> yaw 0.000000, phi1 58.0331, bend 94.3137, i.e. the
//                                                  authored pose is reproduced bit for bit
//    11733 targets that are in-reach, in-sector -> |fingertip - cursor point| max 1.1e-15 m,
//                                                  lateral/bearing error max 5.7e-14 deg
//    whole desk, 129 x 129 cold-started solves  -> fingertip NEVER below the tabletop; the minimum
//                                                  height over the entire desk is exactly the aim
//                                                  height, 0.76200
//    rear blind strip, z = -0.66, x -0.40..0.40 -> goal holds -100.000 deg, step 0.000 deg (this is
//                                                  the sweep that flips a plain SignedAngle + Clamp
//                                                  by 200 deg)
//    cold start, cursor 5.4 deg past the +limit -> parks at +100, i.e. the correct side (the naive
//                                                  nearest-limit tie-break parks at -100 and sends the
//                                                  arm 200 deg the wrong way)
//    three far desk corners, out of reach       -> pointing error 0.000 deg, arm fully extended at
//                                                  0.6986 m (LayFlatOnDesk mode: 2.4-3.1 deg, but the
//                                                  fingertip skims the desk at 0.76200)
//    yaw-saturated cursor behind the base       -> fingertip at 0.76200, not 0.605 (this is the case
//                                                  that buries the gripper 0.145 m in the tabletop if
//                                                  the in-plane target is chord-clamped instead of
//                                                  pushed out horizontally)
//    near-base dead zone, cursor radius         -> radius saturates at 0.2286 m as designed, but the
//      0.02 / 0.06 / 0.10 / 0.15 / 0.20            BEARING keeps tracking exactly, and the fingertip
//                                                  stays on the desk at 0.76200
//    1 s shoulder move at 30/60/144/240 fps     -> 5.0000 deg at every frame rate
// =====================================================================================================

using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[AddComponentMenu("Robot Arm/Robot Arm Cursor IK")]
public class RobotArmCursorIK : MonoBehaviour
{
    // -------------------------------------------------------------------------------------- enums
    public enum TargetMode
    {
        /// <summary>Analytic ray/plane intersection at the aim height. Never misses, ignores colliders.</summary>
        AnalyticDeskPlane = 0,
        /// <summary>One non-allocating Physics.Raycast against colliderMask, with the plane as fallback.</summary>
        Collider = 1,
        /// <summary>
        /// No work plane at all: the surface under the cursor IS the work height, resolved every frame
        /// by a raycast, and the whole rig - aim height, target floor, solver guard, gripper - follows
        /// it. Aim at the desk and the datum is the desk; aim at the floor and it is the floor.
        /// Falls back to the analytic plane only when the ray hits nothing at all.
        /// </summary>
        SurfaceUnderCursor = 2,
    }

    public enum OutOfReachMode
    {
        /// <summary>Scale the offset radially: pointing error 0, fingertip ends up above the desk.</summary>
        PointAtTarget = 0,
        /// <summary>Keep the target height, trim the horizontal distance: fingertip skims the desk.</summary>
        LayFlatOnDesk = 1,
    }

    // --------------------------------------------------------------------------------------- bones
    [Header("Bones (auto-resolved by name in Reset / OnValidate)")]
    [Tooltip("Swivel bone. Rotates about its own local +Y, which is world up on this rig.")]
    public Transform yawBone;
    [Tooltip("Shoulder bone. Pitches about its own local +X. This bone's axis DEFINES the arm plane.")]
    public Transform upperArmBone;
    [Tooltip("Elbow bone. Pitches about its own local +X.")]
    public Transform foreArmBone;

    [Header("Gripper tip (rigid - never rotated by this component)")]
    [Tooltip("Optional explicit tip transform. When set it overrides the two fingertip bones below.")]
    public Transform tipOverride;
    [Tooltip("Fingertip bone A (flo_2). The effective tip is the midpoint of A and B.")]
    public Transform fingerTipA;
    [Tooltip("Fingertip bone B (fup_2).")]
    public Transform fingerTipB;

    [Header("Names used by the auto-resolver")]
    public string yawBoneName = "yaw";
    public string upperArmBoneName = "upperarm";
    public string foreArmBoneName = "forearm";
    public string fingerTipAName = "flo_2";
    public string fingerTipBName = "fup_2";

    // ------------------------------------------------------------------------------------ targeting
    [Header("Targeting")]
    [Tooltip("Leave empty to use Camera.main. Re-acquired every frame while it is missing.")]
    public Camera targetCamera;
    public TargetMode targetMode = TargetMode.AnalyticDeskPlane;
    [Tooltip("Optional transform that replaces the cursor as the target. Handy for testing.")]
    public Transform targetOverride;
    [Tooltip("Uncheck to freeze the arm on its last target.")]
    public bool followCursor = true;

    // ----------------------------------------------------------------- mobile base (added, opt-in)
    // The three desk numbers below describe the WORK VOLUME, and they were written as absolute world
    // coordinates because the arm was bolted to a table. Once the arm rides a tracked chassis that is
    // no longer true: the volume has to travel with the machine.
    //
    // baseSpace is the whole of that change. Leave it NULL and every expression below is arithmetically
    // identical to what it was - the tuned desk setup and the baked dock clips are untouched, bit for
    // bit. Set it and deskHeight becomes a height ABOVE that transform and deskMinXZ/deskMaxXZ become a
    // rectangle in ITS frame, so the volume yaws and travels with the hull.
    //
    // SCALE IS IGNORED ON PURPOSE. Only baseSpace's POSITION and ROTATION are read - see BaseToLocal /
    // BaseToWorld. The desk numbers are authored in metres and stay metres however the base is scaled,
    // so anchoring to a chassis someone dropped into the scene at 0.373 changes where the work volume
    // is, never how big it is.
    [Tooltip("Optional. NULL = the desk numbers below are absolute world coordinates, exactly as before. " +
             "Set it to the chassis arm mount and they become relative to it, so the work volume travels " +
             "and yaws with a moving base. The base's scale is ignored - the numbers stay metres.")]
    public Transform baseSpace;

    [Tooltip("Desk surface height. World Y while baseSpace is empty; height above baseSpace when it is " +
             "set. Measured on this scene: 0.750.")]
    public float deskHeight = 0.750f;
    [Tooltip("How far above the desk the fingertip aims. The cursor ray is intersected at exactly this " +
             "same height, so there is no parallax between the point under the cursor and the point " +
             "the fingertip reaches.")]
    [Range(0f, 0.2f)] public float tipClearance = 0.012f;
    [Tooltip("Clamp the cursor target to the desk footprint so it cannot run off to infinity.")]
    public bool clampToDeskBounds = true;
    [Tooltip("Desk min corner (x, z). Measured: (-0.95, -0.675).")]
    public Vector2 deskMinXZ = new Vector2(-0.95f, -0.675f);
    [Tooltip("Desk max corner (x, z). Measured: (0.95, 0.675).")]
    public Vector2 deskMaxXZ = new Vector2(0.95f, 0.675f);
    [Tooltip("Collider mode only. Keep the stray props (Workbench/Mouse/Body has a SphereCollider) out " +
             "of this mask or the target will jump.")]
    public LayerMask colliderMask = ~0;

    [Tooltip("SurfaceUnderCursor only. Metres per second the work height eases onto a new surface. " +
             "Crossing the edge of the desk is a step of the whole desk height, and taken instantly it " +
             "snaps the arm; this is what turns that step into a slide. 0 disables the easing.")]
    public float surfaceFollowSpeed = 2.5f;
    [Tooltip("SurfaceUnderCursor only. Skip the robot's own colliders, so the arm cannot take its own " +
             "chassis as the surface it is working over.")]
    public bool ignoreOwnHierarchy = true;
    [Tooltip("SurfaceUnderCursor only. Skip anything carrying a Grabbable. Those are objects to pick up, " +
             "not floor to work on - see the comment in ResolveSurfaceHeight for why this matters.")]
    public bool ignoreGrabbablesAsSurface = true;
    [Tooltip("SurfaceUnderCursor only. Refuse a surface the shoulder cannot see in a straight line. " +
             "This is what stops the arm reaching THROUGH a tabletop it is standing beside - the rig " +
             "has no colliders of its own, so nothing else would.")]
    public bool requireLineOfSight = true;
    [Tooltip("Stop the line-of-sight probe this far short of the target, so the surface the target sits " +
             "ON is not counted as the thing blocking it.")]
    public float lineOfSightSkin = 0.03f;
    public float maxRayDistance = 50f;
    [Tooltip("How an unreachable cursor is handled. Only the DISTANCE is clamped either way; the " +
             "direction always comes from the true target, so the arm straightens and keeps pointing.")]
    public OutOfReachMode outOfReach = OutOfReachMode.PointAtTarget;

    // -------------------------------------------------------------------------------- joint limits
    [Header("Joint limits (degrees)")]
    [Tooltip("Most negative swivel, measured from the rest arm plane.")]
    [Range(-179f, 0f)] public float yawMinAngle = -100f;
    [Tooltip("Most positive swivel, measured from the rest arm plane.")]
    [Range(0f, 179f)] public float yawMaxAngle = 100f;
    [Tooltip("Lowest shoulder angle IN THE ARM PLANE: 0 = upper arm horizontal, 90 = straight up. Rest " +
             "is about 58. Far desk targets need roughly -2, so do not raise this above about -5 or " +
             "the arm will hover above the tabletop at full extension.")]
    [Range(-60f, 45f)] public float shoulderMinAngle = -10f;
    [Tooltip("Highest shoulder angle in the arm plane. Stops the arm folding back over the pedestal.")]
    [Range(45f, 179f)] public float shoulderMaxAngle = 150f;
    [Tooltip("Smallest elbow BEND. Keep it above 0 so the elbow never snaps through the straight-arm " +
             "singularity. (At maximum reach the geometry already asks for about 11.6 deg, so this " +
             "normally never binds.)")]
    [Range(0.5f, 60f)] public float elbowMinBend = 3f;
    [Tooltip("Largest elbow BEND, i.e. how tightly the arm may fold on itself. This value also sets the " +
             "inner dead zone: at 145 the fingertip cannot get closer than 0.238 m to the shoulder " +
             "(0.229 m horizontally at desk height). Raising it to 160 shrinks the hole to 0.153 m but " +
             "swings the forearm and the gripper overhang back through the shoulder.")]
    [Range(60f, 179f)] public float elbowMaxBend = 145f;
    [Tooltip("Fraction of full extension treated as reachable. Below 1 keeps the goal just inside the " +
             "straight-arm singularity instead of exactly on it.")]
    [Range(0.8f, 1f)] public float reachSafety = 0.995f;

    // ------------------------------------------------------------------------------------ safety
    [Header("Desk floor guard")]
    [Tooltip("Correct the SMOOTHED pose too, not just the solved goal, so a de-synchronised transient " +
             "cannot dip the gripper through the tabletop.")]
    public bool guardSmoothedPose = true;
    [Tooltip("Floor used by the transient guard, above deskHeight. Kept BELOW tipClearance on purpose: " +
             "that way the guard is inert in steady state and can never fight the servo.")]
    [Range(0f, 0.1f)] public float deskClearance = 0.004f;

    // ------------------------------------------------------------------------------------- motion
    [Header("Servo motion")]
    [Tooltip("Critically damped approach time, seconds. Eases in AND out, and cannot overshoot into a " +
             "joint limit the way a bare exponential can.")]
    [Range(0.01f, 1f)] public float smoothTime = 0.09f;
    [Tooltip("Hard angular speed cap for the swivel, deg/s.")]
    public float yawMaxSpeed = 200f;
    [Tooltip("Hard angular speed cap for the shoulder, deg/s.")]
    public float shoulderMaxSpeed = 160f;
    [Tooltip("Hard angular speed cap for the elbow, deg/s.")]
    public float elbowMaxSpeed = 220f;
    [Tooltip("Delta time is clamped to this, so a frame hitch or a paused editor cannot teleport a " +
             "joint through 90 degrees in a single step.")]
    public float maxDeltaTime = 0.1f;

    [Header("Lifecycle")]
    [Tooltip("Put the bones back into their authored rest pose when this component is disabled.")]
    public bool restoreRestPoseOnDisable = false;

    // ------------------------------------------------------------------------------------- gizmos
    [Header("Gizmos")]
    public bool drawGizmos = true;
    [Tooltip("Raw cursor point on the desk, before any workspace conditioning.")]
    public Color gizmoCursorColor = new Color(1f, 0.85f, 0.2f, 1f);
    [Tooltip("The conditioned point the solver actually chased.")]
    public Color gizmoGoalColor = new Color(1f, 0.45f, 0.1f, 1f);
    [Tooltip("Reach envelope, dead zone and desk footprint.")]
    public Color gizmoReachColor = new Color(0.25f, 0.8f, 1f, 0.5f);

    // ========================================================== externally animated pose (clip input)
    // These three floats are the ENTIRE arm pose in the solver's own parameter space, in degrees. They
    // exist so an AnimationClip can drive the arm through the same three numbers the solver uses,
    // instead of through twelve quaternion component curves bound to three separate bone paths. While
    // animOverride is set they are written straight to the rig and the solver stands down; see
    // LateUpdate. animOverride is NOT serialised - a scene must never load with the arm frozen.
    [Header("Animated pose (driven by an AnimationClip - see RobotArmCameraDock)")]
    [Tooltip("Swivel in degrees, measured off the rest bearing. Only read while a clip is driving.")]
    public float animYawDeg;
    [Tooltip("Shoulder plane angle in degrees. The rest value is captured at Awake (this rig: ~58.03).")]
    public float animShoulderDeg = 58.031f;
    [Tooltip("Elbow bend in degrees. The rest value is captured at Awake (this rig: ~94.32).")]
    public float animBendDeg = 94.321f;
    [System.NonSerialized] public bool animOverride;

    // ================================================================================ captured rest
    // Authored rest LOCAL rotations. Every runtime pose is rest * AngleAxis(delta) - never an absolute.
    Quaternion _yawRest, _upperRest, _foreRest;

    // The shoulder's world pitch axis, stored in the yaw bone's PARENT space so the whole robot can be
    // moved, re-yawed or re-scaled at runtime and the solve follows it. Rotation only, no matrices.
    Transform _yawParent;
    Vector3 _pitchAxisInYawParent;

    float _yawSign = 1f;    // +1 when the yaw bone's local +Y points along world up
    float _foreSign = 1f;   // +1 when the forearm's local +X agrees with the shoulder's local +X

    float _l1, _l2;                 // in-plane link lengths: shoulder->elbow, elbow->FINGERTIP
    float _restPhi1, _restPhi2;     // rest plane angles of those two links
    float _restBend;                // _restPhi1 - _restPhi2 (the authored elbow bend, ~94.3 deg)
    float _tipLateral;              // constant sideways offset of the fingertip from the arm plane
    Vector3 _tipInForeArm;          // fingertip in forearm local space (gizmos / TipPosition only)

    // ================================================================================ runtime state
    // Solver output. ALSO the warm start for the yaw hysteresis - and the only history the solve reads.
    float _goalYaw, _goalPhi1, _goalBend;
    // Servo state. Strictly separate from the solver; the solve never reads any of these.
    float _curYaw, _curPhi1, _curBend;
    float _velYaw, _velPhi1, _velBend;

    Vector3 _cursorPoint;   // raw desk point under the cursor
    Vector3 _goalPoint;     // conditioned point the solver chased
    bool _hasTarget;
    bool _ready;
    bool _warnedNoMouse, _warnedNoCamera, _warnedLostBone;

    // ======================================================================================== public
    /// <summary>Raw world point on the desk under the cursor, before workspace conditioning.</summary>
    public Vector3 CursorTarget { get { return _cursorPoint; } }

    /// <summary>The conditioned world point the solver actually drove the fingertip to.</summary>
    public Vector3 SolvedGoal { get { return _goalPoint; } }

    /// <summary>Live world-space fingertip position (rigidly parented to the forearm).</summary>
    public Vector3 TipPosition
    {
        get { return (_ready && foreArmBone != null) ? foreArmBone.TransformPoint(_tipInForeArm) : transform.position; }
    }

    /// <summary>Applied plane angles in degrees: (swivel, shoulder, elbow bend).</summary>
    public Vector3 JointAnglesDeg { get { return new Vector3(_curYaw, _curPhi1, _curBend); } }

    /// <summary>True once the rest pose has been captured and the solver is running.</summary>
    public bool IsReady { get { return _ready; } }

    /// <summary>Drive the arm to an explicit world point and stop following the cursor.</summary>
    public void SetTarget(Vector3 worldPoint)
    {
        _cursorPoint = worldPoint;
        _hasTarget = true;
        followCursor = false;
    }

    public void SetFollowCursor(bool follow) { followCursor = follow; }

    // ------------------------------------------------------------------ pose kinematics, for bakers
    // Everything below is PURE with respect to the rig: it reads the captured rest pose and the link
    // lengths and writes nothing unless the name says it does. An animation baker needs exactly this
    // to author in the same parameter space the solver runs in, and a second copy of the maths living
    // in the baker is how the two silently drift apart.

    /// <summary>Rest pose in solver coordinates: (swivel, shoulder, elbow bend), degrees.</summary>
    public Vector3 RestAnglesDeg { get { return new Vector3(0f, _restPhi1, _restBend); } }

    /// <summary>In-plane link lengths in metres: x = shoulder-&gt;elbow, y = elbow-&gt;FINGERTIP.</summary>
    public Vector2 LinkLengths { get { return new Vector2(_l1, _l2); } }

    /// <summary>Longest chord the fingertip can be driven to, safety factor included.</summary>
    public float MaxChord { get { return (_l1 + _l2) * reachSafety; } }

    /// <summary>World position of the shoulder pivot, i.e. the origin of the arm plane.</summary>
    public Vector3 ShoulderWorld
    {
        get { return (upperArmBone != null) ? upperArmBone.position : transform.position; }
    }

    /// <summary>World direction the rest arm plane points along (its "forward" at swivel 0).</summary>
    public Vector3 PlaneForwardWorld
    {
        get
        {
            Vector3 n = (_yawParent != null) ? (_yawParent.rotation * _pitchAxisInYawParent)
                                             : _pitchAxisInYawParent;
            n = Vector3.ProjectOnPlane(n, Vector3.up);
            return (n.sqrMagnitude > 1e-8f) ? Vector3.Cross(Vector3.up, n.normalized) : Vector3.forward;
        }
    }

    /// <summary>Horizontal bearing of the rest arm plane, degrees, in world space.</summary>
    public float RestBearingDeg
    {
        get { Vector3 f0 = PlaneForwardWorld; return Mathf.Atan2(f0.x, f0.z) * Mathf.Rad2Deg; }
    }

    /// <summary>
    /// Solver pose -&gt; the three bone LOCAL rotations. The single implementation of this rig's pose
    /// convention: rest * AngleAxis(delta, the bone's own local axis), never an absolute Euler.
    /// Apply() calls it, the clip playback path calls it, and the edit-mode preview calls it.
    /// </summary>
    public void PoseToLocalRotations(float yawDeg, float shoulderDeg, float bendDeg,
                                     out Quaternion yawLocal, out Quaternion upperLocal,
                                     out Quaternion foreLocal)
    {
        yawLocal = _yawRest * Quaternion.AngleAxis(yawDeg * _yawSign, Vector3.up);
        upperLocal = _upperRest * Quaternion.AngleAxis(shoulderDeg - _restPhi1, Vector3.right);
        foreLocal = _foreRest * Quaternion.AngleAxis((_restBend - bendDeg) * _foreSign, Vector3.right);
    }

    /// <summary>Reads the three solver angles back OUT of whatever the bones currently hold.</summary>
    public Vector3 ReadPoseFromBones()
    {
        if (!_ready || yawBone == null || upperArmBone == null || foreArmBone == null) return RestAnglesDeg;
        float yaw = DeltaAbout(_yawRest, yawBone.localRotation, Vector3.up) * _yawSign;
        float dSh = DeltaAbout(_upperRest, upperArmBone.localRotation, Vector3.right);
        float dEl = DeltaAbout(_foreRest, foreArmBone.localRotation, Vector3.right) * _foreSign;
        return new Vector3(yaw, _restPhi1 + dSh, _restBend - dEl);
    }

    /// <summary>Signed rotation of 'cur' away from 'rest' about 'axis', degrees. Inverse of the above.</summary>
    static float DeltaAbout(Quaternion rest, Quaternion cur, Vector3 axis)
    {
        Quaternion d = Quaternion.Inverse(rest) * cur;
        Vector3 v = new Vector3(d.x, d.y, d.z);
        float vLen = v.magnitude;
        if (vLen < 1e-9f) return 0f;
        // Atan2 rather than Acos(w): stable for the small angles that dominate here, and it keeps the
        // half-angle inside (-pi, pi] so the doubled result never wraps.
        float ang = 2f * Mathf.Atan2(vLen, d.w) * Mathf.Rad2Deg;
        if (Vector3.Dot(v, axis) < 0f) ang = -ang;
        return Mathf.DeltaAngle(0f, ang);
    }

    /// <summary>Writes a pose to the rig directly - no servo, no joint clamp, no tabletop guard.</summary>
    public void ApplyPoseDirect(float yawDeg, float shoulderDeg, float bendDeg)
    {
        if (!_ready || yawBone == null || upperArmBone == null || foreArmBone == null) return;
        WritePose(yawDeg, shoulderDeg, bendDeg);
    }

    /// <summary>
    /// Snaps the servo AND the goal onto a pose and kills the velocities. Call this when something
    /// else has been driving the bones and control is about to come back, or the next frame snaps to
    /// wherever the servo was left standing.
    /// </summary>
    public void AdoptPose(Vector3 anglesDeg)
    {
        _curYaw = _goalYaw = anglesDeg.x;
        _curPhi1 = _goalPhi1 = anglesDeg.y;
        _curBend = _goalBend = anglesDeg.z;
        _velYaw = _velPhi1 = _velBend = 0f;
    }

    /// <summary>AdoptPose, reading the pose out of the live bones.</summary>
    public void AdoptPoseFromBones() { if (_ready) AdoptPose(ReadPoseFromBones()); }

    /// <summary>
    /// Runs the REAL solve for an arbitrary world point and hands back the pose, leaving every piece
    /// of live solver state exactly as it found it. This is how a baker gets poses that already
    /// respect the joint limits, the reach clamp and the tabletop guard, without a second copy of the
    /// solve that can drift out of step with this one.
    /// </summary>
    public bool TrySolvePose(Vector3 worldPoint, out Vector3 anglesDeg)
    {
        anglesDeg = RestAnglesDeg;
        if (!_ready) return false;

        Vector3 sCursor = _cursorPoint, sGoalPt = _goalPoint;
        float sYaw = _goalYaw, sPhi1 = _goalPhi1, sBend = _goalBend;
        bool sHas = _hasTarget;

        _cursorPoint = worldPoint;
        _hasTarget = true;
        Solve();
        anglesDeg = new Vector3(_goalYaw, _goalPhi1, _goalBend);

        _cursorPoint = sCursor; _goalPoint = sGoalPt;
        _goalYaw = sYaw; _goalPhi1 = sPhi1; _goalBend = sBend;
        _hasTarget = sHas;
        return true;
    }

    /// <summary>Fingertip world position a solver pose would produce. Pure; writes nothing.</summary>
    public Vector3 TipForPose(float yawDeg, float shoulderDeg, float bendDeg)
    {
        float p1 = shoulderDeg * Mathf.Deg2Rad, p2 = (shoulderDeg - bendDeg) * Mathf.Deg2Rad;
        float r = _l1 * Mathf.Cos(p1) + _l2 * Mathf.Cos(p2);
        float h = _l1 * Mathf.Sin(p1) + _l2 * Mathf.Sin(p2);
        Vector3 f = Quaternion.AngleAxis(yawDeg, Vector3.up) * PlaneForwardWorld;
        Vector3 n = Vector3.Cross(f, Vector3.up);      // the plane normal, carried round by the swivel
        return ShoulderWorld + f * r + Vector3.up * h + n * _tipLateral;
    }

    /// <summary>
    /// World Y of the work surface. THE datum: the aim plane, the target floor, the solver's floor
    /// guard, the gizmos and the whole of RobotArmGripper are all measured off this one number, so
    /// making it follow the base here fixes every one of them at once.
    /// With baseSpace empty this is deskHeight verbatim, which is what it always was.
    /// </summary>
    public float WorkPlaneY
    {
        get
        {
            // SurfaceUnderCursor replaces the constant with whatever is actually under the cursor. It
            // stays ONE datum - that is the whole reason this property exists and why the gripper needs
            // no changes to follow it - it just stops being a constant.
            if (targetMode == TargetMode.SurfaceUnderCursor && _hasSurfaceY) return _surfaceY;
            return (baseSpace != null ? baseSpace.position.y : 0f) + deskHeight;
        }
    }

    /// <summary>Height of the surface the cursor is currently over, world Y. Only meaningful in
    /// SurfaceUnderCursor mode; false means nothing was under the cursor and the plane is in use.</summary>
    public bool HasSurface { get { return _hasSurfaceY; } }

    Vector3 _surfacePoint;
    float _surfaceY;
    bool _hasSurfaceY;
    // RaycastNonAlloc does not sort and silently TRUNCATES at the buffer size, so a buffer that is too
    // small can drop the nearest hit and hand the arm a surface behind the one it is pointing at. The
    // ray crosses a whole room - desk, props, floor, two walls - so 16 rather than a tight guess.
    readonly RaycastHit[] _surfaceHits = new RaycastHit[16];

    /// <summary>
    /// Finds the surface under the cursor and makes ITS height the work datum for this frame.
    ///
    /// This is what replaces the invisible tabletop. The old datum was a constant, so the whole rig -
    /// aim plane, target floor, solver floor guard, and every one of the gripper's nineteen reads - was
    /// pinned to one horizontal sheet at one height, which is exactly the "panel over the table" the arm
    /// could never leave. Resolving it per frame keeps the single-datum discipline (nothing downstream
    /// changes at all) and just stops the datum being constant.
    ///
    /// Two deliberate choices. The height EASES rather than snaps: the edge of a desk is a step of the
    /// whole desk height, and taken in one frame the entire arm jumps. And a miss HOLDS the last height
    /// instead of reverting to the plane, because the cursor crossing a gap in the geometry should not
    /// yank the workspace back to the chassis deck.
    /// </summary>
    void ResolveSurfaceHeight()
    {
        Camera cam = targetCamera;
        if (cam == null || !cam.isActiveAndEnabled) { cam = Camera.main; targetCamera = cam; }
        if (cam == null) return;

        Mouse mouse = GamePause.IsPaused ? null : Mouse.current;
        if (mouse == null) return;

        // A locked cursor pins mouse.position to the screen centre. Deriving a work height from that
        // would quietly retarget the entire rig at whatever the middle of the view happens to be.
        if (Cursor.lockState == CursorLockMode.Locked) return;

        Vector2 screen = mouse.position.ReadValue();
        if (!Finite(screen.x) || !Finite(screen.y)) return;

        Ray ray = cam.ScreenPointToRay(new Vector3(screen.x, screen.y, 0f));

        // NonAlloc and nearest-first by hand: a single Physics.Raycast would return the robot's own hull
        // whenever the view looks across it, and the arm would take its own chassis as the work surface.
        int n = Physics.RaycastNonAlloc(ray, _surfaceHits, maxRayDistance, colliderMask,
                                        QueryTriggerInteraction.Ignore);
        Transform self = baseSpace != null ? baseSpace.root : transform;
        float best = float.MaxValue;
        bool found = false;
        Vector3 point = Vector3.zero;

        for (int i = 0; i < n; i++)
        {
            Collider c = _surfaceHits[i].collider;
            if (c == null) continue;
            if (ignoreOwnHierarchy && self != null && c.transform.IsChildOf(self)) continue;

            // A Grabbable is CARGO, not floor. Letting a mug become the work surface raises the datum by
            // the height of the mug, which lifts the gripper's whole search sphere above the very object
            // the player is pointing at - you could never pick anything up, and the arm would look like
            // it was refusing to descend. You work ON a surface and you pick UP objects; this is the line
            // between the two.
            if (ignoreGrabbablesAsSurface && Grabbable.FromCollider(c) != null) continue;

            if (_surfaceHits[i].distance >= best) continue;
            best = _surfaceHits[i].distance;
            point = _surfaceHits[i].point;
            found = true;
        }

        if (!found) return;                       // hold the last height rather than snap to the plane

        // LINE OF SIGHT FROM THE SHOULDER.
        // The three driven bones carry no colliders - the solver is closed-form and nothing in it knows
        // the world exists. Point the cursor at a tabletop while the robot is standing on the floor
        // BESIDE that table and the solve is perfectly valid: the fingertip lands on the target and the
        // forearm passes straight through the table to get there. That is what "the arm has no collider"
        // looks like, and no amount of collider on the arm would fix it either - the solver would just
        // keep producing the same pose. The fix has to be at the TARGET: refuse to accept a work surface
        // the shoulder cannot reach in a straight line, and hold the last one that it could.
        if (requireLineOfSight && _ready)
        {
            Vector3 s = ShoulderWorld;
            Vector3 d = point - s;
            float len = d.magnitude - Mathf.Max(0f, lineOfSightSkin);
            if (len > 0.01f)
            {
                int m = Physics.RaycastNonAlloc(new Ray(s, d.normalized), _surfaceHits, len, colliderMask,
                                                QueryTriggerInteraction.Ignore);
                for (int i = 0; i < m; i++)
                {
                    Collider c = _surfaceHits[i].collider;
                    if (c == null) continue;
                    if (ignoreOwnHierarchy && self != null && c.transform.IsChildOf(self)) continue;
                    if (ignoreGrabbablesAsSurface && Grabbable.FromCollider(c) != null) continue;
                    return;                        // blocked: keep working where the arm actually can
                }
            }
        }

        _surfacePoint = point;
        _surfaceY = (_hasSurfaceY && surfaceFollowSpeed > 0f)
            ? Mathf.MoveTowards(_surfaceY, point.y, surfaceFollowSpeed * Time.deltaTime)
            : point.y;
        _hasSurfaceY = true;
    }

    /// <summary>Aim height: the cursor ray is intersected here AND the fingertip is driven here.</summary>
    float AimHeight { get { return WorkPlaneY + tipClearance; } }

    // -------------------------------------------------------------------- baseSpace, scale-free
    // POSITION AND ROTATION ONLY, never TransformPoint/InverseTransformPoint.
    //
    // Those two apply lossyScale, which makes the work volume silently change SIZE whenever the thing
    // it is anchored to is scaled - and a chassis prefab dropped into a scene at 0.373 is completely
    // ordinary. The rectangle is authored in metres and must stay metres, so the only thing taken from
    // baseSpace is where it is and which way it faces. That also removes what used to be a documented
    // trap ("baseSpace must be unscaled"): a rule nobody can see being broken is a rule that gets broken.

    Vector3 BaseToLocal(Vector3 world)
    {
        return Quaternion.Inverse(baseSpace.rotation) * (world - baseSpace.position);
    }

    Vector3 BaseToWorld(Vector3 local)
    {
        return baseSpace.position + baseSpace.rotation * local;
    }

    /// <summary>A corner of the work rectangle in world space, honouring baseSpace. Gizmos only.</summary>
    Vector3 DeskCorner(float x, float z)
    {
        return baseSpace != null
            ? BaseToWorld(new Vector3(x, deskHeight, z))
            : new Vector3(x, deskHeight, z);
    }

    // ========================================================================================= setup
    void Reset()
    {
        AutoResolveBones();
        // Reset() only ever runs on a live scene object from the inspector's context menu, so resolving
        // a scene camera here is safe. OnValidate deliberately does NOT do this (see below).
        if (targetCamera == null) targetCamera = Camera.main;
    }

    void OnValidate()
    {
        // NOTE: no Camera.main here. OnValidate also runs on PREFAB ASSETS, where storing a scene
        // reference produces a cross-scene reference that Unity silently discards - and dirties the
        // prefab while doing it. The camera is resolved in Reset(), in Awake(), and lazily per frame.
        AutoResolveBones();
        ClampInspectorValues();
    }

    void ClampInspectorValues()
    {
        tipClearance = Mathf.Max(0f, tipClearance);
        deskClearance = Mathf.Clamp(deskClearance, 0f, tipClearance);   // guard floor <= aim height
        if (yawMinAngle > 0f) yawMinAngle = 0f;
        if (yawMaxAngle < 0f) yawMaxAngle = 0f;
        if (shoulderMaxAngle < shoulderMinAngle + 1f) shoulderMaxAngle = shoulderMinAngle + 1f;
        elbowMinBend = Mathf.Clamp(elbowMinBend, 0.5f, 178f);
        if (elbowMaxBend < elbowMinBend + 1f) elbowMaxBend = elbowMinBend + 1f;
        if (elbowMaxBend > 179f) elbowMaxBend = 179f;
        reachSafety = Mathf.Clamp(reachSafety, 0.5f, 1f);
        smoothTime = Mathf.Max(0.001f, smoothTime);
        yawMaxSpeed = Mathf.Max(1f, yawMaxSpeed);
        shoulderMaxSpeed = Mathf.Max(1f, shoulderMaxSpeed);
        elbowMaxSpeed = Mathf.Max(1f, elbowMaxSpeed);
        maxDeltaTime = Mathf.Clamp(maxDeltaTime, 0.005f, 1f);
        maxRayDistance = Mathf.Max(0.1f, maxRayDistance);
        if (deskMaxXZ.x < deskMinXZ.x) deskMaxXZ.x = deskMinXZ.x;
        if (deskMaxXZ.y < deskMinXZ.y) deskMaxXZ.y = deskMinXZ.y;
    }

    void AutoResolveBones()
    {
        if (yawBone == null) yawBone = FindDeep(transform, yawBoneName);
        if (upperArmBone == null) upperArmBone = FindDeep(transform, upperArmBoneName);
        if (foreArmBone == null) foreArmBone = FindDeep(transform, foreArmBoneName);
        if (fingerTipA == null) fingerTipA = FindDeep(transform, fingerTipAName);
        if (fingerTipB == null) fingerTipB = FindDeep(transform, fingerTipBName);
    }

    /// <summary>Allocation-free recursive name search (GetComponentsInChildren would allocate).</summary>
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
        ClampInspectorValues();
        if (targetCamera == null) targetCamera = Camera.main;   // may still be null; handled per frame
        if (!CaptureRigGeometry()) enabled = false;
    }

    /// <summary>
    /// Captures the rest pose and every constant derived from it. Split out of Awake so an editor
    /// baker can measure the rig without entering play mode: it resolves bones and fills private
    /// state, and deliberately touches no serialised tuning value and no component's enabled flag.
    /// Returns false, having logged why, if the rig cannot be solved.
    /// </summary>
    public bool CaptureRigGeometry()
    {
        AutoResolveBones();

        if (yawBone == null || upperArmBone == null || foreArmBone == null)
        {
            Debug.LogError("[RobotArmCursorIK] Missing bone reference - need '" + yawBoneName + "', '" +
                           upperArmBoneName + "' and '" + foreArmBoneName + "'. Component disabled on '" +
                           name + "'.", this);
            return false;
        }

        if (tipOverride == null && fingerTipA == null && fingerTipB == null)
        {
            Debug.LogError("[RobotArmCursorIK] No gripper tip - assign tipOverride, or the '" +
                           fingerTipAName + "' / '" + fingerTipBName + "' fingertip bones. Solving to " +
                           "the wrist would undershoot every target by the gripper overhang. Component " +
                           "disabled on '" + name + "'.", this);
            return false;
        }

        // ---- rest rotations: the ONLY thing every runtime pose is ever built on top of ---------------
        _yawRest = yawBone.localRotation;
        _upperRest = upperArmBone.localRotation;
        _foreRest = foreArmBone.localRotation;
        _yawParent = yawBone.parent;

        // ---- swivel axis ----------------------------------------------------------------------------
        // Post-multiplying a delta about the bone's local +Y is a world rotation about
        // (yawBone.rotation * Vector3.up). Measured here: exactly world up.
        Vector3 yawAxisWorld = yawBone.rotation * Vector3.up;
        float yawDot = Vector3.Dot(yawAxisWorld, Vector3.up);
        if (Mathf.Abs(yawDot) < 0.9f)
        {
            Debug.LogWarning("[RobotArmCursorIK] The yaw bone's local +Y is " + yawAxisWorld.ToString("F3") +
                             ", which is not world up. This solver assumes a vertical swivel axis; the " +
                             "desk-height logic will be skewed.", this);
        }
        _yawSign = (yawDot < 0f) ? -1f : 1f;

        // ---- pitch axis and the rest arm plane ------------------------------------------------------
        // n is the world direction of the SHOULDER's local +X (measured (-1, 0, 0.008) - horizontal).
        // Defining the plane from this axis is what makes "+local X raises the tip" true by
        // construction instead of by a hardcoded sign: with f0 = Cross(up, n) we get Cross(n, f0) = up,
        // and a Unity rotation about n by +theta carries f0 towards up, which increases the plane angle
        // phi = atan2(dot(v, up), dot(v, f0)). Verified against the measured DOF table.
        Vector3 rawPitch = upperArmBone.rotation * Vector3.right;
        if (rawPitch.sqrMagnitude > 1e-8f && Mathf.Abs(Vector3.Dot(rawPitch.normalized, Vector3.up)) > 0.05f)
        {
            Debug.LogWarning("[RobotArmCursorIK] The shoulder pitch axis " + rawPitch.normalized.ToString("F3") +
                             " is not horizontal; the arm plane will not contain world up exactly.", this);
        }
        Vector3 n = Vector3.ProjectOnPlane(rawPitch, Vector3.up);
        if (n.sqrMagnitude < 1e-8f)
        {
            Debug.LogError("[RobotArmCursorIK] Degenerate shoulder pitch axis (vertical): the arm plane " +
                           "cannot be built. Component disabled on '" + name + "'.", this);
            return false;
        }
        n.Normalize();
        _pitchAxisInYawParent = (_yawParent != null) ? (Quaternion.Inverse(_yawParent.rotation) * n) : n;

        // Does the elbow pitch the same way round as the shoulder? Measured: yes, both (-1, 0, 0.008).
        Vector3 foreAxis = Vector3.ProjectOnPlane(foreArmBone.rotation * Vector3.right, Vector3.up);
        _foreSign = (Vector3.Dot(foreAxis, n) < 0f) ? -1f : 1f;

        // ---- rest geometry, projected into the arm plane ---------------------------------------------
        Vector3 f0 = Vector3.Cross(Vector3.up, n).normalized;   // rest plane "forward" (~ +Z on this rig)

        Vector3 shoulder = upperArmBone.position;
        Vector3 elbow = foreArmBone.position;
        Vector3 tip = ResolveRestTip();

        // The fingertip is RIGID in forearm space (wrist and finger bones are never written), so this
        // single cached offset is exact for every pose the solver can produce.
        _tipInForeArm = foreArmBone.InverseTransformPoint(tip);

        Vector3 v1 = elbow - shoulder;
        Vector3 v2 = tip - elbow;
        float r1 = Vector3.Dot(v1, f0), h1 = v1.y;
        float r2 = Vector3.Dot(v2, f0), h2 = v2.y;

        _l1 = Mathf.Sqrt(r1 * r1 + h1 * h1);
        _l2 = Mathf.Sqrt(r2 * r2 + h2 * h2);
        if (_l1 < 1e-4f || _l2 < 1e-4f)
        {
            Debug.LogError("[RobotArmCursorIK] Degenerate link lengths (L1=" + _l1.ToString("F4") +
                           ", L2=" + _l2.ToString("F4") + "). Component disabled on '" + name + "'.", this);
            return false;
        }

        _restPhi1 = Mathf.Atan2(h1, r1) * Mathf.Rad2Deg;
        _restPhi2 = Mathf.Atan2(h2, r2) * Mathf.Rad2Deg;
        _restBend = Mathf.DeltaAngle(_restPhi2, _restPhi1);      // positive = the authored elbow-up fold

        // The constant sideways offset of the fingertip from the shoulder/elbow plane (section 3).
        _tipLateral = Vector3.Dot(tip - shoulder, n);

        // Start exactly on the captured rest pose so the very first frame cannot snap.
        _goalYaw = _curYaw = 0f;
        _goalPhi1 = _curPhi1 = _restPhi1;
        _goalBend = _curBend = _restBend;
        _velYaw = _velPhi1 = _velBend = 0f;
        _cursorPoint = _goalPoint = tip;
        _hasTarget = false;
        _ready = true;
        return true;
    }

    Vector3 ResolveRestTip()
    {
        if (tipOverride != null) return tipOverride.position;
        if (fingerTipA != null && fingerTipB != null) return (fingerTipA.position + fingerTipB.position) * 0.5f;
        if (fingerTipA != null) return fingerTipA.position;
        return fingerTipB.position;
    }

    void OnDisable()
    {
        if (!restoreRestPoseOnDisable || !_ready) return;
        if (yawBone != null) yawBone.localRotation = _yawRest;
        if (upperArmBone != null) upperArmBone.localRotation = _upperRest;
        if (foreArmBone != null) foreArmBone.localRotation = _foreRest;
    }

    // ===================================================================================== main loop
    // LateUpdate, so the procedural pose wins over anything an Animator wrote earlier this frame.
    void LateUpdate()
    {
        if (!_ready) return;

        // Bones can be destroyed at runtime (scene teardown, a stray Destroy). Fail once, quietly.
        if (yawBone == null || upperArmBone == null || foreArmBone == null)
        {
            if (!_warnedLostBone)
            {
                _warnedLostBone = true;
                Debug.LogError("[RobotArmCursorIK] A driven bone was destroyed at runtime. Component " +
                               "disabled on '" + name + "'.", this);
            }
            enabled = false;
            return;
        }

        // An AnimationClip owns the three joints this frame. Its angles go STRAIGHT to the rig: no
        // servo, no joint clamp and no tabletop guard, because a hand-authored curve is an explicit
        // instruction and silently bending it would make the Animation window lie about the result.
        // The servo is parked on the animated pose so the frame control comes back cannot snap.
        if (animOverride)
        {
            // The target keeps tracking even though the clip owns the joints. RobotArmCameraDock reads
            // CursorTarget to ease the arm onto the pose the cursor is already asking for before it
            // hands control back - and with this rig's near-zero smoothTime, handing back to a stale
            // target is a one-frame teleport rather than a soft catch-up.
            if (followCursor) UpdateTargetFromCursor();
            AdoptPose(new Vector3(animYawDeg, animShoulderDeg, animBendDeg));
            WritePose(_curYaw, _curPhi1, _curBend);
            return;
        }

        float dt = Time.deltaTime;
        if (dt > maxDeltaTime) dt = maxDeltaTime;

        if (followCursor) UpdateTargetFromCursor();   // holds the last target on any failure
        if (_hasTarget) Solve();
        Integrate(dt);
        Apply();
    }

    // ========================================================================== cursor -> world point
    void UpdateTargetFromCursor()
    {
        // BEFORE the targetOverride branch on purpose. The gripper owns targetOverride whenever it is
        // driving the arm, so anything resolved after this early return would never run in the one
        // configuration that matters. The datum is not the target - it has to be current either way.
        if (targetMode == TargetMode.SurfaceUnderCursor) ResolveSurfaceHeight();

        if (targetOverride != null)
        {
            Vector3 op = targetOverride.position;
            if (!Finite(op.x) || !Finite(op.y) || !Finite(op.z)) return;
            _cursorPoint = ClampToDesk(op);
            _hasTarget = true;
            return;
        }

        Camera cam = targetCamera;
        if (cam == null || !cam.isActiveAndEnabled)
        {
            cam = Camera.main;                 // retry every frame: the camera may be spawned later,
            targetCamera = cam;                // untagged at Awake, or in an additively loaded scene
        }                                      // ALSO re-resolved when the cached one is switched off,
                                               // or the arm keeps ray-casting through a dead viewpoint.
        if (cam == null)
        {
            if (!_warnedNoCamera)
            {
                _warnedNoCamera = true;
                Debug.LogWarning("[RobotArmCursorIK] No camera assigned and no Camera.main found; the " +
                                 "arm will hold its last target and keep retrying.", this);
            }
            return;
        }
        _warnedNoCamera = false;

        // Ahead of the device read: a null mouse warns below, and a pause is not a missing mouse.
        if (GamePause.IsPaused) return;

        // NEW INPUT SYSTEM ONLY. UnityEngine.Input.mousePosition throws InvalidOperationException in
        // this project (activeInputHandler = 1), so it must never appear here.
        Mouse mouse = Mouse.current;
        if (mouse == null)
        {
            if (!_warnedNoMouse)
            {
                _warnedNoMouse = true;
                Debug.LogWarning("[RobotArmCursorIK] No mouse device present; the arm will hold its " +
                                 "last target and keep retrying.", this);
            }
            return;
        }
        _warnedNoMouse = false;

        Vector2 screen = mouse.position.ReadValue();
        // A non-finite screen coordinate survives every geometric test below and ends up inside
        // Quaternion.AngleAxis, which then logs "input Quaternion is invalid" every frame and hides the
        // whole rig. Reject it here instead.
        if (!Finite(screen.x) || !Finite(screen.y)) return;

        Ray ray = cam.ScreenPointToRay(new Vector3(screen.x, screen.y, 0f));

        Vector3 point;
        bool hit;

        if (targetMode == TargetMode.SurfaceUnderCursor)
        {
            // ResolveSurfaceHeight already cast this ray; reuse its result rather than cast twice.
            // The eased _surfaceY is used instead of the raw hit height so the target and the datum
            // agree - they are floored against each other one line below.
            if (_hasSurfaceY)
            {
                point = new Vector3(_surfacePoint.x, _surfaceY, _surfacePoint.z);
                hit = true;
            }
            else
            {
                hit = IntersectAimPlane(ray, out point);
            }
        }
        else if (targetMode == TargetMode.Collider)
        {
            RaycastHit rh;   // struct out-param; ONE Raycast, never the allocating RaycastAll
            if (Physics.Raycast(ray, out rh, maxRayDistance, colliderMask, QueryTriggerInteraction.Ignore))
            {
                point = rh.point;
                hit = true;
            }
            else
            {
                hit = IntersectAimPlane(ray, out point);
            }
        }
        else
        {
            hit = IntersectAimPlane(ray, out point);
        }

        // Ray parallel to the desk, pointing away from it, or non-finite: keep the previous target
        // rather than jump somewhere arbitrary.
        if (!hit) return;

        _cursorPoint = ClampToDesk(point);
        _hasTarget = true;
    }

    /// <summary>
    /// Analytic ray / horizontal-plane intersection at the AIM height - the same height the fingertip
    /// is driven to, so the point under the cursor and the point the tip lands on are one point. It can
    /// never miss and can never be hijacked by a stray collider.
    /// </summary>
    bool IntersectAimPlane(Ray ray, out Vector3 point)
    {
        point = _cursorPoint;
        float denom = ray.direction.y;
        if (denom > -1e-5f && denom < 1e-5f) return false;                 // parallel to the desk
        float t = (AimHeight - ray.origin.y) / denom;
        if (!Finite(t) || t <= 0f || t > maxRayDistance) return false;     // behind the camera / absurd
        Vector3 p = ray.origin + ray.direction * t;
        if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z)) return false;
        point = p;
        return true;
    }

    Vector3 ClampToDesk(Vector3 p)
    {
        if (clampToDeskBounds)
        {
            if (baseSpace != null)
            {
                // The rectangle belongs to the base, so do the clamp in the base's own frame and carry
                // the result back out. Clamping the world XZ against a rotating rectangle would trim a
                // yawed hull's workspace to the AABB of the rectangle instead of the rectangle itself.
                // Only XZ comes back: the floor below is a world height and must stay one.
                Vector3 lp = BaseToLocal(p);
                lp.x = Mathf.Clamp(lp.x, deskMinXZ.x, deskMaxXZ.x);
                lp.z = Mathf.Clamp(lp.z, deskMinXZ.y, deskMaxXZ.y);
                Vector3 w = BaseToWorld(lp);
                p.x = w.x;
                p.z = w.z;
            }
            else
            {
                p.x = Mathf.Clamp(p.x, deskMinXZ.x, deskMaxXZ.x);
                p.z = Mathf.Clamp(p.z, deskMinXZ.y, deskMaxXZ.y);
            }
        }
        float floor = AimHeight;
        if (p.y < floor) p.y = floor;   // never aim below the tabletop (matters in collider mode)
        return p;
    }

    static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

    // ==================================================================== closed-form analytic solve
    // A PURE function of (_cursorPoint, previous goal angles). It never reads _cur* / _vel*, so the
    // same cursor position always produces the same pose no matter where the cursor has been.
    void Solve()
    {
        // The shoulder pivot lies exactly ON the swivel axis, so its world position is invariant under
        // every rotation this component writes. Reading it live is therefore not servo feedback - it
        // just lets the whole robot be moved at runtime.
        Vector3 shoulder = upperArmBone.position;

        Vector3 n = (_yawParent != null) ? (_yawParent.rotation * _pitchAxisInYawParent) : _pitchAxisInYawParent;
        n = Vector3.ProjectOnPlane(n, Vector3.up);
        if (n.sqrMagnitude < 1e-8f) return;             // base tipped fully on its side; hold the pose
        n.Normalize();
        Vector3 f0 = Vector3.Cross(Vector3.up, n);      // unit: up and n are unit and perpendicular

        // ---- 0. live workspace radii -----------------------------------------------------------------
        // Recomputed every frame from the LIVE limits, so retuning elbowMaxBend in play mode moves the
        // dead zone immediately instead of desynchronising it from the joint range.
        float dMax = (_l1 + _l2) * reachSafety;
        float betaMin = 180f - elbowMaxBend;            // interior elbow angle at the tightest fold
        float dMin = Mathf.Sqrt(Mathf.Max(0f,
                        _l1 * _l1 + _l2 * _l2 - 2f * _l1 * _l2 * Mathf.Cos(betaMin * Mathf.Deg2Rad)));
        float dHardMin = Mathf.Abs(_l1 - _l2) + 1e-3f;  // the law of cosines needs at least this
        if (dMin < dHardMin) dMin = dHardMin;
        if (dMin > dMax) dMin = dMax;

        // ---- 1. condition the target into the workspace -----------------------------------------------
        // Everything here is continuous in the cursor point, so the goal can never jump.
        Vector3 rel = _cursorPoint - shoulder;
        float relV = rel.y;
        float relRho = Mathf.Sqrt(rel.x * rel.x + rel.z * rel.z);
        Vector3 hDir = (relRho > 1e-6f)
                     ? new Vector3(rel.x / relRho, 0f, rel.z / relRho)
                     : f0;                              // cursor exactly on the swivel axis
        float relD = Mathf.Sqrt(relRho * relRho + relV * relV);

        if (relD > dMax)
        {
            // OUT OF REACH. Only the distance is trimmed; the bearing is untouched either way.
            if (outOfReach == OutOfReachMode.LayFlatOnDesk && dMax > Mathf.Abs(relV))
            {
                relRho = Mathf.Sqrt(dMax * dMax - relV * relV);   // keep the height, skim the desk
            }
            else
            {
                float s = dMax / relD;                            // pure radial: pointing error 0
                relRho *= s;
                relV *= s;
            }
        }
        else if (relD < dMin)
        {
            // INSIDE THE FOLD LIMIT. The arm physically cannot pinch closer than dMin, so the goal is
            // pushed straight out horizontally - the height is preserved, and the bearing keeps
            // tracking the cursor even though the radius saturates.
            float h2 = dMin * dMin - relV * relV;
            if (h2 > 1e-8f) relRho = Mathf.Sqrt(h2);
            else { relRho = 0f; relV = (relV >= 0f) ? dMin : -dMin; }   // degenerate: straight below
        }

        _goalPoint = shoulder + hDir * relRho + Vector3.up * relV;
        // Safety net for the degenerate branch above; a no-op on every ordinary target.
        if (_goalPoint.y < AimHeight) _goalPoint.y = AimHeight;

        Vector3 toTarget = _goalPoint - shoulder;

        // ---- 2. azimuth, with the fingertip's lateral offset cancelled --------------------------------
        // The tip's horizontal position is r*f + lateral*n, and n sits exactly 90 deg clockwise of f in
        // azimuth, so the tip's bearing TRAILS the plane's bearing by atan2(lateral, r). Leading the
        // plane by that angle turns a constant ~4 mm miss into 0.000 mm. r = sqrt(rho^2 - lateral^2) is
        // the in-plane reach the tip then needs; it is not recomputed below because Dot(toTarget, f)
        // with the plane led by exactly this angle already evaluates to the same r - and unlike a
        // precomputed r, the dot product degrades correctly if the swivel saturates.
        float horX = toTarget.x, horZ = toTarget.z;
        float rho2 = horX * horX + horZ * horZ;
        float rawYaw = _goalYaw;
        if (rho2 > 1e-8f)
        {
            float inPlane = Mathf.Sqrt(Mathf.Max(1e-8f, rho2 - _tipLateral * _tipLateral));
            float lead = Mathf.Atan2(_tipLateral, inPlane) * Mathf.Rad2Deg;
            float azRest = Mathf.Atan2(f0.x, f0.z) * Mathf.Rad2Deg;
            float azTarget = Mathf.Atan2(horX, horZ) * Mathf.Rad2Deg + lead;
            rawYaw = Mathf.DeltaAngle(azRest, azTarget);      // absolute bearing, in [-180, 180]
        }
        _goalYaw = ResolveYaw(rawYaw, _goalYaw);

        // ---- 3. planar coordinates in the (possibly saturated) working plane ---------------------------
        // Projecting onto the CLAMPED plane matters: when the swivel is stuck at a limit the target is
        // no longer in the plane, and using its full horizontal distance would over-extend the arm in
        // the wrong direction instead of foreshortening it.
        Vector3 f = Quaternion.AngleAxis(_goalYaw, Vector3.up) * f0;
        float r = Vector3.Dot(toTarget, f);
        if (r < 0f) r = 0f;                 // only reachable while the swivel is saturated
        float h = toTarget.y;

        // ---- 4. law of cosines to the FINGERTIP --------------------------------------------------------
        float d = Mathf.Sqrt(r * r + h * h);

        // Step 1 already pushed the target out of the fold radius, but the projection onto a SATURATED
        // swivel plane can shorten it again (r collapses towards 0 while h stays). Push it back out
        // HORIZONTALLY rather than clamping the chord: clamping the chord keeps psi pointing almost
        // straight down and plants the fingertip ~0.15 m through the tabletop, which the floor guard
        // then has to rescue. Pushing r out keeps h - and therefore the fingertip's height - exact.
        if (d < dMin)
        {
            float rr2 = dMin * dMin - h * h;
            r = (rr2 > 0f) ? Mathf.Sqrt(rr2) : 0f;
            d = Mathf.Sqrt(r * r + h * h);
        }
        float dC = Mathf.Clamp(d, dMin, dMax);
        float psi = (d > 1e-6f) ? Mathf.Atan2(h, r) * Mathf.Rad2Deg : _restPhi1;   // TRUE direction

        // alpha: interior angle at the shoulder between the chord shoulder->target and link 1.
        float cosA = (dC * dC + _l1 * _l1 - _l2 * _l2) / (2f * dC * _l1);
        float alpha = Mathf.Acos(Mathf.Clamp(cosA, -1f, 1f)) * Mathf.Rad2Deg;
        // beta: interior angle at the elbow. bend = 180 - beta is how far the forearm turns.
        float cosB = (_l1 * _l1 + _l2 * _l2 - dC * dC) / (2f * _l1 * _l2);
        float beta = Mathf.Acos(Mathf.Clamp(cosB, -1f, 1f)) * Mathf.Rad2Deg;

        // ELBOW-UP BRANCH, ALWAYS. phi1 = psi + alpha puts the elbow on the upward side of the chord and
        // the forearm then folds back DOWN by 'bend'. That is the branch the authored rest pose already
        // sits on (rest: psi 0.79 + alpha 57.24 = phi1 58.03, bend 94.31), and nothing in the solve can
        // leave it: alpha and beta are both Acos of a clamped ratio, hence continuous everywhere
        // including full extension, and only psi changes sign when the target crosses the arm axis - the
        // branch does not. There is no branch-selection code that could pick the wrong sign, and no pose
        // from which the elbow can flip.
        float phi1 = Mathf.Clamp(psi + alpha, shoulderMinAngle, shoulderMaxAngle);
        float bend = Mathf.Clamp(180f - beta, elbowMinBend, elbowMaxBend);

        // ---- 5. keep the SOLVED pose above the tabletop -------------------------------------------------
        // Needed whenever a joint limit or the swivel clamp bites, because then the pose no longer lands
        // on the goal. Guarding the goal (as well as the smoothed pose, in Apply) is what stops the
        // servo pulling down into a floor the guard keeps pushing up out of.
        LiftAboveFloor(shoulder.y, AimHeight, bend, ref phi1);

        _goalPhi1 = phi1;
        _goalBend = bend;
    }

    /// <summary>
    /// Turns an absolute bearing into a swivel goal.
    /// Inside the sector this is the identity, so the solve stays a pure function of the target.
    /// Outside it - the thin blind strip directly behind the base - the goal parks at whichever limit
    /// the arm is ALREADY committed to, which is what stops the cursor crossing the antipode from
    /// flipping the goal 200 deg. The tie (a cold start at 0 with a symmetric sector) is broken by the
    /// side the bearing is genuinely on; a strict comparison there silently picks the minimum and sends
    /// a cold-started arm the long way round through its own pedestal.
    /// </summary>
    float ResolveYaw(float bearing, float previousGoal)
    {
        if (bearing >= yawMinAngle && bearing <= yawMaxAngle) return bearing;

        float toMax = Mathf.Abs(previousGoal - yawMaxAngle);
        float toMin = Mathf.Abs(previousGoal - yawMinAngle);
        const float tie = 1e-3f;
        if (toMax < toMin - tie) return yawMaxAngle;
        if (toMin < toMax - tie) return yawMinAngle;

        // Genuine tie: choose the limit the bearing itself is nearest, measured the short way round.
        return (Mathf.Abs(Mathf.DeltaAngle(bearing, yawMaxAngle)) <=
                Mathf.Abs(Mathf.DeltaAngle(bearing, yawMinAngle))) ? yawMaxAngle : yawMinAngle;
    }

    /// <summary>
    /// Closed-form tabletop guard. In the arm plane the fingertip sits at
    ///     tipR = L1 cos(phi1) + L2 cos(phi1 - bend),   tipH = L1 sin(phi1) + L2 sin(phi1 - bend)
    /// and its world height is exactly shoulderY + tipH (the lateral offset is horizontal, so it cannot
    /// change height). Swinging the whole arm about the shoulder does not change the bend - nothing pops
    /// - and moves the fingertip along a circle of radius |tip|, so the legal band of swing angles is
    /// [asin(floor/|tip|), 180 - asin(floor/|tip|)]. This applies the smallest signed rotation that
    /// actually gets back into it once the shoulder limits are applied - bounded by 84 deg for any
    /// input, exact rather than stepped, and monotone, so it cannot chatter against the servo.
    /// </summary>
    void LiftAboveFloor(float shoulderY, float floorWorldY, float bend, ref float phi1)
    {
        float floorH = floorWorldY - shoulderY;
        float p1r = phi1 * Mathf.Deg2Rad;
        float p2r = (phi1 - bend) * Mathf.Deg2Rad;
        float tipR = _l1 * Mathf.Cos(p1r) + _l2 * Mathf.Cos(p2r);
        float tipH = _l1 * Mathf.Sin(p1r) + _l2 * Mathf.Sin(p2r);
        if (tipH >= floorH) return;

        float tipLen = Mathf.Sqrt(tipR * tipR + tipH * tipH);
        if (tipLen < 1e-5f || Mathf.Abs(floorH) >= tipLen) return;   // floor unreachable: leave it alone

        float gamma = Mathf.Atan2(tipH, tipR) * Mathf.Rad2Deg;
        float lo = Mathf.Asin(Mathf.Clamp(floorH / tipLen, -1f, 1f)) * Mathf.Rad2Deg;
        float hi = 180f - lo;

        // The illegal arc is only 168 deg wide, so the nearer of the two edges is never more than
        // 84 deg away: the correction is inherently bounded, whatever pose it is handed.
        float toNear = Mathf.DeltaAngle(gamma, lo);   // signed shortest rotation onto the near edge
        float toFar = Mathf.DeltaAngle(gamma, hi);    // ... onto the far edge (tip behind the shoulder)

        // Choose by which candidate actually CLEARS the floor once the shoulder limits are applied,
        // not by raw magnitude. When the fingertip hangs straight down (tipR == 0) the two edges are
        // exactly equidistant, and float noise picking the downward swing there would saturate the
        // shoulder at its minimum and leave the gripper buried in the tabletop.
        float candA = Mathf.Clamp(phi1 + toNear, shoulderMinAngle, shoulderMaxAngle);
        float candB = Mathf.Clamp(phi1 + toFar, shoulderMinAngle, shoulderMaxAngle);
        float heightA = TipHeightOffset(candA, bend);
        float heightB = TipHeightOffset(candB, bend);
        bool okA = heightA >= floorH - 1e-6f;
        bool okB = heightB >= floorH - 1e-6f;

        if (okA && okB) phi1 = (Mathf.Abs(toNear) <= Mathf.Abs(toFar)) ? candA : candB;
        else if (okA) phi1 = candA;
        else if (okB) phi1 = candB;
        else phi1 = (heightA >= heightB) ? candA : candB;   // neither clears: take the higher one
    }

    /// <summary>Fingertip height relative to the shoulder, in the arm plane, for a given pose.</summary>
    float TipHeightOffset(float phi1, float bend)
    {
        return _l1 * Mathf.Sin(phi1 * Mathf.Deg2Rad) + _l2 * Mathf.Sin((phi1 - bend) * Mathf.Deg2Rad);
    }

    // ================================================================================ servo smoothing
    void Integrate(float dt)
    {
        if (dt <= 0f) return;

        // Mathf.SmoothDamp, NOT SmoothDampAngle. These are bounded plane angles, never wrapped values:
        // SmoothDampAngle would take the short ANGULAR route from +100 to -100, i.e. straight through
        // 180 and the pedestal. Plain SmoothDamp correctly travels through 0.
        // Critically damped + a hard deg/s cap gives the servo look: it eases in and out, cannot
        // overshoot into a limit, and is integrated in real time so it is frame-rate independent.
        _curYaw = Mathf.SmoothDamp(_curYaw, _goalYaw, ref _velYaw, smoothTime, yawMaxSpeed, dt);
        _curPhi1 = Mathf.SmoothDamp(_curPhi1, _goalPhi1, ref _velPhi1, smoothTime, shoulderMaxSpeed, dt);
        _curBend = Mathf.SmoothDamp(_curBend, _goalBend, ref _velBend, smoothTime, elbowMaxSpeed, dt);
    }

    // =================================================================================== apply to rig
    void Apply()
    {
        // Hard limits on the pose that is actually written, so no transient can leave the legal set.
        // SmoothDamp can overshoot its target by a hair; clamping without also killing the velocity
        // that drove the overshoot leaves the integrator pressed against the wall and makes the joint
        // kick when the goal finally moves away from it.
        _curYaw = ClampWithVelocity(_curYaw, yawMinAngle, yawMaxAngle, ref _velYaw);
        _curPhi1 = ClampWithVelocity(_curPhi1, shoulderMinAngle, shoulderMaxAngle, ref _velPhi1);
        _curBend = ClampWithVelocity(_curBend, elbowMinBend, elbowMaxBend, ref _velBend);

        // Transient tabletop guard. Its floor sits BELOW the aim height on purpose: in steady state the
        // smoothed pose equals the (already guarded) goal, whose tip is at the aim height, so this is
        // inert and cannot fight the servo. It only bites while the three joints are de-synchronised by
        // their different rate caps during a big move.
        if (guardSmoothedPose)
        {
            float before = _curPhi1;
            LiftAboveFloor(upperArmBone.position.y, WorkPlaneY + deskClearance, _curBend, ref _curPhi1);
            // If we did have to lift, drop any stale downward velocity so SmoothDamp does not
            // immediately drive straight back into the tabletop on the next frame.
            if (_curPhi1 > before && _velPhi1 < 0f) _velPhi1 = 0f;
        }

        WritePose(_curYaw, _curPhi1, _curBend);
    }

    /// <summary>
    /// *** The only writes to the rig. ALWAYS rest * delta, NEVER an absolute Euler. ***
    /// Post-multiplying makes each delta act about the bone's OWN local axis - identical to
    /// Transform.Rotate(..., Space.Self) - which is exactly what the measured DOF table describes.
    /// Pre-multiplying, writing Transform.rotation, or assigning localEulerAngles would all fight the
    /// non-identity rest rotations these bones carry and shear the rig.
    ///
    /// The forearm is a CHILD of the upper arm and shares its world hinge axis, so it already inherits
    /// the shoulder's delta. Its OWN local delta is therefore purely the change in the relative bend:
    ///     phi2 = phi1 - bend  =&gt;  (phi2 - restPhi2) - dShoulder  ==  restBend - bend
    /// Assigning (phi2 - restPhi2) here instead would double-count the shoulder.
    /// </summary>
    void WritePose(float yawDeg, float shoulderDeg, float bendDeg)
    {
        Quaternion qYaw, qUpper, qFore;
        PoseToLocalRotations(yawDeg, shoulderDeg, bendDeg, out qYaw, out qUpper, out qFore);
        yawBone.localRotation = qYaw;
        upperArmBone.localRotation = qUpper;
        foreArmBone.localRotation = qFore;
    }

    /// <summary>Clamp a servo angle and discard the velocity component that was pushing past the wall.</summary>
    static float ClampWithVelocity(float value, float min, float max, ref float velocity)
    {
        if (value < min) { value = min; if (velocity < 0f) velocity = 0f; }
        else if (value > max) { value = max; if (velocity > 0f) velocity = 0f; }
        return value;
    }

    // ========================================================================================= gizmos
    void OnDrawGizmos()
    {
        if (!drawGizmos) return;

        // Desk footprint - useful in edit mode, before anything has been solved.
        if (clampToDeskBounds)
        {
            Gizmos.color = new Color(gizmoReachColor.r, gizmoReachColor.g, gizmoReachColor.b, 0.25f);
            // Drawn in baseSpace when there is one, so the gizmo keeps showing where the workspace
            // ACTUALLY is once the robot drives off. A rectangle left behind at the world origin is
            // worse than no gizmo: it is the first thing anyone trusts when diagnosing a mobile arm.
            Vector3 a = DeskCorner(deskMinXZ.x, deskMinXZ.y);
            Vector3 b = DeskCorner(deskMaxXZ.x, deskMinXZ.y);
            Vector3 c = DeskCorner(deskMaxXZ.x, deskMaxXZ.y);
            Vector3 d = DeskCorner(deskMinXZ.x, deskMaxXZ.y);
            Gizmos.DrawLine(a, b); Gizmos.DrawLine(b, c);
            Gizmos.DrawLine(c, d); Gizmos.DrawLine(d, a);
        }

        if (!_ready || upperArmBone == null) return;

        Vector3 shoulder = upperArmBone.position;
        float aim = AimHeight;

        // Reach envelope and inner dead zone, sliced at the aim height. Both are derived from the LIVE
        // limits, so they move as soon as elbowMaxBend / reachSafety are retuned in play mode.
        float dMax = (_l1 + _l2) * reachSafety;
        float betaMin = 180f - elbowMaxBend;
        float dMin = Mathf.Sqrt(Mathf.Max(0f,
                        _l1 * _l1 + _l2 * _l2 - 2f * _l1 * _l2 * Mathf.Cos(betaMin * Mathf.Deg2Rad)));
        float dy = aim - shoulder.y;
        Vector3 centre = new Vector3(shoulder.x, aim, shoulder.z);

        Gizmos.color = gizmoReachColor;
        DrawFlatCircle(centre, Mathf.Sqrt(Mathf.Max(0f, dMax * dMax - dy * dy)), 64);
        DrawFlatCircle(centre, Mathf.Sqrt(Mathf.Max(0f, dMin * dMin - dy * dy)), 32);

        if (!_hasTarget) return;

        // The tuning triple: raw cursor point -> conditioned goal -> where the fingertip actually is.
        // A visible gap on the first link is the workspace clamp; a visible gap on the second is solver
        // residual, and on this rig the second gap should always be zero length.
        Vector3 tip = TipPosition;

        Gizmos.color = gizmoCursorColor;
        Gizmos.DrawWireCube(_cursorPoint, new Vector3(0.026f, 0.001f, 0.026f));
        Gizmos.DrawLine(_cursorPoint, _cursorPoint + Vector3.up * 0.06f);
        Gizmos.DrawLine(_cursorPoint, _goalPoint);

        Gizmos.color = gizmoGoalColor;
        Gizmos.DrawWireSphere(_goalPoint, 0.020f);
        Gizmos.DrawLine(_goalPoint + Vector3.up * 0.045f, _goalPoint - Vector3.up * 0.045f);
        Gizmos.DrawLine(_goalPoint, tip);
        Gizmos.DrawWireSphere(tip, 0.010f);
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
