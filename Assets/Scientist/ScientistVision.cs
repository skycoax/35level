// =====================================================================================================
//  ScientistVision.cs
//  What the scientist can see, and a cone you can look at that shows exactly that - not an
//  approximation of it. Unity 6000.5 / URP.
//
//  THE CONE IS BUILT FROM THE SAME RAYS THAT DECIDE DETECTION
//  ----------------------------------------------------------
//  A fan of raycasts is fired across the view angle every frame; each one stops at the first wall it
//  meets, and the mesh is built from where they stopped. So the drawn cone is cut by the workbench and
//  the alcove exactly where vision is cut by them. This matters more than it looks: a decorative cone
//  drawn as a flat wedge tells the player they are seen when they are behind the bench, and tells them
//  they are safe when they are not. The one thing a vision cone must never do is lie about the rule it
//  represents. Drawing it from the rays makes lying impossible.
//
//  DETECTION IS THREE POINTS, NOT ONE
//  -----------------------------------
//  A single ray at the target's pivot misses a tracked robot 0.30 m tall whenever the pivot happens to
//  sit behind a chair leg, and hits it through a gap the body does not fit through. The target is
//  sampled at its base, middle and top, and any clear line counts as seen.
//
//  THE TIMER RISES AND FALLS
//  --------------------------
//  Detection is not a boolean edge. Suspicion accumulates while the target is in view and drains when
//  it is not, so ducking behind the bench for half a second buys back half a second. That is what
//  makes the two seconds READABLE - the player can watch the cone change colour and understand the
//  rule from one near miss instead of from a death.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

/// <summary>Which direction a character is treated as looking. See ScientistVision.gazeAxis.</summary>
public enum GazeAxis
{
    CharacterForward,
    BoneForward, BoneBack,
    BoneRight, BoneLeft,
    BoneUp, BoneDown,
}

[DisallowMultipleComponent]
[RequireComponent(typeof(ScientistRoutine))]
public class ScientistVision : MonoBehaviour
{
    [Header("Who he is looking for")]
    [Tooltip("The thing that must not be seen. Left empty, the first object tagged with 'targetTag' " +
             "is used - which is how the tracked robot gets picked up without wiring.")]
    public Transform target;
    public string targetTag = "Player";

    [Tooltip("Vertical span of the target sampled for line of sight, in metres above its pivot. " +
             "Base, middle and top are tested; any clear line counts as seen.")]
    public float targetHeight = 0.45f;

    [Header("Eyes")]
    [Tooltip("Where sight starts. Empty = this transform raised by 'eyeHeight'. This is the cone's " +
             "ORIGIN only - which way it points is 'gazeAxis' below.")]
    public Transform eye;
    public float eyeHeight = 1.62f;

    [Tooltip("Which direction counts as looking.\n\n" +
             "CharacterForward is right on every rig and is the default: he faces where he walks and " +
             "where a stop's faceYaw turned him.\n\n" +
             "The Bone* options read an axis off the 'eye' transform so the cone follows his head. " +
             "WHICH axis is per-rig: Unity assumes +Z forward, but this ValveBiped model gazes along " +
             "its bone's -Y, and taking +Z on it puts the cone 75 degrees off. Use the component's " +
             "context menu > 'Detect Gaze Axis From Bone' to measure it instead of guessing.")]
    public GazeAxis gazeAxis = GazeAxis.CharacterForward;

    [Tooltip("Turns the cone on the spot. For a rig whose gaze sits between two axes, or to aim a " +
             "guard slightly off his walking direction.")]
    [Range(-180f, 180f)] public float gazeYawOffset;

    [Range(5f, 360f)] public float viewAngle = 95f;
    [Min(0.1f)] public float viewDistance = 5.5f;

    [Tooltip("What blocks sight. Leave everything on and the walls, the bench and the printer all " +
             "occlude, which is what you want.")]
    public LayerMask obstacleMask = ~0;

    [Header("Detection")]
    [Tooltip("Seconds of continuous sight before he is certain. This is the number the whole feeling " +
             "of the game hangs on.")]
    [Min(0.05f)] public float secondsToDetect = 2f;

    [Tooltip("How fast suspicion drains once the target is out of sight, relative to how fast it " +
             "built. 1 = symmetric. Below 1 he stays suspicious longer than it took to alarm him.")]
    [Min(0f)] public float forgetRateScale = 0.7f;

