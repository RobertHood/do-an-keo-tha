using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The commands the host web page (Suburbsim React app) can send to the WebGL build, through
/// unityInstance.SendMessage("WebBridge", "&lt;Method&gt;", "&lt;string&gt;"):
/// - LoadBlueprint(json)         Replace the scene with this blueprint (keeps its id, so saves overwrite it)
/// - SetBlueprintName(name)      Rename the blueprint in use
/// - Save("")                    Save now (same as the Save button)
/// - OnHostSaveResult("1"/"0")   The page's answer to a "save" event
/// - SelectModel(id)             Select a placed model (id = the "id" of an item in the "items" event)
/// - DeselectModel("")           Clear the selection
/// - SetModelLocked(json)        { "id": 3, "locked": true }
/// - SelectOffer(json)           { "id": 3, "store": "Store name" } (use that store's price)
/// - SetCustomPrice(json)        { "id": 3, "price": 150000 }
/// - ClearCustomPrice(id)        Go back to market prices
/// - SelectMaterialOffer(json)   { "id": 3, "material": "kinh-8mm", "store": "Store name" } (houses: per material)
/// - SetMaterialCustomPrice(json) { "id": 3, "material": "kinh-8mm", "price": 650000 } (price per unit)
/// - ClearMaterialCustomPrice(json) { "id": 3, "material": "kinh-8mm" }
///
/// Placing models from the page or the backend (e.g. a phong thủy AI). Values are described in ModelTransforms:
/// x / z metres (+X Đông, +Z Bắc), y = height of the base above the ground (negative = sunk), rotY or huong
/// (bearing of the model's front), scale (1 = catalog size). Every field except the model is optional.
/// - GetModels("")               Send the "models" event now
/// - SetModels(json)             Change many models at once. Any of:
///                                 [ { "id": 3, "x": 4.5, "z": -2, "huong": 180 }, { "uid": "9f2c…", "y": -0.4 } ]
///                                 { "requestId": "r1", "models": [ ... ] }
///                                 { "3": { "x": 4.5 }, "9f2c…": { "rotY": 90 } }   (key = id or uid)
///                               A model is found by "id" (this session) or "uid" (stable, saved in the blueprint).
///                               "isLocked" locks / unlocks it. Locked models and houses leaving the thổ cư are refused.
/// - SpawnModels(json)           Add catalog models: [ { "prefabId": "pool_5d205cc7", "ref": "p1", "x": 3, "z": 8 } ]
///                               (y defaults to the catalog's groundOffset, e.g. a pond sunk into the ground)
/// - RemoveModels(json)          [ 3, "9f2c…" ] or { "ids": [ ... ] } (locked models are refused)
/// The last three answer with a "result" event: { command, requestId, ok, results: [ { key, id, uid, ok, error } ] }
/// (key = the "ref", the object key or the list index; error = ModelTransforms error code).
///
/// It also sends the page the editor state ("state"), the price panel data ("items") and where the models are
/// ("models", after a drag / rotate / resize ends) whenever they change.
/// Created automatically after the first scene loads; no scene setup needed.
/// </summary>
[AddComponentMenu("Blueprint/Web Bridge")]
public class WebBridge : MonoBehaviour
{
    public const string ObjectName = "WebBridge";

    private const string PriceSourceCustom = "custom";
    private const string PriceSourceStore = "store";
    private const string PriceSourceListed = "listed";
    private const string PriceSourceNone = "none";
    private const string PriceSourceMaterials = "materials";

    public static WebBridge Instance { get; private set; }

    private string lastStateJson;
    private string lastItemsJson;
    private bool itemsDirty = true;
    private Transform lastSelected;
    private ModelEstPrice subscribedPrices;
    private bool modelsDirty = true;
    private int lastModelsHash;
    private float nextModelsCheck;

    [Serializable]
    private class ModelsState
    {
        public ModelTransforms.State[] models;
    }

    [Serializable]
    private class CommandResult
    {
        public string command;
        public string requestId;
        public bool ok;
        public ResultItem[] results;
    }

