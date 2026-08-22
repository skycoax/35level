// =====================================================================================================
//  TrackedChassisBuilder.cs   (Editor only)
//  Builds the drivable tracked-robot prefab out of the raw TrackedChassis FBX, and mounts the existing
//  robot arm on it inside the Lab scene.
//
//  WHY A BUILDER AND NOT A HAND-BUILT PREFAB
//  -----------------------------------------
//  The FBX needs three corrections before it is usable, and every one of them is a number nobody should
//  be typing by hand:
//
//    1. SCALE. It imports at 1/100 of its intended size (measured bounds 0.0452 x 0.0284 x 0.0152 m
//       against a README claiming 4.6 x 2.85 x 1.5 m).
//    2. ORIENTATION. It is raw Blender Z-up / X-forward - no axis conversion happened on export - so
//       in Unity the hull lies on its side pointing sideways.
//    3. ORIGIN. The model origin is on the ground in the model own up axis, which after the rotation
//       is not where Unity expects it.
//
//  The corrective rotation is DERIVED, not typed. TrackedChassisRig measures the model own frame off
//  its sprockets, idlers, road wheels and return rollers; this tool applies the inverse. A hand-written
//  quaternion here would be one sign away from tracks that crawl backwards, and that failure looks like
//  an animation bug rather than an import bug for as long as it takes to find.
//
//  SIZE IS A DESIGN DECISION, SO IT IS A PARAMETER
//  -----------------------------------------------
//  At the README intended scale the hull is 4.5 m long. The arm mounted on it reaches 0.70 m from its
//  shoulder and the room is 7.5 x 7.5 m: a 4.5 m machine cannot turn around in it, and the arm on top
//  reads as a toy glued to a truck. targetLengthMeters defaults to 1.30 m, which gives a 1.30 x 0.82 x
//  0.44 m machine - an EOD-robot silhouette the arm actually suits. Change the number and rebuild.
//
//  MATERIALS. The FBX ships Standard-shader materials and this is a URP project, so they render
//  magenta. The builder extracts them to URP/Lit copies and remaps the importer onto them.
// =====================================================================================================

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

public static class TrackedChassisBuilder
{
    const string FbxPath = "Assets/TrackedChassis/TrackedChassis.fbx";
    const string MatDir = "Assets/TrackedChassis/Materials";
    const string PrefabPath = "Assets/TrackedChassis/P_TrackedRobot.prefab";
    const string LabScenePath = "Assets/Scenes/Lab.unity";

    /// <summary>Hull length along forward, metres. See the header for why this is not 4.5.</summary>
    const float TargetLengthMeters = 1.30f;

    const string RootName = "TrackedRobot";
    const string ModelName = "Model";
    const string MountName = "ArmMount";

    // =================================================================================== menu: prefab

    [MenuItem("Tools/Tracked Robot/1. Build Chassis Prefab", false, 100)]
    public static void BuildPrefab()
    {
        if (Application.isPlaying)
        {
            EditorUtility.DisplayDialog("Tracked Robot", "Exit Play mode first.", "OK");
            return;
        }

        GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);
        if (fbx == null)
        {
            Debug.LogError("[TrackedChassisBuilder] FBX not found at " + FbxPath);
            return;
        }

