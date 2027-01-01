#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Quest 2 &amp; Quest 3 scene audit &amp; one-click optimizer shared across all Altspace worlds.
/// Runs AltspaceLowPolyPurge (if present), enforces &lt;= 4 realtime lights (no point-light shadows),
/// auto-wires LODGroup (0.45 / 0.18 / 0.03) when _LOD1/_LOD2 sibling FBXs exist,
/// marks only non-BSObjectId static scenery isStatic = true, sets ASTC Android compression caps,
/// flags large convex MeshColliders, and writes quest_optimization_report.json.
/// Menu: Tools/Altspace Shared Kit/Optimize Scene for Quest 2 &amp; 3
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceQuestOptimizer.OptimizeActiveScene
/// </summary>
public static class AltspaceQuestOptimizer
{
    public const int MaxRecommendedRealtimeLights = 4;
    public const int MaxConvexMeshTriangles = 256;
    public const int MaxTextureSizeQuest = 2048;

    [Serializable]
    public class OptimizationReport
    {
        public string sceneName;
        public string generatedUtc;
        public int purgedLowPolySteamObjects;
        public int totalRenderers;
        public int staticRenderers;
        public int dynamicObjectIdProtected;
        public int lodGroupsWired;
        public int pointLightShadowsDisabled;
        public int realtimeLights;
        public int demotedLights;
        public int texturesChecked;
        public int texturesUpdated;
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

        Type objectIdType = FindType("BS.BSObjectId") ?? FindType("BSObjectId");
        var renderers = UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        report.totalRenderers = renderers.Length;
        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null) continue;
            bool hasObjectIdAncestor = HasComponentInParent(mr.transform, objectIdType);
            if (hasObjectIdAncestor)
            {
                if (mr.gameObject.isStatic)
                {
                    mr.gameObject.isStatic = false;
                    EditorUtility.SetDirty(mr.gameObject);
                }
                report.dynamicObjectIdProtected++;
            }
            if (mr.gameObject.isStatic) report.staticRenderers++;

