using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 2D plan view ("Xem 2D" toolbar button): the camera looks straight down at the plot (North up, orthographic) and
/// the placed 3D models are hidden. Each model is drawn as its rectangular footprint instead, coloured by category
/// (houses also get their name), so the general layout of the design is easy to read.
/// The models stay clickable: they can still be selected, dragged, rotated and deleted in 2D.
/// In 2D: scroll / the +/- buttons zoom, WASD or right/middle-drag move the plan.
/// Created automatically; no scene setup needed.
/// </summary>
[AddComponentMenu("Blueprint/Plan View")]
public class PlanView : MonoBehaviour
{
    public static PlanView Instance { get; private set; }

    /// <summary>
    /// True while the 2D plan is shown.
    /// </summary>
    public static bool Is2D => Instance != null && Instance.active;

    [Tooltip("Outline width in screen pixels.")]
    [SerializeField] private float outlinePixels = 2f;
    [Range(0f, 1f)]
    [SerializeField] private float fillAlpha = 0.35f;
    [Tooltip("Extra room (fraction) around the plot when the 2D view opens.")]
    [SerializeField] private float framePadding = 0.15f;

    private bool active;
    private Camera controller;
    private SpawnInModel spawner;

    private Material material;
    private Mesh mesh;
    private GameObject footprintObject;
    private readonly List<Vector3> vertices = new List<Vector3>();
    private readonly List<Color> colors = new List<Color>();
    private readonly List<int> triangles = new List<int>();
    private readonly Vector3[] footprint = new Vector3[4];

    private readonly Dictionary<DraggableModel, Renderer[]> hiddenModels = new Dictionary<DraggableModel, Renderer[]>();
    private readonly List<DraggableModel> stale = new List<DraggableModel>();

    private Canvas labelCanvas;
    private readonly List<WorldLabel> labels = new List<WorldLabel>();

