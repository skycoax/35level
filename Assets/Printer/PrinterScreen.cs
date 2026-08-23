// =====================================================================================================
//  PrinterScreen.cs
//  The printer's user interface: a 512x384 phosphor CRT drawn one texel at a time into a Texture2D and
//  mapped onto the monitor's own curved glass. Unity 6000.5 / URP. No namespace.
//
//  WHY THE SCREEN IS A FRAMEBUFFER AND NOT A CANVAS
//  ------------------------------------------------
//  The alternative is a world-space Canvas rendered by a second Camera into a RenderTexture, and it
//  costs a camera, a render target, a canvas, a raycaster, an EventSystem it will never use, a font
//  asset this project does not have (see PrinterGlyphs), and a flat quad that cannot follow the CRT's
//  24 mm of barrel curvature. What it buys is text layout - and this screen lays itself out in about
//  eighty lines of integer arithmetic.
//
//  Drawing into a Color32[] instead gives exact control of every texel, which is what a period CRT
//  needs: hard aliased glyphs, one-texel rules, and scanlines that are actually one row apart rather
//  than a texture stretched over an unknown number of pixels. Uploading it is one SetPixels32 plus
//  Apply(false) - about 3.9 MB/s at the shipped 20 Hz, which is also the refresh rate that makes it
//  read as a machine display rather than as a game HUD.
//
//  THE LAYOUT: TWO COLUMNS AND A CALL TO ACTION
//  --------------------------------------------
//      +------------------------------------------------------------+
//      |     КОМПОНЕНТЫ          |            ОБЪЕКТ                 |
//      |  ---------------------- | --------------------------------  |
//      |  [ICON]  SERVO MOTOR    |            TRACKS            1/2  |
//      |          [===|=====] 4/8|               ^                   |
//      |  [ICON]  ACTUATOR       |         (wireframe)               |
//      |          [==|======] 2/8|               v                   |
//      |  [ICON]  COIL           |                                   |
//      |          [=|=======] 1/8|  COST                      175G   |
//      |  --------------------------------------------------------   |
//      |               PRESS [SELECT] TO                             |
//      |                START PRINTING                               |
//      +------------------------------------------------------------+
//
//  SIZE IS THE WHOLE DESIGN
//  ------------------------
//  This CRT is not read leaning into it. It is read from where the player stands to drive the arm,
//  where its 34 cm face covers roughly 400 screen pixels - so anything drawn smaller than about a
//  twentieth of the picture's height is a texture, not a word. That single fact decides everything
//  else on this screen:
//
//    - the text unit is _h/128, which makes the body type 21 texels tall at 512x384;
//    - the left column lists ONLY the bays this print needs, because five rows of everything forces
//      the type down to a size at which none of the five can be read;
//    - the row count sizes its own pictograms and type, so three components come out huge and five
//      come out merely large;
//    - the counts are in units ("4/8"), not grams ("100/200G"), because three characters fit where
//      eight do not;
//    - status and width have no readout of their own at all. They are shouted by the band across the
//      foot, at the largest type on the screen, in the only case where they matter.
//
//  What is left is what a player actually asks the machine: what does this need, have I got it, what
//  is it going to make, and what do I press.
//
//  EVERY DIMENSION IS DERIVED, NOTHING IS TUNED
//  --------------------------------------------
//  The old layout was a stack of constants that only added up at 320x240. This one derives a single
//  text unit u from the texture height (u = 3 at the shipped 512x384, 2 at 320x240) and lays out from
//  the OUTSIDE IN: the caption takes one text row off the top, the prompt band takes two large rows
//  off the bottom, and the columns divide whatever is left. Change the resolution and everything
//  still lands; change the font and the same is true, because no number below is a texel count that
//  was measured against a screenshot.
//
//  THE SURFACE IT LANDS ON
//  -----------------------
//  Not this component's problem, and deliberately so. The builder generates a mesh from the CRT's own
//  159 front-facing vertices, pushes them 1.5 mm out along the view normal and gives them planar UVs,
//  so the picture wraps the real curvature and cannot z-fight. All this component needs is a Renderer
//  whose material samples _BaseMap.
//
//  MATERIAL INSTANCING
//  -------------------
//  Renderer.material is used, not sharedMaterial. That instantiates - which is exactly right here,
//  because writing a runtime Texture2D into a shared material asset would dirty the .mat on disk the
//  first time the scene is played. Unity destroys the instance with the renderer, so nothing leaks.
//  The component therefore does nothing at all outside play mode.
//
//  COORDINATES
//  -----------
//  Everything in this file is TOP-LEFT origin, y down, because that is how text and layout are read
//  and reasoned about. The single flip into Unity's bottom-up texture space happens in Px(), and
//  nowhere else.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("3D Printer/Printer Screen")]
public class PrinterScreen : MonoBehaviour
{
    // ------------------------------------------------------------------------------------ references
    [Header("References (wired by Tools > 3D Printer > Build Printer Rig)")]
    [Tooltip("Machine whose state is displayed. Without it the screen shows an OFFLINE card, which is " +
             "a much better failure than a blank rectangle.")]
    public Printer3DMachine machine;

    [Tooltip("Ledger the component list is read from. Falls back to the machine's own ledger.")]
    public PrinterFilament filament;

    [Tooltip("Recycling hatch, so a deposit can be flashed on the bay it landed in. Optional.")]
    public PrinterIntake intake;

    [Tooltip("Renderer that carries the picture. Left empty, the one on this GameObject is used.")]
    public Renderer surface;

    // --------------------------------------------------------------------------------------- display
    [Header("Display")]
    [Tooltip("Texel width. 512x384 is what the two-column layout needs: at 320 the component names have " +
             "to drop to the 1x font, and the 1x font is not comfortably legible across the bench.")]
    [Range(128, 1024)] public int textureWidth = 512;

    [Tooltip("Texel height. Keep the 4:3 ratio: the CRT's own front face measures 1.326 wide to tall.")]
    [Range(96, 768)] public int textureHeight = 384;

    [Tooltip("Redraws per second. Low on purpose - a display that updates every frame reads as a game " +
             "overlay, and this one is meant to read as hardware.")]
    [Range(2f, 60f)] public float refreshHz = 20f;

    [Tooltip("Darkening applied to every second row. 0 removes the scanlines entirely.")]
    [Range(0f, 0.6f)] public float scanlineStrength = 0.22f;

