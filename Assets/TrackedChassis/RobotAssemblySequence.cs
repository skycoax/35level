// =====================================================================================================
//  RobotAssemblySequence.cs
//  The in-game moment where the arm becomes a MACHINE: screen to black, the arm is lifted off the desk
//  and bolted onto the tracked chassis, screen back up on a robot that drives.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY.
//
//  WHY THE SCREEN GOES BLACK, AND WHY THAT IS NOT A CHEAT
//  -----------------------------------------------------
//  The swap is not something that can be watched. In one frame the arm changes parent, changes yaw,
//  changes height, its work volume stops being a table in world coordinates and becomes a deck that
//  moves, the camera changes owner, and the solver is re-seeded on a pose it has never held. Every one
//  of those is a discontinuity. Played out in view they read as six separate glitches; behind a fade
//  they read as one cut, which is what they actually are. The fade is the edit, not a cover-up.
//
//  ONE OWNER, ONE ORDER
//  --------------------
//  This component runs at -270, BEFORE RobotDriveMode at -250, for one specific reason: RobotDriveMode
//  anchors the arm's work volume to the mount in its own Awake. If the robot has not been built yet
//  that is exactly wrong - the arm is still on the desk and its tuned world-space desk numbers are the
//  correct ones. So this runs first and switches that off until the assembly actually happens.
//
//  IT IS REVERSIBLE ON PURPOSE
//  ---------------------------
//  Disassemble puts the arm back on the desk with the original parent, pose, baseSpace and all four
//  desk numbers restored from what they were at Awake. Not because the game needs to undo it, but
//  because a one-way transition is a transition nobody can test twice in a session, and this one
//  touches five components at once.
// =====================================================================================================

using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[DisallowMultipleComponent]
[DefaultExecutionOrder(-270)]   // BEFORE RobotDriveMode (-250): see header
public class RobotAssemblySequence : MonoBehaviour
{
    // ------------------------------------------------------------------ wiring

    [Header("Wiring (left empty, resolved automatically)")]
    public RobotDriveMode mode;
    public RobotArmCursorIK arm;
    public RobotArmGripper gripper;
    public RobotArmCameraDock dock;
    public Transform armMount;
    [Tooltip("The chassis visuals. Hidden until the robot is assembled. Left empty, the child named " +
             "'Model' is used.")]
    public Transform chassisVisual;

    // ------------------------------------------------------------------ behaviour

    [Header("State")]
    [Tooltip("Start with the chassis not yet built and the arm still on its desk. IGNORED when the arm " +
             "is already parented under the robot in the scene - see autoDetectAssembled.")]
    public bool startDisassembled = true;

    [Tooltip("If the arm is ALREADY a child of the robot when the scene loads, start assembled whatever " +
             "startDisassembled says. Someone who has bolted the arm on in the editor is telling you the " +
             "robot exists; hiding it on Play and waiting for a keypress just looks like the robot broke.")]
    public bool autoDetectAssembled = true;
    [Tooltip("Enter drive mode as soon as the robot exists.")]
    public bool enterDriveModeAfter = true;

    [Header("Trigger: clicking the printed tracks")]
    [Tooltip("Clicking the part the printer produced runs the same sequence the key does. This is the " +
             "scripted path: print the tracks, click them, the robot exists.")]
    public bool assembleOnClickingPart = true;
    [Tooltip("Name prefix the printer gives its finished parts. Matched with StartsWith, so 'Printed_' " +
             "catches 'Printed_TRACKS'. Deliberately a name and not a type reference: the chassis " +
             "assembly has no business depending on the printer assembly just to notice a click.")]
    public string printedPartPrefix = "Printed_";
    [Tooltip("Camera the click ray is cast through. Empty uses Camera.main.")]
    public Camera clickCamera;
    [Tooltip("How far the click ray reaches, metres.")]
    public float clickRange = 100f;
    [Tooltip("ON: the robot stands up where the clicked part was lying, and the arm travels to it. " +
             "OFF (default): the chassis comes to the ARM instead and the arm never moves. The printed " +
             "part is consumed either way.")]
    public bool assembleWhereThePartStands = false;

