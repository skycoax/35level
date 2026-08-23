using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Player-facing options: loaded before the first scene, applied to the engine, saved
/// to PlayerPrefs. Deliberately short -- every entry here is something the build
/// actually honours, so the settings screen never shows a control that does nothing.
/// </summary>
public static class GameSettings
{
    const string KeyMaster  = "opt.audio.master";
    const string KeyQuality = "opt.gfx.quality";
    const string KeyVSync   = "opt.gfx.vsync";
    const string KeyMode    = "opt.screen.mode";
    const string KeyWidth   = "opt.screen.width";
    const string KeyHeight  = "opt.screen.height";

    /// <summary>The window modes offered, in the order the settings screen shows them.</summary>
    public static readonly FullScreenMode[] WindowModes =
    {
        FullScreenMode.ExclusiveFullScreen,
        FullScreenMode.FullScreenWindow,
        FullScreenMode.Windowed,
    };

    public static readonly string[] WindowModeNames =
    {
        "Полноэкранный",
        "Без рамки",
        "Оконный",
    };

    public static float MasterVolume { get; set; }
    public static int QualityLevel { get; set; }
    public static bool VSync { get; set; }
    public static FullScreenMode WindowMode { get; set; }
    public static Vector2Int Resolution { get; set; }

    public static bool Loaded { get; private set; }

    /// <summary>
    /// Whether the platform lets the game choose its own resolution, window mode and vsync.
    /// False in a browser: the canvas belongs to the page that embeds it and the frame rate
    /// belongs to requestAnimationFrame, so those three rows are hidden there rather than
    /// shown doing nothing -- and, more importantly, never written to the engine.
    /// </summary>
    public static bool ScreenOptionsSupported
    {
        get
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return false;
#else
            return true;
#endif
        }
    }

    /// <summary>Raised after <see cref="Apply"/>, for anything that mirrors the settings.</summary>
    public static event Action Applied;

    /// <summary>
    /// Runs before the first scene of a build, so the game obeys the saved settings even
    /// when the player boots straight into gameplay without passing through the menu.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    public static void LoadAndApply()
    {
        Load();
        Apply();
    }

    public static void Load()
    {
        MasterVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(KeyMaster, 0.8f));
        QualityLevel = Mathf.Clamp(PlayerPrefs.GetInt(KeyQuality, QualitySettings.GetQualityLevel()),
                                   0, Mathf.Max(QualitySettings.names.Length - 1, 0));
        VSync = PlayerPrefs.GetInt(KeyVSync, QualitySettings.vSyncCount > 0 ? 1 : 0) != 0;

        int mode = PlayerPrefs.GetInt(KeyMode, IndexOfMode(Screen.fullScreenMode));
        WindowMode = WindowModes[Mathf.Clamp(mode, 0, WindowModes.Length - 1)];

        var native = Screen.currentResolution;
        Resolution = ScreenOptionsSupported
            ? new Vector2Int(
                Mathf.Max(PlayerPrefs.GetInt(KeyWidth,  native.width),  640),
                Mathf.Max(PlayerPrefs.GetInt(KeyHeight, native.height), 480))
            // In a browser the only honest answer is the canvas the page handed us, and a size
            // saved on someone's desktop must never come back to fight it.
            : new Vector2Int(Screen.width, Screen.height);

        Loaded = true;
    }

    public static void Apply()
    {
        if (!Loaded) Load();

        AudioListener.volume = MasterVolume;

        // Order matters: switching quality level overwrites vSyncCount from the quality
        // asset, so the player's choice has to be written after it.
        if (QualitySettings.names.Length > 0)
            QualitySettings.SetQualityLevel(Mathf.Clamp(QualityLevel, 0, QualitySettings.names.Length - 1), true);
        if (ScreenOptionsSupported) QualitySettings.vSyncCount = VSync ? 1 : 0;

        // The editor owns its own Game view size; forcing a resolution there just fights
        // the developer. A browser canvas is owned by the page that embeds it -- calling
        // SetResolution inside an itch.io frame pins the canvas to a size the frame never
        // had, and the game ends up cropped or letterboxed. Desktop builds only.
        if (ScreenOptionsSupported && !Application.isEditor)
        {
            bool sameSize = Screen.width == Resolution.x && Screen.height == Resolution.y;
            if (!sameSize || Screen.fullScreenMode != WindowMode)
                Screen.SetResolution(Resolution.x, Resolution.y, WindowMode);
        }

        if (Applied != null) Applied();
    }

    public static void Save()
    {
        PlayerPrefs.SetFloat(KeyMaster, MasterVolume);
        PlayerPrefs.SetInt(KeyQuality, QualityLevel);

        // Where the screen is not ours to set, it is not ours to remember either: writing the
        // current canvas size back would overwrite the player's desktop choice with a browser one.
        if (ScreenOptionsSupported)
        {
            PlayerPrefs.SetInt(KeyVSync, VSync ? 1 : 0);
            PlayerPrefs.SetInt(KeyMode, IndexOfMode(WindowMode));
            PlayerPrefs.SetInt(KeyWidth, Resolution.x);
            PlayerPrefs.SetInt(KeyHeight, Resolution.y);
        }

        PlayerPrefs.Save();
    }

    public static int IndexOfMode(FullScreenMode mode)
    {
        for (int i = 0; i < WindowModes.Length; i++)
            if (WindowModes[i] == mode) return i;
        return 1;   // borderless is the safe default on desktop
    }

    /// <summary>
    /// Distinct display sizes, largest first. Falls back to a standard ladder when the
    /// platform reports nothing useful -- which is what the editor does.
    /// </summary>
    public static List<Vector2Int> AvailableResolutions()
    {
        if (!Loaded) Load();

        // A browser has exactly one "display": the canvas it gave us. Screen.resolutions there
        // is a fiction, so offer the truth and let the settings sheet hide the row.
        if (!ScreenOptionsSupported)
            return new List<Vector2Int> { new Vector2Int(Screen.width, Screen.height) };

        var seen = new HashSet<long>();
        var list = new List<Vector2Int>();

        foreach (var r in Screen.resolutions)
        {
            if (r.width < 640 || r.height < 480) continue;
            long key = ((long)r.width << 32) | (uint)r.height;
            if (seen.Add(key)) list.Add(new Vector2Int(r.width, r.height));
        }

        if (list.Count == 0)
        {
            list.Add(new Vector2Int(1280, 720));
            list.Add(new Vector2Int(1600, 900));
            list.Add(new Vector2Int(1920, 1080));
            list.Add(new Vector2Int(2560, 1440));
            list.Add(new Vector2Int(3840, 2160));
        }

        // Make sure whatever is stored is reachable, even if the display no longer offers it.
        if (!list.Contains(Resolution) && Resolution.x >= 640) list.Add(Resolution);

        list.Sort((a, b) => (b.x * b.y).CompareTo(a.x * a.y));
        return list;
    }
}
