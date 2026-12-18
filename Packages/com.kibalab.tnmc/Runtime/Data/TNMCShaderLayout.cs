using System;
using UnityEngine;

namespace K13A.TNMC
{
    public static class TNMCShaderLayout
    {
        public static Texture2D Create(TNMCSchema schema)
        {
            if (schema == null || schema.Target == DecoderTarget.Cpu)
                throw new ArgumentException("Choose a GPU or Portable schema.", nameof(schema));
            const int width = 26;
            var pixels = new Color[width * (schema.Count + 1)];
            ulong hash = schema.Fingerprint;
            pixels[0] = new Color(hash & 65535, (hash >> 16) & 65535, (hash >> 32) & 65535, hash >> 48);
            pixels[1] = new Color(schema.Count, schema.Columns, schema.MaxPacketSize, (int)schema.Target);
            for (int cap = 2; cap < width; cap++)
            {
                int bit = 0;
                for (int i = 0; i < schema.Count; i++)
                {
                    ref readonly var l = ref schema.Fields[i];
                    int row = width * (i + 1);
                    pixels[row] = new Color((int)l.Field.type, (int)l.Scalar, l.Stride, l.Size);
                    pixels[row + 1] = new Color(l.Column + 1, l.Field.minimum, l.Field.maximum, 0);
                    bool raw = cap == 25 && !l.Variable && l.Scalar != FieldType.Bool;
                    int bits = raw ? 32 : l.Precision(cap);
                    int size = raw ? l.Size * 8 : l.ScalarBits(cap);
                    float step = bits == 32 ? 0 : (l.Field.maximum - l.Field.minimum) / ((1u << bits) - 1);
                    pixels[row + cap] = new Color(bit, bits, size, step);
                    if (!l.Variable) bit += size;
                }
                pixels[cap] = new Color((bit + 7) / 8, 0, 0, 0);
            }
            var texture = new Texture2D(width, schema.Count + 1, TextureFormat.RGBAFloat, false, true)
            {
                name = "TNMC " + hash.ToString("X16"),
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
