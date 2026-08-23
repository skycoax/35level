// =====================================================================================================
//  ScientistPursuit.cs
//  What happens after he is certain: the routine is abandoned, he walks the player down, and switches
//  it off. Unity 6000.5 / URP.
//
//  IT REUSES THE ROUTINE'S LEGS
//  -----------------------------
//  Movement goes through ScientistRoutine.StepToward rather than being re-implemented here. A chase
//  written with its own speed, its own turn rate and its own ground probe drifts from the patrol over
//  time - different footfall, different clipping through the same table - and the difference is only
//  ever noticed as "the chase feels wrong" long after the two copies stopped matching.
//
//  THE CHASE DOES NOT RE-CHECK VISION
//  -----------------------------------
//  Once alerted he keeps coming even if the player breaks line of sight. That is a design decision,
//  not an oversight: two seconds of grace is the whole warning the player gets, and a pursuit that
//  can be shaken by stepping behind the bench turns that warning into a suggestion. 'giveUpSeconds'
//  exists for the version where it should be shakeable, and is off by default.
//
//  CATCHING IS AN ANIMATION, NOT AN INSTANT
//  -----------------------------------------
//  He arrives, turns to face what he caught, and plays a state for a moment before the level ends.
//  Without that beat the screen simply cuts on contact and reads as a crash rather than a defeat -
//  and the player never sees what killed them.
// =====================================================================================================

using System.Collections;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

[DisallowMultipleComponent]
[RequireComponent(typeof(ScientistRoutine))]
[RequireComponent(typeof(ScientistVision))]
public class ScientistPursuit : MonoBehaviour
{
    [Header("Chase")]
    [Tooltip("Metres per second while hunting. Faster than the patrol walk on purpose - the change of " +
             "pace is the clearest signal the player gets that the rules just changed.")]
    [Min(0.05f)] public float chaseSpeed = 1.45f;

    [Tooltip("How close he has to get before he can switch the machine off.")]
    [Min(0.1f)] public float catchDistance = 0.85f;

    [Tooltip("Animator state while hunting. Falls back to the routine's idle when missing, exactly " +
             "like the patrol walk does.")]
    public string chaseState = "Walking";

    [Tooltip("0 = he never gives up. Above 0, he returns to his route after this many seconds " +
             "without seeing the target.")]
    [Min(0f)] public float giveUpSeconds = 0f;

    [Header("The kill")]
    [Tooltip("Played once he has reached the target, before the level ends.")]
    public string catchState = "Standing Arguing";

    [Tooltip("Seconds of that animation before onCaught fires. This is the beat that makes losing " +
             "legible instead of abrupt.")]
    [Min(0f)] public float catchAnimSeconds = 1.4f;

    [Header("Losing")]
    [Tooltip("Reload the active scene after onCaught. Turn off to handle the loss yourself through " +
             "the event - a fade, a menu, a retry screen.")]
    public bool restartLevel = true;

    [Min(0f)] public float restartDelay = 1.2f;

    [Header("Events")]
    public UnityEvent onChaseBegin;
    public UnityEvent onCaught;
    public UnityEvent onGaveUp;

    ScientistRoutine _routine;
    ScientistVision _vision;
    Coroutine _chase;
    bool _caught;

    public bool IsChasing { get { return _chase != null; } }
    public bool PlayerCaught { get { return _caught; } }

    void Awake()
    {
        _routine = GetComponent<ScientistRoutine>();
        _vision = GetComponent<ScientistVision>();
    }

    void OnEnable() { _vision.onAlerted.AddListener(BeginChase); }
    void OnDisable() { _vision.onAlerted.RemoveListener(BeginChase); }

    public void BeginChase()
    {
        if (_chase != null || _caught) return;
        _routine.Stop();                       // the patrol is over; it must not fight us for the transform
        _chase = StartCoroutine(Chase());
        if (onChaseBegin != null) onChaseBegin.Invoke();
    }

    IEnumerator Chase()
    {
        Transform target = _vision.target;
        if (target == null) { _chase = null; yield break; }

        float patrolSpeed = _routine.walkSpeed;
        _routine.walkSpeed = chaseSpeed;

        bool striding = _routine.PlayState(chaseState);
        if (!striding) _routine.PlayState(_routine.idleState);
        _routine.ApplyStridePlayback(striding, chaseSpeed);

        float unseen = 0f;

        while (target != null)
        {
            if (_routine.StepToward(target.position, catchDistance)) break;

            if (giveUpSeconds > 0f)
            {
                unseen = _vision.TargetVisible ? 0f : unseen + Time.deltaTime;
                if (unseen >= giveUpSeconds)
                {
                    // Put back everything the chase changed before handing control back, or the patrol
                    // resumes at chase speed and never walks normally again.
                    _routine.walkSpeed = patrolSpeed;
                    _routine.ApplyStridePlayback(false, patrolSpeed);
                    _vision.ResetVision();
                    _chase = null;
                    if (onGaveUp != null) onGaveUp.Invoke();
                    _routine.Play();
                    yield break;
                }
            }
            yield return null;
        }

        _routine.walkSpeed = patrolSpeed;
        _routine.ApplyStridePlayback(false, patrolSpeed);

        // Face what he caught. Turning here rather than snapping keeps it readable at any frame rate.
        if (target != null)
        {
            Vector3 flat = target.position - transform.position; flat.y = 0f;
            if (flat.sqrMagnitude > 1e-5f)
            {
                Quaternion want = Quaternion.LookRotation(flat.normalized, Vector3.up);
                while (Quaternion.Angle(transform.rotation, want) > 2f)
                {
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, want,
                        _routine.turnSpeedDeg * Time.deltaTime);
                    yield return null;
                }
            }
        }

        _routine.PlayState(catchState);
        yield return new WaitForSeconds(catchAnimSeconds);

        _caught = true;
        _chase = null;
        if (onCaught != null) onCaught.Invoke();

        if (restartLevel)
        {
            yield return new WaitForSeconds(restartDelay);
            Restart();
        }
    }

    /// <summary>Reload the level. Also callable from a UI button wired to onCaught.</summary>
    public void Restart()
    {
        Scene s = SceneManager.GetActiveScene();

        // buildIndex is -1 for a scene that was never added to Build Settings. Loading by name fails
        // the same way, so say which fix is needed instead of leaving a silent no-op at the exact
        // moment the player expects to start over.
        if (s.buildIndex < 0)
        {
            Debug.LogError("ScientistPursuit: '" + s.name + "' is not in Build Settings, so it " +
                           "cannot be reloaded. Add it under File > Build Profiles > Scene List.", this);
            return;
        }
        SceneManager.LoadScene(s.buildIndex);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.3f, 0.25f, 0.8f);
        Gizmos.DrawWireSphere(transform.position, catchDistance);
    }
}
