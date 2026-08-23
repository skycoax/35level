using UnityEngine;

/// <summary>
/// The one place the menu's palette and metrics are written down.
/// The scene builder paints with these values and the widgets use them as field
/// defaults, so a rebuild and a hand-tweak never disagree about what "accent" means.
/// </summary>
public static class MenuTheme
{
    // ------------------------------------------------------------------- colour
    // Graphite workshop at night, lit by one hot filament.
    public static readonly Color BackdropTop    = new Color32(0x1A, 0x1F, 0x27, 0xFF);
    public static readonly Color BackdropBottom = new Color32(0x07, 0x09, 0x0C, 0xFF);
    public static readonly Color Accent         = new Color32(0xFF, 0x9A, 0x2E, 0xFF);
    public static readonly Color AccentDim      = new Color32(0x6E, 0x43, 0x14, 0xFF);
    public static readonly Color TextPrimary    = new Color32(0xED, 0xF1, 0xF5, 0xFF);
    public static readonly Color TextMuted      = new Color32(0x79, 0x85, 0x93, 0xFF);
    public static readonly Color TextFaint      = new Color32(0x4E, 0x57, 0x62, 0xFF);
    public static readonly Color TextDisabled   = new Color32(0x3A, 0x41, 0x49, 0xFF);
    public static readonly Color Panel          = new Color32(0x13, 0x17, 0x1E, 0xFF);
    public static readonly Color PanelEdge      = new Color32(0x2B, 0x33, 0x3E, 0xFF);
    public static readonly Color Field          = new Color32(0x0C, 0x0F, 0x14, 0xFF);
    public static readonly Color RowIdle        = new Color32(0xFF, 0xFF, 0xFF, 0x00);
    public static readonly Color RowActive      = new Color32(0xFF, 0x9A, 0x2E, 0x16);
    public static readonly Color Scrim          = new Color32(0x03, 0x04, 0x06, 0xC4);

    // ------------------------------------------------------------------ metrics
    public const float ReferenceWidth  = 1920f;
    public const float ReferenceHeight = 1080f;
    public const float Margin          = 150f;   // left gutter of the menu column
    public const float MenuWidth       = 540f;
    public const float RowHeight       = 88f;

    /// <summary>Time constant for widget state changes. Short enough to feel instant, long enough to read as motion.</summary>
    public const float Snappy = 0.07f;
}
