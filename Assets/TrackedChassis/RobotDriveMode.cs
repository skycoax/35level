// =====================================================================================================
//  RobotDriveMode.cs
//  The arbiter. Decides, every frame, whether the player is DRIVING the tracked robot or WORKING with
//  the arm - and makes sure exactly one system owns the camera, the mouse and the arm at a time.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY.
//
//  WHY AN ARBITER AND NOT A FLAG ON EACH COMPONENT
//  ----------------------------------------------
//  Three things want the single 'Main Camera': the free desk view, RobotArmCameraDock (F), and now the
//  chase camera. Two things want the mouse: the cursor IK and the chase orbit. Two things want the arm:
//  the IK solver and the driving stow pose. Left to negotiate pairwise that is six handshakes; through
//  one owner it is two states.
//
//  DRIVE MODE DOES NOT FREEZE THE ARM
//  ----------------------------------
//  Both channels are live at the same time: WASD drives the hull, the mouse works the arm. They do not
//  collide because neither the chase camera nor this component reads the mouse - the camera is fixed
//  behind the hull and has no orbit at all.
//
//  That is only safe because of ONE thing: RobotArmCursorIK.baseSpace. The arm's work volume used to be
//  written in absolute world coordinates, so a driving robot left its own workspace behind and the arm
//  stretched out toward a desk that was no longer there. Anchored to the mount, the volume travels and
//  yaws with the machine, and driving while working is just... driving while working.
//
//  THE CURSOR RULE
//  ---------------
//  The cursor is never locked while the arm is live. A locked cursor pins Mouse.current.position to the
//  centre of the screen, and screen-ray cursor IK then tracks the middle of the view forever - a bug
//  that looks like a broken solver and is actually a camera setting. RobotArmCameraDock locks it while
//  docked, and that is fine, because docked the arm is driven by the turret rather than by the cursor.
//
//  F IS REFUSED WHILE DRIVING
//  --------------------------
//  The dock's camera home, its turret zero bearing and its baked entry clip are all authored around the
//  arm standing at the desk. Docking from the far corner of the room cuts the camera to the desk
//  overlook and plays a presentation beat aimed at nothing. Until that is made base-relative too, drive
//  mode simply does not accept F, and switching back to work mode is one key away.
// =====================================================================================================

using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[DefaultExecutionOrder(-250)]   // after the rig (-300), before the motor (-200)
public class RobotDriveMode : MonoBehaviour
{
    public enum Mode { Work = 0, Drive = 1 }

    // ------------------------------------------------------------------ wiring

    [Header("Wiring (left empty, found on this object / in the scene)")]
    public TrackedChassisMotor motor;
    public TrackedRobotChaseCamera chase;
    public RobotArmCursorIK ik;
    public RobotArmGripper gripper;
    public RobotArmCameraDock dock;

    [Tooltip("The transform the arm's work volume is anchored to. MUST be unscaled. Left empty, the " +
             "child named 'ArmMount' is used.")]
    public Transform armMount;

    // ------------------------------------------------------------------ behaviour

    [Header("Mode")]
    public Mode startMode = Mode.Drive;
    [Tooltip("Toggles Work <-> Drive.")]
    public Key toggleKey = Key.Tab;

    [Tooltip("On the first frame, rewrite the arm's work volume so it is anchored to armMount instead " +
             "of to world coordinates that describe a table the robot has left.")]
    public bool retargetWorkVolumeOnAwake = true;

    [Tooltip("Work rectangle half-size as a fraction of the arm's own reach. 1 lets the arm aim to the " +
             "very edge of its envelope, where the solve is at full stretch and reads as strained.")]
    [Range(0.3f, 1.2f)] public float workVolumeReachFraction = 0.92f;

    [Tooltip("Work plane height above the mount, metres. The deck the arm treats as its tabletop.")]
    public float workPlaneAboveMount = 0.02f;

