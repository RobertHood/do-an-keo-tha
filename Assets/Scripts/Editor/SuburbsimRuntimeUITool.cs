using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Builds the UI that would otherwise be created when Play starts into the open scene, so it can be seen and
/// arranged in the editor:
/// - the land panel (inside the Canvas child "Land Settings") and the "Thửa đất" toolbar button (UILandBoundary),
/// - the "Xem 2D" toolbar button (PlanView) and the "Lưới tọa độ" one (ViewportEnvironmentMode),
/// - the toolbar layout (UIToolbar): round icon buttons in groups, card sized to fit. The buttons the web app's navbar
///   already has are removed: save / export / open a blueprint, and the old feng shui check ("Yin Yang"),
/// - the compass in the top-right corner (Canvas child "Compass", UICompass),
/// - the "Thư viện mô hình" button that brings the item catalog back after it is hidden (Canvas child "Show Catalog").
/// Parts that already exist are left alone; delete one and run the menu again to rebuild it.
/// Editor: Tools > Suburbsim > Build Land Panel and Compass (then save the scene)
/// </summary>
public static class SuburbsimRuntimeUITool
{
    [MenuItem("Tools/Suburbsim/Build Land Panel and Compass")]
    public static void BuildFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorUtility.DisplayDialog("Suburbsim UI", "Stop Play mode first: changes made while playing are not saved.", "OK");
            return;
        }

        Canvas canvas = UIBuild.FindMainCanvas();
        if (canvas == null)
        {
            EditorUtility.DisplayDialog("Suburbsim UI", "No UI Canvas found in the open scene.", "OK");
            return;
        }

        HashSet<Transform> before = new HashSet<Transform>(canvas.GetComponentsInChildren<Transform>(true));
        Undo.RegisterFullObjectHierarchyUndo(canvas.gameObject, "Build Land Panel and Compass");
        List<string> report = new List<string>();

        // Land panel + toolbar button
        UILandBoundary land = Object.FindAnyObjectByType<UILandBoundary>(FindObjectsInactive.Include);
        if (land == null)
        {
            GameObject holder = new GameObject("UILandBoundary", typeof(RectTransform));
            holder.layer = 5;
            holder.transform.SetParent(canvas.transform, false);
            land = holder.AddComponent<UILandBoundary>();
        }

        SerializedObject landSo = new SerializedObject(land);
        bool landBuilt = landSo.FindProperty("summary").objectReferenceValue != null;
        if (landBuilt)
        {
            report.Add("- Land panel: already in the scene (delete the panel's \"Card\", \"Content\"... children and clear UILandBoundary's parts to rebuild).");
        }
        else
        {
            land.BuildInEditor(canvas);
            EditorUtility.SetDirty(land);
            report.Add("- Land panel: built inside \"Land Settings\" and the \"Thửa đất\" button added to the toolbar.");
        }

        // "Xem 2D" toolbar button (PlanView), right after "Thửa đất"
        bool hadPlanButton = FindDeep(canvas.transform, "PlanViewButton") != null;
        if (PlanView.BuildToolbarButton(canvas) == null)
        {
            report.Add("- 2D view button: no toolbar (\"Functions/Viewport/Content\") with a button to copy was found.");
        }
        else
        {
            report.Add(hadPlanButton
                ? "- 2D view button: already in the toolbar (delete \"PlanViewButton\" to rebuild)."
                : "- 2D view button: \"Xem 2D\" added to the toolbar after \"Thửa đất\".");
        }

        // "Lưới tọa độ" toolbar button (ViewportEnvironmentMode), right after "Xem 2D"
        bool hadGridButton = FindDeep(canvas.transform, ViewportEnvironmentMode.ButtonName) != null;
        if (ViewportEnvironmentMode.BuildToolbarButton(canvas) == null)
        {
            report.Add("- Grid mode button: no toolbar (\"Functions/Viewport/Content\") with a button to copy was found.");
        }
        else
        {
            report.Add(hadGridButton
                ? $"- Grid mode button: already in the toolbar (delete \"{ViewportEnvironmentMode.ButtonName}\" to rebuild)."
                : "- Grid mode button: \"Lưới tọa độ\" added to the toolbar after \"Xem 2D\".");
        }

        // Toolbar: drop the buttons the web app's navbar already has, then lay it out (dividers are rebuilt)
        RectTransform functions = UIToolbar.FindFunctions(canvas.transform);
        Transform content = functions != null ? functions.Find("Viewport/Content") : null;
        if (content != null)
        {
            List<string> removed = new List<string>();
            foreach (Transform child in content.Cast<Transform>().ToList())
            {
                bool divider = child.name == UIToolbar.DividerName;
                if (!divider && !(child.TryGetComponent(out Button button) && IsHandledByWebApp(button))) continue;
                if (!divider) removed.Add(child.name);
                Undo.DestroyObjectImmediate(child.gameObject);
            }
            UIToolbar.Layout(functions);
            report.Add(removed.Count > 0
                ? $"- Toolbar: removed {string.Join(", ", removed)} (the web app's navbar has them); laid out as round icon buttons in groups."
                : "- Toolbar: laid out as round icon buttons in groups.");
        }

        // Compass
        UICompass compass = Object.FindAnyObjectByType<UICompass>(FindObjectsInactive.Include);
        if (compass != null && !(compass.transform is RectTransform))
        {
            // A plain holder from an older setup: replace it with one on the Canvas
            Undo.DestroyObjectImmediate(compass.gameObject);
            compass = null;
        }
        if (compass == null)
        {
            GameObject root = new GameObject("Compass", typeof(RectTransform));
            root.layer = 5;
            root.transform.SetParent(canvas.transform, false);
            compass = root.AddComponent<UICompass>();
            compass.BuildInEditor();
            EditorUtility.SetDirty(compass);
            report.Add("- Compass: built in the top-right corner (Canvas child \"Compass\").");
        }
        else
        {
            report.Add("- Compass: already in the scene (delete \"Compass\" to rebuild).");
        }

        // Button that brings the item catalog back after "—" hides it
        UICatalog catalog = Object.FindAnyObjectByType<UICatalog>(FindObjectsInactive.Include);
        if (catalog != null)
        {
            if (catalog.BuildShowButtonInEditor())
            {
                EditorUtility.SetDirty(catalog);
                report.Add("- Catalog: \"Thư viện mô hình\" button added (Canvas child \"Show Catalog\", hidden until the catalog is closed).");
            }
            else
            {
                report.Add("- Catalog: show button already in the scene.");
            }
        }

        // Undo for everything that was created
        foreach (Transform t in canvas.GetComponentsInChildren<Transform>(true).Where(t => !before.Contains(t)))
        {
            if (t.parent == null || before.Contains(t.parent)) Undo.RegisterCreatedObjectUndo(t.gameObject, "Build Land Panel and Compass");
        }

        EditorSceneManager.MarkSceneDirty(canvas.gameObject.scene);
        report.Add("");
        report.Add("Move and restyle them as you like, then save the scene (Ctrl+S); the toolbar stays exactly as saved when Play starts. The land panel is hidden when Play starts and opens with the \"Thửa đất\" button.");
        EditorUtility.DisplayDialog("Suburbsim UI", string.Join("\n", report), "OK");
    }

    /// <summary>
    /// Toolbar buttons whose job the web app's navbar does: save, export and open a blueprint (Lưu / Xuất / Mở BTK),
    /// and the old feng shui button ("Yin Yang", replaced by the web app's "Phong thủy AI").
    /// </summary>
    private static bool IsHandledByWebApp(Button button)
    {
        if (button.name == "Yin Yang") return true;
        for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
        {
            string method = button.onClick.GetPersistentMethodName(i);
            if (method == "Save" || method == "Export" || method == "Import") return true;
        }
        return false;
    }

    private static Transform FindDeep(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
        return null;
    }
}
