using System;
using System.Linq;
using K13A.ANDC;
using K13A.TSMP;
using K13A.TSMP.ANDC;
using UnityEngine;

internal static class PortableProbe
{
    public static void Check()
    {
        var channel = new GameObject("Portable").AddComponent<TSMPNetworkANDC>();
        try
        {
            var crc = Crc32Runtime.EnsureTable(null);
            var rng = new System.Random(64);
            int frames = 0, invalid = 0;
            for (int cap = 2; cap <= 24; cap++)
            {
                var schema = new ANDCSchema(DecoderTarget.Portable,
                    new ANDCField("switch", FieldType.Bool),
                    new ANDCField("id", FieldType.Int32),
                    new ANDCField("rotation", FieldType.Quaternion) { policy = CompressionPolicy.FixedBudget, bits = cap },
                    new ANDCField("scale", FieldType.Vector3) { policy = CompressionPolicy.ErrorBounded },
                    new ANDCField("ints", FieldType.Int32Array, 64),
                    new ANDCField("blob", FieldType.RawBytes, 256),
                    new ANDCField("flags", FieldType.BoolArray, 64),
                    new ANDCField("pos", FieldType.Vector2Array, 40) { policy = CompressionPolicy.FixedBudget, bits = 24 },
                    new ANDCField("quats", FieldType.QuaternionArray, 32) { policy = CompressionPolicy.ErrorBounded, tolerance = 0.1f },
                    new ANDCField("text", FieldType.UTF8StringArray, 96));
                channel.portableLayout = PortableLayout.Bake(schema);
                var source = new ANDCFrame(schema);
                var result = new ANDCFrame(schema);
                var stream = new ANDCStream(schema);
                var native = new byte[schema.MaxPacketSize];
                var samples = Enumerable.Range(0, 40).Select(i => new Vector2(i / 40f, 1 - i / 40f)).ToArray();
                var q = Enumerable.Range(0, 32).Select(i => Quaternion.Euler(i * -12f, i * 69f, i * 32f)).ToArray();
                for (int k = 0; k < 64; k++)
                {
                    var raw = new byte[rng.Next(256)];
                    for (int i = 0; i < raw.Length; i++) raw[i] = (byte)rng.Next(k + 1);
                    source.TrySet(0, k % 2 == 0);
                    source.TrySet(1, -rng.Next());
                    source.TrySet(2, (k % 11 == 1) ? default(Quaternion) : q[k % q.Length]);
                    source.TrySet(3, k % 5 == 0 ? Vector3.left : new Vector3(0.32f, 0.23f, 0.09f));
                    source.TrySetArray(4, Enumerable.Range(0, 64).Select(i => rng.Next(-100, 40)).ToArray());
                    source.TrySetArray(5, raw);
                    source.TrySetArray(6, Enumerable.Range(0, k).Select(i => i % 5 == 0).ToArray());
                    source.TrySetArray(7, samples);
                    source.TrySetArray(8, q);
                    source.TrySetStrings(9, new[] { "hello", "\uD83D\uDC41", "", "world" });
                    if (k % 3 == 2) source.Remove(k % schema.Count);
                    if (!stream.TryEncode(source, native, out int size)) throw new Exception("Native encode");
                    var packet = native.Take(size).ToArray();
                    channel.incoming = packet;
                    channel.OnTSMPVariableReceived();
                    if (!stream.TryDecode(packet, size, result) || channel.receivedPackets != ++frames)
                        throw new Exception("Portable read failed");
                    channel.BeginPortable();
                    for (int i = 0; i < schema.Count; i++)
                    {
                        int n = channel.readLengths[i];
                        if (result.Has(i) != (n >= 0) || n >= 0 &&
                            !result.Bytes(i).SequenceEqual(channel.readData.AsSpan(channel.FieldOffset(i), n)))
                            throw new Exception("Native->Portable mismatch " + i);
                        if (!source.Has(i)) continue;
                        channel.writeLengths[i] = source.Bytes(i).Length;
                        source.Bytes(i).CopyTo(channel.writeData.AsSpan(channel.FieldOffset(i)));
                    }
                    channel.precisionCap = cap;
                    channel.PublishPortable();
                    if (!channel.publishSucceeded || !stream.TryDecode(channel.outgoing, channel.outgoing.Length, result))
                        throw new Exception("Portable write failed");
                    for (int i = 0; i < schema.Count; i++)
                        if (source.Has(i) != result.Has(i) || schema[i].policy == CompressionPolicy.Lossless &&
                            !result.Bytes(i).SequenceEqual(source.Bytes(i))) throw new Exception("Portable->Native mismatch");
                    if (source.Has(7))
                    {
                        if (!result.TryGetArray<Vector2>(7, out var decoded)) throw new Exception("Missing vectors");
                        for (int j = 0; j < samples.Length; j++)
                            if ((samples[j] - decoded[j]).magnitude > 0.71f / ((1 << cap) - 1) + 1e-6f)
                                throw new Exception("Budget vector error");
                    }
                    packet[rng.Next(14, size - 4)] ^= (byte)(1 << rng.Next(8));
                    Binary.WriteUInt32LE(packet, size - 4, Crc32Runtime.Compute(packet, 0, size - 4, crc));
                    var previous = channel.readData;
                    bool accepted = stream.TryDecode(packet, size, result);
                    channel.OnTSMPVariableReceived();
                    if (accepted) frames++;
                    else if (channel.readData != previous || channel.invalidPackets != ++invalid)
                        throw new Exception("Invalid packet applied");
                    if (channel.receivedPackets != frames) throw new Exception("Validator divergence");
                }
            }
            Debug.Log($"ANDC BRIDGE Portable roundtrips={23 * 64} resealed={23 * 64} rejected={invalid}");
        }
        finally { UnityEngine.Object.DestroyImmediate(channel.gameObject); }
    }
}