    // -------------------------------------------------------------------------------------- captions
    [Header("Captions")]
    [Tooltip("Heading over the material bays. Keep it SHORT - it is fitted to the column, so a long " +
             "one simply comes out smaller. Cyrillic is supported (see PrinterGlyphs), because the " +
             "rest of this game's interface is Russian.")]
    public string componentsCaption = "КОМПОНЕНТЫ";

    [Tooltip("Heading over the model preview. Same rule: short, or it shrinks.")]
    public string objectCaption = "ОБЪЕКТ";

    [Tooltip("Name of the console key that starts a print, as it appears in the prompt across the foot " +
             "of the screen. It is the middle key on the bench - the one the arm presses.")]
    public string promptKeyLabel = "SELECT";

    [Tooltip("Heading while the drive is reading a disk.")]
    public string readingCaption = "ЧТЕНИЕ ДИСКА";

    [Tooltip("Heading over a disk that has been read.")]
    public string blueprintCaption = "ЧЕРТЁЖ";

    // --------------------------------------------------------------------------------------- palette
    [Header("Phosphor palette")]
    public Color32 colourBackground = new Color32(4, 12, 6, 255);
    public Color32 colourField = new Color32(8, 34, 12, 255);
    public Color32 colourDim = new Color32(24, 92, 34, 255);
    public Color32 colourNormal = new Color32(58, 205, 78, 255);
    public Color32 colourBright = new Color32(150, 255, 160, 255);
    public Color32 colourWarn = new Color32(255, 196, 64, 255);
    public Color32 colourAlarm = new Color32(255, 88, 64, 255);

    // ------------------------------------------------------------------------------------- wireframe
    [Header("Model preview")]
    [Tooltip("Degrees per second the preview turns about its vertical axis.")]
    public float spinDegreesPerSecond = 34f;

    [Tooltip("Fixed tilt of the preview, degrees. Around 25 gives the three-quarter view the reference " +
             "artwork uses; 0 looks flat and 60 looks like a floor plan.")]
    [Range(0f, 80f)] public float previewTiltDegrees = 26f;

    [Tooltip("ON: while a job is running, the preview only draws the part of the cage that has actually " +
             "been printed, so the picture and the bed agree.")]
    public bool previewFollowsPrint = true;

    // ==================================================================================== runtime state
    Texture2D _tex;
    Color32[] _px;
    Material _mat;
    float _nextRefresh;
    float _spin;
    int _w, _h;

    static readonly int s_baseMapId = Shader.PropertyToID("_BaseMap");
    static readonly int s_mainTexId = Shader.PropertyToID("_MainTex");
    static readonly int s_emissionMapId = Shader.PropertyToID("_EmissionMap");

    /// <summary>Seconds a credited deposit stays flagged on the bay it landed in.</summary>
    const float DepositFlashSeconds = 2.5f;

    // ========================================================================================== setup
    void Reset()
    {
        ResolveLocal();
    }

    void OnValidate()
    {
        // LOCAL references only. Unity forbids scene-wide object searches while it is serialising, and
        // OnValidate runs inside that window on domain reload and on prefab import.
        ResolveLocal();
    }

    void ResolveLocal()
    {
        if (surface == null) surface = GetComponent<Renderer>();
    }

    void ResolveScene()
    {
        ResolveLocal();
        if (machine == null) machine = FindAnyObjectByType<Printer3DMachine>();
        if (filament == null && machine != null) filament = machine.filament;
        if (filament == null) filament = FindAnyObjectByType<PrinterFilament>();
        if (intake == null) intake = FindAnyObjectByType<PrinterIntake>();
    }

    void OnEnable()
    {
        ResolveScene();
        if (!Application.isPlaying) return;

        _w = Mathf.Clamp(textureWidth, 128, 1024);
        _h = Mathf.Clamp(textureHeight, 96, 768);

        _tex = new Texture2D(_w, _h, TextureFormat.RGBA32, false, false);
        _tex.name = "PrinterCRT";
        _tex.filterMode = FilterMode.Point;                  // the whole point: no smearing
        _tex.wrapMode = TextureWrapMode.Clamp;
        _tex.hideFlags = HideFlags.DontSave;
        _px = new Color32[_w * _h];

        if (surface != null)
        {
            // .material, not .sharedMaterial: see the header. Unity destroys the instance with us.
            _mat = surface.material;
            if (_mat != null)
            {
                if (_mat.HasProperty(s_baseMapId)) _mat.SetTexture(s_baseMapId, _tex);
                if (_mat.HasProperty(s_mainTexId)) _mat.SetTexture(s_mainTexId, _tex);
                if (_mat.HasProperty(s_emissionMapId)) _mat.SetTexture(s_emissionMapId, _tex);
            }
        }

        _nextRefresh = 0f;
    }

    void OnDisable()
    {
        if (_tex != null) Destroy(_tex);
        _tex = null;
        _px = null;
        _mat = null;
    }

    // ========================================================================================== frame
    void Update()
    {
        if (!Application.isPlaying || _tex == null) return;

        _spin += spinDegreesPerSecond * Time.deltaTime;
        if (_spin > 360f) _spin -= 360f;

        if (Time.time < _nextRefresh) return;
        _nextRefresh = Time.time + 1f / Mathf.Max(1f, refreshHz);

        Redraw();
        _tex.SetPixels32(_px);
        _tex.Apply(false);
    }

    // ========================================================================================== paint
    void Redraw()
    {
        Fill(colourBackground);
        FillRect(6, 6, _w - 12, _h - 12, colourField);
        Frame(4, 4, _w - 8, _h - 8, 3, colourNormal);

        if (machine == null)
        {
            TextCentred(_h / 2 - PrinterGlyphs.Height, "NO MACHINE", TextUnit(), colourAlarm);
            Scanlines();
            return;
        }

        int u = TextUnit();
        int line = PrinterGlyphs.Height * u;

        // --- the rails. Outside in: captions off the top, prompt band off the bottom, the columns take
        //     what is left. Nothing here is a texel count measured against a screenshot.
        int left = 10;
        int right = _w - 11;
        int gutter = 4 * u;
        int split = left + Mathf.RoundToInt((right - left - gutter) * 0.64f);
        int rightLeft = split + gutter;

        int capTop = 9;
        int capBottom = capTop + line + 4;

        // Two rows of the LARGE font, plus the strip the dwell underline lives in. The prompt is the
        // one thing on this screen a player must be able to read while walking past it.
        int bandH = PrinterGlyphs.Height * (u + 1) * 2 + 3 * u + 6;
        int bandTop = _h - 11 - bandH;

        int midTop = capBottom + 5;
        int midBottom = bandTop - 10;

        // A disk in the drive owns the whole upper half while it is being read and for a few seconds
        // after: what the player just did is more interesting than what was on screen before it. The
        // band underneath is untouched, so the prompt and the refusals are in the same place either way.
        PrinterDiskDrive drive = machine.diskDrive;
        if (drive != null && drive.PageVisible) DrawDiskPage(left, right, capTop, midBottom, u, drive);
        else
        {
            DrawCaptions(left, split, rightLeft, right, capTop, line, u);
            HLine(left, right, capBottom, colourDim);

            VLine(split + gutter / 2, midTop, midBottom, colourDim);
            DrawComponents(left, split, midTop, midBottom, u);
            DrawObjectPanel(rightLeft, right, midTop, midBottom, u);
        }

        HLine(left, right, bandTop - 5, colourDim);
        DrawBand(left, right, bandTop, bandH, u);

        Scanlines();
    }

