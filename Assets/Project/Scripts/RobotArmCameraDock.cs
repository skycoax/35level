// =====================================================================================================
//  RobotArmCameraDock.cs
//  Press F: the arm reaches up and offers a socket, the camera flies onto it, and control switches to
//  TURRET mode (mouse delta aims the arm, first-person style). Press F again to reverse it.
//
//  THE TRANSITION IS AN ANIMATION CLIP, NOT A LERP
//  Docking and undocking are driven by two AnimationClip assets played through a manually-ticked
//  PlayableGraph. Every curve in them binds to a component on THIS GameObject, so the relative path is
//  "" and one clip reaches the arm and the camera at once even though the bones live under the arm
//  root and the camera lives under Lab. See RobotArmDockChoreography, which bakes the clips off the
//  live rig and documents the beats. The clips are ordinary assets: open one in the Animation window
//  with this GameObject selected and push the curves around.
//
//      RobotArmCursorIK.animYawDeg / animShoulderDeg / animBendDeg   the arm, in solver degrees
//      RobotArmGripper.animJaw01                                     the jaw, 0 open .. 1 shut
//      animCamBlend                                                  0 = camera home, 1 = on the socket
//      animCamOffset / animCamTilt                                   arc and jolt on top of the blend
//
//  WHY animCamBlend RATHER THAN A BAKED CAMERA PATH
//  Both ends of the flight are runtime measurements: the camera's parking spot, and a socket that
//  rides a bone and moves as the clip poses the arm. Blending between the two LIVE poses each frame
//  makes both ends exact by construction - retune socketUp or move the camera and the clip still lands
//  cleanly - and lets the camera chase a socket that is itself still moving, which is where most of
//  the weight in the move comes from. Values outside 0..1 extrapolate, which is the plunge and recoil.
//
//  ENTERING FROM AN ARBITRARY POSE
//  When F is pressed the arm is wherever the cursor left it, and the clip's first frame is not. For
//  entryBlend seconds the clip's output is smoothstep-blended out of the pose captured at that
//  moment, so there is no click on entry and the asset stays a normal, hand-editable clip rather than
//  something rebuilt from the live pose every time.
//
//  WHO OWNS THE RIG, AND WHEN
//  RobotArmCursorIK writes the three arm joints in LateUpdate and RobotArmGripper writes the jaw, so
//  a clip that merely played would be overwritten the same frame. Both are stood down explicitly:
//  ik.animOverride makes the IK write the clip's angles instead of the solver's, gripper.suspended
//  parks the grip state machine (without releasing anything it is holding - the anchor keeps running),
//  and gripper.animJawOverride hands the jaw to the clip. All three are handed back with the servos
//  re-seeded from the live pose, so control returning cannot step the arm.
//
//  EXECUTION ORDER  [DefaultExecutionOrder(50)] - after the IK (0), BEFORE the gripper (100).
//      Update()     : input, clip time, graph evaluation, turret aim. Ahead of the gripper on purpose:
//                     while docked this component feeds the gripper its cursor instead of fighting it
//                     for the IK, and running after it would make every look a frame stale. Both are
//                     Updates, so everything either writes still lands before the IK's LateUpdate.
//      LateUpdate() : the camera pose. After the IK's LateUpdate has posed the arm, which is what the
//                     socket rides; placing the camera any earlier lags it by a frame, and on a
//                     first-person view that reads as a stutter. Nothing later moves a bone - the
//                     gripper's LateUpdate writes only the jaw and the carry anchor.
// =====================================================================================================

using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.InputSystem;
using UnityEngine.Playables;

[DisallowMultipleComponent]
[AddComponentMenu("Robot Arm/Robot Arm Camera Dock")]
[DefaultExecutionOrder(50)]
public class RobotArmCameraDock : MonoBehaviour
{
    public enum DockState { Undocked = 0, Docking = 1, Docked = 2, Undocking = 3 }

    // ------------------------------------------------------------------------------------ references
    [Header("References (auto-resolved in Reset / Awake)")]
    [Tooltip("Leave empty to use Camera.main. This camera is what flies onto the arm.")]
    public Camera dockCamera;
    [Tooltip("The IK driver. Auto-found on this GameObject.")]
    public RobotArmCursorIK ik;
    [Tooltip("The gripper, if present. Its state machine is suspended while a clip is driving.")]
    public RobotArmGripper gripper;

    [Header("Bones (auto-resolved by name)")]
    public Transform wristBone;
    public Transform fingerTipA;
    public Transform fingerTipB;
    public string wristBoneName = "wrist";
    public string fingerTipAName = "flo_2";
    public string fingerTipBName = "fup_2";

    // ------------------------------------------------------------------------------------- socket
    [Header("Camera socket (offsets are fractions of the wrist->fingertip length, so they rescale)")]
    [Tooltip("How far BEHIND the wrist the camera sits. Negative moves it forward past the gripper.")]
    public float socketBack = 0.25f;
    [Tooltip("How far ABOVE the wrist the camera sits.")]
    public float socketUp = 0.55f;
    [Tooltip("Where the fingertips sit vertically in frame while docked: 0 is the bottom edge, 1 the " +
             "top. The aim is solved for this every frame, so the hand stays put in the shot at every " +
             "arm pose AND at any mount position - move the camera with socketBack / socketUp and the " +
             "framing follows instead of losing the gripper off an edge. Around 0.3 puts the jaws in " +
             "the lower third with what they are about to pick up just above them.")]
    [Range(0.05f, 0.7f)] public float socketHandScreenY = 0.30f;
    [Tooltip("Extra tilt on top of that, degrees. Positive looks further down.")]
    public float socketPitch = 0f;
    [Tooltip("Draw the socket and the reach target as gizmos.")]
    public bool drawGizmos = true;

