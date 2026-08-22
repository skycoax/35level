// =====================================================================================================
//  RobotArmDockChoreography.cs
//  Measures the live rig and bakes the two camera-docking AnimationClips from it.
//
//  WHY THE CLIPS ARE GENERATED AT ALL
//  Three things about this sequence are measurements, not authoring decisions: how far the arm can
//  actually reach, where the camera is parked, and which pose the turret starts in. The arm has been
//  rescaled once already (0.18 -> 0.256) and the camera has moved, so hard-coding any of them dates
//  the clip immediately. What this class produces is therefore a STARTING POINT keyed off the live
//  measurements - a real .anim asset, with sparse keys and smooth tangents, meant to be opened in the
//  Animation window and pushed around by hand afterwards. Re-baking overwrites hand edits, which is
//  why it is a deliberate menu command and never runs by itself.
//
//  WHAT THE CURVES DRIVE
//  Not bones. Thirteen float curves on three components that all live on the arm root:
//
//      RobotArmCursorIK.animYawDeg / animShoulderDeg / animBendDeg    the whole arm, in solver degrees
//      RobotArmGripper.animJaw01                                      the whole jaw, 0 open .. 1 shut
//      RobotArmCameraDock.animCamBlend                                0 = camera home, 1 = on the socket
//      RobotArmCameraDock.animCamOffset.xyz                           metres, in the arm root's frame
//      RobotArmCameraDock.animCamTilt.xyz                             degrees, in the camera's frame
//
//  That choice is what dissolves the "one clip cannot address two hierarchies" problem: the camera is
//  a child of Lab and the bones are under the arm root, but NEITHER is addressed by path. Every curve
//  binds to a component on the Animator's own GameObject, so the relative path is "" throughout. It
//  also means the arm reads as three legible angle tracks in the Animation window instead of twelve
//  quaternion component curves, and the camera as a blend plus an offset - which is how the move
//  would be described out loud anyway.
//
//  ENDPOINT EXACTNESS
//  animCamBlend is a blend between two LIVE poses evaluated every frame, not a baked trajectory: 0 is
//  wherever the camera actually parks and 1 is wherever the socket actually is, so both ends are exact
//  by construction and stay exact when socketBack / socketUp / socketPitch are retuned or the camera
//  is moved. Values below 0 and above 1 extrapolate, which is what gives the plunge past the socket
//  and the recoil back onto it. The offset and tilt curves ride on top and are authored to start and
//  end at zero.
//
//  THE GEOMETRY THE CHOREOGRAPHY HAS TO OWN
//  Shoulder to the camera's parking spot is 1.041 m; the arm's full reach is 1.019 m, and the camera
//  sits 112 deg off the arm's rest bearing against a +-100 deg swivel limit. The arm cannot touch the
//  camera and cannot even square up to it. So it does not try: it turns partway, strains up to full
//  extension, and OFFERS the socket. The camera covers the rest itself. That is a beat, not a bug,
//  and the presentation pose is deliberately built at MaxChord so the strain is visible.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;

public static class RobotArmDockChoreography
{
    // Binding targets. These strings are serialised field names; renaming a field silently unbinds a
    // baked clip, so they are gathered here rather than scattered through the builder.
    public const string PropYaw = "animYawDeg";
    public const string PropShoulder = "animShoulderDeg";
    public const string PropBend = "animBendDeg";
    public const string PropJaw = "animJaw01";
    public const string PropCamBlend = "animCamBlend";
    public const string PropCamOffset = "animCamOffset";
    public const string PropCamTilt = "animCamTilt";

    public const string EnterClipName = "RobotArmDock_Enter";
    public const string ExitClipName = "RobotArmDock_Exit";

    // ============================================================================== measured rig data
    /// <summary>Everything the bake reads off the live scene. Produced by Measure().</summary>
    public struct Rig
    {
        public RobotArmCursorIK ik;
        public RobotArmGripper gripper;
        public RobotArmCameraDock dock;

        public Vector3 rest;        // solver angles (yaw, shoulder, bend) at the authored rest pose
        public Vector3 docked;      // the pose the turret starts in
        public Vector3 present;     // the strained "here, take it" pose at full extension
        public bool valid;
        public string problem;
    }