    /// <summary>
    /// Text unit: 3 at the shipped 512x384, 2 at 320x240. Every glyph on screen is a multiple of it.
    ///
    /// The divisor is the whole legibility budget in one number. The CRT is read from the far side of
    /// the bench, where its 34 cm face covers about 400 screen pixels at 1080p - so a glyph has to be
    /// roughly a twentieth of the picture's HEIGHT to be read at a glance rather than squinted at.
    /// 7 texels of _h/128 is exactly that. Anything smaller is decoration, which is why this screen
    /// now shows three big rows instead of five small ones.
    /// </summary>
    int TextUnit()
    {
        return Mathf.Max(1, Mathf.RoundToInt(_h / 128f));
    }

    /// <summary>The model the screen is talking about: the running job while there is one, else the selection.</summary>
    PrinterModel ShownModel
    {
        get
        {
            return (machine.State == PrinterState.Printing || machine.State == PrinterState.Warmup)
                 ? machine.ActiveJob : machine.SelectedModel;
        }
    }

    // ======================================================================================= captions
    /// <summary>One row, one caption per column. Both are fitted to their column rather than wrapped:
    /// a heading that has to wrap is a heading that is too long for a screen read from three metres.</summary>
    void DrawCaptions(int left, int split, int rightLeft, int right, int y, int line, int u)
    {
        int leftScale = FitScale(componentsCaption, split - left, u, 1);
        Text(left + (split - left - Ink(componentsCaption, leftScale)) / 2, y,
             componentsCaption, leftScale, colourBright);

        int capScale = FitScale(objectCaption, right - rightLeft, u, 1);
        Text(rightLeft + (right - rightLeft - Ink(objectCaption, capScale)) / 2, y,
             objectCaption, capScale, colourBright);
    }

    // ====================================================================================== disk page
    /// <summary>
    /// What the computer shows while it has a disk: the drive working, then the page off the disk -
    /// heading, the text on it, and the part it will build turning under them.
    ///
    /// This deliberately takes the WHOLE upper half rather than squeezing into the object panel. A
    /// blueprint arriving is the only event in this machine's life that is worth interrupting the
    /// screen for, and prose at the size the bays are drawn at would be unreadable anyway.
    /// </summary>
    void DrawDiskPage(int left, int right, int y0, int y1, int u, PrinterDiskDrive drive)
    {
        PrinterDisk disk = drive.Disk;
        if (disk == null) return;

        int line = PrinterGlyphs.Height * u;
        int width = right - left;
        bool reading = (drive.State == PrinterDriveState.Pulling ||
                        drive.State == PrinterDriveState.Reading);

        // --- heading
        string caption = reading ? readingCaption : blueprintCaption;
        int capScale = FitScale(caption, width, u, 1);
        Text(left + (width - Ink(caption, capScale)) / 2, y0, caption, capScale, colourBright);

        int rule = y0 + line + 4;
        HLine(left, right, rule, colourDim);

        // --- the disk's own title, the biggest thing on the page
        string title = disk.Heading.ToUpperInvariant();
        int titleScale = FitScale(title, width, u + 1, 1);
        int titleY = rule + 6;
        Text(left + (width - Ink(title, titleScale)) / 2, titleY,
             title, titleScale, reading ? colourNormal : colourBright);

        int y = titleY + PrinterGlyphs.Height * titleScale + 8;

        if (reading)
        {
            // A bar, not a spinner: the read has a known length and a bar is the only honest way to
            // say so. It also gives the eye something to watch for two seconds.
            int barH = 3 * u + 2;
            int barY = y + line;
            Frame(left, barY, width, barH, 1, colourNormal);

            int fill = Mathf.RoundToInt((width - 4) * Mathf.Clamp01(drive.Read01));
            if (fill > 0) FillRect(left + 2, barY + 2, fill, barH - 4, colourBright);

            string pct = Mathf.RoundToInt(drive.Read01 * 100f) + "%";
            Text(left + (width - Ink(pct, u)) / 2, barY + barH + 6, pct, u, colourDim);
            return;
        }

        // --- the page itself, at the largest size it fits in
        int notesScale = u;
        int step = PrinterGlyphs.Height * notesScale + 4;
        int room = Mathf.Max(1, (y1 - y - 4) / step);
        int maxLines = Mathf.Min(room, 4);

        if (!string.IsNullOrEmpty(disk.notes))
        {
            if (WrapCount(disk.notes, width, notesScale) > maxLines)
            {
                notesScale = Mathf.Max(1, u - 1);
                step = PrinterGlyphs.Height * notesScale + 4;
                maxLines = Mathf.Min(Mathf.Max(1, (y1 - y - 4) / step), 5);
            }

            int drawn = WrapCentred(left, right, y, disk.notes, notesScale, colourNormal, maxLines, step);
            y += drawn * step + 6;
        }

        // --- and the part itself, turning, in whatever is left
        PrinterModel m = disk.Blueprint;
        int previewH = y1 - y;
        if (m != null && previewH > 24) DrawPreviewOf(m, left, y, width, previewH);
        else if (m == null)
        {
            string none = "NO PART ON THIS DISK";
            int s = FitScale(none, width, u, 1);
            Text(left + (width - Ink(none, s)) / 2, y + 4, none, s, colourDim);
        }
    }

    // ================================================================================= component bays
    // Row indices, resolved once per frame into a field so the list costs no garbage.
    readonly int[] _rows = new int[16];

