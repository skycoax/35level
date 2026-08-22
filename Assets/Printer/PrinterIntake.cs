// =====================================================================================================
//  PrinterIntake.cs
//  The recycling hatch: a flush tray on the bench with a hinged lid. Put a Grabbable in it and the lid
//  shuts on the prop, shreds it and credits PrinterFilament. Unity 6000.5 / URP. No namespace.
//
//  WHY THE HATCH IS FLUSH WITH THE BENCH AND NOT A BIN YOU DROP INTO
//  -----------------------------------------------------------------
//  Because the arm physically cannot drop into a raised bin. RobotArmGripper's release is not a drop:
//  ComputePlaceClearance() lowers the held prop until its LOWEST measured corner sits placeGap above
//  ik.deskHeight, and there is no raycast anywhere in that path - the gripper has no idea what is
//  underneath. Aim at a bucket and the prop is lowered straight THROUGH it to the desk plane. So the
//  intake is a tray whose floor IS the desk plane: the gripper's ordinary place move lands a prop in
//  it correctly, with no cooperation from the gripper and no edits to it.
//
//  The walls exist so a printed sphere cannot roll back out; they are 12 mm high and the interior is
//  wider than the widest prop by more than a prop's radius, so a release near the middle never lands
//  overlapping one. That matters: RobotArmGripper carries with detectCollisions = false and restores
//  it at Detach, so a prop released INSIDE a wall would be ejected by the depenetration solver on the
//  first physics step.
//
//  THE LID IS THE FEEDBACK, NOT DECORATION
//  ---------------------------------------
//  It opens when the arm brings a prop within range and shuts as the prop is eaten. Those are the only
//  two things the player needs told - "this is where material goes" and "it took it" - and the lid
//  says both without a word of UI. The stock it produced is on the printer's CRT.
//
//  SENSING IS A BOX OVERLAP, NOT A TRIGGER
//  ---------------------------------------
//  A trigger volume would be wrong twice over. A carried prop has detectCollisions = false, so it
//  raises no trigger events at all until the frame it is released; and the gripper's own candidate
//  search is an OverlapSphere with QueryTriggerInteraction.Collide, so a trigger sitting on the bench
//  would be pulled into ITS query every frame as well. A polled OverlapBox that ignores triggers sees
//  exactly what is really lying in the tray and is invisible to everyone else.
//
//  SHREDDING SETS allowGrab = false FIRST
//  --------------------------------------
//  Grabbable.allowGrab is a public field and turning it off removes the prop from the gripper's
//  candidate search on the very next Update (CanBeGrabbed gates it before highlight is even
//  considered). Without that, the arm could re-grab a prop that is half-eaten and carry a shrinking
//  object around the room.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("3D Printer/Printer Intake")]
public class PrinterIntake : MonoBehaviour
{
    // ------------------------------------------------------------------------------------ references
    [Header("References (wired by Tools > 3D Printer > Build Printer Rig)")]
    [Tooltip("Ledger that receives the recovered filament. Without it the hatch still animates but " +
             "eats nothing, which is the safe failure.")]
    public PrinterFilament filament;

    [Tooltip("Gripper whose approach opens the lid. Left empty, the first one in the scene is adopted.")]
    public RobotArmGripper gripper;

    [Tooltip("The flap. Rotated about its own local X from closedAngle to openAngle. Its pivot must be " +
             "at the hinge line, i.e. along the tray's back edge, not at the flap's centre.")]
    public Transform lidHinge;

    // -------------------------------------------------------------------------------------- geometry
    [Header("Tray volume (local metres, centred on this transform)")]
    [Tooltip("Half-size of the catch volume across the bench. Make it comfortably wider than the " +
             "widest prop: a release that lands overlapping a wall gets flung out by the physics " +
             "depenetration pass the moment the gripper hands collisions back.")]
    public Vector2 interiorHalfExtents = new Vector2(0.105f, 0.085f);

    [Tooltip("How far above this transform the catch volume reaches. Anything taller than this sitting " +
             "in the tray is still caught, because the test is against the prop's collider bounds.")]
    [Range(0.02f, 0.4f)] public float interiorHeight = 0.11f;

