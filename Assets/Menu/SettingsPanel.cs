using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Binds the settings sheet to <see cref="GameSettings"/>. Changes land immediately so
/// the player can see what they did; the write to disk happens once, when the sheet closes.
/// </summary>
[RequireComponent(typeof(MenuPanel))]
public class SettingsPanel : MonoBehaviour
{
    [Header("Controls")]
    public OptionStepper resolutionStepper;
    public OptionStepper windowModeStepper;
    public OptionStepper qualityStepper;
    public OptionStepper vsyncStepper;
    public Slider volumeSlider;
    public TMP_Text volumeReadout;

    [Header("Notes")]
    [Tooltip("Shown in the editor, where screen settings are ignored on purpose.")]
    public GameObject editorNotice;

    static readonly string[] OnOff = { "Выкл", "Вкл" };

    List<Vector2Int> resolutions = new List<Vector2Int>();
    bool binding;

    MenuPanel panel;

    void Awake()
    {
        panel = GetComponent<MenuPanel>();
        HideRowsThePlatformIgnores();

        if (resolutionStepper != null) resolutionStepper.Changed += OnResolutionChanged;
        if (windowModeStepper != null) windowModeStepper.Changed += OnWindowModeChanged;
        if (qualityStepper    != null) qualityStepper.Changed    += OnQualityChanged;
        if (vsyncStepper      != null) vsyncStepper.Changed      += OnVSyncChanged;
        if (volumeSlider      != null) volumeSlider.onValueChanged.AddListener(OnVolumeChanged);

        if (editorNotice != null) editorNotice.SetActive(Application.isEditor);
    }

    void OnDestroy()
    {
        if (resolutionStepper != null) resolutionStepper.Changed -= OnResolutionChanged;
        if (windowModeStepper != null) windowModeStepper.Changed -= OnWindowModeChanged;
        if (qualityStepper    != null) qualityStepper.Changed    -= OnQualityChanged;
        if (vsyncStepper      != null) vsyncStepper.Changed      -= OnVSyncChanged;
        if (volumeSlider      != null) volumeSlider.onValueChanged.RemoveListener(OnVolumeChanged);
    }

    void OnEnable()
    {
        if (!GameSettings.Loaded) GameSettings.Load();
        Bind();
    }

    void OnDisable()
    {
        // One write per visit rather than one per keystroke.
        GameSettings.Save();
    }

    /// <summary>
    /// Drops the rows the current platform cannot honour. In a browser the canvas size, the window
    /// mode and vsync all belong to the page, not to the game -- leaving those rows on screen would
    /// break the one promise this sheet makes, that every control here actually does something.
    ///
    /// The stepper component sits on the row object itself, so hiding the component hides the row.
    /// </summary>
    void HideRowsThePlatformIgnores()
    {
        if (GameSettings.ScreenOptionsSupported) return;

        if (resolutionStepper != null) resolutionStepper.gameObject.SetActive(false);
        if (windowModeStepper != null) windowModeStepper.gameObject.SetActive(false);
        if (vsyncStepper      != null) vsyncStepper.gameObject.SetActive(false);

        // The sheet opens by selecting firstSelected and re-selects it whenever focus is lost.
        // Pointed at a hidden row that is an unusable menu, so move it to the first row left.
        if (panel != null && (panel.firstSelected == null || !panel.firstSelected.gameObject.activeSelf))
            panel.firstSelected = qualityStepper != null ? (Selectable)qualityStepper : volumeSlider;
    }

    /// <summary>Pushes the current settings into the widgets without echoing back as edits.</summary>
    public void Bind()
    {
        binding = true;

        resolutions = GameSettings.AvailableResolutions();
        if (resolutionStepper != null)
        {
            var labels = new string[resolutions.Count];
            for (int i = 0; i < resolutions.Count; i++)
                labels[i] = resolutions[i].x + " x " + resolutions[i].y;

            int current = resolutions.IndexOf(GameSettings.Resolution);
            resolutionStepper.SetOptions(labels, Mathf.Max(current, 0));
        }

        if (windowModeStepper != null)
            windowModeStepper.SetOptions(GameSettings.WindowModeNames, GameSettings.IndexOfMode(GameSettings.WindowMode));

        if (qualityStepper != null)
            qualityStepper.SetOptions(QualitySettings.names, GameSettings.QualityLevel);

        if (vsyncStepper != null)
            vsyncStepper.SetOptions(OnOff, GameSettings.VSync ? 1 : 0);

        if (volumeSlider != null)
            volumeSlider.SetValueWithoutNotify(GameSettings.MasterVolume);

        ShowVolume(GameSettings.MasterVolume);

        binding = false;
    }

    void OnResolutionChanged(int index)
    {
        if (binding || index < 0 || index >= resolutions.Count) return;
        GameSettings.Resolution = resolutions[index];
        GameSettings.Apply();
    }

    void OnWindowModeChanged(int index)
    {
        if (binding) return;
        GameSettings.WindowMode = GameSettings.WindowModes[Mathf.Clamp(index, 0, GameSettings.WindowModes.Length - 1)];
        GameSettings.Apply();
    }

    void OnQualityChanged(int index)
    {
        if (binding) return;
        GameSettings.QualityLevel = index;
        GameSettings.Apply();
    }

    void OnVSyncChanged(int index)
    {
        if (binding) return;
        GameSettings.VSync = index == 1;
        GameSettings.Apply();
    }

    void OnVolumeChanged(float value)
    {
        ShowVolume(value);
        if (binding) return;
        GameSettings.MasterVolume = value;
        AudioListener.volume = value;
    }

    void ShowVolume(float value)
    {
        if (volumeReadout != null)
            volumeReadout.text = Mathf.RoundToInt(value * 100f) + "%";
    }

    /// <summary>Hooked to the sheet's Back button.</summary>
    public void CloseSheet()
    {
        if (panel == null) panel = GetComponent<MenuPanel>();
        if (panel != null) panel.Close();
    }
}
