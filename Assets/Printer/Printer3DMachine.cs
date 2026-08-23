// =====================================================================================================
//  Printer3DMachine.cs
//  The printer itself: catalogue, console commands, the print cycle, the moving gantry, the part that
//  grows on the bed, and the handover of that part to the robot arm.
//  Unity 6000.5 / URP / NEW INPUT SYSTEM ONLY. No namespace.
//
//  THE CYCLE
//  ---------
//      Idle      catalogue can be browsed; Select starts a print if it can be paid for
//      Warmup    nozzle homes, spools spin up; nothing has been extruded yet
//      Printing  gantry climbs, head sweeps, bed shuttles, the part gains a layer at a time
//      Ready     a finished, grabbable part is sitting on the bed and is in the way
//      Idle      ... as soon as the arm has carried it off
//
//  Material is charged ONCE, in full, at the moment Select is accepted - not per layer. A print that is
//  interrupted has still cost its filament, which is both what a real machine does and the only rule
//  that cannot be gamed by cancelling at 99 %.
//
//  THE ONE CONTRACT WITH SOMEONE ELSE'S CODE
//  -----------------------------------------
//  A finished part must be pickable by RobotArmGripper, and that means exactly four things, in this
//  order, and the order is not negotiable:
//
//    1. FINAL MESH AND FINAL SCALE FIRST. Grabbable caches its bounds in local space once, in Awake.
//    2. FINAL MATERIAL BEFORE the Grabbable exists. Grabbable's hover highlight reads the renderer's
//       sharedMaterial colour in Awake and multiplies it through a MaterialPropertyBlock; a material
//       swapped in afterwards makes the highlight restore to the wrong colour.
//    3. COLLIDER AND RIGIDBODY BEFORE the Grabbable exists. Grabbable takes GetComponentsInChildren
//       <Collider> and GetComponentInParent<Rigidbody> in Awake and never looks again; a Grabbable with
//       no collider measures nothing, HasBounds stays false, and CanBeGrabbed is false forever.
//    4. RefreshBounds() AFTER all of it, belt and braces.
//
//  WIDTH IS CHECKED BEFORE THE PRINT, NOT AFTER
//  --------------------------------------------
//  RobotArmGripper rejects a candidate whose oriented width exceeds MaxGraspWidth (its measured jaw
//  opening times fitSafety - about 115 mm on this rig). Printing something wider produces an object the
//  arm can see, highlight and then refuse, which reads as a bug in the arm. So the machine refuses the
//  job up front and says so on the CRT. PrinterShape.MaxChordWidth gives the exact worst-case chord of
//  the layer stack, corners included, so the test is on the real geometry and not on a nominal size.
//
//  MOTION IS IN THE PRINTER ROOT'S LOCAL FRAME
//  -------------------------------------------
//  The FBX arrives rotated -90 on X, so the printer root's local +Z is world UP, local +X runs along
//  the X gantry bar and local +Y is the bed's shuttle axis. Every part is a direct child of that root,
//  so writing localPosition drives them in that frame with no quaternion work anywhere. Distances are
//  divided by the root's lossyScale (1.4331 in Lab.unity) so the tuning fields stay in real metres.
// =====================================================================================================

using System.Collections.Generic;
using UnityEngine;

/// <summary>What the machine is doing. Read by PrinterScreen; written only by Printer3DMachine.</summary>
public enum PrinterState
{
    Idle = 0,
    Warmup = 1,
    Printing = 2,
    Ready = 3,
}

/// <summary>One entry in the printer's catalogue. Everything about a printable object lives here.</summary>
[System.Serializable]
public class PrinterModel
{
    [Tooltip("Shown on the CRT. Uppercase reads best in the 5x7 font; anything longer than about " +
             "16 characters will not fit the title line.")]
    public string displayName = "CUBE";

    [Tooltip("Optional. Shown on the CRT as the part's wireframe INSTEAD of the procedural cage. It is " +
             "a picture only - what the machine actually builds is still the shape below. That split is " +
             "deliberate: the screen is a catalogue photo, the bed is a 3D printer.")]
    public GameObject previewPrefab;

    [Tooltip("Bill of materials. With any entries here the volume-based price is IGNORED and the print " +
             "costs exactly these units drawn from these colours.")]
    public MaterialUnit[] recipe;

    [Tooltip("Optional. Built INSTEAD of the procedural shape: a single ready-made mesh, scaled so its " +
             "longest horizontal extent matches 'width'. Must be one mesh with its pivot at its base - " +
             "the print grows by scaling upward from that pivot, so a centred pivot would have it grow " +
             "both ways out of the bed.")]
    public UnityEngine.Mesh printMesh;

    [Tooltip("Optional material for printMesh. Empty uses the filament colour, same as any other part.")]
    public Material printMaterial;

    [Tooltip("Profile the layer stack is generated from. See PrinterShape.")]
    public PrinterShapeKind kind = PrinterShapeKind.Box;

    [Tooltip("Width across the part, metres. The gripper on this rig tops out around 115 mm, and the " +
             "props already on the bench are 50-70 mm - stay in that band or the arm cannot lift it.")]
    [Range(0.01f, 0.12f)] public float width = 0.048f;

    [Tooltip("Height of the finished part, metres.")]
    [Range(0.01f, 0.16f)] public float height = 0.048f;

    [Tooltip("Layers the print is built from. This is the resolution of BOTH the visible stair-stepping " +
             "and the growth animation: the part gains geometry once per layer, so too few reads as " +
             "jumpy and too many is invisible detail.")]
    [Range(3, 80)] public int layers = 24;

    [Tooltip("Sides of the cross-section polygon. 4 makes a square, 24 reads as round. Leave at 0 to " +
             "take the default for the profile.")]
    [Range(0, 64)] public int sides;

    [Tooltip("Seconds the print takes at the machine's default speed, warm-up excluded.")]
    [Range(2f, 120f)] public float printSeconds = 16f;

    // Wireframe cache for the CRT preview. Built lazily by Printer3DMachine, never serialised: it is
    // derived data and a scene file has no business carrying a few hundred line segments per model.
    [System.NonSerialized] public Vector3[] wireA;
    [System.NonSerialized] public Vector3[] wireB;