    [Tooltip("Physics layers searched for deposits. Everything is correct here: the filter that " +
             "matters is Grabbable.FromCollider, not the layer.")]
    public LayerMask depositMask = ~0;

    [Tooltip("Overlap buffer size. This is NOT 'how many props fit in the tray' - it is how many " +
             "colliders of ANY kind the query may return, and OverlapBoxNonAlloc silently truncates " +
             "at the buffer length in no particular order. The tray's own floor and four walls already " +
             "take five slots, so a buffer sized for the props alone drops the prop the moment anything " +
             "else parks nearby. Twenty-four leaves room; the component warns if it ever fills up.")]
    [Range(4, 64)] public int maxOverlapResults = 24;

    // ----------------------------------------------------------------------------------------- timing
    [Header("Timing")]
    [Tooltip("Seconds a prop must sit still in the tray before the hatch commits to eating it. This is " +
             "the player's window to change their mind and pick it back up.")]
    [Range(0f, 3f)] public float settleSeconds = 0.45f;

    [Tooltip("Seconds the shred takes: the prop sinks and shrinks to nothing over this long, and the " +
             "filament is credited at the end, not the start.")]
    [Range(0.1f, 4f)] public float shredSeconds = 0.75f;

    [Tooltip("Seconds the lid takes to travel end to end.")]
    [Range(0.05f, 2f)] public float lidSeconds = 0.35f;

    // -------------------------------------------------------------------------------------------- lid
    [Header("Lid")]
    [Tooltip("Local X angle of lidHinge with the hatch shut.")]
    public float closedAngle;

    [Tooltip("Local X angle of lidHinge with the hatch open. The flap hangs on the hinge's -Z side, " +
             "so a POSITIVE angle lifts its free edge up and back over the rear wall; a negative one " +
             "would swing it down through the bench.")]
    public float openAngle = 105f;

    [Tooltip("How close the gripper must bring a held prop, measured horizontally from the tray centre, " +
             "before the lid opens to receive it.")]
    [Range(0.05f, 1f)] public float openRange = 0.32f;

    [Tooltip("ON: the hatch also opens whenever something loose is lying in the tray, so a prop the " +
             "player wants back is never trapped under a shut lid.")]
    public bool openForLooseProps = true;

    // ==================================================================================== runtime state
    Collider[] _overlap;

    Grabbable _pending;             // sitting in the tray, waiting out settleSeconds
    float _settleTimer;

    Grabbable _shredding;           // being eaten right now
    Transform _shredTransform;
    Vector3 _shredStartScale;
    Vector3 _shredStartPos;
    float _shredTimer;
    float _shredGrams;
    int _shredChannel = -1;

    float _lid01;                   // 0 shut .. 1 open

    bool _warnedTruncated;
    float _lastDepositGrams;
    int _lastDepositChannel = -1;
    float _lastDepositAt = -999f;

    // ========================================================================================= public
    /// <summary>Lid travel, 0 shut .. 1 open. The builder's gizmos and the CRT both read this.</summary>
    public float Lid01 { get { return _lid01; } }

    /// <summary>True while a prop is being shredded.</summary>
    public bool IsShredding { get { return _shredding != null; } }

    /// <summary>Shred progress, 0 .. 1. Zero when nothing is being eaten.</summary>
    public float Shred01
    {
        get { return (_shredding != null) ? Mathf.Clamp01(_shredTimer / Mathf.Max(0.01f, shredSeconds)) : 0f; }
    }

    /// <summary>Grams recovered from the last completed deposit.</summary>
    public float LastDepositGrams { get { return _lastDepositGrams; } }

    /// <summary>Filament channel the last deposit went to, or -1 if nothing has been eaten yet.</summary>
    public int LastDepositChannel { get { return _lastDepositChannel; } }

    /// <summary>Seconds since the last deposit completed. Huge before the first one.</summary>
    public float SecondsSinceDeposit { get { return Time.time - _lastDepositAt; } }

