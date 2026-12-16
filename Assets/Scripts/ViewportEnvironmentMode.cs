using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Grid mode ("Lưới tọa độ" toolbar button): swaps the 3D environment for a plain, Blender-style workspace.
/// - Grey solid background instead of the sky, fog of the same grey.
/// - The ground's look, the grass and the mountain ring are hidden; a flat grid is drawn on the ground instead:
///   thin lines every 1 m, stronger ones every 5 m, and the two horizontal axes through the origin
///   (X / East-West red, Z / North-South green). No vertical axis.
/// - Only what is drawn changes: the ground keeps its collider, so placing, dragging, measuring, the plot tools and
///   the 2D view all work as before. The models, the plot outline and the labels stay visible.
/// Clicking the button again restores the camera background, fog, ground, grass and mountains.
/// Created automatically; no scene setup needed.
/// </summary>
[AddComponentMenu("Blueprint/Viewport Environment Mode")]
public class ViewportEnvironmentMode : MonoBehaviour
{
    public static ViewportEnvironmentMode Instance { get; private set; }

    /// <summary>
    /// True while the grid is shown instead of the environment.
    /// </summary>
    public static bool IsGridMode => Instance != null && Instance.gridMode;

    [SerializeField] private Color backgroundColor = new Color32(0x3A, 0x3E, 0x44, 0xFF);
    [SerializeField] private Color minorLineColor = new Color(1f, 1f, 1f, 0.10f);
    [SerializeField] private Color majorLineColor = new Color(1f, 1f, 1f, 0.22f);
    [SerializeField] private Color axisXColor = new Color32(0xD9, 0x5B, 0x5B, 0xE6); // East-West
    [SerializeField] private Color axisZColor = new Color32(0x7F, 0xB5, 0x4A, 0xE6); // North-South
    [Tooltip("Metres between the stronger grid lines.")]
    [SerializeField] private float majorStep = 5f;
    [Tooltip("Fog over the models in grid mode (m from the camera; pushed back for a high camera).")]
    [SerializeField] private Vector2 fogRange = new Vector2(150f, 900f);

    public const string ButtonName = "GridModeButton";
    private const string ShaderName = "Suburbsim/Viewport Grid";
    private const string TooltipToGrid = "Chế độ lưới tọa độ";
    private const string TooltipToEnvironment = "Chế độ môi trường";

    private bool gridMode;
    private Button toolbarButton;
    private TMP_Text buttonLabel;

    // The environment as it was before the grid came on
    private CameraClearFlags savedClearFlags;
    private Color savedBackground;
    private bool savedFog;
    private FogMode savedFogMode;
    private Color savedFogColor;
    private float savedFogStart, savedFogEnd;
    private UnityEngine.Camera savedCamera;
    private readonly List<Renderer> hiddenRenderers = new List<Renderer>();
    private readonly List<Terrain> hiddenTerrains = new List<Terrain>();

    private GameObject grid;
    private Material gridMaterial;
    private Mesh gridMesh;

    private static readonly int MinorColorId = Shader.PropertyToID("_MinorColor");
    private static readonly int MajorColorId = Shader.PropertyToID("_MajorColor");
    private static readonly int AxisXColorId = Shader.PropertyToID("_AxisXColor");
    private static readonly int AxisZColorId = Shader.PropertyToID("_AxisZColor");
    private static readonly int MajorStepId = Shader.PropertyToID("_MajorStep");
    private static readonly int FadeId = Shader.PropertyToID("_Fade");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateIfMissing()
    {
        if (FindAnyObjectByType<ViewportEnvironmentMode>(FindObjectsInactive.Include) != null) return;
        if (FindAnyObjectByType<Camera>() == null) return; // Only in the designer scene
        new GameObject("ViewportEnvironmentMode").AddComponent<ViewportEnvironmentMode>();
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
        // After the land panel and the 2D view have added their toolbar buttons, so this one goes after them
        yield return null;
        toolbarButton = BuildToolbarButton(UIBuild.FindMainCanvas());
        WireButton(toolbarButton);
    }

    private void OnDestroy()
    {
        if (gridMode) SetGridMode(false);
        if (Instance == this) Instance = null;
        if (gridMaterial != null) Destroy(gridMaterial);
        if (gridMesh != null) Destroy(gridMesh);
    }

    // ------------------------------------------------------------------ switching

    public void Toggle() => SetGridMode(!gridMode);

