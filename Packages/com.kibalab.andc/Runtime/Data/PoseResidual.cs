using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace K13A.ANDC
{
    internal sealed class PoseResidual
    {
        internal const int Small = 4;
        internal const int Mask = 8;
        internal const int Absolute = 128;
        private const int OverBudget = -2;
        private readonly Layout _layout;
        private readonly float _limit;
        private readonly float _step;
        private readonly byte[] _tokens;
        private readonly byte[] _wide = new byte[4];

        internal PoseResidual(in Layout layout)
        {
            _layout = layout;
            _tokens = new byte[4 * layout.Field.capacity];
            float tolerance = layout.Field.tolerance;
            double angle = Math.Clamp(tolerance - .00025, 0, 180);
            _limit = (float)Math.Pow(Math.Tan(angle * Math.PI / 360), 2);
            _step = Step(tolerance);
        }

        internal static float Step(float tolerance) => (float)(Math.Clamp(tolerance - .00025, 0, 180) * Math.PI / 360);

        private bool Within(Quaternion q) =>
            q.x * q.x + q.y * q.y + q.z * q.z <= _limit * q.w * q.w;

        private static Quaternion Delta(int token, float step)
        {
            var v = new Vector3((token & 7) - 3, ((token >> 3) & 7) - 3, ((token >> 6) & 7) - 3);
            return ANDCCodec.Unproject(v * (token >= 512 ? 2 * step : step));
        }

        private bool TrySmall(int offset, int index, Vector3 v, Quaternion prediction, Quaternion input)
        {
            if (_step == 0) return false;
            for (int band = 0; band < 2; band++)
            {
                float scale = (band + 1) * _step;
                int token = band << 9;
                for (int c = 0; c < 3; c++)
                    token |= (3 + Mathf.RoundToInt(Mathf.Clamp(v[c] / scale, -3, 3))) << (3 * c);
                if (!Within(Quaternion.Inverse(prediction * Delta(token, _step)) * input)) continue;
                Wire.Put16(_tokens, offset, index | (token << 6));
                return true;
            }
            return false;
        }

        internal static int Capacity(int joints, int bytes, bool small)
        {
            int stride = small ? 2 : 4;
            int payload = bytes - (joints + 7) / 8;
            return Math.Max(bytes / stride, payload * 8 / (stride * 8 - 6));
        }

        private int Build(ReadOnlySpan<Quaternion> input, ReadOnlySpan<Quaternion> decoded, bool small, int limit,
            out ulong absolute)
        {
            absolute = 0;
            int capacity = Capacity(input.Length, limit, small);
            int count = 0;
            for (int i = 0; i < input.Length; i++)
            {
                Quaternion delta = Quaternion.Inverse(decoded[i]) * input[i];
                if (Within(delta)) continue;
                if (count >= capacity) return OverBudget;
                Vector3 v = ANDCCodec.Project(delta.normalized);
                if (small)
                {
                    if (!TrySmall(count * 2, i, v, decoded[i], input[i])) return -1;
                }
                else
                {
                    if (!RotationCorrections.TryWrite(_tokens, count * 4, i, v) ||
                        !Within(Quaternion.Inverse(decoded[i] * RotationCorrections.Delta(_tokens, count * 4)) * input[i]))
                    {
                        absolute |= 1UL << i;
                        continue;
                    }
                }
                count++;
            }
            return count;
        }

        internal int Write(byte[] data, ReadOnlySpan<Quaternion> decoded,
            byte[] packet, int start, int limit, out int mode)
        {
            var input = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(_layout.Offset, _layout.Size));
            mode = 0;
            int count = Build(input, decoded, true, limit, out ulong absolute);
            if (count == 0) return 0;
            if (count == OverBudget) return -1;
            if (count < 0) count = Build(input, decoded, false, limit, out absolute);
            else mode = Small;
            if (count < 0) return -1;
            int stride = mode == Small ? 2 : 4;
            int maskSize = (input.Length + 7) / 8;
            int width = 8 * stride - 6;
            int dense = maskSize + (count * width + 7) / 8;
            int sparse = count * stride;
            int remaining = limit - Math.Min(dense, sparse);
            if (remaining < 0) return -1;
            int prefix = 0;
            if (absolute != 0)
            {
                prefix = WriteAbsolute(data, absolute, packet, start, remaining);
                if (prefix < 0) return -1;
                mode |= Absolute;
                start += prefix;
            }
            if (sparse <= dense)
            {
                Buffer.BlockCopy(_tokens, 0, packet, start, sparse);
                return prefix + sparse;
            }
            mode |= Mask;
            Array.Clear(packet, start, maskSize);
            int bit = (start + maskSize) * 8;
            for (int offset = 0; offset < sparse; offset += stride)
            {
                int i = _tokens[offset] & 63;
                packet[start + (i >> 3)] |= (byte)(1 << (i & 7));
                uint word = stride == 2 ? (uint)Wire.U16(_tokens, offset) : Wire.U32(_tokens, offset);
                Wire.Pack(packet, ref bit, word >> 6, width);
            }
            return prefix + dense;
        }

        private int WriteAbsolute(byte[] data, ulong mask, byte[] packet, int start, int limit)
        {
            int table = (_layout.Field.capacity + 7) / 8;
            if (table > limit) return -1;
            for (int i = 0; i < table; i++) packet[start + i] = (byte)(mask >> (8 * i));
            int bit = (start + table) * 8;
            int size = _layout.ScalarBits(Wire.MaxPrecision);
            for (int i = 0; mask != 0; i++, mask >>= 1)
            {
                if ((mask & 1) == 0) continue;
                if (bit + size > (start + limit) * 8 || !Quantization.Encode(_layout, _layout.Bits, data,
                    _layout.Offset + i * 16, 16, packet, ref bit)) return -1;
            }
            return (bit + 7) / 8 - start;
        }

        private bool ReadAbsolute(byte[] data, byte[] packet, ref int offset, int end, out ulong mask)
        {
            mask = 0;
            int count = _layout.Field.capacity;
            int table = (count + 7) / 8;
            if (offset + table > end) return false;
            for (int i = 0; i < table; i++) mask |= (ulong)packet[offset + i] << (8 * i);
            if (mask == 0 || (count < 64 && (mask >> count) != 0)) return false;
            int bit = (offset + table) * 8;
            int size = _layout.ScalarBits(Wire.MaxPrecision);
            for (int i = 0; i < count; i++)
            {
                if ((mask & (1UL << i)) == 0) continue;
                if (bit + size > end * 8 || !Quantization.Decode(_layout, _layout.Bits, packet, ref bit, data,
                    _layout.Offset + i * 16, 16)) return false;
            }
            offset = (bit + 7) / 8;
            return (bit & 7) == 0 || packet[offset - 1] >> (bit & 7) == 0;
        }

        internal bool Read(byte[] data, byte[] packet, int offset, int end, int mode)
        {
            var pose = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(_layout.Offset, _layout.Size));
            bool small = (mode & Small) != 0;
            bool mask = (mode & Mask) != 0;
            ulong absolute = 0;
            if ((mode & Absolute) != 0)
            {
                if (small || !ReadAbsolute(data, packet, ref offset, end, out absolute) ||
                    !BoundedBlock.Valid(_layout, data)) return false;
                mode &= ~Absolute;
            }
            int stride = small ? 2 : 4;
            int width = 8 * stride - 6;
            if (end == offset) return mode == 0;
            int table = offset;
            if (mask)
            {
                offset += (pose.Length + 7) / 8;
                if (offset >= end) return false;
                int lastBits = pose.Length & 7;
                if (lastBits > 0 && (packet[offset - 1] >> lastBits) != 0) return false;
            }
            else if ((end - offset) % stride != 0) return false;
            int last = -1;
            int bit = offset * 8;
            int count = mask ? pose.Length : (end - offset) / stride;
            for (int j = 0; j < count; j++)
            {
                if (mask && (packet[table + (j >> 3)] & (1 << (j & 7))) == 0) continue;
                int index = mask ? j : (int)Wire.Unpack(packet, ref bit, 6);
                if (index <= last || index >= pose.Length || bit + width > end * 8 ||
                    (absolute & (1UL << index)) != 0) return false;
                last = index;
                uint token = Wire.Unpack(packet, ref bit, width);
                if (small)
                {
                    if ((token & 7) == 7 || (token & 56) == 56 || (token & 448) == 448) return false;
                    pose[index] *= Delta((int)token, _step);
                }
                else
                {
                    Wire.Put32(_wide, 0, token << 6);
                    if (_wide[1] == 0 || _wide[2] == 0 || _wide[3] == 0) return false;
                    pose[index] *= RotationCorrections.Delta(_wide, 0);
                }
            }
            return (bit + 7) / 8 == end && ((bit & 7) == 0 || packet[end - 1] >> (bit & 7) == 0);
        }
    }
}
