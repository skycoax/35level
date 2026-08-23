// =====================================================================================================
//  RobotInventory.cs
//  The robot's cargo hold: a fixed number of slots, each holding a real, deactivated prop.
//  Unity 6000.5 / URP. No namespace.
//
//  THE PROP IS KEPT, NOT DESCRIBED
//  -------------------------------
//  The alternative - destroy the prop, remember a prefab reference, re-instantiate on the way out - is
//  what most inventories do and it is wrong here. These props are scene objects, not prefab instances:
//  the four starter props are primitives with per-object materials, and anything the 3D printer makes
//  is a mesh generated at runtime that has no prefab to point at. Destroying one loses it. So a stored
//  item is the SAME GameObject, deactivated and moved out of the way, and ejecting it is a SetActive.
//
//  WHY THE HOLD LIVES AT THE SCENE ROOT
//  ------------------------------------
//  P_TrackedRobot is scaled 0.373. Parenting a stored prop anywhere under it and then unparenting on
//  eject runs the prop's localScale through two conversions, and SetParent(worldPositionStays: true)
//  under a non-uniform ancestor cannot represent the result exactly - the prop comes back very slightly
//  the wrong size, every single time it is stored. A holder at the scene root with identity scale makes
//  that arithmetic a no-op. The same reasoning is why RobotArmGripper puts its GripAnchor there.
//
//  DEACTIVATED, NOT JUST DISABLED-RENDERER
//  ---------------------------------------
//  SetActive(false) takes the prop out of physics, out of Grabbable's collider registry (OnDisable
//  unregisters it) and out of every OverlapSphere in the project in one call. A half-stored prop whose
//  collider is still live would be found by the claw's candidate search while sitting inside the robot.
//
//  A HELD PROP IS NEVER STORED
//  ---------------------------
//  TryStore refuses anything the gripper is holding. The gripper parents a held prop to its grip anchor
//  and restores that parent on release; deactivating and reparenting it underneath would strand the
//  gripper's bookkeeping - it has a VerifyHeld() path for exactly this and it would drop the prop, but
//  refusing up front is cheaper and leaves no frame where the two disagree.
// =====================================================================================================

using System;
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("Lab/Robot Inventory")]
public class RobotInventory : MonoBehaviour
{
    // -------------------------------------------------------------------------------------- config
    [Header("Capacity")]
    [Tooltip("How many props fit. Storing into a full hold fails and the prop stays where it is.")]
    [Range(1, 24)] public int capacity = 8;

    [Header("Debug")]
    public bool logChanges = true;

    // ========================================================================================= slot
    public struct Slot
    {
        public GameObject go;
        public string label;
        public Texture icon;

        public bool IsEmpty { get { return go == null; } }
    }

    // ====================================================================================== runtime
    readonly List<Slot> _slots = new List<Slot>(8);
    Transform _hold;

    /// <summary>Raised whenever a slot is filled or emptied. The HUD listens to this.</summary>
    public event Action Changed;

    // ======================================================================================= public
    /// <summary>How many slots are occupied.</summary>
    public int Count { get { return _slots.Count; } }

    public bool IsFull { get { return _slots.Count >= Mathf.Max(1, capacity); } }
    public bool IsEmpty { get { return _slots.Count == 0; } }

    /// <summary>Index of the most recently stored item, or -1.</summary>
    public int TopIndex { get { return _slots.Count - 1; } }

    /// <summary>Read one slot. Out-of-range returns an empty slot rather than throwing.</summary>
    public Slot GetSlot(int index)
    {
        if (index < 0 || index >= _slots.Count) return default(Slot);
        return _slots[index];
    }

