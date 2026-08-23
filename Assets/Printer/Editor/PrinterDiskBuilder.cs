// =====================================================================================================
//  PrinterDiskBuilder.cs
//  Builds the disk drive into the front of the computer under the CRT, and puts a set of blueprint
//  disks on the bench for it. Editor only. Unity 6000.5 / URP.
//
//  IN-PLACE MUTATOR, SAME AS PrinterRigBuilder
//  -------------------------------------------
//  Find-or-create everywhere, nothing destroyed that it did not make, safe to re-run. A drive that has
//  already been placed is repositioned only if it was never moved by hand - see KeepPlacement - because
//  the one thing a builder must never do is undo an afternoon of nudging a slot into line with the
//  texture behind it.
//
//  WHERE THE SLOT GOES, AND WHY IT IS COMPUTED RATHER THAN TYPED
//  -------------------------------------------------------------
//  The computer case is a 65 cm box sitting at 45 degrees to the bench, under a monitor that is itself
//  at 45 degrees, on a table that is axis-aligned. There is no combination of typed coordinates that
//  survives someone dragging the desk. So the face is derived: take the case's own local axes, keep the
//  horizontal ones, and the one pointing most nearly at the player camera is the front. The mechanism
//  then sits behind the upper of the two floppy slots the model already has drawn on that face.
//
//  Nothing is bolted over the artwork. The one thing added to the panel is a LINE under the slot, dark
//  until the arm picks up a disk and green from then on, because the model's own slot is a texture and
//  a texture cannot tell the player that this is where the thing in their hand goes.
//
//  THE DISKS COME OUT OF THE COMPUTER'S OWN FBX
//  --------------------------------------------
//  FD1..FD4 ship inside PC-9801UX.fbx, alongside the case and the monitor that are already in this
//  scene. Building floppies out of primitives would have been quicker and would have looked like
//  primitives. They are lifted out, laid flat, and scaled so the SQUARE - not the diagonal - clears the
//  gripper's jaw; everything else about a disk is inspector data on the prop, not structure.
// =====================================================================================================

using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

static class PrinterDiskBuilder
{
    // ---------------------------------------------------------------- asset locations
    const string MatDir = "Assets/Printer/Materials";

    // ---------------------------------------------------------------- drive geometry (metres)
    // The case model already HAS its two floppy slots painted and modelled, on the right of the front
    // panel and a touch below its middle. These offsets put the mechanism behind the upper one, so a
    // disk goes into the slot that is drawn there rather than into a bezel bolted over the artwork.
    const string CaseNamePrefix = "PC9801";       // the computer under the CRT; a prefix, not a path
    const float SlotAboveCentre = -0.008f;        // down the face from the case's own middle
    const float SlotSideOffset = 0.195f;          // to the player's right along the face
    const float SocketDepth = 0.105f;             // how far inside the case a disk parks

    // The line under the slot. This is the whole "where does a disk go" answer, so it is as wide as the
    // slot and sits just under its lip, where a drive's own activity strip would be.
    const float GlowWidth = 0.118f;
    const float GlowHeight = 0.006f;
    const float GlowDrop = 0.016f;

    // ---------------------------------------------------------------- disk geometry (metres)
    // The disks are the FD1..FD4 models that ship inside the same FBX as the computer and the monitor,
    // scaled so the SQUARE is 80 mm across - because the diagonal is what the gripper has to clear, and
    // 80 mm square measures 113 mm corner to corner against a MaxGraspWidth of about 115 mm. Bigger and
    // the arm refuses the disk from half the approach angles, which reads as the disk being broken.
    const string DiskModelPath = "Assets/Project/Prefabs/pc-9801ux/source/PC-9801UX.fbx";
    static readonly string[] DiskSourceNames = { "FD1", "FD2", "FD3", "FD4" };
    const float DiskSize = 0.080f;
    const float DiskSpacing = 0.105f;

    // Thicker than a real floppy on purpose. RobotArmGripper clamps its grasp height to
    // minGraspClearance - 10 mm above the work plane - so a 3 mm sliver lying on the desk is closed
    // on from above and looks like the arm grabbing air. Ten millimetres puts the pads on the disk.
    const float DiskThickness = 0.010f;
    const float DiskGripLift = 0.005f;

