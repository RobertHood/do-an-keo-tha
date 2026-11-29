using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// Places fences, walls and paths as a line: after picking one of them in the catalog, press on the ground and
/// drag, and copies of the model are laid end to end from the press point towards the cursor. Release to place
/// them. The tool stays on so the next line can continue from the end of the last one; Esc ends it.
/// - Direction snaps to 15° steps (relative to the plot's front, so lines follow the plot edges); hold Shift for
///   any angle.
/// - A line starts exactly at the end of a fence / path of the same model when you press near it.
/// - A click without dragging places a single piece.
/// - While dragging, a label shows the number of pieces, the length and the price.
/// Added automatically by SpawnInModel; the catalog cards start it for models whose phong thủy type is a
/// fence (hàng rào), wall (tường) or path (lối đi).
/// </summary>
[AddComponentMenu("Blueprint/Model Line Builder")]
public class ModelLineBuilder : MonoBehaviour
{
    public static ModelLineBuilder Instance { get; private set; }

    [SerializeField] private int maxPieces = 120;
    [Tooltip("Direction snapping step in degrees (hold Shift for a free angle).")]
    [SerializeField] private float angleStep = 15f;
    [Tooltip("A line starts at the end of an existing piece of the same model when pressed within this distance (m).")]
    [SerializeField] private float endSnapDistance = 0.8f;
    [Tooltip("How much consecutive pieces overlap, as a share of a piece's length (0 = end to end).")]
    [Range(0f, 0.3f)]
    [SerializeField] private float overlap = 0f;
    [SerializeField] private Color previewTint = new Color(0.106f, 0.388f, 0.243f);
    [Range(0f, 1f)]
    [SerializeField] private float previewTintStrength = 0.3f;

    public bool IsActive => template != null;
    public bool IsDrawing { get; private set; }

    private SpawnInModel spawner;
    private string modelId;
    private string displayName;
    private GameObject template;
    private PriceCatalogEntry entry;
    private Transform previewRoot;
    private readonly List<GameObject> previews = new List<GameObject>();
    private readonly List<GameObject> spare = new List<GameObject>();

    // Piece shape (from a sample copy, in its local space)
    private Bounds localBounds;
    private Vector3 pieceScale;
    private bool lengthAlongX;
    private float pieceLength;

    private Vector3 start;
    private float lastAngle;
    private float currentAngle;
    private int currentCount;
    private Canvas labelCanvas;
    private WorldLabel label;
    private MaterialPropertyBlock block; // Created on first use: Unity doesn't allow it in a field initializer

    /// <summary>
    /// True for models that are placed as a line (fences, walls, paths).
    /// </summary>
    public static bool Supports(PriceCatalogEntry catalogEntry)
    {
        if (catalogEntry == null) return false;
        FengShuiType type = catalogEntry.ResolvedType;
        return type == FengShuiType.HangRao || type == FengShuiType.Tuong || type == FengShuiType.LoiDi;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;
        spawner = GetComponent<SpawnInModel>();
        if (spawner == null) spawner = FindAnyObjectByType<SpawnInModel>();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (label != null) label.Destroy();
        if (labelCanvas != null) Destroy(labelCanvas.gameObject);
    }

    // ------------------------------------------------------------------ start / end

    /// <summary>
    /// Turns the line tool on for this model (prefab or loaded template).
    /// </summary>
    public void Begin(string id, GameObject prefab)
    {
        if (prefab == null || spawner == null) return;
        End();

        modelId = id;
        template = prefab;
        PriceCatalog catalog = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.Catalog : null;
        entry = catalog != null ? catalog.FindEntry(id) : null;
        displayName = entry != null && !string.IsNullOrEmpty(entry.displayName) ? entry.displayName : id;

        if (previewRoot == null) previewRoot = new GameObject("Line Preview").transform;

        // Measure one copy: its length along the line and where its base is
        GameObject sample = TakePreview();
        localBounds = GizmoUtility.GetLocalBounds(sample.transform);
        pieceScale = sample.transform.localScale;
        float sizeX = localBounds.size.x * Mathf.Abs(pieceScale.x);
        float sizeZ = localBounds.size.z * Mathf.Abs(pieceScale.z);
        lengthAlongX = sizeX >= sizeZ;
        pieceLength = Mathf.Max(0.05f, (lengthAlongX ? sizeX : sizeZ) * (1f - overlap));
        sample.SetActive(false);
        spare.Add(sample);
        previews.Remove(sample);

        lastAngle = SnapAngle(LandBearing() + 90f, false); // Along the plot's front by default
        IsDrawing = false;

        if (ModelMovement.Instance != null) ModelMovement.Instance.DeselectModel();
        UINotification.ShowPrompt(string.Format(NotificationTexts.LinePrompt, displayName));
    }

