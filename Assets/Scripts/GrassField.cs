using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Cheap 3D grass on the ground around where the camera is looking.
/// - The grass is split into small square chunks (one mesh and one draw call each, all sharing one material so
///   the SRP Batcher batches them). Chunks are built around the "grass center" (the ground point the camera looks
///   at) and recycled as it moves, so the cost stays the same however big the field is.
/// - Each chunk is filled with tufts of 3 single-triangle blades. Positions come from a seed per chunk, so the same
///   spot always has the same grass. Near the center extra "detail" tufts are added; the shader shrinks them and
///   then all blades into the ground towards the edge, so there is no visible border or popping.
/// - Wind, colors and the fade are done in the shader (Shaders/Resources/SuburbsimGrass.shader). Blades don't cast
///   shadows, but receive the sun's shadow.
/// - No grass grows under houses, paths and ponds: their footprints are cut out, and the chunks are rebuilt after
///   a model is added, moved or deleted.
/// Created at runtime when Play starts if the scene has a ground plane; no scene setup needed.
/// </summary>
[AddComponentMenu("Environment/Grass Field")]
public class GrassField : MonoBehaviour
{
    [Header("Area")]
    [Tooltip("Grass is drawn up to this distance (m) from the point the camera looks at.")]
    [SerializeField] private float radius = 32f;
    [Tooltip("The last metres of the radius where the blades shrink into the ground.")]
    [SerializeField] private float fadeWidth = 9f;
    [Tooltip("Extra (detail) tufts are added up to this distance from the center.")]
    [SerializeField] private float detailRadius = 15f;
    [SerializeField] private float chunkSize = 6f;
    [Tooltip("The grass center is never further than this from the camera (looking far ahead).")]
    [SerializeField] private float maxLookDistance = 40f;
    [Tooltip("No grass is drawn while the camera is higher than this above the ground (blades are too small to see).")]
    [SerializeField] private float maxCameraHeight = 70f;

    [Header("Density (tufts of 3 blades per m²)")]
    [SerializeField] private float baseDensity = 5f;
    [SerializeField] private float detailDensity = 14f;

    [Header("Blades")]
    [SerializeField] private Vector2 bladeHeight = new Vector2(0.16f, 0.34f);
    [SerializeField] private Vector2 bladeWidth = new Vector2(0.035f, 0.06f);
    [SerializeField] private Color rootColor = new Color(0.20f, 0.34f, 0.12f);
    [SerializeField] private Color tipColor = new Color(0.56f, 0.70f, 0.30f);
    [SerializeField] private float windStrength = 0.07f;

    [Header("Updates")]
    [Tooltip("At most this many chunks are rebuilt per frame.")]
    [SerializeField] private int rebuildsPerFrame = 4;
    [Tooltip("Extra space (m) kept free of grass around houses, paths and ponds.")]
    [SerializeField] private float footprintMargin = 0.1f;

    private class Chunk
    {
        public Vector2Int coord;
        public GameObject gameObject;
        public Mesh mesh;
        public MeshRenderer renderer;
        public bool detail;
        public bool dirty;
        public float distance;
    }

    private struct Footprint
    {
        public Vector2 center;
        public Vector2 axisX;
        public Vector2 axisZ;
        public Vector2 half;
        public Vector2 min;
        public Vector2 max;

        public bool Contains(Vector2 p)
        {
            Vector2 d = p - center;
            return Mathf.Abs(Vector2.Dot(d, axisX)) <= half.x && Mathf.Abs(Vector2.Dot(d, axisZ)) <= half.y;
        }
    }

    private static readonly int GrassCenterId = Shader.PropertyToID("_GrassCenter");

    private readonly Dictionary<Vector2Int, Chunk> chunks = new Dictionary<Vector2Int, Chunk>();
    private readonly Stack<Chunk> pool = new Stack<Chunk>();
    private readonly List<Chunk> dirtyList = new List<Chunk>();
    private readonly List<Vector2Int> toRemove = new List<Vector2Int>();
    private readonly HashSet<Vector2Int> needed = new HashSet<Vector2Int>();
    private readonly List<Footprint> footprints = new List<Footprint>();
    private readonly List<Footprint> chunkFootprints = new List<Footprint>();

    private readonly List<Vector3> vertices = new List<Vector3>();
    private readonly List<Color32> colors = new List<Color32>();
    private readonly List<Vector2> uvs = new List<Vector2>();
    private readonly List<int> triangles = new List<int>();

    private Material material;
    private Transform root;
    private float groundY;
    private Vector2 center;
    private Vector2 lastLayoutCenter = new Vector2(float.MaxValue, float.MaxValue);
    private int footprintSignature;
    private float nextFootprintCheck;
    private bool hidden;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateIfMissing()
    {
        if (FindAnyObjectByType<GrassField>(FindObjectsInactive.Include) != null) return;
        if (FindAnyObjectByType<Camera>() == null) return; // Only in the designer scene
        new GameObject("GrassField").AddComponent<GrassField>();
    }

