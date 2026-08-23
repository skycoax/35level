// =====================================================================================================
//  PrinterFilament.cs
//  The printer's material ledger: how many grams of each filament colour are in stock, what a print
//  costs, and what a recycled prop is worth. Unity 6000.5 / URP. No namespace.
//
//  WHAT THE RESOURCE ACTUALLY IS
//  -----------------------------
//  The props scattered on the bench - Cube_Red, Cylinder_Blue, Cube_Yellow, Sphere_Green - ARE the
//  raw material. Feeding one to PrinterIntake grinds it back into filament and credits this ledger.
//  So the loop is closed: everything the printer makes can be fed back to it, and the only way to
//  print something is to have destroyed something else first.
//
//  GRAMS, NOT AN ABSTRACT "RESOURCE" COUNTER
//  -----------------------------------------
//  Every number here is derived from real volume in cubic centimetres times a density, because that is
//  the only way the arithmetic stays honest when the catalogue grows. A sphere and a cube of the same
//  nominal width differ in volume by 1.9x; a "costs 1 unit each" model would let the player print
//  spheres forever by feeding it cubes. Volume comes from PrinterShape.Volume() for prints (the EXACT
//  volume of the layer stack that will appear on the bed) and from the collider primitive for deposits
//  - a SphereCollider is measured as a sphere, not as its bounding box, for the same reason.
//
//  Two knobs separate what goes in from what comes out:
//    recycleYield   - fraction of a shredded prop's mass that survives back into usable filament.
//    printDensity   - infill: the fraction of a print's enclosed volume that is actually extruded.
//  At the shipped 0.45 / 0.40 a 6 cm cube yields 120 g and a 4.8 cm printed cube costs 55 g, so one
//  fed prop is a little over two prints. Both are tuning, not physics; change them freely.
//
//  COLOUR CHANNELS
//  ---------------
//  Stock is kept per colour, and a print is drawn from ONE channel, so feeding the machine nothing but
//  red cubes means it can only print in red. A deposited prop is classified by nearest match against
//  the swatch list, with the last channel acting as the catch-all for anything that matches nothing -
//  an unrecognised prop still becomes usable material rather than silently vanishing.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("3D Printer/Printer Filament")]
public class PrinterFilament : MonoBehaviour
{
    /// <summary>One filament colour and how much of it is in stock. Serialised, so stock survives a save.</summary>
    [System.Serializable]
    public class Channel
    {
        [Tooltip("The channel's short code, used by recipes and by the console log. Keep it to four " +
                 "characters or fewer - it is what a MaterialUnit is matched against by name.")]
        public string name = "RED";

        [Tooltip("What this material IS, spelled out for the CRT's component list, e.g. SERVO MOTOR. " +
                 "Left empty the list falls back to the short code, which tells a player who has never " +
                 "seen the bench nothing at all. Around 15 characters is the most that fits.")]
        public string label = "";

        [Tooltip("Pictogram drawn beside the label on the CRT. Pick the one that looks like the props " +
                 "the player actually feeds into the hatch for this colour.")]
        public PrinterIconKind icon = PrinterIconKind.Block;

        [Tooltip("Match colour for classifying deposits AND the colour the printed part comes out. " +
                 "Compared against the deposited prop's material base colour in linear RGB.")]
        public Color colour = Color.red;

        [Tooltip("Material the finished part is given. Leave empty and the machine tints a shared " +
                 "fallback material with 'colour' instead.")]
        public Material printMaterial;

        [Tooltip("Grams currently in stock. This is the save state - edit it to seed a scene with " +
                 "material already loaded.")]
        public float grams;

        /// <summary>The long name if there is one, otherwise the short code. Never empty.</summary>
        public string DisplayLabel
        {
            get { return string.IsNullOrEmpty(label) ? name : label; }
        }
    }

    // ------------------------------------------------------------------------------------- inventory
    [Header("Filament stock (this IS the save state - edit to seed the machine)")]
    [Tooltip("One entry per colour the machine can hold. The LAST entry doubles as the catch-all bin " +
             "for deposits that match no other swatch, so keep a neutral colour there.")]
    public Channel[] channels;

    [Tooltip("Grams a single colour can hold. The CRT prints stock as three digits, so going above " +
             "999 will render as a clipped number even though the arithmetic stays correct.")]
    public float capacityPerChannel = 999f;

    // -------------------------------------------------------------------------------------- material
    [Header("Material model (tuning, not physics - see the header)")]
    [Tooltip("Density of the filament, grams per cubic centimetre. 1.24 is PLA.")]
    public float gramsPerCubicCentimetre = 1.24f;

