using System;
using UnityEngine;

namespace K13A.ANDC
{
    internal sealed class PoseRefinement
    {
        private const int MaxMoves = 3;
        private const int MaxExcess = 8;
        private readonly ANDCVectorModel _model;
        private readonly float _radius;
        private readonly float[] _bounds;
        private readonly int[] _order;
        internal readonly float[] Target;

        internal PoseRefinement(ANDCVectorModel model, float tolerance)
        {
            _model = model;
            _radius = 2 * PoseResidual.Step(tolerance);
            _bounds = new float[model.Reference.Length];
            _order = new int[_bounds.Length];
            Target = new float[model.Features];
        }

        private int Rank(float[] errors)
        {
            int failed = 0, passed = _order.Length;
            for (int j = 0; j < _order.Length; j++)
            {
                int p = j * 3;
                float x = errors[p], y = errors[p + 1], z = errors[p + 2];
                if (x * x + y * y + z * z > _bounds[j]) _order[failed++] = j;
                else _order[--passed] = j;
            }
            return failed;
        }

        private int Count(float[] errors, int column, float change, int cutoff)
        {
            var weights = _model.Decoder;
            int stride = 2 * _model.LatentSize + 1;
            int failures = 0;
            foreach (int j in _order)
            {
                int p = j * 3, w = p * stride + 1 + column;
                float x = errors[p] + weights[w] * change;
                float y = errors[p + 1] + weights[w + stride] * change;
                float z = errors[p + 2] + weights[w + 2 * stride] * change;
                if (x * x + y * y + z * z > _bounds[j] && ++failures >= cutoff) break;
            }
            return failures;
        }

        internal bool TryAdjust(float[] input, float[] quantized, float[] errors, LatentLayout layout,
            byte[] scales, byte[] packet, int bytes, int remaining)
        {
            int allowed = PoseResidual.Capacity(_order.Length, remaining, true);
            for (int j = 0; j < _bounds.Length; j++)
            {
                int p = 3 * j;
                float x = Target[p], y = Target[p + 1], z = Target[p + 2];
                float radius = _radius * (1 + (x * x + y * y + z * z) / 16);
                _bounds[j] = radius * radius;
            }
            for (int i = 0; i < Target.Length; i++) errors[i] -= Target[i];
            int failed = Rank(errors);
            if (failed <= allowed || failed > allowed + MaxExcess) return false;
            int k = input.Length;
            int start = ((k + 15) / 16 - (layout.Size - bytes)) * 8;
            var energy = _model.Importance;
            for (int pass = 0; pass < MaxMoves; pass++)
            {
                int best = failed, column = -1, bit = start, position = 0, difference = 0;
                float cost = float.PositiveInfinity, change = 0;
                for (int i = 0; i < k; i++)
                {
                    int bits = layout.Widths[i / 4];
                    int code = (int)Wire.Unpack(packet, ref bit, bits);
                    int direction = input[i] > quantized[i] ? 1 : -1;
                    int next = code + direction;
                    if (next < 0 || next >= 1 << bits) continue;
                    float delta = direction * AdaptiveLatent.Step(scales[i / 16]);
                    float penalty = energy[i] * delta * (delta + 2 * (quantized[i] - input[i]));
                    bool preferTie = best < failed && penalty < cost;
                    int count = Count(errors, i, delta, preferTie ? best + 1 : best);
                    if (count >= failed || count > best || (count == best && penalty >= cost)) continue;
                    best = count;
                    column = i;
                    change = delta;
                    cost = penalty;
                    position = bit - bits;
                    difference = code ^ next;
                    if (best <= allowed) break;
                }
                if (column < 0) return false;
                int mask = difference << (position & 7);
                for (int p = position >> 3; mask != 0; p++, mask >>= 8) packet[p] ^= (byte)mask;
                if (best <= allowed) return true;
                quantized[column] += change;
                var weights = _model.Decoder;
                for (int i = 0; i < Target.Length; i++)
                    errors[i] += weights[i * (2 * k + 1) + 1 + column] * change;
                failed = Rank(errors);
            }
            return false;
        }
    }
}