    // -------------------------------------------------------------------------------------- input
    [Header("Input")]
    [Tooltip("Key that docks and undocks.")]
    public Key toggleKey = Key.F;

    // ------------------------------------------------------------------------------------ transition
    [Header("Docking clips")]
    [Tooltip("Plays on F while undocked. Bake it with Tools > Robot Arm > Bake Dock Animation Clips. " +
             "If empty, an equivalent clip is built in memory at Awake - playable, but not editable.")]
    public AnimationClip enterClip;
    [Tooltip("Plays on F while docked.")]
    public AnimationClip exitClip;
    [Tooltip("Playback rate. 1 is the authored timing; raise it to make the whole move snappier.")]
    [Range(0.25f, 3f)] public float clipSpeed = 1f;
    [Tooltip("Seconds spent blending out of the pose the arm was in when F was pressed. The clip's " +
             "first frame is a fixed authored pose and the live one is not, so without this the " +
             "transition starts with a click. Too long and the clip's anticipation is smeared away.")]
    [Range(0f, 0.5f)] public float entryBlend = 0.12f;
    [Tooltip("Seconds at the END of the undock spent easing the arm onto the pose the cursor is " +
             "already asking for. The IK's smoothing is set to near zero on this rig, so without " +
             "this the last frame of the clip teleports the arm to wherever the mouse happens to be.")]
    [Range(0f, 0.6f)] public float exitBlend = 0.18f;

    [Header("Choreography (read by the clip baker, not at runtime)")]
    [Tooltip("How far round towards the camera the arm turns to present the socket, as a fraction of " +
             "the full bearing. The camera sits 112 deg off the rest bearing against a 100 deg swivel " +
             "limit, so going all the way is both impossible and a long unwind afterwards.")]
    [Range(0f, 1f)] public float presentYawFraction = 0.45f;
    [Tooltip("Elevation of the presentation pose, degrees. The arm is extended to its full reach here, " +
             "so this is the angle it strains at while the camera covers the last stretch itself.")]
    [Range(0f, 80f)] public float presentElevation = 44f;
    [Tooltip("Extra elbow fold in the wind-up before the thrust, degrees. The wind-up pulls the hand " +
             "IN rather than dropping it: when F is pressed the fingertips are usually a centimetre " +
             "off the tabletop, so a downward dip would go straight through it.")]
    [Range(0f, 30f)] public float coilFoldDeg = 12f;
    [Tooltip("How far the arm gives when the camera lands on it, degrees.")]
    [Range(0f, 25f)] public float catchGiveDeg = 6.5f;
    [Tooltip("Fingertip clearance above the desk that the DOCKED pose is solved with, in metres.\n\n" +
             "RobotArmGripper drives ik.tipClearance while it hunts props - it was sitting at 0.142 " +
             "here, not the IK's authored 0.012 - and the solver's tabletop guard reads that value as " +
             "its floor. So without pinning it the docked pose depends on what the gripper happened to " +
             "be doing when F was pressed, which put a 130 mm step in the arm on the hand-over frame. " +
             "The bake solves against this and the runtime borrows it for the whole sequence, so the " +
             "two cannot disagree. " +
             "It also sets how high the docked view sits, because the whole hand rides on it: at the " +
             "IK's authored 0.012 the fingers lie on the tabletop and the view is buried in it. The " +
             "default matches RobotArmGripper.hoverClearance, which is the height the turret framing " +
             "was tuned at before this was pinned at all.")]
    [Range(0f, 0.2f)] public float dockedTipClearance = 0.140f;
    [Tooltip("Clearance above the tabletop that every baked key is guaranteed to keep the fingertip " +
             "at, in metres. A clip bypasses the solver's own tabletop guard on purpose - an authored " +
             "curve is an instruction, not a suggestion - so the guard is applied at bake time instead, " +
             "where it lands in the curve and is visible rather than being a silent runtime fudge. " +
             "Keep it BELOW the IK's tipClearance (0.012): the docked pose is solved to sit exactly " +
             "there, and a taller floor here would lift it off the pose the turret starts from.")]
    [Range(0f, 0.05f)] public float clipFloorClearance = 0.008f;

    // ------------------------------------------------------------------ animated by the clips
    // Serialised so the animation system can bind to them; not meant to be set by hand. animCamBlend
    // interpolates the camera between its parking pose and the socket, and is deliberately NOT
    // clamped: past 1 the camera plunges through the socket and settles back onto it.
    [Header("Animated camera (driven by the clips - see RobotArmDockChoreography)")]
    [Tooltip("0 = camera at its parking pose, 1 = camera on the socket. Extrapolates outside 0..1.")]
    public float animCamBlend;
    [Tooltip("Offset added after the blend, in metres, in the arm root's yawed frame. The arc.")]
    public Vector3 animCamOffset;
    [Tooltip("Tilt added after the blend, in degrees, in the camera's own frame. The bank and the jolt.")]
    public Vector3 animCamTilt;

