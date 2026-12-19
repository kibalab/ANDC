using System;
using UnityEngine;

namespace K13A.ANDC
{
    internal static class AdaptiveLatent
    {
        private static readonly float[] Steps = BuildSteps();

        internal static float Step(byte exponent) => Steps[exponent];

        private static float[] BuildSteps()
        {
            var steps = new float[256];
            for (int i = 1; i < steps.Length; i++)
                steps[i] = (float)Math.Pow(2, (i - 192) / 8.0);
            return steps;
        }

        private static int BestScale(float[] latent, byte[] widths, int start, int end,
            int exponent, float[] importance)
        {
            float best = float.PositiveInfinity;
            int result = exponent;
            for (int e = Math.Max(1, exponent - 2); e <= Math.Min(255, exponent + 2); e++)
            {
                float step = Steps[e];
                float error = 0;
                for (int i = start; i < end; i++)
                {
                    int mask = (1 << widths[i / 4]) - 1;
                    int code = Mathf.Clamp(Mathf.RoundToInt(latent[i] / step + 0.5f * mask), 0, mask);
                    float delta = latent[i] - (code - 0.5f * mask) * step;
                    if (importance == null && Mathf.Abs(delta) > step)
                    {
                        error = float.PositiveInfinity;
                        break;
                    }
                    error += delta * delta * (importance == null ? 1 : importance[i]);
                }
                if (error >= best) continue;
                best = error;
                result = e;
            }
            return result;
        }

        internal static void Encode(byte[] packet, int cursor, int length, byte[] widths, float[] latent,
            bool refine = false, float[] importance = null)
        {
            int k = widths.Length * 4;
            int bit = (cursor + (k + 15) / 16) * 8;
            Array.Clear(packet, cursor, length);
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
                if (refine && peak > 0) exponent = BestScale(latent, widths, start, end, exponent, importance);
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

        internal static bool TryDecode(byte[] packet, int offset, byte[] widths, float[] latent)
        {
            int k = widths.Length * 4;
            int bit = (offset + (k + 15) / 16) * 8;
            for (int i = 0; i < k; i++)
            {
                int exponent = packet[offset + i / 16];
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
