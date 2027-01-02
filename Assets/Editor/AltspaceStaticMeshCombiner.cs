#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Non-destructive spatial static mesh combiner for AltspaceVR (Unity 6 + Quest 2/3).
/// Groups eligible single-material opaque unbaked MeshRenderers by
/// (sharedMaterial, quantized world cell, shadowCastingMode, receiveShadows)
/// and merges groups of 2+ meshes into persistent assets under Assets/_StageCombinedMeshes/.
/// Never modifies baked lightmapped renderers (lightmapIndex &gt;= 0) or dynamic/interactive hierarchies.
/// </summary>
public static class AltspaceStaticMeshCombiner
{
    public const string CombinedMeshesDir = "Assets/_StageCombinedMeshes";
    public const string CombinedRootName = "_StageCombinedRoot";

    [Serializable]
    public class CombineReport
    {
        public string sceneName;
        public float cellSizeMeters;
        public int groupsCombined;
        public int renderersCombined;
        public int drawCallsSaved;
        public int leafObjectsDestroyed;
        public int leafObjectsPreserved;
        public int skippedNonReadable;
        public int skippedLightmap;
        public int skippedComponent;
        public int skippedMultiMat;
        public int skippedSubMesh;
        public int skippedTransparent;
        public int skippedNegScale;
        public int singletonGroups;
        public int skippedErrors;
    }

    private struct CombineGroupKey : IEquatable<CombineGroupKey>
    {
        public int materialId;
        public Vector3Int cell;
        public ShadowCastingMode shadowCastingMode;
        public bool receiveShadows;

        public bool Equals(CombineGroupKey other)
        {
            return materialId == other.materialId
                && cell.Equals(other.cell)
                && shadowCastingMode == other.shadowCastingMode
                && receiveShadows == other.receiveShadows;
        }

