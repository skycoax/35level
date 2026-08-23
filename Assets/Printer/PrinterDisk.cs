// =====================================================================================================
//  PrinterDisk.cs
//  A floppy the player can carry: a label, a page of text, and - usually - one printable blueprint.
//  Unity 6000.5 / URP. No namespace.
//
//  WHY THE BLUEPRINT LIVES ON THE PROP AND NOT IN A DATABASE
//  ---------------------------------------------------------
//  The obvious alternative is a ScriptableObject library with the disks holding an id into it. That is
//  the right shape for a game with a hundred recipes and a save file; this one has a bench with three
//  disks on it, and the indirection would mean two assets to edit and a broken id to debug for every
//  new part. A PrinterModel is already a [Serializable] class - the machine's own catalogue is an array
//  of them - so a disk can simply carry one, and what you see in the inspector on the prop is exactly
//  what the drive will install.
//
//  A DISK IS A GRABBABLE FIRST
//  ---------------------------
//  Everything about picking it up, carrying it and dropping it is Grabbable's job, unchanged. This
//  component adds no physics, no collider handling and no input; it is a label stuck to a prop. That
//  matters because the arm's candidate search, the hatch's deposit scan and the gripper's width test
//  all key off Grabbable, and a disk that behaved specially in any of them would be a disk the player
//  cannot pick up for reasons nothing on screen explains.
//
//  THE HATCH WOULD HAPPILY EAT ONE
//  -------------------------------
//  It would: PrinterIntake takes any loose Grabbable in its tray and shreds it for filament. That is
//  left alone deliberately - feeding your only copy of a blueprint to the recycler is a mistake the
//  player is allowed to make, and the drive gives the disk back after reading it precisely so the
//  mistake takes some doing.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("3D Printer/Printer Disk")]
public class PrinterDisk : MonoBehaviour
{
    // ----------------------------------------------------------------------------------------- label
    [Header("Label")]
    [Tooltip("What the computer calls this disk while it is being read. Short - it is a CRT heading.")]
    public string title = "BLUEPRINT";

    [Tooltip("The page the computer shows once the disk is read. Cyrillic is supported. Keep it to a " +
             "couple of sentences: the screen gives it four lines at the size it has to be read at.")]
    [TextArea(2, 6)] public string notes = "";

    // ------------------------------------------------------------------------------------- blueprint
    [Header("Blueprint")]
    [Tooltip("OFF: the disk is only text - a note, a manual page, a red herring. The computer still " +
             "reads it and still shows the page, but nothing is added to the catalogue.")]
    public bool hasBlueprint = true;

    [Tooltip("The catalogue entry this disk installs. Same class the machine's own catalogue is made " +
             "of, so anything authorable there is authorable here.")]
    public PrinterModel blueprint = new PrinterModel();

    // ------------------------------------------------------------------------------------- runtime
    /// <summary>True once a drive has read this disk into a machine. Not serialised: a fresh scene
    /// starts with every disk unread, which is what a scene reload should mean.</summary>
    [System.NonSerialized] public bool installed;

    Grabbable _grab;

    /// <summary>The prop half of this disk. Cached; a disk with no Grabbable cannot be carried and the
    /// drive will never see it, which is a bug worth noticing in the inspector rather than in code.</summary>
    public Grabbable Grab
    {
        get
        {
            if (_grab == null) _grab = GetComponentInParent<Grabbable>();
            return _grab;
        }
    }

    /// <summary>What the drive should hand the machine, or null for a text-only disk.</summary>
    public PrinterModel Blueprint
    {
        get { return (hasBlueprint && blueprint != null) ? blueprint : null; }
    }

    /// <summary>The heading for the CRT: the disk's own title, falling back to the blueprint's name.</summary>
    public string Heading
    {
        get
        {
            if (!string.IsNullOrEmpty(title)) return title;
            PrinterModel m = Blueprint;
            return (m != null && !string.IsNullOrEmpty(m.displayName)) ? m.displayName : "UNTITLED";
        }
    }

    void Reset()
    {
        _grab = null;
        if (blueprint != null && string.IsNullOrEmpty(blueprint.displayName)) blueprint.displayName = "PART";
    }
}
