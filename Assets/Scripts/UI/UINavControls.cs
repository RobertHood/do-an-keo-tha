using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// On-screen camera controls on the right edge of the screen, and a short "how to move around" tutorial.
/// - Zoom in / out buttons (click = one scroll notch, hold = keep zooming)
/// - Up / down buttons (hold to fly up or down, same as Space/E and Q/C)
/// - "?" button that opens the tutorial again
/// The tutorial (5 small cards) opens by itself on the first visit and is remembered after it is closed.
/// Built at runtime when Play starts; no scene setup needed.
/// </summary>
[AddComponentMenu("UI/UI Nav Controls")]
public class UINavControls : MonoBehaviour
{
    private const string TutorialSeenPref = "suburbsim.tutorial.navigation";

    [SerializeField] private float rightMargin = 24f;
    [SerializeField] private bool showTutorialOnFirstVisit = true;
    [SerializeField] private float tutorialDelay = 0.8f;

    private struct Page
    {
        public string title;
        public string[] keys; // "~text" = plain text between key chips
        public string body;
    }

    private static readonly Page[] Pages =
    {
        new Page
        {
            title = "Nhìn xung quanh",
            keys = new[] { "Chuột phải", "~giữ và kéo" },
            body = "Giữ <b>chuột phải</b> rồi kéo để xoay góc nhìn. Nhả chuột để dừng."
        },
        new Page
        {
            title = "Đi tới, lùi và sang ngang",
            keys = new[] { "W", "A", "S", "D", "~hoặc phím mũi tên" },
            body = "Dùng <b>W A S D</b> hoặc các <b>phím mũi tên</b> để đi tới, lùi, sang trái và sang phải theo hướng đang nhìn."
        },
        new Page
        {
            title = "Bay lên và hạ xuống",
            keys = new[] { "Space", "E", "~bay lên", "Q", "C", "~hạ xuống" },
            body = "<b>Space</b> hoặc <b>E</b> để bay lên, <b>Q</b> hoặc <b>C</b> để hạ xuống. Cũng có thể giữ nút mũi tên lên / xuống ở cạnh phải màn hình."
        },
        new Page
        {
            title = "Phóng to và thu nhỏ",
            keys = new[] { "Cuộn chuột", "~phóng to, thu nhỏ", "Chuột giữa", "~dời khung nhìn" },
            body = "<b>Cuộn chuột</b> hoặc bấm nút <b>+</b> / <b>–</b> ở cạnh phải để phóng to, thu nhỏ. Giữ <b>chuột giữa</b> và kéo để dời khung nhìn."
        },
        new Page
        {
            title = "Đi nhanh hoặc chậm",
            keys = new[] { "Shift", "~nhanh", "Ctrl", "~chậm" },
            body = "Giữ <b>Shift</b> để di chuyển nhanh hơn, giữ <b>Ctrl</b> để di chuyển chậm và chính xác. Bấm nút <b>?</b> bất cứ lúc nào để xem lại hướng dẫn."
        },
    };

    private Camera cameraController;
    private RectTransform controlsRoot;
    private RectTransform tooltip;
    private TextMeshProUGUI tooltipText;

    private RectTransform card;
    private CanvasGroup cardGroup;
    private TextMeshProUGUI stepText;
    private TextMeshProUGUI titleText;
    private TextMeshProUGUI bodyText;
    private RectTransform keysRow;
    private TextMeshProUGUI nextLabel;
    private readonly List<Image> dots = new List<Image>();
    private int page;
    private float cardTargetAlpha;
    private RectTransform toolbar;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateIfMissing()
    {
        if (FindAnyObjectByType<UINavControls>(FindObjectsInactive.Include) != null) return;
        if (FindAnyObjectByType<Camera>() == null) return; // Only in the designer scene
        new GameObject("UINavControls").AddComponent<UINavControls>();
    }

    private void Start()
    {
        cameraController = FindAnyObjectByType<Camera>();
        Canvas canvas = UIBuild.FindMainCanvas();
        if (canvas == null)
        {
            Debug.LogWarning("[UINavControls] No UI Canvas found.");
            return;
        }

        toolbar = FindDeep(canvas.transform, "Functions") as RectTransform;
        BuildControls(canvas.transform);
        BuildTutorial(canvas.transform);

        if (showTutorialOnFirstVisit && PlayerPrefs.GetInt(TutorialSeenPref, 0) == 0)
        {
            Invoke(nameof(OpenTutorial), tutorialDelay);
        }
    }