    private void Start()
    {
        bool hasGround = FindGround(out groundY, out Texture groundTexture);
        Shader shader = Resources.Load<Shader>("SuburbsimGrass");
        if (!hasGround || shader == null || !shader.isSupported)
        {
            Debug.LogWarning("[GrassField] No ground plane or grass shader: grass is off.");
            enabled = false;
            return;
        }

        material = new Material(shader) { name = "Grass (runtime)", enableInstancing = false };
        material.SetColor("_BaseColor", rootColor);
        material.SetColor("_TipColor", tipColor);
        material.SetFloat("_WindStrength", windStrength);
        material.SetFloat("_FadeEnd", radius);
        material.SetFloat("_FadeStart", Mathf.Max(0f, radius - fadeWidth));
        material.SetFloat("_DetailEnd", detailRadius);
        material.SetFloat("_DetailStart", Mathf.Max(0f, detailRadius - fadeWidth * 0.6f));
        if (groundTexture != null) material.SetTexture("_GroundMap", groundTexture);
        else material.SetFloat("_GroundBlend", 0f);

        root = new GameObject("Grass Chunks").transform;
        root.SetParent(transform, false);
    }

    private void OnDestroy()
    {
        foreach (Chunk c in chunks.Values) DestroyChunk(c);
        while (pool.Count > 0) DestroyChunk(pool.Pop());
        if (material != null) Destroy(material);
    }

    private void LateUpdate()
    {
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        if (cam == null || material == null) return;

        // No grass in the 2D plan or the grid mode
        bool tooHigh = cam.transform.position.y - groundY > maxCameraHeight || PlanView.Is2D || ViewportEnvironmentMode.IsGridMode;
        if (tooHigh != hidden)
        {
            hidden = tooHigh;
            root.gameObject.SetActive(!hidden);
        }
        if (hidden) return;

        center = FindCenter(cam);
        material.SetVector(GrassCenterId, new Vector4(center.x, center.y, 0f, 0f));

        CheckFootprints();

        if ((center - lastLayoutCenter).sqrMagnitude > 0.25f)
        {
            lastLayoutCenter = center;
            UpdateLayout();
        }

        RebuildDirty();
    }

    // ------------------------------------------------------------------ layout

    private Vector2 FindCenter(UnityEngine.Camera cam)
    {
        Vector3 p = cam.transform.position;
        Vector3 f = cam.transform.forward;
        Vector2 camXZ = new Vector2(p.x, p.z);
        Vector2 flat = new Vector2(f.x, f.z);

        if (f.y < -0.01f)
        {
            float t = (groundY - p.y) / f.y;
            Vector2 hit = new Vector2(p.x + f.x * t, p.z + f.z * t);
            Vector2 offset = hit - camXZ;
            return camXZ + Vector2.ClampMagnitude(offset, maxLookDistance);
        }

        return flat.sqrMagnitude > 0.0001f ? camXZ + flat.normalized * 10f : camXZ;
    }

    private float DistanceToChunk(Vector2Int coord)
    {
        float minX = coord.x * chunkSize;
        float minZ = coord.y * chunkSize;
        float dx = Mathf.Max(minX - center.x, 0f, center.x - (minX + chunkSize));
        float dz = Mathf.Max(minZ - center.y, 0f, center.y - (minZ + chunkSize));
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private void UpdateLayout()
    {
        needed.Clear();
        int x0 = Mathf.FloorToInt((center.x - radius) / chunkSize);
        int x1 = Mathf.FloorToInt((center.x + radius) / chunkSize);
        int z0 = Mathf.FloorToInt((center.y - radius) / chunkSize);
        int z1 = Mathf.FloorToInt((center.y + radius) / chunkSize);

        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                Vector2Int coord = new Vector2Int(x, z);
                float distance = DistanceToChunk(coord);
                if (distance > radius) continue;
                needed.Add(coord);

                bool detail = distance <= detailRadius;
                if (!chunks.TryGetValue(coord, out Chunk chunk))
                {
                    chunk = Acquire(coord);
                    chunk.detail = detail;
                    chunk.dirty = true;
                    chunks.Add(coord, chunk);
                }
                else if (chunk.detail != detail)
                {
                    chunk.detail = detail;
                    chunk.dirty = true;
                }
                chunk.distance = distance;
            }
        }

