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
        internal static int U16(byte[] buffer, int offset) => buffer[offset] | (buffer[offset + 1] << 8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint U32(byte[] buffer, int offset) =>
            (uint)(buffer[offset] | (buffer[offset + 1] << 8)
                | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Put16(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Put32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float Float(byte[] buffer, int offset) =>
            BitConverter.Int32BitsToSingle((int)U32(buffer, offset));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void PutFloat(byte[] buffer, int offset, float value) =>
            Put32(buffer, offset, (uint)BitConverter.SingleToInt32Bits(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Pack(byte[] buffer, ref int bit, uint value, int width)
        {
            int offset = bit >> 3;
            int shift = bit & 7;
            int spanBits = width + shift;
            ulong data = (ulong)value << shift;
            if (shift == 0) buffer[offset] = (byte)data;
            else buffer[offset] |= (byte)data;
            if (spanBits > 8) buffer[offset + 1] = (byte)(data >> 8);
            if (spanBits > 16) buffer[offset + 2] = (byte)(data >> 16);
            if (spanBits > 24) buffer[offset + 3] = (byte)(data >> 24);
            if (spanBits > 32) buffer[offset + 4] = (byte)(data >> 32);
            bit += width;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint Unpack(byte[] buffer, ref int bit, int width)
        {
            int offset = bit >> 3;
            int shift = bit & 7;
            int spanBits = width + shift;
            ulong data = buffer[offset];
            if (spanBits > 8) data |= (uint)buffer[offset + 1] << 8;
            if (spanBits > 16) data |= (uint)buffer[offset + 2] << 16;
            if (spanBits > 24) data |= (uint)buffer[offset + 3] << 24;
            if (spanBits > 32) data |= (ulong)buffer[offset + 4] << 32;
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
