// =====================================================================================================
//  TrackedRobotChaseCamera.cs
//  Third-person chase camera for the tracked robot. Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY.
//
//  THIS IS THE THIRD CLAIMANT ON ONE CAMERA
//  ----------------------------------------
//  The scene has exactly one camera, 'Main Camera'. Two components already want it: it sits free at the
//  desk, and RobotArmCameraDock flies it onto the arm and holds it there as a turret. This adds a third
//  mode. Rather than teach the dock about driving - which would mean touching a component tuned to
//  0.0000 docking accuracy - this component takes the camera ONLY while Active is true, and hands back
//  exactly the pose and parent it found. Whoever arbitrates is responsible for never raising Active
//  while the dock owns the camera; see RobotDriveMode.
//
//  WHY LateUpdate, AND WHY ORDER 200
//  ---------------------------------
//  The chassis moves in Update at -200 and the arm IK poses its bones in LateUpdate at 0. A camera that
//  reads the robot pose before either has run lags a frame, and on a vehicle that yaws at 100 deg/s a
//  frame of lag is a visible swim. Order 200 puts this after the gripper (100), and writing in
//  LateUpdate puts it after the IK LateUpdate, so everything it reads is final for the frame.
//
//  YAW IS AN OFFSET, NOT AN ABSOLUTE
//  ---------------------------------
//  The camera orbit angle is stored RELATIVE to the chassis forward. Storing it in world space and
//  re-deriving it every frame is the classic way to get a camera that slowly unwinds while you turn:
//  the vehicle yaws, the stored world angle no longer means what it meant, and the correction fights
//  the mouse. As an offset it is invariant under the vehicle turning, so the camera rides around with
//  the hull for free and the optional recentre is a deliberate pull toward zero rather than a fight.
// =====================================================================================================

using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[DefaultExecutionOrder(200)]   // after RobotArmGripper (100); writes in LateUpdate, after the IK
public class TrackedRobotChaseCamera : MonoBehaviour
{
    // ------------------------------------------------------------------ wiring

    [Header("Wiring")]
    [Tooltip("Camera to drive. Left empty, Camera.main is used.")]
    public Camera cam;

    [Tooltip("What to follow. Left empty, this transform is used.")]
    public Transform follow;

    [Tooltip("Optional motor, used only to recentre the camera behind the hull while driving forward.")]
    public TrackedChassisMotor motor;

    [Tooltip("While false the camera is not touched at all. Raising it captures the current camera " +
             "pose; lowering it puts the camera back exactly where it was found.")]
    public bool active = false;

    // ------------------------------------------------------------------ framing

    [Header("Framing")]
    [Tooltip("Pivot height above the follow origin, metres. Aim for the top of the hull, not the floor.")]
    public float pivotHeight = 0.85f;
    [Tooltip("Metres back from the pivot at rest.")]
    public float distance = 3.2f;
    [Tooltip("Sideways offset, metres. A small positive value keeps the arm off the screen centre.")]
    public float shoulderOffset = 0.25f;
    [Tooltip("Extra metres the camera looks above the pivot.")]
    public float lookHeight = 0.15f;

    [Header("Orbit")]
    public float mouseSensitivity = 0.14f;
    public bool invertY = false;
    [Range(-89f, 0f)] public float pitchMin = -25f;
    [Range(0f, 89f)] public float pitchMax = 65f;
    public float startPitch = 18f;
    [Tooltip("Lock and hide the hardware cursor while this camera is active.")]
    public bool lockCursor = true;

    [Header("Recentre")]
    [Tooltip("Pull the orbit back behind the hull while driving. 0 disables it.")]
    public float recentreSpeed = 2.2f;
    [Tooltip("Seconds of no mouse movement before recentring starts.")]
    public float recentreDelay = 1.2f;
    [Tooltip("Do not recentre below this speed, so a parked robot can be looked around freely.")]
    public float recentreMinSpeed = 0.15f;

    [Header("Smoothing")]
    [Tooltip("Seconds for the pivot to catch up. Small values feel rigid, large values feel floaty.")]
    public float positionSmoothTime = 0.10f;
    [Tooltip("Seconds for the orbit angles to catch up.")]
    public float rotationSmoothTime = 0.05f;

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

    // ------------------------------------------------------------------ state

    public bool IsActive { get { return _engaged; } }

    Transform _camXf;
    Transform _homeParent;
    Vector3 _homeLocalPos;
    Quaternion _homeLocalRot;
    bool _engaged;

