using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using static MenuLayout;

/// <summary>
/// Builds the whole main menu into LoadScene.unity from code.
///
/// A menu assembled by hand in the Hierarchy is a menu nobody dares touch: the layout
/// lives in a 15 000-line YAML file, a merge conflict in it is unresolvable, and no
/// reviewer can tell what changed. This builder is the source of truth instead -- the
/// scene is its output. Re-run it after editing and the result is identical, which also
/// means the diff of a design change is a diff of this file.
///
/// It works additively: whatever scene you have open stays open and untouched.
/// Everything it shares with the pause overlay lives in <see cref="MenuLayout"/>.
/// </summary>
public static class MainMenuSceneBuilder
{
    public const string ScenePath = "Assets/LoadScene.unity";
    public const string GameScenePath = "Assets/Scenes/Lab.unity";
    public const string GameSceneName = "Lab";

    // ------------------------------------------------------------------ layout table
    const float TitleTop   = -186f;
    const float EntriesTop = -452f;
    const float AboutCard  = 676f;

    [MenuItem("Tools/Menu/Build Main Menu Scene", false, 0)]
    public static void Build()
    {
        Kit = MenuAssetFactory.Build(false);
        if (Kit.font == null)
        {
            Debug.LogError("[Menu] Build aborted: no font asset.");
            return;
        }

        bool alreadyOpen = false;
        var target = default(Scene);
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var s = SceneManager.GetSceneAt(i);
            if (s.path == ScenePath) { target = s; alreadyOpen = true; break; }
        }

        if (!alreadyOpen) target = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
        if (!target.IsValid())
        {
            Debug.LogError("[Menu] Could not open " + ScenePath);
            return;
        }

        var previousActive = SceneManager.GetActiveScene();
        SceneManager.SetActiveScene(target);

        try
        {
            Populate(target);
            EditorSceneManager.MarkSceneDirty(target);
            EditorSceneManager.SaveScene(target);
        }
        finally
        {
            if (previousActive.IsValid() && previousActive != target) SceneManager.SetActiveScene(previousActive);
            if (!alreadyOpen) EditorSceneManager.CloseScene(target, true);
        }