    [Header("Debug trigger")]
    [Tooltip("Key that runs the sequence. None disables the key and leaves only the on-screen button.")]
    public Key assembleKey = Key.G;
    [Tooltip("Draw a button in the corner that runs the same sequence. Turn off for a shipping build.")]
    public bool showDebugButton = true;

    [Header("Fade")]
    public Color fadeColor = Color.black;
    public float fadeOutTime = 0.45f;
    [Tooltip("Seconds held fully black while the swap happens. The swap itself is one frame; this is " +
             "the beat that makes it read as a cut rather than a hitch.")]
    public float holdTime = 0.40f;
    public float fadeInTime = 0.65f;

    [Header("Where the arm lives before it is a robot")]
    [Tooltip("Parent the arm returns to when disassembled. Empty means the scene root.")]
    public Transform armHomeParent;
    [Tooltip("Arm pose while it is still on its desk, in armHomeParent space (world if that is empty). " +
             "Defaults to the pose the arm shipped with in Lab.unity. Use the component context menu " +
             "'Capture Arm Home' to re-read it from wherever the arm is sitting right now.")]
    public Vector3 armHomePosition = new Vector3(0.2840f, 0.6050f, -0.6000f);
    public Vector3 armHomeEuler = new Vector3(0f, 70.4439f, 0f);
    [Tooltip("Read the home pose off the arm as the scene actually has it, instead of trusting the three " +
             "fields above. On by default: where you left the arm in the editor is where it should still " +
             "be one frame after pressing Play.")]
    public bool captureArmHomeFromScene = true;

    [Header("Placement")]
    [Tooltip("Where the chassis appears, relative to the arm's own position, in the arm's ground plane. " +
             "Only used when the robot has no sensible position of its own yet.")]
    public bool placeUnderArm = true;
    [Tooltip("Metres the chassis is spawned ABOVE the floor, so it drops onto its tracks. 0 disables.")]
    public float dropHeight = 0.0f;

    [Header("Debug")]
    public bool logStateChanges = true;

    // ------------------------------------------------------------------ state

    public bool IsAssembled { get { return _assembled; } }
    public bool IsBusy { get { return _running != null; } }

    bool _assembled;
    Coroutine _running;

    // the tuned desk numbers, as they were before anything touched them
    Transform _homeBaseSpace;
    float _homeDeskHeight;
    Vector2 _homeDeskMin, _homeDeskMax;
    bool _homeCaptured;

    Image _fadeImage;
    Button _button;
    Text _buttonLabel;

    // ------------------------------------------------------------------ lifecycle

    void Reset()
    {
        mode = GetComponent<RobotDriveMode>();
        armMount = transform.Find("ArmMount");
        chassisVisual = transform.Find("Model");
    }

    void Awake()
    {
        if (mode == null) mode = GetComponent<RobotDriveMode>();
        if (armMount == null) armMount = transform.Find("ArmMount");
        if (chassisVisual == null) chassisVisual = transform.Find("Model");

        if (arm == null) arm = GetComponentInChildren<RobotArmCursorIK>(true);
        if (arm == null) arm = Object.FindFirstObjectByType<RobotArmCursorIK>();
        if (arm != null)
        {
            if (gripper == null) gripper = arm.GetComponent<RobotArmGripper>();
            if (dock == null) dock = arm.GetComponent<RobotArmCameraDock>();
        }

        CaptureHome();

        // The scene gets the last word. If the arm is already hanging off this robot then it IS built,
        // whatever the inspector default says - starting such a scene by hiding the chassis and parking
        // the arm back on a desk reads as the robot breaking on Play, not as a feature waiting for a key.
        bool alreadyBuilt = autoDetectAssembled && arm != null && arm.transform.IsChildOf(transform);
        _assembled = alreadyBuilt || !startDisassembled;

        // RobotDriveMode anchors the work volume to the mount in its own Awake. That is the WRONG answer
        // only while the robot does not exist yet and the arm is still on its desk - so suppress it in
        // exactly that case, and let it run normally otherwise. Suppressing it unconditionally was a bug:
        // a scene whose arm is already bolted on then started with baseSpace null, which leaves the aim
        // plane at the old world desk height and the mouse ray landing on a table that is not there.
        if (mode != null && !_assembled) mode.retargetWorkVolumeOnAwake = false;

        if (alreadyBuilt && logStateChanges)
            Debug.Log("[RobotAssemblySequence] '" + arm.name + "' is already mounted on '" + name +
                      "' - starting ASSEMBLED and ignoring startDisassembled.", this);
    }