    /// <summary>Side count actually used, resolving 0 to the profile's default.</summary>
    public int ResolvedSides
    {
        get { return (sides >= 3) ? sides : PrinterShape.DefaultSides(kind); }
    }
}

/// <summary>One line of a print's bill of materials: how many units of which colour.</summary>
[System.Serializable]
public class MaterialUnit
{
    [Tooltip("Filament channel name, matched case-insensitively against PrinterFilament's channels.")]
    public string channelName = "BLU";
    [Min(0)] public int units = 1;
}

[DisallowMultipleComponent]
[AddComponentMenu("3D Printer/Printer 3D Machine")]
public class Printer3DMachine : MonoBehaviour
{
    // ------------------------------------------------------------------------------------ references
    [Header("References (wired by Tools > 3D Printer > Build Printer Rig)")]
    [Tooltip("Material ledger. Without it nothing can be paid for and every job is refused.")]
    public PrinterFilament filament;

    [Tooltip("The recycling hatch. Optional: only used so the CRT can report a deposit as it lands.")]
    public PrinterIntake intake;

    [Tooltip("The computer's disk drive. Optional: the machine only needs it so a browse key can put " +
             "the blueprint page away. The drive is the one that pushes work this way, not the other " +
             "way round - see InstallBlueprint.")]
    public PrinterDiskDrive diskDrive;

    [Tooltip("Gripper the finished part has to fit. Used ONLY to read MaxGraspWidth for the pre-flight " +
             "check; the machine never writes to it.")]
    public RobotArmGripper gripper;

    [Header("Moving parts (children of the printer root, driven in its local frame)")]
    [Tooltip("The printer root. Its lossyScale converts the tuning fields below from metres into the " +
             "local units the children's localPosition is expressed in.")]
    public Transform printerRoot;

    [Tooltip("EXP_Print_Bed. Shuttles along the root's local Y.")]
    public Transform printBed;

    [Tooltip("EXP_X_Gantry. Climbs along the root's local Z, which is world up.")]
    public Transform xGantry;

    [Tooltip("EXP_Print_Head. Climbs with the gantry and sweeps along the root's local X.")]
    public Transform printHead;

    [Tooltip("EXP_Filament_Spools. Spun about its own local X while the machine is running.")]
    public Transform filamentSpools;

    [Tooltip("Where a print grows: a child of the bed, levelled to world up, sitting on the bed's top " +
             "face. It shuttles WITH the bed, which is why the growing part rides along.")]
    public Transform printAnchor;

    [Tooltip("Parts are re-parented here when they finish, so a dynamic Rigidbody is not a child of a " +
             "moving bed. Leave empty and they are parented to the scene root instead.")]
    public Transform finishedPartsParent;

    [Header("Console keys (read for the CRT's arrow highlights)")]
    public PrinterButton previousButton;
    public PrinterButton selectButton;
    public PrinterButton nextButton;

    // ------------------------------------------------------------------------------------- catalogue
    [Header("Catalogue")]
    [Tooltip("Grams of filament one recipe unit costs.")]
    public float gramsPerUnit = 25f;

    [Tooltip("Everything this machine knows how to print. Order is the order the arrows walk.")]
    public PrinterModel[] catalogue;

    [Tooltip("Index the CRT is showing. Persisted, so a scene reopens on the model you left it on.")]
    public int selected;

    [Tooltip("Material used when the chosen filament channel has no printMaterial of its own. The " +
             "builder gives every channel a real material, so this is only the safety net - it is used " +
             "as-is, never instanced and tinted, because a per-part material instance would leak.")]
    public Material fallbackPartMaterial;

    [Tooltip("Layer the finished part is put on. 0 (Default) is what the bench props use and what the " +
             "gripper's grabbableMask accepts.")]
    [Range(0, 31)] public int finishedPartLayer;

    // ---------------------------------------------------------------------------------------- motion
    [Header("Motion (metres and hertz, in the printer root's local frame)")]
    [Tooltip("How far the print head swings either side of centre along the gantry bar.")]
    [Range(0f, 0.25f)] public float headSweep = 0.085f;

    [Tooltip("Head sweeps per second. This is a cosmetic rate, not tied to the layer count.")]
    [Range(0.05f, 4f)] public float headSweepHz = 0.55f;

    [Tooltip("How far the bed shuttles either side of centre. The bed is 43 cm deep, so much past " +
             "0.12 starts to look like it is coming off its rails.")]
    [Range(0f, 0.2f)] public float bedShuttle = 0.075f;

    [Tooltip("Bed shuttles per second. Deliberately slower than the head: two motions at the same rate " +
             "read as one motion.")]
    [Range(0.02f, 2f)] public float bedShuttleHz = 0.21f;

    [Tooltip("Degrees per second the filament spools turn while the machine is running.")]
    public float spoolDegreesPerSecond = 95f;

    [Tooltip("How far above the top layer the nozzle rides. Keeps the head from visibly intersecting " +
             "the part it is building.")]
    [Range(0f, 0.05f)] public float nozzleLift = 0.004f;

    [Tooltip("Seconds the head and bed take to slide back to centre when a job ends.")]
    [Range(0.1f, 5f)] public float parkSeconds = 1.2f;

    // ----------------------------------------------------------------------------------------- cycle
    [Header("Cycle")]
    [Tooltip("Seconds of heating before the first layer. Pure theatre, but it is what makes Select " +
             "feel like it commanded a machine rather than spawned an object.")]
    [Range(0f, 10f)] public float warmupSeconds = 2.2f;

    [Tooltip("How far the finished part must be carried from the bed before the machine calls the bed " +
             "clear and returns to Idle.")]
    [Range(0.02f, 0.6f)] public float clearedDistance = 0.14f;

    [Tooltip("Seconds a status line stays on the CRT before it reverts to the normal prompt.")]
    [Range(0.5f, 12f)] public float messageSeconds = 3.5f;

    [Tooltip("Log every state change and every refusal to the console. On by default: this is the only " +
             "way to tell a refused job from a broken one without watching the CRT.")]
    public bool logStateChanges = true;

    // ==================================================================================== runtime state
    PrinterState _state = PrinterState.Idle;
    float _stateTime;

    float _printTimer;
    float _printLength = 1f;
    int _layersBuilt;
    bool _usingPrintMesh;               // this job draws a ready-made mesh, not the procedural shape
    float _printScale = 1f;             // uniform scale that brings that mesh down to model.width

