using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BridgeProbe
{
    public static void Run()
    {
        PortableProbe.Check();
        Prepare();
        EditorApplication.isPlaying = true;
    }

    private static string Prepare()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var probe = new GameObject("TSMP Integration").AddComponent<BridgeLoopback>();
        probe.controller = AssetDatabase.LoadAssetAtPath<GameObject>("Packages/com.kibalab.tsmp.core/Samples/TSMPController.prefab");
        probe.shader = Shader.Find("Hidden/ANDC/Integration");
        const string path = "Assets/Loopback.unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new Exception("Could not save integration scene");
        return path;
    }

    public static void Build()
    {
        string scene = Prepare();
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { scene }, "Results/Player/Bridge.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Bridge Player build failed");
        Debug.Log("ANDC BUILD PASS TSMP Windows x64 Mono");
    }
}
