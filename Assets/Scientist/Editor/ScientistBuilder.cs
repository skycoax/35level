// =====================================================================================================
//  ScientistBuilder.cs   (Editor only)
//  Puts the scientist into the Lab scene at human scale, on the floor, facing the bench, animated.
//
//  WHY A BUILDER AND NOT A DRAG FROM THE PROJECT WINDOW
//  ----------------------------------------------------
//  Dragging scientist.fbx into Lab gives a SIX METRE man standing with his ankles in the floor. The
//  model is a ValveBiped rig exported without a unit conversion: its bind pose measures 6.303 units
//  tall and its feet sit 0.138 above its own origin. Neither number is documented anywhere and neither
//  is guessable from looking at the asset - the only way to be right is to MEASURE the thing and divide.
//
//  So the scale here is derived, never typed. TargetHeightMeters is the one number a human decides;
//  everything else - the uniform scale, the drop onto the floor - falls out of the bind-pose bounds
//  the renderers report. Re-import the FBX at a different scale factor, or swap in a different
//  scientist, and re-running this still lands him at the same height with his feet on the ground.
//
//  WHY IT BUILDS ITS OWN ANIMATOR CONTROLLER
//  -----------------------------------------
//  Assets/Scientist/ScientistController.controller came over from the Cutscene_Revenge branch and it
//  belongs to that cutscene: one state, no parameters, defaulting to 'Sitting Talking'. Used as-is in
//  the Lab it sits the man down in mid-air, because the Lab has nothing to sit on. Editing it would
//  put a conflict in someone elses scene the next time that branch is merged, so this writes a
//  SEPARATE ScientistLab.controller and leaves theirs alone.
//
//  THE CLIPS DO NOT LOOP, AND THAT IS NOT FIXED HERE EITHER
//  --------------------------------------------------------
//  All three clips import with loopTime off, so a state entered once plays 42 s and then freezes on
//  the last frame. Turning looping on means editing the .meta files that came with those FBXs - again,
//  someone elses asset. Instead every state gets a SELF-TRANSITION with exit time 1.0 and zero
//  duration, which re-enters the state the moment the clip ends. The loop lives entirely in the
//  controller this file owns, and the imported clips are untouched.
// =====================================================================================================

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class ScientistBuilder
{
    const string ScenePath      = "Assets/Scenes/Lab.unity";
    const string ModelPath      = "Assets/Scientist/scientist.fbx";
    const string ControllerPath = "Assets/Scientist/ScientistLab.controller";
    const string ObjectName     = "Scientist";

    // The one number that is a decision rather than a measurement.
    const float TargetHeightMeters = 1.78f;

    // Standing room behind the bench. The bench Table/Top collider reaches z = 1.0 even though the
    // visible top stops at 0.90, so anything closer than that reads as standing inside the furniture.
    static readonly Vector3 StandAt = new Vector3(-0.35f, 0f, 1.55f);

    // He looks at the arm, not at the camera: a man watching his own machine work.
    static readonly Vector3 LookAt = new Vector3(0.283f, 1.20f, -0.638f);

    const bool GiveHimACollider = true;

    // Every clip in here becomes a state named after the clip. Adding an animation to the character
    // is therefore: drop the FBX in, rebuild. No list to maintain in code.
    const string ClipFolder = "Assets/Animations";

    // ---------------------------------------------------------------------------------- menu items

    [MenuItem("Tools/Scientist/1. Rebuild Animator Controller")]
    public static void BuildControllerMenu()
    {
        AnimatorController c = BuildController();
        if (c != null) Selection.activeObject = c;
    }

    [MenuItem("Tools/Scientist/2. Place In Lab Scene")]
    public static void PlaceInLab()
    {
        // Refuse to run while the game is running, and refuse LOUDLY. Anything built during play is
        // thrown away when play stops, so at best this is a no-op - but the real danger is saving.
        // The Lab has PrinterIntake sitting under a tray full of Grabbables: a few seconds of play is
        // enough for it to eat all four props, and a scene saved in that state writes the eaten scene
        // over the authored one. That is a silent, four-object data loss that looks like a clean save.
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("ScientistBuilder: stop play mode first. Building or saving the scene " +
                           "while the game runs persists runtime state - the Grabbables the printer " +
                           "has already eaten would be written out as deleted.");
            return;
        }

        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null) { Debug.LogError("ScientistBuilder: no model at " + ModelPath); return; }

        AnimatorController controller = BuildController();
        if (controller == null) return;

        // Replace rather than duplicate, so the tool is re-runnable after moving the furniture.
        GameObject existing = FindRoot(scene, ObjectName);
        if (existing != null) Undo.DestroyObjectImmediate(existing);

        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
        go.name = ObjectName;
        Undo.RegisterCreatedObjectUndo(go, "Place Scientist");
        go.transform.SetPositionAndRotation(StandAt, Quaternion.identity);
        go.transform.localScale = Vector3.one;

        // ---- scale: measure the bind pose, divide, apply.
        Bounds b;
        if (!WorldBounds(go.transform, out b))
        { Debug.LogError("ScientistBuilder: the model has no renderers to measure."); return; }

        float rawHeight = b.size.y;
        float scale = TargetHeightMeters / rawHeight;
        go.transform.localScale = Vector3.one * scale;

        // ---- drop: re-measure AFTER scaling, then move the whole man down by however far his lowest
        // vertex is above the floor. Measuring before scaling and multiplying would be the same number
        // only while his origin happens to be at his feet, which is exactly what is not true here.
        WorldBounds(go.transform, out b);
        float floorY = FloorUnder(StandAt);
        go.transform.position += Vector3.up * (floorY - b.min.y);

        // ---- facing
        Vector3 flat = LookAt - go.transform.position; flat.y = 0f;
        if (flat.sqrMagnitude > 1e-6f)
            go.transform.rotation = Quaternion.LookRotation(flat.normalized, Vector3.up);

        // ---- animator. The FBX root already carries one with the humanoid avatar; only the
        // controller is missing. Root motion off - these are talking idles, and a clip that drifts
        // the root would walk him out of the spot this tool just measured.
        Animator anim = go.GetComponent<Animator>();
        if (anim == null) anim = Undo.AddComponent<Animator>(go);
        anim.runtimeAnimatorController = controller;
        anim.applyRootMotion = false;
        anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

        if (GiveHimACollider && go.GetComponent<CapsuleCollider>() == null)
        {
            CapsuleCollider cap = Undo.AddComponent<CapsuleCollider>(go);
            cap.direction = 1;                                   // Y
            cap.height = TargetHeightMeters / scale;             // local space: the transform scales it
            cap.radius = 0.25f / scale;
            cap.center = new Vector3(0f, cap.height * 0.5f, 0f);
        }

        // ---- report, and complain rather than silently overlapping something.
        WorldBounds(go.transform, out b);
        Collider[] hits = Physics.OverlapCapsule(
            new Vector3(go.transform.position.x, floorY + 0.15f, go.transform.position.z),
            new Vector3(go.transform.position.x, floorY + TargetHeightMeters - 0.15f, go.transform.position.z),
            0.26f);
        foreach (Collider c in hits)
        {
            if (c.transform.IsChildOf(go.transform)) continue;
            if (c.gameObject.name == "Floor") continue;
            Debug.LogWarning("ScientistBuilder: he is standing inside " + c.name + " - move StandAt.", c);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        Selection.activeGameObject = go;

        Debug.Log(string.Format(
            "Scientist placed.\n" +
            "  bind-pose height {0:F3} units -> scale {1:F4} -> {2:F3} m\n" +
            "  feet on y={3:F3}, standing at {4}, yaw {5:F1} deg\n" +
            "  bounds {6} .. {7}\n" +
            "  controller: {8}",
            rawHeight, scale, b.size.y, floorY, go.transform.position.ToString("F3"),
            go.transform.eulerAngles.y, b.min.ToString("F3"), b.max.ToString("F3"), ControllerPath), go);
    }

    // ---------------------------------------------------------------------------------- controller

    /// <summary>
    /// One state per clip found in ClipFolder, named after the clip, each looping itself. No
    /// parameters and no Any State edges: ScientistRoutine picks states by name with CrossFade, and
    /// an Any State transition would re-fire every frame and fight it for control of the layer.
    /// </summary>
    static AnimatorController BuildController()
    {
        List<AnimationClip> clips = ClipsIn(ClipFolder);
        if (clips.Count == 0)
        { Debug.LogError("ScientistBuilder: no AnimationClips under " + ClipFolder); return null; }

        // REWRITE IN PLACE when it already exists. Deleting and recreating mints a new GUID, and every
        // Animator in every scene already pointing at this controller would quietly lose its reference
        // - which looks like "the character stopped animating" and not like an asset was replaced.
        AnimatorController ac = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (ac == null)
        {
            ac = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        }
        else
        {
            if (ac.layers.Length == 0) ac.AddLayer("Base Layer");
            AnimatorStateMachine old = ac.layers[0].stateMachine;
            foreach (AnimatorStateTransition t in old.anyStateTransitions) old.RemoveAnyStateTransition(t);
            foreach (ChildAnimatorState cs in old.states) old.RemoveState(cs.state);
            foreach (AnimatorControllerParameter p in ac.parameters) ac.RemoveParameter(p);
        }

        AnimatorStateMachine sm = ac.layers[0].stateMachine;
        if (sm.defaultState != null) sm.RemoveState(sm.defaultState);

        var names = new List<string>();
        for (int i = 0; i < clips.Count; i++)
        {
            AnimatorState st = sm.AddState(clips[i].name, new Vector3(260f, 60f + i * 70f, 0f));
            st.motion = clips[i];
            st.writeDefaultValues = false;
            names.Add(clips[i].name);

            // The clips import with loopTime off and belong to another branch, so the repeat is
            // expressed here: at 100% of the clip, go straight back into the same state.
            AnimatorStateTransition loop = st.AddTransition(st);
            loop.hasExitTime = true;
            loop.exitTime = 1f;
            loop.duration = 0f;
            loop.hasFixedDuration = true;
        }

        // Default to a standing idle when one exists - entering play on a sitting pose in a room with
        // nothing to sit on is the single most confusing first frame this character can have.
        AnimatorState def = null;
        foreach (ChildAnimatorState cs in sm.states)
            if (cs.state.name == "Talking") def = cs.state;
        sm.defaultState = def != null ? def : sm.states[0].state;

        EditorUtility.SetDirty(ac);
        AssetDatabase.SaveAssets();
        Debug.Log(string.Format("ScientistBuilder: {0} now has {1} states ({2}); default \"{3}\".",
            ControllerPath, names.Count, string.Join(", ", names.ToArray()), sm.defaultState.name));
        return ac;
    }

    /// <summary>Every non-preview clip inside every model or .anim asset in a folder, sorted by name.</summary>
    static List<AnimationClip> ClipsIn(string folder)
    {
        var clips = new List<AnimationClip>();
        if (!AssetDatabase.IsValidFolder(folder)) return clips;

        foreach (string guid in AssetDatabase.FindAssets("t:AnimationClip t:Model", new[] { folder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                AnimationClip c = o as AnimationClip;
                if (c != null && !c.name.StartsWith("__preview") && !clips.Contains(c)) clips.Add(c);
            }
        }
        clips.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return clips;
    }

    // ---------------------------------------------------------------------------------- routine

    [MenuItem("Tools/Scientist/3. Attach Routine To Scientist")]
    public static void AttachRoutine()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { Debug.LogError("ScientistBuilder: stop play mode first."); return; }

        GameObject go = FindRoot(SceneManager.GetActiveScene(), ObjectName);
        if (go == null)
        { Debug.LogError("ScientistBuilder: no GameObject named '" + ObjectName + "' in the open scene."); return; }

        ScientistRoutine r = go.GetComponent<ScientistRoutine>();
        if (r == null) r = Undo.AddComponent<ScientistRoutine>(go);

        if (r.stops == null || r.stops.Count == 0)
        {
            Undo.RecordObject(r, "Seed Scientist Route");
            r.stops = SeedRoute();
            EditorUtility.SetDirty(r);
            Debug.Log("ScientistBuilder: seeded a " + r.stops.Count + "-stop route on open floor. " +
                      "Drag the handles in the scene view to place it properly.", r);
        }
        else
        {
            Debug.Log("ScientistBuilder: '" + ObjectName + "' already has a route of " +
                      r.stops.Count + " stops - left untouched.", r);
        }

        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeGameObject = go;
    }

    [MenuItem("Tools/Scientist/4. Attach Vision + Pursuit")]
    public static void AttachVision()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { Debug.LogError("ScientistBuilder: stop play mode first."); return; }

        Scene scene = SceneManager.GetActiveScene();
        GameObject go = FindRoot(scene, ObjectName);
        if (go == null)
        { Debug.LogError("ScientistBuilder: no '" + ObjectName + "' in the open scene."); return; }

        if (go.GetComponent<ScientistRoutine>() == null) Undo.AddComponent<ScientistRoutine>(go);

        ScientistVision v = go.GetComponent<ScientistVision>();
        if (v == null) v = Undo.AddComponent<ScientistVision>(go);

        ScientistPursuit p = go.GetComponent<ScientistPursuit>();
        if (p == null) p = Undo.AddComponent<ScientistPursuit>(go);

        // The eye. Named after the Valve rig this model carries; falling back to eyeHeight is fine,
        // it just means the cone will not follow his head as he looks around.
        if (v.eye == null)
        {
            foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
                if (t.name == "ValveBiped.Bip01_Head1") { v.eye = t; break; }
        }

        // The target. Whatever the player actually drives - the tracked robot in this scene.
        if (v.target == null)
        {
            foreach (GameObject r in scene.GetRootGameObjects())
                if (r.name.Contains("TrackedRobot")) { v.target = r.transform; break; }
        }

        EditorUtility.SetDirty(v);
        EditorUtility.SetDirty(p);
        EditorSceneManager.MarkSceneDirty(scene);
        Selection.activeGameObject = go;

        Debug.Log(string.Format(
            "ScientistBuilder: vision + pursuit on '{0}'.\n" +
            "  eye    = {1}\n  target = {2}\n" +
            "  {3} deg / {4} m, alert after {5}s, catch at {6} m, chase {7} m/s",
            go.name,
            v.eye != null ? v.eye.name : "(none - using eyeHeight " + v.eyeHeight + ")",
            v.target != null ? v.target.name : "NONE - assign it by hand",
            v.viewAngle, v.viewDistance, v.secondsToDetect, p.catchDistance, p.chaseSpeed), go);
    }

    /// <summary>
    /// A starter loop around the bench on floor that was measured clear, so the very first Play walks
    /// instead of clipping through furniture. Two of the four stops deliberately name animations that
    /// do NOT exist yet - they are the placeholders for the clips this character still needs.
    /// </summary>
    static List<RoutineStop> SeedRoute()
    {
        var made = new List<RoutineStop>();
        Add(made, "At the bench",  new Vector3(-1.90f, 0f,  0.20f), "Talking",          8f,  true,   0f, new Color(0.30f, 0.85f, 1.00f));
        Add(made, "Kitchen",       new Vector3(-1.60f, 0f,  2.60f), "Cooking",         12f, false, 180f, new Color(1.00f, 0.72f, 0.25f));
        Add(made, "Bed",           new Vector3( 1.70f, 0f,  2.60f), "Sleeping",        20f, false,  90f, new Color(0.65f, 0.55f, 1.00f));
        Add(made, "Blueprints",    new Vector3( 1.75f, 0f,  0.10f), "Standing Arguing", 7f, false, 270f, new Color(0.55f, 1.00f, 0.60f));
        return made;
    }

    static void Add(List<RoutineStop> list, string label, Vector3 pos, string state,
                    float dwell, bool faceAlongPath, float yaw, Color color)
    {
        RaycastHit hit;
        if (Physics.Raycast(pos + Vector3.up * 4f, Vector3.down, out hit, 8f))
            pos.y = hit.point.y;

        list.Add(new RoutineStop
        {
            label = label,
            position = pos,
            animationState = state,
            dwellSeconds = dwell,
            faceAlongPath = faceAlongPath,
            faceYaw = yaw,
            markerColor = color,
        });
    }

    // ---------------------------------------------------------------------------------- helpers

    static AnimationClip FirstClip(string path)
    {
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
        {
            AnimationClip c = o as AnimationClip;
            if (c != null && !c.name.StartsWith("__preview")) return c;
        }
        return null;
    }

    static GameObject FindRoot(Scene scene, string name)
    {
        foreach (GameObject go in scene.GetRootGameObjects())
            if (go.name == name) return go;
        return null;
    }

    /// <summary>World bounds of every renderer under t. False when there are none.</summary>
    static bool WorldBounds(Transform t, out Bounds b)
    {
        b = new Bounds();
        bool any = false;
        foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
        {
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }
        return any;
    }

    /// <summary>Floor height under a spot, or 0 when nothing is under it.</summary>
    static float FloorUnder(Vector3 spot)
    {
        RaycastHit hit;
        if (Physics.Raycast(new Vector3(spot.x, 4f, spot.z), Vector3.down, out hit, 8f))
            return hit.point.y;
        Debug.LogWarning("ScientistBuilder: nothing under " + spot + ", assuming floor y = 0.");
        return 0f;
    }
}
