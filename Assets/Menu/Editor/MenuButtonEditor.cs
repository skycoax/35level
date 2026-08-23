using UnityEditor;
using UnityEditor.UI;

/// <summary>
/// ButtonEditor hides anything it does not know about, which would leave every field
/// on <see cref="MenuButton"/> and <see cref="OptionStepper"/> invisible. These two put
/// the extra fields back under the inherited Selectable block.
/// </summary>
[CustomEditor(typeof(MenuButton), true)]
[CanEditMultipleObjects]
public class MenuButtonEditor : ButtonEditor
{
    static readonly string[] Inherited =
    {
        "m_Script", "m_Navigation", "m_Transition", "m_Colors", "m_SpriteState",
        "m_AnimationTriggers", "m_Interactable", "m_TargetGraphic", "m_OnClick",
    };

    public override void OnInspectorGUI()
    {
        base.OnInspectorGUI();

        serializedObject.Update();
        EditorGUILayout.Space();
        DrawPropertiesExcluding(serializedObject, Inherited);
        serializedObject.ApplyModifiedProperties();
    }
}

[CustomEditor(typeof(OptionStepper), true)]
[CanEditMultipleObjects]
public class OptionStepperEditor : SelectableEditor
{
    static readonly string[] Inherited =
    {
        "m_Script", "m_Navigation", "m_Transition", "m_Colors", "m_SpriteState",
        "m_AnimationTriggers", "m_Interactable", "m_TargetGraphic",
    };

    public override void OnInspectorGUI()
    {
        base.OnInspectorGUI();

        serializedObject.Update();
        EditorGUILayout.Space();
        DrawPropertiesExcluding(serializedObject, Inherited);
        serializedObject.ApplyModifiedProperties();
    }
}
