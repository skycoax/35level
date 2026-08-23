// =====================================================================================================
//  PrinterRigBuilder.cs
//  Builds and wires the whole printer feature into the open scene: the machine components on the FBX,
//  the print anchor, the three console keys the arm presses, the recycling hatch, and the CRT surface
//  the interface is drawn on. Editor only. Unity 6000.5 / URP.
//
//  IN-PLACE MUTATOR, NOT A SCENE GENERATOR
//  ---------------------------------------
//  This follows RobotArmDockClipBuilder, not LabSceneBuilder: it never destroys anything it did not
//  make, every step is find-or-create, and re-running it is safe. Tuning you do in the inspector
//  survives a re-run - the catalogue and the filament channels are only populated when they are EMPTY,
//  and transforms are only positioned when the object is created.
//
//  EVERYTHING IS FOUND BY COMPONENT OR BY STRUCTURE, NOT BY PATH
//  -------------------------------------------------------------
//  The arm root is renamed every time the prefab is dragged in, so RobotArmGripper / RobotArmCursorIK
//  are found by type. The printer is found by the structural signature of its FBX - the transform that
//  owns a child called EXP_Print_Bed - rather than by being called "Printer3D". The CRT is the one
//  place a name is still involved, and even there the search is "a renderer under something called
//  Monitor whose mesh is a single camera-facing sheet", which the surrounding PC case fails.
//
//  BENCH HEIGHT COMES FROM THE IK, NOT FROM THE TABLE
//  ---------------------------------------------------
//  RobotArmCursorIK.deskHeight (0.7583) is what the gripper actually places props onto: its release
//  path lowers a held prop until its lowest corner sits placeGap above THAT number, with no raycast
//  involved. Measuring the table mesh instead would put the hatch floor a couple of millimetres away
//  from where props really land. So the hatch floor is deskHeight + placeGap exactly, and the console
//  sits on the same plane.
//
//  THE CRT SURFACE IS GENERATED FROM THE CRT'S OWN GEOMETRY
//  --------------------------------------------------------
//  Workbench/Monitor/Monitor is a 157-vertex single-sided sheet, and all 258 of its triangles face the
//  player - it IS the screen glass, curved, with 24 mm of barrel across a 344 x 260 mm face. A flat
//  quad laid over it would poke through at the corners or float at the centre. So the surface is a
//  copy of that sheet, displaced 1.5 mm along the view normal and given planar UVs from a basis built
//  so that U runs to the PLAYER'S right - take the obvious cross(up, normal) and the text comes out
//  mirrored, because a normal pointing at the camera makes the object's right the viewer's left.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

static class PrinterRigBuilder
{
    // ---------------------------------------------------------------- asset locations
    const string MatDir = "Assets/Printer/Materials";
    const string MeshDir = "Assets/Printer/Meshes";
    const string ScreenMeshPath = MeshDir + "/CRT_ScreenSurface.asset";

    // ---------------------------------------------------------------- bench layout (world metres)
    // Every one of these was checked against RobotArmCursorIK.TrySolvePose before it was written down:
    // the console keys solve at chords of 0.80-0.90 m and the hatch at 0.92 m, against a MaxChord of
    // 1.014 m, all inside the +/-100 deg swivel measured from a rest bearing of -19.56 deg.
    static readonly Vector3 ConsoleCentre = new Vector3(-0.550f, 0f, -0.480f);
    static readonly Vector3 HatchCentre = new Vector3(-0.020f, 0f, 0.260f);
    const float KeySpacing = 0.082f;
    const float KeyWidth = 0.044f;
    const float KeyHeight = 0.016f;
    const float KeyStemWidth = 0.016f;
    const float KeyGap = 0.012f;            // clear air between two keys' sensing boxes
    const float PanelThickness = 0.012f;

    // Gap left between the cap's top face and the gripper's hover plane, so the fingertips float just
    // clear of the plastic instead of intersecting it. The press itself is the mouse button now, so
    // this is purely about how the console LOOKS when the arm is over it - but it still has to be
    // small, because PrinterButton.reachAbove is what decides whether the arm counts as over the key.
    const float FingerGap = 0.010f;

    // ---------------------------------------------------------------- hatch layout (local metres)
    const float HatchHalfX = 0.105f;
    const float HatchHalfZ = 0.085f;
    const float HatchWall = 0.008f;
    const float HatchWallHeight = 0.014f;
    const float HatchBackHeight = 0.022f;
    const float HatchFloor = 0.002f;

    // ---------------------------------------------------------------- CRT
    const float ScreenOffsetMetres = 0.0015f;
    const float ScreenInset = 0.035f;

    /// <summary>Everything the build needs, resolved once so each step can be a plain method.</summary>
    class Context
    {
        public Transform printer;
        public Transform bed, gantry, head, spools;
        public RobotArmGripper gripper;
        public RobotArmCursorIK ik;
        public Renderer crt;
        public Camera playerCamera;
        public float deskY;
    }

    // ================================================================================== menu commands
    [MenuItem("Tools/3D Printer/Build Printer Rig", false, 100)]
    static void Build()
    {
        Context ctx;
        if (!Prepare(out ctx)) return;

        EnsureFolders();

        PrinterFilament filament = BuildFilament(ctx);
        Transform anchor = BuildPrintAnchor(ctx);
        Transform finished = BuildFinishedPartsRoot();
        Printer3DMachine machine = BuildMachine(ctx, filament, anchor, finished);
        PrinterIntake intake = BuildHatch(ctx, filament);
        PrinterButton[] keys = BuildConsole(ctx, machine);
        PrinterScreen screen = BuildScreen(ctx, machine, filament, intake);

        Undo.RecordObject(machine, "Wire printer rig");
        machine.intake = intake;
        machine.previousButton = keys[0];
        machine.selectButton = keys[1];
        machine.nextButton = keys[2];
        EditorUtility.SetDirty(machine);

        if (screen != null)
        {
            Undo.RecordObject(screen, "Wire printer screen");
            screen.machine = machine;
            screen.filament = filament;
            screen.intake = intake;
            EditorUtility.SetDirty(screen);
        }

        EditorSceneManager.MarkSceneDirty(ctx.printer.gameObject.scene);
        AssetDatabase.SaveAssets();

        Debug.Log("[PrinterRigBuilder] Built. Console at " + ConsoleCentre.ToString("F3") +
                  ", hatch at " + HatchCentre.ToString("F3") + ", bench plane y=" +
                  ctx.deskY.ToString("F4") + ". Feed the hatch a prop, then press the middle key.");
    }