        ConvertMaterialsToURP();
        fbx = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);   // reload after the remap reimport

        // ---- assemble ----------------------------------------------------------------------------
        GameObject root = new GameObject(RootName);
        root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
        model.name = ModelName;
        model.transform.SetParent(root.transform, false);
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        TrackedChassisRig rig = root.AddComponent<TrackedChassisRig>();
        rig.modelRoot = model.transform;

        if (!rig.Measure())
        {
            Object.DestroyImmediate(root);
            Debug.LogError("[TrackedChassisBuilder] could not measure the model. Nothing built.");
            return;
        }

        // ---- 1. orientation: rotate the model so ITS forward/up land on the root axes -------------
        // ModelToLocal maps root-space +Z onto the measured model forward. Pre-multiplying by its
        // inverse therefore carries the model forward onto +Z and its up onto +Y, exactly.
        model.transform.localRotation = Quaternion.Inverse(rig.ModelToLocal) * model.transform.localRotation;
        rig.Measure();

        // ---- 2. scale: hull length along forward becomes TargetLengthMeters ------------------------
        float lengthNow = rig.HullSize.z;
        if (lengthNow > 1e-6f)
        {
            float k = TargetLengthMeters / lengthNow;
            model.transform.localScale *= k;
            rig.Measure();
        }

        // ---- 3. origin: drop the model so its lowest point rests on the root XZ plane --------------
        Bounds wb;
        if (WorldBounds(model.transform, out wb))
        {
            Vector3 lp = model.transform.localPosition;
            lp.y -= (wb.min.y - root.transform.position.y);
            model.transform.localPosition = lp;
            rig.Measure();
            WorldBounds(model.transform, out wb);
        }

        // ---- components ---------------------------------------------------------------------------
        TrackedChassisMotor motor = root.AddComponent<TrackedChassisMotor>();
        TrackedChassisAnimator anim = root.AddComponent<TrackedChassisAnimator>();
        anim.motor = motor;
        TrackedRobotChaseCamera chase = root.AddComponent<TrackedRobotChaseCamera>();
        chase.follow = root.transform;
        chase.motor = motor;
        chase.active = false;

        // Hull box so the world can see the robot. The motor ignores its own children when it tests
        // for blockers, so this never blocks the vehicle against itself.
        BoxCollider box = root.AddComponent<BoxCollider>();
        Vector3 localCentre = root.transform.InverseTransformPoint(wb.center);
        box.center = localCentre;
        box.size = new Vector3(rig.HullSize.x, rig.HullSize.y, rig.HullSize.z);

        // Frame the chase camera on the machine we actually built.
        chase.pivotHeight = rig.HullSize.y + 0.35f;
        chase.distance = Mathf.Max(2.2f, rig.HullSize.z * 2.4f);
        chase.minDistance = Mathf.Max(0.7f, rig.HullSize.z * 0.7f);

        // ---- arm mount: top of the hull, over the rear half ---------------------------------------
        GameObject mount = new GameObject(MountName);
        mount.transform.SetParent(root.transform, false);
        mount.transform.localPosition = new Vector3(0f, rig.HullSize.y, -rig.HullSize.z * 0.18f);
        mount.transform.localRotation = Quaternion.identity;

        // ---- save ----------------------------------------------------------------------------------
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PrefabPath));
        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log("[TrackedChassisBuilder] built " + PrefabPath +
                  "\n  hull  " + rig.HullSize.x.ToString("F3") + " w x " + rig.HullSize.y.ToString("F3") +
                  " h x " + rig.HullSize.z.ToString("F3") + " l  (m)" +
                  "\n  gauge " + rig.TrackGauge.ToString("F3") + " m   wheelbase " + rig.WheelBase.ToString("F3") + " m" +
                  "\n  mount at local " + mount.transform.localPosition, saved);
    }

    // ================================================================================== menu: mount

    [MenuItem("Tools/Tracked Robot/2. Mount Arm On Chassis (Lab scene)", false, 101)]
    public static void MountArm()
    {
        if (Application.isPlaying)
        {
            EditorUtility.DisplayDialog("Tracked Robot", "Exit Play mode first.", "OK");
            return;
        }

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null)
        {
            Debug.LogError("[TrackedChassisBuilder] build the prefab first (menu item 1).");
            return;
        }

        Scene scene = EditorSceneManager.GetActiveScene();
        if (scene.path != LabScenePath)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            scene = EditorSceneManager.OpenScene(LabScenePath, OpenSceneMode.Single);
        }

        RobotArmCursorIK ik = Object.FindFirstObjectByType<RobotArmCursorIK>();
        if (ik == null)
        {
            Debug.LogError("[TrackedChassisBuilder] no RobotArmCursorIK in the scene - nothing to mount.");
            return;
        }

        // ---- the robot ------------------------------------------------------------------------------
        GameObject robot = GameObject.Find(RootName);
        if (robot == null || PrefabUtility.GetCorrespondingObjectFromSource(robot) != prefab)
        {
            robot = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            robot.name = RootName;
            Undo.RegisterCreatedObjectUndo(robot, "Add tracked robot");
        }

        TrackedChassisRig rig = robot.GetComponent<TrackedChassisRig>();
        rig.Measure();
        Transform mount = robot.transform.Find(MountName);
        if (mount == null)
        {
            Debug.LogError("[TrackedChassisBuilder] prefab has no '" + MountName + "'. Rebuild it.");
            return;
        }

        // Park the robot in clear floor next to the desk, facing the room.
        Transform arm = ik.transform;
        Vector3 park = new Vector3(arm.position.x + 1.6f, 0f, arm.position.z + 1.1f);
        Undo.RecordObject(robot.transform, "Place tracked robot");
        robot.transform.SetPositionAndRotation(park, Quaternion.Euler(0f, 180f, 0f));

        // ---- mount the arm --------------------------------------------------------------------------
        // SetTransformParent preserves the world pose, so the arm arrives still facing whatever it faced
        // at the desk. That yaw meant something there and means nothing here, so it is re-aimed along the
        // chassis forward - measured, not typed: RestBearingDeg is the world bearing this rig's arm plane
        // actually points at at swivel 0, and it is not 0 for this model.
        Undo.SetTransformParent(arm, mount, "Mount arm on chassis");
        Undo.RecordObject(arm, "Aim arm along chassis");

        if (ik.CaptureRigGeometry())
        {
            Vector3 f = robot.transform.forward;
            float chassisBearing = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            arm.Rotate(0f, Mathf.DeltaAngle(ik.RestBearingDeg, chassisBearing), 0f, Space.World);
        }

        Bounds ab;
        if (WorldBounds(arm, out ab))
        {
            // sit the arm base on the mount plane
            float drop = ab.min.y - mount.position.y;
            arm.position -= new Vector3(0f, drop, 0f);
        }

        // The tuned desk numbers (deskHeight 0.7583, deskMinXZ/deskMaxXZ) are deliberately NOT touched
        // here. They describe a real tabletop and are documented tuning; overwriting them to suit the
        // hull deck would destroy the desk setup for a change that has to be reversible per-mode anyway.
        // The mobile work volume lives in its own fields - see RobotDriveMode.

        EditorSceneManager.MarkSceneDirty(scene);
        Selection.activeGameObject = robot;

        Debug.Log("[TrackedChassisBuilder] mounted '" + arm.name + "' on '" + robot.name + "/" + MountName +
                  "'.\n  arm local pos " + arm.localPosition + "  world " + arm.position +
                  "\n  NOTE: the arm desk clamps are still world-space; add RobotDriveMode and a work " +
                  "surface reference before expecting it to grab anything away from the desk.", robot);
    }

    // ============================================================================ menu: diagnostics

    [MenuItem("Tools/Tracked Robot/Log Measured Rig", false, 200)]
    public static void LogRig()
    {
        TrackedChassisRig rig = Object.FindFirstObjectByType<TrackedChassisRig>();
        if (rig == null) { Debug.LogWarning("[TrackedChassisBuilder] no TrackedChassisRig in the scene."); return; }
        rig.Measure();
        rig.LogRig();
    }

    // ================================================================================== helpers

    static bool WorldBounds(Transform t, out Bounds b)
    {
        b = new Bounds();
        bool first = true;
        foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
        {
            if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
        }
        return !first;
    }

    /// <summary>
    /// The FBX ships Standard-shader materials; under URP those render magenta. Copy each to a URP/Lit
    /// material and remap the importer onto it, so re-importing the model keeps the fix.
    /// </summary>
    static void ConvertMaterialsToURP()
    {
        Shader urp = Shader.Find("Universal Render Pipeline/Lit");
        if (urp == null)
        {
            Debug.LogWarning("[TrackedChassisBuilder] URP/Lit shader not found; leaving materials alone.");
            return;
        }

        ModelImporter imp = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
        if (imp == null) return;

        System.IO.Directory.CreateDirectory(MatDir);

        var remapped = new List<string>();
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(FbxPath))
        {
            Material src = o as Material;
            if (src == null) continue;

            string path = MatDir + "/" + src.name + ".mat";
            Material dst = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (dst == null)
            {
                dst = new Material(urp);
                CopyStandardToURP(src, dst);
                AssetDatabase.CreateAsset(dst, path);
                remapped.Add(src.name);
            }

            imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), src.name), dst);
        }

        if (remapped.Count > 0)
        {
            imp.SaveAndReimport();
            Debug.Log("[TrackedChassisBuilder] converted to URP/Lit and remapped: " + string.Join(", ", remapped));
        }
    }

    static void CopyStandardToURP(Material src, Material dst)
    {
        if (src.HasProperty("_Color")) dst.SetColor("_BaseColor", src.GetColor("_Color"));
        else if (src.HasProperty("_BaseColor")) dst.SetColor("_BaseColor", src.GetColor("_BaseColor"));

        if (src.HasProperty("_MainTex") && src.GetTexture("_MainTex") != null)
            dst.SetTexture("_BaseMap", src.GetTexture("_MainTex"));

        if (src.HasProperty("_BumpMap") && src.GetTexture("_BumpMap") != null)
        {
            dst.SetTexture("_BumpMap", src.GetTexture("_BumpMap"));
            dst.EnableKeyword("_NORMALMAP");
        }

        if (src.HasProperty("_Metallic")) dst.SetFloat("_Metallic", src.GetFloat("_Metallic"));
        if (src.HasProperty("_Glossiness")) dst.SetFloat("_Smoothness", src.GetFloat("_Glossiness"));
        else if (src.HasProperty("_Smoothness")) dst.SetFloat("_Smoothness", src.GetFloat("_Smoothness"));
    }
}
