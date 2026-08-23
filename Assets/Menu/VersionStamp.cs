using TMPro;
using UnityEngine;

/// <summary>
/// Writes the build's version into a label at run time. Hard-coding it into the scene
/// works exactly once: the next time someone bumps the version in Player Settings, the
/// menu quietly starts lying.
/// </summary>
[RequireComponent(typeof(TMP_Text))]
[DisallowMultipleComponent]
public class VersionStamp : MonoBehaviour
{
    [Tooltip("{0} = Player Settings version, {1} = Unity version.")]
    public string format = "v{0}";

    TMP_Text label;

    void OnEnable()
    {
        if (label == null) label = GetComponent<TMP_Text>();
        if (label != null) label.text = string.Format(format, Application.version, Application.unityVersion);
    }
}