    [Tooltip("Fraction of a shredded prop's mass that survives back into usable filament. Lower makes " +
             "recycling lossy and the loop tighter; 1 makes the machine a perfect converter.")]
    [Range(0.05f, 1f)] public float recycleYield = 0.45f;

    [Tooltip("Infill: the fraction of a print's enclosed volume that is actually extruded. Lower makes " +
             "prints cheap. This does NOT change the printed geometry, only what it costs.")]
    [Range(0.05f, 1f)] public float printDensity = 0.40f;

    [Tooltip("Classification tolerance. A deposit whose colour is further than this from every swatch " +
             "(in linear RGB distance) goes into the last channel instead of the nearest one.")]
    [Range(0.05f, 2f)] public float colourMatchTolerance = 0.55f;

    // ========================================================================================= public
    /// <summary>Number of colour channels. Zero if the component was never configured.</summary>
    public int ChannelCount { get { return (channels != null) ? channels.Length : 0; } }

    /// <summary>Channel by index, or null if the index is out of range. Never throws.</summary>
    public Channel GetChannel(int index)
    {
        if (channels == null || index < 0 || index >= channels.Length) return null;
        return channels[index];
    }

    /// <summary>Grams in stock on one channel. Out-of-range indices read as empty.</summary>
    public float Grams(int index)
    {
        Channel c = GetChannel(index);
        return (c != null) ? c.grams : 0f;
    }

    /// <summary>Grams across every channel.</summary>
    public float TotalGrams
    {
        get
        {
            float total = 0f;
            for (int i = 0; i < ChannelCount; i++) total += channels[i].grams;
            return total;
        }
    }

    /// <summary>
    /// The channel a print should be drawn from: the fullest one. Returns -1 when the machine is
    /// completely empty, which is the state the CRT reports as "LOAD FILAMENT".
    /// </summary>
    public int RichestChannel
    {
        get
        {
            int best = -1;
            float most = 0f;
            for (int i = 0; i < ChannelCount; i++)
            {
                if (channels[i].grams <= most) continue;
                most = channels[i].grams;
                best = i;
            }
            return best;
        }
    }

    /// <summary>
    /// The channel that can afford 'grams', preferring the fullest. Returns -1 when no single channel
    /// has enough - a print is never split across two colours, because the part is one colour.
    /// </summary>
    public int ChannelThatCanAfford(float grams)
    {
        int best = -1;
        float most = 0f;
        for (int i = 0; i < ChannelCount; i++)
        {
            if (channels[i].grams < grams) continue;
            if (channels[i].grams <= most) continue;
            most = channels[i].grams;
            best = i;
        }
        return best;
    }

    /// <summary>Cost in grams of extruding this much enclosed volume, cubic METRES in.</summary>
    public float CostForVolume(float cubicMetres)
    {
        if (cubicMetres <= 0f) return 0f;
        float cubicCentimetres = cubicMetres * 1e6f;
        return cubicCentimetres * gramsPerCubicCentimetre * printDensity;
    }

    /// <summary>Grams a prop of this enclosed volume is worth when shredded, cubic METRES in.</summary>
    public float YieldForVolume(float cubicMetres)
    {
        if (cubicMetres <= 0f) return 0f;
        float cubicCentimetres = cubicMetres * 1e6f;
        return cubicCentimetres * gramsPerCubicCentimetre * recycleYield;
    }

    /// <summary>Take grams off one channel. Returns false and changes nothing if it cannot be paid.</summary>
    public bool Spend(int index, float grams)
    {
        Channel c = GetChannel(index);
        if (c == null || grams < 0f || c.grams < grams) return false;
        c.grams -= grams;
        return true;
    }

    /// <summary>Put grams onto one channel, clamped at capacity. Returns what was actually accepted.</summary>
    public float Credit(int index, float grams)
    {
        Channel c = GetChannel(index);
        if (c == null || grams <= 0f) return 0f;
        float room = Mathf.Max(0f, capacityPerChannel - c.grams);
        float taken = Mathf.Min(room, grams);
        c.grams += taken;
        return taken;
    }

    // ================================================================================ deposit metering
    /// <summary>
    /// What a prop is worth, and which channel it belongs on. Does NOT modify the ledger and does not
    /// touch the prop - PrinterIntake calls this to quote the deposit before it commits to eating it.
    /// </summary>
    public float QuoteDeposit(Grabbable prop, out int channel)
    {
        channel = -1;
        if (prop == null) return 0f;

        channel = ClassifyColour(prop);
        return YieldForVolume(MeasureVolume(prop));
    }

