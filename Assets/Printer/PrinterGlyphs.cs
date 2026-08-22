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

    // ================================================================================= parsed lookup
    // s_columns[c * Width + i] is the bit column i of the glyph for char c. Bit 0 = TOP row. 128 entries
    // covers plain ASCII; anything outside it renders as the missing-glyph box.
    static readonly byte[] s_columns = new byte[128 * Width];
    static readonly bool[] s_defined = new bool[128];
    static readonly byte[] s_missing = new byte[Width];

    static PrinterGlyphs()
    {
        for (int i = 0; i < s_source.Length; i++)
        {
            string entry = s_source[i];
            int bar = entry.IndexOf('|');
            if (bar != 1) continue;                        // malformed line: skip rather than throw

            char c = entry[0];
            if (c >= 128) continue;

            string body = entry.Substring(2);
            int baseIndex = c * Width;

            for (int row = 0; row < Height; row++)
            {
                int start = row * (Width + 1);             // five cells plus the separating space
                if (start + Width > body.Length) break;
                for (int col = 0; col < Width; col++)
                {
                    if (body[start + col] != '#') continue;
                    s_columns[baseIndex + col] |= (byte)(1 << row);
                }
            }
            s_defined[c] = true;
        }

        // Missing glyph: a hollow box, so an unmapped character is obvious rather than invisible.
        s_missing[0] = 0x7F;                               // rows 0..6 lit
        s_missing[1] = 0x41;                               // top and bottom only
        s_missing[2] = 0x41;
        s_missing[3] = 0x41;
        s_missing[4] = 0x7F;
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
        char u = System.Char.ToUpperInvariant(c);
        if (u < 128 && s_defined[u]) return s_columns[u * Width + col];
        return s_missing[col];
    }

    /// <summary>True if this character has real artwork rather than the missing-glyph box.</summary>
    public static bool IsDefined(char c)
    {
        char u = System.Char.ToUpperInvariant(c);
        return u < 128 && s_defined[u];
    }
}
