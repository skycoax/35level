// =====================================================================================================
//  InventoryHud.cs
//  A read-only strip of slots along the bottom of the screen showing what the robot is carrying.
//  Unity 6000.5 / URP. No namespace.
//
//  WHY IMGUI AND WHY READ-ONLY
//  ---------------------------
//  Read-only first: the grip button is the LEFT MOUSE BUTTON (RobotArmGripper.ReadGrip). A clickable
//  HUD would put buttons directly under the one control the claw already owns, and every click on a
//  slot would also be a grab attempt somewhere in the room. Retrieval therefore happens at the cargo
//  bay (RobotCargoBay), which is the interaction the design asked for anyway, and this panel only has
//  to report state.
//
//  IMGUI second: this is a status readout with no input surface and no layout to speak of. Bringing in
//  UnityEngine.UI would mean a canvas, an event system, a prefab and a new assembly reference on
//  RobotArm.asmdef for eight text fields that never take a click. When the inventory gets a real
//  screen - icons from items.fbx, drag and drop - it wants a canvas; today it does not.
// =====================================================================================================

using UnityEngine;

[DisallowMultipleComponent]
[AddComponentMenu("Lab/Inventory HUD")]
public class InventoryHud : MonoBehaviour
{
    // -------------------------------------------------------------------------------------- wiring
    [Header("Wiring (left empty, found automatically)")]
    public RobotInventory inventory;

    // ------------------------------------------------------------------------------------- layout
    [Header("Layout")]
    public bool show = true;

    [Tooltip("Hide the strip entirely while the hold is empty, so an empty robot has a clean screen.")]
    public bool hideWhenEmpty = false;

    [Range(40f, 160f)] public float slotSize = 74f;
    [Range(0f, 24f)] public float slotGap = 8f;
    [Range(0f, 200f)] public float bottomMargin = 22f;

    // -------------------------------------------------------------------------------------- colour
    [Header("Colour")]
    public Color emptySlot = new Color(0.10f, 0.11f, 0.13f, 0.62f);
    public Color filledSlot = new Color(0.16f, 0.30f, 0.34f, 0.86f);
    public Color topSlot = new Color(0.22f, 0.48f, 0.52f, 0.92f);
    public Color textColor = new Color(0.88f, 0.93f, 0.95f, 1f);

    // ====================================================================================== runtime
    Texture2D _px;
    GUIStyle _label, _index;

    void OnEnable()
    {
        if (inventory == null) inventory = GetComponentInParent<RobotInventory>();
        if (inventory == null) inventory = FindFirstObjectByType<RobotInventory>(FindObjectsInactive.Exclude);
    }

    void OnDestroy()
    {
        if (_px != null) Destroy(_px);
    }

    void OnGUI()
    {
        if (!show || inventory == null) return;
        if (hideWhenEmpty && inventory.IsEmpty) return;
        if (GamePause.IsPaused) return;

        EnsureStyles();

        int n = Mathf.Max(1, inventory.capacity);
        float total = n * slotSize + (n - 1) * slotGap;
        float x0 = (Screen.width - total) * 0.5f;
        float y = Screen.height - bottomMargin - slotSize;

        int top = inventory.TopIndex;

        for (int i = 0; i < n; i++)
        {
            var rect = new Rect(x0 + i * (slotSize + slotGap), y, slotSize, slotSize);
            RobotInventory.Slot s = inventory.GetSlot(i);

            Fill(rect, s.IsEmpty ? emptySlot : (i == top ? topSlot : filledSlot));

            // Slot number, top-left. Keys 1..9 map to these when the bay allows keyboard eject.
            if (i < 9) GUI.Label(new Rect(rect.x + 5f, rect.y + 2f, 20f, 18f), (i + 1).ToString(), _index);

            if (s.IsEmpty) continue;

            if (s.icon != null)
            {
                float pad = slotSize * 0.18f;
                GUI.DrawTexture(new Rect(rect.x + pad, rect.y + pad * 0.7f,
                                         rect.width - pad * 2f, rect.height - pad * 2f),
                                s.icon, ScaleMode.ScaleToFit);
            }

            GUI.Label(new Rect(rect.x + 3f, rect.yMax - 34f, rect.width - 6f, 32f), s.label, _label);
        }
    }

    void EnsureStyles()
    {
        if (_px == null)
        {
            _px = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _px.SetPixel(0, 0, Color.white);
            _px.Apply();
            _px.hideFlags = HideFlags.HideAndDontSave;
        }

        if (_label == null)
        {
            _label = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.LowerCenter,
                fontSize = 11,
                wordWrap = true
            };
            _label.normal.textColor = textColor;
        }

        if (_index == null)
        {
            _index = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperLeft, fontSize = 11 };
            _index.normal.textColor = new Color(textColor.r, textColor.g, textColor.b, 0.55f);
        }
    }

    void Fill(Rect r, Color c)
    {
        Color prev = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, _px);
        GUI.color = prev;
    }
}