    /// <summary>
    /// The bays THIS print needs, one big row each - not the whole ledger. Five rows of everything is,
    /// at the size this screen is actually read from, five rows of nothing: the type has to halve to
    /// fit them, and then none of it can be read at all. A model priced by volume, or one nothing can
    /// pay for, falls back to listing every bay - that is the case where the player is shopping.
    /// </summary>
    void DrawComponents(int x0, int x1, int y0, int y1, int u)
    {
        if (filament == null || filament.ChannelCount <= 0)
        {
            Text(x0, y0, "NO LEDGER", u, colourAlarm);
            return;
        }

        int n = 0;
        for (int i = 0; i < filament.ChannelCount && n < _rows.Length; i++)
            if (RequiredGrams(i) > 0.01f) _rows[n++] = i;

        if (n == 0)
            for (int i = 0; i < filament.ChannelCount && n < _rows.Length; i++) _rows[n++] = i;

        if (n == 0) return;

        int pitch = (y1 - y0) / n;
        if (pitch < PrinterGlyphs.Height + 6) return;        // nowhere to put even a name: draw nothing

        // The pictogram is sized by the row, and the type by the longest name in the list, so the whole
        // column grows when there are three components and shrinks when there are five - without any
        // row ever ending up in a size of its own, which is what makes a list look broken.
        // The icon is capped AT the text unit, not above it. A taller row will happily grow the picture
        // to fill itself, and every texel it takes is a texel the name loses - and a name that has to
        // drop a size to fit is unreadable from the bench, which is the one thing this list must not be.
        int iconScale = Mathf.Clamp((pitch - 8) / PrinterIcons.Height, 1, u);
        int textX = x0 + PrinterIcons.Width * iconScale + 3 * u;

        // The name shares its line with the count, so the count's column comes off the width EVERY
        // name is measured against - otherwise the longest one fits by the arithmetic and collides on
        // the screen. Four characters covers "12/8", which is more units than any recipe here uses.
        int countRoom = Ink("12/8", u) + 3 * u;
        int nameRoom = x1 - textX - countRoom;

        // One size for the whole list, and never below u-1: a single over-long label is worth a clipped
        // word, not a column of type nobody can read.
        int floor = Mathf.Max(1, u - 1);
        int nameScale = Mathf.Clamp((pitch - 10) / PrinterGlyphs.Height, floor, u);
        for (int r = 0; r < n; r++)
        {
            PrinterFilament.Channel ch = filament.GetChannel(_rows[r]);
            if (ch == null) continue;
            nameScale = Mathf.Min(nameScale, FitScale(ch.DisplayLabel, nameRoom, nameScale, floor));
        }

        for (int r = 0; r < n; r++)
            DrawComponentRow(x0, x1, textX, y0 + r * pitch, pitch, _rows[r], iconScale, nameScale, u);
    }

    /// <summary>
    /// One material bay, at the size the room is read from: a big coloured pictogram, the name, and a
    /// stock bar with the amount this print wants ticked on it. No bay number, no separate swatch, no
    /// gram counts - the icon carries the colour, and anything that had to be written in the smallest
    /// type on the old screen was, from where the player stands, not written at all.
    ///
    /// The count is in UNITS, not grams: a recipe is authored in units, the hatch pays out in units,
    /// and "4/8" is three characters where "100/200G" is eight.
    /// </summary>
    void DrawComponentRow(int x0, int x1, int textX, int y, int h, int index,
                          int iconScale, int nameScale, int u)
    {
        PrinterFilament.Channel ch = filament.GetChannel(index);
        if (ch == null) return;

        float needGrams = RequiredGrams(index);
        bool wanted = needGrams > 0.01f;
        bool shortfall = wanted && ch.grams < needGrams - 0.01f;

        Color32 chip = ToColour32(ch.colour);
        Color32 ink = shortfall ? colourAlarm : (wanted ? colourBright : colourNormal);
        if (!wanted) chip = Dimmed(chip, 0.7f);

        int cy = y + h / 2;
        int nameH = PrinterGlyphs.Height * nameScale;
        int countScale = nameScale;                          // the count is data, not a footnote

        // Half the height of the type beside it. A stock gauge is read as a SHAPE - how far along is
        // the fill, is the tick behind it - and a shape three texels tall is a scratch on the glass by
        // the time the CRT has been sampled down to the pixels it covers on the player's monitor.
        int barH = Mathf.Max(4, PrinterGlyphs.Height * nameScale / 2);
        int top = y + (h - (nameH + 4 + barH + 2)) / 2;

        // --- pictogram, framed the way the reference art frames its thumbnails
        int iconW = PrinterIcons.Width * iconScale;
        int iconH = PrinterIcons.Height * iconScale;
        Frame(x0 - 2, cy - iconH / 2 - 2, iconW + 4, iconH + 4, 1, colourDim);
        DrawIcon(x0, cy - iconH / 2, ch.icon, iconScale, chip, wanted);

        int textW = x1 - textX;
        if (textW < PrinterGlyphs.Advance * nameScale) return;

        // --- how much this print wants against how much is in the bay, in UNITS, on the name's line.
        float perUnit = (machine != null) ? Mathf.Max(1f, machine.gramsPerUnit) : 25f;
        string count = wanted
            ? Mathf.CeilToInt(needGrams / perUnit) + "/" + Mathf.FloorToInt(ch.grams / perUnit)
            : Mathf.FloorToInt(ch.grams / perUnit).ToString();
        Color32 countInk = shortfall ? colourAlarm : (wanted ? colourBright : colourDim);

        if (intake != null && intake.LastDepositChannel == index &&
            intake.SecondsSinceDeposit < DepositFlashSeconds && intake.LastDepositGrams > 0.5f)
        {
            count = "+" + Mathf.RoundToInt(intake.LastDepositGrams) + "G";
            countInk = Blink(3f) ? colourBright : colourNormal;
        }

        int countW = Ink(count, countScale);
        TextRight(x1, top + PrinterGlyphs.Height * (nameScale - countScale) / 2, count, countScale, countInk);

        // --- name, in whatever the count leaves
        Text(textX, top, Clip(ch.DisplayLabel.ToUpperInvariant(), textW - countW - 3 * u, nameScale),
             nameScale, ink);

        // --- stock bar against the bay's capacity, with what this print wants ticked on it. The tick
        //     is the point: "am I above the line" is the only question this row has to answer.
        int barY = top + nameH + 4;
        float cap = Mathf.Max(1f, filament.capacityPerChannel);
        Frame(textX, barY, textW, barH + 2, 1, colourDim);

        int fill = Mathf.RoundToInt((textW - 2) * Mathf.Clamp01(ch.grams / cap));
        if (fill > 0) FillRect(textX + 1, barY + 1, fill, barH, chip);

        if (wanted)
        {
            // Two texels, not one: at the size this screen is sampled down to on the player's monitor,
            // a one-texel mark is a coin toss between drawn and gone.
            int tick = Mathf.RoundToInt((textW - 2) * Mathf.Clamp01(needGrams / cap));
            FillRect(textX + 1 + tick, barY - 2, Mathf.Max(2, u - 1), barH + 6,
                     shortfall ? colourAlarm : colourBright);
        }
    }

