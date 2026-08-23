// =====================================================================================================
//  LabInteractionBuilder.cs
//  One menu item that turns the doors already sitting in Lab.unity into working, claw-operated panels,
//  gives the cupboards behind them an interior that can actually hold a prop, and bolts a cargo bay
//  onto the tracked robot.
//  EDITOR ONLY. Unity 6000.5 / URP.
//
//  WHY A BUILDER AND NOT A HAND-AUTHORED SCENE
//  -------------------------------------------
//  Same reason LabSceneBuilder exists: Lab.unity is a 6 MB YAML file and a hinge is four numbers that
//  have to agree with a mesh nobody can see in a diff. Re-running this is idempotent - every step
//  checks for its own output first - so the scene can be rebuilt after the doors are nudged without
//  producing a second set of pivots.
//
//  THE HINGE TABLE IS EXPLICIT ON PURPOSE
//  --------------------------------------
//  Which EDGE a door hangs from cannot be derived from geometry: both leaves of a cabinet are identical
//  boxes, and only the fact that they are a PAIR says the hinges belong on the outer edges. Which WAY
//  the door swings could be derived (away from the carcass behind it), but deriving one half and
//  hard-coding the other reads as arbitrary, so both live in the table where they can be seen together.
//
//  The sign of openAngle follows from the two flags and is not a third free parameter:
//  rotating about world +Y by +90 deg maps +Z onto +X, so a door hinged at its MIN-Z edge (its body
//  extends toward +Z) swings toward +X on a POSITIVE angle, and a door hinged at MAX-Z swings toward
//  +X on a NEGATIVE one. That is the whole of Sign() below.
//
//  NOTHING IN THE SCENE HAD A COLLIDER
//  -----------------------------------
//  Fridge, Counter, Dresser and all six doors ship with zero colliders - the props on the workbench are
//  the only solid things in the room. So the cupboards get a five-sided shell each (floor, back, two
//  sides, top; the door face is left open) or a prop put inside falls through the floor and out of the
//  world, and each door gets a box matching its own mesh.
// =====================================================================================================

using UnityEditor;
using UnityEngine;
using System.Collections.Generic;

public static class LabInteractionBuilder
{
    const float kOpenDegrees = 100f;
    const float kShellThickness = 0.03f;

    /// <summary>
    /// Layer the cupboard interiors live on. THEY MUST NOT BE ON Default. TrackedChassisMotor drives
    /// with obstacleMask = Everything and has no depenetration, so a shell on Default is a five-sided
    /// box that the chassis can roll into through the open door face and then never leave. Giving the
    /// interiors their own layer and dropping it from the motor's mask makes them solid to props and
    /// invisible to the robot, which is exactly the split that is wanted.
    /// </summary>
    const string kInteriorLayer = "CabinetInterior";

    // ------------------------------------------------------------------------------------ hinge table
    struct DoorSpec
    {
        public string name;
        public bool hingeAtMinZ;    // which Z edge the door hangs from
        public bool swingPlusX;     // which way the leaf opens, away from its carcass
        public string cabinet;      // which storage volume it seals

        public DoorSpec(string n, bool minZ, bool plusX, string cab)
        {
            name = n; hingeAtMinZ = minZ; swingPlusX = plusX; cabinet = cab;
        }

        /// <summary>+1 or -1 so that the leaf opens toward swingPlusX. See the header.</summary>
        public float Sign { get { return (hingeAtMinZ == swingPlusX) ? 1f : -1f; } }
    }

    static readonly DoorSpec[] kDoors =
    {
        // Fridge: both leaves hang from the far (min Z) edge and open into the room, away from the
        // counter run that starts at z = -4.22.
        new DoorSpec("Fridge_Door_Lower", true,  true,  "Fridge"),
        new DoorSpec("Fridge_Door_Upper", true,  true,  "Fridge"),

        // Counter cabinet: a pair, so the hinges go on the two OUTER edges and both open toward +X.
        new DoorSpec("Dverca_01",         true,  true,  "CounterCabinet"),
        new DoorSpec("Dverca_02",         false, true,  "CounterCabinet"),

        // Stair cabinet on the far side of the room: same pair rule, but its carcass is at larger X so
        // the leaves open toward -X.
        new DoorSpec("Dverca_01 (1)",     false, false, "StairCabinet"),
        new DoorSpec("Dverca_02 (1)",     true,  false, "StairCabinet"),
    };