    [MenuItem("Tools/3D Printer/Rebuild CRT Screen Surface", false, 101)]
    static void RebuildScreenOnly()
    {
        Context ctx;
        if (!Prepare(out ctx)) return;
        if (ctx.crt == null)
        {
            Debug.LogError("[PrinterRigBuilder] No CRT found: nothing to rebuild.");
            return;
        }

        EnsureFolders();
        BuildScreen(ctx, Object.FindAnyObjectByType<Printer3DMachine>(),
                    Object.FindAnyObjectByType<PrinterFilament>(),
                    Object.FindAnyObjectByType<PrinterIntake>());
        EditorSceneManager.MarkSceneDirty(ctx.crt.gameObject.scene);
        AssetDatabase.SaveAssets();
        Debug.Log("[PrinterRigBuilder] CRT surface rebuilt.");
    }

    /// <summary>
    /// Lift every existing console key so its cap top lands just under the gripper's hover plane, and
    /// re-stretch its stem to match. Deliberately separate from Build: it touches keys the user may
    /// have resized or moved, keeps their sizing, and fixes only the one thing that has to be right.
    /// Re-run it after re-tuning, re-scaling or re-mounting the arm.
    /// </summary>
    [MenuItem("Tools/3D Printer/Refit Console Keys To Arm", false, 102)]
    static void RefitKeys()
    {
        Context ctx;
        if (!Prepare(out ctx)) return;

        if (ctx.gripper == null)
        {
            Debug.LogError("[PrinterRigBuilder] No RobotArmGripper in the scene: there is no hover " +
                           "plane to fit the keys to.");
            return;
        }

        Material stemMat = EnsureMaterial("M_ConsoleStem", "Universal Render Pipeline/Lit",
                                          new Color(0.28f, 0.29f, 0.32f), 0.55f, 0.40f, false);

        float wantedTopY = ctx.ik.deskHeight + ctx.gripper.hoverClearance - FingerGap;

        Scene scene = SceneManager.GetActiveScene();
        List<PrinterButton> keys = new List<PrinterButton>();
        foreach (GameObject root in scene.GetRootGameObjects())
            keys.AddRange(root.GetComponentsInChildren<PrinterButton>(true));

        if (keys.Count == 0)
        {
            Debug.LogError("[PrinterRigBuilder] No PrinterButton in the scene.");
            return;
        }

        for (int i = 0; i < keys.Count; i++)
        {
            PrinterButton key = keys[i];
            if (key.cap == null) continue;

            key.RefreshCapMetrics();
            float currentTopY = key.CapTopWorld.y;
            float delta = wantedTopY - currentTopY;

            Undo.RecordObject(key.cap, "Refit console key");
            key.cap.position = key.cap.position + Vector3.up * delta;
            EditorUtility.SetDirty(key.cap);

            FitStem(key.transform, stemMat);

            Undo.RecordObject(key, "Refit console key");
            key.gripper = ctx.gripper;
            key.RefreshCapMetrics();
            EditorUtility.SetDirty(key);

            Vector2 pad = key.FootprintHalfWorld;
            Debug.Log("[PrinterRigBuilder] " + key.name + ": cap top " + currentTopY.ToString("F4") +
                      " -> " + key.CapTopWorld.y.ToString("F4") + " m (moved " +
                      (delta * 1000f).ToString("F1") + " mm), footprint " +
                      (pad.x * 2000f).ToString("F0") + " x " + (pad.y * 2000f).ToString("F0") + " mm.", key);
        }

        RespaceKeys(keys);

        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("[PrinterRigBuilder] Refitted " + keys.Count + " keys: cap tops now at " +
                  wantedTopY.ToString("F4") + " m = deskHeight " + ctx.ik.deskHeight.ToString("F4") +
                  " + hoverClearance " + ctx.gripper.hoverClearance.ToString("F4") + " - " +
                  FingerGap.ToString("F3") + ", so the fingertips ride " +
                  (FingerGap * 1000f).ToString("F0") + " mm clear of every cap. Aim at a key and click.");
    }

    /// <summary>
    /// Spread the keys along their panel so no two sensing footprints touch. Necessary because the cap
    /// size is the user's to change and the spacing is not stored anywhere: enlarge a cap past the gap
    /// and the neighbouring keys start sensing the same fingertip, which reads as the console pressing
    /// two buttons at once. The spacing is derived from the widest cap actually present, so it is
    /// correct for whatever sizes it finds.
    ///
    /// Select stays put and the other two move around it, so a console the user has positioned by hand
    /// does not walk across the bench every time this runs.
    /// </summary>
    static void RespaceKeys(List<PrinterButton> keys)
    {
        if (keys.Count < 2) return;

        // Group by panel: a scene with two consoles must not have them spaced against each other.
        Dictionary<Transform, List<PrinterButton>> byPanel = new Dictionary<Transform, List<PrinterButton>>();
        for (int i = 0; i < keys.Count; i++)
        {
            Transform panel = keys[i].transform.parent;
            if (panel == null) continue;
            if (!byPanel.ContainsKey(panel)) byPanel[panel] = new List<PrinterButton>();
            byPanel[panel].Add(keys[i]);
        }

        foreach (KeyValuePair<Transform, List<PrinterButton>> pair in byPanel)
        {
            List<PrinterButton> group = pair.Value;
            if (group.Count < 2) continue;

            float widest = 0f;
            float margin = 0f;
            for (int i = 0; i < group.Count; i++)
            {
                float w = group[i].FootprintHalfWorld.x * 2f;
                if (w > widest) widest = w;
                if (group[i].edgeMargin > margin) margin = group[i].edgeMargin;
            }
            float needed = widest + margin * 2f;

            // Only move anything if two keys can actually sense the same fingertip. A layout the user
            // has arranged by hand is left exactly as it is when it already works - this command is
            // here to unbreak a console, not to impose a grid on one.
            bool clash = false;
            for (int a = 0; a < group.Count && !clash; a++)
                for (int b = a + 1; b < group.Count && !clash; b++)
                    if (Vector3.Distance(group[a].CapTopWorld, group[b].CapTopWorld) <= needed) clash = true;

            if (!clash)
            {
                Debug.Log("[PrinterRigBuilder] Key spacing on '" + pair.Key.name +
                          "' already clear (needs " + (needed * 1000f).ToString("F0") +
                          " mm between cap centres); left untouched.", pair.Key);
                continue;
            }

            float pitch = Mathf.Max(KeySpacing, needed + KeyGap);

            PrinterButton prev = Find(group, PrinterButtonAction.Previous);
            PrinterButton select = Find(group, PrinterButtonAction.Select);
            PrinterButton next = Find(group, PrinterButtonAction.Next);

            // Spacing is applied to where the CAPS are, not to the key origins: the mesh under a key is
            // a child the user can drag, and on this console it has been dragged. Lining up the origins
            // would leave the visible row as crooked as it started.
            float centreX = (select != null) ? CapLocalX(select) : 0f;

            PlaceByCap(prev, centreX - pitch);
            PlaceByCap(select, centreX);
            PlaceByCap(next, centreX + pitch);

            Debug.Log("[PrinterRigBuilder] Key pitch on '" + pair.Key.name + "' set to " +
                      (pitch * 1000f).ToString("F0") + " mm between cap centres: widest cap " +
                      (widest * 1000f).ToString("F0") + " mm + 2 x " + (margin * 1000f).ToString("F0") +
                      " mm margin + " + (KeyGap * 1000f).ToString("F0") + " mm gap.", pair.Key);
        }
    }

