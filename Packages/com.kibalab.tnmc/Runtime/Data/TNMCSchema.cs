using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace K13A.TNMC
{
    public enum FieldType : byte
    {
        Bool = 1, Int32, Float32, Vector2, Vector3, Quaternion, UTF8String, RawBytes,
        BoolArray, Int32Array, Float32Array, Vector2Array, Vector3Array, QuaternionArray, UTF8StringArray
    }

    public enum CompressionPolicy : byte { Lossless, ErrorBounded, FixedBudget }

    public enum DecoderTarget : byte { Cpu, Gpu, Portable }

    [Serializable]
    public struct TNMCField
    {
        public string key;
        public FieldType type;
        public int capacity;
        public CompressionPolicy policy;
        public float minimum;
        public float maximum;
        public float tolerance;
        public int bits;
        public TNMCVectorModel model;

        public TNMCField(string key, FieldType type, int capacity = 1)
        {
            this.key = key;
            this.type = type;
            this.capacity = capacity;
            policy = CompressionPolicy.Lossless;
            minimum = 0;
            maximum = 1;
            tolerance = 0.001f;
            bits = 12;
            model = null;
        }
    }

    internal readonly struct Layout
    {
        internal readonly TNMCField Field;
        internal readonly FieldType Scalar;
        internal readonly int Offset, Size, Stride, Column, Bits;
        internal bool Variable => Column >= 0;
        internal bool Lossy => Field.policy != CompressionPolicy.Lossless;

        internal Layout(TNMCField field, int offset, int column)
        {
            if (field.type < FieldType.Bool || field.type > FieldType.UTF8StringArray ||
                field.policy > CompressionPolicy.FixedBudget)
                throw new ArgumentException("Invalid field type or policy: " + field.key);

            Offset = offset;
            Column = field.type >= FieldType.UTF8String ? column : -1;
            Scalar = field.type >= FieldType.BoolArray ? field.type - 8 : field.type;
            Stride = Scalar switch
            {
                FieldType.Int32 or FieldType.Float32 => 4,
                FieldType.Vector2 => 8,
                FieldType.Vector3 => 12,
                FieldType.Quaternion => 16,
                _ => 1
            };
            if (Column < 0) field.capacity = 1;
            if (field.capacity < (field.type == FieldType.UTF8StringArray ? 2 : 1) ||
                field.capacity > 65535 / Stride)
                throw new ArgumentException("Invalid capacity: " + field.key);
            Size = Stride * field.capacity;
            Bits = Scalar == FieldType.Bool ? 1 : 32;
            if (field.policy != CompressionPolicy.Lossless)
            {
                if (Scalar < FieldType.Float32 || Scalar > FieldType.Quaternion)
                    throw new ArgumentException("Only floating-point values may use lossy compression: " + field.key);
                bool rotation = Scalar == FieldType.Quaternion;
                if (!rotation && (!(field.maximum > field.minimum) ||
                    float.IsInfinity(field.maximum - field.minimum)))
                    throw new ArgumentException("Invalid quantization range: " + field.key);
                if (field.policy == CompressionPolicy.FixedBudget)
                {
                    if (field.bits < 2 || field.bits > 24)
                        throw new ArgumentException("Use 2 to 24 bits per component: " + field.key);
                    Bits = field.bits;
                }
                else
                {
                    if (!(field.tolerance > 0) || float.IsInfinity(field.tolerance))
                        throw new ArgumentException("Invalid tolerance: " + field.key);
                    double steps = rotation ? 300.0 / field.tolerance :
                        ((double)field.maximum - field.minimum) / (2 * field.tolerance);
                    int bits = 2;
                    while (bits <= 24 && ((1 << bits) - 1) < steps) bits++;
                    Bits = bits <= 24 ? bits : 32;
                }
            }
            Field = field;
        }

        internal int Precision(int cap) => Field.policy == CompressionPolicy.FixedBudget ? Math.Min(cap, Bits) : Bits;

        internal int ScalarBits(int cap)
        {
            if (Scalar == FieldType.Bool) return 1;
            int precision = Precision(cap);
            if (precision == 32) return Stride * 8;
            return Scalar == FieldType.Quaternion ? 2 + 3 * precision : precision * (Stride / 4);
        }
    }

    public sealed class TNMCSchema
    {
        internal readonly Layout[] Fields;
        internal readonly int[] FixedBits = new int[25];
        internal readonly int Columns;
        internal readonly int RawFixedBits;
        internal readonly int Capacity;
        internal readonly bool Adjustable;
        public DecoderTarget Target { get; }
        public ulong Fingerprint { get; }
        public int Count => Fields.Length;
        public int MaxPacketSize { get; }
        public TNMCField this[int index] => Fields[index].Field;

        public TNMCSchema(params TNMCField[] fields) : this(DecoderTarget.Cpu, fields) { }

        public TNMCSchema(DecoderTarget target, params TNMCField[] fields)
        {
            if (target > DecoderTarget.Portable || fields == null || fields.Length < 1 || fields.Length > 256)
                throw new ArgumentException("Expected a decoder target and 1 to 256 fields.");
            Target = target;
            Fields = new Layout[fields.Length];
            var keys = new HashSet<string>(StringComparer.Ordinal);
            int variableBytes = 0;
            using var definition = new MemoryStream();
            using var writer = new BinaryWriter(definition, new UTF8Encoding(false, true), true);
            writer.Write((byte)target);
            for (int i = 0; i < fields.Length; i++)
            {
                var f = fields[i];
                if (string.IsNullOrWhiteSpace(f.key) || !keys.Add(f.key))
                    throw new ArgumentException("Each field needs a unique key: " + f.key);
                var layout = new Layout(f, Capacity, Columns);
                Fields[i] = layout;
                Capacity += layout.Size;
                if (layout.Variable)
                {
                    Columns++;
                    variableBytes += layout.Size + 5;
                }
                else
                {
                    RawFixedBits += layout.Scalar == FieldType.Bool ? 1 : layout.Size * 8;
                    for (int cap = 2; cap <= 24; cap++) FixedBits[cap] += layout.ScalarBits(cap);
                }
                Adjustable |= f.policy == CompressionPolicy.FixedBudget;
                writer.Write(f.key);
                writer.Write((byte)f.type);
                writer.Write(layout.Size);
                writer.Write((byte)f.policy);
                writer.Write(layout.Bits);
                if (layout.Lossy && layout.Scalar != FieldType.Quaternion)
                {
                    writer.Write(f.minimum);
                    writer.Write(f.maximum);
                }
                if (f.policy == CompressionPolicy.ErrorBounded) writer.Write(f.tolerance);
                writer.Write((bool)f.model);
                if (f.model)
                {
                    if (target == DecoderTarget.Portable || f.policy != CompressionPolicy.ErrorBounded ||
                        f.type < FieldType.Float32Array || f.type > FieldType.QuaternionArray ||
                        f.model.Rotations != (f.type == FieldType.QuaternionArray) || f.model.InputBytes != layout.Size)
                        throw new ArgumentException("Use a matching, error-bounded vector model and CPU or GPU target: " + f.key);
                    writer.Write(f.model.Fingerprint);
                }
            }
            MaxPacketSize = TNMCStream.Overhead + (Count + 7) / 8 + (RawFixedBits + 7) / 8 + variableBytes;
            if (MaxPacketSize > ushort.MaxValue)
                throw new ArgumentException("Split this schema into packets of at most 65535 bytes.");
            writer.Flush();
            using var hash = SHA256.Create();
            var digest = hash.ComputeHash(definition.GetBuffer(), 0, (int)definition.Length);
            for (int i = 0; i < 8; i++) Fingerprint |= (ulong)digest[i] << (8 * i);
        }

        public int FieldOffset(int index) => Fields[index].Offset;
        public int FieldCapacity(int index) => Fields[index].Size;
        public int FieldBits(int index) => Fields[index].Bits;
        public int RawCapacity => Capacity;

        public int IndexOf(string key)
        {
            for (int i = 0; i < Fields.Length; i++)
                if (Fields[i].Field.key == key) return i;
            return -1;
        }
    }
}