    // -------------------------------------------------------------------------------- cabinet table
    struct CabinetSpec
    {
        public string key;
        public string display;
        public Vector3 min;         // interior box, world space
        public Vector3 max;
        public bool openFacePlusX;  // the face the doors are on: left out of the shell
        public float[] shelfY;      // extra horizontal shelves inside

        public CabinetSpec(string k, string d, Vector3 lo, Vector3 hi, bool plusX, float[] shelves)
        {
            key = k; display = d; min = lo; max = hi; openFacePlusX = plusX; shelfY = shelves;
        }
    }

    static readonly CabinetSpec[] kCabinets =
    {
        new CabinetSpec("Fridge", "Fridge_Storage",
                        new Vector3(-2.66f, 0.15f, -5.24f), new Vector3(-1.87f, 2.00f, -4.36f),
                        true, new[] { 1.35f }),

        new CabinetSpec("CounterCabinet", "CounterCabinet_Storage",
                        new Vector3(-2.68f, 0.12f, -3.15f), new Vector3(-1.86f, 1.10f, -1.89f),
                        true, new float[0]),

        new CabinetSpec("StairCabinet", "StairCabinet_Storage",
                        new Vector3(3.60f, 0.02f, 1.95f), new Vector3(4.00f, 0.85f, 2.85f),
                        false, new float[0]),
    };

    // ====================================================================================== entry point
    [MenuItem("Tools/Lab/Build Interaction Rig", false, 20)]
    public static void Build()
    {
        var log = new System.Text.StringBuilder();
        int doors = 0, cabinets = 0;

        int interiorLayer = EnsureInteriorLayer(log);
        MoveExistingShellsToLayer(interiorLayer, log);

        var hinges = new Dictionary<string, List<HingedPanel>>();

        foreach (DoorSpec spec in kDoors)
        {
            HingedPanel p = BuildDoor(spec, log);
            if (p == null) continue;
            doors++;
            if (!hinges.ContainsKey(spec.cabinet)) hinges[spec.cabinet] = new List<HingedPanel>();
            hinges[spec.cabinet].Add(p);
        }

        foreach (CabinetSpec spec in kCabinets)
        {
            List<HingedPanel> panels;
            hinges.TryGetValue(spec.key, out panels);
            if (BuildCabinet(spec, panels, interiorLayer, log)) cabinets++;
        }

        bool robot = BuildRobotBay(log);

        if (doors > 0 || cabinets > 0 || robot)
        {
            EditorSceneMarkDirty();
        }

        Debug.Log("[LabInteractionBuilder] " + doors + " door(s), " + cabinets + " cabinet(s), robot bay "
                  + (robot ? "ok" : "SKIPPED") + "\n" + log);
    }

    // ============================================================================================ doors
    static HingedPanel BuildDoor(DoorSpec spec, System.Text.StringBuilder log)
    {
        GameObject door = FindInScene(spec.name);
        if (door == null) { log.AppendLine("  ! door not found: " + spec.name); return null; }

        // Re-run: the door is already hanging off a pivot we made.
        HingedPanel existing = door.GetComponentInParent<HingedPanel>();
        if (existing != null)
        {
            RefreshDoor(existing, spec);
            log.AppendLine("  = " + spec.name + " already hinged, refreshed");
            return existing;
        }

        Bounds b;
        if (!WorldBounds(door, out b)) { log.AppendLine("  ! no renderer on " + spec.name); return null; }

        float hingeZ = spec.hingeAtMinZ ? b.min.z : b.max.z;
        float freeZ = spec.hingeAtMinZ ? b.max.z : b.min.z;
        float swing = spec.swingPlusX ? 1f : -1f;
        float faceX = spec.swingPlusX ? b.max.x : b.min.x;

        // ---- pivot, world-axis aligned so hingeAxisLocal can simply be up ------------------------
        var pivot = new GameObject(spec.name + "_Hinge");
        Undo.RegisterCreatedObjectUndo(pivot, "Build Interaction Rig");
        pivot.transform.SetParent(door.transform.parent, false);
        pivot.transform.SetPositionAndRotation(new Vector3(b.center.x, b.center.y, hingeZ), Quaternion.identity);
        pivot.transform.localScale = Vector3.one;

        Undo.SetTransformParent(door.transform, pivot.transform, "Build Interaction Rig");

        var panel = Undo.AddComponent<HingedPanel>(pivot);
        panel.hingeAxisLocal = Vector3.up;
        panel.openAngle = kOpenDegrees * spec.Sign;
        panel.CaptureClosedPose();

        // ---- a collider matching the leaf, so the door is solid ----------------------------------
        AddMeshBox(door);

        // ---- the grab point, on the free edge of the outward face --------------------------------
        var handleGo = new GameObject("Handle");
        Undo.RegisterCreatedObjectUndo(handleGo, "Build Interaction Rig");
        handleGo.transform.SetParent(pivot.transform, false);
        handleGo.transform.position = new Vector3(
            faceX + swing * 0.025f,
            b.center.y,
            freeZ - Mathf.Sign(freeZ - hingeZ) * 0.06f);

        var handle = Undo.AddComponent<PanelHandle>(handleGo);
        handle.panel = panel;
        handle.grabPoint = handleGo.transform;

        log.AppendLine("  + " + spec.name + "  hinge z=" + hingeZ.ToString("F3")
                       + "  open=" + panel.openAngle.ToString("F0") + " deg");
        return panel;
    }

