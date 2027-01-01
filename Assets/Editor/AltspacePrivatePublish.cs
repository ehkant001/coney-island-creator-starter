#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// Configurable headless (-batchmode -nographics) build & private-world upload runner.
/// Reads target settings from Assets/WebRoot/world-target.json or environment variables:
///   ALTSPACE_SCENE_PATH, ALTSPACE_WORLD_ID, ALTSPACE_WORLD_NAME, ALTSPACE_ALLOW_PUBLIC=1
/// Do NOT pass -quit on the CLI; this script calls EditorApplication.Exit(0/1) after async completion.
/// </summary>
public static class AltspacePrivatePublish
{
    [Serializable]
    private class WorldTargetConfig
    {
        public string scenePath;
        public string worldId;
        public string worldName;
        public string slug;
        public int expectedStatus = 100; // 100 = Private
    }

    private const double LoginTimeoutSeconds = 45.0;
    private const double BuildTimeoutSeconds = 3600.0;

    private static EditorWindow _window;
    private static Type _builderType;
    private static WorldTargetConfig _target;
    private static double _startTime;
    private static bool _buildStarted;
    private static bool _sawActivity;

    public static void BuildAndUpload()
    {
        _target = LoadTarget();
        if (string.IsNullOrEmpty(_target.worldId) && string.IsNullOrEmpty(_target.slug))
        {
            Fail("Missing target worldId/slug. Set ALTSPACE_WORLD_ID or Assets/WebRoot/world-target.json.");
            return;
        }

        if (_target.expectedStatus != 100 && Environment.GetEnvironmentVariable("ALTSPACE_ALLOW_PUBLIC") != "1")
        {
            Fail("Safety abort: expectedStatus != 100 (Private) requires ALTSPACE_ALLOW_PUBLIC=1.");
            return;
        }

        if (!string.IsNullOrEmpty(_target.scenePath) && File.Exists(_target.scenePath))
        {
            EditorSceneManager.OpenScene(_target.scenePath, OpenSceneMode.Single);
            EditorSceneManager.SaveOpenScenes();
        }

        _builderType = FindType("BuilderWindow");
        if (_builderType == null)
        {
            Fail("BuilderWindow type not found. Is com.sidequest.creator-sdk installed?");
            return;
        }

        _window = EditorWindow.GetWindow(_builderType, false, "Builder", false);
        if (_window == null)
        {
            Fail("Could not instantiate BuilderWindow headlessly.");
            return;
        }

        SetProjectPrefBool("BanterBuilder_AutoUpload", true);
        _startTime = EditorApplication.timeSinceStartup;
        _buildStarted = false;
        _sawActivity = false;
        EditorApplication.update += Tick;
        Debug.Log($"[AltspacePrivatePublish] Armed for worldId={_target.worldId} slug={_target.slug} status={_target.expectedStatus}");
    }

