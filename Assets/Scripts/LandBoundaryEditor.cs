using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Reshapes the plot's boundary and the thổ cư (the red residential part) while the land panel ("Thửa đất") is open:
/// 1. Click an edge of the plot or of the thổ cư: it turns blue and the instructions show straight away. While the
///    cursor is near the blue edge, a see-through dot slides along it to show where it will break.
/// 2. Right-click the point on the selected edge where it should break. The edge splits in two at that point (the plot
///    becomes a custom shape). A right-click anywhere else shows an error and waits for another try.
///    Clicking another edge switches to it; clicking elsewhere or Esc cancels.
/// Every corner of a custom plot and of the thổ cư has a round handle that can be dragged to change the shape; the
/// big red handle in the middle of the thổ cư moves all of it. Moves that would make an outline cross itself, or
/// leave the thổ cư outside the plot, are refused.
/// Picking one of the regular shapes in the panel turns the plot back into that shape.
/// Created automatically; no scene setup needed.
/// </summary>
[AddComponentMenu("Blueprint/Land Boundary Editor")]
public class LandBoundaryEditor : MonoBehaviour
{
    public static LandBoundaryEditor Instance { get; private set; }

    /// <summary>
    /// Which outline an edge or corner belongs to.
    /// </summary>
    public enum Part { Land, Residential }

    [Tooltip("How close (screen pixels) a click must be to an edge to select it or split it.")]
    [SerializeField] private float edgePickPixels = 14f;
    [SerializeField] private float handleSize = 26f;
    [SerializeField] private float moveHandleSize = 34f;
    [Tooltip("A split point must be at least this far (m) from both ends of the edge.")]
    [SerializeField] private float minEdgePart = 0.5f;

    /// <summary>
    /// Index of the selected edge (from corner i to corner i + 1) of SelectedPart, or -1.
    /// </summary>
    public int SelectedEdge { get; private set; } = -1;

    public Part SelectedPart { get; private set; }

    /// <summary>
    /// Waiting for the right-click that splits the selected edge (the camera ignores the right button meanwhile).
    /// </summary>
    public bool IsWaitingForSplit { get; private set; }

    public bool IsDraggingCorner => dragIndex >= 0 || movingResidential;

    /// <summary>
    /// True while a click should go to this editor instead of the models (split mode, dragging a corner).
    /// </summary>
    public bool IsBusy => IsWaitingForSplit || IsDraggingCorner;

    /// <summary>
    /// True in the frame where this editor used the Esc key (so the land panel doesn't also close on it).
    /// </summary>
    public bool UsedCancelThisFrame => cancelFrame == Time.frameCount;

    private int cancelFrame = -1;

    /// <summary>
    /// An outline on screen: corner positions and whether each is in front of the camera.
    /// </summary>
    private class ScreenOutline
    {
        public readonly List<Vector2> points = new List<Vector2>();
        public readonly List<bool> visible = new List<bool>();
        public readonly List<RectTransform> handles = new List<RectTransform>();
        public readonly List<Image> dots = new List<Image>();
        public int Count => points.Count;
        public bool EdgeVisible(int i) => i >= 0 && i < Count && visible[i] && visible[(i + 1) % Count];
    }

    private struct Handle
    {
        public Part part;
        public int index;  // Corner index, or -1 for the thổ cư move handle
        public bool Valid => index >= 0 || part == Part.Residential;
        public static readonly Handle None = new Handle { part = Part.Land, index = -1 };
    }

    private LandBoundary land;
    private Canvas canvas;
    private RectTransform canvasRect;
    private Image selectedLine;
    private Image hoverLine;
    private RectTransform previewDot;
    private RectTransform moveHandle;
    private Image moveDot;
    private readonly ScreenOutline landScreen = new ScreenOutline();
    private readonly ScreenOutline residentialScreen = new ScreenOutline();
    private Vector2 residentialCenterScreen;
    private bool residentialCenterVisible;

