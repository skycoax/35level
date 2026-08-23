// =====================================================================================================
//  Grabbable.cs
//  Marker + measuring-tape component for anything RobotArmGripper is allowed to pick up.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY. No namespace (matches RobotArmCursorIK.cs).
//
//  WHAT THIS IS FOR
//  ----------------
//  1. A MARKER. The gripper's Physics.OverlapSphereNonAlloc query is filtered by LayerMask AND by the
//     presence of this component, so Workbench/Table/Top and the four table legs are ignored for free -
//     they are not Grabbable, and no layer setup is strictly required to make that true.
//
//  2. A MEASURING TAPE. The gripper has to answer "does this fit inside the jaw, and how far do I close
//     onto it?" every frame while hovering. That question is asked ALONG THE JAW AXIS, a world
//     direction that swings with the arm's +/-100 deg swivel, so an axis-aligned Collider.bounds is the
//     wrong answer for anything that is not a cube sitting square to the world. A 40 mm cube yawed
//     45 deg has a 56.6 mm world AABB; measured along a jaw axis that is itself at 45 deg to world X,
//     the AABB projection reports 56.6 mm against a true 40 mm - a 41% over-report that both rejects
//     grabbable props ("too wide") and stops the jaw ~16 mm short of the ones it accepts.
//     WidthAlong() therefore computes the ORIENTED (OBB) support width:
//         w = 2 * ( |ex . d| + |ey . d| + |ez . d| )
//     with ex/ey/ez the local extent vectors pushed through TransformVector (rotation AND scale).
//     Exact for a box at any orientation, exact for a sphere, and a conservative OVER-estimate for
//     capsules and meshes - over-estimating is the safe direction, since under-estimating would let the
//     gripper commit to something too fat for the jaw.
//
//  3. A COLLIDER -> GRABBABLE LOOKUP. GetComponentInParent walks the hierarchy on every overlap hit; a
//     static Dictionary keyed by Collider is O(1) and allocation free. It is filled in OnEnable and
//     emptied in OnDisable (Unity calls OnDisable on the way to Destroy too, so it cannot leak), AND it
//     is wiped from a [RuntimeInitializeOnLoadMethod(SubsystemRegistration)] so that entering play mode
//     with "Reload Domain" disabled cannot carry stale collider keys across sessions.
//     UnityEngine.Object.GetInstanceID() is OBSOLETE in this Unity version and is never used here.
//
//  BOUNDS ARE CACHED IN THIS TRANSFORM'S LOCAL SPACE, once, in Awake. Local bounds do not change when
//  the prop is moved, rotated, carried or thrown, so the cache never has to be invalidated by motion -
//  only by an actual collider edit, which is what RefreshBounds() is for. Scale IS honoured live,
//  because TransformVector / TransformPoint read the transform on every call.
//
//  RIGIDBODY NOTE: Body is GetComponentInParent<Rigidbody>(), which may sit on an ANCESTOR of this
//  object. The gripper reparents BodyTransform (never this transform blindly), so a marker on a child
//  of the body carries the whole body rather than tearing the mesh off it. If that is not what you
//  want, put the Grabbable on the same GameObject as the Rigidbody.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("Robot Arm/Grabbable")]
public class Grabbable : MonoBehaviour
{
    // ----------------------------------------------------------------------------------------- grab
    [Header("Grab")]
    [Tooltip("Uncheck to make this prop temporarily un-pickable without removing the component or " +
             "changing its layer.")]
    public bool allowGrab = true;

    [Tooltip("Width across the jaw, in metres. Leave at 0 to measure it from the colliders along the " +
             "live jaw axis (recommended). Set it only for props whose collider is a poor match for " +
             "the visible shape.")]
    public float widthOverride = 0f;

    [Tooltip("Where the fingertips should meet, as an offset from the measured collider centre, in " +
             "THIS object's local space. Use it to grab a mug by the body instead of by the bounding " +
             "box centre. Y is the one that usually matters: it sets the height the arm descends to.")]
    public Vector3 gripOffsetLocal = Vector3.zero;