    // -------------------------------------------------------------------------------------- turret
    [Header("Turret control (while docked)")]
    [Tooltip("Degrees of arm swing per pixel of mouse movement.")]
    public float mouseSensitivity = 0.22f;
    [Tooltip("Invert vertical aim.")]
    public bool invertY = false;
    [Tooltip("Swivel range, degrees, measured from the arm's rest bearing.")]
    public float turretYawMin = -100f;
    public float turretYawMax = 100f;
    [Tooltip("Elevation range, degrees. 0 is level with the shoulder, negative looks down at the desk.")]
    public float turretPitchMin = -55f;
    public float turretPitchMax = 40f;
    [Tooltip("Elevation the DOCKED POSE is baked at. The turret then starts from wherever the clip " +
             "actually left the arm, so retuning this only matters after a re-bake.")]
    public float turretStartPitch = -30f;
    [Tooltip("Nearest the turret can pull the hand in, as a fraction of full reach. Below about 0.36 " +
             "the arm hits its own folding limit and stops responding.")]
    [Range(0.3f, 0.8f)] public float turretNearReach = 0.38f;
    [Tooltip("Furthest the turret can push the hand out, as a fraction of full reach.")]
    [Range(0.5f, 1f)] public float turretFarReach = 0.97f;
    [Tooltip("Lock and hide the OS cursor while docked, like a first-person view.")]
    public bool lockCursorWhileDocked = true;

    // ------------------------------------------------------------------------------------ lifecycle
    [Header("Lifecycle")]
    [Tooltip("Undock and put the camera back where it was when this component is disabled.")]
    public bool restoreCameraOnDisable = true;
    public bool logStateChanges = true;

    // ==================================================================================== internals
    Transform _aimTarget;           // runtime scene-root object fed to the gripper / the IK
    Transform _camXf;

    // the camera's home, captured the first time we dock
    Transform _camOriginalParent;
    Vector3 _camHomeLocalPos;
    Quaternion _camHomeLocalRot;
    bool _homeCaptured;

    // what we borrowed from the other components, so it can be handed back exactly
    Transform _prevTargetOverride;
    bool _prevGripperDriveArm;
    bool _prevClampToDeskBounds;
    float _prevTipClearance;
    bool _borrowed;

    DockState _state = DockState.Undocked;

    // clip playback
    Animator _animator;
    PlayableGraph _graph;
    AnimationPlayableOutput _output;
    AnimationClipPlayable _clip;
    float _clipTime, _clipLength;
    AnimationClip _runtimeEnter, _runtimeExit;      // built in memory only if no asset was assigned

    // the pose the transition is blending out of
    Vector3 _entryArm;
    float _entryJaw, _entryCamBlend;
    Vector3 _entryCamOffset, _entryCamTilt;

    float _turretYaw, _turretPitch;
    float _restBearing;             // world bearing of the arm's rest forward, degrees
    Transform _shoulder;
    bool _warned;

    public DockState State { get { return _state; } }
    public bool IsDocked { get { return _state == DockState.Docked; } }
    bool InTransition { get { return _state == DockState.Docking || _state == DockState.Undocking; } }

    // ======================================================================================== setup
    void Reset()
    {
        AutoResolve();
        if (dockCamera == null) dockCamera = Camera.main;
    }

    void OnValidate()
    {
        AutoResolve();
        if (turretYawMax < turretYawMin) turretYawMax = turretYawMin;
        if (turretPitchMax < turretPitchMin) turretPitchMax = turretPitchMin;
        turretStartPitch = Mathf.Clamp(turretStartPitch, turretPitchMin, turretPitchMax);
    }

    void AutoResolve()
    {
        if (ik == null) ik = GetComponent<RobotArmCursorIK>();
        if (gripper == null) gripper = GetComponent<RobotArmGripper>();
        if (wristBone == null) wristBone = FindDeep(transform, wristBoneName);
        if (fingerTipA == null) fingerTipA = FindDeep(transform, fingerTipAName);
        if (fingerTipB == null) fingerTipB = FindDeep(transform, fingerTipBName);
    }

    static Transform FindDeep(Transform root, string boneName)
    {
        if (root == null || string.IsNullOrEmpty(boneName)) return null;
        if (string.Equals(root.name, boneName, System.StringComparison.OrdinalIgnoreCase)) return root;
        int n = root.childCount;
        for (int i = 0; i < n; i++)
        {
            Transform f = FindDeep(root.GetChild(i), boneName);
            if (f != null) return f;
        }
        return null;
    }