    void Start()
    {
        BuildOverlay();
        ApplyState(_assembled, true);
    }

    /// <summary>
    /// Remembers the tuned desk numbers so Disassemble can put them back byte for byte. The arm's own
    /// home POSE is serialised instead of sniffed: by the time this runs the arm may already be sitting
    /// on the chassis (someone ran the editor mount tool, or the scene was saved mid-assembly), and
    /// reading its current transform would then record the deck as its home and disassembly would drop
    /// it in mid-air where the hull used to be.
    /// </summary>
    void CaptureHome()
    {
        if (arm == null || _homeCaptured) return;

        // Take the pose the arm ACTUALLY has in the scene as its home, unless it is already mounted
        // (in which case the deck is not a home to come back to). This is what makes the serialised
        // fields a fallback rather than an authority, so moving the arm in the editor is enough - no
        // "capture" step to forget, and nothing jumps on Play.
        if (captureArmHomeFromScene && !(armMount != null && arm.transform.IsChildOf(armMount)))
        {
            Transform at = arm.transform;
            armHomeParent = at.parent;
            armHomePosition = armHomeParent == null ? at.position : at.localPosition;
            armHomeEuler = (armHomeParent == null ? at.rotation : at.localRotation).eulerAngles;
        }

        _homeBaseSpace = arm.baseSpace;
        _homeDeskHeight = arm.deskHeight;
        _homeDeskMin = arm.deskMinXZ;
        _homeDeskMax = arm.deskMaxXZ;
        _homeCaptured = true;
    }

    /// <summary>Reads the arm's current pose into the serialised home. Editor convenience.</summary>
    [ContextMenu("Capture Arm Home From Current Pose")]
    public void CaptureArmHomeFromCurrentPose()
    {
        RobotArmCursorIK a = arm != null ? arm : Object.FindFirstObjectByType<RobotArmCursorIK>();
        if (a == null) { Debug.LogWarning("[RobotAssemblySequence] no arm found.", this); return; }

        Transform t = a.transform;
        if (armMount != null && t.IsChildOf(armMount))
        {
            Debug.LogWarning("[RobotAssemblySequence] the arm is currently ON the chassis - move it back " +
                             "to its desk first, otherwise the deck gets recorded as its home.", this);
            return;
        }

        armHomeParent = t.parent;
        armHomePosition = armHomeParent == null ? t.position : t.localPosition;
        armHomeEuler = (armHomeParent == null ? t.rotation : t.localRotation).eulerAngles;
        Debug.Log("[RobotAssemblySequence] arm home captured: parent=" +
                  (armHomeParent == null ? "<scene root>" : armHomeParent.name) +
                  "  pos=" + armHomePosition.ToString("F4") + "  euler=" + armHomeEuler.ToString("F3"), this);
    }

    // ------------------------------------------------------------------ public API

    /// <summary>Runs the black-screen build. Safe to call from a UI Button.</summary>
    public void Assemble() { Run(true); }

    /// <summary>Puts the arm back on its desk and un-builds the chassis.</summary>
    public void Disassemble() { Run(false); }

    public void Toggle() { Run(!_assembled); }

    void Run(bool assemble)
    {
        if (_running != null) return;                 // never overlap two fades
        if (assemble == _assembled) return;
        _running = StartCoroutine(Sequence(assemble));
    }

    // ------------------------------------------------------------------ the sequence

    IEnumerator Sequence(bool assemble)
    {
        SetButtonInteractable(false);

        yield return Fade(0f, 1f, fadeOutTime);

        ApplyState(assemble, false);

        if (holdTime > 0f) yield return new WaitForSecondsRealtime(holdTime);

        yield return Fade(1f, 0f, fadeInTime);

        SetButtonInteractable(true);
        UpdateButtonLabel();
        _running = null;
    }

