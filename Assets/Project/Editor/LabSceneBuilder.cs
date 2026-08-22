using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds the "inventor's room" diorama from the concept art out of the project's
/// existing FBX models plus primitives / procedural meshes.
/// Room interior spans x[0..7.5] z[0..7.5]; the two solid walls are at z=7.5 and x=7.5,
/// so the isometric camera (looking along +X+Z) sees them on the left and right of frame.
/// </summary>
public static class LabSceneBuilder
{
    const string MatDir = "Assets/Project/Materials/Generated/";
    const string MeshDir = "Assets/Project/Meshes/";
    public const string ScenePath = "Assets/Scenes/Lab.unity";

    const float RW = 7.5f;   // room width / depth
    const float WH = 3.4f;   // wall height
    const float WT = 0.2f;   // wall thickness

    // alcove platform
    const float PX0 = 4.3f, PX1 = RW, PZ0 = 5.3f, PZ1 = RW, PTOP = 1.05f;

    static System.Random rnd;
    static readonly Dictionary<string, Material> matCache = new Dictionary<string, Material>();
    static readonly Dictionary<string, Mesh> meshCache = new Dictionary<string, Mesh>();

    static float R(float a, float b) { return a + (b - a) * (float)rnd.NextDouble(); }

    static Material M(string n)
    {
        if (string.IsNullOrEmpty(n)) return null;
        Material m;
        if (matCache.TryGetValue(n, out m)) return m;
        m = AssetDatabase.LoadAssetAtPath<Material>(MatDir + n + ".mat");
        if (m == null) Debug.LogWarning("missing material " + n);
        matCache[n] = m;
        return m;
    }

    static Mesh MSH(string n)
    {
        Mesh m;
        if (meshCache.TryGetValue(n, out m)) return m;
        m = AssetDatabase.LoadAssetAtPath<Mesh>(MeshDir + n + ".asset");
        meshCache[n] = m;
        return m;
    }

    // ---------------------------------------------------------------- helpers