    /// <summary>A prop is lying in the tray waiting out its settle time.</summary>
    public bool HasPendingProp { get { return _pending != null; } }

    // ========================================================================================== setup
    void Reset()
    {
    }

    void OnValidate()
    {
        // No scene-wide searches here: Unity forbids them while it is serialising, and OnValidate runs
        // inside that window on every domain reload.
        if (interiorHalfExtents.x < 0.01f) interiorHalfExtents.x = 0.01f;
        if (interiorHalfExtents.y < 0.01f) interiorHalfExtents.y = 0.01f;
    }

    void Awake()
    {
        ResolveScene();
        _overlap = new Collider[Mathf.Max(4, maxOverlapResults)];
        _lid01 = 0f;
        ApplyLid();
    }

    void ResolveScene()
    {
        if (gripper == null) gripper = FindAnyObjectByType<RobotArmGripper>();
        if (filament == null) filament = FindAnyObjectByType<PrinterFilament>();
    }

    // ========================================================================================== frame
    void Update()
    {
        float dt = Time.deltaTime;

        if (_shredding != null) StepShred(dt);
        else StepSensing(dt);

        StepLid(dt);
    }

    // ------------------------------------------------------------------------------------ deposit scan
    void StepSensing(float dt)
    {
        Grabbable found = FindLooseProp();

        if (found != _pending)
        {
            _pending = found;
            _settleTimer = 0f;
            return;
        }

        if (_pending == null) return;

        // Still held, or picked back up mid-countdown: the window resets rather than firing late.
        if (_pending.IsHeld)
        {
            _pending = null;
            _settleTimer = 0f;
            return;
        }

        _settleTimer += dt;
        if (_settleTimer >= settleSeconds) BeginShred(_pending);
    }

    /// <summary>
    /// The nearest un-held Grabbable whose grip point lies inside the tray volume. Triggers are
    /// ignored, so this can never see a marker volume someone else put on the bench.
    /// </summary>
    Grabbable FindLooseProp()
    {
        if (_overlap == null) return null;

        Vector3 centre = transform.TransformPoint(new Vector3(0f, interiorHeight * 0.5f, 0f));
        Vector3 half = new Vector3(interiorHalfExtents.x, interiorHeight * 0.5f, interiorHalfExtents.y);

        int n = Physics.OverlapBoxNonAlloc(centre, half, _overlap, transform.rotation,
                                           depositMask.value, QueryTriggerInteraction.Ignore);

        // A full buffer means the query was truncated and the prop may simply not be in the results.
        // Silent truncation reads exactly like "the hatch is broken", so say it once and move on.
        if (n >= _overlap.Length && !_warnedTruncated)
        {
            _warnedTruncated = true;
            Debug.LogWarning("[PrinterIntake] Deposit scan filled its " + _overlap.Length +
                             "-collider buffer, so results were truncated and a prop in the tray can " +
                             "be missed. Raise maxOverlapResults, or narrow depositMask to the layer " +
                             "the props are on.", this);
        }

        Grabbable best = null;
        float bestDist = float.MaxValue;

        for (int i = 0; i < n; i++)
        {
            Grabbable g = Grabbable.FromCollider(_overlap[i]);
            if (g == null || g == _shredding) continue;
            if (g.IsHeld || !g.allowGrab || !g.isActiveAndEnabled) continue;

            // The grip point, not the collider, decides: a prop merely brushing a wall from outside
            // has a collider in the box but its centre is not in the tray.
            Vector3 local = transform.InverseTransformPoint(g.GripPointWorld);
            if (Mathf.Abs(local.x) > interiorHalfExtents.x) continue;
            if (Mathf.Abs(local.z) > interiorHalfExtents.y) continue;
            if (local.y < -0.04f || local.y > interiorHeight) continue;

            float d = local.sqrMagnitude;
            if (d >= bestDist) continue;
            bestDist = d;
            best = g;
        }

        return best;
    }

