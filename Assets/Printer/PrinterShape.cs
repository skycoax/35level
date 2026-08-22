// =====================================================================================================
//  PrinterShape.cs
//  Generates the geometry a 3D print is made of: a STACK OF LAYERS, not a smooth solid.
//  Unity 6000.5 / URP. No namespace (matches Grabbable.cs / RobotArmCursorIK.cs).
//
//  WHY THE PRINT IS A LAYER STACK AND NOT A SCALED PRIMITIVE
//  ---------------------------------------------------------
//  "Grow the model while it prints" has three plausible implementations and only one of them survives
//  contact with a sphere:
//
//    * Scale a finished mesh up on Y. A cube looks perfect. A sphere spends the whole print as a
//      squashed ellipsoid that is the WRONG SHAPE at every frame except the last, which reads as the
//      machine changing its mind rather than as material being added.
//    * Clip a finished mesh with a shader plane. Correct for any mesh, but it needs a hand-written URP
//      shader, and a clipped surface is hollow - you see the inside of the far wall through the cut.
//    * Rebuild the mesh from the first K layers. Correct for any profile, solid at every intermediate
//      state because each build closes its own top cap, and it produces the STAIR-STEPPED SILHOUETTE
//      a real FDM print has. That is this file.
//
//  The stack pays for itself twice more. The material cost of a model is the exact volume of the solid
//  this generates (Volume()), not an estimate off a bounding box - so what the screen quotes and what
//  the ledger spends can never disagree with what appears on the bed. And the wireframe preview on the
//  CRT is this same generator run at five layers, which is why the preview looks like a chunky
//  subdivided cage rather than a smooth outline.
//
//  CROSS SECTION
//  -------------
//  Every layer is a regular n-gon prism of constant radius, sampled from the profile at the layer's
//  MIDDLE height. Sampling the middle rather than an edge is what makes a printed sphere start on a
//  small disc and end on a small disc instead of starting on a point (degenerate, zero-area triangles)
//  or on a full-width slab (visibly wrong).
//
//  Box uses four sides with the ring angle offset half a step, so the flats face +/-X and +/-Z rather
//  than the corners doing so, and its radius is pushed out by 1/cos(pi/n) so that FLAT-TO-FLAT equals
//  the requested width. Round shapes inscribe instead: at 24 sides the flat-to-flat error is 0.9 %,
//  and inscribing keeps the widest chord at or under the requested width, which is the safe direction
//  when the gripper is about to ask "does this fit in the jaw?".
//
//  ALLOCATION
//  ----------
//  Build() writes into caller-owned scratch Lists held statically here, so a print that rebuilds its
//  mesh once per layer (two dozen times over a print) does not generate two dozen vertex arrays.
//  The Mesh itself is cleared and refilled, never reallocated.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;

/// <summary>The profiles the printer knows how to make. Adding one is a case in ProfileRadius01.</summary>
public enum PrinterShapeKind
{
    Box = 0,
    Cylinder = 1,
    Sphere = 2,
    Cone = 3,
}

public static class PrinterShape
{
    // ================================================================================ scratch buffers
    // Static and reused: Build() is called once per completed layer during a print, and a fresh
    // List<Vector3> per call would be a few hundred kilobytes of garbage over a session.
    static readonly List<Vector3> s_verts = new List<Vector3>(4096);
    static readonly List<Vector3> s_norms = new List<Vector3>(4096);
    static readonly List<int> s_tris = new List<int>(8192);

    // ======================================================================================== profile
    /// <summary>
    /// Cross-section radius at normalised height h01, as a fraction of the half-width. 1 means the
    /// layer is as wide as the model. Sampled at layer MIDPOINTS, never at 0 or 1 exactly, so a cone
    /// tip and a sphere pole are small discs rather than degenerate points.
    /// </summary>
    public static float ProfileRadius01(PrinterShapeKind kind, float h01)
    {
        switch (kind)
        {
            case PrinterShapeKind.Sphere:
            {
                float t = h01 * 2f - 1f;                       // -1 at the bottom, +1 at the top
                float r2 = 1f - t * t;
                return (r2 > 0f) ? Mathf.Sqrt(r2) : 0f;
            }
            case PrinterShapeKind.Cone:
                return Mathf.Clamp01(1f - h01);

            default:                                           // Box, Cylinder: straight walls
                return 1f;
        }
    }

