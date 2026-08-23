// =====================================================================================================
//  ItemPrefabBuilder.cs
//  Turns the five raw meshes in Assets/Items into grabbable, storable props, and swaps the four
//  placeholder primitives on the workbench for them.
//  EDITOR ONLY. Unity 6000.5 / URP.
//
//  THE ONE NUMBER THAT MATTERS IS SCALE
//  ------------------------------------
//  The FBXs import at 0.7 - 1.8 METRES across. RobotArmGripper measured its own jaw at build time and
//  reports MaxGraspWidth = 0.1016 m; anything wider is rejected by FindCandidate() before it is ever
//  offered. So an unscaled spool is not "a bit big", it is 18x too big to exist as a prop.
//
//  The cap is on the ORIENTED width, not on the bounding box: Grabbable.WidthAlong projects the box
//  onto the live jaw axis, so a prop yawed 45 deg to the jaw reports its DIAGONAL. Sizing each item so
//  its footprint diagonal - sqrt(x^2 + z^2) - clears 0.1016 is therefore the real test, and it is what
//  the table below is solved for. Sizing to the side length instead would produce props that can be
//  picked up from some angles and not others, which reads as the gripper being broken.
//
//  ONE BOX COLLIDER, NOT A CONVEX MESH PER PART
//  --------------------------------------------
//  These items are 4 - 11 separate meshes each and none of them ship with Read/Write enabled, so a
//  MeshCollider would need the import settings changed on all five. A single fitted box on the root is
//  also what the four placeholder props effectively had, it is what Grabbable measures most accurately
//  (TryGetColliderLocalBounds has an exact path for BoxCollider and only an approximation for meshes),
//  and at 5 - 7 cm the difference is not visible.
//
//  THE PLACEHOLDERS ARE DELETED, NOT HIDDEN
//  ----------------------------------------
//  "Replace" was the ask. Every step is registered with Undo and the scene is in git, so this is
//  recoverable two different ways; leaving four disabled primitives in the hierarchy forever is not
//  cheaper, it is just quieter.
// =====================================================================================================

using UnityEditor;
using UnityEngine;

public static class ItemPrefabBuilder
{
    const string kPrefabDir = "Assets/Items/Prefabs";

    /// <summary>Widest the shipped jaw accepts. Measured, not guessed - see the header.</summary>
    const float kMaxGraspWidth = 0.1016f;

    struct ItemSpec
    {
        public string fbx;          // source model
        public string prefab;       // P_Item_<name>
        public string display;      // shown in the inventory HUD
        public float scale;         // uniform, applied to the prefab root
        public float mass;          // kg

        public ItemSpec(string f, string p, string d, float s, float m)
        {
            fbx = f; prefab = p; display = d; scale = s; mass = m;
        }
    }

    // Scales chosen so the footprint DIAGONAL clears kMaxGraspWidth with margin:
    //   spool 0.068x0.068 -> 0.097   servo 0.036x0.070 -> 0.079   coil 0.063x0.063 -> 0.089
    //   cpu   0.067x0.067 -> 0.095   battery 0.052x0.070 -> 0.087
    static readonly ItemSpec[] kItems =
    {
        new ItemSpec("Assets/Items/1_FilamentSpool.fbx", "P_Item_FilamentSpool", "Filament Spool", 0.038f, 0.20f),
        new ItemSpec("Assets/Items/2_ServoMotor.fbx",    "P_Item_ServoMotor",    "Servo Motor",    0.050f, 0.12f),
        new ItemSpec("Assets/Items/3_CopperCoil.fbx",    "P_Item_CopperCoil",    "Copper Coil",    0.070f, 0.18f),
        new ItemSpec("Assets/Items/4_VintageCPU.fbx",    "P_Item_VintageCPU",    "Vintage CPU",    0.048f, 0.05f),
        new ItemSpec("Assets/Items/5_ToolBattery.fbx",   "P_Item_ToolBattery",   "Tool Battery",   0.058f, 0.22f),
    };

    // Placeholders on the workbench, and which item takes each one's place. The fifth item has no
    // placeholder - it is put inside the counter cabinet instead, which is also the only way to see
    // StorageContainer actually gating something.
    static readonly string[] kPlaceholders = { "Sphere_Green (1)", "Cube_Red", "Cylinder_Blue", "Cube_Yellow" };
    static readonly string[] kReplacements = { "P_Item_CopperCoil", "P_Item_ServoMotor", "P_Item_VintageCPU", "P_Item_ToolBattery" };
    const string kCabinetItem = "P_Item_FilamentSpool";