    // ------------------------------------------------------------------------------------ idle sleep
    [Header("Idle physics")]
    [Tooltip("Keep the Rigidbody KINEMATIC until the claw lets this prop go, then put it back to sleep " +
             "once it has settled. A room holding a hundred props pays for a hundred live solver bodies " +
             "every FixedUpdate, and all but the one in the claw are sitting perfectly still on a shelf. " +
             "Requires the prop to START resting on something - a sleeping body does not fall.")]
    public bool sleepWhenIdle = false;

    [Tooltip("Seconds the body stays live after release, so it can actually land. It is put back to " +
             "sleep as soon as it comes to rest after this, and never later than settleGrace beyond it.")]
    [Range(0.5f, 20f)] public float awakeSeconds = 4f;

    [Tooltip("Extra seconds allowed past awakeSeconds for a prop that is STILL MOVING - a long roll off " +
             "a bench, or a throw across the room. Without it a prop thrown at second 3.9 freezes in " +
             "mid-air at second 4.0, which reads as a bug rather than as a budget.")]
    [Range(0f, 20f)] public float settleGrace = 4f;

    [Tooltip("Speed below which the prop counts as settled, m/s.")]
    public float restSpeed = 0.05f;

    // ------------------------------------------------------------------------------------ highlight
    [Header("Hover highlight (optional, purely cosmetic)")]
    [Tooltip("Tint this prop's renderers while the gripper has it selected as the grab candidate.")]
    public bool allowHighlight = true;

    [Tooltip("Multiplied into the material's base colour through a shared MaterialPropertyBlock, so no " +
             "material instances are created and nothing leaks into the asset. If this prop already " +
             "uses MaterialPropertyBlocks for something else, switch this off.")]
    public Color highlightMultiply = new Color(1.55f, 1.55f, 1.15f, 1f);

    // ================================================================================ static registry
    static readonly Dictionary<Collider, Grabbable> s_byCollider = new Dictionary<Collider, Grabbable>(64);
    static MaterialPropertyBlock s_block;                                  // shared, allocated once
    static readonly int s_baseColorId = Shader.PropertyToID("_BaseColor"); // URP Lit / Simple Lit
    static readonly int s_colorId = Shader.PropertyToID("_Color");         // built-in / legacy fallback

