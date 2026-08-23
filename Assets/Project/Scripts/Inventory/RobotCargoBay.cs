// =====================================================================================================
//  RobotCargoBay.cs
//  The hatch on the robot's back. Drop a prop in with the claw and it is swallowed into RobotInventory;
//  reach into it with an empty claw and the last thing swallowed comes back out.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY. No namespace.
//
//  BOTH DIRECTIONS ARE DRIVEN BY THE CLAW, WHICH IS THE WHOLE POINT
//  ---------------------------------------------------------------
//  Storing needs no input at all: put the prop down inside the bay, let go, and after settleSeconds it
//  is absorbed. Retrieving cannot be input-free - "the claw is near the bay" is true every time the
//  robot is idle - so it takes the one signal the operator already has: a fresh press of the grip
//  button with the jaw inside the bay and nothing in it. The item is placed at the bay mouth, where the
//  claw then picks it up through the ordinary Grabbable path.
//
//  WHY DEPOSIT IS POLLED AND DELAYED
//  ---------------------------------
//  PrinterIntake solves the identical problem the identical way, and for the same reason: a prop is
//  "in the bay" for one frame while it is being carried THROUGH the bay to somewhere else, and a
//  trigger would eat it. Requiring the prop to sit still, unheld, inside the volume for settleSeconds
//  makes carrying something over the robot safe and makes the deposit deliberate.
//
//  THE THREE WAYS THIS COULD EAT ITS OWN TAIL, AND WHY IT DOES NOT
//  --------------------------------------------------------------
//   1. Eject, then instantly re-absorb. The ejected prop lands AT the bay mouth, inside the volume.
//      _justEjected holds a reference that the deposit scan skips until that prop has left the volume
//      once - a timer would be a guess, this is exact.
//   2. Deposit, then instantly eject. Releasing a prop into the bay ends with the grip button going up,
//      and the operator's next press - still standing over the bay - would pull it straight back out.
//      An eject must be ARMED, and arming requires the jaw to have been outside the eject zone since
//      the last deposit.
//   3. Absorbing the prop the claw is still holding. RobotInventory.TryStore refuses held props, and
//      the scan skips them too, so a prop resting in the bay but latched by the claw is never taken.
// =====================================================================================================

using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[AddComponentMenu("Lab/Robot Cargo Bay")]
[DefaultExecutionOrder(200)]   // after RobotArmGripper (100) has posed the jaw this frame
public class RobotCargoBay : MonoBehaviour
{
    // -------------------------------------------------------------------------------------- wiring
    [Header("Wiring (left empty, found automatically)")]
    [Tooltip("Left empty, a RobotInventory on this object or an ancestor, then anywhere in the scene.")]
    public RobotInventory inventory;

    [Tooltip("Left empty, the first RobotArmGripper in the scene, re-resolved if it is replaced.")]
    public RobotArmGripper gripper;

    [Tooltip("Where an ejected prop is placed. Left empty, the top face of the bay volume. Put it " +
             "somewhere the claw can actually reach, or items go in and never come out.")]
    public Transform ejectPoint;

    // ------------------------------------------------------------------------------------- volume
    [Header("Bay volume (local space)")]
    public Vector3 bayCenter = Vector3.zero;
    public Vector3 baySize = new Vector3(0.22f, 0.16f, 0.26f);

    // ------------------------------------------------------------------------------------ deposit
    [Header("Deposit")]
    [Tooltip("Layers the deposit scan considers.")]
    public LayerMask depositMask = ~0;

    [Tooltip("Seconds a prop must sit still and unheld inside the bay before it is swallowed.")]
    [Range(0f, 3f)] public float settleSeconds = 0.4f;

    [Tooltip("Seconds between deposit scans.")]
    [Range(0.02f, 1f)] public float scanInterval = 0.1f;

    [Tooltip("Buffer size for the bay overlap query.")]
    [Range(4, 64)] public int maxOverlapResults = 16;

