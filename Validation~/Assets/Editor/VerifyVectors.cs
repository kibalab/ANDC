using System;
using System.IO;
using K13A.ANDC;
using UnityEditor;
using UnityEngine;

public static class VerifyVectors
{
    public static void Corrections()
    {
        foreach (int count in new[] { 128, 256, 257, 1024 }) NumericCorrectionProbe.Check(count);
        var model = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/Lights.andc");
        if (!model) throw new Exception("Missing Lights.andc");
        foreach (int overrides in new[] { 0, 1, 4, 12, 24 })
        foreach (bool quantize in new[] { false, true })
        {
            using var probe = new NeuralProbe(Shader.Find("ANDC/Read Field"), model, -1, true);
            Debug.Log($"Numeric overrides={overrides} quantized={quantize}");
            probe.Lights(overrides, quantize);
            probe.Report(overrides == 0);
        }
    }

    public static void Budget() => RateProbe.Budget(AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/Lights.andc"));

    public static void Run()
    {
        var shader = Shader.Find("ANDC/Read Field");
        var lights = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/Lights.andc");
        var rotations = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/Rotations.andc");
        if (!lights || !rotations) throw new Exception("Missing trained vector models");
        DataProbe.CompactFloats(lights);
        using (var probe = new NeuralProbe(shader, lights))
        {
            probe.Lights();
            probe.Report();
        }
        CheckPoses(shader, rotations, 1);
    }

    public static void JointFallback()
    {
        var model = AssetDatabase.LoadAssetAtPath<ANDCModel>("Assets/Generated/Linear128.andc");
        var pose = PoseBench.Read("Results", "holdout", model);
        Array.Resize(ref pose, model.JointCount);
        using var gpu = new NeuralProbe(Shader.Find("ANDC/Read Field"), model.VectorModel, 0, true);
        BoundedProbe.Run(model.VectorModel, pose, gpu);
    }

    public static void Linear()
    {
        var shader = Shader.Find("ANDC/Read Field");
        var model = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/LinearRotations.andc");
        if (!model || !model.IsLinear) throw new Exception("Expected a linear rotation model");
        CheckPoses(shader, model, 0);
    }

    private static void CheckPoses(Shader shader, ANDCVectorModel rotations, int slots)
    {
        using var file = new BinaryReader(File.OpenRead("Results/holdout.andcposes"));
        if (file.ReadUInt32() != 0x50444e41) throw new Exception("Wrong format");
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
            var weights = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/" + model + ".andc");
            if (!weights) throw new Exception("Missing " + model);
            using var file = new BinaryReader(File.OpenRead("Results/holdout.andcposes"));
            if (file.ReadUInt32() != 0x50444e41) throw new Exception("Wrong format");
            int count = file.ReadInt32();
            file.ReadBytes(count);
            var schema = new ANDCSchema(DecoderTarget.Gpu, new ANDCField("pose", FieldType.QuaternionArray, count)
                { policy = CompressionPolicy.ErrorBounded, tolerance = 1.5f, model = weights });
            var measure = new ANDCAnalyzer(schema);
            var frame = new ANDCFrame(schema);
            byte[] data = new byte[count * 16];
            while (file.BaseStream.Position < file.BaseStream.Length)
            {
                if (file.Read(data, 0, data.Length) != data.Length || !frame.TrySetBytes(0, data) ||
                    !measure.Measure(frame)) throw new Exception("Bad holdout frame");
            }
            if (measure[0].Violations != 0) throw new Exception("Angular bound exceeded");
            Debug.Log("ANDC RATE latent=" + weights.LatentBytes + " " + measure);
        }
    }
}
