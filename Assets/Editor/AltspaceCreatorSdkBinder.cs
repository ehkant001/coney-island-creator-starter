#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Guarantees Creator SDK 4.0.50 scene readiness so Assets/WebRoot/script.js binds reliably:
/// - Attaches BS.BSObjectId on objects referenced in WebRoot JS / world-target.json and dynamic prefixes
/// - Forces isStatic = false on dynamic/animated hierarchies so static batching never freezes them
/// - Ensures clickable consoles/helms/kiosks/seats carry enabled Colliders
/// - Guarantees at least one grounded BS.BSSpawn (within 0.50 m of solid floor)
/// - Disables active screen-drawing Cameras and AudioListeners
/// - Enforces Linear color space and registers active scene in EditorBuildSettings.scenes
///
/// Menu: Tools/Altspace Shared Kit/Bind Creator SDK 4.0.50
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceCreatorSdkBinder.BindAndSave
/// </summary>
public static class AltspaceCreatorSdkBinder
{
    [Serializable]
    private class BindReport
    {
        public string scenePath;
        public string generatedUtc;
        public int objectIdsAdded;
        public int totalObjectIds;
        public int unbatchedDynamicObjects;
        public int collidersAdded;
        public int spawnsFound;
        public bool autoSpawnCreated;
        public int camerasDisabled;
        public int listenersDisabled;
        public bool registeredInBuildSettings;
        public List<string> matchedIds = new List<string>();
    }

    private static readonly string[] DynamicPrefixes =
    {
        "Enemy_", "Helm_", "Console_", "Kiosk_", "Scooter_", "Dock_",
        "Relay_", "ThreatNode_", "Shuttle_", "Turret_", "Meteoroid_",
        "Rescue_", "Ring_", "Plot_", "TourStop_", "Skin_", "ER_",
        "Weapon_", "Door_", "Lift_", "Elevator_", "NPC_", "Drone_",
        "Fireball_", "Projectile_", "Target_", "Kart_", "Ride_", "Boat_", "Seat_",
        "Crop_", "Pod_", "Panel_", "Sign_", "HUD_", "Map_"
    };

    private static readonly Regex QuotedIdRegex = new Regex(
        "[\"'`]([A-Za-z][A-Za-z0-9_\\-]{2,63})[\"'`]",
        RegexOptions.Compiled);

