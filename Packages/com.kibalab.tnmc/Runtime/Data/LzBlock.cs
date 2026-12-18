using System;

namespace K13A.TNMC
{
    internal sealed class LzBlock
    {
        private readonly int[] _locations = new int[4096];
        private int _generation;

        internal int Encode(byte[] data, int start, int length, byte[] output, int position, int limit)
        {
            if (length < 13 || limit < 9) return 0;
            if (_generation > int.MaxValue - 65536)
            {
                Array.Clear(_locations, 0, _locations.Length);
                _generation = 0;
            }
            int stamp = ++_generation;
            _generation += length;
            int sourceEnd = start + length;
            int anchor = start;
            int p = start;
            int cursor = position;
            int bound = position + limit;
            while (p <= sourceEnd - 12)
            {
                uint word = Wire.U32(data, p);
                uint key = unchecked(word * 2654435761u) >> 20;
                int previous = _locations[key] - stamp + start;
                _locations[key] = stamp + p - start;
                if (previous < start || Wire.U32(data, previous) != word)
                {
                    p++;
                    continue;
                }
                int literals = p - anchor;
                int match = 4;
                while (p + match < sourceEnd - 5 && data[p + match] == data[previous + match]) match++;
                int extra = ExtensionBytes(literals) + ExtensionBytes(match - 4);
                if (cursor + literals + extra + 3 > bound) return 0;
                output[cursor++] = (byte)(Math.Min(15, literals) * 16 + Math.Min(15, match - 4));
                WriteLength(output, ref cursor, literals);
                if (literals > 0) Buffer.BlockCopy(data, anchor, output, cursor, literals);
                cursor += literals;
                Wire.Put16(output, cursor, p - previous);
                cursor += 2;
                WriteLength(output, ref cursor, match - 4);
                p += match;
                anchor = p;
            }
            int tail = sourceEnd - anchor;
            if (cursor + tail + 1 + ExtensionBytes(tail) > bound) return 0;
            output[cursor++] = (byte)(Math.Min(tail, 15) << 4);
            WriteLength(output, ref cursor, tail);
            Buffer.BlockCopy(data, anchor, output, cursor, tail);
            return cursor + tail - position;
        }

        private static int ExtensionBytes(int length) => length < 15 ? 0 : 1 + (length - 15) / 255;

        private static void WriteLength(byte[] output, ref int position, int length)
        {
            if (length < 15) return;
            length -= 15;
            while (length >= 255)
            {
                output[position++] = 255;
                length -= 255;
            }
            output[position++] = (byte)length;
        }

        private static int ReadLength(byte[] data, ref int position, int end, int length)
        {
            if (length != 15) return length;
            int value;
            do
            {
                if (position >= end) return -1;
                value = data[position++];
                length += value;
            } while (value == 255);
            return length;
        }

        internal static bool Decode(byte[] data, int p, int end, byte[] output, int start, int length)
        {
            int limit = start + length;
            int cursor = start;
            while (p < end)
            {
                byte token = data[p++];
                int literals = ReadLength(data, ref p, end, token >> 4);
                if (literals < 0 || literals > end - p || literals > limit - cursor) return false;
                if (literals > 0) Buffer.BlockCopy(data, p, output, cursor, literals);
                p += literals;
                cursor += literals;
                if (p == end) return cursor == limit && literals >= 5 && (token & 15) == 0;
                if (end - p < 2 || limit - cursor < 12) return false;
                int distance = Wire.U16(data, p);
                if (distance == 0 || distance > cursor - start) return false;
                p += 2;
                int match = ReadLength(data, ref p, end, token & 15);
                if (match < 0 || match + 4 > limit - cursor - 5) return false;
                match += 4;
                if (distance >= match) Buffer.BlockCopy(output, cursor - distance, output, cursor, match);
                else
                    for (int i = 0; i < match; i++) output[cursor + i] = output[cursor - distance + i];
                cursor += match;
            }
            return false;
        }
    }
}
