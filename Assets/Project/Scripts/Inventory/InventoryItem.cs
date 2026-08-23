// =====================================================================================================
//  InventoryItem.cs
//  Optional label for anything the robot can swallow. A prop without one is still storable - the
//  inventory falls back to the GameObject's name - so this exists purely to give an item a readable
//  name and, later, an icon, without every prop needing a component.
//  Unity 6000.5 / URP. No namespace.
//
//  This is also the seam the imported item meshes will plug into: when Assets/TrackedChassis/items.fbx
//  is re-exported with actual geometry, each item prefab gets one of these and the HUD stops showing
//  "Cube_Red".
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("Lab/Inventory Item")]
public class InventoryItem : MonoBehaviour
{
    [Tooltip("Shown in the inventory HUD. Empty falls back to the GameObject's name.")]
    public string displayName = "";

    [Tooltip("Optional icon for the HUD slot. Null draws the first letter of the name instead.")]
    public Texture icon;

    [Tooltip("Purely descriptive for now - a hook for weight limits or a crafting recipe later.")]
    public float grams = 0f;

    /// <summary>displayName if set, otherwise the GameObject's name with Unity's " (1)" suffix trimmed.</summary>
    public string Label
    {
        get
        {
            if (!string.IsNullOrEmpty(displayName)) return displayName;
            return Clean(name);
        }
    }

    /// <summary>Label for any object, whether or not it carries this component.</summary>
    public static string LabelFor(GameObject go)
    {
        if (go == null) return "<empty>";
        InventoryItem it = go.GetComponentInChildren<InventoryItem>(true);
        return (it != null) ? it.Label : Clean(go.name);
    }

    /// <summary>Icon for any object, or null.</summary>
    public static Texture IconFor(GameObject go)
    {
        if (go == null) return null;
        InventoryItem it = go.GetComponentInChildren<InventoryItem>(true);
        return (it != null) ? it.icon : null;
    }

    static string Clean(string s)
    {
        if (string.IsNullOrEmpty(s)) return "<empty>";
        int p = s.LastIndexOf(" (");
        if (p > 0 && s.EndsWith(")")) s = s.Substring(0, p);
        return s.Replace('_', ' ');
    }
}
