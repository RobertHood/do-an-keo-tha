using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Replaces the look of the flat ground plane with a flat Unity Terrain painted with realistic layers (lawn, lush
/// grass, worn grass, bare soil; see GroundTerrain). The terrain and its collider are flat, so models, paths and the
/// grass work as before.
/// - Sets up the texture import settings, the terrain layers, the terrain material and the terrain data asset
///   under Assets/Environment/Ground, then adds "Ground Terrain" centered on the plot at the ground's height.
/// - The old ground plane is kept as a far backdrop past the terrain's edge: lowered 1 m with its collider off.
/// - Running it again updates the layers and repaints the existing terrain.
/// Editor: Tools > Suburbsim > Build Ground Terrain (then save the scene)
/// </summary>
public static class SuburbsimGroundTool
{
    private const string Folder = "Assets/Environment/Ground";
    private const string TextureFolder = Folder + "/Textures";
    private const string LayerFolder = Folder + "/Layers";
    private const string DataPath = Folder + "/Ground Terrain Data.asset";
    private const string MaterialPath = Folder + "/Ground Terrain.mat";
    private const string ObjectName = "Ground Terrain";

    /// <summary>Width of the terrain (m). The mountain ring starts at 450 m, so the edge is hidden behind it.</summary>
    private const float Size = 1200f;
    private const int SplatResolution = 1024; // About 1.2 m per weight sample
    private const float PlaneDrop = 1f;

    private struct LayerSpec
    {
        public string name, color, normal;
        public float tile, normalScale;
        public Color tint; // Multiplies the texture colour (TerrainLayer diffuse remap)
        public LayerSpec(string name, string color, string normal, float tile, float normalScale, Color tint)
        {
            this.name = name; this.color = color; this.normal = normal; this.tile = tile; this.normalScale = normalScale;
            this.tint = tint;
        }
    }

    // Same order as GroundTerrain expects
    private static readonly LayerSpec[] Layers =
    {
        // The lawn texture is yellowish: pulled towards green
        new LayerSpec("Lawn", "Grass004_Color.jpg", "Grass004_NormalGL.jpg", 2.5f, 0.6f, new Color(0.8f, 1f, 0.72f)),
        new LayerSpec("Lush Grass", "Grass001_Color.jpg", "Grass001_NormalGL.jpg", 2.5f, 0.6f, new Color(0.92f, 1f, 0.88f)),
        new LayerSpec("Worn Grass", "Ground037_Color.jpg", "Ground037_NormalGL.jpg", 3.5f, 0.8f, new Color(0.68f, 0.78f, 0.5f)),
        new LayerSpec("Bare Soil", "BrownMudDry_Color.jpg", "BrownMudDry_NormalGL.jpg", 2.5f, 1f, new Color(0.85f, 0.8f, 0.74f)),
    };

    [MenuItem("Tools/Suburbsim/Build Ground Terrain")]
    public static void BuildFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorUtility.DisplayDialog("Ground Terrain", "Stop Play mode first: changes made while playing are not saved.", "OK");
            return;
        }

        TerrainLayer[] layers = EnsureLayers();
        if (layers == null) return;
        Material material = EnsureMaterial();

        GroundTerrain existing = Object.FindAnyObjectByType<GroundTerrain>(FindObjectsInactive.Include);
        string message;
        if (existing != null)
        {
            Terrain t = existing.GetComponent<Terrain>();
            Undo.RecordObject(t, "Build Ground Terrain");
            if (t.terrainData != null)
            {
                Undo.RecordObject(t.terrainData, "Build Ground Terrain");
                t.terrainData.terrainLayers = layers;
            }
            t.materialTemplate = material;
            existing.Repaint();
            Selection.activeGameObject = existing.gameObject;
            message = "- The ground terrain is already in the scene: updated its layers and repainted it.";
        }
        else
        {
            GameObject plane = FindGroundPlane();
            float groundY = plane != null ? plane.GetComponent<Renderer>().bounds.max.y : GroundSurface.HeightAt(Vector3.zero, 0f);

            TerrainData data = AssetDatabase.LoadAssetAtPath<TerrainData>(DataPath);
            if (data == null)
            {
                data = CreateData(layers);
                AssetDatabase.CreateAsset(data, DataPath);
            }
            else
            {
                data.terrainLayers = layers;
            }

            GameObject go = CreateTerrainObject(data, material, groundY);
            Undo.RegisterCreatedObjectUndo(go, "Build Ground Terrain");
            go.GetComponent<GroundTerrain>().Repaint();
            Selection.activeGameObject = go;
            message = $"- Added \"{ObjectName}\" ({Size:0} × {Size:0} m, flat) at height {groundY:0.##}.";

            if (plane != null)
            {
                Undo.RecordObject(plane.transform, "Build Ground Terrain");
                plane.transform.position += Vector3.down * PlaneDrop;
                foreach (Collider c in plane.GetComponents<Collider>())
                {
                    Undo.RecordObject(c, "Build Ground Terrain");
                    c.enabled = false;
                }
                message += $"\n- \"{plane.name}\" is now only a far backdrop: lowered {PlaneDrop:0} m, collider off.";
            }
        }

        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(SceneManagerActiveScene());
        EditorUtility.DisplayDialog("Ground Terrain",
            message + "\n\nTune the patches on the Ground Terrain component, then save the scene.", "OK");
    }

    /// <summary>
    /// New flat terrain data with the layers (not saved as an asset).
    /// </summary>
    private static TerrainData CreateData(TerrainLayer[] layers)
    {
        TerrainData data = new TerrainData
        {
            heightmapResolution = 33, // Flat: the fewest height samples
            alphamapResolution = SplatResolution,
            baseMapResolution = 512,
        };
        data.size = new Vector3(Size, 10f, Size);
        data.terrainLayers = layers;
        data.name = "Ground Terrain Data";
        return data;
    }

    /// <summary>
    /// Terrain object centered on the world origin at the given height, with the GroundTerrain painter.
    /// </summary>
    private static GameObject CreateTerrainObject(TerrainData data, Material material, float groundY)
    {
        GameObject go = Terrain.CreateTerrainGameObject(data);
        go.name = ObjectName;
        go.transform.position = new Vector3(-Size * 0.5f, groundY, -Size * 0.5f);

        Terrain terrain = go.GetComponent<Terrain>();
        terrain.materialTemplate = material;
        terrain.drawTreesAndFoliage = false;
        terrain.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; // Flat: casts nothing
        terrain.basemapDistance = 350f;
        terrain.heightmapPixelError = 5f;
        terrain.allowAutoConnect = false;

        go.AddComponent<GroundTerrain>();
        return go;
    }

    /// <summary>
    /// Terrain layer assets (and the import settings of their textures), created or updated.
    /// </summary>
    private static TerrainLayer[] EnsureLayers()
    {
        if (!AssetDatabase.IsValidFolder(LayerFolder)) AssetDatabase.CreateFolder(Folder, "Layers");

        TerrainLayer[] result = new TerrainLayer[Layers.Length];
        for (int i = 0; i < Layers.Length; i++)
        {
            LayerSpec spec = Layers[i];
            Texture2D color = ImportTexture($"{TextureFolder}/{spec.color}", false);
            Texture2D normal = ImportTexture($"{TextureFolder}/{spec.normal}", true);
            if (color == null)
            {
                EditorUtility.DisplayDialog("Ground Terrain", $"Missing texture {TextureFolder}/{spec.color}.", "OK");
                return null;
            }

            string path = $"{LayerFolder}/{spec.name}.terrainlayer";
            TerrainLayer layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
            bool create = layer == null;
            if (create) layer = new TerrainLayer();

            layer.diffuseTexture = color;
            layer.normalMapTexture = normal;
            layer.normalScale = spec.normalScale;
            layer.tileSize = new Vector2(spec.tile, spec.tile);
            layer.tileOffset = Vector2.zero;
            layer.diffuseRemapMin = Vector4.zero;
            layer.diffuseRemapMax = new Vector4(spec.tint.r, spec.tint.g, spec.tint.b, 1f);
            layer.metallic = 0f;
            layer.smoothness = 0f;
            layer.specular = Color.black;

            if (create) AssetDatabase.CreateAsset(layer, path);
            else EditorUtility.SetDirty(layer);
            result[i] = layer;
        }
        return result;
    }

    /// <summary>
    /// URP terrain material saved as an asset, so the shader is in the build.
    /// </summary>
    private static Material EnsureMaterial()
    {
        Material material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (material != null) return material;

        Shader shader = Shader.Find("Universal Render Pipeline/Terrain/Lit");
        material = new Material(shader) { name = "Ground Terrain" };
        AssetDatabase.CreateAsset(material, MaterialPath);
        return material;
    }

    /// <summary>
    /// The scene's flat ground plane (the old ground), or null.
    /// </summary>
    private static GameObject FindGroundPlane()
    {
        foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude))
        {
            if (r.GetComponent<GroundTerrain>() != null) continue;
            Collider c = r.GetComponent<Collider>();
            if (c != null && GroundSurface.IsGround(c) && r.bounds.size.y < 0.05f) return r.gameObject;
        }
        return null;
    }

    private static Texture2D ImportTexture(string path, bool normalMap)
    {
        TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return null;

        bool changed = false;
        void Set<T>(T current, T wanted, System.Action<T> apply)
        {
            if (!Equals(current, wanted)) { apply(wanted); changed = true; }
        }

        Set(importer.textureType, normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default, v => importer.textureType = v);
        Set(importer.sRGBTexture, !normalMap, v => importer.sRGBTexture = v);
        Set(importer.maxTextureSize, normalMap ? 512 : 1024, v => importer.maxTextureSize = v);
        Set(importer.mipmapEnabled, true, v => importer.mipmapEnabled = v);
        Set(importer.wrapMode, TextureWrapMode.Repeat, v => importer.wrapMode = v);
        Set(importer.anisoLevel, 4, v => importer.anisoLevel = v);
        Set(importer.textureCompression, TextureImporterCompression.Compressed, v => importer.textureCompression = v);
        if (changed) importer.SaveAndReimport();

        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    private static UnityEngine.SceneManagement.Scene SceneManagerActiveScene()
    {
        return UnityEngine.SceneManagement.SceneManager.GetActiveScene();
    }
}