    float _yawOffset;          // degrees, RELATIVE to the follow forward
    float _pitch;
    float _yawVel, _pitchVel;
    float _smoothYaw, _smoothPitch;
    Vector3 _pivot, _pivotVel;
    float _curDistance;
    float _idleTime;
    bool _cursorWasLocked;

    void Reset()
    {
        follow = transform;
        motor = GetComponent<TrackedChassisMotor>();
    }

    void Awake()
    {
        if (follow == null) follow = transform;
        if (motor == null) motor = GetComponent<TrackedChassisMotor>();
        _pitch = Mathf.Clamp(startPitch, pitchMin, pitchMax);
        _smoothPitch = _pitch;
        _curDistance = distance;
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

        // start behind the hull, at the authored pitch, with the pivot already in place: engaging
        // should not produce a swoop from wherever the previous owner left the camera.
        _yawOffset = 0f;
        _smoothYaw = 0f;
        _pitch = Mathf.Clamp(startPitch, pitchMin, pitchMax);
        _smoothPitch = _pitch;
        _pivot = Pivot();
        _pivotVel = Vector3.zero;
        _curDistance = distance;
        _idleTime = 0f;

        if (lockCursor)
        {
            _cursorWasLocked = Cursor.lockState == CursorLockMode.Locked;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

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
        if (lockCursor && !_cursorWasLocked)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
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

        ReadMouse(dt);

        // ---- orbit angles ----
        _smoothYaw = Mathf.SmoothDampAngle(_smoothYaw, _yawOffset, ref _yawVel, rotationSmoothTime);
        _smoothPitch = Mathf.SmoothDampAngle(_smoothPitch, _pitch, ref _pitchVel, rotationSmoothTime);

        // ---- pivot ----
        Vector3 wantPivot = Pivot();
        _pivot = positionSmoothTime <= 0f
            ? wantPivot
            : Vector3.SmoothDamp(_pivot, wantPivot, ref _pivotVel, positionSmoothTime);

        // ---- desired camera pose ----
        Quaternion orbit = follow.rotation * Quaternion.Euler(_smoothPitch, _smoothYaw, 0f);
        Vector3 back = orbit * Vector3.back;
        Vector3 side = orbit * Vector3.right;
        Vector3 anchor = _pivot + side * shoulderOffset;

        float want = distance;
        if (avoidObstacles)
        {
            RaycastHit hit;
            if (Physics.SphereCast(anchor, probeRadius, back, out hit, distance,
                                   obstacleMask, QueryTriggerInteraction.Ignore)
                && !hit.collider.transform.IsChildOf(follow))
            {
                want = Mathf.Max(minDistance, hit.distance);
            }
        }
        // snap in, ease out
        _curDistance = want < _curDistance ? want : Mathf.MoveTowards(_curDistance, want, returnSpeed * dt);

        Vector3 pos = anchor + back * _curDistance;
        Vector3 look = _pivot + Vector3.up * lookHeight;

        _camXf.SetPositionAndRotation(pos, Quaternion.LookRotation(look - pos, Vector3.up));
    }

    Vector3 Pivot()
    {
        return follow.position + Vector3.up * pivotHeight;
    }

    void ReadMouse(float dt)
    {
        Mouse m = Mouse.current;
        Vector2 d = m != null ? m.delta.ReadValue() : Vector2.zero;

        if (d.sqrMagnitude > 1e-6f)
        {
            _yawOffset = Mathf.Repeat(_yawOffset + d.x * mouseSensitivity + 180f, 360f) - 180f;
            _pitch = Mathf.Clamp(_pitch + (invertY ? d.y : -d.y) * mouseSensitivity, pitchMin, pitchMax);
            _idleTime = 0f;
            return;
        }

        _idleTime += dt;
        if (recentreSpeed <= 0f || _idleTime < recentreDelay) return;
        if (motor == null || Mathf.Abs(motor.Speed) < recentreMinSpeed) return;

        // Driving backwards, sitting behind the hull is the wrong place to be - swing to the front.
        float goal = motor.Speed >= 0f ? 0f : 180f;
        _yawOffset = Mathf.MoveTowardsAngle(_yawOffset, goal, recentreSpeed * 60f * dt);
    }

    // ------------------------------------------------------------------ gizmos

    void OnDrawGizmosSelected()
    {
        Transform f = follow != null ? follow : transform;
        Vector3 p = f.position + Vector3.up * pivotHeight;
        Gizmos.color = new Color(0.4f, 0.9f, 1f, 0.9f);
        Gizmos.DrawWireSphere(p, 0.08f);
        Gizmos.DrawLine(p, p - f.forward * distance + Vector3.up * (distance * Mathf.Sin(startPitch * Mathf.Deg2Rad)));
    }
}