    /// <summary>
    /// Enclosed volume of a prop in cubic metres, measured from its COLLIDER PRIMITIVE where possible.
    /// A SphereCollider is measured as a sphere and a CapsuleCollider as a capsule, because using the
    /// bounding box instead would over-credit a sphere by 91 % and make round props the cheapest way
    /// to make filament. Anything exotic falls back to the oriented box, which over-estimates - the
    /// generous direction, but only for shapes nothing in this project uses.
    /// </summary>
    public static float MeasureVolume(Grabbable prop)
    {
        if (prop == null) return 0f;

        Collider[] cols = prop.Colliders;
        float total = 0f;

        if (cols != null)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                Collider col = cols[i];
                if (col == null) continue;
                Vector3 s = col.transform.lossyScale;
                float sx = Mathf.Abs(s.x), sy = Mathf.Abs(s.y), sz = Mathf.Abs(s.z);

                BoxCollider box = col as BoxCollider;
                if (box != null)
                {
                    total += (box.size.x * sx) * (box.size.y * sy) * (box.size.z * sz);
                    continue;
                }

                SphereCollider sph = col as SphereCollider;
                if (sph != null)
                {
                    // Unity scales a SphereCollider by the LARGEST axis, so the collider really is a
                    // sphere of that radius no matter how the transform is squashed.
                    float r = Mathf.Abs(sph.radius) * Mathf.Max(sx, Mathf.Max(sy, sz));
                    total += (4f / 3f) * Mathf.PI * r * r * r;
                    continue;
                }

                CapsuleCollider cap = col as CapsuleCollider;
                if (cap != null)
                {
                    // Radius scales by the larger of the two axes across the capsule; height by the axis
                    // along it. This mirrors PhysX, and it is why Cylinder_Blue is not measured as a box.
                    float rScale, hScale;
                    if (cap.direction == 0) { rScale = Mathf.Max(sy, sz); hScale = sx; }
                    else if (cap.direction == 1) { rScale = Mathf.Max(sx, sz); hScale = sy; }
                    else { rScale = Mathf.Max(sx, sy); hScale = sz; }

                    float r = Mathf.Abs(cap.radius) * rScale;
                    float h = Mathf.Max(Mathf.Abs(cap.height) * hScale, r * 2f);
                    float cylinder = Mathf.PI * r * r * Mathf.Max(0f, h - 2f * r);
                    float caps = (4f / 3f) * Mathf.PI * r * r * r;
                    total += cylinder + caps;
                    continue;
                }

                // Mesh, terrain, anything else: the oriented box the Grabbable already measured.
                total += OrientedBoxVolume(prop);
                break;                                         // that box already covers the whole prop
            }
        }

        if (total <= 0f) total = OrientedBoxVolume(prop);
        return total;
    }

    /// <summary>Volume of the Grabbable's own measured box, using its three world axes.</summary>
    static float OrientedBoxVolume(Grabbable prop)
    {
        Transform t = prop.transform;
        float wx = prop.WidthAlong(t.right);
        float wy = prop.WidthAlong(t.up);
        float wz = prop.WidthAlong(t.forward);
        return Mathf.Max(0f, wx * wy * wz);
    }

    /// <summary>
    /// Nearest swatch to the prop's material colour, or the LAST channel when nothing is close enough.
    /// Reads sharedMaterial and never instantiates: touching .material here would leak a material per
    /// deposit and, worse, would break Grabbable's highlight, which caches the shared colour at Awake.
    /// </summary>
    public int ClassifyColour(Grabbable prop)
    {
        int count = ChannelCount;
        if (count == 0) return -1;
        if (prop == null) return count - 1;

        Renderer r = prop.GetComponentInChildren<Renderer>();
        Material m = (r != null) ? r.sharedMaterial : null;
        if (m == null) return count - 1;

        Color c;
        if (m.HasProperty("_BaseColor")) c = m.GetColor("_BaseColor");
        else if (m.HasProperty("_Color")) c = m.GetColor("_Color");
        else return count - 1;

        int best = -1;
        float bestDist = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Color s = channels[i].colour;
            float dr = s.r - c.r, dg = s.g - c.g, db = s.b - c.b;
            float d = Mathf.Sqrt(dr * dr + dg * dg + db * db);
            if (d >= bestDist) continue;
            bestDist = d;
            best = i;
        }

        if (best < 0 || bestDist > colourMatchTolerance) return count - 1;
        return best;
    }
}