    [Serializable]
    private class ResultItem
    {
        public string key;
        public int id;
        public string uid;
        public bool ok;
        public string error;
    }

    [Serializable]
    private class LoadResult
    {
        public bool ok;
        public int loaded;
        public int total;
        public string error;
    }

    [Serializable]
    private class EditorState
    {
        public string blueprintName;
        public int itemCount;
        public double totalPrice;
        public bool isSaving;
    }

    [Serializable]
    private class ItemInfo
    {
        public int id;
        public string prefabId;
        public string name;
        public string description;
        public bool inCatalog;
        public bool hasPrice;
        public double price;
        public string priceSource;
        public string store;
        public double listedPrice;
        public double sizeFactor; // Listed / store prices are at scale 1; the item costs them x sizeFactor
        public PriceOffer[] offers;
        public bool useCustomPrice;
        public double customPrice;
        public bool isLocked;
        public MaterialInfo[] materials;
    }

    [Serializable]
    private class MaterialInfo
    {
        public string id;
        public string name;
        public string category;
        public string appliedZone;
        public string unit;
        public double quantity;   // For the placed house (scaled)
        public double unitPrice;  // Price per unit in use
        public double price;      // quantity * unitPrice
        public string priceSource;
        public string store;
        public double listedPrice;
        public PriceOffer[] offers;
        public bool useCustomPrice;
        public double customPrice;
    }

    [Serializable]
    private class ItemsState
    {
        public int selectedId;
        public double totalPrice;
        public ItemInfo[] items;
    }

    [Serializable]
    private class LockCommand
    {
        public int id;
        public bool locked;
    }

    [Serializable]
    private class OfferCommand
    {
        public int id;
        public string store;
    }

    [Serializable]
    private class CustomPriceCommand
    {
        public int id;
        public double price;
    }

    [Serializable]
    private class MaterialCommand
    {
        public int id;
        public string material;
        public string store;
        public double price;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateInstance()
    {
        if (Instance != null || FindAnyObjectByType<WebBridge>() != null) return;

        GameObject go = new GameObject(ObjectName);
        go.AddComponent<WebBridge>();
        DontDestroyOnLoad(go);
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        gameObject.name = ObjectName; // SendMessage finds the bridge by this name

#if UNITY_WEBGL && !UNITY_EDITOR
        // Let the page's own inputs (project name, forms) receive key presses. The canvas still gets
        // WASD / shortcuts while it has focus.
        WebGLInput.captureAllKeyboardInput = false;
#endif
    }

    private void OnEnable()
    {
        ModelLock.LockChanged += OnLockChanged;
    }

    private void OnDisable()
    {
        ModelLock.LockChanged -= OnLockChanged;
        if (subscribedPrices != null) subscribedPrices.Changed -= MarkItemsDirty;
        subscribedPrices = null;
    }

    private void Start()
    {
        HostBridge.Send(HostBridge.EventReady);
    }

    private void LateUpdate()
    {
        WebBlueprintStorage.CheckTimeout();
        SubscribeToPrices();
        SendStateIfChanged();
        SendItemsIfChanged();
        SendModelsIfChanged();
    }

    /// <summary>
    /// Replaces the scene with the given blueprint and makes it the blueprint in use.
    /// </summary>
    public void LoadBlueprint(string json)
    {
        LoadResult result = new LoadResult();

        if (!BlueprintData.TryFromJson(json, out BlueprintData data))
        {
            result.error = "invalid-blueprint";
        }
        else if (BlueprintExport.Instance == null || BlueprintSave.Instance == null)
        {
            result.error = "missing-components";
            Debug.LogError("[WebBridge] BlueprintExport and BlueprintSave must be in the scene.");
        }
        else
        {
            result.total = data.models.Count;
            bool started = BlueprintExport.Instance.ApplyToScene(data, loaded =>
            {
                // Models may still have to be downloaded, so the result is sent once all of them are in
                result.ok = true;
                result.loaded = loaded;
                HostBridge.Send(HostBridge.EventLoaded, JsonUtility.ToJson(result));
            });
            if (started)
            {
                BlueprintSave.Instance.OpenExisting(data);
                return;
            }
            result.error = "apply-failed";
        }

        HostBridge.Send(HostBridge.EventLoaded, JsonUtility.ToJson(result));
    }