    /// <summary>
    /// Grams of one channel the shown model needs. A model with a recipe names its channels outright;
    /// one priced by volume takes the whole cost out of whichever single bay is paying for it.
    /// </summary>
    float RequiredGrams(int channel)
    {
        PrinterModel m = ShownModel;
        if (m == null || filament == null) return 0f;

        if (m.recipe != null && m.recipe.Length > 0)
        {
            float g = 0f;
            for (int i = 0; i < m.recipe.Length; i++)
            {
                if (m.recipe[i].units <= 0) continue;
                if (machine.ChannelByName(m.recipe[i].channelName) != channel) continue;
                g += m.recipe[i].units * machine.gramsPerUnit;
            }
            return g;
        }

        if (m != machine.SelectedModel) return 0f;           // no per-job quote for a volume-priced run

        int paying = (machine.State == PrinterState.Printing || machine.State == PrinterState.Warmup)
                   ? machine.ActiveChannel : machine.SelectedAffordableChannel;
        return (paying == channel) ? machine.SelectedCostGrams : 0f;
    }

    // ==================================================================================== object panel
    void DrawObjectPanel(int x0, int x1, int y0, int y1, int u)
    {
        int line = PrinterGlyphs.Height * u;

        // --- what is selected, spelled out, with the catalogue position as PIPS rather than as "1/2".
        //     Two characters of small type are two characters of nothing at this distance; four solid
        //     squares are still four solid squares.
        PrinterModel m = ShownModel;
        string name = (m != null) ? m.displayName : "NO MODELS";

        int count = Mathf.Min(machine.ModelCount, 8);
        int pip = u + 1;
        int pipsW = (count > 1) ? count * pip + (count - 1) * (pip / 2) + 3 * u : 0;

        // Centred in what the pips leave, not in the column: a name that fills the column is exactly
        // the case where the two would touch.
        int nameScale = FitScale(name, (x1 - x0) - pipsW, u, 1);
        Text(x0 + (x1 - pipsW - x0 - Ink(name, nameScale)) / 2, y0, name, nameScale, colourBright);

        for (int i = 0; i < count && pipsW > 0; i++)
        {
            int px = x1 - pipsW + 3 * u + i * (pip + pip / 2);
            FillRect(px, y0 + (line - pip) / 2, pip, pip,
                     (i == machine.selected) ? colourBright : colourDim);
        }

        y0 += line + 4;

        // --- price, on the bottom rail of the panel. Everything else the old readout carried - status,
        //     width - is shouted by the band instead, at four times this size, where it is needed.
        int infoTop = y1 - line;

        // --- the browse chevrons, above and below the model, where the reference art puts them. Each
        //     carries its key's dwell as a fill bar, so a press that is charging is visible on screen.
        int cx = (x0 + x1) / 2;
        int hw = 8 * u;
        int hh = 5 * u;
        int thick = 2 * u;
        int chevH = hh + thick;

        float prev = (machine.previousButton != null) ? machine.previousButton.Press01 : 0f;
        float next = (machine.nextButton != null) ? machine.nextButton.Press01 : 0f;
        bool prevOver = (machine.previousButton != null) && machine.previousButton.IsHovered;
        bool nextOver = (machine.nextButton != null) && machine.nextButton.IsHovered;

        int downY = infoTop - 6 - chevH;
        DrawChevron(cx, y0 + 1, hw, hh, true, thick, prevOver ? colourBright : colourNormal);
        DrawChevron(cx, downY, hw, hh, false, thick, nextOver ? colourBright : colourNormal);

        if (prev > 0.001f) FillRect(cx - hw, y0 + 1 + chevH + 2, Mathf.RoundToInt(2 * hw * prev), thick, colourBright);
        if (next > 0.001f) FillRect(cx - hw, downY - thick - 2, Mathf.RoundToInt(2 * hw * next), thick, colourBright);

        int previewTop = y0 + chevH + 5;
        DrawPreview(x0 + 2, previewTop, (x1 - x0) - 4, downY - 5 - previewTop);

        // --- the price, and nothing else. Label left, number right, both at full size.
        string cost = Mathf.RoundToInt(machine.SelectedCostGrams) + "G";
        Color32 costInk = (machine.SelectedAffordableChannel >= 0) ? colourBright : colourAlarm;
        int costScale = FitScale(cost, (x1 - x0) - Ink("COST", u) - 4 * u, u, 1);

        Text(x0, infoTop, "COST", u, colourNormal);
        TextRight(x1, infoTop + PrinterGlyphs.Height * (u - costScale) / 2, cost, costScale, costInk);
    }

    static bool IsRefusal(string s)
    {
        return s.Contains("NOT ENOUGH") || s.Contains("TOO WIDE") || s.Contains("REMOVE") ||
               s.Contains("EMPTY") || s.Contains("NO ") || s.Contains("NEED ");
    }

    // ===================================================================================== prompt band
    void DrawBand(int left, int right, int y, int h, int u)
    {
        PrinterState state = machine.State;

        if (state == PrinterState.Printing || state == PrinterState.Warmup)
        {
            DrawProgress(left, right, y, h, u, state);
            return;
        }

        // The drive has the machine's attention while it is swallowing a disk. Leaving the print prompt
        // up would be an invitation to start a job with the blueprint half read.
        PrinterDiskDrive drive = machine.diskDrive;
        if (drive != null && (drive.State == PrinterDriveState.Pulling ||
                              drive.State == PrinterDriveState.Reading))
        {
            BandLines(left, right, y, h, u, "STAND BY", "", Blink(2.5f) ? colourBright : colourNormal,
                      colourDim);
            return;
        }

        // A live message from the machine outranks the standing state: the player just pressed
        // something and is owed an answer. This band is the only place one is given now.
        string message = machine.StatusMessage;
        if (!string.IsNullOrEmpty(message))
        {
            bool bad = IsRefusal(message);
            BandLines(left, right, y, h, u, message, "",
                      bad ? (Blink(3.5f) ? colourBright : colourAlarm) : colourWarn, colourDim);
            return;
        }

        if (state == PrinterState.Ready)
        {
            BandLines(left, right, y, h, u, "PART READY", "TAKE IT OFF THE BED",
                      Blink(1.6f) ? colourBright : colourNormal, colourDim);
            return;
        }

        if (!machine.CanAffordSelected)
        {
            BandLines(left, right, y, h, u, "NOT ENOUGH FILAMENT", "FEED PARTS INTO THE HATCH",
                      Blink(2.2f) ? colourAlarm : colourWarn, colourDim);
            return;
        }

        float jaw = machine.ArmMaxGraspWidth;
        if (jaw > 0f && machine.SelectedWidthAcross > jaw)
        {
            BandLines(left, right, y, h, u, "TOO WIDE FOR ARM",
                      Mathf.RoundToInt(machine.SelectedWidthAcross * 1000f) + " MM - PICK ANOTHER",
                      Blink(3.5f) ? colourBright : colourAlarm, colourDim);
            return;
        }

        DrawPressPrompt(left, right, y, h, u);
    }

