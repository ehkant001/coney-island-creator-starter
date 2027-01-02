#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Strips unused desktop-ultra URP shader variants (Forward+, SSAO, DBuffer decals, light layers,
/// light cookies, additional-light shadows, multi-cascade desktop shadows, probe blending/box projection,
/// dynamic GI, debug display) during headless Altspace AssetBundle exports so Universal Render Pipeline/Lit
/// compiles in seconds while preserving baked lightmaps, shadowmasks, normal maps, emission, fog, and instancing.
/// </summary>
public class AltspaceShaderVariantStripper : IPreprocessShaders
{
    private static readonly string[] StrippedKeywordNames =
    {
        "_FORWARD_PLUS",
        "_CLUSTER_LIGHT_LOOP",
        "_SCREEN_SPACE_OCCLUSION",
        "_DBUFFER_MRT1",
        "_DBUFFER_MRT2",
        "_DBUFFER_MRT3",
        "_LIGHT_LAYERS",
        "_LIGHT_COOKIES",
        "_WRITE_RENDERING_LAYERS",
        "_ADDITIONAL_LIGHT_SHADOWS",
        "_MAIN_LIGHT_SHADOWS_CASCADE",
        "_REFLECTION_PROBE_BLENDING",
        "_REFLECTION_PROBE_BOX_PROJECTION",
        "DYNAMICLIGHTMAP_ON",
        "DEBUG_DISPLAY",
        "_SHADOWS_SOFT_HIGH",
        "_SHADOWS_SOFT_MEDIUM"
    };

    public int callbackOrder => 100;

    public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
    {
        if (shader == null || data == null || data.Count == 0) return;
        string shaderName = shader.name ?? string.Empty;
        if (shaderName.IndexOf("Universal Render Pipeline/", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return;
        }

        if (string.Equals(snippet.passName, "GBuffer", StringComparison.OrdinalIgnoreCase))
        {
            data.Clear();
            return;
        }

        var globalForbidden = new ShaderKeyword[StrippedKeywordNames.Length];
        var localForbidden = new ShaderKeyword[StrippedKeywordNames.Length];
        for (int k = 0; k < StrippedKeywordNames.Length; k++)
        {
            globalForbidden[k] = new ShaderKeyword(StrippedKeywordNames[k]);
            localForbidden[k] = new ShaderKeyword(shader, StrippedKeywordNames[k]);
        }

        for (int i = data.Count - 1; i >= 0; i--)
        {
            ShaderKeywordSet ks = data[i].shaderKeywordSet;
            for (int k = 0; k < StrippedKeywordNames.Length; k++)
            {
                if (ks.IsEnabled(globalForbidden[k]) || ks.IsEnabled(localForbidden[k]))
                {
                    data.RemoveAt(i);
                    break;
                }
            }
        }
    }
}
#endif
