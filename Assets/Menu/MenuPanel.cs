using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// A modal sheet over the menu -- settings, about. While it is open it owns focus and
/// swallows Cancel; when it closes it hands focus back to whoever opened it.
///
/// Cancel is taken through <see cref="ICancelHandler"/> rather than by polling a key,
/// so Escape, gamepad B and any other binding on the UI action map all close it
/// without this class knowing anything about input devices.
/// </summary>
[RequireComponent(typeof(CanvasGroup))]
[DisallowMultipleComponent]
public class MenuPanel : MonoBehaviour, ICancelHandler
{
    [Header("Parts")]
    [Tooltip("The card that lifts into place. Leave empty for a plain cross-fade.")]
    public RectTransform card;
    [Tooltip("Given focus on open. Without it the panel is mouse-only.")]
    public UnityEngine.UI.Selectable firstSelected;

    [Header("Motion")]
    public float fadeDuration = 0.16f;
    [Tooltip("How far the card rises as it fades in, in reference pixels.")]
    public float lift = 22f;
    public float startScale = 0.985f;

    public event Action Opened;
    public event Action Closed;

    public bool IsOpen { get; private set; }

    CanvasGroup group;
    Coroutine anim;
    Vector2 cardHome;
    bool homeKnown;

    CanvasGroup Group
    {
        get
        {
            if (group == null) group = GetComponent<CanvasGroup>();
            return group;
        }
    }

    void Awake()
    {
        if (card != null && !homeKnown) { cardHome = card.anchoredPosition; homeKnown = true; }
        if (!IsOpen) ApplyClosedState();
    }

    public void Open()
    {
        if (IsOpen) return;
        IsOpen = true;

        gameObject.SetActive(true);
        if (card != null && !homeKnown) { cardHome = card.anchoredPosition; homeKnown = true; }

        Group.blocksRaycasts = true;
        Group.interactable = true;

        if (anim != null) StopCoroutine(anim);
        anim = StartCoroutine(Animate(true));

        if (firstSelected != null && EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(firstSelected.gameObject);

        if (Opened != null) Opened();
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;

        Group.blocksRaycasts = false;
        Group.interactable = false;

        // Drop focus now: the closing panel must not keep eating navigation events.
        if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null &&
            EventSystem.current.currentSelectedGameObject.transform.IsChildOf(transform))
            EventSystem.current.SetSelectedGameObject(null);

        if (anim != null) StopCoroutine(anim);
        anim = StartCoroutine(Animate(false));

        if (Closed != null) Closed();
    }

    public void Toggle()
    {
        if (IsOpen) Close(); else Open();
    }

    public void OnCancel(BaseEventData eventData)
    {
        Close();
    }

    IEnumerator Animate(bool opening)
    {
        float from = Group.alpha;
        float to = opening ? 1f : 0f;
        float seconds = Mathf.Max(fadeDuration, 0f);

        for (float t = 0f; seconds > 0f && t < seconds; t += Time.unscaledDeltaTime)
        {
            float k = t / seconds;
            k = k * k * (3f - 2f * k);
            Paint(Mathf.Lerp(from, to, k));
            yield return null;
        }

        Paint(to);
        anim = null;

        if (!opening) ApplyClosedState();
    }

    void Paint(float alpha)
    {
        Group.alpha = alpha;
        if (card == null || !homeKnown) return;

        card.anchoredPosition = cardHome + new Vector2(0f, Mathf.Lerp(-lift, 0f, alpha));
        float s = Mathf.Lerp(startScale, 1f, alpha);
        card.localScale = new Vector3(s, s, 1f);
    }

    void ApplyClosedState()
    {
        Group.alpha = 0f;
        Group.blocksRaycasts = false;
        Group.interactable = false;
        if (card != null && homeKnown)
        {
            card.anchoredPosition = cardHome + new Vector2(0f, -lift);
            card.localScale = new Vector3(startScale, startScale, 1f);
        }
        gameObject.SetActive(false);
    }

    void Update()
    {
        if (!IsOpen || firstSelected == null) return;

        // A click on the scrim clears the selection; put it back so the keyboard keeps working.
        var events = EventSystem.current;
        if (events == null || events.alreadySelecting) return;

        var current = events.currentSelectedGameObject;
        if (current == null || !current.activeInHierarchy || !current.transform.IsChildOf(transform))
            events.SetSelectedGameObject(firstSelected.gameObject);
    }
}
