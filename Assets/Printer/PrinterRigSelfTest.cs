// =====================================================================================================
//  PrinterRigSelfTest.cs
//  Drives the whole printer cycle once, in play mode, and logs a PASS/FAIL line per step.
//  Unity 6000.5 / URP. No namespace. OFF by default - tick 'run' to arm it.
//
//  WHY THIS SHIPS INSTEAD OF BEING THROWN AWAY
//  -------------------------------------------
//  Every interesting thing this feature does is a multi-second, multi-frame sequence: a key takes
//  0.4 s of dwell to fire, the hatch takes 1.2 s to eat a prop, a print takes 18 s. None of it can be
//  checked from a single editor command, and any check that spans several commands is at the mercy of
//  a domain reload restarting play mode halfway through - which is exactly what happened while this
//  was being written. A component that lives in the scene runs the whole thing from Start every time
//  play begins, so a reload costs a rerun rather than a false result.
//
//  It is also the acceptance test for the ONE contract this feature has with someone else's code:
//  step 4 asserts that the finished part carries a Grabbable with real bounds, a Rigidbody, a collider,
//  and an oriented width the gripper's jaw will actually accept. Move the printer, rescale it, or edit
//  the catalogue to something enormous, and this is what tells you.
//
//  HOW IT PRESSES THE KEYS
//  -----------------------
//  Through RobotArmGripper.cursorOverride, the same public hook RobotArmCameraDock uses to drive the
//  arm from the turret. The test parks a transform over a key and lets the real arm travel there and
//  the real PrinterButton sense it - it does NOT call OnConsoleButton directly, because that would
//  skip the only part of the key that can actually be wrong.
//
//  It restores cursorOverride in OnDisable, so a test interrupted mid-run cannot leave the arm
//  permanently steered at a console key.
// =====================================================================================================

using System.Collections;
using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("3D Printer/Printer Rig Self Test")]
public class PrinterRigSelfTest : MonoBehaviour
{
    // ---------------------------------------------------------------------------------------- arming
    [Header("Arming")]
    [Tooltip("OFF: this component does nothing at all. Tick it, press play, and read the console.")]
    public bool run;

    [Tooltip("Seconds to wait after play begins before starting, so the gripper has finished the jaw " +
             "calibration sweep it does in its own Awake.")]
    [Range(0f, 10f)] public float startDelay = 1.0f;

    [Tooltip("Grams of filament to put on the test channel before the print step. The deposit step " +
             "measures its own credit separately, so this only guarantees the print can be paid for.")]
    public float seedGrams = 300f;

    [Tooltip("Which filament channel to seed and print from.")]
    public int seedChannel = 4;

    [Tooltip("Give up on any single step after this long and report it as a failure rather than " +
             "hanging the test forever.")]
    [Range(2f, 120f)] public float stepTimeout = 14f;

    [Tooltip("ON: a key that the arm cannot reach is reported as a failure and then commanded " +
             "directly, so the print and hand-over steps still run. That distinction matters - " +
             "'the arm could not get there' and 'the printer is broken' are different bugs, and a " +
             "test that stops at the first one never tells you about the second.")]
    public bool continueWhenArmCannotReach = true;

    // ------------------------------------------------------------------------------------ references
    [Header("References (found at Start when left empty)")]
    public Printer3DMachine machine;
    public PrinterFilament filament;
    public PrinterIntake intake;
    public RobotArmGripper gripper;

    // ==================================================================================== runtime state
    Transform _probe;
    Transform _savedOverride;
    int _pass, _fail;

    // ========================================================================================== setup
    void Start()
    {
        if (!run) return;
        StartCoroutine(RunAll());
    }

    void OnDisable()
    {
        // Never leave the arm steered at a console key because the test was interrupted.
        if (gripper != null) gripper.cursorOverride = _savedOverride;
        if (_probe != null) Destroy(_probe.gameObject);
    }

    void Resolve()
    {
        if (machine == null) machine = FindAnyObjectByType<Printer3DMachine>();
        if (filament == null && machine != null) filament = machine.filament;
        if (filament == null) filament = FindAnyObjectByType<PrinterFilament>();
        if (intake == null) intake = FindAnyObjectByType<PrinterIntake>();
        if (gripper == null) gripper = FindAnyObjectByType<RobotArmGripper>();
    }

