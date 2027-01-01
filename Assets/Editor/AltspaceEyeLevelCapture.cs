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
/// Headless 4-heading (N/E/S/W) 1280x720 eye-level PNG proof renderer.
/// Captures standing (1.65 m) and seated (1.20 m) views from BS.BSSpawn plus center raycast pick metadata.
/// Uses HideFlags.HideAndDontSave + DestroyImmediate and never dirties the active scene.
/// CLI: Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; -executeMethod AltspaceEyeLevelCapture.CaptureAndExit
/// </summary>
public static class AltspaceEyeLevelCapture
{
    private const int Width = 1280;
    private const int Height = 720;

    [Serializable]
    private class ShotMeta
    {
        public string file;
        public string heading;
        public string pose;
        public float[] eyePos;
        public float yawDeg;
        public string centerHit;
        public float centerHitDistM;
    }

    [Serializable]
    private class CaptureManifest
    {
        public string scenePath;
        public string generatedUtc;
        public int width;
        public int height;
        public List<ShotMeta> shots = new List<ShotMeta>();
    }

    [MenuItem("Tools/Altspace Shared Kit/Capture 4-Heading Eye-Level Proof")]
    public static void CaptureFromMenu() => Capture(exitOnBatchMode: false);

    public static void CaptureAndExit() => Capture(exitOnBatchMode: true);

    public static void Capture(bool exitOnBatchMode)
    {
        string sceneEnv = Environment.GetEnvironmentVariable("ALTSPACE_SCENE_PATH");
        if (!string.IsNullOrEmpty(sceneEnv) && File.Exists(sceneEnv))
        {
            EditorSceneManager.OpenScene(sceneEnv, OpenSceneMode.Single);
        }

        Scene scene = SceneManager.GetActiveScene();
        string projRoot = Directory.GetParent(Application.dataPath).FullName;
        string outDir = Environment.GetEnvironmentVariable("ALTSPACE_CAPTURE_OUT");
        if (string.IsNullOrEmpty(outDir))
        {
            outDir = Path.Combine(projRoot, "world_renders");
        }
        Directory.CreateDirectory(outDir);

        Vector3 spawnPos = FindSpawnOrigin();
        Physics.SyncTransforms();

        var manifest = new CaptureManifest
        {
            scenePath = scene.path,
            generatedUtc = DateTime.UtcNow.ToString("o"),
            width = Width,
            height = Height
        };

        var camGo = new GameObject("Temp_AltspaceEyeLevelCam") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        cam.fieldOfView = 68f;
        cam.nearClipPlane = 0.08f;
        cam.farClipPlane = 1200f;
        cam.clearFlags = CameraClearFlags.Skybox;

        RenderTexture rt = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32);
        RenderTexture prev = RenderTexture.active;
        var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        cam.targetTexture = rt;

        string[] headings = { "N", "E", "S", "W" };
        float[] yaws = { 0f, 90f, 180f, 270f };

        try
        {
            for (int i = 0; i < headings.Length; i++)
            {
                // Standing (1.65 m) for all 4 headings; Seated (1.20 m) on forward N heading
                CaptureShot(cam, rt, tex, outDir, manifest, spawnPos + Vector3.up * 1.65f, yaws[i], headings[i], "standing");
            }
            CaptureShot(cam, rt, tex, outDir, manifest, spawnPos + Vector3.up * 1.20f, 0f, "N", "seated");
        }
        finally
        {
            RenderTexture.active = prev;
            cam.targetTexture = null;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.DestroyImmediate(tex);
            UnityEngine.Object.DestroyImmediate(camGo);
        }

        string manifestPath = Path.Combine(outDir, "renders_manifest.json");
        File.WriteAllText(manifestPath, JsonUtility.ToJson(manifest, true) + "\n");
        Debug.Log($"[AltspaceEyeLevelCapture] Wrote {manifest.shots.Count} PNG renders to {outDir}");

        if (exitOnBatchMode && Application.isBatchMode)
        {
            EditorApplication.Exit(0);
        }
    }

    private static void CaptureShot(Camera cam, RenderTexture rt, Texture2D tex, string outDir, CaptureManifest manifest, Vector3 eye, float yawDeg, string heading, string pose)
    {
        cam.transform.SetPositionAndRotation(eye, Quaternion.Euler(0f, yawDeg, 0f));
        cam.Render();
        cam.Render();
        RenderTexture.active = rt;
        tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        tex.Apply();

        string fileName = $"{pose}_{heading}.png";
        File.WriteAllBytes(Path.Combine(outDir, fileName), tex.EncodeToPNG());

        string hitName = "sky";
        float hitDist = -1f;
        if (Physics.Raycast(eye, cam.transform.forward, out RaycastHit hit, 500f))
        {
            hitName = hit.collider.gameObject.name;
            hitDist = (float)Math.Round(hit.distance, 2);
        }

        manifest.shots.Add(new ShotMeta
        {
            file = fileName,
            heading = heading,
            pose = pose,
            eyePos = new[] { eye.x, eye.y, eye.z },
            yawDeg = yawDeg,
            centerHit = hitName,
            centerHitDistM = hitDist
        });
    }

    private static Vector3 FindSpawnOrigin()
    {
        Type spawnType = FindType("BS.BSSpawn") ?? FindType("BSSpawn");
        if (spawnType != null)
        {
            UnityEngine.Object[] spawns = UnityEngine.Object.FindObjectsByType(spawnType, FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            if (spawns.Length > 0 && spawns[0] is Component c)
            {
                return c.transform.position;
            }
        }
        GameObject named = GameObject.Find("Spawn_Default") ?? GameObject.Find("Spawn_Armory_Sanctuary");
        if (named != null) return named.transform.position;
        return Vector3.zero;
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
