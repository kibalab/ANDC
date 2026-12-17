using System;
using System.IO;
using System.Linq;
using K13A.TNMC;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildProbe
{
    public static void Run()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var probe = new GameObject("Probe").AddComponent<PlayerProbe>();
        probe.rig = Fixture.Rig;
        probe.clip = Fixture.Clips().Last();
        probe.model = AssetDatabase.LoadAssetAtPath<TNMCModel>("Assets/Generated/Dance64.tnmc");
        probe.shader = Shader.Find("TNMC/Decode Pose");
        if (!probe.model || !probe.shader || !probe.rig) throw new InvalidDataException("Missing validation input");
        const string path = "Assets/Generated/Probe.unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException("Could not save probe");
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { path }, "Results/Player/TNMC.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Player build failed");
        Debug.Log("TNMC BUILD PASS: Windows x64 Mono");
    }
}