    /// <summary>
    /// Uses the model catalog sent by the host page (catalog.json from the model storage or the model database,
    /// with baseUrl set to where relative model/thumbnail URLs are resolved). Must arrive before LoadBlueprint.
    /// </summary>
    public void LoadModelCatalog(string json)
    {
        if (ModelLibrary.Instance != null) ModelLibrary.Instance.LoadCatalogJson(json);
    }

    public void SetBlueprintName(string blueprintName)
    {
        if (BlueprintSave.Instance != null) BlueprintSave.Instance.SetBlueprintName(blueprintName);
    }

    public void Save(string unused)
    {
        if (BlueprintSave.Instance != null) BlueprintSave.Instance.Save();
    }

    public void OnHostSaveResult(string result)
    {
        WebBlueprintStorage.Complete(result == "1" || string.Equals(result, "true", StringComparison.OrdinalIgnoreCase));
    }

    public void SelectModel(string id)
    {
        DraggableModel model = FindModel(id);
        if (model == null || ModelMovement.Instance == null) return;
        ModelMovement.Instance.SelectModel(model.transform);
    }

    public void DeselectModel(string unused)
    {
        if (ModelMovement.Instance != null) ModelMovement.Instance.DeselectModel();
    }

    public void SetModelLocked(string json)
    {
        LockCommand command = Parse<LockCommand>(json);
        if (command == null) return;
        ModelLock.SetLocked(FindModel(command.id), command.locked);
    }

    public void SelectOffer(string json)
    {
        OfferCommand command = Parse<OfferCommand>(json);
        if (command == null || ModelEstPrice.Instance == null) return;
        ModelEstPrice.Instance.SelectOffer(FindModel(command.id), command.store);
    }

    public void SetCustomPrice(string json)
    {
        CustomPriceCommand command = Parse<CustomPriceCommand>(json);
        if (command == null || ModelEstPrice.Instance == null) return;
        ModelEstPrice.Instance.SetCustomPrice(FindModel(command.id), command.price);
    }

    public void ClearCustomPrice(string id)
    {
        if (ModelEstPrice.Instance == null) return;
        ModelEstPrice.Instance.ClearCustomPrice(FindModel(id));
    }

    public void SelectMaterialOffer(string json)
    {
        MaterialCommand command = Parse<MaterialCommand>(json);
        if (command == null || ModelEstPrice.Instance == null) return;
        ModelEstPrice.Instance.SelectMaterialOffer(FindModel(command.id), command.material, command.store);
    }

    public void SetMaterialCustomPrice(string json)
    {
        MaterialCommand command = Parse<MaterialCommand>(json);
        if (command == null || ModelEstPrice.Instance == null) return;
        ModelEstPrice.Instance.SetMaterialCustomPrice(FindModel(command.id), command.material, command.price);
    }

    public void ClearMaterialCustomPrice(string json)
    {
        MaterialCommand command = Parse<MaterialCommand>(json);
        if (command == null || ModelEstPrice.Instance == null) return;
        ModelEstPrice.Instance.ClearMaterialCustomPrice(FindModel(command.id), command.material);
    }

    // ------------------------------------------------------------------ placing models

    public void GetModels(string unused)
    {
        modelsDirty = true;
        SendModels();
    }

    public void SetModels(string json)
    {
        List<KeyValuePair<string, Dictionary<string, object>>> entries = Entries(JsonReader.Parse(json), out string requestId, out bool valid);
        List<ResultItem> results = new List<ResultItem>();
        foreach (KeyValuePair<string, Dictionary<string, object>> entry in entries)
        {
            DraggableModel model = Resolve(entry.Key, entry.Value);
            string error = ModelTransforms.Apply(model, ReadChange(entry.Value));
            results.Add(Result(entry.Key, model, error));
        }
        SendResult("SetModels", requestId, valid, results);
        modelsDirty = true;
        itemsDirty = true;
    }

