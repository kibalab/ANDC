using System;
using System.IO;
using System.Linq;
using K13A.ANDC;
using UnityEngine;
using Random = System.Random;
using Stopwatch = System.Diagnostics.Stopwatch;

public static class DataProbe
{
    private static void Require(bool result, string label)
    {
        if (!result) throw new InvalidOperationException("ANDC data: " + label);
    }

    public static void Run()
    {
        foreach (DecoderTarget target in Enum.GetValues(typeof(DecoderTarget)))
        {
            Exact(target);
            Quantized(target);
            RandomPackets(target);
        }
        Budgets();
        Controls();
        Compact();
        Metrics();
        Debug.Log("ANDC DATA PASS");
    }

    private static void Metrics()
    {
        var relative = new ANDCField("gain", FieldType.Float32)
        {
            policy = CompressionPolicy.ErrorBounded, metric = ErrorMetric.Relative, minimum = -1, maximum = 1,
            tolerance = .01f, absoluteFloor = .0001f
        };
        var point = new ANDCField("point", FieldType.Vector3Array, 32)
        {
            policy = CompressionPolicy.ErrorBounded, metric = ErrorMetric.Euclidean, minimum = -1, maximum = 1
        };
        var color = new ANDCField("rgba", FieldType.Float32Array, 4)
            { policy = CompressionPolicy.ErrorBounded, metric = ErrorMetric.Euclidean };
        var matrix = new ANDCField("matrix", FieldType.Float32Array, 16)
            { policy = CompressionPolicy.ErrorBounded, metric = ErrorMetric.Euclidean, minimum = -5, maximum = 5 };
        foreach (var target in new[] { DecoderTarget.Cpu, DecoderTarget.Gpu })
        {
            var schema = new ANDCSchema(target, relative, point, color, matrix,
                new ANDCField("exact", FieldType.Float32Array, 16));
            var frame = new ANDCFrame(schema);
            var read = new ANDCFrame(schema);
            var analyzer = new ANDCAnalyzer(schema);
            var wire = new ANDCStream(schema);
            var packet = new byte[schema.MaxPacketSize];
            var points = new Vector3[32];
            for (int i = 0; i < 1024; i++)
            {
                float gain = i == 0 ? 0 : Mathf.Sin(i) * (i % 3 == 0 ? .000001f : 1.1f);
                for (int j = 0; j < points.Length; j++)
                    points[j] = new Vector3(Mathf.Cos(j+i), Mathf.Sin(i-j), Mathf.Sin(i*j));
                var tint = new Color(.2345f, .81234f, .00789f, .5f);
                var transform = Matrix4x4.TRS(points[0], Quaternion.Euler(i, 0, 0), Vector3.one);
                var exact = Matrix4x4.Translate(points[0]);
                if ((i & 1) != 0) exact.m01 = .345f;
                Require(frame.TrySet(0, gain) && frame.TrySetArray(1, points) && frame.TrySetColor(2, tint) &&
                    frame.TrySetMatrix(3, transform) && frame.TrySetMatrix(4, exact, true), "structured input");
                Require(frame.Bytes(4).Length == ((i & 1) == 0 ? 40 : 64), "TRS shape");
                Require(analyzer.Measure(frame) && wire.TryEncode(frame, packet, out int n) &&
                    wire.TryDecode(packet, n, read), "structured round trip");
                Require(read.TryGet(0, out float v) && Math.Abs(v - gain) <= Math.Max(.0001f, .01f * Math.Abs(gain)) &&
                    read.TryGetColor(2, out var c) && ((Vector4)c - (Vector4)tint).magnitude <= .001f &&
                    read.TryGetMatrix(4, out var value) && value.Equals(exact), "structured error");
            }
            for (int i = 0; i < schema.Count; i++) Require(analyzer[i].Violations == 0, "metric violation");
            Debug.Log($"ANDC DATA metrics {target} PASS {analyzer.MeanPacketBytes:F2} B from {analyzer.SourceBytes/analyzer.Frames} B");
        }
        try { _ = new ANDCSchema(DecoderTarget.Portable, relative); }
        catch (ArgumentException) { return; }
        throw new Exception("Unexpected portable metric");
    }

