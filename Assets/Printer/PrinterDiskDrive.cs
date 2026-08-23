// =====================================================================================================
//  PrinterDiskDrive.cs
//  The slot in the front of the computer. Bring a disk to it with the arm and it takes it, reads it,
//  installs the blueprint into the printer's catalogue and hands the disk back.
//  Unity 6000.5 / URP. No namespace.
//
//  WHY THE DRIVE TAKES THE DISK INSTEAD OF THE PLAYER PUTTING IT IN
//  ----------------------------------------------------------------
//  Because releasing a prop into a slot is not a thing this arm can do. RobotArmGripper's release is
//  not a drop: ComputePlaceClearance lowers the held prop until its lowest corner sits placeGap above
//  ik.deskHeight, with no raycast anywhere in the path. Let go in front of the drive and the disk is
//  lowered straight past it onto the desk. The recycling hatch works around this by being a tray whose
//  floor IS the desk plane; a slot 10 cm up the face of a computer has no such option.
//
//  So the drive reaches out instead. While the arm holds a disk inside the sensing box in front of the
//  slot, the drive calls ForceRelease on the holder and takes ownership of the prop - which is exactly
//  what a real 3.5" mechanism does when you push a disk to the halfway point, and reads as the machine
//  accepting it rather than as the arm performing surgery.
//
//  OWNERSHIP IS A LOAN, NOT A TRANSFER
//  -----------------------------------
//  A taken disk keeps its Grabbable, its collider and its rigidbody. All three are switched off for the
//  duration - allowGrab false so the arm's candidate search and the hatch's deposit scan both drop it,
//  kinematic so the scripted slide is not fought by physics - and switched back on, to the values they
//  had, when the disk comes back out. Nothing is destroyed and nothing is instantiated: the disk that
//  goes in is the disk that comes out, and a scene reload has no state to restore because there is none.
//
//  THE DISK COMES BACK OUT ON THE DESK, NOT OUT OF THE SLOT
//  --------------------------------------------------------
//  The console sits directly in front of this computer, so a disk pushed straight out of the slot lands
//  on the keys - on the SELECT key, specifically, which is the one thing on the bench that must stay
//  clear. The eject animation therefore arcs the disk out and away to a target on open desk, and only
//  gives physics back once it is there. The blueprint stays installed either way: the computer copied
//  it, and taking the disk out of a machine does not un-know what it read.
// =====================================================================================================

using UnityEngine;

/// <summary>What the drive is doing. Read by PrinterScreen; written only by PrinterDiskDrive.</summary>
public enum PrinterDriveState
{
    Empty = 0,
    Pulling = 1,
    Reading = 2,
    Loaded = 3,
    Ejecting = 4,
}

[DisallowMultipleComponent]
[AddComponentMenu("3D Printer/Printer Disk Drive")]
public class PrinterDiskDrive : MonoBehaviour
{
    // ------------------------------------------------------------------------------------ references
    [Header("References (wired by Tools > 3D Printer > Build Disk Drive)")]
    [Tooltip("Machine the blueprint is installed into. Without it the drive still reads disks and still " +
             "shows their page, which is the safe failure: nothing is lost, nothing is printed.")]
    public Printer3DMachine machine;

    [Tooltip("Gripper the disk is taken from. Left empty, the first one in the scene is adopted.")]
    public RobotArmGripper gripper;

    [Tooltip("Where a disk sits when it is all the way in. A child of this object, so moving the drive " +
             "moves the socket with it.")]
    public Transform socket;

    [Tooltip("Where an ejected disk is put down - a clear patch of desk. Empty ejects to the mouth of " +
             "the slot instead, which on this bench drops the disk onto the console keys.")]
    public Transform ejectTarget;

    [Tooltip("The line along the slot. It is the only thing that tells the player where a disk goes, so " +
             "it is driven hard: dark when there is nothing to insert, GREEN the moment the arm picks " +
             "a disk up, solid green when the disk is close enough to be taken, and a working flicker " +
             "while the drive reads. Optional, but without it the slot is a texture.")]
    public Renderer slotGlow;

    [Header("Glow colours")]
    public Color glowIdle = new Color(0.05f, 0.12f, 0.06f);
    public Color glowInvite = new Color(0.15f, 0.95f, 0.35f);
    public Color glowReady = new Color(0.55f, 1f, 0.65f);
    public Color glowBusy = new Color(1f, 0.72f, 0.20f);

