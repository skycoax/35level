// =====================================================================================================
//  ScientistRoutine.cs
//  A walked route with things done at the end of each leg: go there, turn, play an animation, wait,
//  move on. Authored entirely with handles in the scene view and a list in the inspector.
//  Unity 6000.5 / URP.
//
//  WHY ANIMATIONS ARE ADDRESSED BY NAME AND NOT BY AnimationClip
//  -------------------------------------------------------------
//  A stop names a STATE ("Sleeping"), it does not hold a clip reference. That looks like the weaker
//  choice and is the stronger one here, because the project owns three humanoid clips today and the
//  route already needs to talk about cooking and sleeping, which do not exist yet. A clip field would
//  force every unwritten stop to sit empty and every route to be re-wired the day the clips land.
//
//  With names, the controller is GENERATED from whatever sits in Assets/Animations - one state per
//  clip, named after the clip - so dropping scientist@Cooking.fbx into that folder and rebuilding is
//  the entire integration step. A stop naming a state that does not exist yet is not an error either:
//  it is reported once, in the inspector and in the console, and the character simply keeps the pose
//  he had. A half-built route stays runnable, which is what lets it be built at all.
//
//  WHY THE TRANSFORM IS DRIVEN AND NOT A RIGIDBODY OR AGENT
//  --------------------------------------------------------
//  Same reason TrackedChassisMotor drives its transform: this character shares a room with an IK arm
//  that resolves against world positions every frame, and a physics body's sub-step jitter reads as
//  the arm shaking. The floor is flat and the route is authored by hand, so there is nothing a
//  NavMesh would decide that the designer has not already decided by dragging a handle.
//
//  ROUTE SPACE
//  -----------
//  Stop positions are stored in the space of 'routeSpace', exactly like RobotArmCursorIK.baseSpace:
//  leave it null and they are plain world coordinates. Point it at a transform and the whole route
//  moves and yaws with that transform, which is what makes a route reusable on a moved set.
// =====================================================================================================

using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

[System.Serializable]
public class RoutineStop
{
    [Tooltip("Shown on the scene-view marker and in the list header. Purely for the person authoring " +
             "the route - nothing reads it at runtime.")]
    public string label = "Stop";

    [Tooltip("Where he stands, in routeSpace. Drag the handle in the scene view rather than typing.")]
    public Vector3 position;

    [Tooltip("Animator STATE name to play on arrival - not a clip. Must match a state in the " +
             "controller; rebuild the controller after adding clips to Assets/Animations. Leave " +
             "empty to hold whatever he was already doing.")]
    public string animationState = "Talking";

    [Min(0f)]
    [Tooltip("Seconds spent here once he has arrived and turned. The animation keeps looping for " +
             "this long, however short or long the clip itself is.")]
    public float dwellSeconds = 6f;

    [Tooltip("On: he keeps the heading he arrived on. Off: he turns to 'faceYaw' before acting - " +
             "which is what you want for a stop facing a stove or a bed.")]
    public bool faceAlongPath = true;

    [Tooltip("Heading held while acting, degrees in routeSpace. Drag the arrow tip in the scene view.")]
    public float faceYaw;

    [Tooltip("Fine nudge up or down from the marker, in metres. Normally 0: the MARKER ITSELF is the " +
             "surface he ends up on, so to put him in a bed you drag the marker onto the mattress " +
             "rather than typing a number here.")]
    public float surfaceOffset;

    [Tooltip("Let this stop's clip MOVE him with its own root motion instead of standing still.\n\n" +
             "For clips that travel as part of the action - getting up off a bed, climbing, stepping " +
             "aside. Root motion is off everywhere else on purpose: the route drives the transform " +
             "itself between stops, and a walk clip carrying 1.7 m/s of its own would add to that " +
             "instead of replacing it, sending him across the room at twice the speed.\n\n" +
             "He is levelled onto the marker BEFORE this is switched on, so the clip starts from the " +
             "right place and is free to take him somewhere else.")]
    public bool useRootMotion;