    private static void Compact()
    {
        var schema = ANDCSchema.Compact(DecoderTarget.Cpu, 0,
            new ANDCField("enable", FieldType.Bool), new ANDCField("cue", FieldType.Int32));
        var stream = new ANDCStream(schema);
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        var packet = Enumerable.Repeat((byte)171, 22).ToArray();
        src.TrySet(0, true);
        Require(!stream.TryEncode(src, packet, out _), "missing compact value");
        src.TrySet(1, int.MinValue);
        Require(!stream.TryEncode(src, packet, 2, 16, out _) && packet.All(x => x == 171), "compact short budget");
        Require(stream.TryEncode(src, packet, 2, 17, out int n) && n == 17 &&
            packet[1] == 171 && packet[19] == 171, "compact bounds");
        Require(stream.TryDecode(packet, 2, n, dst) && dst.TryGet(0, out bool on) && on &&
            dst.TryGet(1, out int value) && value == int.MinValue, "compact round trip");
        var other = ANDCSchema.Compact(DecoderTarget.Cpu, 0,
            new ANDCField("visible", FieldType.Bool), new ANDCField("cue", FieldType.Int32));
        Require(!new ANDCStream(other).TryDecode(packet, 2, n, new ANDCFrame(other)), "compact schema mismatch");
        for (int i = 0; i < n; i++)
        {
            Require(!stream.TryDecode(packet, 2, i, dst), "compact truncated");
            packet[i + 2] ^= 128;
            Require(!stream.TryDecode(packet, 2, n, dst), "compact damage");
            packet[i + 2] ^= 128;
        }
        Require(dst.TryGet(1, out value) && value == int.MinValue, "compact atomic decode");
        var metrics = new ANDCAnalyzer(schema);
        Require(metrics.Measure(src) && metrics.PacketBytes == 17 && metrics[1].Violations == 0, "compact metrics");
        Debug.Log("ANDC DATA compact PASS");
    }

    public static void CompactFloats(ANDCVectorModel model)
    {
        var schema = ANDCSchema.Compact(DecoderTarget.Cpu, 0,
            new ANDCField("lights", FieldType.Float32Array, 128) { policy = CompressionPolicy.FixedBudget, model = model });
        var codec = new ANDCStream(schema);
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        var raw = new float[128];
        var packet = new byte[schema.MaxPacketSize + 3];
        Require(src.TrySetArray<float>(0, raw.AsSpan(0, 127)) && !codec.TryEncode(src, packet, out _), "short tensor");
        for (int i = 0; i < raw.Length; i++) raw[i] = 0.5f + 0.25f * Mathf.Sin(i * Mathf.PI / 64);
        Require(src.TrySetArray(0, raw) && codec.TryEncode(src, packet, 3, schema.MaxPacketSize, out int length) &&
            codec.TryDecode(packet, 3, length, dst) && dst.Bytes(0).Length == 512, "compact tensor");
        raw[0] = float.NaN;
        Require(src.TrySetArray(0, raw) && !codec.TryEncode(src, packet, out _), "non-finite tensor");
        var bounded = ANDCSchema.BoundedCompact(DecoderTarget.Gpu,
            new ANDCField("lights", FieldType.Float32Array, 128) { policy = CompressionPolicy.ErrorBounded,
                metric = ErrorMetric.Relative, tolerance = .01f, absoluteFloor = .0001f, model = model });
        var test = new ANDCAnalyzer(bounded);
        var input = new ANDCFrame(bounded);
        for (int i = 0; i < 128; i++)
        {
            raw[i] = i % 3 == 0 ? 0 : i / 32f;
            Require(input.TrySetArray(0, raw) && test.Measure(input) && test[0].Violations == 0, "bounded tensor");
        }
        Debug.Log("ANDC DATA compact tensor PASS");
    }

