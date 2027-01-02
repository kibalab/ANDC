using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace K13A.ANDC
{
    public enum FieldType : byte
    {
        Bool = 1,
        Int32 = 2,
        Float32 = 3,
        Vector2 = 4,
        Vector3 = 5,
        Quaternion = 6,
        UTF8String = 7,
        RawBytes = 8,
        BoolArray = 9,
        Int32Array = 10,
        Float32Array = 11,
        Vector2Array = 12,
        Vector3Array = 13,
        QuaternionArray = 14,
        UTF8StringArray = 15
    }

    public enum CompressionPolicy : byte { Lossless = 0, ErrorBounded = 1, FixedBudget = 2 }

    public enum ErrorMetric : byte { Component = 0, Relative = 1, Euclidean = 2 }

    public enum DecoderTarget : byte { Cpu = 0, Gpu = 1, Portable = 2 }

    [Serializable]
    public struct ANDCField
    {
        public string key;
        public FieldType type;
        public int capacity;
        public CompressionPolicy policy;
        public float minimum;
        public float maximum;
        public float tolerance;
        public ErrorMetric metric;
        public float absoluteFloor;
        public int bits;
        public ANDCVectorModel model;

        public ANDCField(string key, FieldType type, int capacity = 1)
        {
            this.key = key;
            this.type = type;
            this.capacity = capacity;
            policy = CompressionPolicy.Lossless;
            minimum = 0;
            maximum = 1;
            tolerance = 0.001f;
            metric = ErrorMetric.Component;
            absoluteFloor = 0;
            bits = 12;
            model = null;
        }
    }

    internal readonly struct Layout
    {
        internal readonly ANDCField Field;
        internal readonly FieldType Scalar;
        internal readonly int Offset, Size, Stride, Column, Bits;
        internal bool Variable => Column >= 0;
        internal int Components => Field.type == FieldType.Float32Array ? Field.capacity : Stride / 4;

        internal double MaxComponentError(float value)
        {
            if (Field.metric == ErrorMetric.Relative)
                return Math.Max(Field.absoluteFloor, Math.Abs((double)value) * Field.tolerance);
            if (Field.metric == ErrorMetric.Euclidean)
                return Field.tolerance / Math.Sqrt(Components);
            return Field.tolerance;
        }
        internal bool Lossy => Field.policy != CompressionPolicy.Lossless;

        internal Layout(ANDCField field, int offset, int column, bool boundedCompact = false)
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
            bool learnedBudget = field.model && field.policy == CompressionPolicy.FixedBudget;
            if (field.policy != CompressionPolicy.Lossless && !learnedBudget)
            {
                if (Scalar < FieldType.Float32 || Scalar > FieldType.Quaternion)
                    throw new ArgumentException("Only floating-point values may use lossy compression: " + field.key);
                bool rotation = Scalar == FieldType.Quaternion;
                if (!rotation && (!(field.maximum > field.minimum) ||
                    float.IsInfinity(field.maximum - field.minimum)))
                    throw new ArgumentException("Invalid quantization range: " + field.key);
                if (field.policy == CompressionPolicy.FixedBudget)
                {
                    if (field.bits < Wire.MinPrecision || field.bits > Wire.MaxPrecision)
                        throw new ArgumentException("Use 2 to 24 bits per component: " + field.key);
                    Bits = field.bits;
                }
                else
                {
                    if (!(field.tolerance > 0) || float.IsInfinity(field.tolerance))
                        throw new ArgumentException("Invalid tolerance: " + field.key);
                    double tolerance = field.tolerance;
                    if (field.metric == ErrorMetric.Relative)
                    {
                        double nearest = field.minimum > 0 ? field.minimum : Math.Max(0, -field.maximum);
                        double scale = Math.Max(Math.Abs(field.minimum), Math.Abs(field.maximum));
                        tolerance = Math.Max(field.absoluteFloor, tolerance * Math.Max(nearest, scale * .01));
                    }
                    if (field.metric == ErrorMetric.Euclidean)
                        tolerance /= Math.Sqrt(field.type == FieldType.Float32Array ? field.capacity : Stride / 4);
                    double steps = rotation ? 300.0 / field.tolerance :
                        ((double)field.maximum - field.minimum) / (2 * tolerance);
                    int bits = Wire.MinPrecision;
                    while (bits <= Wire.MaxPrecision && ((1 << bits) - 1) < steps) bits++;
                    Bits = bits <= Wire.MaxPrecision ? bits : 32;
                    if (boundedCompact && rotation && Column < 0) Bits = Math.Max(Bits, 18);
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

    public sealed class ANDCSchema
    {
        internal readonly Layout[] Fields;
        internal readonly int[] FixedBits = new int[Wire.MaxPrecision + 1];
        internal readonly int Columns;
        internal readonly int RawFixedBits;
        internal readonly int Capacity;
        internal readonly bool Adjustable;
        internal int MinimumPrecision => Adjustable ? Wire.MinPrecision : Wire.MaxPrecision;
        public DecoderTarget Target { get; }
        public ulong Fingerprint { get; }
        public int Count => Fields.Length;
        public int MaxPacketSize { get; }
        public int MinPacketSize { get; }
        private readonly ANDCSchema[] _candidates;
        public int CandidateCount => _candidates?.Length ?? 1;
        public ANDCSchema Candidate(int index)
        {
            if ((uint)index >= CandidateCount) throw new ArgumentOutOfRangeException(nameof(index));
            return _candidates == null ? this : _candidates[index];
        }
        public bool IsCompact { get; }
        public bool IsBoundedCompact { get; }
        public int MaxCorrections { get; }
        internal int CompactStart => IsBoundedCompact ? 9 : 8;
        internal int CompactBody => CompactStart + (FixedBits[Wire.MaxPrecision] + 7) / 8;
        internal LatentLayout[] Profiles { get; }
        public ANDCField this[int index] => Fields[index].Field;

        public ANDCSchema(params ANDCField[] fields) : this(DecoderTarget.Cpu, fields) { }

        public ANDCSchema(DecoderTarget target, params ANDCField[] fields) : this(target, false, 0, fields) { }

        public static ANDCSchema Compact(DecoderTarget target, int maxCorrections, params ANDCField[] fields) =>
            new ANDCSchema(target, true, maxCorrections, fields);

        public static ANDCSchema CompactPose(ANDCVectorModel model, int maxCorrections = 1,
            float thresholdDegrees = ANDCCodec.DefaultCorrectionThreshold, DecoderTarget target = DecoderTarget.Gpu)
        {
            if (!model || !model.Rotations) throw new ArgumentException("Use a rotation vector model.", nameof(model));
            return Compact(target, maxCorrections,
                new ANDCField("hips", FieldType.Vector3),
                new ANDCField("rotation", FieldType.Quaternion) { policy = CompressionPolicy.FixedBudget, bits = 18 },
                new ANDCField("joints", FieldType.QuaternionArray, model.InputBytes / 16)
                    { policy = CompressionPolicy.FixedBudget, model = model, tolerance = thresholdDegrees });
        }

        public static ANDCSchema BoundedPose(ANDCVectorModel model, float maxDegrees = 0.25f,
            DecoderTarget target = DecoderTarget.Gpu)
        {
            if (!model || !model.Rotations) throw new ArgumentException("Use a rotation vector model.", nameof(model));
            return BoundedCompact(target, new ANDCField("hips", FieldType.Vector3),
                new ANDCField("rotation", FieldType.Quaternion)
                    { policy = CompressionPolicy.ErrorBounded, tolerance = maxDegrees },
                new ANDCField("joints", FieldType.QuaternionArray, model.InputBytes / 16)
                    { policy = CompressionPolicy.ErrorBounded, model = model, tolerance = maxDegrees });
        }

        public static ANDCSchema BoundedCompact(DecoderTarget target, params ANDCField[] fields) =>
            new ANDCSchema(target, true, 0, fields, true);

        public ANDCSchema WithAlternatives(params ANDCVectorModel[] models)
        {
            if (!IsBoundedCompact || _candidates != null)
                throw new InvalidOperationException("Start with a single Bounded Compact schema.");
            if (models == null || models.Length < 1 || models.Length > 3)
                throw new ArgumentException("Specify one to three additional predictors.", nameof(models));
            var candidates = new ANDCSchema[models.Length + 1];
            candidates[0] = this;
            var fields = Array.ConvertAll(Fields, layout => layout.Field);
            var fingerprints = new HashSet<ulong> { Fingerprint };
            for (int i = 0; i < models.Length; i++)
            {
                fields[Count - 1].model = models[i];
                var candidate = BoundedCompact(Target, fields);
                if (!fingerprints.Add(candidate.Fingerprint))
                    throw new ArgumentException("Duplicate predictor.", nameof(models));
                candidates[i + 1] = candidate;
            }
            fields[Count - 1] = this[Count - 1];
            return new ANDCSchema(Target, true, 0, fields, true, candidates);
        }

        private ANDCSchema(DecoderTarget target, bool compact, int maxCorrections, ANDCField[] fields,
            bool bounded = false, ANDCSchema[] candidates = null)
        {
            if (target > DecoderTarget.Portable || fields == null || fields.Length < 1 || fields.Length > 256)
                throw new ArgumentException("Expected a decoder target and 1 to 256 fields.");
            Target = target;
            IsCompact = compact;
            IsBoundedCompact = bounded;
            MaxCorrections = maxCorrections;
            Fields = new Layout[fields.Length];
            var keys = new HashSet<string>(StringComparer.Ordinal);
            int variableBytes = 0;
            using var definition = new MemoryStream();
            using var writer = new BinaryWriter(definition, new UTF8Encoding(false, true), true);
            if (compact)
            {
                if (target == DecoderTarget.Portable || maxCorrections < 0 || maxCorrections > 8)
                    throw new ArgumentException("Compact requires CPU or GPU and 0 to 8 correction slots.");
                writer.Write(bounded ? "ANDC/compact/2" : "ANDC/compact/1");
                writer.Write(maxCorrections);
            }
            writer.Write((byte)target);
            for (int i = 0; i < fields.Length; i++)
            {
                var f = fields[i];
                if (string.IsNullOrWhiteSpace(f.key) || !keys.Add(f.key))
                    throw new ArgumentException("Each field needs a unique key: " + f.key);
                if (bounded && f.policy == CompressionPolicy.FixedBudget)
                    throw new ArgumentException("Bounded Compact does not allow budgeted fields.");
                var layout = new Layout(f, Capacity, Columns, bounded);
                if (f.metric != ErrorMetric.Component)
                {
                    if (target == DecoderTarget.Portable || f.policy != CompressionPolicy.ErrorBounded ||
                        f.metric > ErrorMetric.Euclidean || layout.Scalar == FieldType.Quaternion ||
                        (f.metric == ErrorMetric.Relative &&
                            !(f.absoluteFloor >= 0 && f.absoluteFloor < float.PositiveInfinity)))
                        throw new ArgumentException(
                            "Choose a bounded numeric CPU or GPU field with a valid error metric: " + f.key);
                    writer.Write("ANDC/metric/1");
                    writer.Write((byte)f.metric);
                    if (f.metric == ErrorMetric.Relative) writer.Write(f.absoluteFloor);
                }
                if (compact && layout.Variable && (i != fields.Length - 1 || !f.model))
                    throw new ArgumentException(
                        "Compact allows only one variable field: a final, full-length vector model.");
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
                    for (int cap = Wire.MinPrecision; cap <= Wire.MaxPrecision; cap++)
                        FixedBits[cap] += layout.ScalarBits(cap);
                }
                Adjustable |= f.policy == CompressionPolicy.FixedBudget;
                writer.Write(f.key);
                writer.Write((byte)f.type);
                writer.Write(layout.Size);
                writer.Write((byte)f.policy);
                writer.Write(layout.Bits);
                if (layout.Lossy && layout.Scalar != FieldType.Quaternion && (bounded || !(compact && f.model)))
                {
                    writer.Write(f.minimum);
                    writer.Write(f.maximum);
                }
                if (f.policy == CompressionPolicy.ErrorBounded) writer.Write(f.tolerance);
                writer.Write((bool)f.model);
                if (f.model)
                {
                    var required = compact && !bounded ? CompressionPolicy.FixedBudget : CompressionPolicy.ErrorBounded;
                    if (bounded && f.model.Rotations && f.capacity > 64)
                        throw new ArgumentException("Bounded Compact supports at most 64 rotations per block.");
                    if (target == DecoderTarget.Portable || f.policy != required ||
                        f.type < FieldType.Float32Array || f.type > FieldType.QuaternionArray ||
                        f.model.Rotations != (f.type == FieldType.QuaternionArray) || f.model.InputBytes != layout.Size)
                        throw new ArgumentException(
                            $"Use a matching {required} vector model and CPU or GPU target: " + f.key);
                    writer.Write(f.model.Fingerprint);
                    if (compact && maxCorrections > 0)
                    {
                        if (!f.model.Rotations || f.capacity > 64 || f.capacity < maxCorrections ||
                            !(f.tolerance >= 0 && f.tolerance <= 180))
                            throw new ArgumentException(
                                "Use up to 64 rotations, enough joints for the slots and a 0..180 degree threshold.");
                        writer.Write(f.tolerance);
                    }
                }
            }
            MaxPacketSize = ANDCStream.Overhead + (Count + 7) / 8 + (RawFixedBits + 7) / 8 + variableBytes;
            if (bounded)
            {
                if (Columns != 1) throw new ArgumentException("Bounded Compact requires a final model array.");
                ref readonly var last = ref Fields[Count - 1];
                MaxCorrections = last.Field.capacity;
                int packed = (last.ScalarBits(Wire.MaxPrecision) * last.Field.capacity + 7) / 8;
                int scales = (last.Field.model.LatentSize + 15) / 16;
                int latent = last.Field.model.LatentBytes - Math.Clamp(scales - 2, 0, 3);
                if (last.Scalar == FieldType.Quaternion)
                {
                    Profiles = new LatentLayout[(int)PoseSearch.Fine + 1];
                    for (int i = 0; i < Profiles.Length; i++)
                    {
                        Profiles[i] = new LatentLayout(last.Field.model, (PoseSearch)i);
                        latent = Math.Min(latent, Profiles[i].Size - Math.Clamp(scales - 2, 0, 3));
                    }
                }
                MinPacketSize = CompactBody + Math.Min(packed, latent) + 4;
                MaxPacketSize = CompactStart + (RawFixedBits + 7) / 8 + last.Size + 4;
            }
            else if (compact)
            {
                if (Columns == 0 && maxCorrections != 0)
                    throw new ArgumentException("Corrections require a rotation model.");
                MaxPacketSize = CompactBody + 4 +
                    (Columns == 0 ? 0 : fields[Count - 1].model.LatentBytes + 4 * maxCorrections);
                int groups = Columns == 0 ? 0 : (fields[Count - 1].model.LatentSize + 15) / 16;
                MinPacketSize = MaxPacketSize - 4 * maxCorrections - Math.Clamp(groups - 2, 0, 3);
            }
            else MinPacketSize = ANDCStream.Overhead + Columns * 2 + (FixedBits[MinimumPrecision] + 7) / 8;
            if (MaxPacketSize > ushort.MaxValue)
                throw new ArgumentException("Split this schema into packets of at most 65535 bytes.");
            writer.Flush();
            using var hash = SHA256.Create();
            var digest = hash.ComputeHash(definition.GetBuffer(), 0, (int)definition.Length);
            for (int i = 0; i < 8; i++) Fingerprint |= (ulong)digest[i] << (8 * i);
            _candidates = candidates;
            if (candidates != null)
                foreach (var candidate in candidates) MinPacketSize = Math.Min(MinPacketSize, candidate.MinPacketSize);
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
