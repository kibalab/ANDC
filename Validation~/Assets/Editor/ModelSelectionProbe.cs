using System;
using System.Linq;
using K13A.ANDC;
using UnityEditor;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public static class ModelSelectionProbe
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    private static ANDCModel[] LoadModels()
    {
        var models = new[] { "Linear128", "Extended128", "Calibrated128" }.Select(name =>
            AssetDatabase.LoadAssetAtPath<ANDCModel>("Assets/Generated/" + name + ".andc")).ToArray();
        foreach (var model in models.Skip(1))
        {
            Check(model.JointCount == models[0].JointCount, "joint count");
            for (int i = 0; i < model.JointCount; i++)
                Check(models[0].Joint(i) == model.Joint(i), "joint order");
        }
        return models;
    }

    public static void ExportGpu()
    {
        var models = LoadModels();
        var poses = PoseBench.Read("Results", "challenge", models[0]);
        var group = ANDCSchema.BoundedPose(models[0].VectorModel)
            .WithAlternatives(models[1].VectorModel, models[2].VectorModel);
        CostProbe.Measure(models[0], poses, "Results", "Single");
        CostProbe.Measure(models[0], poses, "Results", "Selected", group);
    }

    public static void Run()
    {
        var models = LoadModels();
        var primary = ANDCSchema.BoundedPose(models[0].VectorModel);
        var group = primary.WithAlternatives(models[1].VectorModel, models[2].VectorModel);
        var reversed = group.Candidate(2).WithAlternatives(models[1].VectorModel, models[0].VectorModel);
        bool duplicate = false;
        try { primary.WithAlternatives(models[0].VectorModel); }
        catch (ArgumentException) { duplicate = true; }
        Check(duplicate, "duplicate predictor");
        string[] splits = System.IO.File.Exists("Results/generalization.andcposes")
            ? new[] { "challenge", "blind", "generalization" } : new[] { "challenge", "blind" };
        using var gpu = new NeuralProbe(Shader.Find("ANDC/Read Field"), models[0].VectorModel, 0, true, reversed);
        foreach (string split in splits)
        {
            var poses = PoseBench.Read("Results", split, models[0]);
            Measure(group, reversed, gpu, split, poses, 1);
            Measure(group, reversed, gpu, split, poses, 30);
            Constrained(group, reversed, split, poses);
        }
    }

    private static void Constrained(ANDCSchema group, ANDCSchema reversed, string split, Quaternion[] poses)
    {
        const int budget = 160;
        int count = group[2].capacity;
        var frame = new ANDCFrame(group);
        var single = new ANDCFrame(group.Candidate(0));
        var output = new ANDCFrame(reversed);
        var sender = new ANDCStream(group) { SelectionInterval = 30 };
        var baseline = new ANDCStream(single.Schema);
        var receiver = new ANDCStream(reversed);
        var packet = new byte[budget + 2];
        int accepted = 0, first = 0, peak = 0;
        long total = 0, ticks = 0;
        for (int i = 0; i < poses.Length; i += count)
        {
            var pose = poses.AsSpan(i, count);
            Set(frame, pose);
            Set(single, pose);
            Array.Fill(packet, (byte)0xa5);
            bool fits = baseline.TryEncode(single, packet, 1, budget, out _);
            if (fits) first++;
            long start = Stopwatch.GetTimestamp();
            bool ok = sender.TryEncode(frame, packet, 1, budget, out int size);
            ticks += Stopwatch.GetTimestamp() - start;
            Check(packet[0] == 0xa5 && packet[budget + 1] == 0xa5 && size <= budget && (ok || !fits), "cap");
            if (!ok) continue;
            Check(receiver.TryDecode(packet, 1, size, output), "offset");
            Check(output.TryGetArray<Quaternion>(2, out var q), "limited pose");
            for (int j = 0; j < count; j++) Check(Angle(pose[j], q[j]) <= .25f, "limited angle");
            total += size;
            peak = Math.Max(peak, size);
            accepted++;
        }
        int frames = poses.Length / count;
        Debug.Log($"ANDC cap {split} 160 B frames={frames} accepted={first}->{accepted} " +
            $"meanB={total/(double)accepted:F2} peakB={peak} txUs={ticks*1e6/Stopwatch.Frequency/frames:F2}");
    }

    private static void Set(ANDCFrame frame, ReadOnlySpan<Quaternion> pose) =>
        Check(frame.TrySet(0, Vector3.up) && frame.TrySet(1, Quaternion.identity) &&
            frame.TrySetArray(2, pose), "pose input");

    private static void Measure(ANDCSchema group, ANDCSchema reversed, NeuralProbe gpu, string split, Quaternion[] poses, int interval)
    {
        int joints = group[2].capacity;
        int frames = poses.Length / joints;
        var input = new ANDCFrame(group);
        var output = new ANDCFrame(reversed);
        var sender = new ANDCStream(group) { SelectionInterval = interval };
        var receiver = new ANDCStream(reversed);
        var packet = new byte[group.MaxPacketSize + 1];
        var reference = new byte[group.MaxPacketSize];
        var singles = Enumerable.Range(0, group.CandidateCount).Select(i => new ANDCStream(group.Candidate(i))).ToArray();
        var inputs = Enumerable.Range(0, group.CandidateCount).Select(i => new ANDCFrame(group.Candidate(i))).ToArray();
        var counts = new int[singles.Length];
        long total = 0, baseline = 0, ticks = 0, singleTicks = 0;
        int peak = 0, oldPeak = 0;
        float worst = 0;
        for (int i = -64; i < frames; i++)
        {
            var pose = poses.AsSpan(Math.Max(0, i) * joints, joints);
            Set(input, pose);
            int best = int.MaxValue, index = -1, first = 0;
            long single = 0;
            for (int j = 0; j < singles.Length; j++)
            {
                Set(inputs[j], pose);
                long t = Stopwatch.GetTimestamp();
                Check(singles[j].TryEncode(inputs[j], reference, out int size), "reference");
                if (j == 0)
                {
                    single = Stopwatch.GetTimestamp() - t;
                    first = size;
                }
                if (size >= best) continue;
                best = size;
                index = j;
            }
            long initial = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            Check(sender.TryEncode(input, packet, 0, group.MaxPacketSize, out int written), "selection");
            long elapsed = Stopwatch.GetTimestamp() - start;
            if ((i + 64) % interval == 0) Check(written == best && sender.LastCandidate == index, "minimum");
            index = sender.LastCandidate;
            Check(written >= best && packet[written] == 0, "size");
            Check(receiver.TryDecode(packet, written, output) && receiver.LastCandidate == singles.Length - 1 - index, "route");
            Check(output.TryGetArray<Quaternion>(2, out var decoded), "read");
            if (i < 0) { Array.Clear(packet, 0, packet.Length); continue; }
            Check(initial == GC.GetAllocatedBytesForCurrentThread(), "allocation");
            ticks += elapsed;
            singleTicks += single;
            total += written;
            baseline += first;
            peak = Math.Max(peak, written);
            oldPeak = Math.Max(oldPeak, first);
            bool sample = counts[index]++ == 0 || i % 257 == 0;
            var pixels = sample ? gpu.ReadPose(packet, written) : null;
            for (int j = 0; j < joints; j++)
            {
                float angle = Angle(pose[j], decoded[j]);
                Check(angle <= .25f, "cpu error");
                worst = Mathf.Max(worst, angle);
                if (!sample) continue;
                var v = pixels[j];
                var q = new Quaternion(v.x, v.y, v.z, v.w);
                Check(Mathf.Abs(Quaternion.Dot(q, q) - 1) < .001f && Angle(pose[j], q) <= .25f, "gpu error");
            }
            if (sample)
            {
                packet[written - 1] ^= 1;
                Check(!receiver.TryDecode(packet, written, output) && output.Bytes(2).Length == joints * 16, "CRC");
                packet[0] ^= 1;
                BoundedProbe.Seal(packet, written);
                Check(!receiver.TryDecode(packet, written, output), "unknown schema");
                Check(!sender.TryEncode(input, packet, 1, group.MinPacketSize - 1, out int n) && n == 0, "budget");
            }
            Array.Clear(packet, 0, packet.Length);
        }
        double us = 1e6 / Stopwatch.Frequency / frames;
        Debug.Log($"ANDC selection {split} interval={interval} frames={frames} winners={string.Join("/", counts)} " +
            $"meanB={baseline/(double)frames:F2}->{total/(double)frames:F2} peakB={oldPeak}->{peak} " +
            $"txUs={singleTicks*us:F2}->{ticks*us:F2} angle={worst:F6}");
    }

    private static float Angle(Quaternion source, Quaternion value)
    {
        var d = Quaternion.Inverse(source) * value;
        return 2 * Mathf.Atan2(new Vector3(d.x, d.y, d.z).magnitude, Mathf.Abs(d.w)) * Mathf.Rad2Deg;
    }
}
