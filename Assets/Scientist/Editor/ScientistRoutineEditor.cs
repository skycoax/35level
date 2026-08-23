// =====================================================================================================
//  ScientistRoutineEditor.cs   (Editor only)
//  The authoring half of ScientistRoutine: draggable stops in the scene view, a reorderable list in
//  the inspector, and a state name that turns red the moment it stops matching the controller.
//
//  WHY THE STATE NAME IS VALIDATED IN THE INSPECTOR AND NOT ONLY AT RUNTIME
//  ------------------------------------------------------------------------
//  A typo in "Sleeping" costs nothing until play mode, and in play mode it looks exactly like a
//  missing clip, a broken controller or a stop that never fired. Since the controller is right there
//  in the Animator, the editor can just ask it, and a wrong name is caught while it is being typed.
//  The field offers a dropdown of the states that actually exist, and free text stays allowed so a
//  route can be written before its clips arrive.
//
//  WHY THE PATH IS DRAWN NON-SELECTED TOO
//  ---------------------------------------
//  A route is a property of the ROOM, not of the object that happens to be selected. Seeing where the
//  character will walk while dragging a table is the whole point, so the polyline and the markers are
//  drawn from a [DrawGizmo] hook as well as from OnSceneGUI.
// =====================================================================================================

using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

[CustomEditor(typeof(ScientistRoutine))]
public class ScientistRoutineEditor : Editor
{
    ReorderableList _list;
    SerializedProperty _stops;
    static int s_activeStop = -1;

    // State names read off the CONTROLLER ASSET, not off the Animator. Animator.HasState answers from
    // a runtime instance that does not exist until play mode, so in the editor it says "no" to every
    // name that is in fact present - which would paint a correctly authored route entirely red.
    List<string> _states = new List<string>();

    void RefreshStates(ScientistRoutine r) { _states = StateNames(r); }

    bool Has(string name) { return string.IsNullOrEmpty(name) || _states.Contains(name); }

    void OnEnable()
    {
        _stops = serializedObject.FindProperty("stops");

        _list = new ReorderableList(serializedObject, _stops, true, true, true, true);
        _list.drawHeaderCallback = r => EditorGUI.LabelField(r, "Stops  (drag to reorder - the route walks top to bottom)");
        _list.elementHeightCallback = Height;
        _list.drawElementCallback = DrawElement;
        _list.onSelectCallback = l => { s_activeStop = l.index; SceneView.RepaintAll(); };
        _list.onAddCallback = OnAdd;
    }

    // ------------------------------------------------------------------------------------ inspector

    public override void OnInspectorGUI()
    {
        var routine = (ScientistRoutine)target;
        serializedObject.Update();
        RefreshStates(routine);

        DrawPropertiesExcluding(serializedObject, "stops", "m_Script");

        EditorGUILayout.Space();
        _list.DoLayoutList();

        EditorGUILayout.Space();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Add Stop Here", GUILayout.Height(22)))
                AddStop(SceneViewFloorPoint(routine));
            using (new EditorGUI.DisabledScope(_stops.arraySize < 2))
            {
                if (GUILayout.Button("Reverse Order", GUILayout.Height(22))) Reverse();
                if (GUILayout.Button("Snap All To Floor", GUILayout.Height(22))) SnapAll(routine);
            }
        }

        // One consolidated warning beats a red field the user has to go hunting for.
        var missing = new List<string>();
        if (!Has(routine.walkState)) missing.Add(routine.walkState);
        if (!Has(routine.idleState)) missing.Add(routine.idleState);
        for (int i = 0; i < routine.stops.Count; i++)
        {
            string s = routine.stops[i].animationState;
            if (!Has(s) && !missing.Contains(s)) missing.Add(s);
        }
        if (missing.Count > 0)
            EditorGUILayout.HelpBox(
                "Not in the Animator controller yet: " + string.Join(", ", missing.ToArray()) +
                "\n\nThe route still runs - he holds his current pose instead. To add one: drop " +
                "scientist@<Name>.fbx into Assets/Animations, then Tools > Scientist > " +
                "1. Rebuild Animator Controller.", MessageType.Warning);

