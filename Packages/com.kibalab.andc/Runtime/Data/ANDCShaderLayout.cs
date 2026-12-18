using System;
using UnityEngine;

namespace K13A.ANDC
{
    public static class ANDCShaderLayout
    {
        private const int RawColumn = Wire.MaxPrecision + 1;

        public static Texture2D Create(ANDCSchema schema)
        {
            if (schema == null || schema.Target == DecoderTarget.Cpu)
                throw new ArgumentException("Choose a GPU or Portable schema.", nameof(schema));
            int width = RawColumn + 1, height = schema.Count + 1;
            foreach (var layout in schema.Fields)
            {
                var model = layout.Field.model;
                if (!model) continue;
                width = Math.Max(width, 1 + model.LatentSize / 2);
                if (schema.Profiles != null) width = Math.Max(width, model.LatentSize + 3);
                height += 1 + model.Features;
            }
            if (height > SystemInfo.maxTextureSize)
                throw new ArgumentException("Too many vector models for the GPU layout. Split the schema.");
            var pixels = new Color[width * height];
            ulong hash = schema.Fingerprint;
            pixels[0] = new Color(hash & 65535, (hash >> 16) & 65535, (hash >> 32) & 65535, hash >> 48);
            pixels[1] = new Color(schema.Count, schema.Columns, schema.MaxPacketSize, (int)schema.Target);
            int network = schema.Count + 1;
            for (int i = 0; i < schema.Count; i++)
            {
                ref readonly var layout = ref schema.Fields[i];
                int row = width * (i + 1);
                pixels[row] = new Color((int)layout.Field.type, (int)layout.Scalar, layout.Stride, layout.Size);
                pixels[row + 1] = new Color(layout.Column + 1, layout.Field.minimum,
                    layout.Field.maximum, layout.Field.model ? network : 0);
                if (layout.Field.model)
                {
                    if (schema.Profiles != null)
                        PackProfiles(pixels, width * network, schema.Profiles, layout.Field.tolerance);
                    network = PackNetwork(pixels, width, network, layout.Field.model);
                }
            }
            int layoutVersion = schema.IsCompact ? 1 : 0;
            int minimum = schema.IsCompact ? 0 : schema.MinimumPrecision;
            if (schema.IsBoundedCompact)
            {
                layoutVersion = 2;
                minimum = schema.MinPacketSize;
            }
            for (int cap = Wire.MinPrecision; cap <= RawColumn; cap++)
            {
                int bit = 0;
                for (int i = 0; i < schema.Count; i++)
                {
                    ref readonly var layout = ref schema.Fields[i];
                    int row = width * (i + 1);
                    bool raw = cap == RawColumn && !layout.Variable && layout.Scalar != FieldType.Bool;
                    int bits = raw ? 32 : layout.Precision(cap);
                    int size = raw ? layout.Size * 8 : layout.ScalarBits(cap);
                    float step = bits == 32 ? 0 : (layout.Field.maximum - layout.Field.minimum) / ((1u << bits) - 1);
                    pixels[row + cap] = new Color(bit, bits, size, step);
                    if (!layout.Variable) bit += size;
                }
                pixels[cap] = new Color((bit + 7) / 8, layoutVersion, schema.MaxCorrections, minimum);
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
            {
                name = "ANDC " + hash.ToString("X16"),
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static void PackProfiles(Color[] pixels, int row, LatentLayout[] profiles, float tolerance)
        {
            int groups = profiles[0].Widths.Length;
            var sizes = new Color();
            for (int i = 0; i < profiles.Length; i++)
            {
                sizes[i] = profiles[i].Size;
                int bit = 8 * ((groups + 3) / 4);
                for (int g = 0; g < groups; g++)
                {
                    int bits = profiles[i].Widths[g];
                    pixels[row + 1 + i * groups + g] = new Color(bit, bits, 0, 0);
                    bit += 4 * bits;
                }
            }
            pixels[row + 1 + 4 * groups] = sizes;
            pixels[row + 2 + 4 * groups] = new Color(PoseResidual.Step(tolerance), 0, 0, 0);
        }

        private static int PackNetwork(Color[] pixels, int width, int row, ANDCVectorModel model)
        {
            int groups = model.LatentSize / 4;
            pixels[row * width] = new Color(groups, model.LatentBytes, model.Rotations ? 1 : 0, model.InputBytes);
            int bit = 8 * ((groups + 3) / 4);
            for (int g = 0; g < groups; g++)
            {
                pixels[row * width + 1 + g] = new Color(bit, model.Widths[g], 0, 0);
                bit += 4 * model.Widths[g];
            }
            float[] weights = model.Decoder;
            int weightIndex = 0;
            for (int j = 0; j < model.Features; j++)
            {
                int at = (++row) * width;
                var q = model.Rotations ? model.Reference[j / 3] : Quaternion.identity;
                pixels[at] = new Color(weights[weightIndex++], q[j % 3], q.w, model.IsLinear ? 1 : 0);
                for (int g = 1; g <= 2 * groups; g++, weightIndex += 4)
                    pixels[at + g] = new Color(weights[weightIndex], weights[weightIndex + 1],
                        weights[weightIndex + 2], weights[weightIndex + 3]);
            }
            return row + 1;
        }
    }
}
