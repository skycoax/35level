using UnityEngine;

/// <summary>
/// The cursor lock, plus the memory of what the game last asked for.
///
/// On desktop those two are the same thing, and this class is a thin pass-through. In a browser
/// they are not: pointer lock is the page's to grant and the player's to revoke. Pressing Escape
/// releases it, and the browser spends that key press on the release -- the game never sees the
/// key. Code that reads only <see cref="Cursor.lockState"/> therefore cannot tell "gameplay let
/// go of the cursor" from "the player just asked to get out", which is exactly the difference
/// between carrying on and opening the pause menu.
///
/// Everything that locks or frees the cursor goes through here so that difference stays readable.
/// </summary>
public static class CursorControl
{
    /// <summary>The last lock the game asked for -- not necessarily the one it currently has.</summary>
    public static CursorLockMode Requested { get; private set; }

    /// <summary>Sets the lock and remembers it as the game's intent.</summary>
    public static void Set(CursorLockMode mode, bool visible)
    {
        Requested = mode;
        Cursor.lockState = mode;
        Cursor.visible = visible;
    }

    /// <summary>True while the game wants the pointer locked but the platform has taken it back.</summary>
    public static bool LockTakenAway
    {
        get { return Requested == CursorLockMode.Locked && Cursor.lockState != CursorLockMode.Locked; }
    }

    /// <summary>
    /// Statics survive Play Mode when domain reloading is off, and a session that starts believing
    /// the cursor is locked would read every later release as the player escaping.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetState()
    {
        Requested = CursorLockMode.None;
    }
}