    void Awake()
    {
        AutoResolve();
        if (dockCamera == null) dockCamera = Camera.main;

        if (ik == null || wristBone == null || fingerTipA == null || fingerTipB == null)
        {
            Debug.LogError("[RobotArmCameraDock] Missing RobotArmCursorIK or the '" + wristBoneName +
                           "' / '" + fingerTipAName + "' / '" + fingerTipBName + "' bones. Disabled on '" +
                           name + "'.", this);
            enabled = false;
            return;
        }
        if (dockCamera == null)
        {
            Debug.LogError("[RobotArmCameraDock] No camera to dock - assign dockCamera or tag one " +
                           "MainCamera. Disabled on '" + name + "'.", this);
            enabled = false;
            return;
        }
        _camXf = dockCamera.transform;

        // The scene's AnimatorController exists purely so the Animation window can edit these clips.
        // Left live it would play its default state from frame one and drive the very properties this
        // component's own graph drives, so it is silenced for the whole session here - before anything
        // has had a chance to sample it.
        var authored = GetComponent<Animator>();
        if (authored != null) authored.runtimeAnimatorController = null;

        _shoulder = FindDeep(transform, "upperarm");
        if (_shoulder == null) _shoulder = wristBone;

        // The camera's home has to be known BEFORE the first dock now, because the clip baker measures
        // the presentation bearing from it and because animCamBlend interpolates out of it.
        CaptureCameraHome();

        // No parented socket object. The socket pose is a function of the live arm pose - see
        // ComputeSocketWorld - and baking it into a child of the wrist would freeze both the world-up
        // reference and the look-at, which are the two things that keep the docked view usable.
        //
        // The camera therefore stays under its own parent the whole time and this component writes its
        // world pose every LateUpdate. That also disposes of the bone scale riding along with it.

        // The aim target lives at scene root with identity scale: the arm root is non-uniformly placed
        // and scaled, and a child of it would inherit that scale into the target's own transform.
        Vector3 tip = TipMid();
        var at = new GameObject("CameraDock_AimTarget");
        _aimTarget = at.transform;
        _aimTarget.position = tip;

        // Rest bearing and rest reach: the direction and the distance the arm points at when it is
        // sitting on its authored pose. Turret yaw is measured off the bearing and the turret's aim is
        // placed at a fraction of the reach, so BOTH have to be the rest-pose values and not whatever
        // the arm happens to be doing when this wakes up - and both have to match what the clip baker
        // measured, or the docked pose the clip lands on is not the pose the turret then holds.
        Vector3 restAngles = ik.RestAnglesDeg;
        Vector3 restTip = ik.IsReady ? ik.TipForPose(restAngles.x, restAngles.y, restAngles.z) : tip;
        Vector3 flat = restTip - _shoulder.position; flat.y = 0f;
        _restBearing = flat.sqrMagnitude > 1e-8f ? Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg : 0f;

        // A missing clip must not brick the F key, so an equivalent pair is built in memory. It plays
        // identically and is not an asset, so it cannot be edited or kept - hence the warning.
        if (enterClip == null || exitClip == null)
        {
            string problem;
            if (RobotArmDockChoreography.BuildRuntimeClips(this, out _runtimeEnter, out _runtimeExit, out problem))
            {
                Debug.LogWarning("[RobotArmCameraDock] No dock clip assigned, so a throwaway pair was " +
                                 "built in memory. Run Tools > Robot Arm > Bake Dock Animation Clips to " +
                                 "get editable assets.", this);
            }
            else
            {
                Debug.LogError("[RobotArmCameraDock] No dock clip assigned and none could be built (" +
                               problem + "). Disabled on '" + name + "'.", this);
                enabled = false;
            }
        }
    }

    void CaptureCameraHome()
    {
        if (_homeCaptured || _camXf == null) return;
        _camOriginalParent = _camXf.parent;
        _camHomeLocalPos = _camXf.localPosition;
        _camHomeLocalRot = _camXf.localRotation;
        _homeCaptured = true;
    }

    /// <summary>
    /// Where the mounted camera sits and what it looks at, for the arm's CURRENT pose. Recomputed
    /// every frame rather than baked into a parented transform, because both halves of it depend on
    /// the pose: the offsets are fractions of the wrist-&gt;fingertip length (so the rig can be
    /// rescaled) and the up axis is referenced to WORLD up (so the view never rolls).
    ///
    /// The camera AIMS AT THE HAND - at a point a little past the fingertips along the reach - rather
    /// than staring along the wrist. Staring along the wrist is what a bolted-on camera does, and it
    /// looks fine until the arm extends: the wrist flattens out, the view swings up into the room and
    /// the gripper leaves the frame entirely. Which is unusable, because the whole point of being
    /// docked is to grab things with the hand you are riding. Aiming at the hand keeps the jaws and
    /// whatever is under them framed at every pose, and the socket still rides the wrist, so all the
    /// motion and shake of the arm is still there.
    /// </summary>
    public bool ComputeSocketWorld(out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero; rot = Quaternion.identity;
        if (wristBone == null) return false;

        Vector3 tip = TipMid();
        Vector3 fwd = tip - wristBone.position;
        float d = fwd.magnitude;
        if (d < 1e-5f) { fwd = wristBone.up; d = 0.05f; } else fwd /= d;

        Vector3 up = Vector3.up - fwd * Vector3.Dot(Vector3.up, fwd);   // world up, made perpendicular
        if (up.sqrMagnitude < 1e-6f) up = wristBone.right;
        up.Normalize();

        pos = wristBone.position - fwd * (socketBack * d) + up * (socketUp * d);

        // Aim at the fingertips, then tilt UP by exactly enough to drop them to socketHandScreenY.
        // Solving the tilt from the field of view rather than leaving it as a hand-dialled angle is
        // what makes the framing hold: the camera-to-hand distance changes with every pose and with
        // every socketBack, and a fixed angle that frames the hand at one of those loses it at the
        // next. Positive lift = the optical axis sits above the hand = the hand sits low in frame.
        Vector3 look = tip - pos;
        if (look.sqrMagnitude < 1e-8f) look = fwd;

        // Half the frame height at unit distance, taken from the projection matrix rather than from
        // fieldOfView: m11 is 1/tan(vfov/2) whatever the camera is doing with physical properties,
        // sensor size or gate fit, so this stays correct if any of those are turned on later.
        float halfExtent = 0.5f;
        if (dockCamera != null)
        {
            float m11 = dockCamera.projectionMatrix.m11;
            if (Mathf.Abs(m11) > 1e-4f) halfExtent = 1f / Mathf.Abs(m11);
        }
        float lift = Mathf.Atan((0.5f - Mathf.Clamp01(socketHandScreenY)) * 2f * halfExtent) * Mathf.Rad2Deg;

        rot = Quaternion.LookRotation(look.normalized, Vector3.up)
            * Quaternion.Euler(socketPitch - lift, 0f, 0f);
        return true;
    }

