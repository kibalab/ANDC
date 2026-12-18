using System;
using UnityEngine;

namespace K13A.TSMP.ANDC
{
    internal static class PortableWire
    {
        public const int Magic = 0x43444e41;

        public static void PutInt(byte[] data, int at, int value)
        {
            data[at] = (byte)(value & 255);
            data[at + 1] = (byte)((value >> 8) & 255);
            data[at + 2] = (byte)((value >> 16) & 255);
            data[at + 3] = (byte)((value >> 24) & 255);
        }

        public static int ReadBits(byte[] b, int bit, int width)
        {
            int pos = bit >> 3;
            int shift = bit & 7;
            int end = shift + width;
            int v = b[pos];
            if (end > 8) v |= b[pos + 1] << 8;
            if (end > 16) v |= b[pos + 2] << 16;
            if (end > 24) v |= b[pos + 3] << 24;
            if (shift != 0) v = (v >> shift) & (-1 ^ (-1 << (32 - shift)));
            if (end > 32) v |= b[pos + 4] << (32 - shift);
            return width == 32 ? v : v & (int.MaxValue >> (31 - width));
        }

        public static void WriteBits(byte[] b, int bit, int width, int value)
        {
            int pos = bit >> 3;
            int shift = bit & 7;
            int end = shift + width;
            int v = value << shift;
            if (shift != 0) v |= b[pos] & ((1 << shift) - 1);
            b[pos] = (byte)(v & 255);
            if (end > 8) b[pos + 1] = (byte)((v >> 8) & 255);
            if (end > 16) b[pos + 2] = (byte)((v >> 16) & 255);
            if (end > 24) b[pos + 3] = (byte)((v >> 24) & 255);
            if (end > 32) b[pos + 4] = (byte)((value >> (32 - shift)) & ((1 << shift) - 1));
        }

        public static Quaternion Rotation(byte[] packet, int bit, int width)
        {
            int largest = ReadBits(packet, bit, 2);
            bit += 2;
            Quaternion q = new Quaternion(0f, 0f, 0f, 0f);
            float step = 1.41421356237f / ((1 << width) - 1);
            for (int j = 0; j < 4; j++)
            {
                if (j == largest) continue;
                q[j] = ReadBits(packet, bit, width) * step - 0.70710678118f;
                bit += width;
            }
            float sum = Quaternion.Dot(q, q);
            if (sum > 1f) return new Quaternion(0f, 0f, 0f, 0f);
            q[largest] = Mathf.Sqrt(1f - sum);
            return q;
        }

        public static bool Valid(int type, byte[] data, int pos, int length)
        {
            int end = pos + length;
            if (type == 1 || type == 9)
            {
                for (int i = pos; i < end; i++) if (data[i] > 1) return false;
            }
            if (type == 7) return ValidUtf8(data, pos, end);
            if (type != 15) return true;
            if (length < 2) return false;
            int count = BitConverter.ToUInt16(data, pos);
            pos += 2;
            for (int i = 0; i < count; i++)
            {
                if (pos + 2 > end) return false;
                int size = BitConverter.ToUInt16(data, pos);
                pos += 2;
                if (pos + size > end || !ValidUtf8(data, pos, pos + size)) return false;
                pos += size;
            }
            return pos == end;
        }

        private static bool ValidUtf8(byte[] data, int p, int end)
        {
            while (p < end)
            {
                int first = data[p++];
                if (first < 128) continue;
                if (first < 194 || first > 244) return false;
                int n = first < 224 ? 1 : first < 240 ? 2 : 3;
                if (p + n > end) return false;
                int b = data[p];
                if ((first == 224 && b < 160) || (first == 237 && b >= 160) ||
                    (first == 240 && b < 144) || (first == 244 && b >= 144)) return false;
                for (int i = 0; i < n; i++) if ((data[p++] & 192) != 128) return false;
            }
            return true;
        }
    }
}
