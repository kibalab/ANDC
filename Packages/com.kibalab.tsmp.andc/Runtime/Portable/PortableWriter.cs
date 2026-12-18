using System;
using UnityEngine;

namespace K13A.TSMP.ANDC
{
    internal static class PortableWriter
    {
        public static int Encode(int[] info, byte[] data, int[] lengths, byte[] packet, int cap, uint[] crc)
        {
            int count = info[PortableLayout.Count];
            if (lengths == null || lengths.Length != count || data == null || data.Length != info[PortableLayout.RawSize] ||
                cap < 2 || cap > 24) return 0;
            if (info[PortableLayout.Adjustable] == 0) cap = 24;
            int flags = cap;
            PortableWire.PutInt(packet, 0, PortableWire.Magic);
            PortableWire.PutInt(packet, 4, info[PortableLayout.HashLow]);
            PortableWire.PutInt(packet, 8, info[PortableLayout.HashHigh]);
            packet[15] = (byte)(count - 1);
            int start = 16;
            for (int i = 0; i < count; i++)
            {
                int at = PortableLayout.First + i * PortableLayout.Step;
                int n = lengths[i];
                if (n < 0)
                {
                    if (n != -1) return 0;
                    flags |= 128;
                    continue;
                }
                int type = info[at + PortableLayout.Type];
                int stride = info[at + PortableLayout.Stride];
                if ((type <= 6 && n != stride) || n > info[at + PortableLayout.Capacity] || n % stride != 0 ||
                    !PortableWire.Valid(type, data, info[at + PortableLayout.Offset], n)) return 0;
            }
            if ((flags & 128) != 0)
            {
                for (int i = 0; i < count; i += 8)
                {
                    int mask = 0;
                    for (int j = 0; j < 8 && i + j < count; j++)
                        if (lengths[i + j] >= 0) mask |= 1 << j;
                    packet[start++] = (byte)mask;
                }
            }
            bool raw = !WriteFixed(info, data, lengths, packet, start, cap, false);
            if (raw)
            {
                flags |= 64;
                if (!WriteFixed(info, data, lengths, packet, start, cap, true)) return 0;
            }
            packet[14] = (byte)flags;
            int dir = start + info[PortableLayout.FixedBytes + (raw ? 25 : cap)];
            int pos = dir + 2 * info[PortableLayout.Columns];
            for (int i = 0; i < count; i++)
            {
                int at = PortableLayout.First + i * PortableLayout.Step;
                if (info[at + PortableLayout.Type] <= 6) continue;
                if (lengths[i] >= 0)
                    pos = Block(info, at, data, lengths[i], packet, pos, PortableLayout.Precision(info, at, cap));
                Binary.WriteUInt16LE(packet, dir, (ushort)pos);
                dir += 2;
            }
            Binary.WriteUInt16LE(packet, 12, (ushort)(pos + 4));
            Binary.WriteUInt32LE(packet, pos, Crc32Runtime.Compute(packet, 0, pos, crc));
            return pos + 4;
        }

        private static bool WriteFixed(int[] info, byte[] data, int[] lengths, byte[] packet, int start, int cap, bool raw)
        {
            int bit = start * 8;
            int count = info[PortableLayout.Count];
            for (int i = 0; i < count; i++)
            {
                int at = PortableLayout.First + i * PortableLayout.Step;
                int type = info[at + PortableLayout.Type];
                if (type > 6) continue;
                int stride = info[at + PortableLayout.Stride];
                int bits = raw && type != 1 ? 32 : PortableLayout.Precision(info, at, cap);
                int width = PortableLayout.Width(type, stride, bits);
                if (lengths[i] < 0)
                {
                    for (int j = 0; j < width; j += 32)
                        PortableWire.WriteBits(packet, bit + j, Mathf.Min(32, width - j), 0);
                }
                else if (!Pack(info, at, data, stride, packet, bit, bits)) return false;
                bit += width;
            }
            return true;
        }

        private static int Block(int[] info, int at, byte[] data, int length, byte[] packet, int tag, int bits)
        {
            int stride = info[at + PortableLayout.Stride];
            int offset = info[at + PortableLayout.Offset];
            int type = info[at + PortableLayout.Type];
            Binary.WriteUInt16LE(packet, tag + 1, (ushort)length);
            int p = tag + 3;
            int n = length / stride;
            int packed = (n * PortableLayout.Width(type, stride, bits) + 7) / 8;
            if (n > 1)
            {
                int i = stride;
                while (i < length && data[offset + i] == data[offset + i - stride]) i++;
                if (i == length)
                {
                    packet[tag] = 1;
                    Buffer.BlockCopy(data, offset, packet, p, stride);
                    return p + stride;
                }
                if (stride == 1 && bits == 32 && length >= 8)
                {
                    int end = Palette(data, offset, length, packet, p);
                    if (end > 0) { packet[tag] = 4; return end; }
                }
                if (type == 10 && length > 8)
                {
                    int end = Range(data, offset, length, packet, p);
                    if (end > 0) { packet[tag] = 3; return end; }
                }
                if (packed < length && Pack(info, at, data, length, packet, p * 8, bits))
                {
                    packet[tag] = 2;
                    return p + packed;
                }
            }
            packet[tag] = 0;
            if (length != 0) Buffer.BlockCopy(data, offset, packet, p, length);
            return p + length;
        }