    private Part dragPart;
    private int dragIndex = -1;
    private bool movingResidential;
    private Vector2 moveGrab;                 // Plot-space point where the move handle was grabbed
    private List<Vector2> moveStartPoints;    // Thổ cư corners when the move started
    private Handle hover = Handle.None;
    private Part highlightPart;
    private int highlightIndex = -1;
    private float highlightUntil;
    private bool warned;
    private bool dragChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateIfMissing()
    {
        if (FindAnyObjectByType<LandBoundaryEditor>(FindObjectsInactive.Include) == null)
        {
            new GameObject("LandBoundaryEditor").AddComponent<LandBoundaryEditor>();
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
        if (canvas != null) Destroy(canvas.gameObject);
    }

    // ------------------------------------------------------------------ public actions

    /// <summary>
    /// Selects an edge and waits for the right-click that splits it.
    /// </summary>
    private void SelectEdge(Part part, int edge)
    {
        SelectedPart = part;
        SelectedEdge = edge;
        IsWaitingForSplit = true;
        UINotification.ShowPrompt(string.Format(NotificationTexts.LandSplitPrompt, UIBuild.FormatNumber(EdgeLength(part, edge))));
    }

    /// <summary>
    /// Leaves split mode and clears the edge selection.
    /// </summary>
    public void CancelSplit(bool tell)
    {
        SelectedEdge = -1;
        if (!IsWaitingForSplit) return;
        IsWaitingForSplit = false;
        UINotification.ClearPrompt();
        if (tell) UINotification.ShowInfo(NotificationTexts.LandSplitCancelled);
    }

    /// <summary>
    /// True if a left click at this screen point belongs to the land editor (a handle or an edge), so the models
    /// should ignore it.
    /// </summary>
    public bool WantsPointer(Vector2 screen)
    {
        if (!PanelOpen() || land == null) return false;
        if (IsDraggingCorner) return true;
        UpdateScreen();
        return FindHandle(screen).Valid || FindEdge(screen, out _) >= 0;
    }

    // ------------------------------------------------------------------ update

    private void Update()
    {
        if (land == null) land = LandBoundary.Instance;

        if (!PanelOpen() || land == null)
        {
            CancelSplit(false);
            if (IsDraggingCorner) EndDrag();
            HideAll();
            return;
        }

        EnsureCanvas();
        UpdateScreen();
        if (SelectedEdge >= Outline(SelectedPart).Count) CancelSplit(false);

        Vector2 pointer = GizmoUtility.GetPointerPosition();
        bool overUI = GizmoUtility.IsPointerOverUI();

        if (GizmoUtility.WasCancelPressed() && !UIBuild.IsTyping() && IsWaitingForSplit)
        {
            // Esc leaves split mode (the panel stays open; the next Esc closes it)
            cancelFrame = Time.frameCount;
            CancelSplit(true);
        }
        else if (IsWaitingForSplit && WasRightPressed() && !overUI)
        {
            TrySplit(pointer);
        }

        if (IsDraggingCorner)
        {
            if (GizmoUtility.WasPointerReleased()) EndDrag();
            else DragTo(pointer);
        }
        else if (GizmoUtility.WasPointerPressed() && !overUI)
        {
            Handle handle = FindHandle(pointer);
            Part edgePart = Part.Land;
            int edge = handle.Valid || ClickedModel(pointer) ? -1 : FindEdge(pointer, out edgePart);
            if (handle.Valid)
            {
                CancelSplit(false);
                StartDrag(handle, pointer);
            }
            else if (edge >= 0)
            {
                if (edge != SelectedEdge || edgePart != SelectedPart || !IsWaitingForSplit) SelectEdge(edgePart, edge);
            }
            else
            {
                CancelSplit(false); // Clicked elsewhere (the click still reaches models)
            }
        }

        if (movingResidential) hover = new Handle { part = Part.Residential, index = -1 };
        else if (dragIndex >= 0) hover = new Handle { part = dragPart, index = dragIndex };
        else hover = overUI ? Handle.None : FindHandle(pointer);

        Part hoverPart = Part.Land;
        int hoverEdge = overUI || hover.Valid ? -1 : FindEdge(pointer, out hoverPart);
        DrawVisuals(hoverPart, hoverEdge, overUI ? (Vector2?)null : pointer);
    }

    private bool PanelOpen() => UILandBoundary.Instance != null && UILandBoundary.Instance.IsOpen;

    private static bool WasRightPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(1);
#endif
    }

