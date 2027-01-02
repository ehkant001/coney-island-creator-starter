#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Quest 2 &amp; Quest 3 scene audit &amp; one-click optimizer shared across all Altspace worlds.
/// Runs AltspaceLowPolyPurge (if present), ensures an active URP pipeline asset,
/// enforces &lt;= 4 realtime lights (no point-light shadows) when unbaked,
/// auto-wires LODGroup (0.45 / 0.18 / 0.03) when _LOD1/_LOD2 sibling FBXs exist,
/// marks only non-BSObjectId static scenery isStatic = true while protecting baked lightmaps,
/// sets ASTC Android compression caps, persists materials &amp; enables GPU instancing,
/// deduplicates identical opaque materials, smooths faceted foliage normals when unbaked,
/// configures horizon fog/trilight when unbaked and removes realtime reflection probes in headless runs,
/// flags large convex MeshColliders, and writes quest_optimization_report.json.
/// Menu: Tools/Altspace Shared Kit/Optimize Scene for Quest 2 &amp; 3
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceQuestOptimizer.OptimizeActiveScene
/// </summary>
public static class AltspaceQuestOptimizer
{
    public const int MaxRecommendedRealtimeLights = 4;
    public const int MaxConvexMeshTriangles = 256;
    public const int MaxTextureSizeQuest = 2048;
    private const string SharedPbrDir = "Assets/AltspaceSharedPbr";
    private const string GeneratedMatsDir = "Assets/AltspaceSharedPbr/GeneratedMats";
    private const string GeneratedMeshesDir = "Assets/AltspaceSharedPbr/GeneratedMeshes";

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
        public int materialsDeduplicated;
        public int instancingEnabledCount;
        public int pbrMicroDetailApplied;
        public int foliageMeshesSmoothed;
        public int staticMeshesCombined;
        public int drawCallsSaved;
        public bool urpPipelineEnsured;
        public bool reflectionProbeEnsured;
        public bool atmosphereConfigured;
        public List<string> warnings = new List<string>();
    }

    [MenuItem("Tools/Altspace Shared Kit/Optimize Scene for Quest 2 & 3")]
    public static void OptimizeFromMenu() => Run(saveAndExit: false);

    public static void OptimizeActiveScene() => Run(saveAndExit: true);

    public static OptimizationReport Run(bool saveAndExit)
    {
        Scene scene = SceneManager.GetActiveScene();
        string envScene = Environment.GetEnvironmentVariable("ALTSPACE_SCENE_PATH");
        if (saveAndExit && !string.IsNullOrEmpty(envScene))
        {
            string normEnv = envScene.Replace('\\', '/');
            bool isHydratedStub = normEnv.IndexOf("/HydratedBase/", StringComparison.OrdinalIgnoreCase) >= 0
                && !string.IsNullOrEmpty(scene.path)
                && scene.path.Replace('\\', '/').IndexOf("/HydratedBase/", StringComparison.OrdinalIgnoreCase) < 0;
            if (!isHydratedStub && File.Exists(normEnv) && !string.Equals(scene.path, normEnv, StringComparison.OrdinalIgnoreCase))
            {
                scene = EditorSceneManager.OpenScene(normEnv, OpenSceneMode.Single);
            }
        }
        var report = new OptimizationReport
        {
            sceneName = scene.name,
            generatedUtc = DateTime.UtcNow.ToString("o")
        };

        report.urpPipelineEnsured = EnsureActiveUrpPipelineAsset();

        try
        {
            report.purgedLowPolySteamObjects = AltspaceLowPolyPurge.PurgeActiveScene(out _);
        }
        catch (Exception ex)
        {
            report.warnings.Add("Low-poly purge skipped: " + ex.Message);
        }

        bool hasBakedLightmaps = (LightmapSettings.lightmaps != null && LightmapSettings.lightmaps.Length > 0)
            || Directory.Exists("ProjectSettings/AltspaceVRKitBakes");

        Type objectIdType = FindType("BS.BSObjectId") ?? FindType("BSObjectId");
        var renderers = UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        report.totalRenderers = renderers.Length;
        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null) continue;
            bool hasObjectIdAncestor = HasDynamicObjectIdAncestor(mr.transform, objectIdType);
            if (hasObjectIdAncestor)
            {
                if (mr.gameObject.isStatic && !hasBakedLightmaps && mr.lightmapIndex < 0)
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

        // Smooth faceted low-poly foliage normals at stage time when no baked lightmaps exist
        if (!hasBakedLightmaps)
        {
            report.foliageMeshesSmoothed = SmoothFacetedFoliageMeshes(renderers, objectIdType);
        }

        // Repair broken/null shaders, strip legacy micro-normal maps, persist materials, tune smoothness & enable GPU instancing
        ApplySharedPbrMicroDetail(renderers, report);

        // Collapse duplicate identical opaque material instances to reduce draw calls
        report.materialsDeduplicated = ConsolidateDuplicateMaterials(renderers);

        // Horizon-matched atmospheric fog/trilight when unbaked; strip realtime reflection probes for headless safety
        ConfigureAtmosphereAndReflections(scene, report, hasBakedLightmaps);

        // Auto-wire LODGroup when _LOD1/_LOD2 sibling FBXs exist alongside a prefab instance
        if (!hasBakedLightmaps)
        {
            report.lodGroupsWired = WireSiblingLodGroups(report);
        }

        // Enforce <= 4 realtime lights & disable point-light realtime shadows (including on non-baked lights in baked scenes)
        var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        var activeRealtime = new List<Light>();
        foreach (Light lt in lights)
        {
            if (lt == null || !lt.enabled) continue;
            if (lt.lightmapBakeType != LightmapBakeType.Baked)
            {
                if (lt.type == LightType.Point && lt.shadows != LightShadows.None)
                {
                    lt.shadows = LightShadows.None;
                    EditorUtility.SetDirty(lt);
                    report.pointLightShadowsDisabled++;
                }
                activeRealtime.Add(lt);
            }
        }
        report.realtimeLights = activeRealtime.Count;
        if (activeRealtime.Count > MaxRecommendedRealtimeLights)
        {
            activeRealtime.Sort((a, b) =>
            {
                bool aDir = a.type == LightType.Directional;
                bool bDir = b.type == LightType.Directional;
                if (aDir != bDir) return aDir ? -1 : 1;
                float aWeight = a.intensity * Mathf.Max(1f, a.range);
                float bWeight = b.intensity * Mathf.Max(1f, b.range);
                return bWeight.CompareTo(aWeight);
            });
            report.warnings.Add($"Scene has {activeRealtime.Count} non-baked lights (Quest 2 budget <= {MaxRecommendedRealtimeLights}, baked={hasBakedLightmaps}). Keeping directional + top key lights realtime; marking excess non-directional lights Baked.");
            for (int i = MaxRecommendedRealtimeLights; i < activeRealtime.Count; i++)
            {
                Light lt = activeRealtime[i];
                if (lt.type == LightType.Directional) continue;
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
                    android.format = TextureImporterFormat.ASTC_6x6;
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

        // Combine eligible static unbaked single-material meshes when running headless save/build passes
        if (saveAndExit && Environment.GetEnvironmentVariable("ALTSPACE_DISABLE_STATIC_COMBINE") != "1")
        {
            try
            {
                AltspaceStaticMeshCombiner.CombineReport combineReport = AltspaceStaticMeshCombiner.CombineActiveScene(32f);
                if (combineReport != null)
                {
                    report.staticMeshesCombined = combineReport.renderersCombined;
                    report.drawCallsSaved = combineReport.drawCallsSaved;
                    if (combineReport.skippedNonReadable > 0 || combineReport.skippedErrors > 0)
                    {
                        report.warnings.Add($"Static mesh combiner skipped {combineReport.skippedNonReadable} non-readable and {combineReport.skippedErrors} errored meshes.");
                    }
                }
            }
            catch (Exception ex)
            {
                report.warnings.Add("Static mesh combine skipped: " + ex.Message);
                Debug.LogWarning("[AltspaceQuestOptimizer] Static mesh combine skipped: " + ex.Message);
            }
        }

        string projRoot = Directory.GetParent(Application.dataPath)!.FullName;
        string outPath = Path.Combine(projRoot, "quest_optimization_report.json");
        File.WriteAllText(outPath, JsonUtility.ToJson(report, true) + "\n");
        Debug.Log($"[AltspaceQuestOptimizer] {scene.name}: urp={report.urpPipelineEnsured}, baked={hasBakedLightmaps}, tris~{report.totalTrianglesEstimate}, renderers={report.totalRenderers} (static={report.staticRenderers}, protected={report.dynamicObjectIdProtected}), combined={report.staticMeshesCombined} (drawsSaved={report.drawCallsSaved}), lodGroups={report.lodGroupsWired}, rtLights={report.realtimeLights} (demoted={report.demotedLights}, ptShadowsOff={report.pointLightShadowsDisabled}), pbr={report.pbrMicroDetailApplied}, inst={report.instancingEnabledCount}, dedup={report.materialsDeduplicated}, foliage={report.foliageMeshesSmoothed}, probe={report.reflectionProbeEnsured}, atmo={report.atmosphereConfigured}, convexFlags={report.convexCollidersFlagged}");

        if (saveAndExit)
        {
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
        return report;
    }

    private static void EnsureFolder(string assetPath)
    {
        if (AssetDatabase.IsValidFolder(assetPath)) return;
        string parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
        string leaf = Path.GetFileName(assetPath);
        if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
        {
            EnsureFolder(parent);
        }
        if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(leaf))
        {
            AssetDatabase.CreateFolder(parent, leaf);
        }
    }

    private static bool EnsureActiveUrpPipelineAsset()
    {
        UniversalRenderPipelineAsset urp = GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
        if (urp == null)
        {
            string[] guids = AssetDatabase.FindAssets("t:UniversalRenderPipelineAsset", new[] { "Assets" });
            if (guids != null)
            {
                for (int i = 0; i < guids.Length; i++)
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(guids[i]);
                    var candidate = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(assetPath);
                    if (candidate != null)
                    {
                        urp = candidate;
                        break;
                    }
                }
            }
        }
        if (urp == null)
        {
            EnsureFolder(SharedPbrDir);
            string urpAssetPath = SharedPbrDir + "/AltspaceDefaultURP.asset";
            urp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(urpAssetPath);
            if (urp == null)
            {
                urp = UniversalRenderPipelineAsset.Create();
                urp.LoadBuiltinRendererData();
                urp.supportsHDR = false;
                urp.msaaSampleCount = 4;
                urp.renderScale = 1f;
                urp.shadowDistance = 50f;
                urp.supportsCameraDepthTexture = false;
                urp.supportsCameraOpaqueTexture = false;
                AssetDatabase.CreateAsset(urp, urpAssetPath);
                EditorUtility.SetDirty(urp);
            }
        }
        if (urp == null) return false;
        if (GraphicsSettings.defaultRenderPipeline == null)
        {
            GraphicsSettings.defaultRenderPipeline = urp;
        }
        int origQ = QualitySettings.GetQualityLevel();
        for (int q = 0; q < QualitySettings.names.Length; q++)
        {
            QualitySettings.SetQualityLevel(q, false);
            if (QualitySettings.renderPipeline == null)
            {
                QualitySettings.renderPipeline = urp;
            }
        }
        QualitySettings.SetQualityLevel(origQ, false);
        return true;
    }

    private static Material EnsureFallbackSlateMaterial()
    {
        EnsureFolder(SharedPbrDir);
        string assetPath = SharedPbrDir + "/Mat_AltspaceFallbackSlate.mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
        if (mat != null && mat.shader != null && mat.shader.name.IndexOf("InternalError", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return mat;
        }
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) lit = Shader.Find("Universal Render Pipeline/Simple Lit");
        if (lit == null) lit = Shader.Find("Standard");
        if (lit == null) return null;
        if (mat == null)
        {
            mat = new Material(lit) { name = "Mat_AltspaceFallbackSlate" };
            AssetDatabase.CreateAsset(mat, assetPath);
        }
        else
        {
            mat.shader = lit;
        }
        Color slate = new Color(0.24f, 0.27f, 0.32f, 1f);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", slate);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", slate);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.35f);
        mat.enableInstancing = true;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static bool IsTargetUrpLitMaterial(Material mat)
    {
        if (mat == null || mat.shader == null) return false;
        string sn = mat.shader.name;
        return sn == "Universal Render Pipeline/Lit"
            || sn == "Universal Render Pipeline/Simple Lit"
            || sn == "Standard";
    }

    private static Color ReadMaterialBaseColor(Material mat)
    {
        if (mat.HasProperty("_BaseColor")) return mat.GetColor("_BaseColor");
        if (mat.HasProperty("_Color")) return mat.GetColor("_Color");
        return Color.white;
    }

    private static Texture ReadMaterialMainTex(Material mat)
    {
        if (mat.HasProperty("_BaseMap")) return mat.GetTexture("_BaseMap");
        if (mat.HasProperty("_MainTex")) return mat.GetTexture("_MainTex");
        return null;
    }

    private static void ApplySharedPbrMicroDetail(MeshRenderer[] renderers, OptimizationReport report)
    {
        Material fallbackSlate = null;
        var touched = new HashSet<Material>();
        var persistedMap = new Dictionary<Material, Material>();
        int matIdx = 0;

        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null) continue;
            Material[] mats = mr.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;
            bool changedArray = false;

            for (int i = 0; i < mats.Length; i++)
            {
                Material mat = mats[i];
                if (mat == null || mat.shader == null || mat.shader.name.IndexOf("InternalError", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (fallbackSlate == null) fallbackSlate = EnsureFallbackSlateMaterial();
                    if (fallbackSlate != null)
                    {
                        mats[i] = fallbackSlate;
                        mat = fallbackSlate;
                        changedArray = true;
                        report.pbrMicroDetailApplied++;
                    }
                    else
                    {
                        continue;
                    }
                }
                if (!IsTargetUrpLitMaterial(mat)) continue;

                // Persist unpersisted in-memory materials so headless export never loses surface shading
                if (string.IsNullOrEmpty(AssetDatabase.GetAssetPath(mat)))
                {
                    if (!persistedMap.TryGetValue(mat, out Material saved))
                    {
                        EnsureFolder(GeneratedMatsDir);
                        string safeName = SanitizeAssetName(mat.name) + "_" + (matIdx++);
                        string dst = AssetDatabase.GenerateUniqueAssetPath(GeneratedMatsDir + "/" + safeName + ".mat");
                        saved = new Material(mat);
                        AssetDatabase.CreateAsset(saved, dst);
                        persistedMap[mat] = saved;
                    }
                    mats[i] = saved;
                    mat = saved;
                    changedArray = true;
                }

                if (!touched.Add(mat)) continue;

                if (!mat.enableInstancing)
                {
                    mat.enableInstancing = true;
                    report.instancingEnabledCount++;
                    EditorUtility.SetDirty(mat);
                }

                // Clear any cached procedural micro-normal map from earlier runs to avoid shader-variant explosion
                if (mat.HasProperty("_BumpMap"))
                {
                    Texture existingBump = mat.GetTexture("_BumpMap");
                    if (existingBump != null
                        && (existingBump.name.IndexOf("MicroStoneNormal", StringComparison.OrdinalIgnoreCase) >= 0
                            || existingBump.name.IndexOf("MicroBrushedNormal", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        mat.SetTexture("_BumpMap", null);
                        mat.DisableKeyword("_NORMALMAP");
                        EditorUtility.SetDirty(mat);
                    }
                }

                bool isOpaque = !mat.HasProperty("_Surface") || mat.GetFloat("_Surface") < 0.5f;
                if (!isOpaque) continue;

                float metallic = mat.HasProperty("_Metallic") ? mat.GetFloat("_Metallic") : 0f;
                bool isMetallic = metallic >= 0.45f;

                if (mat.HasProperty("_Smoothness"))
                {
                    float sm = mat.GetFloat("_Smoothness");
                    if (Mathf.Abs(sm - 0.5f) < 0.01f)
                    {
                        mat.SetFloat("_Smoothness", isMetallic ? 0.66f : 0.28f);
                        report.pbrMicroDetailApplied++;
                        EditorUtility.SetDirty(mat);
                    }
                }
            }

            if (changedArray)
            {
                mr.sharedMaterials = mats;
                EditorUtility.SetDirty(mr);
            }
        }
    }

    private static int ConsolidateDuplicateMaterials(MeshRenderer[] renderers)
    {
        var canonicalByKey = new Dictionary<string, Material>(StringComparer.Ordinal);
        int deduplicated = 0;

        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null) continue;
            Material[] mats = mr.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;
            bool changed = false;

            for (int i = 0; i < mats.Length; i++)
            {
                Material mat = mats[i];
                if (!IsTargetUrpLitMaterial(mat)) continue;
                bool isOpaque = !mat.HasProperty("_Surface") || mat.GetFloat("_Surface") < 0.5f;
                if (!isOpaque) continue;

                string baseHex = ColorUtility.ToHtmlStringRGBA(ReadMaterialBaseColor(mat));
                float metallic = mat.HasProperty("_Metallic") ? mat.GetFloat("_Metallic") : 0f;
                float smoothness = mat.HasProperty("_Smoothness") ? mat.GetFloat("_Smoothness") : 0.5f;
                string emisHex = mat.HasProperty("_EmissionColor")
                    ? ColorUtility.ToHtmlStringRGBA(mat.GetColor("_EmissionColor"))
                    : "00000000";
                Texture mainTex = ReadMaterialMainTex(mat);
                int mainTexId = mainTex != null ? mainTex.GetInstanceID() : 0;
                Vector2 mainScale = mat.HasProperty("_BaseMap") ? mat.GetTextureScale("_BaseMap") : mat.mainTextureScale;
                Texture bumpTex = mat.HasProperty("_BumpMap") ? mat.GetTexture("_BumpMap") : null;
                int bumpTexId = bumpTex != null ? bumpTex.GetInstanceID() : 0;

                string key = string.Concat(
                    mat.shader.name, "|", baseHex, "|",
                    metallic.ToString("F2"), "|", smoothness.ToString("F2"), "|",
                    emisHex, "|", mainTexId.ToString(), "|",
                    mainScale.x.ToString("F2"), "x", mainScale.y.ToString("F2"), "|",
                    bumpTexId.ToString());

                if (canonicalByKey.TryGetValue(key, out Material canonical))
                {
                    if (canonical != mat)
                    {
                        mats[i] = canonical;
                        changed = true;
                        deduplicated++;
                    }
                }
                else
                {
                    canonicalByKey[key] = mat;
                }
            }

            if (changed)
            {
                mr.sharedMaterials = mats;
                EditorUtility.SetDirty(mr);
            }
        }
        return deduplicated;
    }

    private static bool IsFoliageName(string rawName)
    {
        if (string.IsNullOrEmpty(rawName)) return false;
        string lower = rawName.ToLowerInvariant();
        return lower.Contains("tree")
            || lower.Contains("canopy")
            || lower.Contains("foliage")
            || lower.Contains("crown")
            || lower.Contains("shrub")
            || lower.Contains("hedge")
            || lower.Contains("bush");
    }

    private static int SmoothFacetedFoliageMeshes(MeshRenderer[] renderers, Type objectIdType)
    {
        var smoothedCache = new Dictionary<Mesh, Mesh>();
        int smoothedCount = 0;

        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null || mr.lightmapIndex >= 0 || HasDynamicObjectIdAncestor(mr.transform, objectIdType)) continue;
            MeshFilter mf = mr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            Mesh src = mf.sharedMesh;
            if (!IsFoliageName(mr.gameObject.name) && !IsFoliageName(src.name)) continue;
            if (!src.isReadable) continue;
            int tris = src.triangles.Length / 3;
            if (tris <= 0 || tris > 1500) continue;

            if (!smoothedCache.TryGetValue(src, out Mesh smoothed))
            {
                smoothed = BuildWeldedNormalMesh(src);
                if (smoothed == null) continue;
                EnsureFolder(GeneratedMeshesDir);
                string dst = AssetDatabase.GenerateUniqueAssetPath(GeneratedMeshesDir + "/" + SanitizeAssetName(src.name) + "_Smooth.asset");
                AssetDatabase.CreateAsset(smoothed, dst);
                smoothedCache[src] = smoothed;
                smoothedCount++;
            }

            if (mf.sharedMesh != smoothed)
            {
                mf.sharedMesh = smoothed;
                EditorUtility.SetDirty(mf);
            }
        }
        return smoothedCount;
    }

    private static Mesh BuildWeldedNormalMesh(Mesh src)
    {
        Vector3[] verts = src.vertices;
        if (verts == null || verts.Length == 0) return null;

        Mesh clone = UnityEngine.Object.Instantiate(src);
        clone.name = src.name + "_Smooth";
        clone.RecalculateNormals();
        Vector3[] rawNormals = clone.normals;
        if (rawNormals == null || rawNormals.Length != verts.Length)
        {
            UnityEngine.Object.DestroyImmediate(clone);
            return null;
        }

        var accum = new Dictionary<Vector3Int, Vector3>(verts.Length);
        var keys = new Vector3Int[verts.Length];
        for (int i = 0; i < verts.Length; i++)
        {
            var key = new Vector3Int(
                Mathf.RoundToInt(verts[i].x * 1000f),
                Mathf.RoundToInt(verts[i].y * 1000f),
                Mathf.RoundToInt(verts[i].z * 1000f));
            keys[i] = key;
            if (accum.TryGetValue(key, out Vector3 sum))
            {
                accum[key] = sum + rawNormals[i];
            }
            else
            {
                accum[key] = rawNormals[i];
            }
        }

        var averaged = new Vector3[verts.Length];
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 n = accum[keys[i]];
            averaged[i] = n.sqrMagnitude > 0.0001f ? n.normalized : rawNormals[i];
        }

        clone.normals = averaged;
        clone.RecalculateBounds();
        return clone;
    }

    private static void ConfigureAtmosphereAndReflections(Scene scene, OptimizationReport report, bool hasBakedLightmaps)
    {
        bool isSpaceScene = !string.IsNullOrEmpty(scene.name) && scene.name.IndexOf("Space", StringComparison.OrdinalIgnoreCase) >= 0;
        if (!isSpaceScene && !hasBakedLightmaps)
        {
            if (!RenderSettings.fog)
            {
                Color baseTint = RenderSettings.ambientLight;
                float lum = baseTint.r * 0.299f + baseTint.g * 0.587f + baseTint.b * 0.114f;
                bool darkScene = lum < 0.18f;
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.ExponentialSquared;
                RenderSettings.fogDensity = darkScene ? 0.0038f : 0.0018f;
                RenderSettings.fogColor = darkScene
                    ? new Color(0.08f, 0.09f, 0.13f, 1f)
                    : new Color(0.66f, 0.75f, 0.86f, 1f);
                report.atmosphereConfigured = true;
            }
            if (RenderSettings.ambientMode == AmbientMode.Flat)
            {
                Color baseAmb = RenderSettings.ambientLight;
                RenderSettings.ambientMode = AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = Color.Lerp(baseAmb, new Color(0.64f, 0.76f, 0.92f, 1f), 0.28f);
                RenderSettings.ambientEquatorColor = Color.Lerp(baseAmb, new Color(0.45f, 0.50f, 0.56f, 1f), 0.22f);
                RenderSettings.ambientGroundColor = baseAmb * 0.65f;
                report.atmosphereConfigured = true;
            }
        }

        // Remove cached Altspace_Shared_ReflectionProbe and switch any realtime probe to Baked so headless -nographics exports never crash
        ReflectionProbe[] probes = UnityEngine.Object.FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < probes.Length; i++)
        {
            ReflectionProbe probe = probes[i];
            if (probe == null) continue;
            if (string.Equals(probe.gameObject.name, "Altspace_Shared_ReflectionProbe", StringComparison.OrdinalIgnoreCase))
            {
                UnityEngine.Object.DestroyImmediate(probe.gameObject);
            }
            else if (string.Equals(probe.mode.ToString(), "Realtime", StringComparison.OrdinalIgnoreCase))
            {
                probe.mode = ReflectionProbeMode.Baked;
                EditorUtility.SetDirty(probe);
            }
        }
        report.reflectionProbeEnsured = UnityEngine.Object.FindFirstObjectByType<ReflectionProbe>() != null;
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

    private static bool HasDynamicObjectIdAncestor(Transform t, Type type)
    {
        if (type == null) return false;
        Transform cur = t;
        while (cur != null)
        {
            if (cur.GetComponent(type) != null)
            {
                if (cur.parent == null && cur.childCount > 8) return false;
                return true;
            }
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
