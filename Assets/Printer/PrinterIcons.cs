// =====================================================================================================
//  PrinterIcons.cs
//  The pictograms the printer's CRT draws beside each component in its parts list, in the same
//  hand-authored bitmap idiom as PrinterGlyphs. Unity 6000.5 / URP. No namespace.
//
//  WHY PIXEL ART AND NOT A RENDER OF THE REAL PROP
//  -----------------------------------------------
//  The obvious alternative is a second camera pointed at each bench prop, rendering into a small
//  RenderTexture the screen blits down. That is one camera and one render target per component, all of
//  them alive every frame so the picture is there the moment the player looks at the CRT, to produce
//  five thumbnails that never change. It is also the wrong PICTURE: a lit, shaded, antialiased render
//  resampled to 28 x 24 texels is a grey smudge, and this display is a 1980s phosphor monitor whose
//  entire visual argument is that every texel is deliberate.
//
//  Twelve rows of fourteen characters per icon costs nothing, is readable in the source, and can be
//  fixed with a keyboard.
//
//  FOUR INKS, NOT ONE
//  ------------------
//      '.'  nothing        the field shows through
//      ':'  dim            interior shading, so a solid body is not a solid blob
//      '#'  bright         outlines and highlights
//      'o'  channel        filled with the FILAMENT COLOUR of the component the icon stands for
//
//  The 'o' ink is what ties the list together: the icon, the swatch beside it and the stock bar under
//  the name are all the same colour, so a player who has learned "the blue one" can find it by shape
//  or by colour and never has to read the label at all.
// =====================================================================================================

using UnityEngine;

/// <summary>Which pictogram a filament channel shows on the CRT. Serialised on PrinterFilament.Channel.</summary>
public enum PrinterIconKind
{
    Block = 0,
    Spool = 1,
    Motor = 2,
    Coil = 3,
    Base = 4,
    Actuator = 5,
    Battery = 6,
    Chip = 7,
}

public static class PrinterIcons
{
    // ------------------------------------------------------------------------------------- constants
    /// <summary>Columns in every icon. All icons share one grid so a list of them lines up.</summary>
    public const int Width = 14;

    /// <summary>Rows in every icon.</summary>
    public const int Height = 12;

    /// <summary>Ink levels returned by Ink().</summary>
    public const byte InkNone = 0;
    public const byte InkDim = 1;
    public const byte InkBright = 2;
    public const byte InkColour = 3;

    // ==================================================================================== the artwork
    // One entry per PrinterIconKind, in enum order. Twelve rows of fourteen, top row first.
    static readonly string[][] s_source =
    {
        // Block - the fallback: a plain extruded slab, for a channel nobody has named yet.
        new[]
        {
            "..##########..",
            ".#::::::::::#.",
            "#::::::::::::#",
            "#oooooooooooo#",
            "#oooooooooooo#",
            "#oooooooooooo#",
            "#oooooooooooo#",
            "#oooooooooooo#",
            "#oooooooooooo#",
            "#oooooooooooo#",
            "##############",
            "..............",
        },

        // Spool - a reel of filament seen from the side: two flanges with the winding between them.
        new[]
        {
            "###........###",
            "###........###",
            "###oooooooo###",
            "###o::::::o###",
            "###oooooooo###",
            "###o::::::o###",
            "###oooooooo###",
            "###o::::::o###",
            "###oooooooo###",
            "###........###",
            "###........###",
            "..............",
        },

        // Motor - a can with an output shaft on top and a mounting flange either side.
        new[]
        {
            ".....####.....",
            ".....#oo#.....",
            "..##########..",
            ".############.",
            "##oooooooooo##",
            "##oooooooooo##",
            ".#oooooooooo#.",
            ".#o::::::::o#.",
            ".#oooooooooo#.",
            ".#oooooooooo#.",
            ".############.",
            "..............",
        },

        // Coil - a bobbin: two end plates with the winding pinched between them.
        new[]
        {
            ".############.",
            ".#oooooooooo#.",
            ".############.",
            "...#::::::#...",
            "...#oooooo#...",
            "...#::::::#...",
            "...#oooooo#...",
            "...#::::::#...",
            ".############.",
            ".#oooooooooo#.",
            ".############.",
            "..............",
        },

        // Base - a plate with a raised boss, i.e. something other parts bolt down onto.
        new[]
        {
            "..............",
            "....######....",
            "...#oooooo#...",
            "...########...",
            ".############.",
            "#oooooooooooo#",
            "#o::::::::::o#",
            "#oooooooooooo#",
            ".############.",
            "..#........#..",
            "..............",
            "..............",
        },

        // Actuator - a cylinder with the rod out and the mounting eye at the far end.
        new[]
        {
            "......##......",
            "......##......",
            "....######....",
            "...########...",
            "..#oooooooo#..",
            "..#o::::::o#..",
            "..#oooooooo#..",
            "..#o::::::o#..",
            "..#oooooooo#..",
            "...########...",
            "....#....#....",
            "..............",
        },

        // Battery - a pack with its two terminals proud of the top.
        new[]
        {
            "..###....###..",
            "..###....###..",
            ".############.",
            "#oooooooooooo#",
            "#o::::::::::o#",
            "#oooooooooooo#",
            "#o::::::::::o#",
            "#oooooooooooo#",
            "#o::::::::::o#",
            "#oooooooooooo#",
            ".############.",
            "..............",
        },

        // Chip - a package with pins down both sides, which is the one silhouette nothing else has.
        new[]
        {
            ".#..#..#..#...",
            ".#..#..#..#...",
            "##############",
            "#oooooooooooo#",
            "#o##########o#",
            "#o#::::::::#o#",
            "#o#::::::::#o#",
            "#o##########o#",
            "#oooooooooooo#",
            "##############",
            ".#..#..#..#...",
            ".#..#..#..#...",
        },
    };

    // ================================================================================= parsed lookup
    static readonly byte[] s_ink = new byte[8 * Width * Height];
    static readonly int s_count;

    static PrinterIcons()
    {
        s_count = s_source.Length;

        for (int k = 0; k < s_count; k++)
        {
            string[] rows = s_source[k];
            int baseIndex = k * Width * Height;

            for (int y = 0; y < Height; y++)
            {
                if (y >= rows.Length) break;
                string row = rows[y];

                for (int x = 0; x < Width && x < row.Length; x++)
                {
                    byte ink;
                    switch (row[x])
                    {
                        case ':': ink = InkDim; break;
                        case '#': ink = InkBright; break;
                        case 'o': ink = InkColour; break;
                        default: ink = InkNone; break;
                    }
                    s_ink[baseIndex + y * Width + x] = ink;
                }
            }
        }
    }

    // ========================================================================================= public
    /// <summary>Ink level of one cell: InkNone, InkDim, InkBright or InkColour. Out of range reads as None.</summary>
    public static byte Ink(PrinterIconKind kind, int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return InkNone;

        int k = (int)kind;
        if (k < 0 || k >= s_count) k = 0;                  // an enum value from a newer scene: fall back

        return s_ink[k * Width * Height + y * Width + x];
    }
}
