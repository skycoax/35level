// =====================================================================================================
//  RobotArmDockAnimPreview.cs
//  Makes the dock clips visible in the Animation window.
//
//  WHY THIS EXISTS
//  The dock clips animate float fields on RobotArmCursorIK, RobotArmGripper and RobotArmCameraDock -
//  not transforms. Those numbers only become a pose because those components read them in LateUpdate,
//  and none of them runs outside play mode. So scrubbing a clip in the Animation window would move
//  three inspector sliders and nothing else: the arm would not budge, the camera would not budge, and
//  the whole "edit the curves by hand" story would be dead on arrival. This component is the missing
//  edit-mode half - it reads the same animated fields and applies the same pose the runtime would.
//
//  THE REST POSE IS THE DANGEROUS PART
//  Every pose on this rig is rest * delta, and RobotArmCursorIK captures 'rest' from whatever the
//  bones happen to hold when it wakes up. A preview that left the rig posed would therefore poison the
//  next play session's rest pose and shear the whole arm - permanently, and silently. Two things stop
//  that. The rest rotations (and the camera's parking pose) are captured ONCE into serialised fields
//  here, and everything this component writes can always be undone from them; and Awake runs at
//  execution order -1000, before RobotArmCursorIK's, and restores them before anything can be
//  captured from a posed rig. Entering play mode from a previewing scene is therefore safe.
//
//  Preview is off by default and writes nothing until it is switched on.
// =====================================================================================================

using UnityEngine;

[ExecuteAlways]
[DisallowMultipleComponent]
[AddComponentMenu("Robot Arm/Robot Arm Dock Anim Preview")]
[DefaultExecutionOrder(-1000)]   // before RobotArmCursorIK (0) captures its rest pose
public class RobotArmDockAnimPreview : MonoBehaviour
{
    [Header("References (auto-resolved)")]
    public RobotArmCursorIK ik;
    public RobotArmGripper gripper;
    public RobotArmCameraDock dock;

    [Header("Preview")]
    [Tooltip("Apply the animated fields to the rig in EDIT MODE, so scrubbing a dock clip in the " +
             "Animation window actually moves the arm and the camera. Always writes from the captured " +
             "rest pose, and puts everything back the moment this is switched off.")]
    public bool preview = false;

    [Tooltip("Degrees per finger at animJaw01 = 1. A VISUAL APPROXIMATION for the Animation window " +
             "only: at runtime the gripper measures its own jaw sweep by probing the bones, and that " +
             "measurement is what actually drives the fingers. Only the shape of the curve matters " +
             "here, not the exact millimetres.")]
    [Range(0f, 90f)] public float previewJawSweepDeg = 32f;
    [Tooltip("Curl added to the finger pads, as a fraction of the close angle. Mirrors the gripper's.")]
    [Range(0f, 1.5f)] public float previewTipCurl = 0.35f;

    // ------------------------------------------------------------------------------ captured rest
    // Serialised, because it has to survive a domain reload and a scene save with the rig previewed.
    [SerializeField, HideInInspector] bool _captured;
    [SerializeField, HideInInspector] Transform _yaw, _upper, _fore;
    [SerializeField, HideInInspector] Transform _flo1, _flo2, _fup1, _fup2;
    [SerializeField, HideInInspector] Quaternion _yawRest, _upperRest, _foreRest;
    [SerializeField, HideInInspector] Quaternion _flo1Rest, _flo2Rest, _fup1Rest, _fup2Rest;
    [SerializeField, HideInInspector] Transform _cam, _camParent;
    [SerializeField, HideInInspector] Vector3 _camHomeLocalPos;
    [SerializeField, HideInInspector] Quaternion _camHomeLocalRot;

    /// <summary>True once a rest pose has been captured; nothing can be previewed before that.</summary>
    public bool HasRest { get { return _captured; } }

    // what was last pushed to the rig, so an idle editor tick writes nothing and cannot dirty the scene.
    // _applied is SERIALISED - see Awake. It is the record of "the rig is currently wearing a preview
    // pose", and it has to outlive a domain reload or the restore that undoes that pose cannot tell a
    // previewed scene from an untouched one.
    [SerializeField, HideInInspector] bool _applied;
    Vector3 _lastPose, _lastOffset, _lastTilt;
    float _lastJaw = float.NaN, _lastBlend = float.NaN;

    void Reset() { AutoResolve(); CaptureRest(); }

    void OnValidate() { AutoResolve(); }

    void AutoResolve()
    {
        if (ik == null) ik = GetComponent<RobotArmCursorIK>();
        if (gripper == null) gripper = GetComponent<RobotArmGripper>();
        if (dock == null) dock = GetComponent<RobotArmCameraDock>();
    }

