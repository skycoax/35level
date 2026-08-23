using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using static MenuLayout;

/// <summary>
/// Builds the pause overlay as a prefab under Resources, so <see cref="PauseMenuInstaller"/> can drop
/// it into any gameplay scene without a single scene file being edited.
///
/// It is assembled in a throwaway additive scene: nothing the developer has open is touched, and the
/// scratch scene is closed unsaved whatever happens.
/// </summary>
public static class PauseMenuBuilder
{
    public const string PrefabPath = "Assets/Menu/Resources/PauseMenu.prefab";
    public const string MenuSceneName = "LoadScene";

    // The pause menu sits lower on the screen than the main menu: there is no product title above it,
    // and a block anchored mid-screen reads as an interruption rather than as a front page.
    const float TitleTop   = -300f;
    const float EntriesTop = -474f;

    [MenuItem("Tools/Menu/Build Pause Menu", false, 1)]
    public static void Build()
    {
        Kit = MenuAssetFactory.Build(false);
        if (Kit.font == null)
        {
            Debug.LogError("[Menu] Build aborted: no font asset.");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(PrefabPath));

        var scratch = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        GameObject root = null;
        try
        {
            root = Compose(scratch);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            if (root != null) Object.DestroyImmediate(root);
            EditorSceneManager.CloseScene(scratch, true);
        }

        AssetDatabase.SaveAssets();
        Debug.Log("[Menu] Pause overlay rebuilt into " + PrefabPath +
                  ". It is installed into every gameplay scene at run time.");
    }

    static GameObject Compose(Scene scratch)
    {
        var canvas = NewCanvas("PauseMenu", 500);   // above anything gameplay puts on screen
        SceneManager.MoveGameObjectToScene(canvas.gameObject, scratch);

        var canvasRect = (RectTransform)canvas.transform;

        // Translucent, not opaque: the frozen frame stays visible behind the menu, which is what
        // tells the player the game is paused rather than exited.
        BuildScrimBackground(canvasRect);

        var content = NewRect("Content", canvasRect);
        Stretch(content);
        var contentGroup = content.gameObject.AddComponent<CanvasGroup>();
        contentGroup.alpha = 0f;
        contentGroup.blocksRaycasts = false;
        contentGroup.interactable = false;

        BuildHeader(content);
        var entries = BuildEntries(content);
        BuildFooter(content);

        var settings = BuildSettingsSheet(canvasRect);
        var fader = BuildFader(canvasRect);

        // -------------------------------------------------------------------------- wiring
        var pause = canvas.gameObject.AddComponent<PauseMenu>();
        pause.canvas = canvas;
        pause.raycaster = canvas.GetComponent<GraphicRaycaster>();
        pause.rootGroup = contentGroup;
        pause.resumeButton = entries[0];
        pause.settingsButton = entries[1];
        pause.exitButton = entries[2];
        pause.settingsPanel = settings;
        pause.fader = fader;
        pause.menuSceneName = MenuSceneName;

        UnityEventTools.AddVoidPersistentListener(entries[0].onClick, pause.Close);
        UnityEventTools.AddVoidPersistentListener(entries[1].onClick, pause.OpenSettings);
        UnityEventTools.AddVoidPersistentListener(entries[2].onClick, pause.ExitToMainMenu);

        settings.gameObject.SetActive(false);

        LayoutRebuilder.ForceRebuildLayoutImmediate(canvasRect);

        // Stored switched off so an instance never flashes on screen the frame it is spawned.
        canvas.enabled = false;
        return canvas.gameObject;
    }

    static void BuildHeader(RectTransform parent)
    {
        var header = NewRect("Header", parent);
        Stretch(header);

        var eyebrow = NewText("Eyebrow", header, "ИГРА ОСТАНОВЛЕНА", 20f, MenuTheme.TextMuted);
        Anchor(eyebrow.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Gutter + 3f, TitleTop + 36f), new Vector2(900f, 28f));
        eyebrow.characterSpacing = 14f;

        var title = NewText("Title", header, "ПАУЗА", 92f, MenuTheme.TextPrimary);
        Anchor(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Gutter, TitleTop), new Vector2(1200f, 110f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 4f;
        title.alignment = TextAlignmentOptions.TopLeft;

        var rule = NewImage("Rule", header, null, MenuTheme.Accent);
        Anchor(rule.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Gutter + 3f, TitleTop - 112f), new Vector2(88f, 3f));
    }

    static MenuButton[] BuildEntries(RectTransform parent)
    {
        var entries = NewEntryList(parent, EntriesTop);
        return new[]
        {
            NewEntry(entries, "Resume",   "ПРОДОЛЖИТЬ",     "Вернуться в мастерскую"),
            NewEntry(entries, "Settings", "НАСТРОЙКИ",      "Экран, графика, звук"),
            NewEntry(entries, "Exit",     "В ГЛАВНОЕ МЕНЮ", "Прогресс смены не сохраняется"),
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

        var hint = NewText("Hint", footer, "СТРЕЛКИ — выбор     ENTER — подтвердить     ESC — продолжить", 18f, MenuTheme.TextFaint);
        Anchor(hint.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(Gutter, 64f), new Vector2(1000f, 26f));
        hint.characterSpacing = 4f;

        var version = NewText("Version", footer, "v0.1.0", 18f, MenuTheme.TextFaint);
        Anchor(version.rectTransform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-Gutter, 64f), new Vector2(300f, 26f));
        version.alignment = TextAlignmentOptions.Right;
        version.gameObject.AddComponent<VersionStamp>().format = "v{0}";
    }
}
