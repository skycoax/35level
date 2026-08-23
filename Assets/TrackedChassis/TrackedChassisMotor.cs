// =====================================================================================================
//  TrackedChassisMotor.cs
//  WASD driving for the tracked chassis. Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY.
//
//  WHY NOT A RIGIDBODY
//  -------------------
//  A heavily-tuned procedural IK arm rides on this thing and writes its bones in LateUpdate. A dynamic
//  Rigidbody parent would hand the arm an interpolated, physics-stepped pose that changes between
//  FixedUpdate and LateUpdate, and every millimetre of that jitter would show up at the fingertips
//  0.7 m away. The room floor is flat and the vehicle never needs to be pushed by anything, so this
//  drives the transform directly and uses physics only for TESTS: an OverlapBox to refuse a pose that
//  would put the hull inside a wall, and a downward ray to sit on the floor.
//
//  STEERING IS DIFFERENTIAL, AND THE GAUGE IS MEASURED
//  ---------------------------------------------------
//  A tracked vehicle turns because the two belts run at different speeds:
//
//      vL = v + omega * gauge/2        vR = v - omega * gauge/2        (omega > 0 turns right)
//
//  Unity yaw is positive clockwise seen from above, i.e. positive = turning right, so the OUTER (left)
//  track is the fast one. The gauge comes from TrackedChassisRig, which measures it off the two belt
//  centroids - hardcoding it would silently desync the visible track speed from the turn the moment
//  anyone rescales the prefab.
//
//  BLOCKING RESOLVES IN THREE TRIES
//  --------------------------------
//  move+turn, then turn only, then move only. That is what lets the hull slide along a wall instead of
//  welding itself to it, and it costs at most three OverlapBox calls in the frame you are actually
//  touching something.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(TrackedChassisRig))]
[DefaultExecutionOrder(-200)]   // after the rig (-300), before the belts (-150) and the arm IK (0)
public class TrackedChassisMotor : MonoBehaviour
{
    // ------------------------------------------------------------------ input

    [Header("Input (new Input System)")]
    [Tooltip("Uncheck to freeze the vehicle without disabling the component - a mode arbiter can hold " +
             "this while the arm is docked or a cutscene is playing.")]
    public bool driveEnabled = true;

    public Key forwardKey = Key.W;
    public Key backKey = Key.S;
    public Key steerLeftKey = Key.A;
    public Key steerRightKey = Key.D;
    public Key sprintKey = Key.LeftShift;

    [Tooltip("Also accept the arrow keys.")]
    public bool acceptArrowKeys = true;

    // ------------------------------------------------------------------ motion

    [Header("Motion")]
    [Tooltip("Top speed in m/s. A 1.45 m robot at 1.2 m/s crosses the 7.5 m room in about six seconds.")]
    public float maxSpeed = 1.2f;
    [Tooltip("Multiplies maxSpeed while the sprint key is held.")]
    public float sprintMultiplier = 1.8f;
    [Tooltip("Reverse is slower, as a fraction of maxSpeed.")]
    [Range(0.1f, 1f)] public float reverseFraction = 0.55f;

    [Tooltip("m/s^2 while a throttle key is held.")]
    public float acceleration = 3.0f;
    [Tooltip("m/s^2 while no throttle key is held.")]
    public float deceleration = 5.0f;

    [Tooltip("Top yaw rate in deg/s when turning on the spot.")]
    public float maxTurnRate = 100f;
    [Tooltip("deg/s^2 for the yaw rate to reach its target.")]
    public float turnAcceleration = 480f;
    [Tooltip("Yaw rate at full speed as a fraction of maxTurnRate. Below 1 the vehicle turns tighter " +
             "when crawling than when charging, which is what a tracked machine actually does.")]
    [Range(0.1f, 1f)] public float turnRateAtTopSpeed = 0.55f;

    // ------------------------------------------------------------------ ground and blocking

