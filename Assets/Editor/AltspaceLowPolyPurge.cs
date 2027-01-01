#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Fleet-wide purge tool removing low-poly mesh-based steam, smoke, exhaust, and plume objects
/// from Unity scenes while preserving legitimate glass/material names (e.g. "smoked glass").
/// Menu: Tools/Altspace Fleet/Purge Low-Poly Steam & Smoke
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceLowPolyPurge.PurgeAndSave
/// </summary>
public static class AltspaceLowPolyPurge
{
    private static readonly Regex SteamSmokeName = new Regex(
        @"\b(steam|smoke|plume|puff|exhaust_cloud|steam_vent_cloud|smoke_cloud)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SafeExclude = new Regex(
        @"(smoked[\s_-]*glass|smoked[\s_-]*window|smoked[\s_-]*mirror|smoked[\s_-]*lens|no[\s_-]*smoke|detector|alarm|sign|button|label|text|hud|icon|canister|vent|grate)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [MenuItem("Tools/Altspace Fleet/Purge Low-Poly Steam & Smoke")]
    public static void PurgeFromMenu() => RunPurge(saveScene: true, exitOnBatchMode: false);

    public static void PurgeAndSave() => RunPurge(saveScene: true, exitOnBatchMode: true);

    public static int PurgeActiveScene(out List<string> removedPaths)
    {
        removedPaths = new List<string>();
        var toRemove = new List<GameObject>();

        foreach (MeshFilter mf in UnityEngine.Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (mf == null || mf.gameObject == null) continue;
            string name = mf.gameObject.name;
            string path = GetPath(mf.transform);

            if (!SteamSmokeName.IsMatch(name) && !SteamSmokeName.IsMatch(path)) continue;
            if (SafeExclude.IsMatch(name) || SafeExclude.IsMatch(path)) continue;

            toRemove.Add(mf.gameObject);
        }

        // Deduplicate nested children whose parent is already marked for removal
        var removeSet = new HashSet<GameObject>(toRemove);
        var roots = new List<GameObject>();
        foreach (GameObject go in toRemove)
        {
            bool childOfRemoved = false;
            Transform p = go.transform.parent;
            while (p != null)
            {
                if (removeSet.Contains(p.gameObject)) { childOfRemoved = true; break; }
                p = p.parent;
            }
            if (!childOfRemoved) roots.Add(go);
        }

        foreach (GameObject go in roots)
        {
            removedPaths.Add(GetPath(go.transform));
            UnityEngine.Object.DestroyImmediate(go);
        }

        return roots.Count;
    }

    private static void RunPurge(bool saveScene, bool exitOnBatchMode)
    {
        string scenePath = Environment.GetEnvironmentVariable("ALTSPACE_SCENE_PATH");
        if (!string.IsNullOrEmpty(scenePath) && File.Exists(scenePath))
        {
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        }

        Scene scene = SceneManager.GetActiveScene();
        int count = PurgeActiveScene(out List<string> removed);

        if (count > 0 && saveScene)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        Debug.Log($"[AltspaceLowPolyPurge] Removed {count} low-poly steam/smoke mesh object(s) from '{scene.path}'.");
        foreach (string p in removed) Debug.Log("  - removed: " + p);

        if (exitOnBatchMode && Application.isBatchMode)
        {
            EditorApplication.Exit(0);
        }
    }

    private static string GetPath(Transform t)
    {
        var stack = new Stack<string>();
        while (t != null) { stack.Push(t.name); t = t.parent; }
        return string.Join("/", stack);
    }
}
#endif
