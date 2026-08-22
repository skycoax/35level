TrackedChassis - export from Blender for Unity
==============================================

Files
-----
TrackedChassis.fbx            geometry + materials, meters, Y-up, -Z forward
TrackedChassisAnimator.cs     runtime animation (wheels + track)

Model
-----
Length ~4.6 m, width ~2.85 m, height ~1.5 m. Origin is on the ground,
in the centre of the machine. 1 Blender unit = 1 Unity unit = 1 metre.

Hierarchy
---------
TrackedChassis
  Hull
  RoadWheel_L_1..3 / RoadWheel_R_1..3      radius 0.30
  Drive_L, Drive_R, Idler_L, Idler_R       radius 0.42
  Return_L_1..2 / Return_R_1..2            radius 0.10
  TrackLinks_L -> Link_L_000..061          62 rigid links, pitch 0.1595 m
  TrackLinks_R -> Link_R_000..061

Materials: TC_Hull, TC_Metal, TC_Rubber, TC_Detail.

Import settings in Unity
------------------------
1. Select the FBX. Model tab: Scale Factor 1, Convert Units on.
2. Materials tab: Material Creation Mode = Standard,
   Location = Use External Materials, then Extract Materials into a
   Materials subfolder. Adjust colours/roughness there.
3. Drag the FBX into the scene, add TrackedChassisAnimator to the root.

Animation
---------
The Blender animation (Array + Curve modifier) cannot travel through FBX,
so the track is exported as 62 separate link objects per side, already
placed around the loop. The script reads their start poses once and then
shifts every link to the pose of the next one, so the loop is seamless.
Wheel speed is derived from the linear speed: omega = v / r, so nothing
slips against the track.

Set 'speed' in m/s. If the wheels spin around the wrong axis, change
'wheelAxis' to (0,1,0) or (1,0,0). If the track runs against the wheels,
tick 'invertTrackDirection'.
