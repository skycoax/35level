// =====================================================================================================
//  StorageContainer.cs
//  The inside of a cupboard. Knows which props are sitting in it and refuses to hand them over while
//  its doors are shut.
//  Unity 6000.5 / URP. No namespace.
//
//  WHAT THIS DOES AND DOES NOT DO
//  ------------------------------
//  It does NOT hold the props - the floor of the cabinet does, with an ordinary collider, and the props
//  are ordinary Rigidbodies that the claw puts down. Reparenting them into a "contents" list would mean
//  re-deriving physics state on the way in and out, and would fight RobotArmGripper.Detach(), which
//  restores a prop to the parent it had at the moment it was picked up.
//
//  What it DOES is one thing: while every door is shut, the props whose grip point is inside the
//  interior box get allowGrab = false, so the claw cannot reach through a closed door and lift a jar
//  out of a sealed cupboard. Open a door and they come back.
//
//  WHY allowGrab AND NOT A LAYER OR A COLLIDER TOGGLE
//  -------------------------------------------------
//  Grabbable.CanBeGrabbed is the single gate RobotArmGripper.FindCandidate() consults, so writing this
//  one bool is the whole job. Disabling the collider instead would drop the prop through the shelf;
//  moving it to an ignored layer would need the layer restored exactly, including for props that were
//  already on a custom layer. allowGrab is already public, already serialised, and already documented
//  as the "temporarily un-pickable" switch.
//
//  OWNERSHIP IS TRACKED SO OTHER SYSTEMS ARE NOT CLOBBERED
//  ------------------------------------------------------
//  A prop may arrive with allowGrab already false because something else turned it off (the printer
//  intake does exactly that to a prop it is about to shred). This component only ever restores props
//  IT shut off, and it releases them on disable, so unloading a scene mid-close cannot leave a prop
//  permanently unpickable.
//
//  POLLED, NOT TRIGGERED
//  ---------------------
//  OnTriggerEnter needs a trigger collider on the interior, and a trigger collider inside a cabinet is
//  one more thing the claw's OverlapSphere (QueryTriggerInteraction.Collide) has to filter out. A poll
//  every scanInterval seconds costs one OverlapBox and is immune to the ordering problems that come
//  with props being enabled, disabled and reparented by the gripper.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("Lab/Storage Container")]
public class StorageContainer : MonoBehaviour
{
    // -------------------------------------------------------------------------------------- wiring
    [Header("Doors")]
    [Tooltip("Every panel that seals this space. The container is OPEN as soon as ONE of them is off " +
             "its shut band. Empty means always open - useful for a shelf.")]
    public HingedPanel[] doors;

    [Tooltip("How far a door has to swing before the contents become reachable, 0..1 of its openAngle.")]
    [Range(0f, 1f)] public float accessOpen01 = 0.18f;

    // ------------------------------------------------------------------------------------ interior
    [Header("Interior volume (local space)")]
    [Tooltip("Centre of the interior box, in this transform's local space.")]
    public Vector3 interiorCenter = Vector3.zero;

    [Tooltip("Full size of the interior box, in this transform's local space, metres.")]
    public Vector3 interiorSize = new Vector3(0.5f, 0.5f, 0.4f);

    // ------------------------------------------------------------------------------------ scanning
    [Header("Scanning")]
    [Tooltip("Layers the interior scan considers. Leave at Everything unless props share a layer with " +
             "something that fills the buffer.")]
    public LayerMask contentMask = ~0;

    [Tooltip("Seconds between interior scans. Contents change only when the claw puts something down, " +
             "so this does not need to be per-frame.")]
    [Range(0.02f, 1f)] public float scanInterval = 0.2f;

    [Tooltip("Buffer size for the interior overlap query. Raise it if the warning fires.")]
    [Range(4, 64)] public int maxOverlapResults = 24;

    // --------------------------------------------------------------------------------------- debug
    [Header("Debug")]
    public bool drawGizmos = true;

    // ===================================================================================== runtime
    Collider[] _overlap;
    readonly List<Grabbable> _inside = new List<Grabbable>(8);
    readonly HashSet<Grabbable> _sealed = new HashSet<Grabbable>();   // props WE set allowGrab=false on
    float _nextScan;
    bool _warnedBufferFull;

    // ====================================================================================== public
    /// <summary>True once any door has swung past accessOpen01. Always true with no doors assigned.</summary>
    public bool IsOpen
    {
        get
        {
            if (doors == null || doors.Length == 0) return true;
            for (int i = 0; i < doors.Length; i++)
            {
                HingedPanel d = doors[i];
                if (d == null) continue;              // a missing door cannot seal anything
                if (d.Open01 >= accessOpen01) return true;
            }
            return false;
        }
    }