    /// <summary>Re-running must not silently keep a stale angle if the table changed.</summary>
    static void RefreshDoor(HingedPanel panel, DoorSpec spec)
    {
        Undo.RecordObject(panel, "Build Interaction Rig");
        panel.hingeAxisLocal = Vector3.up;
        panel.openAngle = kOpenDegrees * spec.Sign;
        EditorUtility.SetDirty(panel);
    }

    // ========================================================================================= cabinets
    static bool BuildCabinet(CabinetSpec spec, List<HingedPanel> doors, int interiorLayer,
                             System.Text.StringBuilder log)
    {
        GameObject go = FindInScene(spec.display);
        bool fresh = go == null;
        if (fresh)
        {
            go = new GameObject(spec.display);
            Undo.RegisterCreatedObjectUndo(go, "Build Interaction Rig");
            go.transform.SetPositionAndRotation((spec.min + spec.max) * 0.5f, Quaternion.identity);
        }

        var store = go.GetComponent<StorageContainer>();
        if (store == null) store = Undo.AddComponent<StorageContainer>(go);

        Undo.RecordObject(store, "Build Interaction Rig");
        store.interiorCenter = Vector3.zero;                    // the object IS at the interior centre
        store.interiorSize = spec.max - spec.min;
        store.doors = (doors != null) ? doors.ToArray() : new HingedPanel[0];
        EditorUtility.SetDirty(store);

        if (fresh) BuildShell(go.transform, spec, interiorLayer);

        log.AppendLine("  + " + spec.display + "  size=" + store.interiorSize.ToString("F2")
                       + "  doors=" + store.doors.Length + (fresh ? "  (shell built)" : "  (shell kept)"));
        return true;
    }

    /// <summary>Floor, ceiling, back and two sides. The door face is deliberately left open.</summary>
    static void BuildShell(Transform parent, CabinetSpec spec, int layer)
    {
        Vector3 size = spec.max - spec.min;
        float t = kShellThickness;
        float backX = spec.openFacePlusX ? -size.x * 0.5f : size.x * 0.5f;

        var shell = new GameObject("Shell");
        Undo.RegisterCreatedObjectUndo(shell, "Build Interaction Rig");
        shell.transform.SetParent(parent, false);
        if (layer >= 0) shell.layer = layer;

        Panel(shell.transform, "Floor", new Vector3(0f, -size.y * 0.5f, 0f), new Vector3(size.x, t, size.z), layer);
        Panel(shell.transform, "Ceiling", new Vector3(0f, size.y * 0.5f, 0f), new Vector3(size.x, t, size.z), layer);
        Panel(shell.transform, "Back", new Vector3(backX, 0f, 0f), new Vector3(t, size.y, size.z), layer);
        Panel(shell.transform, "Side_A", new Vector3(0f, 0f, -size.z * 0.5f), new Vector3(size.x, size.y, t), layer);
        Panel(shell.transform, "Side_B", new Vector3(0f, 0f, size.z * 0.5f), new Vector3(size.x, size.y, t), layer);

        if (spec.shelfY != null)
        {
            float baseY = (spec.min.y + spec.max.y) * 0.5f;
            for (int i = 0; i < spec.shelfY.Length; i++)
                Panel(shell.transform, "Shelf_" + i, new Vector3(0f, spec.shelfY[i] - baseY, 0f),
                      new Vector3(size.x, t, size.z), layer);
        }
    }