    /// <summary>
    /// Reads the rig and solves the two poses the sequence is pinned to. Safe in edit mode: it calls
    /// RobotArmCursorIK.CaptureRigGeometry() first, which is why the rig must be sitting on its REST
    /// pose when this runs - see RobotArmDockAnimPreview, which restores it.
    /// </summary>
    public static Rig Measure(RobotArmCameraDock dock)
    {
        Rig r = new Rig();
        if (dock == null) { r.problem = "no RobotArmCameraDock"; return r; }

        r.dock = dock;
        r.ik = dock.ik != null ? dock.ik : dock.GetComponent<RobotArmCursorIK>();
        r.gripper = dock.gripper != null ? dock.gripper : dock.GetComponent<RobotArmGripper>();
        if (r.ik == null) { r.problem = "no RobotArmCursorIK on " + dock.name; return r; }
        // In the editor the rig has to be re-measured every time (the scene may have changed under
        // it). At runtime it must NOT be: RobotArmCursorIK captured its rest pose at Awake from a
        // rig that was at rest, and re-capturing later would take the live pose for the rest pose.
        bool needCapture = !Application.isPlaying || !r.ik.IsReady;
        if (needCapture && !r.ik.CaptureRigGeometry())
        {
            r.problem = "the rig geometry could not be captured";
            return r;
        }

        Vector3 shoulder = r.ik.ShoulderWorld;
        r.rest = r.ik.RestAnglesDeg;

        // The solver's tabletop guard floors the pose at deskHeight + tipClearance, and RobotArmGripper
        // rewrites tipClearance every frame it drives. Pin it to the value the runtime pins it to for
        // the duration of the solve, or the baked docked pose is solved against a floor the hand-over
        // will not be using. Restored below whatever happens.
        float savedTipClearance = r.ik.tipClearance;
        r.ik.tipClearance = Mathf.Max(0f, dock.dockedTipClearance);
        try
        {
            MeasurePoses(ref r, shoulder);
        }
        finally
        {
            r.ik.tipClearance = savedTipClearance;
        }
        return r;
    }

    static void MeasurePoses(ref Rig r, Vector3 shoulder)
    {
        RobotArmCameraDock dock = r.dock;

        // Bearing and reach are measured to the FINGERTIP at the rest pose, which is the same
        // definition RobotArmCameraDock uses for _restBearing and _reach. Taking the bearing off the
        // arm plane instead (RestBearingDeg) is half a degree away from this, because the fingertip
        // sits slightly to one side of the plane - small, but it is exactly the kind of half-degree
        // that turns "the clip lands where the turret starts" into "almost".
        Vector3 restTip = r.ik.TipForPose(r.rest.x, r.rest.y, r.rest.z);
        Vector3 restFlat = restTip - shoulder; restFlat.y = 0f;
        float restBearing = restFlat.sqrMagnitude > 1e-8f
                          ? Mathf.Atan2(restFlat.x, restFlat.z) * Mathf.Rad2Deg : 0f;
        float restReach = Vector3.Distance(shoulder, restTip);

        // ---- the docked pose ------------------------------------------------------------------------
        // Solved from the turret's own aim formula rather than authored, so the clip lands exactly
        // where StepTurret() will pick the arm up. That formula is polar ON THE DESK: yaw is a bearing
        // and pitch is a reach between turretNearReach and turretFarReach. Keep this in step with
        // RobotArmCameraDock.TurretAimPoint - they are the two halves of one contract.
        float dockedU = Mathf.InverseLerp(dock.turretPitchMin, dock.turretPitchMax, dock.turretStartPitch);
        float dockedRadius = Mathf.Lerp(dock.turretNearReach, dock.turretFarReach, dockedU) * r.ik.MaxChord;
        Vector3 dockedAim = shoulder
                          + (Quaternion.AngleAxis(restBearing, Vector3.up) * Vector3.forward) * dockedRadius;
        dockedAim.y = r.ik.deskHeight + r.ik.tipClearance;
        if (!r.ik.TrySolvePose(dockedAim, out r.docked)) { r.problem = "the docked pose would not solve"; return; }

        // ---- the presentation pose ------------------------------------------------------------------
        // Bearing: PART of the way round towards the camera. All of the way is both impossible (the
        // camera is 112 deg off rest against a 100 deg limit) and unpleasant - the arm would have to
        // unwind the full swing again while the player is already riding it. Turning partway still
        // reads as "towards the camera" and halves the settle.
        Vector3 camHome = CameraHomeWorld(dock);
        Vector3 toCam = camHome - shoulder;
        float camBearing = Mathf.DeltaAngle(restBearing, Mathf.Atan2(toCam.x, toCam.z) * Mathf.Rad2Deg);
        float presentYaw = Mathf.Clamp(camBearing * dock.presentYawFraction,
                                       r.ik.yawMinAngle, r.ik.yawMaxAngle);

        // Distance: MaxChord exactly. The arm is meant to be visibly out of runway at this moment.
        Vector3 presentAim = shoulder
                           + (Quaternion.Euler(-dock.presentElevation, restBearing + presentYaw, 0f) * Vector3.forward)
                           * r.ik.MaxChord;
        if (!r.ik.TrySolvePose(presentAim, out r.present)) { r.problem = "the presentation pose would not solve"; return; }

        r.valid = true;
    }

