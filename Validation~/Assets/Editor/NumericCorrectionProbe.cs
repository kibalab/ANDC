using System;
using System.IO;
using K13A.ANDC;
using UnityEditor;
using UnityEngine;

internal static class NumericCorrectionProbe
{
    internal static void Check(int count)
    {
        string path = AssetDatabase.GenerateUniqueAssetPath("Assets/ZeroPredictor.andc");
        try
        {
            using (var writer = new BinaryWriter(File.Open(path, FileMode.CreateNew)))
            {
                writer.Write(new[] { 'A', 'N', 'D', 'V' });
                writer.Write(count);
                writer.Write(4);
                writer.Write(0);
                writer.Write((byte)4);
                writer.Write(new byte[4 * (4 * (count + 1) + 9 * count)]);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(path);
            var settings = new SerializedObject(importer);
            settings.FindProperty("quantizeCorrections").boolValue = true;
            settings.ApplyModifiedPropertiesWithoutUndo();
            importer.SaveAndReimport();
            var model = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>(path);
            if (!model || !model.QuantizeCorrections) throw new Exception("Model import setting");
            Exercise(model, count);
            if (count == 128) SelectNumeric(model);
        }
        finally
        {
            AssetDatabase.DeleteAsset(path);
        }
    }

    private static void SelectNumeric(ANDCVectorModel zero)
    {
        var lights = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/Lights.andc");
        var primary = ANDCSchema.BoundedCompact(DecoderTarget.Gpu,
            new ANDCField("values", FieldType.Float32Array, 128)
            {
                model = lights, tolerance = .002f, policy = CompressionPolicy.ErrorBounded
            });
        var group = primary.WithAlternatives(zero);
        var sender = new ANDCStream(group) { QuantizeCorrections = true };
        var receiver = new ANDCStream(group);
        var frame = new ANDCFrame(group);
        var output = new ANDCFrame(group);
        var values = new float[128];
        values[48] = .6f;
        var packet = new byte[19];
        if (!frame.TrySetArray(0, values) || !sender.TryEncode(frame, packet, out int n) || n != 19 ||
            sender.LastCandidate != 1 || packet[8] != 28 || !receiver.TryDecode(packet, n, output) ||
            !output.TryGetArray<float>(0, out var result) || Mathf.Abs(result[48] - .6f) > .002f)
            throw new Exception("Smaller alternate did not fit below the primary minimum");
        using var gpu = new NeuralProbe(Shader.Find("ANDC/Read Field"), lights, -1, true, group);
        if (Mathf.Abs(gpu.ReadField(packet, n, 0)[48].x - .6f) > .002f)
            throw new Exception("Alternate numeric prediction on GPU");
        Debug.Log("ANDC numeric alternate with two-byte correction passed");
    }

    private static void Exercise(ANDCVectorModel model, int count)
    {
        var schema = ANDCSchema.BoundedCompact(DecoderTarget.Gpu,
            new ANDCField("values", FieldType.Float32Array, count)
            {
                model = model, tolerance = .002f, policy = CompressionPolicy.ErrorBounded
            });
        var stream = new ANDCStream(schema);
        var reader = new ANDCStream(schema) { QuantizeCorrections = false };
        using var gpu = new NeuralProbe(Shader.Find("ANDC/Read Field"), model, -1, true);
        var source = new ANDCFrame(schema);
        var output = new ANDCFrame(schema);
        var values = new float[count];
        values[0] = .25f;
        values[count - 1] = .75f;
        int start = 9 + model.LatentBytes;
        int record = count <= 256 ? 2 : 3;
        int budget = start + record * 2 + 4;
        var packet = new byte[schema.MaxPacketSize];
        if (!source.TrySetArray(0, values) || !stream.TryEncode(source, packet, 0, budget, out int size) ||
            size != budget || packet[8] != 28 || packet[start + record] != (byte)(count - 1) ||
            stream.TryEncode(source, packet, 0, budget - 1, out _) || !reader.TryDecode(packet, size, output))
            throw new Exception("Quantized correction boundary " + count);
        var pixels = gpu.ReadField(packet, size, 0);
        if (!output.TryGetArray<float>(0, out var actual)) throw new Exception("No values");
        for (int i = 0; i < count; i++)
            if (!(Mathf.Abs(actual[i] - values[i]) <= .002f && Mathf.Abs(pixels[i].x - values[i]) <= .002f))
                throw new Exception($"Correction mismatch count={count} index={i} gpu={pixels[i].x}");
        var duplicate = (byte[])packet.Clone();
        Array.Copy(duplicate, start, duplicate, start + record, record - 1);
        Reject(duplicate, size);
        var invalid = (byte[])packet.Clone();
        invalid[start] = 255;
        if (record == 3) invalid[start + 1] = 255;
        Reject(invalid, size);
        Reject((byte[])packet.Clone(), size - 1);
        values[0] = -1;
        if (!source.TrySetArray(0, values) || !stream.TryEncode(source, packet, out size) ||
            packet[8] != 0 || !reader.TryDecode(packet, size, output) ||
            !output.TryGetArray<float>(0, out var fallback) || fallback[0] != -1)
            throw new Exception("Out-of-range value was not preserved");
        Debug.Log($"ANDC numeric corrections passed count={count} record={record}");

        void Reject(byte[] damaged, int length)
        {
            uint crc = uint.MaxValue;
            for (int i = 0; i < length - 4; i++)
            {
                crc ^= damaged[i];
                for (int b = 0; b < 8; b++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            BitConverter.GetBytes(~crc).CopyTo(damaged, length - 4);
            if (reader.TryDecode(damaged, length, output) ||
                !output.TryGetArray<float>(0, out var prior) || prior[0] < .24f ||
                gpu.ReadField(damaged, length, 0)[0].x != 0)
                throw new Exception("Malformed correction accepted");
        }
    }
}
