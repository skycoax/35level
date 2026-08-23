using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// One row of the menu. It drives its own state animation instead of Selectable's
/// colour/sprite transitions, so hover, keyboard focus and gamepad focus all look
/// identical: the accent bar grows, the row warms up, the text slides in.
///
/// Hovering also moves the EventSystem selection onto the row, which is the fix for
/// the classic split-brain menu where the mouse highlights one entry while Enter
/// activates another.
/// </summary>
[AddComponentMenu("UI/Menu Button")]
[DisallowMultipleComponent]
public class MenuButton : Button
{
    [Header("Parts")]
    [Tooltip("Vertical bar on the leading edge. Grows and lights up on focus.")]
    public RectTransform accentBar;
    [Tooltip("The accent bar's Graphic. Held directly so the per-frame repaint costs no lookup.")]
    public Graphic accentFill;
    [Tooltip("Everything that slides: caption plus hint. Its home position is its authored one.")]
    public RectTransform textColumn;
    public TMP_Text caption;
    public TMP_Text hint;
    [Tooltip("Row fill. Left at zero alpha when idle so the menu reads as text, not as boxes.")]
    public Graphic rowBackground;

    [Header("Look")]
    public Color captionIdle     = MenuTheme.TextMuted;
    public Color captionFocused  = MenuTheme.TextPrimary;
    public Color captionDisabled = MenuTheme.TextDisabled;
    public Color hintIdle        = MenuTheme.TextFaint;
    public Color hintFocused     = MenuTheme.TextMuted;
    public Color accentIdle      = MenuTheme.AccentDim;
    public Color accentFocused   = MenuTheme.Accent;
    public Color rowIdle         = MenuTheme.RowIdle;
    public Color rowFocused      = MenuTheme.RowActive;

    [Header("Motion")]
    public float accentWidthIdle    = 3f;
    public float accentWidthFocused = 7f;
    [Tooltip("How far the text slides towards the accent bar on focus, in reference pixels.")]
    public float textSlide = 16f;
    [Tooltip("Scale applied while held down. 1 disables the press dip.")]
    public float pressScale = 0.988f;
    [Tooltip("Seconds to settle into a new state. 0 snaps.")]
    public float responseTime = MenuTheme.Snappy;

    float focus, focusTarget;      // 0 idle .. 1 focused
    float press, pressTarget;      // 0 up   .. 1 held
    Vector2 textHome;
    bool homeKnown;

    protected override void Awake()
    {
        base.Awake();
        RememberHome();
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        RememberHome();
        focus = focusTarget;
        press = pressTarget;
        Repaint();
    }

    /// <summary>
    /// The authored text position is the anchor for the slide, so it is read once and
    /// never re-read -- otherwise a domain reload mid-slide would bake the offset in.
    /// </summary>
    void RememberHome()
    {
        if (homeKnown || textColumn == null) return;
        textHome = textColumn.anchoredPosition;
        homeKnown = true;
    }

    protected override void DoStateTransition(SelectionState state, bool instant)
    {
        // No base call on purpose: no tint, no sprite swap. Everything below is ours.
        switch (state)
        {
            case SelectionState.Pressed:     focusTarget = 1f; pressTarget = 1f; break;
            case SelectionState.Highlighted:
            case SelectionState.Selected:    focusTarget = 1f; pressTarget = 0f; break;
            default:                         focusTarget = 0f; pressTarget = 0f; break;
        }

        if (instant || responseTime <= 0f || !Application.isPlaying)
        {
            focus = focusTarget;
            press = pressTarget;
        }
        Repaint();
    }

    void Update()
    {
        if (focus == focusTarget && press == pressTarget) return;

        float k = responseTime <= 0f ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / responseTime);
        focus = Mathf.Lerp(focus, focusTarget, k);
        press = Mathf.Lerp(press, pressTarget, k);
        if (Mathf.Abs(focus - focusTarget) < 0.002f) focus = focusTarget;
        if (Mathf.Abs(press - pressTarget) < 0.002f) press = pressTarget;
        Repaint();
    }

    void Repaint()
    {
        bool live = IsInteractable();
        float f = live ? focus : 0f;

        if (rowBackground != null)
            rowBackground.color = Color.Lerp(rowIdle, rowFocused, f);

        if (accentBar != null)
        {
            Vector2 s = accentBar.sizeDelta;
            accentBar.sizeDelta = new Vector2(Mathf.Lerp(accentWidthIdle, accentWidthFocused, f), s.y);
        }

        if (accentFill != null)
        {
            accentFill.color = live ? Color.Lerp(accentIdle, accentFocused, f) : captionDisabled;
        }

        if (textColumn != null && homeKnown)
            textColumn.anchoredPosition = textHome + new Vector2(textSlide * f, 0f);

        if (caption != null)
            caption.color = live ? Color.Lerp(captionIdle, captionFocused, f) : captionDisabled;

        if (hint != null)
            hint.color = live ? Color.Lerp(hintIdle, hintFocused, f) : captionDisabled;

        float scale = Mathf.Lerp(1f, pressScale, press);
        transform.localScale = new Vector3(scale, scale, 1f);
    }

    /// <summary>Hover takes focus, so the keyboard highlight and the mouse never point at different rows.</summary>
    public override void OnPointerEnter(PointerEventData eventData)
    {
        base.OnPointerEnter(eventData);
        if (!IsActive() || !IsInteractable()) return;

        var events = EventSystem.current;
        if (events != null && !events.alreadySelecting && events.currentSelectedGameObject != gameObject)
            events.SetSelectedGameObject(gameObject);
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        RememberHome();
        Repaint();
    }
#endif
}
