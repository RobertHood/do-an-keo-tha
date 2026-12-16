using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Paints the flat ground terrain so it looks like a real plot of land: lawn everywhere, with patches of lusher
/// grass, worn thin grass and a few bare soil spots, laid out by world-space noise.
/// - The terrain stays perfectly flat (its collider too), so model placement and the grass work as before; only the
///   textures change. Layers: 0 = lawn, 1 = lush grass, 2 = worn grass, 3 = bare soil.
/// - Painting happens in the editor when a setting changes and is saved in the terrain data asset, so nothing is
///   computed at runtime. Add it with Tools > Suburbsim > Build Ground Terrain (then save the scene).
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
[RequireComponent(typeof(Terrain))]
[AddComponentMenu("Environment/Ground Terrain")]
public class GroundTerrain : MonoBehaviour
{
    [Header("Patches (the rest is lawn)")]
    [Tooltip("Share of the ground covered by lusher, darker grass.")]
    [SerializeField, Range(0f, 1f)] private float lushCover = 0.4f;
    [Tooltip("How strongly the lusher grass shows (1 = fully replaces the lawn).")]
    [SerializeField, Range(0f, 1f)] private float lushStrength = 0.45f;
    [Tooltip("Share of the ground covered by worn, thin grass.")]
    [SerializeField, Range(0f, 1f)] private float wornCover = 0.05f;
    [Tooltip("How strongly the worn grass shows (1 = fully replaces the lawn).")]
    [SerializeField, Range(0f, 1f)] private float wornStrength = 0.6f;
    [Tooltip("Share of the ground that is bare soil (inside the worn areas).")]
    [SerializeField, Range(0f, 1f)] private float soilCover = 0.008f;
    [Tooltip("Typical size of a patch (m).")]
    [SerializeField] private float patchSize = 40f;
    [Tooltip("0 = hard patch edges, 1 = very soft.")]
    [SerializeField, Range(0.05f, 1f)] private float softness = 0.7f;
    [SerializeField] private int seed = 11;

    private const int LayerCount = 4;

#if UNITY_EDITOR
    private void OnValidate()
    {
        patchSize = Mathf.Max(2f, patchSize);
        EditorApplication.delayCall += () =>
        {
            if (this == null || !isActiveAndEnabled || Application.isPlaying) return;
            Repaint();
        };
    }
#endif

    /// <summary>
    /// Repaints the terrain's layer weights from the settings.
    /// </summary>
    [ContextMenu("Repaint")]
    public void Repaint()
    {
        Terrain terrain = GetComponent<Terrain>();
        TerrainData data = terrain != null ? terrain.terrainData : null;
        if (data == null || data.alphamapLayers < LayerCount)
        {
            Debug.LogWarning("[GroundTerrain] The terrain needs 4 layers (lawn, lush grass, worn grass, soil).");
            return;
        }

        int res = data.alphamapResolution;
        Vector3 size = data.size;
        Vector3 origin = transform.position;

        System.Random random = new System.Random(seed);
        Vector2 o1 = new Vector2(random.Next(-9999, 9999), random.Next(-9999, 9999));
        Vector2 o2 = new Vector2(random.Next(-9999, 9999), random.Next(-9999, 9999));
        Vector2 o3 = new Vector2(random.Next(-9999, 9999), random.Next(-9999, 9999));

        int count = res * res;
        float[] lush = new float[count];
        float[] worn = new float[count];
        float[] soil = new float[count];
        for (int z = 0; z < res; z++)
        {
            float wz = origin.z + (z + 0.5f) / res * size.z;
            for (int x = 0; x < res; x++)
            {
                float wx = origin.x + (x + 0.5f) / res * size.x;
                int i = z * res + x;
                lush[i] = Fbm(wx / patchSize + o1.x, wz / patchSize + o1.y);
                worn[i] = Fbm(wx / (patchSize * 0.6f) + o2.x, wz / (patchSize * 0.6f) + o2.y);
                // Soil shows up inside the worn areas, in smaller spots
                soil[i] = worn[i] * 0.55f + Fbm(wx / (patchSize * 0.22f) + o3.x, wz / (patchSize * 0.22f) + o3.y) * 0.45f;
            }
        }

        // Thresholds from the actual values, so each cover setting is the real share of the ground
        Mask(lush, lushCover);
        Mask(worn, wornCover);
        Mask(soil, soilCover);

        float[,,] map = new float[res, res, data.alphamapLayers];
        for (int z = 0; z < res; z++)
        {
            for (int x = 0; x < res; x++)
            {
                int i = z * res + x;
                float s = soil[i] * wornStrength;
                float w = worn[i] * wornStrength * (1f - s);
                float l = lush[i] * lushStrength * (1f - worn[i]) * (1f - s);
                map[z, x, 0] = Mathf.Max(0f, 1f - s - w - l);
                map[z, x, 1] = l;
                map[z, x, 2] = w;
                map[z, x, 3] = s;
            }
        }
        data.SetAlphamaps(0, 0, map);

#if UNITY_EDITOR
        EditorUtility.SetDirty(data);
#endif
    }

    /// <summary>
    /// Turns noise values into 0..1 weights covering about the given share of the ground, with soft edges.
    /// </summary>
    private void Mask(float[] values, float cover)
    {
        if (cover <= 0f)
        {
            System.Array.Clear(values, 0, values.Length);
            return;
        }

        float[] sorted = (float[])values.Clone();
        System.Array.Sort(sorted);
        float threshold = sorted[Mathf.Clamp(Mathf.RoundToInt((1f - cover) * (sorted.Length - 1)), 0, sorted.Length - 1)];

        // Edge width from the spread of the noise
        float lo = sorted[sorted.Length / 10], hi = sorted[sorted.Length * 9 / 10];
        float width = Mathf.Max(0.0001f, (hi - lo) * 0.4f * softness);
        for (int i = 0; i < values.Length; i++)
        {
            float t = Mathf.Clamp01((values[i] - threshold) / width + 0.5f);
            values[i] = t * t * (3f - 2f * t);
        }
    }

    private static float Fbm(float x, float z)
    {
        float sum = 0f, amplitude = 1f, total = 0f, frequency = 1f;
        for (int octave = 0; octave < 3; octave++) // More octaves only add speckle at the edges
        {
            sum += Mathf.PerlinNoise(x * frequency + octave * 31.7f, z * frequency - octave * 17.3f) * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
            frequency *= 2.1f;
        }
        return sum / total;
    }
}