    [Header("Cone look")]
    public bool drawInGame = true;
    [Tooltip("More segments = smoother edges around obstacles, and one raycast each.")]
    [Range(8, 200)] public int segments = 72;
    [Tooltip("How far above the floor the cone mesh sits. Low enough to read as a floor pool of light.")]
    public float coneHeight = 0.12f;

    public Color calmColor = new Color(0.35f, 0.72f, 1f, 0.16f);
    public Color alertColor = new Color(1f, 0.35f, 0.28f, 0.34f);
    [Min(0f)] public float coneIntensity = 1f;

    [Header("Events")]
    public UnityEvent onSpotted;      // first frame the target becomes visible
    public UnityEvent onLostSight;    // target left view
    public UnityEvent onAlerted;      // suspicion reached 1 - this is the point of no return

    // ------------------------------------------------------------------------------------ state

    float _suspicion;                 // 0..1
    bool _visible;
    bool _alerted;

    public bool TargetVisible { get { return _visible; } }
    public float Suspicion { get { return _suspicion; } }
    public bool Alerted { get { return _alerted; } }

    Transform _cone;
    Mesh _mesh;
    MeshRenderer _renderer;
    Material _mat;
    static readonly int s_ColorId = Shader.PropertyToID("_Color");
    static readonly int s_IntensityId = Shader.PropertyToID("_Intensity");

    readonly List<Vector3> _verts = new List<Vector3>();
    readonly List<Vector2> _uvs = new List<Vector2>();
    readonly List<int> _tris = new List<int>();

    Vector3 EyePos { get { return eye != null ? eye.position : transform.position + Vector3.up * eyeHeight; } }
    Vector3 EyeFwd
    {
        get
        {
            Vector3 f = RawGaze();

            // Yaw only. Keeping the pitch would tilt the whole cone with every nod of the talking
            // animation, and a cone that bobs reads as a bug even when the maths is right. It also
            // matters more on a bone axis that is nearly vertical - flattening is what makes reading
            // the gaze off -Y stable at all.
            f.y = 0f;
            if (f.sqrMagnitude < 1e-6f)
            {
                f = transform.forward; f.y = 0f;
                if (f.sqrMagnitude < 1e-6f) return Vector3.forward;
            }
            f.Normalize();

            return Mathf.Abs(gazeYawOffset) > 0.01f
                ? Quaternion.Euler(0f, gazeYawOffset, 0f) * f
                : f;
        }
    }

    Vector3 RawGaze()
    {
        if (gazeAxis == GazeAxis.CharacterForward || eye == null) return transform.forward;
        switch (gazeAxis)
        {
            case GazeAxis.BoneForward: return eye.forward;
            case GazeAxis.BoneBack:    return -eye.forward;
            case GazeAxis.BoneRight:   return eye.right;
            case GazeAxis.BoneLeft:    return -eye.right;
            case GazeAxis.BoneUp:      return eye.up;
            case GazeAxis.BoneDown:    return -eye.up;
        }
        return transform.forward;
    }

    /// <summary>
    /// Pick the bone axis that currently points most nearly the way the body faces. Run it in the
    /// bind pose - the head is neutral there, so the winner is the rig's real convention rather than
    /// wherever this frame's animation happens to have turned his head.
    /// </summary>
    [ContextMenu("Detect Gaze Axis From Bone")]
    public void DetectGazeAxis()
    {
        if (eye == null) { Debug.LogWarning("ScientistVision: assign 'eye' first.", this); return; }

        Vector3 body = transform.forward; body.y = 0f;
        if (body.sqrMagnitude < 1e-6f) return;
        body.Normalize();

        GazeAxis[] options =
        {
            GazeAxis.BoneForward, GazeAxis.BoneBack, GazeAxis.BoneRight,
            GazeAxis.BoneLeft, GazeAxis.BoneUp, GazeAxis.BoneDown,
        };

        GazeAxis best = GazeAxis.CharacterForward;
        float bestDot = -2f;
        GazeAxis was = gazeAxis;
        foreach (GazeAxis o in options)
        {
            gazeAxis = o;
            Vector3 a = RawGaze(); a.y = 0f;
            if (a.sqrMagnitude < 1e-5f) continue;                 // axis is vertical: carries no yaw
            float dot = Vector3.Dot(a.normalized, body);
            if (dot > bestDot) { bestDot = dot; best = o; }
        }
        gazeAxis = was;

        if (bestDot < 0.7f)
        {
            Debug.LogWarning(string.Format(
                "ScientistVision: no bone axis lines up with the body (best {0} at {1:F2}). The rig " +
                "is probably mid-animation - run this in the bind pose, or leave gazeAxis on " +
                "CharacterForward.", best, bestDot), this);
            return;
        }

        gazeAxis = best;
        gazeYawOffset = 0f;
        Debug.Log(string.Format("ScientistVision: gaze axis = {0} (dot {1:F3} with body forward).",
                                best, bestDot), this);
    }