    // ====================================================================================== prefabs
    [MenuItem("Tools/Lab/Build Item Prefabs", false, 40)]
    public static void BuildPrefabs()
    {
        if (!AssetDatabase.IsValidFolder(kPrefabDir))
            AssetDatabase.CreateFolder("Assets/Items", "Prefabs");

        var log = new System.Text.StringBuilder();
        int made = 0;

        foreach (ItemSpec spec in kItems)
        {
            var src = AssetDatabase.LoadAssetAtPath<GameObject>(spec.fbx);
            if (src == null) { log.AppendLine("  ! missing " + spec.fbx); continue; }

            // NOT unpacked: saving a model-prefab instance produces a VARIANT, which keeps the link to
            // the FBX. Re-exporting a mesh from Blender then updates the item in place instead of
            // silently leaving the prop on the old geometry, which is worth more here than a flat
            // prefab, because these five models are still being iterated on.
            GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(src);

            inst.name = spec.prefab;
            inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            inst.transform.localScale = Vector3.one * spec.scale;

            Bounds local;
            if (!LocalBounds(inst.transform, out local))
            {
                log.AppendLine("  ! no renderers in " + spec.fbx);
                Object.DestroyImmediate(inst);
                continue;
            }

            var box = inst.AddComponent<BoxCollider>();
            box.center = local.center;
            box.size = local.size;

            var rb = inst.AddComponent<Rigidbody>();
            rb.mass = spec.mass;
            rb.linearDamping = 0f;                    // matches the placeholders exactly
            rb.angularDamping = 0.05f;
            rb.useGravity = true;
            rb.isKinematic = false;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            var grab = inst.AddComponent<Grabbable>();
            grab.sleepWhenIdle = true;      // a room full of props is not a room full of solver bodies
            grab.awakeSeconds = 4f;

            var info = inst.AddComponent<InventoryItem>();
            info.displayName = spec.display;
            info.grams = spec.mass * 1000f;

            string path = kPrefabDir + "/" + spec.prefab + ".prefab";
            PrefabUtility.SaveAsPrefabAsset(inst, path);
            Object.DestroyImmediate(inst);
            made++;

            Vector3 world = Vector3.Scale(local.size, Vector3.one * spec.scale);
            float diagonal = Mathf.Sqrt(world.x * world.x + world.z * world.z);
            log.AppendLine(string.Format("  + {0,-22} size={1}  footprintDiagonal={2:0.0000} {3}",
                spec.prefab, world.ToString("F4"), diagonal,
                diagonal <= kMaxGraspWidth ? "OK" : ">>> TOO WIDE FOR THE JAW <<<"));
        }

        AssetDatabase.SaveAssets();
        Debug.Log("[ItemPrefabBuilder] built " + made + " prefab(s) in " + kPrefabDir + "\n" + log);
    }

    // ================================================================================ scene swap
    [MenuItem("Tools/Lab/Replace Placeholder Props With Items", false, 41)]
    public static void ReplaceProps()
    {
        var log = new System.Text.StringBuilder();
        int swapped = 0;

        for (int i = 0; i < kPlaceholders.Length && i < kReplacements.Length; i++)
        {
            GameObject old = FindInScene(kPlaceholders[i]);
            if (old == null) { log.AppendLine("  = " + kPlaceholders[i] + " not in scene, skipped"); continue; }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(kPrefabDir + "/" + kReplacements[i] + ".prefab");
            if (prefab == null) { log.AppendLine("  ! prefab missing: " + kReplacements[i]); continue; }

            // Rest the new prop on whatever the old one was standing on, rather than on its centre:
            // the items are not cubes and their pivots are not at their base.
            Bounds oldB;
            float restY = WorldBounds(old, out oldB) ? oldB.min.y : old.transform.position.y;
            Vector3 where = new Vector3(old.transform.position.x, restY, old.transform.position.z);

            GameObject made = Place(prefab, where, old.transform.parent);
            Undo.DestroyObjectImmediate(old);
            swapped++;

            log.AppendLine(string.Format("  + {0} -> {1} at {2}", kPlaceholders[i], made.name, where.ToString("F3")));
        }

        // The fifth item goes in the counter cabinet, on the shelf floor, behind a closed door.
        var storeGo = FindInScene("CounterCabinet_Storage");
        var spoolPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(kPrefabDir + "/" + kCabinetItem + ".prefab");
        if (storeGo != null && spoolPrefab != null && FindInScene(kCabinetItem) == null)
        {
            var store = storeGo.GetComponent<StorageContainer>();
            Vector3 c = store.InteriorCenterWorld;
            float floorY = c.y - store.interiorSize.y * 0.5f + 0.02f;   // just above the shell floor
            Vector3 where = new Vector3(c.x, floorY, c.z);
            GameObject made = Place(spoolPrefab, where, null);
            log.AppendLine("  + " + made.name + " placed inside the counter cabinet at " + where.ToString("F3"));
            swapped++;
        }

        if (swapped > 0)
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());

