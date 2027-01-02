using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildPoseReplay
{
    public static void Run()
    {
        var target = EditorUserBuildSettings.activeBuildTarget;
        if (!Application.isBatchMode) throw new InvalidOperationException("Use -batchmode to build the test scene");
        if (target != BuildTarget.Android && target != BuildTarget.StandaloneWindows64)
            throw new InvalidOperationException("Select Android or Win64");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var host = new GameObject("Pose Replay");
        var camera = host.AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.cullingMask = 0;
        var probe = host.AddComponent<PoseReplay>();
        probe.shader = Shader.Find("Hidden/ANDC/Pose Replay");
        if (!probe.shader || ShaderUtil.ShaderHasError(probe.shader))
            throw new InvalidOperationException("Missing or invalid replay shader");
        Directory.CreateDirectory("Assets/Generated");
        probe.fixtures = new[] { Load("SingleLinear128"), Load("SelectedLinear128") };
        const string path = "Assets/Generated/PoseReplay.unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException(path);
        const string output = "Results/PoseReplay/";
        Directory.CreateDirectory(output);
        if (target == BuildTarget.StandaloneWindows64)
        {
            bool automatic = PlayerSettings.GetUseDefaultGraphicsAPIs(target);
            var original = PlayerSettings.GetGraphicsAPIs(target);
            try
            {
                PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
                PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Vulkan });
                Build(path, output + "PoseReplay.exe", target);
            }
            finally
            {
                PlayerSettings.SetGraphicsAPIs(target, original);
                PlayerSettings.SetUseDefaultGraphicsAPIs(target, automatic);
            }
            return;
        }

        var android = NamedBuildTarget.Android;
        var backend = PlayerSettings.GetScriptingBackend(android);
        var architectures = PlayerSettings.Android.targetArchitectures;
        var id = PlayerSettings.GetApplicationIdentifier(android);
        bool bundle = EditorUserBuildSettings.buildAppBundle;
        try
        {
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.SetApplicationIdentifier(android, "com.kibalab.andc.replay");
            EditorUserBuildSettings.buildAppBundle = false;
            Build(path, output + "PoseReplay.apk", target);
        }
        finally
        {
            EditorUserBuildSettings.buildAppBundle = bundle;
            PlayerSettings.SetApplicationIdentifier(android, id);
            PlayerSettings.Android.targetArchitectures = architectures;
            PlayerSettings.SetScriptingBackend(android, backend);
        }
    }

    private static TextAsset Load(string name)
    {
        string path = "Assets/Generated/" + name + ".bytes";
        File.Copy("Results/" + name + ".gpu", path, true);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var fixture = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        return fixture ? fixture : throw new InvalidDataException(path);
    }

    private static void Build(string path, string output, BuildTarget target)
    {
        var result = BuildPipeline.BuildPlayer(new[] { path }, output, target, BuildOptions.Development);
        if (result.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Replay build failed");
        Debug.Log("ANDC REPLAY BUILD " + result.summary.outputPath);
    }
}