    /// <summary>A sane side count for a profile: four for a box, round enough to read as round for the rest.</summary>
    public static int DefaultSides(PrinterShapeKind kind)
    {
        return (kind == PrinterShapeKind.Box) ? 4 : 24;
    }

    /// <summary>Box wants flat-to-flat to equal the requested width; round profiles inscribe. See the header.</summary>
    static bool FlatToFlat(PrinterShapeKind kind)
    {
        return kind == PrinterShapeKind.Box;
    }

    /// <summary>Circumradius of one layer, in metres, including the flat-to-flat correction.</summary>
    static float LayerRadius(PrinterShapeKind kind, int layer, int layerCount, float halfWidth, int sides)
    {
        float h01 = (layer + 0.5f) / layerCount;
        float r = ProfileRadius01(kind, h01) * halfWidth;
        if (FlatToFlat(kind)) r /= Mathf.Cos(Mathf.PI / sides);
        return r;
    }

    // ========================================================================================= volume
    /// <summary>
    /// EXACT volume of the solid Build() produces, cubic metres. A regular n-gon of circumradius R has
    /// area 0.5 * n * R^2 * sin(2*pi/n); the solid is that area times the layer height, summed. This is
    /// what the material cost is quoted from, so the quote and the object can never disagree.
    /// </summary>
    public static float Volume(PrinterShapeKind kind, float width, float height, int layerCount, int sides)
    {
        if (layerCount < 1 || sides < 3) return 0f;

        float halfWidth = width * 0.5f;
        float layerH = height / layerCount;
        float unitArea = 0.5f * sides * Mathf.Sin(2f * Mathf.PI / sides);

        float total = 0f;
        for (int i = 0; i < layerCount; i++)
        {
            float r = LayerRadius(kind, i, layerCount, halfWidth, sides);
            total += unitArea * r * r * layerH;
        }
        return total;
    }

    /// <summary>Volume of the first layersBuilt layers - what has actually been extruded so far.</summary>
    public static float VolumeBuilt(PrinterShapeKind kind, float width, float height,
                                    int layerCount, int layersBuilt, int sides)
    {
        if (layerCount < 1 || sides < 3) return 0f;
        int built = Mathf.Clamp(layersBuilt, 0, layerCount);

        float halfWidth = width * 0.5f;
        float layerH = height / layerCount;
        float unitArea = 0.5f * sides * Mathf.Sin(2f * Mathf.PI / sides);

        float total = 0f;
        for (int i = 0; i < built; i++)
        {
            float r = LayerRadius(kind, i, layerCount, halfWidth, sides);
            total += unitArea * r * r * layerH;
        }
        return total;
    }

    /// <summary>Widest chord of the finished solid, metres - what the gripper's jaw has to clear.</summary>
    public static float MaxChordWidth(PrinterShapeKind kind, float width, float height, int layerCount, int sides)
    {
        if (layerCount < 1 || sides < 3) return 0f;
        float halfWidth = width * 0.5f;
        float widest = 0f;
        for (int i = 0; i < layerCount; i++)
        {
            float r = LayerRadius(kind, i, layerCount, halfWidth, sides);
            if (r > widest) widest = r;
        }
        return widest * 2f;                                    // corner to corner, the worst case
    }

