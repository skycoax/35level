using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

/// <summary>
/// Front door of the game. Owns the three menu entries, the two sheets behind two of
/// them, and the curtain in front of the whole thing.
///
/// Everything it does is deliberately boring: it restores the state gameplay is allowed
/// to leave broken (time scale, cursor, audio volume), it never lets two scene loads
/// start at once, and it always keeps something selected so the menu is playable
/// without a mouse.
/// </summary>
[DisallowMultipleComponent]
public class MainMenu : MonoBehaviour
{
    [Header("Scene to play")]
    [Tooltip("Name of the gameplay scene. It must be in Build Settings or Play does nothing.")]
    public string gameSceneName = "Lab";

    [Header("Parts")]
    public ScreenFader fader;
    public CanvasGroup rootGroup;
    public MenuButton playButton;
    public MenuButton settingsButton;
    public MenuButton aboutButton;
    public MenuPanel settingsPanel;
    public MenuPanel aboutPanel;

    [Header("Motion")]
    public float introFade = 0.4f;
    public float outroFade = 0.3f;

    bool leaving;
    MenuButton lastRootFocus;

    void Awake()
    {
        // Gameplay is free to leave these in any state; the menu is where they get fixed.
        // Forget rather than Resume: a pause that was in flight must not restore a gameplay
        // cursor lock over the menu, but the audio pause it set still has to be lifted.
        GamePause.Forget();
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        if (!GameSettings.Loaded) GameSettings.LoadAndApply();

        if (settingsPanel != null) settingsPanel.Closed += OnSheetClosed;
        if (aboutPanel != null) aboutPanel.Closed += OnSheetClosed;
    }

    void OnDestroy()
    {
        if (settingsPanel != null) settingsPanel.Closed -= OnSheetClosed;
        if (aboutPanel != null) aboutPanel.Closed -= OnSheetClosed;
    }

    IEnumerator Start()
    {
        // The curtain is stored open so the scene is editable; the fade-in starts here.
        if (fader != null)
        {
            fader.Set(1f);
            yield return fader.FadeTo(0f, introFade);
        }

        Focus(playButton);
    }

    void Update()
    {
        if (leaving || AnySheetOpen()) return;

        // Clicking empty space clears the selection. Put it back, or the keyboard dies.
        var events = EventSystem.current;
        if (events == null || events.alreadySelecting) return;

        var current = events.currentSelectedGameObject;
        if (current == null || !current.activeInHierarchy)
            Focus(lastRootFocus != null ? lastRootFocus : playButton);
        else if (playButton != null && current == playButton.gameObject) lastRootFocus = playButton;
        else if (settingsButton != null && current == settingsButton.gameObject) lastRootFocus = settingsButton;
        else if (aboutButton != null && current == aboutButton.gameObject) lastRootFocus = aboutButton;
    }

    // ------------------------------------------------------------------ menu entries

    /// <summary>Hooked to the Play button.</summary>
    public void Play()
    {
        if (leaving || AnySheetOpen()) return;

        if (string.IsNullOrEmpty(gameSceneName))
        {
            Debug.LogError("[MainMenu] gameSceneName is empty, so Play has nowhere to go.", this);
            return;
        }

        leaving = true;
        StartCoroutine(LoadGame());
    }

    /// <summary>Hooked to the Settings button.</summary>
    public void OpenSettings()
    {
        OpenSheet(settingsPanel, settingsButton);
    }

    /// <summary>Hooked to the About button.</summary>
    public void OpenAbout()
    {
        OpenSheet(aboutPanel, aboutButton);
    }

    // ----------------------------------------------------------------------- plumbing

    void OpenSheet(MenuPanel panel, MenuButton opener)
    {
        if (leaving || panel == null || AnySheetOpen()) return;
        lastRootFocus = opener;
        SetRootInteractable(false);
        panel.Open();
    }

    void OnSheetClosed()
    {
        if (leaving) return;
        SetRootInteractable(true);
        Focus(lastRootFocus != null ? lastRootFocus : playButton);
    }

    bool AnySheetOpen()
    {
        return (settingsPanel != null && settingsPanel.IsOpen) || (aboutPanel != null && aboutPanel.IsOpen);
    }

    void SetRootInteractable(bool value)
    {
        if (rootGroup == null) return;
        rootGroup.interactable = value;
        rootGroup.blocksRaycasts = value;
    }

    void Focus(MenuButton button)
    {
        if (button == null || !button.isActiveAndEnabled) return;
        var events = EventSystem.current;
        if (events == null || events.alreadySelecting) return;
        events.SetSelectedGameObject(button.gameObject);
        lastRootFocus = button;
    }

    IEnumerator LoadGame()
    {
        SetRootInteractable(false);

        if (fader != null) yield return fader.FadeTo(1f, outroFade);

        // LoadSceneAsync, not a pre-flight check: Application.CanStreamedLevelBeLoaded reads a
        // table the editor only refreshes when Build Settings are saved, so it says "no" to
        // scenes that load perfectly well. A null return is the reliable answer.
        var load = SceneManager.LoadSceneAsync(gameSceneName);
        if (load == null)
        {
            Debug.LogError("[MainMenu] Scene '" + gameSceneName + "' could not be loaded. " +
                           "Add it to Build Settings (File > Build Profiles).", this);

            // Nothing to fall back to but the menu itself; do not strand the player on black.
            leaving = false;
            SetRootInteractable(true);
            if (fader != null) yield return fader.FadeTo(0f, introFade);
            yield break;
        }

        while (!load.isDone) yield return null;
    }

#if UNITY_EDITOR
    void OnValidate()
    {
        if (!string.IsNullOrEmpty(gameSceneName)) return;
        Debug.LogWarning("[MainMenu] gameSceneName is empty; the Play button will refuse to load.", this);
    }
#endif
}