    void Awake()
    {
        AutoResolve();

        // RESTORE ONLY WHAT A PREVIEW ACTUALLY POSED.
        // This used to be unconditional, because a domain reload - a script compile, entering or
        // leaving play mode - wiped the in-memory "a preview is applied" flag while leaving the bones
        // exactly as the preview posed them; skipping the restore in that case would let
        // RobotArmCursorIK.Awake (execution order 0, this is -1000) capture a previewed frame as the
        // rest pose and shear the rig for the whole session. Real risk, wrong cure: WriteCameraHome
        // also drags the CAMERA to a parking spot captured whenever CaptureRest last ran, so every
        // Play - and every recompile - silently threw away any hand edit of the camera and teleported
        // the view back. Serialising _applied closes the hole instead: the flag now survives the
        // reload, so a scene that really was mid-preview is still put back, and a scene that was never
        // previewed is left completely alone.
        if (_captured && _applied) { WriteRest(); WriteCameraHome(); }
        _applied = false;

        if (!Application.isPlaying) return;
        preview = false;
        enabled = false;      // play mode belongs to the runtime components
    }

    // ------------------------------------------------------------------------------- the edit-mode tick
    // [ExecuteAlways] gives us Update() in edit mode, but only when the editor decides to run the
    // player loop - which it does not do while the window is in the background, and not reliably while
    // the Animation window is scrubbing either. EditorApplication.update fires regardless, so that is
    // what actually drives the preview; Update() stays wired up for the cases where the loop does run.
    void OnEnable()
    {
#if UNITY_EDITOR
        if (!Application.isPlaying) UnityEditor.EditorApplication.update += Tick;
#endif
    }

