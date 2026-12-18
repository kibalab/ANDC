using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using K13A.ANDC;
using Vector = System.Numerics.Vector<float>;
using Debug = UnityEngine.Debug;

internal static class KernelProbe
{
    public static void Run(string root)
    {
        using var file = new BinaryReader(File.OpenRead(Path.Combine(root, "../Assets/Generated/Linear128.andc")));
        if (file.ReadUInt32() != 0x32444e41) throw new InvalidDataException();
        int n = file.ReadInt32(), k = file.ReadInt32();
        file.BaseStream.Position += n + 1 + k / 4 + n * 16;
        Bench(file, k, 3 * n, 3 * n);
        Bench(file, 3 * n, k, 2 * k);
    }

    private static void Bench(BinaryReader file, int rows, int cols, int stored)
    {
        var weights = new float[(stored + 1) * rows];
        for (int i = 0; i < weights.Length; i++) weights[i] = file.ReadSingle();
        var layer = typeof(ANDCStream).Assembly.GetType("K13A.ANDC.DenseLayer");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var instance = Activator.CreateInstance(layer, flags, null, new object[] { weights, rows, cols }, null);
        var dense = (Action<float[], float[]>)layer.GetMethod("Run", flags)
            .CreateDelegate(typeof(Action<float[], float[]>), instance);
        var input = new float[cols];
        var output = new float[rows];
        var reference = new float[rows];
        var quantized = new sbyte[cols * rows];
        var scales = new float[rows];
        var x = new sbyte[cols];
        for (int i = 0; i < cols; i++) input[i] = (float)Math.Sin(i * .05);
        dense(input, reference);
        for (int r = 0; r < rows; r++)
        {
            int p = r * (stored + 1) + 1;
            float peak = 0;
            for (int c = 0; c < cols; c++) peak = Math.Max(peak, Math.Abs(weights[p + c]));
            scales[r] = peak == 0 ? 1 : peak / 127;
            for (int c = 0; c < cols; c++)
                quantized[r * cols + c] = (sbyte)Math.Round(weights[p + c] / scales[r]);
        }
        void Simd()
        {
            for (int r = 0; r < rows; r++)
            {
                int p = r * (stored + 1);
                var acc = Vector.Zero;
                int c = 0;
                for (; c <= cols - Vector.Count; c += Vector.Count)
                    acc += new Vector(weights, p + 1 + c) * new Vector(input, c);
                float sum = weights[p] + System.Numerics.Vector.Dot(acc, Vector.One);
                for (; c < cols; c++) sum += input[c] * weights[p + 1 + c];
                output[r] = sum;
            }
        }
        void Int8()
        {
            float peak = 0;
            for (int c = 0; c < cols; c++) peak = Math.Max(peak, Math.Abs(input[c]));
            float step = peak / 127;
            for (int c = 0; c < cols; c++) x[c] = (sbyte)Math.Round(input[c] / step);
            for (int r = 0; r < rows; r++)
            {
                int sum = 0;
                for (int c = 0; c < cols; c++) sum += quantized[r * cols + c] * x[c];
                output[r] = weights[r * (stored + 1)] + sum * step * scales[r];
            }
        }
        void Time(string name, Action op)
        {
            var samples = new long[2048];
            for (int i = -64; i < samples.Length; i++)
            {
                long a = Stopwatch.GetTimestamp();
                op();
                if (i >= 0) samples[i] = Stopwatch.GetTimestamp() - a;
            }
            Array.Sort(samples);
            float peak = 0;
            for (int i = 0; i < rows; i++) peak = Math.Max(peak, Math.Abs(reference[i] - output[i]));
            Debug.Log($"ANDC KERNEL {rows}x{cols} {name} us={samples[1024] * 1e6 / Stopwatch.Frequency:F2} delta={peak:E3}");
        }
        Time("packed", () => dense(input, output));
        Time("vector-" + System.Numerics.Vector.IsHardwareAccelerated, Simd);
        Time("int8", Int8);
    }
}