    /// <summary>
    /// The call to action, at the largest size the band will carry. One line if it fits at full size,
    /// otherwise split after the key rather than shrunk - a prompt the player reads from across the
    /// room is worth two rows of a band with nothing else in it.
    /// </summary>
    void DrawPressPrompt(int left, int right, int y, int h, int u)
    {
        string key = string.IsNullOrEmpty(promptKeyLabel) ? "SELECT" : promptKeyLabel.ToUpperInvariant();
        string head = "PRESS [" + key + "]";
        string tail = "TO START PRINTING";
        string full = head + " " + tail;

        int width = right - left;
        int big = u + 1;
        int one = FitScale(full, width, big, 1);
        int split = Mathf.Min(FitScale(head, width, big, 1), FitScale(tail, width, big, 1));

        // The dwell underline owns the bottom strip of the band outright. Centring the text in the
        // whole band instead runs the bar THROUGH the second line the moment a key is touched.
        int textH = h - 3 * u;

        bool twoLines = one < big && split > one && 2 * PrinterGlyphs.Height * split + 4 <= textH;
        Color32 keyInk = Blink(1.1f) ? colourBright : colourNormal;

        // The key run is redrawn over itself in the bright tier. The font is monospaced, so its offset
        // is exactly six advances in - no measuring, and no second string to keep in step.
        if (twoLines)
        {
            int lineH = PrinterGlyphs.Height * split;
            int top = y + (textH - 2 * lineH - 4) / 2;
            int headX = left + (width - Ink(head, split)) / 2;

            Text(headX, top, head, split, colourNormal);
            Text(headX + 6 * PrinterGlyphs.Advance * split, top, "[" + key + "]", split, keyInk);
            Text(left + (width - Ink(tail, split)) / 2, top + lineH + 4, tail, split, colourNormal);
        }
        else
        {
            int top = y + (textH - PrinterGlyphs.Height * one) / 2;
            int x = left + (width - Ink(full, one)) / 2;

            Text(x, top, full, one, colourNormal);
            Text(x + 6 * PrinterGlyphs.Advance * one, top, "[" + key + "]", one, keyInk);
        }

        // The Select key's own dwell, in that reserved strip.
        float sel = (machine.selectButton != null) ? machine.selectButton.Press01 : 0f;
        if (sel > 0.001f)
            FillRect(left, y + h - 2 * u, Mathf.RoundToInt(width * sel), 2 * u, colourBright);
    }

    /// <summary>A shout and, optionally, the thing to do about it. An empty second line takes no room.</summary>
    void BandLines(int left, int right, int y, int h, int u, string top, string under,
                   Color32 topInk, Color32 underInk)
    {
        int width = right - left;
        int topScale = FitScale(top, width, u + 1, 1);
        int topH = PrinterGlyphs.Height * topScale;

        bool hasUnder = !string.IsNullOrEmpty(under);
        int underScale = hasUnder ? FitScale(under, width, u, 1) : 0;
        int underH = hasUnder ? PrinterGlyphs.Height * underScale + 4 : 0;

        int y0 = y + (h - topH - underH) / 2;
        Text(left + (width - Ink(top, topScale)) / 2, y0, top, topScale, topInk);

        if (hasUnder)
            Text(left + (width - Ink(under, underScale)) / 2, y0 + topH + 4, under, underScale, underInk);
    }

    void DrawProgress(int left, int right, int y, int h, int u, PrinterState state)
    {
        bool warm = (state == PrinterState.Warmup);
        float t = warm ? machine.Warmup01 : machine.Progress01;

        int line = PrinterGlyphs.Height * u;
        int barH = 3 * u + 2;
        int width = right - left;

        string head = warm ? "HEATING NOZZLE" : "LAYER " + machine.LayersBuilt + "/" + machine.LayersTotal;
        string pct = Mathf.RoundToInt(t * 100f) + "%";

        int y0 = y + (h - (2 * line + barH + 6)) / 2;
        Text(left, y0, head, u, colourNormal);
        TextRight(right, y0, pct, u, colourBright);

        int barY = y0 + line + 3;
        Frame(left, barY, width, barH, 1, colourNormal);

        int fill = Mathf.RoundToInt((width - 4) * Mathf.Clamp01(t));
        if (fill > 0) FillRect(left + 2, barY + 2, fill, barH - 4, warm ? colourWarn : colourBright);

        // A moving hatch inside the unfilled part, so a slow print never looks frozen.
        int hatchStart = left + 2 + fill;
        int hatchEnd = left + width - 2;
        int phase = Mathf.FloorToInt(Time.time * 14f);
        for (int x = hatchStart; x < hatchEnd; x++)
        {
            if (((x + phase) % 6) != 0) continue;
            VLine(x, barY + 2, barY + barH - 3, colourDim);
        }

        string tail = Mathf.CeilToInt(machine.SecondsRemaining) + "S REMAINING";
        int tailScale = FitScale(tail, width, u, 1);
        Text(left + (width - Ink(tail, tailScale)) / 2, barY + barH + 3, tail, tailScale, colourDim);
    }