    // ----------------------------------------------------------------------------------------- shred
    void BeginShred(Grabbable prop)
    {
        if (prop == null) return;

        _shredding = prop;
        _shredTransform = prop.BodyTransform;
        _shredStartScale = _shredTransform.localScale;
        _shredStartPos = _shredTransform.position;
        _shredTimer = 0f;
        _pending = null;
        _settleTimer = 0f;

        _shredGrams = 0f;
        _shredChannel = -1;
        if (filament != null) _shredGrams = filament.QuoteDeposit(prop, out _shredChannel);

        // Off the gripper's menu from the next Update: CanBeGrabbed gates the candidate search before
        // anything else, so this cannot be picked back up half-eaten.
        prop.allowGrab = false;

        Rigidbody body = prop.Body;
        if (body != null)
        {
            // Kinematic for the descent: a dynamic body would fight the scripted sink and skitter on
            // the tray floor while it shrinks.
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.isKinematic = true;
        }
    }

    void StepShred(float dt)
    {
        if (_shredding == null || _shredTransform == null) { FinishShred(); return; }

        _shredTimer += dt;
        float t = Mathf.Clamp01(_shredTimer / Mathf.Max(0.01f, shredSeconds));

        // Sink into the tray while shrinking, so the prop reads as going somewhere rather than as
        // fading out. Cubic ease-in: nothing visibly happens until the lid is most of the way down.
        float ease = t * t * t;
        _shredTransform.localScale = _shredStartScale * Mathf.Max(0.02f, 1f - ease);
        _shredTransform.position = _shredStartPos + Vector3.down * (interiorHeight * 0.9f * ease);

        if (t >= 1f) FinishShred();
    }

    void FinishShred()
    {
        if (_shredding != null)
        {
            if (filament != null && _shredChannel >= 0 && _shredGrams > 0f)
            {
                float taken = filament.Credit(_shredChannel, _shredGrams);
                _lastDepositGrams = taken;
                _lastDepositChannel = _shredChannel;
                _lastDepositAt = Time.time;
            }

            GameObject go = _shredding.BodyTransform != null ? _shredding.BodyTransform.gameObject
                                                            : _shredding.gameObject;
            Destroy(go);
        }

        _shredding = null;
        _shredTransform = null;
        _shredTimer = 0f;
        _shredGrams = 0f;
        _shredChannel = -1;
    }

    // ------------------------------------------------------------------------------------------- lid
    void StepLid(float dt)
    {
        bool wantOpen = false;

        if (_shredding == null)
        {
            if (gripper != null && gripper.isActiveAndEnabled && gripper.IsHolding)
            {
                Vector3 d = gripper.JawMidpointWorld - transform.position;
                d.y = 0f;
                if (d.magnitude <= openRange) wantOpen = true;
            }

            if (openForLooseProps && _pending != null) wantOpen = true;
        }

        float target = wantOpen ? 1f : 0f;
        _lid01 = Mathf.MoveTowards(_lid01, target, dt / Mathf.Max(0.05f, lidSeconds));
        ApplyLid();
    }

    void ApplyLid()
    {
        if (lidHinge == null) return;
        // Smoothstep, so the flap settles instead of stopping dead against its own stop.
        float s = _lid01 * _lid01 * (3f - 2f * _lid01);
        float angle = Mathf.Lerp(closedAngle, openAngle, s);
        Vector3 e = lidHinge.localEulerAngles;
        lidHinge.localEulerAngles = new Vector3(angle, e.y, e.z);
    }

    // ========================================================================================= gizmos
    void OnDrawGizmosSelected()
    {
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        Gizmos.color = new Color(0.3f, 0.9f, 1f, 0.8f);
        Gizmos.DrawWireCube(new Vector3(0f, interiorHeight * 0.5f, 0f),
                            new Vector3(interiorHalfExtents.x * 2f, interiorHeight, interiorHalfExtents.y * 2f));
        Gizmos.matrix = Matrix4x4.identity;

        Gizmos.color = new Color(1f, 0.6f, 0.2f, 0.35f);
        Gizmos.DrawWireSphere(transform.position, openRange);
    }
}
