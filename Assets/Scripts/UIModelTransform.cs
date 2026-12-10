using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The position panel at the bottom of the screen while a model is selected: X / Z (metres, +X Đông, +Z Bắc),
/// Độ cao (height of the model's base above the ground: negative sinks it, e.g. a pond), Xoay (degrees) and Tỉ lệ
/// (1 = catalog size), with the model's compass direction and real size. Values follow the model while it is dragged;
/// typing a value and pressing Enter moves it (same rules as the web page's SetModels command, see ModelTransforms).
/// Same card style and place as the land panel; sits above it when both are open.
/// Created automatically after the first scene loads; no scene setup needed.
/// </summary>
[AddComponentMenu("UI/UI Model Transform")]
public class UIModelTransform : MonoBehaviour
{
    public static UIModelTransform Instance { get; private set; }

    [SerializeField] private Vector2 panelSize = new Vector2(700f, 132f);

    [Tooltip("Degrees per click of the ‹ › rotation buttons.")]
    [SerializeField] private float rotationStep = 15f;

    private enum Field { X, Z, Height, Rotation, Scale }

    private RectTransform panel;
    private Canvas canvas;
    private RectTransform catalogPanel;
    private RectTransform landPanel;
    private TextMeshProUGUI title;
    private TextMeshProUGUI summary;
    private TextMeshProUGUI lockBadge;
    private readonly TMP_InputField[] inputs = new TMP_InputField[5];
    private readonly string[] shown = new string[5];
    private Button rotateLeft;
    private Button rotateRight;

    private DraggableModel model;
    private Vector3 lastPosition;
    private Quaternion lastRotation;
    private Vector3 lastScale;
    private bool lastLocked;
    private bool lastLandOpen;
    private float lastCatalogWidth = -1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateIfMissing()
    {
        if (FindAnyObjectByType<UIModelTransform>(FindObjectsInactive.Include) == null)
        {
            new GameObject("UIModelTransform").AddComponent<UIModelTransform>();
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void Start()
    {
        canvas = UIBuild.FindMainCanvas();
        if (canvas == null)
        {
            Debug.LogWarning("[UIModelTransform] No UI Canvas found.");
            return;
        }
        Build(canvas);
        catalogPanel = FindChild(canvas.transform, "Item Catalog");
        landPanel = FindChild(canvas.transform, "Land Settings");
        panel.gameObject.SetActive(false);
    }

    private void LateUpdate()
    {
        if (panel == null) return;

        Transform selected = ModelMovement.Instance != null ? ModelMovement.Instance.SelectedModel : null;
        DraggableModel current = selected != null ? selected.GetComponent<DraggableModel>() : null;
        if (current != null && !current.gameObject.activeInHierarchy) current = null;

        if (current != model)
        {
            model = current;
            for (int i = 0; i < shown.Length; i++) shown[i] = null;
            lastLocked = !(model != null && model.isLocked); // Force the lock state to refresh
            if (model != null) Refresh(true);
        }

        bool visible = model != null;
        if (panel.gameObject.activeSelf != visible) panel.gameObject.SetActive(visible);
        if (!visible) return;

        Place();
        Transform t = model.transform;
        bool moved = t.position != lastPosition || t.rotation != lastRotation || t.localScale != lastScale;
        if (moved || model.isLocked != lastLocked) Refresh(false);
    }

    // ------------------------------------------------------------------ building

    private void Build(Canvas target)
    {
        UIKit kit = UIKit.Get();
        panel = UIBuild.Rect(target.transform, "Model Transform");

        Image shadow = UIBuild.Image(panel, "Shadow", kit != null ? kit.shadow16 : null, new Color(0f, 0f, 0f, 0.14f));
        UIBuild.Stretch(shadow.rectTransform, -24f, -24f, -18f, -30f);
        Image card = UIBuild.Image(panel, "Card", kit != null ? kit.round16 : null, UIPalette.White, true);
        UIBuild.Stretch(card.rectTransform);
        Image outline = UIBuild.Image(panel, "Outline", kit != null ? kit.outline16 : null, UIPalette.Neutral200);
        UIBuild.Stretch(outline.rectTransform);

        RectTransform content = UIBuild.Stretch(UIBuild.Rect(panel, "Content"), 20f, 20f, 14f, 16f);

        // Row 1: model name, direction and size, lock badge, close
        RectTransform header = UIBuild.Rect(content, "Header");
        UIBuild.Place(header, new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 28f));
        title = UIBuild.Text(header, "Title", "", 16f, UIPalette.BrandBlack, UIBuild.Weight.Bold, TextAlignmentOptions.MidlineLeft);
        UIBuild.Place(title.rectTransform, Vector2.zero, new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(220f, 0f));
        title.textWrappingMode = TextWrappingModes.NoWrap;
        title.overflowMode = TextOverflowModes.Ellipsis;

        summary = UIBuild.Text(header, "Summary", "", 13f, UIPalette.Neutral500, UIBuild.Weight.Regular, TextAlignmentOptions.MidlineLeft);
        UIBuild.Place(summary.rectTransform, Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), new Vector2(228f, 0f), new Vector2(-340f, 0f));
        summary.textWrappingMode = TextWrappingModes.NoWrap;
        summary.overflowMode = TextOverflowModes.Ellipsis;

        lockBadge = UIBuild.Text(header, "Lock", "Đã khóa", 12f, UIPalette.Amber700, UIBuild.Weight.Bold, TextAlignmentOptions.MidlineRight);
        UIBuild.Place(lockBadge.rectTransform, new Vector2(1f, 0f), Vector2.one, new Vector2(1f, 0.5f), new Vector2(-40f, 0f), new Vector2(80f, 0f));

        Button close = UIBuild.Button(header, "Close", kit != null ? kit.round8 : null, UIPalette.Neutral100, () =>
        {
            if (ModelMovement.Instance != null) ModelMovement.Instance.DeselectModel();
        });
        UIBuild.Place((RectTransform)close.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(28f, 28f));
        TextMeshProUGUI x = UIBuild.Text(close.transform, "Label", "×", 20f, UIPalette.Neutral600, UIBuild.Weight.Regular, TextAlignmentOptions.Center);
        UIBuild.Stretch(x.rectTransform, 0f, 0f, 0f, 2f);

        // Row 2: the values
        RectTransform row = UIBuild.Rect(content, "Fields");
        UIBuild.Place(row, new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f), new Vector2(0f, -40f), new Vector2(0f, 60f));

