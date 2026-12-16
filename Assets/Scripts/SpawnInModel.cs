using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Spawns 3D models onto the field for visualization and manipulation.
/// Features:
/// - Spawn prefabs via UI Buttons (by direct reference, by index, or by name).
/// - Smart placement: spawns where the camera looks (or at the origin, see placement), on the plot of land
///   (houses: in the thổ cư).
/// - Open-space search: the new model's real footprint (after scaling) must not overlap the placed models' footprints
///   (plus a gap), and must stay inside the plot. Searches outward in rings, as far as the plot is big.
/// - Auto-aligns models flush with the ground.
/// </summary>
public class SpawnInModel : MonoBehaviour
{
    public enum PlacementPreference
    {
        CameraViewCenter,   // Spawns where the camera is currently looking
        OriginIfVisible,    // Uses (0, 1, 0) if visible on screen; otherwise camera center
        AlwaysOrigin        // Always attempts (0, 1, 0) first
    }

    [Header("Prefabs")]
    [Tooltip("List of 3D model prefabs that can be spawned via buttons.")]
    [SerializeField] private List<GameObject> modelPrefabs = new List<GameObject>();

    [Header("Model Scaling")]
    [Tooltip("Multiplier applied to the model scale upon spawning (increase if models look too small).")]
    [SerializeField] private float spawnScaleMultiplier = 5f;

    [Tooltip("If enabled, automatically scales the model to match the Target Height regardless of original import scale.")]
    [SerializeField] private bool useNormalizedTargetHeight = false;

    [Tooltip("Target height in units if useNormalizedTargetHeight is enabled (e.g. 2 to 5 units).")]
    [SerializeField] private float targetHeight = 3f;

    [Header("Placement Settings")]
    [Tooltip("How to determine where new models should spawn.")]
    [SerializeField] private PlacementPreference placement = PlacementPreference.CameraViewCenter;

    [Tooltip("Default anchor point on the ground (e.g. center of the field).")]
    [SerializeField] private Vector3 defaultOrigin = new Vector3(0f, 0f, 0f);

    [Header("Open Space Search")]
    [Tooltip("Gap kept between the new model's footprint and the placed models' footprints (m).")]
    [SerializeField] private float padding = 0.8f;

    [Tooltip("Smallest step between search rings (m). Bigger models search in bigger steps.")]
    [SerializeField] private float searchStep = 1.2f;

    [Tooltip("Smallest search distance from the target point (m). The search reaches across the whole plot when it is bigger.")]
    [SerializeField] private float maxSearchRadius = 15f;

    [Header("Camera Reference")]
    [Tooltip("Main camera reference. If empty, Camera.main is used.")]
    [SerializeField] private UnityEngine.Camera targetCamera;

    [Header("Parenting & Interaction")]
    [Tooltip("Optional transform parent for spawned models to keep the Hierarchy organized.")]
    [SerializeField] private Transform modelsContainer;

    [Tooltip("If true, automatically picks up the spawned model for dragging immediately.")]
    [SerializeField] private bool autoPickUpOnSpawn = false;

    public Transform ModelsContainer => modelsContainer;

    private void Awake()
    {
        if (targetCamera == null)
        {
            targetCamera = UnityEngine.Camera.main != null ? UnityEngine.Camera.main : FindAnyObjectByType<UnityEngine.Camera>();
        }

        if (modelsContainer == null)
        {
            GameObject container = GameObject.Find("SpawnedModels");
            if (container == null) container = new GameObject("SpawnedModels");
            modelsContainer = container.transform;
        }

        // Auto-ensure ModelMovement component is active in the scene
        if (FindAnyObjectByType<ModelMovement>() == null)
        {
            gameObject.AddComponent<ModelMovement>();
            Debug.Log("[SpawnInModel] Added ModelMovement component to " + gameObject.name);
        }

        // Auto-ensure ModelResize component is active in the scene
        if (FindAnyObjectByType<ModelResize>() == null)
        {
            gameObject.AddComponent<ModelResize>();
            Debug.Log("[SpawnInModel] Added ModelResize component to " + gameObject.name);
        }

        // Fences and paths are placed as lines (see ModelLineBuilder)
        if (FindAnyObjectByType<ModelLineBuilder>() == null)
        {
            gameObject.AddComponent<ModelLineBuilder>();
        }
    }

