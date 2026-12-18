using System;

namespace K13A.ANDC
{
    internal static class CompactScales
    {
        internal static int Pack(byte[] packet, int offset, int bytes, int count)
        {
            int min = 255, max = 0;
            for (int i = 0; i < count; i++)
            {
                min = Math.Min(min, packet[offset + i]);
                max = Math.Max(max, packet[offset + i]);
            }
            for (int saved = Math.Min(3, count - 2); saved > 0; saved--)
            {
                int width = 8 * (count - saved - 1) / count;
                if (max - min >= 1 << width) continue;
                ulong codes = 0;
                for (int i = 0; i < count; i++)
                    codes |= (ulong)(packet[offset + i] - min) << (i * width);
                packet[offset] = (byte)min;
                for (int i = 1; i < count - saved; i++)
                {
                    packet[offset + i] = (byte)codes;
                    codes >>= 8;
                }
                Buffer.BlockCopy(packet, offset + count, packet, offset + count - saved, bytes - count);
                return bytes - saved;
            }
            return bytes;
        }

        internal static bool Unpack(byte[] packet, int offset, int saved, int count, byte[] result, int size)
        {
            if (count < saved + 2 || packet[offset] == 0) return false;
            int width = 8 * (count - saved - 1) / count;
            int bit = (offset + 1) * 8;
            for (int i = 0; i < count; i++)
            {
                uint value = packet[offset] + Wire.Unpack(packet, ref bit, width);
                if (value > 255) return false;
                result[i] = (byte)value;
            }
            Buffer.BlockCopy(packet, offset + count - saved, result, count, size - count);
            return true;
        }
    }
}
