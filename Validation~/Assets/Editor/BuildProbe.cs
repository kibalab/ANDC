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
        probe.models = AssetDatabase.FindAssets("t:TNMCModel", new[] { "Assets/Generated" })
            .Select(id => AssetDatabase.LoadAssetAtPath<TNMCModel>(AssetDatabase.GUIDToAssetPath(id)))
            .OrderBy(m => m.name).ToArray();
        probe.shader = Shader.Find("TNMC/Decode Pose");
        probe.dataShader = Shader.Find("TNMC/Read Field");
        probe.lights = AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/Lights.tnv");
        if (probe.models.Length == 0 || !probe.shader || !probe.rig) throw new InvalidDataException("Missing validation input");
        const string path = "Assets/Generated/Probe.unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException("Could not save probe");
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { path }, "Results/Player/TNMC.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Player build failed");
        Debug.Log("TNMC BUILD PASS: Windows x64 Mono");
    }
}