    public void SetGridMode(bool on)
    {
        if (on == gridMode) return;
        UnityEngine.Camera cam = UnityEngine.Camera.main;

        if (on)
        {
            if (!EnsureGrid()) return;

            savedCamera = cam;
            if (cam != null)
            {
                savedClearFlags = cam.clearFlags;
                savedBackground = cam.backgroundColor;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = backgroundColor;
            }
            savedFog = RenderSettings.fog;
            savedFogMode = RenderSettings.fogMode;
            savedFogColor = RenderSettings.fogColor;
            savedFogStart = RenderSettings.fogStartDistance;
            savedFogEnd = RenderSettings.fogEndDistance;

            HideEnvironment();
            gridMode = true;
            grid.SetActive(true);
            LateUpdate();
        }
        else
        {
            gridMode = false;
            if (grid != null) grid.SetActive(false);
            if (savedCamera != null)
            {
                savedCamera.clearFlags = savedClearFlags;
                savedCamera.backgroundColor = savedBackground;
            }
            // The mountain ring sets the fog again on its next frame; without one, this restores it
            RenderSettings.fog = savedFog;
            RenderSettings.fogMode = savedFogMode;
            RenderSettings.fogColor = savedFogColor;
            RenderSettings.fogStartDistance = savedFogStart;
            RenderSettings.fogEndDistance = savedFogEnd;
            ShowEnvironment();
        }
        UpdateButton();
    }

    /// <summary>
    /// Stops drawing the ground (the colliders stay, so raycasts still hit it) and the mountain ring.
    /// forceRenderingOff keeps the renderers enabled, so their bounds (used to find the ground height) stay valid.
    /// </summary>
    private void HideEnvironment()
    {
        hiddenRenderers.Clear();
        hiddenTerrains.Clear();

        foreach (Collider col in FindObjectsByType<Collider>(FindObjectsInactive.Exclude))
        {
            if (!GroundSurface.IsGround(col)) continue; // Includes the old ground plane, whose collider may be off
            if (col.TryGetComponent(out Terrain terrain))
            {
                if (terrain.drawHeightmap)
                {
                    terrain.drawHeightmap = false;
                    hiddenTerrains.Add(terrain);
                }
            }
            else if (col.TryGetComponent(out Renderer r)) Hide(r);
        }
        foreach (MountainRing ring in FindObjectsByType<MountainRing>(FindObjectsInactive.Exclude))
        {
            if (ring.TryGetComponent(out Renderer r)) Hide(r);
        }
    }

    private void Hide(Renderer r)
    {
        if (r.forceRenderingOff) return;
        r.forceRenderingOff = true;
        hiddenRenderers.Add(r);
    }

    private void ShowEnvironment()
    {
        foreach (Renderer r in hiddenRenderers) if (r != null) r.forceRenderingOff = false;
        foreach (Terrain t in hiddenTerrains) if (t != null) t.drawHeightmap = true;
        hiddenRenderers.Clear();
        hiddenTerrains.Clear();
    }

    // ------------------------------------------------------------------ grid

    private void LateUpdate()
    {
        if (!gridMode || grid == null) return;
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        if (cam == null) return;

        // Ground height: the plot's, else the ground under the camera
        LandBoundary land = LandBoundary.Instance;
        Vector3 camPos = cam.transform.position;
        float groundY = land != null ? land.Center.y : GroundSurface.HeightAt(camPos, 0f);
        float height = Mathf.Max(1f, camPos.y - groundY);

        // A square that follows the camera and reaches to where the lines have faded out
        bool plan = PlanView.Is2D;
        float reach = plan && cam.orthographic
            ? cam.orthographicSize * Mathf.Max(1f, cam.aspect) * 1.5f
            : Mathf.Clamp(height * 25f, 250f, cam.farClipPlane * 0.95f);
        grid.transform.position = new Vector3(camPos.x, groundY + 0.005f, camPos.z);
        grid.transform.localScale = new Vector3(reach * 2f, 1f, reach * 2f);
        float fadeStart = plan ? reach * 0.98f : reach * 0.35f; // The plan shows no horizon: no fade inside the view
        gridMaterial.SetVector(FadeId, new Vector4(camPos.x, camPos.z, fadeStart, reach));

        // Fog of the background grey over far models; none in the orthographic plan (fog by depth would cover it all)
        RenderSettings.fog = !plan;
        RenderSettings.fogColor = backgroundColor;
        RenderSettings.fogStartDistance = fogRange.x + height;
        RenderSettings.fogEndDistance = fogRange.y + height;

        if (savedCamera != null && savedCamera.clearFlags != CameraClearFlags.SolidColor)
        {
            // Something reset the camera (e.g. the 2D view): keep the grid look
            savedCamera.clearFlags = CameraClearFlags.SolidColor;
            savedCamera.backgroundColor = backgroundColor;
        }
    }