    private static bool ClickedModel(Vector2 screen)
    {
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        if (cam == null) return false;
        return Physics.Raycast(cam.ScreenPointToRay(screen), out RaycastHit hit, 1000f) &&
               hit.collider.GetComponentInParent<DraggableModel>() != null;
    }

    // ------------------------------------------------------------------ picking

    private ScreenOutline Outline(Part part) => part == Part.Residential ? residentialScreen : landScreen;

    private IReadOnlyList<Vector3> WorldCorners(Part part) => part == Part.Residential ? land.ResidentialCorners : land.Corners;

    private bool HasHandles(Part part) => part == Part.Residential ? land.HasResidential : land.Shape == LandShape.Custom;

    private void UpdateScreen()
    {
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        Project(cam, land != null ? land.Corners : null, landScreen);
        Project(cam, land != null && land.HasResidential ? land.ResidentialCorners : null, residentialScreen);

        residentialCenterVisible = false;
        if (cam != null && land != null && land.HasResidential)
        {
            Vector3 s = cam.WorldToScreenPoint(land.ResidentialCenter);
            residentialCenterScreen = new Vector2(s.x, s.y);
            residentialCenterVisible = s.z > 0f;
        }
    }

    private static void Project(UnityEngine.Camera cam, IReadOnlyList<Vector3> world, ScreenOutline target)
    {
        target.points.Clear();
        target.visible.Clear();
        if (cam == null || world == null) return;
        foreach (Vector3 corner in world)
        {
            Vector3 s = cam.WorldToScreenPoint(corner);
            target.points.Add(new Vector2(s.x, s.y));
            target.visible.Add(s.z > 0f);
        }
    }

    /// <summary>
    /// The handle nearest the pointer: the thổ cư move handle, a thổ cư corner, or a corner of a custom plot.
    /// </summary>
    private Handle FindHandle(Vector2 screen)
    {
        if (land == null) return Handle.None;
        float scale = CanvasScale();
        Handle best = Handle.None;
        float bestDistance = float.MaxValue;

        if (land.HasResidential && residentialCenterVisible)
        {
            float d = Vector2.Distance(screen, residentialCenterScreen);
            if (d <= moveHandleSize * 0.5f * scale + 4f)
            {
                best = new Handle { part = Part.Residential, index = -1 };
                bestDistance = d;
            }
        }

        float radius = handleSize * 0.5f * scale + 4f;
        foreach (Part part in new[] { Part.Residential, Part.Land })
        {
            if (!HasHandles(part)) continue;
            ScreenOutline outline = Outline(part);
            for (int i = 0; i < outline.Count; i++)
            {
                if (!outline.visible[i]) continue;
                float d = Vector2.Distance(screen, outline.points[i]);
                if (d <= radius && d < bestDistance)
                {
                    bestDistance = d;
                    best = new Handle { part = part, index = i };
                }
            }
        }
        return best;
    }

    private int FindEdge(Vector2 screen, out Part part)
    {
        part = Part.Land;
        int best = -1;
        float bestDistance = float.MaxValue;
        float limit = edgePickPixels * CanvasScale();
        foreach (Part candidate in new[] { Part.Residential, Part.Land })
        {
            ScreenOutline outline = Outline(candidate);
            int n = outline.Count;
            for (int i = 0; i < n; i++)
            {
                if (!outline.EdgeVisible(i)) continue;
                float d = GizmoUtility.DistanceToSegment(screen, outline.points[i], outline.points[(i + 1) % n]);
                if (d <= limit && d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                    part = candidate;
                }
            }
        }
        return best;
    }

