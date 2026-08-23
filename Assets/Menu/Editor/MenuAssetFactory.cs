using System.IO;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

/// <summary>
/// Generates the handful of assets the menu needs -- rounded panels, chevrons, a glow,
/// a blueprint tile and a Cyrillic-capable font -- straight from code.
///
/// The point is that the menu carries no imported art: a fresh clone can rebuild every
/// pixel of it, and the shapes stay crisp at any resolution because they are drawn from
/// signed distance fields rather than scaled up from a bitmap someone once exported.
/// </summary>
public static class MenuAssetFactory
{
    public const string Dir = "Assets/Menu/Generated";

    public const string RoundRectPath    = Dir + "/UI_RoundRect.png";
    public const string RoundOutlinePath = Dir + "/UI_RoundOutline.png";
    public const string CirclePath       = Dir + "/UI_Circle.png";
    public const string ChevronPath      = Dir + "/UI_Chevron.png";
    public const string GridPath         = Dir + "/UI_Grid.png";
    public const string GlowPath         = Dir + "/UI_Glow.png";
    public const string VignettePath     = Dir + "/UI_Vignette.png";
    public const string FontPath         = Dir + "/MenuFont SDF.asset";

    const string SourceFontPath = "Assets/TextMesh Pro/Fonts/LiberationSans.ttf";

    // Corner radius of the rounded sprites, in source pixels. Doubles as the 9-slice border.
    const int Radius = 28;
    const int Box = 96;

    public struct Kit
    {
        public Sprite roundRect, roundOutline, circle, chevron, grid, glow, vignette;
        public TMP_FontAsset font;
    }

    [MenuItem("Tools/Menu/Regenerate UI Assets")]
    public static void RegenerateMenuItem()
    {
        Build(true);
        Debug.Log("[Menu] UI assets regenerated in " + Dir);
    }

    public static Kit Build(bool force)
    {
        if (!AssetDatabase.IsValidFolder(Dir))
        {
            Directory.CreateDirectory(Dir);
            AssetDatabase.Refresh();
        }

        var kit = new Kit();
        var corners = new Vector4(Radius, Radius, Radius, Radius);

        kit.roundRect    = Ensure(RoundRectPath, Box, Box, force, RoundRectPixels, corners, TextureWrapMode.Clamp);
        kit.roundOutline = Ensure(RoundOutlinePath, Box, Box, force, RoundOutlinePixels, corners, TextureWrapMode.Clamp);
        kit.circle       = Ensure(CirclePath, 64, 64, force, CirclePixels, Vector4.zero, TextureWrapMode.Clamp);
        kit.chevron      = Ensure(ChevronPath, 48, 48, force, ChevronPixels, Vector4.zero, TextureWrapMode.Clamp);
        kit.grid         = Ensure(GridPath, 160, 160, force, GridPixels, Vector4.zero, TextureWrapMode.Repeat);
        kit.glow         = Ensure(GlowPath, 256, 256, force, GlowPixels, Vector4.zero, TextureWrapMode.Clamp);
        kit.vignette     = Ensure(VignettePath, 256, 256, force, VignettePixels, Vector4.zero, TextureWrapMode.Clamp);
        kit.font         = EnsureFont();

        return kit;
    }

    // -------------------------------------------------------------------- shape maths

    /// <summary>Signed distance to a rounded box centred on the origin. Negative inside.</summary>
    static float RoundedBox(Vector2 p, Vector2 half, float r)
    {
        float qx = Mathf.Abs(p.x) - half.x + r;
        float qy = Mathf.Abs(p.y) - half.y + r;
        float outside = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude;
        return Mathf.Min(Mathf.Max(qx, qy), 0f) + outside - r;
    }