    /// <summary>Where the camera parks. The dock's captured home if it has one, else its live pose.</summary>
    public static Vector3 CameraHomeWorld(RobotArmCameraDock dock)
    {
        Vector3 p; Quaternion q;
        if (dock.TryGetCameraHome(out p, out q)) return p;
        Camera cam = dock.dockCamera != null ? dock.dockCamera : Camera.main;
        return cam != null ? cam.transform.position : dock.transform.position;
    }

    // ================================================================================= curve plumbing
    /// <summary>One baked curve, still detached from any clip.</summary>
    public struct Track
    {
        public System.Type type;
        public string property;
        public AnimationCurve curve;
        public Track(System.Type t, string p, AnimationCurve c) { type = t; property = p; curve = c; }
    }

    /// <summary>
    /// A curve from (time, value) pairs, using CLAMPED-AUTO tangents. Plain Catmull-Rom (what
    /// AnimationCurve.SmoothTangents gives) rounds over its own peaks, and on a joint angle that means
    /// sailing past a limit every key respects - a first pass of these clips took the elbow below its
    /// minimum bend and the jaw scalar to -0.41. Flattening the tangent at every local extremum fixes
    /// it and leaves overshoot possible only where a key was deliberately authored to overshoot.
    /// The first and last keys are flat too, so each clip starts and ends at rest.
    /// The result is an ordinary curve with numeric tangents - still perfectly hand-editable.
    /// </summary>
    static AnimationCurve C(params float[] timeValuePairs)
    {
        int n = timeValuePairs.Length / 2;
        var k = new Keyframe[n];
        for (int i = 0; i < n; i++) k[i] = new Keyframe(timeValuePairs[i * 2], timeValuePairs[i * 2 + 1]);

        for (int i = 0; i < n; i++)
        {
            float m = 0f;
            if (i > 0 && i < n - 1)
            {
                float dPrev = k[i].value - k[i - 1].value;
                float dNext = k[i + 1].value - k[i].value;
                float dt = k[i + 1].time - k[i - 1].time;
                if (dPrev * dNext > 0f && dt > 1e-6f) m = (k[i + 1].value - k[i - 1].value) / dt;
            }
            k[i].inTangent = m;
            k[i].outTangent = m;
        }
        return new AnimationCurve(k);
    }

    /// <summary>
    /// Makes a pose legal: joint limits, then the tabletop. Every baked key goes through it.
    ///
    /// The tabletop part matters more than it looks. While a clip is driving, RobotArmCursorIK writes
    /// the animated angles straight to the rig with no guard - that is deliberate, so the Animation
    /// window cannot lie about the result - which means nothing at runtime will stop an authored key
    /// putting the gripper through the desk. A first pass of these clips buried the fingertips 85 mm
    /// into the tabletop during the wind-up. Guarding here puts the correction in the curve, where it
    /// is visible and editable, instead of hiding it behind a runtime fudge.
    ///
    /// Raising the shoulder is the correction that keeps the pose's SHAPE: the elbow bend is what the
    /// choreography is expressing, and swinging the whole arm about the shoulder leaves it untouched.
    /// Tip height is monotone in the shoulder angle across this rig's working range, so stepping up
    /// one degree at a time finds the smallest correction that clears.
    /// </summary>
    static Vector3 Legal(Rig r, Vector3 pose)
    {
        pose.x = Mathf.Clamp(pose.x, r.ik.yawMinAngle, r.ik.yawMaxAngle);
        pose.y = Mathf.Clamp(pose.y, r.ik.shoulderMinAngle, r.ik.shoulderMaxAngle);
        pose.z = Mathf.Clamp(pose.z, r.ik.elbowMinBend, r.ik.elbowMaxBend);

        // Never below the solver's own floor: a pose that came out of TrySolvePose has already been
        // guarded to deskClearance, and a shallower floor here would let a derived pose sit lower than
        // anything the live solver would ever produce.
        float floor = r.ik.deskHeight + Mathf.Max(r.ik.deskClearance, r.dock.clipFloorClearance);
        for (int i = 0; i < 90 && pose.y < r.ik.shoulderMaxAngle; i++)
        {
            if (r.ik.TipForPose(pose.x, pose.y, pose.z).y >= floor) break;
            pose.y = Mathf.Min(pose.y + 1f, r.ik.shoulderMaxAngle);
        }
        return pose;
    }

