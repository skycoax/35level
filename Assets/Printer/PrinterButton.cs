// =====================================================================================================
//  PrinterButton.cs
//  One physical console key on the bench, pressed by the robot arm's fingertips.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY. No namespace.
//
//  WHY THIS IS A DWELL, NOT A COLLISION
//  ------------------------------------
//  Two facts about the existing rig decide the whole design of this component, and both were measured
//  rather than guessed:
//
//    1. THE ARM HAS NO COLLIDERS. Not one, anywhere under the robot root. OnTriggerEnter from a
//       fingertip is therefore impossible without bolting colliders onto someone else's rig, and
//       RobotArmGripper rewrites the four finger bones' localRotation every LateUpdate, so anything
//       parented there is living in a hot zone. Proximity is polled instead.
//
//    2. IN HOVER, THE JAW FLOATS 14 cm ABOVE THE DESK. RobotArmGripper.hoverClearance is 0.1423 in
//       Lab.unity, and the jaw only descends when the player holds LMB over a Grabbable candidate. A
//       key 2.5 cm tall can therefore NEVER be touched during ordinary pointing. A button that waits
//       to be physically struck would simply never fire.
//
//  So the key is armed by DWELL: hold the gripper over it and the cap sinks over dwellSeconds, and at
//  the bottom of its travel it fires. That is also exactly what the brief asked for - press it "if the
//  hand is brought over it". The cap's travel is not decoration: it is the progress bar for the dwell,
//  which is what stops a dwell button from feeling like a random delay.
//
//  A real touch still works and short-circuits the wait. If a fingertip is genuinely at or below the
//  cap's top face - which happens while the arm is carrying a part low across the bench - the key
//  bottoms out at once. So the two ways of pressing it agree instead of fighting.
//
//  EXECUTION ORDER 200: AFTER THE GRIPPER
//  --------------------------------------
//  RobotArmGripper is [DefaultExecutionOrder(100)] and poses the finger bones in ITS LateUpdate. Read
//  JawMidpointWorld any earlier and you get last frame's jaw. 200 + LateUpdate is the first moment the
//  fingertips are where they look like they are. Nothing else in this project sits above 100, so there
//  is no contention for the slot.
//
//  WHY NOT MAKE IT A Grabbable
//  ---------------------------
//  Because a Grabbable with allowGrab = false is not merely un-grabbable, it is INVISIBLE: the
//  gripper's FindCandidate skips it on CanBeGrabbed before highlight is ever considered, so the hook
//  would never fire. And a Grabbable with allowGrab = true is a key the arm would pick up and carry
//  away. Grabbable is not the right base class for a thing you push, and the brief says not to edit it.
// =====================================================================================================

