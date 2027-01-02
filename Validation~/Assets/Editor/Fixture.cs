using System;
using System.IO;
using System.Linq;
using K13A.ANDC.Editor;
using UnityEditor;
using UnityEngine;

public static class Fixture
{
    public static GameObject Rig => AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Fixtures/Rig.fbx");

    public static AnimationClip[] Clips(string folder = "Assets/Fixtures")
    {
        return Directory.GetFiles(folder, "*.fbx")
            .Where(path => Path.GetFileName(path) != "Rig.fbx")
            .OrderBy(path => path, StringComparer.Ordinal)
            .SelectMany(path => AssetDatabase.LoadAllAssetsAtPath(path.Replace('\\', '/')).OfType<AnimationClip>())
            .Where(c => c.humanMotion && !c.name.StartsWith("__preview__"))
            .ToArray();
    }

    public static void ExportHoldout()
    {
        var clips = Clips("Assets/Fixtures/Holdout");
        Directory.CreateDirectory("Results");
        PoseExporter.Export(Rig, clips, 30, "Results/holdout.andcposes");
        Debug.Log("ANDC exported " + clips.Length + " independent clips.");
    }

    public static void ExportChallenge() => ExportSet("Challenge");
    public static void ExportBlind() => ExportSet("Blind");

    public static void Generalization()
    {
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Fixtures/Generalization.anim");
        if (!clip || !clip.humanMotion) throw new InvalidDataException("Supply a separate Humanoid Generalization.anim");
        var models = new[] { "Linear128", "Extended128", "Calibrated128" }
            .Select(name => AssetDatabase.LoadAssetAtPath<K13A.ANDC.ANDCModel>("Assets/Generated/" + name + ".andc"))
            .ToArray();
        Directory.CreateDirectory("Results");
        PoseExporter.Export(Rig, new[] { clip }, 30, "Results/generalization.andcposes");
        PoseBench.Run(models, Rig, "Results", "generalization");
    }

    private static void ExportSet(string group)
    {
        var clips = Clips("Assets/Fixtures/" + group);
        if (clips.Length == 0) throw new InvalidDataException("No Humanoid clips: " + group);
        PoseExporter.Export(Rig, clips, 30, "Results/" + group.ToLowerInvariant() + ".andcposes");
        Debug.Log($"ANDC HYBRID {group} clips={clips.Length}");
    }

    public static void Export()
    {
        var clips = Clips();
        if (clips.Length < 2) throw new InvalidOperationException("Supply a rig and at least two motion clips.");
        Directory.CreateDirectory("Results");
        PoseExporter.Export(Rig, clips.Take(clips.Length - 1).ToArray(), 30, "Results/train.andcposes");
        PoseExporter.Export(Rig, new[] { clips.Last() }, 30, "Results/test.andcposes");
        Debug.Log("ANDC exported " + (clips.Length - 1) + " training clips and one held-out clip.");
    }
}