    /// <summary>
    /// Spawns a prefab by passing the GameObject directly (appears in Unity UI Button OnClick dropdown).
    /// </summary>
    public void SpawnPrefab(GameObject prefab)
    {
        Spawn(prefab);
    }

    /// <summary>
    /// Spawns a prefab and returns the instantiated GameObject (for code calls).
    /// </summary>
    public GameObject Spawn(GameObject prefab)
    {
        if (prefab == null)
        {
            Debug.LogWarning("[SpawnInModel] Cannot spawn null prefab.");
            return null;
        }

        PriceCatalog catalog = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.Catalog : null;
        bool house = LandBoundary.IsHouse(catalog != null ? catalog.FindEntry(prefab.name) : null);
        Vector3 target = CalculateTargetPoint(house);
        GameObject instance = Instantiate(prefab, target, Quaternion.identity, modelsContainer);
        instance.name = prefab.name;

        // Scale first, so the search below uses the model's real size
        ApplyScale(instance, prefab);

        // Footprint on the ground (XZ) and where it sits relative to the model's pivot
        Rect footprint = FootprintRect(instance);
        Vector3 pivotToCenter = new Vector3(footprint.center.x - target.x, 0f, footprint.center.y - target.z);
        Vector2 half = footprint.size * 0.5f;

        // Centre the footprint on the free spot
        Vector3 spot = FindNearestOpenSpace(target, half, house);
        instance.transform.position = new Vector3(spot.x, target.y, spot.z) - pivotToCenter;

        // Ensure the model sits flush on the ground based on its bounds (or sunk / raised by the catalog's rule)
        float heightOffset = ModelTransforms.CatalogGroundOffset(prefab.name);
        AlignToBoundsBottom(instance, spot.y + heightOffset);

        // Ensure the model has a collider so mouse clicks can hit and drag it
        EnsureCollider(instance);

        // Attach DraggableModel component so ModelMovement identifies it
        if (!instance.TryGetComponent(out DraggableModel draggable))
        {
            draggable = instance.AddComponent<DraggableModel>();
        }
        draggable.prefabId = prefab.name;
        draggable.heightOffset = heightOffset;

        if ((catalog == null || catalog.FindEntry(prefab.name) == null) && FindPrefab(prefab.name) == null)
        {
            Debug.LogWarning($"[SpawnInModel] '{prefab.name}' is not in the Model Prefabs list or the price catalog, so it can't be rebuilt when loading a blueprint. Add it to the catalog.");
        }

        Debug.Log($"[SpawnInModel] Successfully spawned '{prefab.name}' at: {instance.transform.position}");

        if (ModelMovement.Instance != null)
        {
            ModelMovement.Instance.SelectModel(instance.transform);
        }

        if (autoPickUpOnSpawn && ModelMovement.Instance != null)
        {
            ModelMovement.Instance.StartDragging(instance.transform, instance.transform.position);
        }

        return instance;
    }

    /// <summary>
    /// Spawns a prefab by its index in the modelPrefabs list (appears in Unity UI Button OnClick dropdown).
    /// </summary>
    public void SpawnByIndex(int index)
    {
        if (index < 0 || index >= modelPrefabs.Count)
        {
            Debug.LogWarning($"[SpawnInModel] Index {index} is out of range. List contains {modelPrefabs.Count} prefabs.");
            return;
        }

        Spawn(modelPrefabs[index]);
    }

    /// <summary>
    /// Spawns a prefab by matching its name in the modelPrefabs list (appears in Unity UI Button OnClick dropdown).
    /// </summary>
    public void SpawnByName(string prefabName)
    {
        GameObject found = FindPrefab(prefabName);
        if (found == null)
        {
            Debug.LogWarning($"[SpawnInModel] Prefab named '{prefabName}' not found in the list.");
            return;
        }

        Spawn(found);
    }