    private void OnDestroy()
    {
        if (controlsRoot != null) Destroy(controlsRoot.gameObject);
        if (card != null) Destroy(card.gameObject);
    }

    private void Update()
    {
        if (cardGroup == null) return;

        cardGroup.alpha = Mathf.MoveTowards(cardGroup.alpha, cardTargetAlpha, Time.unscaledDeltaTime / 0.15f);
        if (cardTargetAlpha <= 0f && cardGroup.alpha <= 0f && card.gameObject.activeSelf) card.gameObject.SetActive(false);

        // Stay centered under the 3D view: follow the toolbar, which moves aside for the catalog
        if (toolbar != null && card.gameObject.activeSelf)
        {
            card.anchoredPosition = new Vector2(toolbar.anchoredPosition.x, card.anchoredPosition.y);
        }
    }

    // ------------------------------------------------------------------ controls

    private void BuildControls(Transform parent)
    {
        UIKit kit = UIKit.Get();
        const float width = 52f;
        const float button = 44f;
        const float gap = 2f;
        const float dividerSpace = 11f;
        float height = 4f + button * 5f + gap * 3f + dividerSpace * 2f + 4f;

        controlsRoot = UIBuild.Rect(parent, "Nav Controls");
        UIBuild.Place(controlsRoot, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                      new Vector2(-rightMargin, 0f), new Vector2(width, height));

        Image shadow = UIBuild.Image(controlsRoot, "_Shadow", kit != null ? kit.round16 : null, new Color(0f, 0f, 0f, 0.10f));
        UIBuild.Stretch(shadow.rectTransform, -2f, -2f, 0f, -4f);
        Image background = UIBuild.Image(controlsRoot, "_Background", kit != null ? kit.round16 : null, UIPalette.White, true);
        UIBuild.Stretch(background.rectTransform);
        Image outline = UIBuild.Image(controlsRoot, "_Outline", kit != null ? kit.outline16 : null, UIPalette.Neutral200);
        UIBuild.Stretch(outline.rectTransform);

        float y = -4f;
        NavButton zoomIn = AddButton("Zoom In", ref y, button, "Phóng to (cuộn chuột lên)");
        AddPlus(zoomIn.transform, true);
        zoomIn.onPress = () => Zoom(1f);
        zoomIn.onHold = dt => Zoom(dt * 8f);
        zoomIn.holdDelay = 0.35f;
        y -= gap;

        NavButton zoomOut = AddButton("Zoom Out", ref y, button, "Thu nhỏ (cuộn chuột xuống)");
        AddPlus(zoomOut.transform, false);
        zoomOut.onPress = () => Zoom(-1f);
        zoomOut.onHold = dt => Zoom(-dt * 8f);
        zoomOut.holdDelay = 0.35f;

        AddDivider(ref y, dividerSpace);

        NavButton up = AddButton("Move Up", ref y, button, "Bay lên (Space / E)");
        AddChevron(up.transform, true);
        up.onHold = dt => Vertical(1f);
        y -= gap;

        NavButton down = AddButton("Move Down", ref y, button, "Hạ xuống (Q / C)");
        AddChevron(down.transform, false);
        down.onHold = dt => Vertical(-1f);

        AddDivider(ref y, dividerSpace);

        NavButton help = AddButton("Help", ref y, button, "Hướng dẫn di chuyển");
        TextMeshProUGUI mark = UIBuild.Text(help.transform, "Icon", "?", 19f, UIPalette.Neutral700, UIBuild.Weight.Bold, TextAlignmentOptions.Center);
        UIBuild.Stretch(mark.rectTransform);
        help.onPress = OpenTutorial;

        BuildTooltip(kit);
    }

