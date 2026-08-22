// =====================================================================================================
//  TrackedRobotChaseCamera.cs
//  Fixed third-person chase camera for the tracked robot. Unity 6000.5 / URP.
//
//  THE CAMERA DOES NOT TAKE THE MOUSE
//  ----------------------------------
//  This is the whole design, and it is a correction of an earlier version that got it wrong. There is
//  exactly one mouse, and the arm already owns it: RobotArmCursorIK casts a screen ray through
//  Mouse.current.position and drives the fingertips to where it lands. A camera that also reads the
//  mouse does not "share" it - it fights it, and worse, an orbit camera normally locks the cursor,
//  which pins Mouse.current.position to the centre of the screen and makes the arm silently track the
//  middle of the view forever.
//
//  So this camera has no orbit, no mouse input and no cursor lock. It sits behind the hull at a fixed
//  bearing and a fixed pitch and follows. WASD drives the machine, the mouse works the arm, and the two
//  never touch. Every remaining moving part here is about keeping the shot readable while that happens:
//  smoothing, obstacle pull-in, and two floors that stop the camera dropping under a robot that can now
//  fall.
//
//  ORDER -190: THE CAMERA MOVES BEFORE THE ARM, NOT AFTER IT
//  ---------------------------------------------------------
//  This is a correction of an earlier version that ran at 200, after the arm, and it is the whole reason
//  the arm appeared to be aiming through "the old camera".
//
//  The dependency chain in one frame is: the hull moves, the camera follows the hull, the arm casts a
//  screen ray THROUGH that camera. Running the camera last inverts the last two links - the IK reads
//  Camera.main while it still holds the pose written on the PREVIOUS frame, so the ray it casts comes
//  from where the camera used to be. Parked, that is invisible. Turning at 100 deg/s it is about 1.7 deg
//  of error at 60 fps, and it shows up as the fingertip sitting slightly off the cursor and lagging the
//  turn - which reads as a broken solver rather than a stale viewpoint.
//
//  So: motor at -200 moves the hull in Update, this runs at -190 in LateUpdate and moves the camera off
//  that final hull pose, and the IK at 0 then casts through a camera that is already correct for this
//  frame. The gripper at 100 gets the same fresh camera for its own cursor plane.
//
//  Note this camera follows the HULL only, never the arm - which is exactly what lets it run this early.
//  RobotArmCameraDock cannot do the same: its socket rides a bone, so it genuinely has to wait for the
//  IK. The two are never active at the same time.
//
//  IT IS THE THIRD CLAIMANT ON ONE CAMERA
//  --------------------------------------
//  The scene has one camera, 'Main Camera'. It sits free at the desk, RobotArmCameraDock flies it onto
//  the arm on F, and this takes it while driving. Rather than teach the dock about driving - it is tuned
//  to 0.0000 docking accuracy - this takes the camera ONLY while Active is true and hands back exactly
//  the pose and parent it found. RobotDriveMode is what guarantees the two are never both raised.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[DefaultExecutionOrder(-190)]  // after the motor (-200), BEFORE the arm IK (0) - see header
public class TrackedRobotChaseCamera : MonoBehaviour
{
    // ------------------------------------------------------------------ wiring

    [Header("Wiring")]
    [Tooltip("Camera to drive. Left empty, Camera.main is used.")]
    public Camera cam;

    [Tooltip("What to follow. Left empty, this transform is used.")]
    public Transform follow;

    [Tooltip("Optional. Only used to ease the camera back a little at speed.")]
    public TrackedChassisMotor motor;

    [Tooltip("While false the camera is not touched at all. Raising it captures the current camera " +
             "pose; lowering it puts the camera back exactly where it was found.")]
    public bool active = false;

    // ------------------------------------------------------------------ framing

    [Header("Framing (fixed - no mouse input, the arm owns the mouse)")]
    [Tooltip("Pivot height above the follow origin, metres. Aim for the top of the hull, not the floor.")]
    public float pivotHeight = 0.85f;
    [Tooltip("Metres back from the pivot.")]
    public float distance = 3.2f;
    [Tooltip("Downward tilt in degrees. Positive looks down at the robot - which is what keeps the deck, " +
             "and therefore the arm's whole working plane, inside the frame and mouse-reachable.")]
    [Range(0f, 80f)] public float pitch = 20f;
    [Tooltip("Sideways offset, metres. A small value keeps the arm off the exact screen centre.")]
    public float shoulderOffset = 0.25f;
    [Tooltip("Extra metres the camera looks above the pivot.")]
    public float lookHeight = 0.15f;

    [Tooltip("Extra metres of pull-back at top speed, so fast driving shows more of what is coming.")]
    public float speedPullBack = 0.6f;