    // ========================================================================================== build
    /// <summary>
    /// Fill 'mesh' with the first layersBuilt layers of the model. Origin is the BED CONTACT POINT:
    /// x/z centred, y running 0 (bed) upward, so placing a print is a position, never an offset.
    /// Normals are flat (no vertex sharing between faces) - a printed part should read as faceted.
    /// Safe to call with layersBuilt 0: it clears the mesh and returns.
    /// </summary>
    public static void Build(Mesh mesh, PrinterShapeKind kind, float width, float height,
                             int layerCount, int layersBuilt, int sides)
    {
        if (mesh == null) return;

        mesh.Clear();
        if (layerCount < 1 || sides < 3) return;

        int built = Mathf.Clamp(layersBuilt, 0, layerCount);
        if (built < 1) return;

        s_verts.Clear();
        s_norms.Clear();
        s_tris.Clear();

        float halfWidth = width * 0.5f;
        float layerH = height / layerCount;
        float angleStep = 2f * Mathf.PI / sides;
        // Half a step of offset puts a FLAT, not a corner, on the +X and +Z axes. It is what makes a
        // four-sided prism read as a cube instead of as a diamond.
        float angleBias = angleStep * 0.5f;

        for (int i = 0; i < built; i++)
        {
            float r = LayerRadius(kind, i, layerCount, halfWidth, sides);
            float y0 = i * layerH;
            float y1 = y0 + layerH;

            // ---- the layer's own vertical wall
            for (int k = 0; k < sides; k++)
            {
                float a0 = angleBias + k * angleStep;
                float a1 = angleBias + (k + 1) * angleStep;
                Vector3 p0 = new Vector3(Mathf.Cos(a0) * r, 0f, Mathf.Sin(a0) * r);
                Vector3 p1 = new Vector3(Mathf.Cos(a1) * r, 0f, Mathf.Sin(a1) * r);
                Vector3 n = Vector3.Normalize(new Vector3((p0.x + p1.x) * 0.5f, 0f, (p0.z + p1.z) * 0.5f));
                if (n.sqrMagnitude < 0.5f) n = Vector3.forward;

                Quad(new Vector3(p0.x, y0, p0.z), new Vector3(p1.x, y0, p1.z),
                     new Vector3(p1.x, y1, p1.z), new Vector3(p0.x, y1, p0.z), n);
            }

            // ---- the step onto the next layer, if the profile changed width there
            bool hasNext = (i + 1) < built;
            if (!hasNext) continue;

            float rNext = LayerRadius(kind, i + 1, layerCount, halfWidth, sides);
            if (Mathf.Abs(rNext - r) < 1e-6f) continue;

            // Shrinking: a ledge you can see from above. Growing: an overhang you can see from below.
            bool shrinking = rNext < r;
            Vector3 stepNormal = shrinking ? Vector3.up : Vector3.down;
            for (int k = 0; k < sides; k++)
            {
                float a0 = angleBias + k * angleStep;
                float a1 = angleBias + (k + 1) * angleStep;
                Vector3 o0 = new Vector3(Mathf.Cos(a0) * r, y1, Mathf.Sin(a0) * r);
                Vector3 o1 = new Vector3(Mathf.Cos(a1) * r, y1, Mathf.Sin(a1) * r);
                Vector3 i0 = new Vector3(Mathf.Cos(a0) * rNext, y1, Mathf.Sin(a0) * rNext);
                Vector3 i1 = new Vector3(Mathf.Cos(a1) * rNext, y1, Mathf.Sin(a1) * rNext);

                if (shrinking) Quad(o0, o1, i1, i0, stepNormal);
                else Quad(i0, i1, o1, o0, stepNormal);
            }
        }

        // ---- bottom cap (the first layer's footprint) and top cap (whatever layer is on top right now)
        float rBottom = LayerRadius(kind, 0, layerCount, halfWidth, sides);
        Fan(rBottom, 0f, angleBias, angleStep, sides, false);

        float rTop = LayerRadius(kind, built - 1, layerCount, halfWidth, sides);
        Fan(rTop, built * layerH, angleBias, angleStep, sides, true);

        mesh.SetVertices(s_verts);
        mesh.SetNormals(s_norms);
        mesh.SetTriangles(s_tris, 0, true);
        mesh.RecalculateBounds();
    }

    /// <summary>Two triangles, four fresh vertices, one shared normal. Wound a-b-c / a-c-d.</summary>
    static void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
    {
        int i0 = s_verts.Count;
        s_verts.Add(a); s_verts.Add(b); s_verts.Add(c); s_verts.Add(d);
        s_norms.Add(n); s_norms.Add(n); s_norms.Add(n); s_norms.Add(n);
        s_tris.Add(i0); s_tris.Add(i0 + 2); s_tris.Add(i0 + 1);
        s_tris.Add(i0); s_tris.Add(i0 + 3); s_tris.Add(i0 + 2);
    }