    private Button toolbarButton;
    private TMP_Text buttonLabel;
    private TMP_Text buttonGlyph;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateIfMissing()
    {
        if (FindAnyObjectByType<PlanView>(FindObjectsInactive.Include) != null) return;
        if (FindAnyObjectByType<Camera>() == null) return; // Only in the designer scene
        new GameObject("PlanView").AddComponent<PlanView>();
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

    private IEnumerator Start()
    {
        // After the land panel has added its toolbar button, so this one can go right after it
        yield return null;
        toolbarButton = BuildToolbarButton(UIBuild.FindMainCanvas());
        WireButton(toolbarButton);
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (material != null) Destroy(material);
        if (mesh != null) Destroy(mesh);
        if (labelCanvas != null) Destroy(labelCanvas.gameObject);
    }

    // ------------------------------------------------------------------ switching

    public void Toggle() => SetActive(!active);

    public void SetActive(bool on)
    {
        if (on == active) return;
        if (controller == null) controller = FindAnyObjectByType<Camera>();
        if (controller == null) return;

        active = on;
        if (on)
        {
            FramePlot(out Vector3 focus, out float size);
            controller.SetPlanView(true, focus, size);
            EnsureVisuals();
            footprintObject.SetActive(true);
            UINotification.ShowInfo(NotificationTexts.PlanViewOn);
        }
        else
        {
            controller.SetPlanView(false, Vector3.zero, 0f);
            ShowAllModels();
            if (footprintObject != null) footprintObject.SetActive(false);
            foreach (WorldLabel label in labels) label.Hide();
            UINotification.ShowInfo(NotificationTexts.PlanViewOff);
        }
        UpdateButton();
    }

    /// <summary>
    /// Centre and zoom that fit the plot (or, without one, the placed models) on screen.
    /// </summary>
    private void FramePlot(out Vector3 focus, out float size)
    {
        bool any = false;
        Vector3 min = Vector3.zero, max = Vector3.zero;
        void Add(Vector3 p)
        {
            if (!any) { min = max = p; any = true; }
            else { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        }

        LandBoundary land = LandBoundary.Instance;
        if (land != null) foreach (Vector3 c in land.Corners) Add(c);
        Transform container = Container();
        if (container != null)
        {
            foreach (Transform child in container)
            {
                if (!child.gameObject.activeInHierarchy || !child.TryGetComponent(out DraggableModel model)) continue;
                model.GetFootprint(footprint);
                foreach (Vector3 p in footprint) Add(p);
            }
        }

        if (!any)
        {
            focus = land != null ? land.Center : Vector3.zero;
            size = 25f;
            return;
        }

        focus = new Vector3((min.x + max.x) * 0.5f, land != null ? land.Center.y : 0f, (min.z + max.z) * 0.5f);
        float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
        float halfDepth = (max.z - min.z) * 0.5f;
        float halfWidth = (max.x - min.x) * 0.5f / aspect;
        size = Mathf.Max(halfDepth, halfWidth, 5f) * (1f + framePadding);
    }

    private Transform Container()
    {
        if (spawner == null) spawner = FindAnyObjectByType<SpawnInModel>();
        return spawner != null ? spawner.ModelsContainer : null;
    }

    // ------------------------------------------------------------------ models

    private void LateUpdate()
    {
        SyncButtonGlyph();
        if (!active) return;

        // Escape hatch if something else turned the camera back to 3D
        if (controller == null || !controller.IsPlanView)
        {
            active = false;
            ShowAllModels();
            if (footprintObject != null) footprintObject.SetActive(false);
            foreach (WorldLabel label in labels) label.Hide();
            UpdateButton();
            return;
        }

        Transform container = Container();
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        if (container == null || cam == null) return;

        LandBoundary land = LandBoundary.Instance;
        float y = (land != null ? land.Center.y : 0f) + 0.12f;
        float width = Screen.height > 0 ? outlinePixels * 2f * cam.orthographicSize / Screen.height : 0.1f;
        Transform selected = ModelMovement.Instance != null ? ModelMovement.Instance.SelectedModel : null;

        vertices.Clear();
        colors.Clear();
        triangles.Clear();
        int labelCount = 0;

        foreach (Transform child in container)
        {
            if (!child.gameObject.activeInHierarchy || !child.TryGetComponent(out DraggableModel model)) continue;
            Hide(model);

            model.GetFootprint(footprint);
            for (int i = 0; i < 4; i++) footprint[i].y = y;

            PriceCatalogEntry entry = model.CatalogEntry;
            Color color = CategoryColor(entry != null ? entry.category : ModelCategory.Uncategorized);
            if (land != null && land.IsOutside(model)) color = UIPalette.Red600;
            bool isSelected = selected == model.transform;

            AddFill(UIPalette.WithAlpha(color, isSelected ? Mathf.Min(1f, fillAlpha + 0.25f) : fillAlpha));
            AddOutline(color, isSelected ? width * 2f : width);

            if (LandBoundary.IsHouse(entry))
            {
                if (labels.Count <= labelCount) labels.Add(new WorldLabel(LabelCanvas(), "_PlanLabel", UIPalette.WithAlpha(UIPalette.BrandBlack, 0.8f), UIPalette.White, 12f));
                labels[labelCount].SetText(ModelEstPrice.GetDisplayName(model, entry));
                labels[labelCount].Show(cam, (footprint[0] + footprint[2]) * 0.5f);
                labelCount++;
            }
        }
        for (int i = labelCount; i < labels.Count; i++) labels[i].Hide();

        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetColors(colors);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();

        // Forget deleted models
        stale.Clear();
        foreach (DraggableModel model in hiddenModels.Keys) if (model == null) stale.Add(model);
        foreach (DraggableModel model in stale) hiddenModels.Remove(model);
    }

    /// <summary>
    /// Stops drawing a model's meshes. forceRenderingOff keeps the renderers enabled, so their bounds (used for
    /// dragging and grounding) stay valid and the colliders still take clicks.
    /// </summary>
    private void Hide(DraggableModel model)
    {
        if (hiddenModels.ContainsKey(model)) return;
        List<Renderer> list = new List<Renderer>();
        foreach (Renderer r in model.GetComponentsInChildren<Renderer>(true))
        {
            if (r is LineRenderer || r is TrailRenderer || r.forceRenderingOff) continue;
            r.forceRenderingOff = true;
            list.Add(r);
        }
        hiddenModels.Add(model, list.ToArray());
    }

    private void ShowAllModels()
    {
        foreach (Renderer[] renderers in hiddenModels.Values)
        {
            foreach (Renderer r in renderers) if (r != null) r.forceRenderingOff = false;
        }
        hiddenModels.Clear();
    }

    private void AddFill(Color color)
    {
        int start = vertices.Count;
        for (int i = 0; i < 4; i++)
        {
            vertices.Add(footprint[i]);
            colors.Add(color);
        }
        triangles.Add(start); triangles.Add(start + 1); triangles.Add(start + 2);
        triangles.Add(start); triangles.Add(start + 2); triangles.Add(start + 3);
    }

    private void AddOutline(Color color, float width)
    {
        Vector3 lift = Vector3.up * 0.01f; // Above the fill
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = footprint[i] + lift, b = footprint[(i + 1) % 4] + lift;
            Vector3 dir = b - a;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) continue;
            dir.Normalize();
            Vector3 side = new Vector3(-dir.z, 0f, dir.x) * (width * 0.5f);
            Vector3 extend = dir * (width * 0.5f); // Close the corners
            a -= extend;
            b += extend;

            int start = vertices.Count;
            vertices.Add(a - side); vertices.Add(a + side); vertices.Add(b + side); vertices.Add(b - side);
            for (int k = 0; k < 4; k++) colors.Add(color);
            triangles.Add(start); triangles.Add(start + 1); triangles.Add(start + 2);
            triangles.Add(start); triangles.Add(start + 2); triangles.Add(start + 3);
        }
    }