    [Header("Ground and gravity")]
    public bool stickToGround = true;
    [Tooltip("Layers treated as drivable floor.")]
    public LayerMask groundMask = ~0;
    [Tooltip("Ray starts this far above the hull origin.")]
    public float groundProbeUp = 0.60f;
    [Tooltip("and reaches this far below it.")]
    public float groundProbeDown = 1.20f;
    [Tooltip("Metres per second the hull settles onto a floor that is slightly HIGHER than it - driving " +
             "up a kerb. Dropping is handled by gravity instead, so this only smooths climbs.")]
    public float groundSnapSpeed = 6f;

    [Tooltip("The hull falls when there is no floor under it. Integrated here rather than handed to a " +
             "Rigidbody: a dynamic body would give the IK arm a physics-stepped, interpolated parent " +
             "pose and every millimetre of that jitter shows up 0.7 m away at the fingertips.")]
    public bool useGravity = true;
    public float gravity = -9.81f;
    [Tooltip("Terminal velocity, m/s. Caps how far one frame can tunnel through thin geometry.")]
    public float maxFallSpeed = 25f;
    [Tooltip("A floor further below than this is a drop, not a step: the hull leaves the ground and " +
             "falls instead of being glued down to it.")]
    public float maxStepDown = 0.12f;
    [Tooltip("Tracks off the ground have nothing to push against, so throttle and steering do not " +
             "respond mid-air. Momentum is kept.")]
    public bool noControlWhileAirborne = true;

    [Header("Blocking")]
    public bool blockOnObstacles = true;
    [Tooltip("Layers that stop the hull. Leave the floor layer IN here only if the floor collider does " +
             "not overlap the hull box - it normally does, so exclude it.")]
    public LayerMask obstacleMask = ~0;
    [Tooltip("Shrinks the test box on every axis so the hull can pass gaps exactly its own size and " +
             "does not weld itself to a wall it is already touching.")]
    public float collisionSkin = 0.04f;
    [Tooltip("Raise the test box off the floor by this much so the floor collider is never a blocker.")]
    public float collisionFloorLift = 0.05f;

    [Header("Debug")]
    public bool drawGizmos = true;
    public bool logBlocking = false;
    [Tooltip("The first time a movement key is held and the hull does not move, log exactly which of the " +
             "four gates stopped it. Once per session, so it cannot flood.")]
    public bool logWhyNotMoving = true;

    // ------------------------------------------------------------------ outputs

    /// <summary>Signed forward speed, m/s.</summary>
    public float Speed { get { return _speed; } }
    /// <summary>Signed yaw rate, deg/s, positive turning right.</summary>
    public float YawRateDeg { get { return _yawRate; } }
    /// <summary>Belt surface speed of the left track, m/s. Feeds TrackedChassisAnimator.</summary>
    public float LeftTrackSpeed { get { return _vL; } }
    /// <summary>Belt surface speed of the right track, m/s.</summary>
    public float RightTrackSpeed { get { return _vR; } }
    /// <summary>True while either belt is moving fast enough to be worth animating.</summary>
    public bool IsMoving { get { return Mathf.Abs(_vL) > 1e-3f || Mathf.Abs(_vR) > 1e-3f; } }
    /// <summary>True on the frames a wall refused the requested pose.</summary>
    public bool IsBlocked { get { return _blocked; } }

    // ------------------------------------------------------------------ state

    TrackedChassisRig _rig;
    float _speed, _yawRate, _vL, _vR;
    bool _blocked;
    float _vertVel;
    bool _grounded = true, _landedThisFrame, _explained;
    Vector3 _boxCentreLocal, _boxHalfLocal;
    readonly Collider[] _hits = new Collider[24];
    readonly RaycastHit[] _rayHits = new RaycastHit[8];
    readonly List<Collider> _own = new List<Collider>();

    /// <summary>True while the tracks are on something.</summary>
    public bool IsGrounded { get { return _grounded; } }
    /// <summary>Signed vertical speed, m/s. Negative is falling.</summary>
    public float VerticalSpeed { get { return _vertVel; } }
    /// <summary>True on the single frame the hull touches down after a fall.</summary>
    public bool LandedThisFrame { get { return _landedThisFrame; } }

