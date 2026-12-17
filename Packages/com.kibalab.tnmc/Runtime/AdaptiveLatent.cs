using System;
using UnityEngine;

namespace K13A.TNMC
{
    internal static class AdaptiveLatent
    {
        private static readonly float[] Steps = BuildSteps();

        private static float[] BuildSteps()
        {
            var steps = new float[256];
            for (int i = 1; i < steps.Length; i++)
                steps[i] = (float)Math.Pow(2, (i - 192) / 8.0);
            return steps;
        }

        internal static void Encode(byte[] packet, TNMCModel model, float[] latent)
        {
            int k = model.LatentSize;
            int cursor = TNMCCodec.PrefixSize;
            int bit = (cursor + (k + 15) / 16) * 8;
            byte[] widths = model.Widths;
            Array.Clear(packet, cursor, model.PacketSize - cursor);
            for (int start = 0; start < k; start += 16)
            {
                int end = Math.Min(start + 16, k);
                float peak = 0;
                for (int i = start; i < end; i++)
                {
                    int mask = (1 << widths[i / 4]) - 1;
                    peak = Mathf.Max(peak, 2 * Mathf.Abs(latent[i]) / mask);
                }
                int exponent = peak == 0 ? 1 : Mathf.Clamp(192 + Mathf.CeilToInt(8 * Mathf.Log(peak, 2)), 1, 255);
                packet[cursor++] = (byte)exponent;
                float step = Steps[exponent];
                for (int i = start; i < end; i++)
                {
                    int bits = widths[i / 4];
                    int mask = (1 << bits) - 1;
                    int code = Mathf.Clamp(Mathf.RoundToInt(latent[i] / step + 0.5f * mask), 0, mask);
                    int pos = bit >> 3;
                    int shift = bit & 7;
                    int data = code << shift;
                    packet[pos] |= (byte)(data & 255);
                    if (bits + shift > 8) packet[pos + 1] = (byte)((data >> 8) & 255);
                    if (bits + shift > 16) packet[pos + 2] = (byte)(data >> 16);
                    bit += bits;
                    float value = (code - 0.5f * mask) * step;
                    latent[i] = value;
                    latent[i + k] = value * value;
                }
            }
        }

        internal static bool TryDecode(byte[] packet, TNMCModel model, float[] latent)
        {
            int k = model.LatentSize;
            int bit = (TNMCCodec.PrefixSize + (k + 15) / 16) * 8;
            byte[] widths = model.Widths;
            for (int i = 0; i < k; i++)
            {
                int exponent = packet[TNMCCodec.PrefixSize + i / 16];
                if (exponent == 0) return false;
                int bits = widths[i / 4];
                int mask = (1 << bits) - 1;
                int pos = bit >> 3;
                int shift = bit & 7;
                int data = packet[pos];
                if (bits + shift > 8) data |= packet[pos + 1] << 8;
                if (bits + shift > 16) data |= packet[pos + 2] << 16;
                int code = (data >> shift) & mask;
                bit += bits;
                float value = (code - 0.5f * mask) * Steps[exponent];
                latent[i] = value;
                latent[i + k] = value * value;
            }
            return true;
        }
    }
}