        if (Application.isPlaying && routine.IsRunning)
            EditorGUILayout.HelpBox(string.Format("Running - stop {0}{1}", routine.CurrentStop,
                routine.IsActing ? " (acting)" : " (walking)"), MessageType.Info);

        serializedObject.ApplyModifiedProperties();
    }

    float Height(int i)
    {
        SerializedProperty e = _stops.GetArrayElementAtIndex(i);
        float line = EditorGUIUtility.singleLineHeight + 2f;
        float collapsed = line * 2f + 6f;
        if (!e.FindPropertyRelative("label").isExpanded) return collapsed;

        // The two UnityEvents grow with the number of listeners, so ask them rather than guessing -
        // a fixed height clips the Add button off the bottom the moment someone wires a second call.
        return collapsed + line * 6f
             + EditorGUI.GetPropertyHeight(e.FindPropertyRelative("onArrive")) + 2f
             + EditorGUI.GetPropertyHeight(e.FindPropertyRelative("onLeave")) + 6f;
    }

    void DrawElement(Rect rect, int index, bool active, bool focused)
    {
        var routine = (ScientistRoutine)target;
        SerializedProperty e = _stops.GetArrayElementAtIndex(index);
        SerializedProperty label = e.FindPropertyRelative("label");
        SerializedProperty state = e.FindPropertyRelative("animationState");
        SerializedProperty dwell = e.FindPropertyRelative("dwellSeconds");

        float h = EditorGUIUtility.singleLineHeight;
        rect.y += 2f; rect.height = h;

        // Row 1: fold arrow, colour swatch, index, name.
        Rect fold = new Rect(rect.x, rect.y, 14f, h);
        label.isExpanded = EditorGUI.Foldout(fold, label.isExpanded, GUIContent.none);

        Rect swatch = new Rect(rect.x + 14f, rect.y + 3f, 10f, h - 6f);
        EditorGUI.DrawRect(swatch, e.FindPropertyRelative("markerColor").colorValue);

        Rect num = new Rect(rect.x + 28f, rect.y, 22f, h);
        EditorGUI.LabelField(num, index.ToString(), EditorStyles.miniBoldLabel);

        Rect name = new Rect(rect.x + 50f, rect.y, rect.width - 50f, h);
        EditorGUI.PropertyField(name, label, GUIContent.none);

        // Row 2: what he does, and for how long - the two things worth seeing without expanding.
        rect.y += h + 2f;
        Rect stateR = new Rect(rect.x + 14f, rect.y, rect.width * 0.62f - 14f, h);
        Rect dwellR = new Rect(rect.x + rect.width * 0.64f, rect.y, rect.width * 0.36f, h);

        DrawStateField(stateR, state, routine);
        float d = EditorGUI.FloatField(dwellR, GUIContent.none, dwell.floatValue);
        dwell.floatValue = Mathf.Max(0f, d);
        EditorGUI.LabelField(new Rect(dwellR.x + dwellR.width - 16f, dwellR.y, 16f, h), "s",
                             EditorStyles.miniLabel);

        if (!label.isExpanded) return;

        rect.y += h + 4f;
        float w = rect.width - 14f; float x = rect.x + 14f;
        EditorGUI.PropertyField(new Rect(x, rect.y, w, h), e.FindPropertyRelative("position"));
        rect.y += h + 2f;
        EditorGUI.PropertyField(new Rect(x, rect.y, w, h), e.FindPropertyRelative("faceAlongPath"));
        rect.y += h + 2f;
        using (new EditorGUI.DisabledScope(e.FindPropertyRelative("faceAlongPath").boolValue))
            EditorGUI.PropertyField(new Rect(x, rect.y, w, h), e.FindPropertyRelative("faceYaw"));
        rect.y += h + 2f;
        EditorGUI.PropertyField(new Rect(x, rect.y, w, h), e.FindPropertyRelative("surfaceOffset"));
        rect.y += h + 2f;
        EditorGUI.PropertyField(new Rect(x, rect.y, w, h), e.FindPropertyRelative("useRootMotion"));
        rect.y += h + 2f;
        EditorGUI.PropertyField(new Rect(x, rect.y, w, h), e.FindPropertyRelative("markerColor"));
        rect.y += h + 2f;

        SerializedProperty arrive = e.FindPropertyRelative("onArrive");
        SerializedProperty leave = e.FindPropertyRelative("onLeave");
        float ha = EditorGUI.GetPropertyHeight(arrive);
        EditorGUI.PropertyField(new Rect(x, rect.y, w, ha), arrive);
        rect.y += ha + 2f;
        EditorGUI.PropertyField(new Rect(x, rect.y, w, EditorGUI.GetPropertyHeight(leave)), leave);
    }

    /// <summary>Text field plus a dropdown of the states the controller really has, and red when wrong.</summary>
    void DrawStateField(Rect r, SerializedProperty state, ScientistRoutine routine)
    {
        Rect field = new Rect(r.x, r.y, r.width - 20f, r.height);
        Rect btn = new Rect(r.xMax - 18f, r.y, 18f, r.height);

        bool ok = Has(state.stringValue);
        Color prev = GUI.color;
        if (!ok) GUI.color = new Color(1f, 0.55f, 0.55f);
        state.stringValue = EditorGUI.TextField(field, state.stringValue);
        GUI.color = prev;

        if (GUI.Button(btn, "▾", EditorStyles.miniButton))
        {
            var menu = new GenericMenu();
            List<string> names = StateNames(routine);
            if (names.Count == 0) menu.AddDisabledItem(new GUIContent("no controller on the Animator"));
            foreach (string n in names)
            {
                string captured = n;
                menu.AddItem(new GUIContent(n), n == state.stringValue, () =>
                {
                    serializedObject.Update();
                    state.stringValue = captured;
                    serializedObject.ApplyModifiedProperties();
                });
            }
            menu.ShowAsContext();
        }
    }

    static List<string> StateNames(ScientistRoutine routine)
    {
        var names = new List<string>();
        Animator a = routine.GetComponent<Animator>();
        var ac = a != null ? a.runtimeAnimatorController as UnityEditor.Animations.AnimatorController : null;
        if (ac == null || ac.layers.Length == 0) return names;
        foreach (var cs in ac.layers[0].stateMachine.states) names.Add(cs.state.name);
        names.Sort();
        return names;
    }

    // ------------------------------------------------------------------------------------ scene view

    void OnSceneGUI()
    {
        var routine = (ScientistRoutine)target;
        if (routine.stops == null) return;

        for (int i = 0; i < routine.stops.Count; i++)
        {
            RoutineStop s = routine.stops[i];
            Vector3 world = routine.ToWorld(s.position);

            // Move the stop.
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(world, Quaternion.identity);
            if (EditorGUI.EndChangeCheck())
            {
                // Free 3D drag - NOT snapped to the floor. The marker's height is now what the pose
                // is planted at, so forcing it down to the floor would make a bed or a chair stop
                // impossible to author: every attempt to lift it would spring straight back.
                // "Snap All To Floor" is still there for the stops that do want the ground.
                Undo.RecordObject(routine, "Move Routine Stop");
                s.position = routine.ToRoute(moved);
                EditorUtility.SetDirty(routine);
            }

            // Aim the stop. A tip you drag beats a rotation gizmo here: the only free axis is yaw,
            // and a rotation handle on a flat disc is three rings of which two do nothing.
            if (!s.faceAlongPath)
            {
                float yaw = routine.ToWorldYaw(s.faceYaw);
                Vector3 dir = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                Vector3 tip = world + dir * 0.55f;

                Handles.color = s.markerColor;
                Handles.DrawAAPolyLine(3f, world, tip);
                Handles.ConeHandleCap(0, tip + dir * 0.06f, Quaternion.LookRotation(dir), 0.09f, EventType.Repaint);

                EditorGUI.BeginChangeCheck();
                Vector3 newTip = Handles.FreeMoveHandle(tip, 0.06f, Vector3.zero, Handles.SphereHandleCap);
                if (EditorGUI.EndChangeCheck())
                {
                    Vector3 d = newTip - world; d.y = 0f;
                    if (d.sqrMagnitude > 1e-5f)
                    {
                        Undo.RecordObject(routine, "Aim Routine Stop");
                        float worldYaw = Quaternion.LookRotation(d.normalized, Vector3.up).eulerAngles.y;
                        s.faceYaw = routine.routeSpace != null
                            ? Mathf.DeltaAngle(routine.routeSpace.eulerAngles.y, worldYaw) : worldYaw;
                        EditorUtility.SetDirty(routine);
                    }
                }
            }

            Handles.Label(world + Vector3.up * 0.35f,
                string.Format("{0}. {1}\n{2}  {3:0.#}s", i, s.label, s.animationState, s.dwellSeconds),
                LabelStyle(s.markerColor));
        }
    }

    static GUIStyle s_label;
    static GUIStyle LabelStyle(Color c)
    {
        if (s_label == null)
            s_label = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleLeft, richText = false };
        s_label.normal.textColor = c;
        return s_label;
    }

    [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
    static void DrawRoute(ScientistRoutine routine, GizmoType type)
    {
        if (routine.stops == null || routine.stops.Count == 0) return;

        for (int i = 0; i < routine.stops.Count; i++)
        {
            RoutineStop s = routine.stops[i];
            Vector3 a = routine.ToWorld(s.position);

            Gizmos.color = s.markerColor;
            Gizmos.DrawSphere(a, 0.05f);
            Gizmos.DrawWireSphere(a, routine.arriveRadius);

            bool last = i == routine.stops.Count - 1;
            if (last && !routine.loop) continue;

            Vector3 b = routine.ToWorld(routine.stops[last ? 0 : i + 1].position);
            Gizmos.color = last ? new Color(s.markerColor.r, s.markerColor.g, s.markerColor.b, 0.35f)
                                : s.markerColor;
            Gizmos.DrawLine(a, b);

            // One arrowhead per leg, at the midpoint, so direction is readable without selecting.
            Vector3 d = b - a;
            if (d.sqrMagnitude < 1e-4f) continue;
            d.Normalize();
            Vector3 mid = (a + b) * 0.5f;
            Vector3 side = Vector3.Cross(d, Vector3.up) * 0.05f;
            Gizmos.DrawLine(mid, mid - d * 0.12f + side);
            Gizmos.DrawLine(mid, mid - d * 0.12f - side);
        }
    }

    // ------------------------------------------------------------------------------------ commands

    void OnAdd(ReorderableList l) { AddStop(SceneViewFloorPoint((ScientistRoutine)target)); }

    void AddStop(Vector3 world)
    {
        var routine = (ScientistRoutine)target;
        Undo.RecordObject(routine, "Add Routine Stop");

        var s = new RoutineStop
        {
            label = "Stop " + routine.stops.Count,
            position = routine.ToRoute(world),
            animationState = "Talking",
            dwellSeconds = 6f,
            markerColor = Color.HSVToRGB((routine.stops.Count * 0.17f) % 1f, 0.65f, 1f),
        };
        routine.stops.Add(s);
        EditorUtility.SetDirty(routine);
        serializedObject.Update();
        s_activeStop = routine.stops.Count - 1;
    }

    void Reverse()
    {
        var routine = (ScientistRoutine)target;
        Undo.RecordObject(routine, "Reverse Route");
        routine.stops.Reverse();
        EditorUtility.SetDirty(routine);
        serializedObject.Update();
    }

    void SnapAll(ScientistRoutine routine)
    {
        Undo.RecordObject(routine, "Snap Route To Floor");
        foreach (RoutineStop s in routine.stops)
            s.position = routine.ToRoute(SnapToFloor(routine, routine.ToWorld(s.position)));
        EditorUtility.SetDirty(routine);
        serializedObject.Update();
    }

    static Vector3 SnapToFloor(ScientistRoutine routine, Vector3 world)
    {
        RaycastHit hit;
        if (Physics.Raycast(world + Vector3.up * Mathf.Max(routine.probeUp, 1f), Vector3.down, out hit,
                            routine.probeUp + routine.probeDown + 1f, routine.floorMask,
                            QueryTriggerInteraction.Ignore))
            world.y = hit.point.y;
        return world;
    }

    /// <summary>Where the scene view is looking, dropped onto the floor. New stops land in view.</summary>
    static Vector3 SceneViewFloorPoint(ScientistRoutine routine)
    {
        SceneView sv = SceneView.lastActiveSceneView;
        Vector3 p = sv != null ? sv.pivot : routine.transform.position;
        return SnapToFloor(routine, p);
    }
}
