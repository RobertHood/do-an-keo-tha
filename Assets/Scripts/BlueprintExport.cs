using System;
using UnityEngine;

/// <summary>
/// Rebuilds a blueprint in the scene: clears the placed models, applies the plot of land and spawns every model at
/// its saved transform (downloading models from the model library first when needed). WebBridge.LoadBlueprint uses it
/// to open a blueprint sent by the web app.
/// Requires SpawnInModel in the scene.
/// </summary>
[AddComponentMenu("Blueprint/Blueprint Export")]
public class BlueprintExport : MonoBehaviour
{
    public static BlueprintExport Instance { get; private set; }

    [Tooltip("SpawnInModel in the scene. If empty, found automatically.")]
    [SerializeField] private SpawnInModel spawner;

    private void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else if (Instance != this)
        {
            Destroy(this);
            return;
        }

        if (spawner == null)
        {
            spawner = FindAnyObjectByType<SpawnInModel>();
        }
    }

    /// <summary>
    /// Clears the environment and spawns every model in the blueprint at its saved transform.
    /// Also the entry point for opening a blueprint fetched from the database later.
    /// </summary>
    public bool ApplyToScene(BlueprintData data)
    {
        return ApplyToScene(data, null);
    }

    /// <summary>
    /// True while models of the last applied blueprint are still being downloaded from the model library.
    /// </summary>
    public bool IsApplying => pendingModels > 0;

    private int applyGeneration;
    private int pendingModels;

    /// <summary>
    /// Same as ApplyToScene(data). Models from the remote model library may have to be downloaded first, so they
    /// appear over the next moments; onLoaded gets how many models were rebuilt once all are done (models missing
    /// from the library are skipped). Returns false if the blueprint can't be applied at all.
    /// </summary>
    public bool ApplyToScene(BlueprintData data, Action<int> onLoaded)
    {
        if (spawner == null)
        {
            Debug.LogWarning("[BlueprintExport] No SpawnInModel found in the scene.");
            return false;
        }

        ClearEnvironment();

        if (data.land != null && data.land.hasLand && LandBoundary.Instance != null)
        {
            LandBoundary.Instance.Apply(data.land, false);
        }

        int generation = ++applyGeneration;
        int total = data.models.Count;
        int remaining = total;
        int loaded = 0;
        pendingModels = remaining;

        void Finish()
        {
            Debug.Log($"[BlueprintExport] Loaded '{data.name}': {loaded}/{total} model(s).");
            onLoaded?.Invoke(loaded);
        }

        if (remaining == 0)
        {
            Finish();
            return true;
        }

        foreach (BlueprintModelData model in data.models)
        {
            // Blueprints before version 3 have no per-model height: use the catalog's (ponds sunk into the ground)
            if (data.version < 3) model.heightOffset = ModelTransforms.CatalogGroundOffset(model.prefabId);

            spawner.SpawnFromBlueprint(model, instance =>
            {
                if (generation != applyGeneration)
                {
                    // A newer blueprint replaced this one while the model was downloading
                    if (instance != null) Destroy(instance);
                    return;
                }

                if (instance != null) loaded++;
                remaining--;
                pendingModels = remaining;
                if (remaining == 0) Finish();
            });
        }
        return true;
    }

    /// <summary>
    /// Removes every spawned model and closes any gizmos pointing at them.
    /// </summary>
    private void ClearEnvironment()
    {
        if (ModelRotate.Instance != null)
        {
            ModelRotate.Instance.EnableRotateMode(false);
            ModelRotate.Instance.SetTarget(null);
        }

        if (ModelMovement.Instance != null)
        {
            ModelMovement.Instance.DeselectModel();
        }

        if (spawner.ModelsContainer == null) return;

        foreach (Transform child in spawner.ModelsContainer)
        {
            if (child.TryGetComponent<DraggableModel>(out _))
            {
                Destroy(child.gameObject);
            }
        }
    }
}
