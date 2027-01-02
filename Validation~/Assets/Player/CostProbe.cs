using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using K13A.ANDC;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

public static class CostProbe
{
    private const int SampleCount = 2048;
    private const int Rows = 256;

    public static void Run(ANDCModel[] models, string results)
    {
        KernelProbe.Run(results);
        var linear = models.Single(m => m.name == "Linear128");
        foreach (string split in new[] { "train", "holdout", "challenge" }) Export(linear, split, results);
        using var file = new BinaryReader(File.OpenRead(Path.Combine(results, "holdout.andcposes")));
        if (file.ReadUInt32() != 0x50444e41) throw new InvalidDataException("Expected ANDP");
        byte[] ids = file.ReadBytes(file.ReadInt32());
        byte[] data = file.ReadBytes((int)(file.BaseStream.Length - file.BaseStream.Position));
        var source = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan());
        foreach (var model in models)
        {
            if (!model.VectorModel) continue;
            if (model.JointCount != ids.Length) throw new Exception("Model size mismatch");
            for (int i = 0; i < ids.Length; i++)
                if (ids[i] != (int)model.Joint(i)) throw new Exception("Bone order mismatch");
            Measure(model, source, results);
            if (model.name == "Linear128")
            {
                Measure(model, source, results, "Bounded");
                Measure(model, source, results, "Stress");
            }
        }
    }

    private static void Export(ANDCModel model, string split, string results)
    {
        var poses = PoseBench.Read(results, split, model);
        var schema = ANDCSchema.BoundedPose(model.VectorModel);
        var tx = new ANDCStream(schema);
        var frame = new ANDCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        using var file = new BinaryWriter(File.Create(Path.Combine(results, split + ".packets")));
        frame.TrySet(0, Vector3.zero);
        frame.TrySet(1, Quaternion.identity);
        for (int p = 0; p < poses.Length; p += model.JointCount)
        {
            if (!frame.TrySetArray<Quaternion>(2, poses.AsSpan(p, model.JointCount)) ||
                !tx.TryEncode(frame, packet, out int size)) throw new Exception("Packet export");
            file.Write((ushort)size);
            file.Write(packet, 0, size);
        }
    }

    public static void Measure(ANDCModel model, ReadOnlySpan<Quaternion> poses, string results, string variant = "",
        ANDCSchema selection = null)
    {
        var schema = selection ?? (variant.Length == 0 ? ANDCSchema.CompactPose(model.VectorModel, model.MaxCorrections)
            : ANDCSchema.BoundedPose(model.VectorModel));
        var codec = new ANDCStream(schema);
        var legacy = new ANDCCodec(model);
        var frame = new ANDCFrame(schema);
        var read = new ANDCFrame(schema);
        var baseline = new byte[model.PacketSize];
        var bytes = new byte[(schema.MaxPacketSize + 3) & ~3];
        var input = new Quaternion[model.JointCount];
        var output = new Quaternion[input.Length];
        var timings = new long[4][];
        for (int i = 0; i < 4; i++) timings[i] = new long[SampleCount];
        long gc = 0;
        using var writer = new BinaryWriter(File.Create(Path.Combine(results, variant + model.name + ".gpu")));
        Texture2D layout = ANDCShaderLayout.Create(schema);
        var request = AsyncGPUReadback.Request(layout, 0);
        request.WaitForCompletion();
        if (request.hasError) throw new Exception("Schema readback");
        writer.Write(layout.width);
        writer.Write(layout.height);
        writer.Write(model.JointCount);
        writer.Write(Rows);
        writer.Write(bytes.Length);
        writer.Write(request.GetData<byte>().ToArray());
        if (Application.isPlaying) UnityEngine.Object.Destroy(layout);
        else UnityEngine.Object.DestroyImmediate(layout);
        for (int i = -64; i < SampleCount; i++)
        {
            int index = Math.Max(0, i) * (poses.Length / input.Length) / SampleCount;
            poses.Slice(index * input.Length, input.Length).CopyTo(input);
            if (variant == "Stress")
            {
                int row = Math.Max(0, i) / (SampleCount / Rows);
                codec.Search = (PoseSearch)(row % 4);
                if (row % 7 == 0) input[row % input.Length] *= Quaternion.Euler(0, 60, 0);
                else if (row % 5 == 0) input[4] *= Quaternion.Euler(0, 4, 0);
            }
            var pos = new Vector3(2.5f, 1.125f, i / 32f);
            var root = Quaternion.Euler(0, i, 15);
            long initial = GC.GetAllocatedBytesForCurrentThread();
            long a = Stopwatch.GetTimestamp();
            if (!legacy.TryEncode(pos, root, input, baseline, out int size)) throw new Exception("Legacy encode");
            long b = Stopwatch.GetTimestamp();
            if (!legacy.TryDecode(baseline, size, output, out Vector3 p, out Quaternion q)) throw new Exception("Legacy decode");
            long c = Stopwatch.GetTimestamp();
            if (!frame.TrySet(0, pos) || !frame.TrySet(1, root) || !frame.TrySetArray(2, input) ||
                !codec.TryEncode(frame, bytes, out size)) throw new Exception("Compact encode");
            long d = Stopwatch.GetTimestamp();
            if (!codec.TryDecode(bytes, size, read) || !read.TryGet(0, out p) || !read.TryGet(1, out q) ||
                !read.TryGetArray<Quaternion>(2, out var joints)) throw new Exception("Compact decode");
            joints.CopyTo(output);
            long e = Stopwatch.GetTimestamp();
            if (i < 0) continue;
            gc += GC.GetAllocatedBytesForCurrentThread() - initial;
            timings[0][i] = b - a;
            timings[1][i] = c - b;
            timings[2][i] = d - c;
            timings[3][i] = e - d;
            if (i % (SampleCount / Rows) != 0) continue;
            writer.Write(size);
            writer.Write(bytes);
            writer.Write(MemoryMarshal.AsBytes(output.AsSpan()));
        }
        if (gc != 0) throw new Exception("Codec allocated " + gc);
        string result = "ANDC COST " + variant + model.name;
        foreach (long[] series in timings)
        {
            Array.Sort(series);
            double us = 1e6 / Stopwatch.Frequency;
            result += $" {series[SampleCount / 2] * us:F2}/{series[SampleCount * 95 / 100] * us:F2}";
        }
        Debug.Log(result + " us median/p95, gc=0");
    }
}
