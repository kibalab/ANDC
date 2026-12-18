using System;
using UnityEngine;

namespace K13A.ANDC
{
    internal static class Quantization
    {
        private const float Extent = 0.7071067811865475f;

        internal static bool Encode(in Layout layout, int width, byte[] data, int start, int length,
            byte[] packet, ref int bit)
        {
            int end = start + length;
            if (layout.Scalar == FieldType.Bool)
            {
                for (int i = start; i < end; i++) Wire.Pack(packet, ref bit, data[i], 1);
                return true;
            }
            if (width == 32)
            {
                for (int i = start; i < end; i += 4) Wire.Pack(packet, ref bit, Wire.U32(data, i), 32);
                return true;
            }
            if (layout.Scalar == FieldType.Quaternion)
            {
                for (int i = start; i < end; i += 16)
                    if (!PackRotation(data, i, packet, ref bit, width, layout.Field)) return false;
                return true;
            }
            float min = layout.Field.minimum;
            float max = layout.Field.maximum;
            uint mask = (1u << width) - 1;
            float step = (max - min) / mask;
            double scale = mask / ((double)max - min);
            bool bounded = layout.Field.policy == CompressionPolicy.ErrorBounded;
            for (int i = start; i < end; i += 4)
            {
                float v = Wire.Float(data, i);
                if (!(v >= min && v <= max)) return false;
                uint code = (uint)(((double)v - min) * scale + 0.5);
                float decoded = min + code * step;
                if (float.IsInfinity(decoded) ||
                    (bounded && !(Math.Abs((double)v - decoded) <= layout.MaxComponentError(v))))
                    return false;
                Wire.Pack(packet, ref bit, code, width);
            }
            return true;
        }

        internal static bool Decode(in Layout layout, int width, byte[] packet, ref int bit,
            byte[] data, int start, int length)
        {
            int end = start + length;
            if (layout.Scalar == FieldType.Bool)
            {
                for (int i = start; i < end; i++) data[i] = (byte)Wire.Unpack(packet, ref bit, 1);
                return true;
            }
            if (width == 32)
            {
                for (int i = start; i < end; i += 4) Wire.Put32(data, i, Wire.Unpack(packet, ref bit, 32));
                return true;
            }
            if (layout.Scalar == FieldType.Quaternion)
            {
                for (int i = start; i < end; i += 16)
                {
                    if (!ReadRotation(packet, ref bit, width, out Quaternion q)) return false;
                    Wire.PutFloat(data, i, q.x);
                    Wire.PutFloat(data, i + 4, q.y);
                    Wire.PutFloat(data, i + 8, q.z);
                    Wire.PutFloat(data, i + 12, q.w);
                }
                return true;
            }
            float min = layout.Field.minimum;
            float step = (layout.Field.maximum - min) / ((1u << width) - 1);
            for (int i = start; i < end; i += 4)
            {
                float value = min + Wire.Unpack(packet, ref bit, width) * step;
                if (float.IsInfinity(value)) return false;
                Wire.PutFloat(data, i, value);
            }
            return true;
        }

        private static bool PackRotation(byte[] data, int offset, byte[] packet,
            ref int bit, int width, ANDCField field)
        {
            var q = new Quaternion(Wire.Float(data, offset), Wire.Float(data, offset + 4),
                Wire.Float(data, offset + 8), Wire.Float(data, offset + 12));
            if (!(Mathf.Abs(Quaternion.Dot(q, q) - 1) < 0.0001f)) return false;
            int largest = 0;
            for (int i = 1; i < 4; i++)
                if (Mathf.Abs(q[i]) > Mathf.Abs(q[largest])) largest = i;
            float sign = q[largest] < 0 ? -1 : 1;
            int begin = bit;
            Wire.Pack(packet, ref bit, (uint)largest, 2);
            int mask = (1 << width) - 1;
            for (int i = 0; i < 4; i++)
            {
                if (i == largest) continue;
                float unit = 0.5f + sign * q[i] * Extent;
                Wire.Pack(packet, ref bit, (uint)Mathf.Clamp(Mathf.RoundToInt(unit * mask), 0, mask), width);
            }
            if (!ReadRotation(packet, ref begin, width, out Quaternion decoded)) return false;
            if (field.policy == CompressionPolicy.FixedBudget) return true;
            var delta = Quaternion.Inverse(q) * decoded;
            float sin = Mathf.Sqrt(delta.x * delta.x + delta.y * delta.y + delta.z * delta.z);
            return 2f * Mathf.Rad2Deg * Mathf.Atan2(sin, Mathf.Abs(delta.w)) <= field.tolerance;
        }

        private static bool ReadRotation(byte[] packet, ref int bit, int width, out Quaternion q)
        {
            int largest = (int)Wire.Unpack(packet, ref bit, 2);
            q = default;
            float step = 2 * Extent / ((1 << width) - 1);
            for (int i = 0; i < 4; i++)
                if (i != largest) q[i] = Wire.Unpack(packet, ref bit, width) * step - Extent;
            float sum = Quaternion.Dot(q, q);
            if (sum > 1) return false;
            q[largest] = Mathf.Sqrt(1 - sum);
            return true;
        }
    }
}
