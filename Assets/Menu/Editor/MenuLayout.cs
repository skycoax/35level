using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The shared vocabulary both menu builders speak: rows, sheets, steppers, sliders, the curtain, and
/// the primitives under them.
///
/// The main menu and the pause overlay are the same product, so they must not be two piles of layout
/// code that drift apart. Everything either of them can reuse lives here; each builder keeps only
/// what is genuinely its own -- its title, its entries, where it is written to.
/// </summary>
public static class MenuLayout
{
    public const int UiLayer = 5;

    /// <summary>Left margin of the menu column.</summary>
    public const float Gutter = 150f;

    public const float CardWidth = 960f;
    public const float SettingsCard = 622f;
    public const float CardPad = 56f;
    public const float SettingRow = 64f;

    /// <summary>Generated sprites and font. Set by the builder before it constructs anything.</summary>
    public static MenuAssetFactory.Kit Kit;

    // ============================================================================== canvas

    /// <summary>A screen-space canvas scaled against 1920x1080.</summary>
    public static Canvas NewCanvas(string name, int sortingOrder)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        go.layer = UiLayer;

        var canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortingOrder;

        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(MenuTheme.ReferenceWidth, MenuTheme.ReferenceHeight);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        // 0.5 so an ultrawide monitor does not blow the type up and a 4:3 one does not crush it.
        scaler.matchWidthOrHeight = 0.5f;
        scaler.referencePixelsPerUnit = 100f;