    static Vector3 Mix(Rig r, Vector3 a, Vector3 b, float t) { return Legal(r, Vector3.LerpUnclamped(a, b, t)); }

    /// <summary>Builds the three arm curves from a list of (time, pose) beats.</summary>
    static void ArmTracks(List<Track> into, float[] times, Vector3[] poses)
    {
        int n = times.Length;
        var yaw = new float[n * 2]; var sh = new float[n * 2]; var bd = new float[n * 2];
        for (int i = 0; i < n; i++)
        {
            yaw[i * 2] = sh[i * 2] = bd[i * 2] = times[i];
            yaw[i * 2 + 1] = poses[i].x;
            sh[i * 2 + 1] = poses[i].y;
            bd[i * 2 + 1] = poses[i].z;
        }
        into.Add(new Track(typeof(RobotArmCursorIK), PropYaw, C(yaw)));
        into.Add(new Track(typeof(RobotArmCursorIK), PropShoulder, C(sh)));
        into.Add(new Track(typeof(RobotArmCursorIK), PropBend, C(bd)));
    }

    static void Vec3Track(List<Track> into, string property, AnimationCurve x, AnimationCurve y, AnimationCurve z)
    {
        into.Add(new Track(typeof(RobotArmCameraDock), property + ".x", x));
        into.Add(new Track(typeof(RobotArmCameraDock), property + ".y", y));
        into.Add(new Track(typeof(RobotArmCameraDock), property + ".z", z));
    }

