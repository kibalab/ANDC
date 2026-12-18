using System;
using UnityEngine;

namespace K13A.TSMP.ANDC
{
    internal static class PortableReader
    {
        public static bool Decode(int[] info, byte[] packet, uint[] crc, byte[] data, int[] lengths)
        {
            int count = info[PortableLayout.Count];
            if (packet == null || packet.Length < 20 || packet.Length > info[PortableLayout.MaxSize] ||
                BitConverter.ToInt32(packet, 0) != PortableWire.Magic ||
                BitConverter.ToInt32(packet, 4) != info[PortableLayout.HashLow] ||
                BitConverter.ToInt32(packet, 8) != info[PortableLayout.HashHigh] ||
                BitConverter.ToUInt16(packet, 12) != packet.Length || packet[15] + 1 != count) return false;
            int end = packet.Length - 4;
            if (BitConverter.ToUInt32(packet, end) != Crc32Runtime.Compute(packet, 0, end, crc)) return false;
            int flags = packet[14];
            int cap = flags & 63;
            if (cap < 2 || cap > 24 || (cap != 24 && info[PortableLayout.Adjustable] == 0)) return false;
            bool raw = (flags & 64) != 0;
            bool mask = (flags & 128) != 0;
            int start = 16 + (mask ? (count + 7) / 8 : 0);
            int bit = start * 8;
            int dir = start + info[PortableLayout.FixedBytes + (raw ? 25 : cap)];
            int p = dir + 2 * info[PortableLayout.Columns];
            if (p > end) return false;
            for (int i = 0; i < count; i++)
            {
                bool present = !mask || (packet[16 + (i >> 3)] & (1 << (i & 7))) != 0;
                int at = PortableLayout.First + PortableLayout.Step * i;
                int type = info[at + PortableLayout.Type];
                int stride = info[at + PortableLayout.Stride];
                int offset = info[at + PortableLayout.Offset];
                int bits = PortableLayout.Precision(info, at, cap);
                lengths[i] = -1;
                if (type <= 6)
                {
                    if (raw && type != 1) bits = 32;
                    if (present)
                    {
                        if (!Unpack(info, at, packet, bit, bits, data, offset, stride)) return false;
                        lengths[i] = stride;
                    }
                    bit += PortableLayout.Width(type, stride, bits);
                    continue;
                }
                int next = BitConverter.ToUInt16(packet, dir);
                dir += 2;
                if (next < p || next > end) return false;
                if (!present)
                {
                    if (p != next) return false;
                    continue;
                }
                if (next < p + 3) return false;
                int mode = packet[p];
                int length = BitConverter.ToUInt16(packet, p + 1);
                p += 3;
                if (length > info[at + PortableLayout.Capacity] || length % stride != 0 || next - p > length)
                    return false;
                int elements = length / stride;
                if (mode == 0)
                {
                    if (next - p != length) return false;
                    if (length != 0) Buffer.BlockCopy(packet, p, data, offset, length);
                }
                else if (mode == 1)
                {
                    if (next - p != stride) return false;
                    Buffer.BlockCopy(packet, p, data, offset, stride);
                    for (int n = stride; n < length; n *= 2)
                        Buffer.BlockCopy(data, offset, data, offset + n, Mathf.Min(n, length - n));
                }
                else if (mode == 2)
                {
                    if (bits == 32 || next - p != (elements * PortableLayout.Width(type, stride, bits) + 7) / 8 ||
                        !Unpack(info, at, packet, p * 8, bits, data, offset, length)) return false;
                }
                else if (mode == 3)
                {
                    if (type != 10 || next - p < 5) return false;
                    int width = packet[p];
                    if (width < 1 || width > 32 || next - p != 5 + (elements * width + 7) / 8) return false;
                    int min = BitConverter.ToInt32(packet, p + 1);
                    int read = (p + 5) * 8;
                    for (int j = 0; j < length; j += 4)
                    {
                        PortableWire.PutInt(data, offset + j, min + PortableWire.ReadBits(packet, read, width));
                        read += width;
                    }
                }
                else if (mode == 4)
                {
                    if (p == next) return false;
                    int entries = packet[p++];
                    if (entries < 2 || entries > 16) return false;
                    int width = entries <= 2 ? 1 : entries <= 4 ? 2 : entries <= 8 ? 3 : 4;
                    if (next - p != entries * stride + (elements * width + 7) / 8) return false;
                    int read = (p + entries * stride) * 8;
                    for (int j = 0; j < length; j += stride)
                    {
                        int index = PortableWire.ReadBits(packet, read, width);
                        if (index >= entries) return false;
                        Buffer.BlockCopy(packet, p + index * stride, data, offset + j, stride);
                        read += width;
                    }
                }
                else return false;
                if (!PortableWire.Valid(type, data, offset, length)) return false;
                lengths[i] = length;
                p = next;
            }
            return p == end;
        }

        private static bool Unpack(int[] info, int at, byte[] packet, int bit, int bits,
            byte[] data, int offset, int length)
        {
            int end = offset + length;
            if (bits == 1)
            {
                for (int j = offset; j < end; j++)
                {
                    data[j] = (byte)((packet[bit >> 3] >> (bit & 7)) & 1);
                    bit++;
                }
                return true;
            }
            if (bits == 32)
            {
                if ((bit & 7) == 0) Buffer.BlockCopy(packet, bit >> 3, data, offset, length);
                else for (int j = offset; j < end; j += 4)
                {
                    PortableWire.PutInt(data, j, PortableWire.ReadBits(packet, bit, 32));
                    bit += 32;
                }
                return true;
            }
            if (info[at + PortableLayout.Stride] == 16)
            {
                for (int j = offset; j < end; j += 16)
                {
                    Quaternion q = PortableWire.Rotation(packet, bit, bits);
                    if (Quaternion.Dot(q, q) < 0.5f) return false;
                    for (int c = 0; c < 4; c++)
                        PortableWire.PutInt(data, j + c * 4, BitConverter.SingleToInt32Bits(q[c]));
                    bit += 2 + bits * 3;
                }
                return true;
            }
            float min = BitConverter.Int32BitsToSingle(info[at + PortableLayout.Minimum]);
            float max = BitConverter.Int32BitsToSingle(info[at + PortableLayout.Maximum]);
            float step = (max - min) / ((1 << bits) - 1);
            for (int j = offset; j < end; j += 4)
            {
                float value = min + PortableWire.ReadBits(packet, bit, bits) * step;
                if (float.IsInfinity(value)) return false;
                PortableWire.PutInt(data, j, BitConverter.SingleToInt32Bits(value));
                bit += bits;
            }
            return true;
        }
    }
}