    private float EdgeLength(Part part, int edge)
    {
        IReadOnlyList<Vector3> c = WorldCorners(part);
        return Vector3.Distance(c[edge], c[(edge + 1) % c.Count]);
    }

    private static string PartName(Part part) => part == Part.Residential ? NotificationTexts.PartResidential : NotificationTexts.PartLand;

    // ------------------------------------------------------------------ split

    private void TrySplit(Vector2 screen)
    {
        ScreenOutline outline = Outline(SelectedPart);
        if (SelectedEdge < 0 || SelectedEdge >= outline.Count) return;

        int n = outline.Count;
        int a = SelectedEdge, b = (SelectedEdge + 1) % n;
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        bool onEdge = outline.EdgeVisible(a) &&
                      GizmoUtility.DistanceToSegment(screen, outline.points[a], outline.points[b]) <= edgePickPixels * CanvasScale();
        if (cam == null || !onEdge || !GroundSurface.Raycast(cam.ScreenPointToRay(screen), 1000f, out Vector3 ground))
        {
            UINotification.ShowError(NotificationTexts.LandSplitWrong);
            return;
        }

        // The point on the edge nearest to where the user clicked
        IReadOnlyList<Vector3> world = WorldCorners(SelectedPart);
        Vector3 wa = world[a], wb = world[b];
        Vector3 ab = wb - wa;
        ab.y = 0f;
        float length = ab.magnitude;
        Vector3 offset = ground - wa;
        offset.y = 0f;
        float t = length > 0.0001f ? Mathf.Clamp01(Vector3.Dot(offset, ab) / (length * length)) : 0.5f;
        if (t * length < minEdgePart || (1f - t) * length < minEdgePart)
        {
            UINotification.ShowError(string.Format(NotificationTexts.LandSplitTooClose, UIBuild.FormatNumber(minEdgePart)));
            return;
        }

        LandData data;
        if (SelectedPart == Part.Residential)
        {
            data = land.Data;
            List<Vector2> p = data.residentialPoints;
            p.Insert(a + 1, Vector2.Lerp(p[a], p[b], t));
        }
        else
        {
            data = LandBoundary.ToCustom(land.Data);
            Vector2 pa = data.points[a], pb = data.points[b];
            data.points.Insert(a + 1, Vector2.Lerp(pa, pb, t));

            // Edges after the split move up by one; both halves of a front edge stay front
            bool wasFront = data.frontEdges.Contains(a);
            for (int i = 0; i < data.frontEdges.Count; i++) if (data.frontEdges[i] > a) data.frontEdges[i]++;
            if (wasFront) data.frontEdges.Add(a + 1);
        }

        Part part = SelectedPart;
        land.Apply(data, false);
        IsWaitingForSplit = false;
        SelectedEdge = -1;
        if (previewDot != null) previewDot.gameObject.SetActive(false);
        highlightPart = part;
        highlightIndex = a + 1;
        highlightUntil = Time.unscaledTime + 2f;
        UINotification.ClearPrompt();
        UINotification.ShowInfo(string.Format(NotificationTexts.LandSplitDone, PartName(part)));
    }

    // ------------------------------------------------------------------ dragging corners

    private void StartDrag(Handle handle, Vector2 screen)
    {
        warned = false;
        dragChanged = false;
        SelectedEdge = -1;
        if (ModelMovement.Instance != null) ModelMovement.Instance.DeselectModel();

        if (handle.index < 0)
        {
            UnityEngine.Camera cam = UnityEngine.Camera.main;
            if (cam == null || !GroundSurface.Raycast(cam.ScreenPointToRay(screen), 1000f, out Vector3 ground)) return;
            movingResidential = true;
            moveGrab = land.WorldToPlot(ground);
            moveStartPoints = new List<Vector2>(land.ResidentialOutline);
            return;
        }

        dragPart = handle.part;
        dragIndex = handle.index;
    }