    // =========================================================================================== steps
    IEnumerator RunAll()
    {
        yield return new WaitForSeconds(startDelay);
        Resolve();

        _pass = 0;
        _fail = 0;
        Debug.Log("[PrinterRigSelfTest] ---- start ----", this);

        if (machine == null || filament == null || intake == null || gripper == null)
        {
            Debug.LogError("[PrinterRigSelfTest] FAIL 0/wiring: machine=" + (machine != null) +
                           " filament=" + (filament != null) + " intake=" + (intake != null) +
                           " gripper=" + (gripper != null), this);
            yield break;
        }
        Report(true, "0/wiring", "all four components found");

        GameObject probeGo = new GameObject("[PrinterRigSelfTest] Probe");
        probeGo.hideFlags = HideFlags.DontSave;
        _probe = probeGo.transform;
        _savedOverride = gripper.cursorOverride;

        yield return StartCoroutine(StepDeposit());
        yield return StartCoroutine(StepKeys());
        yield return StartCoroutine(StepPrint());

        gripper.cursorOverride = _savedOverride;
        if (_probe != null) Destroy(_probe.gameObject);

        Debug.Log("[PrinterRigSelfTest] ---- done: " + _pass + " passed, " + _fail + " failed ----", this);
    }

    // -------------------------------------------------------------------------------- 1: the hatch
    IEnumerator StepDeposit()
    {
        Grabbable prop = FindLooseProp();
        if (prop == null)
        {
            Report(false, "1/deposit", "no free Grabbable on the bench to feed the hatch");
            yield break;
        }

        string propName = prop.name;
        int channel;
        float quote = filament.QuoteDeposit(prop, out channel);
        float before = filament.Grams(channel);

        // Put it exactly where the gripper's own release would leave it: lowest corner on the tray
        // floor. Anywhere else and this would be testing the test, not the hatch.
        float minY, maxY;
        prop.GetWorldHeightSpan(out minY, out maxY);
        float halfHeight = (maxY - minY) * 0.5f;
        Rigidbody body = prop.Body;
        if (body != null)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        prop.BodyTransform.position = intake.transform.position + Vector3.up * (halfHeight + 0.004f);

        float deadline = Time.time + stepTimeout;
        while (Time.time < deadline)
        {
            if (prop == null) break;                                   // eaten and destroyed
            yield return null;
        }

        float after = filament.Grams(channel);
        float gained = after - before;
        bool ok = (prop == null) && gained > quote * 0.9f;
        Report(ok, "1/deposit", propName + " -> " + gained.ToString("F1") + " g on " +
                                filament.GetChannel(channel).name + " (quoted " + quote.ToString("F1") +
                                " g), lid=" + intake.Lid01.ToString("F2"));
    }

    Grabbable FindLooseProp()
    {
        Grabbable[] all = FindObjectsByType<Grabbable>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
            if (all[i] != null && all[i].CanBeGrabbed) return all[i];
        return null;
    }

    // ------------------------------------------------------------------------- 2: the console keys
    IEnumerator StepKeys()
    {
        if (machine.nextButton == null || machine.previousButton == null)
        {
            Report(false, "2/keys", "Previous or Next key is not wired to the machine");
            yield break;
        }

        int start = machine.selected;

        // NEXT: the arm has to travel there and dwell before anything happens.
        gripper.cursorOverride = _probe;
        _probe.position = machine.nextButton.CapTopWorld;

        // Wait for the arm to arrive over the key, then click it. Sitting there does nothing now, by
        // design, so the test has to press the button like a player would.
        bool advanced = false;
        float deadline = Time.time + stepTimeout;
        while (Time.time < deadline && !machine.nextButton.IsHovered) yield return null;

        if (machine.nextButton.IsHovered)
        {
            yield return null;
            machine.nextButton.PressFromCode();
            yield return null;
        }
        advanced = machine.selected != start;

        if (advanced)
        {
            Report(true, "2a/next", "selected " + start + " -> " + machine.selected +
                                    ", press01=" + machine.nextButton.Press01.ToString("F2") +
                                    ", cap sank " +
                                    (machine.nextButton.travel * machine.nextButton.Press01 * 1000f).ToString("F1") +
                                    " mm");
        }
        else
        {
            Report(false, "2a/next", "arm never armed the key. " + WhyNotReached(machine.nextButton));
            if (!continueWhenArmCannotReach) yield break;
            machine.OnConsoleButton(PrinterButtonAction.Next, machine.nextButton);
            yield return null;
            Report(machine.selected != start, "2a/next (direct)",
                   "commanded without the arm: selected " + start + " -> " + machine.selected);
        }

        // No repeat step any more. The key is a physical push: it re-arms only once the fingertip
        // has come back out past releaseFraction, so "hold still and it keeps firing" is exactly
        // the behaviour that was deliberately removed.

        // PREVIOUS: walk back, and confirm the key that was held has released. Skipped when the
        // machine has already been commanded into a job - the catalogue is deliberately frozen while
        // printing, so a refusal there is correct behaviour and not something to report as a failure.
        int beforePrev = machine.selected;
        if (machine.State != PrinterState.Idle && machine.State != PrinterState.Ready)
        {
            Report(true, "2c/previous", "skipped: machine is " + machine.State +
                                        ", the catalogue is frozen on purpose while a job runs");
        }
        else if (advanced)
        {
            gripper.cursorOverride = _probe;
            _probe.position = machine.previousButton.CapTopWorld;
            deadline = Time.time + stepTimeout;
            while (Time.time < deadline && !machine.previousButton.IsHovered) yield return null;
            if (machine.previousButton.IsHovered) { yield return null; machine.previousButton.PressFromCode(); yield return null; }
            Report(machine.selected != beforePrev, "2c/previous",
                   "selected " + beforePrev + " -> " + machine.selected +
                   ", Next released to " + machine.nextButton.Press01.ToString("F2"));
        }
        else if (continueWhenArmCannotReach)
        {
            machine.OnConsoleButton(PrinterButtonAction.Previous, machine.previousButton);
            yield return null;
            Report(machine.selected != beforePrev, "2c/previous (direct)",
                   "commanded without the arm: selected " + beforePrev + " -> " + machine.selected);
        }
    }