    PrinterModel _job;              // the model being printed; null when idle
    int _jobChannel = -1;
    float _jobGrams;

    GameObject _partObject;
    MeshFilter _partFilter;
    MeshRenderer _partRenderer;
    Mesh _partMesh;

    Grabbable _finishedPart;
    Vector3 _finishedAtWorld;

    Vector3 _bedRest, _gantryRest, _headRest;
    Vector3 _spoolRestEuler;
    float _spoolAngle;
    float _sweepPhase, _shufflePhase;
    float _park01 = 1f;             // 1 = fully parked at centre

    string _message = "";
    float _messageUntil = -1f;

    static readonly List<Vector3> s_wireA = new List<Vector3>(1024);
    static readonly List<Vector3> s_wireB = new List<Vector3>(1024);

    // ========================================================================================= public
    /// <summary>What the machine is doing right now.</summary>
    public PrinterState State { get { return _state; } }

    /// <summary>Seconds spent in the current state.</summary>
    public float StateTime { get { return _stateTime; } }

    /// <summary>Print progress, 0 .. 1. Warm-up counts as 0; a finished part reads 1.</summary>
    public float Progress01
    {
        get
        {
            if (_state == PrinterState.Printing) return Mathf.Clamp01(_printTimer / Mathf.Max(0.01f, _printLength));
            if (_state == PrinterState.Ready) return 1f;
            return 0f;
        }
    }

    /// <summary>Warm-up progress, 0 .. 1. Zero outside Warmup.</summary>
    public float Warmup01
    {
        get
        {
            if (_state != PrinterState.Warmup) return 0f;
            return Mathf.Clamp01(_stateTime / Mathf.Max(0.01f, warmupSeconds));
        }
    }

    /// <summary>Layers extruded so far, and how many the job has in total.</summary>
    public int LayersBuilt { get { return _layersBuilt; } }

    public int LayersTotal { get { return (_job != null) ? _job.layers : 0; } }

    /// <summary>Seconds left on the current print. Zero when not printing.</summary>
    public float SecondsRemaining
    {
        get
        {
            if (_state == PrinterState.Warmup) return Mathf.Max(0f, warmupSeconds - _stateTime) + _printLength;
            if (_state != PrinterState.Printing) return 0f;
            return Mathf.Max(0f, _printLength - _printTimer);
        }
    }

    /// <summary>How many models the catalogue holds.</summary>
    public int ModelCount { get { return (catalogue != null) ? catalogue.Length : 0; } }

    /// <summary>The model the CRT is showing, or null on an empty catalogue.</summary>
    public PrinterModel SelectedModel
    {
        get
        {
            if (ModelCount == 0) return null;
            return catalogue[Mathf.Clamp(selected, 0, catalogue.Length - 1)];
        }
    }

    /// <summary>The model being printed, or null when the machine is idle.</summary>
    public PrinterModel ActiveJob { get { return _job; } }

    /// <summary>Filament channel the active job is drawing from, or -1.</summary>
    public int ActiveChannel { get { return _jobChannel; } }

    /// <summary>Grams the selected model would cost. Zero on an empty catalogue.</summary>
    public float SelectedCostGrams
    {
        get
        {
            PrinterModel m = SelectedModel;
            if (m == null || filament == null) return 0f;
            if (HasRecipe(m)) return RecipeTotalGrams(m);
            return filament.CostForVolume(PrinterShape.Volume(m.kind, m.width, m.height, m.layers, m.ResolvedSides));
        }
    }

    static bool HasRecipe(PrinterModel m) { return m != null && m.recipe != null && m.recipe.Length > 0; }

    float RecipeTotalGrams(PrinterModel m)
    {
        float g = 0f;
        for (int i = 0; i < m.recipe.Length; i++) g += m.recipe[i].units * gramsPerUnit;
        return g;
    }