    [Tooltip("Marker colour in the scene view. Give sleeping and cooking different colours and the " +
             "route reads at a glance.")]
    public Color markerColor = new Color(0.25f, 0.8f, 1f);

    [Tooltip("Fired after he has arrived and turned, before the dwell starts.")]
    public UnityEvent onArrive;

    [Tooltip("Fired when the dwell ends, before he walks to the next stop.")]
    public UnityEvent onLeave;
}

[DisallowMultipleComponent]
public class ScientistRoutine : MonoBehaviour
{
    [Header("Route")]
    [Tooltip("Space the stop positions are written in. Null = world. Point it at a transform and the " +
             "whole route moves and rotates with it. Must be unscaled.")]
    public Transform routeSpace;

    public List<RoutineStop> stops = new List<RoutineStop>();

    [Tooltip("Off: he stops for good at the last stop.")]
    public bool loop = true;

    [Tooltip("Off: nothing happens until something calls Play().")]
    public bool playOnStart = true;

    [Header("Walking")]
    [Min(0f)] public float walkSpeed = 0.85f;
    [Min(1f)] public float turnSpeedDeg = 220f;

    [Tooltip("How close counts as arrived. Too small and he jitters on the spot at low frame rates.")]
    [Min(0.01f)] public float arriveRadius = 0.06f;

    [Tooltip("Animator state played while walking. Drop a locomotion clip into Assets/Animations and " +
             "rebuild the controller and this starts working with no other change.")]
    public string walkState = "Walking";

    [Tooltip("Played while walking when 'walkState' does not exist in the controller. This is what " +
             "keeps travel visually distinct from acting before there is a walk clip: without it he " +
             "would carry the PREVIOUS stop's action all the way to the next one.")]
    public string idleState = "Talking";

    [Tooltip("Ground speed the walk clip was authored at, in m/s. The animator is played at " +
             "walkSpeed / this while travelling, so the feet keep up with the movement instead of " +
             "skating. Mixamo walks are usually 1.3-1.5. Ignored while the walk state is missing.")]
    [Min(0.01f)] public float walkClipSpeed = 1.35f;

    [Min(0f)] public float crossFadeSeconds = 0.2f;

    [Header("Ground")]
    [Tooltip("Off: he keeps his authored Y. On: a ray per frame puts his feet on whatever is under him.")]
    public bool stickToFloor = true;
    public LayerMask floorMask = ~0;

    [Tooltip("Plant the POSE on the ground on arrival, not just the root.\n\n" +
             "Clips are authored around their own root, and where the body sits relative to that root " +
             "is different in every clip - on this rig the standing clips put the feet within a " +
             "centimetre of the root, but 'Laying Sleeping' puts the body 0.70 m ABOVE it and " +
             "'Getting Up' 0.90 m below. Grounding only the root therefore leaves a lying character " +
             "floating and a rising one buried. This measures the actual pose once the blend has " +
             "finished and shifts him so his lowest point rests on the surface.")]
    public bool levelPoseOnArrival = true;

    [Tooltip("Root motion is OFF by default and switched on only for the stops that tick " +
             "'useRootMotion'.\n\nLeaving it on globally is what makes a character wander: 'Talking' " +
             "on this rig carries 0.4 m/s of root drift and 'Walking' 1.7 m/s, so a route that steers " +
             "the transform itself would have both moving him at once. Untick this only if you mean " +
             "to hand all movement over to the clips.")]
    public bool forceNoRootMotion = true;

    [Tooltip("The ray starts this far above him and reaches this far below. Raise the first number if " +
             "he has to step onto anything.")]
    public float probeUp = 1f;
    public float probeDown = 3f;

    // ------------------------------------------------------------------------------------ state

    Animator _anim;
    Coroutine _run;
    int _index = -1;
    bool _acting;
    readonly HashSet<string> _warned = new HashSet<string>();

    /// <summary>Index of the stop he is at or heading for, -1 before the route starts.</summary>
    public int CurrentStop { get { return _index; } }