    /// <summary>
    /// Turns the line tool off (pieces not yet placed are removed).
    /// </summary>
    public void End()
    {
        if (!IsActive) return;
        ClearPreviews();
        template = null;
        entry = null;
        IsDrawing = false;
        if (label != null) label.Hide();
        UINotification.ClearPrompt();
    }

    private void OnDisable() => End();

    // ------------------------------------------------------------------ update

    private void Update()
    {
        if (!IsActive) return;

        if (template == null || spawner == null)
        {
            End();
            return;
        }

        if (GizmoUtility.WasCancelPressed())
        {
            if (IsDrawing)
            {
                IsDrawing = false; // Drop this line, keep the tool
                ShowPieces(0);
            }
            else
            {
                End();
                return;
            }
        }

        UnityEngine.Camera cam = UnityEngine.Camera.main;
        if (cam == null) return;
        Ray ray = cam.ScreenPointToRay(GizmoUtility.GetPointerPosition());
        bool onGround = GroundSurface.Raycast(ray, 1000f, out Vector3 point);

        if (!IsDrawing)
        {
            if (!onGround || GizmoUtility.IsPointerOverUI())
            {
                ShowPieces(0);
                if (label != null) label.Hide();
                return;
            }

            Vector3 candidate = SnapToEnds(point);
            currentAngle = lastAngle;
            Layout(candidate, currentAngle, 1);
            if (label != null) label.Hide();

            if (GizmoUtility.WasPointerPressed())
            {
                start = candidate;
                IsDrawing = true;
            }
            return;
        }

        if (onGround)
        {
            Vector3 delta = point - start;
            delta.y = 0f;
            float length = delta.magnitude;
            if (length > pieceLength * 0.25f)
            {
                float angle = Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg;
                currentAngle = SnapAngle(angle, GizmoUtility.IsShiftHeld());
            }
            else
            {
                currentAngle = lastAngle;
            }

            // Pieces covering the dragged length (at least one)
            currentCount = Mathf.Clamp(Mathf.RoundToInt(length / pieceLength), 1, maxPieces);
            Layout(start, currentAngle, currentCount);
            ShowLabel(cam, currentCount);
        }

        if (GizmoUtility.WasPointerReleased())
        {
            Commit();
        }
    }

    // ------------------------------------------------------------------ layout

    /// <summary>
    /// Lays out count pieces end to end from origin along the compass bearing angle.
    /// </summary>
    private void Layout(Vector3 origin, float angle, int count)
    {
        ShowPieces(count);

        Vector3 dir = Quaternion.Euler(0f, angle, 0f) * Vector3.forward;
        // The piece's long axis points along the line
        Quaternion rotation = Quaternion.Euler(0f, lengthAlongX ? angle - 90f : angle, 0f);
        Vector3 scaledCenter = Vector3.Scale(localBounds.center, pieceScale);
        float baseOffset = localBounds.min.y * pieceScale.y;
        float groundY = GroundSurface.HeightAt(origin, origin.y);

        for (int i = 0; i < count; i++)
        {
            Vector3 center = origin + dir * (pieceLength * (i + 0.5f));
            Vector3 position = center - rotation * scaledCenter;
            position.y = groundY - baseOffset;

            Transform t = previews[i].transform;
            t.SetPositionAndRotation(position, rotation);
        }
    }

    private void ShowPieces(int count)
    {
        while (previews.Count < count) TakePreview(); // TakePreview adds the piece to previews
        while (previews.Count > count)
        {
            GameObject extra = previews[previews.Count - 1];
            previews.RemoveAt(previews.Count - 1);
            extra.SetActive(false);
            spare.Add(extra);
        }
    }

    /// <summary>
    /// Adds an active preview piece to the end of previews (reusing a spare one if there is) and returns it.
    /// </summary>
    private GameObject TakePreview()
    {
        GameObject piece;
        if (spare.Count > 0)
        {
            piece = spare[spare.Count - 1];
            spare.RemoveAt(spare.Count - 1);
            piece.SetActive(true);
        }
        else
        {
            piece = spawner.CreatePreview(template, previewRoot);
        }
        // Tracked before anything else can fail, so a copy is never left behind untracked
        previews.Add(piece);
        Tint(piece, previewTintStrength);
        return piece;
    }

