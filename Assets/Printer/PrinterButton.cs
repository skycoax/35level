// =====================================================================================================
//  PrinterButton.cs
//  One physical console key on the bench. The robot arm's fingertips PUSH it; nothing else does.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY. No namespace.
//
//  THE PLAYER PRESSES IT, WITH THE LEFT MOUSE BUTTON
//  ------------------------------------------------
//  The key fires on the LMB press EDGE, and only while the arm's fingertips are over the cap. Hovering
//  does nothing however long you hold position; there is no timer and no proximity trigger anywhere in
//  this file. Point the arm at the key, click, it goes down.
//
//  LMB is the same button the gripper grabs with, and sharing it is safe rather than lucky:
//  RobotArmGripper only leaves Hover when it has a Grabbable candidate under the aim, and a console key
//  is deliberately not a Grabbable. A click over a key therefore does nothing to the gripper at all.
//
//  This also frees the cap from having to poke up through the gripper's hover plane. Earlier versions
//  had to, because a press could only be detected as penetration - and RobotArmGripper holds the jaw
//  midpoint at hoverClearance above its working plane and only descends for a Grabbable, so nothing
//  lying on the bench could ever be touched. With a real button under the player's finger, the cap can
//  sit just under the fingertips where it looks right.
//
//  ONE CLICK IS ONE KEY
//  --------------------
//  Keys are allowed to sit close enough that their sensing volumes overlap - on a console the player
//  arranges by hand they usually do, and shrinking the volumes until they cannot would make the keys
//  fussy to hit instead. So overlap is resolved rather than prevented: every frame, ONE key at most is
//  the claimant, the one whose cap centre is nearest the fingertip in plan, and only that key reads as
//  touched, lights up and can fire. A click can therefore never land on two buttons at once.
//
//  The arbitration runs once per frame in a static pass, cached on Time.frameCount, because all keys
//  share [DefaultExecutionOrder(200)] and their LateUpdate order is undefined - a key cannot ask "am I
//  the closest?" by looking at what its neighbours computed, since they may not have computed it yet.
//
//  THE SENSING VOLUME IS MEASURED, NOT TYPED IN
//  --------------------------------------------
//  Every dimension the test uses is taken from the cap's own renderer at Awake, as an ORIENTED box, and
//  re-projected into world metres every frame through the key's live transform. Move the console,
//  rotate it, rescale it, or resize the cap in the inspector, and the sensing volume goes with it.
//
//  The previous version stored the footprint as two serialized numbers and compared them against
//  InverseTransformPoint output. That is wrong twice over: the numbers do not change when the cap is
//  resized, and local-space distances are divided by the parent's scale while the numbers are not - so
//  resizing a key left its sensing volume behind at the old size, and rescaling the console left it in
//  the wrong PLACE. That is the bug this file exists in order not to have.
//
//  EXECUTION ORDER 200: AFTER THE GRIPPER
//  --------------------------------------
//  RobotArmGripper is [DefaultExecutionOrder(100)] and poses the finger bones in ITS LateUpdate. Read
//  the fingertips any earlier and you get last frame's jaw. 200 + LateUpdate is the first moment they
//  are where they look.
//
//  WHY NOT MAKE IT A Grabbable
//  ---------------------------
//  A Grabbable with allowGrab = false is not merely un-grabbable, it is INVISIBLE: the gripper's
//  FindCandidate skips it on CanBeGrabbed before highlight is ever considered. With allowGrab = true it
//  is a key the arm picks up and carries away. Grabbable is not the right base class for a thing you
//  push, and the brief says not to edit it.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>What a key does when it bottoms out. The machine interprets these, the key does not.</summary>
public enum PrinterButtonAction
{
    Previous = 0,
    Select = 1,
    Next = 2,
}

