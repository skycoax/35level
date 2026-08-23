using System;
using UnityEngine;

/// <summary>
/// Whether the game is paused, and everything that follows from it: no time passes, no audio plays,
/// and the cursor comes back so a menu can be clicked.
///
/// This lives in its own bottom assembly on purpose. The pause menu switches it and the rig reads it,
/// but the rig must not depend on the menu -- gameplay code that has to reference a UI module to know
/// it is paused is a dependency you cannot untangle later.
///
/// Stopping the clock is only half of a pause. Scripts still get their Update while
/// <see cref="Time.timeScale"/> is zero, so a key edge like F or Tab would still fire behind the
/// menu; the rig checks <see cref="IsPaused"/> at the point where it reads the keyboard and mouse,
/// which makes a pause look exactly like the device having gone away -- a case the rig already
/// handles deliberately.
/// </summary>
public static class GamePause
{
    public static bool IsPaused { get; private set; }

    /// <summary>Raised with the new state, after it has been applied.</summary>
    public static event Action<bool> Changed;

    static float scaleBeforePause = 1f;
    static CursorLockMode lockBeforePause = CursorLockMode.None;
    static bool cursorVisibleBeforePause = true;

    public static void Pause()
    {
        if (IsPaused) return;
        IsPaused = true;

        scaleBeforePause = Time.timeScale > 0f ? Time.timeScale : 1f;
        // What gameplay asked for, not what it currently has: in a browser the pause is often
        // triggered *by* the lock being taken away, and restoring the taken-away state on resume
        // would hand the player back a free cursor in a first-person view.
        lockBeforePause = CursorControl.Requested;
        cursorVisibleBeforePause = Cursor.visible;

        Time.timeScale = 0f;
        AudioListener.pause = true;
        CursorControl.Set(CursorLockMode.None, true);

        if (Changed != null) Changed(true);
    }

    public static void Resume()
    {
        if (!IsPaused) return;
        IsPaused = false;

        Time.timeScale = scaleBeforePause;
        AudioListener.pause = false;
        // A browser only grants pointer lock from inside a user gesture; the click on Resume is
        // one, so asking here is the moment most likely to succeed. If it is refused anyway the
        // engine re-asks on the player's next click.
        CursorControl.Set(lockBeforePause, cursorVisibleBeforePause);

        if (Changed != null) Changed(false);
    }

    public static void Set(bool paused)
    {
        if (paused) Pause(); else Resume();
    }

    /// <summary>
    /// Clears the pause without touching the cursor or the clock. For a scene hand-off, where the
    /// destination decides those for itself and restoring the old ones would only fight it.
    /// </summary>
    public static void Forget()
    {
        IsPaused = false;
        AudioListener.pause = false;
    }

    /// <summary>
    /// Statics survive Play Mode when domain reloading is off, and a session that starts already
    /// "paused" is a frozen game with no menu on screen. Reset before anything else runs.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetState()
    {
        IsPaused = false;
        Changed = null;
        scaleBeforePause = 1f;
        lockBeforePause = CursorLockMode.None;
        cursorVisibleBeforePause = true;
        AudioListener.pause = false;
    }
}