    // -------------------------------------------------------------------------------------- eject
    [Header("Eject")]
    [Tooltip("How close the jaw midpoint has to be to the bay centre for a grip press to pull the " +
             "last stored item back out.")]
    [Range(0.03f, 0.6f)] public float ejectReach = 0.16f;

    [Tooltip("Refuse to eject while the claw is carrying something - there would be nowhere to put it.")]
    public bool requireEmptyJaw = true;

    [Tooltip("Also allow keys 1..9 to eject a slot directly. Off makes the claw the only way in and " +
             "out; on is a great deal faster to test with.")]
    public bool allowKeyboardEject = true;

    // --------------------------------------------------------------------------------------- debug
    [Header("Debug")]
    public bool drawGizmos = true;
    public bool logEvents = true;

    // ====================================================================================== runtime
    Collider[] _overlap;
    Grabbable _pending;          // sitting in the bay, waiting out settleSeconds
    float _settleTimer;
    float _nextScan;

    Grabbable _justEjected;      // skipped by the scan until it has left the volume once
    bool _ejectArmed = true;     // false from a deposit until the jaw leaves the eject zone
    bool _prevGrip;
    bool _warnedBufferFull;

    // ======================================================================================= public
    /// <summary>World centre of the bay volume.</summary>
    public Vector3 BayCenterWorld { get { return transform.TransformPoint(bayCenter); } }

    /// <summary>Where an ejected prop is placed.</summary>
    public Vector3 EjectPositionWorld
    {
        get
        {
            if (ejectPoint != null) return ejectPoint.position;
            return transform.TransformPoint(bayCenter + new Vector3(0f, baySize.y * 0.5f + 0.03f, 0f));
        }
    }

    /// <summary>The prop currently settling into the bay, or null.</summary>
    public Grabbable Pending { get { return _pending; } }

    /// <summary>Is this world point inside the bay volume?</summary>
    public bool ContainsPoint(Vector3 worldPoint)
    {
        Vector3 local = transform.InverseTransformPoint(worldPoint) - bayCenter;
        Vector3 h = baySize * 0.5f;
        return Mathf.Abs(local.x) <= h.x && Mathf.Abs(local.y) <= h.y && Mathf.Abs(local.z) <= h.z;
    }

    // ======================================================================================== unity
    void Reset()
    {
        inventory = GetComponentInParent<RobotInventory>();
    }

    void OnEnable()
    {
        if (_overlap == null || _overlap.Length != maxOverlapResults)
            _overlap = new Collider[Mathf.Max(4, maxOverlapResults)];
        _pending = null;
        _settleTimer = 0f;
        _nextScan = 0f;
    }

    void LateUpdate()
    {
        if (GamePause.IsPaused) { _prevGrip = false; return; }

        if (inventory == null)
        {
            inventory = GetComponentInParent<RobotInventory>();
            if (inventory == null) inventory = FindFirstObjectByType<RobotInventory>(FindObjectsInactive.Exclude);
            if (inventory == null) return;
        }

        if (Time.time >= _nextScan)
        {
            _nextScan = Time.time + Mathf.Max(0.02f, scanInterval);
            ScanDeposit();
        }

        TickDeposit();
        TickEject();
    }

    // ====================================================================================== deposit
    void ScanDeposit()
    {
        if (_overlap == null) return;

        Vector3 centre = BayCenterWorld;
        Vector3 half = Vector3.Scale(baySize, transform.lossyScale) * 0.5f;
        if (half.x <= 0f || half.y <= 0f || half.z <= 0f) return;

        int n = Physics.OverlapBoxNonAlloc(centre, half, _overlap, transform.rotation,
                                           depositMask.value, QueryTriggerInteraction.Ignore);
        if (n > _overlap.Length)
        {
            n = _overlap.Length;
            if (!_warnedBufferFull)
            {
                _warnedBufferFull = true;
                Debug.LogWarning("[RobotCargoBay] Deposit scan filled its " + _overlap.Length +
                                 " collider buffer; raise maxOverlapResults.", this);
            }
        }

        Grabbable found = null;
        bool sawJustEjected = false;

        for (int i = 0; i < n; i++)
        {
            Grabbable g = Grabbable.FromCollider(_overlap[i]);
            if (g == null) continue;

            if (g == _justEjected) { sawJustEjected = true; continue; }   // still on the way out
            if (g.IsHeld) continue;                                       // the claw still owns it
            if (!ContainsPoint(g.GripPointWorld)) continue;               // clipping the box, not in it

            if (found == null) found = g;
        }

        // The prop we handed back has finally left the volume: it may be deposited again.
        if (!sawJustEjected) _justEjected = null;

        if (found != _pending)
        {
            _pending = found;
            _settleTimer = 0f;
        }
    }

