using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Adds the distant mountain ring and the fog (MountainRing) to the open scene, so they can be seen and tuned in
/// the editor. Running it again selects the existing ring. Delete the "Mountain Ring" object to remove both.
/// Editor: Tools > Suburbsim > Build Mountain Ring and Fog (then save the scene)
/// </summary>
public static class SuburbsimMountainTool
{
    [MenuItem("Tools/Suburbsim/Build Mountain Ring and Fog")]
    public static void BuildFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorUtility.DisplayDialog("Mountain Ring", "Stop Play mode first: changes made while playing are not saved.", "OK");
            return;
        }

        MountainRing ring = Object.FindAnyObjectByType<MountainRing>(FindObjectsInactive.Include);
        bool created = false;
        if (ring == null)
        {
            // Centered on the world origin (the plot), at the height of the ground there
            float groundY = GroundSurface.HeightAt(Vector3.zero, 0f);
            GameObject go = new GameObject("Mountain Ring");
            go.transform.position = new Vector3(0f, groundY, 0f);
            ring = go.AddComponent<MountainRing>();
            Undo.RegisterCreatedObjectUndo(go, "Build Mountain Ring and Fog");
            created = true;
        }

        // The camera has to draw as far as the back of the ring
        string cameraNote = "";
        UnityEngine.Camera cam = UnityEngine.Camera.main;
        if (cam != null && cam.farClipPlane < ring.RequiredFarClip)
        {
            Undo.RecordObject(cam, "Build Mountain Ring and Fog");
            float old = cam.farClipPlane;
            cam.farClipPlane = ring.RequiredFarClip;
            cameraNote = $"\n- Main camera far clip plane: {old:0} → {cam.farClipPlane:0} m.";
        }

        Selection.activeGameObject = ring.gameObject;
        EditorSceneManager.MarkSceneDirty(ring.gameObject.scene);

        EditorUtility.DisplayDialog("Mountain Ring",
            (created ? "- Mountain ring and fog added (object \"Mountain Ring\")." : "- The mountain ring is already in the scene: selected it.")
            + cameraNote
            + "\n\nTune the mountains and the fog on the Mountain Ring component, then save the scene.",
            "OK");
    }
}