        toRemove.Clear();
        foreach (KeyValuePair<Vector2Int, Chunk> pair in chunks)
        {
            if (!needed.Contains(pair.Key)) toRemove.Add(pair.Key);
        }
        foreach (Vector2Int coord in toRemove)
        {
            Release(chunks[coord]);
            chunks.Remove(coord);
        }
    }

    private void RebuildDirty()
    {
        dirtyList.Clear();
        foreach (Chunk chunk in chunks.Values)
        {
            if (chunk.dirty) dirtyList.Add(chunk);
        }
        if (dirtyList.Count == 0) return;

        dirtyList.Sort((a, b) => a.distance.CompareTo(b.distance));
        int count = Mathf.Min(rebuildsPerFrame, dirtyList.Count);
        for (int i = 0; i < count; i++) Build(dirtyList[i]);
    }

    private Chunk Acquire(Vector2Int coord)
    {
        Chunk chunk = pool.Count > 0 ? pool.Pop() : CreateChunk();
        chunk.coord = coord;
        chunk.gameObject.transform.position = new Vector3(coord.x * chunkSize, groundY, coord.y * chunkSize);
        chunk.renderer.enabled = false; // Until its mesh is built for this spot
        chunk.gameObject.SetActive(true);
        return chunk;
    }

    private void Release(Chunk chunk)
    {
        chunk.gameObject.SetActive(false);
        chunk.dirty = false;
        pool.Push(chunk);
    }

    private Chunk CreateChunk()
    {
        GameObject go = new GameObject("Grass Chunk", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(root, false);

        Mesh mesh = new Mesh { name = "Grass Chunk" };
        mesh.MarkDynamic();
        go.GetComponent<MeshFilter>().sharedMesh = mesh;

        MeshRenderer r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = true;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        r.allowOcclusionWhenDynamic = false;

        return new Chunk { gameObject = go, mesh = mesh, renderer = r };
    }

    private static void DestroyChunk(Chunk chunk)
    {
        if (chunk.mesh != null) Destroy(chunk.mesh);
        if (chunk.gameObject != null) Destroy(chunk.gameObject);
    }

    // ------------------------------------------------------------------ mesh

    private void Build(Chunk chunk)
    {
        chunk.dirty = false;
        vertices.Clear();
        colors.Clear();
        uvs.Clear();
        triangles.Clear();

        float area = chunkSize * chunkSize;
        int baseCount = Mathf.RoundToInt(area * baseDensity);
        int total = chunk.detail ? Mathf.Max(baseCount, Mathf.RoundToInt(area * detailDensity)) : baseCount;
        Vector2 origin = new Vector2(chunk.coord.x * chunkSize, chunk.coord.y * chunkSize);

        chunkFootprints.Clear();
        foreach (Footprint fp in footprints)
        {
            if (fp.max.x >= origin.x && fp.min.x <= origin.x + chunkSize &&
                fp.max.y >= origin.y && fp.min.y <= origin.y + chunkSize)
            {
                chunkFootprints.Add(fp);
            }
        }

        // Same seed for the same spot; every tuft draws the same amount of random numbers, so tuft i is
        // identical whether or not the chunk has its detail tufts
        uint state = Hash(chunk.coord);
        for (int i = 0; i < total; i++)
        {
            float lx = Next(ref state) * chunkSize;
            float lz = Next(ref state) * chunkSize;
            float yaw = Next(ref state) * Mathf.PI * 2f;
            byte tint = (byte)(Next(ref state) * 255f);
            byte phase = (byte)(Next(ref state) * 255f);
            byte detail = (byte)(i >= baseCount ? 255 : 0);

            bool blocked = false;
            Vector2 world = new Vector2(origin.x + lx, origin.y + lz);
            for (int f = 0; f < chunkFootprints.Count; f++)
            {
                if (chunkFootprints[f].Contains(world))
                {
                    blocked = true;
                    break;
                }
            }

            for (int b = 0; b < 3; b++)
            {
                float angle = yaw + b * 2.0944f + (Next(ref state) - 0.5f) * 0.6f;
                float spread = Next(ref state) * 0.07f;
                float height = Mathf.Lerp(bladeHeight.x, bladeHeight.y, Next(ref state));
                float width = Mathf.Lerp(bladeWidth.x, bladeWidth.y, Next(ref state));
                float lean = (0.15f + Next(ref state) * 0.35f) * height;
                if (blocked) continue;

                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                Vector3 rootPos = new Vector3(lx + cos * spread, 0f, lz + sin * spread);
                Vector3 side = new Vector3(-sin, 0f, cos) * (width * 0.5f);
                Vector3 tip = rootPos + new Vector3(cos * lean, height, sin * lean);

                int start = vertices.Count;
                vertices.Add(rootPos - side);
                vertices.Add(rootPos + side);
                vertices.Add(tip);

                Vector2 rootUv = new Vector2(rootPos.x, rootPos.z);
                Color32 rootColor32 = new Color32(0, tint, phase, detail);
                colors.Add(rootColor32);
                colors.Add(rootColor32);
                colors.Add(new Color32(255, tint, phase, detail));
                uvs.Add(rootUv);
                uvs.Add(rootUv);
                uvs.Add(rootUv);

                triangles.Add(start);
                triangles.Add(start + 1);
                triangles.Add(start + 2);
            }
        }

        Mesh mesh = chunk.mesh;
        mesh.Clear();
        mesh.indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(vertices);
        mesh.SetColors(colors);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0, false);
        // Room for the wind sway
        mesh.bounds = new Bounds(new Vector3(chunkSize * 0.5f, bladeHeight.y * 0.5f, chunkSize * 0.5f),
                                 new Vector3(chunkSize + 1f, bladeHeight.y + 0.5f, chunkSize + 1f));
        chunk.renderer.enabled = vertices.Count > 0;
    }

    private static uint Hash(Vector2Int c)
    {
        unchecked
        {
            uint h = (uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ 0x9E3779B9u;
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            return h == 0 ? 1u : h;
        }
    }

    // xorshift32, 0..1
    private static float Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFFFF) / 16777216f;
    }

    // ------------------------------------------------------------------ footprints

    /// <summary>
    /// Re-reads the footprints of houses, paths and ponds a few times a second (not while one is being dragged)
    /// and rebuilds the grass if any of them changed.
    /// </summary>
    private void CheckFootprints()
    {
        if (Time.unscaledTime < nextFootprintCheck) return;
        nextFootprintCheck = Time.unscaledTime + 0.25f;
        if (ModelMovement.Instance != null && ModelMovement.Instance.IsDragging) return;

        ModelEstPrice prices = ModelEstPrice.Instance;
        footprints.Clear();
        int signature = 17;
        if (prices != null)
        {
            foreach (DraggableModel model in prices.Items)
            {
                if (model == null || !BlocksGrass(prices.FindEntry(model))) continue;

                Transform t = model.transform;
                Bounds local = GizmoUtility.GetLocalBounds(t);
                Vector3 scale = t.lossyScale;
                Vector3 c = t.TransformPoint(local.center);
                Vector2 axisX = new Vector2(t.right.x, t.right.z).normalized;
                Vector2 axisZ = new Vector2(t.forward.x, t.forward.z).normalized;
                Vector2 half = new Vector2(local.extents.x * Mathf.Abs(scale.x), local.extents.z * Mathf.Abs(scale.z))
                               + Vector2.one * footprintMargin;
                float reach = half.magnitude;

                footprints.Add(new Footprint
                {
                    center = new Vector2(c.x, c.z),
                    axisX = axisX,
                    axisZ = axisZ,
                    half = half,
                    min = new Vector2(c.x - reach, c.z - reach),
                    max = new Vector2(c.x + reach, c.z + reach),
                });

                unchecked
                {
                    signature = signature * 31 + Mathf.RoundToInt(c.x * 20f);
                    signature = signature * 31 + Mathf.RoundToInt(c.z * 20f);
                    signature = signature * 31 + Mathf.RoundToInt(axisX.x * 1000f);
                    signature = signature * 31 + Mathf.RoundToInt(axisX.y * 1000f);
                    signature = signature * 31 + Mathf.RoundToInt(half.x * 20f);
                    signature = signature * 31 + Mathf.RoundToInt(half.y * 20f);
                }
            }
        }

        if (signature == footprintSignature) return;
        footprintSignature = signature;
        foreach (Chunk chunk in chunks.Values) chunk.dirty = true;
    }

    private static bool BlocksGrass(PriceCatalogEntry entry)
    {
        return entry != null && (entry.category == ModelCategory.House || entry.category == ModelCategory.PathWater ||
                                 entry.category == ModelCategory.Pond);
    }

    /// <summary>
    /// Height of the flat ground and its main texture (tints the blades): the ground terrain if there is one (its
    /// first layer, the lawn), else the ground plane.
    /// </summary>
    private static bool FindGround(out float y, out Texture texture)
    {
        y = 0f;
        texture = null;
        Collider[] colliders = FindObjectsByType<Collider>(FindObjectsInactive.Exclude);
        foreach (Collider col in colliders)
        {
            if (!col.enabled || !(col is TerrainCollider) || !GroundSurface.IsGround(col)) continue;
            if (!col.TryGetComponent(out Terrain terrain) || terrain.terrainData == null) continue;

            y = terrain.transform.position.y; // Flat terrain
            TerrainLayer[] layers = terrain.terrainData.terrainLayers;
            texture = layers.Length > 0 && layers[0] != null ? layers[0].diffuseTexture : null;
            return true;
        }
        foreach (Collider col in colliders)
        {
            if (!col.enabled || !GroundSurface.IsGround(col) || !col.TryGetComponent(out Renderer r)) continue;

            y = r.bounds.max.y;
            Material m = r.sharedMaterial;
            texture = m != null && m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : m != null ? m.mainTexture : null;
            return true;
        }
        return false;
    }
}