    void Awake()
    {
        _rig = GetComponent<TrackedChassisRig>();
        if (_rig != null && !_rig.IsReady) _rig.Measure();

        MeasureBox();
        _own.Clear();
        GetComponentsInChildren(true, _own);
    }

    /// <summary>
    /// Local-space AABB of every renderer under this transform. Computed here rather than taken from
    /// the rig hull size because the box also needs a CENTRE, and the model origin sits on the ground
    /// rather than in the middle of the hull.
    /// </summary>
    void MeasureBox()
    {
        var rends = GetComponentsInChildren<Renderer>(true);
        if (rends.Length == 0)
        {
            _boxCentreLocal = Vector3.up * 0.25f;
            _boxHalfLocal = new Vector3(0.4f, 0.25f, 0.6f);
            return;
        }

        Vector3 mn = Vector3.one * float.MaxValue, mx = Vector3.one * float.MinValue;
        Matrix4x4 w2l = transform.worldToLocalMatrix;
        foreach (Renderer r in rends)
        {
            Bounds b = r.bounds;
            Vector3 c = b.center, e = b.extents;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = c + new Vector3(
                    ((i & 1) == 0 ? -e.x : e.x),
                    ((i & 2) == 0 ? -e.y : e.y),
                    ((i & 4) == 0 ? -e.z : e.z));
                Vector3 lp = w2l.MultiplyPoint3x4(corner);
                mn = Vector3.Min(mn, lp);
                mx = Vector3.Max(mx, lp);
            }
        }

        // lift the underside so the floor collider is never what blocks us
        mn.y += collisionFloorLift;
        if (mx.y < mn.y) mx.y = mn.y;