    /// <summary>
    /// Fingertip position for the arm's CURRENT pose.
    ///
    /// Taken from the IK's kinematics, not from the finger bones, and the difference is not cosmetic.
    /// RobotArmGripper calibrates its jaw by rotating those bones and measuring, and its Awake runs at
    /// execution order 100 - BEFORE this component's 200. Reading the bones here can therefore measure
    /// whatever pose the calibration probe left them in rather than the rest pose. That moved _reach
    /// by 7 cm, which moved the turret's aim radius, which put a 130 mm step in the arm on the frame
    /// docking handed over. The IK's analytic tip is rigid in forearm space and blind to the fingers,
    /// so it is the same number before and after any calibration - and it is exactly the number the
    /// clip baker measured against.
    /// </summary>
    Vector3 TipMid()
    {
        if (ik != null && ik.IsReady)
        {
            Vector3 pose = ik.ReadPoseFromBones();
            return ik.TipForPose(pose.x, pose.y, pose.z);
        }
        if (fingerTipA != null && fingerTipB != null) return (fingerTipA.position + fingerTipB.position) * 0.5f;
        if (fingerTipA != null) return fingerTipA.position;
        if (fingerTipB != null) return fingerTipB.position;
        return wristBone != null ? wristBone.position : transform.position;
    }

    /// <summary>The camera's parking pose in world space. False before it has ever been captured.</summary>
    public bool TryGetCameraHome(out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero; rot = Quaternion.identity;
        if (!_homeCaptured) return false;
        if (_camOriginalParent != null)
        {
            pos = _camOriginalParent.TransformPoint(_camHomeLocalPos);
            rot = _camOriginalParent.rotation * _camHomeLocalRot;
        }
        else { pos = _camHomeLocalPos; rot = _camHomeLocalRot; }
        return true;
    }

    void OnDisable()
    {
        if (restoreCameraOnDisable && _state != DockState.Undocked) ReleaseCameraHome();
        HandBack();
        SetCursorLock(false);
        _state = DockState.Undocked;
        DestroyGraph();
    }

    void OnDestroy()
    {
        DestroyGraph();
        if (_aimTarget != null) Destroy(_aimTarget.gameObject);
        if (_runtimeEnter != null) Destroy(_runtimeEnter);
        if (_runtimeExit != null) Destroy(_runtimeExit);
    }

    // ===================================================================================== main loop
    void Update()
    {
        if (ik == null || _camXf == null) return;

        var kb = GamePause.IsPaused ? null : Keyboard.current;
        if (kb != null && kb[toggleKey].wasPressedThisFrame) { Toggle(); return; }

        switch (_state)
        {
            case DockState.Docking:
                if (StepClip()) FinishDocking();
                break;

            case DockState.Docked:
                StepTurret();
                break;

            case DockState.Undocking:
                if (StepClip()) FinishUndocking();
                break;
        }
    }

    /// <summary>
    /// Exactly what the toggle key does, reversing whichever transition is in flight. Public so this
    /// can be driven from a cutscene, a UI button or a test without synthesising a key press.
    /// </summary>
    public void Toggle()
    {
        if (_state == DockState.Docked || _state == DockState.Docking) BeginUndocking();
        else BeginDocking();
    }

    // The camera is placed HERE and nowhere else: the socket is a child of a bone, and the bones are
    // not posed until the IK's LateUpdate. Placing the camera in Update would show it chasing the arm
    // one frame behind, which on a first-person view reads as a stutter rather than as lag.
    void LateUpdate()
    {
        // Docked as well as mid-transition: with animCamBlend parked at 1 this simply plants the
        // camera on the live socket, which is what keeps the view aimed at the hand as the arm moves.
        if (InTransition || _state == DockState.Docked) ApplyAnimatedCameraPose();
    }

    /// <summary>
    /// Camera pose from the animated blend: interpolate its parking pose towards the live socket, then
    /// add the authored arc and tilt. Public because the edit-mode preview drives it the same way.
    /// </summary>
    public void ApplyAnimatedCameraPose()
    {
        if (_camXf == null) return;

        Vector3 homePos; Quaternion homeRot;
        if (!TryGetCameraHome(out homePos, out homeRot)) return;

        Vector3 sockPos; Quaternion sockRot;
        if (!ComputeSocketWorld(out sockPos, out sockRot)) return;

        // Unclamped on purpose. The clips key past 1 at the catch and below 0 at the wind-up, and
        // clamping here would quietly flatten both of those beats.
        Vector3 p = Vector3.LerpUnclamped(homePos, sockPos, animCamBlend);
        Quaternion q = Quaternion.SlerpUnclamped(homeRot, sockRot, animCamBlend);

        // The offset frame is the arm root's rotation, not world axes: re-place the arm at a different
        // bearing and the arc still bows the same way relative to the move.
        p += transform.rotation * animCamOffset;
        q *= Quaternion.Euler(animCamTilt);

        _camXf.SetPositionAndRotation(p, q);
    }

    // ============================================================================== clip playback
    void EnsureGraph()
    {
        if (_graph.IsValid()) return;

        _animator = GetComponent<Animator>();
        if (_animator == null) _animator = gameObject.AddComponent<Animator>();
        // The controller exists only so the Animation window has something to edit the clips through.
        // Leaving it live at runtime would have the state machine writing the same properties this
        // graph writes, and the two would fight for the arm.
        _animator.runtimeAnimatorController = null;
        _animator.applyRootMotion = false;
        _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        _graph = PlayableGraph.Create("RobotArmDock:" + name);
        // Manual, and evaluated from Update(). The point is to control exactly WHEN the curves land:
        // Unity's own animation pass runs between Update and LateUpdate, which would be fine for the
        // IK but leaves no single place to apply the entry blend on top of the clip's output.
        _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        _output = AnimationPlayableOutput.Create(_graph, "dock", _animator);
        _graph.Play();
    }

    void DestroyGraph()
    {
        if (_clip.IsValid()) _clip.Destroy();
        if (_graph.IsValid()) _graph.Destroy();
        _clip = default(AnimationClipPlayable);
        _graph = default(PlayableGraph);
    }

