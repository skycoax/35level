using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Console-style option row: caption on the left, chevrons and the current value on
/// the right. It is a single Selectable rather than two buttons, so Up/Down walks the
/// settings list and Left/Right changes the value -- identical on keyboard, gamepad
/// and mouse, and impossible to get stuck inside.
/// </summary>
[AddComponentMenu("UI/Option Stepper")]
[DisallowMultipleComponent]
public class OptionStepper : Selectable
{
    [Header("Parts")]
    public TMP_Text caption;
    public TMP_Text valueLabel;
    public Graphic leftChevron;
    public Graphic rightChevron;
    public Graphic rowBackground;

    [Header("Look")]
    public Color captionIdle    = MenuTheme.TextMuted;
    public Color captionFocused = MenuTheme.TextPrimary;
    public Color valueIdle      = MenuTheme.TextPrimary;
    public Color valueFocused   = MenuTheme.Accent;
    public Color chevronIdle    = MenuTheme.TextDisabled;
    public Color chevronFocused = MenuTheme.Accent;
    public Color rowIdle        = MenuTheme.RowIdle;
    public Color rowFocused     = MenuTheme.RowActive;
    public float responseTime   = MenuTheme.Snappy;

    [Header("Behaviour")]
    [Tooltip("Past the last option, wrap round to the first.")]
    public bool wrap = true;

    /// <summary>Raised with the new index whenever the player moves the stepper. Not raised by the Set* methods.</summary>
    public event Action<int> Changed;

    string[] options = new string[0];
    int index;
    float focus, focusTarget;

    public int Index { get { return index; } }
    public int Count { get { return options.Length; } }

    /// <summary>Replaces the choices and shows <paramref name="selected"/>, silently.</summary>
    public void SetOptions(string[] entries, int selected)
    {
        options = entries ?? new string[0];
        index = options.Length == 0 ? 0 : Mathf.Clamp(selected, 0, options.Length - 1);
        Show();
    }

    /// <summary>Moves the selection without raising <see cref="Changed"/>. For pushing engine state back into the UI.</summary>
    public void SetIndexSilently(int selected)
    {
        if (options.Length == 0) return;
        index = Mathf.Clamp(selected, 0, options.Length - 1);
        Show();
    }

    /// <summary>Hooked to the chevrons; also the entry point for Left/Right navigation.</summary>
    public void Step(int direction)
    {
        if (!IsInteractable() || options.Length < 2) return;

        int next = index + direction;
        if (wrap) next = (next % options.Length + options.Length) % options.Length;
        else next = Mathf.Clamp(next, 0, options.Length - 1);
        if (next == index) return;

        index = next;
        Show();
        if (Changed != null) Changed(index);
    }

    /// <summary>Clicking a chevron must not hand focus to the chevron itself.</summary>
    public void StepAndKeepFocus(int direction)
    {
        Step(direction);
        var events = EventSystem.current;
        if (events != null && IsInteractable() && !events.alreadySelecting)
            events.SetSelectedGameObject(gameObject);
    }

    public void StepBack()    { StepAndKeepFocus(-1); }
    public void StepForward() { StepAndKeepFocus(+1); }

    public override void OnMove(AxisEventData eventData)
    {
        if (IsInteractable())
        {
            if (eventData.moveDir == MoveDirection.Left)  { Step(-1); return; }
            if (eventData.moveDir == MoveDirection.Right) { Step(+1); return; }
        }
        base.OnMove(eventData);
    }

    public override void OnPointerEnter(PointerEventData eventData)
    {
        base.OnPointerEnter(eventData);
        var events = EventSystem.current;
        if (IsActive() && IsInteractable() && events != null && !events.alreadySelecting &&
            events.currentSelectedGameObject != gameObject)
            events.SetSelectedGameObject(gameObject);
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        focus = focusTarget;
        Show();
    }

    protected override void DoStateTransition(SelectionState state, bool instant)
    {
        focusTarget = state == SelectionState.Normal || state == SelectionState.Disabled ? 0f : 1f;
        if (instant || responseTime <= 0f || !Application.isPlaying) focus = focusTarget;
        Show();
    }

    void Update()
    {
        if (focus == focusTarget) return;
        float k = responseTime <= 0f ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / responseTime);
        focus = Mathf.Lerp(focus, focusTarget, k);
        if (Mathf.Abs(focus - focusTarget) < 0.002f) focus = focusTarget;
        Show();
    }

    void Show()
    {
        bool live = IsInteractable();
        float f = live ? focus : 0f;

        if (valueLabel != null)
        {
            valueLabel.text  = options.Length == 0 ? "--" : options[Mathf.Clamp(index, 0, options.Length - 1)];
            valueLabel.color = live ? Color.Lerp(valueIdle, valueFocused, f) : MenuTheme.TextDisabled;
        }

        if (caption != null)       caption.color       = live ? Color.Lerp(captionIdle, captionFocused, f) : MenuTheme.TextDisabled;
        if (rowBackground != null) rowBackground.color = Color.Lerp(rowIdle, rowFocused, f);

        bool canGoBack    = live && options.Length > 1 && (wrap || index > 0);
        bool canGoForward = live && options.Length > 1 && (wrap || index < options.Length - 1);
        if (leftChevron  != null) leftChevron.color  = canGoBack    ? Color.Lerp(chevronIdle, chevronFocused, f) : MenuTheme.TextDisabled;
        if (rightChevron != null) rightChevron.color = canGoForward ? Color.Lerp(chevronIdle, chevronFocused, f) : MenuTheme.TextDisabled;
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        Show();
    }
#endif
}