    // ================================================================================== menu commands
    [MenuItem("Tools/3D Printer/Build Disk Drive + Disks", false, 102)]
    static void Build()
    {
        Printer3DMachine machine = Object.FindAnyObjectByType<Printer3DMachine>();
        if (machine == null)
        {
            Debug.LogError("[PrinterDiskBuilder] No Printer3DMachine in the scene. Run Tools > 3D " +
                           "Printer > Build Printer Rig first.");
            return;
        }

        Renderer computer = FindComputer();
        if (computer == null)
        {
            Debug.LogError("[PrinterDiskBuilder] No object whose name starts with '" + CaseNamePrefix +
                           "' found - that is the computer case the drive goes into. Rename the case, " +
                           "or place the drive by hand and wire it to the machine.");
            return;
        }

        RobotArmGripper gripper = Object.FindAnyObjectByType<RobotArmGripper>();
        RobotArmCursorIK ik = Object.FindAnyObjectByType<RobotArmCursorIK>();
        float deskY = (ik != null) ? ik.deskHeight : 0.7583f;

        Vector3 faceCentre, outward, alongFace;
        MeasureFrontFace(computer, out faceCentre, out outward, out alongFace);

        PrinterDiskDrive drive = BuildDrive(machine, gripper, faceCentre, outward, alongFace, deskY);
        BuildDisks(drive, faceCentre, outward, alongFace, deskY);

        Undo.RecordObject(machine, "Wire disk drive");
        machine.diskDrive = drive;
        EditorUtility.SetDirty(machine);

        EditorSceneManager.MarkSceneDirty(machine.gameObject.scene);
        AssetDatabase.SaveAssets();

        Debug.Log("[PrinterDiskBuilder] Drive on the front of " + computer.name + " at " +
                  drive.transform.position.ToString("F3") + ", facing " + outward.ToString("F2") +
                  ". Carry a disk to it with the arm and it will take it.", drive);
    }

    /// <summary>
    /// Throws the drive and the disks away and builds them again from scratch. The ordinary build keeps
    /// whatever is already in the scene - that is what makes it safe to re-run - so this is the way to
    /// take a change to the geometry constants above, or to undo an afternoon of dragging.
    /// </summary>
    [MenuItem("Tools/3D Printer/Rebuild Disk Drive (reset placement)", false, 103)]
    static void Rebuild()
    {
        GameObject drive = GameObject.Find("PrinterDiskDrive");
        if (drive != null) Undo.DestroyObjectImmediate(drive);

        GameObject shelf = GameObject.Find("Disks");
        if (shelf != null) Undo.DestroyObjectImmediate(shelf);

        Build();
    }

    // ===================================================================================== the machine
    static Renderer FindComputer()
    {
        Renderer best = null;
        float bestSize = 0f;

        foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            if (!r.gameObject.name.StartsWith(CaseNamePrefix)) continue;

            float size = r.bounds.size.sqrMagnitude;
            if (size <= bestSize) continue;
            bestSize = size;
            best = r;
        }