        inputs[(int)Field.X] = AddField(row, "X · Đông–Tây", "m", 0f, 104f, Field.X);
        inputs[(int)Field.Z] = AddField(row, "Z · Bắc–Nam", "m", 116f, 104f, Field.Z);
        inputs[(int)Field.Height] = AddField(row, "Độ cao so với nền", "m", 232f, 120f, Field.Height);

        RectTransform rotation = UIBuild.Rect(row, "Rotation");
        UIBuild.Place(rotation, Vector2.zero, new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(372f, 0f), new Vector2(172f, 0f));
        Label(rotation, "Xoay");
        rotateLeft = StepButton(rotation, "Turn Left", "‹", 0f, () => StepRotation(-1));
        inputs[(int)Field.Rotation] = UIBuild.NumberField(rotation, "Input", "°", value => OnEdited(Field.Rotation, value));
        UIBuild.Place((RectTransform)inputs[(int)Field.Rotation].transform, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(42f, 0f), new Vector2(88f, 36f));
        rotateRight = StepButton(rotation, "Turn Right", "›", 136f, () => StepRotation(1));

        inputs[(int)Field.Scale] = AddField(row, "Tỉ lệ", "×", 564f, 96f, Field.Scale);
    }

    private TMP_InputField AddField(RectTransform row, string label, string suffix, float x, float width, Field field)
    {
        RectTransform root = UIBuild.Rect(row, label);
        UIBuild.Place(root, Vector2.zero, new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(x, 0f), new Vector2(width, 0f));
        Label(root, label);
        TMP_InputField input = UIBuild.NumberField(root, "Input", suffix, value => OnEdited(field, value));
        UIBuild.Place((RectTransform)input.transform, Vector2.zero, new Vector2(1f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(0f, 36f));
        return input;
    }

    private static void Label(RectTransform parent, string text)
    {
        TextMeshProUGUI label = UIBuild.Text(parent, "Label", text, 12f, UIPalette.Neutral500, UIBuild.Weight.SemiBold);
        UIBuild.Place(label.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), Vector2.zero, new Vector2(0f, 18f));
        label.textWrappingMode = TextWrappingModes.NoWrap;
    }

    private static Button StepButton(RectTransform parent, string name, string glyph, float x, System.Action onClick)
    {
        UIKit kit = UIKit.Get();
        Button button = UIBuild.Button(parent, name, kit != null ? kit.round8 : null, UIPalette.Neutral100, onClick);
        UIBuild.Place((RectTransform)button.transform, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(x, 0f), new Vector2(36f, 36f));
        TextMeshProUGUI label = UIBuild.Text(button.transform, "Label", glyph, 22f, UIPalette.Neutral700, UIBuild.Weight.SemiBold, TextAlignmentOptions.Center);
        UIBuild.Stretch(label.rectTransform, 0f, 0f, 0f, 3f);
        return button;
    }

    /// <summary>
    /// Bottom of the screen right of the item catalog, like the land panel; above the land panel when it is open.
    /// </summary>
    private void Place()
    {
        RectTransform canvasRect = (RectTransform)canvas.transform;
        float catalogWidth = catalogPanel != null && catalogPanel.gameObject.activeInHierarchy &&
                             Mathf.Approximately(catalogPanel.anchorMin.x, 0f) ? catalogPanel.rect.width : 0f;
        bool landOpen = UILandBoundary.Instance != null && UILandBoundary.Instance.IsOpen;
        if (Mathf.Approximately(catalogWidth, lastCatalogWidth) && landOpen == lastLandOpen) return;
        lastCatalogWidth = catalogWidth;
        lastLandOpen = landOpen;

        float left = 24f + catalogWidth;
        float bottom = 24f;
        if (landOpen)
        {
            if (landPanel == null) landPanel = FindChild(canvas.transform, "Land Settings");
            bottom += (landPanel != null ? landPanel.rect.height : 196f) + 12f;
        }
        float width = Mathf.Clamp(canvasRect.rect.width - left - 24f, 560f, panelSize.x);
        UIBuild.Place(panel, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(left, bottom), new Vector2(width, panelSize.y));
    }

    // ------------------------------------------------------------------ values

    private void Refresh(bool all)
    {
        Transform t = model.transform;
        lastPosition = t.position;
        lastRotation = t.rotation;
        lastScale = t.localScale;

        ModelTransforms.State s = ModelTransforms.Read(model);
        title.text = s.name;
        summary.text = $"Hướng {CompassDirections.Name(s.huong)} {Mathf.RoundToInt(s.huong)}° · " +
                       $"{UIBuild.FormatNumber(s.width, 2)} × {UIBuild.FormatNumber(s.depth, 2)} m, cao {UIBuild.FormatNumber(s.height, 2)} m" +
                       (s.trongDat ? "" : " · Ngoài thửa đất");

        Show(Field.X, UIBuild.FormatNumber(s.x, 2));
        Show(Field.Z, UIBuild.FormatNumber(s.z, 2));
        Show(Field.Height, UIBuild.FormatNumber(s.y, 2));
        Show(Field.Rotation, UIBuild.FormatNumber(s.rotY, 1));
        Show(Field.Scale, UIBuild.FormatNumber(s.scale, 2));

        if (all || model.isLocked != lastLocked)
        {
            lastLocked = model.isLocked;
            lockBadge.gameObject.SetActive(model.isLocked);
            foreach (TMP_InputField input in inputs) input.interactable = !model.isLocked;
            rotateLeft.interactable = !model.isLocked;
            rotateRight.interactable = !model.isLocked;
        }
    }

    private void Show(Field field, string text)
    {
        TMP_InputField input = inputs[(int)field];
        if (input.isFocused || shown[(int)field] == text) return;
        shown[(int)field] = text;
        input.SetTextWithoutNotify(text);
    }

    private void OnEdited(Field field, string text)
    {
        if (model == null) return;
        shown[(int)field] = null; // Show the model's value again whatever happens
        if (string.IsNullOrWhiteSpace(text))
        {
            Refresh(false);
            return;
        }
        if (!UIBuild.TryParseNumber(text, out float value))
        {
            UINotification.ShowError(NotificationTexts.LandInvalidNumber);
            Refresh(false);
            return;
        }

        ModelTransforms.State s = ModelTransforms.Read(model);
        ModelTransforms.Change change = new ModelTransforms.Change();
        switch (field)
        {
            case Field.X: if (!Same(value, s.x, 0.005f)) change.x = value; break;
            case Field.Z: if (!Same(value, s.z, 0.005f)) change.z = value; break;
            case Field.Height: if (!Same(value, s.y, 0.005f)) change.y = value; break;
            case Field.Rotation: if (!Same(Mathf.Repeat(value, 360f), s.rotY, 0.05f)) change.rotY = value; break;
            case Field.Scale: if (!Same(value, s.scale, 0.005f)) change.scale = value; break;
        }
        Apply(change);
    }

    private void StepRotation(int direction)
    {
        if (model == null) return;
        float current = ModelTransforms.GetRotY(model);
        float snapped = Mathf.Round(current / rotationStep) * rotationStep;
        float next = Mathf.Approximately(snapped, current)
            ? snapped + direction * rotationStep
            : (direction > 0 ? Mathf.Ceil(current / rotationStep) : Mathf.Floor(current / rotationStep)) * rotationStep;
        Apply(new ModelTransforms.Change { rotY = next });
    }

    private void Apply(ModelTransforms.Change change)
    {
        if (change.HasTransform)
        {
            string error = ModelTransforms.Apply(model, change);
            if (error != null) UINotification.ShowError(ModelTransforms.Message(error, model));
        }
        Refresh(false);
    }

    private static bool Same(float a, float b, float tolerance) => Mathf.Abs(a - b) < tolerance;

    private static RectTransform FindChild(Transform root, string name)
    {
        foreach (RectTransform rect in root.GetComponentsInChildren<RectTransform>(true))
        {
            if (rect.name == name) return rect;
        }
        return null;
    }
}