    bool PlayClip(AnimationClip clip)
    {
        if (clip == null) return false;
        EnsureGraph();

        if (_clip.IsValid())
        {
            _output.SetSourcePlayable(Playable.Null);
            _clip.Destroy();
        }
        _clip = AnimationClipPlayable.Create(_graph, clip);
        _clip.SetApplyFootIK(false);
        // Evaluate(0) advances nothing, and SetTime pins the instant before every evaluation, so the
        // play state is irrelevant to where it samples - Play() simply avoids relying on a paused
        // playable still being evaluated.
        _clip.Play();
        _output.SetSourcePlayable(_clip);

        _clipTime = 0f;
        _clipLength = Mathf.Max(1e-3f, clip.length);
        return true;
    }

    /// <summary>Advances and samples the clip, then blends its output out of the entry pose.
    /// Returns true on the frame the clip reaches its end.</summary>
    bool StepClip()
    {
        if (!_clip.IsValid()) return true;

        _clipTime += Time.deltaTime * Mathf.Max(0.01f, clipSpeed);
        bool done = _clipTime >= _clipLength;

        _clip.SetTime(Mathf.Min(_clipTime, _clipLength));
        _graph.Evaluate(0f);                 // writes every bound property for this instant

        // ---- entry blend -----------------------------------------------------------------------
        // The clip's first frame is an authored pose; the arm was wherever the cursor left it. Blend
        // the clip OUT of that captured pose rather than rebuilding the clip from it, so the asset
        // stays a plain editable clip. Smoothstep, so neither end of the window has a corner in it.
        float w = (entryBlend > 1e-4f) ? Mathf.Clamp01(_clipTime / entryBlend) : 1f;
        if (w < 1f)
        {
            w = w * w * (3f - 2f * w);
            ik.animYawDeg = Mathf.Lerp(_entryArm.x, ik.animYawDeg, w);
            ik.animShoulderDeg = Mathf.Lerp(_entryArm.y, ik.animShoulderDeg, w);
            ik.animBendDeg = Mathf.Lerp(_entryArm.z, ik.animBendDeg, w);
            if (gripper != null && gripper.animJawOverride)
                gripper.animJaw01 = Mathf.Lerp(_entryJaw, gripper.animJaw01, w);
            animCamBlend = Mathf.Lerp(_entryCamBlend, animCamBlend, w);
            animCamOffset = Vector3.Lerp(_entryCamOffset, animCamOffset, w);
            animCamTilt = Vector3.Lerp(_entryCamTilt, animCamTilt, w);
        }

        // ---- exit blend ----------------------------------------------------------------------
        // Mirror image of the above, at the far end of the undock: ease the arm onto the pose the
        // cursor is already asking for so HandBack() has nothing left to catch up on.
        if (_state == DockState.Undocking && exitBlend > 1e-4f && ik.followCursor)
        {
            float u = Mathf.Clamp01((_clipTime - (_clipLength - exitBlend)) / exitBlend);
            Vector3 live;
            if (u > 0f && ik.TrySolvePose(ik.CursorTarget, out live))
            {
                u = u * u * (3f - 2f * u);
                ik.animYawDeg = Mathf.Lerp(ik.animYawDeg, live.x, u);
                ik.animShoulderDeg = Mathf.Lerp(ik.animShoulderDeg, live.y, u);
                ik.animBendDeg = Mathf.Lerp(ik.animBendDeg, live.z, u);
            }
        }

        return done;
    }

    /// <summary>Snapshots what the transition has to blend out of, so entry cannot click.</summary>
    void CaptureEntryPose()
    {
        _entryArm = ik.ReadPoseFromBones();
        _entryJaw = (gripper != null) ? gripper.animJaw01 : 0f;
        _entryCamBlend = animCamBlend;
        _entryCamOffset = animCamOffset;
        _entryCamTilt = animCamTilt;

        // The IK reads these in ITS LateUpdate, which happens on the very frame F was pressed - before
        // StepClip has ever run. Seeding them with the captured pose makes that frame a no-op instead
        // of a snap onto whatever the last clip left behind.
        ik.animYawDeg = _entryArm.x;
        ik.animShoulderDeg = _entryArm.y;
        ik.animBendDeg = _entryArm.z;
    }

    // ====================================================================================== docking
    void BeginDocking()
    {
        CaptureCameraHome();

        // A fresh dock starts with the camera exactly on its parking pose, so pin the blend there
        // before capturing. Reversing out of an undock keeps whatever the flight was mid-way through.
        if (_state == DockState.Undocked)
        {
            animCamBlend = 0f;
            animCamOffset = Vector3.zero;
            animCamTilt = Vector3.zero;
        }

        Borrow();
        SuspendDrivers(true);
        CaptureEntryPose();

        if (!PlayClip(enterClip != null ? enterClip : _runtimeEnter))
        {
            Debug.LogError("[RobotArmCameraDock] No enter clip to play; staying undocked.", this);
            SuspendDrivers(false);
            HandBack();
            return;
        }
        SetState(DockState.Docking);
    }