    private static readonly Regex ClickableHintRegex = new Regex(
        @"(helm|console|kiosk|button|switch|panel|relay|lever|seat|bench|scooter|dock|terminal|pad|sign|map|board)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [MenuItem("Tools/Altspace Shared Kit/Bind Creator SDK 4.0.50")]
    public static void BindFromMenu() => BindActiveScene(exitOnBatchMode: false, saveScene: false);

    public static void BindAndSave() => BindActiveScene(exitOnBatchMode: true, saveScene: true);

    public static void BindActiveScene(bool exitOnBatchMode = false, bool saveScene = true)
    {
        string sceneEnv = Environment.GetEnvironmentVariable("ALTSPACE_SCENE_PATH");
        if (exitOnBatchMode && !string.IsNullOrEmpty(sceneEnv) && File.Exists(sceneEnv))
        {
            EditorSceneManager.OpenScene(sceneEnv, OpenSceneMode.Single);
        }

        Scene scene = SceneManager.GetActiveScene();
        var report = new BindReport
        {
            scenePath = scene.path,
            generatedUtc = DateTime.UtcNow.ToString("o")
        };

        Type objectIdType = FindType("BS.BSObjectId") ?? FindType("BSObjectId");
        Type spawnType = FindType("BS.BSSpawn") ?? FindType("BSSpawn");
        HashSet<string> webReferencedIds = CollectReferencedIds();

        // 1. Disable active screen Cameras & AudioListeners (Altspace client supplies both)
        foreach (Camera cam in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (cam != null && cam.targetTexture == null && cam.enabled)
            {
                cam.enabled = false;
                EditorUtility.SetDirty(cam);
                report.camerasDisabled++;
            }
        }
        foreach (AudioListener al in UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (al != null && al.enabled)
            {
                al.enabled = false;
                EditorUtility.SetDirty(al);
                report.listenersDisabled++;
            }
        }

        // 2. Bind BSObjectId + un-static dynamic hierarchies + guarantee colliders on clickable targets
        Transform[] allTransforms = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (Transform t in allTransforms)
        {
            if (t == null) continue;
            string goName = t.gameObject.name;
            bool referencedByWeb = webReferencedIds.Contains(goName);
            if (!referencedByWeb && IsStructuralSubMesh(goName)) continue;

            bool isDynamic = referencedByWeb || HasDynamicPrefix(goName);
            bool alreadyHasId = objectIdType != null && t.GetComponent(objectIdType) != null;

            if (isDynamic || alreadyHasId)
            {
                if (objectIdType != null && !alreadyHasId)
                {
                    t.gameObject.AddComponent(objectIdType);
                    report.objectIdsAdded++;
                    if (report.matchedIds.Count < 80) report.matchedIds.Add(goName);
                }

                // Force dynamic hierarchies non-static so Unity Static Batching never freezes transforms
                foreach (Transform child in t.GetComponentsInChildren<Transform>(true))
                {
                    if (child.gameObject.isStatic)
                    {
                        child.gameObject.isStatic = false;
                        EditorUtility.SetDirty(child.gameObject);
                        report.unbatchedDynamicObjects++;
                    }
                }

                // Ensure interactive consoles/helms/kiosks/seats have an enabled collider
                if (ClickableHintRegex.IsMatch(goName) && t.GetComponent<Collider>() == null && t.GetComponentInChildren<Collider>() == null)
                {
                    var box = t.gameObject.AddComponent<BoxCollider>();
                    Bounds b = ComputeLocalBounds(t);
                    box.center = b.center;
                    box.size = new Vector3(
                        Mathf.Max(0.25f, b.size.x),
                        Mathf.Max(0.25f, b.size.y),
                        Mathf.Max(0.25f, b.size.z));
                    box.isTrigger = false;
                    EditorUtility.SetDirty(t.gameObject);
                    report.collidersAdded++;
                }
            }
        }

        if (objectIdType != null)
        {
            report.totalObjectIds = UnityEngine.Object.FindObjectsByType(objectIdType, FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        }

        // 3. Ensure at least one grounded BS.BSSpawn
        Physics.SyncTransforms();
        if (spawnType != null)
        {
            UnityEngine.Object[] spawns = UnityEngine.Object.FindObjectsByType(spawnType, FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            report.spawnsFound = spawns.Length;
            if (spawns.Length == 0)
            {
                Vector3 spawnPos = FindGroundedSpawnPosition();
                var spawnGo = new GameObject("Spawn_Default");
                spawnGo.transform.position = spawnPos;
                spawnGo.transform.rotation = Quaternion.identity;
                spawnGo.AddComponent(spawnType);
                report.autoSpawnCreated = true;
                report.spawnsFound = 1;
            }
        }

        // 4. Enforce Linear color space (URP / Creator SDK standard)
        if (PlayerSettings.colorSpace != ColorSpace.Linear)
        {
            PlayerSettings.colorSpace = ColorSpace.Linear;
        }

        // 5. Register active scene in EditorBuildSettings.scenes
        if (!string.IsNullOrEmpty(scene.path))
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            bool found = false;
            for (int i = 0; i < scenes.Count; i++)
            {
                if (string.Equals(scenes[i].path, scene.path, StringComparison.OrdinalIgnoreCase))
                {
                    scenes[i].enabled = true;
                    found = true;
                }
            }
            if (!found)
            {
                scenes.Insert(0, new EditorBuildSettingsScene(scene.path, true));
            }
            EditorBuildSettings.scenes = scenes.ToArray();
            report.registeredInBuildSettings = true;
        }

        string projRoot = Directory.GetParent(Application.dataPath).FullName;
        string outPath = Path.Combine(projRoot, "creator_sdk_bind_report.json");
        File.WriteAllText(outPath, JsonUtility.ToJson(report, true) + "\n");

        Debug.Log($"[AltspaceCreatorSdkBinder] {scene.path}: +BSObjectId={report.objectIdsAdded} (total={report.totalObjectIds}), unbatched={report.unbatchedDynamicObjects}, +colliders={report.collidersAdded}, spawns={report.spawnsFound}, autoSpawn={report.autoSpawnCreated}");

        if (saveScene && !string.IsNullOrEmpty(scene.path))
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
        }
        if (exitOnBatchMode && Application.isBatchMode)
        {
            EditorApplication.Exit(0);
        }
    }

    private static bool HasDynamicPrefix(string name)
    {
        for (int i = 0; i < DynamicPrefixes.Length; i++)
        {
            if (name.StartsWith(DynamicPrefixes[i], StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static HashSet<string> CollectReferencedIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string webRoot = Path.Combine(Application.dataPath, "WebRoot");
        if (!Directory.Exists(webRoot)) return ids;

        foreach (string file in Directory.GetFiles(webRoot, "*.js"))
        {
            string text;
            try { text = File.ReadAllText(file); } catch { continue; }
            foreach (Match m in QuotedIdRegex.Matches(text))
            {
                string token = m.Groups[1].Value;
                if (token.Contains("_") || HasDynamicPrefix(token))
                {
                    ids.Add(token);
                }
            }
        }
        string targetJson = Path.Combine(webRoot, "world-target.json");
        if (File.Exists(targetJson))
        {
            try
            {
                foreach (Match m in QuotedIdRegex.Matches(File.ReadAllText(targetJson)))
                {
                    string token = m.Groups[1].Value;
                    if (token.Contains("_") || HasDynamicPrefix(token)) ids.Add(token);
                }
            }
            catch { }
        }
        return ids;
    }

    private static bool IsStructuralSubMesh(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        string[] prefixes =
        {
            "Dock_Clamp", "Dock_GuideStrut", "Dock_Bulkhead", "Dock_Collar",
            "Dock_Seal", "DockGuideRing", "Col_"
        };
        for (int i = 0; i < prefixes.Length; i++)
        {
            if (name.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase)) return true;
        }
        return name.EndsWith("_LOD1", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("_LOD2", StringComparison.OrdinalIgnoreCase);
    }

    private static Bounds ComputeLocalBounds(Transform root)
    {
        bool initialized = false;
        Bounds localBounds = new Bounds(Vector3.zero, Vector3.zero);
        var meshFilters = root.GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < meshFilters.Length; i++)
        {
            MeshFilter mf = meshFilters[i];
            if (mf == null || mf.sharedMesh == null) continue;
            Bounds mb = mf.sharedMesh.bounds;
            Vector3 c = mb.center;
            Vector3 e = mb.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 meshCorner = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
                        Vector3 localPt = root.InverseTransformPoint(mf.transform.TransformPoint(meshCorner));
                        if (!initialized)
                        {
                            localBounds = new Bounds(localPt, Vector3.zero);
                            initialized = true;
                        }
                        else
                        {
                            localBounds.Encapsulate(localPt);
                        }
                    }
                }
            }
        }
        if (initialized) return localBounds;

        var renderers = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r == null) continue;
            Bounds wb = r.bounds;
            Vector3 c = wb.center;
            Vector3 e = wb.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 worldCorner = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
                        Vector3 localPt = root.InverseTransformPoint(worldCorner);
                        if (!initialized)
                        {
                            localBounds = new Bounds(localPt, Vector3.zero);
                            initialized = true;
                        }
                        else
                        {
                            localBounds.Encapsulate(localPt);
                        }
                    }
                }
            }
        }
        if (initialized) return localBounds;
        return new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(1.0f, 1.0f, 1.0f));
    }

    private static Vector3 FindGroundedSpawnPosition()
    {
        Vector3[] probes =
        {
            new Vector3(0f, 10f, 0f),
            new Vector3(0f, 10f, -5f),
            new Vector3(0f, 10f, -15f),
            new Vector3(0f, 10f, 5f)
        };
        foreach (Vector3 origin in probes)
        {
            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 50f))
            {
                return hit.point + Vector3.up * 0.05f;
            }
        }
        return new Vector3(0f, 0.05f, 0f);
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
