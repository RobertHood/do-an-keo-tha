using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// A ring of distant mountains around the flat ground, plus fog that fades the ground and the mountains together
/// (same fog on both, so the foot of the mountains meets the ground without a seam), so the edge of the world never
/// shows.
/// - One generated mesh (one draw call, vertex colors, no textures, no collider): models, grass, paths and the land
///   tools never see it. It is rebuilt from the settings below and is not saved in the scene file.
/// - Runs in edit mode too, so it can be seen and tuned in the Scene view. Add it with
///   Tools > Suburbsim > Build Mountain Ring and Fog (then save the scene); delete the object to remove it (the fog
///   is turned off with it).
/// - In Play: hidden with the fog off in the 2D plan view; the fog distances grow with the camera's height so the
///   ground under a high camera isn't fogged.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
[AddComponentMenu("Environment/Mountain Ring")]
public class MountainRing : MonoBehaviour
{
    [Header("Ring (m, around this object's position)")]
    [Tooltip("Where the mountains start. Keep it well outside the area people build on.")]
    [SerializeField] private float innerRadius = 450f;
    [Tooltip("Where the mountains end. Keep it below the camera's far clip plane.")]
    [SerializeField] private float outerRadius = 900f;
    [SerializeField, Range(64, 1024)] private int segments = 512;
    [SerializeField, Range(4, 96)] private int rows = 48;

    [Header("Shape")]
    [Tooltip("Height of the lowest hills (m).")]
    [SerializeField] private float minHeight = 25f;
    [Tooltip("Extra height of the tallest peaks (m).")]
    [SerializeField] private float maxHeight = 180f;
    [Tooltip("Size of the mountains: larger = wider mountains.")]
    [SerializeField] private float featureSize = 220f;
    [Tooltip("0 = round hills, 1 = sharp ridges.")]
    [SerializeField, Range(0f, 1f)] private float ridges = 0.3f;
    [Tooltip("How much the height changes around the ring (0 = an even wall, 1 = low gaps between big massifs).")]
    [SerializeField, Range(0f, 1f)] private float variation = 0.6f;
    [SerializeField] private int seed = 7;

    [Header("Colors")]
    [SerializeField] private Color forestColor = new Color(0.17f, 0.27f, 0.13f);
    [SerializeField] private Color highlandColor = new Color(0.30f, 0.37f, 0.22f);
    [SerializeField] private Color rockColor = new Color(0.42f, 0.41f, 0.38f);
    [Tooltip("Color of the distance haze and the fog. Match it to the sky at the horizon.")]
    [SerializeField] private Color hazeColor = new Color(0.74f, 0.80f, 0.87f);
    [Tooltip("Extra haze baked on the nearest / farthest mountains, on top of the fog (0 = none, 1 = only haze).")]
    [SerializeField] private Vector2 haze = new Vector2(0f, 0.2f);

    [Header("Fog (ground, models and mountains)")]
    [SerializeField] private bool fog = true;
    [Tooltip("Fog starts at this distance (m) from the camera.")]
    [SerializeField] private float fogStart = 100f;
    [Tooltip("Fog is full at this distance (m). The ground past the mountains is hidden by it.")]
    [SerializeField] private float fogEnd = 900f;
    [Tooltip("Most fog the mountains get (0..1), so the far ranges keep their shape.")]
    [SerializeField, Range(0f, 1f)] private float mountainFogLimit = 0.5f;

    [Header("Play mode")]
    [Tooltip("Keep the ring centered under the camera (the mountains never get closer).")]
    [SerializeField] private bool followCamera = false;

    private const string MeshName = "Mountain Ring (generated)";
    private const string MaterialName = "Mountains (generated)";

    private Mesh mesh;
    private Material material;
    private bool fogApplied;

    private void OnEnable()
    {
        Rebuild();
        ApplyFog(0f);
        if (Application.isPlaying) EnsureFarClip();
    }

    private void OnDisable()
    {
        if (fogApplied)
        {
            RenderSettings.fog = false;
            fogApplied = false;
        }
    }

    private void OnDestroy()
    {
        DestroyAsset(mesh);
        DestroyAsset(material);
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        innerRadius = Mathf.Max(10f, innerRadius);
        outerRadius = Mathf.Max(innerRadius + 10f, outerRadius);
        featureSize = Mathf.Max(10f, featureSize);
        fogEnd = Mathf.Max(fogStart + 1f, fogEnd);

        // Rebuilding inside OnValidate isn't allowed for everything; do it right after
        EditorApplication.delayCall += () =>
        {
            if (this == null || !isActiveAndEnabled) return;
            Rebuild();
            ApplyFog(0f);
        };
    }
#endif

