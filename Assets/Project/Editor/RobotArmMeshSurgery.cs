// =====================================================================================================
//  RobotArmMeshSurgery.cs   (Editor only)
//  Removes a single connected piece of the robot arm's mesh - the one you are looking at.
//
//  WHY THIS EXISTS
//  ---------------
//  The arm is ONE SkinnedMeshRenderer: 19 767 vertices, 5 submeshes, 42 connected islands, all baked
//  into Assets/Project/RobotArm.fbx. Its pedestal, its coiled cable and its bolts are not GameObjects,
//  so nothing about them can be deleted in the hierarchy - there is nothing there to delete. Trying to
//  find a piece by name finds nothing, and trying to find it by bone or by bounding box guesses wrong:
//  a coiled cable has a compact bounding box and shares its dominant bone with the joint it hangs off.
//
//  So instead of guessing which island a description refers to, this points at one. Aim the Scene view
//  at the part you want gone, run the menu item, and the island under the centre of the view is the one
//  that goes. No naming, no measuring, no argument about which piece was meant.
//
//  HOW IT IS SAFE
//  --------------
//  The FBX is never touched. The result is written to a NEW mesh asset and assigned to the renderer in
//  the scene, so reverting is dragging the original mesh back onto the SkinnedMeshRenderer - and every
//  intermediate version stays on disk under its own name. Vertices, bone weights, bind poses and UVs
//  are all copied unchanged; only index buffers are filtered, so a triangle either survives whole or
//  not at all and the skin cannot be knocked out of alignment.
// =====================================================================================================

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class RobotArmMeshSurgery
{
    const string MeshChildName = "RobotArm_Mesh";
    const string OutDir = "Assets/Project/";

    [MenuItem("Tools/Robot Arm/Remove Mesh Piece At Scene View Centre", false, 300)]
    public static void RemovePieceUnderView()
    {
        if (Application.isPlaying)
        {
            EditorUtility.DisplayDialog("Robot Arm", "Exit Play mode first.", "OK");
            return;
        }

        SkinnedMeshRenderer smr;
        if (!Resolve(out smr)) return;

        SceneView sv = SceneView.lastActiveSceneView;
        if (sv == null || sv.camera == null)
        {
            Debug.LogError("[RobotArmMeshSurgery] no Scene view. Open one and aim it at the piece.");
            return;
        }

        UnityEngine.Mesh src = smr.sharedMesh;
        if (src == null) { Debug.LogError("[RobotArmMeshSurgery] renderer has no mesh."); return; }

        // ---- raycast the CURRENT pose ------------------------------------------------------------
        // BakeMesh gives the mesh as it is actually posed right now, which is what is on screen and
        // therefore what "the thing in the middle of the view" means. Raycasting the bind pose would
        // hit whatever happens to be at that spot with the arm folded flat.
        UnityEngine.Mesh baked = new UnityEngine.Mesh();
        smr.BakeMesh(baked, true);

        var probe = new GameObject("[MeshSurgery] probe");
        probe.hideFlags = HideFlags.HideAndDontSave;
        probe.transform.SetPositionAndRotation(smr.transform.position, smr.transform.rotation);
        probe.transform.localScale = Vector3.one;
        var mc = probe.AddComponent<MeshCollider>();
        mc.sharedMesh = baked;

        int triIndex = -1;
        Ray ray = sv.camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        RaycastHit hit;
        if (mc.Raycast(ray, out hit, 1000f)) triIndex = hit.triangleIndex;

        Object.DestroyImmediate(probe);
        Object.DestroyImmediate(baked);

        if (triIndex < 0)
        {
            Debug.LogWarning("[RobotArmMeshSurgery] nothing of the arm is at the centre of the Scene view. " +
                             "Aim the crosshair at the piece you want removed and run this again.");
            return;
        }

        // ---- which submesh and which three vertices was that? --------------------------------------
        int sub = -1, localTri = triIndex;
        for (int s = 0; s < src.subMeshCount; s++)
        {
            int count = (int)(src.GetIndexCount(s) / 3);
            if (localTri < count) { sub = s; break; }
            localTri -= count;
        }
        if (sub < 0) { Debug.LogError("[RobotArmMeshSurgery] triangle index out of range."); return; }

        int[] subTris = src.GetTriangles(sub);
        int seed = subTris[localTri * 3];

        // ---- the island that triangle belongs to ---------------------------------------------------
        int[] parent = BuildIslands(src);
        int target = Find(parent, seed);

        // ---- filter ---------------------------------------------------------------------------------
        UnityEngine.Mesh dst = Object.Instantiate(src);
        dst.name = src.name.Replace("_Mesh", "") + "_Cut";

        int removed = 0, kept = 0;
        for (int s = 0; s < src.subMeshCount; s++)
        {
            int[] t = src.GetTriangles(s);
            var keep = new List<int>(t.Length);
            for (int k = 0; k < t.Length; k += 3)
            {
                if (Find(parent, t[k]) == target) { removed++; continue; }
                keep.Add(t[k]); keep.Add(t[k + 1]); keep.Add(t[k + 2]);
                kept++;
            }
            dst.SetTriangles(keep, s, false);
        }
        dst.RecalculateBounds();

        if (removed == 0)
        {
            Debug.LogWarning("[RobotArmMeshSurgery] that island has no triangles left - already removed?");
            Object.DestroyImmediate(dst);
            return;
        }

        string path = AssetDatabase.GenerateUniqueAssetPath(OutDir + dst.name + ".asset");
        AssetDatabase.CreateAsset(dst, path);

        Undo.RecordObject(smr, "Remove arm mesh piece");
        UnityEngine.Mesh previous = smr.sharedMesh;
        smr.sharedMesh = dst;
        EditorUtility.SetDirty(smr);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(smr.gameObject.scene);

        Debug.Log("[RobotArmMeshSurgery] removed one island: " + removed + " triangles, " + kept + " kept.\n" +
                  "  new mesh : " + path + "\n" +
                  "  previous : " + AssetDatabase.GetAssetPath(previous) +
                  "  (drag it back onto the SkinnedMeshRenderer to undo)", smr);
    }

    [MenuItem("Tools/Robot Arm/Restore Original Arm Mesh", false, 301)]
    public static void Restore()
    {
        SkinnedMeshRenderer smr;
        if (!Resolve(out smr)) return;

        // The FBX carries exactly one mesh; take it back from the source asset rather than remembering
        // a path, so this works no matter how many cuts have been stacked up since.
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath("Assets/Project/RobotArm.fbx"))
        {
            UnityEngine.Mesh m = o as UnityEngine.Mesh;
            if (m == null) continue;
            Undo.RecordObject(smr, "Restore arm mesh");
            smr.sharedMesh = m;
            EditorUtility.SetDirty(smr);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(smr.gameObject.scene);
            Debug.Log("[RobotArmMeshSurgery] restored '" + m.name + "' from the FBX.", smr);
            return;
        }
        Debug.LogError("[RobotArmMeshSurgery] no mesh found inside Assets/Project/RobotArm.fbx");
    }

    // ------------------------------------------------------------------ helpers

    static bool Resolve(out SkinnedMeshRenderer smr)
    {
        smr = null;
        var ik = Object.FindFirstObjectByType<RobotArmCursorIK>();
        if (ik == null) { Debug.LogError("[RobotArmMeshSurgery] no RobotArmCursorIK in the open scene."); return false; }
        Transform t = ik.transform.Find(MeshChildName);
        if (t != null) smr = t.GetComponent<SkinnedMeshRenderer>();
        if (smr == null) smr = ik.GetComponentInChildren<SkinnedMeshRenderer>(true);
        if (smr == null) { Debug.LogError("[RobotArmMeshSurgery] no SkinnedMeshRenderer under the arm."); return false; }
        return true;
    }

    static int Find(int[] p, int a) { while (p[a] != a) { p[a] = p[p[a]]; a = p[a]; } return a; }
    static void Union(int[] p, int a, int b) { a = Find(p, a); b = Find(p, b); if (a != b) p[a] = b; }

    /// <summary>
    /// Union-find over the triangles, welded BY POSITION first. Welding matters: an FBX splits vertices
    /// at every UV and smoothing seam, so joining only through shared indices shatters one solid part
    /// into dozens of shells and "remove this piece" would take a chip out of it instead.
    /// </summary>
    static int[] BuildIslands(UnityEngine.Mesh m)
    {
        Vector3[] v = m.vertices;
        int n = v.Length;
        int[] parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;

        var map = new Dictionary<long, int>(n);
        for (int i = 0; i < n; i++)
        {
            long kx = (long)Mathf.Round(v[i].x * 2000f);
            long ky = (long)Mathf.Round(v[i].y * 2000f);
            long kz = (long)Mathf.Round(v[i].z * 2000f);
            long key = kx * 73856093L ^ ky * 19349663L ^ kz * 83492791L;
            int rep;
            if (map.TryGetValue(key, out rep)) Union(parent, i, rep);
            else map[key] = i;
        }

        for (int s = 0; s < m.subMeshCount; s++)
        {
            int[] t = m.GetTriangles(s);
            for (int k = 0; k < t.Length; k += 3)
            {
                Union(parent, t[k], t[k + 1]);
                Union(parent, t[k + 1], t[k + 2]);
            }
        }
        return parent;
    }
}