    /// <summary>Where a key's cap centre sits along the panel's local X.</summary>
    static float CapLocalX(PrinterButton key)
    {
        Transform panel = key.transform.parent;
        if (panel == null) return key.transform.localPosition.x;
        return panel.InverseTransformPoint(key.CapTopWorld).x;
    }

    static PrinterButton Find(List<PrinterButton> group, PrinterButtonAction action)
    {
        for (int i = 0; i < group.Count; i++)
            if (group[i].action == action) return group[i];
        return null;
    }

    /// <summary>Shift a key along the panel's local X until its CAP CENTRE lands on wantedCapX.</summary>
    static void PlaceByCap(PrinterButton key, float wantedCapX)
    {
        if (key == null) return;

        key.RefreshCapMetrics();
        float shift = wantedCapX - CapLocalX(key);

        Undo.RecordObject(key.transform, "Respace console key");
        Vector3 p = key.transform.localPosition;
        key.transform.localPosition = new Vector3(p.x + shift, p.y, p.z);
        EditorUtility.SetDirty(key.transform);
        key.RefreshCapMetrics();
    }

    [MenuItem("Tools/3D Printer/Remove Printer Rig", false, 103)]
    static void Remove()
    {
        if (Application.isPlaying)
        {
            Debug.LogError("[PrinterRigBuilder] Exit play mode first.");
            return;
        }

        Scene scene = SceneManager.GetActiveScene();
        List<Object> doomed = new List<Object>();

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (PrinterButton b in root.GetComponentsInChildren<PrinterButton>(true)) doomed.Add(b.gameObject);
            foreach (PrinterIntake h in root.GetComponentsInChildren<PrinterIntake>(true)) doomed.Add(h.gameObject);
            foreach (PrinterScreen s in root.GetComponentsInChildren<PrinterScreen>(true)) doomed.Add(s.gameObject);
        }