    public void SpawnModels(string json)
    {
        List<KeyValuePair<string, Dictionary<string, object>>> entries = Entries(JsonReader.Parse(json), out string requestId, out bool valid);
        SpawnInModel spawner = FindAnyObjectByType<SpawnInModel>();
        ResultItem[] results = new ResultItem[entries.Count];
        int remaining = entries.Count;

        void Done(int index, ResultItem item)
        {
            results[index] = item;
            if (--remaining > 0) return;
            SendResult("SpawnModels", requestId, valid, new List<ResultItem>(results));
            modelsDirty = true;
        }

        if (remaining == 0 || spawner == null)
        {
            SendResult("SpawnModels", requestId, valid && spawner != null, new List<ResultItem>());
            return;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            int index = i;
            string key = entries[i].Key;
            Dictionary<string, object> o = entries[i].Value;
            string prefabId = JsonReader.Text(o, "prefabId");
            if (string.IsNullOrEmpty(prefabId))
            {
                Done(index, Result(key, null, ModelTransforms.ErrorUnknownModel));
                continue;
            }

            ModelTransforms.Change change = ReadChange(o);
            BlueprintModelData data = new BlueprintModelData
            {
                prefabId = prefabId,
                position = new Vector3(change.x ?? 0f, 0f, change.z ?? 0f),
                rotation = Quaternion.identity,
                scale = Vector3.one,
                heightOffset = change.y ?? ModelTransforms.CatalogGroundOffset(prefabId)
            };
            change.x = null;
            change.z = null;
            change.y = data.heightOffset;
            bool locked = change.isLocked == true;
            change.isLocked = null;

            spawner.SpawnFromBlueprint(data, instance =>
            {
                DraggableModel model = instance != null ? instance.GetComponent<DraggableModel>() : null;
                if (model == null)
                {
                    Done(index, Result(key, null, ModelTransforms.ErrorUnknownModel));
                    return;
                }
                string error = ModelTransforms.Apply(model, change);
                if (error != null)
                {
                    Destroy(instance);
                    Done(index, Result(key, null, error));
                    return;
                }
                if (locked) ModelLock.SetLocked(model, true);
                Done(index, Result(key, model, null));
            });
        }
    }

    public void RemoveModels(string json)
    {
        List<KeyValuePair<string, Dictionary<string, object>>> entries = Entries(JsonReader.Parse(json), out string requestId, out bool valid);
        List<ResultItem> results = new List<ResultItem>();
        Transform selected = ModelMovement.Instance != null ? ModelMovement.Instance.SelectedModel : null;
        foreach (KeyValuePair<string, Dictionary<string, object>> entry in entries)
        {
            DraggableModel model = Resolve(entry.Key, entry.Value);
            string error = model == null ? ModelTransforms.ErrorNotFound : model.isLocked ? ModelTransforms.ErrorLocked : null;
            results.Add(Result(entry.Key, model, error));
            if (error != null) continue;

            if (selected == model.transform)
            {
                if (ModelRotate.Instance != null)
                {
                    ModelRotate.Instance.EnableRotateMode(false);
                    ModelRotate.Instance.SetTarget(null);
                }
                ModelMovement.Instance.DeselectModel();
            }
            model.gameObject.SetActive(false); // Gone from lists straight away (Destroy waits for the frame end)
            Destroy(model.gameObject);
        }
        SendResult("RemoveModels", requestId, valid, results);
        modelsDirty = true;
    }

