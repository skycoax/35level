// =====================================================================================================
//  PrinterGlyphs.cs
//  The 5x7 bitmap font the printer's CRT is drawn with, plus the blitter that stamps it into a
//  Color32 framebuffer. Unity 6000.5 / URP. No namespace (matches Grabbable.cs / RobotArmCursorIK.cs).
//
//  WHY A HAND-ROLLED FONT AND NOT TEXTMESHPRO
//  ------------------------------------------
//  The screen this feeds is 320x240 texels stretched over a 34 x 26 cm CRT that the player reads from
//  about 1.35 m away - roughly 208 screen pixels tall at 1080p. At that size a vector font is being
//  resampled down to something between five and twelve pixels per glyph, and the result is a grey
//  smear whichever way the filtering falls. A bitmap font sampled with FilterMode.Point is the only
//  thing that stays crisp, because every texel it writes lands on a whole pixel of the CRT.
//
//  There is a second, harder reason. TextMeshPro ships inside com.unity.ugui in Unity 6, but its
//  DEFAULT FONT ASSET does not: it arrives with "TMP Essential Resources", which this project has
//  never imported (there is no Assets/TextMesh Pro/ folder). A TMP_Text with no font asset renders
//  nothing and logs, so wiring the screen through TMP would mean importing a package's sample content
//  as a build step. A world-space Canvas would also need its own Camera and RenderTexture to reach a
//  curved CRT. Five hundred bytes of font data avoids all of it.
//
//  THE DATA FORMAT IS DELIBERATELY THE UGLY-BUT-READABLE ONE
//  ---------------------------------------------------------
//  Each glyph is one source line: seven space-separated rows of five characters, '#' lit and '.' dark,
//  read top row first. It is verbose next to five hex bytes per glyph, but a glyph you can SEE in the
//  source is a glyph you can fix without a tool, and getting a letter wrong here is otherwise invisible
//  until it is on the screen upside down. Parsing happens once, in the static constructor, into a
//  flat byte[] of column masks - bit 0 is the TOP row - so the blitter is a shift and a mask per texel
//  and allocates nothing.
//
//  Unknown characters fall back to a hollow box rather than to a space: a missing glyph should look
//  like a bug, not like a typo.
//
//  TWO ALPHABETS
//  -------------
//  ASCII is stored by character, Cyrillic by codepoint offset (see the second table). That asymmetry
//  is on purpose: the ASCII entries are readable as "A|.###. ..." in the source, while writing the
//  Cyrillic ones the same way would put non-ASCII characters in a file that only ever needs to
//  DESCRIBE them. The captions themselves live in PrinterScreen, where they are inspector fields.
// =====================================================================================================

using UnityEngine;

public static class PrinterGlyphs
{
    // ------------------------------------------------------------------------------------- constants
    /// <summary>Lit columns per glyph.</summary>
    public const int Width = 5;

    /// <summary>Lit rows per glyph.</summary>
    public const int Height = 7;

    /// <summary>Columns from one glyph's left edge to the next, i.e. Width plus a one-texel gutter.</summary>
    public const int Advance = 6;

    /// <summary>Rows from one text line's top to the next, i.e. Height plus a one-texel gutter.</summary>
    public const int LineHeight = 8;