    /// <summary>Re-run on a scene whose shells were built before the layer existed.</summary>
    static void MoveExistingShellsToLayer(int layer, System.Text.StringBuilder log)
    {
        if (layer < 0) return;
        int moved = 0;

        foreach (var store in Object.FindObjectsByType<StorageContainer>(FindObjectsInactive.Include))
        {
            Transform shell = store.transform.Find("Shell");
            if (shell == null) continue;
            foreach (Transform t in shell.GetComponentsInChildren<Transform>(true))
            {
                if (t.gameObject.layer == layer) continue;
                Undo.RecordObject(t.gameObject, "Build Interaction Rig");
                t.gameObject.layer = layer;
                EditorUtility.SetDirty(t.gameObject);
                moved++;
            }
        }
        if (moved > 0) log.AppendLine("  + moved " + moved + " existing shell object(s) to layer " + layer);
    }

    /// <summary>A collider-only slab. No renderer: the cabinet mesh is what the player sees.</summary>
    static void Panel(Transform parent, string name, Vector3 localPos, Vector3 size, int layer = -1)
    {
        var go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Build Interaction Rig");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        if (layer >= 0) go.layer = layer;
        var bc = go.AddComponent<BoxCollider>();
        bc.size = size;
    }

    /// <summary>
    /// Find kInteriorLayer, creating it in the first free slot if the project does not have it yet,
    /// and take it out of the chassis motor's obstacle mask. Returns -1 if all 32 layers are taken.
    /// </summary>
    static int EnsureInteriorLayer(System.Text.StringBuilder log)
    {
        int layer = LayerMask.NameToLayer(kInteriorLayer);

        if (layer < 0)
        {
            var tm = new SerializedObject(
                AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            SerializedProperty layers = tm.FindProperty("layers");

            // 0-7 are Unity's builtins; user layers start at 8, but this project leaves 6 and 7 empty
            // and they are perfectly usable, so scan from 6 and take the first free slot.
            for (int i = 6; i < layers.arraySize; i++)
            {
                SerializedProperty e = layers.GetArrayElementAtIndex(i);
                if (!string.IsNullOrEmpty(e.stringValue)) continue;
                e.stringValue = kInteriorLayer;
                tm.ApplyModifiedProperties();
                layer = i;
                log.AppendLine("  + created layer " + i + " '" + kInteriorLayer + "'");
                break;
            }
        }

        if (layer < 0) { log.AppendLine("  ! no free layer for " + kInteriorLayer); return -1; }

        foreach (var motor in Object.FindObjectsByType<TrackedChassisMotor>(FindObjectsInactive.Include))
        {
            var so = new SerializedObject(motor);
            SerializedProperty mask = so.FindProperty("obstacleMask");
            if (mask == null) continue;
            int before = mask.intValue;
            int after = before & ~(1 << layer);
            if (after == before) continue;
            mask.intValue = after;
            so.ApplyModifiedProperties();
            log.AppendLine("  + dropped layer " + layer + " from " + motor.name + ".obstacleMask ("
                           + before + " -> " + after + ")");
        }

        return layer;
    }

    // ========================================================================================== robot
    static bool BuildRobotBay(System.Text.StringBuilder log)
    {
        GameObject robot = FindInScene("P_TrackedRobot");
        if (robot == null) { log.AppendLine("  ! P_TrackedRobot not found; no cargo bay"); return false; }

        var inv = robot.GetComponent<RobotInventory>();
        if (inv == null) inv = Undo.AddComponent<RobotInventory>(robot);

        var hud = robot.GetComponent<InventoryHud>();
        if (hud == null) hud = Undo.AddComponent<InventoryHud>(robot);
        hud.inventory = inv;
        EditorUtility.SetDirty(hud);

        Transform existing = robot.transform.Find("CargoBay");
        if (existing != null)
        {
            var had = existing.GetComponent<RobotCargoBay>();
            if (had != null) { had.inventory = inv; EditorUtility.SetDirty(had); }
            log.AppendLine("  = CargoBay already present, rewired");
            return true;
        }

        // The bay has to land inside the arm's work volume, which RobotDriveMode anchors to ArmMount.
        // So place it a short step in front of the mount, on top of the hull, and measure the hull
        // rather than trusting a number: the chassis is scaled 0.373 and gets rebuilt by its own rig.
        Transform mount = robot.transform.Find("ArmMount");
        Bounds hull;
        if (!WorldBounds(robot, out hull)) { log.AppendLine("  ! robot has no renderers"); return false; }

        Vector3 anchor = (mount != null) ? mount.position : hull.center;
        Vector3 centre = anchor + robot.transform.forward * 0.20f;
        centre.y = hull.max.y + 0.06f;

        var bay = new GameObject("CargoBay");
        Undo.RegisterCreatedObjectUndo(bay, "Build Interaction Rig");
        bay.transform.SetParent(robot.transform, true);
        bay.transform.SetPositionAndRotation(centre, robot.transform.rotation);

        var cargo = Undo.AddComponent<RobotCargoBay>(bay);
        cargo.inventory = inv;
        cargo.bayCenter = Vector3.zero;

        // baySize is in the bay's LOCAL units and the component scales it by lossyScale when it scans,
        // so a world-space size has to be divided back out or the bay is 0.373x the intended box.
        Vector3 s = bay.transform.lossyScale;
        Vector3 worldSize = new Vector3(0.24f, 0.16f, 0.24f);
        cargo.baySize = new Vector3(worldSize.x / Mathf.Max(1e-4f, s.x),
                                    worldSize.y / Mathf.Max(1e-4f, s.y),
                                    worldSize.z / Mathf.Max(1e-4f, s.z));

        // A tray, open at the top, so a prop put down in the bay stays in it.
        var tray = new GameObject("Tray");
        Undo.RegisterCreatedObjectUndo(tray, "Build Interaction Rig");
        tray.transform.SetParent(bay.transform, false);

        Vector3 local = cargo.baySize;
        float t = kShellThickness / Mathf.Max(1e-4f, s.x);
        Panel(tray.transform, "Floor", new Vector3(0f, -local.y * 0.5f, 0f), new Vector3(local.x, t, local.z));
        Panel(tray.transform, "Wall_XN", new Vector3(-local.x * 0.5f, 0f, 0f), new Vector3(t, local.y, local.z));
        Panel(tray.transform, "Wall_XP", new Vector3(local.x * 0.5f, 0f, 0f), new Vector3(t, local.y, local.z));
        Panel(tray.transform, "Wall_ZN", new Vector3(0f, 0f, -local.z * 0.5f), new Vector3(local.x, local.y, t));
        Panel(tray.transform, "Wall_ZP", new Vector3(0f, 0f, local.z * 0.5f), new Vector3(local.x, local.y, t));

        var eject = new GameObject("EjectPoint");
        Undo.RegisterCreatedObjectUndo(eject, "Build Interaction Rig");
        eject.transform.SetParent(bay.transform, false);
        eject.transform.localPosition = new Vector3(0f, local.y * 0.5f + 0.04f / Mathf.Max(1e-4f, s.y), 0f);
        cargo.ejectPoint = eject.transform;

        EditorUtility.SetDirty(cargo);

        log.AppendLine("  + CargoBay at " + centre.ToString("F3") + "  (hull top " + hull.max.y.ToString("F3") + ")");
        return true;
    }

    // ========================================================================================= helpers
    /// <summary>A BoxCollider on the renderer's own object, sized from its local bounds. Exact.</summary>
    static void AddMeshBox(GameObject root)
    {
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (r.GetComponent<Collider>() != null) continue;
            var bc = Undo.AddComponent<BoxCollider>(r.gameObject);
            bc.center = r.localBounds.center;
            bc.size = r.localBounds.size;
        }
    }

    static bool WorldBounds(GameObject go, out Bounds b)
    {
        b = new Bounds();
        bool any = false;
        foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
        {
            if (!any) { b = r.bounds; any = true; }
            else b.Encapsulate(r.bounds);
        }
        return any;
    }

    /// <summary>GameObject.Find skips inactive objects; the scene sweep does not.</summary>
    static GameObject FindInScene(string name)
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.name == name) return root;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t.gameObject;
        }
        return null;
    }

    static void EditorSceneMarkDirty()
    {
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEngine.SceneManagement.SceneManager.GetActiveScene());
    }
}