    /// <summary>Widest any one door stands, 0..1. Handy for a sound cue or a light inside.</summary>
    public float MaxOpen01
    {
        get
        {
            if (doors == null || doors.Length == 0) return 1f;
            float m = 0f;
            for (int i = 0; i < doors.Length; i++)
                if (doors[i] != null) m = Mathf.Max(m, doors[i].Open01);
            return m;
        }
    }

    /// <summary>Props currently measured inside. Re-used list - copy it if you intend to keep it.</summary>
    public IReadOnlyList<Grabbable> Contents { get { return _inside; } }

    /// <summary>World-space centre of the interior box.</summary>
    public Vector3 InteriorCenterWorld { get { return transform.TransformPoint(interiorCenter); } }

    /// <summary>Is this world point inside the interior box?</summary>
    public bool ContainsPoint(Vector3 worldPoint)
    {
        Vector3 local = transform.InverseTransformPoint(worldPoint) - interiorCenter;
        Vector3 h = interiorSize * 0.5f;
        return Mathf.Abs(local.x) <= h.x && Mathf.Abs(local.y) <= h.y && Mathf.Abs(local.z) <= h.z;
    }

    // ======================================================================================= unity
    void OnEnable()
    {
        if (_overlap == null || _overlap.Length != maxOverlapResults)
            _overlap = new Collider[Mathf.Max(4, maxOverlapResults)];
        _nextScan = 0f;
    }

    void OnDisable()
    {
        // Never leave a prop unpickable because this container went away.
        Unseal();
        _inside.Clear();
    }

    void Update()
    {
        if (GamePause.IsPaused) return;

        if (Time.time >= _nextScan)
        {
            _nextScan = Time.time + Mathf.Max(0.02f, scanInterval);
            Scan();
        }

        ApplySeal(!IsOpen);
    }

    // ======================================================================================== scan
    void Scan()
    {
        _inside.Clear();
        if (_overlap == null) return;

        Vector3 centre = InteriorCenterWorld;
        Vector3 half = Vector3.Scale(interiorSize, transform.lossyScale) * 0.5f;
        if (half.x <= 0f || half.y <= 0f || half.z <= 0f) return;

        int n = Physics.OverlapBoxNonAlloc(centre, half, _overlap, transform.rotation,
                                           contentMask.value, QueryTriggerInteraction.Ignore);
        if (n > _overlap.Length)
        {
            n = _overlap.Length;
            if (!_warnedBufferFull)
            {
                _warnedBufferFull = true;
                Debug.LogWarning("[StorageContainer] Interior scan filled its " + _overlap.Length +
                                 " collider buffer on '" + name + "'; raise maxOverlapResults.", this);
            }
        }

        for (int i = 0; i < n; i++)
        {
            Grabbable g = Grabbable.FromCollider(_overlap[i]);
            if (g == null || _inside.Contains(g)) continue;

            // A prop in the claw is on its way OUT even if its body is still geometrically inside;
            // sealing it here would fight the gripper for the same bool.
            if (g.IsHeld) continue;

            // The overlap box is coarse (it is an AABB sweep of an OBB); the grip point is the exact
            // test, and it is the point the claw would descend onto anyway.
            if (!ContainsPoint(g.GripPointWorld)) continue;

            _inside.Add(g);
        }
    }

    // ======================================================================================== seal
    void ApplySeal(bool shut)
    {
        if (shut)
        {
            for (int i = 0; i < _inside.Count; i++)
            {
                Grabbable g = _inside[i];
                if (g == null || !g.allowGrab) continue;   // already off - leave it to whoever owns it
                g.allowGrab = false;
                _sealed.Add(g);
            }
        }
        else if (_sealed.Count > 0)
        {
            Unseal();
        }
    }

    void Unseal()
    {
        foreach (Grabbable g in _sealed)
            if (g != null) g.allowGrab = true;
        _sealed.Clear();
    }

    // ====================================================================================== gizmos
    void OnDrawGizmosSelected()
    {
        if (!drawGizmos) return;

        Gizmos.matrix = transform.localToWorldMatrix;
        Gizmos.color = Application.isPlaying && !IsOpen
                     ? new Color(1f, 0.35f, 0.3f, 0.9f)
                     : new Color(0.4f, 0.9f, 1f, 0.9f);
        Gizmos.DrawWireCube(interiorCenter, interiorSize);
        Gizmos.matrix = Matrix4x4.identity;
    }
}
