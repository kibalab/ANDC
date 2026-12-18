using System;
using System.Runtime.CompilerServices;

namespace K13A.ANDC
{
    internal static class Wire
    {
        internal const uint Magic = 0x43444e41;
        internal const int LengthOffset = 12;
        internal const int FlagsOffset = 14;
        internal const int CountOffset = 15;
        internal const int HeaderSize = 16;
        internal const int MinPrecision = 2;
        internal const int MaxPrecision = 24;
        internal const int PrecisionMask = 63;
        internal const int RawFlag = 64;
        internal const int PresenceFlag = 128;

        private static readonly uint[] CrcTable = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint c = i;
                for (int j = 0; j < 8; j++)
                    c = (c & 1) != 0 ? (c >> 1) ^ 0xedb88320u : c >> 1;
                table[i] = c;
            }
            return table;
        }

        internal static uint Crc(byte[] buffer, int start, int end)
        {
            uint crc = uint.MaxValue;
            for (int i = start; i < end; i++) crc = CrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            return ~crc;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int U16(byte[] b, int p) => b[p] | (b[p + 1] << 8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint U32(byte[] b, int p) =>
            (uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Put16(byte[] b, int p, int v)
        {
            b[p] = (byte)v;
            b[p + 1] = (byte)(v >> 8);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Put32(byte[] b, int p, uint v)
        {
            b[p] = (byte)v;
            b[p + 1] = (byte)(v >> 8);
            b[p + 2] = (byte)(v >> 16);
            b[p + 3] = (byte)(v >> 24);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float Float(byte[] b, int p) => BitConverter.Int32BitsToSingle((int)U32(b, p));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void PutFloat(byte[] b, int p, float v) => Put32(b, p, (uint)BitConverter.SingleToInt32Bits(v));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Pack(byte[] b, ref int bit, uint v, int width)
        {
            int p = bit >> 3;
            int shift = bit & 7;
            int n = width + shift;
            ulong data = (ulong)v << shift;
            if (shift == 0) b[p] = (byte)data;
            else b[p] |= (byte)data;
            if (n > 8) b[p + 1] = (byte)(data >> 8);
            if (n > 16) b[p + 2] = (byte)(data >> 16);
            if (n > 24) b[p + 3] = (byte)(data >> 24);
            if (n > 32) b[p + 4] = (byte)(data >> 32);
            bit += width;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint Unpack(byte[] b, ref int bit, int width)
        {
            int p = bit >> 3;
            int shift = bit & 7;
            int n = width + shift;
            ulong data = b[p];
            if (n > 8) data |= (uint)b[p + 1] << 8;
            if (n > 16) data |= (uint)b[p + 2] << 16;
            if (n > 24) data |= (uint)b[p + 3] << 24;
            if (n > 32) data |= (ulong)b[p + 4] << 32;
            bit += width;
            return (uint)(data >> shift) & (uint.MaxValue >> (32 - width));
        }

        internal static int Width(uint value)
        {
            int bits = 1;
            while ((value >>= 1) != 0) bits++;
            return bits;
        }
    }
}