    [Header("Auto framing")]
    [Tooltip("Derive the distance and pivot height from the robot's MEASURED size instead of the " +
             "absolute metres above. Those metres were computed for a 1.30 m hull; drop the same prefab " +
             "into a scene at scale 0.373 and the machine is 0.49 m long while the camera still sits " +
             "3.1 m away - six body lengths back. Measuring makes the shot independent of scale.")]
    public bool autoFrame = true;
    [Tooltip("Distance as a multiple of the robot's bounding radius. THIS is the zoom knob: lower is closer.")]
    public float distanceInRadii = 2.2f;
    [Tooltip("Pivot height as a fraction of the robot's total height.")]
    public float pivotHeightFraction = 0.95f;
    [Tooltip("Re-measure every time the camera engages. Needed because the arm is bolted on at runtime " +
             "and roughly doubles the silhouette when it arrives.")]
    public bool remeasureOnEngage = true;

    [Header("Smoothing")]
    [Tooltip("Seconds for the pivot to catch up. Small feels rigid, large feels floaty.")]
    public float positionSmoothTime = 0.10f;
    [Tooltip("Seconds for the camera bearing to catch up with the hull as it turns. This is the ONLY " +
             "rotational freedom left: the camera trails the yaw slightly instead of being welded to it, " +
             "which is what stops a turn on the spot from feeling like the whole room spins.")]
    public float bearingSmoothTime = 0.14f;

    [Header("Obstacle pull-in")]
    public bool avoidObstacles = true;
    public LayerMask obstacleMask = ~0;
    [Tooltip("Radius of the sphere swept from pivot to camera.")]
    public float probeRadius = 0.18f;
    [Tooltip("Never come closer than this to the pivot.")]
    public float minDistance = 0.9f;
    [Tooltip("Metres per second the camera pushes back out once the obstacle is gone. Pulling IN is " +
             "instant on purpose - easing into a wall shows the inside of it.")]
    public float returnSpeed = 4f;

    [Header("Keep above")]
    [Tooltip("Hard floor relative to the pivot. This is what holds the shot while the robot is FALLING: " +
             "the hull drops away underneath and without this the camera follows it straight down.")]
    public float minHeightAbovePivot = -0.10f;
    [Tooltip("Extra metres of clearance kept above whatever solid surface is under the camera.")]
    public float floorClearance = 0.25f;

    // ------------------------------------------------------------------ state

    public bool IsActive { get { return _engaged; } }

    Transform _camXf;
    Transform _homeParent;
    Vector3 _homeLocalPos;
    Quaternion _homeLocalRot;
    bool _engaged;

    float _bearing, _bearingVel;      // world yaw the camera sits behind, degrees
    Vector3 _pivot, _pivotVel;
    float _curDistance;

    // effective framing: the authored values when autoFrame is off, the measured ones when it is on.
    // Kept separate rather than written back over the serialised fields, so the inspector keeps showing
    // what was authored instead of silently filling up with numbers nobody typed.
    float _effDistance, _effPivotHeight, _effMinDistance;
    float _radius;

    /// <summary>Bounding radius of everything under follow, world metres. 0 until measured.</summary>
    public float FramedRadius { get { return _radius; } }

    /// <summary>
    /// Measures the whole robot - hull AND whatever is mounted on it - and derives the framing from it.
    /// Renderer bounds are world-space, so this is already scale-correct with no reference to localScale
    /// anywhere: a robot at 0.373 measures 0.373 as big, and the camera moves in by the same factor.
    /// </summary>
    public void MeasureFraming()
    {
        _effDistance = distance;
        _effPivotHeight = pivotHeight;
        _effMinDistance = minDistance;

        Transform f = follow != null ? follow : transform;
        Bounds b = new Bounds();
        bool first = true;
        foreach (Renderer r in f.GetComponentsInChildren<Renderer>(true))
        {
            if (!r.enabled) continue;
            if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
        }
        if (first) return;                                   // nothing visible yet: keep the authored values

        _radius = Mathf.Max(b.extents.x, Mathf.Max(b.extents.y, b.extents.z));
        if (_radius < 1e-4f) return;

        if (!autoFrame) return;

        _effDistance = _radius * distanceInRadii;
        _effPivotHeight = b.size.y * pivotHeightFraction;
        _effMinDistance = _radius * 0.75f;
    }

    void Reset()
    {
        follow = transform;
        motor = GetComponent<TrackedChassisMotor>();
    }

    void Awake()
    {
        if (follow == null) follow = transform;
        if (motor == null) motor = GetComponent<TrackedChassisMotor>();
        MeasureFraming();
        _curDistance = _effDistance;
    }

    void OnDisable() { if (_engaged) Release(); }

    // ------------------------------------------------------------------ engage / release

    void Engage()
    {
        if (cam == null) cam = Camera.main;
        if (cam == null) return;

        _camXf = cam.transform;
        _homeParent = _camXf.parent;
        _homeLocalPos = _camXf.localPosition;
        _homeLocalRot = _camXf.localRotation;

        // Re-measure here, not just in Awake: the arm is bolted on at runtime and roughly doubles the
        // silhouette, so framing captured before the assembly would leave the camera set for a bare hull.
        if (remeasureOnEngage) MeasureFraming();

        // Start already framed, not swooping in from wherever the previous owner left the camera.
        _bearing = follow.eulerAngles.y;
        _bearingVel = 0f;
        _pivot = Pivot();
        _pivotVel = Vector3.zero;
        _curDistance = _effDistance;

        // The cursor is deliberately NOT locked. RobotArmCursorIK needs a real Mouse.current.position;
        // locking it pins that to the screen centre and the arm tracks the middle of the view.
        _engaged = true;
    }