    void OnDisable()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.update -= Tick;
#endif
        if (!Application.isPlaying) RestoreRest();
    }

    void Update() { Tick(); }

    void Tick()
    {
        if (Application.isPlaying) return;
        if (this == null) return;                 // destroyed between the callback and the tick

        if (!preview || !_captured || ik == null) { RestoreRest(); SyncCameraHome(); return; }

        Vector3 pose = new Vector3(ik.animYawDeg, ik.animShoulderDeg, ik.animBendDeg);
        float jaw = (gripper != null) ? gripper.animJaw01 : 0f;
        float blend = (dock != null) ? dock.animCamBlend : 0f;
        Vector3 off = (dock != null) ? dock.animCamOffset : Vector3.zero;
        Vector3 tilt = (dock != null) ? dock.animCamTilt : Vector3.zero;

        // Writing transforms in edit mode dirties the scene, so an unchanged frame writes nothing.
        if (_applied && pose == _lastPose && jaw == _lastJaw && blend == _lastBlend
            && off == _lastOffset && tilt == _lastTilt) return;

        Apply(pose, jaw, blend, off, tilt);
    }

    void Apply(Vector3 pose, float jaw, float blend, Vector3 off, Vector3 tilt)
    {
        // Every pose is built from the captured rest, so put the rig back on it first: the IK derives
        // its rest pose from the live bones and would otherwise measure the previous preview frame.
        WriteRest();
        if (!ik.CaptureRigGeometry()) return;

        ik.ApplyPoseDirect(pose.x, pose.y, pose.z);
        ApplyJaw(jaw);

        if (dock != null && _cam != null)
        {
            Vector3 homePos = (_camParent != null) ? _camParent.TransformPoint(_camHomeLocalPos) : _camHomeLocalPos;
            Quaternion homeRot = (_camParent != null) ? _camParent.rotation * _camHomeLocalRot : _camHomeLocalRot;

            Vector3 sp; Quaternion sr;
            if (dock.ComputeSocketWorld(out sp, out sr))
            {
                Vector3 p = Vector3.LerpUnclamped(homePos, sp, blend) + dock.transform.rotation * off;
                Quaternion q = Quaternion.SlerpUnclamped(homeRot, sr, blend) * Quaternion.Euler(tilt);
                _cam.SetPositionAndRotation(p, q);
            }
        }

        _applied = true;
        _lastPose = pose; _lastJaw = jaw; _lastBlend = blend; _lastOffset = off; _lastTilt = tilt;
    }

    void ApplyJaw(float jaw01)
    {
        float theta = Mathf.Clamp01(jaw01) * previewJawSweepDeg;
        // Signs 1 / -1: the two fingers close towards each other. Measured on this rig; the gripper
        // detects them at runtime by probing, which is not something a preview should be doing.
        SetFinger(_flo1, _flo1Rest, _flo2, _flo2Rest, theta, 1f);
        SetFinger(_fup1, _fup1Rest, _fup2, _fup2Rest, theta, -1f);
    }

    void SetFinger(Transform prox, Quaternion proxRest, Transform tip, Quaternion tipRest,
                   float theta, float sign)
    {
        // rest * AngleAxis about the bone's own local X, exactly as RobotArmGripper.ApplyJawRaw does.
        if (prox != null) prox.localRotation = proxRest * Quaternion.AngleAxis(theta * sign, Vector3.right);
        if (tip != null) tip.localRotation = tipRest * Quaternion.AngleAxis(theta * previewTipCurl * -sign, Vector3.right);
    }

    // ================================================================================ capture / restore
    /// <summary>
    /// Snapshots the rest pose and the camera's parking spot. THE RIG MUST BE AT REST when this runs -
    /// call RestoreRest() first if anything might have posed it. Everything the preview does is undone
    /// from this snapshot, and RobotArmCursorIK measures the same bones the same way at Awake.
    /// </summary>
    public void CaptureRest()
    {
        AutoResolve();

        _yaw = Find("yaw"); _upper = Find("upperarm"); _fore = Find("forearm");
        _flo1 = Find("flo_1"); _flo2 = Find("flo_2"); _fup1 = Find("fup_1"); _fup2 = Find("fup_2");
        if (_yaw == null || _upper == null || _fore == null)
        {
            Debug.LogError("[RobotArmDockAnimPreview] Could not find the yaw / upperarm / forearm bones " +
                           "under '" + name + "'; nothing captured.", this);
            return;
        }

        _yawRest = _yaw.localRotation; _upperRest = _upper.localRotation; _foreRest = _fore.localRotation;
        if (_flo1 != null) _flo1Rest = _flo1.localRotation;
        if (_flo2 != null) _flo2Rest = _flo2.localRotation;
        if (_fup1 != null) _fup1Rest = _fup1.localRotation;
        if (_fup2 != null) _fup2Rest = _fup2.localRotation;

        Camera c = (dock != null && dock.dockCamera != null) ? dock.dockCamera : Camera.main;
        if (c != null)
        {
            _cam = c.transform;
            _camParent = _cam.parent;
            _camHomeLocalPos = _cam.localPosition;
            _camHomeLocalRot = _cam.localRotation;
        }

        _captured = true;
        _applied = false;
    }

    /// <summary>
    /// Puts the bones and the camera back exactly as captured. Skipped when nothing has been applied,
    /// because writing transforms in edit mode dirties the scene and this runs on every editor tick.
    /// </summary>
    public void RestoreRest()
    {
        if (!_captured || !_applied) { _applied = false; return; }
        WriteRest();
        WriteCameraHome();
        _applied = false;
    }

    void WriteRest()
    {
        if (_yaw != null) _yaw.localRotation = _yawRest;
        if (_upper != null) _upper.localRotation = _upperRest;
        if (_fore != null) _fore.localRotation = _foreRest;
        if (_flo1 != null) _flo1.localRotation = _flo1Rest;
        if (_flo2 != null) _flo2.localRotation = _flo2Rest;
        if (_fup1 != null) _fup1.localRotation = _fup1Rest;
        if (_fup2 != null) _fup2.localRotation = _fup2Rest;
    }

    void WriteCameraHome()
    {
        if (_cam == null) return;
        _cam.localPosition = _camHomeLocalPos;
        _cam.localRotation = _camHomeLocalRot;
    }

    /// <summary>
    /// Follows a camera that was moved by hand. Only ever runs on an idle edit-mode tick - preview off
    /// and nothing posed - where whatever the camera is holding IS its parking spot by definition, so
    /// there is nothing to lose and a stale snapshot to correct. Without it the captured home only ever
    /// changed on CaptureRest, and dragging the camera in the scene view left a spot behind that the
    /// blend would swing back to. Nothing here touches a transform, so an idle tick still cannot dirty
    /// the scene.
    /// </summary>
    void SyncCameraHome()
    {
        if (!_captured || _applied || _cam == null) return;
        _camParent = _cam.parent;
        _camHomeLocalPos = _cam.localPosition;
        _camHomeLocalRot = _cam.localRotation;
    }

    Transform Find(string boneName) { return FindDeep(transform, boneName); }

    static Transform FindDeep(Transform root, string boneName)
    {
        if (root == null) return null;
        if (string.Equals(root.name, boneName, System.StringComparison.OrdinalIgnoreCase)) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform f = FindDeep(root.GetChild(i), boneName);
            if (f != null) return f;
        }
        return null;
    }
}