        Debug.Log("[ItemPrefabBuilder] " + swapped + " prop(s) swapped\n" + log);
    }

    // ============================================================================== scale enforcement
    /// <summary>
    /// Bring every Grabbable in the scene back inside the jaw. Scaling a prop up in the inspector until
    /// it "looks right" is the natural thing to do and it silently makes the prop unpickable: the claw
    /// rejects anything whose ORIENTED width exceeds kMaxGraspWidth, and it does so inside
    /// FindCandidate with no message. This clamps the scale instead of resetting it, so as much of the
    /// authored size survives as the hardware allows.
    /// </summary>
    [MenuItem("Tools/Lab/Clamp Prop Scale To Jaw", false, 43)]
    public static void ClampPropScale()
    {
        const float kMargin = 0.95f;              // leave a little room rather than sitting on the limit
        var log = new System.Text.StringBuilder();
        int fixedUp = 0;

        foreach (var g in Object.FindObjectsByType<Grabbable>(FindObjectsInactive.Include))
        {
            // Bounds are measured lazily; force a fresh read before judging the prop.
            g.RefreshBounds();

            float worst = WorstYawWidth(g);
            if (worst <= 1e-5f) { log.AppendLine("  = " + g.name + " has no measurable bounds, skipped"); continue; }
            if (worst <= kMaxGraspWidth * kMargin) continue;

            // Only resize props THIS builder made. Anything else that is too wide - the printer's
            // runtime parts, hand-placed set dressing - belongs to someone else and is reported rather
            // than quietly shrunk.
            if (!IsOurItem(g.gameObject))
            {
                log.AppendLine(string.Format("  ! {0,-24} width {1:0.0000} exceeds the jaw and is NOT an item prefab - left alone",
                                             g.name, worst));
                continue;
            }

            float factor = (kMaxGraspWidth * kMargin) / worst;
            Undo.RecordObject(g.transform, "Clamp Prop Scale");
            Vector3 before = g.transform.localScale;
            g.transform.localScale = before * factor;
            EditorUtility.SetDirty(g.transform);

            g.RefreshBounds();
            log.AppendLine(string.Format("  + {0,-24} width {1:0.0000} -> {2:0.0000}   scale {3:0.0000} -> {4:0.0000}",
                g.name, worst, WorstYawWidth(g), before.x, g.transform.localScale.x));
            fixedUp++;
        }

        if (fixedUp > 0)
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());

        Debug.Log("[ItemPrefabBuilder] clamped " + fixedUp + " prop(s) to the " + kMaxGraspWidth
                  + " m jaw\n" + log);
    }

    /// <summary>
    /// Widest the prop can read from any yaw. The claw measures along ITS axis, which the player is
    /// free to approach from, so the diagonal is the number that decides whether a prop is pickable -
    /// not the side length.
    /// </summary>
    /// <summary>Is this scene object an instance of one of the prefabs in kPrefabDir?</summary>
    static bool IsOurItem(GameObject go)
    {
        GameObject src = PrefabUtility.GetCorrespondingObjectFromOriginalSource(go);
        if (src == null) return false;
        string path = AssetDatabase.GetAssetPath(src);
        if (!string.IsNullOrEmpty(path) && path.StartsWith(kPrefabDir)) return true;

        // A variant-of-a-model resolves to the FBX, so fall back to the nearest prefab root's path.
        GameObject root = PrefabUtility.GetNearestPrefabInstanceRoot(go);
        if (root == null) return false;
        string rootPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
        return !string.IsNullOrEmpty(rootPath) && rootPath.StartsWith(kPrefabDir);
    }

    static float WorstYawWidth(Grabbable g)
    {
        float w = 0f;
        for (int i = 0; i < 8; i++)
        {
            float a = i * Mathf.PI / 8f;
            w = Mathf.Max(w, g.WidthAlong(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a))));
        }
        return w;
    }

    [MenuItem("Tools/Lab/Build Items And Replace Props", false, 44)]
    public static void BuildAndReplace()
    {
        BuildPrefabs();
        ReplaceProps();
    }

    // ======================================================================================= helpers
    /// <summary>Instantiate at a pose whose Y is where the prop's LOWEST point should sit.</summary>
    static GameObject Place(GameObject prefab, Vector3 restPoint, Transform parent)
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        Undo.RegisterCreatedObjectUndo(go, "Replace Placeholder Props");
        if (parent != null) go.transform.SetParent(parent, true);

        go.transform.SetPositionAndRotation(restPoint, Quaternion.identity);

        // Now that it is in the world, lift it so its base lands exactly on restPoint.
        Bounds b;
        if (WorldBounds(go, out b))
            go.transform.position += new Vector3(0f, restPoint.y - b.min.y, 0f);

        return go;
    }

    /// <summary>Renderer bounds expressed in a root's LOCAL space, so a collider can be fitted.</summary>
    static bool LocalBounds(Transform root, out Bounds b)
    {
        b = new Bounds();
        bool any = false;
        Matrix4x4 toLocal = root.worldToLocalMatrix;

        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            Bounds lb = r.localBounds;
            Matrix4x4 m = toLocal * r.transform.localToWorldMatrix;
            Vector3 c = lb.center, e = lb.extents;
            for (int k = 0; k < 8; k++)
            {
                Vector3 corner = new Vector3(c.x + ((k & 1) == 0 ? -e.x : e.x),
                                             c.y + ((k & 2) == 0 ? -e.y : e.y),
                                             c.z + ((k & 4) == 0 ? -e.z : e.z));
                Vector3 p = m.MultiplyPoint3x4(corner);
                if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                else b.Encapsulate(p);
            }
        }
        return any;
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
}