    IEnumerator Fade(float from, float to, float seconds)
    {
        if (_fadeImage == null) yield break;

        if (seconds <= 0f) { SetFade(to); yield break; }

        float t = 0f;
        while (t < seconds)
        {
            t += Time.unscaledDeltaTime;             // unscaled: a paused or slowed game still fades
            SetFade(Mathf.Lerp(from, to, Mathf.SmoothStep(0f, 1f, t / seconds)));
            yield return null;
        }
        SetFade(to);
    }

    void SetFade(float a)
    {
        Color c = fadeColor;
        c.a = Mathf.Clamp01(a);
        _fadeImage.color = c;
        _fadeImage.raycastTarget = c.a > 0.99f;      // block clicks only while fully black
    }

    // ------------------------------------------------------------------ the actual swap

    void ApplyState(bool assemble, bool initial)
    {
        _assembled = assemble;

        // Anything in the jaw is dropped BEFORE the arm changes parent. The grip anchor lives at the
        // scene root and is driven off the wrist, so a prop still latched while the whole arm teleports
        // gets dragged through the room by one frame of anchor catch-up.
        if (gripper != null && gripper.IsHolding) gripper.ForceRelease();

        if (assemble) BuildRobot(initial);
        else UnbuildRobot(initial);

        SetChassisActive(assemble);

        if (logStateChanges)
            Debug.Log("[RobotAssemblySequence] " + (assemble ? "ASSEMBLED" : "DISASSEMBLED"), this);
    }

    void BuildRobot(bool initial)
    {
        if (arm == null || armMount == null) return;

        Transform t = arm.transform;

        // ---- where the machine comes together ----------------------------------------------------
        // Consuming the printed part is separate from deciding WHERE the robot ends up. The part is
        // always eaten - it became the robot, it must not also still be lying around - but by default
        // the chassis comes to the ARM rather than the arm going to the chassis. The arm is the thing
        // the player has been working with and looking at; teleporting it across the room to meet a
        // crate reads as losing it.
        if (!initial)
        {
            Vector3 stand;
            bool haveStand = false;

            if (assembleWhereThePartStands && _clickedPart != null)
            {
                Bounds pb;
                stand = WorldBounds(_clickedPart.transform, out pb)
                    ? new Vector3(pb.center.x, pb.min.y, pb.center.z)
                    : _clickedPart.transform.position;
                haveStand = true;
            }
            else if (placeUnderArm)
            {
                // The chassis STANDS ON whatever the arm was standing on, and the arm is then re-seated
                // on the deck a few lines below. Two things this gets right that the obvious versions do
                // not: the probe starts ABOVE the arm rather than at its origin, because this arm's
                // origin sits BELOW the tabletop it works on - a ray from there misses the desk entirely
                // and reports the floor, which is how the robot ended up assembling underneath the desk
                // and then had nothing to drive on. And the chassis is placed by its own UNDERSIDE, so a
                // deck taller than the arm's base does not bury it in the table.
                Bounds ab;
                bool haveArm = WorldBounds(t, out ab);
                float from = haveArm ? ab.max.y + 0.10f : t.position.y + 0.50f;

                float surfaceY = 0f;
                RaycastHit hit;
                if (Physics.Raycast(new Vector3(t.position.x, from, t.position.z), Vector3.down,
                                    out hit, from + 4f, ~0, QueryTriggerInteraction.Ignore)
                    && !hit.collider.transform.IsChildOf(t) && !hit.collider.transform.IsChildOf(transform))
                    surfaceY = hit.point.y;

                Bounds cb;
                float underside = WorldBounds(transform, out cb) ? cb.min.y : transform.position.y;
                float rootAboveUnderside = transform.position.y - underside;

                stand = new Vector3(t.position.x, surfaceY + rootAboveUnderside, t.position.z);
                haveStand = true;

                if (logStateChanges)
                    Debug.Log("[RobotAssemblySequence] arm stands on '" +
                              (hit.collider != null ? hit.collider.name : "<nothing>") + "' at y=" +
                              surfaceY.ToString("F3") + " - chassis placed there.", this);
            }
            else stand = transform.position;

            if (haveStand) transform.position = stand + Vector3.up * Mathf.Max(0f, dropHeight);
            else if (dropHeight > 0f) transform.position += Vector3.up * dropHeight;

            if (_clickedPart != null) { Destroy(_clickedPart); _clickedPart = null; }
        }

        // ---- bolt the arm on ----
        if (!t.IsChildOf(armMount)) t.SetParent(armMount, true);

        // Re-aim along the chassis. RestBearingDeg is the world bearing this rig's arm plane actually
        // points at at swivel 0, and it is not 0 for this model - a plain identity localRotation would
        // leave the arm facing off to one side.
        if (arm.CaptureRigGeometry())
        {
            Vector3 f = transform.forward;
            float chassisBearing = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            t.Rotate(0f, Mathf.DeltaAngle(arm.RestBearingDeg, chassisBearing), 0f, Space.World);
        }

        // ---- sit it on the deck ----
        Bounds b;
        if (WorldBounds(t, out b)) t.position -= new Vector3(0f, b.min.y - armMount.position.y, 0f);

        // ---- the work volume stops being a table and becomes a deck ----
        if (mode != null)
        {
            mode.enabled = true;
            mode.RetargetWorkVolume();
            mode.Set(enterDriveModeAfter ? RobotDriveMode.Mode.Drive : RobotDriveMode.Mode.Work);
        }

        // ---- re-seat the solver on the pose the bones are ACTUALLY in ----
        // smoothTime is 0.001 on this rig: a stale seed is a one-frame teleport, not a soft catch-up.
        arm.AdoptPoseFromBones();
        if (gripper != null) gripper.ResyncToRig();
    }

