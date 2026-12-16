using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Layout of the floating toolbar ("Functions" on the Canvas), matching the web app's DesignToolbar: round icon-only
/// buttons (the name shows in a tooltip on hover), grouped with thin dividers:
///   1. view and land: Thửa đất, Xem 2D, Lưới tọa độ
///   2. transform and measure: Đổi kích cỡ, Đo khoảng cách, Đổi chiều
///   3. state and delete: Khóa model, Xóa model
/// The toolbar is laid out in the scene, in the editor (Tools > Suburbsim > Build Land Panel and Compass, or
/// Apply UI Theme); nothing changes it when Play starts. Layout() is safe to run again; the scripts that add a
/// toolbar button when the scene lacks it call it too.
/// </summary>
public static class UIToolbar
{
    public const float ButtonSize = 40f;
    public const float IconSize = 22f;
    public const float Padding = 8f;
    public const float Spacing = 6f;
    public const float DividerHeight = 24f;
    public const string DividerName = "_Divider";

    private const float ShadowGrow = 48f; // The shadow sprite's blur around the card (see the UI theme tool)

    /// <summary>
    /// Group of a toolbar button, from its name or its OnClick method: 0 view and land, 1 transform and measure,
    /// 2 state and delete, 3 other.
    /// </summary>
    public static int Group(Button button)
    {
        switch (button.name)
        {
            case "LandButton":
            case "PlanViewButton":
            case "GridModeButton":
                return 0;
        }
        switch (FirstMethod(button))
        {
            case "ToggleResizeMode":
            case "ToggleMeasureMode":
            case "ToggleRotateMode":
                return 1;
            case "ToggleSelectedModelLock":
            case "DeleteSelectedModel":
                return 2;
            default:
                return 3;
        }
    }

    /// <summary>
    /// Lays out the toolbar: round icon-only buttons, group dividers, card and shadow sized to fit.
    /// onCreated is told about each object created (the editor tool registers them for Undo).
    /// </summary>
    public static void Layout(RectTransform functions, Action<GameObject> onCreated = null)
    {
        Transform content = functions != null ? functions.Find("Viewport/Content") : null;
        if (content == null) return;

        UIKit kit = UIKit.Get();

        HorizontalLayoutGroup row = content.GetComponent<HorizontalLayoutGroup>();
        if (row != null)
        {
            row.padding = new RectOffset((int)Padding, (int)Padding, (int)Padding, (int)Padding);
            row.spacing = Spacing;
            row.childAlignment = TextAnchor.MiddleCenter;
        }

        // Buttons in order; dividers are reused (spare ones hidden) instead of destroyed
        List<Button> buttons = new List<Button>();
        List<GameObject> dividers = new List<GameObject>();
        foreach (Transform child in content)
        {
            if (child.name == DividerName) dividers.Add(child.gameObject);
            else if (child.TryGetComponent(out Button button)) buttons.Add(button);
        }

        int usedDividers = 0;
        int lastGroup = -1;
        float width = Padding * 2f;
        int items = 0;
        foreach (Button button in buttons)
        {
            if (!button.gameObject.activeSelf) continue;

            int group = Group(button);
            if (lastGroup >= 0 && group != lastGroup)
            {
                GameObject divider = usedDividers < dividers.Count ? dividers[usedDividers] : CreateDivider(content, onCreated);
                usedDividers++;
                divider.SetActive(true);
                divider.transform.SetSiblingIndex(button.transform.GetSiblingIndex());
                ((RectTransform)divider.transform).sizeDelta = new Vector2(1f, DividerHeight);
                width += 1f;
                items++;
            }
            lastGroup = group;

            StyleButton(button, kit);
            width += ButtonSize;
            items++;
        }
        for (int i = usedDividers; i < dividers.Count; i++) dividers[i].SetActive(false);

        width += Mathf.Max(0, items - 1) * Spacing;
        float height = ButtonSize + Padding * 2f;
        functions.sizeDelta = new Vector2(width, height);

        Transform shadow = functions.parent != null ? functions.parent.Find("_" + functions.name + " Shadow") : null;
        if (shadow != null) ((RectTransform)shadow).sizeDelta = new Vector2(width + ShadowGrow, height + ShadowGrow);
    }

    /// <summary>
    /// Round icon-only button: circle background, centred icon (or "2D" / "3D" glyph), the name kept on the hidden
    /// label for the tooltip.
    /// </summary>
    private static void StyleButton(Button button, UIKit kit)
    {
        RectTransform rect = (RectTransform)button.transform;
        rect.sizeDelta = new Vector2(ButtonSize, ButtonSize);

        Image background = button.targetGraphic as Image;
        if (background == null) background = button.GetComponent<Image>();
        if (background != null && kit != null && kit.circle != null && background.sprite != kit.circle)
        {
            background.sprite = kit.circle;
            background.type = Image.Type.Simple;
        }

        foreach (Image image in button.GetComponentsInChildren<Image>(true))
        {
            if (image == background || image.name.StartsWith("_")) continue;
            RectTransform icon = image.rectTransform;
            icon.anchorMin = icon.anchorMax = icon.pivot = new Vector2(0.5f, 0.5f);
            icon.anchoredPosition = Vector2.zero;
            icon.sizeDelta = new Vector2(IconSize, IconSize);
            break;
        }

        foreach (TMP_Text text in button.GetComponentsInChildren<TMP_Text>(true))
        {
            if (text.name == ToolbarButtonState.GlyphName)
            {
                text.fontSize = 12f;
                continue;
            }
            if (text.enabled) text.enabled = false; // The name shows in the tooltip instead
        }
    }