    /// <summary>
    /// With "Reload Domain" disabled (the default fast enter-play-mode setup in Unity 6) statics
    /// survive between play sessions. A Dictionary full of colliders from the PREVIOUS session would
    /// hand out destroyed Grabbables, and a MaterialPropertyBlock whose native side has been torn down
    /// throws on first use. Both are reset here, before any Awake runs.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        s_byCollider.Clear();
        s_block = null;
    }

    // ================================================================================ cached rig data
    Collider[] _colliders;
    Renderer[] _renderers;
    Color[] _restColors;
    int[] _colorProp;           // per renderer: the colour property id it actually has, or 0 for none
    Rigidbody _body;
    Coroutine _sleepRoutine;

    Bounds _localBounds;        // in THIS transform's local space - invariant under motion
    bool _hasBounds;
    bool _highlighted;

    // ======================================================================================== public
    /// <summary>Rigidbody on this object or an ancestor. MAY BE NULL - a prop may be collider-only.</summary>
    public Rigidbody Body { get { return _body; } }

    /// <summary>
    /// The transform the gripper reparents: the Rigidbody's own transform when there is one, so a
    /// marker sitting on a child of the body carries the whole body instead of being torn off it.
    /// </summary>
    public Transform BodyTransform { get { return (_body != null) ? _body.transform : transform; } }

    /// <summary>Colliders this prop was built from. May be empty.</summary>
    public Collider[] Colliders { get { return _colliders; } }

    /// <summary>The gripper currently holding this, or null. Written by RobotArmGripper only.</summary>
    [System.NonSerialized] public RobotArmGripper Holder;

    public bool IsHeld { get { return Holder != null; } }

    /// <summary>Marker test used by the gripper's candidate search.</summary>
    public bool CanBeGrabbed
    {
        get
        {
            if (!allowGrab || !isActiveAndEnabled || IsHeld) return false;

            // SELF-HEAL. Awake measures once, and a prop whose colliders were not in place yet at that
            // moment measures EMPTY - _hasBounds stays false and the prop is silently unpickable for
            // the rest of the session, with a perfectly good collider sitting on it. That is not
            // hypothetical: it is the state the imported item prefabs and the printer's runtime-built
            // parts were both found in. Re-measuring here is a handful of matrix ops, runs only while
            // the prop has no bounds AT ALL, and stops the moment it succeeds - the same
            // self-repairing contract FromCollider() already uses for its collider registry.
            if (!_hasBounds) RefreshBounds();

            return _hasBounds;
        }
    }

    /// <summary>Measured collider centre, in world space.</summary>
    public Vector3 CenterWorld { get { return transform.TransformPoint(_localBounds.center); } }

    /// <summary>Where the fingertip midpoint should end up. This is what the arm descends onto.</summary>
    public Vector3 GripPointWorld { get { return transform.TransformPoint(_localBounds.center + gripOffsetLocal); } }

    /// <summary>True once Awake has measured the colliders.</summary>
    public bool HasBounds { get { return _hasBounds; } }

    // ========================================================================================= setup
    void Awake()
    {
        _body = GetComponentInParent<Rigidbody>();
        _colliders = GetComponentsInChildren<Collider>(true);    // one-time allocation, never per frame
        _renderers = GetComponentsInChildren<Renderer>(true);

        _restColors = new Color[_renderers.Length];
        _colorProp = new int[_renderers.Length];
        for (int i = 0; i < _renderers.Length; i++)
        {
            Material m = _renderers[i] != null ? _renderers[i].sharedMaterial : null;
            if (m == null) continue;
            if (m.HasProperty(s_baseColorId)) { _colorProp[i] = s_baseColorId; _restColors[i] = m.GetColor(s_baseColorId); }
            else if (m.HasProperty(s_colorId)) { _colorProp[i] = s_colorId; _restColors[i] = m.GetColor(s_colorId); }
        }

        RefreshBounds();

        // Start asleep. A prop authored resting on a shelf stays exactly where the level designer put
        // it and costs the solver nothing until something actually touches it.
        if (sleepWhenIdle && _body != null) _body.isKinematic = true;
    }

    void OnEnable()
    {
        if (_colliders == null) return;
        for (int i = 0; i < _colliders.Length; i++)
        {
            Collider c = _colliders[i];
            if (c != null) s_byCollider[c] = this;
        }
    }

    void OnDisable()
    {
        // Unity calls OnDisable on the way to Destroy as well, so the registry cannot accumulate
        // destroyed keys through the normal lifecycle.
        if (_colliders != null)
        {
            for (int i = 0; i < _colliders.Length; i++)
            {
                Collider c = _colliders[i];
                if (c != null) s_byCollider.Remove(c);
            }
        }
        SetHighlighted(false);

        // Unity already stopped the coroutine on the way out; drop the stale handle so the next
        // WakeBriefly does not try to stop a routine belonging to a previous activation. This happens
        // on every trip through RobotInventory, which deactivates a prop to store it.
        _sleepRoutine = null;

        // NOTE: Holder is deliberately NOT cleared here. A prop can be disabled WHILE THE GRIPPER IS
        // STILL HOLDING IT (parented to the grip anchor, isKinematic forced true). Clearing Holder
        // would desynchronise the two: re-enabling the prop mid-carry would make CanBeGrabbed true for
        // an object the gripper already has, and it could then be re-selected as a fresh candidate.
        // The gripper detects a deactivated held prop through activeInHierarchy and releases it cleanly.
    }

    /// <summary>
    /// O(1), allocation-free collider -> Grabbable resolve. Falls back to a hierarchy walk for
    /// colliders added after OnEnable ran, and self-heals if a registry entry has been destroyed.
    /// </summary>
    public static Grabbable FromCollider(Collider c)
    {
        if (c == null) return null;

        Grabbable g;
        if (s_byCollider.TryGetValue(c, out g))
        {
            if (g != null) return g;
            s_byCollider.Remove(c);         // stale entry from an abnormal teardown
        }

        g = c.GetComponentInParent<Grabbable>();
        if (g != null) s_byCollider[c] = g;  // cache the walk so it happens at most once per collider
        return g;
    }

    // ======================================================================================== bounds
    /// <summary>
    /// Re-measure the colliders. Call only if colliders are added, removed or resized at runtime -
    /// moving, rotating and scaling this transform does NOT invalidate the cache, because the cache is
    /// stored in local space and scale is applied live by TransformVector / TransformPoint.
    /// </summary>
    public void RefreshBounds()
    {
        _hasBounds = false;

        // Re-fetch on EMPTY as well as on null. A prop measured before its colliders existed caches a
        // zero-length array, and a "null check only" would then refuse to look again forever - which
        // makes the self-heal in CanBeGrabbed a no-op precisely in the case it was written for.
        if (_colliders == null || _colliders.Length == 0)
            _colliders = GetComponentsInChildren<Collider>(true);

        Matrix4x4 toLocal = transform.worldToLocalMatrix;

        for (int i = 0; i < _colliders.Length; i++)
        {
            Collider col = _colliders[i];
            if (col == null) continue;

            Bounds cb;
            if (!TryGetColliderLocalBounds(col, out cb)) continue;

            Matrix4x4 m = toLocal * col.transform.localToWorldMatrix;
            Encapsulate8(m, cb, ref _localBounds, ref _hasBounds);
        }

        // No usable collider: fall back to the renderers so a purely visual prop is still measurable.
        if (!_hasBounds && _renderers != null)
        {
            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer r = _renderers[i];
                if (r == null) continue;
                Matrix4x4 m = toLocal * r.transform.localToWorldMatrix;
                Encapsulate8(m, r.localBounds, ref _localBounds, ref _hasBounds);
            }
        }
    }

    /// <summary>Transform the 8 corners of a box by m and grow the accumulator. No allocations.</summary>
    static void Encapsulate8(Matrix4x4 m, Bounds box, ref Bounds acc, ref bool has)
    {
        Vector3 c = box.center, e = box.extents;
        for (int k = 0; k < 8; k++)
        {
            Vector3 corner = new Vector3(
                c.x + ((k & 1) == 0 ? -e.x : e.x),
                c.y + ((k & 2) == 0 ? -e.y : e.y),
                c.z + ((k & 4) == 0 ? -e.z : e.z));
            Vector3 p = m.MultiplyPoint3x4(corner);
            if (!has) { acc = new Bounds(p, Vector3.zero); has = true; }
            else acc.Encapsulate(p);
        }
    }

    /// <summary>Local-space (collider transform space) bounds, per collider type. No allocations.</summary>
    static bool TryGetColliderLocalBounds(Collider col, out Bounds b)
    {
        BoxCollider box = col as BoxCollider;
        if (box != null) { b = new Bounds(box.center, box.size); return true; }

        SphereCollider sph = col as SphereCollider;
        if (sph != null) { b = new Bounds(sph.center, Vector3.one * (Mathf.Abs(sph.radius) * 2f)); return true; }

        CapsuleCollider cap = col as CapsuleCollider;
        if (cap != null)
        {
            float r = Mathf.Abs(cap.radius);
            float h = Mathf.Max(Mathf.Abs(cap.height), r * 2f);
            Vector3 size = (cap.direction == 0) ? new Vector3(h, r * 2f, r * 2f)
                         : (cap.direction == 1) ? new Vector3(r * 2f, h, r * 2f)
                                                : new Vector3(r * 2f, r * 2f, h);
            b = new Bounds(cap.center, size);
            return true;
        }

        MeshCollider mc = col as MeshCollider;
        if (mc != null && mc.sharedMesh != null) { b = mc.sharedMesh.bounds; return true; }

        // Anything exotic (terrain, wheel): fall back to the world AABB pushed back into local space.
        // Approximate, but it only ever OVER-estimates the width, which is the safe direction.
        Bounds acc = new Bounds();
        bool any = false;
        Encapsulate8(col.transform.worldToLocalMatrix, col.bounds, ref acc, ref any);
        b = acc;
        return any;
    }

    /// <summary>
    /// ORIENTED support width along a WORLD direction: the distance between the two planes normal to
    /// worldDir that just touch the measured box. Exact for a box at any orientation and for a sphere;
    /// an over-estimate for capsules and meshes, which is the safe direction for a "does it fit?" test.
    /// This is deliberately NOT Collider.bounds - see the header for why the world AABB over-reports by
    /// up to 2x on a yawed prop measured along a diagonal jaw axis.
    /// </summary>
    public float WidthAlong(Vector3 worldDir)
    {
        if (widthOverride > 0f) return widthOverride;
        if (!_hasBounds) return 0f;

        float len = worldDir.magnitude;
        if (len < 1e-6f) return 0f;
        Vector3 d = worldDir / len;

        Transform t = transform;
        Vector3 e = _localBounds.extents;
        Vector3 ax = t.TransformVector(new Vector3(e.x, 0f, 0f));   // includes rotation AND live scale
        Vector3 ay = t.TransformVector(new Vector3(0f, e.y, 0f));
        Vector3 az = t.TransformVector(new Vector3(0f, 0f, e.z));

        return 2f * (Mathf.Abs(Vector3.Dot(ax, d)) +
                     Mathf.Abs(Vector3.Dot(ay, d)) +
                     Mathf.Abs(Vector3.Dot(az, d)));
    }

    /// <summary>World-space vertical extent of the measured box. Used to set the prop back down.</summary>
    public void GetWorldHeightSpan(out float minY, out float maxY)
    {
        minY = maxY = transform.position.y;
        if (!_hasBounds) return;

        Vector3 c = _localBounds.center, e = _localBounds.extents;
        Transform t = transform;
        bool first = true;
        for (int k = 0; k < 8; k++)
        {
            Vector3 corner = new Vector3(
                c.x + ((k & 1) == 0 ? -e.x : e.x),
                c.y + ((k & 2) == 0 ? -e.y : e.y),
                c.z + ((k & 4) == 0 ? -e.z : e.z));
            float y = t.TransformPoint(corner).y;
            if (first) { minY = maxY = y; first = false; }
            else { if (y < minY) minY = y; if (y > maxY) maxY = y; }
        }
    }

    // ===================================================================================== highlight
    /// <summary>Idempotent: safe to call every frame with the same value.</summary>
    public void SetHighlighted(bool on)
    {
        if (on == _highlighted) return;
        _highlighted = on;

        if (allowHighlight && _renderers != null && _colorProp != null)
        {
            if (s_block == null) s_block = new MaterialPropertyBlock();
            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer r = _renderers[i];
                if (r == null || _colorProp[i] == 0) continue;
                if (on)
                {
                    s_block.Clear();
                    Color c = _restColors[i];
                    s_block.SetColor(_colorProp[i], new Color(c.r * highlightMultiply.r,
                                                              c.g * highlightMultiply.g,
                                                              c.b * highlightMultiply.b,
                                                              c.a));
                    r.SetPropertyBlock(s_block);
                }
                else
                {
                    r.SetPropertyBlock(null);   // back to the material's own value
                }
            }
        }

        OnHoverChanged(on);
    }

    // ===================================================================================== idle sleep
    /// <summary>
    /// Put the body live for awakeSeconds and hand it the throw. Public because a prop can re-enter the
    /// world without ever passing through the gripper - RobotInventory.TryEject drops one straight out
    /// of the robot, and a kinematic prop would hang in the air where it was spawned.
    /// </summary>
    public void WakeBriefly() { WakeBriefly(Vector3.zero, Vector3.zero); }

    /// <summary>As WakeBriefly, plus a launch velocity. Ignored if the prop does not sleep.</summary>
    public void WakeBriefly(Vector3 velocity, Vector3 angularVelocity)
    {
        if (!sleepWhenIdle || _body == null) return;

        _body.isKinematic = false;
        _body.detectCollisions = true;

        if (IsFinite(velocity)) _body.linearVelocity = velocity;          // Unity 6: .velocity is obsolete
        if (IsFinite(angularVelocity)) _body.angularVelocity = angularVelocity;
        _body.WakeUp();

        if (_sleepRoutine != null) StopCoroutine(_sleepRoutine);
        _sleepRoutine = isActiveAndEnabled ? StartCoroutine(SleepWhenSettled()) : null;
    }

    /// <summary>Freeze the body now. Safe to call on a prop that is already asleep or has no body.</summary>
    public void SleepNow()
    {
        if (_sleepRoutine != null) { StopCoroutine(_sleepRoutine); _sleepRoutine = null; }
        if (_body == null || _body.isKinematic) return;

        _body.linearVelocity = Vector3.zero;
        _body.angularVelocity = Vector3.zero;
        _body.isKinematic = true;
    }

    System.Collections.IEnumerator SleepWhenSettled()
    {
        yield return new WaitForSeconds(Mathf.Max(0f, awakeSeconds));

        // Past the budget, but a prop still in flight has to be allowed to land. Poll rather than wait
        // the whole grace out, so the common case - landed within the first second - sleeps on time.
        float spent = 0f;
        float grace = Mathf.Max(0f, settleGrace);
        while (spent < grace && _body != null && !_body.isKinematic && !IsResting())
        {
            yield return new WaitForSeconds(0.25f);
            spent += 0.25f;
        }

        _sleepRoutine = null;
        if (!IsHeld) SleepNow();      // the claw may have picked it back up while it was settling
    }

    bool IsResting()
    {
        if (_body == null) return true;
        if (_body.IsSleeping()) return true;
        float v = restSpeed;
        return _body.linearVelocity.sqrMagnitude <= v * v && _body.angularVelocity.sqrMagnitude <= 1f;
    }

    static bool IsFinite(Vector3 v)
    {
        return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
            && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
    }

    // ================================================================== hooks for derived prop scripts
    protected virtual void OnHoverChanged(bool hovered) { }
    protected internal virtual void OnGrabbed(RobotArmGripper gripper) { }

    /// <summary>
    /// Derived props MUST call base.OnReleased: this is where a sleeping prop is handed back to the
    /// physics engine. It runs at the very END of RobotArmGripper.Detach, after that method has already
    /// restored the body's saved state - which for a sleeping prop is isKinematic TRUE, the state it
    /// was grabbed in. Waking here rather than there is what keeps the gripper from having to know
    /// anything about this, and it is also why the throw is applied here: Detach only ever throws a
    /// body that was DYNAMIC when it was picked up, so a sleeping prop would otherwise drop dead
    /// straight down no matter how hard it was swung.
    /// </summary>
    protected internal virtual void OnReleased(RobotArmGripper gripper)
    {
        if (!sleepWhenIdle) return;

        // Same scale and clamp Detach would have applied, so a sleeping prop throws exactly like a
        // dynamic one instead of being a special case the player can feel.
        Vector3 v = Vector3.zero;
        if (gripper != null)
        {
            v = gripper.GripperVelocity * gripper.throwVelocityScale;
            if (v.magnitude > gripper.maxThrowSpeed) v = v.normalized * gripper.maxThrowSpeed;
        }
        WakeBriefly(v, Vector3.zero);
    }

    // ======================================================================================== gizmos
    void OnDrawGizmosSelected()
    {
        if (!_hasBounds)
        {
            // Edit mode: measure on demand so the gizmo is useful before entering play mode.
            if (_colliders == null) _colliders = GetComponentsInChildren<Collider>(true);
            if (_renderers == null) _renderers = GetComponentsInChildren<Renderer>(true);
            RefreshBounds();
            if (!_hasBounds) return;
        }

        Gizmos.color = new Color(0.35f, 1f, 0.55f, 0.9f);
        Gizmos.matrix = transform.localToWorldMatrix;
        Gizmos.DrawWireCube(_localBounds.center, _localBounds.size);
        Gizmos.matrix = Matrix4x4.identity;

        Gizmos.color = new Color(1f, 0.6f, 0.2f, 1f);
        Gizmos.DrawWireSphere(GripPointWorld, 0.006f);
    }
}