    void TickDeposit()
    {
        if (_pending == null) return;

        // Picked back up mid-settle, or destroyed under us.
        if (!_pending || _pending.IsHeld) { _pending = null; _settleTimer = 0f; return; }

        _settleTimer += Time.deltaTime;
        if (_settleTimer < settleSeconds) return;

        Grabbable prop = _pending;
        _pending = null;
        _settleTimer = 0f;

        if (inventory.IsFull)
        {
            if (logEvents) Debug.Log("[RobotCargoBay] hold full; '" + prop.name + "' left in the bay.", this);
            return;
        }

        if (inventory.TryStore(prop))
        {
            // The operator's next press is still standing over the bay; do not let it undo this.
            _ejectArmed = false;
        }
    }

    // ======================================================================================== eject
    void TickEject()
    {
        if (gripper == null || !gripper.isActiveAndEnabled)
        {
            gripper = FindFirstObjectByType<RobotArmGripper>(FindObjectsInactive.Exclude);
        }

        bool grip = false, jawInReach = false;
        if (gripper != null)
        {
            grip = gripper.GripInputHeld;
            jawInReach = Vector3.Distance(gripper.JawMidpointWorld, BayCenterWorld) <= ejectReach;
        }

        if (!jawInReach) _ejectArmed = true;      // the claw left; the next press is a real request

        bool freshPress = grip && !_prevGrip;
        _prevGrip = grip;

        if (allowKeyboardEject) TickKeyboardEject();

        if (!freshPress || !jawInReach || !_ejectArmed) return;
        if (requireEmptyJaw && gripper != null && gripper.IsHolding) return;
        if (inventory.IsEmpty) return;

        Eject(inventory.TopIndex);
    }

    void TickKeyboardEject()
    {
        Keyboard k = Keyboard.current;
        if (k == null) return;

        int slots = Mathf.Min(9, inventory.Count);
        for (int i = 0; i < slots; i++)
        {
            if (k[(Key)((int)Key.Digit1 + i)].wasPressedThisFrame) { Eject(i); return; }
        }
    }

    void Eject(int index)
    {
        GameObject go = inventory.TryEject(index, EjectPositionWorld, Quaternion.identity);
        if (go == null) return;

        _justEjected = go.GetComponentInChildren<Grabbable>(true);
        _pending = null;
        _settleTimer = 0f;

        if (logEvents) Debug.Log("[RobotCargoBay] handed back '" + go.name + "' at the bay mouth.", this);
    }

    // ======================================================================================= gizmos
    void OnDrawGizmosSelected()
    {
        if (!drawGizmos) return;

        Gizmos.matrix = transform.localToWorldMatrix;
        Gizmos.color = new Color(1f, 0.75f, 0.2f, 0.9f);
        Gizmos.DrawWireCube(bayCenter, baySize);
        Gizmos.matrix = Matrix4x4.identity;

        Gizmos.color = new Color(1f, 0.75f, 0.2f, 0.35f);
        Gizmos.DrawWireSphere(BayCenterWorld, ejectReach);

        Gizmos.color = new Color(0.4f, 1f, 0.6f, 1f);
        Gizmos.DrawWireSphere(EjectPositionWorld, 0.02f);
    }
}