    // ====================================================================================== the enter
    /// <summary>
    /// F pressed, undocked. Coil, thrust to the presentation pose, camera flies in and latches, the
    /// whole arm absorbs the catch, then swings the mounted camera down into the turret's start pose.
    /// Beats, in seconds:
    ///     0.00-0.28  coil      - the arm dips and folds back, winding up away from the camera
    ///     0.28-0.63  thrust    - snaps up past the presentation pose and settles onto it, jaw wide
    ///     0.50-1.20  flight    - the camera pulls back a hair, then arcs in and plunges onto the socket
    ///     1.16-1.34  catch     - jaw slams shut, the arm gives under the weight, the view jolts
    ///     1.34-1.75  settle    - arm and camera swing down together into the docked pose
    /// </summary>
    public static List<Track> BuildEnter(Rig r, out float length)
    {
        length = 1.95f;
        var t = new List<Track>();

        Vector3 rest = Legal(r, r.rest), pres = Legal(r, r.present), dock = Legal(r, r.docked);

        // Anticipation is a NEGATIVE extrapolation along the very move that is about to happen, so it
        // always winds up in the correct direction whatever the measured poses turn out to be. The
        // extra beat on top is elbow FOLD, not a shoulder dip: the thrust is mostly an unfolding, so
        // folding harder is the honest wind-up for it - and it pulls the hand back towards the
        // shoulder instead of pushing it down through a tabletop the fingertips are already resting on.
        Vector3 coil = Legal(r, Mix(r, rest, pres, -0.14f) + new Vector3(0f, 0f, r.dock.coilFoldDeg));
        Vector3 coilDeep = Legal(r, Mix(r, rest, pres, -0.20f) + new Vector3(0f, 0f, r.dock.coilFoldDeg * 1.6f));

        Vector3 over = Mix(r, rest, pres, 1.05f);          // overshoot past the presentation
        Vector3 sag = Legal(r, pres + new Vector3(0f, -2.2f, 2.0f));    // straining, holding it up
        Vector3 absorb = Legal(r, pres + new Vector3(0f, -r.dock.catchGiveDeg, r.dock.catchGiveDeg * 1.3f));
        Vector3 recover = Mix(r, absorb, pres, 0.75f);
        Vector3 dockOver = Mix(r, pres, dock, 1.05f);      // overshoot past the docked pose, then settle

        // The tail is deliberately the longest beat. Everything after the catch is a view swing the
        // player is riding - roughly 50 deg of swivel and 100 deg of elbow - and taking it at the speed
        // of the thrust reads as a whip-pan rather than as the arm settling.
        ArmTracks(t,
            new[] { 0.00f, 0.15f, 0.28f, 0.50f, 0.63f, 0.95f, 1.16f, 1.25f, 1.40f, 1.68f, 1.95f },
            new[] { rest, coil, coilDeep, over, pres, sag, pres, absorb, recover, dockOver, dock });

        // ---- jaw. Open is 0 on this gripper (idleClose01 = 0), so the accent is the slam shut. -------
        t.Add(new Track(typeof(RobotArmGripper), PropJaw, C(
            0.00f, 0.00f,
            0.15f, 0.30f,     // curls in with the coil
            0.30f, 0.06f,
            0.50f, 0.00f,     // flies wide on the thrust and stays there: the offer
            1.14f, 0.00f,
            1.24f, 0.88f,     // SLAM
            1.31f, 0.70f,
            1.44f, 0.82f,
            1.95f, 0.74f)));  // holds the camera for as long as it is docked

        // ---- camera blend. Below 0 is a pull-back, above 1 is a plunge past the socket. --------------
        t.Add(new Track(typeof(RobotArmCameraDock), PropCamBlend, C(
            0.00f, 0.000f,
            0.45f, 0.000f,    // holds still while the arm coils and thrusts
            0.57f, -0.035f,   // ...then leans back before it commits
            0.74f, 0.110f,
            1.00f, 0.560f,
            1.14f, 0.930f,
            1.20f, 1.048f,    // plunges past
            1.28f, 0.982f,
            1.37f, 1.009f,
            1.48f, 1.000f,
            1.95f, 1.000f)));

        // ---- camera offset, metres, in the arm root's yawed frame. The arc, then the recoil. ---------
        Vec3Track(t, PropCamOffset,
            C(0.00f, 0f, 0.45f, 0f, 0.85f, 0.055f, 1.14f, 0.008f, 1.25f, -0.014f, 1.36f, 0.004f, 1.55f, 0f, 1.95f, 0f),
            C(0.00f, 0f, 0.45f, 0f, 0.82f, 0.105f, 1.14f, 0.012f, 1.24f, -0.021f, 1.34f, 0.006f, 1.52f, 0f, 1.95f, 0f),
            C(0.00f, 0f, 0.45f, 0f, 0.78f, 0.062f, 1.14f, 0.006f, 1.25f, -0.017f, 1.36f, 0.005f, 1.55f, 0f, 1.95f, 0f));

        // ---- camera tilt, degrees, in the camera's own frame. Bank into the arc, jolt on the catch. --
        Vec3Track(t, PropCamTilt,
            C(0.00f, 0f, 0.45f, 0f, 0.80f, -5.5f, 1.14f, -0.6f, 1.23f, 6.5f, 1.33f, -2.2f, 1.50f, 0f, 1.95f, 0f),
            C(0.00f, 0f, 0.45f, 0f, 0.90f, 3.2f, 1.14f, 0.4f, 1.24f, -2.6f, 1.38f, 0.8f, 1.55f, 0f, 1.95f, 0f),
            C(0.00f, 0f, 0.45f, 0f, 0.85f, -7.0f, 1.16f, -0.8f, 1.25f, 4.2f, 1.36f, -1.6f, 1.55f, 0f, 1.95f, 0f));

        return t;
    }