    // ---------------------------------------------------------------------------------------- sensing
    [Header("Sensing")]
    [Tooltip("Half-size of the box in FRONT of the slot that a disk is taken from, metres. It has to be " +
             "tall enough to cover the arm's carry height, which is deskHeight + carryClearance.")]
    public Vector3 mouthHalfExtents = new Vector3(0.075f, 0.055f, 0.060f);

    [Tooltip("How far in front of the slot the sensing box is centred, metres.")]
    [Range(0f, 0.3f)] public float mouthDistance = 0.055f;

    [Tooltip("How far ABOVE the slot the sensing box is centred, metres. The arm carries a prop at " +
             "deskHeight + carryClearance and cannot lower it on the way, so the box has to sit where " +
             "the disk actually arrives - which on this bench is a hand's width above the slot itself. " +
             "It also keeps the box clear of the desk, so a disk put down in front of the computer is " +
             "not swallowed the moment it lands.")]
    [Range(-0.2f, 0.3f)] public float mouthOffsetY = 0.09f;

    [Tooltip("Layers a disk can be found on. Narrow it if the bench ever gets crowded.")]
    public LayerMask diskMask = ~0;

    [Tooltip("Colliders one scan can return. A full buffer is reported once and then ignored.")]
    [Range(4, 64)] public int maxOverlapResults = 16;

    // ---------------------------------------------------------------------------------------- timing
    [Header("Timing")]
    [Tooltip("Seconds the disk takes to slide from the player's hand into the slot.")]
    [Range(0.05f, 2f)] public float pullSeconds = 0.55f;

    [Tooltip("Seconds the computer spends reading before the blueprint appears. This is the whole " +
             "drama of the feature: too short and nothing happened, too long and the player has left.")]
    [Range(0.1f, 6f)] public float readSeconds = 1.8f;

    [Tooltip("Seconds the blueprint page stays up after the read finishes. Any browse key dismisses it " +
             "early - see Printer3DMachine.OnConsoleButton.")]
    [Range(0f, 20f)] public float pageSeconds = 6f;

    [Tooltip("Seconds the disk stays in the drive after being read before it is handed back. 0 keeps " +
             "it in until another disk is offered.")]
    [Range(0f, 30f)] public float holdSeconds = 3.5f;

    [Tooltip("Seconds the eject animation takes.")]
    [Range(0.05f, 2f)] public float ejectSeconds = 0.6f;

    // ----------------------------------------------------------------------------------------- debug
    [Header("Debug")]
    [Tooltip("Draw the sensing box even when this object is not selected.")]
    public bool drawMouth;

    // ==================================================================================== runtime state
    PrinterDriveState _state = PrinterDriveState.Empty;
    PrinterDisk _disk;
    Transform _diskTransform;
    Rigidbody _diskBody;

    bool _restoreGrab;
    bool _restoreKinematic;
    bool _restoreDetectCollisions;

    Vector3 _fromPos;
    Quaternion _fromRot;
    float _timer;
    float _pageUntil = -1f;
    float _holdUntil;

    PrinterDisk _offered;                                // this frame's scan result, shared with the glow
    Collider[] _overlap;
    bool _warnedTruncated;
    MaterialPropertyBlock _ledBlock;

    static readonly int s_emissionId = Shader.PropertyToID("_EmissionColor");
    static readonly int s_baseColorId = Shader.PropertyToID("_BaseColor");
    static readonly int s_colorId = Shader.PropertyToID("_Color");

    // ======================================================================================== readouts
    /// <summary>What the drive is doing.</summary>
    public PrinterDriveState State { get { return _state; } }

    /// <summary>The disk in the mechanism, or null.</summary>
    public PrinterDisk Disk { get { return _disk; } }

    /// <summary>0..1 through the read, for the CRT's progress bar.</summary>
    public float Read01
    {
        get
        {
            if (_state != PrinterDriveState.Reading) return (_state == PrinterDriveState.Empty) ? 0f : 1f;
            return Mathf.Clamp01(_timer / Mathf.Max(0.01f, readSeconds));
        }
    }

    /// <summary>True while the CRT should be showing the disk instead of the catalogue.</summary>
    public bool PageVisible
    {
        get
        {
            if (_disk == null) return false;
            if (_state == PrinterDriveState.Pulling || _state == PrinterDriveState.Reading) return true;
            return Time.time < _pageUntil;
        }
    }

    /// <summary>True once this disk's blueprint has been handed to the machine.</summary>
    public bool Installed { get { return _disk != null && _disk.installed; } }

    /// <summary>Put the page away and go back to the catalogue. Called when the player browses.</summary>
    public void DismissPage()
    {
        if (_state == PrinterDriveState.Pulling || _state == PrinterDriveState.Reading) return;
        _pageUntil = -1f;
    }