    void UnbuildRobot(bool initial)
    {
        if (arm == null) return;

        if (mode != null)
        {
            mode.Set(RobotDriveMode.Mode.Work);
            mode.enabled = false;
        }

        Transform t = arm.transform;

        // NOT on the startup pass. Pressing Play must never move anything: whatever pose the arm was
        // left in inside the editor IS its home, by definition, and teleporting it to a serialised
        // "home" recorded at some earlier point is indistinguishable from the scene being corrupted.
        // The stored pose is for RETURNING here after an assembly, which is a real transition.
        if (!initial)
        {
            t.SetParent(armHomeParent, false);
            Quaternion rot = Quaternion.Euler(armHomeEuler);
            if (armHomeParent == null) t.SetPositionAndRotation(armHomePosition, rot);
            else { t.localPosition = armHomePosition; t.localRotation = rot; }
        }

        if (_homeCaptured)
        {
            // the tuned desk numbers come back exactly as they were
            arm.baseSpace = _homeBaseSpace;
            arm.deskHeight = _homeDeskHeight;
            arm.deskMinXZ = _homeDeskMin;
            arm.deskMaxXZ = _homeDeskMax;
        }

        arm.animOverride = false;
        arm.followCursor = true;
        if (!initial)
        {
            arm.AdoptPoseFromBones();
            if (gripper != null) { gripper.suspended = false; gripper.ResyncToRig(); }
        }
    }

    /// <summary>
    /// "The robot does not exist yet" is the visuals plus everything that acts on the world. The rig,
    /// this component and the transform stay alive - something has to be listening for the trigger.
    /// </summary>
    void SetChassisActive(bool on)
    {
        if (chassisVisual != null && chassisVisual.gameObject.activeSelf != on)
            chassisVisual.gameObject.SetActive(on);

        foreach (Collider c in GetComponents<Collider>()) c.enabled = on;

        TrackedChassisMotor motor = GetComponent<TrackedChassisMotor>();
        if (motor != null) motor.enabled = on;

        TrackedChassisAnimator anim = GetComponent<TrackedChassisAnimator>();
        if (anim != null) anim.enabled = on;

        TrackedRobotChaseCamera chase = GetComponent<TrackedRobotChaseCamera>();
        if (chase != null)
        {
            if (!on) chase.active = false;            // hands the camera back before it is switched off
            chase.enabled = on;
        }
    }

    static bool WorldBounds(Transform t, out Bounds b)
    {
        b = new Bounds();
        bool first = true;
        foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
        {
            if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
        }
        return !first;
    }

    // ------------------------------------------------------------------ trigger

    void Update()
    {
        if (_running != null) return;

        Keyboard k = GamePause.IsPaused ? null : Keyboard.current;
        if (k != null && assembleKey != Key.None && k[assembleKey].wasPressedThisFrame) { Toggle(); return; }

        if (assembleOnClickingPart && !_assembled) TryClickPart();
    }