    private static Color CategoryColor(ModelCategory category)
    {
        switch (category)
        {
            case ModelCategory.House: return UIPalette.BrandBlack;
            case ModelCategory.Plants: return UIPalette.BrandGreen;
            case ModelCategory.GardenFurniture: return UIPalette.Amber700;
            case ModelCategory.Decor: return UIPalette.Hex("#7c3aed");
            case ModelCategory.Lighting: return UIPalette.Hex("#ca8a04");
            case ModelCategory.FenceGate: return UIPalette.Hex("#78350f");
            case ModelCategory.PathWater: return UIPalette.BrandBlue;
            case ModelCategory.Pond: return UIPalette.Hex("#0891b2");
            default: return UIPalette.Neutral600;
        }
    }

    private void EnsureVisuals()
    {
        if (footprintObject != null) return;
        material = GizmoUtility.CreateLineMaterial(); // Vertex colours, transparency, no culling
        material.renderQueue = 3010;                  // Over the plot and the thổ cư
        mesh = new Mesh { name = "PlanFootprints", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        mesh.MarkDynamic();
        footprintObject = new GameObject("_PlanFootprints", typeof(MeshFilter), typeof(MeshRenderer));
        footprintObject.transform.SetParent(transform, false);
        footprintObject.GetComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = footprintObject.GetComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
    }

    private Canvas LabelCanvas()
    {
        if (labelCanvas == null) labelCanvas = UIBuild.OverlayCanvas("_PlanLabels", -9);
        return labelCanvas;
    }

    // ------------------------------------------------------------------ toolbar button

    /// <summary>
    /// The "Xem 2D" toolbar button (the toolbar child "PlanViewButton"). If the toolbar doesn't have it yet, a toolbar
    /// button is cloned into it, right after the "Thửa đất" button, and the toolbar is widened to fit.
    /// Also called by Tools > Suburbsim > Build Land Panel and Compass to build it into the scene in the editor.
    /// </summary>
    public static Button BuildToolbarButton(Canvas canvas)
    {
        RectTransform toolbar = canvas != null ? FindChild(canvas.transform, "Functions") : null;
        Transform row = toolbar != null ? toolbar.Find("Viewport/Content") : null;
        if (row == null) return null;

        Transform existing = row.Find(ButtonName);
        if (existing != null) return existing.GetComponent<Button>();

        ToolbarButtonState template = row.GetComponentInChildren<ToolbarButtonState>(true);
        if (template == null) return null;

        GameObject clone = Instantiate(template.gameObject, row);
        clone.name = ButtonName;
        Transform landButton = row.Find("LandButton");
        clone.transform.SetSiblingIndex(landButton != null ? landButton.GetSiblingIndex() + 1 : 0);

        Button button = clone.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent(); // Drop the template's action; WireButton adds Toggle

        TMP_Text label = clone.GetComponentInChildren<TMP_Text>(true);
        if (label != null) label.text = "Xem 2D";

        // Icon: "2D" / "3D" written in the icon's place
        Image icon = null;
        foreach (Image image in clone.GetComponentsInChildren<Image>(true))
        {
            if (image.gameObject != clone) { icon = image; break; }
        }
        if (icon != null)
        {
            icon.enabled = false;
            TextMeshProUGUI glyph = UIBuild.Text(icon.transform, GlyphName, "2D", 14f, UIPalette.Neutral700, UIBuild.Weight.Bold, TextAlignmentOptions.Center);
            UIBuild.Stretch(glyph.rectTransform, -6f, -6f, -2f, -2f);
        }

        clone.GetComponent<ToolbarButtonState>().Configure(ToolbarButtonState.Tool.PlanView, false, false, clone.GetComponent<Image>(), null, label);

        HorizontalLayoutGroup layout = row.GetComponent<HorizontalLayoutGroup>();
        float spacing = layout != null ? layout.spacing : 4f;
        float added = ((RectTransform)clone.transform).sizeDelta.x + spacing;
        toolbar.sizeDelta += new Vector2(added, 0f);
        RectTransform shadow = FindChild(canvas.transform, "_Functions Shadow");
        if (shadow != null) shadow.sizeDelta += new Vector2(added, 0f);
        return button;
    }

    private const string ButtonName = "PlanViewButton";
    private const string GlyphName = "Glyph";

    /// <summary>
    /// Connects the toolbar button (at runtime; the scene object carries no saved listener).
    /// </summary>
    private void WireButton(Button button)
    {
        if (button == null) return;
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(Toggle);

        foreach (TMP_Text text in button.GetComponentsInChildren<TMP_Text>(true))
        {
            if (text.name == GlyphName) buttonGlyph = text;
            else if (buttonLabel == null) buttonLabel = text;
        }
        UpdateButton();
    }

    private void UpdateButton()
    {
        if (buttonLabel != null) buttonLabel.text = active ? "Xem 3D" : "Xem 2D";
        if (buttonGlyph != null) buttonGlyph.text = active ? "3D" : "2D";
    }

    private void SyncButtonGlyph()
    {
        if (buttonGlyph != null && buttonLabel != null && buttonGlyph.color != buttonLabel.color) buttonGlyph.color = buttonLabel.color;
    }

    private static RectTransform FindChild(Transform root, string name)
    {
        foreach (RectTransform rect in root.GetComponentsInChildren<RectTransform>(true))
        {
            if (rect.name == name) return rect;
        }
        return null;
    }
}