    // =========================================================================================== icons
    /// <summary>
    /// Stamps one pictogram. Its 'o' cells take the bay's own filament colour, which is what ties the
    /// icon, the chip beside it and the stock bar under it into one object on the screen.
    /// </summary>
    void DrawIcon(int x, int y, PrinterIconKind kind, int scale, Color32 colour, bool lit)
    {
        Color32 bright = lit ? colourBright : colourNormal;
        Color32 dim = lit ? colourNormal : colourDim;

        for (int iy = 0; iy < PrinterIcons.Height; iy++)
        {
            for (int ix = 0; ix < PrinterIcons.Width; ix++)
            {
                byte ink = PrinterIcons.Ink(kind, ix, iy);
                if (ink == PrinterIcons.InkNone) continue;

                Color32 c = (ink == PrinterIcons.InkColour) ? colour
                          : (ink == PrinterIcons.InkBright) ? bright : dim;

                FillRect(x + ix * scale, y + iy * scale, scale, scale, c);
            }
        }
    }

    /// <summary>A chevron, apex up or down, drawn as two thick diagonals from the centre out.</summary>
    void DrawChevron(int cx, int y, int halfWidth, int height, bool up, int thickness, Color32 c)
    {
        if (halfWidth <= 0 || height <= 0) return;

        for (int i = 0; i <= halfWidth; i++)
        {
            int dy = up ? (height * i / halfWidth) : (height - height * i / halfWidth);
            for (int t = 0; t < thickness; t++)
            {
                Px(cx - i, y + dy + t, c);
                Px(cx + i, y + dy + t, c);
            }
        }
    }

    // ======================================================================================= wireframe
    /// <summary>
    /// Orthographic wireframe of the selected model, spun about its vertical axis and tilted to a
    /// three-quarter view. While a job runs the cage is CLIPPED at the printed height, so the picture
    /// and the bed show the same object - which is the cheapest possible way to make a progress bar
    /// mean something.
    /// </summary>
    void DrawPreview(int x, int y, int w, int h)
    {
        DrawPreviewOf(ShownModel, x, y, w, h);
    }