    private void DragTo(Vector2 screen)
    {
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        if (cam == null || !GroundSurface.Raycast(cam.ScreenPointToRay(screen), 1000f, out Vector3 ground)) return;
        Vector2 target = land.WorldToPlot(ground);
        LandData data = land.Data;

        if (movingResidential)
        {
            Vector2 delta = target - moveGrab;
            List<Vector2> moved = new List<Vector2>(moveStartPoints.Count);
            foreach (Vector2 q in moveStartPoints) moved.Add(q + delta);
            if (!ResidentialFits(moved, land.Outline)) return;
            data.residentialPoints = moved;
            land.Apply(data, false);
            dragChanged = true;
            return;
        }

        List<Vector2> points = dragPart == Part.Residential ? data.residentialPoints : data.points;
        if (dragPart == Part.Land && data.shape != LandShape.Custom) return;
        if (dragIndex >= points.Count || Vector2.Distance(target, points[dragIndex]) < 0.01f) return;

        List<Vector2> candidate = new List<Vector2>(points) { [dragIndex] = target };
        int n = candidate.Count;
        bool tooShort = Vector2.Distance(target, candidate[(dragIndex + 1) % n]) < minEdgePart ||
                        Vector2.Distance(target, candidate[(dragIndex + n - 1) % n]) < minEdgePart;
        if (tooShort) return; // Keep the last valid shape
        if (!LandBoundary.IsSimplePolygon(candidate))
        {
            Warn(string.Format(NotificationTexts.LandShapeCrossing, PartName(dragPart)));
            return;
        }

        if (dragPart == Part.Residential)
        {
            if (!ResidentialFits(candidate, land.Outline)) return;
            data.residentialPoints = candidate;
        }
        else
        {
            // The plot must keep the thổ cư inside it (unless it was already sticking out)
            if (land.HasResidential && land.ResidentialInsideLand && !LandBoundary.PolygonInside(land.ResidentialOutline, candidate))
            {
                Warn(NotificationTexts.LandMustHoldResidential);
                return;
            }
            data.points = candidate;
        }

        land.Apply(data, false);
        dragChanged = true;
    }

    /// <summary>
    /// The thổ cư must stay inside the plot. If it was already sticking out (the plot was made smaller in the panel),
    /// any move is allowed so the user can bring it back in.
    /// </summary>
    private bool ResidentialFits(List<Vector2> residential, IReadOnlyList<Vector2> plot)
    {
        if (!land.ResidentialInsideLand || LandBoundary.PolygonInside(residential, plot)) return true;
        Warn(NotificationTexts.ResidentialMustStayInLand);
        return false;
    }

    private void Warn(string message)
    {
        if (warned) return;
        warned = true;
        UINotification.ShowError(message);
    }

    private void EndDrag()
    {
        dragIndex = -1;
        movingResidential = false;
        moveStartPoints = null;
        // Tell the user about models now outside the plot or the thổ cư, once the handle is let go
        if (dragChanged && land != null) land.Apply(land.Data, true);
        dragChanged = false;
    }

    // ------------------------------------------------------------------ visuals

