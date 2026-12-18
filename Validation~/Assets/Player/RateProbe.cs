using System;
using System.Linq;
using K13A.TNMC;
using UnityEngine;

public static class RateProbe
{
    public static void Budget(TNMCVectorModel lights)
    {
        var schema = new TNMCSchema(DecoderTarget.Gpu,
            new TNMCField("level", FieldType.Float32) {policy = CompressionPolicy.FixedBudget, bits = 24},
            new TNMCField("head", FieldType.Float32Array, 128) {policy = CompressionPolicy.FixedBudget, bits = 24},
            new TNMCField("lights", FieldType.Float32Array, 128)
                {policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f, model = lights},
            new TNMCField("tail", FieldType.Float32Array, 128) {policy = CompressionPolicy.FixedBudget, bits = 24});
        var source = new TNMCFrame(schema);
        var analyzer = new TNMCAnalyzer(schema);
        var levels = Enumerable.Range(0, 128).Select(i => i / 128f).ToArray();
        var lamps = new float[128];
        source.TrySetArray(1, levels);
        source.TrySetArray(2, levels);
        source.TrySetArray(3, levels);
        for (int j = 0; j < 4096; j++)
        {
            double t = j / 60.0;
            for (int i = 0; i < lamps.Length; i++)
            {
                double x = i * Math.PI / 64;
                lamps[i] = (float)(0.5 + 0.22 * Math.Sin(x - t) + 0.13 * Math.Cos(x * 3 + 1.7 * t)
                    + 0.07 * Math.Sin(x * 5 - t * 0.6) + 0.05 * Math.Cos(t * 0.4));
            }
            source.TrySet(0, levels[j % 128]);
            source.TrySetArray(2, lamps);
            if (!analyzer.Measure(source, 340)) throw new Exception("Mixed budget rejected");
        }
        if (analyzer[2].Violations != 0 || analyzer.MaxPacketBytes > 340 || analyzer[2].Blocks(BlockMode.Neural) < 1)
            throw new Exception("Mixed budget mismatch");
        Debug.Log("TNMC RATE mixed budget " + analyzer);
    }

    public static void Run()
    {
        var switches = new bool[1024];
        var values = new int[256];
        var raw = new byte[1024];
        var dense = new float[128];
        var sparse = new float[128];
        var schema = new TNMCSchema(
            new TNMCField("flags", FieldType.BoolArray, switches.Length),
            new TNMCField("index", FieldType.Int32Array, values.Length),
            new TNMCField("blob", FieldType.RawBytes, raw.Length),
            new TNMCField("levels", FieldType.Float32Array, dense.Length)
                { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f },
            new TNMCField("blend", FieldType.Float32Array, sparse.Length),
            new TNMCField("text", FieldType.UTF8String, 2048));
        var test = new TNMCAnalyzer(schema);
        var source = new TNMCFrame(schema);
        var random = new System.Random(7);
        string text = string.Concat(Enumerable.Repeat("Light-12 日本 라이브 \uD83D\uDC41\uFE0F;", 40));
        const int iterations = 2048;
        for (int i = 0; i < iterations; i++)
        {
            random.NextBytes(raw);
            for (int j = 0; j < switches.Length; j++) switches[j] = (raw[j] & 1) == 1;
            for (int j = 0; j < values.Length; j++) values[j] = 3000 + i + j * 2 + (raw[j] & 3);
            for (int j = 0; j < dense.Length; j++)
            {
                dense[j] = (float)random.NextDouble();
                sparse[j] = raw[j] < 12 ? dense[j] : 0;
            }
            source.TrySetArray(0, switches);
            source.TrySetArray(1, values);
            source.TrySetArray(2, raw);
            source.TrySetArray(3, dense);
            source.TrySetArray(4, sparse);
            if (i % 4 == 0) source.Remove(5);
            else if (!source.TrySetString(5, text)) throw new Exception("Rate fixture text");
            long before = GC.GetAllocatedBytesForCurrentThread();
            if (!test.Measure(source)) throw new Exception("Rate sample rejected");
            if (i > 32 && GC.GetAllocatedBytesForCurrentThread() != before) throw new Exception("Analyzer GC");
        }
        if (test.Frames != iterations || test.Measure(source, 20) || test.Rejected != 1 ||
            test[2].Blocks(BlockMode.Raw) != iterations || test[5].Present != iterations * 3 / 4 ||
            test[3].Samples != iterations * 128 || test[3].PeakError > 0.002 ||
            test.MinSavings > test.Savings || test.MaxSavings < test.Savings) throw new Exception("Faulty rates");
        for (int i = 0; i < schema.Count; i++)
            if (test[i].Violations > 0) throw new Exception("Rate tolerance: " + i);
        Debug.Log("TNMC RATE " + test);
        var tiny = new TNMCSchema(new TNMCField("one", FieldType.Bool));
        var frame = new TNMCFrame(tiny);
        var measure = new TNMCAnalyzer(tiny);
        frame.TrySet(0, true);
        if (!measure.Measure(frame) || measure.Savings != -20) throw new Exception("Tiny frames must show expansion");
    }
}