    // ================================================================================== the font data
    // One entry per glyph: the character, then seven rows of five, top row first.
    // Keep this list sorted the way a keyboard is, not alphabetically: digits, letters, punctuation.
    static readonly string[] s_source =
    {
        " " + "|" + "..... ..... ..... ..... ..... ..... .....",

        "0" + "|" + ".###. #...# #..## #.#.# ##..# #...# .###.",
        "1" + "|" + "..#.. .##.. ..#.. ..#.. ..#.. ..#.. .###.",
        "2" + "|" + ".###. #...# ....# ...#. ..#.. .#... #####",
        "3" + "|" + "##### ...#. ..#.. ...#. ....# #...# .###.",
        "4" + "|" + "...#. ..##. .#.#. #..#. ##### ...#. ...#.",
        "5" + "|" + "##### #.... ####. ....# ....# #...# .###.",
        "6" + "|" + "..##. .#... #.... ####. #...# #...# .###.",
        "7" + "|" + "##### ....# ...#. ..#.. .#... .#... .#...",
        "8" + "|" + ".###. #...# #...# .###. #...# #...# .###.",
        "9" + "|" + ".###. #...# #...# .#### ....# ...#. .##..",

        "A" + "|" + ".###. #...# #...# ##### #...# #...# #...#",
        "B" + "|" + "####. #...# #...# ####. #...# #...# ####.",
        "C" + "|" + ".###. #...# #.... #.... #.... #...# .###.",
        "D" + "|" + "####. #...# #...# #...# #...# #...# ####.",
        "E" + "|" + "##### #.... #.... ####. #.... #.... #####",
        "F" + "|" + "##### #.... #.... ####. #.... #.... #....",
        "G" + "|" + ".###. #...# #.... #.### #...# #...# .###.",
        "H" + "|" + "#...# #...# #...# ##### #...# #...# #...#",
        "I" + "|" + "##### ..#.. ..#.. ..#.. ..#.. ..#.. #####",
        "J" + "|" + "..### ...#. ...#. ...#. ...#. #..#. .##..",
        "K" + "|" + "#...# #..#. #.#.. ##... #.#.. #..#. #...#",
        "L" + "|" + "#.... #.... #.... #.... #.... #.... #####",
        "M" + "|" + "#...# ##.## #.#.# #...# #...# #...# #...#",
        "N" + "|" + "#...# ##..# #.#.# #..## #...# #...# #...#",
        "O" + "|" + ".###. #...# #...# #...# #...# #...# .###.",
        "P" + "|" + "####. #...# #...# ####. #.... #.... #....",
        "Q" + "|" + ".###. #...# #...# #...# #.#.# #..#. .##.#",
        "R" + "|" + "####. #...# #...# ####. #.#.. #..#. #...#",
        "S" + "|" + ".#### #.... #.... .###. ....# ....# ####.",
        "T" + "|" + "##### ..#.. ..#.. ..#.. ..#.. ..#.. ..#..",
        "U" + "|" + "#...# #...# #...# #...# #...# #...# .###.",
        "V" + "|" + "#...# #...# #...# #...# #...# .#.#. ..#..",
        "W" + "|" + "#...# #...# #...# #...# #.#.# ##.## #...#",
        "X" + "|" + "#...# #...# .#.#. ..#.. .#.#. #...# #...#",
        "Y" + "|" + "#...# #...# .#.#. ..#.. ..#.. ..#.. ..#..",
        "Z" + "|" + "##### ....# ...#. ..#.. .#... #.... #####",

        "." + "|" + "..... ..... ..... ..... ..... .##.. .##..",
        "," + "|" + "..... ..... ..... ..... .##.. .##.. .#...",
        ":" + "|" + "..... .##.. .##.. ..... .##.. .##.. .....",
        ";" + "|" + "..... .##.. .##.. ..... .##.. .##.. .#...",
        "-" + "|" + "..... ..... ..... ##### ..... ..... .....",
        "+" + "|" + "..... ..#.. ..#.. ##### ..#.. ..#.. .....",
        "=" + "|" + "..... ..... ##### ..... ##### ..... .....",
        "/" + "|" + "....# ...#. ...#. ..#.. .#... .#... #....",
        "*" + "|" + "..... #.#.# .###. ##### .###. #.#.# .....",
        "%" + "|" + "##..# ##.#. ...#. ..#.. .#... .#.## #..##",
        "(" + "|" + "..##. .#... #.... #.... #.... .#... ..##.",
        ")" + "|" + ".##.. ...#. ....# ....# ....# ...#. .##..",
        "[" + "|" + ".###. .#... .#... .#... .#... .#... .###.",
        "]" + "|" + ".###. ...#. ...#. ...#. ...#. ...#. .###.",
        "<" + "|" + "...#. ..#.. .#... #.... .#... ..#.. ...#.",
        ">" + "|" + ".#... ..#.. ...#. ....# ...#. ..#.. .#...",
        "!" + "|" + "..#.. ..#.. ..#.. ..#.. ..#.. ..... ..#..",
        "?" + "|" + ".###. #...# ....# ...#. ..#.. ..... ..#..",
        "_" + "|" + "..... ..... ..... ..... ..... ..... #####",
        "'" + "|" + "..#.. ..#.. ..... ..... ..... ..... .....",
        "\"" + "|" + ".#.#. .#.#. ..... ..... ..... ..... .....",
        "#" + "|" + ".#.#. ##### .#.#. ##### .#.#. ..... .....",
    };