        return best;
    }

    /// <summary>
    /// The centre of the case's player-facing side, the outward normal of that side, and the direction
    /// along it that is the player's right. All three come from the case's OWN axes, so a case that is
    /// rotated 45 degrees on the bench - this one is - still gets a slot square to its front panel.
    /// </summary>
    static void MeasureFrontFace(Renderer computer, out Vector3 faceCentre, out Vector3 outward,
                                 out Vector3 alongFace)
    {
        Transform t = computer.transform;

        Mesh mesh = null;
        SkinnedMeshRenderer smr = computer as SkinnedMeshRenderer;
        if (smr != null) mesh = smr.sharedMesh;
        else
        {
            MeshFilter mf = computer.GetComponent<MeshFilter>();
            if (mf != null) mesh = mf.sharedMesh;
        }

        Vector3 localCentre = (mesh != null) ? mesh.bounds.center : Vector3.zero;
        Vector3 localExtents = (mesh != null) ? mesh.bounds.extents : Vector3.one * 0.5f;
        Vector3 worldCentre = t.TransformPoint(localCentre);

        Camera cam = Camera.main;
        Vector3 eye = (cam != null) ? cam.transform.position : worldCentre + Vector3.back * 2f;
        Vector3 toEye = eye - worldCentre;
        toEye.y = 0f;
        if (toEye.sqrMagnitude < 1e-6f) toEye = Vector3.back;
        toEye.Normalize();

        Vector3[] axes = { t.right, -t.right, t.up, -t.up, t.forward, -t.forward };
        int[] axisIndex = { 0, 0, 1, 1, 2, 2 };

        outward = toEye;
        float half = 0.2f;
        float best = -2f;

        for (int i = 0; i < axes.Length; i++)
        {
            Vector3 a = axes[i];
            if (Mathf.Abs(a.y) > 0.5f) continue;             // that one is the top or the bottom

            float d = Vector3.Dot(a.normalized, toEye);
            if (d <= best) continue;

            best = d;
            outward = a.normalized;
            int k = axisIndex[i];
            half = localExtents[k] * Mathf.Abs(t.lossyScale[k]);
        }

        faceCentre = worldCentre + outward * half;
        alongFace = Vector3.Cross(outward, Vector3.up).normalized;   // the player's right along the face
    }

    // ======================================================================================= the drive
    static PrinterDiskDrive BuildDrive(Printer3DMachine machine, RobotArmGripper gripper,
                                       Vector3 faceCentre, Vector3 outward, Vector3 alongFace, float deskY)
    {
        GameObject root = GameObject.Find("PrinterDiskDrive");
        bool fresh = (root == null);
        if (fresh)
        {
            root = new GameObject("PrinterDiskDrive");
            Undo.RegisterCreatedObjectUndo(root, "Create disk drive");
        }

        // Placement is only written on the first build: after that the transform is the user's.
        if (fresh)
        {
            Vector3 pos = faceCentre + Vector3.up * SlotAboveCentre + alongFace * SlotSideOffset;
            root.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(outward, Vector3.up));
            root.transform.localScale = Vector3.one;
        }

        // An earlier revision bolted a bezel and a slot box onto the panel. The model draws both itself,
        // so they are removed on sight rather than left to fight the artwork underneath them.
        DeleteChild(root.transform, "Bezel");
        DeleteChild(root.transform, "Slot");
        DeleteChild(root.transform, "Led");

        Material glowMat = EnsureUnlitMaterial("M_DriveGlow", new Color(0.05f, 0.12f, 0.06f));
        GameObject glow = MakeBox(root.transform, "SlotGlow", new Vector3(0f, -GlowDrop, 0.003f),
                                  new Vector3(GlowWidth, GlowHeight, 0.004f), glowMat, false);

        Transform socket = FindOrCreateChild(root.transform, "Socket",
                                             new Vector3(0f, 0f, -SocketDepth));
        Transform ejectTarget = FindOrCreateChild(root.transform, "EjectTarget", Vector3.zero);
        if (fresh)
        {
            // Straight out of the slot is straight onto the console keys - the SELECT key, specifically.
            // The disk is handed back to open desk beside the computer instead, just short of the row
            // the spare disks live in so an ejected one never lands on top of another.
            Vector3 spot = faceCentre + alongFace * 0.34f + outward * 0.10f;
            spot.y = deskY + 0.010f;
            ejectTarget.position = spot;
            ejectTarget.rotation = Quaternion.LookRotation(outward, Vector3.up);
        }

        PrinterDiskDrive drive = root.GetComponent<PrinterDiskDrive>();
        if (drive == null) drive = Undo.AddComponent<PrinterDiskDrive>(root);

        Undo.RecordObject(drive, "Configure disk drive");
        drive.machine = machine;
        drive.gripper = gripper;
        drive.socket = socket;
        drive.ejectTarget = ejectTarget;
        drive.slotGlow = glow.GetComponent<Renderer>();
        EditorUtility.SetDirty(drive);

        return drive;
    }

    // ======================================================================================== the disks
    static void BuildDisks(PrinterDiskDrive drive, Vector3 faceCentre, Vector3 outward,
                           Vector3 alongFace, float deskY)
    {
        GameObject shelf = GameObject.Find("Disks");
        if (shelf == null)
        {
            shelf = new GameObject("Disks");
            Undo.RegisterCreatedObjectUndo(shelf, "Create disk shelf");
        }

        // A row parallel to the computer's own front, on the open desk immediately to its right - the
        // stretch between the case and the recycling hatch is the only clear span on this bench, and
        // putting them anywhere else means the player has to be told where their disks are.
        Vector3 first = faceCentre + alongFace * 0.45f + outward * 0.03f;
        first.y = deskY + 0.008f;
        Quaternion lie = Quaternion.LookRotation(outward, Vector3.up);

        MakeDisk(shelf.transform, "Disk_Gear", 0, first, lie, "GEAR",
                 "ПРИВОДНАЯ ШЕСТЕРНЯ ДЛЯ ГУСЕНИЦ. НУЖНЫ ДВЕ КАТУШКИ.",
                 GearBlueprint());

        MakeDisk(shelf.transform, "Disk_Bracket", 1, first + alongFace * DiskSpacing, lie, "BRACKET",
                 "УГОЛОК КРЕПЛЕНИЯ ПРИВОДА. НУЖНЫ БАЗА И ПРИВОД, ПО ОДНОЙ ШТУКЕ.",
                 BracketBlueprint());

        MakeDisk(shelf.transform, "Disk_Spacer", 2, first + alongFace * (DiskSpacing * 2f), lie, "SPACER",
                 "ВТУЛКА-ПРОСТАВКА. ДВЕ ЛЮБЫЕ СЕРЫЕ ДЕТАЛИ.",
                 SpacerBlueprint());
    }

    /// <summary>
    /// One disk, built around the FDn model that ships inside the computer's own FBX rather than out of
    /// primitives. Three cubes would have been quicker and would have looked like three cubes; the disks
    /// that belong to this machine are already in the project, and they carry its texture set.
    /// </summary>
    static void MakeDisk(Transform parent, string name, int sourceIndex, Vector3 pos, Quaternion rot,
                         string title, string notes, PrinterModel blueprint)
    {
        Transform existing = parent.Find(name);
        GameObject go;

        if (existing != null)
        {
            go = existing.gameObject;

            // Scale is not a matter of taste here: the gripper refuses anything wider than its jaw, so
            // a disk that has been scaled up by hand is a disk the arm can no longer pick up.
            if (go.transform.localScale != Vector3.one)
            {
                Undo.RecordObject(go.transform, "Normalise disk scale");
                go.transform.localScale = Vector3.one;
                Debug.LogWarning("[PrinterDiskBuilder] " + name + " had a scale of " +
                                 existing.localScale.ToString("F2") + "; reset to 1 so the arm can " +
                                 "still grasp it. Resize the mesh child instead if it needs to change.",
                                 go);
            }
        }
        else
        {
            go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(pos, rot);

            Bounds local = BuildDiskMesh(go.transform, sourceIndex);

            BoxCollider col = go.AddComponent<BoxCollider>();
            col.center = local.center;
            col.size = local.size;

            Rigidbody body = go.AddComponent<Rigidbody>();
            body.mass = 0.06f;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.interpolation = RigidbodyInterpolation.Interpolate;
        }

        Grabbable grab = go.GetComponent<Grabbable>();
        if (grab == null)
        {
            grab = Undo.AddComponent<Grabbable>(go);

            // The jaw midpoint bottoms out at minGraspClearance whatever the prop is, so a flat disk's
            // real centre is below where the pads will be. Offsetting the grip point up to meet them
            // is what this field is for, and it keeps the attach test honest as well.
            grab.gripOffsetLocal = new Vector3(0f, DiskGripLift, 0f);
        }

        PrinterDisk disk = go.GetComponent<PrinterDisk>();
        if (disk == null) disk = Undo.AddComponent<PrinterDisk>(go);

        // Authored content is written ONCE. Re-running the builder must not throw away edits to a
        // blueprint someone has been tuning, which is the entire point of a disk being a scene object.
        if (string.IsNullOrEmpty(disk.notes))
        {
            Undo.RecordObject(disk, "Author disk");
            disk.title = title;
            disk.notes = notes;
            disk.hasBlueprint = true;
            disk.blueprint = blueprint;
            EditorUtility.SetDirty(disk);
        }
    }

    /// <summary>
    /// Lifts one FDn out of the computer's FBX, lays it flat, sizes it to the gripper and centres it on
    /// its parent. Returns the disk's bounds in the parent's local space, for the collider.
    ///
    /// Everything here is measured rather than assumed: which way up the model was authored, how big it
    /// is in the file, where its pivot sits. The FBX is somebody else's export - the one thing that can
    /// be relied on is that a floppy disk is thinnest through its face.
    /// </summary>
    static Bounds BuildDiskMesh(Transform root, int sourceIndex)
    {
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(DiskModelPath);
        if (model == null)
        {
            Debug.LogError("[PrinterDiskBuilder] No model at " + DiskModelPath + " - falling back to a " +
                           "plain slab for " + root.name + ".");
            return FallbackSlab(root);
        }

        GameObject temp = (GameObject)PrefabUtility.InstantiatePrefab(model);
        temp.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        temp.transform.localScale = Vector3.one;

        Transform src = FindDeep(temp.transform, DiskSourceNames[sourceIndex % DiskSourceNames.Length]);
        if (src == null)
        {
            Object.DestroyImmediate(temp);
            Debug.LogError("[PrinterDiskBuilder] " + DiskModelPath + " has no child called " +
                           DiskSourceNames[sourceIndex % DiskSourceNames.Length] + ".");
            return FallbackSlab(root);
        }

        // Take the mesh and its materials off whichever renderer the exporter happened to produce, and
        // rebuild it as a plain static mesh: a floppy disk has no business being skinned.
        Mesh mesh = null;
        Material[] mats = null;
        SkinnedMeshRenderer smr = src.GetComponent<SkinnedMeshRenderer>();
        MeshFilter mf = src.GetComponent<MeshFilter>();
        if (smr != null) { mesh = smr.sharedMesh; mats = smr.sharedMaterials; }
        else if (mf != null)
        {
            mesh = mf.sharedMesh;
            MeshRenderer mr = src.GetComponent<MeshRenderer>();
            if (mr != null) mats = mr.sharedMaterials;
        }

        Quaternion srcRot = src.rotation;
        Vector3 srcScale = src.lossyScale;
        Object.DestroyImmediate(temp);

        if (mesh == null)
        {
            Debug.LogError("[PrinterDiskBuilder] The disk model has no mesh on it.");
            return FallbackSlab(root);
        }

        GameObject child = new GameObject("Mesh");
        Undo.RegisterCreatedObjectUndo(child, "Create disk mesh");
        child.transform.SetParent(root, false);
        child.transform.localRotation = Quaternion.Inverse(root.rotation) * srcRot;
        child.transform.localScale = srcScale;

        child.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = child.AddComponent<MeshRenderer>();
        if (mats != null && mats.Length > 0) renderer.sharedMaterials = mats;

        // Flat side up. The thinnest axis of the thing as it currently stands is the face normal, and
        // that has to be the one pointing at the ceiling.
        Bounds b = renderer.bounds;
        if (b.size.y > b.size.x || b.size.y > b.size.z)
        {
            if (b.size.x <= b.size.z) child.transform.Rotate(0f, 0f, 90f, Space.World);
            else child.transform.Rotate(90f, 0f, 0f, Space.World);
            b = renderer.bounds;
        }

        // Sized so the SQUARE, not the diagonal, is DiskSize - see the note by the constant.
        float span = Mathf.Max(b.size.x, b.size.z);
        if (span > 1e-5f)
        {
            child.transform.localScale *= DiskSize / span;
            b = renderer.bounds;
        }

        // Thicken along whichever of the child's own axes is now pointing at the ceiling. Scaling the
        // ROOT instead would work too, and would be undone the next time the builder normalises the
        // prop's scale - which it does precisely so a hand-scaled disk cannot become ungraspable.
        if (b.size.y > 1e-5f && b.size.y < DiskThickness)
        {
            Vector3 upLocal = child.transform.InverseTransformDirection(Vector3.up);
            int axis = (Mathf.Abs(upLocal.x) >= Mathf.Abs(upLocal.y) &&
                        Mathf.Abs(upLocal.x) >= Mathf.Abs(upLocal.z)) ? 0
                     : (Mathf.Abs(upLocal.y) >= Mathf.Abs(upLocal.z) ? 1 : 2);

            Vector3 s = child.transform.localScale;
            s[axis] *= DiskThickness / b.size.y;
            child.transform.localScale = s;
            b = renderer.bounds;
        }

        // Centre it on the parent, so the pivot is the middle of the disk and the socket, the collider
        // and the gripper all agree about where "the disk" is.
        child.transform.position -= (b.center - root.position);

        Bounds local = new Bounds(Vector3.zero, root.InverseTransformVector(renderer.bounds.size));
        local.size = new Vector3(Mathf.Abs(local.size.x), Mathf.Abs(local.size.y), Mathf.Abs(local.size.z));
        return local;
    }

    static Bounds FallbackSlab(Transform root)
    {
        Material mat = EnsureMaterial("M_DiskShell", new Color(0.15f, 0.15f, 0.17f), 0f, 0.3f, false);
        MakeBox(root, "Mesh", Vector3.zero, new Vector3(DiskSize, 0.010f, DiskSize), mat, false);
        return new Bounds(Vector3.zero, new Vector3(DiskSize, 0.010f, DiskSize));
    }

    static Transform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        foreach (Transform c in root)
        {
            Transform hit = FindDeep(c, name);
            if (hit != null) return hit;
        }
        return null;
    }

    static void DeleteChild(Transform parent, string name)
    {
        Transform t = parent.Find(name);
        if (t != null) Undo.DestroyObjectImmediate(t.gameObject);
    }

    // ==================================================================================== the blueprints
    static PrinterModel GearBlueprint()
    {
        PrinterModel m = new PrinterModel();
        m.displayName = "GEAR";
        m.kind = PrinterShapeKind.Cylinder;
        m.width = 0.058f;
        m.height = 0.018f;
        m.layers = 10;
        m.sides = 16;
        m.printSeconds = 11f;
        m.recipe = new[] { Unit("YEL", 2) };
        return m;
    }

    static PrinterModel BracketBlueprint()
    {
        PrinterModel m = new PrinterModel();
        m.displayName = "BRACKET";
        m.kind = PrinterShapeKind.Box;
        m.width = 0.062f;
        m.height = 0.042f;
        m.layers = 14;
        m.sides = 4;
        m.printSeconds = 14f;
        m.recipe = new[] { Unit("GRN", 1), Unit("RED", 1) };
        return m;
    }

    static PrinterModel SpacerBlueprint()
    {
        PrinterModel m = new PrinterModel();
        m.displayName = "SPACER";
        m.kind = PrinterShapeKind.Cylinder;
        m.width = 0.046f;
        m.height = 0.062f;
        m.layers = 16;
        m.sides = 12;
        m.printSeconds = 10f;
        m.recipe = new[] { Unit("GREY", 2) };
        return m;
    }

    static MaterialUnit Unit(string channel, int units)
    {
        MaterialUnit u = new MaterialUnit();
        u.channelName = channel;
        u.units = units;
        return u;
    }

    // ========================================================================================= helpers
    static Transform FindOrCreateChild(Transform parent, string name, Vector3 localPos)
    {
        Transform t = parent.Find(name);
        if (t != null) return t;

        GameObject go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Create " + name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.identity;
        return go.transform;
    }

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

    /// <summary>An unlit material, for the slot line: it has to read as a lit strip on a dim bench, and
    /// a Lit shader would put the room's lighting between the drive and the thing it is trying to say.</summary>
    static Material EnsureUnlitMaterial(string name, Color colour)
    {
        string path = MatDir + "/" + name + ".mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) return EnsureMaterial(name, colour, 0f, 0.5f, true);

        m = new Material(shader);
        m.name = name;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", colour);
        if (m.HasProperty("_Color")) m.SetColor("_Color", colour);

        if (!AssetDatabase.IsValidFolder(MatDir)) AssetDatabase.CreateFolder("Assets/Printer", "Materials");
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    static Material EnsureMaterial(string name, Color colour, float metallic, float smoothness, bool emissive)
    {
        string path = MatDir + "/" + name + ".mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;

        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null)
        {
            Debug.LogError("[PrinterDiskBuilder] URP/Lit shader not found.");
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
            // The LED is driven through a MaterialPropertyBlock at runtime, and a per-renderer emission
            // colour does nothing at all unless the material itself has the keyword on.
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);
        }

        if (!AssetDatabase.IsValidFolder(MatDir)) AssetDatabase.CreateFolder("Assets/Printer", "Materials");
        AssetDatabase.CreateAsset(m, path);
        return m;
    }
}
