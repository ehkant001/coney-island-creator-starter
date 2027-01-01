#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Lean drop-in scene, WebRoot &amp; Quest budget verifier for AltspaceVR (Unity 6 + SideQuest Creator SDK).
/// Writes both world_verify_report.txt and world_doctor_report.json.
/// Menu: Tools/Altspace Fleet/Verify World
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceWorldDoctor.VerifyAndReport
/// </summary>
public static class AltspaceWorldDoctor
{
    private const float MaxSpawnDropMeters = 0.50f;
    private const int ArenaMaxTriangles = 250000;
    private const int ArenaMaxDraws = 400;
    private const int DistrictMaxTriangles = 900000;
    private const int MaxRealtimeLights = 4;
    private const string ReportFileName = "world_verify_report.txt";
    private const string JsonReportFileName = "world_doctor_report.json";

    [Serializable]
    private class DoctorJsonReport
    {
        public string scenePath;
        public string profile;
        public string generatedUtc;
        public string status;
        public int errors;
        public int warnings;
        public int spawnCount;
        public int objectIdCount;
        public int totalTriangles;
        public int drawCallsEstimate;
        public int realtimeLights;
        public int lowPolySteamSmokeMeshes;
        public int triangleBudget;
        public int drawBudget;
        public bool sdkChecklistBlocked;
        public List<string> messages = new List<string>();
    }

    [MenuItem("Tools/Altspace Fleet/Verify World")]
    public static void VerifyFromMenu() => RunVerification(exitOnBatchMode: false);

    public static void VerifyAndReport() => RunVerification(exitOnBatchMode: true);