    /// <summary>Filament channel index for a name, case-insensitive. -1 when there is no such colour.</summary>
    public int ChannelByName(string name)
    {
        if (filament == null || string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < filament.ChannelCount; i++)
        {
            PrinterFilament.Channel c = filament.GetChannel(i);
            if (c != null && string.Equals(c.name, name, System.StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    /// <summary>"4xBLU 2xRED 1xYEL", or "" when the model is priced by volume. For the CRT.</summary>
    public string RecipeText(PrinterModel m)
    {
        if (!HasRecipe(m)) return "";
        string s = "";
        for (int i = 0; i < m.recipe.Length; i++)
        {
            if (m.recipe[i].units <= 0) continue;
            if (s.Length > 0) s += " ";
            s += m.recipe[i].units + "x" + m.recipe[i].channelName;
        }
        return s;
    }

    /// <summary>Every colour in the recipe is in stock. Names the first one that is not.</summary>
    bool RecipeAffordable(PrinterModel m, out string missing)
    {
        missing = "";
        for (int i = 0; i < m.recipe.Length; i++)
        {
            MaterialUnit u = m.recipe[i];
            if (u.units <= 0) continue;
            int ch = ChannelByName(u.channelName);
            if (ch < 0) { missing = "NO " + u.channelName; return false; }
            if (filament.Grams(ch) < u.units * gramsPerUnit) { missing = "NEED " + u.channelName; return false; }
        }
        return true;
    }

    /// <summary>Channel the selected model would print from, or -1 when nothing can pay for it.</summary>
    public int SelectedAffordableChannel
    {
        get
        {
            if (filament == null) return -1;
            PrinterModel sel = SelectedModel;
            if (HasRecipe(sel))
            {
                // A recipe draws from several colours at once, so "the channel" only decides what the
                // finished part is MADE of. First listed colour wins - it is the one the player sees.
                string why;
                if (!RecipeAffordable(sel, out why)) return -1;
                return ChannelByName(sel.recipe[0].channelName);
            }
            return filament.ChannelThatCanAfford(SelectedCostGrams);
        }
    }

    /// <summary>False when no single filament channel holds enough for the selected model.</summary>
    public bool CanAffordSelected { get { return SelectedAffordableChannel >= 0; } }

    /// <summary>Widest chord of the selected model, metres - what the jaw would have to clear.</summary>
    public float SelectedWidthAcross
    {
        get
        {
            PrinterModel m = SelectedModel;
            if (m == null) return 0f;
            return PrinterShape.MaxChordWidth(m.kind, m.width, m.height, m.layers, m.ResolvedSides);
        }
    }

    /// <summary>Widest part the arm can lift, metres. Zero until the gripper has calibrated its jaw.</summary>
    public float ArmMaxGraspWidth
    {
        get { return (gripper != null && gripper.IsReady) ? gripper.MaxGraspWidth : 0f; }
    }

    /// <summary>A finished part is still sitting on the bed.</summary>
    public bool BedOccupied { get { return _finishedPart != null; } }

    /// <summary>Transient status line for the CRT, or "" when there is nothing to say.</summary>
    public string StatusMessage { get { return (Time.time < _messageUntil) ? _message : ""; } }

    /// <summary>
    /// A chunky wireframe cage of a PREFAB, in the same centred convention PrinterShape.BuildWireEdges
    /// produces, so the CRT draws it with no changes of its own.
    ///
    /// The chassis is 139 renderers and ~31 000 triangles. Its real edges on a postcard-sized CRT are
    /// both unreadable and far too slow, so vertices are snapped to a coarse grid and edges are
    /// deduplicated ON THE SNAPPED positions: every road wheel and all 62 track links collapse into a
    /// handful of lines and the silhouette survives, which is all that has to. The operator is
    /// identifying the part, not inspecting it.
    ///
    /// The fill factor exists because PrinterScreen draws at a FIXED fraction of the panel rather than
    /// fitting to bounds, so a long flat part normalised by its longest axis would sit small in frame.
    /// </summary>
    static bool BuildPrefabWire(GameObject prefab, List<Vector3> outA, List<Vector3> outB)
    {
        outA.Clear();
        outB.Clear();

        const int GRID = 14;
        const int MAX_EDGES = 420;
        const float FILL = 1.7f;

        var filters = prefab.GetComponentsInChildren<MeshFilter>(true);
        if (filters.Length == 0) return false;

        Matrix4x4 rootInv = prefab.transform.worldToLocalMatrix;
        Bounds bb = new Bounds();
        bool first = true;
        foreach (MeshFilter mf in filters)
        {
            if (mf.sharedMesh == null) continue;
            Bounds lb = mf.sharedMesh.bounds;
            Matrix4x4 m = rootInv * mf.transform.localToWorldMatrix;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c = lb.center + new Vector3(
                    ((i & 1) == 0 ? -lb.extents.x : lb.extents.x),
                    ((i & 2) == 0 ? -lb.extents.y : lb.extents.y),
                    ((i & 4) == 0 ? -lb.extents.z : lb.extents.z));
                Vector3 q = m.MultiplyPoint3x4(c);
                if (first) { bb = new Bounds(q, Vector3.zero); first = false; } else bb.Encapsulate(q);
            }
        }
        if (first) return false;

        float span = Mathf.Max(bb.size.x, Mathf.Max(bb.size.y, bb.size.z));
        if (span <= 1e-6f) return false;
        float inv = FILL / span;

        var seen = new HashSet<long>();
        var edges = new List<KeyValuePair<Vector3, Vector3>>();

        foreach (MeshFilter mf in filters)
        {
            UnityEngine.Mesh mesh = mf.sharedMesh;
            if (mesh == null) continue;
            // An imported mesh is CPU-readable in the editor and NOT at runtime unless Read/Write is
            // ticked on the model. Touching .vertices anyway throws once per mesh per frame - 139 of
            // them here - so this check is the difference between a preview and a console that scrolls
            // faster than it can be read.
            if (!mesh.isReadable) continue;

            Matrix4x4 m = rootInv * mf.transform.localToWorldMatrix;
            Vector3[] verts = mesh.vertices;
            int[] tris = mesh.triangles;

            for (int k = 0; k < tris.Length; k += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    int i0 = tris[k + e], i1 = tris[k + (e + 1) % 3];
                    Vector3 p0 = SnapWire((m.MultiplyPoint3x4(verts[i0]) - bb.center) * inv, GRID);
                    Vector3 p1 = SnapWire((m.MultiplyPoint3x4(verts[i1]) - bb.center) * inv, GRID);
                    if (p0 == p1) continue;

                    long a = WireKey(p0, GRID), b = WireKey(p1, GRID);
                    long key = a < b ? (a * 1000003L + b) : (b * 1000003L + a);
                    if (!seen.Add(key)) continue;
                    edges.Add(new KeyValuePair<Vector3, Vector3>(p0, p1));
                }
            }
        }
        if (edges.Count == 0) return false;

        int stride = Mathf.Max(1, Mathf.CeilToInt(edges.Count / (float)MAX_EDGES));
        for (int i = 0; i < edges.Count; i += stride)
        {
            outA.Add(edges[i].Key);
            outB.Add(edges[i].Value);
        }
        return outA.Count > 0;
    }

    static Vector3 SnapWire(Vector3 v, int grid)
    {
        return new Vector3(Mathf.Round(v.x * grid) / grid,
                           Mathf.Round(v.y * grid) / grid,
                           Mathf.Round(v.z * grid) / grid);
    }

    static long WireKey(Vector3 v, int grid)
    {
        long x = (long)Mathf.Round(v.x * grid) + 512;
        long y = (long)Mathf.Round(v.y * grid) + 512;
        long z = (long)Mathf.Round(v.z * grid) + 512;
        return (x << 40) | (y << 20) | z;
    }

    /// <summary>Wireframe for a catalogue entry's CRT preview, built on first use.</summary>
    public void GetPreviewWire(PrinterModel model, out Vector3[] a, out Vector3[] b)
    {
        a = null;
        b = null;
        if (model == null) return;

        if (model.wireA == null || model.wireB == null)
        {
            if (model.previewPrefab == null || !BuildPrefabWire(model.previewPrefab, s_wireA, s_wireB))
            {
                // Deliberately coarse: five layers and a low side count is what gives the reference
                // artwork's chunky cage. The real part is built at the model's own resolution.
                int previewLayers = Mathf.Clamp(model.layers / 4, 3, 6);
                int previewSides = (model.kind == PrinterShapeKind.Box) ? 4 : 10;
                PrinterShape.BuildWireEdges(model.kind, model.width, model.height,
                                            previewLayers, previewSides, s_wireA, s_wireB);
            }
            model.wireA = s_wireA.ToArray();
            model.wireB = s_wireB.ToArray();
        }

        a = model.wireA;
        b = model.wireB;
    }

    // =================================================================================== console input
    /// <summary>
    /// A console key bottomed out. This is the ONLY way the machine is commanded; there is no keyboard
    /// path, because the brief asks for keys the arm presses and a second, invisible way in would make
    /// the arm's job optional.
    /// </summary>
    public void OnConsoleButton(PrinterButtonAction action, PrinterButton source)
    {
        switch (action)
        {
            case PrinterButtonAction.Previous: DismissDiskPage(); Step(-1); break;
            case PrinterButtonAction.Next: DismissDiskPage(); Step(1); break;
            case PrinterButtonAction.Select: TryStartPrint(); break;
        }
    }

    void DismissDiskPage()
    {
        if (diskDrive != null) diskDrive.DismissPage();
    }

    // =================================================================================== blueprints
    /// <summary>
    /// Adds a blueprint read off a disk to the catalogue and selects it, so the thing the player just
    /// put into the computer is the thing on the screen when they look up.
    ///
    /// The entry is taken BY REFERENCE, not copied. The disk owns the only authored instance and the
    /// catalogue is the machine's list of what it can build; sharing one object means editing the disk
    /// in the inspector mid-session edits what the printer builds, which while debugging is the whole
    /// point. The wireframe cache on PrinterModel is derived data and is happy to be shared.
    ///
    /// Re-reading a disk is not an error and does not duplicate the entry: the same name already in the
    /// catalogue is simply selected again.
    /// </summary>
    public bool InstallBlueprint(PrinterModel model, string sourceLabel)
    {
        if (model == null)
        {
            Say("DISK UNREADABLE");
            return false;
        }

        if (catalogue == null) catalogue = new PrinterModel[0];

        int existing = IndexOfModel(model);
        if (existing >= 0)
        {
            selected = existing;
            Say("ALREADY INSTALLED");
            return false;
        }

        PrinterModel[] grown = new PrinterModel[catalogue.Length + 1];
        System.Array.Copy(catalogue, grown, catalogue.Length);
        grown[catalogue.Length] = model;
        catalogue = grown;
        selected = catalogue.Length - 1;

        Say("BLUEPRINT LOADED");
        if (logStateChanges)
            Debug.Log("[Printer3DMachine] Installed blueprint '" + model.displayName + "' from " +
                      (string.IsNullOrEmpty(sourceLabel) ? "a disk" : sourceLabel) + ". Catalogue is now " +
                      catalogue.Length + " entries.", this);
        return true;
    }

    /// <summary>Catalogue slot holding this model, matched by reference first and then by name.</summary>
    public int IndexOfModel(PrinterModel model)
    {
        if (catalogue == null || model == null) return -1;

        for (int i = 0; i < catalogue.Length; i++)
            if (catalogue[i] == model) return i;

        if (string.IsNullOrEmpty(model.displayName)) return -1;
        for (int i = 0; i < catalogue.Length; i++)
            if (catalogue[i] != null &&
                string.Equals(catalogue[i].displayName, model.displayName,
                              System.StringComparison.OrdinalIgnoreCase)) return i;

        return -1;
    }

    void Step(int delta)
    {
        if (_state == PrinterState.Warmup || _state == PrinterState.Printing)
        {
            Say("BUSY - PRINTING");
            return;
        }
        if (ModelCount == 0)
        {
            Say("CATALOGUE EMPTY");
            return;
        }

        int n = catalogue.Length;
        selected = ((selected + delta) % n + n) % n;           // wraps both ways
        PrinterModel m = SelectedModel;
        if (m != null) Say(m.displayName);
    }

    /// <summary>Public so a debug button or a test can start a job without going through a key.</summary>
    public bool TryStartPrint()
    {
        if (_state == PrinterState.Warmup || _state == PrinterState.Printing)
        {
            Say("ALREADY PRINTING");
            return false;
        }

        if (_state == PrinterState.Ready || _finishedPart != null)
        {
            Say("REMOVE THE PART");
            return false;
        }

        PrinterModel m = SelectedModel;
        if (m == null)
        {
            Say("CATALOGUE EMPTY");
            return false;
        }

        if (printAnchor == null)
        {
            Say("NO PRINT BED");
            Debug.LogError("[Printer3DMachine] printAnchor is not wired - run Tools > 3D Printer > " +
                           "Build Printer Rig.", this);
            return false;
        }

        // Pre-flight: an object the arm cannot lift is worse than no object, so refuse it up front.
        float armWidth = ArmMaxGraspWidth;
        // For a ready-made mesh the procedural chord is a fiction - it describes a box the machine is
        // not going to build. Measure the mesh that IS going to be built, scaled the way it will be.
        float partWidth;
        if (m.printMesh != null)
        {
            Bounds mb = m.printMesh.bounds;
            float longest = Mathf.Max(mb.size.x, mb.size.z);
            float f = (longest > 1e-5f) ? m.width / longest : 1f;
            partWidth = Mathf.Max(mb.size.x, mb.size.z) * f;      // the widest horizontal span, in metres
        }
        else partWidth = PrinterShape.MaxChordWidth(m.kind, m.width, m.height, m.layers, m.ResolvedSides);

        // A ready-made mesh is sized deliberately by whoever set 'width', so an oversize one is a
        // decision rather than an accident and the machine builds it. The original rule stands for
        // procedural shapes, where an oversize part really is just a bad number: there, refusing up
        // front beats producing something the arm can see, highlight and then fail to lift.
        if (m.printMesh != null) armWidth = 0f;
        if (armWidth > 0f && partWidth > armWidth)
        {
            Say("TOO WIDE FOR ARM");
            if (logStateChanges)
                Debug.LogWarning("[Printer3DMachine] Refused " + m.displayName + ": " +
                                 (partWidth * 1000f).ToString("F1") + " mm across, jaw takes " +
                                 (armWidth * 1000f).ToString("F1") + " mm.", this);
            return false;
        }

        if (filament == null)
        {
            Say("NO FILAMENT UNIT");
            return false;
        }

        float cost;
        int channel;

        if (HasRecipe(m))
        {
            string missing;
            if (!RecipeAffordable(m, out missing))
            {
                Say(missing);
                if (logStateChanges)
                    Debug.Log("[Printer3DMachine] Refused " + m.displayName + ": recipe " + RecipeText(m) +
                              " - " + missing, this);
                return false;
            }

            // Checked in full BEFORE a single gram is spent: a partial deduction would eat the player's
            // filament and still refuse the print, which is the worst of both outcomes.
            for (int i = 0; i < m.recipe.Length; i++)
            {
                MaterialUnit u = m.recipe[i];
                if (u.units <= 0) continue;
                filament.Spend(ChannelByName(u.channelName), u.units * gramsPerUnit);
            }

            cost = RecipeTotalGrams(m);
            channel = ChannelByName(m.recipe[0].channelName);
        }
        else
        {
            cost = filament.CostForVolume(PrinterShape.Volume(m.kind, m.width, m.height, m.layers, m.ResolvedSides));
            channel = filament.ChannelThatCanAfford(cost);
            if (channel < 0)
            {
                Say("NOT ENOUGH FILAMENT");
                if (logStateChanges)
                    Debug.Log("[Printer3DMachine] Refused " + m.displayName + ": needs " +
                              cost.ToString("F0") + " g, best channel holds " +
                              filament.Grams(filament.RichestChannel).ToString("F0") + " g.", this);
                return false;
            }

            if (!filament.Spend(channel, cost))
            {
                Say("NOT ENOUGH FILAMENT");
                return false;
            }
        }

        _job = m;
        _jobChannel = channel;
        _jobGrams = cost;
        _printLength = Mathf.Max(0.5f, m.printSeconds);
        _printTimer = 0f;
        _layersBuilt = 0;

        SpawnPartObject(m, channel);
        SetState(PrinterState.Warmup, "Select");
        Say("HEATING");
        return true;
    }

    /// <summary>Abandon the current job. The filament is NOT refunded - see the header.</summary>
    public void CancelPrint()
    {
        if (_state != PrinterState.Warmup && _state != PrinterState.Printing) return;

        DestroyPartObject();
        _job = null;
        _jobChannel = -1;
        SetState(PrinterState.Idle, "CancelPrint");
        Say("CANCELLED");
    }

    // ========================================================================================== setup
    void Reset()
    {
        ResolveLocal();
    }

    void OnValidate()
    {
        // LOCAL references only: Unity forbids scene-wide object searches while it is serialising, and
        // OnValidate runs inside that window on every domain reload.
        ResolveLocal();
        if (catalogue != null && catalogue.Length > 0)
            selected = Mathf.Clamp(selected, 0, catalogue.Length - 1);
        else
            selected = 0;
    }

    void Awake()
    {
        ResolveScene();

        if (printBed != null) _bedRest = printBed.localPosition;
        if (xGantry != null) _gantryRest = xGantry.localPosition;
        if (printHead != null) _headRest = printHead.localPosition;
        if (filamentSpools != null) _spoolRestEuler = filamentSpools.localEulerAngles;

        _partMesh = new Mesh();
        _partMesh.name = "PrintedPart (runtime)";
        _partMesh.MarkDynamic();
        _partMesh.hideFlags = HideFlags.DontSave;
    }

    void OnDestroy()
    {
        if (_partMesh != null) Destroy(_partMesh);
    }

    void ResolveLocal()
    {
        if (printerRoot == null) printerRoot = transform;
        if (filament == null) filament = GetComponent<PrinterFilament>();

        if (printerRoot == null) return;
        if (printBed == null) printBed = printerRoot.Find("EXP_Print_Bed");
        if (xGantry == null) xGantry = printerRoot.Find("EXP_X_Gantry");
        if (printHead == null) printHead = printerRoot.Find("EXP_Print_Head");
        if (filamentSpools == null) filamentSpools = printerRoot.Find("EXP_Filament_Spools");
    }

    void ResolveScene()
    {
        ResolveLocal();
        if (filament == null) filament = FindAnyObjectByType<PrinterFilament>();
        if (intake == null) intake = FindAnyObjectByType<PrinterIntake>();
        if (gripper == null) gripper = FindAnyObjectByType<RobotArmGripper>();
    }

    // ========================================================================================== frame
    void Update()
    {
        float dt = Time.deltaTime;
        _stateTime += dt;

        switch (_state)
        {
            case PrinterState.Warmup: StepWarmup(dt); break;
            case PrinterState.Printing: StepPrinting(dt); break;
            case PrinterState.Ready: StepReady(dt); break;
            default: StepIdle(dt); break;
        }

        DriveMechanism(dt);
    }

    void StepIdle(float dt)
    {
        _park01 = Mathf.MoveTowards(_park01, 1f, dt / Mathf.Max(0.05f, parkSeconds));
    }

    void StepWarmup(float dt)
    {
        _park01 = Mathf.MoveTowards(_park01, 1f, dt / Mathf.Max(0.05f, parkSeconds));
        if (_stateTime >= warmupSeconds) SetState(PrinterState.Printing, "warm");
    }

    void StepPrinting(float dt)
    {
        _park01 = Mathf.MoveTowards(_park01, 0f, dt / Mathf.Max(0.05f, parkSeconds * 0.5f));
        _printTimer += dt;

        // The part gains geometry once per layer, never per frame: rebuilding a few thousand vertices
        // sixty times a second to show the same shape would be pure waste.
        int want = Mathf.Clamp(Mathf.CeilToInt(Progress01 * _job.layers), 0, _job.layers);
        if (want != _layersBuilt)
        {
            _layersBuilt = want;
            RebuildPartMesh();
        }
        if (_usingPrintMesh) ApplyPrintMeshGrowth(Progress01);

        if (_printTimer >= _printLength) FinishPrint();
    }

    void StepReady(float dt)
    {
        _park01 = Mathf.MoveTowards(_park01, 1f, dt / Mathf.Max(0.05f, parkSeconds));

        if (_finishedPart == null)
        {
            SetState(PrinterState.Idle, "part gone");
            return;
        }

        Vector3 d = _finishedPart.transform.position - _finishedAtWorld;
        d.y = 0f;
        if (d.magnitude >= clearedDistance)
        {
            _finishedPart = null;
            SetState(PrinterState.Idle, "bed cleared");
        }
    }

    // ===================================================================================== mechanism
    /// <summary>
    /// Poses the bed, gantry, head and spools. Runs every frame in every state, so that a machine that
    /// has just finished a job slides home instead of snapping there.
    /// </summary>
    void DriveMechanism(float dt)
    {
        float scale = (printerRoot != null) ? Mathf.Abs(printerRoot.lossyScale.x) : 1f;
        if (scale < 1e-5f) scale = 1f;

        bool running = (_state == PrinterState.Warmup || _state == PrinterState.Printing);

        // Spools turn while the machine is running and coast to a stop after.
        if (filamentSpools != null)
        {
            float rate = running ? spoolDegreesPerSecond : spoolDegreesPerSecond * (1f - _park01);
            _spoolAngle += rate * dt;
            if (_spoolAngle > 360f) _spoolAngle -= 360f;
            filamentSpools.localEulerAngles = new Vector3(_spoolRestEuler.x + _spoolAngle,
                                                          _spoolRestEuler.y, _spoolRestEuler.z);
        }

        // Sweep phases only advance while printing, so a parked machine is genuinely still.
        if (_state == PrinterState.Printing)
        {
            _sweepPhase += dt * headSweepHz;
            _shufflePhase += dt * bedShuttleHz;
        }

        float travel = 1f - _park01;                            // 0 parked .. 1 at full amplitude

        // Triangle wave for the head: a real gantry runs at constant speed and reverses, and a sine
        // here reads as the nozzle slowing down in the middle of the bed for no reason.
        float tri = Mathf.PingPong(_sweepPhase * 2f, 2f) - 1f;
        float sweepLocal = tri * (headSweep / scale) * travel;
        float shuttleLocal = Mathf.Sin(_shufflePhase * 2f * Mathf.PI) * (bedShuttle / scale) * travel;

        float riseLocal = 0f;
        if (_job != null && (_state == PrinterState.Printing || _state == PrinterState.Warmup))
        {
            float built = (_job.layers > 0) ? (_layersBuilt / (float)_job.layers) * _job.height : 0f;
            riseLocal = (built + nozzleLift) / scale;
        }

        if (printBed != null)
            printBed.localPosition = _bedRest + new Vector3(0f, shuttleLocal, 0f);

        if (xGantry != null)
            xGantry.localPosition = _gantryRest + new Vector3(0f, 0f, riseLocal);

        if (printHead != null)
            printHead.localPosition = _headRest + new Vector3(sweepLocal, 0f, riseLocal);
    }

    // ==================================================================================== the part
    void SpawnPartObject(PrinterModel model, int channel)
    {
        DestroyPartObject();

        _partObject = new GameObject("PrintInProgress");
        _partObject.transform.SetParent(printAnchor, false);
        _partObject.transform.localPosition = Vector3.zero;
        _partObject.transform.localRotation = Quaternion.identity;
        _partObject.transform.localScale = Vector3.one;
        _partObject.layer = Mathf.Clamp(finishedPartLayer, 0, 31);

        _partFilter = _partObject.AddComponent<MeshFilter>();
        _partRenderer = _partObject.AddComponent<MeshRenderer>();
        _partRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;

        _usingPrintMesh = model.printMesh != null;
        if (_usingPrintMesh)
        {
            _partFilter.sharedMesh = model.printMesh;
            _partRenderer.sharedMaterial = (model.printMaterial != null) ? model.printMaterial : MaterialFor(channel);

            // Scale by the mesh's own bounds so 'width' keeps meaning the same thing it means for every
            // procedural shape: the grams, the jaw-clearance check and the gripper's reach all read that
            // one number, and a ready-made mesh authored at 4.5 m would break all three at once.
            Bounds mb = model.printMesh.bounds;
            float longest = Mathf.Max(mb.size.x, mb.size.z);
            float s = (printAnchor != null) ? Mathf.Abs(printAnchor.lossyScale.x) : 1f;
            if (s < 1e-5f) s = 1f;
            _printScale = (longest > 1e-5f) ? (model.width / s) / longest : 1f;

            _layersBuilt = 0;
            ApplyPrintMeshGrowth(0f);
        }
        else
        {
            _partFilter.sharedMesh = _partMesh;
            _partRenderer.sharedMaterial = MaterialFor(channel);
            _partObject.transform.localScale = Vector3.one;
            _printScale = 1f;
            _layersBuilt = 0;
            RebuildPartMesh();
        }
    }

    Material MaterialFor(int channel)
    {
        PrinterFilament.Channel c = (filament != null) ? filament.GetChannel(channel) : null;
        if (c != null && c.printMaterial != null) return c.printMaterial;
        return fallbackPartMaterial;
    }

    /// <summary>
    /// Reveals a ready-made print mesh by growing it up off the bed. Scaling, not clipping: a clip plane
    /// needs a shader this project does not have, and the mesh's pivot is at its own base, so scaling Y
    /// about it IS growth from the bed. Verified by measurement rather than assumed - the underside sits
    /// still and only the top rises.
    /// </summary>
    void ApplyPrintMeshGrowth(float t01)
    {
        if (_partObject == null) return;
        float f = Mathf.Max(0.02f, Mathf.Clamp01(t01));
        _partObject.transform.localScale = new Vector3(_printScale, _printScale * f, _printScale);
    }

    void RebuildPartMesh()
    {
        // A ready-made mesh has nothing to rebuild - its geometry is final from the first frame and only
        // the reveal changes. Letting the procedural builder run here would overwrite it every layer.
        if (_usingPrintMesh) return;
        if (_partMesh == null || _job == null) return;

        // The anchor is built with unit lossy scale, but a printer that someone rescales must still
        // produce a real-sized part, so the mesh is authored in the anchor's own units.
        float s = (printAnchor != null) ? Mathf.Abs(printAnchor.lossyScale.x) : 1f;
        if (s < 1e-5f) s = 1f;

        PrinterShape.Build(_partMesh, _job.kind, _job.width / s, _job.height / s,
                           _job.layers, _layersBuilt, _job.ResolvedSides);
    }

    void DestroyPartObject()
    {
        if (_partObject != null) Destroy(_partObject);
        _partObject = null;
        _partFilter = null;
        _partRenderer = null;
    }

    /// <summary>
    /// Turn the growing mesh into something RobotArmGripper will pick up. The ORDER of these steps is
    /// the contract with Grabbable - see the header. Getting it wrong produces a part the arm can see
    /// and cannot grab, which looks exactly like a bug in the arm.
    /// </summary>
    void FinishPrint()
    {
        if (_job == null || _partObject == null)
        {
            SetState(PrinterState.Idle, "no part");
            return;
        }

        // 1. FINAL MESH. Full layer count, whatever rounding did to the last frame's progress.
        _layersBuilt = _job.layers;
        RebuildPartMesh();

        Mesh owned;
        if (_usingPrintMesh)
        {
            // No copy: a ready-made mesh is a shared ASSET this machine only ever reads, unlike the
            // runtime mesh below which is rewritten by the next job. Copying it would leak 29 000
            // vertices per print for nothing.
            ApplyPrintMeshGrowth(1f);
            owned = _job.printMesh;
        }
        else
        {
            // The runtime mesh is shared with the next print, so the part keeps its own copy.
            owned = Instantiate(_partMesh);
            owned.name = "Printed_" + _job.displayName;
            _partFilter.sharedMesh = owned;
        }

        GameObject go = _partObject;
        go.name = "Printed_" + _job.displayName;

        // 2. FINAL PARENT AND SCALE, before anything measures it. A dynamic body must not be a child
        //    of a bed that shuttles on the next job.
        Transform parent = (finishedPartsParent != null) ? finishedPartsParent : null;
        go.transform.SetParent(parent, true);

        // 3. FINAL MATERIAL. Grabbable caches the renderer's shared colour in Awake for its highlight.
        //    A print mesh with its own material keeps it: that material IS what the part is meant to
        //    look like, and repainting it the filament colour would undo the point of supplying one.
        if (!_usingPrintMesh || _job.printMaterial == null)
            _partRenderer.sharedMaterial = MaterialFor(_jobChannel);

        // 4. COLLIDER. Grabbable takes GetComponentsInChildren<Collider> once, in Awake.
        //    Local-space bounds, and the part object carries the print scale - so the collider is
        //    authored in the same space the renderer is and needs no scaling of its own.
        Bounds b = owned.bounds;
        if (!_usingPrintMesh && _job.kind == PrinterShapeKind.Sphere)
        {
            SphereCollider sc = go.AddComponent<SphereCollider>();
            sc.center = b.center;
            sc.radius = Mathf.Max(b.extents.x, Mathf.Max(b.extents.y, b.extents.z));
        }
        else
        {
            BoxCollider bc = go.AddComponent<BoxCollider>();
            bc.center = b.center;
            bc.size = b.size;
        }

        // 5. RIGIDBODY. Grabbable takes GetComponentInParent<Rigidbody> once, in Awake, and the gripper
        //    reparents Grabbable.BodyTransform - so the body has to be on this object, not above it.
        // Judged on the part that actually came out, not on the setting that produced it. Anything wider
        // than the jaw can open is furniture: it stays put and is not offered to the gripper, because a
        // part that is highlighted, descended on and then not lifted reads as a broken arm rather than
        // as an oversize object.
        float worldWidth = Mathf.Max(_partRenderer.bounds.size.x, _partRenderer.bounds.size.z);
        float jaw = ArmMaxGraspWidth;
        bool tooBigToHandle = jaw > 0f && worldWidth > jaw;

        Rigidbody rb = go.AddComponent<Rigidbody>();
        rb.mass = Mathf.Max(0.005f, _jobGrams * 0.001f);        // grams -> kilograms
        rb.useGravity = !tooBigToHandle;
        rb.isKinematic = tooBigToHandle;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        // Collision detection is left at Discrete on purpose: RobotArmGripper forces isKinematic true
        // the moment it picks the part up, and PhysX logs a warning for every continuous kinematic body.

        // 6. GRABBABLE LAST, then re-measure. AddComponent runs Awake immediately on an active object,
        //    so by now everything it caches is already final; RefreshBounds is the belt to that braces.
        Grabbable grab = go.AddComponent<Grabbable>();
        grab.allowGrab = !tooBigToHandle;
        grab.RefreshBounds();

        _finishedPart = grab;
        _finishedAtWorld = go.transform.position;

        if (logStateChanges)
        {
            float w = grab.WidthAlong(go.transform.right);
            Debug.Log("[Printer3DMachine] Finished " + go.name + ": " + (w * 1000f).ToString("F1") +
                      " mm across, " + _jobGrams.ToString("F0") + " g, jaw takes " +
                      (ArmMaxGraspWidth * 1000f).ToString("F1") + " mm.", this);
        }

        _partObject = null;
        _partFilter = null;
        _partRenderer = null;
        _job = null;
        _jobChannel = -1;

        SetState(PrinterState.Ready, "finished");
        Say("PRINT COMPLETE");
    }

    // ======================================================================================= internals
    void SetState(PrinterState next, string reason)
    {
        if (_state == next) return;
        PrinterState from = _state;
        _state = next;
        _stateTime = 0f;
        if (logStateChanges)
            Debug.Log("[Printer3DMachine] " + from + " -> " + next + "  (" + reason + ")", this);
    }

    /// <summary>
    /// Put a line on the CRT for messageSeconds. Public because the disk drive is a separate mechanism
    /// that has things to say about a disk - and the alternative, a second message system with its own
    /// place on the screen, would be two ways of saying one thing.
    /// </summary>
    public void Say(string text)
    {
        _message = text;
        _messageUntil = Time.time + messageSeconds;
    }

    // ========================================================================================= gizmos
    void OnDrawGizmosSelected()
    {
        if (printAnchor == null) return;

        PrinterModel m = SelectedModel;
        float w = (m != null) ? m.width : 0.05f;
        float h = (m != null) ? m.height : 0.05f;

        Gizmos.matrix = Matrix4x4.TRS(printAnchor.position, printAnchor.rotation, Vector3.one);
        Gizmos.color = new Color(0.3f, 1f, 0.6f, 0.9f);
        Gizmos.DrawWireCube(new Vector3(0f, h * 0.5f, 0f), new Vector3(w, h, w));
        Gizmos.matrix = Matrix4x4.identity;
    }
}