    void Release()
    {
        if (_camXf != null)
        {
            _camXf.SetParent(_homeParent, false);
            _camXf.localPosition = _homeLocalPos;
            _camXf.localRotation = _homeLocalRot;
        }
        _engaged = false;
        _camXf = null;
    }

    // ------------------------------------------------------------------ frame

    void LateUpdate()
    {
        if (active && !_engaged) Engage();
        else if (!active && _engaged) Release();
        if (!_engaged || _camXf == null || follow == null) return;

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        // ---- bearing: trail the hull yaw, never lead it ----
        _bearing = bearingSmoothTime <= 0f
            ? follow.eulerAngles.y
            : Mathf.SmoothDampAngle(_bearing, follow.eulerAngles.y, ref _bearingVel, bearingSmoothTime);

        // ---- pivot ----
        Vector3 wantPivot = Pivot();
        _pivot = positionSmoothTime <= 0f
            ? wantPivot
            : Vector3.SmoothDamp(_pivot, wantPivot, ref _pivotVel, positionSmoothTime);

        // ---- desired camera pose ----
        // Every offset below is authored in metres for a robot of a given size. Multiplying them by the
        // measured radius is what keeps the shot identical whatever scale the prefab was dropped in at.
        float k = autoFrame && _radius > 1e-4f ? _radius : 1f;

        Quaternion orbit = Quaternion.Euler(pitch, _bearing, 0f);
        Vector3 back = orbit * Vector3.back;
        Vector3 side = orbit * Vector3.right;
        Vector3 anchor = _pivot + side * (shoulderOffset * k);

        float want = _effDistance;
        if (motor != null && speedPullBack != 0f && motor.maxSpeed > 1e-4f)
            want += speedPullBack * k * Mathf.Clamp01(Mathf.Abs(motor.Speed) / motor.maxSpeed);

        if (avoidObstacles)
        {
            RaycastHit hit;
            if (Physics.SphereCast(anchor, probeRadius * k, back, out hit, want,
                                   obstacleMask, QueryTriggerInteraction.Ignore)
                && !hit.collider.transform.IsChildOf(follow))
            {
                want = Mathf.Max(_effMinDistance, hit.distance);
            }
        }
        // snap in, ease out
        _curDistance = want < _curDistance ? want : Mathf.MoveTowards(_curDistance, want, returnSpeed * dt);

        Vector3 pos = anchor + back * _curDistance;

        // ---- keep the camera above -----------------------------------------------------------------
        // Two floors, because they fail differently. The pivot-relative one holds the framing while the
        // robot is FALLING. The world one holds it above whatever it is flying over. Both run AFTER the
        // obstacle pull-in: pull-in may have dragged the camera down the arc, and a floor that runs
        // before it is a floor that does nothing.
        float pivotFloor = _pivot.y + minHeightAbovePivot * k;
        if (pos.y < pivotFloor) pos.y = pivotFloor;

        float clearance = floorClearance * k;
        if (avoidObstacles && clearance > 0f)
        {
            RaycastHit fh;
            if (Physics.Raycast(pos + Vector3.up * 0.05f, Vector3.down, out fh, clearance + 0.05f,
                                obstacleMask, QueryTriggerInteraction.Ignore)
                && !fh.collider.transform.IsChildOf(follow))
            {
                float worldFloor = fh.point.y + clearance;
                if (pos.y < worldFloor) pos.y = worldFloor;
            }
        }

        Vector3 look = _pivot + Vector3.up * (lookHeight * k);
        _camXf.SetPositionAndRotation(pos, Quaternion.LookRotation(look - pos, Vector3.up));
    }

    Vector3 Pivot()
    {
        return follow.position + Vector3.up * (_effPivotHeight > 0f ? _effPivotHeight : pivotHeight);
    }

    // ------------------------------------------------------------------ gizmos

    void OnDrawGizmosSelected()
    {
        Transform f = follow != null ? follow : transform;
        Vector3 p = f.position + Vector3.up * pivotHeight;
        Quaternion orbit = Quaternion.Euler(pitch, f.eulerAngles.y, 0f);
        Vector3 c = p + orbit * Vector3.right * shoulderOffset + orbit * Vector3.back * distance;

        Gizmos.color = new Color(0.4f, 0.9f, 1f, 0.9f);
        Gizmos.DrawWireSphere(p, 0.08f);
        Gizmos.DrawWireSphere(c, 0.10f);
        Gizmos.DrawLine(c, p + Vector3.up * lookHeight);
    }
}
