using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Reads and changes where placed models are. Shared by the position panel (UIModelTransform) and the web page's
/// commands (WebBridge GetModels / SetModels / SpawnModels), so both follow the same rules. Values:
/// - x, z     metres, in the models container's space (the same numbers as blueprint positions). +X = Đông, +Z = Bắc.
/// - y        height of the model's base above the ground under it (0 = resting on the ground, negative = sunk in,
///            e.g. a pond). Not the pivot height, so it means the same for every model and on uneven ground.
/// - rotY     turn around the vertical axis, degrees clockwise seen from above (0..360).
/// - huong    compass bearing of the model's front (a house: its main door): 0 = Bắc, 90 = Đông, 180 = Nam, 270 = Tây.
///            Setting it turns the model so its front faces that way (rotY = huong - the catalog's front offset).
/// - scale    uniform size, 1 = the catalog size. Prices follow it (see PriceScaling).
/// Rules: a locked model isn't changed (unlock it in the same command with "isLocked": false); a house that is inside
/// the thổ cư isn't moved out of it; scale stays within 0.05..20; a model can't sink deeper than its own height.
/// </summary>
public static class ModelTransforms
{
    public const float MinScale = 0.05f;
    public const float MaxScale = 20f;
    public const float MaxHeight = 50f;

    // Error codes sent to the web page (and shown as notifications by the panel)
    public const string ErrorNotFound = "not-found";
    public const string ErrorLocked = "locked";
    public const string ErrorOutsideResidential = "outside-residential";
    public const string ErrorInvalid = "invalid";
    public const string ErrorUnknownModel = "unknown-model";

    /// <summary>
    /// One placed model as the web page / database sees it.
    /// </summary>
    [Serializable]
    public class State
    {
        public int id;            // RuntimeId: valid while the page is open
        public string uid;        // Stable: saved in the blueprint
        public string prefabId;
        public string name;
        public string loai;       // Phong thủy type ID ("nha", "cong", "ho_nuoc"...)
        public string category;   // Catalog tab ("House", "Pond"...)
        public float x;
        public float y;
        public float z;
        public float rotY;
        public float huong;
        public float scale;
        public float width;       // Real size as placed, metres (model's own X)
        public float height;
        public float depth;       // Model's own Z
        public bool isLocked;
        public bool trongDat;     // Whole footprint inside the plot of land
    }

    /// <summary>
    /// What to change. Null = leave as it is. Set either rotY or huong.
    /// </summary>
    public class Change
    {
        public float? x;
        public float? y;
        public float? z;
        public float? rotY;
        public float? huong;
        public float? scale;
        public bool? isLocked;

        public bool HasTransform => x.HasValue || y.HasValue || z.HasValue || rotY.HasValue || huong.HasValue || scale.HasValue;
    }

    // ------------------------------------------------------------------ finding models

    public static Transform Container
    {
        get
        {
            SpawnInModel spawner = UnityEngine.Object.FindAnyObjectByType<SpawnInModel>();
            return spawner != null ? spawner.ModelsContainer : null;
        }
    }

    /// <summary>
    /// Every placed model, in the order they were added.
    /// </summary>
    public static List<DraggableModel> All()
    {
        List<DraggableModel> list = new List<DraggableModel>();
        Transform container = Container;
        if (container == null) return list;
        foreach (Transform child in container)
        {
            if (child.gameObject.activeInHierarchy && child.TryGetComponent(out DraggableModel model)) list.Add(model);
        }
        return list;
    }

    public static DraggableModel Find(int id, string uid)
    {
        foreach (DraggableModel model in All())
        {
            if (!string.IsNullOrEmpty(uid) ? model.uid == uid : model.RuntimeId == id) return model;
        }
        return null;
    }

    // ------------------------------------------------------------------ reading

    public static State Read(DraggableModel model)
    {
        Transform t = model.transform;
        Vector3 p = t.localPosition;
        Vector3 size = model.RealSize;
        PriceCatalogEntry entry = model.CatalogEntry;
        LandBoundary land = LandBoundary.Instance;
        return new State
        {
            id = model.RuntimeId,
            uid = model.uid,
            prefabId = model.prefabId,
            name = ModelEstPrice.GetDisplayName(model, entry),
            loai = FengShuiTypes.Id(model.Loai),
            category = entry != null ? entry.category.ToString() : ModelCategory.Uncategorized.ToString(),
            x = Round(p.x, 3),
            y = Round(GetElevation(model), 3),
            z = Round(p.z, 3),
            rotY = Round(GetRotY(model), 1),
            huong = Round(model.Huong, 1),
            scale = Round(GetScale(model), 3),
            width = Round(size.x, 2),
            height = Round(size.y, 2),
            depth = Round(size.z, 2),
            isLocked = model.isLocked,
            trongDat = land == null || land.Contains(model)
        };
    }

    /// <summary>
    /// Height of the model's base above the ground under it, metres.
    /// </summary>
    public static float GetElevation(DraggableModel model)
    {
        float bottom = BottomY(model.transform);
        return bottom - GroundSurface.HeightAt(model.transform.position, bottom);
    }

    public static float GetRotY(DraggableModel model) => Mathf.Repeat(model.transform.localEulerAngles.y, 360f);

