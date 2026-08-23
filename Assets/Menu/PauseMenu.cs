using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// The overlay that Escape brings up over gameplay. Same widgets as the main menu, same settings
/// sheet -- only the entries differ.
///
/// It reads the toggle key straight off the device rather than through <c>GamePause</c>'s gate: the
/// one input that must keep working while paused is the one that unpauses. Everything it animates
/// runs on unscaled time, so it is still alive with <see cref="Time.timeScale"/> at zero.
///
/// It also brings its own EventSystem when the scene has none, which the gameplay scene does not --
/// without one the menu would draw perfectly and ignore every click.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Canvas))]
public class PauseMenu : MonoBehaviour
{
    [Header("Input")]
    [Tooltip("Opens and closes the overlay. None disables the key.")]
    public Key toggleKey = Key.Escape;
    [Tooltip("Start on a gamepad does the same thing.")]
    public bool gamepadStartToggles = true;

    [Header("Scene to return to")]
    public string menuSceneName = "LoadScene";

    [Header("Parts")]
    public Canvas canvas;
    public GraphicRaycaster raycaster;
    public CanvasGroup rootGroup;
    public MenuButton resumeButton;
    public MenuButton settingsButton;
    public MenuButton exitButton;
    public MenuPanel settingsPanel;
    public ScreenFader fader;

    [Header("Motion")]
    public float fadeDuration = 0.13f;
    public float exitFade = 0.3f;

    public bool IsOpen { get; private set; }

    bool leaving;
    Coroutine anim;
    MenuButton lastFocus;
#if UNITY_WEBGL && !UNITY_EDITOR
    bool wasPointerLocked;
#endif

    void Awake()
    {
        if (canvas == null) canvas = GetComponent<Canvas>();
        if (raycaster == null) raycaster = GetComponent<GraphicRaycaster>();

        EnsureEventSystem();

        if (settingsPanel != null) settingsPanel.Closed += OnSheetClosed;

        ApplyHidden();
    }

    void OnDestroy()
    {
        if (settingsPanel != null) settingsPanel.Closed -= OnSheetClosed;

        // A pause that outlives its menu is a game frozen with nothing on screen.
        if (IsOpen) GamePause.Resume();
    }

    void Update()
    {
        if (leaving) return;

        // Evaluated first and unconditionally: it tracks the lock frame by frame, so it must not
        // be short-circuited away by the key check.
        bool escaped = PointerLockEscaped();

        if (escaped || TogglePressed())
        {
            // While the settings sheet is up, Cancel belongs to the sheet: it closes, the pause stays.
            if (settingsPanel != null && settingsPanel.IsOpen) return;
            if (IsOpen) Close(); else Open();
            return;
        }

        if (!IsOpen || settingsPanel != null && settingsPanel.IsOpen) return;

        // Clicking dead space clears the selection; put it back so the keyboard keeps working.
        var events = EventSystem.current;
        if (events == null || events.alreadySelecting) return;

        var current = events.currentSelectedGameObject;
        if (current == null || !current.activeInHierarchy) Focus(lastFocus != null ? lastFocus : resumeButton);
        else if (resumeButton != null && current == resumeButton.gameObject) lastFocus = resumeButton;
        else if (settingsButton != null && current == settingsButton.gameObject) lastFocus = settingsButton;
        else if (exitButton != null && current == exitButton.gameObject) lastFocus = exitButton;
    }

    bool TogglePressed()
    {
        // Deliberately NOT gated by GamePause: this is the key that has to survive the pause.
        var keyboard = Keyboard.current;
        if (keyboard != null && toggleKey != Key.None && keyboard[toggleKey].wasPressedThisFrame) return true;

        var pad = Gamepad.current;
        return gamepadStartToggles && pad != null && pad.startButton.wasPressedThisFrame;
    }

