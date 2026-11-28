using UnityEngine;

/// <summary>
/// Height of the visible ground. The ground object's collider can be thicker than its flat mesh (the scene's
/// Plane has a 1 m tall BoxCollider whose top is 0.5 m above the surface you see), so heights are taken from the
/// ground's renderer when it is flat, not from where a ray hits its collider. Models are never treated as ground.
/// </summary>
public static class GroundSurface
{
    /// <summary>
    /// True for the field / plane / terrain, false for models and anything else.
    /// </summary>
    public static bool IsGround(Collider collider)
    {
        if (collider == null || collider.isTrigger) return false;
        if (collider.GetComponentInParent<DraggableModel>() != null) return false;

        string name = collider.gameObject.name.ToLowerInvariant();
        return name.Contains("plane") || name.Contains("ground") || name.Contains("field") || name.Contains("terrain");
    }

    /// <summary>
    /// Surface height at a ray hit on the ground: the top of its flat renderer, else the hit point.
    /// </summary>
    public static float SurfaceY(RaycastHit hit)
    {
        if (hit.collider != null && hit.collider.TryGetComponent(out Renderer renderer))
        {
            Bounds b = renderer.bounds;
            if (b.size.y < 0.05f) return b.max.y;
        }
        return hit.point.y;
    }

    /// <summary>
    /// Nearest ground hit along the ray, ignoring models. Hit point is moved onto the visible surface.
    /// </summary>
    public static bool Raycast(Ray ray, float maxDistance, out Vector3 point)
    {
        point = default;
        float best = float.MaxValue;
        RaycastHit bestHit = default;
        foreach (RaycastHit hit in Physics.RaycastAll(ray, maxDistance))
        {
            if (hit.distance < best && IsGround(hit.collider))
            {
                best = hit.distance;
                bestHit = hit;
            }
        }
        if (best == float.MaxValue) return false;

        // Re-intersect the ray with the visible surface so the point is under the cursor, not on the collider top
        float y = SurfaceY(bestHit);
        point = bestHit.point;
        if (Mathf.Abs(ray.direction.y) > 0.0001f && !Mathf.Approximately(y, bestHit.point.y))
        {
            float t = (y - ray.origin.y) / ray.direction.y;
            if (t > 0f) point = ray.GetPoint(t);
        }
        point.y = y;
        return true;
    }

    /// <summary>
    /// Ground height straight below / above a position, or the fallback if there is no ground there.
    /// </summary>
    public static float HeightAt(Vector3 position, float fallback = 0f)
    {
        float best = float.MinValue;
        foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(position.x, 1000f, position.z), Vector3.down, 2000f))
        {
            if (IsGround(hit.collider)) best = Mathf.Max(best, SurfaceY(hit));
        }
        return best == float.MinValue ? fallback : best;
    }
}