    void FinishDocking()
    {
        // Park the blend at the socket end. Nothing is reparented - LateUpdate keeps writing the
        // camera's world pose from the live socket for as long as it is docked.
        animCamBlend = 1f;
        animCamOffset = Vector3.zero;
        animCamTilt = Vector3.zero;

        // The turret picks up from the pose the CLIP left the arm in, not from turretStartPitch. The
        // baked docked pose is solved from turretStartPitch already, so the two agree - and if the
        // solver's tabletop guard moved that pose, this follows it instead of snapping off it.
        SeedTurretFromPose();

        // Desk clamping comes back ON here. It was off for the flight, which goes far above the desk,
        // but the turret now aims AT the desk - so the clamp is what stops the arm being pointed off
        // the edge of the table.
        if (_borrowed) ik.clampToDeskBounds = _prevClampToDeskBounds;

        // The arm goes back to the solver, and the gripper goes back to work: while docked it is a
        // first-person hand, so it keeps its whole grab state machine and its jaw. The turret only
        // tells it WHERE to hover - see WriteTurretAim.
        ik.animOverride = false;
        ik.AdoptPoseFromBones();
        if (gripper != null)
        {
            gripper.suspended = false;
            gripper.ResyncToRig();        // reads animJaw01, so clear the override AFTER it
            gripper.animJawOverride = false;
            gripper.driveArm = _prevGripperDriveArm;
        }
        WriteTurretAim();

        SetCursorLock(true);
        SetState(DockState.Docked);
    }

    /// <summary>
    /// Picks the turret angles that reproduce the pose the clip just finished on, so the hand-over
    /// does not step the arm. Both are exact inverses of TurretAimPoint: yaw is the fingertip's
    /// bearing off the rest bearing, pitch is wherever its horizontal distance falls in the near..far
    /// span. That works for a hand-edited final key just as well as for the baked one.
    /// </summary>
    void SeedTurretFromPose()
    {
        Vector3 d = TipMid() - _shoulder.position;
        Vector3 flat = new Vector3(d.x, 0f, d.z);

        _turretYaw = Mathf.Clamp(flat.sqrMagnitude > 1e-8f
                   ? Mathf.DeltaAngle(_restBearing, Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg)
                   : 0f, turretYawMin, turretYawMax);

        float span = (ik != null && ik.IsReady) ? ik.MaxChord : 1f;
        float u = Mathf.InverseLerp(turretNearReach * span, turretFarReach * span, flat.magnitude);
        _turretPitch = Mathf.Clamp(Mathf.Lerp(turretPitchMin, turretPitchMax, u),
                                   turretPitchMin, turretPitchMax);
    }

    // ======================================================================================= turret
    void StepTurret()
    {
        // Ahead of the device read: a null mouse warns here, and a pause is not a missing mouse.
        if (GamePause.IsPaused) return;

        var mouse = Mouse.current;
        if (mouse != null)
        {
            Vector2 d = mouse.delta.ReadValue();
            if (Finite(d.x) && Finite(d.y))
            {
                _turretYaw += d.x * mouseSensitivity;
                // Mouse UP looks further out, which is the standard first-person convention. The old
                // sign here did the opposite - pushing the mouse away pulled the hand in.
                _turretPitch += (invertY ? -d.y : d.y) * mouseSensitivity;
            }
        }
        else if (!_warned)
        {
            _warned = true;
            Debug.LogWarning("[RobotArmCameraDock] No mouse device; the turret will hold its aim.", this);
        }

        _turretYaw = Mathf.Clamp(_turretYaw, turretYawMin, turretYawMax);
        _turretPitch = Mathf.Clamp(_turretPitch, turretPitchMin, turretPitchMax);

        WriteTurretAim();
    }

    /// <summary>Turret look angles, degrees, measured off the arm's rest bearing.</summary>
    public Vector2 TurretAngles { get { return new Vector2(_turretYaw, _turretPitch); } }

    /// <summary>
    /// Publishes the turret's aim. Called on the frame docking completes as well as every turret
    /// frame: the IK's LateUpdate runs after this Update, and letting it solve towards a target left
    /// over from before the dock would step the arm once, hard, on the hand-over frame.
    ///
    /// While a gripper is present the aim is handed to IT rather than to the IK, as the desk spot its
    /// cursor would otherwise have come from. That is the whole trick behind grabbing while docked:
    /// the grip state machine keeps every one of its states, its descent, its jaw and its carry
    /// height, and only where to point comes from the mouse instead of from a screen ray.
    /// </summary>
    void WriteTurretAim()
    {
        _aimTarget.position = TurretAimPoint(_turretYaw, _turretPitch);

        if (gripper != null && gripper.isActiveAndEnabled && !gripper.suspended)
        {
            gripper.cursorOverride = _aimTarget;    // the gripper writes ik.targetOverride itself
            return;
        }
        ik.targetOverride = _aimTarget;
    }

    /// <summary>
    /// Where the turret is pointing, as a point ON THE DESK.
    ///
    /// Yaw is a bearing and pitch is a REACH - looking up pushes the hand away, looking down pulls it
    /// in - and the point always sits at the working height. Aiming at a sphere around the shoulder
    /// (what this used to do) reads badly on this rig for two measured reasons: the shoulder is only
    /// 116 mm above the desk, so 60 percent of the pitch range aimed under the tabletop and the
    /// solver's guard flattened all of it to the same height; and the radius was pinned at 0.65 m
    /// while the arm reaches 1.01 m, so the far third of the desk could not be reached at all.
    /// A polar sweep of the desk uses the whole workspace and every degree of input does something.
    /// </summary>
    Vector3 TurretAimPoint(float yaw, float pitch)
    {
        float span = (ik != null && ik.IsReady) ? ik.MaxChord : 1f;
        float u = Mathf.InverseLerp(turretPitchMin, turretPitchMax, pitch);
        float radius = Mathf.Lerp(turretNearReach, turretFarReach, u) * span;

        Vector3 dir = Quaternion.AngleAxis(_restBearing + yaw, Vector3.up) * Vector3.forward;
        Vector3 p = _shoulder.position + dir * radius;
        p.y = (ik != null) ? ik.deskHeight + ik.tipClearance : p.y;
        return p;
    }