    /// <summary>Flat n-gon cap. facingUp false makes it the underside, which needs the opposite winding.</summary>
    static void Fan(float radius, float y, float angleBias, float angleStep, int sides, bool facingUp)
    {
        if (radius <= 1e-6f) return;

        Vector3 n = facingUp ? Vector3.up : Vector3.down;
        int centre = s_verts.Count;
        s_verts.Add(new Vector3(0f, y, 0f));
        s_norms.Add(n);

        for (int k = 0; k <= sides; k++)
        {
            float a = angleBias + k * angleStep;
            s_verts.Add(new Vector3(Mathf.Cos(a) * radius, y, Mathf.Sin(a) * radius));
            s_norms.Add(n);
        }

        for (int k = 0; k < sides; k++)
        {
            int v0 = centre + 1 + k;
            int v1 = centre + 2 + k;
            if (facingUp) { s_tris.Add(centre); s_tris.Add(v1); s_tris.Add(v0); }
            else { s_tris.Add(centre); s_tris.Add(v0); s_tris.Add(v1); }
        }
    }

    // ====================================================================================== wireframe
    /// <summary>
    /// Unique edges of the same solid, for the CRT preview. Built at whatever (low) layer and side
    /// count the caller asks for, CENTRED on the origin in all three axes so the preview can spin about
    /// its middle, and normalised so the largest dimension is 1 - the screen scales from there.
    ///
    /// Edges are taken from the triangles rather than from the rings, so the cap fans and the quad
    /// diagonals come along too. That is deliberate: the diagonals are what make the preview read as
    /// the faceted cage in the reference art instead of as a bare outline.
    ///
    /// Deduplication is by QUANTISED ENDPOINT POSITION, not by vertex index, because Build() emits
    /// flat-shaded geometry in which every face owns its own copy of every corner - by index, nothing
    /// would ever match and every shared edge would be drawn two to six times.
    /// </summary>
    public static void BuildWireEdges(PrinterShapeKind kind, float width, float height,
                                      int layerCount, int sides,
                                      List<Vector3> outA, List<Vector3> outB)
    {
        if (outA == null || outB == null) return;
        outA.Clear();
        outB.Clear();

        Mesh temp = new Mesh();
        temp.name = "PrinterShape_WireSource";
        Build(temp, kind, width, height, layerCount, layerCount, sides);

        Vector3[] verts = temp.vertices;
        int[] tris = temp.triangles;
        if (verts.Length == 0 || tris.Length == 0)
        {
            Object.DestroyImmediate(temp);
            return;
        }

        // Centre and normalise before deduplication, so the quantisation grid is the same size for
        // every model regardless of how big the real part is.
        Bounds b = temp.bounds;
        float span = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
        if (span <= 1e-6f) span = 1f;
        float inv = 1f / span;
        for (int i = 0; i < verts.Length; i++)
            verts[i] = (verts[i] - b.center) * inv;

        Dictionary<long, bool> seen = new Dictionary<long, bool>(tris.Length);
        for (int i = 0; i < tris.Length; i += 3)
        {
            AddEdge(verts[tris[i]], verts[tris[i + 1]], seen, outA, outB);
            AddEdge(verts[tris[i + 1]], verts[tris[i + 2]], seen, outA, outB);
            AddEdge(verts[tris[i + 2]], verts[tris[i]], seen, outA, outB);
        }

        Object.DestroyImmediate(temp);
    }

    /// <summary>Quantise both ends to a 1/512 grid, order them, hash the pair, keep first sighting only.</summary>
    static void AddEdge(Vector3 p, Vector3 q, Dictionary<long, bool> seen, List<Vector3> outA, List<Vector3> outB)
    {
        long a = Key(p);
        long b = Key(q);
        if (a == b) return;                                    // degenerate: a fan's zero-length spoke

        long lo = (a < b) ? a : b;
        long hi = (a < b) ? b : a;
        long h = lo * 1000003L + hi;
        if (seen.ContainsKey(h)) return;
        seen[h] = true;

        outA.Add(p);
        outB.Add(q);
    }

    static long Key(Vector3 v)
    {
        long x = (long)Mathf.Round(v.x * 512f) + 4096L;
        long y = (long)Mathf.Round(v.y * 512f) + 4096L;
        long z = (long)Mathf.Round(v.z * 512f) + 4096L;
        return (x * 8192L + y) * 8192L + z;
    }
}