    /// <summary>
    /// The commands' entries as (key, object): a list (key = "ref" or index), { "models" / "ids": list } or an object
    /// of objects (key = the property name). Bare numbers / strings in a list mean an id / uid.
    /// </summary>
    private static List<KeyValuePair<string, Dictionary<string, object>>> Entries(object root, out string requestId, out bool valid)
    {
        List<KeyValuePair<string, Dictionary<string, object>>> list = new List<KeyValuePair<string, Dictionary<string, object>>>();
        requestId = null;
        valid = root != null;

        if (root is Dictionary<string, object> top)
        {
            requestId = JsonReader.Text(top, "requestId");
            if (top.TryGetValue("models", out object inner) || top.TryGetValue("ids", out inner))
            {
                root = inner;
            }
            else
            {
                foreach (KeyValuePair<string, object> kv in top)
                {
                    if (kv.Value is Dictionary<string, object> o)
                    {
                        list.Add(new KeyValuePair<string, Dictionary<string, object>>(kv.Key, WithKeyIdentity(kv.Key, o)));
                    }
                }
                return list;
            }
        }

        if (root is List<object> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                Dictionary<string, object> o = items[i] as Dictionary<string, object>;
                if (o == null && items[i] is double d) o = new Dictionary<string, object> { { "id", d } };
                if (o == null && items[i] is string s) o = new Dictionary<string, object> { { "uid", s } };
                if (o == null) continue;
                list.Add(new KeyValuePair<string, Dictionary<string, object>>(JsonReader.Text(o, "ref") ?? i.ToString(), o));
            }
        }
        else if (!(root is Dictionary<string, object>))
        {
            valid = false;
        }
        return list;
    }

    /// <summary>
    /// { "3": {...} } / { "9f2c…": {...} }: the key names the model when the object doesn't (for SpawnModels it is the ref).
    /// </summary>
    private static Dictionary<string, object> WithKeyIdentity(string key, Dictionary<string, object> o)
    {
        if (o.ContainsKey("id") || o.ContainsKey("uid") || o.ContainsKey("prefabId")) return o;
        Dictionary<string, object> copy = new Dictionary<string, object>(o);
        if (int.TryParse(key, out int id)) copy["id"] = (double)id;
        else copy["uid"] = key;
        return copy;
    }

    private static DraggableModel Resolve(string key, Dictionary<string, object> o)
    {
        string uid = JsonReader.Text(o, "uid");
        bool hasId = JsonReader.TryGetNumber(o, "id", out float id);
        if (!hasId && string.IsNullOrEmpty(uid)) return null;
        return ModelTransforms.Find(hasId ? Mathf.RoundToInt(id) : 0, uid);
    }

    /// <summary>
    /// Transform fields of a command entry; also reads a nested "position": { x, y, z }.
    /// </summary>
    private static ModelTransforms.Change ReadChange(Dictionary<string, object> o)
    {
        Dictionary<string, object> position = o.TryGetValue("position", out object p) ? p as Dictionary<string, object> : null;
        return new ModelTransforms.Change
        {
            x = JsonReader.Number(o, "x") ?? JsonReader.Number(position, "x"),
            y = JsonReader.Number(o, "y") ?? JsonReader.Number(position, "y"),
            z = JsonReader.Number(o, "z") ?? JsonReader.Number(position, "z"),
            rotY = JsonReader.Number(o, "rotY", "rotation"),
            huong = JsonReader.Number(o, "huong"),
            scale = JsonReader.Number(o, "scale"),
            isLocked = JsonReader.Bool(o, "isLocked") ?? JsonReader.Bool(o, "locked")
        };
    }

    private static ResultItem Result(string key, DraggableModel model, string error)
    {
        return new ResultItem
        {
            key = key,
            id = model != null ? model.RuntimeId : 0,
            uid = model != null ? model.uid : null,
            ok = error == null,
            error = error
        };
    }

    private static void SendResult(string command, string requestId, bool valid, List<ResultItem> results)
    {
        if (!valid) Debug.LogWarning($"[WebBridge] {command}: invalid JSON.");
        CommandResult result = new CommandResult
        {
            command = command,
            requestId = requestId,
            ok = valid && results.TrueForAll(r => r.ok),
            results = results.ToArray()
        };
        HostBridge.Send(HostBridge.EventResult, JsonUtility.ToJson(result));
    }