        return canvas;
    }

    // ========================================================================== background

    /// <summary>Full opaque backdrop: gradient, blueprint grid, one warm light, vignette.</summary>
    public static void BuildBackground(RectTransform parent)
    {
        var backdrop = NewImage("Backdrop", parent, null, Color.white);
        Stretch(backdrop.rectTransform);
        var gradient = backdrop.gameObject.AddComponent<UIGradient>();
        gradient.top = MenuTheme.BackdropTop;
        gradient.bottom = MenuTheme.BackdropBottom;
        gradient.bias = 0.62f;

        BuildBackgroundDecor(parent, true);
    }

    /// <summary>
    /// Translucent version for the pause overlay: the frozen frame stays readable underneath, dimmed
    /// enough that the menu is unmistakably in front of it rather than floating in the scene.
    /// </summary>
    public static void BuildScrimBackground(RectTransform parent)
    {
        var scrim = NewImage("Scrim", parent, null, Color.white);
        Stretch(scrim.rectTransform);
        scrim.raycastTarget = true;   // swallows clicks meant for the world behind it
        var gradient = scrim.gameObject.AddComponent<UIGradient>();
        gradient.top = WithAlpha(MenuTheme.BackdropTop, 0.86f);
        gradient.bottom = WithAlpha(MenuTheme.BackdropBottom, 0.93f);
        gradient.bias = 0.62f;

        // The menu column has to stay legible over whatever the player happened to be looking at.
        // A single horizontal ramp does it without dimming the frame everyone wants to keep seeing.
        // Built before the decor so the warm light still reads on top of it.
        var shade = NewImage("ColumnShade", parent, null, Color.white);
        shade.rectTransform.anchorMin = new Vector2(0f, 0f);
        shade.rectTransform.anchorMax = new Vector2(0f, 1f);
        shade.rectTransform.pivot = new Vector2(0f, 0.5f);
        shade.rectTransform.anchoredPosition = Vector2.zero;
        shade.rectTransform.sizeDelta = new Vector2(1180f, 0f);
        var ramp = shade.gameObject.AddComponent<UIGradient>();
        ramp.axis = UIGradient.Axis.Horizontal;
        ramp.bottom = new Color(0f, 0f, 0f, 0.74f);   // left edge
        ramp.top = new Color(0f, 0f, 0f, 0f);         // right edge
        ramp.bias = 0.36f;

        // No blueprint grid here: ruled lines over a photographed room read as a rendering fault,
        // not as paper. It belongs on the flat backdrop of the main menu and nowhere else.
        BuildBackgroundDecor(parent, false);
    }

    static void BuildBackgroundDecor(RectTransform parent, bool blueprintGrid)
    {
        if (blueprintGrid)
        {
            // Blueprint paper, barely there. It gives the flat fill a sense of scale.
            var grid = NewImage("Grid", parent, Kit.grid, new Color(1f, 1f, 1f, 0.028f));
            Stretch(grid.rectTransform);
            grid.type = Image.Type.Tiled;
        }

        // One warm light behind the title, standing in for the workshop lamp.
        var glow = NewImage("Glow", parent, Kit.glow, WithAlpha(MenuTheme.Accent, 0.11f));
        Anchor(glow.rectTransform, new Vector2(0f, 1f), new Vector2(0.5f, 0.5f), new Vector2(430f, -300f), new Vector2(1600f, 1600f));

        var vignette = NewImage("Vignette", parent, Kit.vignette, new Color(0f, 0f, 0f, 0.8f));
        Stretch(vignette.rectTransform);
    }

    // =============================================================================== rows

    /// <summary>The vertical list every menu's entries live in.</summary>
    public static RectTransform NewEntryList(RectTransform parent, float top)
    {
        var entries = NewRect("Entries", parent);
        Anchor(entries, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Gutter - 16f, top), new Vector2(MenuTheme.MenuWidth, 0f));

        var layout = entries.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        var fitter = entries.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return entries;
    }

    public static MenuButton NewEntry(RectTransform parent, string id, string caption, string hint)
    {
        var row = NewRect("Btn_" + id, parent);
        var element = row.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = MenuTheme.RowHeight;
        element.flexibleHeight = 0f;

        var background = row.gameObject.AddComponent<Image>();
        background.sprite = Kit.roundRect;
        background.type = Image.Type.Sliced;
        background.pixelsPerUnitMultiplier = 2.4f;
        background.color = MenuTheme.RowIdle;
        background.raycastTarget = true;

        var accent = NewImage("Accent", row, null, MenuTheme.AccentDim);
        var accentRect = accent.rectTransform;
        accentRect.anchorMin = new Vector2(0f, 0f);
        accentRect.anchorMax = new Vector2(0f, 1f);
        accentRect.pivot = new Vector2(0f, 0.5f);
        accentRect.anchoredPosition = Vector2.zero;
        accentRect.sizeDelta = new Vector2(3f, -28f);

        var column = NewRect("Text", row);
        column.anchorMin = Vector2.zero;
        column.anchorMax = Vector2.one;
        column.offsetMin = new Vector2(26f, 0f);
        column.offsetMax = new Vector2(-18f, 0f);

        var captionText = NewText("Caption", column, caption, 31f, MenuTheme.TextMuted);
        Anchor(captionText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -14f), new Vector2(0f, 36f));
        captionText.rectTransform.anchorMax = new Vector2(1f, 1f);
        captionText.rectTransform.sizeDelta = new Vector2(0f, 36f);
        captionText.fontStyle = FontStyles.Bold;
        captionText.characterSpacing = 3f;

        var hintText = NewText("Hint", column, hint, 17f, MenuTheme.TextFaint);
        Anchor(hintText.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 16f), new Vector2(0f, 22f));
        hintText.rectTransform.anchorMax = new Vector2(1f, 0f);
        hintText.rectTransform.sizeDelta = new Vector2(0f, 22f);
        hintText.characterSpacing = 2f;

        var button = row.gameObject.AddComponent<MenuButton>();
        button.transition = Selectable.Transition.None;
        button.targetGraphic = background;
        button.rowBackground = background;
        button.accentBar = accentRect;
        button.accentFill = accent;
        button.textColumn = column;
        button.caption = captionText;
        button.hint = hintText;
        return button;
    }

    /// <summary>Compact variant used for the Back button on a sheet: centred caption, no hint.</summary>
    public static MenuButton NewCompactButton(RectTransform parent, string id, string caption, Vector2 size)
    {
        var row = NewRect("Btn_" + id, parent);
        row.sizeDelta = size;

        var background = row.gameObject.AddComponent<Image>();
        background.sprite = Kit.roundRect;
        background.type = Image.Type.Sliced;
        background.pixelsPerUnitMultiplier = 3.4f;
        background.color = MenuTheme.RowIdle;

        var edge = NewImage("Edge", row, Kit.roundOutline, MenuTheme.PanelEdge);
        Stretch(edge.rectTransform);
        edge.type = Image.Type.Sliced;
        edge.pixelsPerUnitMultiplier = 3.4f;

        var column = NewRect("Text", row);
        Stretch(column);

        var captionText = NewText("Caption", column, caption, 23f, MenuTheme.TextMuted);
        Stretch(captionText.rectTransform);
        captionText.alignment = TextAlignmentOptions.Center;
        captionText.fontStyle = FontStyles.Bold;
        captionText.characterSpacing = 4f;

        var button = row.gameObject.AddComponent<MenuButton>();
        button.transition = Selectable.Transition.None;
        button.targetGraphic = background;
        button.rowBackground = background;
        button.textColumn = column;
        button.caption = captionText;
        button.textSlide = 0f;
        button.rowFocused = WithAlpha(MenuTheme.Accent, 0.16f);
        return button;
    }

    // ============================================================================= sheets

    /// <summary>Scrim plus titled card. The skeleton of every sheet.</summary>
    public static MenuPanel NewSheet(RectTransform parent, string id, string title, float height, out RectTransform card)
    {
        var root = NewRect(id, parent);
        Stretch(root);
        var group = root.gameObject.AddComponent<CanvasGroup>();
        group.alpha = 0f;
        group.blocksRaycasts = false;
        group.interactable = false;

        var scrim = NewImage("Scrim", root, null, MenuTheme.Scrim);
        Stretch(scrim.rectTransform);
        scrim.raycastTarget = true;   // eats clicks meant for the menu behind the sheet

        var cardImage = NewImage("Card", root, Kit.roundRect, MenuTheme.Panel);
        cardImage.type = Image.Type.Sliced;
        cardImage.pixelsPerUnitMultiplier = 1.4f;
        card = cardImage.rectTransform;
        Anchor(card, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(CardWidth, height));

        var edge = NewImage("Edge", card, Kit.roundOutline, MenuTheme.PanelEdge);
        Stretch(edge.rectTransform);
        edge.type = Image.Type.Sliced;
        edge.pixelsPerUnitMultiplier = 1.4f;

        var heading = NewText("Title", card, title, 32f, MenuTheme.TextPrimary);
        Anchor(heading.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(CardPad, -44f), new Vector2(600f, 42f));
        heading.fontStyle = FontStyles.Bold;
        heading.characterSpacing = 8f;

        var accent = NewImage("TitleRule", card, null, MenuTheme.Accent);
        Anchor(accent.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(CardPad, -100f), new Vector2(52f, 2f));

        var divider = NewImage("Divider", card, null, MenuTheme.PanelEdge);
        Anchor(divider.rectTransform, new Vector2(0f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -100f), new Vector2(-CardPad * 2f, 1f));
        divider.rectTransform.anchorMax = new Vector2(1f, 1f);
        divider.rectTransform.sizeDelta = new Vector2(-CardPad * 2f, 1f);

        var panel = root.gameObject.AddComponent<MenuPanel>();
        panel.card = card;
        return panel;
    }

    /// <summary>The settings sheet, identical wherever it is opened from.</summary>
    public static MenuPanel BuildSettingsSheet(RectTransform parent)
    {
        RectTransform card;
        var panel = NewSheet(parent, "Settings", "НАСТРОЙКИ", SettingsCard, out card);
        var settings = panel.gameObject.AddComponent<SettingsPanel>();

        var rows = NewRect("Rows", card);
        Anchor(rows, new Vector2(0f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -140f), new Vector2(-CardPad * 2f, 0f));
        rows.anchorMax = new Vector2(1f, 1f);
        rows.sizeDelta = new Vector2(-CardPad * 2f, 0f);

        var layout = rows.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        var fitter = rows.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        settings.resolutionStepper = NewStepper(rows, "Resolution", "Разрешение");
        settings.windowModeStepper = NewStepper(rows, "WindowMode", "Режим окна");
        settings.qualityStepper    = NewStepper(rows, "Quality",    "Качество графики");
        settings.vsyncStepper      = NewStepper(rows, "VSync",      "Вертикальная синхронизация");

        Slider slider;
        TMP_Text readout;
        NewSliderRow(rows, "Volume", "Громкость", out slider, out readout);
        settings.volumeSlider = slider;
        settings.volumeReadout = readout;

        var notice = NewText("EditorNotice", card,
            "В редакторе разрешение и режим окна не применяются — только в собранной игре.",
            16f, MenuTheme.TextFaint);
        Anchor(notice.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(CardPad, 60f), new Vector2(560f, 24f));
        settings.editorNotice = notice.gameObject;

        var back = NewCompactButton(card, "SettingsBack", "НАЗАД", new Vector2(230f, 58f));
        Anchor((RectTransform)back.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-CardPad, 44f), new Vector2(230f, 58f));
        UnityEventTools.AddVoidPersistentListener(back.onClick, panel.Close);

        panel.firstSelected = settings.resolutionStepper;
        return panel;
    }

    // ========================================================================= sheet rows

    public static OptionStepper NewStepper(RectTransform parent, string id, string caption)
    {
        var row = NewRect("Row_" + id, parent);
        var element = row.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = SettingRow;
        element.flexibleHeight = 0f;

        var background = row.gameObject.AddComponent<Image>();
        background.sprite = Kit.roundRect;
        background.type = Image.Type.Sliced;
        background.pixelsPerUnitMultiplier = 3.2f;
        background.color = MenuTheme.RowIdle;

        var captionText = NewText("Caption", row, caption, 22f, MenuTheme.TextMuted);
        Anchor(captionText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(22f, 0f), new Vector2(430f, 36f));

        var stepper = row.gameObject.AddComponent<OptionStepper>();
        stepper.transition = Selectable.Transition.None;
        stepper.targetGraphic = background;
        stepper.rowBackground = background;
        stepper.caption = captionText;

        var value = NewText("Value", row, "--", 22f, MenuTheme.TextPrimary);
        Anchor(value.rectTransform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-56f, 0f), new Vector2(250f, 36f));
        value.alignment = TextAlignmentOptions.Center;
        stepper.valueLabel = value;

        stepper.leftChevron = NewChevron(row, "ChevronLeft", -1, stepper, new Vector2(-322f, 0f), true);
        stepper.rightChevron = NewChevron(row, "ChevronRight", 1, stepper, new Vector2(-22f, 0f), false);
        return stepper;
    }

    static Image NewChevron(RectTransform parent, string name, int direction, OptionStepper owner, Vector2 position, bool flip)
    {
        var hit = NewRect(name, parent);
        Anchor(hit, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), position, new Vector2(40f, 40f));

        var image = hit.gameObject.AddComponent<Image>();
        image.sprite = Kit.chevron;
        image.color = MenuTheme.TextDisabled;
        image.preserveAspect = true;
        // Mirrored rather than drawn twice: one sprite, two directions.
        if (flip) hit.localScale = new Vector3(-1f, 1f, 1f);

        var button = hit.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.targetGraphic = image;
        // Not a navigation stop: the stepper itself is the thing the player focuses.
        button.navigation = new Navigation { mode = Navigation.Mode.None };

        if (direction < 0) UnityEventTools.AddVoidPersistentListener(button.onClick, owner.StepBack);
        else UnityEventTools.AddVoidPersistentListener(button.onClick, owner.StepForward);

        return image;
    }

    public static void NewSliderRow(RectTransform parent, string id, string caption, out Slider slider, out TMP_Text readout)
    {
        var row = NewRect("Row_" + id, parent);
        var element = row.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = SettingRow;
        element.flexibleHeight = 0f;

        var captionText = NewText("Caption", row, caption, 22f, MenuTheme.TextMuted);
        Anchor(captionText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(22f, 0f), new Vector2(430f, 36f));

        var readoutText = NewText("Value", row, "80%", 22f, MenuTheme.TextPrimary);
        Anchor(readoutText.rectTransform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-22f, 0f), new Vector2(74f, 36f));
        readoutText.alignment = TextAlignmentOptions.Right;
        readout = readoutText;

        var sliderRect = NewRect("Slider", row);
        Anchor(sliderRect, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-108f, 0f), new Vector2(258f, 32f));

        var track = NewImage("Track", sliderRect, Kit.roundRect, MenuTheme.Field);
        track.type = Image.Type.Sliced;
        track.pixelsPerUnitMultiplier = 9f;
        Anchor(track.rectTransform, new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 6f));
        track.rectTransform.anchorMax = new Vector2(1f, 0.5f);
        track.rectTransform.sizeDelta = new Vector2(0f, 6f);

        var fillArea = NewRect("Fill Area", sliderRect);
        fillArea.anchorMin = new Vector2(0f, 0.5f);
        fillArea.anchorMax = new Vector2(1f, 0.5f);
        fillArea.offsetMin = new Vector2(11f, -3f);
        fillArea.offsetMax = new Vector2(-11f, 3f);

        var fill = NewImage("Fill", fillArea, Kit.roundRect, MenuTheme.Accent);
        fill.type = Image.Type.Sliced;
        fill.pixelsPerUnitMultiplier = 9f;
        Stretch(fill.rectTransform);
        fill.rectTransform.sizeDelta = Vector2.zero;

        var handleArea = NewRect("Handle Slide Area", sliderRect);
        handleArea.anchorMin = new Vector2(0f, 0f);
        handleArea.anchorMax = new Vector2(1f, 1f);
        handleArea.offsetMin = new Vector2(11f, 0f);
        handleArea.offsetMax = new Vector2(-11f, 0f);

        var handle = NewImage("Handle", handleArea, Kit.circle, MenuTheme.TextPrimary);
        handle.rectTransform.anchorMin = new Vector2(0f, 0.5f);
        handle.rectTransform.anchorMax = new Vector2(0f, 0.5f);
        handle.rectTransform.pivot = new Vector2(0.5f, 0.5f);
        handle.rectTransform.sizeDelta = new Vector2(20f, 20f);

        slider = sliderRect.gameObject.AddComponent<Slider>();
        slider.fillRect = fill.rectTransform;
        slider.handleRect = handle.rectTransform;
        slider.targetGraphic = handle;
        slider.transition = Selectable.Transition.ColorTint;
        slider.colors = new ColorBlock
        {
            normalColor = Color.white,
            highlightedColor = MenuTheme.Accent,
            pressedColor = MenuTheme.Accent,
            selectedColor = MenuTheme.Accent,
            disabledColor = MenuTheme.TextDisabled,
            colorMultiplier = 1f,
            fadeDuration = 0.08f,
        };
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = 0f;
        slider.maxValue = 1f;
        slider.wholeNumbers = false;
        slider.value = 0.8f;
    }

    // ============================================================================== fader

    public static ScreenFader BuildFader(RectTransform parent)
    {
        var curtain = NewImage("Fade", parent, null, Color.black);
        Stretch(curtain.rectTransform);
        curtain.raycastTarget = true;

        var group = curtain.gameObject.AddComponent<CanvasGroup>();
        // Stored transparent so the scene stays editable; the menu snaps it to black on boot.
        group.alpha = 0f;
        group.blocksRaycasts = false;
        group.interactable = false;

        return curtain.gameObject.AddComponent<ScreenFader>();
    }

    // ============================================================================ helpers

    public static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = UiLayer;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.localScale = Vector3.one;
        return rect;
    }

    public static Image NewImage(string name, Transform parent, Sprite sprite, Color color)
    {
        var rect = NewRect(name, parent);
        var image = rect.gameObject.AddComponent<Image>();
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = false;   // decoration must never eat a click
        return image;
    }

    public static TextMeshProUGUI NewText(string name, Transform parent, string content, float size, Color color)
    {
        var rect = NewRect(name, parent);
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = Kit.font;
        text.text = content;
        text.fontSize = size;
        text.color = color;
        text.alignment = TextAlignmentOptions.Left;
        text.raycastTarget = false;
        text.richText = true;
        return text;
    }

    public static TextMeshProUGUI Paragraph(RectTransform parent, string name, string content, float size, Color color)
    {
        // No LayoutElement and no fitter: TMP already reports its own preferred height, and
        // the parent VerticalLayoutGroup asks for it after it has settled the width.
        var text = NewText(name, parent, content, size, color);
        text.alignment = TextAlignmentOptions.TopLeft;
        text.lineSpacing = 8f;
        return text;
    }

    public static void SectionHead(RectTransform parent, string label)
    {
        // Bottom-aligned inside an oversized box: that is how a uniform layout group is
        // made to give a heading more air above it than below without per-child spacing.
        var text = NewText("Head_" + label, parent, label, 16f, MenuTheme.Accent);
        text.characterSpacing = 12f;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.BottomLeft;
        var element = text.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = 48f;
        element.flexibleHeight = 0f;
    }

    public static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    public static void Anchor(RectTransform rect, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size)
    {
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    public static Color WithAlpha(Color color, float alpha)
    {
        color.a = alpha;
        return color;
    }
}