    /// <summary>Hand the disk back. Does nothing unless one is loaded and still.</summary>
    public bool Eject()
    {
        if (_state != PrinterDriveState.Loaded || _diskTransform == null) return false;

        _fromPos = _diskTransform.position;
        _fromRot = _diskTransform.rotation;
        _timer = 0f;
        _pageUntil = -1f;
        _state = PrinterDriveState.Ejecting;
        return true;
    }

    // ========================================================================================== setup
    void Reset()
    {
        if (socket == null)
        {
            Transform t = transform.Find("Socket");
            if (t != null) socket = t;
        }
    }

    void Awake()
    {
        _overlap = new Collider[Mathf.Max(4, maxOverlapResults)];
        if (machine == null) machine = FindAnyObjectByType<Printer3DMachine>();
        if (gripper == null) gripper = FindAnyObjectByType<RobotArmGripper>();
        if (socket == null) socket = transform;
        SetGlow(glowIdle);
    }

    // ========================================================================================== frame
    void Update()
    {
        float dt = Time.deltaTime;

        switch (_state)
        {
            case PrinterDriveState.Empty: StepEmpty(); break;
            case PrinterDriveState.Pulling: StepPulling(dt); break;
            case PrinterDriveState.Reading: StepReading(dt); break;
            case PrinterDriveState.Loaded: StepLoaded(); break;
            case PrinterDriveState.Ejecting: StepEjecting(dt); break;
        }

        StepGlow();
    }

    // ------------------------------------------------------------------------------------------ idle
    void StepEmpty()
    {
        _offered = FindOfferedDisk();
        if (_offered != null) Take(_offered);
    }

    /// <summary>
    /// The disk being offered to the slot - held or loose, in that order.
    ///
    /// The HELD one is tested directly, with no physics query at all, because RobotArmGripper carries
    /// with detectCollisions = false: a prop in the arm's hand is not in the physics scene, and an
    /// OverlapBox looking for it finds nothing however well aimed it is. PrinterIntake gets away with a
    /// pure overlap scan because it only ever eats props that have been PUT DOWN. This slot is the
    /// opposite case and cost an afternoon to find out.
    ///
    /// The overlap scan is kept for the loose case - a disk left standing in the mouth by something
    /// other than the arm - and it is the only path that can be reached without a gripper in the scene.
    /// </summary>
    PrinterDisk FindOfferedDisk()
    {
        if (gripper != null && gripper.Held != null)
        {
            PrinterDisk held = gripper.Held.GetComponentInParent<PrinterDisk>();
            if (held != null && held != _disk && InsideMouth(gripper.Held)) return held;
        }

        if (_overlap == null) return null;

        Vector3 centre = MouthCentre;
        int n = Physics.OverlapBoxNonAlloc(centre, mouthHalfExtents, _overlap, transform.rotation,
                                           diskMask.value, QueryTriggerInteraction.Ignore);

        if (n >= _overlap.Length && !_warnedTruncated)
        {
            _warnedTruncated = true;
            Debug.LogWarning("[PrinterDiskDrive] The mouth scan filled its " + _overlap.Length +
                             "-collider buffer, so a disk in front of the slot can be missed. Raise " +
                             "maxOverlapResults, or narrow diskMask to the layer the disks are on.", this);
        }

        PrinterDisk best = null;
        float bestDist = float.MaxValue;

        for (int i = 0; i < n; i++)
        {
            Collider c = _overlap[i];
            if (c == null) continue;

            PrinterDisk disk = c.GetComponentInParent<PrinterDisk>();
            if (disk == null || disk == _disk) continue;

            Grabbable g = disk.Grab;
            if (g == null || !g.allowGrab || !g.isActiveAndEnabled) continue;

            // The grip point decides, not the collider: a disk merely brushing the case from the side
            // has a collider in the box while its centre is nowhere near the slot.
            if (!InsideMouth(g)) continue;

            float d = (transform.InverseTransformPoint(g.GripPointWorld) - MouthLocal).sqrMagnitude;
            if (d >= bestDist) continue;
            bestDist = d;
            best = disk;
        }

        return best;
    }

    /// <summary>Is this prop's grip point inside the box in front of the slot?</summary>
    bool InsideMouth(Grabbable g)
    {
        if (g == null) return false;

        Vector3 local = transform.InverseTransformPoint(g.GripPointWorld) - MouthLocal;
        return Mathf.Abs(local.x) <= mouthHalfExtents.x &&
               Mathf.Abs(local.y) <= mouthHalfExtents.y &&
               Mathf.Abs(local.z) <= mouthHalfExtents.z;
    }

