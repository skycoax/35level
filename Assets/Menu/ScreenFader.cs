using System.Collections;
using UnityEngine;

/// <summary>
/// The black curtain in front of everything. Owns the boot fade-in and the
/// hand-off to the game scene, and blocks input for exactly as long as it is up.
/// Runs on unscaled time so a paused or slow-motion game still fades normally.
/// </summary>
[RequireComponent(typeof(CanvasGroup))]
[DisallowMultipleComponent]
public class ScreenFader : MonoBehaviour
{
    [Tooltip("Default length of a full 0..1 fade, in seconds.")]
    public float duration = 0.35f;

    CanvasGroup group;
    Coroutine running;

    public bool IsBusy { get { return running != null; } }
    public float Alpha { get { return Group.alpha; } }

    CanvasGroup Group
    {
        get
        {
            if (group == null) group = GetComponent<CanvasGroup>();
            return group;
        }
    }

    void Awake() { Sync(); }

    /// <summary>Jump to an alpha, cancelling any fade in flight.</summary>
    public void Set(float alpha)
    {
        if (running != null) { StopCoroutine(running); running = null; }
        Group.alpha = Mathf.Clamp01(alpha);
        Sync();
    }

    public Coroutine FadeTo(float alpha) { return FadeTo(alpha, duration); }

    public Coroutine FadeTo(float alpha, float seconds)
    {
        if (running != null) StopCoroutine(running);
        running = StartCoroutine(Fade(Mathf.Clamp01(alpha), Mathf.Max(seconds, 0f)));
        return running;
    }

    IEnumerator Fade(float target, float seconds)
    {
        float from = Group.alpha;

        // Raise the block before the pixels: a click landing mid-fade is a lost click.
        if (target > from) Group.blocksRaycasts = true;

        if (seconds <= 0f)
        {
            Group.alpha = target;
        }
        else
        {
            for (float t = 0f; t < seconds; t += Time.unscaledDeltaTime)
            {
                float k = t / seconds;
                Group.alpha = Mathf.Lerp(from, target, k * k * (3f - 2f * k));
                yield return null;
            }
            Group.alpha = target;
        }

        running = null;
        Sync();
    }

    void Sync()
    {
        bool up = Group.alpha > 0.001f;
        Group.blocksRaycasts = up;
        Group.interactable = false;
    }
}
