TrackedChassis - drivable tracked robot
=======================================

WHAT THE FBX ACTUALLY IS (measured in Unity, not taken from the export notes)
----------------------------------------------------------------------------
The original notes below the line claimed 4.6 x 2.85 x 1.5 m, Y-up, -Z forward.
Unity imports something else:

    raw bounds at scale 1     0.0452 x 0.0284 x 0.0152 m      -> exactly 100x too small
    length on local X         Drive at x +0.0175, Idler at x -0.0175
    width  on local Y         L side y +0.0105, R side y -0.0105
    height on local Z         road wheels z 0.0039, return rollers z 0.0100, hull top z 0.0152

That is raw Blender Z-up / X-forward: no axis conversion happened on export, and the
unit scale is off by 100. Dropping the FBX straight into a scene gives a 4.5 cm model
lying on its side. Materials are Standard-shader, which renders magenta under URP.

None of that is fixed by hand. Tools > Tracked Robot > 1. Build Chassis Prefab measures
the model frame off its own sprockets, idlers, road wheels and return rollers, applies
the inverse rotation, scales it to a chosen length, drops it onto the ground plane,
converts the materials to URP/Lit and writes Assets/TrackedChassis/P_TrackedRobot.prefab.

The built robot: 1.300 m long, 0.816 m wide, 0.436 m tall, track gauge 0.603 m,
wheelbase 1.006 m, belt loop 2.837 m of 62 links at 0.0458 m pitch per side.

WHY 1.30 m AND NOT 4.5 m
------------------------
The arm that rides on it reaches 0.699 m from its shoulder and the room is 7.5 x 7.5 m.
A 4.5 m machine cannot turn around in that room and makes the arm read as a toy glued to
a truck. Change TargetLengthMeters in TrackedChassisBuilder.cs and rebuild if you disagree.

CONTROLS
--------
    W / S       drive forward / reverse        (arrow keys also work)
    A / D       steer - differential tracks, turns on the spot when stopped
    Shift       sprint
    mouse       orbit the chase camera; it recentres behind the hull after 1.2 s
    Tab         Work <-> Drive
    F           camera dock, as before - refused while driving

SCRIPTS
-------
TrackedChassisRig.cs        -300   measures the model: frame, wheel axes and radii, belt
                                   arc lengths, gauge, ground drop. Sides are decided by
                                   MEASURED POSITION, never by the _L / _R names - the
                                   corrective rotation mirrors the model, so Drive_L ends
                                   up on Unity's right and name-based steering inverts.
TrackedChassisMotor.cs      -200   WASD. Transform-driven, not a Rigidbody: a physics
                                   parent would hand the IK arm a jittering pose. Physics
                                   is used only for tests - an OverlapBox that refuses a
                                   pose inside a wall, and a ray to sit on the floor.
                                   Blocking resolves move+turn -> turn -> move, so the
                                   hull slides along a wall instead of welding to it.
TrackedChassisAnimator.cs   -150   wheels and belts, per side, from the motor's two track
                                   speeds. Links are indexed by cumulative ARC LENGTH and
                                   travel is wrapped into [0, loop).
RobotDriveMode.cs           -250   the arbiter: who owns the camera, the mouse and the arm.
TrackedRobotChaseCamera.cs  +200   third-person orbit, written in LateUpdate after the IK.

MOUNTING THE ARM
----------------
Tools > Tracked Robot > 2. Mount Arm On Chassis (Lab scene) reparents 'RobotArm (1)' under
ArmMount, re-aims it along the chassis forward (measured off RestBearingDeg, which is not 0
on this rig) and sits its base on the deck.

The arm's work volume was written in absolute world coordinates because the arm was bolted
to a table. RobotArmCursorIK now has an opt-in `baseSpace` transform: leave it null and every
expression is arithmetically identical to before - the tuned desk setup and the baked dock
clips are untouched - set it and deskHeight becomes a height above that transform while
deskMinXZ/deskMaxXZ become a rectangle in its frame. RobotDriveMode points it at ArmMount and
re-derives the four numbers from the arm's own reach. baseSpace MUST be unscaled.

The old desk values, if you ever need them back:
    deskHeight 0.7582669   deskMinXZ (-1.075743, -0.74371296)   deskMaxXZ (1.016197, 0.72529703)

STILL WORLD-ANCHORED (known, not yet done)
------------------------------------------
RobotArmCameraDock: its camera park pose, its turret zero bearing and its baked entry clip are
all authored around the arm standing at the desk. Docking from across the room cuts the camera
to the desk overlook. RobotDriveMode therefore refuses F while driving. Making the dock
base-relative is the next piece of work.

------------------------------------------------------------------------------------------
Original export notes (superseded - the measurements above disagree with all of these):

  Length ~4.6 m, width ~2.85 m, height ~1.5 m. Origin on the ground, centre of the machine.
  Materials: TC_Hull, TC_Metal, TC_Rubber, TC_Detail.
  The Blender animation (Array + Curve modifier) cannot travel through FBX, so the track is
  exported as 62 separate link objects per side, already placed around the loop.