    private void ClearPreviews()
    {
        foreach (GameObject piece in previews) if (piece != null) Destroy(piece);
        foreach (GameObject piece in spare) if (piece != null) Destroy(piece);
        previews.Clear();
        spare.Clear();
    }

    private void Commit()
    {
        IsDrawing = false;
        int count = previews.Count;
        if (count == 0) return;

        foreach (GameObject piece in previews)
        {
            Tint(piece, 0f);
            spawner.AddToDesign(piece, modelId);
        }
        previews.Clear();
        lastAngle = currentAngle;
        if (label != null) label.Hide();

        // The instructions (prompt from Begin) come back once this message has timed out
        UINotification.ShowInfo(string.Format(NotificationTexts.LinePlaced, count, displayName));
    }

    // ------------------------------------------------------------------ snapping

    private float SnapAngle(float angle, bool free)
    {
        if (free || angleStep <= 0f) return angle;
        float reference = LandBearing();
        return reference + Mathf.Round(Mathf.DeltaAngle(reference, angle) / angleStep) * angleStep;
    }

    private static float LandBearing()
    {
        return LandBoundary.Instance != null ? LandBoundary.Instance.FrontBearing : 0f;
    }

    /// <summary>
    /// The nearest free end of a placed piece of the same model, if the point is close to one.
    /// </summary>
    private Vector3 SnapToEnds(Vector3 point)
    {
        ModelEstPrice prices = ModelEstPrice.Instance;
        if (prices == null) return point;

        Vector3 best = point;
        float bestDistance = endSnapDistance;
        foreach (DraggableModel model in prices.Items)
        {
            if (model == null || !string.Equals(model.prefabId, modelId, System.StringComparison.OrdinalIgnoreCase)) continue;

            Transform t = model.transform;
            Bounds b = GizmoUtility.GetLocalBounds(t);
            Vector3 center = t.TransformPoint(b.center);
            Vector3 axis = lengthAlongX ? t.right : t.forward;
            axis.y = 0f;
            if (axis.sqrMagnitude < 0.0001f) continue;
            float half = (lengthAlongX ? b.extents.x * Mathf.Abs(t.lossyScale.x) : b.extents.z * Mathf.Abs(t.lossyScale.z))
                         * (1f - overlap);
            axis.Normalize();

            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 end = center + axis * (half * side);
                end.y = point.y;
                float d = Vector3.Distance(end, point);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = end;
                }
            }
        }
        return best;
    }

    // ------------------------------------------------------------------ visuals

    private void ShowLabel(UnityEngine.Camera cam, int count)
    {
        if (label == null)
        {
            labelCanvas = UIBuild.OverlayCanvas("Line Builder Labels", -1);
            label = new WorldLabel(labelCanvas, "Line Label", UIPalette.BrandBlack, UIPalette.White, 13f);
        }

        float length = count * pieceLength;
        string text = $"{count} × {displayName} · {UIBuild.FormatNumber(length)} m";
        double price = entry != null ? ModelEstPrice.GetCatalogPrice(entry, out _) : 0;
        if (price > 0) text += " · " + UIPalette.FormatVnd(price * count);
        label.SetText(text);

        Vector3 dir = Quaternion.Euler(0f, currentAngle, 0f) * Vector3.forward;
        Vector3 end = start + dir * length;
        end.y += localBounds.size.y * Mathf.Abs(pieceScale.y) + 0.3f;
        label.Show(cam, end, new Vector2(0f, 18f));
    }

    /// <summary>
    /// Tints a preview piece without touching its shared materials (0 removes the tint).
    /// </summary>
    private void Tint(GameObject piece, float strength)
    {
        if (piece == null) return;
        if (block == null) block = new MaterialPropertyBlock();
        foreach (Renderer r in piece.GetComponentsInChildren<Renderer>())
        {
            Material[] materials = r.sharedMaterials;
            for (int m = 0; m < materials.Length; m++)
            {
                block.Clear();
                Material mat = materials[m];
                if (strength > 0.001f && mat != null)
                {
                    Color baseColor = mat.HasProperty("baseColorFactor") ? mat.GetColor("baseColorFactor")
                        : mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor")
                        : mat.HasProperty("_Color") ? mat.GetColor("_Color")
                        : Color.white;
                    Color c = Color.Lerp(baseColor, previewTint, strength);
                    c.a = baseColor.a;
                    block.SetColor("baseColorFactor", c);
                    block.SetColor("_BaseColor", c);
                    block.SetColor("_Color", c);
                }
                r.SetPropertyBlock(block, m);
            }
        }
    }
}