    // ------------------------------------------------------------------------------------ lifetime

    void Awake()
    {
        if (target == null && !string.IsNullOrEmpty(targetTag))
        {
            GameObject g = GameObject.FindGameObjectWithTag(targetTag);
            if (g != null) target = g.transform;
        }
        if (drawInGame) BuildConeObject();
    }

    void OnDisable()
    {
        _visible = false;
        if (_cone != null) _cone.gameObject.SetActive(false);
    }

    void OnEnable() { if (_cone != null) _cone.gameObject.SetActive(drawInGame); }

    void OnDestroy()
    {
        // HideFlags.DontSave also means "do not destroy on scene load", so an unparented cone would
        // survive the restart and pile up one ghost per death. Clean it up by hand.
        if (_cone != null) DestroyImmediate(_cone.gameObject);
        if (_mat != null) DestroyImmediate(_mat);
        if (_mesh != null) DestroyImmediate(_mesh);
    }

    void LateUpdate()
    {
        bool wasVisible = _visible;
        _visible = CanSeeTarget();

        if (_visible && !wasVisible && onSpotted != null) onSpotted.Invoke();
        if (!_visible && wasVisible && onLostSight != null) onLostSight.Invoke();

        float rate = 1f / Mathf.Max(0.05f, secondsToDetect);
        _suspicion = Mathf.Clamp01(_suspicion +
            (_visible ? rate : -rate * forgetRateScale) * Time.deltaTime);

        if (!_alerted && _suspicion >= 1f)
        {
            _alerted = true;
            if (onAlerted != null) onAlerted.Invoke();
        }

        if (drawInGame && _cone != null) RebuildCone();
    }

    /// <summary>Forget everything and go back to calm. Used when the level restarts.</summary>
    public void ResetVision() { _suspicion = 0f; _alerted = false; _visible = false; }

    // ------------------------------------------------------------------------------------ seeing

    public bool CanSeeTarget()
    {
        if (target == null) return false;

        Vector3 eyePos = EyePos;
        Vector3 basePos = target.position;

        Vector3 flat = basePos - eyePos; flat.y = 0f;
        if (flat.sqrMagnitude > viewDistance * viewDistance) return false;
        if (Vector3.Angle(EyeFwd, flat.normalized) > viewAngle * 0.5f) return false;

        for (int i = 0; i < 3; i++)
        {
            Vector3 p = basePos + Vector3.up * (targetHeight * i * 0.5f);
            Vector3 d = p - eyePos;
            float dist = d.magnitude;
            if (dist > viewDistance) continue;

            RaycastHit hit;
            if (!Physics.Raycast(eyePos, d / dist, out hit, dist, obstacleMask, QueryTriggerInteraction.Ignore))
                return true;                                       // nothing in the way at all
            if (hit.transform == target || hit.transform.IsChildOf(target))
                return true;                                       // the first thing hit IS the target
        }
        return false;
    }

    // ------------------------------------------------------------------------------------ the cone

    void BuildConeObject()
    {
        if (_cone != null) return;

        // NOT a child of the character. This model is scaled to 0.2824 to bring a 6.3-unit ValveBiped
        // rig down to human size, and a child inherits that: the mesh is authored in metres, so
        // parenting silently renders a 5.5 m cone as a 1.55 m puddle around his shoes. The transform
        // is driven explicitly every frame anyway, so the parent bought nothing to begin with.
        var go = new GameObject("VisionCone");
        go.hideFlags = HideFlags.DontSave;                // runtime-only: never written into the scene
        _cone = go.transform;
        _cone.localScale = Vector3.one;

        _mesh = new Mesh { name = "VisionCone" };
        _mesh.MarkDynamic();
        go.AddComponent<MeshFilter>().sharedMesh = _mesh;

        _renderer = go.AddComponent<MeshRenderer>();
        _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _renderer.receiveShadows = false;
        _renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        _renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

        Shader sh = Shader.Find("Scientist/VisionCone");
        if (sh == null)
        {
            Debug.LogWarning("ScientistVision: shader 'Scientist/VisionCone' not found - the cone " +
                             "will not draw. Is VisionCone.shader in the project?", this);
            return;
        }
        // Own material instance, written to directly. A MaterialPropertyBlock would be the usual
        // answer, but under URP's SRP Batcher per-instance blocks are the source of an evening spent
        // wondering why a colour never changes - and there is exactly one cone per character anyway.
        _mat = new Material(sh) { hideFlags = HideFlags.DontSave };
        _renderer.sharedMaterial = _mat;
    }