    private static void Exact(DecoderTarget target)
    {
        var schema = new ANDCSchema(target, Enumerable.Range(1, 15)
            .Select(i => new ANDCField("k" + i, (FieldType)i, 128)).ToArray());
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        var stream = new ANDCStream(schema);
        var input = new byte[schema.MaxPacketSize + 5];
        var v = new Vector3(0.001f, -5, 22);
        const string text = "a\0\uD83D\uDC41\uFE0F\uD55C\u65E5";
        string[] texts = { "", text, "!", text };
        Require(src.TrySet(0, true) && src.TrySet(1, int.MinValue) &&
            src.TrySet(2, BitConverter.Int32BitsToSingle(0x7fc00555)) &&
            src.TrySet(3, new Vector2(-0f, float.PositiveInfinity)) &&
            src.TrySet(4, v) && src.TrySet(5, Quaternion.identity) && src.TrySetString(6, text) &&
            src.TrySetArray(7, new byte[] { 255, 0, 123 }) && src.TrySetArray(8, new[] { true, false, true }) &&
            src.TrySetArray(9, new[] { int.MinValue, int.MaxValue, -1 }) &&
            src.TrySetArray(10, new[] { 0f, -0f, float.NegativeInfinity, float.NaN }) &&
            src.TrySetArray(11, new[] { Vector2.up }) && src.TrySetArray(12, new[] { v, v }) &&
            src.TrySetArray(13, new[] { Quaternion.identity, Quaternion.Euler(1, 2, 3) }) &&
            src.TrySetStrings(14, texts), "write all types");
        Require(!src.TrySetBytes(6, new byte[] { 0xed, 0xa0, 0x80 }) &&
            !src.TrySetStrings(14, new[] { new string('a', 127) }) &&
            !src.TrySetArray(8, new int[1]) && !src.TrySet(1, 1f), "reject invalid data");
        Require(stream.TryEncode(src, input, 5, schema.MaxPacketSize, out int n), "encode all types");
        Require(stream.TryDecode(input, 5, n, dst), "decode all types");
        for (int i = 0; i < 15; i++) Require(src.Bytes(i).SequenceEqual(dst.Bytes(i)), "exact " + i);
        Require(dst.GetString(6) == text && dst.GetStrings(14).SequenceEqual(texts) &&
            dst.TryGet(4, out Vector3 vector) && vector == v &&
            dst.TryGetArray<bool>(8, out var values) && values[2], "typed reads");
        dst.TrySet(1, 17);
        for (int i = 5; i < 5 + n; i++)
        {
            input[i] ^= 1;
            Require(!stream.TryDecode(input, 5, n, dst), "checksum");
            input[i] ^= 1;
        }
        Require(dst.TryGet(1, out int sentinel) && sentinel == 17, "atomic rejection");
        src.Clear();
        Require(src.TrySetString(6, "") && src.TrySetArray(7, Array.Empty<byte>()), "empty");
        Require(stream.TryEncode(src, input, out n) && stream.TryDecode(input, n, dst)
            && !dst.Has(1) && dst.Has(7) && dst.GetString(6) == "" && !dst.Has(14), "missing vs empty");
        var mismatch = new ANDCSchema(new ANDCField("other", FieldType.Bool));
        Require(!new ANDCStream(mismatch).TryDecode(input, n, new ANDCFrame(mismatch)), "schema mismatch");
    }

    public static ANDCSchema MotionSchema(DecoderTarget target)
    {
        return new ANDCSchema(target,
            new ANDCField("flag", FieldType.Bool),
            new ANDCField("value", FieldType.Float32) { policy = CompressionPolicy.ErrorBounded, tolerance = 0.001f },
            new ANDCField("position", FieldType.Vector3) { policy = CompressionPolicy.ErrorBounded,
                minimum = -10, maximum = 10, tolerance = 0.001f },
            new ANDCField("rotations", FieldType.QuaternionArray, 52)
                { policy = CompressionPolicy.ErrorBounded, tolerance = 0.5f },
            new ANDCField("face", FieldType.Float32Array, 52)
                { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f });
    }

    private static void Quantized(DecoderTarget target)
    {
        var schema = MotionSchema(target);
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        var stream = new ANDCStream(schema);
        var packet = new byte[schema.MaxPacketSize];
        var rotations = new Quaternion[52];
        var values = new float[52];
        int size = 0;
        for (int k = 0; k < 150; k++)
        {
            for (int j = 0; j < 52; j++)
            {
                rotations[j] = Quaternion.Euler(k * 9 + j * 8, j * 4, j * 72 - k);
                values[j] = Mathf.Abs(Mathf.Sin(j + k * 0.03f));
            }
            var position = new Vector3(0.0004f, -10, 9.991f);
            src.TrySet(0, true);
            src.TrySet(1, 0.3f);
            src.TrySet(2, position);
            src.TrySetArray(3, rotations);
            src.TrySetArray(4, values);
            Require(stream.TryEncode(src, packet, out size) && stream.TryDecode(packet, size, dst), "quantized");
            Require(dst.TryGet(2, out Vector3 p) && (p - position).magnitude < 0.001733f, "position error");
            Require(dst.TryGetArray<Quaternion>(3, out var q), "read rotation");
            Require(dst.TryGetArray<float>(4, out var w), "read face");
            for (int j = 0; j < 52; j++)
            {
                Require(Quaternion.Angle(q[j], rotations[j]) < 0.5f, "rotation error");
                Require(Math.Abs(w[j] - values[j]) <= 0.002f, "value error");
            }
        }
        Require(size < 380, "motion savings");
        Benchmark(target + "-motion", stream, src, dst, packet, 1057);
        src.TrySet(1, float.NaN);
        values[4] = 8.5f;
        src.TrySetArray(4, values);
        Require(stream.TryEncode(src, packet, out size) && stream.TryDecode(packet, size, dst)
            && src.Bytes(1).SequenceEqual(dst.Bytes(1)) && src.Bytes(4).SequenceEqual(dst.Bytes(4)), "raw fallback");
    }