    /// <summary>
    /// The browser's version of the toggle key. Escape inside a page is spent on leaving pointer
    /// lock: the browser handles it and the key press never reaches the game, so the one gesture
    /// every player already knows would otherwise do nothing here. Losing a lock gameplay still
    /// wants is the same intent expressed in the only way we can observe.
    ///
    /// It insists on a real locked-to-unlocked transition, so a re-lock the browser refuses after
    /// Resume -- which never becomes a lock in the first place -- cannot spin the menu back open.
    /// </summary>
    bool PointerLockEscaped()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        bool locked = Cursor.lockState == CursorLockMode.Locked;
        bool escaped = wasPointerLocked && !locked && CursorControl.Requested == CursorLockMode.Locked;
        wasPointerLocked = locked;
        return escaped;
#else
        return false;
#endif
    }

    // ------------------------------------------------------------------------------ open and close

    public void Open()
    {
        if (IsOpen || leaving) return;
        IsOpen = true;

        GamePause.Pause();

        canvas.enabled = true;
        if (raycaster != null) raycaster.enabled = true;
        if (rootGroup != null) { rootGroup.blocksRaycasts = true; rootGroup.interactable = true; }

        if (anim != null) StopCoroutine(anim);
        anim = StartCoroutine(FadeGroup(1f));

        Focus(resumeButton);
    }

    /// <summary>Hooked to the Resume button and to the toggle key.</summary>
    public void Close()
    {
        if (!IsOpen || leaving) return;
        IsOpen = false;

        if (settingsPanel != null && settingsPanel.IsOpen) settingsPanel.Close();

        if (rootGroup != null) { rootGroup.blocksRaycasts = false; rootGroup.interactable = false; }
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);

        if (anim != null) StopCoroutine(anim);
        anim = StartCoroutine(FadeGroup(0f));

        GamePause.Resume();
    }

    /// <summary>Hooked to the Settings button.</summary>
    public void OpenSettings()
    {
        if (!IsOpen || leaving || settingsPanel == null || settingsPanel.IsOpen) return;
        lastFocus = settingsButton;
        if (rootGroup != null) { rootGroup.interactable = false; rootGroup.blocksRaycasts = false; }
        settingsPanel.Open();
    }

    /// <summary>Hooked to the Exit button.</summary>
    public void ExitToMainMenu()
    {
        if (leaving) return;
        if (string.IsNullOrEmpty(menuSceneName))
        {
            Debug.LogError("[PauseMenu] menuSceneName is empty, so there is nowhere to exit to.", this);
            return;
        }

        leaving = true;
        StartCoroutine(LeaveToMenu());
    }

    IEnumerator LeaveToMenu()
    {
        if (rootGroup != null) { rootGroup.interactable = false; rootGroup.blocksRaycasts = false; }
        if (fader != null) yield return fader.FadeTo(1f, exitFade);

        // The clock has to be running again before the load, or the destination starts frozen. Forget
        // rather than Resume: the main menu sets its own cursor and time scale a moment from now.
        GamePause.Forget();
        Time.timeScale = 1f;

        var load = SceneManager.LoadSceneAsync(menuSceneName);
        if (load == null)
        {
            Debug.LogError("[PauseMenu] Scene '" + menuSceneName + "' could not be loaded. " +
                           "Add it to Build Settings (File > Build Profiles).", this);
            leaving = false;
            GamePause.Pause();
            if (rootGroup != null) { rootGroup.interactable = true; rootGroup.blocksRaycasts = true; }
            if (fader != null) yield return fader.FadeTo(0f, exitFade);
            Focus(resumeButton);
            yield break;
        }

        while (!load.isDone) yield return null;
    }

    // ------------------------------------------------------------------------------------ plumbing

    void OnSheetClosed()
    {
        if (leaving || !IsOpen) return;
        if (rootGroup != null) { rootGroup.interactable = true; rootGroup.blocksRaycasts = true; }
        Focus(lastFocus != null ? lastFocus : resumeButton);
    }

    void Focus(MenuButton button)
    {
        if (button == null || !button.isActiveAndEnabled) return;
        var events = EventSystem.current;
        if (events == null || events.alreadySelecting) return;
        events.SetSelectedGameObject(button.gameObject);
        lastFocus = button;
    }

    IEnumerator FadeGroup(float target)
    {
        if (rootGroup == null)
        {
            if (target <= 0f) ApplyHidden();
            anim = null;
            yield break;
        }

        float from = rootGroup.alpha;
        float seconds = Mathf.Max(fadeDuration, 0f);
        for (float t = 0f; seconds > 0f && t < seconds; t += Time.unscaledDeltaTime)
        {
            float k = t / seconds;
            rootGroup.alpha = Mathf.Lerp(from, target, k * k * (3f - 2f * k));
            yield return null;
        }
        rootGroup.alpha = target;
        anim = null;

        if (target <= 0f) ApplyHidden();
    }

    void ApplyHidden()
    {
        IsOpen = false;
        if (rootGroup != null)
        {
            rootGroup.alpha = 0f;
            rootGroup.blocksRaycasts = false;
            rootGroup.interactable = false;
        }
        if (fader != null) fader.Set(0f);
        if (raycaster != null) raycaster.enabled = false;
        if (canvas != null) canvas.enabled = false;
    }

    /// <summary>
    /// Gameplay scenes have no reason to carry an EventSystem, and this one does not. Without it the
    /// overlay renders and then ignores every click and every arrow key.
    /// </summary>
    void EnsureEventSystem()
    {
        if (EventSystem.current != null) return;
        if (FindAnyObjectByType<EventSystem>(FindObjectsInactive.Exclude) != null) return;

        var go = new GameObject("EventSystem", typeof(EventSystem));
        SceneManager.MoveGameObjectToScene(go, gameObject.scene);
        go.AddComponent<InputSystemUIInputModule>().AssignDefaultActions();
    }
}