    private void EnsureCanvas()
    {
        if (canvas != null) return;
        canvas = UIBuild.OverlayCanvas("_LandEditor", -5);
        canvasRect = (RectTransform)canvas.transform;
        hoverLine = MakeLine("Hover Edge", UIPalette.WithAlpha(UIPalette.BrandBlue, 0.45f));
        selectedLine = MakeLine("Selected Edge", UIPalette.BrandBlue);
        previewDot = MakeHandle("Split Preview", UIPalette.BrandBlack, handleSize, out Image dot);
        dot.color = UIPalette.BrandBlue;
        previewDot.gameObject.AddComponent<CanvasGroup>().alpha = 0.6f;
        previewDot.gameObject.SetActive(false);

        // Move handle of the thổ cư: red, with a white centre
        moveHandle = MakeHandle("Residential Move Handle", UIPalette.Red600, moveHandleSize, out moveDot);
        moveDot.color = UIPalette.Red600;
        UIKit kit = UIKit.Get();
        Image centre = UIBuild.Image(moveHandle, "Centre", kit != null ? kit.circle : null, UIPalette.White);
        UIBuild.Stretch(centre.rectTransform, 12f, 12f, 12f, 12f);
        moveHandle.gameObject.SetActive(false);
    }

    /// <summary>
    /// Round handle: white rim, coloured ring, coloured centre (returned as dot).
    /// </summary>
    private RectTransform MakeHandle(string name, Color ringColor, float size, out Image dot)
    {
        UIKit kit = UIKit.Get();
        Image outer = UIBuild.Image(canvasRect, name, kit != null ? kit.circle : null, UIPalette.White);
        RectTransform r = outer.rectTransform;
        r.anchorMin = r.anchorMax = Vector2.zero;
        r.pivot = new Vector2(0.5f, 0.5f);
        r.sizeDelta = new Vector2(size, size);
        Image ring = UIBuild.Image(r, "Ring", kit != null ? kit.circle : null, ringColor);
        UIBuild.Stretch(ring.rectTransform, 3f, 3f, 3f, 3f);
        dot = UIBuild.Image(r, "Dot", kit != null ? kit.circle : null, UIPalette.White);
        UIBuild.Stretch(dot.rectTransform, 7f, 7f, 7f, 7f);
        return r;
    }

    private Image MakeLine(string name, Color color)
    {
        Image line = UIBuild.Image(canvasRect, name, null, color);
        RectTransform r = line.rectTransform;
        r.anchorMin = r.anchorMax = Vector2.zero;
        r.pivot = new Vector2(0f, 0.5f);
        line.gameObject.SetActive(false);
        return line;
    }

    private float CanvasScale() => canvasRect != null && canvasRect.lossyScale.x > 0f ? canvasRect.lossyScale.x : 1f;

    private void DrawVisuals(Part hoverPart, int hoverEdge, Vector2? pointer)
    {
        float scale = CanvasScale();

        PlaceLine(selectedLine, SelectedPart, SelectedEdge, 6f, scale);
        bool sameAsSelected = hoverEdge == SelectedEdge && hoverPart == SelectedPart;
        PlaceLine(hoverLine, hoverPart, sameAsSelected ? -1 : hoverEdge, 4f, scale);
        PlaceSplitPreview(pointer, scale);

        bool created = DrawHandles(Part.Land, scale);
        created |= DrawHandles(Part.Residential, scale);

        // Thổ cư move handle, always on top of the corner handles
        bool showMove = land.HasResidential && residentialCenterVisible;
        if (moveHandle.gameObject.activeSelf != showMove) moveHandle.gameObject.SetActive(showMove);
        if (showMove)
        {
            if (created) moveHandle.SetAsLastSibling();
            bool active = movingResidential || (hover.part == Part.Residential && hover.index < 0 && hover.Valid);
            float size = moveHandleSize * (active ? 1.15f : 1f);
            moveHandle.sizeDelta = new Vector2(size, size);
            moveHandle.anchoredPosition = residentialCenterScreen / scale;
            moveDot.color = movingResidential ? UIPalette.BrandBlack : UIPalette.Red600;
        }
    }