    private static void Budgets()
    {
        var schema = new ANDCSchema(new ANDCField("a", FieldType.Float32Array, 256)
            { policy = CompressionPolicy.FixedBudget, bits = 18 });
        var stream = new ANDCStream(schema);
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        src.TrySetArray(0, Enumerable.Range(0, 256).Select(i => i / 255f).ToArray());
        var packet = new byte[schema.MaxPacketSize];
        for (int width = 2; width <= 18; width++)
        {
            int budget = 25 + width * 32;
            Require(stream.TryEncode(src, packet, 0, budget, out int size) && size == budget &&
                stream.TryDecode(packet, size, dst), "budget " + width);
        }
        var copy = (byte[])packet.Clone();
        Require(!stream.TryEncode(src, packet, 0, 88, out int failed) && failed == 0 &&
            packet.SequenceEqual(copy), "atomic overflow");
        schema = new ANDCSchema(new ANDCField("text", FieldType.UTF8String, 128),
            new ANDCField("optional", FieldType.Int32Array, 16),
            new ANDCField("rot", FieldType.QuaternionArray, 64) { policy = CompressionPolicy.FixedBudget, bits = 18 },
            new ANDCField("value", FieldType.Float32) { policy = CompressionPolicy.FixedBudget, bits = 15 },
            new ANDCField("constant", FieldType.Float32Array, 128) { policy = CompressionPolicy.FixedBudget, bits = 16 });
        src = new ANDCFrame(schema);
        dst = new ANDCFrame(schema);
        stream = new ANDCStream(schema);
        packet = new byte[schema.MaxPacketSize];
        src.TrySetString(0, "Hello");
        src.TrySetArray(2, Enumerable.Range(0, 64).Select(i => Quaternion.Euler(i * 5, i * 4, -i * 2)).ToArray());
        src.TrySet(3, 0.23f);
        src.TrySetArray(4, new float[128]);
        int successes = 0;
        for (int budget = 70; budget < 540; budget++)
        {
            if (!stream.TryEncode(src, packet, 0, budget, out int used))
            {
                Require(successes == 0, "budget search regression");
                continue;
            }
            Require(used <= budget && stream.TryDecode(packet, used, dst) && dst.GetString(0) == "Hello" &&
                !dst.Has(1) && dst.Bytes(4).SequenceEqual(src.Bytes(4)) && dst.TryGet(3, out float v) &&
                Math.Abs(v - 0.23f) <= 0.17f && dst.Bytes(2).Length == 1024, "mixed budget");
            successes++;
        }
        Require(successes > 300, "mixed budget success count");
    }

    private static void Controls()
    {
        var fields = new ANDCField[48];
        for (int i = 0; i < 32; i++) fields[i] = new ANDCField("switch" + i, FieldType.Bool);
        for (int i = 32; i < 48; i++) fields[i] = new ANDCField("level" + i, FieldType.Float32)
            { policy = CompressionPolicy.ErrorBounded, tolerance = 0.001f };
        var schema = new ANDCSchema(fields);
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        for (int i = 0; i < 32; i++) src.TrySet(i, i % 2 == 0);
        for (int i = 32; i < 48; i++) src.TrySet(i, (i - 32) / 15f);
        var stream = new ANDCStream(schema);
        var packet = new byte[schema.MaxPacketSize];
        Require(stream.TryEncode(src, packet, out int n) && n == 42 && stream.TryDecode(packet, n, dst), "48 controls");
        for (int i = 0; i < 32; i++) Require(dst.TryGet(i, out bool b) && b == (i % 2 == 0), "boolean");
        for (int i = 32; i < 48; i++)
            Require(dst.TryGet(i, out float f) && Math.Abs(f - (i - 32) / 15f) <= 0.001f, "float");
        Benchmark("controls", stream, src, dst, packet, 96);
    }