    /// <summary>
    /// Why a key never fired, in the terms the key itself uses. Almost always one of two things: the
    /// arm is somewhere else entirely, or the cap is not up in the fingers' path - which is what
    /// happens the moment the arm is re-scaled, re-tuned or re-mounted onto something else. The fix
    /// for the second one is Tools > 3D Printer > Refit Console Keys To Arm.
    /// </summary>
    string WhyNotReached(PrinterButton key)
    {
        Vector3 jaw = gripper.JawMidpointWorld;
        Vector3 top = key.CapTopWorld;
        Vector2 pad = key.FootprintHalfWorld;

        Vector3 d = jaw - top;
        float planar = Vector3.ProjectOnPlane(d, key.transform.up).magnitude;
        float above = Vector3.Dot(d, key.transform.up);

        return "jaw is " + (planar * 1000f).ToString("F0") + " mm off the cap in plan (footprint " +
               (pad.x * 2000f).ToString("F0") + " x " + (pad.y * 2000f).ToString("F0") + " mm + " +
               (key.edgeMargin * 1000f).ToString("F0") + " mm margin) and " +
               (above * 1000f).ToString("F0") + " mm above its top face - it has to get " +
               (key.travel * 1000f).ToString("F0") + " mm BELOW it. Arm root '" +
               gripper.transform.root.name + "', ik.deskHeight " +
               (gripper.ik != null ? gripper.ik.deskHeight.ToString("F3") : "?") +
               ", hoverClearance " + gripper.hoverClearance.ToString("F3") +
               ", gripper.suspended=" + gripper.suspended;
    }

    // ------------------------------------------------------------------------------- 3: the print
    IEnumerator StepPrint()
    {
        filament.Credit(seedChannel, seedGrams);
        machine.selected = 0;

        PrinterModel model = machine.SelectedModel;
        if (model == null)
        {
            Report(false, "3/print", "catalogue is empty");
            yield break;
        }

        float cost = machine.SelectedCostGrams;
        int channel = machine.SelectedAffordableChannel;
        float before = (channel >= 0) ? filament.Grams(channel) : 0f;

        // Press SELECT with the arm, not by calling the machine: the key is the thing under test.
        gripper.cursorOverride = _probe;
        _probe.position = (machine.selectButton != null) ? machine.selectButton.CapTopWorld
                                                          : machine.transform.position;

        float deadline = Time.time + stepTimeout;
        while (Time.time < deadline && machine.selectButton != null && !machine.selectButton.IsHovered)
            yield return null;
        if (machine.selectButton != null && machine.selectButton.IsHovered)
        {
            yield return null;
            machine.selectButton.PressFromCode();
            yield return null;
        }
        bool started = machine.State != PrinterState.Idle;

        if (!started && continueWhenArmCannotReach)
        {
            Report(false, "3a/select", "arm never armed the key. " +
                                       (machine.selectButton != null ? WhyNotReached(machine.selectButton) : ""));
            machine.TryStartPrint();
            yield return null;
            started = machine.State != PrinterState.Idle;
            Report(started, "3a/select (direct)", "commanded without the arm: state=" + machine.State);
        }
        else
        {
            Report(started, "3a/select", "state=" + machine.State + ", " + model.displayName +
                                         " costs " + cost.ToString("F1") + " g, charged " +
                                         (before - ((channel >= 0) ? filament.Grams(channel) : 0f)).ToString("F1") + " g");
        }
        if (!started) yield break;

        // Steer the arm off the key so it cannot press anything while the machine works.
        _probe.position = machine.printAnchor != null ? machine.printAnchor.position + Vector3.up * 0.25f
                                                      : machine.transform.position;

        // Watch the part actually grow, rather than just waiting for the end state.
        int seenLayers = 0;
        float maxHeight = 0f;
        deadline = Time.time + stepTimeout + model.printSeconds;
        while (Time.time < deadline && machine.State != PrinterState.Ready)
        {
            if (machine.LayersBuilt > seenLayers) seenLayers = machine.LayersBuilt;
            GameObject growing = GameObject.Find("PrintInProgress");
            if (growing != null)
            {
                Renderer r = growing.GetComponent<Renderer>();
                if (r != null && r.bounds.size.y > maxHeight) maxHeight = r.bounds.size.y;
            }
            yield return null;
        }

        Report(machine.State == PrinterState.Ready, "3b/printing",
               "reached " + machine.State + ", grew through " + seenLayers + "/" + model.layers +
               " layers to " + (maxHeight * 1000f).ToString("F1") + " mm tall");

        yield return StepFinishedPart(model);
    }