    /// <summary>
    /// Corner handles of one outline (custom plot / thổ cư). Returns true if new handles were made.
    /// </summary>
    private bool DrawHandles(Part part, float scale)
    {
        ScreenOutline outline = Outline(part);
        int count = HasHandles(part) ? outline.Count : 0;
        bool created = false;
        while (outline.handles.Count < count)
        {
            Color ring = part == Part.Residential ? UIPalette.Red600 : UIPalette.BrandBlack;
            outline.handles.Add(MakeHandle(part == Part.Residential ? "Residential Corner" : "Corner Handle", ring, handleSize, out Image dot));
            outline.dots.Add(dot);
            created = true;
        }

        bool highlight = Time.unscaledTime < highlightUntil && highlightPart == part;
        for (int i = 0; i < outline.handles.Count; i++)
        {
            RectTransform handle = outline.handles[i];
            bool show = i < count && outline.visible[i];
            if (handle.gameObject.activeSelf != show) handle.gameObject.SetActive(show);
            if (!show) continue;

            bool dragging = dragIndex == i && dragPart == part;
            bool active = dragging || (hover.part == part && hover.index == i);
            float size = handleSize * (active ? 1.18f : 1f);
            handle.sizeDelta = new Vector2(size, size);
            handle.anchoredPosition = outline.points[i] / scale;
            outline.dots[i].color = dragging ? UIPalette.BrandGreen
                : highlight && i == highlightIndex ? UIPalette.BrandBlue
                : active ? UIPalette.BrandGreenLight
                : UIPalette.White;
        }
        return created;
    }

    /// <summary>
    /// While waiting for the split: a see-through dot on the selected edge, at the point nearest the cursor
    /// (shown only while the cursor is close enough for a right-click to count).
    /// </summary>
    private void PlaceSplitPreview(Vector2? pointer, float scale)
    {
        if (previewDot == null) return;
        bool show = false;
        ScreenOutline outline = Outline(SelectedPart);
        if (IsWaitingForSplit && pointer.HasValue && outline.EdgeVisible(SelectedEdge))
        {
            Vector2 sa = outline.points[SelectedEdge], sb = outline.points[(SelectedEdge + 1) % outline.Count], ab = sb - sa;
            float t = ab.sqrMagnitude > 0.0001f ? Mathf.Clamp01(Vector2.Dot(pointer.Value - sa, ab) / ab.sqrMagnitude) : 0.5f;
            Vector2 nearest = sa + ab * t;
            if (Vector2.Distance(pointer.Value, nearest) <= edgePickPixels * scale)
            {
                show = true;
                previewDot.anchoredPosition = nearest / scale;
                previewDot.SetAsLastSibling();
            }
        }
        if (previewDot.gameObject.activeSelf != show) previewDot.gameObject.SetActive(show);
    }

    private void PlaceLine(Image line, Part part, int edge, float thickness, float scale)
    {
        ScreenOutline outline = Outline(part);
        bool show = outline.EdgeVisible(edge);
        if (line.gameObject.activeSelf != show) line.gameObject.SetActive(show);
        if (!show) return;

        Vector2 a = outline.points[edge] / scale, b = outline.points[(edge + 1) % outline.Count] / scale;
        Vector2 d = b - a;
        RectTransform r = line.rectTransform;
        r.anchoredPosition = a;
        r.sizeDelta = new Vector2(d.magnitude, thickness);
        r.localEulerAngles = new Vector3(0f, 0f, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
    }

    private void HideAll()
    {
        if (selectedLine != null && selectedLine.gameObject.activeSelf) selectedLine.gameObject.SetActive(false);
        if (hoverLine != null && hoverLine.gameObject.activeSelf) hoverLine.gameObject.SetActive(false);
        if (previewDot != null && previewDot.gameObject.activeSelf) previewDot.gameObject.SetActive(false);
        if (moveHandle != null && moveHandle.gameObject.activeSelf) moveHandle.gameObject.SetActive(false);
        foreach (ScreenOutline outline in new[] { landScreen, residentialScreen })
        {
            foreach (RectTransform h in outline.handles) if (h.gameObject.activeSelf) h.gameObject.SetActive(false);
        }
    }
}