    /// <summary>True while he is standing at a stop doing its animation.</summary>
    public bool IsActing { get { return _acting; } }

    public bool IsRunning { get { return _run != null; } }

    // ------------------------------------------------------------------------------------ space

    public Vector3 ToWorld(Vector3 p) { return routeSpace != null ? routeSpace.TransformPoint(p) : p; }
    public Vector3 ToRoute(Vector3 p) { return routeSpace != null ? routeSpace.InverseTransformPoint(p) : p; }
    public float ToWorldYaw(float yaw) { return routeSpace != null ? yaw + routeSpace.eulerAngles.y : yaw; }

    // ------------------------------------------------------------------------------------ lifetime

    void Awake()
    {
        _anim = GetComponent<Animator>();
        if (_anim != null && forceNoRootMotion) _anim.applyRootMotion = false;
    }

    void OnEnable() { if (playOnStart) Play(); }

    void OnDisable() { Stop(); }

    // ------------------------------------------------------------------------------------ control

    public void Play()
    {
        if (!isActiveAndEnabled || stops == null || stops.Count == 0) return;
        Stop();
        _run = StartCoroutine(RunRoute());
    }

    public void Stop()
    {
        if (_run != null) StopCoroutine(_run);
        _run = null;
        _acting = false;

        // A route halted mid-stride would otherwise leave the Animator running at the walk's speed
        // scale for good, and every later animation on this character would play at the wrong rate.
        if (_anim != null) _anim.speed = 1f;
    }

    /// <summary>Teleport to a stop and continue the route from there. Out-of-range index is ignored.</summary>
    public void JumpToStop(int index)
    {
        if (stops == null || index < 0 || index >= stops.Count) return;
        Stop();
        transform.position = Grounded(ToWorld(stops[index].position));
        _index = index;
        _run = StartCoroutine(RunRoute(index));
    }

    // ------------------------------------------------------------------------------------ the route

    IEnumerator RunRoute(int startAt = 0)
    {
        int i = Mathf.Clamp(startAt, 0, stops.Count - 1);

        while (true)
        {
            RoutineStop s = stops[i];
            _index = i;

            yield return WalkTo(s);
            yield return TurnFor(s);

            _acting = true;
            PlayState(s.animationState);

            // Level AFTER the blend, not before. During a cross-fade the skeleton is still mostly in
            // the previous pose, so measuring here would plant the pose he is leaving.
            if (levelPoseOnArrival)
            {
                float blend = 0f;
                while (blend < crossFadeSeconds + 0.02f) { blend += Time.deltaTime; yield return null; }
                LevelPose(ToWorld(s.position).y + s.surfaceOffset);
            }

            // Only now, once he is standing where the marker says, does the clip get permission to
            // move him. Switching it on before the levelling would have the clip and the correction
            // fighting over the same transform for the length of the blend.
            SetRootMotion(s.useRootMotion);

            if (s.onArrive != null) s.onArrive.Invoke();

            float t = 0f;
            while (t < s.dwellSeconds) { t += Time.deltaTime; yield return null; }

            if (s.onLeave != null) s.onLeave.Invoke();
            SetRootMotion(false);
            _acting = false;

            i++;
            if (i >= stops.Count)
            {
                if (!loop) { _run = null; yield break; }
                i = 0;
            }
        }
    }