    private static void RunVerification(bool exitOnBatchMode)
    {
        var sb = new StringBuilder();
        var json = new DoctorJsonReport
        {
            generatedUtc = DateTime.UtcNow.ToString("o")
        };

        string profile = (Environment.GetEnvironmentVariable("ALTSPACE_BUDGET_PROFILE") ?? "arena").ToLowerInvariant();
        bool isDistrict = profile == "district" || profile == "park" || profile == "city";
        json.profile = isDistrict ? "district" : "arena";
        json.triangleBudget = isDistrict ? DistrictMaxTriangles : ArenaMaxTriangles;
        json.drawBudget = isDistrict ? 1200 : ArenaMaxDraws;

        int errors = 0;
        int warnings = 0;

        string scenePath = Environment.GetEnvironmentVariable("ALTSPACE_SCENE_PATH");
        if (!string.IsNullOrEmpty(scenePath) && File.Exists(scenePath))
        {
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        }

        Scene scene = SceneManager.GetActiveScene();
        json.scenePath = scene.path;
        sb.AppendLine($"SCENE={scene.path}");
        sb.AppendLine($"PROFILE={json.profile}");

        // 1. Check flat Assets/WebRoot and <html world-asset> (accepts data-context="altspace" harness)
        string webRoot = Path.Combine(Application.dataPath, "WebRoot");
        if (!Directory.Exists(webRoot))
        {
            LogIssue(sb, json, ref errors, "ERROR: Missing Assets/WebRoot directory.");
        }
        else
        {
            string[] subDirs = Directory.GetDirectories(webRoot);
            foreach (string sd in subDirs)
            {
                string sdName = Path.GetFileName(sd);
                bool allowedAcademy = string.Equals(sdName, "academy", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(sd, "curriculum.json"));
                if (!allowedAcademy)
                {
                    LogIssue(sb, json, ref errors, $"ERROR: Assets/WebRoot must be flat; disallowed subfolder '{sdName}'.");
                }
            }

            string indexPath = Path.Combine(webRoot, "index.html");
            if (!File.Exists(indexPath))
            {
                LogIssue(sb, json, ref errors, "ERROR: Missing Assets/WebRoot/index.html.");
            }
            else
            {
                string html = File.ReadAllText(indexPath);
                bool hasWorldAsset = html.Contains("world-asset", StringComparison.OrdinalIgnoreCase)
                    || html.Contains("data-context=\"altspace\"", StringComparison.OrdinalIgnoreCase);
                if (!hasWorldAsset)
                {
                    LogIssue(sb, json, ref errors, "ERROR: Assets/WebRoot/index.html is missing the 'world-asset' attribute on <html>.");
                }
            }

            if (File.Exists(Path.Combine(webRoot, "bullshcript.js")))
            {
                LogIssue(sb, json, ref errors, "ERROR: Forbidden bullshcript.js found in Assets/WebRoot.");
            }
        }

        // 2. Check active Camera / AudioListener components (Altspace client supplies both)
        foreach (Camera cam in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (cam.targetTexture == null)
            {
                LogWarn(sb, json, ref warnings, $"WARN: Active screen-drawing Camera '{GetPath(cam.transform)}' (disable before upload).");
            }
        }

        foreach (AudioListener listener in UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            LogWarn(sb, json, ref warnings, $"WARN: Active AudioListener '{GetPath(listener.transform)}' (Altspace client supplies listener).");
        }

        // 3. Check BS.BSSpawn components have walkable floor within 0.50m
        Type spawnType = FindType("BS.BSSpawn") ?? FindType("BSSpawn");
        if (spawnType != null)
        {
            Physics.SyncTransforms();
            UnityEngine.Object[] spawns = UnityEngine.Object.FindObjectsByType(spawnType, FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            json.spawnCount = spawns.Length;
            sb.AppendLine($"SPAWN_COUNT={spawns.Length}");
            foreach (UnityEngine.Object s in spawns)
            {
                if (s is Component c)
                {
                    Vector3 origin = c.transform.position + Vector3.up * 0.25f;
                    bool hit = Physics.Raycast(origin, Vector3.down, out RaycastHit info, MaxSpawnDropMeters + 0.25f);
                    if (!hit)
                    {
                        LogIssue(sb, json, ref errors, $"ERROR: Spawn '{GetPath(c.transform)}' has no floor within {MaxSpawnDropMeters:F2}m.");
                    }
                    else
                    {
                        sb.AppendLine($"OK_SPAWN={GetPath(c.transform)} drop={Mathf.Max(0f, c.transform.position.y - info.point.y):F2}m");
                    }
                }
            }
        }
        else
        {
            LogWarn(sb, json, ref warnings, "WARN: BS.BSSpawn type not found (Creator SDK not yet resolved?).");
        }

        // 4. Count BS.BSObjectId & scene Quest triangle/draw/light budgets
        Type objIdType = FindType("BS.BSObjectId") ?? FindType("BSObjectId");
        if (objIdType != null)
        {
            json.objectIdCount = UnityEngine.Object.FindObjectsByType(objIdType, FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        }
        sb.AppendLine($"OBJECT_ID_COUNT={json.objectIdCount}");

        MeshRenderer[] renderers = UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        json.drawCallsEstimate = renderers.Length;
        int totalTris = 0;
        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null) continue;
            MeshFilter mf = mr.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) totalTris += mf.sharedMesh.triangles.Length / 3;
        }
        json.totalTriangles = totalTris;
        sb.AppendLine($"TOTAL_TRIANGLES={totalTris}");
        sb.AppendLine($"DRAW_CALLS_ESTIMATE={json.drawCallsEstimate}");

        if (totalTris > json.triangleBudget)
        {
            LogWarn(sb, json, ref warnings, $"WARN: Triangles ({totalTris}) exceed {json.profile} Quest target ({json.triangleBudget}). Add LODs/culling.");
        }
        if (json.drawCallsEstimate > json.drawBudget)
        {
            LogWarn(sb, json, ref warnings, $"WARN: Renderers/draws estimate ({json.drawCallsEstimate}) exceeds {json.profile} Quest target ({json.drawBudget}).");
        }

        int rtLights = 0;
        foreach (Light lt in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (lt != null && lt.enabled && lt.lightmapBakeType != LightmapBakeType.Baked) rtLights++;
        }
        json.realtimeLights = rtLights;
        sb.AppendLine($"REALTIME_LIGHTS={rtLights}");
        if (rtLights > MaxRealtimeLights)
        {
            LogWarn(sb, json, ref warnings, $"WARN: Active non-baked lights ({rtLights}) exceed Quest budget ({MaxRealtimeLights}).");
        }

