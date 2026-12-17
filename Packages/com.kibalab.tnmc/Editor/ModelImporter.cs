using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace K13A.TNMC.Editor
{
    [ScriptedImporter(1, "tnmc")]
    internal sealed class ModelImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            using var file = File.OpenRead(ctx.assetPath);
            using var reader = new BinaryReader(file);
            if (reader.ReadUInt32() != 0x314D4E54) throw new InvalidDataException("Expected TNM1.");
            int n = reader.ReadInt32();
            int k = reader.ReadInt32();
            if (n < 1 || n > 54 || k < 4 || k > 128 || k % 4 != 0 || k >= 3 * n)
                throw new InvalidDataException("Invalid TNMC dimensions.");
            int encodeLength = k * (3 * n + 1);
            int decodeLength = 3 * n * (2 * k + 1);
            if (file.Length != 12 + n + 4 * (4 * n + encodeLength + decodeLength))
                throw new InvalidDataException("Incorrect TNMC file length.");
            byte[] ids = reader.ReadBytes(n);
            int last = 0;
            foreach (byte id in ids)
            {
                if (id <= last || id >= (int)HumanBodyBones.LastBone)
                    throw new InvalidDataException("Expected unique ascending non-hips Humanoid bone IDs.");
                last = id;
            }
            var reference = new Quaternion[n];
            for (int i = 0; i < n; i++)
            {
                var q = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                if (!(Mathf.Abs(Quaternion.Dot(q, q) - 1) < 0.001f))
                    throw new InvalidDataException("Invalid reference rotation.");
                reference[i] = q.normalized;
            }
            float[] encoder = ReadWeights(reader, encodeLength);
            float[] decoder = ReadWeights(reader, decodeLength);
            file.Position = 0;
            using var hash = SHA256.Create();
            var prefix = new byte[12];
            prefix[0] = (byte)'T';
            prefix[1] = (byte)'N';
            prefix[2] = 1;
            prefix[3] = (byte)k;
            Array.Copy(hash.ComputeHash(file), 0, prefix, 4, 8);

            Texture2D texture = PackDecoder(ids, prefix, reference, decoder);
            var model = ScriptableObject.CreateInstance<TNMCModel>();
            model.Initialize(ids, prefix, reference, encoder, decoder, texture);
            ctx.AddObjectToAsset("model", model);
            ctx.AddObjectToAsset("weights", texture);
            ctx.SetMainObject(model);
        }

        private static float[] ReadWeights(BinaryReader reader, int count)
        {
            var weights = new float[count];
            for (int i = 0; i < count; i++)
            {
                float weight = reader.ReadSingle();
                if (!(Mathf.Abs(weight) < 10000f)) throw new InvalidDataException("Invalid TNMC weights.");
                weights[i] = weight;
            }
            return weights;
        }

        private static Texture2D PackDecoder(byte[] ids, byte[] header, Quaternion[] reference, float[] weights)
        {
            int width = 1 + header[3] / 2;
            int height = 1 + ids.Length * 3;
            var pixels = new Color[width * height];
            for (int i = 0; i < 3; i++)
                pixels[i] = new Color(header[4*i], header[4*i+1], header[4*i+2], header[4*i+3]);
            int offset = 0;
            for (int row = 1; row < height; row++)
            {
                int joint = (row - 1) / 3;
                Quaternion q = reference[joint];
                int axis = (row - 1) % 3;
                pixels[row * width] = new Color(weights[offset++], ids[joint], q[axis], q.w);
                for (int col = 1; col < width; col++)
                {
                    pixels[row * width + col] = new Color(weights[offset], weights[offset + 1],
                        weights[offset + 2], weights[offset + 3]);
                    offset += 4;
                }
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
            {
                name = "TNMC Decoder",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