    IEnumerator WalkTo(RoutineStop s)
    {
        Vector3 target = ToWorld(s.position);

        // Compare on the ground plane only. Including Y would make a stop unreachable the moment the
        // floor under it sits a centimetre off the authored height, and he would shuffle there forever.
        Vector3 flat = target - transform.position; flat.y = 0f;
        if (flat.magnitude <= arriveRadius) yield break;

        // Travelling must LOOK different from acting, and that has to hold before a walk clip exists.
        // If walkState is there, use it and match its playback to the ground speed so the feet do not
        // skate. If it is not, fall back to the idle instead of leaving the last stop's action running
        // - a character who keeps cooking while crossing the room reads as broken, not as unfinished.
        // Travel is steered by StepToward, so the clip must not also move him. Walking carries
        // 1.7 m/s of its own on this rig - left on, it would add to the steering, not replace it.
        SetRootMotion(false);

        bool striding = PlayState(walkState);
        if (!striding) PlayState(idleState);
        if (_anim != null)
            _anim.speed = striding ? Mathf.Max(0.01f, walkSpeed / walkClipSpeed) : 1f;

        while (true)
        {
            flat = target - transform.position; flat.y = 0f;
            float dist = flat.magnitude;
            if (dist <= arriveRadius) break;

            Vector3 dir = flat / dist;
            transform.rotation = Quaternion.RotateTowards(
                transform.rotation, Quaternion.LookRotation(dir, Vector3.up),
                turnSpeedDeg * Time.deltaTime);

            // Step no further than what is left, or he overshoots and oscillates around the stop.
            float step = Mathf.Min(walkSpeed * Time.deltaTime, dist);
            transform.position = Grounded(transform.position + dir * step);

            yield return null;
        }

        // Back to authored speed BEFORE the action starts, or a stop reached at walkSpeed 0.4 would
        // play its cooking clip in slow motion.
        if (_anim != null) _anim.speed = 1f;
    }

    IEnumerator TurnFor(RoutineStop s)
    {
        if (s.faceAlongPath) yield break;

        Quaternion want = Quaternion.Euler(0f, ToWorldYaw(s.faceYaw), 0f);
        while (Quaternion.Angle(transform.rotation, want) > 0.5f)
        {
            transform.rotation = Quaternion.RotateTowards(transform.rotation, want,
                                                          turnSpeedDeg * Time.deltaTime);
            yield return null;
        }
        transform.rotation = want;
    }

    // ------------------------------------------------------------------------------------ helpers

    readonly RaycastHit[] _hits = new RaycastHit[16];

