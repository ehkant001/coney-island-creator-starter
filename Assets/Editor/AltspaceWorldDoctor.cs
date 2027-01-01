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
/// Lean drop-in scene & WebRoot verifier for AltspaceVR (Unity 6 + SideQuest Creator SDK).
/// Menu: Tools/Altspace Fleet/Verify World
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceWorldDoctor.VerifyAndReport
/// </summary>
public static class AltspaceWorldDoctor
{
    private const float MaxSpawnDropMeters = 0.50f;
    private const string ReportFileName = "world_verify_report.txt";

    [MenuItem("Tools/Altspace Fleet/Verify World")]
    public static void VerifyFromMenu() => RunVerification(exitOnBatchMode: false);

    public static void VerifyAndReport() => RunVerification(exitOnBatchMode: true);

    private static void RunVerification(bool exitOnBatchMode)
    {
        var sb = new StringBuilder();
        int errors = 0;
        int warnings = 0;

        string scenePath = Environment.GetEnvironmentVariable("ALTSPACE_SCENE_PATH");
        if (!string.IsNullOrEmpty(scenePath) && File.Exists(scenePath))
        {
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        }

        Scene scene = SceneManager.GetActiveScene();
        sb.AppendLine($"SCENE={scene.path}");

        // 1. Check flat Assets/WebRoot and <html world-asset>
        string webRoot = Path.Combine(Application.dataPath, "WebRoot");
        if (!Directory.Exists(webRoot))
        {
            sb.AppendLine("ERROR: Missing Assets/WebRoot directory.");
            errors++;
        }
        else
        {
            string[] subDirs = Directory.GetDirectories(webRoot);
            if (subDirs.Length > 0)
            {
                sb.AppendLine($"ERROR: Assets/WebRoot must be flat; found {subDirs.Length} subfolder(s).");
                errors++;
            }

            string indexPath = Path.Combine(webRoot, "index.html");
            if (!File.Exists(indexPath))
            {
                sb.AppendLine("ERROR: Missing Assets/WebRoot/index.html.");
                errors++;
            }
            else if (!File.ReadAllText(indexPath).Contains("world-asset", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("ERROR: Assets/WebRoot/index.html is missing the 'world-asset' attribute on <html>.");
                errors++;
            }

            if (File.Exists(Path.Combine(webRoot, "bullshcript.js")))
            {
                sb.AppendLine("ERROR: Forbidden bullshcript.js found in Assets/WebRoot.");
                errors++;
            }
        }

        // 2. Check active Camera / AudioListener components (Altspace client supplies both)
        foreach (Camera cam in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (cam.targetTexture == null)
            {
                sb.AppendLine($"WARN: Active screen-drawing Camera '{GetPath(cam.transform)}' (disable before upload).");
                warnings++;
            }
        }

        foreach (AudioListener listener in UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            sb.AppendLine($"WARN: Active AudioListener '{GetPath(listener.transform)}' (Altspace client supplies listener).");
            warnings++;
        }

        // 3. Check BS.BSSpawn components have walkable floor within 0.50m
        Type spawnType = FindType("BS.BSSpawn") ?? FindType("BSSpawn");
        if (spawnType != null)
        {
            Physics.SyncTransforms();
            UnityEngine.Object[] spawns = UnityEngine.Object.FindObjectsByType(spawnType, FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            sb.AppendLine($"SPAWN_COUNT={spawns.Length}");
            foreach (UnityEngine.Object s in spawns)
            {
                if (s is Component c)
                {
                    Vector3 origin = c.transform.position + Vector3.up * 0.25f;
                    bool hit = Physics.Raycast(origin, Vector3.down, out RaycastHit info, MaxSpawnDropMeters + 0.25f);
                    if (!hit)
                    {
                        sb.AppendLine($"ERROR: Spawn '{GetPath(c.transform)}' has no floor within {MaxSpawnDropMeters:F2}m.");
                        errors++;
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
            sb.AppendLine("WARN: BS.BSSpawn type not found (Creator SDK not yet resolved?).");
            warnings++;
        }

        // 4. Ban low-poly mesh-based steam/smoke/plume objects (per BLENDER_ASSET_STANDARD.md)
        var smokeRegex = new System.Text.RegularExpressions.Regex(@"\b(steam|smoke|plume|puff)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var safeGlassRegex = new System.Text.RegularExpressions.Regex(@"(smoked[\s_-]*(glass|window|mirror|lens)|detector|alarm|sign|button|label|text|hud|icon|grate)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        int lowPolySmokeCount = 0;
        foreach (MeshFilter mf in UnityEngine.Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            string p = GetPath(mf.transform);
            if ((smokeRegex.IsMatch(mf.gameObject.name) || smokeRegex.IsMatch(p)) && !safeGlassRegex.IsMatch(mf.gameObject.name) && !safeGlassRegex.IsMatch(p))
            {
                sb.AppendLine($"ERROR: Disallowed low-poly steam/smoke mesh '{p}' (run AltspaceLowPolyPurge.PurgeAndSave).");
                lowPolySmokeCount++;
                errors++;
            }
        }
        sb.AppendLine($"LOW_POLY_STEAM_SMOKE_MESHES={lowPolySmokeCount}");

        // 5. Optional reflective SideQuest BuildChecklist check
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
                sb.AppendLine($"SDK_CHECKLIST_BLOCKED={blocked}");
                if (blocked) errors++;
            }
            catch (Exception ex)
            {
                sb.AppendLine($"WARN: BuildChecklist invocation failed: {ex.GetBaseException().Message}");
                warnings++;
            }
        }

        sb.AppendLine($"WARNINGS={warnings}");
        sb.AppendLine($"ERRORS={errors}");
        sb.AppendLine(errors == 0 ? "DOCTOR_STATUS=PASS" : "DOCTOR_STATUS=FAIL");

        string reportPath = Path.Combine(Directory.GetParent(Application.dataPath)!.FullName, ReportFileName);
        File.WriteAllText(reportPath, sb.ToString());
        if (errors == 0) Debug.Log("[AltspaceWorldDoctor]\n" + sb);
        else Debug.LogError("[AltspaceWorldDoctor]\n" + sb);

        if (exitOnBatchMode && Application.isBatchMode)
        {
            EditorApplication.Exit(errors == 0 ? 0 : 1);
        }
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