    /// <summary>
    /// Finds a prefab in the modelPrefabs list by name (case-insensitive). Returns null if not found.
    /// </summary>
    public GameObject FindPrefab(string prefabName)
    {
        if (string.IsNullOrEmpty(prefabName)) return null;

        GameObject found = modelPrefabs.Find(p => p != null && p.name.Equals(prefabName, System.StringComparison.OrdinalIgnoreCase));
        if (found != null) return found;

        // The model library (price catalog) lists every model in the item catalog
        PriceCatalog catalog = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.Catalog : null;
        PriceCatalogEntry entry = catalog != null ? catalog.FindEntry(prefabName) : null;
        return entry != null ? entry.prefab : null;
    }

    /// <summary>
    /// Spawns a model from the model library by its ID (the catalog cards use this). A model that still has to be
    /// downloaded shows a loading message and appears once it has loaded. Fences, walls and paths start the line
    /// tool instead (drag on the ground to place a row of them).
    /// </summary>
    public void SpawnById(string id)
    {
        PriceCatalog catalog = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.Catalog : null;
        bool asLine = ModelLineBuilder.Instance != null && ModelLineBuilder.Supports(catalog != null ? catalog.FindEntry(id) : null);
        if (!asLine && ModelLineBuilder.Instance != null) ModelLineBuilder.Instance.End();

        ModelLibrary library = ModelLibrary.Instance;
        if (library == null)
        {
            if (asLine)
            {
                GameObject prefab = FindPrefab(id);
                if (prefab != null) ModelLineBuilder.Instance.Begin(id, prefab);
                return;
            }
            SpawnByName(id);
            return;
        }

        if (!library.IsReady(id))
        {
            UINotification.ShowInfo(string.Format(NotificationTexts.ModelLoading, GetDisplayName(id)));
        }

        library.Get(id, prefab =>
        {
            if (this == null) return;
            if (prefab == null)
            {
                UINotification.ShowError(string.Format(NotificationTexts.ModelLoadFailed, GetDisplayName(id)));
                return;
            }
            if (asLine && ModelLineBuilder.Instance != null) ModelLineBuilder.Instance.Begin(id, prefab);
            else Spawn(prefab);
        });
    }

    /// <summary>
    /// A copy of the model scaled like a normal spawn, but not part of the design yet: no DraggableModel, colliders
    /// off, not in the models container (so it isn't priced, saved or clickable). Used for previews.
    /// </summary>
    public GameObject CreatePreview(GameObject prefab, Transform parent)
    {
        GameObject instance = Instantiate(prefab, parent);
        instance.name = prefab.name;
        instance.transform.localPosition = Vector3.zero;
        instance.transform.localRotation = Quaternion.identity;
        instance.SetActive(true);
        ApplyScale(instance, prefab);
        foreach (Collider col in instance.GetComponentsInChildren<Collider>(true)) col.enabled = false;
        return instance;
    }

    /// <summary>
    /// Makes a preview copy a real model of the design: moves it into the models container (keeping where it is),
    /// turns its colliders on and makes it draggable, priced and saved.
    /// </summary>
    public void AddToDesign(GameObject instance, string prefabId)
    {
        instance.transform.SetParent(modelsContainer, true);
        foreach (Collider col in instance.GetComponentsInChildren<Collider>(true)) col.enabled = true;
        EnsureCollider(instance);

        if (!instance.TryGetComponent(out DraggableModel draggable))
        {
            draggable = instance.AddComponent<DraggableModel>();
        }
        draggable.prefabId = prefabId;
        draggable.heightOffset = ModelTransforms.CatalogGroundOffset(prefabId);
        if (!Mathf.Approximately(draggable.heightOffset, 0f)) ModelTransforms.SetElevation(draggable, draggable.heightOffset);
    }

    private static string GetDisplayName(string id)
    {
        PriceCatalog catalog = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.Catalog : null;
        PriceCatalogEntry entry = catalog != null ? catalog.FindEntry(id) : null;
        return entry != null && !string.IsNullOrEmpty(entry.displayName) ? entry.displayName : id;
    }

    /// <summary>
    /// Rebuilds a model from saved blueprint data through the model library, downloading it first if needed.
    /// done gets the new model, or null if it could not be found or loaded.
    /// </summary>
    public void SpawnFromBlueprint(BlueprintModelData data, System.Action<GameObject> done)
    {
        ModelLibrary library = ModelLibrary.Instance;
        if (library == null)
        {
            done?.Invoke(SpawnFromBlueprint(data));
            return;
        }

        library.Get(data.prefabId, prefab =>
        {
            if (prefab == null)
            {
                Debug.LogWarning($"[SpawnInModel] Cannot load '{data.prefabId}': not in the model library.");
            }
            done?.Invoke(prefab != null && this != null ? BuildFromBlueprint(prefab, data) : null);
        });
    }