    private static void RandomPackets(DecoderTarget target)
    {
        var random = new Random(173);
        var schema = new ANDCSchema(target, new ANDCField("data", FieldType.RawBytes, 4096),
            new ANDCField("int", FieldType.Int32Array, 1024));
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        var codec = new ANDCStream(schema);
        var packet = new byte[schema.MaxPacketSize];
        var input = new byte[4096];
        var ints = new int[1024];
        int modes = 0;
        for (int k = 0; k < 800; k++)
        {
            int length = random.Next(0, input.Length + 1);
            int count = random.Next(0, ints.Length + 1);
            random.NextBytes(input);
            for (int j = 0; j < length; j++)
                input[j] = (k % 6) switch
                {
                    0 => input[j],
                    1 => 0,
                    2 => (byte)(input[j] & 3),
                    3 => (byte)(j % 137),
                    4 => (byte)(j % 113 == 0 ? 1 : 0),
                    _ => (byte)(j / 48)
                };
            for (int j = 0; j < count; j++)
                ints[j] = (k % 4) switch
                {
                    0 => random.Next(-300, 301),
                    1 => j * 13001,
                    2 => j % 2 == 0 ? int.MinValue : int.MaxValue,
                    _ => random.Next(int.MinValue, int.MaxValue)
                };
            Require(src.TrySetBytes(0, input.AsSpan(0, length)) &&
                src.TrySetArray<int>(1, ints.AsSpan(0, count)), "seed");
            Require(codec.TryEncode(src, packet, out int n), "random encode");
            int second = BitConverter.ToUInt16(packet, 16);
            modes |= 1 << packet[20] | 1 << packet[second];
            Require(codec.TryDecode(packet, n, dst) && src.Bytes(0).SequenceEqual(dst.Bytes(0)) &&
                src.Bytes(1).SequenceEqual(dst.Bytes(1)), "lossless round trip " + k);
#if UNITY_EDITOR
            if (target == DecoderTarget.Cpu && k == 3 && packet[20] == (byte)BlockMode.Lz4)
            {
                File.WriteAllBytes("Results/reference.raw", input.Take(length).ToArray());
                File.WriteAllBytes("Results/reference.lz4", packet.Skip(23).Take(second - 23).ToArray());
            }
#endif
            int at = random.Next(16, n - 4);
            packet[at] ^= (byte)random.Next(1, 256);
            uint crc = uint.MaxValue;
            for (int i = 0; i < n - 4; i++)
            {
                crc ^= packet[i];
                for (int j = 0; j < 8; j++) crc = (crc & 1) == 0 ? crc >> 1 : crc >> 1 ^ 0xedb88320;
            }
            for (int j = 0; j < 4; j++) packet[n - 4 + j] = (byte)(~crc >> (8 * j));
            if (!codec.TryDecode(packet, n, dst))
                Require(src.Bytes(0).SequenceEqual(dst.Bytes(0)) && src.Bytes(1).SequenceEqual(dst.Bytes(1)), "atomic failure");
        }
        Debug.Log("ANDC DATA modes=" + modes.ToString("X") + " target=" + target);
        Require(modes == (target == DecoderTarget.Cpu ? 0x1fb : target == DecoderTarget.Gpu ? 0x3b : 0x1b),
            "block mode coverage");
    }

    private static void Benchmark(string name, ANDCStream codec, ANDCFrame src, ANDCFrame dst, byte[] packet, int raw)
    {
        const int runs = 2000;
        int size = 0;
        for (int i = 0; i < 100; i++)
            Require(codec.TryEncode(src, packet, out size) && codec.TryDecode(packet, size, dst), "warm up");
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < runs; i++) Require(codec.TryEncode(src, packet, out size), "encode");
        long mid = Stopwatch.GetTimestamp();
        for (int i = 0; i < runs; i++) Require(codec.TryDecode(packet, size, dst), "decode");
        long stop = Stopwatch.GetTimestamp();
        long gc = GC.GetAllocatedBytesForCurrentThread() - before;
        double us = 1e6 / (runs * (double)Stopwatch.Frequency);
        Debug.Log($"ANDC BENCH {name} bytes={size}/{raw} encodeUs={(mid-start)*us:F3} decodeUs={(stop-mid)*us:F3} gc={gc}");
        Require(gc == 0, "codec allocation");
    }
}