[DisallowMultipleComponent]
[DefaultExecutionOrder(200)]
[AddComponentMenu("3D Printer/Printer Button")]
public class PrinterButton : MonoBehaviour
{
    // ------------------------------------------------------------------------------------ references
    [Header("References (wired by Tools > 3D Printer > Build Printer Rig)")]
    [Tooltip("The machine that receives this key's action. Without it the key still moves, which makes " +
             "it easy to tune the feel before the rest of the rig exists.")]
    public Printer3DMachine machine;

    [Tooltip("Gripper whose fingertips press this key. Left empty, the first one in the scene is " +
             "adopted at Awake - fine for a single-arm scene, wire it explicitly if there are two.")]
    public RobotArmGripper gripper;

    [Tooltip("The moving part. Sinks along this key's local down as it is pressed. Must be a CHILD of " +
             "this object, and its own child renderer is what the sensing volume is measured from.")]
    public Transform cap;

    // ---------------------------------------------------------------------------------------- action
    [Header("Action")]
    [Tooltip("Which console key this is. Previous/Next walk the catalogue, Select starts the print.")]
    public PrinterButtonAction action = PrinterButtonAction.Select;

    // --------------------------------------------------------------------------------------- sensing
    [Header("Sensing (footprint is MEASURED from the cap, not typed in)")]
    [Tooltip("Extra slack around the cap's real footprint, world metres, so the key does not demand " +
             "millimetre aim. Keep it under half the gap between neighbouring keys or they overlap.")]
    [Range(0f, 0.05f)] public float edgeMargin = 0.008f;

    [Tooltip("How far above the cap's top face a fingertip still counts as being over the key, world " +
             "metres. It has to clear the gripper's own hover height - 14.2 cm above the bench in this " +
             "scene - or the arm can never be over the key at all.")]
    [Range(0.02f, 0.6f)] public float reachAbove = 0.26f;

    [Tooltip("How far the cap visibly sinks while the button is held, world metres. Cosmetic only: " +
             "the press is decided by the mouse, not by the cap's position.")]
    [Range(0.001f, 0.03f)] public float travel = 0.007f;

    [Tooltip("OFF: the key fires the moment the fingertips are over it, with no click at all. Leave " +
             "this ON - it is the whole point of the component.")]
    public bool requireMouseButton = true;

    [Tooltip("Dead time after a press, seconds. Guards against a single overshooting frame reading as " +
             "two presses.")]
    [Range(0f, 1f)] public float cooldownSeconds = 0.20f;

    [Tooltip("Fastest the gripper may be travelling and still register a click, metres per second. " +
             "Stops a click that lands mid-sweep from going to whichever key the hand happened to be " +
             "crossing. Set to 0 to disable.")]
    [Range(0f, 3f)] public float maxPressSpeed = 0.6f;

    [Tooltip("Seconds for the cap to spring back once nothing is pushing it. Purely cosmetic: the " +
             "press is decided by penetration, not by where the cap has sprung to.")]
    [Range(0.01f, 1f)] public float returnSeconds = 0.10f;

    // ---------------------------------------------------------------------------------------- lights
    [Header("Look")]
    [Tooltip("Cap tint when nothing is touching the key.")]
    public Color idleColour = new Color(0.62f, 0.62f, 0.66f, 1f);

    [Tooltip("Cap tint the moment a fingertip is over the cap but has not pushed it yet.")]
    public Color hoverColour = new Color(0.35f, 1f, 0.45f, 1f);

    [Tooltip("Cap tint at the bottom of the travel.")]
    public Color pressedColour = new Color(1f, 0.95f, 0.35f, 1f);

    [Tooltip("Emission strength added at full press, so the key reads as lit on a dim bench.")]
    [Range(0f, 6f)] public float pressedEmission = 2.2f;

    [Tooltip("Draw the measured sensing box even when the key is not selected. Useful while placing " +
             "the console, noisy afterwards.")]
    public bool alwaysDrawGizmo;