    /// <summary>The same cage for a model that is not the selection - a blueprint being read off a disk
    /// is not in the catalogue yet, and is exactly the thing the player wants to look at.</summary>
    void DrawPreviewOf(PrinterModel m, int x, int y, int w, int h)
    {
        if (w < 8 || h < 8) return;
        if (m == null) return;

        Vector3[] a, b;
        machine.GetPreviewWire(m, out a, out b);
        if (a == null || b == null || a.Length == 0) return;

        float yaw = _spin * Mathf.Deg2Rad;
        float tilt = previewTiltDegrees * Mathf.Deg2Rad;
        float cy = Mathf.Cos(yaw), sy = Mathf.Sin(yaw);
        float ct = Mathf.Cos(tilt), st = Mathf.Sin(tilt);

        // The cage is normalised to a unit largest dimension by PrinterShape, so a fixed margin here
        // frames every model the same way regardless of how big the real part is.
        float scale = Mathf.Min(w, h) * 0.44f;
        float ox = x + w * 0.5f;
        float oy = y + h * 0.5f;

        float cut = float.MaxValue;
        if (previewFollowsPrint && machine.State == PrinterState.Printing)
        {
            // Model space is centred, so the cut runs from -0.5*aspect to +0.5*aspect. Deriving it from
            // the actual data rather than assuming 0.5 keeps a tall or flat model honest.
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].y < lo) lo = a[i].y;
                if (a[i].y > hi) hi = a[i].y;
                if (b[i].y < lo) lo = b[i].y;
                if (b[i].y > hi) hi = b[i].y;
            }
            cut = Mathf.Lerp(lo, hi, machine.Progress01);
        }

        for (int i = 0; i < a.Length; i++)
        {
            Vector3 p = a[i];
            Vector3 q = b[i];

            if (cut < float.MaxValue)
            {
                if (p.y > cut && q.y > cut) continue;
                if (p.y > cut) p = Vector3.Lerp(q, p, SafeT(q.y, p.y, cut));
                else if (q.y > cut) q = Vector3.Lerp(p, q, SafeT(p.y, q.y, cut));
            }

            float px, py, qx, qy;
            Project(p, cy, sy, ct, st, scale, ox, oy, out px, out py);
            Project(q, cy, sy, ct, st, scale, ox, oy, out qx, out qy);

            Line(Mathf.RoundToInt(px), Mathf.RoundToInt(py),
                 Mathf.RoundToInt(qx), Mathf.RoundToInt(qy), colourNormal);
        }
    }

    static float SafeT(float from, float to, float at)
    {
        float d = to - from;
        if (Mathf.Abs(d) < 1e-6f) return 0f;
        return Mathf.Clamp01((at - from) / d);
    }

    static void Project(Vector3 v, float cy, float sy, float ct, float st,
                        float scale, float ox, float oy, out float sx, out float syOut)
    {
        // Yaw about Y, then tilt about X. Orthographic: the projected Z is simply dropped, which is
        // what gives the flat isometric cage instead of a perspective one.
        float rx = v.x * cy + v.z * sy;
        float rz = -v.x * sy + v.z * cy;
        float ry = v.y;

        float ty = ry * ct - rz * st;

        sx = ox + rx * scale;
        syOut = oy - ty * scale;
    }

    // ===================================================================================== raster ops
    void Fill(Color32 c)
    {
        for (int i = 0; i < _px.Length; i++) _px[i] = c;
    }

    /// <summary>The one and only place top-left screen space is flipped into Unity's bottom-up texture.</summary>
    void Px(int x, int y, Color32 c)
    {
        if (x < 0 || y < 0 || x >= _w || y >= _h) return;
        _px[(_h - 1 - y) * _w + x] = c;
    }

    void FillRect(int x, int y, int w, int h, Color32 c)
    {
        if (w <= 0 || h <= 0) return;
        int x1 = Mathf.Min(_w, x + w);
        int y1 = Mathf.Min(_h, y + h);
        for (int yy = Mathf.Max(0, y); yy < y1; yy++)
            for (int xx = Mathf.Max(0, x); xx < x1; xx++)
                _px[(_h - 1 - yy) * _w + xx] = c;
    }

    void Frame(int x, int y, int w, int h, int thickness, Color32 c)
    {
        if (w <= 0 || h <= 0 || thickness <= 0) return;
        FillRect(x, y, w, thickness, c);
        FillRect(x, y + h - thickness, w, thickness, c);
        FillRect(x, y, thickness, h, c);
        FillRect(x + w - thickness, y, thickness, h, c);
    }

    void HLine(int x0, int x1, int y, Color32 c)
    {
        if (x1 < x0) { int t = x0; x0 = x1; x1 = t; }
        for (int x = x0; x <= x1; x++) Px(x, y, c);
    }

    void VLine(int x, int y0, int y1, Color32 c)
    {
        if (y1 < y0) { int t = y0; y0 = y1; y1 = t; }
        for (int y = y0; y <= y1; y++) Px(x, y, c);
    }

    /// <summary>Integer Bresenham. Clipping is per-texel in Px, which is fine at this resolution.</summary>
    void Line(int x0, int y0, int x1, int y1, Color32 c)
    {
        int dx = Mathf.Abs(x1 - x0);
        int dy = -Mathf.Abs(y1 - y0);
        int sx = (x0 < x1) ? 1 : -1;
        int sy = (y0 < y1) ? 1 : -1;
        int err = dx + dy;

        // A degenerate or absurd line cannot be allowed to spin here: the projection is fed model data
        // and a NaN would otherwise hang the frame.
        int guard = (dx - dy) + 4;
        if (guard > 4096) guard = 4096;

        while (guard-- > 0)
        {
            Px(x0, y0, c);
            if (x0 == x1 && y0 == y1) break;
            int e2 = err * 2;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    // ============================================================================================ text
    void Text(int x, int y, string s, int scale, Color32 c)
    {
        if (string.IsNullOrEmpty(s) || scale < 1) return;

        int pen = x;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch != ' ')
            {
                for (int col = 0; col < PrinterGlyphs.Width; col++)
                {
                    byte mask = PrinterGlyphs.Column(ch, col);
                    if (mask == 0) continue;
                    for (int row = 0; row < PrinterGlyphs.Height; row++)
                    {
                        if ((mask & (1 << row)) == 0) continue;
                        FillRect(pen + col * scale, y + row * scale, scale, scale, c);
                    }
                }
            }
            pen += PrinterGlyphs.Advance * scale;
        }
    }

    void TextCentred(int y, string s, int scale, Color32 c)
    {
        if (string.IsNullOrEmpty(s)) return;
        Text((_w - Ink(s, scale)) / 2, y, s, scale, c);
    }

    void TextRight(int xRight, int y, string s, int scale, Color32 c)
    {
        if (string.IsNullOrEmpty(s)) return;
        Text(xRight - Ink(s, scale), y, s, scale, c);
    }

    /// <summary>
    /// Greedy word wrap, centred in the column, at most maxLines deep. Anything past the last line is
    /// dropped rather than scrolled: the text comes off a disk the player can read again, and a page
    /// that silently continues somewhere is worse than one that visibly ends.
    /// </summary>
    int WrapCentred(int x0, int x1, int y, string s, int scale, Color32 c, int maxLines, int step)
    {
        if (string.IsNullOrEmpty(s)) return 0;

        int width = x1 - x0;
        int perLine = CharsPerLine(width, scale);
        int drawn = 0;
        int i = 0;

        while (i < s.Length && drawn < maxLines)
        {
            int end = NextBreak(s, ref i, perLine);
            if (end <= i) break;

            string row = s.Substring(i, end - i);
            Text(x0 + (width - Ink(row, scale)) / 2, y + drawn * step, row, scale, c);

            i = end;
            drawn++;
        }

        return drawn;
    }

    /// <summary>Lines the same wrap would take, without drawing any of them.</summary>
    static int WrapCount(string s, int width, int scale)
    {
        if (string.IsNullOrEmpty(s)) return 0;

        int perLine = CharsPerLine(width, scale);
        int lines = 0;
        int i = 0;

        while (i < s.Length && lines < 64)
        {
            int end = NextBreak(s, ref i, perLine);
            if (end <= i) break;
            i = end;
            lines++;
        }

        return lines;
    }

    static int CharsPerLine(int width, int scale)
    {
        return Mathf.Max(1, (width + scale) / (PrinterGlyphs.Advance * scale));
    }

    /// <summary>
    /// Advances i past leading spaces and returns where this line ends: the last space that fits, or a
    /// hard break at perLine for a word longer than the column.
    /// </summary>
    static int NextBreak(string s, ref int i, int perLine)
    {
        while (i < s.Length && (s[i] == ' ' || s[i] == '\n' || s[i] == '\r')) i++;
        if (i >= s.Length) return i;

        int hard = s.IndexOf('\n', i);
        int end = Mathf.Min(s.Length, i + perLine);
        if (hard >= 0 && hard < end) return hard;

        if (end < s.Length)
        {
            int space = s.LastIndexOf(' ', end - 1, end - i);
            if (space > i) end = space;
        }
        return end;
    }

    /// <summary>Texels a string actually inks at this scale - the trailing gutter is not part of it.</summary>
    static int Ink(string s, int scale)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        return PrinterGlyphs.MeasureWidth(s, scale) - scale;
    }

    /// <summary>Largest scale from hi down to lo at which the string fits the width. Never returns 0.</summary>
    static int FitScale(string s, int width, int hi, int lo)
    {
        if (lo < 1) lo = 1;
        for (int k = hi; k > lo; k--)
            if (Ink(s, k) <= width) return k;
        return lo;
    }

    /// <summary>Truncates to what the width holds. Defensive: the labels are authored, the widths are not.</summary>
    static string Clip(string s, int width, int scale)
    {
        if (string.IsNullOrEmpty(s)) return s;
        int fits = (width + scale) / (PrinterGlyphs.Advance * scale);
        if (fits >= s.Length) return s;
        return (fits > 0) ? s.Substring(0, fits) : "";
    }

    // ============================================================================================= crt
    void Scanlines()
    {
        if (scanlineStrength <= 0.001f) return;
        float keep = 1f - Mathf.Clamp01(scanlineStrength);

        for (int y = 1; y < _h; y += 2)
        {
            int row = (_h - 1 - y) * _w;
            for (int x = 0; x < _w; x++)
            {
                int i = row + x;
                Color32 p = _px[i];
                p.r = (byte)(p.r * keep);
                p.g = (byte)(p.g * keep);
                p.b = (byte)(p.b * keep);
                _px[i] = p;
            }
        }
    }

    static bool Blink(float hz)
    {
        return Mathf.Repeat(Time.time * hz, 1f) < 0.5f;
    }

    static Color32 ToColour32(Color c)
    {
        return new Color32((byte)(Mathf.Clamp01(c.r) * 255f),
                           (byte)(Mathf.Clamp01(c.g) * 255f),
                           (byte)(Mathf.Clamp01(c.b) * 255f), 255);
    }

    /// <summary>Pulls a colour toward the field, for a bay the selected model has no use for.</summary>
    static Color32 Dimmed(Color32 c, float t)
    {
        return new Color32((byte)(c.r * t), (byte)(c.g * t), (byte)(c.b * t), 255);
    }
}