    // ================================================================================ cyrillic block
    // The rest of this game's interface is Russian (Assets/Menu), so the printer's panel captions are
    // too, and the 5x7 grid has to carry them.
    //
    // These entries are indexed BY CODEPOINT rather than written as literals: the table below is
    // U+0410..U+042F in Unicode order, one line per letter, so this file contains no Cyrillic
    // characters of its own and cannot be broken by an editor that saves it as ANSI. The comment on
    // each line names the letter the only way ASCII can.
    //
    // Five columns is not a lot for this alphabet. Sh and Shch get their vertical strokes at the cost
    // of the gap between them, Y (yeru) closes its bowl against the stem, and the descenders of Ts,
    // Shch and U live in the bottom row rather than below the baseline - there is no below-the-baseline
    // in a fixed 7-row cell. They read correctly at the sizes this screen uses.
    static readonly string[] s_cyrillicSource =
    {
        ".###. #...# #...# ##### #...# #...# #...#",   // 0410 A
        "##### #.... #.... ####. #...# #...# ####.",   // 0411 BE
        "####. #...# #...# ####. #...# #...# ####.",   // 0412 VE
        "##### #.... #.... #.... #.... #.... #....",   // 0413 GHE
        "..### ..#.# ..#.# .#..# .#..# ##### #...#",   // 0414 DE
        "##### #.... #.... ####. #.... #.... #####",   // 0415 IE
        "#.#.# #.#.# .###. ..#.. .###. #.#.# #.#.#",   // 0416 ZHE
        ".###. #...# ....# ..##. ....# #...# .###.",   // 0417 ZE
        "#...# #...# #..## #.#.# ##..# #...# #...#",   // 0418 I
        ".###. #...# #..## #.#.# ##..# #...# #...#",   // 0419 SHORT I
        "#...# #..#. #.#.. ##... #.#.. #..#. #...#",   // 041A KA
        "..### .#..# .#..# .#..# .#..# #...# #...#",   // 041B EL
        "#...# ##.## #.#.# #...# #...# #...# #...#",   // 041C EM
        "#...# #...# #...# ##### #...# #...# #...#",   // 041D EN
        ".###. #...# #...# #...# #...# #...# .###.",   // 041E O
        "##### #...# #...# #...# #...# #...# #...#",   // 041F PE
        "####. #...# #...# ####. #.... #.... #....",   // 0420 ER
        ".###. #...# #.... #.... #.... #...# .###.",   // 0421 ES
        "##### ..#.. ..#.. ..#.. ..#.. ..#.. ..#..",   // 0422 TE
        "#...# #...# #...# .#### ....# #...# .###.",   // 0423 U
        "..#.. .###. #.#.# #.#.# #.#.# .###. ..#..",   // 0424 EF
        "#...# #...# .#.#. ..#.. .#.#. #...# #...#",   // 0425 HA
        "#...# #...# #...# #...# #...# ##### ....#",   // 0426 TSE
        "#...# #...# #...# .#### ....# ....# ....#",   // 0427 CHE
        "#.#.# #.#.# #.#.# #.#.# #.#.# #.#.# #####",   // 0428 SHA
        "#.#.# #.#.# #.#.# #.#.# #.#.# ##### ....#",   // 0429 SHCHA
        "##... .#... .#... .###. .#..# .#..# .###.",   // 042A HARD SIGN
        "#...# #...# ###.# #.#.# #.#.# #.#.# ###.#",   // 042B YERU
        "#.... #.... ####. #...# #...# #...# ####.",   // 042C SOFT SIGN
        ".###. #...# ....# ..### ....# #...# .###.",   // 042D E
        "#..#. #.#.# #.#.# ###.# #.#.# #.#.# #..#.",   // 042E YU
        ".#### #...# #...# .#### ..#.# .#..# #...#",   // 042F YA
    };

