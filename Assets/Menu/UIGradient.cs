using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Two-stop vertical gradient baked straight into a Graphic's vertex colours.
/// No shader, no texture, no extra draw call -- which is the whole point for a
/// full-screen backdrop that would otherwise cost a 1080p texture.
/// </summary>
[AddComponentMenu("UI/Effects/UI Gradient")]
[RequireComponent(typeof(Graphic))]
public class UIGradient : BaseMeshEffect
{
    public enum Axis { Vertical, Horizontal }

    [Tooltip("Vertical ramps bottom to top; Horizontal ramps left to right.")]
    public Axis axis = Axis.Vertical;

    [Tooltip("Top, or right-hand, stop.")]
    public Color top = Color.white;
    [Tooltip("Bottom, or left-hand, stop.")]
    public Color bottom = Color.black;

    [Tooltip("0.5 is a straight ramp; below that the top colour keeps more of the screen.")]
    [Range(0.05f, 0.95f)] public float bias = 0.5f;

    public override void ModifyMesh(VertexHelper vh)
    {
        if (!IsActive() || vh.currentVertCount == 0) return;

        bool horizontal = axis == Axis.Horizontal;

        var v = new UIVertex();
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < vh.currentVertCount; i++)
        {
            vh.PopulateUIVertex(ref v, i);
            float a = horizontal ? v.position.x : v.position.y;
            if (a < lo) lo = a;
            if (a > hi) hi = a;
        }

        float span = Mathf.Max(hi - lo, 1e-4f);
        float power = Mathf.Log(0.5f) / Mathf.Log(Mathf.Clamp(bias, 0.05f, 0.95f));

        for (int i = 0; i < vh.currentVertCount; i++)
        {
            vh.PopulateUIVertex(ref v, i);
            float a = horizontal ? v.position.x : v.position.y;
            float t = Mathf.Pow(Mathf.Clamp01((a - lo) / span), power);
            v.color = (Color32)(Color.Lerp(bottom, top, t) * (Color)v.color);
            vh.SetUIVertex(v, i);
        }
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        if (graphic != null) graphic.SetVerticesDirty();
    }
#endif
}