        private static int Palette(byte[] data, int offset, int length, byte[] packet, int p)
        {
            int count = 0;
            for (int i = offset; i < offset + length; i++)
            {
                byte value = data[i];
                int index = 0;
                while (index < count && packet[p + 1 + index] != value) index++;
                if (index < count) continue;
                if (count >= 16 || count + 2 >= length) return 0;
                packet[p + 1 + count] = value;
                count++;
            }
            int width = count <= 2 ? 1 : count <= 4 ? 2 : count <= 8 ? 3 : 4;
            int size = 1 + count + (length * width + 7) / 8;
            if (size >= length) return 0;
            packet[p] = (byte)count;
            int bit = (p + 1 + count) * 8;
            for (int i = offset; i < offset + length; i++)
            {
                int index = 0;
                while (packet[p + 1 + index] != data[i]) index++;
                PortableWire.WriteBits(packet, bit, width, index);
                bit += width;
            }
            return p + size;
        }

        private static int Range(byte[] data, int offset, int length, byte[] packet, int p)
        {
            int min = int.MaxValue;
            int max = int.MinValue;
            for (int i = offset; i < offset + length; i += 4)
            {
                int value = BitConverter.ToInt32(data, i);
                if (min > value) min = value;
                if (max < value) max = value;
            }
            if (min < 0 && max > int.MaxValue + min) return 0;
            int range = max - min;
            int width = 1;
            while ((range >>= 1) > 0) width++;
            int size = 5 + (length / 4 * width + 7) / 8;
            if (size >= length) return 0;
            packet[p] = (byte)width;
            PortableWire.PutInt(packet, p + 1, min);
            int bit = (p + 5) * 8;
            for (int i = offset; i < offset + length; i += 4)
            {
                PortableWire.WriteBits(packet, bit, width, BitConverter.ToInt32(data, i) - min);
                bit += width;
            }
            return p + size;
        }

        private static bool Pack(int[] info, int at, byte[] data, int length, byte[] packet, int bit, int bits)
        {
            int offset = info[at + PortableLayout.Offset];
            int end = offset + length;
            if (bits == 1)
            {
                for (int i = offset; i < end; i++)
                {
                    PortableWire.WriteBits(packet, bit, 1, data[i]);
                    bit++;
                }
                return true;
            }
            if (bits == 32)
            {
                if ((bit & 7) == 0) Buffer.BlockCopy(data, offset, packet, bit >> 3, length);
                else for (int i = offset; i < end; i += 4)
                {
                    PortableWire.WriteBits(packet, bit, 32, BitConverter.ToInt32(data, i));
                    bit += 32;
                }
                return true;
            }
            int mask = (1 << bits) - 1;
            float tolerance = BitConverter.Int32BitsToSingle(info[at + PortableLayout.Tolerance]);
            bool bounded = info[at + PortableLayout.Policy] == 1;
            if (info[at + PortableLayout.Stride] == 16)
            {
                for (int i = offset; i < end; i += 16)
                {
                    var q = new Quaternion(BitConverter.ToSingle(data, i), BitConverter.ToSingle(data, i + 4),
                        BitConverter.ToSingle(data, i + 8), BitConverter.ToSingle(data, i + 12));
                    if (!(Mathf.Abs(Quaternion.Dot(q, q) - 1f) < 0.0001f)) return false;
                    int largest = 0;
                    for (int c = 1; c < 4; c++)
                        if (Mathf.Abs(q[c]) > Mathf.Abs(q[largest])) largest = c;
                    int first = bit;
                    float sign = q[largest] < 0f ? -1f : 1f;
                    PortableWire.WriteBits(packet, bit, 2, largest);
                    bit += 2;
                    for (int c = 0; c < 4; c++)
                    {
                        if (c == largest) continue;
                        float unit = 0.5f + sign * q[c] * 0.70710678118f;
                        PortableWire.WriteBits(packet, bit, bits, Mathf.Clamp(Mathf.RoundToInt(unit * mask), 0, mask));
                        bit += bits;
                    }
                    var result = PortableWire.Rotation(packet, first, bits);
                    if (Quaternion.Dot(result, result) < 0.5f) return false;
                    if (!bounded) continue;
                    var d = Quaternion.Inverse(q) * result;
                    float sin = Mathf.Sqrt(d.x * d.x + d.y * d.y + d.z * d.z);
                    if (2f * Mathf.Rad2Deg * Mathf.Atan2(sin, Mathf.Abs(d.w)) > tolerance) return false;
                }
                return true;
            }
            float min = BitConverter.Int32BitsToSingle(info[at + PortableLayout.Minimum]);
            float max = BitConverter.Int32BitsToSingle(info[at + PortableLayout.Maximum]);
            float step = (max - min) / mask;
            double scale = mask / ((double)max - min);
            for (int i = offset; i < end; i += 4)
            {
                float value = BitConverter.ToSingle(data, i);
                if (!(value >= min && value <= max)) return false;
                int code = (int)Math.Floor(((double)value - min) * scale + 0.5);
                float decoded = min + code * step;
                if (float.IsInfinity(decoded) || (bounded && Math.Abs((double)value - decoded) > tolerance)) return false;
                PortableWire.WriteBits(packet, bit, bits, code);
                bit += bits;
            }
            return true;
        }
    }
}