    static GameObject Empty(string name, Transform parent, Vector3 pos = default(Vector3), float yRot = 0f)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(0f, yRot, 0f);
        return go;
    }

    static GameObject Prim(PrimitiveType t, string name, Transform p, Vector3 pos, Vector3 euler, Vector3 scale, string mat, bool collider)
    {
        var go = GameObject.CreatePrimitive(t);
        go.name = name;
        var c = go.GetComponent<Collider>();
        if (!collider && c != null) Object.DestroyImmediate(c);
        go.transform.SetParent(p, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(euler);
        go.transform.localScale = scale;
        var m = M(mat);
        if (m != null) go.GetComponent<Renderer>().sharedMaterial = m;
        return go;
    }

    /// Cube given its centre and full size.
    static GameObject Box(string name, Transform p, Vector3 center, Vector3 size, string mat, float yRot = 0f, bool col = false)
    {
        return Prim(PrimitiveType.Cube, name, p, center, new Vector3(0f, yRot, 0f), size, mat, col);
    }

    /// Cube given min/max corners (axis aligned).
    static GameObject BoxMM(string name, Transform p, Vector3 min, Vector3 max, string mat, bool col = false)
    {
        return Box(name, p, (min + max) * 0.5f, max - min, mat, 0f, col);
    }

    static GameObject Cyl(string name, Transform p, Vector3 center, float radius, float height, Vector3 euler, string mat)
    {
        return Prim(PrimitiveType.Cylinder, name, p, center, euler, new Vector3(radius * 2f, height * 0.5f, radius * 2f), mat, false);
    }

    static GameObject Sph(string name, Transform p, Vector3 center, float radius, string mat)
    {
        return Prim(PrimitiveType.Sphere, name, p, center, Vector3.zero, Vector3.one * radius * 2f, mat, false);
    }

    /// Unity's Quad primitive has its normal on -Z, so an unrotated quad already faces the
    /// camera side of the z=7.5 wall; yRot 90 turns it to face the room off the x=7.5 wall.
    static GameObject Quad(string name, Transform p, Vector3 pos, Vector2 size, Vector3 euler, string mat)
    {
        return Prim(PrimitiveType.Quad, name, p, pos, euler, new Vector3(size.x, size.y, 1f), mat, false);
    }

    /// Swap materials on an imported model by original material name, so the project's shared
    /// assets stay untouched. pairs = originalName, replacementName, ...
    static void Retint(GameObject go, params string[] pairs)
    {
        if (go == null) return;
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            var mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null) continue;
                for (int k = 0; k + 1 < pairs.Length; k += 2)
                {
                    if (mats[i].name != pairs[k]) continue;
                    var nm = M(pairs[k + 1]);
                    if (nm != null) { mats[i] = nm; changed = true; }
                }
            }
            if (changed) r.sharedMaterials = mats;
        }
    }

    static GameObject MeshObj(string name, Transform p, Vector3 pos, Vector3 euler, Vector3 scale, string meshName, string mat)
    {
        var go = new GameObject(name);
        go.transform.SetParent(p, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(euler);
        go.transform.localScale = scale;
        go.AddComponent<MeshFilter>().sharedMesh = MSH(meshName);
        go.AddComponent<MeshRenderer>().sharedMaterial = M(mat);
        return go;
    }

    static GameObject Model(string assetPath, string name, Transform p, Vector3 pos, float scale, float yRot, float xRot = 0f, float zRot = 0f)
    {
        var src = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
        if (src == null) { Debug.LogWarning("missing model " + assetPath); return null; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(src);
        go.name = name;
        go.transform.SetParent(p, false);
        // Most of these FBXs are Blender exports whose root carries a baked axis-conversion
        // rotation (270 on X). Compose ours on top of it instead of overwriting, or the
        // furniture ends up lying on its side.
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(xRot, yRot, zRot) * src.transform.localRotation;
        go.transform.localScale = Vector3.Scale(src.transform.localScale, Vector3.one * scale);
        return go;
    }

    /// A cable / wire laid out through a list of points, built from cylinder segments.
    static GameObject Cable(string name, Transform p, string mat, float radius, params Vector3[] pts)
    {
        var root = Empty(name, p);
        // Catmull-Rom smoothing so the run reads as a limp wire, not a polyline.
        var smooth = new List<Vector3>();
        for (int i = 0; i < pts.Length - 1; i++)
        {
            Vector3 p0 = pts[Mathf.Max(0, i - 1)], p1 = pts[i], p2 = pts[i + 1], p3 = pts[Mathf.Min(pts.Length - 1, i + 2)];
            int steps = 6;
            for (int s = 0; s < steps; s++)
            {
                float t = s / (float)steps;
                float t2 = t * t, t3 = t2 * t;
                smooth.Add(0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3));
            }
        }
        smooth.Add(pts[pts.Length - 1]);

        for (int i = 0; i < smooth.Count - 1; i++)
        {
            Vector3 a = smooth[i], b = smooth[i + 1];
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 1e-4f) continue;
            var go = Cyl("seg" + i, root.transform, (a + b) * 0.5f, radius, len * 1.05f, Vector3.zero, mat);
            go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, d.normalized);
        }
        return root;
    }

    /// Thin sheet of paper lying flat on a surface.
    static GameObject Sheet(string name, Transform p, Vector3 pos, Vector2 size, float yRot, string mat)
    {
        return Quad(name, p, pos, size, new Vector3(90f, yRot, 0f), mat);
    }

    // ---------------------------------------------------------------- build

    [MenuItem("Tools/Build Lab Scene")]
    public static void Build()
    {
        rnd = new System.Random(20260822);
        matCache.Clear();
        meshCache.Clear();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var root = new GameObject("Lab").transform;

        BuildRoom(root);
        BuildAlcove(root);
        BuildKitchen(root);
        BuildWallDecor(root);
        BuildWorkshop(root);
        BuildRightSide(root);
        BuildForeground(root);
        BuildClutter(root);
        BuildLighting(root);
        BuildCamera(root);

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.30f, 0.32f, 0.38f);
        RenderSettings.ambientEquatorColor = new Color(0.24f, 0.23f, 0.24f);
        RenderSettings.ambientGroundColor = new Color(0.13f, 0.12f, 0.11f);
        RenderSettings.fog = false;

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log("Lab scene built: " + ScenePath);
    }

    // ---------------------------------------------------------------- room shell

    static void BuildRoom(Transform parent)
    {
        var g = Empty("Room", parent).transform;

        BoxMM("Floor", g, new Vector3(0f, -0.2f, 0f), new Vector3(RW, 0f, RW), "M_Floor", true);

        // brick shells
        BoxMM("Wall_Left_Brick", g, new Vector3(-WT, 0f, RW), new Vector3(RW + WT, WH, RW + WT), "M_Brick", true);
        BoxMM("Wall_Right_Brick", g, new Vector3(RW, 0f, -WT), new Vector3(RW + WT, WH, RW), "M_Brick", true);

        // wood panelling: full height of the right wall up to 2.5, and the alcove end of the left wall
        BoxMM("Panel_Right", g, new Vector3(RW - 0.04f, 0f, -WT), new Vector3(RW, 2.5f, RW), "M_WoodWallS");
        BoxMM("Panel_Right_Cap", g, new Vector3(RW - 0.08f, 2.5f, -WT), new Vector3(RW, 2.6f, RW), "M_WoodTrim");
        BoxMM("Panel_Alcove", g, new Vector3(PX0 - 0.15f, 0f, RW - 0.04f), new Vector3(RW, 2.45f, RW), "M_WoodWallS");
        BoxMM("Panel_Alcove_Cap", g, new Vector3(PX0 - 0.15f, 2.45f, RW - 0.08f), new Vector3(RW, 2.55f, RW), "M_WoodTrim");

        // skirting
        BoxMM("Skirt_Left", g, new Vector3(0f, 0f, RW - 0.06f), new Vector3(PX0 - 0.15f, 0.16f, RW), "M_DarkWood");
        BoxMM("Skirt_Right", g, new Vector3(RW - 0.06f, 0f, 0f), new Vector3(RW, 0.16f, PZ0), "M_DarkWood");

        // chair rail breaking up the tall panelled right wall
        BoxMM("Rail_Right", g, new Vector3(RW - 0.09f, 1.02f, -WT), new Vector3(RW, 1.09f, PZ0), "M_WoodTrim");
        BoxMM("Rail_Right_Up", g, new Vector3(RW - 0.09f, 1.74f, PZ0), new Vector3(RW, 1.81f, RW), "M_WoodTrim");
        BoxMM("Rail_Alcove", g, new Vector3(PX0 - 0.15f, 1.74f, RW - 0.09f), new Vector3(RW, 1.81f, RW), "M_WoodTrim");
    }

    // ---------------------------------------------------------------- alcove: platform, niche, steps, bed

    static void BuildAlcove(Transform parent)
    {
        var g = Empty("Alcove", parent).transform;

        // platform mass, hollowed at the front to leave a niche  (opening x 4.5..6.3, y 0..0.85)
        BoxMM("Plat_Back", g, new Vector3(PX0, 0f, 5.95f), new Vector3(PX1, PTOP - 0.06f, PZ1), "M_DarkWood", true);
        BoxMM("Plat_Pillar_L", g, new Vector3(PX0, 0f, PZ0), new Vector3(4.52f, PTOP - 0.06f, 5.95f), "M_DarkWood", true);
        BoxMM("Plat_Pillar_R", g, new Vector3(6.3f, 0f, PZ0), new Vector3(PX1, PTOP - 0.06f, 5.95f), "M_DarkWood", true);
        BoxMM("Plat_Lintel", g, new Vector3(4.52f, 0.85f, PZ0), new Vector3(6.3f, PTOP - 0.06f, 5.95f), "M_DarkWood", true);
        BoxMM("Plat_Deck", g, new Vector3(PX0 - 0.06f, PTOP - 0.06f, PZ0 - 0.06f), new Vector3(PX1, PTOP, PZ1), "M_WoodLight", true);
        BoxMM("Plat_Nosing", g, new Vector3(PX0 - 0.08f, PTOP - 0.1f, PZ0 - 0.08f), new Vector3(PX1, PTOP - 0.055f, PZ0 - 0.02f), "M_WoodTrim");

        // niche interior: a desk pushed into the dark recess
        BoxMM("Niche_Back", g, new Vector3(4.52f, 0f, 5.88f), new Vector3(6.3f, 0.85f, 5.95f), "M_DarkWood");
        var desk = Empty("Niche_Desk", g, new Vector3(5.45f, 0f, 5.6f), 0f).transform;
        BoxMM("Top", desk, new Vector3(-0.72f, 0.6f, -0.28f), new Vector3(0.72f, 0.66f, 0.28f), "M_WoodTrim");
        BoxMM("Leg_L", desk, new Vector3(-0.7f, 0f, -0.26f), new Vector3(-0.62f, 0.6f, 0.26f), "M_DarkWood");
        BoxMM("Leg_R", desk, new Vector3(0.62f, 0f, -0.26f), new Vector3(0.7f, 0.6f, 0.26f), "M_DarkWood");
        Sheet("Paper", desk, new Vector3(0.1f, 0.662f, 0.02f), new Vector2(0.34f, 0.24f), 12f, "M_Blueprint");

        // steps down from the platform toward the camera
        var st = Empty("Steps", g).transform;
        for (int i = 0; i < 4; i++)
        {
            float top = PTOP - (i + 1) * 0.21f;
            float z1 = PZ0 - i * 0.30f;
            float z0 = z1 - 0.30f;
            BoxMM("Step" + i, st, new Vector3(6.42f, 0f, z0), new Vector3(7.42f, top, z1), "M_WoodTrim", true);
            BoxMM("Step" + i + "_Nose", st, new Vector3(6.40f, top - 0.05f, z0 - 0.035f), new Vector3(7.42f, top, z1), "M_WoodLight");
        }

        // bed against the corner, pulled forward so the deck doesn't read as an empty slab
        var bed = Empty("Bed", g).transform;
        BoxMM("Frame", bed, new Vector3(5.28f, PTOP, 6.15f), new Vector3(7.18f, PTOP + 0.2f, 7.20f), "M_WoodTrim");
        BoxMM("Head", bed, new Vector3(5.16f, PTOP, 6.15f), new Vector3(5.28f, PTOP + 0.58f, 7.20f), "M_WoodTrim");
        BoxMM("Mattress", bed, new Vector3(5.28f, PTOP + 0.2f, 6.18f), new Vector3(7.18f, PTOP + 0.42f, 7.18f), "M_Fabric");
        BoxMM("Blanket", bed, new Vector3(5.85f, PTOP + 0.4f, 6.14f), new Vector3(7.21f, PTOP + 0.5f, 7.22f), "M_BedGreen");
        BoxMM("Blanket_Fold", bed, new Vector3(5.85f, PTOP + 0.4f, 6.14f), new Vector3(6.01f, PTOP + 0.56f, 7.22f), "M_BedGreen");
        Box("Pillow_A", bed, new Vector3(5.55f, PTOP + 0.49f, 6.50f), new Vector3(0.46f, 0.14f, 0.60f), "M_White", -6f);
        Box("Pillow_B", bed, new Vector3(5.58f, PTOP + 0.52f, 6.90f), new Vector3(0.44f, 0.13f, 0.56f), "M_White", 7f);

        // clutter on the deck in front of the bed
        var deck = Empty("Deck_Props", g).transform;
        Model("Assets/Project/Furniture/Yashik_01.fbx", "Deck_Crate", deck, new Vector3(4.78f, PTOP, 5.75f), 0.52f, -18f);
        BoxMM("Deck_Book_A", deck, new Vector3(6.40f, PTOP, 5.62f), new Vector3(6.72f, PTOP + 0.05f, 5.86f), "M_SofaRed");
        BoxMM("Deck_Book_B", deck, new Vector3(6.43f, PTOP + 0.05f, 5.65f), new Vector3(6.75f, PTOP + 0.09f, 5.89f), "M_Teal");
        Sheet("Deck_Paper", deck, new Vector3(5.55f, PTOP + 0.004f, 5.72f), new Vector2(0.36f, 0.26f), 27f, "M_Blueprint");
        Mug(deck, new Vector3(6.98f, PTOP, 5.70f), "M_White");
    }

    // ---------------------------------------------------------------- kitchen run on the brick wall

    static void BuildKitchen(Transform parent)
    {
        var g = Empty("Kitchen", parent).transform;

        // the fridge mesh is only the carcass -- its two doors ship as separate meshes,
        // authored centred on the origin, so they have to be pushed out to the front face.
        const float fs = 0.62f;
        var fridgePos = new Vector3(0.88f, 0f, 7.02f);
        Model("Assets/Project/Appliances/Holodilnik.fbx", "Fridge", g, fridgePos, fs, 0f);
        Model("Assets/Project/Appliances/Holodilnik_Dverca_01.fbx", "Fridge_Door_Lower", g,
              fridgePos + new Vector3(0f, 0.06f * fs, -0.52f * fs), fs, 0f);
        Model("Assets/Project/Appliances/Holodilnik_Dverca_02.fbx", "Fridge_Door_Upper", g,
              fridgePos + new Vector3(0f, 2.00f * fs, -0.52f * fs), fs, 0f);

        const float counterTop = 1.90f * 0.47f;   // 0.893
        Model("Assets/Project/Furniture/Stoleshnica.fbx", "Counter", g, new Vector3(3.0f, 0f, 7.2f), 0.47f, 0f);

        // sink dropped into the left end of the counter
        var sink = Empty("Sink", g, new Vector3(2.42f, 0f, 7.17f)).transform;
        BoxMM("Basin", sink, new Vector3(-0.26f, counterTop - 0.11f, -0.18f), new Vector3(0.26f, counterTop - 0.005f, 0.18f), "M_Steel");
        BoxMM("Rim", sink, new Vector3(-0.29f, counterTop - 0.01f, -0.21f), new Vector3(0.29f, counterTop + 0.012f, 0.21f), "M_Steel");
        Cyl("Faucet_Post", sink, new Vector3(0f, counterTop + 0.10f, 0.185f), 0.017f, 0.20f, Vector3.zero, "M_Steel");
        Cyl("Faucet_Arm", sink, new Vector3(0f, counterTop + 0.19f, 0.10f), 0.016f, 0.20f, new Vector3(90f, 0f, 0f), "M_Steel");

        Model("Assets/Project/Appliances/Plitka.fbx", "Hotplate", g, new Vector3(3.62f, counterTop, 7.16f), 0.58f, 0f);
        Sheet("Counter_Blueprint", g, new Vector3(3.12f, counterTop + 0.014f, 6.99f), new Vector2(0.40f, 0.29f), 8f, "M_Blueprint");
        Mug(g, new Vector3(2.86f, counterTop + 0.012f, 7.30f), "M_White");

        var shelves = Model("Assets/Project/Furniture/PolkiNastennye.fbx", "WallShelves", g, new Vector3(2.95f, 1.34f, 7.36f), 0.62f, 0f);
        Retint(shelves, "M_PolkiNastennye", "M_ShelfWood");

        // long strip light high on the brick wall
        var lamp = Empty("StripLight", g, new Vector3(1.75f, 2.92f, 7.30f)).transform;
        BoxMM("Body", lamp, new Vector3(-0.70f, 0f, -0.09f), new Vector3(0.70f, 0.13f, 0.09f), "M_MetalDark");
        BoxMM("Tube", lamp, new Vector3(-0.64f, -0.05f, -0.06f), new Vector3(0.64f, 0f, 0.06f), "M_TubeCold");
    }

    // ---------------------------------------------------------------- chalkboards, posters, blueprints

    static void BuildWallDecor(Transform parent)
    {
        var g = Empty("WallDecor", parent).transform;

        // ---- left (brick) wall: an unrotated quad already faces -Z, into the room
        Chalkboard("Board_A", g, new Vector3(0.78f, 2.42f, RW - 0.03f), new Vector2(1.52f, 1.08f), 0f);
        Chalkboard("Board_B", g, new Vector3(2.30f, 2.32f, RW - 0.03f), new Vector2(1.24f, 0.92f), 0f);
        Quad("Sheet_L1", g, new Vector3(3.34f, 2.62f, RW - 0.03f), new Vector2(0.58f, 0.78f), new Vector3(0f, 0f, 0f), "M_Blueprint");
        Quad("Sheet_L2", g, new Vector3(3.98f, 2.48f, RW - 0.03f), new Vector2(0.52f, 0.72f), new Vector3(0f, 0f, -2f), "M_Paper");
        Quad("Sheet_L3", g, new Vector3(3.40f, 1.74f, RW - 0.03f), new Vector2(0.46f, 0.62f), new Vector3(0f, 0f, 3f), "M_Paper");

        // ---- alcove panelling above the bed
        Quad("Sheet_A1", g, new Vector3(4.85f, 2.08f, RW - 0.05f), new Vector2(0.50f, 0.68f), new Vector3(0f, 0f, 1.5f), "M_Paper");
        Quad("Sheet_A2", g, new Vector3(5.50f, 2.22f, RW - 0.05f), new Vector2(0.56f, 0.76f), new Vector3(0f, 0f, 0f), "M_Blueprint");
        Quad("Sheet_A3", g, new Vector3(6.16f, 2.09f, RW - 0.05f), new Vector2(0.50f, 0.68f), new Vector3(0f, 0f, -2f), "M_Paper");
        Quad("Sheet_A4", g, new Vector3(6.82f, 2.24f, RW - 0.05f), new Vector2(0.54f, 0.74f), new Vector3(0f, 0f, 1f), "M_Blueprint");

        // ---- right (wood) wall: yRot 90 turns the quad's -Z normal to -X
        Chalkboard("Board_C", g, new Vector3(RW - 0.05f, 2.46f, 6.35f), new Vector2(1.55f, 1.12f), 90f);
        Quad("Sheet_R1", g, new Vector3(RW - 0.05f, 2.06f, 5.32f), new Vector2(0.54f, 0.74f), new Vector3(0f, 90f, 1f), "M_Blueprint");
        Quad("Sheet_R2", g, new Vector3(RW - 0.05f, 2.30f, 4.60f), new Vector2(0.58f, 0.78f), new Vector3(0f, 90f, -1.5f), "M_Paper");
        Quad("Sheet_R3", g, new Vector3(RW - 0.05f, 1.62f, 4.58f), new Vector2(0.46f, 0.62f), new Vector3(0f, 90f, 2f), "M_Blueprint");
        Quad("Sheet_R4", g, new Vector3(RW - 0.05f, 2.26f, 3.66f), new Vector2(0.60f, 0.80f), new Vector3(0f, 90f, 0f), "M_Blueprint");
        Quad("Sheet_R5", g, new Vector3(RW - 0.05f, 2.16f, 2.82f), new Vector2(0.52f, 0.72f), new Vector3(0f, 90f, 1.5f), "M_Paper");
        Quad("Sheet_R6", g, new Vector3(RW - 0.05f, 2.34f, 1.92f), new Vector2(0.56f, 0.76f), new Vector3(0f, 90f, -1f), "M_Blueprint");
        Quad("Sheet_R7", g, new Vector3(RW - 0.05f, 1.55f, 1.90f), new Vector2(0.46f, 0.62f), new Vector3(0f, 90f, 2.5f), "M_Paper");
    }

    static void Chalkboard(string name, Transform p, Vector3 pos, Vector2 size, float yRot)
    {
        // The face quad is left unrotated so the chalk writing isn't mirrored, which means the
        // group is turned so the quad's own -Z normal points into the room. The frame therefore
        // sits behind at +Z and the chalk tray in front at -Z.
        var g = Empty(name, p, pos, yRot).transform;
        Box("Frame", g, new Vector3(0f, 0f, 0.035f), new Vector3(size.x + 0.10f, size.y + 0.10f, 0.06f), "M_WoodTrim");
        Quad("Face", g, Vector3.zero, size, Vector3.zero, "M_Chalkboard");
        Box("Tray", g, new Vector3(0f, -size.y * 0.5f - 0.055f, -0.03f), new Vector3(size.x + 0.10f, 0.035f, 0.10f), "M_WoodTrim");
    }

    // ---------------------------------------------------------------- centre workbench, robot arm, scientist

    static void BuildWorkshop(Transform parent)
    {
        var g = Empty("Workshop", parent).transform;

        const float tableScale = 1.40f;
        const float tableTop = 0.58f * tableScale;   // 0.812
        var tablePos = new Vector3(2.95f, 0f, 3.45f);
        const float tableRot = 18f;

        Retint(Model("Assets/Project/Furniture/Stol.fbx", "WorkTable", g, tablePos, tableScale, tableRot),
               "M_Stol", "M_TableWood");

        // everything on the table lives in table space: local x = length (+-0.9), z = depth (+-0.42)
        var t = Empty("WorkTable_Props", g, tablePos, tableRot).transform;

        Sheet("Blueprint_Big", t, new Vector3(-0.12f, tableTop + 0.002f, 0.02f), new Vector2(0.78f, 0.56f), 4f, "M_Blueprint");
        Sheet("Blueprint_Small", t, new Vector3(0.52f, tableTop + 0.004f, 0.24f), new Vector2(0.36f, 0.26f), -22f, "M_Blueprint");
        BoxMM("Circuit", t, new Vector3(0.44f, tableTop, -0.10f), new Vector3(0.68f, tableTop + 0.014f, 0.08f), "M_Green");
        for (int i = 0; i < 8; i++)
            BoxMM("Chip" + i, t, new Vector3(0.47f + (i % 4) * 0.05f, tableTop + 0.014f, -0.07f + (i / 4) * 0.08f),
                  new Vector3(0.50f + (i % 4) * 0.05f, tableTop + 0.024f, -0.03f + (i / 4) * 0.08f), "M_MetalDark");

        // small lathe / press in the middle of the bench
        var mach = Empty("Machine", t, new Vector3(0.02f, tableTop, -0.02f), -8f).transform;
        BoxMM("Base", mach, new Vector3(-0.24f, 0f, -0.13f), new Vector3(0.24f, 0.05f, 0.13f), "M_MetalDark");
        BoxMM("Riser_L", mach, new Vector3(-0.22f, 0.05f, -0.09f), new Vector3(-0.10f, 0.20f, 0.09f), "M_Metal");
        BoxMM("Riser_R", mach, new Vector3(0.10f, 0.05f, -0.09f), new Vector3(0.22f, 0.20f, 0.09f), "M_Metal");
        Cyl("Spindle", mach, new Vector3(0f, 0.17f, 0f), 0.055f, 0.40f, new Vector3(0f, 0f, 90f), "M_Steel");
        Cyl("Collar_L", mach, new Vector3(-0.13f, 0.17f, 0f), 0.075f, 0.05f, new Vector3(0f, 0f, 90f), "M_MetalDark");
        Cyl("Collar_R", mach, new Vector3(0.13f, 0.17f, 0f), 0.075f, 0.05f, new Vector3(0f, 0f, 90f), "M_MetalDark");
        Cyl("Crank_Arm", mach, new Vector3(0.26f, 0.17f, 0f), 0.014f, 0.14f, new Vector3(0f, 0f, 90f), "M_Steel");
        Cyl("Crank_Handle", mach, new Vector3(0.33f, 0.10f, 0f), 0.016f, 0.13f, Vector3.zero, "M_Steel");
        MeshObj("Drive_Gear", mach, new Vector3(-0.20f, 0.17f, 0f), new Vector3(0f, 90f, 0f), Vector3.one * 0.22f, "Gear_A", "M_Metal");

        // gears on the bench
        GearFlat(t, new Vector3(-0.80f, tableTop, 0.10f), 0.30f, "Gear_A", "M_Metal", 12f);
        GearFlat(t, new Vector3(-0.62f, tableTop, -0.16f), 0.24f, "Gear_C", "M_Rust", -30f);
        GearFlat(t, new Vector3(-0.36f, tableTop, -0.26f), 0.20f, "Gear_B", "M_Metal", 5f);
        MeshObj("Gear_Standing", t, new Vector3(-0.52f, tableTop + 0.14f, 0.28f), new Vector3(0f, 14f, 0f), Vector3.one * 0.28f, "Gear_A", "M_Rust");
        GearFlat(t, new Vector3(0.78f, tableTop, -0.22f), 0.22f, "Gear_C", "M_Metal", 42f);

        // mugs
        Mug(t, new Vector3(-0.86f, tableTop, -0.30f), "M_White");
        Mug(t, new Vector3(-0.70f, tableTop, 0.32f), "M_White");

        // hand tools
        Screwdriver(t, new Vector3(0.30f, tableTop + 0.012f, 0.30f), 74f, "M_CableRed");
        Screwdriver(t, new Vector3(0.22f, tableTop + 0.012f, -0.30f), 25f, "M_Orange");
        Pliers(t, new Vector3(0.66f, tableTop + 0.012f, 0.06f), -48f);
        Wrench(t, new Vector3(-0.06f, tableTop + 0.012f, 0.30f), 96f);

        Retint(Model("Assets/Project/Props/Cartridge.fbx", "Cartridge", t, new Vector3(0.80f, tableTop + 0.005f, 0.22f), 0.9f, 34f),
               "M_Cartridge", "M_Plastic");

        // ---- robot arm on its own plinth behind the bench
        var plinth = Empty("ArmPlinth", g, new Vector3(1.45f, 0f, 4.72f), 24f).transform;
        BoxMM("Body", plinth, new Vector3(-0.38f, 0f, -0.31f), new Vector3(0.38f, 0.58f, 0.31f), "M_MetalDark");
        BoxMM("Cap", plinth, new Vector3(-0.42f, 0.58f, -0.35f), new Vector3(0.42f, 0.64f, 0.35f), "M_Metal");
        BoxMM("Foot", plinth, new Vector3(-0.42f, 0f, -0.35f), new Vector3(0.42f, 0.05f, 0.35f), "M_Metal");
        Model("Assets/Project/Prefabs/RobotArm/RobotArm.fbx", "RobotArm", g, new Vector3(1.45f, 0.64f, 4.72f), 0.30f, 24f);

        // ---- scientist, facing the bench
        var sci = Model("Assets/Project/Characters/scientist.fbx", "Scientist", g, new Vector3(4.30f, -0.04f, 2.92f), 0.278f, -64f);
        Retint(sci, "Sci_Bdy_Dirty_D", "M_Coat", "Base_M_D.002", "M_Skin", "base_mouth.002", "M_SofaRed");
    }

    static void GearFlat(Transform p, Vector3 pos, float size, string mesh, string mat, float spin)
    {
        MeshObj("Gear", p, pos + new Vector3(0f, size * 0.06f, 0f), new Vector3(90f, spin, 0f), Vector3.one * size, mesh, mat);
    }

    static void Mug(Transform p, Vector3 basePos, string mat)
    {
        var g = Empty("Mug", p, basePos).transform;
        Cyl("Body", g, new Vector3(0f, 0.048f, 0f), 0.043f, 0.096f, Vector3.zero, mat);
        Box("Handle", g, new Vector3(0.055f, 0.055f, 0f), new Vector3(0.028f, 0.045f, 0.012f), mat);
    }

    static void Screwdriver(Transform p, Vector3 pos, float yRot, string handleMat)
    {
        var g = Empty("Screwdriver", p, pos, yRot).transform;
        Cyl("Handle", g, new Vector3(-0.05f, 0f, 0f), 0.017f, 0.10f, new Vector3(0f, 0f, 90f), handleMat);
        Cyl("Shaft", g, new Vector3(0.07f, 0f, 0f), 0.006f, 0.15f, new Vector3(0f, 0f, 90f), "M_Steel");
    }

    static void Pliers(Transform p, Vector3 pos, float yRot)
    {
        var g = Empty("Pliers", p, pos, yRot).transform;
        Box("Jaw", g, new Vector3(0.07f, 0f, 0f), new Vector3(0.10f, 0.016f, 0.025f), "M_Steel");
        Box("Grip_A", g, new Vector3(-0.05f, 0f, 0.018f), new Vector3(0.14f, 0.014f, 0.020f), "M_CableRed", 8f);
        Box("Grip_B", g, new Vector3(-0.05f, 0f, -0.018f), new Vector3(0.14f, 0.014f, 0.020f), "M_CableRed", -8f);
        Cyl("Pivot", g, new Vector3(0.015f, 0f, 0f), 0.011f, 0.03f, Vector3.zero, "M_MetalDark");
    }

    static void Wrench(Transform p, Vector3 pos, float yRot)
    {
        var g = Empty("Wrench", p, pos, yRot).transform;
        Box("Shaft", g, new Vector3(0f, 0f, 0f), new Vector3(0.17f, 0.010f, 0.020f), "M_Metal");
        Box("Head_A", g, new Vector3(0.095f, 0f, 0f), new Vector3(0.035f, 0.011f, 0.042f), "M_Metal");
        Box("Head_B", g, new Vector3(-0.095f, 0f, 0f), new Vector3(0.030f, 0.011f, 0.036f), "M_Metal", 30f);
    }

    // ---------------------------------------------------------------- right hand side of the room

    static void BuildRightSide(Transform parent)
    {
        var g = Empty("RightSide", parent).transform;

        // wall shelf with a tool tray, just past the steps
        var shelf = Empty("WallShelf", g, new Vector3(RW - 0.20f, 1.18f, 4.70f), -90f).transform;
        Retint(Model("Assets/Project/Furniture/Polka.fbx", "Polka", shelf, Vector3.zero, 0.60f, 0f), "M_Polka", "M_ShelfWood");
        BoxMM("Tray", shelf, new Vector3(-0.34f, 0.38f, -0.13f), new Vector3(0.34f, 0.42f, 0.13f), "M_Rust");
        for (int i = 0; i < 5; i++)
            Cyl("Tool" + i, shelf, new Vector3(-0.24f + i * 0.12f, 0.45f, 0f), 0.012f, 0.20f, new Vector3(0f, 0f, 90f), i % 2 == 0 ? "M_Steel" : "M_Orange");

        Retint(Model("Assets/Project/Furniture/Komod.fbx", "Dresser", g, new Vector3(RW - 0.36f, 0f, 3.85f), 0.70f, -90f),
               "M_Komod", "M_DresserWood");
        Retint(Model("Assets/Project/Props/Dendy.fbx", "Console", g, new Vector3(RW - 0.42f, 0.68f, 4.10f), 0.42f, -104f),
               "M_Dendy", "M_Plastic");
        Retint(Model("Assets/Project/Props/KorobkaCartridgey.fbx", "CartridgeBox", g, new Vector3(RW - 0.36f, 0.68f, 3.58f), 0.45f, -80f),
               "M_KorobkaCartridgey", "M_Cardboard");

        Model("Assets/Project/Appliances/Telek.fbx", "TV", g, new Vector3(6.18f, 0f, 2.92f), 0.74f, -126f);

        Model("Assets/Project/Props/Lampa.fbx", "FloorLamp", g, new Vector3(RW - 0.52f, 0f, 2.10f), 0.88f, -140f);

        Model("Assets/Project/Furniture/Tumbochka.fbx", "Stand", g, new Vector3(RW - 0.42f, 0f, 1.25f), 0.72f, -90f);

        // small bench machine standing on it
        var mm = Empty("BenchMachine", g, new Vector3(RW - 0.44f, 0.655f, 1.25f), -70f).transform;
        BoxMM("Base", mm, new Vector3(-0.13f, 0f, -0.10f), new Vector3(0.13f, 0.045f, 0.10f), "M_MetalDark");
        Cyl("Column", mm, new Vector3(-0.07f, 0.045f, 0f), 0.022f, 0.30f, Vector3.zero, "M_Steel");
        BoxMM("Arm", mm, new Vector3(-0.09f, 0.28f, -0.045f), new Vector3(0.12f, 0.35f, 0.045f), "M_Metal");
        Cyl("Barrel", mm, new Vector3(0.09f, 0.22f, 0f), 0.030f, 0.16f, Vector3.zero, "M_Steel");
        BoxMM("Stage", mm, new Vector3(-0.02f, 0.10f, -0.07f), new Vector3(0.14f, 0.13f, 0.07f), "M_Metal");
    }

    // ---------------------------------------------------------------- foreground sofa + red table

    static void BuildForeground(Transform parent)
    {
        var g = Empty("Foreground", parent).transform;

        // dark red bench sofa, front left
        var sofa = Empty("Sofa", g, new Vector3(1.05f, 0f, 1.25f), -21f).transform;
        BoxMM("Body", sofa, new Vector3(-0.88f, 0.20f, -0.35f), new Vector3(0.88f, 0.62f, 0.35f), "M_SofaRed");
        BoxMM("Top", sofa, new Vector3(-0.90f, 0.58f, -0.37f), new Vector3(0.90f, 0.65f, 0.37f), "M_SofaRed");
        BoxMM("Skirt", sofa, new Vector3(-0.86f, 0.17f, -0.33f), new Vector3(0.86f, 0.22f, 0.33f), "M_DarkWood");
        for (int i = 0; i < 4; i++)
        {
            float lx = (i % 2 == 0) ? -0.80f : 0.72f;
            float lz = (i / 2 == 0) ? -0.29f : 0.21f;
            BoxMM("Leg" + i, sofa, new Vector3(lx, 0f, lz), new Vector3(lx + 0.08f, 0.19f, lz + 0.08f), "M_DarkWood");
        }
        // small framed picture left lying on the seat
        var frame = Empty("Frame", sofa, new Vector3(0.12f, 0.65f, 0.02f), 16f).transform;
        BoxMM("Border", frame, new Vector3(-0.15f, 0f, -0.11f), new Vector3(0.15f, 0.022f, 0.11f), "M_Orange");
        BoxMM("Glass", frame, new Vector3(-0.115f, 0.022f, -0.078f), new Vector3(0.115f, 0.027f, 0.078f), "M_MetalDark");

        // red work table, front right
        var rt = Empty("RedTable", g, new Vector3(5.25f, 0f, 0.95f), 14f).transform;
        BoxMM("Top", rt, new Vector3(-0.82f, 0.70f, -0.46f), new Vector3(0.82f, 0.78f, 0.46f), "M_TableRed");
        BoxMM("Apron_A", rt, new Vector3(-0.76f, 0.60f, -0.42f), new Vector3(0.76f, 0.70f, -0.36f), "M_TableRed");
        BoxMM("Apron_B", rt, new Vector3(-0.76f, 0.60f, 0.36f), new Vector3(0.76f, 0.70f, 0.42f), "M_TableRed");
        for (int i = 0; i < 4; i++)
        {
            float lx = (i % 2 == 0) ? -0.78f : 0.70f;
            float lz = (i / 2 == 0) ? -0.42f : 0.34f;
            BoxMM("Leg" + i, rt, new Vector3(lx, 0f, lz), new Vector3(lx + 0.08f, 0.70f, lz + 0.08f), "M_DarkWood");
        }
        // orange multimeter on top
        var mmtr = Empty("Multimeter", rt, new Vector3(-0.18f, 0.78f, 0.02f), -24f).transform;
        BoxMM("Case", mmtr, new Vector3(-0.12f, 0f, -0.09f), new Vector3(0.12f, 0.05f, 0.09f), "M_Orange");
        BoxMM("Screen", mmtr, new Vector3(-0.08f, 0.05f, -0.01f), new Vector3(0.08f, 0.055f, 0.06f), "M_ScreenGlow");
        Cyl("Dial", mmtr, new Vector3(0f, 0.05f, -0.045f), 0.028f, 0.012f, Vector3.zero, "M_MetalDark");
    }

    // ---------------------------------------------------------------- floor clutter

    static void BuildClutter(Transform parent)
    {
        var g = Empty("Clutter", parent).transform;

        // ---- drawers / crates pulled out onto the floor
        Model("Assets/Project/Furniture/Yashik_01.fbx", "Crate_A", g, new Vector3(0.70f, 0f, 4.55f), 0.58f, 24f);
        Model("Assets/Project/Furniture/Yashik_02.fbx", "Crate_B", g, new Vector3(1.42f, 0f, 0.88f), 0.55f, -38f);
        Model("Assets/Project/Furniture/Yashik_03.fbx", "Crate_C", g, new Vector3(3.30f, 0f, 0.42f), 0.55f, 12f);

        // ---- cardboard boxes
        OpenBox(g, new Vector3(0.55f, 0f, 2.35f), 0.52f, 0.34f, 0.44f, 28f);
        OpenBox(g, new Vector3(4.55f, 0f, 0.35f), 0.58f, 0.30f, 0.46f, -14f);
        BoxMM("Flat_Carton", g, new Vector3(6.15f, 0f, 0.30f), new Vector3(6.85f, 0.10f, 0.85f), "M_Cardboard");

        // ---- gears on the floor
        GearFlat(g, new Vector3(3.95f, 0.02f, 1.85f), 0.34f, "Gear_A", "M_Rust", 22f);
        GearFlat(g, new Vector3(2.05f, 0.02f, 2.35f), 0.28f, "Gear_C", "M_Metal", -14f);
        GearFlat(g, new Vector3(5.55f, 0.02f, 4.55f), 0.30f, "Gear_B", "M_Rust", 51f);
        GearFlat(g, new Vector3(1.05f, 0.02f, 3.20f), 0.26f, "Gear_A", "M_Metal", 8f);
        GearFlat(g, new Vector3(4.62f, 0.02f, 0.95f), 0.32f, "Gear_C", "M_Rust", -37f);
        GearFlat(g, new Vector3(2.62f, 0.02f, 5.05f), 0.24f, "Gear_B", "M_Metal", 63f);

        // ---- paper on the floor
        Sheet("Paper_1", g, new Vector3(2.35f, 0.012f, 2.10f), new Vector2(0.44f, 0.32f), 34f, "M_Blueprint");
        Sheet("Paper_2", g, new Vector3(3.72f, 0.012f, 4.62f), new Vector2(0.50f, 0.36f), -18f, "M_Blueprint");
        Sheet("Paper_3", g, new Vector3(1.70f, 0.012f, 5.40f), new Vector2(0.40f, 0.29f), 62f, "M_Paper");
        Sheet("Paper_4", g, new Vector3(5.05f, 0.012f, 2.25f), new Vector2(0.46f, 0.33f), -47f, "M_Blueprint");
        Sheet("Paper_5", g, new Vector3(0.95f, 0.012f, 1.95f), new Vector2(0.38f, 0.28f), 15f, "M_Paper");

        // ---- cable runs
        Cable("Cable_Wall", g, "M_CableBlack", 0.017f,
            new Vector3(0.95f, 0.02f, 6.55f), new Vector3(1.35f, 0.02f, 5.60f), new Vector3(1.05f, 0.02f, 4.70f),
            new Vector3(1.60f, 0.02f, 4.05f), new Vector3(1.50f, 0.02f, 3.10f));
        Cable("Cable_Red", g, "M_CableRed", 0.015f,
            new Vector3(0.30f, 0.02f, 3.35f), new Vector3(1.10f, 0.02f, 2.55f), new Vector3(2.05f, 0.02f, 2.65f),
            new Vector3(2.85f, 0.02f, 1.95f), new Vector3(3.75f, 0.02f, 2.15f));
        Cable("Cable_TV", g, "M_CableBlack", 0.016f,
            new Vector3(6.05f, 0.02f, 2.75f), new Vector3(5.35f, 0.02f, 2.35f), new Vector3(4.60f, 0.02f, 2.65f),
            new Vector3(4.05f, 0.02f, 3.30f));
        Cable("Cable_Bench", g, "M_CableRed", 0.014f,
            new Vector3(3.55f, 0.02f, 3.95f), new Vector3(4.15f, 0.02f, 4.55f), new Vector3(5.10f, 0.02f, 4.30f),
            new Vector3(5.85f, 0.02f, 3.60f));

        // ---- loose tools scattered on the boards
        Screwdriver(g, new Vector3(2.85f, 0.014f, 1.35f), 41f, "M_Orange");
        Screwdriver(g, new Vector3(5.85f, 0.014f, 3.85f), -63f, "M_CableRed");
        Pliers(g, new Vector3(3.40f, 0.014f, 1.10f), 17f);
        Pliers(g, new Vector3(1.95f, 0.014f, 4.05f), -72f);
        Wrench(g, new Vector3(4.35f, 0.014f, 3.05f), 128f);
        Wrench(g, new Vector3(2.20f, 0.014f, 0.75f), -25f);

        // ---- odd cylinders / cans / battery cells
        Cyl("Can_A", g, new Vector3(4.05f, 0.055f, 2.55f), 0.05f, 0.11f, new Vector3(90f, 20f, 0f), "M_MetalDark");
        Cyl("Can_B", g, new Vector3(5.95f, 0.05f, 1.75f), 0.045f, 0.10f, new Vector3(90f, -50f, 0f), "M_Metal");
        Cyl("Can_C", g, new Vector3(1.75f, 0.06f, 2.90f), 0.055f, 0.13f, new Vector3(90f, 70f, 0f), "M_Rust");
        Cyl("Coil", g, new Vector3(6.35f, 0.07f, 0.95f), 0.16f, 0.06f, Vector3.zero, "M_MetalDark");

        Retint(Model("Assets/Project/Props/Kubok.fbx", "Trophy", g, new Vector3(RW - 0.34f, 0.685f, 3.35f), 0.55f, -70f),
               "M_Kubok", "M_Gold");
        Retint(Model("Assets/Project/Props/Cartridge.fbx", "Cartridge_Floor", g, new Vector3(6.55f, 0.015f, 2.35f), 1.0f, 52f),
               "M_Cartridge", "M_Plastic");
    }

    static void OpenBox(Transform p, Vector3 pos, float w, float h, float d, float yRot)
    {
        var g = Empty("CardboardBox", p, pos, yRot).transform;
        float hw = w * 0.5f, hd = d * 0.5f, t = 0.018f;
        BoxMM("Bottom", g, new Vector3(-hw, 0f, -hd), new Vector3(hw, t, hd), "M_Cardboard");
        BoxMM("Side_A", g, new Vector3(-hw, 0f, -hd), new Vector3(-hw + t, h, hd), "M_Cardboard");
        BoxMM("Side_B", g, new Vector3(hw - t, 0f, -hd), new Vector3(hw, h, hd), "M_Cardboard");
        BoxMM("Side_C", g, new Vector3(-hw, 0f, -hd), new Vector3(hw, h, -hd + t), "M_Cardboard");
        BoxMM("Side_D", g, new Vector3(-hw, 0f, hd - t), new Vector3(hw, h, hd), "M_Cardboard");
        // two flaps folded outward
        Box("Flap_A", g, new Vector3(0f, h + 0.10f, -hd - 0.10f), new Vector3(w, t, d * 0.5f), "M_Cardboard").transform.localRotation = Quaternion.Euler(-55f, 0f, 0f);
        Box("Flap_B", g, new Vector3(0f, h + 0.08f, hd + 0.11f), new Vector3(w, t, d * 0.5f), "M_Cardboard").transform.localRotation = Quaternion.Euler(48f, 0f, 0f);
    }

    // ---------------------------------------------------------------- lights

    static void BuildLighting(Transform parent)
    {
        var g = Empty("Lighting", parent).transform;

        // hanging lamp over the workbench
        var hang = Empty("HangingLamp", g, new Vector3(3.00f, 0f, 3.70f)).transform;
        Cyl("Cord", hang, new Vector3(0f, 3.06f, 0f), 0.012f, 0.70f, Vector3.zero, "M_CableBlack");
        MeshObj("Shade", hang, new Vector3(0f, 2.62f, 0f), Vector3.zero, Vector3.one * 1.15f, "Shade_Cone", "M_LampShade");
        Sph("Bulb", hang, new Vector3(0f, 2.70f, 0f), 0.09f, "M_BulbWarm");

        var keyGo = Empty("Key_Ceiling", g, new Vector3(3.00f, 2.64f, 3.70f));
        keyGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        var key = keyGo.AddComponent<Light>();
        key.type = LightType.Spot;
        key.color = new Color(1f, 0.86f, 0.66f);
        key.intensity = 60f;
        key.range = 13f;
        key.spotAngle = 145f;
        key.innerSpotAngle = 60f;
        key.shadows = LightShadows.Soft;
        key.shadowStrength = 0.7f;

        // warm pool from the floor lamp on the right
        var lampGo = Empty("Key_FloorLamp", g, new Vector3(RW - 0.62f, 1.60f, 2.16f));
        var lamp = lampGo.AddComponent<Light>();
        lamp.type = LightType.Point;
        lamp.color = new Color(1f, 0.74f, 0.44f);
        lamp.intensity = 22f;
        lamp.range = 5.4f;
        lamp.shadows = LightShadows.Soft;
        lamp.shadowStrength = 0.55f;

        // cool bounce from the strip light on the brick wall
        var stripGo = Empty("Fill_Strip", g, new Vector3(1.75f, 2.78f, 7.00f));
        var strip = stripGo.AddComponent<Light>();
        strip.type = LightType.Point;
        strip.color = new Color(0.74f, 0.87f, 1f);
        strip.intensity = 11f;
        strip.range = 5.5f;
        strip.shadows = LightShadows.None;

        // broad warm bounce standing in for the light the room would kick back off its own walls
        var bounceGo = Empty("Fill_Bounce", g, new Vector3(3.30f, 1.85f, 3.40f));
        var bounce = bounceGo.AddComponent<Light>();
        bounce.type = LightType.Point;
        bounce.color = new Color(1f, 0.88f, 0.74f);
        bounce.intensity = 9f;
        bounce.range = 11f;
        bounce.shadows = LightShadows.None;

        // dim fill so the open sides of the diorama don't go black
        var dirGo = Empty("Fill_Directional", g, new Vector3(3.75f, 5f, 3.75f));
        dirGo.transform.localRotation = Quaternion.Euler(44f, -138f, 0f);
        var dir = dirGo.AddComponent<Light>();
        dir.type = LightType.Directional;
        dir.color = new Color(0.68f, 0.74f, 0.88f);
        dir.intensity = 0.7f;
        dir.shadows = LightShadows.Soft;
        dir.shadowStrength = 0.35f;
    }

    // ---------------------------------------------------------------- camera

    static void BuildCamera(Transform parent)
    {
        const float pitch = 36f, yaw = 45f, fov = 28f, dist = 18f;
        var target = new Vector3(3.60f, 1.10f, 3.60f);

        var rot = Quaternion.Euler(pitch, yaw, 0f);
        var pos = target - rot * Vector3.forward * dist;

        var go = new GameObject("Main Camera");
        go.tag = "MainCamera";
        go.transform.SetParent(parent, false);
        go.transform.position = pos;
        go.transform.rotation = rot;

        var cam = go.AddComponent<Camera>();
        cam.fieldOfView = fov;
        cam.nearClipPlane = 0.3f;
        cam.farClipPlane = 60f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.16f, 0.16f, 0.17f);
    }
}
