using System;
using System.Linq;
using K13A.TNMC;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public static class RateProbe
{
    public static void Sustain(TNMCVectorModel lights)
    {
        const int frames = 30000;
        var schema = new TNMCSchema(DecoderTarget.Gpu,
            new TNMCField("id", FieldType.Int32),
            new TNMCField("lights", FieldType.Float32Array, 128)
                { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f, model = lights },
            new TNMCField("controls", FieldType.Float32Array, 128)
                { policy = CompressionPolicy.FixedBudget, bits = 16 },
            new TNMCField("cue", FieldType.UTF8String, 80));
        var encoder = new TNMCStream(schema);
        var decoder = new TNMCStream(schema);
        var tx = new TNMCFrame(schema);
        var rx = new TNMCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        var data = new float[128];
        var levels = new float[128];
        var times = new long[frames];
        var random = new System.Random(19);
        int rejected = 0;
        long bytes = 0, allocated = 0;
        for (int i = -128; i < frames; i++)
        {
            double t = i / 60.0;
            for (int j = 0; j < data.Length; j++)
            {
                double x = j * Math.PI / 64;
                levels[j] = (float)random.NextDouble();
                data[j] = i % 13 == 0 ? levels[j] : (float)(0.5 + 0.22 * Math.Sin(x - t)
                    + 0.13 * Math.Cos(x * 3 + 1.7 * t) + 0.07 * Math.Sin(x * 5 - t * 0.6) + 0.05 * Math.Cos(t * 0.4));
            }
            long baseline = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            tx.TrySet(0, i);
            tx.TrySetArray(1, data);
            tx.TrySetArray(2, levels);
            if (i % 5 == 0) tx.TrySetString(3, "cue-\uD83D\uDC41\uFE0F\uD55C");
            else tx.Remove(3);
            if (!encoder.TryEncode(tx, packet, 0, 300, out int size)) throw new Exception("Budget rejected");
            if (i >= 0 && i % 97 == 0)
            {
                packet[23] ^= 1;
                if (decoder.TryDecode(packet, size, rx) || !rx.TryGet(0, out int previous) || previous != i - 1)
                    throw new Exception("CRC or atomicity failure");
                rejected++;
                packet[23] ^= 1;
            }
            if (!decoder.TryDecode(packet, size, rx) || !rx.TryGet(0, out int id) || id != i ||
                !rx.TryGetArray<float>(1, out var lamps) || rx.Has(3) != (i % 5 == 0))
                throw new Exception("Reception failed");
            if (i < 0) continue;
            times[i] = Stopwatch.GetTimestamp() - t0;
            allocated += GC.GetAllocatedBytesForCurrentThread() - baseline;
            bytes += size;
            for (int j = 0; j < data.Length; j++)
                if (!(Math.Abs(lamps[j] - data[j]) <= 0.002f)) throw new Exception("Sustained bound");
        }
        Array.Sort(times);
        double us = 1e6 / Stopwatch.Frequency;
        Debug.Log($"TNMC RATE sustain={frames} injected={rejected} bytes={bytes/(double)frames:F2} gc={allocated} " +
            $"us median={times[frames/2]*us:F2} p95={times[frames*95/100]*us:F2} p99={times[frames*99/100]*us:F2} peak={times[frames-1]*us:F2}");
        if (allocated != 0) throw new Exception("Sustained path allocated");
    }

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