    private void LateUpdate()
    {
        if (!Application.isPlaying) return;

        UnityEngine.Camera cam = UnityEngine.Camera.main;
        bool plan = PlanView.Is2D;
        MeshRenderer r = GetComponent<MeshRenderer>();
        if (r.enabled == plan) r.enabled = !plan;

        if (cam != null && followCamera && !plan)
        {
            Vector3 p = transform.position;
            transform.position = new Vector3(cam.transform.position.x, p.y, cam.transform.position.z);
        }

        if (ViewportEnvironmentMode.IsGridMode) return; // The grid mode hides the ring and sets its own fog

        if (plan)
        {
            if (fogApplied) RenderSettings.fog = false;
            return;
        }

        float height = cam != null ? Mathf.Max(0f, cam.transform.position.y - transform.position.y) : 0f;
        ApplyFog(height);
    }

    /// <summary>
    /// Sets the scene fog; extra pushes it away for a high camera (fog is by depth, the ground is deeper below it).
    /// </summary>
    private void ApplyFog(float extra)
    {
        if (!fog)
        {
            if (fogApplied) RenderSettings.fog = false;
            fogApplied = false;
            return;
        }

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = hazeColor;
        RenderSettings.fogStartDistance = fogStart + extra;
        RenderSettings.fogEndDistance = fogEnd + extra;
        fogApplied = true;
    }

    /// <summary>
    /// Makes sure the main camera draws as far as the back of the ring.
    /// </summary>
    private void EnsureFarClip()
    {
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        float needed = outerRadius + 150f;
        if (cam != null && cam.farClipPlane < needed) cam.farClipPlane = needed;
    }

    /// <summary>
    /// Smallest far clip plane the camera needs to see the whole ring (used by the editor menu).
    /// </summary>
    public float RequiredFarClip => outerRadius + 150f;

    [ContextMenu("Rebuild")]
    public void Rebuild()
    {
        Shader shader = Resources.Load<Shader>("SuburbsimMountains");
        if (shader == null || !shader.isSupported)
        {
            Debug.LogWarning("[MountainRing] Mountain shader missing or not supported: mountains are off.");
            return;
        }

        MeshFilter filter = GetComponent<MeshFilter>();
        MeshRenderer r = GetComponent<MeshRenderer>();

        // After a script reload in the editor the fields are empty but the generated mesh and material are still
        // on the components: reuse them instead of leaking new ones
        if (material == null && r.sharedMaterial != null && r.sharedMaterial.name == MaterialName) material = r.sharedMaterial;
        if (mesh == null && filter.sharedMesh != null && filter.sharedMesh.name == MeshName) mesh = filter.sharedMesh;

        if (material == null)
        {
            material = new Material(shader) { name = MaterialName, hideFlags = HideFlags.DontSave };
        }
        material.SetColor("_HazeColor", hazeColor);
        material.SetFloat("_MaxFog", mountainFogLimit);

        if (mesh == null)
        {
            mesh = new Mesh { name = MeshName, hideFlags = HideFlags.DontSave };
        }
        BuildMesh(mesh);

        filter.hideFlags = HideFlags.NotEditable;
        filter.sharedMesh = mesh;

        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.allowOcclusionWhenDynamic = false;
    }

