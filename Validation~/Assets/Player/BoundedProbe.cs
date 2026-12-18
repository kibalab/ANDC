using System;
using System.Linq;
using K13A.TNMC;
using UnityEngine;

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

    public static void Run(TNMCVectorModel model, Quaternion[] pose)
    {
        var schema = TNMCSchema.BoundedPose(model);
        var writer = new TNMCStream(schema) { Search = PoseSearch.Standard };
        var reader = new TNMCStream(schema);
        var src = new TNMCFrame(schema);
        var dst = new TNMCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        Check(src.TrySet(0, Vector3.one) && src.TrySet(1, Quaternion.identity) && src.TrySetArray(2, pose));
        Check(writer.TryEncode(src, packet, out int n));
        Check(reader.TryDecode(packet, n, dst));
        var snapshot = dst.Bytes(2).ToArray();
        for (int length = 0; length < n; length++) Check(!reader.TryDecode(packet, length, dst));
        var v1 = TNMCSchema.CompactPose(model);
        Check(!new TNMCStream(v1).TryDecode(packet, n, new TNMCFrame(v1)));
        var shifted = new byte[n + 9];
        Check(writer.TryEncode(src, shifted, 9, n, out int size) && n == size);
        Check(reader.TryDecode(shifted, 9, n, dst));
        Array.Fill(shifted, (byte)23);
        Check(!writer.TryEncode(src, shifted, 9, n - 1, out size) && size == 0 && shifted.All(b => b == 23));
        writer.Search = PoseSearch.Smallest;
        Check(writer.TryEncode(src, shifted, out size) && size <= n);
        writer.Search = PoseSearch.FitBudget;
        Check(writer.TryEncode(src, shifted, 0, size, out int fit) && size == fit);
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
        var bad = (Quaternion[])pose.Clone();
        bad[0] = default;
        Check(src.TrySetArray(2, bad) && !writer.TryEncode(src, packet, out _));
        Check(src.TrySetArray(2, pose) && src.TrySet(0, new Vector3(float.NaN, 0, 0)));
        Check(!writer.TryEncode(src, packet, out _));
        var fixedField = new TNMCField("level", FieldType.Float32) { policy = CompressionPolicy.ErrorBounded };
        var raw = TNMCSchema.BoundedCompact(DecoderTarget.Cpu, fixedField, schema[2]);
        var codec = new TNMCStream(raw);
        var frame = new TNMCFrame(raw);
        Check(frame.TrySet(0, 5f) && frame.TrySetArray(1, pose));
        Check(codec.TryEncode(frame, packet, out size) && size == raw.MaxPacketSize && packet[8] == 24);
        Check(codec.TryDecode(packet, size, frame) && frame.TryGet(0, out float level) && level == 5f);
        Debug.Log("TNMC HYBRID bounded packet checks PASS");
    }
}
