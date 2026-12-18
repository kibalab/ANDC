using System;
using UnityEngine;

namespace K13A.ANDC
{
    internal static class RotationCorrections
    {
        internal static int Write(ReadOnlySpan<Quaternion> rotations, ReadOnlySpan<Quaternion> decoded,
            float[] errors, byte[] packet, int start, int slots, float threshold)
        {
            float limit = Mathf.Sin(Mathf.Max(0, threshold) * Mathf.Deg2Rad * 0.5f);
            for (int i = 0; i < rotations.Length; i++)
            {
                Quaternion delta = Quaternion.Inverse(decoded[i]) * rotations[i].normalized;
                errors[i] = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z;
            }
            int count = 0;
            while (count < slots)
            {
                int joint = -1;
                float largest = limit * limit;
                for (int i = 0; i < errors.Length; i++)
                {
                    if (errors[i] <= largest) continue;
                    joint = i;
                    largest = errors[i];
                }
                if (joint < 0) break;
                errors[joint] = 0;
                Vector3 v = ANDCCodec.Project(Quaternion.Inverse(decoded[joint]) * rotations[joint].normalized);
                if (!TryWrite(packet, start + count * 4, joint, v)) continue;
                count++;
            }
            return count;
        }

        internal static bool TryWrite(byte[] packet, int offset, int joint, Vector3 v)
        {
            float peak = Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));
            int band = 0;
            while (band < 3 && peak > Range(band)) band++;
            float scale = 127f / Range(band);
            if (peak * scale <= 0.5f) return false;
            packet[offset] = (byte)(joint | (band << 6));
            for (int j = 0; j < 3; j++)
                packet[offset + 1 + j] = (byte)(128 + Mathf.Clamp(Mathf.RoundToInt(v[j] * scale), -127, 127));
            return true;
        }

        internal static bool Apply(Span<Quaternion> decoded, byte[] packet, int start, int count)
        {
            ulong seen = 0;
            for (int i = 0; i < count; i++)
            {
                int offset = start + 4 * i;
                int joint = packet[offset] & 63;
                if (joint >= decoded.Length || (seen & (1UL << joint)) != 0) return false;
                seen |= 1UL << joint;
                if (packet[offset + 1] == 0 || packet[offset + 2] == 0 || packet[offset + 3] == 0) return false;
                decoded[joint] *= Delta(packet, offset);
            }
            return true;
        }

        internal static Quaternion Delta(byte[] packet, int offset)
        {
            var v = new Vector3(packet[offset + 1] - 128, packet[offset + 2] - 128, packet[offset + 3] - 128);
            return ANDCCodec.Unproject(v * (Range(packet[offset] >> 6) / 127f));
        }

        private static float Range(int band) => band switch
        {
            0 => 1f / 64,
            1 => 1f / 8,
            2 => 0.5f,
            _ => 4f
        };
    }
}
