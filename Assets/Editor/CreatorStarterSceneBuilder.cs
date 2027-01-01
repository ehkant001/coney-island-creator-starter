#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Clean public Creator Starter scene builder (Unity 6000.3.21f1 URP + SideQuest Creator SDK 4.0.50).
/// Menu: Tools/Creator Starter/Build Starter Scene
/// CLI:  Unity.exe -batchmode -nographics -quit -projectPath . -executeMethod CreatorStarterSceneBuilder.BuildAndSave
/// </summary>
public static class CreatorStarterSceneBuilder
{
    public const string ScenePath = "Assets/Scenes/CreatorStarter.unity";

    [MenuItem("Tools/Creator Starter/Build Starter Scene")]
    public static void BuildFromMenu() => Build(exitOnBatchMode: false);

    public static void BuildAndSave() => Build(exitOnBatchMode: true);

    public static void Build(bool exitOnBatchMode)
    {
        if (!Directory.Exists("Assets/Scenes")) Directory.CreateDirectory("Assets/Scenes");
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // Single directional sun + soft trilight ambient (Quest 2/3 friendly).
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.62f, 0.76f, 0.92f);
        RenderSettings.ambientEquatorColor = new Color(0.70f, 0.72f, 0.76f);
        RenderSettings.ambientGroundColor = new Color(0.30f, 0.30f, 0.32f);

        GameObject sunGo = new GameObject("Directional_Sun");
        Light sun = sunGo.AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(1.0f, 0.97f, 0.92f);
        sun.intensity = 1.15f;
        sun.shadows = LightShadows.Soft;
        sunGo.transform.rotation = Quaternion.Euler(46f, -30f, 0f);

        // Generic beveled 24m x 24m plot plinth + compound BoxCollider.
        GameObject plotRoot = new GameObject("StarterPlot_Root");
        GameObject plinth = InstantiateModel("Assets/Starter/Models/arch_creator_plot_plinth.fbx", "StarterPlot_Plinth", Vector3.zero, plotRoot.transform);
        MarkStaticRecursive(plinth);
        AddBoxCollider(plotRoot, "StarterPlot_FloorCollider", new Vector3(0f, 0.15f, 0f), new Vector3(24f, 0.30f, 24f));

        // Welcome signpost near spawn edge.
        GameObject signpost = InstantiateModel("Assets/Starter/Models/prop_welcome_signpost.fbx", "StarterPlot_WelcomeSignpost", new Vector3(2.8f, 0.30f, -3.5f), plotRoot.transform);
        signpost.transform.rotation = Quaternion.Euler(0f, -22f, 0f);
        MarkStaticRecursive(signpost);
        AddBoxCollider(plotRoot, "WelcomeSignpost_Collider", new Vector3(2.8f, 1.5f, -3.5f), new Vector3(0.55f, 2.8f, 0.55f));

        // Setup Sanctuary trigger volume over the center medallion.
        GameObject sanctuaryZone = new GameObject("Starter_SetupSanctuary");
        sanctuaryZone.transform.SetParent(plotRoot.transform, false);
        sanctuaryZone.transform.localPosition = new Vector3(0f, 1.5f, 0f);
        BoxCollider trigger = sanctuaryZone.AddComponent<BoxCollider>();
        trigger.isTrigger = true;
        trigger.size = new Vector3(9.0f, 3.0f, 9.0f);

        // Modular Skin_* roots driven by createModularSkinManager in Assets/WebRoot/script.js.
        GameObject skinsRoot = new GameObject("Skins_Root");
        string[] skins = { "Skin_DaylightStudio", "Skin_SunsetCoastal", "Skin_StarlightShowcase" };
        for (int i = 0; i < skins.Length; i++)
        {
            GameObject skinGo = new GameObject(skins[i]);
            skinGo.transform.SetParent(skinsRoot.transform, false);
            skinGo.SetActive(i == 0);
        }

        // Player spawn grounded safely above the plinth deck (Y = 0.30).
        GameObject spawn = new GameObject("Spawn_StarterPlot");
        spawn.transform.position = new Vector3(0f, 0.36f, -6.5f);
        spawn.transform.rotation = Quaternion.Euler(0f, 0f, 0f);
        TryAddComponent(spawn, "BS.BSSpawn", "BSSpawn");

        AltspaceLowPolyPurge.PurgeActiveScene(out _);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AltspaceCreatorSdkBinder.BindActiveScene(false, false);
        AltspaceQuestOptimizer.Run(false);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        Debug.Log($"[CreatorStarterSceneBuilder] Built, bound, optimized, and saved '{ScenePath}'.");

        if (exitOnBatchMode && Application.isBatchMode)
        {
            EditorApplication.Exit(0);
        }
    }

    private static GameObject InstantiateModel(string assetPath, string name, Vector3 worldPos, Transform parent)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
        if (prefab == null)
        {
            Debug.LogWarning($"[CreatorStarterSceneBuilder] Model missing at '{assetPath}'.");
            GameObject anchor = new GameObject(name);
            anchor.transform.SetParent(parent, false);
            anchor.transform.position = worldPos;
            return anchor;
        }
        GameObject inst = PrefabUtility.InstantiatePrefab(prefab) as GameObject;
        if (inst == null) inst = UnityEngine.Object.Instantiate(prefab);
        inst.name = name;
        inst.transform.SetParent(parent, false);
        inst.transform.position = worldPos;
        return inst;
    }

    private static void AddBoxCollider(GameObject parent, string name, Vector3 localPos, Vector3 size)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent.transform, false);
        go.transform.localPosition = localPos;
        BoxCollider bc = go.AddComponent<BoxCollider>();
        bc.size = size;
    }

    private static void MarkStaticRecursive(GameObject root)
    {
        if (root == null) return;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            t.gameObject.isStatic = true;
        }
    }

    private static Component TryAddComponent(GameObject go, params string[] typeNames)
    {
        foreach (string n in typeNames)
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = asm.GetType(n, false);
                if (t != null && typeof(Component).IsAssignableFrom(t))
                {
                    Component existing = go.GetComponent(t);
                    if (existing == null) existing = go.AddComponent(t);
                    return existing;
                }
            }
        }
        return null;
    }
}
#endif