    /// <summary>
    /// Uniform size factor: 1 = catalog size (the average of the three axes for non-uniform scales).
    /// </summary>
    public static float GetScale(DraggableModel model) => (float)ModelEstPrice.ScaleFactor(model.transform.localScale, 1);

    public static float CatalogGroundOffset(string prefabId)
    {
        PriceCatalog catalog = ModelEstPrice.Instance != null ? ModelEstPrice.Instance.Catalog : null;
        PriceCatalogEntry entry = catalog != null ? catalog.FindEntry(prefabId) : null;
        return entry != null ? entry.groundOffset : 0f;
    }

    // ------------------------------------------------------------------ changing

    /// <summary>
    /// Changes the model. Returns null when done, or one of the Error codes (the model is then left as it was).
    /// </summary>
    public static string Apply(DraggableModel model, Change change)
    {
        if (model == null) return ErrorNotFound;
        if (change == null) return null;

        if (change.isLocked == false && model.isLocked) ModelLock.SetLocked(model, false);

        if (change.HasTransform)
        {
            if (model.isLocked) return ErrorLocked;
            if (!Valid(change.x) || !Valid(change.y) || !Valid(change.z) || !Valid(change.rotY) || !Valid(change.huong) ||
                !Valid(change.scale) || change.scale <= 0f)
            {
                return ErrorInvalid;
            }

            Transform t = model.transform;
            Vector3 startPosition = t.position;
            Quaternion startRotation = t.rotation;
            Vector3 startScale = t.localScale;
            float startOffset = model.heightOffset;
            LandBoundary land = LandBoundary.Instance;
            bool allowedBefore = land == null || land.IsPlacementAllowed(model);

            float elevation = change.y ?? GetElevation(model); // Moving / turning / resizing keeps the height

            if (change.scale.HasValue)
            {
                float current = GetScale(model);
                float target = Mathf.Clamp(change.scale.Value, MinScale, MaxScale);
                if (current > 0.0001f) t.localScale = startScale * (target / current);
            }

            if (change.huong.HasValue || change.rotY.HasValue)
            {
                float yaw = change.huong.HasValue ? change.huong.Value - FrontOffset(model) : change.rotY.Value;
                if (change.huong.HasValue && t.parent != null) yaw -= t.parent.eulerAngles.y; // huong is a world bearing
                Vector3 e = t.localEulerAngles;
                t.localRotation = Quaternion.Euler(e.x, Mathf.Repeat(yaw, 360f), e.z);
            }

            if (change.x.HasValue || change.z.HasValue)
            {
                Vector3 p = t.localPosition;
                if (change.x.HasValue) p.x = change.x.Value;
                if (change.z.HasValue) p.z = change.z.Value;
                t.localPosition = p;
            }

            // Last: moving, turning and resizing all change where the base is and the ground under it
            SetElevation(model, elevation);

            if (allowedBefore && land != null && !land.IsPlacementAllowed(model))
            {
                t.SetPositionAndRotation(startPosition, startRotation);
                t.localScale = startScale;
                model.heightOffset = startOffset;
                return ErrorOutsideResidential;
            }
        }

        if (change.isLocked == true && !model.isLocked) ModelLock.SetLocked(model, true);
        return null;
    }

    /// <summary>
    /// Puts the model's base the given height above the ground under it (negative = sunk) and remembers it, so
    /// dragging keeps it. Can't sink deeper than the model is tall.
    /// </summary>
    public static void SetElevation(DraggableModel model, float elevation)
    {
        Transform t = model.transform;
        float height = model.RealSize.y;
        elevation = Mathf.Clamp(elevation, -Mathf.Max(0f, height), MaxHeight);

        float bottom = BottomY(t);
        float ground = GroundSurface.HeightAt(t.position, bottom - model.heightOffset);
        t.position += Vector3.up * (ground + elevation - bottom);
        model.heightOffset = elevation;
    }

    /// <summary>
    /// Vietnamese message for an error code (for notifications).
    /// </summary>
    public static string Message(string error, DraggableModel model)
    {
        switch (error)
        {
            case ErrorLocked: return NotificationTexts.ModelLocked;
            case ErrorOutsideResidential:
                return string.Format(NotificationTexts.ResidentialDropRefused,
                                     model != null ? ModelEstPrice.GetDisplayName(model, model.CatalogEntry) : "");
            case ErrorInvalid: return NotificationTexts.LandInvalidNumber;
            default: return NotificationTexts.SelectModelFirst;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static float FrontOffset(DraggableModel model)
    {
        PriceCatalogEntry entry = model.CatalogEntry;
        return entry != null ? entry.frontYawOffset : 0f;
    }

    private static float BottomY(Transform t)
    {
        float lowest = float.MaxValue;
        foreach (Renderer r in t.GetComponentsInChildren<Renderer>())
        {
            if (r == null || r is LineRenderer || r is TrailRenderer || r is ParticleSystemRenderer) continue;
            lowest = Mathf.Min(lowest, r.bounds.min.y);
        }
        return lowest == float.MaxValue ? t.position.y : lowest;
    }

    private static bool Valid(float? value) => !value.HasValue || (!float.IsNaN(value.Value) && !float.IsInfinity(value.Value));

    private static float Round(float value, int decimals)
    {
        float f = Mathf.Pow(10f, decimals);
        return Mathf.Round(value * f) / f;
    }
}