    /// <summary>
    /// Swallow a prop. Returns false and changes nothing if the hold is full, the prop is null, the
    /// prop is in the claw, or the prop is already stored.
    /// </summary>
    public bool TryStore(Grabbable g)
    {
        if (g == null || IsFull) return false;
        if (g.IsHeld) return false;

        GameObject go = g.BodyTransform != null ? g.BodyTransform.gameObject : g.gameObject;
        if (go == null || !go.activeSelf) return false;          // already stored, or being torn down
        if (Holds(go)) return false;

        // Settle the body BEFORE deactivating: a prop stored mid-bounce and ejected later would wake
        // up carrying the velocity it had when it went in.
        Rigidbody rb = g.Body;
        if (rb != null && !rb.isKinematic)
        {
            rb.linearVelocity = Vector3.zero;                     // Unity 6: .velocity is obsolete
            rb.angularVelocity = Vector3.zero;
        }

        go.SetActive(false);
        go.transform.SetParent(Hold, true);                       // identity-scale root: a no-op on scale

        _slots.Add(new Slot
        {
            go = go,
            label = InventoryItem.LabelFor(go),
            icon = InventoryItem.IconFor(go)
        });

        if (logChanges) Debug.Log("[RobotInventory] stored '" + _slots[_slots.Count - 1].label +
                                  "' (" + _slots.Count + "/" + capacity + ")", this);
        Raise();
        return true;
    }

    /// <summary>
    /// Put an item back into the world at a pose. Returns the ejected object, or null if the slot was
    /// empty or its prop has been destroyed (in which case the dead slot is cleaned up).
    /// </summary>
    public GameObject TryEject(int index, Vector3 position, Quaternion rotation)
    {
        if (index < 0 || index >= _slots.Count) return null;

        Slot s = _slots[index];
        _slots.RemoveAt(index);

        if (s.go == null)
        {
            // The prop was destroyed while stored (scene reload, a script cleaning up). The slot is
            // gone now either way; report nothing rather than handing back a dead reference.
            Raise();
            return null;
        }

        s.go.transform.SetParent(null, true);
        s.go.transform.SetPositionAndRotation(position, rotation);
        s.go.SetActive(true);

        Rigidbody rb = s.go.GetComponentInChildren<Rigidbody>();
        if (rb != null && !rb.isKinematic)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.WakeUp();
        }

        // A prop that sleeps when idle comes out of the hold KINEMATIC and would hang in the air at
        // the bay mouth. It never passed through the gripper on the way out, so nothing else is going
        // to hand it back to physics.
        Grabbable g = s.go.GetComponentInChildren<Grabbable>(true);
        if (g != null) g.WakeBriefly();

        if (logChanges) Debug.Log("[RobotInventory] ejected '" + s.label +
                                  "' (" + _slots.Count + "/" + capacity + ")", this);
        Raise();
        return s.go;
    }

    /// <summary>Eject the most recently stored item. Null if the hold is empty.</summary>
    public GameObject TryEjectTop(Vector3 position, Quaternion rotation)
    {
        return TryEject(TopIndex, position, rotation);
    }

    /// <summary>Is this object already in the hold?</summary>
    public bool Holds(GameObject go)
    {
        for (int i = 0; i < _slots.Count; i++)
            if (_slots[i].go == go) return true;
        return false;
    }

    // ======================================================================================== unity
    /// <summary>
    /// Created lazily so a scene that never stores anything never gets the extra root object, and so
    /// the hold cannot be destroyed by something tidying up the robot's hierarchy.
    /// </summary>
    Transform Hold
    {
        get
        {
            if (_hold == null)
            {
                var go = new GameObject("[RobotInventory] Hold");
                go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                go.transform.localScale = Vector3.one;
                _hold = go.transform;
            }
            return _hold;
        }
    }

    void OnDestroy()
    {
        // The stored props are children of the hold, so destroying it takes them with it. That is the
        // right call on a scene unload and the only call available on a component being destroyed:
        // dumping eight props at the origin would be worse.
        if (_hold != null) Destroy(_hold.gameObject);
        _slots.Clear();
    }

    void Raise()
    {
        Action h = Changed;
        if (h != null) h();
    }
}