    // YO (U+0401) sits outside the contiguous block, so it gets its own line: the diaeresis takes the
    // top row and IE is squeezed into the six below it.
    const string CyrillicYo = ".#.#. ##### #.... ####. #.... #.... #####";

    // ================================================================================= parsed lookup
    // s_columns[c * Width + i] is the bit column i of the glyph for char c. Bit 0 = TOP row. 128 entries
    // covers plain ASCII; anything outside it renders as the missing-glyph box.
    static readonly byte[] s_columns = new byte[128 * Width];
    static readonly bool[] s_defined = new bool[128];
    static readonly byte[] s_missing = new byte[Width];

    // The Cyrillic block, U+0410..U+042F, packed the same way and indexed by codepoint offset.
    const int CyrillicFirst = 0x410;
    const int CyrillicLast = 0x42F;
    const int CyrillicYoCode = 0x401;
    static readonly byte[] s_cyrillic = new byte[(CyrillicLast - CyrillicFirst + 1) * Width];
    static readonly byte[] s_yo = new byte[Width];

    static PrinterGlyphs()
    {
        for (int i = 0; i < s_source.Length; i++)
        {
            string entry = s_source[i];
            int bar = entry.IndexOf('|');
            if (bar != 1) continue;                        // malformed line: skip rather than throw

            char c = entry[0];
            if (c >= 128) continue;

            ParseGlyph(entry.Substring(2), s_columns, c * Width);
            s_defined[c] = true;
        }

        for (int i = 0; i < s_cyrillicSource.Length && i <= CyrillicLast - CyrillicFirst; i++)
            ParseGlyph(s_cyrillicSource[i], s_cyrillic, i * Width);

        ParseGlyph(CyrillicYo, s_yo, 0);

        // Missing glyph: a hollow box, so an unmapped character is obvious rather than invisible.
        s_missing[0] = 0x7F;                               // rows 0..6 lit
        s_missing[1] = 0x41;                               // top and bottom only
        s_missing[2] = 0x41;
        s_missing[3] = 0x41;
        s_missing[4] = 0x7F;
    }

    /// <summary>
    /// Turns one "..... ..... ..." line into Width column masks, bit 0 = top row, ORed into dst at
    /// baseIndex. Rows past the end of the string are simply left dark - a truncated line loses its
    /// bottom, which is visible on screen, rather than throwing on a font table nobody can debug.
    /// </summary>
    static void ParseGlyph(string body, byte[] dst, int baseIndex)
    {
        if (body == null) return;

        for (int row = 0; row < Height; row++)
        {
            int start = row * (Width + 1);                 // five cells plus the separating space
            if (start + Width > body.Length) break;
            for (int col = 0; col < Width; col++)
            {
                if (body[start + col] != '#') continue;
                dst[baseIndex + col] |= (byte)(1 << row);
            }
        }
    }

    // ========================================================================================= public
    /// <summary>Texel width of a string drawn at this scale, gutter after the last glyph included.</summary>
    public static int MeasureWidth(string text, int scale)
    {
        if (text == null) return 0;
        return text.Length * Advance * scale;
    }

    /// <summary>
    /// Column mask for one character. Bit 0 is the TOP row, which is the orientation the CRT draws in;
    /// PrinterScreen flips to texture space once, at blit time, so nothing else has to think about it.
    /// </summary>
    public static byte Column(char c, int col)
    {
        if (col < 0 || col >= Width) return 0;

        // ToUpperInvariant folds the Cyrillic lowercase block onto the uppercase one as well, so a
        // caption typed in either case draws from the same 32 glyphs.
        char u = System.Char.ToUpperInvariant(c);

        if (u < 128) return s_defined[u] ? s_columns[u * Width + col] : s_missing[col];
        if (u >= CyrillicFirst && u <= CyrillicLast) return s_cyrillic[(u - CyrillicFirst) * Width + col];
        if (u == CyrillicYoCode) return s_yo[col];

        return s_missing[col];
    }

    /// <summary>True if this character has real artwork rather than the missing-glyph box.</summary>
    public static bool IsDefined(char c)
    {
        char u = System.Char.ToUpperInvariant(c);
        if (u < 128) return s_defined[u];
        return (u >= CyrillicFirst && u <= CyrillicLast) || u == CyrillicYoCode;
    }
}
