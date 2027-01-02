using System;
using System.Globalization;
using System.IO;
using System.Linq;
using K13A.ANDC;
using UnityEditor;
using UnityEngine;

public static class RecordingProbe
{
    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        int pos = Array.IndexOf(args, "-andcRecording");
        if (pos < 0 || args.Length <= pos + 2)
            throw new ArgumentException("Supply -andcRecording <held-out.csv> <Assets/Generated/model.andc>");
        var model = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>(args[pos + 2]);
        if (!model || model.Rotations) throw new InvalidDataException("Numeric ANDV model required");
        int count = model.InputBytes / sizeof(float);
        var frames = File.ReadLines(args[pos + 1]).Select(row =>
        {
            var samples = row.Split(',').Select(v => float.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            if (samples.Length != count || samples.Any(v => !(v >= 0 && v <= 1)))
                throw new InvalidDataException($"Expected {count} normalized channels in every row");
            return samples;
        }).ToArray();
        if (frames.Length == 0) throw new InvalidDataException("Empty recording");
        var field = new ANDCField("controls", FieldType.Float32Array, count)
        {
            policy = CompressionPolicy.ErrorBounded, tolerance = .002f
        };
        Measure("packed", new ANDCSchema(DecoderTarget.Gpu, field), frames, false);
        field.model = model;
        var schema = ANDCSchema.BoundedCompact(DecoderTarget.Gpu, field);
        using var gpu = args.Contains("-andcRecordingGpu")
            ? new NeuralProbe(Shader.Find("ANDC/Read Field"), model, -1, true, schema)
            : null;
        Measure("compact", schema, frames, false, gpu);
        Measure("compact-q8", schema, frames, true, gpu);
    }

    private static void Measure(string label, ANDCSchema schema, float[][] frames, bool quantize,
        NeuralProbe gpu = null)
    {
        var encoder = new ANDCStream(schema) { QuantizeCorrections = quantize };
        var decoder = new ANDCStream(schema);
        var source = new ANDCFrame(schema);
        var decoded = new ANDCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        int count = frames[0].Length;
        int budget = count + (schema.IsBoundedCompact ? 13 : 25);
        var sizes = new int[frames.Length];
        float worst = 0;
        double sum = 0;
        int predicted = 0;
        float gpuWorst = 0, cpuGpuDelta = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            var input = frames[i];
            if (!source.TrySetArray(0, input) || !encoder.TryEncode(source, packet, 0, budget, out int size) ||
                !decoder.TryDecode(packet, size, decoded) || !decoded.TryGetArray<float>(0, out var values) ||
                values.Length != count) throw new InvalidDataException($"Rejected {label} frame {i} at {budget} bytes");
            sizes[i] = size;
            if (schema.IsBoundedCompact && (packet[8] == 0 || packet[8] == 28)) predicted++;
            var pixels = gpu?.ReadField(packet, size, 0);
            for (int j = 0; j < count; j++)
            {
                float error = Mathf.Abs(values[j] - input[j]);
                if (!(error <= schema[0].tolerance)) throw new InvalidDataException($"Error bound at {i}:{j}");
                worst = Mathf.Max(worst, error);
                sum += error;
                if (pixels == null) continue;
                float gpuError = Mathf.Abs(pixels[j].x - input[j]);
                float delta = Mathf.Abs(pixels[j].x - values[j]);
                if (!(gpuError <= schema[0].tolerance && delta <= .00001f))
                    throw new InvalidDataException($"GPU mismatch at {i}:{j} error={gpuError} delta={delta}");
                gpuWorst = Mathf.Max(gpuWorst, gpuError);
                cpuGpuDelta = Mathf.Max(cpuGpuDelta, delta);
            }
        }
        Array.Sort(sizes);
        int p99 = sizes[(int)Math.Ceiling(.99 * sizes.Length) - 1];
        Debug.Log($"ANDC recording {label} channels={count} frames={frames.Length} predicted={predicted} " +
            $"bytes min/mean/p99/max={sizes[0]}/{sizes.Average():F2}/{p99}/{sizes.Last()} " +
            $"meanError={sum / frames.Length / count:F7} maxError={worst:F7}" +
            (gpu == null ? "" : $" gpuMax={gpuWorst:F7} cpuGpuDelta={cpuGpuDelta:E3}"));
    }
}
