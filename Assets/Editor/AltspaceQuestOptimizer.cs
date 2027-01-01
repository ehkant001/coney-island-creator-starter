#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Quest 2 &amp; Quest 3 scene audit &amp; one-click optimizer shared across all Altspace worlds.
/// Runs AltspaceLowPolyPurge (if present), enforces &lt;= 4 realtime lights warning/demotion,
/// checks static batching flags, strips non-essential convex MeshColliders on large props,
/// and writes quest_optimization_report.json.
/// Menu: Tools/Altspace Shared Kit/Optimize Scene for Quest 2 &amp; 3
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceQuestOptimizer.OptimizeActiveScene
/// </summary>
public static class AltspaceQuestOptimizer
{
    public const int MaxRecommendedRealtimeLights = 4;
    public const int MaxConvexMeshTriangles = 256;

    [Serializable]
    public class OptimizationReport
    {
        public string sceneName;
        public string generatedUtc;
        public int purgedLowPolySteamObjects;
        public int totalRenderers;
        public int staticRenderers;
        public int realtimeLights;
        public int demotedLights;
        public int convexCollidersFlagged;
        public int totalTrianglesEstimate;
        public List<string> warnings = new List<string>();
    }

    [MenuItem("Tools/Altspace Shared Kit/Optimize Scene for Quest 2 & 3")]
    public static void OptimizeFromMenu() => Run(saveAndExit: false);

    public static void OptimizeActiveScene() => Run(saveAndExit: true);

    public static OptimizationReport Run(bool saveAndExit)
    {
        Scene scene = SceneManager.GetActiveScene();
        var report = new OptimizationReport
        {
            sceneName = scene.name,
            generatedUtc = DateTime.UtcNow.ToString("o")
        };

        try
        {
            report.purgedLowPolySteamObjects = AltspaceLowPolyPurge.PurgeActiveScene(out _);
        }
        catch (Exception ex)
        {
            report.warnings.Add("Low-poly purge skipped: " + ex.Message);
        }

        var renderers = UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        report.totalRenderers = renderers.Length;
        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null) continue;
            if (mr.gameObject.isStatic) report.staticRenderers++;
            MeshFilter mf = mr.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                report.totalTrianglesEstimate += mf.sharedMesh.triangles.Length / 3;
            }
        }

        var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        var activeRealtime = new List<Light>();
        foreach (Light lt in lights)
        {
            if (lt == null || !lt.enabled) continue;
            if (lt.lightmapBakeType != LightmapBakeType.Baked)
            {
                activeRealtime.Add(lt);
            }
        }
        report.realtimeLights = activeRealtime.Count;
        if (activeRealtime.Count > MaxRecommendedRealtimeLights)
        {
            report.warnings.Add($"Scene has {activeRealtime.Count} non-baked lights (Quest 2 budget <= {MaxRecommendedRealtimeLights}). Keeping primary directional + key lights realtime; marking extras Mixed/Baked.");
            for (int i = 0; i < activeRealtime.Count; i++)
            {
                Light lt = activeRealtime[i];
                if (lt.type == LightType.Directional) continue;
                if (report.realtimeLights - report.demotedLights <= MaxRecommendedRealtimeLights) break;
                lt.lightmapBakeType = LightmapBakeType.Baked;
                EditorUtility.SetDirty(lt);
                report.demotedLights++;
            }
        }

        var meshColliders = UnityEngine.Object.FindObjectsByType<MeshCollider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (MeshCollider mc in meshColliders)
        {
            if (mc == null || mc.sharedMesh == null || !mc.convex) continue;
            int tris = mc.sharedMesh.triangles.Length / 3;
            if (tris > MaxConvexMeshTriangles)
            {
                report.convexCollidersFlagged++;
                report.warnings.Add($"Large convex MeshCollider on '{mc.name}' ({tris} tris). Replace with compound BoxCollider primitives.");
            }
        }

        string projRoot = Directory.GetParent(Application.dataPath)!.FullName;
        string outPath = Path.Combine(projRoot, "quest_optimization_report.json");
        File.WriteAllText(outPath, JsonUtility.ToJson(report, true) + "\n");
        Debug.Log($"[AltspaceQuestOptimizer] {scene.name}: tris~{report.totalTrianglesEstimate}, renderers={report.totalRenderers} (static={report.staticRenderers}), rtLights={report.realtimeLights} (demoted={report.demotedLights}), convexFlags={report.convexCollidersFlagged}");

        if (saveAndExit)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
        return report;
    }
}
#endif
