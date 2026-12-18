using System;

namespace K13A.ANDC
{
    internal static class CompactScales
    {
        internal static int Pack(byte[] packet, int p, int bytes, int count)
        {
            int min = 255, max = 0;
            for (int i = 0; i < count; i++)
            {
                min = Math.Min(min, packet[p + i]);
                max = Math.Max(max, packet[p + i]);
            }
            for (int saved = Math.Min(3, count - 2); saved > 0; saved--)
            {
                int width = 8 * (count - saved - 1) / count;
                if (max - min >= 1 << width) continue;
                ulong codes = 0;
                for (int i = 0; i < count; i++)
                    codes |= (ulong)(packet[p + i] - min) << (i * width);
                packet[p] = (byte)min;
                for (int i = 1; i < count - saved; i++)
                {
                    packet[p + i] = (byte)codes;
                    codes >>= 8;
                }
                Buffer.BlockCopy(packet, p + count, packet, p + count - saved, bytes - count);
                return bytes - saved;
            }
            return bytes;
        }

        internal static bool Unpack(byte[] packet, int p, int saved, int count, byte[] result, int size)
        {
            if (count < saved + 2 || packet[p] == 0) return false;
            int width = 8 * (count - saved - 1) / count;
            int bit = (p + 1) * 8;
            for (int i = 0; i < count; i++)
            {
                uint value = packet[p] + Wire.Unpack(packet, ref bit, width);
                if (value > 255) return false;
                result[i] = (byte)value;
            }
            Buffer.BlockCopy(packet, p + count - saved, result, count, size - count);
            return true;
        }
    }
}