    [Header("Debug")]
    public bool logStateChanges = true;
    [Tooltip("Seconds after load to dump the whole camera/arm ownership state to the console once. " +
             "0 disables. This exists because 'the arm aims through the wrong camera' has four possible " +
             "causes that look identical on screen, and they can be told apart only by these numbers.")]
    public float diagnoseAfterSeconds = 1.5f;

    // ------------------------------------------------------------------ state

    public Mode Current { get { return _mode; } }

    Mode _mode;
    bool _applied;
    bool _diagnosed;

    /// <summary>
    /// Dumps every fact needed to tell apart the four different faults that all present as "the arm is
    /// aiming through the old camera": (1) the chase camera never engaged so the view really is the old
    /// one, (2) the arm's baseSpace is null so its aim plane is still the world tabletop, (3) the IK is
    /// pointed at a different Camera than the one being driven, (4) the cursor is locked so
    /// Mouse.position is pinned to the screen centre.
    /// </summary>
    [ContextMenu("Log Camera / Arm Diagnostics")]
    public void LogDiagnostics()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("[RobotDriveMode] DIAGNOSTICS   mode=" + _mode);

        Camera main = Camera.main;
        sb.AppendLine("  Camera.main      : " + (main == null ? "<null>" : main.name + "  pos " + main.transform.position.ToString("F3")
                       + "  euler " + main.transform.eulerAngles.ToString("F1")
                       + "  parent " + (main.transform.parent ? main.transform.parent.name : "<root>")));

        int cams = 0;
        foreach (Camera c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            cams++;
            sb.AppendLine("  camera in scene  : '" + c.name + "'  tag=" + c.tag + "  enabled=" + c.enabled
                          + "  active=" + c.gameObject.activeInHierarchy + "  depth=" + c.depth);
        }
        sb.AppendLine("  camera count     : " + cams + (cams > 1 ? "   <-- more than one: Camera.main may not be the one you are looking through" : ""));

        if (chase != null)
            sb.AppendLine("  chase camera     : enabled=" + chase.enabled + "  active=" + chase.active
                          + "  ENGAGED=" + chase.IsActive + "  cam=" + (chase.cam ? chase.cam.name : "<null, uses Camera.main>")
                          + (chase.IsActive ? "" : "   <-- NOT driving the camera, so the view is whatever else owns it"));
        else sb.AppendLine("  chase camera     : <null>");

        if (dock != null) sb.AppendLine("  dock             : enabled=" + dock.enabled + "  state=" + dock.State
                          + "  cam=" + (dock.dockCamera ? dock.dockCamera.name : "<null>"));

        sb.AppendLine("  cursor           : lockState=" + Cursor.lockState + "  visible=" + Cursor.visible
                      + (Cursor.lockState == CursorLockMode.Locked ? "   <-- LOCKED: Mouse.position is pinned to screen centre, the arm will track the middle of the view" : ""));

        if (ik != null)
        {
            bool mounted = ArmIsMounted();
            sb.AppendLine("  arm              : parent=" + (ik.transform.parent ? ik.transform.parent.name : "<scene root>")
                          + "  mountedOnRobot=" + mounted);
            sb.AppendLine("  ik.targetCamera  : " + (ik.targetCamera ? ik.targetCamera.name : "<null, uses Camera.main>")
                          + (ik.targetCamera != null && main != null && ik.targetCamera != main
                             ? "   <-- NOT Camera.main: the arm is ray-casting through a different camera" : ""));
            sb.AppendLine("  ik.targetMode    : " + ik.targetMode + "   followCursor=" + ik.followCursor
                          + "   animOverride=" + ik.animOverride);
            sb.AppendLine("  ik.baseSpace     : " + (ik.baseSpace ? ik.baseSpace.name : "<NULL>")
                          + (ik.baseSpace == null && mounted
                             ? "   <-- MOUNTED BUT NOT ANCHORED: the aim plane is still an absolute world height" : ""));
            sb.AppendLine("  aim plane worldY : " + ik.WorkPlaneY.ToString("F4")
                          + "   (deskHeight " + ik.deskHeight.ToString("F4")
                          + (armMount != null ? " + mountY " + armMount.position.y.ToString("F4") : "") + ")");
            sb.AppendLine("  arm shoulder Y   : " + ik.ShoulderWorld.y.ToString("F4")
                          + "   MaxChord " + ik.MaxChord.ToString("F4")
                          + "   -> plane is " + (ik.WorkPlaneY - ik.ShoulderWorld.y).ToString("F4") + " m from the shoulder"
                          + (Mathf.Abs(ik.WorkPlaneY - ik.ShoulderWorld.y) > ik.MaxChord
                             ? "   <-- OUT OF REACH: the arm can never touch its own aim plane" : ""));
            sb.AppendLine("  ik.CursorTarget  : " + ik.CursorTarget.ToString("F3") + "   tip " + ik.TipPosition.ToString("F3"));
        }