    // ==================================================================================== undocking
    void BeginUndocking()
    {
        if (_state == DockState.Docked)
        {
            animCamBlend = 1f;
            animCamOffset = Vector3.zero;
            animCamTilt = Vector3.zero;
        }

        // The gripper stops steering before the clip does; whatever it is carrying stays carried,
        // because SuspendDrivers only parks the state machine and leaves the anchor running.
        if (gripper != null) { gripper.cursorOverride = null; gripper.driveArm = false; }

        SuspendDrivers(true);
        CaptureEntryPose();
        SetCursorLock(false);

        if (!PlayClip(exitClip != null ? exitClip : _runtimeExit))
        {
            Debug.LogError("[RobotArmCameraDock] No exit clip to play; releasing the camera outright.", this);
            FinishUndocking();
            return;
        }
        SetState(DockState.Undocking);
    }

    void FinishUndocking()
    {
        animCamBlend = 0f;
        animCamOffset = Vector3.zero;
        animCamTilt = Vector3.zero;
        ReleaseCameraHome();

        ik.animOverride = false;
        ik.AdoptPoseFromBones();          // the solver resumes from where the clip left the arm
        SuspendDrivers(false);
        HandBack();
        SetState(DockState.Undocked);
    }

    void ReleaseCameraHome()
    {
        if (!_homeCaptured || _camXf == null) return;
        _camXf.SetParent(_camOriginalParent, false);
        _camXf.localPosition = _camHomeLocalPos;
        _camXf.localRotation = _camHomeLocalRot;
    }

    // ============================================================== borrow / hand back the IK inputs
    /// <summary>
    /// Hands the arm and the jaw to the clip, or gives them back. The gripper is SUSPENDED rather than
    /// disabled: disabling it releases whatever it is holding and snaps the fingers to rest, and its
    /// anchor has to keep running so a carried prop rides the arm through the whole transition.
    /// </summary>
    void SuspendDrivers(bool suspend)
    {
        if (ik != null)
        {
            ik.animOverride = suspend;
            // Drop the aim target for the duration. It is stale the moment the clip takes over, and
            // clearing it puts the IK back on plain cursor tracking - which is what keeps CursorTarget
            // current for the exit blend. HandBack() restores whatever was there before.
            if (suspend) ik.targetOverride = null;
        }

        if (gripper == null) return;
        gripper.suspended = suspend;
        if (suspend)
        {
            // A clip that swings the jaw while a prop is welded between the fingers would look like the
            // prop had been dropped, so the jaw curve is simply ignored when something is held.
            bool alreadyOwned = gripper.animJawOverride;
            gripper.animJawOverride = gripper.Held == null;
            // Seed from the state machine's jaw only when taking it over cold. Starting the undock
            // while the enter clip's grip is still applied must keep that grip, not reset to it.
            if (gripper.animJawOverride && !alreadyOwned)
                gripper.animJaw01 = Mathf.Clamp01(gripper.JawClose01);
        }
        else
        {
            gripper.ResyncToRig();        // reads animJaw01, so clear the override AFTER it
            gripper.animJawOverride = false;
        }
    }

    void Borrow()
    {
        if (_borrowed) return;
        _prevTargetOverride = ik.targetOverride;
        _prevClampToDeskBounds = ik.clampToDeskBounds;
        _prevTipClearance = ik.tipClearance;
        ik.clampToDeskBounds = false;        // the turret aims off the desk and above it
        // Pin the guard floor for the whole sequence. See dockedTipClearance: the gripper moves this
        // every frame while it is driving, and the docked pose is solved against it at bake time.
        ik.tipClearance = Mathf.Max(0f, dockedTipClearance);
        if (gripper != null)
        {
            _prevGripperDriveArm = gripper.driveArm;
            gripper.driveArm = false;        // only one writer of targetOverride at a time
        }
        _borrowed = true;
    }

    void HandBack()
    {
        if (!_borrowed) return;
        if (ik != null)
        {
            ik.animOverride = false;
            ik.targetOverride = _prevTargetOverride;
            ik.clampToDeskBounds = _prevClampToDeskBounds;
            ik.tipClearance = _prevTipClearance;
            ik.followCursor = true;          // targetOverride is dead while this is false
        }
        if (gripper != null)
        {
            gripper.suspended = false;
            gripper.animJawOverride = false;
            gripper.cursorOverride = null;
            gripper.driveArm = _prevGripperDriveArm;
        }
        _borrowed = false;
    }

    // ======================================================================================== misc
    void SetCursorLock(bool locked)
    {
        if (!lockCursorWhileDocked) return;
        // Through CursorControl, so a browser taking the lock back stays distinguishable from
        // this line handing it back on undock.
        CursorControl.Set(locked ? CursorLockMode.Locked : CursorLockMode.None, !locked);
    }

    void SetState(DockState s)
    {
        if (_state == s) return;
        if (logStateChanges) Debug.Log("[RobotArmCameraDock] " + _state + " -> " + s, this);
        _state = s;
    }

    static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

    void OnDrawGizmosSelected()
    {
        if (!drawGizmos) return;

        Vector3 sp; Quaternion sr;
        if (ComputeSocketWorld(out sp, out sr))
        {
            Gizmos.color = new Color(0.3f, 0.9f, 1f);
            Gizmos.DrawWireCube(sp, Vector3.one * 0.03f);
            Gizmos.DrawRay(sp, sr * Vector3.forward * 0.15f);
        }
        if (_aimTarget != null && _state != DockState.Undocked)
        {
            Gizmos.color = new Color(1f, 0.5f, 0.1f);
            Gizmos.DrawWireSphere(_aimTarget.position, 0.04f);
            if (_shoulder != null) Gizmos.DrawLine(_shoulder.position, _aimTarget.position);
        }
    }
}
