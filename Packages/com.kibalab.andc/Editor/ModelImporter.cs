using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    [ScriptedImporter(4, "andc")]
    internal sealed class ModelImporter : ScriptedImporter
    {
        [Tooltip("Use byte corrections for bounded numeric ANDV arrays. Update all decoders before enabling.")]
        public bool quantizeCorrections;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            using var file = File.OpenRead(ctx.assetPath);
            using var reader = new BinaryReader(file);
            string magic = Encoding.ASCII.GetString(reader.ReadBytes(4));
            if (magic == "ANDV")
            {
                VectorImporter.Import(ctx, reader, quantizeCorrections);
                return;
            }
            if (magic != "AND1" && magic != "AND2") throw new InvalidDataException("Expected AND1, AND2 or ANDV.");
            bool adaptive = magic == "AND2";
            int jointCount = reader.ReadInt32();
            int latentSize = reader.ReadInt32();
            if (jointCount < 1 || jointCount > 54 || latentSize < 4 || latentSize > 128 ||
                latentSize % 4 != 0 || latentSize > 3 * jointCount || (!adaptive && latentSize == 3 * jointCount))
                throw new InvalidDataException("Invalid ANDC dimensions.");
            int encodeLength = latentSize * (3 * jointCount + 1);
            int decodeLength = 3 * jointCount * (2 * latentSize + 1);
            int layoutBytes = adaptive ? 1 + latentSize / 4 : 0;
            if (file.Length != 12 + jointCount + layoutBytes + 4 * (4 * jointCount + encodeLength + decodeLength))
                throw new InvalidDataException("Incorrect ANDC file length.");
            byte[] ids = reader.ReadBytes(jointCount);
            int last = 0;
            foreach (byte id in ids)
            {
                if (id <= last || id >= (int)HumanBodyBones.LastBone)
                    throw new InvalidDataException("Expected unique ascending non-hips Humanoid bone IDs.");
                last = id;
            }
            int slots = adaptive ? reader.ReadByte() : 0;
            if (slots > 8 || slots > jointCount) throw new InvalidDataException("Invalid correction count.");
            byte[] widths = adaptive ? reader.ReadBytes(latentSize / 4) : Array.Empty<byte>();
            int dataBits = 8 * ((latentSize + 15) / 16);
            foreach (byte bits in widths)
            {
                if (bits < 2 || bits > 12) throw new InvalidDataException("Invalid latent bit width.");
                dataBits += 4 * bits;
            }
            int baseBytes = ANDCCodec.PrefixSize + (adaptive ? 4 * ((dataBits + 31) / 32) : latentSize);
            var reference = new Quaternion[jointCount];
            for (int i = 0; i < jointCount; i++)
            {
                var q = new Quaternion(reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadSingle());
                if (!(Mathf.Abs(Quaternion.Dot(q, q) - 1) < 0.001f))
                    throw new InvalidDataException("Invalid reference rotation.");
                reference[i] = q.normalized;
            }
            float[] encoder = ReadWeights(reader, encodeLength);
            float[] decoder = ReadWeights(reader, decodeLength);
            file.Position = 0;
            using var hash = SHA256.Create();
            var prefix = new byte[12];
            prefix[0] = (byte)'A';
            prefix[1] = (byte)'N';
            prefix[2] = adaptive ? (byte)2 : (byte)1;
            prefix[3] = (byte)latentSize;
            Array.Copy(hash.ComputeHash(file), 0, prefix, 4, 8);

            Texture2D texture = PackDecoder(ids, prefix, reference, decoder, widths, slots, baseBytes);
            var model = ScriptableObject.CreateInstance<ANDCModel>();
            model.Initialize(ids, prefix, reference, encoder, decoder, widths, slots, baseBytes, texture);
            ctx.AddObjectToAsset("model", model);
            ctx.AddObjectToAsset("weights", texture);
            if (adaptive)
            {
                model.VectorModel.name = Path.GetFileNameWithoutExtension(ctx.assetPath) + " Vector";
                ctx.AddObjectToAsset("vector", model.VectorModel);
            }
            ctx.SetMainObject(model);
        }

        internal static float[] ReadWeights(BinaryReader reader, int count)
        {
            var weights = new float[count];
            for (int i = 0; i < count; i++)
            {
                float weight = reader.ReadSingle();
                if (!(Mathf.Abs(weight) < 10000f)) throw new InvalidDataException("Invalid ANDC weights.");
                weights[i] = weight;
            }
            return weights;
        }

        private static Texture2D PackDecoder(byte[] ids, byte[] header, Quaternion[] reference, float[] weights,
            byte[] widths, int slots, int baseBytes)
        {
            int weightColumns = 1 + header[3] / 2;
            int width = widths.Length == 0 ? weightColumns : Math.Max(weightColumns, 4 + widths.Length);
            int height = 1 + ids.Length * 3;
            var pixels = new Color[width * height];
            for (int i = 0; i < 3; i++)
                pixels[i] = new Color(header[4*i], header[4*i+1], header[4*i+2], header[4*i+3]);
            if (widths.Length > 0)
            {
                int bit = 8 * (ANDCCodec.PrefixSize + (header[3] + 15) / 16);
                pixels[3] = new Color(baseBytes, slots, 0, 0);
                for (int i = 0; i < widths.Length; i++)
                {
                    pixels[i + 4] = new Color(bit, widths[i], 0, 0);
                    bit += 4 * widths[i];
                }
            }
            int offset = 0;
            for (int row = 1; row < height; row++)
            {
                int joint = (row - 1) / 3;
                Quaternion q = reference[joint];
                int axis = (row - 1) % 3;
                pixels[row * width] = new Color(weights[offset++], ids[joint], q[axis], q.w);
                for (int col = 1; col < weightColumns; col++)
                {
                    pixels[row * width + col] = new Color(weights[offset], weights[offset + 1],
                        weights[offset + 2], weights[offset + 3]);
                    offset += 4;
                }
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
            {
                name = "ANDC Decoder",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