    // ==================================================================================== runtime state
    // The cap's rest geometry, cached in THIS transform's local space: the press animation then cannot
    // move the goalposts, and any move / rotate / rescale of the key carries the volume along for free.
    Vector3 _capRestLocal;
    Vector2 _padHalfLocal;          // half extents across the cap, along local X and Z
    Vector3 _capTopLocal;           // CENTRE of the cap's rest top face, in local space
    bool _measured;

    Renderer _capRenderer;
    MaterialPropertyBlock _block;
    int _colorProp;

    float _press01;
    float _cooldown;
    bool _touching;                 // fingertips are over the cap this frame
    bool _held;                     // ... and the left mouse button is down

    // ============================================================================ frame arbitration
    // Every enabled key, so the per-frame "who is nearest" pass can see all of them. Cleared from a
    // SubsystemRegistration hook as well as OnDisable: with Reload Domain off (the default fast
    // enter-play-mode setup in Unity 6) statics survive between play sessions, and a list holding
    // destroyed keys from the last one would arbitrate against ghosts.
    static readonly List<PrinterButton> s_all = new List<PrinterButton>(8);
    static int s_arbitratedFrame = -1;
    static PrinterButton s_claimant;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        s_all.Clear();
        s_arbitratedFrame = -1;
        s_claimant = null;
    }

    /// <summary>
    /// The single key under the fingertips this frame, or null. Nearest cap centre in plan wins; the
    /// previous claimant keeps it on a near-tie so a fingertip parked exactly between two keys does
    /// not flicker between them.
    /// </summary>
    static PrinterButton Claimant()
    {
        if (s_arbitratedFrame == Time.frameCount) return s_claimant;
        s_arbitratedFrame = Time.frameCount;

        PrinterButton previous = s_claimant;
        PrinterButton best = null;
        float bestDistance = float.MaxValue;

        for (int i = 0; i < s_all.Count; i++)
        {
            PrinterButton key = s_all[i];
            if (key == null || !key.isActiveAndEnabled) continue;

            float d;
            if (!key.ProbeDistance(out d)) continue;
            if (d >= bestDistance) continue;
            bestDistance = d;
            best = key;
        }

        // Stickiness: 4 mm of preference for whoever held the claim last frame.
        if (previous != null && previous != best && previous.isActiveAndEnabled)
        {
            float pd;
            if (previous.ProbeDistance(out pd) && pd <= bestDistance + 0.004f) best = previous;
        }

        s_claimant = best;
        return s_claimant;
    }

    static readonly int s_baseColorId = Shader.PropertyToID("_BaseColor");
    static readonly int s_colorId = Shader.PropertyToID("_Color");
    static readonly int s_emissionId = Shader.PropertyToID("_EmissionColor");

    // ========================================================================================= public
    /// <summary>How far down the key is, 0 released .. 1 fired. The CRT reads this for its arrows.</summary>
    public float Press01 { get { return _press01; } }

    /// <summary>True while a fingertip is over the cap, whether or not the button is down.</summary>
    public bool IsHovered { get { return _touching; } }

    /// <summary>True while the key is being held down.</summary>
    public bool IsHeld { get { return _held; } }

    /// <summary>
    /// Press the key from code, exactly as a click would. Used by PrinterRigSelfTest and by anything
    /// that needs to drive the console without a mouse.
    /// </summary>
    public void PressFromCode()
    {
        _cooldown = cooldownSeconds;
        _press01 = 1f;
        Fire();
    }

    /// <summary>
    /// World centre of the cap's rest top face - the surface a finger has to beat. Taken from the cap's
    /// RENDERER, so it points at the plastic you can see even when the mesh has been dragged away from
    /// its pivot, which is exactly what a hand-edited console looks like.
    /// </summary>
    public Vector3 CapTopWorld
    {
        get { return transform.TransformPoint(_measured ? _capTopLocal : Vector3.zero); }
    }

    /// <summary>Measured half-extents of the cap footprint in world metres, margin excluded.</summary>
    public Vector2 FootprintHalfWorld
    {
        get
        {
            if (!_measured) return Vector2.zero;
            return new Vector2(transform.TransformVector(new Vector3(_padHalfLocal.x, 0f, 0f)).magnitude,
                               transform.TransformVector(new Vector3(0f, 0f, _padHalfLocal.y)).magnitude);
        }
    }

    /// <summary>
    /// Re-measure the cap. Called from Awake, Reset and OnValidate; call it by hand if the cap is
    /// resized while the game is running.
    /// </summary>
    public void RefreshCapMetrics()
    {
        _measured = false;
        if (cap == null) return;

        _capRestLocal = cap.localPosition;
        _capRenderer = cap.GetComponentInChildren<Renderer>();
        if (_capRenderer == null) return;

        // Oriented extents of the cap's renderer, resolved onto THIS transform's axes. The same support
        // -width trick Grabbable.WidthAlong uses, and for the same reason: a world AABB is the wrong
        // answer for anything not square to the world, and this console is deliberately not.
        Transform rt = _capRenderer.transform;
        Bounds lb = _capRenderer.localBounds;

        Vector3 ex = rt.TransformVector(new Vector3(lb.extents.x, 0f, 0f));
        Vector3 ey = rt.TransformVector(new Vector3(0f, lb.extents.y, 0f));
        Vector3 ez = rt.TransformVector(new Vector3(0f, 0f, lb.extents.z));
        Vector3 centreWorld = rt.TransformPoint(lb.center);

        Vector3 right = transform.right, up = transform.up, fwd = transform.forward;

        float halfX = Mathf.Abs(Vector3.Dot(ex, right)) + Mathf.Abs(Vector3.Dot(ey, right)) + Mathf.Abs(Vector3.Dot(ez, right));
        float halfZ = Mathf.Abs(Vector3.Dot(ex, fwd)) + Mathf.Abs(Vector3.Dot(ey, fwd)) + Mathf.Abs(Vector3.Dot(ez, fwd));
        float halfY = Mathf.Abs(Vector3.Dot(ex, up)) + Mathf.Abs(Vector3.Dot(ey, up)) + Mathf.Abs(Vector3.Dot(ez, up));

        // Stored in local units so the per-frame world conversion is one TransformVector, and so the
        // numbers survive any rescale of the console.
        _padHalfLocal = new Vector2(halfX * LocalPerWorld(right), halfZ * LocalPerWorld(fwd));

        // The FULL local position of the cap's top-face centre, X and Z included. Storing only the
        // height and assuming the cap is centred on the key's own axis is how the sensing volume ends
        // up sitting where the key used to be while the visible cap is somewhere else entirely: the
        // mesh under a key is a child the user is free to drag, and this console's has been dragged.
        Vector3 centreLocal = transform.InverseTransformPoint(centreWorld);
        _capTopLocal = new Vector3(centreLocal.x,
                                   centreLocal.y + halfY * LocalPerWorld(up),
                                   centreLocal.z);
        _measured = true;
    }

    /// <summary>Local units per world metre along a world axis of this transform. 1 at unit scale.</summary>
    float LocalPerWorld(Vector3 worldAxis)
    {
        Vector3 local = transform.InverseTransformVector(worldAxis);
        float m = local.magnitude;
        return (m > 1e-6f) ? m : 1f;
    }

    // ========================================================================================== setup
    void Reset()
    {
        ResolveLocal();
        RefreshCapMetrics();
    }

    void OnValidate()
    {
        // LOCAL references only: Unity forbids scene-wide object searches while it is serialising, and
        // OnValidate runs inside that window on every domain reload.
        ResolveLocal();
        RefreshCapMetrics();
    }

    void OnEnable()
    {
        if (!s_all.Contains(this)) s_all.Add(this);
    }

    void OnDisable()
    {
        s_all.Remove(this);
        if (s_claimant == this) s_claimant = null;
        _touching = false;
        _held = false;
    }

    void Awake()
    {
        ResolveScene();
        RefreshCapMetrics();

        if (_capRenderer != null)
        {
            Material m = _capRenderer.sharedMaterial;
            if (m != null)
            {
                if (m.HasProperty(s_baseColorId)) _colorProp = s_baseColorId;
                else if (m.HasProperty(s_colorId)) _colorProp = s_colorId;
            }
            _block = new MaterialPropertyBlock();
        }
    }

    void ResolveLocal()
    {
        if (cap != null) return;
        Transform found = transform.Find("Cap");
        if (found == null && transform.childCount > 0) found = transform.GetChild(0);
        cap = found;
    }

    void ResolveScene()
    {
        ResolveLocal();
        if (gripper == null) gripper = FindAnyObjectByType<RobotArmGripper>();
        if (machine == null) machine = FindAnyObjectByType<Printer3DMachine>();
    }

    // ========================================================================================== frame
    // LateUpdate at order 200: RobotArmGripper poses the finger bones in its own LateUpdate at order
    // 100, so this is the earliest point in the frame where the fingertips are where they look.
    void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (_cooldown > 0f) _cooldown -= dt;

        // Nearest key wins the frame outright: a click can never reach two buttons at once, and only
        // one cap lights up even where the volumes overlap.
        _touching = (Claimant() == this);

        bool down = !requireMouseButton || MouseHeld();
        bool clicked = !requireMouseButton || MouseClickedThisFrame();

        _held = _touching && down;

        // The cap follows the button, not a timer: down while held, springs back when released.
        float target = _held ? 1f : 0f;
        if (target >= _press01) _press01 = target;
        else _press01 = Mathf.MoveTowards(_press01, target, dt / Mathf.Max(0.01f, returnSeconds));

        if (_touching && clicked && _cooldown <= 0f && SlowEnoughToPress())
        {
            _cooldown = cooldownSeconds;
            Fire();
        }

        ApplyLook();
    }

    /// <summary>
    /// The press edge. Read straight off Mouse.current, the same device RobotArmGripper reads, rather
    /// than through an InputAction: this project has no action asset wired for the arm and adding one
    /// just for three keys would put the console's input somewhere the rest of the rig's is not.
    /// </summary>
    static bool MouseClickedThisFrame()
    {
        Mouse m = GamePause.IsPaused ? null : Mouse.current;
        return m != null && m.leftButton.wasPressedThisFrame;
    }

    static bool MouseHeld()
    {
        Mouse m = GamePause.IsPaused ? null : Mouse.current;
        return m != null && m.leftButton.isPressed;
    }

    /// <summary>
    /// Is a fingertip inside the column above this cap, and if so how far is it from the cap's centre
    /// in plan? The distance is what the arbitration pass ranks keys by, so it has to be the offset
    /// ACROSS the cap and not the 3D gap - the fingertips ride a fixed height above the bench, and
    /// including that height would rank a tall key worse than a short one it is nowhere near.
    ///
    /// All three sensing points are tried - the jaw midpoint and both pads - because the pads swing
    /// apart as the jaw opens and either can be the one actually over the plastic.
    /// </summary>
    bool ProbeDistance(out float planarDistance)
    {
        planarDistance = float.MaxValue;
        if (!_measured || gripper == null || !gripper.isActiveAndEnabled) return false;

        Vector3 right = transform.right, up = transform.up, fwd = transform.forward;
        Vector3 top = transform.TransformPoint(_capTopLocal);

        float halfX = transform.TransformVector(new Vector3(_padHalfLocal.x, 0f, 0f)).magnitude + edgeMargin;
        float halfZ = transform.TransformVector(new Vector3(0f, 0f, _padHalfLocal.y)).magnitude + edgeMargin;

        bool any = false;
        any |= Test(gripper.JawMidpointWorld, top, right, up, fwd, halfX, halfZ, ref planarDistance);
        if (gripper.lowerTip != null)
            any |= Test(gripper.lowerTip.position, top, right, up, fwd, halfX, halfZ, ref planarDistance);
        if (gripper.upperTip != null)
            any |= Test(gripper.upperTip.position, top, right, up, fwd, halfX, halfZ, ref planarDistance);
        return any;
    }

    bool Test(Vector3 point, Vector3 top, Vector3 right, Vector3 up, Vector3 fwd,
              float halfX, float halfZ, ref float planarDistance)
    {
        Vector3 d = point - top;
        float u = Vector3.Dot(d, right);
        float v = Vector3.Dot(d, fwd);
        if (Mathf.Abs(u) > halfX || Mathf.Abs(v) > halfZ) return false;

        float h = Vector3.Dot(d, up);            // + above the cap's top face, - inside the cap
        if (h > reachAbove || h < -0.06f) return false;   // below that is under the bench, not over it

        float planar = Mathf.Sqrt(u * u + v * v);
        if (planar < planarDistance) planarDistance = planar;
        return true;
    }

    /// <summary>
    /// True when the gripper is settled enough for this to count as a press rather than as the hand
    /// passing through on its way somewhere else.
    /// </summary>
    bool SlowEnoughToPress()
    {
        if (maxPressSpeed <= 0f || gripper == null) return true;
        return gripper.GripperVelocity.magnitude <= maxPressSpeed;
    }

    void Fire()
    {
        if (machine == null) return;
        machine.OnConsoleButton(action, this);
    }

    void ApplyLook()
    {
        if (cap != null)
        {
            // travel is world metres; converted through the live scale so a rescaled console still
            // sinks by the distance the inspector says.
            float localTravel = travel * LocalPerWorld(transform.up);
            cap.localPosition = _capRestLocal - Vector3.up * (localTravel * _press01);
        }

        if (_capRenderer == null || _block == null || _colorProp == 0) return;

        Color tint = _touching ? Color.Lerp(hoverColour, pressedColour, _press01)
                               : Color.Lerp(idleColour, hoverColour, _press01);

        _block.Clear();
        _block.SetColor(_colorProp, tint);
        _block.SetColor(s_emissionId, tint * (pressedEmission * _press01));
        _capRenderer.SetPropertyBlock(_block);
    }

    // ========================================================================================= gizmos
    void OnDrawGizmos()
    {
        if (alwaysDrawGizmo) DrawSensing(false);
    }

    void OnDrawGizmosSelected()
    {
        DrawSensing(true);
    }

    void DrawSensing(bool selected)
    {
        if (!_measured) RefreshCapMetrics();
        if (!_measured) return;

        Vector3 top = transform.TransformPoint(_capTopLocal);
        float halfX = transform.TransformVector(new Vector3(_padHalfLocal.x, 0f, 0f)).magnitude + edgeMargin;
        float halfZ = transform.TransformVector(new Vector3(0f, 0f, _padHalfLocal.y)).magnitude + edgeMargin;

        Gizmos.matrix = Matrix4x4.TRS(top, transform.rotation, Vector3.one);

        // The trip volume: from the cap's top face down by one travel. A fingertip has to reach the
        // bottom of this box for the key to fire.
        Gizmos.color = selected ? new Color(1f, 0.85f, 0.2f, 1f) : new Color(1f, 0.85f, 0.2f, 0.5f);
        Gizmos.DrawWireCube(new Vector3(0f, -travel * 0.5f, 0f), new Vector3(halfX * 2f, travel, halfZ * 2f));

        Gizmos.color = new Color(0.3f, 1f, 0.5f, selected ? 0.9f : 0.4f);
        Gizmos.DrawWireCube(Vector3.zero, new Vector3(halfX * 2f, 0.0002f, halfZ * 2f));
        Gizmos.matrix = Matrix4x4.identity;

        // Where the gripper's fingers actually are, so a key at the wrong height is obvious on sight.
        if (gripper != null && gripper.isActiveAndEnabled)
        {
            Gizmos.color = new Color(0.3f, 0.7f, 1f, 0.9f);
            Gizmos.DrawWireSphere(gripper.JawMidpointWorld, 0.006f);
            Gizmos.DrawLine(gripper.JawMidpointWorld, top);
        }
    }
}
