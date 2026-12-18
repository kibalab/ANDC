using System;
using System.IO;
using K13A.TNMC;
using UnityEditor;
using UnityEngine;

public static class VerifyVectors
{
    public static void Budget() => RateProbe.Budget(AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/Lights.tnv"));

    public static void Run()
    {
        var shader = Shader.Find("TNMC/Read Field");
        var lights = AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/Lights.tnv");
        var rotations = AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/Rotations.tnv");
        if (!lights || !rotations) throw new Exception("Missing trained vector models");
        DataProbe.CompactFloats(lights);
        using (var probe = new NeuralProbe(shader, lights))
        {
            probe.Lights();
            probe.Report();
        }
        CheckPoses(shader, rotations, 1);
    }

    public static void Linear()
    {
        var shader = Shader.Find("TNMC/Read Field");
        var model = AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/LinearRotations.tnv");
        if (!model || !model.IsLinear) throw new Exception("Expected a linear rotation model");
        CheckPoses(shader, model, 0);
    }

    private static void CheckPoses(Shader shader, TNMCVectorModel rotations, int slots)
    {
        using var file = new BinaryReader(File.OpenRead("Results/holdout.tnposes"));
        if (file.ReadUInt32() != 0x31504e54) throw new Exception("Wrong format");
        int n = file.ReadInt32();
        file.ReadBytes(n);
        var source = new Quaternion[n];
        using var pose = new NeuralProbe(shader, rotations);
        using var compact = new NeuralProbe(shader, rotations, slots);
        while (file.BaseStream.Position < file.BaseStream.Length)
        {
            for (int i = 0; i < n; i++)
                source[i] = new Quaternion(file.ReadSingle(), file.ReadSingle(), file.ReadSingle(), file.ReadSingle());
            pose.Pose(source);
            compact.Pose(source);
        }
        pose.Report();
        compact.Report();
    }

    public static void Compare()
    {
        foreach (var model in new[] { "R56", "R68", "R80", "Rotations" })
        {
            var weights = AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/" + model + ".tnv");
            if (!weights) throw new Exception("Missing " + model);
            using var file = new BinaryReader(File.OpenRead("Results/holdout.tnposes"));
            if (file.ReadUInt32() != 0x31504e54) throw new Exception("Wrong format");
            int count = file.ReadInt32();
            file.ReadBytes(count);
            var schema = new TNMCSchema(DecoderTarget.Gpu, new TNMCField("pose", FieldType.QuaternionArray, count)
                { policy = CompressionPolicy.ErrorBounded, tolerance = 1.5f, model = weights });
            var measure = new TNMCAnalyzer(schema);
            var frame = new TNMCFrame(schema);
            byte[] data = new byte[count * 16];
            while (file.BaseStream.Position < file.BaseStream.Length)
            {
                if (file.Read(data, 0, data.Length) != data.Length || !frame.TrySetBytes(0, data) ||
                    !measure.Measure(frame)) throw new Exception("Bad holdout frame");
            }
            if (measure[0].Violations != 0) throw new Exception("Angular bound exceeded");
            Debug.Log("TNMC RATE latent=" + weights.LatentBytes + " " + measure);
        }
    }
}
