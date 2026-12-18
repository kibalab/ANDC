using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace K13A.TNMC.Editor
{
    [ScriptedImporter(1, "tnv")]
    internal sealed class VectorImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            using var file = File.OpenRead(ctx.assetPath);
            using var reader = new BinaryReader(file);
            if (reader.ReadUInt32() != 0x33564e54) throw new InvalidDataException("Expected TNV3.");
            int n = reader.ReadInt32();
            int k = reader.ReadInt32();
            int kind = reader.ReadInt32();
            if (n < 4 || n > 1024 || k < 4 || k > 128 || k % 4 != 0 || k > n ||
                kind < 0 || kind > 1 || (kind == 1 && n % 3 != 0))
                throw new InvalidDataException("Invalid TNV3 dimensions.");
            int joints = kind == 1 ? n / 3 : 0;
            int enc = k * (n + 1);
            int dec = n * (2 * k + 1);
            if (file.Length != 16 + k / 4 + joints * 16 + (enc + dec) * 4)
                throw new InvalidDataException("Invalid TNV3 size.");
            var widths = reader.ReadBytes(k / 4);
            int bits = 8 * ((k + 15) / 16);
            foreach (byte width in widths)
            {
                if (width < 2 || width > 12) throw new InvalidDataException("Invalid TNV3 bit width.");
                bits += 4 * width;
            }
            var rest = new Quaternion[joints];
            for (int i = 0; i < joints; i++)
            {
                var q = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < 0.0001f)) throw new InvalidDataException("Invalid rotation.");
                rest[i] = q.normalized;
            }
            var encoder = ModelImporter.ReadWeights(reader, enc);
            var decoder = ModelImporter.ReadWeights(reader, dec);
            using var sha = SHA256.Create();
            file.Position = 0;
            string id = BitConverter.ToString(sha.ComputeHash(file), 0, 8).Replace("-", "");
            var model = ScriptableObject.CreateInstance<TNMCVectorModel>();
            model.Initialize(id, n, (bits + 31) / 32 * 4, widths, rest, encoder, decoder);
            ctx.AddObjectToAsset("model", model);
            ctx.SetMainObject(model);
        }
    }
}