    private void BuildMesh(Mesh target)
    {
        int columns = segments;
        int ringCount = rows + 1;
        int count = columns * ringCount;

        Vector3[] vertices = new Vector3[count];
        float[] height01 = new float[count];
        float[] distance01 = new float[count];

        Random.State oldState = Random.state;
        Random.InitState(seed);
        Vector2 offset = new Vector2(Random.Range(-5000f, 5000f), Random.Range(-5000f, 5000f));
        Vector2 massifOffset = new Vector2(Random.Range(-500f, 500f), Random.Range(-500f, 500f));
        Random.state = oldState;

        // Height of each column around the ring: big massifs with lower gaps between them. Sampled on a circle so
        // the start and the end of the ring match
        float[] massif = new float[columns];
        for (int col = 0; col < columns; col++)
        {
            float angle = col / (float)columns * Mathf.PI * 2f;
            float n = Mathf.PerlinNoise(massifOffset.x + Mathf.Cos(angle) * 1.6f, massifOffset.y + Mathf.Sin(angle) * 1.6f);
            massif[col] = Mathf.Lerp(1f, Mathf.Lerp(0.3f, 1.15f, Smooth(0.2f, 0.8f, n)), variation);
        }

        float peak = Mathf.Max(1f, minHeight + maxHeight);
        for (int row = 0; row < ringCount; row++)
        {
            float t = row / (float)rows;
            t = t * t * (3f - 2f * t) * 0.35f + t * 0.65f; // A little denser at the foot and the back
            float radius = Mathf.Lerp(innerRadius, outerRadius, t);

            // Rises from the foot, farther ranges are taller, and the back slopes down to the ground so a high
            // camera doesn't see a cut-off edge
            float envelope = Smooth(0f, 0.3f, t) * Mathf.Lerp(0.55f, 1f, Smooth(0.15f, 0.8f, t)) * (1f - Smooth(0.88f, 1f, t));

            for (int col = 0; col < columns; col++)
            {
                float angle = col / (float)columns * Mathf.PI * 2f;
                float x = Mathf.Cos(angle) * radius;
                float z = Mathf.Sin(angle) * radius;

                float shape = Shape(x + offset.x, z + offset.y);
                float h = envelope * massif[col] * (minHeight + maxHeight * Mathf.Pow(shape, 1.4f));
                if (row == 0 || row == rows) h = -1f; // Foot and back just under the ground so there is no gap

                int i = row * columns + col;
                vertices[i] = new Vector3(x, h, z);
                height01[i] = Mathf.Clamp01(h / peak);
                distance01[i] = t;
            }
        }

        // Rows go outwards and columns wrap around, so there is no seam where the ring closes
        int[] triangles = new int[columns * rows * 6];
        int k = 0;
        for (int row = 0; row < rows; row++)
        {
            for (int col = 0; col < columns; col++)
            {
                int next = (col + 1) % columns;
                int a = row * columns + col;
                int b = row * columns + next;
                int c = (row + 1) * columns + col;
                int d = (row + 1) * columns + next;
                // Faces point up / inwards, towards the camera in the middle
                triangles[k++] = a; triangles[k++] = b; triangles[k++] = c;
                triangles[k++] = b; triangles[k++] = d; triangles[k++] = c;
            }
        }

        target.Clear();
        target.indexFormat = count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        target.vertices = vertices;
        target.triangles = triangles;
        target.RecalculateNormals();

        // Colors from height and slope; alpha = extra haze from distance (the fog adds the rest in the shader)
        Vector3[] normals = target.normals;
        Color[] colors = new Color[count];
        for (int i = 0; i < count; i++)
        {
            float slope = 1f - Mathf.Clamp01(normals[i].y);
            Color c = Color.Lerp(forestColor, highlandColor, Smooth(0.25f, 0.8f, height01[i]));
            c = Color.Lerp(c, rockColor, Smooth(0.35f, 0.65f, slope) * Smooth(0.2f, 0.6f, height01[i]));
            float tint = Mathf.PerlinNoise(vertices[i].x * 0.02f + 31.7f, vertices[i].z * 0.02f + 11.3f);
            c *= Mathf.Lerp(0.88f, 1.1f, tint);

            c.a = Mathf.Clamp01(Mathf.Lerp(haze.x, haze.y, distance01[i]) * (1f - 0.3f * height01[i]));
            colors[i] = c;
        }
        target.colors = colors;
        target.RecalculateBounds();
    }

    /// <summary>
    /// 0..1 mountain shape at a point: soft hills mixed with sharp ridges.
    /// </summary>
    private float Shape(float x, float z)
    {
        float scale = 1f / featureSize;
        float hills = 0f, ridged = 0f, amplitude = 1f, total = 0f, frequency = scale;
        for (int octave = 0; octave < 5; octave++)
        {
            float n = Mathf.PerlinNoise(x * frequency + octave * 17.1f, z * frequency - octave * 9.3f);
            hills += n * amplitude;
            ridged += (1f - Mathf.Abs(n * 2f - 1f)) * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
            frequency *= 2.05f;
        }
        hills /= total;
        ridged /= total;
        return Mathf.Clamp01(Mathf.Lerp(hills, ridged * ridged, ridges) * 1.25f - 0.12f);
    }

    private static float Smooth(float from, float to, float value)
    {
        float t = Mathf.Clamp01((value - from) / (to - from));
        return t * t * (3f - 2f * t);
    }

    private static void DestroyAsset(Object asset)
    {
        if (asset == null) return;
        if (Application.isPlaying) Destroy(asset);
        else DestroyImmediate(asset);
    }
}