    Vector3 MouthLocal { get { return new Vector3(0f, mouthOffsetY, mouthDistance); } }

    // ------------------------------------------------------------------------------------------ take
    void Take(PrinterDisk disk)
    {
        Grabbable g = disk.Grab;
        if (g == null) return;

        // Out of the arm's hand first: Detach restores the prop's parent and physics, and everything
        // below then overrides that from a known state rather than racing it.
        if (g.IsHeld && g.Holder != null) g.Holder.ForceRelease();
        else if (gripper != null && gripper.Held == g) gripper.ForceRelease();

        _disk = disk;
        _diskTransform = (g.BodyTransform != null) ? g.BodyTransform : disk.transform;
        _diskBody = g.Body;

        _restoreGrab = g.allowGrab;
        g.allowGrab = false;                                 // off the arm's menu and the hatch's scan

        if (_diskBody != null)
        {
            _restoreKinematic = _diskBody.isKinematic;
            _restoreDetectCollisions = _diskBody.detectCollisions;
            _diskBody.linearVelocity = Vector3.zero;
            _diskBody.angularVelocity = Vector3.zero;
            _diskBody.isKinematic = true;                    // the slide is scripted, not simulated
            _diskBody.detectCollisions = false;              // it is going through the front of a case
        }

        _fromPos = _diskTransform.position;
        _fromRot = _diskTransform.rotation;
        _timer = 0f;
        _pageUntil = float.MaxValue;
        _state = PrinterDriveState.Pulling;
    }

    void StepPulling(float dt)
    {
        if (!DiskStillThere()) return;

        _timer += dt;
        float t = Mathf.Clamp01(_timer / Mathf.Max(0.01f, pullSeconds));
        MoveDisk(SocketPos, SocketRot, Smooth(t));

        if (t < 1f) return;

        _timer = 0f;
        _state = PrinterDriveState.Reading;
    }

    void StepReading(float dt)
    {
        if (!DiskStillThere()) return;

        MoveDisk(SocketPos, SocketRot, 1f);

        _timer += dt;
        if (_timer < readSeconds) return;

        Install();
        _pageUntil = Time.time + pageSeconds;
        _holdUntil = Time.time + holdSeconds;
        _timer = 0f;
        _state = PrinterDriveState.Loaded;
    }

    void Install()
    {
        if (_disk == null) return;
        _disk.installed = true;

        if (machine == null) return;

        PrinterModel m = _disk.Blueprint;
        if (m == null)
        {
            machine.Say("DISK READ - NO PART");
            return;
        }

        machine.InstallBlueprint(m, _disk.Heading);
    }

    void StepLoaded()
    {
        if (!DiskStillThere()) return;

        MoveDisk(SocketPos, SocketRot, 1f);
        if (holdSeconds > 0f && Time.time >= _holdUntil) Eject();
    }

    // ----------------------------------------------------------------------------------------- eject
    void StepEjecting(float dt)
    {
        if (!DiskStillThere()) return;

        _timer += dt;
        float t = Mathf.Clamp01(_timer / Mathf.Max(0.01f, ejectSeconds));

        // Out of the slot first, then across to the target: a straight line from inside the case to a
        // patch of desk a foot away would take the disk through the case's own front panel.
        Vector3 mouth = SlotMouth;
        Vector3 target = (ejectTarget != null) ? ejectTarget.position : mouth;
        Quaternion targetRot = (ejectTarget != null) ? ejectTarget.rotation : SocketRot;

        Vector3 pos;
        Quaternion rot;
        if (t < 0.4f)
        {
            float k = Smooth(t / 0.4f);
            pos = Vector3.Lerp(_fromPos, mouth, k);
            rot = Quaternion.Slerp(_fromRot, targetRot, k);
        }
        else
        {
            float k = Smooth((t - 0.4f) / 0.6f);
            pos = Vector3.Lerp(mouth, target, k);
            rot = targetRot;
        }

        _diskTransform.SetPositionAndRotation(pos, rot);

        if (t < 1f) return;
        FinishEject();
    }

    void FinishEject()
    {
        Release();
        _state = PrinterDriveState.Empty;
    }

    /// <summary>Gives the disk back everything Take() switched off, and forgets it.</summary>
    void Release()
    {
        if (_disk != null)
        {
            Grabbable g = _disk.Grab;
            if (g != null) g.allowGrab = _restoreGrab;
        }

        if (_diskBody != null)
        {
            _diskBody.isKinematic = _restoreKinematic;
            _diskBody.detectCollisions = _restoreDetectCollisions;
            _diskBody.linearVelocity = Vector3.zero;
            _diskBody.angularVelocity = Vector3.zero;
        }

        _disk = null;
        _diskTransform = null;
        _diskBody = null;
        _pageUntil = -1f;
    }