        _boxCentreLocal = (mn + mx) * 0.5f;
        _boxHalfLocal = Vector3.Max((mx - mn) * 0.5f - Vector3.one * collisionSkin, Vector3.one * 0.01f);
    }

    // ------------------------------------------------------------------ frame

    void Update()
    {
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        if (dt > 0.1f) dt = 0.1f;               // a hitch must not teleport the hull through a wall

        _landedThisFrame = false;

        // Raw input, read before driveEnabled can mask it - otherwise "no input" and "input refused"
        // look identical from the outside, and those are the two most common reasons for a robot that
        // will not move.
        Keyboard kb = Keyboard.current;
        bool anyKey = kb != null &&
            (Held(forwardKey) || Held(backKey) || Held(steerLeftKey) || Held(steerRightKey) ||
             (acceptArrowKeys && (kb.upArrowKey.isPressed || kb.downArrowKey.isPressed ||
                                  kb.leftArrowKey.isPressed || kb.rightArrowKey.isPressed)));

        float throttle, steer;
        ReadInput(out throttle, out steer);

        if (logWhyNotMoving && anyKey && !_explained)
        {
            _explained = true;
            string why =
                !driveEnabled ? "driveEnabled is FALSE - RobotDriveMode is in Work mode, or the assembly has not run" :
                (noControlWhileAirborne && !_grounded) ? "the hull is AIRBORNE - the ground probe found nothing within " +
                    (groundProbeUp + groundProbeDown).ToString("F2") + " m" :
                _blocked ? "an obstacle box refused the move" :
                "input reached the motor - if it still looks stuck, the hull IS moving and something else is wrong";
            Debug.Log("[TrackedChassisMotor] key held, state: " + why +
                      "\n  driveEnabled=" + driveEnabled + " grounded=" + _grounded + " blocked=" + _blocked +
                      " speed=" + _speed.ToString("F3") + " vertVel=" + _vertVel.ToString("F3") +
                      "\n  pos=" + transform.position.ToString("F3"), this);
        }

        // Tracks in the air have nothing to bite on. Keep the momentum, refuse the input.
        if (noControlWhileAirborne && !_grounded) { throttle = 0f; steer = 0f; }

        // ---- longitudinal ----
        float top = maxSpeed * (Held(sprintKey) ? sprintMultiplier : 1f);
        float wanted = throttle >= 0f ? throttle * top : throttle * top * reverseFraction;
        float rate = Mathf.Approximately(throttle, 0f) ? deceleration : acceleration;
        _speed = Mathf.MoveTowards(_speed, wanted, rate * dt);

        // ---- yaw ----
        float speedFrac = top > 1e-4f ? Mathf.Clamp01(Mathf.Abs(_speed) / top) : 0f;
        float turnCap = maxTurnRate * Mathf.Lerp(1f, turnRateAtTopSpeed, speedFrac);
        float wantedYaw = steer * turnCap;
        _yawRate = Mathf.MoveTowards(_yawRate, wantedYaw, turnAcceleration * dt);

        // ---- propose a pose, then let the world veto it ----
        Vector3 p0 = transform.position;
        Quaternion r0 = transform.rotation;

        float dYaw = _yawRate * dt;
        Vector3 dPos = transform.forward * (_speed * dt);

        _blocked = false;
        if (!TryPose(p0 + dPos, r0 * Quaternion.Euler(0f, dYaw, 0f)))
        {
            _blocked = true;
            if (!TryPose(p0, r0 * Quaternion.Euler(0f, dYaw, 0f)))         // turn in place
            {
                if (!TryPose(p0 + dPos, r0))                               // straight on
                {
                    _speed = 0f;
                    _yawRate = 0f;
                }
                else _yawRate = 0f;
            }
            else _speed = 0f;

            if (logBlocking) Debug.Log("[TrackedChassisMotor] blocked", this);
        }

        if (stickToGround || useGravity) UpdateVertical(dt);

        // ---- belt speeds for the animator ----
        float gauge = _rig != null ? _rig.TrackGauge : 0f;
        float half = gauge * 0.5f;
        float omega = _yawRate * Mathf.Deg2Rad;        // positive = turning right
        _vL = _speed + omega * half;                   // outer track on a right turn
        _vR = _speed - omega * half;
    }

    void ReadInput(out float throttle, out float steer)
    {
        throttle = 0f;
        steer = 0f;
        if (!driveEnabled || GamePause.IsPaused) return;

        Keyboard k = Keyboard.current;
        if (k == null) return;

        if (Held(forwardKey) || (acceptArrowKeys && k.upArrowKey.isPressed)) throttle += 1f;
        if (Held(backKey) || (acceptArrowKeys && k.downArrowKey.isPressed)) throttle -= 1f;
        if (Held(steerRightKey) || (acceptArrowKeys && k.rightArrowKey.isPressed)) steer += 1f;
        if (Held(steerLeftKey) || (acceptArrowKeys && k.leftArrowKey.isPressed)) steer -= 1f;
    }

    static bool Held(Key key)
    {
        Keyboard k = Keyboard.current;
        if (k == null || key == Key.None) return false;
        return k[key].isPressed;
    }

    /// <summary>Applies the pose if nothing solid is already there. Returns whether it was applied.</summary>
    bool TryPose(Vector3 pos, Quaternion rot)
    {
        if (blockOnObstacles && Overlaps(pos, rot))
        {
            // ESCAPE HATCH. This mover vetoes, it does not depenetrate: it can only ever refuse to
            // ENTER an overlapping pose. That is sound while the pose we are standing in is itself
            // legal - and a dead end the moment it is not. If the chassis ever ends up inside
            // something (a door swung shut on it, a collider was built where it was parked, it was
            // dropped into geometry) then every candidate overlaps, all three fallbacks below fail,
            // speed and yaw are zeroed, and the machine is frozen for the rest of the session with no
            // input that can free it. Being stuck is exactly when the driver has to be let through.
            if (!Overlaps(transform.position, transform.rotation)) return false;
        }
        transform.SetPositionAndRotation(pos, rot);
        return true;
    }

    bool Overlaps(Vector3 pos, Quaternion rot)
    {
        // lossyScale, not localScale: _boxLocal was derived from world renderer bounds through
        // worldToLocalMatrix, so it is already in THIS transform frame and any ancestor scale has to be
        // reapplied to get back to world metres.
        Vector3 centre = pos + rot * Vector3.Scale(_boxCentreLocal, transform.lossyScale);
        Vector3 half = Vector3.Scale(_boxHalfLocal, AbsScale(transform.lossyScale));

        int n = Physics.OverlapBoxNonAlloc(centre, half, _hits, rot, obstacleMask,
                                           QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            Collider c = _hits[i];
            if (c == null) continue;
            if (c.transform.IsChildOf(transform)) continue;     // ourselves, the arm, anything we carry
            return true;
        }
        return false;
    }

    static Vector3 AbsScale(Vector3 s)
    {
        return new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
    }

    /// <summary>
    /// Ground following and falling are the same problem seen from two sides: how far below the hull is
    /// the floor? Within maxStepDown it is a step and the hull is carried onto it; beyond that it is a
    /// drop and gravity takes over until the ground comes back up to meet it. Doing it here rather than
    /// with a Rigidbody keeps the vertical channel single-writer, which matters because the arm on top
    /// is posed from this transform every LateUpdate.
    /// </summary>
    void UpdateVertical(float dt)
    {
        Vector3 p = transform.position;

        float floorY;
        bool haveFloor = ProbeFloor(p, out floorY);

        if (haveFloor && p.y - floorY <= maxStepDown && _vertVel <= 0f)
        {
            // on (or stepping onto) the floor
            if (!_grounded && _vertVel < -0.5f) _landedThisFrame = true;
            _grounded = true;
            _vertVel = 0f;
            p.y = floorY > p.y && groundSnapSpeed > 0f
                ? Mathf.MoveTowards(p.y, floorY, groundSnapSpeed * dt)   // climbing a kerb: ease up
                : floorY;                                                // otherwise sit exactly on it
        }
        else if (useGravity)
        {
            _grounded = false;
            _vertVel = Mathf.Max(_vertVel + gravity * dt, -Mathf.Abs(maxFallSpeed));
            p.y += _vertVel * dt;

            // do not fall THROUGH the floor in one frame
            if (haveFloor && p.y < floorY) { p.y = floorY; _vertVel = 0f; _grounded = true; _landedThisFrame = true; }
        }
        else if (haveFloor)
        {
            _grounded = true;
            p.y = groundSnapSpeed <= 0f ? floorY : Mathf.MoveTowards(p.y, floorY, groundSnapSpeed * dt);
        }

        transform.position = p;
    }

    bool ProbeFloor(Vector3 p, out float y)
    {
        y = p.y;
        Vector3 origin = p + Vector3.up * groundProbeUp;
        float len = groundProbeUp + groundProbeDown;

        int n = Physics.RaycastNonAlloc(new Ray(origin, Vector3.down), _rayHits, len,
                                        groundMask, QueryTriggerInteraction.Ignore);
        bool found = false;
        float best = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            if (_rayHits[i].collider == null) continue;
            if (_rayHits[i].collider.transform.IsChildOf(transform)) continue;   // ourselves and the arm
            if (_rayHits[i].point.y > best) { best = _rayHits[i].point.y; found = true; }
        }
        if (found) y = best;
        return found;
    }

    // ------------------------------------------------------------------ gizmos

    void OnDrawGizmosSelected()
    {
        if (!drawGizmos) return;
        if (_boxHalfLocal == Vector3.zero) MeasureBox();

        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, AbsScale(transform.lossyScale));
        Gizmos.color = _blocked ? new Color(1f, 0.3f, 0.2f, 0.9f) : new Color(0.3f, 0.9f, 1f, 0.6f);
        Gizmos.DrawWireCube(_boxCentreLocal, _boxHalfLocal * 2f);
        Gizmos.matrix = Matrix4x4.identity;

        Gizmos.color = new Color(1f, 0.85f, 0.2f, 0.9f);
        Vector3 o = transform.position + Vector3.up * groundProbeUp;
        Gizmos.DrawLine(o, o + Vector3.down * (groundProbeUp + groundProbeDown));
    }
}