    /// <summary>
    /// Rebuilds a model from saved blueprint data. Skips placement search and scaling so the model lands where
    /// it was saved; only its height is corrected so it rests on the ground.
    /// </summary>
    public GameObject SpawnFromBlueprint(BlueprintModelData data)
    {
        GameObject prefab = FindPrefab(data.prefabId);
        if (prefab == null)
        {
            Debug.LogWarning($"[SpawnInModel] Cannot load '{data.prefabId}': prefab not found in the Model Prefabs list.");
            return null;
        }

        return BuildFromBlueprint(prefab, data);
    }

    private GameObject BuildFromBlueprint(GameObject prefab, BlueprintModelData data)
    {
        GameObject instance = Instantiate(prefab, modelsContainer);
        instance.name = prefab.name;
        instance.transform.localPosition = data.position;
        instance.transform.localRotation = data.rotation;
        instance.transform.localScale = data.scale;

        // Rest on the ground at the saved height (older blueprints may hold models saved floating above it)
        AlignToBoundsBottom(instance, GroundSurface.HeightAt(instance.transform.position, instance.transform.position.y) + data.heightOffset);

        EnsureCollider(instance);

        if (!instance.TryGetComponent(out DraggableModel draggable))
        {
            draggable = instance.AddComponent<DraggableModel>();
        }
        draggable.prefabId = prefab.name;
        draggable.isLocked = data.isLocked;
        draggable.heightOffset = data.heightOffset;
        if (!string.IsNullOrEmpty(data.uid)) draggable.uid = data.uid;
        draggable.selectedStore = data.selectedStore;
        draggable.useCustomPrice = data.useCustomPrice;
        draggable.customPrice = data.customPrice;
        draggable.materialChoices = MaterialChoices.Copy(data.materialChoices);

        return instance;
    }

    /// <summary>
    /// Where the camera / origin rule wants the new model, moved onto the plot (houses: into the thổ cư).
    /// </summary>
    private Vector3 CalculateTargetPoint(bool house)
    {
        Vector3 candidatePos = defaultOrigin;
        UnityEngine.Camera cam = targetCamera != null ? targetCamera : UnityEngine.Camera.main;

        bool shouldUseCameraRay = false;

        switch (placement)
        {
            case PlacementPreference.CameraViewCenter:
                shouldUseCameraRay = true;
                break;

            case PlacementPreference.OriginIfVisible:
                // Check if the default origin is currently visible on camera
                if (cam != null)
                {
                    Vector3 viewPos = cam.WorldToViewportPoint(defaultOrigin);
                    bool isOriginVisible = viewPos.z > 0 && viewPos.x >= 0f && viewPos.x <= 1f && viewPos.y >= 0f && viewPos.y <= 1f;

                    // If origin is off-screen (user moved away), use the camera raycast
                    shouldUseCameraRay = !isOriginVisible;
                }
                break;

            case PlacementPreference.AlwaysOrigin:
                shouldUseCameraRay = false;
                break;
        }

        // Attempt camera center raycast
        if (shouldUseCameraRay && cam != null)
        {
            Ray centerRay = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            if (GroundSurface.Raycast(centerRay, 500f, out Vector3 groundPoint))
            {
                candidatePos = groundPoint;
            }
            else
            {
                // If camera doesn't point at the ground, cast forward onto a flat ground plane at defaultOrigin.y
                Plane groundPlane = new Plane(Vector3.up, defaultOrigin);
                if (groundPlane.Raycast(centerRay, out float enter))
                {
                    candidatePos = centerRay.GetPoint(Mathf.Min(enter, 30f));
                }
                else
                {
                    candidatePos = defaultOrigin;
                }
            }
        }

        // New models go on the user's plot of land: if the camera looks elsewhere, use the middle of the plot
        LandBoundary land = LandBoundary.Instance;
        if (land != null && !land.ContainsPoint(candidatePos))
        {
            Vector3 center = land.Center;
            candidatePos = new Vector3(center.x, candidatePos.y, center.z);
        }

        // Houses go in the thổ cư (the only part of the plot where they may be built)
        if (house && land != null && land.HasResidential && !land.ResidentialContainsPoint(candidatePos))
        {
            Vector3 center = land.ResidentialCenter;
            candidatePos = new Vector3(center.x, GroundSurface.HeightAt(center, candidatePos.y), center.z);
        }

        return candidatePos;
    }