        Debug.Log(sb.ToString(), this);
    }

    bool DockOwnsArm()
    {
        return dock != null && dock.State != RobotArmCameraDock.DockState.Undocked;
    }

    /// <summary>
    /// True when the arm hangs anywhere under this robot. Deliberately tested against the ROBOT and not
    /// against armMount: a scene where someone dropped the arm straight onto the prefab root is still a
    /// mounted arm, and it needs its workspace anchored just as much.
    /// </summary>
    public bool ArmIsMounted()
    {
        return ik != null && ik.transform.IsChildOf(transform);
    }

    // ------------------------------------------------------------------ lifecycle

    void Reset()
    {
        motor = GetComponent<TrackedChassisMotor>();
        chase = GetComponent<TrackedRobotChaseCamera>();
        armMount = transform.Find("ArmMount");
    }

    void Awake()
    {
        if (motor == null) motor = GetComponent<TrackedChassisMotor>();
        if (chase == null) chase = GetComponent<TrackedRobotChaseCamera>();
        if (armMount == null) armMount = transform.Find("ArmMount");
        if (ik == null) ik = GetComponentInChildren<RobotArmCursorIK>(true);
        if (gripper == null && ik != null) gripper = ik.GetComponent<RobotArmGripper>();
        if (dock == null && ik != null) dock = ik.GetComponent<RobotArmCameraDock>();

        if (ik == null)
        {
            Debug.LogWarning("[RobotDriveMode] no RobotArmCursorIK under '" + name +
                             "' - driving will work, the arm will not be managed.", this);
        }

        // Anchor only if the arm is actually ON the machine. If it is still standing on its desk its
        // world-space desk numbers are the correct ones and rewriting them would move its workspace to
        // a deck it is not attached to.
        if (retargetWorkVolumeOnAwake && ArmIsMounted()) RetargetWorkVolume();

        _mode = startMode;
        _applied = false;
    }

    void Start() { Apply(true); }

    /// <summary>
    /// Anchors the arm's work volume to the mount. deskHeight/deskMinXZ/deskMaxXZ stop being world
    /// coordinates and become mount-relative the moment baseSpace is non-null, so the numbers have to
    /// be re-derived in that frame - the old ones describe a table, in metres from the world origin.
    /// The rectangle is centred on the SHOULDER, not on the mount: the arm is bolted off-centre and a
    /// rectangle centred on the mount would be lopsided inside the reach envelope.
    /// </summary>
    public void RetargetWorkVolume()
    {
        // Deliberately NOT gated on retargetWorkVolumeOnAwake: that flag only decides whether this runs
        // by itself at startup. RobotAssemblySequence clears it and then calls this directly at the
        // moment the arm is actually bolted on, and a flag check here would silently swallow that call.
        if (ik == null || armMount == null) return;

        if (!ik.IsReady && !ik.CaptureRigGeometry()) return;

        ik.baseSpace = armMount;
        ik.deskHeight = workPlaneAboveMount;

        float r = ik.MaxChord * workVolumeReachFraction;
        // Position and rotation only, matching how RobotArmCursorIK reads baseSpace. InverseTransformPoint
        // would divide the mount's lossyScale out and put the shoulder in the wrong place on any robot
        // that is not at scale 1 - which this one is not.
        Vector3 shoulderLocal = Quaternion.Inverse(armMount.rotation) * (ik.ShoulderWorld - armMount.position);
        ik.deskMinXZ = new Vector2(shoulderLocal.x - r, shoulderLocal.z - r);
        ik.deskMaxXZ = new Vector2(shoulderLocal.x + r, shoulderLocal.z + r);

        if (logStateChanges)
            Debug.Log("[RobotDriveMode] work volume anchored to '" + armMount.name + "'  plane +" +
                      workPlaneAboveMount.ToString("F3") + " m   rect " + ik.deskMinXZ + " .. " + ik.deskMaxXZ +
                      "   (world plane Y now " + ik.WorkPlaneY.ToString("F3") + ")", this);
    }

    // ------------------------------------------------------------------ frame

    void Update()
    {
        // SELF-HEALING ANCHOR.
        // The arm's work volume must describe the deck it is standing on, always. Relying on someone
        // having called RetargetWorkVolume at the right moment turned out to be exactly the wrong
        // contract: mount the arm by hand, load a scene saved mid-assembly, or reorder two Awakes, and
        // baseSpace stays null - at which point deskHeight is read as an absolute WORLD height and the
        // arm casts the mouse ray onto a tabletop that is nowhere near the robot. That failure looks
        // like a camera bug and is not one, which makes it expensive to find. One comparison a frame
        // removes the whole class.
        if (ik != null && armMount != null && ArmIsMounted() && ik.baseSpace != armMount)
            RetargetWorkVolume();

        if (diagnoseAfterSeconds > 0f && !_diagnosed && Time.timeSinceLevelLoad >= diagnoseAfterSeconds)
        {
            _diagnosed = true;
            LogDiagnostics();
        }

        // A paused game reads as "no keyboard", which is a case this already handles.
        Keyboard k = GamePause.IsPaused ? null : Keyboard.current;
        if (k != null && toggleKey != Key.None && k[toggleKey].wasPressedThisFrame)
            Set(_mode == Mode.Drive ? Mode.Work : Mode.Drive);

        // The dock owns everything while it is running a clip; drop out of drive rather than fight it.
        if (_mode == Mode.Drive && dock != null && dock.State != RobotArmCameraDock.DockState.Undocked)
            Set(Mode.Work);
    }

    public void Set(Mode m)
    {
        if (_applied && m == _mode) return;
        _mode = m;
        Apply(false);
    }

    void Apply(bool initial)
    {
        bool driving = _mode == Mode.Drive;

        if (motor != null) motor.driveEnabled = driving;
        if (chase != null) chase.active = driving;

        // F is refused while driving: the dock's home pose, its zero bearing and its baked clip are all
        // authored around the desk. Re-enabled the instant we are back in work mode.
        if (dock != null && dock.State == RobotArmCameraDock.DockState.Undocked) dock.enabled = !driving;

        // THE ARM IS NOT FROZEN WHILE DRIVING, AND THAT IS THE POINT.
        // An earlier version parked it on a stow pose here, because the arm's work volume was written in
        // world coordinates and driving away from it made the arm stretch out toward a vanished desk.
        // baseSpace fixed that at the source: the volume now travels with the mount. So both channels
        // can be live at once - WASD drives the hull, the mouse works the arm - and neither the camera
        // nor this component reads the mouse at all. Nothing here touches animOverride: the only thing
        // that legitimately owns that door is RobotArmCameraDock while a clip is running.
        if (ik != null && !DockOwnsArm())
        {
            ik.followCursor = true;
            if (gripper != null) gripper.suspended = false;
        }

        _applied = true;
        if (logStateChanges) Debug.Log("[RobotDriveMode] " + _mode, this);
    }
}