    void RebuildCone()
    {
        Vector3 origin = EyePos;
        origin.y = transform.position.y + coneHeight;      // the pool sits near the floor, not at eye level

        // The mesh is authored in the cone object's local space, and the object is parked at the
        // origin facing the gaze - so the vertices are the same numbers every frame and only the
        // transform moves. Rebuilding in world space instead would make every vertex depend on the
        // character's position and lose all precision by the far corner of a large level.
        _cone.SetPositionAndRotation(origin, Quaternion.LookRotation(EyeFwd, Vector3.up));

        _verts.Clear(); _uvs.Clear(); _tris.Clear();

        float half = viewAngle * 0.5f;
        float step = viewAngle / segments;

        Vector3 prev = Vector3.zero; float prevU = 0f;
        for (int i = 0; i <= segments; i++)
        {
            float ang = -half + step * i;
            float u = ang / half;                                   // -1 .. 1 across the fan

            Vector3 dirLocal = Quaternion.Euler(0f, ang, 0f) * Vector3.forward;
            Vector3 dirWorld = _cone.TransformDirection(dirLocal);

            float d = viewDistance;
            RaycastHit hit;
            // Cast from the EYE, not from the low mesh origin: sight is blocked by what is in front of
            // his eyes. Casting from ankle height would let the cone spill under the workbench top.
            if (Physics.Raycast(EyePos, dirWorld, out hit, viewDistance, obstacleMask,
                                QueryTriggerInteraction.Ignore))
                d = hit.distance;

            Vector3 p = dirLocal * d;

            if (i > 0)
            {
                // Three fresh vertices per triangle so the apex carries its own U. Sharing one apex
                // vertex would interpolate the edge fade toward a single centre value and smear the
                // soft rim across the whole wedge.
                int b = _verts.Count;
                _verts.Add(Vector3.zero); _uvs.Add(new Vector2((prevU + u) * 0.5f, 0f));
                _verts.Add(prev);         _uvs.Add(new Vector2(prevU, prev.magnitude / viewDistance));
                _verts.Add(p);            _uvs.Add(new Vector2(u, d / viewDistance));
                _tris.Add(b); _tris.Add(b + 1); _tris.Add(b + 2);
            }

            prev = p; prevU = u;
        }

        _mesh.Clear();
        _mesh.SetVertices(_verts);
        _mesh.SetUVs(0, _uvs);
        _mesh.SetTriangles(_tris, 0, false);
        _mesh.RecalculateBounds();

        if (_mat != null)
        {
            _mat.SetColor(s_ColorId, Color.Lerp(calmColor, alertColor, _suspicion));
            _mat.SetFloat(s_IntensityId, coneIntensity);
        }
    }

    // ------------------------------------------------------------------------------------ gizmo

    void OnDrawGizmosSelected()
    {
        Vector3 e = EyePos;
        Vector3 f = EyeFwd;
        Gizmos.color = new Color(alertColor.r, alertColor.g, alertColor.b, 0.9f);

        Vector3 l = Quaternion.Euler(0f, -viewAngle * 0.5f, 0f) * f;
        Vector3 r = Quaternion.Euler(0f, viewAngle * 0.5f, 0f) * f;
        Gizmos.DrawLine(e, e + l * viewDistance);
        Gizmos.DrawLine(e, e + r * viewDistance);

        if (target != null)
        {
            Gizmos.color = CanSeeTarget() ? Color.red : new Color(1f, 1f, 1f, 0.25f);
            Gizmos.DrawLine(e, target.position + Vector3.up * targetHeight * 0.5f);
        }
    }
}