    /// <summary>
    /// Sends "models" when a model was added, removed, moved, turned, resized or (un)locked, once the user lets go.
    /// </summary>
    private void SendModelsIfChanged()
    {
        if (!HostBridge.IsAttached) return;
        if (!modelsDirty && Time.unscaledTime < nextModelsCheck) return;
        nextModelsCheck = Time.unscaledTime + 0.25f;

        bool busy = (ModelMovement.Instance != null && ModelMovement.Instance.IsDragging) ||
                    (ModelRotate.Instance != null && ModelRotate.Instance.IsDraggingRing) ||
                    (ModelResize.Instance != null && ModelResize.Instance.IsDraggingHandle) ||
                    (BlueprintExport.Instance != null && BlueprintExport.Instance.IsApplying);
        if (busy) return;

        int hash = ModelsHash();
        if (!modelsDirty && hash == lastModelsHash) return;
        SendModels();
    }

    private void SendModels()
    {
        List<DraggableModel> all = ModelTransforms.All();
        ModelsState state = new ModelsState { models = new ModelTransforms.State[all.Count] };
        for (int i = 0; i < all.Count; i++) state.models[i] = ModelTransforms.Read(all[i]);

        modelsDirty = false;
        lastModelsHash = ModelsHash();
        HostBridge.Send(HostBridge.EventModels, JsonUtility.ToJson(state));
    }

    private static int ModelsHash()
    {
        unchecked
        {
            int hash = 17;
            foreach (DraggableModel model in ModelTransforms.All())
            {
                Transform t = model.transform;
                hash = hash * 31 + model.RuntimeId;
                hash = hash * 31 + t.localPosition.GetHashCode();
                hash = hash * 31 + t.localRotation.GetHashCode();
                hash = hash * 31 + t.localScale.GetHashCode();
                hash = hash * 31 + (model.isLocked ? 1 : 0);
            }
            return hash;
        }
    }

    private void SubscribeToPrices()
    {
        ModelEstPrice prices = ModelEstPrice.Instance;
        if (prices == subscribedPrices) return;

        if (subscribedPrices != null) subscribedPrices.Changed -= MarkItemsDirty;
        subscribedPrices = prices;
        if (subscribedPrices != null) subscribedPrices.Changed += MarkItemsDirty;
        itemsDirty = true;
    }

    private void MarkItemsDirty() => itemsDirty = true;

    private void OnLockChanged(DraggableModel model)
    {
        itemsDirty = true;
        modelsDirty = true;
    }

    private void SendStateIfChanged()
    {
        if (!HostBridge.IsAttached) return;

        EditorState state = new EditorState
        {
            blueprintName = BlueprintSave.Instance != null ? BlueprintSave.Instance.CurrentBlueprintName : null,
            itemCount = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.ItemCount : 0,
            totalPrice = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.TotalPrice : 0,
            isSaving = BlueprintSave.Instance != null && BlueprintSave.Instance.IsSaving
        };

        string json = JsonUtility.ToJson(state);
        if (json == lastStateJson) return;

        lastStateJson = json;
        HostBridge.Send(HostBridge.EventState, json);
    }

    private void SendItemsIfChanged()
    {
        if (!HostBridge.IsAttached) return;

        Transform selected = ModelMovement.Instance != null ? ModelMovement.Instance.SelectedModel : null;
        if (selected != lastSelected)
        {
            lastSelected = selected;
            itemsDirty = true;
        }

        if (!itemsDirty) return;
        itemsDirty = false;

        string json = JsonUtility.ToJson(BuildItemsState(selected));
        if (json == lastItemsJson) return;

        lastItemsJson = json;
        HostBridge.Send(HostBridge.EventItems, json);
    }