        EnsureBuildSettings();
        Debug.Log("[Menu] Main menu rebuilt into " + ScenePath + " and put first in Build Settings.");
    }

    // ============================================================================ scene

    static void Populate(Scene scene)
    {
        // The EventSystem is kept rather than rebuilt: it already carries the project's
        // Input System action asset, and re-creating that binding blind is how menus end
        // up silently unclickable.
        GameObject events = null;
        foreach (var root in scene.GetRootGameObjects())
        {
            if (events == null && root.GetComponent<EventSystem>() != null) { events = root; continue; }
            Object.DestroyImmediate(root);
        }

        BuildCamera();
        if (events == null) events = BuildEventSystem();

        var canvas = NewCanvas("Menu", 0);
        var canvasRect = (RectTransform)canvas.transform;

        BuildBackground(canvasRect);

        var content = NewRect("Content", canvasRect);
        Stretch(content);
        var contentGroup = content.gameObject.AddComponent<CanvasGroup>();

        BuildHeader(content);
        var entries = BuildEntries(content);
        BuildFooter(content);

        var settings = BuildSettingsSheet(canvasRect);
        var about = BuildAboutSheet(canvasRect);
        var fader = BuildFader(canvasRect);

        // -------------------------------------------------------------------- wiring
        var menu = canvas.gameObject.AddComponent<MainMenu>();
        menu.gameSceneName = GameSceneName;
        menu.fader = fader;
        menu.rootGroup = contentGroup;
        menu.playButton = entries[0];
        menu.settingsButton = entries[1];
        menu.aboutButton = entries[2];
        menu.settingsPanel = settings;
        menu.aboutPanel = about;

        UnityEventTools.AddVoidPersistentListener(entries[0].onClick, menu.Play);
        UnityEventTools.AddVoidPersistentListener(entries[1].onClick, menu.OpenSettings);
        UnityEventTools.AddVoidPersistentListener(entries[2].onClick, menu.OpenAbout);

        var eventSystem = events.GetComponent<EventSystem>();
        if (eventSystem != null) eventSystem.firstSelectedGameObject = entries[0].gameObject;

        // Panels are authored open so they can be edited in the Scene view, then closed here.
        settings.gameObject.SetActive(false);
        about.gameObject.SetActive(false);

        LayoutRebuilder.ForceRebuildLayoutImmediate(canvasRect);
    }

    static void BuildCamera()
    {
        var go = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
        go.tag = "MainCamera";
        go.transform.position = new Vector3(0f, 1f, -10f);

        var cam = go.GetComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = MenuTheme.BackdropBottom;
        // Nothing 3D to draw: the menu is a Screen Space - Overlay canvas. The camera only
        // exists so the frame is cleared and audio has a listener.
        cam.cullingMask = 0;
        cam.orthographic = true;
        cam.orthographicSize = 5f;
        cam.depth = -1;
        cam.allowHDR = false;
        cam.allowMSAA = false;
        cam.useOcclusionCulling = false;
    }

    static GameObject BuildEventSystem()
    {
        var go = new GameObject("EventSystem", typeof(EventSystem));
        var module = go.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
        module.AssignDefaultActions();
        return go;
    }

    // =========================================================================== header

    static void BuildHeader(RectTransform parent)
    {
        var header = NewRect("Header", parent);
        Stretch(header);

        var eyebrow = NewText("Eyebrow", header, "МАСТЕРСКАЯ ИЗОБРЕТАТЕЛЯ", 21f, MenuTheme.TextMuted);
        Anchor(eyebrow.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Gutter + 3f, TitleTop + 40f), new Vector2(900f, 30f));
        eyebrow.characterSpacing = 14f;

        var title = NewText("Title", header, "35 LEVEL", 130f, MenuTheme.TextPrimary);
        Anchor(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Gutter, TitleTop), new Vector2(1200f, 150f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 2f;
        title.alignment = TextAlignmentOptions.TopLeft;

        var rule = NewImage("Rule", header, null, MenuTheme.Accent);
        Anchor(rule.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Gutter + 3f, TitleTop - 152f), new Vector2(88f, 3f));
    }

    static MenuButton[] BuildEntries(RectTransform parent)
    {
        var entries = NewEntryList(parent, EntriesTop);
        return new[]
        {
            NewEntry(entries, "Play",     "ИГРАТЬ",    "Новая смена в мастерской"),
            NewEntry(entries, "Settings", "НАСТРОЙКИ", "Экран, графика, звук"),
            NewEntry(entries, "About",    "ОБ ИГРЕ",   "Версия, управление, авторы"),
        };
    }

    static void BuildFooter(RectTransform parent)
    {
        var footer = NewRect("Footer", parent);
        Stretch(footer);

        var rule = NewImage("FooterRule", footer, null, WithAlpha(MenuTheme.PanelEdge, 0.55f));
        Anchor(rule.rectTransform, new Vector2(0f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 116f), new Vector2(-Gutter * 2f, 1f));
        rule.rectTransform.anchorMax = new Vector2(1f, 0f);
        rule.rectTransform.sizeDelta = new Vector2(-Gutter * 2f, 1f);

        var hint = NewText("Hint", footer, "СТРЕЛКИ — выбор     ENTER — подтвердить     ESC — назад", 18f, MenuTheme.TextFaint);
        Anchor(hint.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(Gutter, 64f), new Vector2(900f, 26f));
        hint.characterSpacing = 4f;

        var version = NewText("Version", footer, "v0.1.0", 18f, MenuTheme.TextFaint);
        Anchor(version.rectTransform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-Gutter, 64f), new Vector2(300f, 26f));
        version.alignment = TextAlignmentOptions.Right;
        version.gameObject.AddComponent<VersionStamp>().format = "v{0}";
    }

    // =========================================================================== sheets

    static MenuPanel BuildAboutSheet(RectTransform parent)
    {
        RectTransform card;
        var panel = NewSheet(parent, "About", "ОБ ИГРЕ", AboutCard, out card);

        var body = NewRect("Body", card);
        Anchor(body, new Vector2(0f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -140f), new Vector2(-CardPad * 2f, 0f));
        body.anchorMax = new Vector2(1f, 1f);
        body.sizeDelta = new Vector2(-CardPad * 2f, 0f);

        var layout = body.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 10f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        var fitter = body.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        Paragraph(body, "Lead",
            "Прототип про изобретателя и его мастерскую. Гусеничный робот ездит по комнате, " +
            "манипулятор с захватом берёт предметы, 3D-принтер печатает детали прямо в сцене.",
            21f, MenuTheme.TextMuted);

        SectionHead(body, "УПРАВЛЕНИЕ");
        Paragraph(body, "Controls",
            "W A S D — движение шасси,   Shift — ускорение\n" +
            "Tab — переключить режим: езда / работа\n" +
            "F — пристыковать камеру к манипулятору\n" +
            "G — запустить сборку робота\n" +
            "Мышь — наведение манипулятора,   ЛКМ — сжать захват\n" +
            "Esc — пауза",
            20f, MenuTheme.TextPrimary);

        SectionHead(body, "ВЕРСИЯ");
        const string stampFormat = "Версия {0}   ·   Unity {1}   ·   URP";
        var stamp = Paragraph(body, "Build", string.Format(stampFormat, Application.version, Application.unityVersion), 20f, MenuTheme.TextMuted);
        stamp.gameObject.AddComponent<VersionStamp>().format = stampFormat;

        SectionHead(body, "АВТОРЫ");
        Paragraph(body, "Credits", "Разработка — skycoax", 20f, MenuTheme.TextMuted);

        var back = NewCompactButton(card, "AboutBack", "НАЗАД", new Vector2(230f, 58f));
        Anchor((RectTransform)back.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-CardPad, 44f), new Vector2(230f, 58f));
        UnityEventTools.AddVoidPersistentListener(back.onClick, panel.Close);

        panel.firstSelected = back;
        return panel;
    }

    // =================================================================== build settings

    /// <summary>
    /// The menu is the game's entry point, so it has to be scene 0; the gameplay scene has
    /// to be present at all, or the Play button is a dead end nobody notices until QA.
    /// </summary>
    static void EnsureBuildSettings()
    {
        var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
        scenes.RemoveAll(s => s.path == ScenePath);
        scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));

        bool hasGame = scenes.Exists(s => s.path == GameScenePath);
        if (!hasGame && System.IO.File.Exists(GameScenePath))
            scenes.Add(new EditorBuildSettingsScene(GameScenePath, true));
        else
            for (int i = 0; i < scenes.Count; i++)
                if (scenes[i].path == GameScenePath && !scenes[i].enabled)
                    scenes[i] = new EditorBuildSettingsScene(GameScenePath, true);

        EditorBuildSettings.scenes = scenes.ToArray();

        // Without this the change lives only in memory: EditorBuildSettings.asset on disk still
        // lists the old order, and a fresh editor session silently loses scene 0.
        AssetDatabase.SaveAssets();
    }
}
