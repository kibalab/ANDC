using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class MobileShaderProbe
{
    public static void Run()
    {
        const BuildTarget target = BuildTarget.Android;
        if (EditorUserBuildSettings.activeBuildTarget != target)
            throw new InvalidOperationException("Start the validation project with -buildTarget Android");
        var original = PlayerSettings.GetGraphicsAPIs(target);
        bool automatic = PlayerSettings.GetUseDefaultGraphicsAPIs(target);
        try
        {
            PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
            const string root = "Packages/com.kibalab.andc/Shaders/";
            var assets = new[] { root + "ANDCRead.shader", root + "ANDCDecode.shader" };
            var args = Environment.GetCommandLineArgs();
            int extra = Array.IndexOf(args, "-andcExtraShaders");
            if (extra >= 0)
                assets = assets.Concat(args[extra + 1].Split(',')).Distinct().ToArray();
            foreach (var api in new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 })
            {
                PlayerSettings.SetGraphicsAPIs(target, new[] { api });
                string path = "Results/Android-" + api;
                Directory.CreateDirectory(path);
                var bundle = new AssetBundleBuild { assetBundleName = "andc", assetNames = assets };
                var result = BuildPipeline.BuildAssetBundles(path, new[] { bundle },
                    BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode, target);
                if (!result || !result.GetAllAssetBundles().Contains("andc"))
                    throw new InvalidOperationException("Shader bundle failed: " + api);
                foreach (string asset in assets)
                {
                    var shader = AssetDatabase.LoadAssetAtPath<Shader>(asset);
                    if (!shader || ShaderUtil.ShaderHasError(shader)) throw new InvalidDataException(asset);
                }
                Debug.Log($"ANDC mobile shader bundle {api} shaders={assets.Length} bytes={new FileInfo(path + "/andc").Length}");
            }
        }
        finally
        {
            PlayerSettings.SetGraphicsAPIs(target, original);
            PlayerSettings.SetUseDefaultGraphicsAPIs(target, automatic);
        }
    }
}