using UnityEngine;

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
    [Tooltip("The machine that receives this key's action. Without it the key still animates, which " +
             "makes it easy to tune the feel before the rest of the rig exists.")]
    public Printer3DMachine machine;

    [Tooltip("Gripper whose fingertips press this key. Left empty, the first one in the scene is " +
             "adopted at Awake - fine for a single-arm scene, wire it explicitly if there are two.")]
    public RobotArmGripper gripper;

    [Tooltip("The moving part. Sinks by 'travel' along this transform's local down as the key is " +
             "pressed. Must be a CHILD of this object: the sensing volume is measured on the parent, " +
             "so a cap that moved the volume with it would chase itself.")]
    public Transform cap;

    // ---------------------------------------------------------------------------------------- action
    [Header("Action")]
    [Tooltip("Which console key this is. Previous/Next walk the catalogue, Select starts the print.")]
    public PrinterButtonAction action = PrinterButtonAction.Select;

    // --------------------------------------------------------------------------------------- sensing
    [Header("Sensing (all distances are metres, in THIS object's local frame)")]
    [Tooltip("Half-size of the sensing footprint across the cap, X and Z. Make it the cap's own half " +
             "size; hoverMargin below is what adds the slack.")]
    public Vector2 padHalfExtents = new Vector2(0.020f, 0.020f);

    [Tooltip("Extra slack around the footprint, so the key does not demand millimetre aim. Too much " +
             "and neighbouring keys overlap - keep it under half the gap between them.")]
    [Range(0f, 0.06f)] public float hoverMargin = 0.012f;

    [Tooltip("How high above the cap the gripper still counts as over the key. This has to clear the " +
             "gripper's own hover height (14.2 cm above the desk in this scene) or the key can never " +
             "be armed at all. Raising it much past 0.25 starts catching an arm that is merely " +
             "passing overhead.")]
    [Range(0.05f, 0.5f)] public float hoverReach = 0.20f;

    [Tooltip("A fingertip this far below the top of the cap, or lower, bottoms the key out instantly " +
             "instead of waiting for the dwell. This is the 'actually touched it' path.")]
    [Range(0f, 0.05f)] public float contactDepth = 0.006f;

    // ----------------------------------------------------------------------------------------- press
    [Header("Press")]
    [Tooltip("Seconds of steady hover to drive the key from released to fired. Under about 0.25 the " +
             "arm triggers keys it is only sweeping past; over about 0.8 it feels broken.")]
    [Range(0.05f, 3f)] public float dwellSeconds = 0.45f;

    [Tooltip("Seconds for the cap to spring back once the gripper leaves. Shorter than dwellSeconds " +
             "so a mistake reads as a mistake rather than as a slow-motion press.")]
    [Range(0.02f, 2f)] public float releaseSeconds = 0.18f;

    [Tooltip("How far the cap sinks at full press, metres.")]
    [Range(0.001f, 0.03f)] public float travel = 0.008f;

    [Tooltip("ON: the gripper must leave the key before it can fire again - correct for a key that " +
             "commits to something, like Select. OFF: holding position re-fires every dwellSeconds, " +
             "which is what makes walking a catalogue with Previous/Next bearable.")]
    public bool rearmOnExitOnly;

    [Tooltip("Dead time after a press during which nothing can re-arm the key. Guards against a " +
             "single overshooting frame reading as two presses.")]
    [Range(0f, 1f)] public float cooldownSeconds = 0.15f;

    // ---------------------------------------------------------------------------------------- lights
    [Header("Look")]
    [Tooltip("Cap tint when the key is idle.")]
    public Color idleColour = new Color(0.62f, 0.62f, 0.66f, 1f);

    [Tooltip("Cap tint when the gripper is over the key. Lerped towards pressedColour as it sinks.")]
    public Color hoverColour = new Color(0.35f, 1f, 0.45f, 1f);

    [Tooltip("Cap tint at the bottom of the travel.")]
    public Color pressedColour = new Color(1f, 0.95f, 0.35f, 1f);

    [Tooltip("Emission strength added at full press, so the key reads as lit on a dim bench.")]
    [Range(0f, 6f)] public float pressedEmission = 2.2f;

    // ==================================================================================== runtime state
    Vector3 _capRestLocal;
    Renderer _capRenderer;
    MaterialPropertyBlock _block;

    float _press01;
    float _cooldown;
    bool _fired;                    // true from the moment it fires until it re-arms
    bool _over;                     // gripper inside the sensing volume THIS frame

    static readonly int s_baseColorId = Shader.PropertyToID("_BaseColor");
    static readonly int s_colorId = Shader.PropertyToID("_Color");
    static readonly int s_emissionId = Shader.PropertyToID("_EmissionColor");

    int _colorProp;

    // ========================================================================================= public
    /// <summary>How far down the key is, 0 released .. 1 fired. The CRT reads this to light its arrows.</summary>
    public float Press01 { get { return _press01; } }

    /// <summary>True while the gripper is inside the sensing volume.</summary>
    public bool IsHovered { get { return _over; } }

    // ========================================================================================== setup
    void Reset()
    {
        AutoResolve();
    }

    void OnValidate()
    {
        AutoResolve();
        if (padHalfExtents.x < 0.001f) padHalfExtents.x = 0.001f;
        if (padHalfExtents.y < 0.001f) padHalfExtents.y = 0.001f;
    }

    void Awake()
    {
        AutoResolve();

        if (cap != null)
        {
            _capRestLocal = cap.localPosition;
            _capRenderer = cap.GetComponentInChildren<Renderer>();
        }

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

    void AutoResolve()
    {
        if (gripper == null) gripper = FindFirstObjectByType<RobotArmGripper>();
        if (machine == null) machine = FindFirstObjectByType<Printer3DMachine>();
        if (cap == null && transform.childCount > 0) cap = transform.GetChild(0);
    }

    // ========================================================================================== frame
    // LateUpdate at order 200: RobotArmGripper poses the finger bones in its own LateUpdate at order
    // 100, so this is the earliest point in the frame where the fingertips are where they look.
    void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (_cooldown > 0f) _cooldown -= dt;

        float depth;
        _over = Sense(out depth);

        if (_over && _cooldown <= 0f && !(_fired && rearmOnExitOnly))
        {
            // A genuine touch bottoms the key out at once; otherwise it charges over dwellSeconds.
            if (depth <= contactDepth) _press01 = 1f;
            else _press01 = Mathf.MoveTowards(_press01, 1f, dt / Mathf.Max(0.01f, dwellSeconds));
        }
        else
        {
            _press01 = Mathf.MoveTowards(_press01, 0f, dt / Mathf.Max(0.01f, releaseSeconds));
        }

        if (!_over) _fired = false;                             // left the key: always re-armed

        if (_press01 >= 1f && !_fired)
        {
            _fired = true;
            _cooldown = cooldownSeconds;
            if (!rearmOnExitOnly) _press01 = 0f;                // recharge in place for Previous/Next
            Fire();
        }

        ApplyLook();
    }

    /// <summary>
    /// True when any of the three sensing points - the jaw midpoint and both pads - lies inside the
    /// column above the cap. 'depth' comes back as the SMALLEST height above the cap's top face across
    /// those points, so an actual touch is detectable even when the midpoint is still high.
    /// </summary>
    bool Sense(out float depth)
    {
        depth = float.MaxValue;
        if (gripper == null || !gripper.isActiveAndEnabled) return false;

        bool inside = false;
        inside |= TestPoint(gripper.JawMidpointWorld, ref depth);
        if (gripper.lowerTip != null) inside |= TestPoint(gripper.lowerTip.position, ref depth);
        if (gripper.upperTip != null) inside |= TestPoint(gripper.upperTip.position, ref depth);
        return inside;
    }

    bool TestPoint(Vector3 world, ref float depth)
    {
        Vector3 p = transform.InverseTransformPoint(world);

        float hx = padHalfExtents.x + hoverMargin;
        float hz = padHalfExtents.y + hoverMargin;
        if (Mathf.Abs(p.x) > hx || Mathf.Abs(p.z) > hz) return false;

        // Height is measured from the cap's rest top face, so 'travel' does not move the goalposts as
        // the key sinks - otherwise a half-pressed key would keep re-qualifying itself and never settle.
        float topY = _capRestLocal.y;
        float above = p.y - topY;
        if (above > hoverReach) return false;
        if (above < -0.05f) return false;                       // below the bench: not a press

        if (above < depth) depth = above;
        return true;
    }

    void Fire()
    {
        if (machine == null) return;
        machine.OnConsoleButton(action, this);
    }

    void ApplyLook()
    {
        if (cap != null)
            cap.localPosition = _capRestLocal - Vector3.up * (travel * _press01);

        if (_capRenderer == null || _block == null || _colorProp == 0) return;

        Color tint = _over ? Color.Lerp(hoverColour, pressedColour, _press01) : idleColour;
        if (!_over) tint = Color.Lerp(idleColour, hoverColour, _press01);

        _block.Clear();
        _block.SetColor(_colorProp, tint);
        _block.SetColor(s_emissionId, tint * (pressedEmission * _press01));
        _capRenderer.SetPropertyBlock(_block);
    }

    // ========================================================================================= gizmos
    void OnDrawGizmosSelected()
    {
        Transform t = transform;
        float topY = Application.isPlaying ? _capRestLocal.y
                                           : ((cap != null) ? cap.localPosition.y : 0f);

        Vector3 centre = new Vector3(0f, topY + hoverReach * 0.5f, 0f);
        Vector3 size = new Vector3((padHalfExtents.x + hoverMargin) * 2f, hoverReach,
                                   (padHalfExtents.y + hoverMargin) * 2f);

        Gizmos.matrix = Matrix4x4.TRS(t.position, t.rotation, t.lossyScale);
        Gizmos.color = new Color(0.3f, 1f, 0.5f, 0.35f);
        Gizmos.DrawWireCube(centre, size);
        Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.9f);
        Gizmos.DrawWireCube(new Vector3(0f, topY, 0f),
                            new Vector3(padHalfExtents.x * 2f, 0.001f, padHalfExtents.y * 2f));
        Gizmos.matrix = Matrix4x4.identity;
    }
}