        // 5. Ban low-poly mesh-based steam/smoke/plume objects (per BLENDER_ASSET_STANDARD.md)
        var smokeRegex = new System.Text.RegularExpressions.Regex(@"\b(steam|smoke|plume|puff)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var safeGlassRegex = new System.Text.RegularExpressions.Regex(@"(smoked[\s_-]*(glass|window|mirror|lens)|detector|alarm|sign|button|label|text|hud|icon|grate)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        int lowPolySmokeCount = 0;
        foreach (MeshFilter mf in UnityEngine.Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            string p = GetPath(mf.transform);
            if ((smokeRegex.IsMatch(mf.gameObject.name) || smokeRegex.IsMatch(p)) && !safeGlassRegex.IsMatch(mf.gameObject.name) && !safeGlassRegex.IsMatch(p))
            {
                LogIssue(sb, json, ref errors, $"ERROR: Disallowed low-poly steam/smoke mesh '{p}' (run AltspaceLowPolyPurge.PurgeAndSave).");
                lowPolySmokeCount++;
            }
        }
        json.lowPolySteamSmokeMeshes = lowPolySmokeCount;
        sb.AppendLine($"LOW_POLY_STEAM_SMOKE_MESHES={lowPolySmokeCount}");

        // 6. Optional reflective SideQuest BuildChecklist check
        Type checklistType = FindType("BS.SDKEditor.BuildChecks.BuildChecklist") ?? FindType("BuildChecklist");
        MethodInfo runMethod = checklistType?.GetMethod("Run", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
            new[] { typeof(string), typeof(BuildTarget[]), typeof(bool) }, null);
        if (runMethod != null && !string.IsNullOrEmpty(scene.path))
        {
            try
            {
                object res = runMethod.Invoke(null, new object[] { scene.path, new[] { BuildTarget.Android, BuildTarget.StandaloneWindows64 }, true });
                PropertyInfo blocks = res?.GetType().GetProperty("BlocksInteractive");
                bool blocked = blocks != null && Convert.ToBoolean(blocks.GetValue(res));
                json.sdkChecklistBlocked = blocked;
                sb.AppendLine($"SDK_CHECKLIST_BLOCKED={blocked}");
                if (blocked) errors++;
            }
            catch (Exception ex)
            {
                LogWarn(sb, json, ref warnings, $"WARN: BuildChecklist invocation failed: {ex.GetBaseException().Message}");
            }
        }

        json.warnings = warnings;
        json.errors = errors;
        json.status = errors == 0 ? "PASS" : "FAIL";

        sb.AppendLine($"WARNINGS={warnings}");
        sb.AppendLine($"ERRORS={errors}");
        sb.AppendLine(errors == 0 ? "DOCTOR_STATUS=PASS" : "DOCTOR_STATUS=FAIL");

        string projRoot = Directory.GetParent(Application.dataPath)!.FullName;
        File.WriteAllText(Path.Combine(projRoot, ReportFileName), sb.ToString());
        File.WriteAllText(Path.Combine(projRoot, JsonReportFileName), JsonUtility.ToJson(json, true) + "\n");
        if (errors == 0) Debug.Log("[AltspaceWorldDoctor]\n" + sb);
        else Debug.LogError("[AltspaceWorldDoctor]\n" + sb);

        if (exitOnBatchMode && Application.isBatchMode)
        {
            EditorApplication.Exit(errors == 0 ? 0 : 1);
        }
    }

    private static void LogIssue(StringBuilder sb, DoctorJsonReport json, ref int errors, string msg)
    {
        sb.AppendLine(msg);
        json.messages.Add(msg);
        errors++;
    }

    private static void LogWarn(StringBuilder sb, DoctorJsonReport json, ref int warnings, string msg)
    {
        sb.AppendLine(msg);
        json.messages.Add(msg);
        warnings++;
    }

    private static string GetPath(Transform t)
    {
        var stack = new Stack<string>();
        while (t != null) { stack.Push(t.name); t = t.parent; }
        return string.Join("/", stack);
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
