using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    internal static class VectorImporter
    {
        internal static void Import(AssetImportContext ctx, BinaryReader reader, bool quantizeCorrections)
        {
            var file = reader.BaseStream;
            int featureCount = reader.ReadInt32();
            int latentSize = reader.ReadInt32();
            int kind = reader.ReadInt32();
            if (featureCount < 4 || featureCount > 1024 || latentSize < 4 || latentSize > 128 ||
                latentSize % 4 != 0 || latentSize > featureCount ||
                kind < 0 || kind > 1 || (kind == 1 && featureCount % 3 != 0))
                throw new InvalidDataException("Invalid ANDV dimensions.");
            int joints = kind == 1 ? featureCount / 3 : 0;
            int encoderLength = latentSize * (featureCount + 1);
            int decoderLength = featureCount * (2 * latentSize + 1);
            if (file.Length != 16 + latentSize / 4 + joints * 16 + (encoderLength + decoderLength) * 4)
                throw new InvalidDataException("Invalid ANDV size.");
            var widths = reader.ReadBytes(latentSize / 4);
            int bits = 8 * ((latentSize + 15) / 16);
            foreach (byte width in widths)
            {
                if (width < 2 || width > 12) throw new InvalidDataException("Invalid ANDV bit width.");
                bits += 4 * width;
            }
            var rest = new Quaternion[joints];
            for (int i = 0; i < joints; i++)
            {
                var q = new Quaternion(reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadSingle());
                if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < 0.0001f))
                    throw new InvalidDataException("Invalid rotation.");
                rest[i] = q.normalized;
            }
            var encoder = ModelImporter.ReadWeights(reader, encoderLength);
            var decoder = ModelImporter.ReadWeights(reader, decoderLength);
            using var sha = SHA256.Create();
            file.Position = 0;
            string id = BitConverter.ToString(sha.ComputeHash(file), 0, 8).Replace("-", "");
            var model = ScriptableObject.CreateInstance<ANDCVectorModel>();
            model.Initialize(id, featureCount, (bits + 31) / 32 * 4, widths, rest, encoder, decoder);
            model.QuantizeCorrections = quantizeCorrections && !model.Rotations;
            ctx.AddObjectToAsset("model", model);
            ctx.SetMainObject(model);
        }
    }
}