    /// <summary>
    /// Highest surface below 'from' that is NOT part of this character, within 'distance'.
    ///
    /// The self-exclusion is the whole point. A ray fired from inside his own capsule does not report
    /// it - Unity ignores colliders the ray starts inside - so a probe from waist height gets away
    /// with a plain Raycast. A probe from ABOVE his head does not: the first thing it meets is the top
    /// of his own capsule, "the floor" comes back as his scalp, and he is lifted by his own height
    /// once per stop until he is in the ceiling. Both probes go through here so neither can regress.
    /// </summary>
    bool GroundUnder(Vector3 from, float distance, out float y)
    {
        y = 0f;
        int n = Physics.RaycastNonAlloc(new Ray(from, Vector3.down), _hits, distance,
                                        floorMask, QueryTriggerInteraction.Ignore);
        bool found = false;
        float best = float.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            if (_hits[i].transform.IsChildOf(transform)) continue;
            if (_hits[i].point.y > best) { best = _hits[i].point.y; found = true; }
        }
        if (found) y = best;
        return found;
    }

    Vector3 Grounded(Vector3 p)
    {
        if (!stickToFloor) return p;
        float y;
        if (GroundUnder(p + Vector3.up * probeUp, probeUp + probeDown, out y)) p.y = y;
        return p;
    }

    /// <summary>
    /// One frame of walking toward a world point, using this component's speed, turn rate and ground
    /// probe. True once inside stopDistance. Exposed so the pursuit does not own a second, subtly
    /// different copy of the movement - one character must not walk two ways.
    /// </summary>
    public bool StepToward(Vector3 worldTarget, float stopDistance)
    {
        Vector3 flat = worldTarget - transform.position; flat.y = 0f;
        float dist = flat.magnitude;
        if (dist <= stopDistance) return true;

        Vector3 dir = flat / dist;
        transform.rotation = Quaternion.RotateTowards(
            transform.rotation, Quaternion.LookRotation(dir, Vector3.up), turnSpeedDeg * Time.deltaTime);
        transform.position = Grounded(transform.position +
            dir * Mathf.Min(walkSpeed * Time.deltaTime, dist - stopDistance));
        return false;
    }

    /// <summary>
    /// Shift him vertically so the LOWEST point of his current pose rests at targetY.
    ///
    /// The target is the STOP MARKER's own height, not a raycast. That is the whole difference between
    /// "he lies somewhere near the bed" and "he lies where you put the handle": a ray answers what is
    /// under his feet, and what is under his feet when he lies in a bed is the floor beside it. The
    /// marker is the only thing in the scene that knows the designer meant the mattress.
    ///
    /// Called once per stop, after the blend, so it measures the pose he is actually going to hold.
    /// </summary>
    public void LevelPose(float targetY)
    {
        Bounds b;
        if (!PoseBounds(out b)) return;

        float lift = targetY - b.min.y;

        // Nothing legitimate moves a character two metres vertically on arrival. If it wants to,
        // something is wrong with the stop, and silently teleporting him is worse than not levelling
        // at all - refuse, and say which numbers to look at.
        if (Mathf.Abs(lift) > 2f)
        {
            Debug.LogWarning(string.Format(
                "ScientistRoutine on '{0}': refusing to level the pose by {1:F2} m (target {2:F2}, " +
                "body bottom {3:F2}). Check that stop's marker height.", name, lift, targetY, b.min.y), this);
            return;
        }

        transform.position += Vector3.up * lift;
    }

    bool PoseBounds(out Bounds b)
    {
        b = new Bounds();
        bool any = false;
        foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
        {
            if (r is ParticleSystemRenderer) continue;
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }
        return any;
    }

    /// <summary>
    /// Root motion on or off for the moment. 'forceNoRootMotion' is the default the route returns to;
    /// a stop that ticks useRootMotion overrides it for the length of its dwell only.
    /// </summary>
    public void SetRootMotion(bool on)
    {
        if (_anim == null) return;
        _anim.applyRootMotion = forceNoRootMotion ? on : true;
    }

    /// <summary>Animator playback rate that keeps the walk clip in step with a given ground speed.</summary>
    public void ApplyStridePlayback(bool striding, float groundSpeed)
    {
        if (_anim == null) return;
        _anim.speed = striding ? Mathf.Max(0.01f, groundSpeed / walkClipSpeed) : 1f;
    }

    /// <summary>Switch to a state. False when the controller has no such state - reported once.</summary>
    public bool PlayState(string state)
    {
        if (_anim == null || string.IsNullOrEmpty(state)) return false;

        int hash = Animator.StringToHash(state);
        if (!_anim.HasState(0, hash))
        {
            // Once per name. A route referencing three clips that do not exist yet would otherwise
            // fill the console every frame and hide everything else.
            if (_warned.Add(state))
                Debug.LogWarning(string.Format(
                    "ScientistRoutine on '{0}': no Animator state named \"{1}\". Add the clip to " +
                    "Assets/Animations and run Tools > Scientist > 1. Rebuild Animator Controller.",
                    name, state), this);
            return false;
        }

        // Already in it, or already crossing into it. The second test matters: during a transition
        // GetCurrentAnimatorStateInfo still reports the state being left, so without it a stop whose
        // action equals the idle would restart its clip from frame 0 on arrival.
        if (_anim.IsInTransition(0))
        {
            if (_anim.GetNextAnimatorStateInfo(0).shortNameHash == hash) return true;
        }
        else if (_anim.GetCurrentAnimatorStateInfo(0).shortNameHash == hash) return true;

        _anim.CrossFadeInFixedTime(hash, crossFadeSeconds);
        return true;
    }

    /// <summary>Editor-facing: does the controller actually have this state? Empty name counts as fine.</summary>
    public bool HasState(string state)
    {
        if (string.IsNullOrEmpty(state)) return true;
        Animator a = _anim != null ? _anim : GetComponent<Animator>();
        return a != null && a.runtimeAnimatorController != null &&
               a.HasState(0, Animator.StringToHash(state));
    }
}