    private static void Tick()
    {
        double elapsed = EditorApplication.timeSinceStartup - _startTime;
        if (!_buildStarted)
        {
            if (elapsed > LoginTimeoutSeconds)
            {
                Fail("Timed out waiting for Creator SDK login / world selection.");
                return;
            }

            object sq = GetField(_window, "sq");
            object user = sq != null ? GetPropOrField(sq, "User") : null;
            object selected = GetField(_window, "selectedWorld");
            if (user == null || selected == null) return;

            string dump = selected.ToString() ?? string.Empty;
            string id = Convert.ToString(GetPropOrField(selected, "id") ?? GetPropOrField(selected, "Id") ?? GetPropOrField(selected, "world_id") ?? "");
            string slug = Convert.ToString(GetPropOrField(selected, "slug") ?? GetPropOrField(selected, "Slug") ?? GetPropOrField(selected, "code") ?? "");
            string statusStr = Convert.ToString(GetPropOrField(selected, "status") ?? GetPropOrField(selected, "Status") ?? "");

            bool idMatch = (!string.IsNullOrEmpty(_target.worldId) && (id == _target.worldId || dump.Contains(_target.worldId)))
                        || (!string.IsNullOrEmpty(_target.slug) && (slug == _target.slug || dump.Contains(_target.slug)));
            if (!idMatch)
            {
                Fail($"Safety abort: selectedWorld ({id}/{slug}) does not match target ({_target.worldId}/{_target.slug}).");
                return;
            }

            if (int.TryParse(statusStr, out int liveStatus) && liveStatus != _target.expectedStatus)
            {
                Fail($"Safety abort: target world status is {liveStatus}, expected {_target.expectedStatus}.");
                return;
            }

            if (GetField(_window, "autoUpload") is Toggle autoToggle) autoToggle.value = true;

            FieldInfo modeField = _builderType.GetField("mode", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (modeField != null && modeField.FieldType.IsEnum)
            {
                try { modeField.SetValue(_window, Enum.Parse(modeField.FieldType, "Scene")); } catch { }
            }
            if (!string.IsNullOrEmpty(_target.scenePath))
            {
                _builderType.GetField("scenePath", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    ?.SetValue(_window, _target.scenePath);
            }

            MethodInfo buildMethod = _builderType.GetMethod("BuildAssetBundles", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (buildMethod == null) { Fail("BuilderWindow.BuildAssetBundles() not found."); return; }
            buildMethod.Invoke(_window, null);

            if (GetField(_window, "confirmCallback") is Action confirm)
            {
                _buildStarted = true;
                Debug.Log("[AltspacePrivatePublish] Triggering confirmCallback...");
                confirm.Invoke();
            }
            else
            {
                Fail("BuildAssetBundles() did not arm confirmCallback (check BuildChecklist/console).");
            }
            return;
        }

        if (elapsed > BuildTimeoutSeconds) { Fail("Timed out waiting for build/upload."); return; }
        bool building = Convert.ToBoolean(GetField(_window, "building") ?? false);
        bool uploading = GetField(_window, "uploadWorld") != null;
        if (building || uploading) { _sawActivity = true; return; }

        if (_sawActivity)
        {
            EditorApplication.update -= Tick;
            Debug.Log("[AltspacePrivatePublish] Build & upload completed cleanly.");
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
    }

    private static WorldTargetConfig LoadTarget()
    {
        var cfg = new WorldTargetConfig();
        string cfgPath = Path.Combine(Application.dataPath, "WebRoot", "world-target.json");
        if (File.Exists(cfgPath))
        {
            try { cfg = JsonUtility.FromJson<WorldTargetConfig>(File.ReadAllText(cfgPath)) ?? cfg; } catch { }
        }
        cfg.scenePath = Environment.GetEnvironmentVariable("ALTSPACE_SCENE_PATH") ?? cfg.scenePath;
        cfg.worldId = Environment.GetEnvironmentVariable("ALTSPACE_WORLD_ID") ?? cfg.worldId;
        cfg.worldName = Environment.GetEnvironmentVariable("ALTSPACE_WORLD_NAME") ?? cfg.worldName;
        cfg.slug = Environment.GetEnvironmentVariable("ALTSPACE_WORLD_SLUG") ?? cfg.slug;
        return cfg;
    }

    private static void Fail(string message)
    {
        EditorApplication.update -= Tick;
        Debug.LogError("[AltspacePrivatePublish] " + message);
        if (Application.isBatchMode) EditorApplication.Exit(1);
    }

    private static Type FindType(string name)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t = asm.GetType(name, false);
            if (t != null) return t;
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
            if (types == null) continue;
            foreach (Type candidate in types)
            {
                if (candidate != null && candidate.Name == name) return candidate;
            }
        }
        return null;
    }

    private static object GetField(object obj, string name) =>
        obj?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(obj);

    private static object GetPropOrField(object obj, string name)
    {
        if (obj == null) return null;
        Type t = obj.GetType();
        PropertyInfo p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (p != null) return p.GetValue(obj);
        return t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(obj);
    }

    private static void SetProjectPrefBool(string key, bool value) =>
        FindType("ProjectPrefs")?.GetMethod("SetBool", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?.Invoke(null, new object[] { key, value });
}
#endif
