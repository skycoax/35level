using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Drops the pause overlay into every gameplay scene as it loads.
///
/// The alternative -- an instance parked in Lab.unity -- means a 300 KB scene diff for one object,
/// a merge conflict waiting to happen, and the same object to remember for every scene added later.
/// Loading it from Resources costs one prefab and works everywhere without anyone remembering.
///
/// "Gameplay scene" is decided by what is NOT there: the menu scene owns a <see cref="MainMenu"/>,
/// gameplay scenes do not. No scene-name list to keep in step with the project.
/// </summary>
public static class PauseMenuInstaller
{
    /// <summary>Path inside a Resources folder. See Assets/Menu/Resources/PauseMenu.prefab.</summary>
    public const string ResourcePath = "PauseMenu";

    static bool subscribed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetState()
    {
        // Statics outlive Play Mode when domain reloading is off; without this the handler would be
        // registered twice on the second run and every scene would get two overlays.
        SceneManager.sceneLoaded -= OnSceneLoaded;
        subscribed = false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (!subscribed)
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            subscribed = true;
        }

        // The first scene is already up by the time this runs, so it needs installing by hand.
        Install(SceneManager.GetActiveScene());
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Install(scene);
    }

    static void Install(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded) return;
        if (Object.FindAnyObjectByType<MainMenu>(FindObjectsInactive.Include) != null) return;
        if (Object.FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include) != null) return;

        var prefab = Resources.Load<GameObject>(ResourcePath);
        if (prefab == null)
        {
            Debug.LogError("[PauseMenuInstaller] Resources/" + ResourcePath + " is missing. " +
                           "Rebuild it with Tools > Menu > Build Pause Menu.");
            return;
        }

        var instance = Object.Instantiate(prefab);
        instance.name = prefab.name;
        SceneManager.MoveGameObjectToScene(instance, scene);
    }
}