        public override bool Equals(object obj)
        {
            return obj is CombineGroupKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = materialId;
                hash = (hash * 397) ^ cell.GetHashCode();
                hash = (hash * 397) ^ (int)shadowCastingMode;
                hash = (hash * 397) ^ (receiveShadows ? 1 : 0);
                return hash;
            }
        }
    }

    private class GroupBucket
    {
        public Material material;
        public Vector3Int cell;
        public ShadowCastingMode shadowCastingMode;
        public bool receiveShadows;
        public List<MeshRenderer> renderers = new List<MeshRenderer>();
    }

    private struct SourceEntry
    {
        public MeshRenderer renderer;
        public MeshFilter filter;
        public Mesh mesh;
        public Mesh tempClone;
    }

    public static CombineReport CombineActiveScene(float cellSizeMeters = 32f)
    {
        Scene scene = SceneManager.GetActiveScene();
        float safeCellSize = Mathf.Max(1f, cellSizeMeters);
        var report = new CombineReport
        {
            sceneName = scene.name,
            cellSizeMeters = safeCellSize
        };

        Type[] forbiddenTypes = ResolveForbiddenTypes();
        Type objectIdType = FindType("BS.BSObjectId") ?? FindType("BSObjectId");

        MeshRenderer[] allRenderers = UnityEngine.Object.FindObjectsByType<MeshRenderer>(
            FindObjectsInactive.Exclude,
            FindObjectsSortMode.None);

        var groups = new Dictionary<CombineGroupKey, GroupBucket>();
        var seenRenderers = new HashSet<MeshRenderer>();

        for (int i = 0; i < allRenderers.Length; i++)
        {
            MeshRenderer mr = allRenderers[i];
            if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
            if (!seenRenderers.Add(mr)) continue;
            if (IsUnderCombinedRoot(mr.transform)) continue;

            // Protect baked lightmapped geometry
            if (mr.lightmapIndex >= 0)
            {
                report.skippedLightmap++;
                continue;
            }

            // Skip multi-material renderers
            Material[] mats = mr.sharedMaterials;
            if (mats == null || mats.Length != 1)
            {
                report.skippedMultiMat++;
                continue;
            }
            Material mat = mats[0];
            if (mat == null || mat.shader == null)
            {
                report.skippedMultiMat++;
                continue;
            }

            // Skip transparent materials
            if (mat.renderQueue >= (int)RenderQueue.Transparent)
            {
                report.skippedTransparent++;
                continue;
            }

            // Skip missing/multi-submesh filters
            MeshFilter mf = mr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null || mf.sharedMesh.subMeshCount != 1)
            {
                report.skippedSubMesh++;
                continue;
            }

            // Skip odd-negative scale transforms to avoid inverted triangle winding
            Vector3 lossy = mr.transform.lossyScale;
            if (lossy.x * lossy.y * lossy.z < 0f)
            {
                report.skippedNegScale++;
                continue;
            }

            // Skip dynamic, scripted, spawned, animated, physics, or LOD hierarchies
            if (HasForbiddenHierarchyComponent(mr.transform, forbiddenTypes, objectIdType))
            {
                report.skippedComponent++;
                continue;
            }

            Vector3Int cell = QuantizeCell(mr.transform.position, safeCellSize);
            var key = new CombineGroupKey
            {
                materialId = mat.GetInstanceID(),
                cell = cell,
                shadowCastingMode = mr.shadowCastingMode,
                receiveShadows = mr.receiveShadows
            };

            if (!groups.TryGetValue(key, out GroupBucket bucket))
            {
                bucket = new GroupBucket
                {
                    material = mat,
                    cell = cell,
                    shadowCastingMode = mr.shadowCastingMode,
                    receiveShadows = mr.receiveShadows
                };
                groups[key] = bucket;
            }
            bucket.renderers.Add(mr);
        }

        GameObject combinedRoot = null;
        int groupIndex = 0;

        foreach (KeyValuePair<CombineGroupKey, GroupBucket> kvp in groups)
        {
            GroupBucket bucket = kvp.Value;
            if (bucket.renderers.Count < 2)
            {
                report.singletonGroups++;
                continue;
            }

            var validEntries = new List<SourceEntry>(bucket.renderers.Count);
            var instances = new List<CombineInstance>(bucket.renderers.Count);
            long totalVerts = 0;

            try
            {
                for (int i = 0; i < bucket.renderers.Count; i++)
                {
                    MeshRenderer mr = bucket.renderers[i];
                    if (mr == null) continue;
                    MeshFilter mf = mr.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null || mf.sharedMesh.subMeshCount != 1) continue;

                    Mesh src = mf.sharedMesh;
                    Mesh meshToUse = null;
                    Mesh tempClone = null;

                    if (src.isReadable)
                    {
                        meshToUse = src;
                    }
                    else
                    {
                        try
                        {
                            tempClone = UnityEngine.Object.Instantiate(src);
                            if (tempClone != null && tempClone.isReadable && tempClone.vertexCount > 0)
                            {
                                meshToUse = tempClone;
                            }
                            else
                            {
                                if (tempClone != null) UnityEngine.Object.DestroyImmediate(tempClone);
                                tempClone = null;
                                report.skippedNonReadable++;
                                continue;
                            }
                        }
                        catch
                        {
                            if (tempClone != null) UnityEngine.Object.DestroyImmediate(tempClone);
                            tempClone = null;
                            report.skippedNonReadable++;
                            continue;
                        }
                    }

                    int vertCount = meshToUse.vertexCount;
                    if (vertCount <= 0)
                    {
                        if (tempClone != null) UnityEngine.Object.DestroyImmediate(tempClone);
                        report.skippedNonReadable++;
                        continue;
                    }

                    validEntries.Add(new SourceEntry
                    {
                        renderer = mr,
                        filter = mf,
                        mesh = meshToUse,
                        tempClone = tempClone
                    });
                    instances.Add(new CombineInstance
                    {
                        mesh = meshToUse,
                        subMeshIndex = 0,
                        transform = mr.transform.localToWorldMatrix
                    });
                    totalVerts += vertCount;
                }

                if (validEntries.Count < 2)
                {
                    continue;
                }

                EnsureFolder(CombinedMeshesDir);

                var combined = new Mesh
                {
                    name = "Combined_" + SanitizeAssetName(bucket.material.name)
                        + "_c" + bucket.cell.x + "_" + bucket.cell.y + "_" + bucket.cell.z
                        + "_" + groupIndex
                };
                combined.indexFormat = totalVerts > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;

                bool ok = false;
                try
                {
                    combined.CombineMeshes(instances.ToArray(), true, true, false);
                    combined.RecalculateBounds();
                    ok = combined.vertexCount > 0 && combined.GetIndexCount(0) >= 3;
                }
                catch (Exception ex)
                {
                    report.skippedErrors++;
                    Debug.LogWarning("[AltspaceStaticMeshCombiner] CombineMeshes failed for '" + bucket.material.name + "': " + ex.Message);
                }

                if (!ok)
                {
                    UnityEngine.Object.DestroyImmediate(combined);
                    continue;
                }

                string assetPath = AssetDatabase.GenerateUniqueAssetPath(
                    CombinedMeshesDir + "/" + combined.name + ".asset");
                AssetDatabase.CreateAsset(combined, assetPath);

                if (combinedRoot == null)
                {
                    combinedRoot = GetOrCreateCombinedRoot();
                }

                var combinedGo = new GameObject(combined.name);
                combinedGo.transform.SetParent(combinedRoot.transform, false);
                combinedGo.transform.localPosition = Vector3.zero;
                combinedGo.transform.localRotation = Quaternion.identity;
                combinedGo.transform.localScale = Vector3.one;
                combinedGo.isStatic = true;

                MeshFilter outMf = combinedGo.AddComponent<MeshFilter>();
                outMf.sharedMesh = combined;

                MeshRenderer outMr = combinedGo.AddComponent<MeshRenderer>();
                outMr.sharedMaterial = bucket.material;
                outMr.shadowCastingMode = bucket.shadowCastingMode;
                outMr.receiveShadows = bucket.receiveShadows;
                EditorUtility.SetDirty(combinedGo);

                for (int i = 0; i < validEntries.Count; i++)
                {
                    SourceEntry entry = validEntries[i];
                    if (entry.renderer == null || entry.filter == null) continue;
                    GameObject leafGo = entry.renderer.gameObject;
                    UnityEngine.Object.DestroyImmediate(entry.renderer);
                    UnityEngine.Object.DestroyImmediate(entry.filter);

                    // Preserve leaf if it carries colliders, children, or any extra components (incl. missing scripts)
                    bool hasChildren = leafGo.transform.childCount > 0;
                    bool hasExtraComponents = leafGo.GetComponents<Component>().Length > 1;
                    if (!hasChildren && !hasExtraComponents)
                    {
                        UnityEngine.Object.DestroyImmediate(leafGo);
                        report.leafObjectsDestroyed++;
                    }
                    else
                    {
                        EditorUtility.SetDirty(leafGo);
                        report.leafObjectsPreserved++;
                    }
                }

                report.groupsCombined++;
                report.renderersCombined += validEntries.Count;
                report.drawCallsSaved += (validEntries.Count - 1);
                groupIndex++;
            }
            catch (Exception ex)
            {
                report.skippedErrors++;
                Debug.LogWarning("[AltspaceStaticMeshCombiner] Group failed for '" + bucket.material.name + "': " + ex.Message);
            }
            finally
            {
                for (int i = 0; i < validEntries.Count; i++)
                {
                    if (validEntries[i].tempClone != null)
                    {
                        UnityEngine.Object.DestroyImmediate(validEntries[i].tempClone);
                    }
                }
            }
        }

        if (report.groupsCombined > 0)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            AssetDatabase.SaveAssets();
        }

        Debug.Log($"[AltspaceStaticMeshCombiner] {scene.name}: groups={report.groupsCombined}, renderers={report.renderersCombined}, drawCallsSaved={report.drawCallsSaved}, destroyed={report.leafObjectsDestroyed}, preserved={report.leafObjectsPreserved}, skippedLightmap={report.skippedLightmap}, skippedComponent={report.skippedComponent}, skippedMultiMat={report.skippedMultiMat}, skippedSubMesh={report.skippedSubMesh}, skippedTransparent={report.skippedTransparent}, skippedNonReadable={report.skippedNonReadable}, skippedNegScale={report.skippedNegScale}, singletonGroups={report.singletonGroups}, skippedErrors={report.skippedErrors}");
        return report;
    }

    private static Vector3Int QuantizeCell(Vector3 position, float cellSizeMeters)
    {
        return new Vector3Int(
            Mathf.FloorToInt(position.x / cellSizeMeters),
            Mathf.FloorToInt(position.y / cellSizeMeters),
            Mathf.FloorToInt(position.z / cellSizeMeters));
    }

    private static GameObject GetOrCreateCombinedRoot()
    {
        GameObject existing = GameObject.Find(CombinedRootName);
        if (existing != null)
        {
            existing.transform.position = Vector3.zero;
            existing.transform.rotation = Quaternion.identity;
            existing.transform.localScale = Vector3.one;
            existing.isStatic = true;
            return existing;
        }
        var root = new GameObject(CombinedRootName);
        root.transform.position = Vector3.zero;
        root.transform.rotation = Quaternion.identity;
        root.transform.localScale = Vector3.one;
        root.isStatic = true;
        return root;
    }

    private static bool IsUnderCombinedRoot(Transform t)
    {
        Transform cur = t;
        while (cur != null)
        {
            if (string.Equals(cur.name, CombinedRootName, StringComparison.Ordinal)) return true;
            cur = cur.parent;
        }
        return false;
    }

    private static Type[] ResolveForbiddenTypes()
    {
        var list = new List<Type>
        {
            typeof(Animator),
            typeof(Animation),
            typeof(SkinnedMeshRenderer),
            typeof(LODGroup),
            typeof(ParticleSystem),
            typeof(Rigidbody)
        };

        Type objectId = FindType("BS.BSObjectId") ?? FindType("BSObjectId");
        if (objectId != null) list.Add(objectId);

        Type spawn = FindType("BS.BSSpawn") ?? FindType("BSSpawn");
        if (spawn != null) list.Add(spawn);

        return list.ToArray();
    }

    private static bool HasForbiddenHierarchyComponent(Transform t, Type[] forbiddenTypes, Type objectIdType)
    {
        Transform cur = t;
        while (cur != null)
        {
            for (int i = 0; i < forbiddenTypes.Length; i++)
            {
                Type ft = forbiddenTypes[i];
                if (ft == null) continue;
                if (cur.GetComponent(ft) != null)
                {
                    if (ft == objectIdType && cur.parent == null && cur.childCount > 8)
                    {
                        continue;
                    }
                    return true;
                }
            }
            cur = cur.parent;
        }

        for (int i = 0; i < forbiddenTypes.Length; i++)
        {
            Type ft = forbiddenTypes[i];
            if (ft == null) continue;
            if (t.GetComponentInChildren(ft, true) != null)
            {
                return true;
            }
        }
        return false;
    }

    private static void EnsureFolder(string assetPath)
    {
        if (AssetDatabase.IsValidFolder(assetPath)) return;
        int slash = assetPath.LastIndexOf('/');
        if (slash > 0)
        {
            string parent = assetPath.Substring(0, slash);
            string leaf = assetPath.Substring(slash + 1);
            if (!AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }
            if (!string.IsNullOrEmpty(leaf))
            {
                AssetDatabase.CreateFolder(parent, leaf);
            }
        }
    }

    private static string SanitizeAssetName(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "Material";
        char[] chars = raw.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_' && chars[i] != '-')
            {
                chars[i] = '_';
            }
        }
        string cleaned = new string(chars).Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "Material" : cleaned;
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