    private NavButton AddButton(string name, ref float y, float size, string hint)
    {
        UIKit kit = UIKit.Get();
        Image image = UIBuild.Image(controlsRoot, name, kit != null ? kit.round12 : null, UIPalette.Clear, true);
        UIBuild.Place(image.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                      new Vector2(0f, y), new Vector2(size, size));
        y -= size;

        NavButton nav = image.gameObject.AddComponent<NavButton>();
        nav.background = image;
        nav.hint = hint;
        nav.owner = this;
        return nav;
    }

    private void AddDivider(ref float y, float space)
    {
        Image line = UIBuild.Image(controlsRoot, "_Divider", null, UIPalette.Neutral200);
        UIBuild.Place(line.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f),
                      new Vector2(0f, y - space * 0.5f), new Vector2(28f, 1f));
        y -= space;
    }

    private static void AddPlus(Transform parent, bool vertical)
    {
        Image h = UIBuild.Image(parent, "Bar", null, UIPalette.Neutral700);
        UIBuild.Place(h.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(14f, 2.5f));
        if (!vertical) return;
        Image v = UIBuild.Image(parent, "Bar", null, UIPalette.Neutral700);
        UIBuild.Place(v.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(2.5f, 14f));
    }

    /// <summary>
    /// Chevron drawn from two bars (a font glyph has side bearings and a baseline, so it never sits centered).
    /// </summary>
    private static void AddChevron(Transform parent, bool up)
    {
        const float length = 9.5f;
        const float thickness = 2.5f;
        const float half = 3.1f; // Horizontal distance of each bar's center from the middle

        RectTransform icon = UIBuild.Rect(parent, "Icon");
        UIBuild.Place(icon, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(16f, 16f));
        for (int side = -1; side <= 1; side += 2)
        {
            Image bar = UIBuild.Image(icon, "Bar", null, UIPalette.Neutral700);
            UIBuild.Place(bar.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                          new Vector2(side * half, 0f), new Vector2(length, thickness));
            // Up: "/" on the left, "\" on the right; down is the mirror image
            float angle = (up ? 45f : -45f) * -side;
            bar.rectTransform.localEulerAngles = new Vector3(0f, 0f, angle);
        }
    }

    private void Zoom(float notches)
    {
        if (cameraController != null) cameraController.ZoomBy(notches);
    }

    private void Vertical(float direction)
    {
        if (cameraController != null) cameraController.MoveVertical(direction);
    }

    private void BuildTooltip(UIKit kit)
    {
        tooltip = UIBuild.Rect(controlsRoot, "Tooltip");
        tooltip.anchorMin = tooltip.anchorMax = new Vector2(0f, 1f);
        tooltip.pivot = new Vector2(1f, 0.5f);

        HorizontalLayoutGroup layout = tooltip.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 5, 5);
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        ContentSizeFitter fitter = tooltip.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        Image pill = UIBuild.Image(tooltip, "Background", kit != null ? kit.round8 : null, UIPalette.WithAlpha(UIPalette.BrandBlack, 0.88f));
        pill.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        UIBuild.Stretch(pill.rectTransform);

        tooltipText = UIBuild.Text(tooltip, "Text", "", 12f, UIPalette.White, UIBuild.Weight.SemiBold, TextAlignmentOptions.Center);
        tooltip.gameObject.SetActive(false);
    }

    internal void ShowTooltip(RectTransform button, string text)
    {
        if (tooltip == null || string.IsNullOrEmpty(text)) return;
        tooltipText.text = text;
        tooltip.anchoredPosition = new Vector2(-10f, button.anchoredPosition.y - button.rect.height * 0.5f);
        tooltip.gameObject.SetActive(true);
    }

    internal void HideTooltip()
    {
        if (tooltip != null) tooltip.gameObject.SetActive(false);
    }

    // ------------------------------------------------------------------ tutorial

    private void BuildTutorial(Transform parent)
    {
        UIKit kit = UIKit.Get();
        const float width = 460f;
        const float height = 214f;
        const float pad = 22f;

        card = UIBuild.Rect(parent, "Navigation Tutorial");
        UIBuild.Place(card, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 28f), new Vector2(width, height));
        cardGroup = card.gameObject.AddComponent<CanvasGroup>();

        Image shadow = UIBuild.Image(card, "_Shadow", kit != null ? kit.round16 : null, new Color(0f, 0f, 0f, 0.12f));
        UIBuild.Stretch(shadow.rectTransform, -3f, -3f, -1f, -6f);
        Image background = UIBuild.Image(card, "_Background", kit != null ? kit.round16 : null, UIPalette.White, true);
        UIBuild.Stretch(background.rectTransform);
        Image outline = UIBuild.Image(card, "_Outline", kit != null ? kit.outline16 : null, UIPalette.Neutral200);
        UIBuild.Stretch(outline.rectTransform);

        stepText = UIBuild.Text(card, "Step", "", 12f, UIPalette.BrandGreen, UIBuild.Weight.SemiBold, TextAlignmentOptions.MidlineLeft);
        UIBuild.Place(stepText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(pad, -18f), new Vector2(-pad * 2f - 30f, 16f));

        Button close = UIBuild.Button(card, "Close", kit != null ? kit.round8 : null, UIPalette.Clear, CloseTutorial);
        UIBuild.Place((RectTransform)close.transform, Vector2.one, Vector2.one, Vector2.one, new Vector2(-12f, -12f), new Vector2(28f, 28f));
        for (int i = 0; i < 2; i++)
        {
            Image bar = UIBuild.Image(close.transform, "Bar", null, UIPalette.Neutral500);
            UIBuild.Place(bar.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(13f, 2f));
            bar.rectTransform.localEulerAngles = new Vector3(0f, 0f, i == 0 ? 45f : -45f);
        }

        titleText = UIBuild.Text(card, "Title", "", 18f, UIPalette.BrandBlack, UIBuild.Weight.Bold, TextAlignmentOptions.MidlineLeft);
        UIBuild.Place(titleText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(pad, -38f), new Vector2(-pad * 2f, 26f));

        keysRow = UIBuild.Rect(card, "Keys");
        UIBuild.Place(keysRow, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(pad, -70f), new Vector2(-pad * 2f, 28f));
        HorizontalLayoutGroup row = keysRow.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 6f;
        row.childAlignment = TextAnchor.MiddleLeft;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = false;
        row.childForceExpandHeight = false;

        bodyText = UIBuild.Text(card, "Body", "", 14f, UIPalette.Neutral600, UIBuild.Weight.Regular, TextAlignmentOptions.TopLeft);
        bodyText.textWrappingMode = TextWrappingModes.Normal;
        bodyText.lineSpacing = 4f;
        UIBuild.Place(bodyText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(pad, -110f), new Vector2(-pad * 2f, 48f));

        // Bottom row: page dots on the left, Skip / Next on the right
        RectTransform dotsRow = UIBuild.Rect(card, "Dots");
        UIBuild.Place(dotsRow, Vector2.zero, Vector2.zero, new Vector2(0f, 0.5f), new Vector2(pad, 34f), new Vector2(120f, 8f));
        for (int i = 0; i < Pages.Length; i++)
        {
            Image dot = UIBuild.Image(dotsRow, "Dot " + i, kit != null ? kit.circle : null, UIPalette.Neutral300);
            UIBuild.Place(dot.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(i * 14f, 0f), new Vector2(7f, 7f));
            dots.Add(dot);
        }

        Button next = UIBuild.Button(card, "Next", kit != null ? kit.round8 : null, UIPalette.BrandGreen, NextPage);
        UIBuild.Place((RectTransform)next.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0.5f), new Vector2(-pad + 4f, 34f), new Vector2(104f, 36f));
        nextLabel = UIBuild.Text(next.transform, "Label", "Tiếp", 14f, UIPalette.White, UIBuild.Weight.SemiBold, TextAlignmentOptions.Center);
        UIBuild.Stretch(nextLabel.rectTransform);

        Button skip = UIBuild.Button(card, "Skip", kit != null ? kit.round8 : null, UIPalette.Clear, CloseTutorial);
        UIBuild.Place((RectTransform)skip.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0.5f), new Vector2(-pad - 108f, 34f), new Vector2(80f, 36f));
        TextMeshProUGUI skipLabel = UIBuild.Text(skip.transform, "Label", "Bỏ qua", 14f, UIPalette.Neutral500, UIBuild.Weight.SemiBold, TextAlignmentOptions.Center);
        UIBuild.Stretch(skipLabel.rectTransform);

        cardGroup.alpha = 0f;
        card.gameObject.SetActive(false);
    }

    /// <summary>
    /// Opens the tutorial at the first card. (Can be connected to a UI Button OnClick.)
    /// </summary>
    public void OpenTutorial()
    {
        if (card == null) return;
        ShowPage(0);
        card.gameObject.SetActive(true);
        card.SetAsLastSibling();
        cardTargetAlpha = 1f;
    }

    public void CloseTutorial()
    {
        cardTargetAlpha = 0f;
        PlayerPrefs.SetInt(TutorialSeenPref, 1);
        PlayerPrefs.Save();
    }

    private void NextPage()
    {
        if (page >= Pages.Length - 1) CloseTutorial();
        else ShowPage(page + 1);
    }

    private void ShowPage(int index)
    {
        page = Mathf.Clamp(index, 0, Pages.Length - 1);
        Page p = Pages[page];

        stepText.text = $"HƯỚNG DẪN DI CHUYỂN · {page + 1}/{Pages.Length}";
        titleText.text = p.title;
        bodyText.text = p.body;
        nextLabel.text = page == Pages.Length - 1 ? "Bắt đầu" : "Tiếp";

        for (int i = 0; i < dots.Count; i++)
        {
            dots[i].color = i == page ? UIPalette.BrandGreen : UIPalette.Neutral300;
        }

        for (int i = keysRow.childCount - 1; i >= 0; i--) Destroy(keysRow.GetChild(i).gameObject);
        foreach (string key in p.keys)
        {
            if (key.StartsWith("~")) AddKeyText(key.Substring(1));
            else AddKeyChip(key);
        }
    }

    private void AddKeyChip(string key)
    {
        UIKit kit = UIKit.Get();
        RectTransform chip = UIBuild.Rect(keysRow, "Key " + key);
        HorizontalLayoutGroup layout = chip.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(9, 9, 4, 5);
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        Image background = UIBuild.Image(chip, "Background", kit != null ? kit.round8 : null, UIPalette.Neutral100);
        background.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        UIBuild.Stretch(background.rectTransform);
        Image outline = UIBuild.Image(chip, "Outline", kit != null ? kit.outline12 : null, UIPalette.Neutral300);
        outline.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        UIBuild.Stretch(outline.rectTransform);

        UIBuild.Text(chip, "Text", key, 13f, UIPalette.BrandBlack, UIBuild.Weight.SemiBold, TextAlignmentOptions.Center);
    }

    private void AddKeyText(string text)
    {
        TextMeshProUGUI label = UIBuild.Text(keysRow, "Label", text, 12f, UIPalette.Neutral500, UIBuild.Weight.Regular, TextAlignmentOptions.MidlineLeft);
        label.margin = new Vector4(0f, 0f, 6f, 0f);
    }

    private static Transform FindDeep(Transform root, string name)
    {
        foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == name) return child;
        }
        return null;
    }
}

/// <summary>
/// A button on the nav controls: hover / pressed colors, a tooltip, one action on press and one every frame
/// while held (after holdDelay).
/// </summary>
public class NavButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
{
    public Image background;
    public string hint;
    public UINavControls owner;
    public Action onPress;
    public Action<float> onHold;
    public float holdDelay;

    private bool pressed;
    private bool hovered;
    private float pressedAt;

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left) return;
        pressed = true;
        pressedAt = Time.unscaledTime;
        onPress?.Invoke();
        Restyle();
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        pressed = false;
        Restyle();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        hovered = true;
        Restyle();
        if (owner != null) owner.ShowTooltip((RectTransform)transform, hint);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        hovered = false;
        Restyle();
        if (owner != null) owner.HideTooltip();
    }

    private void OnDisable()
    {
        pressed = false;
        hovered = false;
        Restyle();
    }

    private void Update()
    {
        if (pressed && onHold != null && Time.unscaledTime - pressedAt >= holdDelay)
        {
            onHold(Time.unscaledDeltaTime);
        }
    }

    private void Restyle()
    {
        if (background == null) return;
        background.color = pressed ? UIPalette.Neutral150 : hovered ? UIPalette.Neutral100 : UIPalette.Clear;
    }
}