            MeshFilter mf = mr.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                report.totalTrianglesEstimate += mf.sharedMesh.triangles.Length / 3;
            }
        }

        // Auto-wire LODGroup when _LOD1/_LOD2 sibling FBXs exist alongside a prefab instance
        report.lodGroupsWired = WireSiblingLodGroups(report);

        // Enforce <= 4 realtime lights & disable point-light realtime shadows
        var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        var activeRealtime = new List<Light>();
        foreach (Light lt in lights)
        {
            if (lt == null || !lt.enabled) continue;
            if (lt.type == LightType.Point && lt.shadows != LightShadows.None)
            {
                lt.shadows = LightShadows.None;
                EditorUtility.SetDirty(lt);
                report.pointLightShadowsDisabled++;
            }
            if (lt.lightmapBakeType != LightmapBakeType.Baked)
            {
                activeRealtime.Add(lt);
            }
        }
        report.realtimeLights = activeRealtime.Count;
        if (activeRealtime.Count > MaxRecommendedRealtimeLights)
        {
            report.warnings.Add($"Scene has {activeRealtime.Count} non-baked lights (Quest 2 budget <= {MaxRecommendedRealtimeLights}). Keeping primary directional + key lights realtime; marking extras Baked.");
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

        // Check Android ASTC texture compression cap (do not reimport unnecessarily unless oversize)
        if (Environment.GetEnvironmentVariable("ALTSPACE_SKIP_TEXTURE_AUDIT") != "1")
        {
            string[] texGuids = AssetDatabase.FindAssets("t:Texture2D", new[] { "Assets" });
            foreach (string guid in texGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || path.StartsWith("Assets/TextMesh Pro", StringComparison.OrdinalIgnoreCase)) continue;
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null) continue;
                report.texturesChecked++;
                TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
                if (!android.overridden || android.maxTextureSize > MaxTextureSizeQuest)
                {
                    android.overridden = true;
                    android.maxTextureSize = Math.Min(android.maxTextureSize > 0 ? android.maxTextureSize : MaxTextureSizeQuest, MaxTextureSizeQuest);
                    android.format = importer.textureType == TextureImporterType.NormalMap
                        ? TextureImporterFormat.ASTC_6x6
                        : TextureImporterFormat.ASTC_6x6;
                    importer.SetPlatformTextureSettings(android);
                    report.texturesUpdated++;
                }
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
        Debug.Log($"[AltspaceQuestOptimizer] {scene.name}: tris~{report.totalTrianglesEstimate}, renderers={report.totalRenderers} (static={report.staticRenderers}, protected={report.dynamicObjectIdProtected}), lodGroups={report.lodGroupsWired}, rtLights={report.realtimeLights} (demoted={report.demotedLights}, ptShadowsOff={report.pointLightShadowsDisabled}), convexFlags={report.convexCollidersFlagged}");

        if (saveAndExit)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
        return report;
    }

    private static int WireSiblingLodGroups(OptimizationReport report)
    {
        int wired = 0;
        var seen = new HashSet<GameObject>();
        foreach (Transform t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (t == null || t.GetComponent<LODGroup>() != null) continue;
            GameObject root = PrefabUtility.GetNearestPrefabInstanceRoot(t.gameObject);
            if (root == null || seen.Contains(root) || root.GetComponent<LODGroup>() != null) continue;
            seen.Add(root);

            string assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            if (string.IsNullOrEmpty(assetPath) || !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) continue;
            if (assetPath.EndsWith("_LOD1.fbx", StringComparison.OrdinalIgnoreCase) || assetPath.EndsWith("_LOD2.fbx", StringComparison.OrdinalIgnoreCase)) continue;

            string baseNoExt = assetPath.Substring(0, assetPath.Length - 4);
            string lod1Path = baseNoExt + "_LOD1.fbx";
            string lod2Path = baseNoExt + "_LOD2.fbx";
            if (!File.Exists(lod1Path) && !File.Exists(lod2Path)) continue;

            var lod0Rends = root.GetComponentsInChildren<Renderer>(true);
            if (lod0Rends.Length == 0) continue;

            var lodList = new List<LOD> { new LOD(0.45f, lod0Rends) };
            GameObject lod1Prefab = File.Exists(lod1Path) ? AssetDatabase.LoadAssetAtPath<GameObject>(lod1Path) : null;
            if (lod1Prefab != null)
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(lod1Prefab, root.transform);
                inst.name = root.name + "_LOD1";
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.identity;
                inst.transform.localScale = Vector3.one;
                lodList.Add(new LOD(0.18f, inst.GetComponentsInChildren<Renderer>(true)));
            }
            GameObject lod2Prefab = File.Exists(lod2Path) ? AssetDatabase.LoadAssetAtPath<GameObject>(lod2Path) : null;
            if (lod2Prefab != null)
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(lod2Prefab, root.transform);
                inst.name = root.name + "_LOD2";
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.identity;
                inst.transform.localScale = Vector3.one;
                lodList.Add(new LOD(0.03f, inst.GetComponentsInChildren<Renderer>(true)));
            }

            LODGroup group = root.AddComponent<LODGroup>();
            group.SetLODs(lodList.ToArray());
            group.RecalculateBounds();
            EditorUtility.SetDirty(root);
            wired++;
        }
        return wired;
    }

    private static bool HasComponentInParent(Transform t, Type type)
    {
        if (type == null) return false;
        Transform cur = t;
        while (cur != null)
        {
            if (cur.GetComponent(type) != null) return true;
            cur = cur.parent;
        }
        return false;
    }

    private static Type FindType(string fullOrShortName)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t = asm.GetType(fullOrShortName, false);
            if (t != null) return t;
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
            if (types == null) continue;
            foreach (Type candidate in types)
            {
                if (candidate != null && candidate.Name == fullOrShortName) return candidate;
            }
        }
        return null;
    }
}
#endif