    /// <summary>
    /// The free spot nearest to center for a footprint of the given half size (XZ), searched in rings out to the far
    /// side of the plot. A spot is free when the footprint (plus the gap) overlaps no placed model and lies inside
    /// the plot (houses: inside the thổ cư while it is on).
    /// - Nothing free on the plot: the nearest free spot off the plot (the plot shows it as outside);
    ///   a house stays at center instead, since it may not be built outside the thổ cư.
    /// - Nothing free at all: center.
    /// </summary>
    private Vector3 FindNearestOpenSpace(Vector3 center, Vector2 half, bool house)
    {
        LandBoundary land = LandBoundary.Instance;
        List<Rect> placed = PlacedFootprints();

        float step = Mathf.Clamp(Mathf.Min(half.x, half.y), Mathf.Max(0.25f, searchStep), 4f);
        float radius = Mathf.Max(maxSearchRadius, PlotReach(land, center) + Mathf.Max(half.x, half.y));

        if (Search(center, half, step, radius, placed, land, house, true, out Vector3 spot)) return spot;
        if (!house && Search(center, half, step, radius, placed, land, house, false, out spot)) return spot;
        return center;
    }

    private bool Search(Vector3 center, Vector2 half, float step, float radius, List<Rect> placed, LandBoundary land,
                        bool house, bool onPlot, out Vector3 spot)
    {
        spot = center;
        if (IsOpenSpace(center, half, placed, land, house, onPlot)) return true;

        for (float r = step; r <= radius + 0.001f; r += step)
        {
            int samples = Mathf.Max(8, Mathf.CeilToInt(2f * Mathf.PI * r / step));
            float start = Random.value * Mathf.PI * 2f; // Spread repeated spawns around instead of always east first
            for (int i = 0; i < samples; i++)
            {
                float angle = start + i * Mathf.PI * 2f / samples;
                Vector3 test = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * r;
                if (!IsOpenSpace(test, half, placed, land, house, onPlot)) continue;
                test.y = GroundSurface.HeightAt(test, center.y);
                spot = test;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// True if a footprint centred at position (half size in XZ) keeps the gap to every placed model and, when
    /// onPlot is set, lies inside the plot (and inside the thổ cư for a house).
    /// Uses the models' footprints, not physics layers, so the check doesn't depend on layer setup.
    /// </summary>
    private bool IsOpenSpace(Vector3 position, Vector2 half, List<Rect> placed, LandBoundary land, bool house, bool onPlot)
    {
        Rect padded = new Rect(position.x - half.x - padding, position.z - half.y - padding,
                               (half.x + padding) * 2f, (half.y + padding) * 2f);
        foreach (Rect other in placed)
        {
            if (padded.Overlaps(other)) return false;
        }

        if (!onPlot || land == null) return true;
        bool inResidential = house && land.HasResidential;
        for (int i = 0; i < 8; i++)
        {
            // Corners and edge midpoints of the footprint
            float sx = i < 4 ? (i == 0 || i == 3 ? -1f : 1f) : (i == 4 ? -1f : i == 5 ? 1f : 0f);
            float sz = i < 4 ? (i < 2 ? -1f : 1f) : (i == 6 ? -1f : i == 7 ? 1f : 0f);
            Vector3 p = new Vector3(position.x + sx * half.x, position.y, position.z + sz * half.y);
            if (inResidential ? !land.ResidentialContainsPoint(p) : !land.ContainsPoint(p)) return false;
        }
        return true;
    }

    /// <summary>
    /// Ground footprints (XZ rectangles) of the placed models.
    /// </summary>
    private static List<Rect> PlacedFootprints()
    {
        List<Rect> rects = new List<Rect>();
        Vector3[] corners = new Vector3[4];
        foreach (DraggableModel model in ModelTransforms.All())
        {
            model.GetFootprint(corners);
            float minX = corners[0].x, maxX = minX, minZ = corners[0].z, maxZ = minZ;
            for (int i = 1; i < 4; i++)
            {
                minX = Mathf.Min(minX, corners[i].x);
                maxX = Mathf.Max(maxX, corners[i].x);
                minZ = Mathf.Min(minZ, corners[i].z);
                maxZ = Mathf.Max(maxZ, corners[i].z);
            }
            rects.Add(Rect.MinMaxRect(minX, minZ, maxX, maxZ));
        }
        return rects;
    }

    /// <summary>
    /// Distance from center to the plot's farthest corner (0 without a plot).
    /// </summary>
    private static float PlotReach(LandBoundary land, Vector3 center)
    {
        float reach = 0f;
        if (land == null) return reach;
        foreach (Vector3 corner in land.Corners)
        {
            reach = Mathf.Max(reach, Vector2.Distance(new Vector2(corner.x, corner.z), new Vector2(center.x, center.z)));
        }
        return reach;
    }

    /// <summary>
    /// The model's footprint on the ground: the XZ extent of its renderers (world space).
    /// </summary>
    private static Rect FootprintRect(GameObject instance)
    {
        Renderer[] renderers = instance.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
        {
            Vector3 p = instance.transform.position;
            return new Rect(p.x - 0.5f, p.z - 0.5f, 1f, 1f);
        }
        Bounds b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
        return Rect.MinMaxRect(b.min.x, b.min.z, b.max.x, b.max.z);
    }

    /// <summary>
    /// Applies scaling based on spawnScaleMultiplier or normalizes to targetHeight.
    /// </summary>
    private void ApplyScale(GameObject instance, GameObject prefab)
    {
        if (useNormalizedTargetHeight)
        {
            Renderer[] renderers = instance.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                Bounds combined = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++)
                {
                    combined.Encapsulate(renderers[i].bounds);
                }

                float currentHeight = combined.size.y;
                if (currentHeight > 0.001f)
                {
                    float factor = targetHeight / currentHeight;
                    instance.transform.localScale = prefab.transform.localScale * factor;
                    return;
                }
            }
        }

        instance.transform.localScale = prefab.transform.localScale * Mathf.Max(0.01f, spawnScaleMultiplier);
    }

    /// <summary>
    /// Adjusts the spawned object's Y position so its lowest bounding point sits directly on the ground.
    /// </summary>
    private void AlignToBoundsBottom(GameObject obj, float groundY)
    {
        Renderer[] renderers = obj.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return;

        Bounds combinedBounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
        {
            combinedBounds.Encapsulate(renderers[i].bounds);
        }

        float bottomY = combinedBounds.min.y;
        float diff = groundY - bottomY;

        obj.transform.position += new Vector3(0f, diff, 0f);
    }

    /// <summary>
    /// Checks if the spawned object has any Colliders; if not, automatically generates a BoxCollider.
    /// </summary>
    private void EnsureCollider(GameObject instance)
    {
        Collider[] colliders = instance.GetComponentsInChildren<Collider>();
        if (colliders.Length == 0)
        {
            Renderer[] renderers = instance.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                Bounds combined = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++)
                {
                    combined.Encapsulate(renderers[i].bounds);
                }

                BoxCollider box = instance.AddComponent<BoxCollider>();
                box.center = instance.transform.InverseTransformPoint(combined.center);
                Vector3 worldSize = combined.size;
                Vector3 lossy = instance.transform.lossyScale;
                box.size = new Vector3(
                    lossy.x != 0f ? Mathf.Abs(worldSize.x / lossy.x) : worldSize.x,
                    lossy.y != 0f ? Mathf.Abs(worldSize.y / lossy.y) : worldSize.y,
                    lossy.z != 0f ? Mathf.Abs(worldSize.z / lossy.z) : worldSize.z
                );
                Debug.Log($"[SpawnInModel] Auto-generated BoxCollider for '{instance.name}' to enable dragging.");
            }
        }
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(defaultOrigin + Vector3.up * 0.5f, padding);
    }
#endif
}
