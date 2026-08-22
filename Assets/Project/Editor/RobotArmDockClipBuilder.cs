// =====================================================================================================
//  RobotArmDockClipBuilder.cs   (editor only)
//  Bakes the two camera-docking AnimationClips off the LIVE rig and wires the scene up to play them.
//
//  Three of the numbers this sequence is built on are measurements, not decisions: how far the arm can
//  reach, where the camera parks, and which pose the turret starts in. The arm has been rescaled once
//  (0.18 -> 0.256) and the scene has changed under it, so a clip authored against yesterday's numbers
//  is wrong today. Hence a baker rather than a hand-made asset.
//
//  What it produces is a STARTING POINT. The output is an ordinary .anim asset with sparse keys and
//  smooth tangents; select the arm root, open the Animation window, and push the curves around. Baking
//  again overwrites those edits, which is why it is a menu command and never runs on its own.
// =====================================================================================================

using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class RobotArmDockClipBuilder
{
    const string AnimDir = "Assets/Project/Animation";
    const string ControllerPath = AnimDir + "/RobotArmDock.controller";
    const int FrameRate = 60;

    [MenuItem("Tools/Robot Arm/Bake Dock Animation Clips", false, 100)]
    public static void Bake()
    {
        RobotArmCameraDock dock;
        if (!Prepare(out dock)) return;

        var preview = dock.GetComponent<RobotArmDockAnimPreview>();
        RobotArmDockChoreography.Rig rig = RobotArmDockChoreography.Measure(dock);
        if (!rig.valid)
        {
            Debug.LogError("[DockClipBuilder] Cannot bake: " + rig.problem, dock);
            return;
        }

        Directory.CreateDirectory(AnimDir);

        float enterLen, exitLen;
        AnimationClip enter = WriteClip(RobotArmDockChoreography.EnterClipName,
                                        RobotArmDockChoreography.BuildEnter(rig, out enterLen));
        AnimationClip exit = WriteClip(RobotArmDockChoreography.ExitClipName,
                                       RobotArmDockChoreography.BuildExit(rig, out exitLen));

        AnimatorController controller = EnsureController(enter, exit);
        WireScene(dock, preview, enter, exit, controller);

        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(dock.gameObject.scene);

        Debug.Log(string.Format(
            "[DockClipBuilder] Baked '{0}' ({1:F2}s) and '{2}' ({3:F2}s) into {4}.\n" +
            "  rest    yaw {5:F1}  shoulder {6:F1}  bend {7:F1}\n" +
            "  present yaw {8:F1}  shoulder {9:F1}  bend {10:F1}   (full extension - the arm strains here)\n" +
            "  docked  yaw {11:F1}  shoulder {12:F1}  bend {13:F1}   (where the turret picks the arm up)\n" +
            "  Select '{14}' and open the Animation window to edit the curves; tick " +
            "RobotArmDockAnimPreview.preview to see them on the rig.",
            enter.name, enter.length, exit.name, exit.length, AnimDir,
            rig.rest.x, rig.rest.y, rig.rest.z,
            rig.present.x, rig.present.y, rig.present.z,
            rig.docked.x, rig.docked.y, rig.docked.z,
            dock.name), dock);
    }

    [MenuItem("Tools/Robot Arm/Set Up Dock Rig (keep existing clips)", false, 101)]
    public static void SetUpOnly()
    {
        RobotArmCameraDock dock;
        if (!Prepare(out dock)) return;

        var preview = dock.GetComponent<RobotArmDockAnimPreview>();
        AnimationClip enter = Load(RobotArmDockChoreography.EnterClipName);
        AnimationClip exit = Load(RobotArmDockChoreography.ExitClipName);
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (controller == null && enter != null && exit != null) controller = EnsureController(enter, exit);

        WireScene(dock, preview, enter, exit, controller);
        EditorSceneManager.MarkSceneDirty(dock.gameObject.scene);
        Debug.Log("[DockClipBuilder] Rig wired up. Clips left untouched.", dock);
    }

    [MenuItem("Tools/Robot Arm/Recapture Rig Rest Pose", false, 102)]
    public static void RecaptureRest()
    {
        RobotArmCameraDock dock;
        if (!Prepare(out dock)) return;

        var preview = dock.GetComponent<RobotArmDockAnimPreview>();
        if (preview == null) { Debug.LogError("[DockClipBuilder] No RobotArmDockAnimPreview to capture into.", dock); return; }

        Undo.RecordObject(preview, "Recapture rig rest pose");
        preview.CaptureRest();
        EditorUtility.SetDirty(preview);
        EditorSceneManager.MarkSceneDirty(dock.gameObject.scene);
        Debug.Log("[DockClipBuilder] Rest pose recaptured from the current rig pose.", preview);
    }

    // ==================================================================================== plumbing
    /// <summary>
    /// Finds the dock and puts the rig back on its rest pose. Baking measures rest * delta offsets, so
    /// measuring a rig that a preview left posed would bake the preview frame into every key.
    /// </summary>
    static bool Prepare(out RobotArmCameraDock dock)
    {
        dock = null;
        if (Application.isPlaying)
        {
            // EditorSceneManager.MarkSceneDirty throws in play mode, and components added in play mode
            // are thrown away on exit, so there is nothing useful this can do here.
            Debug.LogError("[DockClipBuilder] Exit play mode first: nothing this command writes would survive it.");
            return false;
        }

        // By component, never by name: the arm root is renamed every time the prefab is dragged in.
        var scene = SceneManager.GetActiveScene();
        var found = new List<RobotArmCameraDock>();
        foreach (var root in scene.GetRootGameObjects())
            found.AddRange(root.GetComponentsInChildren<RobotArmCameraDock>(true));

        if (found.Count == 0)
        {
            Debug.LogError("[DockClipBuilder] No RobotArmCameraDock in '" + scene.name + "'.");
            return false;
        }
        if (found.Count > 1)
            Debug.LogWarning("[DockClipBuilder] " + found.Count + " docks in the scene; using '" +
                             found[0].name + "'.", found[0]);

        dock = found[0];

        var preview = dock.GetComponent<RobotArmDockAnimPreview>();
        if (preview == null)
        {
            preview = Undo.AddComponent<RobotArmDockAnimPreview>(dock.gameObject);
            preview.CaptureRest();          // the rig is untouched at this point, so this is the real rest
            EditorUtility.SetDirty(preview);
        }
        else
        {
            preview.preview = false;
            preview.RestoreRest();
            if (!preview.HasRest) preview.CaptureRest();
        }
        return true;
    }

    static AnimationClip Load(string name)
    {
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimDir + "/" + name + ".anim");
    }

    /// <summary>
    /// Writes a track list into a clip asset, replacing every curve but keeping the same asset (and so
    /// the same GUID) if one is already there - otherwise every bake would break the scene's clip
    /// references and the Animator controller's.
    /// </summary>
    static AnimationClip WriteClip(string name, List<RobotArmDockChoreography.Track> tracks)
    {
        string path = AnimDir + "/" + name + ".anim";
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null)
        {
            clip = new AnimationClip { name = name };
            AssetDatabase.CreateAsset(clip, path);
        }
        else
        {
            clip.ClearCurves();
        }

        clip.legacy = false;
        clip.frameRate = FrameRate;

        foreach (var t in tracks)
        {
            var binding = EditorCurveBinding.FloatCurve("", t.type, t.property);
            AnimationUtility.SetEditorCurve(clip, binding, t.curve);
        }

        var settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = false;
        AnimationUtility.SetAnimationClipSettings(clip, settings);

        EditorUtility.SetDirty(clip);
        return clip;
    }

    /// <summary>
    /// A two-state controller whose only job is to give the Animation window something to edit the
    /// clips through - selecting a GameObject whose Animator has no controller just offers to make one.
    /// The runtime never uses it: RobotArmCameraDock nulls the controller in Awake and drives its own
    /// PlayableGraph, so the state machine cannot fight the graph over the same properties.
    /// </summary>
    static AnimatorController EnsureController(AnimationClip enter, AnimationClip exit)
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (controller == null) controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);

        var layer = controller.layers[0];
        var sm = layer.stateMachine;
        for (int i = sm.states.Length - 1; i >= 0; i--) sm.RemoveState(sm.states[i].state);

        var sEnter = sm.AddState("Enter");
        sEnter.motion = enter;
        sEnter.writeDefaultValues = false;
        var sExit = sm.AddState("Exit");
        sExit.motion = exit;
        sExit.writeDefaultValues = false;
        sm.defaultState = sEnter;

        EditorUtility.SetDirty(controller);
        return controller;
    }

    static void WireScene(RobotArmCameraDock dock, RobotArmDockAnimPreview preview,
                          AnimationClip enter, AnimationClip exit, AnimatorController controller)
    {
        var animator = dock.GetComponent<Animator>();
        if (animator == null) animator = Undo.AddComponent<Animator>(dock.gameObject);
        Undo.RecordObject(animator, "Wire dock animator");
        animator.runtimeAnimatorController = controller;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        EditorUtility.SetDirty(animator);

        Undo.RecordObject(dock, "Wire dock clips");
        if (enter != null) dock.enterClip = enter;
        if (exit != null) dock.exitClip = exit;
        EditorUtility.SetDirty(dock);

        if (preview != null)
        {
            Undo.RecordObject(preview, "Wire dock preview");
            preview.ik = dock.ik != null ? dock.ik : dock.GetComponent<RobotArmCursorIK>();
            preview.gripper = dock.gripper != null ? dock.gripper : dock.GetComponent<RobotArmGripper>();
            preview.dock = dock;
            EditorUtility.SetDirty(preview);
        }

        PrefabUtility.RecordPrefabInstancePropertyModifications(dock);
    }
}
