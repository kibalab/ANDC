using System;
using System.Linq;
using K13A.ANDC;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public static class BoundedProbe
{
    private static void Check(bool value)
    {
        if (!value) throw new Exception("Bounded packet contract");
    }

    public static void Seal(byte[] packet, int n)
    {
        uint crc = uint.MaxValue;
        for (int i = 0; i < n - 4; i++)
        {
            crc ^= packet[i];
            for (int j = 0; j < 8; j++) crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320u;
        }
        BitConverter.GetBytes(~crc).CopyTo(packet, n - 4);
    }

    public static void Budget(ANDCModel[] models, Shader shader, string root)
    {
        foreach (string name in new[] { "Linear128", "Budget128" })
        {
            var model = models.SingleOrDefault(m => m.name == name);
            if (!model && name != "Linear128") continue;
            var schema = ANDCSchema.BoundedPose(model.VectorModel, .25f);
            var source = new ANDCFrame(schema);
            var destination = new ANDCFrame(schema);
            var rx = new ANDCStream(schema);
            var packet = new byte[schema.MaxPacketSize];
            Check(source.TrySet(0, Vector3.zero) && source.TrySet(1, Quaternion.identity));
            var samples = new[] { "holdout", "challenge", "blind" }.Select(s => PoseBench.Read(root, s, model)).ToArray();
            var poses = samples.SelectMany(split => split).ToArray();
            int joints = model.JointCount, frames = poses.Length / joints;
            var adaptive = new bool[frames];
            var fixedTx = new ANDCStream(schema);
            var scratch = new byte[packet.Length];
            PoseSearch[] profiles = { PoseSearch.Standard, PoseSearch.Compact, PoseSearch.Lean, PoseSearch.Fine };
            using var gpu = new NeuralProbe(shader, model.VectorModel, 0, true);
            foreach (var policy in new[] { PoseSearch.Standard, PoseSearch.Adaptive, PoseSearch.FitBudget })
            {
                var tx = new ANDCStream(schema) { Search = policy };
                var times = new long[frames];
                var packets = new byte[frames][];
                var accepted = new int[samples.Length];
                int total = 0, bytes = 0, full = 0, recovered = 0;
                long gc = 0;
                for (int i = -256; i < frames; i++)
                {
                    int index = i < 0 ? (-i * 101) % frames : i;
                    Check(source.TrySetArray<Quaternion>(2, poses.AsSpan(index * joints, joints)));
                    bool fits = false;
                    if (i >= 0 && policy == PoseSearch.Adaptive)
                    {
                        Check(tx.TryEncode(source, packet, out int n));
                        full += n;
                        fits = n <= 128;
                    }
                    if (i >= 0 && policy == PoseSearch.FitBudget)
                    {
                        foreach (var profile in profiles)
                        {
                            fixedTx.Search = profile;
                            if (!fixedTx.TryEncode(source, scratch, 0, 128, out _)) continue;
                            fits = true;
                            break;
                        }
                    }
                    Array.Fill(packet, (byte)177);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    bool ok = tx.TryEncode(source, packet, 0, 128, out int size);
                    long elapsed = Stopwatch.GetTimestamp() - start;
                    if (i < 0) continue;
                    times[i] = elapsed;
                    gc += GC.GetAllocatedBytesForCurrentThread() - before;
                    Check(!fits || ok);
                    if (policy != PoseSearch.Standard && ok && !fits) recovered++;
                    if (policy == PoseSearch.Adaptive) adaptive[i] = ok;
                    if (policy == PoseSearch.FitBudget) Check(ok || !adaptive[i]);
                    if (!ok)
                    {
                        Check(size == 0 && packet.All(b => b == 177));
                        continue;
                    }
                    Check(size > 0 && size <= 128);
                    packets[i] = packet.AsSpan(0, size).ToArray();
                    bytes += size;
                    total++;
                    accepted[i * joints < samples[0].Length ? 0 : i * joints < samples[0].Length + samples[1].Length ? 1 : 2]++;
                }
                Array.Sort(times);
                double us = 1e6 / Stopwatch.Frequency;
                Debug.Log($"ANDC BUDGET {name} {policy} frames={frames} accepted={total} sets={string.Join("/", accepted)} " +
                    $"bytes={bytes} full={full} recovered={recovered} gc={gc} meanUs={times.Average()*us:F2} p95Us={times[frames*95/100]*us:F2} p99Us={times[frames*99/100]*us:F2}");
                Check(gc == 0 && total > 0);
                float peak = 0, gpuPeak = 0;
                for (int i = frames - 1; i >= 0; i--)
                {
                    var p = packets[i];
                    if (p == null) continue;
                    Check(rx.TryDecode(p, p.Length, destination));
                    Check(destination.TryGetArray<Quaternion>(2, out var result));
                    var rendered = policy == PoseSearch.Standard ? null : gpu.ReadPose(p, p.Length);
                    for (int j = 0; j < joints; j++)
                    {
                        var original = poses[i * joints + j];
                        peak = Math.Max(peak, Angle(result[j], original));
                        if (rendered == null) continue;
                        Vector4 q = rendered[j];
                        gpuPeak = Math.Max(gpuPeak, Angle(new Quaternion(q.x, q.y, q.z, q.w), original));
                    }
                }
                Debug.Log($"ANDC BUDGET {name} {policy} peak={peak:F7} gpuPeak={gpuPeak:F7}");
            }
        }
    }

    private static float Angle(Quaternion value, Quaternion original)
    {
        Check(Math.Abs(Quaternion.Dot(value, value) - 1) < .0001f);
        var d = Quaternion.Inverse(value) * original;
        float angle = 2 * Mathf.Rad2Deg * Mathf.Atan2(new Vector3(d.x,d.y,d.z).magnitude, Mathf.Abs(d.w));
        Check(angle <= .25f);
        return angle;
    }

    public static void Limits(ANDCModel model, string root)
    {
        foreach (string split in new[] { "holdout", "challenge", "blind" })
        {
            var data = PoseBench.Read(root, split, model);
            int count = data.Length / model.JointCount;
            foreach (float tolerance in new[] { .25f, .10f })
            {
                var schema = ANDCSchema.BoundedPose(model.VectorModel, tolerance);
                var source = new ANDCFrame(schema);
                var destination = new ANDCFrame(schema);
                var tx = new ANDCStream(schema);
                var rx = new ANDCStream(schema);
                var packet = new byte[schema.MaxPacketSize];
                int sum = 0, fit = 0, adaptive = 0, largest = 0;
                float peak = 0;
                Check(source.TrySet(0, Vector3.zero) && source.TrySet(1, Quaternion.identity));
                for (int i = 0; i < count; i++)
                {
                    var pose = data.AsSpan(i * model.JointCount, model.JointCount);
                    Check(source.TrySetArray<Quaternion>(2, pose));
                    tx.Search = PoseSearch.Adaptive;
                    Check(tx.TryEncode(source, packet, out int n));
                    sum += n;
                    largest = Math.Max(largest, n);
                    if (n <= 128) adaptive++;
                    for (int pass = 0; pass < 2; pass++)
                    {
                        if (pass == 1)
                        {
                            tx.Search = PoseSearch.FitBudget;
                            if (!tx.TryEncode(source, packet, 0, 128, out n))
                            {
                                Check(n == 0);
                                continue;
                            }
                            Check(n <= 128);
                            fit++;
                        }
                        Check(rx.TryDecode(packet, n, destination));
                        Check(destination.TryGetArray<Quaternion>(2, out var result));
                        for (int j = 0; j < pose.Length; j++)
                        {
                            var d = Quaternion.Inverse(result[j]) * pose[j];
                            float angle = 2 * Mathf.Rad2Deg * Mathf.Atan2(new Vector3(d.x,d.y,d.z).magnitude, Mathf.Abs(d.w));
                            Check(angle <= tolerance);
                            peak = Mathf.Max(peak, angle);
                        }
                    }
                }
                Check(fit >= adaptive);
                Debug.Log($"ANDC HYBRID {split} tolerance={tolerance} frames={count} mean={sum/(double)count:F3} max={largest} peak={peak:F6} adaptive128={adaptive} fit128={fit}");
            }
        }
    }

    public static void Run(ANDCVectorModel model, Quaternion[] pose, NeuralProbe gpu = null)
    {
        var schema = ANDCSchema.BoundedPose(model);
        var writer = new ANDCStream(schema) { Search = PoseSearch.Standard };
        var reader = new ANDCStream(schema);
        var src = new ANDCFrame(schema);
        var dst = new ANDCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        Check(src.TrySet(0, Vector3.one) && src.TrySet(1, Quaternion.identity) && src.TrySetArray(2, pose));
        Check(writer.TryEncode(src, packet, out int n));
        Check(reader.TryDecode(packet, n, dst));
        var snapshot = dst.Bytes(2).ToArray();
        for (int length = 0; length < n; length++) Check(!reader.TryDecode(packet, length, dst));
        var v1 = ANDCSchema.CompactPose(model);
        Check(!new ANDCStream(v1).TryDecode(packet, n, new ANDCFrame(v1)));
        var shifted = new byte[n + 9];
        Check(writer.TryEncode(src, shifted, 9, n, out int size) && n == size);
        Check(reader.TryDecode(shifted, 9, n, dst));
        Array.Fill(shifted, (byte)23);
        Check(!writer.TryEncode(src, shifted, 9, n - 1, out size) && size == 0 && shifted.All(b => b == 23));
        writer.Search = PoseSearch.Smallest;
        Check(writer.TryEncode(src, shifted, out size) && size <= n);
        writer.Search = PoseSearch.FitBudget;
        Check(writer.TryEncode(src, shifted, 0, size, out int fit) && fit <= size);
        Check(reader.TryDecode(shifted, fit, dst));
        writer.Search = PoseSearch.Standard;
        Check(reader.TryDecode(packet, n, dst));
        packet[14] ^= 1;
        Check(!reader.TryDecode(packet, n, dst));
        packet[14] ^= 1;
        foreach (var flag in new byte[] { 255, 17, 24, 20 })
        {
            packet[8] = flag;
            Seal(packet, n);
            Check(!reader.TryDecode(packet, n, dst));
        }
        Check(dst.Bytes(2).SequenceEqual(snapshot));
        Check(writer.TryEncode(src, packet, out n));
        int prefix = 28 + model.LatentBytes - (packet[8] & 3);
        if (packet[8] >= 16) throw new Exception("Expected neural control");
        void Tail(int mode, bool valid, params byte[] bytes)
        {
            packet[8] = (byte)(mode | (packet[8] & 3));
            bytes.CopyTo(packet, prefix);
            int length = prefix + bytes.Length + 4;
            Seal(packet, length);
            Check(reader.TryDecode(packet, length, dst) == valid);
        }
        Tail(0, true, 0, 128, 128, 128);
        Tail(0, false, 0, 128, 128, 128, 0, 128, 128, 128);
        Tail(4, false, 2, 0, 1, 0);
        Tail(4, false, 63, 0);
        Tail(4, false, 192, 1);
        Tail(12, true, 1, 0, 0, 0, 0, 0, 0, 0, 0);
        Tail(12, false, 1, 0, 0, 0, 0, 0, 0, 0);
        Tail(12, false, 0, 0, 0, 0, 0, 0, 128, 0, 0);
        Tail(8, true, 1, 0, 0, 0, 0, 0, 0, 0, 2, 2, 2);
        Tail(8, false, 1, 0, 0, 0, 0, 0, 0, 0, 2, 2, 6);
        void VerifyPose(int length, Quaternion[] expected)
        {
            Check(reader.TryDecode(packet, length, dst));
            Check(dst.TryGetArray<Quaternion>(2, out var decoded));
            var pixels = gpu?.ReadPose(packet, length);
            for (int j = 0; j < decoded.Length; j++)
            {
                Angle(decoded[j], expected[j]);
                if (pixels == null) continue;
                var q = pixels[j];
                Angle(new Quaternion(q.x, q.y, q.z, q.w), expected[j]);
            }
        }
        var pair = new byte[] { 1, 0, 0, 0, 0, 0, 2, 3, 16, 128, 0, 4, 128, 0, 4, 32 };
        Tail(128, true, pair);
        Check(dst.TryGetArray<Quaternion>(2, out var joints));
        Angle(joints[0], Quaternion.identity);
        Angle(joints[49], new Quaternion(1, 0, 0, 0));
        VerifyPose(prefix + pair.Length + 4, joints.ToArray());
        Tail(128, true, pair.Concat(new byte[] { 1, 128, 128, 128 }).ToArray());
        Tail(136, true, pair.Concat(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 2, 2, 2 }).ToArray());
        snapshot = dst.Bytes(2).ToArray();
        Tail(132, false, pair);
        Tail(128, false, new byte[7]);
        Tail(128, false, pair.Concat(new byte[] { 49, 128, 128, 128 }).ToArray());
        Tail(136, false, pair.Concat(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 2, 2, 2 }).ToArray());
        for (int i = 0; i < pair.Length; i++) Tail(128, false, pair.Take(i).ToArray());
        pair[15] |= 128;
        Tail(128, false, pair);
        pair[15] &= 127;
        pair[6] = (byte)(1 << (pose.Length & 7));
        Tail(128, false, pair);
        Check(dst.Bytes(2).SequenceEqual(snapshot));
        var extreme = (Quaternion[])pose.Clone();
        bool mixed = false;
        for (int i = 0; i < extreme.Length; i++)
        {
            extreme[i] = pose[i] * Quaternion.Euler(80, 125, 40);
            Check(src.TrySetArray(2, extreme) && writer.TryEncode(src, packet, out n));
            if ((packet[8] & 128) != 0)
            {
                Check(n < 28 + (pose.Length * 35 + 7) / 8 + 4);
                VerifyPose(n, extreme);
                var buffer = new byte[n + 9];
                Check(writer.TryEncode(src, buffer, 9, n, out size) && n == size);
                Check(reader.TryDecode(buffer, 9, n, dst));
                Array.Fill(buffer, (byte)23);
                Check(!writer.TryEncode(src, buffer, 9, n - 1, out size) && size == 0 && buffer.All(b => b == 23));
                mixed = true;
                break;
            }
            extreme[i] = pose[i];
        }
        Check(mixed);
        var bad = (Quaternion[])pose.Clone();
        bad[0] = default;
        Check(src.TrySetArray(2, bad) && !writer.TryEncode(src, packet, out _));
        Check(src.TrySetArray(2, pose) && src.TrySet(0, new Vector3(float.NaN, 0, 0)));
        Check(!writer.TryEncode(src, packet, out _));
        var fixedField = new ANDCField("level", FieldType.Float32) { policy = CompressionPolicy.ErrorBounded };
        var raw = ANDCSchema.BoundedCompact(DecoderTarget.Cpu, fixedField, schema[2]);
        var codec = new ANDCStream(raw);
        var frame = new ANDCFrame(raw);
        Check(frame.TrySet(0, 5f) && frame.TrySetArray(1, pose));
        Check(codec.TryEncode(frame, packet, out size) && size == raw.MaxPacketSize && packet[8] == 24);
        Check(codec.TryDecode(packet, size, frame) && frame.TryGet(0, out float level) && level == 5f);
        Debug.Log("ANDC HYBRID bounded packet checks PASS");
    }
}
