// =====================================================================================================
//  PrinterScreen.cs
//  The printer's user interface: a 320x240 phosphor CRT drawn one texel at a time into a Texture2D and
//  mapped onto the monitor's own curved glass. Unity 6000.5 / URP. No namespace.
//
//  WHY THE SCREEN IS A FRAMEBUFFER AND NOT A CANVAS
//  ------------------------------------------------
//  The alternative is a world-space Canvas rendered by a second Camera into a RenderTexture, and it
//  costs a camera, a render target, a canvas, a raycaster, an EventSystem it will never use, a font
//  asset this project does not have (see PrinterGlyphs), and a flat quad that cannot follow the CRT's
//  24 mm of barrel curvature. What it buys is text layout - and this screen has eleven strings on it.
//
//  Drawing into a Color32[] instead gives exact control of every texel, which is what a period CRT
//  needs: hard aliased glyphs, one-texel rules, and scanlines that are actually one row apart rather
//  than a texture stretched over an unknown number of pixels. Uploading it is one SetPixels32 plus
//  Apply(false) - about 300 KB/s at the shipped 20 Hz, which is also the refresh rate that makes it
//  read as a machine display rather than as a game HUD.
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

    [Tooltip("Ledger the stock bars are read from. Falls back to the machine's own ledger.")]
    public PrinterFilament filament;

    [Tooltip("Recycling hatch, so a deposit can be flashed on screen as it lands. Optional.")]
    public PrinterIntake intake;

    [Tooltip("Renderer that carries the picture. Left empty, the one on this GameObject is used.")]
    public Renderer surface;

    // --------------------------------------------------------------------------------------- display
    [Header("Display")]
    [Tooltip("Texel width. 320x240 over a 34 cm CRT read from 1.35 m is about 0.9 screen pixels per " +
             "texel at 1080p, which is the point where a 2x bitmap font is comfortably legible and a " +
             "1x one is not.")]
    [Range(128, 1024)] public int textureWidth = 320;

    [Tooltip("Texel height. Keep the 4:3 ratio: the CRT's own front face measures 1.326 wide to tall.")]
    [Range(96, 768)] public int textureHeight = 240;

    [Tooltip("Redraws per second. Low on purpose - a display that updates every frame reads as a game " +
             "overlay, and this one is meant to read as hardware.")]
    [Range(2f, 60f)] public float refreshHz = 20f;

    [Tooltip("Darkening applied to every second row. 0 removes the scanlines entirely.")]
    [Range(0f, 0.6f)] public float scanlineStrength = 0.22f;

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
            TextCentred(_h / 2 - 8, "NO MACHINE", 2, colourAlarm);
            Scanlines();
            return;
        }

        // --- layout rails, derived BOTTOM-UP from the texture height. The prompt block is the one
        //     thing that must never be clipped, so it is placed first against the inner edge and
        //     everything above it takes what is left. Laying out top-down instead is how the second
        //     prompt line ends up drawn over the bezel at any height but the one it was tuned at.
        int line = PrinterGlyphs.Height * 2;        // one line of scale-2 text
        int left = 12;
        int right = _w - 12;

        int promptY = _h - 12 - (line * 2 + 4 + 6);
        int ruleC = promptY - 6;
        int stockY = ruleC - 24;
        int infoY = stockY - line - 4;
        int ruleB = infoY - 6;
        int wireBottom = ruleB - 4;
        int titleY = 11;
        int ruleA = titleY + line + 5;
        int wireTop = ruleA + 5;

        DrawTitle(titleY);
        HLine(left, right, ruleA, colourDim);

        DrawArrows(wireTop, wireBottom);
        DrawPreview(44, wireTop + 2, _w - 88, wireBottom - wireTop - 4);

        HLine(left, right, ruleB, colourDim);
        DrawCostLine(left, right, infoY);
        DrawStock(left, right, stockY);
        HLine(left, right, ruleC, colourDim);
        DrawPrompt(left, right, promptY);

        Scanlines();
    }

    void DrawTitle(int y)
    {
        PrinterModel m = (machine.State == PrinterState.Printing || machine.State == PrinterState.Warmup)
                       ? machine.ActiveJob : machine.SelectedModel;

        string name = (m != null) ? m.displayName : "NO MODELS";
        TextCentred(y, name, 2, colourBright);

        // The catalogue position, small, in the top-left corner - the reference art has no such thing
        // but a carousel with no position indicator is a carousel you get lost in.
        if (machine.ModelCount > 0)
        {
            string pos = (machine.selected + 1) + "/" + machine.ModelCount;
            Text(12, y + 2, pos, 1, colourDim);
        }
    }

    void DrawArrows(int top, int bottom)
    {
        int midY = (top + bottom) / 2 - PrinterGlyphs.Height * 4 / 2;
        float prev = (machine.previousButton != null) ? machine.previousButton.Press01 : 0f;
        float next = (machine.nextButton != null) ? machine.nextButton.Press01 : 0f;
        bool prevOver = (machine.previousButton != null) && machine.previousButton.IsHovered;
        bool nextOver = (machine.nextButton != null) && machine.nextButton.IsHovered;

        Text(10, midY, "<", 4, prevOver ? colourBright : colourNormal);
        Text(_w - 30, midY, ">", 4, nextOver ? colourBright : colourNormal);

        // A fill bar under each arrow: the console key's dwell, mirrored on screen, so the player can
        // see the press charging without looking away from the display.
        int barY = midY + PrinterGlyphs.Height * 4 + 6;
        DrawMiniBar(10, barY, 20, 4, prev, colourBright);
        DrawMiniBar(_w - 30, barY, 20, 4, next, colourBright);
    }

    void DrawMiniBar(int x, int y, int w, int h, float t, Color32 c)
    {
        if (t <= 0.001f) return;
        FillRect(x, y, Mathf.RoundToInt(w * Mathf.Clamp01(t)), h, c);
    }

    void DrawCostLine(int left, int right, int y)
    {
        float cost = machine.SelectedCostGrams;
        int channel = machine.SelectedAffordableChannel;

        // Cost is quoted for what is SELECTED even mid-print, because the player is browsing for the
        // next job while this one runs; the progress readout below already says what is happening now.
        Text(left, y, "COST", 2, colourDim);
        Text(left + 5 * PrinterGlyphs.Advance * 2, y, Mathf.RoundToInt(cost) + "G", 2,
             (channel >= 0) ? colourNormal : colourAlarm);

        string label = "---";
        Color32 swatch = colourDim;
        if (filament != null)
        {
            int show = (channel >= 0) ? channel : filament.RichestChannel;
            PrinterFilament.Channel ch = filament.GetChannel(show);
            if (ch != null)
            {
                label = ch.name;
                swatch = ToColour32(ch.colour);
            }
        }

        int labelW = PrinterGlyphs.MeasureWidth(label, 2);
        int swatchW = 12;
        int x = right - labelW - swatchW - 4;
        FillRect(x, y + 2, swatchW, 10, swatch);
        Text(x + swatchW + 4, y, label, 2, colourNormal);
    }

    void DrawStock(int left, int right, int y)
    {
        if (filament == null) return;

        int n = filament.ChannelCount;
        if (n <= 0) return;

        int gap = 4;
        int cell = (right - left - gap * (n - 1)) / n;
        if (cell < 8) return;

        for (int i = 0; i < n; i++)
        {
            PrinterFilament.Channel ch = filament.GetChannel(i);
            if (ch == null) continue;

            int x = left + i * (cell + gap);
            float t = Mathf.Clamp01(ch.grams / Mathf.Max(1f, filament.capacityPerChannel));

            Frame(x, y, cell, 10, 1, colourDim);
            int inner = Mathf.RoundToInt((cell - 2) * t);
            if (inner > 0) FillRect(x + 1, y + 1, inner, 8, ToColour32(ch.colour));

            // Grams under the bar, in the smallest type on the screen. Three digits at scale 1 is
            // 18 texels, which fits a cell as narrow as 56 px / 5 channels.
            Text(x, y + 12, Mathf.RoundToInt(ch.grams).ToString(), 1, colourDim);
        }
    }

    void DrawPrompt(int left, int right, int y)
    {
        string status = machine.StatusMessage;
        PrinterState state = machine.State;

        if (state == PrinterState.Printing || state == PrinterState.Warmup)
        {
            DrawProgress(left, right, y, state);
            return;
        }

        // A live refusal outranks the standing prompt: the player just pressed something.
        if (!string.IsNullOrEmpty(status))
        {
            bool bad = status.Contains("NOT ENOUGH") || status.Contains("TOO WIDE") ||
                       status.Contains("REMOVE") || status.Contains("EMPTY");
            Color32 c = bad ? colourAlarm : colourWarn;
            if (bad && Blink(3.5f)) c = colourBright;
            TextCentred(y, status, 2, c);
            return;
        }

        if (state == PrinterState.Ready)
        {
            TextCentred(y, "PART READY - TAKE IT", 2, Blink(1.6f) ? colourBright : colourNormal);
            TextCentred(y + 18, "OFF THE BED", 2, colourDim);
            return;
        }

        if (!machine.CanAffordSelected)
        {
            TextCentred(y, "NOT ENOUGH FILAMENT", 2, Blink(2.2f) ? colourAlarm : colourWarn);
            TextCentred(y + 18, "FEED THE HATCH", 2, colourDim);
            return;
        }

        float armWidth = machine.ArmMaxGraspWidth;
        if (armWidth > 0f && machine.SelectedWidthAcross > armWidth)
        {
            TextCentred(y, "TOO WIDE FOR ARM", 2, colourAlarm);
            TextCentred(y + 18, Mathf.RoundToInt(machine.SelectedWidthAcross * 1000f) + " MM", 2, colourDim);
            return;
        }

        // The reference prompt, with the key it actually is on this bench.
        float sel = (machine.selectButton != null) ? machine.selectButton.Press01 : 0f;
        TextCentred(y, "PRESS [SELECT] TO", 2, colourNormal);
        TextCentred(y + 18, "START PRINTING", 2, Blink(1.2f) ? colourBright : colourNormal);

        // The Select key's dwell, as an underline. Four texels tall and hard against the bottom rail:
        // there is exactly that much room left below two lines of scale-2 text.
        if (sel > 0.001f)
        {
            int barW = right - left;
            FillRect(left, y + 38, Mathf.RoundToInt(barW * sel), 4, colourBright);
        }
    }

    void DrawProgress(int left, int right, int y, PrinterState state)
    {
        bool warm = (state == PrinterState.Warmup);
        float t = warm ? machine.Warmup01 : machine.Progress01;

        string head = warm ? "HEATING NOZZLE"
                           : "LAYER " + machine.LayersBuilt + "/" + machine.LayersTotal;
        Text(left, y, head, 2, colourNormal);

        string pct = Mathf.RoundToInt(t * 100f) + "%";
        Text(right - PrinterGlyphs.MeasureWidth(pct, 2), y, pct, 2, colourBright);

        int barY = y + 16;
        int barW = right - left;
        Frame(left, barY, barW, 10, 1, colourNormal);

        int fill = Mathf.RoundToInt((barW - 4) * Mathf.Clamp01(t));
        if (fill > 0) FillRect(left + 2, barY + 2, fill, 6, warm ? colourWarn : colourBright);

        // A moving hatch inside the unfilled part, so a slow print never looks frozen.
        int hatchStart = left + 2 + fill;
        int hatchEnd = left + barW - 2;
        int phase = Mathf.FloorToInt(Time.time * 14f);
        for (int x = hatchStart; x < hatchEnd; x++)
        {
            if (((x + phase) % 6) != 0) continue;
            VLine(x, barY + 2, barY + 8, colourDim);
        }

        int secs = Mathf.CeilToInt(machine.SecondsRemaining);
        TextCentred(barY + 13, secs + "S REMAINING", 2, colourDim);
    }

    // ====================================================================================== wireframe
    /// <summary>
    /// Orthographic wireframe of the selected model, spun about its vertical axis and tilted to a
    /// three-quarter view. While a job runs the cage is CLIPPED at the printed height, so the picture
    /// and the bed show the same object - which is the cheapest possible way to make a progress bar
    /// mean something.
    /// </summary>
    void DrawPreview(int x, int y, int w, int h)
    {
        if (w < 8 || h < 8) return;

        PrinterModel m = (machine.State == PrinterState.Printing || machine.State == PrinterState.Warmup)
                       ? machine.ActiveJob : machine.SelectedModel;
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

    // ==================================================================================== raster ops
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

    // ========================================================================================== text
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
        int w = PrinterGlyphs.MeasureWidth(s, scale) - scale;   // trailing gutter is not part of the ink
        Text((_w - w) / 2, y, s, scale, c);
    }

    // ========================================================================================== crt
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
}