    private bool EnsureGrid()
    {
        if (grid != null) return true;

        Shader shader = Shader.Find(ShaderName);
        if (shader == null || !shader.isSupported)
        {
            Debug.LogWarning($"[ViewportEnvironmentMode] Shader \"{ShaderName}\" not found or not supported; grid mode is off.");
            return false;
        }

        gridMaterial = new Material(shader) { name = "Viewport Grid" };
        gridMaterial.SetColor(MinorColorId, minorLineColor);
        gridMaterial.SetColor(MajorColorId, majorLineColor);
        gridMaterial.SetColor(AxisXColorId, axisXColor);
        gridMaterial.SetColor(AxisZColorId, axisZColor);
        gridMaterial.SetFloat(MajorStepId, Mathf.Max(1f, majorStep));

        // Unit quad on the XZ plane, facing up; scaled to the reach each frame
        gridMesh = new Mesh { name = "ViewportGrid" };
        gridMesh.SetVertices(new[]
        {
            new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, -0.5f)
        });
        gridMesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
        gridMesh.RecalculateNormals();
        gridMesh.bounds = new Bounds(Vector3.zero, new Vector3(1f, 0.1f, 1f));

        grid = new GameObject("_ViewportGrid", typeof(MeshFilter), typeof(MeshRenderer));
        grid.transform.SetParent(transform, false);
        grid.GetComponent<MeshFilter>().sharedMesh = gridMesh;
        MeshRenderer r = grid.GetComponent<MeshRenderer>();
        r.sharedMaterial = gridMaterial;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        grid.SetActive(false);
        return true;
    }

    // ------------------------------------------------------------------ toolbar button

    /// <summary>
    /// The "Lưới tọa độ" toolbar button (the toolbar child "GridModeButton"). If the toolbar doesn't have it yet, a
    /// toolbar button is cloned into it, right after "Xem 2D" (or "Thửa đất"), and the toolbar is laid out again.
    /// Also called by Tools > Suburbsim > Build Land Panel and Compass to build it into the scene in the editor.
    /// </summary>
    public static Button BuildToolbarButton(Canvas canvas)
    {
        RectTransform toolbar = canvas != null ? UIToolbar.FindFunctions(canvas.transform) : null;
        Transform row = toolbar != null ? toolbar.Find("Viewport/Content") : null;
        if (row == null) return null;

        Transform existing = row.Find(ButtonName);
        if (existing != null) return existing.GetComponent<Button>();

        // Copy a button with a plain icon (not the 2D view's text glyph)
        ToolbarButtonState template = null;
        foreach (ToolbarButtonState candidate in row.GetComponentsInChildren<ToolbarButtonState>(true))
        {
            if (candidate.name == "PlanViewButton") continue;
            template = candidate;
            break;
        }
        if (template == null) return null;

        GameObject clone = Instantiate(template.gameObject, row);
        clone.name = ButtonName;
        clone.SetActive(true);
        Transform after = row.Find("PlanViewButton");
        if (after == null) after = row.Find("LandButton");
        clone.transform.SetSiblingIndex(after != null ? after.GetSiblingIndex() + 1 : 0);

        Button button = clone.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent(); // Drop the template's action; WireButton adds Toggle

        TMP_Text label = null;
        foreach (TMP_Text text in clone.GetComponentsInChildren<TMP_Text>(true))
        {
            if (text.name != ToolbarButtonState.GlyphName) { label = text; break; }
        }
        if (label != null) label.text = TooltipToGrid;

        Image icon = null;
        foreach (Image image in clone.GetComponentsInChildren<Image>(true))
        {
            if (image.gameObject != clone && !image.name.StartsWith("_")) { icon = image; break; }
        }
        UIKit kit = UIKit.Get();
        if (icon != null)
        {
            icon.enabled = true;
            if (kit != null && kit.gridIcon != null) icon.sprite = kit.gridIcon;
        }

        clone.GetComponent<ToolbarButtonState>().Configure(ToolbarButtonState.Tool.GridMode, false, false, clone.GetComponent<Image>(), icon, label);

        UIToolbar.Layout(toolbar);
        return button;
    }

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
            if (text.name != ToolbarButtonState.GlyphName) { buttonLabel = text; break; }
        }
        UpdateButton();
    }

    /// <summary>
    /// The label (shown as the tooltip) names the mode the button switches to.
    /// </summary>
    private void UpdateButton()
    {
        if (buttonLabel != null) buttonLabel.text = gridMode ? TooltipToEnvironment : TooltipToGrid;
    }
}