    /// <summary>
    /// The disk can go away underneath us - destroyed by the hatch, disabled by a scene change. Losing
    /// it silently is better than an exception every frame; the drive simply becomes empty again.
    /// </summary>
    bool DiskStillThere()
    {
        if (_disk != null && _diskTransform != null) return true;

        Release();
        _state = PrinterDriveState.Empty;
        return false;
    }

    void MoveDisk(Vector3 to, Quaternion toRot, float t)
    {
        if (_diskTransform == null) return;
        _diskTransform.SetPositionAndRotation(Vector3.Lerp(_fromPos, to, t),
                                              Quaternion.Slerp(_fromRot, toRot, t));
    }

    // ------------------------------------------------------------------------------------------ glow
    /// <summary>True while the arm is carrying a disk - the moment the slot has something to say.</summary>
    public bool PlayerHoldingDisk
    {
        get
        {
            if (gripper == null) return false;
            Grabbable held = gripper.Held;
            return held != null && held.GetComponentInParent<PrinterDisk>() != null;
        }
    }

    void StepGlow()
    {
        switch (_state)
        {
            case PrinterDriveState.Pulling:
            case PrinterDriveState.Ejecting:
                SetGlow(glowBusy);
                break;

            case PrinterDriveState.Reading:
                // Flicker like a mechanism seeking, not like a warning lamp: fast, uneven, and never
                // fully dark, so it reads as "working" at a glance.
                SetGlow(Color.Lerp(glowBusy, glowReady, Mathf.Abs(Mathf.Sin(Time.time * 17f))));
                break;

            case PrinterDriveState.Loaded:
                SetGlow(Color.Lerp(glowIdle, glowInvite, 0.45f));
                break;

            default:
                if (!PlayerHoldingDisk) { SetGlow(glowIdle); break; }

                // Holding one: invite. Close enough to be taken: stop inviting and confirm.
                bool atMouth = (_offered != null);        // StepEmpty already scanned this frame
                SetGlow(atMouth ? glowReady
                                : Color.Lerp(glowIdle, glowInvite,
                                             0.45f + 0.55f * Mathf.Abs(Mathf.Sin(Time.time * 4.5f))));
                break;
        }
    }

    void SetGlow(Color c)
    {
        if (slotGlow == null) return;
        if (_ledBlock == null) _ledBlock = new MaterialPropertyBlock();

        slotGlow.GetPropertyBlock(_ledBlock);
        _ledBlock.SetColor(s_baseColorId, c);
        _ledBlock.SetColor(s_colorId, c);
        _ledBlock.SetColor(s_emissionId, c);
        slotGlow.SetPropertyBlock(_ledBlock);
    }

    // ==================================================================================== geometry
    /// <summary>Centre of the sensing box, in world space. +Z of this object points out of the slot.</summary>
    public Vector3 MouthCentre
    {
        get { return transform.TransformPoint(new Vector3(0f, mouthOffsetY, mouthDistance)); }
    }

    /// <summary>Just outside the slot itself - where a disk emerges, below the sensing box.</summary>
    Vector3 SlotMouth { get { return transform.TransformPoint(new Vector3(0f, 0f, mouthDistance)); } }

    Vector3 SocketPos { get { return (socket != null) ? socket.position : transform.position; } }
    Quaternion SocketRot { get { return (socket != null) ? socket.rotation : transform.rotation; } }

    static float Smooth(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    void OnDrawGizmos()
    {
        if (drawMouth) DrawGizmo(false);
    }

    void OnDrawGizmosSelected()
    {
        DrawGizmo(true);
    }

    void DrawGizmo(bool selected)
    {
        Gizmos.matrix = Matrix4x4.TRS(MouthCentre, transform.rotation, Vector3.one);
        Gizmos.color = selected ? new Color(0.3f, 1f, 0.5f, 0.9f) : new Color(0.3f, 1f, 0.5f, 0.35f);
        Gizmos.DrawWireCube(Vector3.zero, mouthHalfExtents * 2f);
        Gizmos.matrix = Matrix4x4.identity;

        if (socket != null)
        {
            Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.9f);
            Gizmos.DrawWireSphere(socket.position, 0.012f);
        }
        if (ejectTarget != null)
        {
            Gizmos.color = new Color(1f, 0.5f, 0.2f, 0.9f);
            Gizmos.DrawWireSphere(ejectTarget.position, 0.02f);
        }
    }
}