        // Console and hatch are built as scene roots with these names; the keys above are their children.
        GameObject console = FindRoot(scene, "PrinterConsole");
        if (console != null) doomed.Add(console);
        GameObject parts = FindRoot(scene, "PrintedParts");
        if (parts != null) doomed.Add(parts);

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Printer3DMachine m in root.GetComponentsInChildren<Printer3DMachine>(true))
            {
                if (m.printAnchor != null) doomed.Add(m.printAnchor.gameObject);
                Undo.DestroyObjectImmediate(m);
            }
            foreach (PrinterFilament f in root.GetComponentsInChildren<PrinterFilament>(true))
                Undo.DestroyObjectImmediate(f);
        }

        for (int i = 0; i < doomed.Count; i++)
            if (doomed[i] != null) Undo.DestroyObjectImmediate(doomed[i]);

        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("[PrinterRigBuilder] Removed. Generated materials and meshes were left on disk.");
    }

    // ======================================================================================== prepare
    static bool Prepare(out Context ctx)
    {
        ctx = null;

        if (Application.isPlaying)
        {
            // EditorSceneManager.MarkSceneDirty throws in play mode, and components added in play mode
            // are thrown away on exit, so there is nothing useful this can do here.
            Debug.LogError("[PrinterRigBuilder] Exit play mode first: nothing this command writes " +
                           "would survive it.");
            return false;
        }

        Scene scene = SceneManager.GetActiveScene();
        Context c = new Context();

        c.printer = FindPrinterRoot(scene);
        if (c.printer == null)
        {
            Debug.LogError("[PrinterRigBuilder] No printer in '" + scene.name + "': looked for a " +
                           "transform with a child named EXP_Print_Bed. Drag " +
                           "Assets/Printer3D/Printer3D.fbx into the scene first.");
            return false;
        }

        c.bed = c.printer.Find("EXP_Print_Bed");
        c.gantry = c.printer.Find("EXP_X_Gantry");
        c.head = c.printer.Find("EXP_Print_Head");
        c.spools = c.printer.Find("EXP_Filament_Spools");

        c.gripper = FindOne<RobotArmGripper>(scene);
        c.ik = FindOne<RobotArmCursorIK>(scene);
        if (c.ik == null)
        {
            Debug.LogError("[PrinterRigBuilder] No RobotArmCursorIK in the scene: the bench plane " +
                           "height comes from it and there is no safe default.");
            return false;
        }

        // The gripper's own release height, so a prop dropped in the hatch lands exactly on its floor.
        float placeGap = (c.gripper != null) ? c.gripper.placeGap : 0.002f;
        c.deskY = c.ik.deskHeight + placeGap;

        c.crt = FindCrtSurface(scene);
        c.playerCamera = FindPlayerCamera(scene);

        ctx = c;
        return true;
    }

    static Transform FindPrinterRoot(Scene scene)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
                if (all[i].Find("EXP_Print_Bed") != null) return all[i];
        }
        return null;
    }

    /// <summary>
    /// The CRT glass: a renderer whose GameObject is called Monitor, sitting under something ALSO
    /// called Monitor, with a low-poly mesh. The PC case beside it shares the first test and fails the
    /// others - it is called PCKD854n and carries 8779 vertices to the screen sheet's 157.
    /// </summary>
    static Renderer FindCrtSurface(Scene scene)
    {
        Renderer best = null;
        int bestVerts = int.MaxValue;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.gameObject.name.Equals("Monitor", System.StringComparison.OrdinalIgnoreCase)) continue;
                Mesh m = MeshOf(r);
                if (m == null || m.vertexCount < 8 || m.vertexCount > 2000) continue;
                if (m.vertexCount >= bestVerts) continue;
                bestVerts = m.vertexCount;
                best = r;
            }
        }

        if (best == null)
            Debug.LogWarning("[PrinterRigBuilder] No CRT sheet found (a low-poly renderer named " +
                             "'Monitor'). The rig will build without a screen; wire PrinterScreen.surface " +
                             "by hand and re-run 'Rebuild CRT Screen Surface'.");
        return best;
    }

    static Camera FindPlayerCamera(Scene scene)
    {
        Camera fallback = null;
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Camera cam in root.GetComponentsInChildren<Camera>(true))
            {
                if (cam.CompareTag("MainCamera")) return cam;
                if (fallback == null) fallback = cam;
            }
        }
        return fallback;
    }

    static T FindOne<T>(Scene scene) where T : Component
    {
        List<T> found = new List<T>();
        foreach (GameObject root in scene.GetRootGameObjects())
            found.AddRange(root.GetComponentsInChildren<T>(true));

        if (found.Count == 0) return null;
        if (found.Count > 1)
            Debug.LogWarning("[PrinterRigBuilder] " + found.Count + " " + typeof(T).Name +
                             " in the scene; using the first.");
        return found[0];
    }

    static GameObject FindRoot(Scene scene, string name)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
            if (root.name == name) return root;
        return null;
    }

    static Mesh MeshOf(Renderer r)
    {
        SkinnedMeshRenderer smr = r as SkinnedMeshRenderer;
        if (smr != null) return smr.sharedMesh;
        MeshFilter mf = r.GetComponent<MeshFilter>();
        return (mf != null) ? mf.sharedMesh : null;
    }

    // ======================================================================================== filament
    static PrinterFilament BuildFilament(Context ctx)
    {
        PrinterFilament f = ctx.printer.GetComponent<PrinterFilament>();
        if (f == null) f = Undo.AddComponent<PrinterFilament>(ctx.printer.gameObject);

        if (f.channels != null && f.channels.Length > 0) return f;      // never clobber existing stock

        Undo.RecordObject(f, "Seed filament channels");

        // Swatches are taken from the bench props' own materials where they exist, so classification
        // matches exactly rather than approximately. The last channel is the catch-all.
        // The long name and the pictogram are what the CRT's component list shows; the short name is
        // still what recipes are matched on. They are seeded together because a bay with a colour and
        // no identity is exactly the screen this list was built to replace.
        f.channels = new PrinterFilament.Channel[5];
        f.channels[0] = MakeChannel("RED", "Prop_Red", new Color(0.800f, 0.200f, 0.160f),
                                    "BATTERY", PrinterIconKind.Battery);
        f.channels[1] = MakeChannel("GRN", "Prop_Green", new Color(0.240f, 0.620f, 0.320f),
                                    "CPU", PrinterIconKind.Chip);
        f.channels[2] = MakeChannel("BLU", "Prop_Blue", new Color(0.160f, 0.400f, 0.780f),
                                    "SERVO", PrinterIconKind.Motor);
        f.channels[3] = MakeChannel("YEL", "Prop_Yellow", new Color(0.900f, 0.720f, 0.150f),
                                    "COIL", PrinterIconKind.Coil);
        f.channels[4] = MakeChannel("GREY", null, new Color(0.520f, 0.530f, 0.560f),
                                    "FILAMENT", PrinterIconKind.Spool);

        EditorUtility.SetDirty(f);
        return f;
    }

    static PrinterFilament.Channel MakeChannel(string name, string existingMaterial, Color colour,
                                               string label, PrinterIconKind icon)
    {
        PrinterFilament.Channel c = new PrinterFilament.Channel();
        c.name = name;
        c.label = label;
        c.icon = icon;
        c.colour = colour;
        c.grams = 0f;                                                    // the loop starts empty

        // Reuse the prop material where the project already has one, so a printed red cube and a
        // hand-placed red cube are visibly the same plastic.
        Material m = null;
        if (!string.IsNullOrEmpty(existingMaterial))
            m = AssetDatabase.LoadAssetAtPath<Material>("Assets/Project/Materials/" + existingMaterial + ".mat");
        if (m == null)
            m = EnsureMaterial("M_Filament_" + name, "Universal Render Pipeline/Lit", colour, 0f, 0.35f, false);

        c.printMaterial = m;
        return c;
    }

    // ==================================================================================== print anchor
    /// <summary>
    /// A child of the bed, levelled to world up, sitting on the bed's TOP FACE and scaled so its lossy
    /// scale is exactly 1 - which lets the layer generator author the part in real metres. It is a
    /// child of the bed on purpose: this printer is a bed-slinger, and a print has to ride along.
    /// </summary>
    static Transform BuildPrintAnchor(Context ctx)
    {
        if (ctx.bed == null)
        {
            Debug.LogError("[PrinterRigBuilder] No EXP_Print_Bed under the printer.");
            return null;
        }

        // Bed collider: the bed mesh has none, so a finished part with a Rigidbody would fall straight
        // through the machine and land on the bench.
        MeshFilter bedFilter = ctx.bed.GetComponent<MeshFilter>();
        if (bedFilter != null && bedFilter.sharedMesh != null && ctx.bed.GetComponent<Collider>() == null)
        {
            BoxCollider bc = Undo.AddComponent<BoxCollider>(ctx.bed.gameObject);
            Bounds lb = bedFilter.sharedMesh.bounds;
            bc.center = lb.center;
            bc.size = lb.size;
        }

        Transform anchor = ctx.bed.Find("PrintAnchor");
        bool created = false;
        if (anchor == null)
        {
            GameObject go = new GameObject("PrintAnchor");
            Undo.RegisterCreatedObjectUndo(go, "Create print anchor");
            go.transform.SetParent(ctx.bed, false);
            anchor = go.transform;
            created = true;
        }

        if (!created) return anchor;

        Undo.RecordObject(anchor, "Place print anchor");

        // Top face of the bed, in world space, from the mesh rather than from the pivot: this FBX puts
        // every part's pivot down at the machine's base, nowhere near the geometry it names.
        Renderer bedRenderer = ctx.bed.GetComponent<Renderer>();
        Vector3 top = ctx.bed.position;
        if (bedRenderer != null)
        {
            Bounds wb = bedRenderer.bounds;
            top = new Vector3(wb.center.x, wb.max.y, wb.center.z);
        }
        anchor.position = top;

        // Level: the printer root's local +Z is world up, so its local +Y (the bed's shuttle axis) is a
        // clean horizontal to aim the anchor's forward along.
        Vector3 flat = Vector3.ProjectOnPlane(ctx.printer.up, Vector3.up);
        if (flat.sqrMagnitude < 1e-6f) flat = Vector3.forward;
        anchor.rotation = Quaternion.LookRotation(flat.normalized, Vector3.up);

        Vector3 lossy = ctx.bed.lossyScale;
        anchor.localScale = new Vector3(SafeInv(lossy.x), SafeInv(lossy.y), SafeInv(lossy.z));

        return anchor;
    }

    static float SafeInv(float v)
    {
        float a = Mathf.Abs(v);
        return (a > 1e-5f) ? 1f / v : 1f;
    }

    static Transform BuildFinishedPartsRoot()
    {
        Scene scene = SceneManager.GetActiveScene();
        GameObject go = FindRoot(scene, "PrintedParts");
        if (go == null)
        {
            go = new GameObject("PrintedParts");
            Undo.RegisterCreatedObjectUndo(go, "Create printed parts root");
        }
        return go.transform;
    }

    // ========================================================================================= machine
    static Printer3DMachine BuildMachine(Context ctx, PrinterFilament filament,
                                         Transform anchor, Transform finished)
    {
        Printer3DMachine m = ctx.printer.GetComponent<Printer3DMachine>();
        if (m == null) m = Undo.AddComponent<Printer3DMachine>(ctx.printer.gameObject);

        Undo.RecordObject(m, "Wire printer machine");
        m.filament = filament;
        m.gripper = ctx.gripper;
        m.printerRoot = ctx.printer;
        m.printBed = ctx.bed;
        m.xGantry = ctx.gantry;
        m.printHead = ctx.head;
        m.filamentSpools = ctx.spools;
        m.printAnchor = anchor;
        m.finishedPartsParent = finished;

        if (m.fallbackPartMaterial == null)
            m.fallbackPartMaterial = EnsureMaterial("M_Filament_GREY", "Universal Render Pipeline/Lit",
                                                    new Color(0.52f, 0.53f, 0.56f), 0f, 0.35f, false);

        if (m.catalogue == null || m.catalogue.Length == 0)
        {
            // Sized against the gripper: the widest chord of a 48 mm box is 48 mm, and the jaw on this
            // rig takes about 115 mm, so there is room to grow the catalogue without a refit.
            m.catalogue = new PrinterModel[4];
            m.catalogue[0] = MakeModel("CUBE", PrinterShapeKind.Box, 0.048f, 0.048f, 24, 0, 16f);
            m.catalogue[1] = MakeModel("SPHERE", PrinterShapeKind.Sphere, 0.050f, 0.050f, 26, 0, 18f);
            m.catalogue[2] = MakeModel("CYLINDER", PrinterShapeKind.Cylinder, 0.044f, 0.058f, 28, 0, 17f);
            m.catalogue[3] = MakeModel("CONE", PrinterShapeKind.Cone, 0.052f, 0.062f, 30, 0, 19f);
            m.selected = 0;
        }

        EditorUtility.SetDirty(m);
        return m;
    }

    static PrinterModel MakeModel(string name, PrinterShapeKind kind, float w, float h,
                                  int layers, int sides, float seconds)
    {
        PrinterModel e = new PrinterModel();
        e.displayName = name;
        e.kind = kind;
        e.width = w;
        e.height = h;
        e.layers = layers;
        e.sides = sides;
        e.printSeconds = seconds;
        return e;
    }

    // ========================================================================================= console
    static PrinterButton[] BuildConsole(Context ctx, Printer3DMachine machine)
    {
        Scene scene = SceneManager.GetActiveScene();
        GameObject console = FindRoot(scene, "PrinterConsole");
        bool created = false;
        if (console == null)
        {
            console = new GameObject("PrinterConsole");
            Undo.RegisterCreatedObjectUndo(console, "Create printer console");
            created = true;
        }

        Vector3 centre = new Vector3(ConsoleCentre.x, ctx.deskY, ConsoleCentre.z);

        // Aligned with the CRT so the panel looks like it belongs to the computer, then flipped 180 if
        // that would put the "<" key on the player's right. A rectangular panel is symmetric under the
        // flip, so alignment is preserved and only the key order changes.
        float yaw = 0f;
        if (ctx.crt != null) yaw = ctx.crt.transform.eulerAngles.y;
        else if (ctx.playerCamera != null) yaw = ctx.playerCamera.transform.eulerAngles.y;

        Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
        if (ctx.playerCamera != null)
        {
            Vector3 camRight = Vector3.ProjectOnPlane(ctx.playerCamera.transform.right, Vector3.up);
            if (camRight.sqrMagnitude > 1e-6f && Vector3.Dot(rot * Vector3.right, camRight.normalized) < 0f)
                rot = Quaternion.Euler(0f, yaw + 180f, 0f);
        }

        if (created)
        {
            Undo.RecordObject(console.transform, "Place printer console");
            console.transform.SetPositionAndRotation(centre, rot);
        }

        Material panelMat = EnsureMaterial("M_ConsolePanel", "Universal Render Pipeline/Lit",
                                           new Color(0.16f, 0.17f, 0.19f), 0.35f, 0.30f, false);
        Material keyMat = EnsureMaterial("M_ConsoleKey", "Universal Render Pipeline/Lit",
                                         new Color(0.62f, 0.62f, 0.66f), 0.10f, 0.45f, true);
        Material stemMat = EnsureMaterial("M_ConsoleStem", "Universal Render Pipeline/Lit",
                                          new Color(0.28f, 0.29f, 0.32f), 0.55f, 0.40f, false);

        float panelLength = KeySpacing * 2f + KeyWidth + 0.030f;
        MakeBox(console.transform, "Panel",
                new Vector3(0f, PanelThickness * 0.5f, 0f),
                new Vector3(panelLength, PanelThickness, KeyWidth + 0.036f), panelMat, false);

        float capTopLocalY = CapTopAboveKeyRoot(ctx);

        PrinterButton[] keys = new PrinterButton[3];
        keys[0] = MakeKey(console.transform, "Key_Prev", -KeySpacing, PrinterButtonAction.Previous,
                          machine, ctx.gripper, keyMat, stemMat, new Color(0.55f, 0.62f, 0.72f), capTopLocalY);
        keys[1] = MakeKey(console.transform, "Key_Select", 0f, PrinterButtonAction.Select,
                          machine, ctx.gripper, keyMat, stemMat, new Color(0.78f, 0.66f, 0.32f), capTopLocalY);
        keys[2] = MakeKey(console.transform, "Key_Next", KeySpacing, PrinterButtonAction.Next,
                          machine, ctx.gripper, keyMat, stemMat, new Color(0.55f, 0.62f, 0.72f), capTopLocalY);
        return keys;
    }

    /// <summary>
    /// How far above a key's root the cap's top face has to sit for the gripper's fingers to reach it.
    /// The gripper parks the jaw midpoint at hoverClearance above ik.deskHeight and only descends for a
    /// Grabbable, so this is not a style choice - it is the only band in which the key is pressable.
    /// </summary>
    static float CapTopAboveKeyRoot(Context ctx)
    {
        float hover = (ctx.gripper != null) ? ctx.gripper.hoverClearance : 0.142f;
        float placeGap = (ctx.gripper != null) ? ctx.gripper.placeGap : 0.002f;

        // key root world Y = ik.deskHeight + placeGap + PanelThickness
        // wanted cap top   = ik.deskHeight + hover - FingerGap   (just under the fingertips)
        float y = hover - FingerGap - placeGap - PanelThickness;
        return Mathf.Max(KeyHeight, y);
    }

    static PrinterButton MakeKey(Transform parent, string name, float offsetX, PrinterButtonAction action,
                                 Printer3DMachine machine, RobotArmGripper gripper, Material mat,
                                 Material stemMat, Color idle, float capTopLocalY)
    {
        Transform existing = parent.Find(name);
        GameObject go;
        bool created = false;

        if (existing != null) go = existing.gameObject;
        else
        {
            go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Create console key");
            go.transform.SetParent(parent, false);
            created = true;
        }

        if (created)
            go.transform.localPosition = new Vector3(offsetX, PanelThickness, 0f);

        // The cap's PIVOT is its TOP FACE. PrinterButton measures the cap as an oriented box off its
        // renderer, so the pivot no longer carries the sensing plane - but keeping it on the face the
        // finger actually hits makes the travel offset read the same in the inspector as on screen.
        Transform cap = go.transform.Find("Cap");
        if (cap == null)
        {
            GameObject capGo = new GameObject("Cap");
            Undo.RegisterCreatedObjectUndo(capGo, "Create key cap");
            capGo.transform.SetParent(go.transform, false);
            capGo.transform.localPosition = new Vector3(0f, capTopLocalY, 0f);
            cap = capGo.transform;
            MakeBox(cap, "CapMesh", new Vector3(0f, -KeyHeight * 0.5f, 0f),
                    new Vector3(KeyWidth, KeyHeight, KeyWidth), mat, false);
        }

        // The post that holds the cap up in the fingers' path. NOT a child of the cap: it has to stay
        // still while the cap sinks, or the key looks like it is telescoping into the bench.
        FitStem(go.transform, stemMat);

        PrinterButton b = go.GetComponent<PrinterButton>();
        if (b == null) b = Undo.AddComponent<PrinterButton>(go);

        Undo.RecordObject(b, "Configure console key");
        b.machine = machine;
        b.gripper = gripper;
        b.cap = cap;
        b.action = action;
        b.idleColour = idle;
        b.RefreshCapMetrics();
        EditorUtility.SetDirty(b);
        return b;
    }

    /// <summary>
    /// Stretch (or create) the post under a key so it reaches from the panel up to the cap's underside.
    /// The cap is MEASURED rather than assumed, so a cap the user has resized by hand still gets a stem
    /// that meets it.
    /// </summary>
    static void FitStem(Transform key, Material stemMat)
    {
        Transform cap = key.Find("Cap");
        if (cap == null) return;

        float top, bottom;
        if (!MeasureCapSpan(key, cap, out bottom, out top)) return;

        float height = Mathf.Max(0.002f, bottom);          // panel top (local 0) up to the cap underside

        Transform stem = key.Find("Stem");
        if (stem == null)
        {
            GameObject go = MakeBox(key, "Stem", new Vector3(0f, height * 0.5f, 0f),
                                    new Vector3(KeyStemWidth, height, KeyStemWidth), stemMat, false);
            stem = go.transform;
        }
        else
        {
            Undo.RecordObject(stem, "Fit key stem");
            Vector3 sc = stem.localScale;
            stem.localScale = new Vector3(sc.x, height, sc.z);
            stem.localPosition = new Vector3(0f, height * 0.5f, 0f);
            EditorUtility.SetDirty(stem);
        }
    }

    /// <summary>
    /// Local Y of the cap's underside and top face, in the KEY's frame, taken from the cap renderer as
    /// an oriented box. The same support-width resolve PrinterButton uses, so the two always agree.
    /// </summary>
    static bool MeasureCapSpan(Transform key, Transform cap, out float bottom, out float top)
    {
        bottom = 0f;
        top = 0f;

        Renderer r = cap.GetComponentInChildren<Renderer>();
        if (r == null) return false;

        Transform rt = r.transform;
        Bounds lb = r.localBounds;
        Vector3 up = key.up;

        Vector3 ex = rt.TransformVector(new Vector3(lb.extents.x, 0f, 0f));
        Vector3 ey = rt.TransformVector(new Vector3(0f, lb.extents.y, 0f));
        Vector3 ez = rt.TransformVector(new Vector3(0f, 0f, lb.extents.z));
        float halfWorld = Mathf.Abs(Vector3.Dot(ex, up)) + Mathf.Abs(Vector3.Dot(ey, up)) +
                          Mathf.Abs(Vector3.Dot(ez, up));

        Vector3 localUp = key.InverseTransformVector(up);
        float localPerWorld = (localUp.magnitude > 1e-6f) ? localUp.magnitude : 1f;
        float half = halfWorld * localPerWorld;

        float centre = key.InverseTransformPoint(rt.TransformPoint(lb.center)).y;
        bottom = centre - half;
        top = centre + half;
        return true;
    }

    // =========================================================================================== hatch
    static PrinterIntake BuildHatch(Context ctx, PrinterFilament filament)
    {
        Scene scene = SceneManager.GetActiveScene();
        GameObject hatch = FindRoot(scene, "PrinterHatch");
        bool created = false;
        if (hatch == null)
        {
            hatch = new GameObject("PrinterHatch");
            Undo.RegisterCreatedObjectUndo(hatch, "Create printer hatch");
            created = true;
        }

        Vector3 centre = new Vector3(HatchCentre.x, ctx.deskY, HatchCentre.z);

        if (created)
        {
            // Local +Z points AWAY from the arm, so the lid hinges on the far edge and the open flap
            // never stands between the gripper and the tray.
            Vector3 away = centre - ((ctx.ik != null) ? ctx.ik.ShoulderWorld : Vector3.zero);
            away.y = 0f;
            if (away.sqrMagnitude < 1e-6f) away = Vector3.forward;

            Undo.RecordObject(hatch.transform, "Place printer hatch");
            hatch.transform.SetPositionAndRotation(centre,
                Quaternion.LookRotation(away.normalized, Vector3.up));
        }

        Material bodyMat = EnsureMaterial("M_HatchBody", "Universal Render Pipeline/Lit",
                                          new Color(0.14f, 0.15f, 0.17f), 0.55f, 0.35f, false);
        Material lidMat = EnsureMaterial("M_HatchLid", "Universal Render Pipeline/Lit",
                                         new Color(0.34f, 0.36f, 0.40f), 0.60f, 0.45f, false);
        Material floorMat = EnsureMaterial("M_HatchFloor", "Universal Render Pipeline/Lit",
                                           new Color(0.06f, 0.07f, 0.08f), 0.20f, 0.20f, false);

        // Floor sits exactly at the gripper's release height, so a placed prop rests on it instead of
        // dropping the two millimetres to the bench through it.
        MakeBox(hatch.transform, "Floor", new Vector3(0f, HatchFloor * 0.5f, 0f),
                new Vector3(HatchHalfX * 2f, HatchFloor, HatchHalfZ * 2f), floorMat, true);

        float wx = HatchHalfX + HatchWall * 0.5f;
        float wz = HatchHalfZ + HatchWall * 0.5f;
        float wallSpanX = HatchHalfX * 2f + HatchWall * 2f;

        MakeBox(hatch.transform, "Wall_Left", new Vector3(-wx, HatchWallHeight * 0.5f, 0f),
                new Vector3(HatchWall, HatchWallHeight, wz * 2f), bodyMat, true);
        MakeBox(hatch.transform, "Wall_Right", new Vector3(wx, HatchWallHeight * 0.5f, 0f),
                new Vector3(HatchWall, HatchWallHeight, wz * 2f), bodyMat, true);
        MakeBox(hatch.transform, "Wall_Front", new Vector3(0f, HatchWallHeight * 0.5f, -wz),
                new Vector3(wallSpanX, HatchWallHeight, HatchWall), bodyMat, true);
        MakeBox(hatch.transform, "Wall_Back", new Vector3(0f, HatchBackHeight * 0.5f, wz),
                new Vector3(wallSpanX, HatchBackHeight, HatchWall), bodyMat, true);

        Transform hinge = hatch.transform.Find("LidHinge");
        if (hinge == null)
        {
            GameObject hingeGo = new GameObject("LidHinge");
            Undo.RegisterCreatedObjectUndo(hingeGo, "Create hatch lid");
            hingeGo.transform.SetParent(hatch.transform, false);
            hingeGo.transform.localPosition = new Vector3(0f, HatchBackHeight, wz);
            hinge = hingeGo.transform;

            // The flap hangs on the -Z side of the hinge, so a POSITIVE X rotation lifts its free edge
            // up and back over the wall rather than down through the bench.
            float lidDepth = HatchHalfZ * 2f + HatchWall;
            MakeBox(hinge, "Lid", new Vector3(0f, 0.003f, -lidDepth * 0.5f),
                    new Vector3(wallSpanX, 0.006f, lidDepth), lidMat, false);
        }

        PrinterIntake intake = hatch.GetComponent<PrinterIntake>();
        if (intake == null) intake = Undo.AddComponent<PrinterIntake>(hatch);

        Undo.RecordObject(intake, "Configure printer hatch");
        intake.filament = filament;
        intake.gripper = ctx.gripper;
        intake.lidHinge = hinge;
        intake.interiorHalfExtents = new Vector2(HatchHalfX, HatchHalfZ);
        intake.closedAngle = 0f;
        intake.openAngle = 105f;
        EditorUtility.SetDirty(intake);

        return intake;
    }

    // ========================================================================================== screen
    static PrinterScreen BuildScreen(Context ctx, Printer3DMachine machine,
                                     PrinterFilament filament, PrinterIntake intake)
    {
        if (ctx.crt == null) return null;

        Mesh source = MeshOf(ctx.crt);
        if (source == null) return null;

        Transform crt = ctx.crt.transform;
        Vector3 camPos = (ctx.playerCamera != null) ? ctx.playerCamera.transform.position
                                                    : crt.position + Vector3.forward;

        Vector3[] verts = source.vertices;
        Vector3[] norms = source.normals;
        int[] tris = source.triangles;

        // Area-weighted average of every triangle that faces the player: on this CRT that is all 258
        // of them, and the average is the axis the barrel curves around.
        Vector3 acc = Vector3.zero;
        for (int i = 0; i < tris.Length; i += 3)
        {
            Vector3 a = crt.TransformPoint(verts[tris[i]]);
            Vector3 b = crt.TransformPoint(verts[tris[i + 1]]);
            Vector3 c = crt.TransformPoint(verts[tris[i + 2]]);
            Vector3 cr = Vector3.Cross(b - a, c - a);
            Vector3 mid = (a + b + c) / 3f;
            if (Vector3.Dot(cr.normalized, (camPos - mid).normalized) <= 0.25f) continue;
            acc += cr;
        }
        if (acc.sqrMagnitude < 1e-10f)
        {
            Debug.LogError("[PrinterRigBuilder] The CRT sheet has no player-facing triangles; cannot " +
                           "build a screen surface for it.");
            return null;
        }

        Vector3 fwd = acc.normalized;

        // U must run to the PLAYER'S right. cross(worldUp, fwd) points the other way, because a normal
        // aimed at the camera makes the surface's own right the viewer's left, and the text comes out
        // mirrored. cross(fwd, worldUp) is the one that reads correctly.
        Vector3 right = Vector3.Cross(fwd, Vector3.up);
        if (right.sqrMagnitude < 1e-8f) right = Vector3.right;
        right.Normalize();
        Vector3 up = Vector3.Cross(right, fwd).normalized;

        float minU = float.MaxValue, maxU = float.MinValue;
        float minV = float.MaxValue, maxV = float.MinValue;
        Vector3 origin = crt.TransformPoint(verts[0]);
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 p = crt.TransformPoint(verts[i]) - origin;
            float u = Vector3.Dot(p, right);
            float v = Vector3.Dot(p, up);
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        float spanU = Mathf.Max(1e-5f, maxU - minU);
        float spanV = Mathf.Max(1e-5f, maxV - minV);

        // Displacement is expressed in the CRT's own local units, which are 1/40.9 of a metre on this
        // model: the sheet transform carries a scale of 120 under a parent of 0.34.
        Vector3 pushLocal = crt.InverseTransformVector(fwd * ScreenOffsetMetres);

        Vector3[] outVerts = new Vector3[verts.Length];
        Vector3[] outNorms = new Vector3[verts.Length];
        Vector2[] outUvs = new Vector2[verts.Length];

        for (int i = 0; i < verts.Length; i++)
        {
            outVerts[i] = verts[i] + pushLocal;
            outNorms[i] = (norms != null && norms.Length == verts.Length) ? norms[i] : Vector3.up;

            Vector3 p = crt.TransformPoint(verts[i]) - origin;
            float u = (Vector3.Dot(p, right) - minU) / spanU;
            float v = (Vector3.Dot(p, up) - minV) / spanV;

            // Inset so the picture stops just short of the glass edge instead of bleeding onto the
            // bezel curve, where the UV gradient goes non-linear.
            u = Mathf.Lerp(-ScreenInset, 1f + ScreenInset, u);
            v = Mathf.Lerp(-ScreenInset, 1f + ScreenInset, v);
            outUvs[i] = new Vector2(u, v);
        }

        Mesh screenMesh = AssetDatabase.LoadAssetAtPath<Mesh>(ScreenMeshPath);
        bool fresh = (screenMesh == null);
        if (fresh) screenMesh = new Mesh();

        screenMesh.Clear();
        screenMesh.name = "CRT_ScreenSurface";
        screenMesh.vertices = outVerts;
        screenMesh.normals = outNorms;
        screenMesh.uv = outUvs;
        screenMesh.triangles = tris;
        screenMesh.RecalculateBounds();

        if (fresh) AssetDatabase.CreateAsset(screenMesh, ScreenMeshPath);
        else EditorUtility.SetDirty(screenMesh);

        Transform surface = crt.Find("PrinterScreenSurface");
        if (surface == null)
        {
            GameObject go = new GameObject("PrinterScreenSurface");
            Undo.RegisterCreatedObjectUndo(go, "Create printer screen");
            go.transform.SetParent(crt, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            surface = go.transform;
        }

        MeshFilter filter = surface.GetComponent<MeshFilter>();
        if (filter == null) filter = Undo.AddComponent<MeshFilter>(surface.gameObject);
        MeshRenderer renderer = surface.GetComponent<MeshRenderer>();
        if (renderer == null) renderer = Undo.AddComponent<MeshRenderer>(surface.gameObject);

        Undo.RecordObject(filter, "Assign screen mesh");
        filter.sharedMesh = screenMesh;

        Material screenMat = EnsureMaterial("M_PrinterScreen", "Universal Render Pipeline/Unlit",
                                            Color.white, 0f, 0f, false);
        Undo.RecordObject(renderer, "Assign screen material");
        renderer.sharedMaterial = screenMat;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        PrinterScreen screen = surface.GetComponent<PrinterScreen>();
        if (screen == null) screen = Undo.AddComponent<PrinterScreen>(surface.gameObject);

        Undo.RecordObject(screen, "Configure printer screen");
        screen.surface = renderer;
        screen.machine = machine;
        screen.filament = filament;
        screen.intake = intake;
        EditorUtility.SetDirty(screen);

        Debug.Log("[PrinterRigBuilder] CRT surface: " + verts.Length + " verts, face " +
                  (spanU * 1000f).ToString("F0") + " x " + (spanV * 1000f).ToString("F0") +
                  " mm, aspect " + (spanU / spanV).ToString("F3") + ".");
        return screen;
    }

    // ========================================================================================= helpers
    static void EnsureFolders()
    {
        if (!AssetDatabase.IsValidFolder("Assets/Printer")) AssetDatabase.CreateFolder("Assets", "Printer");
        if (!AssetDatabase.IsValidFolder(MatDir)) AssetDatabase.CreateFolder("Assets/Printer", "Materials");
        if (!AssetDatabase.IsValidFolder(MeshDir)) AssetDatabase.CreateFolder("Assets/Printer", "Meshes");
    }

    /// <summary>Load-or-create a material asset. Existing ones are left alone, so hand tuning sticks.</summary>
    static Material EnsureMaterial(string name, string shaderName, Color colour,
                                   float metallic, float smoothness, bool emissive)
    {
        string path = MatDir + "/" + name + ".mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;

        Shader shader = Shader.Find(shaderName);
        if (shader == null)
        {
            Debug.LogError("[PrinterRigBuilder] Shader not found: " + shaderName);
            return null;
        }

        m = new Material(shader);
        m.name = name;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", colour);
        if (m.HasProperty("_Color")) m.SetColor("_Color", colour);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);

        if (emissive)
        {
            // The key caps are tinted through a MaterialPropertyBlock at runtime, and an emission
            // colour set per-renderer does nothing unless the material has the keyword on.
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);
        }

        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    /// <summary>
    /// Find-or-create a box child. CreatePrimitive comes with a BoxCollider whether it is wanted or
    /// not, so the caller says; a collider on decorative geometry would end up in the gripper's
    /// candidate overlap and in the hatch's deposit scan.
    /// </summary>
    static GameObject MakeBox(Transform parent, string name, Vector3 localPos, Vector3 localScale,
                              Material mat, bool wantCollider)
    {
        Transform existing = parent.Find(name);
        if (existing != null) return existing.gameObject;

        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        Undo.RegisterCreatedObjectUndo(go, "Create " + name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale = localScale;

        Collider col = go.GetComponent<Collider>();
        if (col != null && !wantCollider) Object.DestroyImmediate(col);

        Renderer r = go.GetComponent<Renderer>();
        if (r != null && mat != null) r.sharedMaterial = mat;
        return go;
    }
}