    // ======================================================================================= the exit
    /// <summary>
    /// F pressed while docked. The arm squeezes, lifts the camera back up to the presentation pose and
    /// lets go; the camera falls home while the arm unwinds past its rest pose and settles onto it.
    /// </summary>
    public static List<Track> BuildExit(Rig r, out float length)
    {
        length = 1.25f;
        var t = new List<Track>();

        Vector3 rest = Legal(r, r.rest), pres = Legal(r, r.present), dock = Legal(r, r.docked);
        Vector3 press = Mix(r, dock, pres, -0.12f);        // anticipation: presses down before it lifts
        Vector3 release = Mix(r, dock, pres, 0.88f);       // does not go all the way back up
        Vector3 unwind = Mix(r, release, rest, 1.06f);     // overshoots past rest, then settles

        ArmTracks(t,
            new[] { 0.00f, 0.10f, 0.34f, 0.48f, 0.74f, 1.00f, 1.25f },
            new[] { dock, press, release, release, Mix(r, release, rest, 0.42f), unwind, rest });

        t.Add(new Track(typeof(RobotArmGripper), PropJaw, C(
            0.00f, 0.74f,
            0.10f, 0.88f,     // squeezes before it lets go
            0.28f, 0.02f,     // flings open
            0.44f, 0.10f,
            0.70f, 0.00f,
            1.25f, 0.00f)));

        t.Add(new Track(typeof(RobotArmCameraDock), PropCamBlend, C(
            0.00f, 1.000f,
            0.10f, 1.022f,    // pressed down with the arm
            0.28f, 0.955f,
            0.44f, 0.720f,
            0.78f, 0.240f,
            1.05f, 0.030f,
            1.16f, -0.012f,   // a hair past home, then back onto it
            1.25f, 0.000f)));

        Vec3Track(t, PropCamOffset,
            C(0.00f, 0f, 0.10f, -0.006f, 0.40f, 0.030f, 0.80f, 0.026f, 1.10f, 0.004f, 1.25f, 0f),
            C(0.00f, 0f, 0.10f, -0.010f, 0.38f, 0.052f, 0.78f, 0.040f, 1.10f, 0.006f, 1.25f, 0f),
            C(0.00f, 0f, 0.10f, -0.005f, 0.42f, 0.034f, 0.82f, 0.022f, 1.10f, 0.003f, 1.25f, 0f));

        Vec3Track(t, PropCamTilt,
            C(0.00f, 0f, 0.10f, 2.4f, 0.34f, -4.0f, 0.72f, -2.0f, 1.05f, 0.6f, 1.25f, 0f),
            C(0.00f, 0f, 0.12f, -1.4f, 0.40f, 2.6f, 0.80f, 1.2f, 1.10f, -0.3f, 1.25f, 0f),
            C(0.00f, 0f, 0.10f, 1.8f, 0.36f, 5.0f, 0.76f, 2.2f, 1.08f, -0.5f, 1.25f, 0f));

        return t;
    }

    // ====================================================================================== assembly
    /// <summary>
    /// Pours a track list into a clip. AnimationClip.SetCurve is the runtime-safe API; the editor
    /// baker uses the same path so a hand-edited asset and a runtime fallback clip cannot diverge.
    /// All bindings use the empty relative path: every driven component sits on the Animator's own
    /// GameObject, which is exactly why the camera and the bones can share one clip.
    /// </summary>
    public static void Fill(AnimationClip clip, List<Track> tracks)
    {
        for (int i = 0; i < tracks.Count; i++)
            clip.SetCurve("", tracks[i].type, tracks[i].property, tracks[i].curve);
    }

    /// <summary>Builds a throwaway clip pair in memory. Used only when no baked asset is assigned.</summary>
    public static bool BuildRuntimeClips(RobotArmCameraDock dock, out AnimationClip enter, out AnimationClip exit,
                                         out string problem)
    {
        enter = null; exit = null;
        Rig r = Measure(dock);
        if (!r.valid) { problem = r.problem; return false; }

        try
        {
            float len;
            enter = new AnimationClip { name = EnterClipName, hideFlags = HideFlags.HideAndDontSave };
            Fill(enter, BuildEnter(r, out len));
            exit = new AnimationClip { name = ExitClipName, hideFlags = HideFlags.HideAndDontSave };
            Fill(exit, BuildExit(r, out len));
        }
        catch (System.Exception e)
        {
            problem = "AnimationClip.SetCurve failed at runtime: " + e.Message;
            enter = null; exit = null;
            return false;
        }

        problem = null;
        return true;
    }
}
