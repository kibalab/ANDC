using System;
using System.IO;
using System.Linq;
using K13A.ANDC;
using K13A.ANDC.Editor;
using UnityEditor;
using UnityEngine;

public static class ProfileAnalysisProbe
{
    public static void Run()
    {
        var rig = Fixture.Rig;
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Fixtures/Generalization.anim");
        string file = "Results/analysis.andcposes";
        PoseExporter.Export(rig, new[] { clip }, 30, file);
        var models = new[] { "Linear128", "Extended128", "Calibrated128" }
            .Select(name => AssetDatabase.LoadAssetAtPath<ANDCModel>("Assets/Generated/" + name + ".andc")).ToArray();
        var settings = new ProfileAnalysisSettings { packetLimit = 160 };
        settings.framing.retryPose = true;
        var poses = ProfileAnalyzer.Poses(file, models, settings);
        Report(poses);
        if (poses.Length != 4 || poses[0].Frames != 6179 || poses[0].Rejected != 0 ||
            poses[0].Selections.Length != 3 || poses[0].PeakBytes > 160 || poses[0].BaselineBytes != 844 ||
            poses[0].Selections.Any(v => v < 1)) throw new Exception("Wrong pose comparison");
        settings.packetLimit = 1;
        if (ProfileAnalyzer.Poses(file, models, settings).Any(r => r.Accepted != 0 || !double.IsNaN(r.SavingsPercent)))
            throw new Exception("Budget rejection reported as savings");

        var lights = new[] { "Lights", "ChannelLights" }
            .Select(name => AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/" + name + ".andc")).ToArray();
        settings.packetLimit = 0;
        var controls = ProfileAnalyzer.Controls("Results/lights-test.csv", lights, settings);
        Report(controls);
        if (controls.Length != 4 || controls[0].MeanBytes >= controls.Single(r => r.Name == "Packed").MeanBytes ||
            controls.Any(r => r.Rejected != 0 || r.BaselineBytes != 512)) throw new Exception("Wrong control comparison");
        string bad = "Results/invalid-rows.csv";
        foreach (var example in new[] { "", "NaN", "1,0\n0", "-1", "1.1", "heading" })
        {
            File.WriteAllText(bad, example);
            try { ProfileAnalyzer.Controls(bad, Array.Empty<ANDCVectorModel>(), settings); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Accepted invalid input: " + example);
        }
        Debug.Log("ANDC profile analysis passed");
    }

    private static void Report(ProfileResult[] results)
    {
        foreach (var r in results)
        {
            Debug.Log($"ANDC analysis {r.Name}: {r.Accepted}/{r.Frames}, mean={r.MeanBytes:F2}, " +
                $"p95={r.P95Bytes}, p99={r.P99Bytes}, max={r.PeakBytes}, peakError={r.PeakError:F7}, retries={r.Retries}");
            if (r.Violations != 0 || r.Selections.Sum() != r.Accepted ||
                r.P95Bytes > r.P99Bytes || r.P99Bytes > r.PeakBytes) throw new Exception("Invalid statistics");
        }
    }
}