    static float Segment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 pa = p - a, ba = b - a;
        float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Mathf.Max(Vector2.Dot(ba, ba), 1e-5f));
        return (pa - ba * h).magnitude;
    }

    /// <summary>One pixel of antialiasing across the zero crossing of a distance field.</summary>
    static float Coverage(float distance) { return Mathf.Clamp01(0.5f - distance); }

    static Color White(float alpha) { return new Color(1f, 1f, 1f, alpha); }

    // ------------------------------------------------------------------- pixel writers

    delegate Color PixelShader(Vector2 p, int width, int height);

    static Color RoundRectPixels(Vector2 p, int w, int h)
    {
        float d = RoundedBox(p - new Vector2(w, h) * 0.5f, new Vector2(w, h) * 0.5f, Radius);
        return White(Coverage(d));
    }

    static Color RoundOutlinePixels(Vector2 p, int w, int h)
    {
        const float stroke = 2f;
        var half = new Vector2(w, h) * 0.5f - Vector2.one * (stroke * 0.5f);
        float d = RoundedBox(p - new Vector2(w, h) * 0.5f, half, Radius);
        return White(Coverage(Mathf.Abs(d) - stroke * 0.5f));
    }

    static Color CirclePixels(Vector2 p, int w, int h)
    {
        float d = (p - new Vector2(w, h) * 0.5f).magnitude - (w * 0.5f - 1f);
        return White(Coverage(d));
    }

    static Color ChevronPixels(Vector2 p, int w, int h)
    {
        // A ">" drawn as two joined segments, so the corner comes out as a real mitre.
        var a = new Vector2(w * 0.34f, h * 0.20f);
        var b = new Vector2(w * 0.66f, h * 0.50f);
        var c = new Vector2(w * 0.34f, h * 0.80f);
        float d = Mathf.Min(Segment(p, a, b), Segment(p, b, c)) - w * 0.055f;
        return White(Coverage(d));
    }

    static Color GridPixels(Vector2 p, int w, int h)
    {
        // One cell of a blueprint grid: two hairlines, repeated by a tiled Image.
        return White(p.x < 1f || p.y < 1f ? 1f : 0f);
    }

    static Color GlowPixels(Vector2 p, int w, int h)
    {
        float r = (p - new Vector2(w, h) * 0.5f).magnitude / (w * 0.5f);
        return White(Mathf.Pow(Mathf.Clamp01(1f - r), 2.6f));
    }

    static Color VignettePixels(Vector2 p, int w, int h)
    {
        float r = (p - new Vector2(w, h) * 0.5f).magnitude / (w * 0.5f);
        return White(Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 1.3f, r)));
    }

    // ------------------------------------------------------------------------ plumbing

    static Sprite Ensure(string path, int w, int h, bool force, PixelShader shader, Vector4 border, TextureWrapMode wrap)
    {
        if (force || !File.Exists(path))
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            var pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    pixels[y * w + x] = shader(new Vector2(x + 0.5f, y + 0.5f), w, h);

            tex.SetPixels(pixels);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer != null)
        {
            bool stale = importer.textureType != TextureImporterType.Sprite ||
                         importer.spriteBorder != border ||
                         importer.wrapMode != wrap ||
                         importer.mipmapEnabled ||
                         importer.textureCompression != TextureImporterCompression.Uncompressed;

            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = 100f;
            importer.spriteBorder = border;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.wrapMode = wrap;
            importer.filterMode = FilterMode.Bilinear;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.sRGBTexture = true;

            if (stale) importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    /// <summary>
    /// A dynamic SDF font asset built from Liberation Sans. The stock "LiberationSans SDF"
    /// that ships with TMP is a static ASCII atlas, so every Cyrillic label would come out
    /// as a missing-glyph box. This one is pre-baked with Latin plus Cyrillic and left
    /// dynamic, so anything typed later still resolves instead of failing silently.
    ///
    /// It is never rebuilt over an existing asset: the atlas is exactly the kind of thing
    /// someone tunes by hand later, and a rebuild would throw that away.
    /// </summary>
    public static TMP_FontAsset EnsureFont()
    {
        var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);
        if (existing != null) return existing;

        var source = AssetDatabase.LoadAssetAtPath<Font>(SourceFontPath);
        if (source == null)
        {
            Debug.LogError("[Menu] " + SourceFontPath + " is missing. Import TMP Essential Resources " +
                           "(Window > TextMeshPro > Import TMP Essential Resources) and build again.");
            return null;
        }

        var font = TMP_FontAsset.CreateFontAsset(source, 90, 9, GlyphRenderMode.SDFAA, 1024, 1024,
                                                 AtlasPopulationMode.Dynamic, true);
        if (font == null)
        {
            Debug.LogError("[Menu] Could not create the menu font asset from " + SourceFontPath);
            return null;
        }

        font.name = "MenuFont SDF";
        AssetDatabase.CreateAsset(font, FontPath);

        if (font.atlasTextures != null && font.atlasTextures.Length > 0 && font.atlasTextures[0] != null)
        {
            font.atlasTextures[0].name = "MenuFont Atlas";
            AssetDatabase.AddObjectToAsset(font.atlasTextures[0], font);
        }
        if (font.material != null)
        {
            font.material.name = "MenuFont Material";
            AssetDatabase.AddObjectToAsset(font.material, font);
        }

        string missing;
        font.TryAddCharacters(Charset(), out missing);
        if (!string.IsNullOrEmpty(missing))
            Debug.LogWarning("[Menu] Liberation Sans has no glyph for: " + missing);

        EditorUtility.SetDirty(font);
        AssetDatabase.SaveAssets();
        AssetDatabase.ImportAsset(FontPath);

        return AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);
    }

    static string Charset()
    {
        var sb = new StringBuilder();
        for (int c = 0x0020; c <= 0x007E; c++) sb.Append((char)c);   // ASCII
        for (int c = 0x0400; c <= 0x045F; c++) sb.Append((char)c);   // Cyrillic, Yo included
        sb.Append(' ');                                         // no-break space
        sb.Append("«»–—‘’“”„…•·×№");
        sb.Append("←↑→↓");
        return sb.ToString();
    }
}
