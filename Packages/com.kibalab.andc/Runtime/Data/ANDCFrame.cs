using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace K13A.ANDC
{
    public sealed class ANDCFrame
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal byte[] Data { get; private set; }
        internal int[] Lengths { get; private set; }
        public ANDCSchema Schema { get; }

        public ANDCFrame(ANDCSchema schema)
        {
            Schema = schema ?? throw new ArgumentNullException(nameof(schema));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
            Data = new byte[schema.Capacity];
            Lengths = new int[schema.Count];
            Clear();
        }

        internal void SwapWith(ANDCFrame other)
        {
            (Data, other.Data) = (other.Data, Data);
            (Lengths, other.Lengths) = (other.Lengths, Lengths);
        }

        public void Clear() => Array.Fill(Lengths, -1);
        public void Remove(int field) => Lengths[field] = -1;
        public bool Has(int field) => Lengths[field] >= 0;

        public ReadOnlySpan<byte> Bytes(int field) => !Has(field) ? default :
            new ReadOnlySpan<byte>(Data, Schema.Fields[field].Offset, Lengths[field]);

        public bool TrySetBytes(int field, ReadOnlySpan<byte> bytes)
        {
            if ((uint)field >= Schema.Count) return false;
            ref readonly var layout = ref Schema.Fields[field];
            if (!Valid(layout, bytes)) return false;
            bytes.CopyTo(Data.AsSpan(layout.Offset));
            Lengths[field] = bytes.Length;
            return true;
        }

        public bool TrySet<T>(int field, T value) where T : unmanaged
        {
            if ((uint)field >= Schema.Count || Schema[field].type != Scalar<T>()) return false;
            ref readonly var layout = ref Schema.Fields[field];
            MemoryMarshal.Write(Data.AsSpan(layout.Offset), ref value);
            Lengths[field] = layout.Size;
            return true;
        }

        public bool TryGet<T>(int field, out T value) where T : unmanaged
        {
            value = default;
            if ((uint)field >= Schema.Count || !Has(field) || Schema[field].type != Scalar<T>()) return false;
            value = MemoryMarshal.Read<T>(Bytes(field));
            return true;
        }

        public bool TrySetArray<T>(int field, ReadOnlySpan<T> values) where T : unmanaged =>
            (uint)field < Schema.Count && Schema[field].type == ArrayType<T>() &&
            TrySetBytes(field, MemoryMarshal.AsBytes(values));

        public bool TrySetArray<T>(int field, T[] values) where T : unmanaged =>
            values != null && TrySetArray<T>(field, values.AsSpan());

        public bool TryGetArray<T>(int field, out ReadOnlySpan<T> values) where T : unmanaged
        {
            values = default;
            if ((uint)field >= Schema.Count || !Has(field) || Schema[field].type != ArrayType<T>()) return false;
            values = MemoryMarshal.Cast<byte, T>(Bytes(field));
            return true;
        }

        public bool TrySetString(int field, string value)
        {
            if ((uint)field >= Schema.Count || Schema[field].type != FieldType.UTF8String) return false;
            value ??= string.Empty;
            ref readonly var layout = ref Schema.Fields[field];
            try
            {
                if (value.Length > layout.Size || Utf8.GetByteCount(value) > layout.Size) return false;
                Lengths[field] = Utf8.GetBytes(value, 0, value.Length, Data, layout.Offset);
                return true;
            }
            catch (EncoderFallbackException) { return false; }
        }

        public string GetString(int field)
        {
            if (!Has(field) || Schema[field].type != FieldType.UTF8String) return null;
            return Utf8.GetString(Data, Schema.Fields[field].Offset, Lengths[field]);
        }

        public bool TrySetStrings(int field, string[] values)
        {
            if ((uint)field >= Schema.Count || Schema[field].type != FieldType.UTF8StringArray ||
                values == null || values.Length > (Schema.Fields[field].Size - 2) / 2) return false;
            ref readonly var layout = ref Schema.Fields[field];
            int length = 2 + 2 * values.Length;
            try
            {
                foreach (var item in values)
                {
                    if (item == null) continue;
                    if (item.Length > layout.Size - length) return false;
                    length += Utf8.GetByteCount(item);
                    if (length > layout.Size) return false;
                }
            }
            catch (EncoderFallbackException) { return false; }
            int cursor = layout.Offset;
            Wire.Put16(Data, cursor, values.Length);
            cursor += 2;
            foreach (var item in values)
            {
                int byteCount = item == null ? 0 : Utf8.GetBytes(item, 0, item.Length, Data, cursor + 2);
                Wire.Put16(Data, cursor, byteCount);
                cursor += 2 + byteCount;
            }
            Lengths[field] = length;
            return true;
        }

        public string[] GetStrings(int field)
        {
            if (!Has(field) || Schema[field].type != FieldType.UTF8StringArray) return null;
            int cursor = Schema.Fields[field].Offset;
            var values = new string[Wire.U16(Data, cursor)];
            cursor += 2;
            for (int i = 0; i < values.Length; i++)
            {
                int length = Wire.U16(Data, cursor);
                values[i] = Utf8.GetString(Data, cursor + 2, length);
                cursor += 2 + length;
            }
            return values;
        }

        private static FieldType Scalar<T>() where T : unmanaged
        {
            if (typeof(T) == typeof(bool)) return FieldType.Bool;
            if (typeof(T) == typeof(int)) return FieldType.Int32;
            if (typeof(T) == typeof(float)) return FieldType.Float32;
            if (typeof(T) == typeof(Vector2)) return FieldType.Vector2;
            if (typeof(T) == typeof(Vector3)) return FieldType.Vector3;
            if (typeof(T) == typeof(Quaternion)) return FieldType.Quaternion;
            return 0;
        }

        private static FieldType ArrayType<T>() where T : unmanaged
        {
            if (typeof(T) == typeof(byte)) return FieldType.RawBytes;
            var scalar = Scalar<T>();
            return scalar == 0 ? 0 : scalar + 8;
        }

        internal static bool Valid(in Layout layout, ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > layout.Size || bytes.Length % layout.Stride != 0 ||
                (!layout.Variable && bytes.Length != layout.Size))
                return false;
            if (layout.Scalar == FieldType.Bool)
            {
                foreach (byte value in bytes)
                    if (value > 1) return false;
            }
            if (layout.Scalar != FieldType.UTF8String) return true;
            if (layout.Field.type == FieldType.UTF8String) return ValidUtf8(bytes);
            if (bytes.Length < 2) return false;
            int count = bytes[0] | (bytes[1] << 8);
            int cursor = 2;
            for (int i = 0; i < count; i++)
            {
                if (cursor + 2 > bytes.Length) return false;
                int size = bytes[cursor] | (bytes[cursor + 1] << 8);
                cursor += 2;
                if (size > bytes.Length - cursor || !ValidUtf8(bytes.Slice(cursor, size))) return false;
                cursor += size;
            }
            return cursor == bytes.Length;
        }

        private static bool ValidUtf8(ReadOnlySpan<byte> data)
        {
            for (int i = 0; i < data.Length;)
            {
                int first = data[i++];
                if (first < 128) continue;
                if (first < 0xc2 || first > 0xf4) return false;
                int extra = first switch
                {
                    < 0xe0 => 1,
                    < 0xf0 => 2,
                    _ => 3
                };
                if (i + extra > data.Length) return false;
                int second = data[i];
                if ((first == 0xe0 && second < 0xa0) || (first == 0xed && second >= 0xa0) ||
                    (first == 0xf0 && second < 0x90) || (first == 0xf4 && second >= 0x90)) return false;
                while (extra-- > 0)
                    if ((data[i++] & 0xc0) != 0x80) return false;
            }
            return true;
        }
    }
}