    private static ItemsState BuildItemsState(Transform selected)
    {
        ModelEstPrice prices = ModelEstPrice.Instance;
        DraggableModel selectedModel = selected != null ? selected.GetComponent<DraggableModel>() : null;

        ItemsState state = new ItemsState
        {
            selectedId = selectedModel != null ? selectedModel.RuntimeId : 0,
            totalPrice = prices != null ? prices.TotalPrice : 0,
            items = Array.Empty<ItemInfo>()
        };
        if (prices == null) return state;

        List<ItemInfo> items = new List<ItemInfo>(prices.Items.Count);
        foreach (DraggableModel model in prices.Items)
        {
            if (model == null) continue;

            PriceCatalogEntry entry = prices.FindEntry(model);
            PriceOffer chosen = entry != null ? prices.GetChosenOffer(model, entry) : null;
            bool hasPrice = prices.TryGetPrice(model, out double price);

            bool byMaterials = entry != null && entry.HasMaterials;
            if (byMaterials) chosen = null;

            string source = PriceSourceNone;
            if (model.useCustomPrice) source = PriceSourceCustom;
            else if (byMaterials) source = PriceSourceMaterials;
            else if (chosen != null) source = PriceSourceStore;
            else if (entry != null) source = PriceSourceListed;

            items.Add(new ItemInfo
            {
                id = model.RuntimeId,
                prefabId = model.prefabId,
                name = ModelEstPrice.GetDisplayName(model, entry),
                description = entry != null ? entry.description : "",
                inCatalog = entry != null,
                hasPrice = hasPrice,
                price = price,
                priceSource = source,
                store = chosen != null && !model.useCustomPrice ? chosen.storeName : "",
                listedPrice = entry != null ? entry.listedPrice : 0,
                sizeFactor = ModelEstPrice.GetSizeFactor(model, entry),
                offers = byMaterials ? Array.Empty<PriceOffer>() : ModelEstPrice.GetSortedOffers(entry).ToArray(),
                useCustomPrice = model.useCustomPrice,
                customPrice = model.customPrice,
                isLocked = model.isLocked,
                materials = byMaterials ? BuildMaterials(model, entry) : Array.Empty<MaterialInfo>()
            });
        }

        state.items = items.ToArray();
        return state;
    }

    private static MaterialInfo[] BuildMaterials(DraggableModel model, PriceCatalogEntry entry)
    {
        List<MaterialInfo> list = new List<MaterialInfo>(entry.materials.Count);
        foreach (BuildingMaterial material in entry.materials)
        {
            if (material == null) continue;

            MaterialChoice choice = ModelEstPrice.FindChoice(model, material.id);
            bool custom = choice != null && choice.useCustomPrice;
            PriceOffer chosen = ModelEstPrice.GetChosenOffer(model, material);
            double quantity = ModelEstPrice.GetMaterialQuantity(model, material);
            double unitPrice = ModelEstPrice.GetMaterialUnitPrice(model, material);

            list.Add(new MaterialInfo
            {
                id = material.id,
                name = material.name,
                category = material.category,
                appliedZone = material.appliedZone,
                unit = material.unit,
                quantity = quantity,
                unitPrice = unitPrice,
                price = quantity * unitPrice,
                priceSource = custom ? PriceSourceCustom : chosen != null ? PriceSourceStore : PriceSourceListed,
                store = chosen != null && !custom ? chosen.storeName : "",
                listedPrice = material.listedPrice,
                offers = ModelEstPrice.GetSortedOffers(material).ToArray(),
                useCustomPrice = custom,
                customPrice = choice != null ? choice.customPrice : 0
            });
        }
        return list.ToArray();
    }

    private static DraggableModel FindModel(string id)
    {
        return int.TryParse(id, out int runtimeId) ? FindModel(runtimeId) : null;
    }

    private static DraggableModel FindModel(int runtimeId)
    {
        if (ModelEstPrice.Instance == null) return null;

        foreach (DraggableModel model in ModelEstPrice.Instance.Items)
        {
            if (model != null && model.RuntimeId == runtimeId) return model;
        }
        return null;
    }

    private static T Parse<T>(string json) where T : class
    {
        try
        {
            return string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<T>(json);
        }
        catch (ArgumentException)
        {
            Debug.LogWarning("[WebBridge] Invalid command JSON: " + json);
            return null;
        }
    }
}