    /// <summary>
    /// Left-click on a finished printed part runs the assembly. Identified by name prefix rather than by
    /// asking the printer, so this file stays inside the TrackedChassis assembly - a click handler is
    /// not a reason to make the whole chassis system recompile whenever the printer changes.
    /// </summary>
    void TryClickPart()
    {
        Mouse m = GamePause.IsPaused ? null : Mouse.current;
        if (m == null || !m.leftButton.wasPressedThisFrame) return;

        Camera cam = clickCamera != null ? clickCamera : Camera.main;
        if (cam == null) return;

        Vector2 sp = m.position.ReadValue();
        if (float.IsNaN(sp.x) || float.IsNaN(sp.y)) return;

        RaycastHit hit;
        if (!Physics.Raycast(cam.ScreenPointToRay(sp), out hit, clickRange, ~0, QueryTriggerInteraction.Ignore))
            return;

        Transform t = hit.collider.transform;
        Transform part = null;
        for (Transform p = t; p != null; p = p.parent)
        {
            if (!string.IsNullOrEmpty(printedPartPrefix) && p.name.StartsWith(printedPartPrefix))
            { part = p; break; }
        }
        if (part == null) return;

        _clickedPart = part.gameObject;
        if (logStateChanges) Debug.Log("[RobotAssemblySequence] clicked '" + part.name + "' - assembling", this);
        Assemble();
    }

    GameObject _clickedPart;

    // ------------------------------------------------------------------ overlay

    /// <summary>
    /// Built in code rather than authored as a prefab so the whole feature stays inside this folder and
    /// nothing has to be added to the shared scene to make it work.
    /// </summary>
    void BuildOverlay()
    {
        GameObject go = new GameObject("RobotAssemblyOverlay");
        go.transform.SetParent(transform, false);

        Canvas canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;                  // over everything, including any game HUD
        CanvasScaler scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        go.AddComponent<GraphicRaycaster>();

        // full-screen black
        GameObject fade = new GameObject("Fade");
        fade.transform.SetParent(go.transform, false);
        _fadeImage = fade.AddComponent<Image>();
        RectTransform rt = _fadeImage.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        SetFade(0f);

        if (!showDebugButton) return;

        GameObject btn = new GameObject("AssembleButton");
        btn.transform.SetParent(go.transform, false);
        Image bg = btn.AddComponent<Image>();
        bg.color = new Color(0.10f, 0.11f, 0.13f, 0.88f);
        RectTransform brt = bg.rectTransform;
        brt.anchorMin = new Vector2(0f, 0f);
        brt.anchorMax = new Vector2(0f, 0f);
        brt.pivot = new Vector2(0f, 0f);
        brt.anchoredPosition = new Vector2(24f, 24f);
        brt.sizeDelta = new Vector2(300f, 64f);

        _button = btn.AddComponent<Button>();
        _button.targetGraphic = bg;
        ColorBlock cb = _button.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
        cb.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
        _button.colors = cb;
        _button.onClick.AddListener(Toggle);

        GameObject lbl = new GameObject("Label");
        lbl.transform.SetParent(btn.transform, false);
        _buttonLabel = lbl.AddComponent<Text>();
        _buttonLabel.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        _buttonLabel.fontSize = 22;
        _buttonLabel.alignment = TextAnchor.MiddleCenter;
        _buttonLabel.color = new Color(0.92f, 0.94f, 0.97f, 1f);
        _buttonLabel.raycastTarget = false;
        RectTransform lrt = _buttonLabel.rectTransform;
        lrt.anchorMin = Vector2.zero;
        lrt.anchorMax = Vector2.one;
        lrt.offsetMin = Vector2.zero;
        lrt.offsetMax = Vector2.zero;

        UpdateButtonLabel();
    }

    void UpdateButtonLabel()
    {
        if (_buttonLabel == null) return;
        string key = assembleKey == Key.None ? "" : "  [" + assembleKey + "]";
        _buttonLabel.text = (_assembled ? "DISASSEMBLE ROBOT" : "BUILD TRACKED ROBOT") + key;
    }

    void SetButtonInteractable(bool on)
    {
        if (_button != null) _button.interactable = on;
    }
}