    private static GameObject CreateDivider(Transform content, Action<GameObject> onCreated)
    {
        GameObject divider = new GameObject(DividerName, typeof(RectTransform));
        divider.layer = 5; // UI
        divider.transform.SetParent(content, false);
        Image image = divider.AddComponent<Image>();
        image.color = UIPalette.Neutral200;
        image.raycastTarget = false;
        onCreated?.Invoke(divider);
        return divider;
    }

    private static string FirstMethod(Button button)
    {
        for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
        {
            string method = button.onClick.GetPersistentMethodName(i);
            if (!string.IsNullOrEmpty(method)) return method;
        }
        return "";
    }

    /// <summary>
    /// The toolbar card ("Functions") under root, or null.
    /// </summary>
    public static RectTransform FindFunctions(Transform root)
    {
        foreach (RectTransform rect in root.GetComponentsInChildren<RectTransform>(true))
        {
            if (rect.name == "Functions") return rect;
        }
        return null;
    }
}

/// <summary>
/// The tooltip shown under a toolbar button on hover: black rounded label with white text, like the web app's
/// navbar tooltips. One shared label on its own overlay canvas (above the app's panels), so the toolbar's mask
/// doesn't clip it and it never takes clicks.
/// </summary>
public static class UITooltip
{
    private const float Gap = 8f;
    private const float ScreenMargin = 8f;

    private static Canvas canvas;
    private static RectTransform root;
    private static TextMeshProUGUI text;
    private static object owner;

    /// <summary>
    /// Shows the tooltip centred under target.
    /// </summary>
    public static void Show(object who, RectTransform target, string value)
    {
        if (target == null || string.IsNullOrEmpty(value)) return;
        Ensure();
        owner = who;
        text.text = value;
        root.gameObject.SetActive(true);
        LayoutRebuilder.ForceRebuildLayoutImmediate(root);

        // Bottom centre of the target, in screen pixels
        Canvas targetCanvas = target.GetComponentInParent<Canvas>();
        UnityEngine.Camera cam = targetCanvas != null && targetCanvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? targetCanvas.rootCanvas.worldCamera : null;
        Vector3[] corners = new Vector3[4];
        target.GetWorldCorners(corners);
        Vector2 bottomLeft = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
        Vector2 bottomRight = RectTransformUtility.WorldToScreenPoint(cam, corners[3]);

        float scale = canvas.transform.lossyScale.x > 0f ? canvas.transform.lossyScale.x : 1f;
        float x = (bottomLeft.x + bottomRight.x) * 0.5f / scale;
        float y = bottomLeft.y / scale - Gap;

        // Keep it on screen
        float half = root.rect.width * 0.5f;
        float screenWidth = Screen.width / scale;
        x = Mathf.Clamp(x, half + ScreenMargin, Mathf.Max(half + ScreenMargin, screenWidth - half - ScreenMargin));
        root.anchoredPosition = new Vector2(x, y);
    }

    /// <summary>
    /// Updates the text while who's tooltip is showing (e.g. "Xem 2D" becomes "Xem 3D" after a click).
    /// </summary>
    public static void SetText(object who, string value)
    {
        if (owner != who || text == null || text.text == value) return;
        text.text = value;
        LayoutRebuilder.ForceRebuildLayoutImmediate(root);
    }

    /// <summary>
    /// Hides the tooltip if who is showing it.
    /// </summary>
    public static void Hide(object who)
    {
        if (owner != who) return;
        owner = null;
        if (root != null) root.gameObject.SetActive(false);
    }

    private static void Ensure()
    {
        if (root != null) return;

        canvas = UIBuild.OverlayCanvas("_Tooltips", 100);
        UnityEngine.Object.DontDestroyOnLoad(canvas.gameObject);
        CanvasGroup group = canvas.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;

        root = UIBuild.Rect(canvas.transform, "Tooltip");
        root.anchorMin = root.anchorMax = Vector2.zero;
        root.pivot = new Vector2(0.5f, 1f);

        HorizontalLayoutGroup layout = root.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 6, 6);
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        ContentSizeFitter fitter = root.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // Shadow and background on children that layout ignores (an Image on the layout object would report its
        // sprite size as the preferred size)
        UIKit kit = UIKit.Get();
        Image shadow = UIBuild.Image(root, "Shadow", kit != null ? kit.shadow16 : null, new Color(0f, 0f, 0f, 0.18f));
        shadow.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        UIBuild.Stretch(shadow.rectTransform, -14f, -14f, -10f, -18f);
        Image background = UIBuild.Image(root, "Background", kit != null ? kit.round8 : null, UIPalette.BrandBlack);
        background.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        UIBuild.Stretch(background.rectTransform);

        text = UIBuild.Text(root, "Text", "", 12f, UIPalette.White, UIBuild.Weight.SemiBold, TextAlignmentOptions.Center);
        text.textWrappingMode = TextWrappingModes.NoWrap;
        root.gameObject.SetActive(false);
    }
}
