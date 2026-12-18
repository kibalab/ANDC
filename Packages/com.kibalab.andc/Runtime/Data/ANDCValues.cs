using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace K13A.ANDC
{
    public static class ANDCValues
    {
        private static bool Matches(ANDCFrame frame, int index, int size) =>
            frame != null && (uint)index < frame.Schema.Count &&
            frame.Schema[index].type == FieldType.Float32Array && frame.Schema[index].capacity == size;

        public static bool TrySetColor(this ANDCFrame frame, int index, Color color)
        {
            if (!Matches(frame, index, 4)) return false;
            Span<float> values = stackalloc float[] { color.r, color.g, color.b, color.a };
            return frame.TrySetArray<float>(index, values);
        }

        public static bool TryGetColor(this ANDCFrame frame, int index, out Color color)
        {
            color = default;
            if (!Matches(frame, index, 4) || frame.Bytes(index).Length != 16) return false;
            color = MemoryMarshal.Read<Color>(frame.Bytes(index));
            return true;
        }

        public static bool TrySetMatrix(this ANDCFrame frame, int index, Matrix4x4 matrix, bool tryTrs = false)
        {
            if (!Matches(frame, index, 16)) return false;
            Span<float> values = stackalloc float[16];
            MemoryMarshal.Write(MemoryMarshal.AsBytes(values), ref matrix);
            if (tryTrs && frame.Schema[index].policy == CompressionPolicy.Lossless && matrix.ValidTRS())
            {
                Vector3 t = matrix.GetColumn(3);
                var q = matrix.rotation;
                var s = matrix.lossyScale;
                var result = Matrix4x4.TRS(t, q, s);
                Span<float> check = stackalloc float[16];
                MemoryMarshal.Write(MemoryMarshal.AsBytes(check), ref result);
                if (MemoryMarshal.AsBytes(values).SequenceEqual(MemoryMarshal.AsBytes(check)))
                {
                    Span<float> trs = stackalloc float[] { t.x, t.y, t.z, q.x, q.y, q.z, q.w, s.x, s.y, s.z };
                    return frame.TrySetArray<float>(index, trs);
                }
            }
            return frame.TrySetArray<float>(index, values);
        }

        public static bool TryGetMatrix(this ANDCFrame frame, int index, out Matrix4x4 matrix)
        {
            matrix = default;
            if (!Matches(frame, index, 16) || !frame.TryGetArray<float>(index, out var v)) return false;
            if (v.Length == 16)
            {
                matrix = MemoryMarshal.Read<Matrix4x4>(frame.Bytes(index));
                return true;
            }
            if (v.Length != 10 || frame.Schema[index].policy != CompressionPolicy.Lossless) return false;
            var q = new Quaternion(v[3], v[4], v[5], v[6]);
            if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < .0001f)) return false;
            matrix = Matrix4x4.TRS(new Vector3(v[0], v[1], v[2]), q, new Vector3(v[7], v[8], v[9]));
            return true;
        }
    }
}