    // ---------------------------------------------------------------- 4: the contract with the arm
    IEnumerator StepFinishedPart(PrinterModel model)
    {
        yield return null;

        // By container, not by name: whichever model was selected when Select fired is the one on the
        // bed, and asserting on the name the test THOUGHT it picked turns a working printer into a
        // failure report.
        GameObject part = null;
        if (machine.finishedPartsParent != null && machine.finishedPartsParent.childCount > 0)
            part = machine.finishedPartsParent.GetChild(machine.finishedPartsParent.childCount - 1).gameObject;
        if (part == null) part = GameObject.Find("Printed_" + model.displayName);

        if (part == null)
        {
            Report(false, "4/part", "nothing under " +
                   (machine.finishedPartsParent != null ? machine.finishedPartsParent.name : "PrintedParts") +
                   " and no GameObject called Printed_" + model.displayName);
            yield break;
        }
        Report(true, "4/part", "found " + part.name);

        Grabbable grab = part.GetComponent<Grabbable>();
        Rigidbody body = part.GetComponent<Rigidbody>();
        Collider col = part.GetComponent<Collider>();

        Report(grab != null, "4a/grabbable", "Grabbable present");
        Report(body != null, "4b/rigidbody", body != null ? ("mass " + body.mass.ToString("F3") + " kg") : "missing");
        Report(col != null, "4c/collider", col != null ? col.GetType().Name : "missing");

        if (grab == null) yield break;

        Report(grab.HasBounds, "4d/bounds", "HasBounds=" + grab.HasBounds +
                                            ", grip point " + grab.GripPointWorld.ToString("F4"));
        Report(grab.CanBeGrabbed, "4e/eligible", "CanBeGrabbed=" + grab.CanBeGrabbed);

        // The width test the gripper itself applies, measured along the LIVE jaw axis and along the
        // part's own worst-case diagonal, because the arm can approach it from any swivel angle.
        float alongJaw = grab.WidthAlong(gripper.JawAxisWorld);
        float worst = 0f;
        for (int i = 0; i < 16; i++)
        {
            float a = i * (Mathf.PI * 2f / 16f);
            float w = grab.WidthAlong(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)));
            if (w > worst) worst = w;
        }
        float jaw = gripper.MaxGraspWidth;
        Report(worst <= jaw, "4f/fits jaw",
               "widest chord " + (worst * 1000f).ToString("F1") + " mm (along jaw now " +
               (alongJaw * 1000f).ToString("F1") + " mm) vs MaxGraspWidth " + (jaw * 1000f).ToString("F1") + " mm");

        // And the arm has to be able to get there at all.
        RobotArmCursorIK ik = gripper.ik;
        if (ik != null && ik.IsReady)
        {
            Vector3 target = grab.GripPointWorld;
            Vector3 angles;
            bool solved = ik.TrySolvePose(target, out angles);
            float err = solved ? (ik.TipForPose(angles.x, angles.y, angles.z) - target).magnitude : 999f;
            Report(err < 0.001f, "4g/reachable",
                   "chord " + (target - ik.ShoulderWorld).magnitude.ToString("F3") + " m of " +
                   ik.MaxChord.ToString("F3") + ", solver error " + (err * 1000f).ToString("F2") + " mm");
        }
    }

    // ========================================================================================= report
    void Report(bool ok, string step, string detail)
    {
        if (ok) _pass++; else _fail++;
        string line = "[PrinterRigSelfTest] " + (ok ? "PASS " : "FAIL ") + step + ": " + detail;
        if (ok) Debug.Log(line, this);
        else Debug.LogError(line, this);
    }
}
