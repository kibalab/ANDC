using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace K13A.ANDC
{
    public sealed class ANDCFieldMetrics
    {
        private readonly long[] _blocks = new long[(int)BlockMode.Neural + 1];
        private double _sum;
        public long Present { get; private set; }
        public long SourceBytes { get; private set; }
        public long EncodedBits { get; private set; }
        public long Samples { get; private set; }
        public long Violations { get; private set; }
        public double MeanError => Samples == 0 ? 0 : _sum / Samples;
        public double PeakError { get; private set; }

        public long Blocks(BlockMode mode) => _blocks[(int)mode];

        internal void Record(in Layout layout, ReadOnlySpan<byte> before, ReadOnlySpan<byte> after,
            BlockMode mode, int bits)
        {
            EncodedBits += bits;
            SourceBytes += before.Length;
            Present++;
            _blocks[(int)mode]++;
            if (before.Length != after.Length || (!layout.Lossy && !before.SequenceEqual(after)))
            {
                Violations++;
                return;
            }
            if (!layout.Lossy) return;
            double limit = layout.Field.policy == CompressionPolicy.ErrorBounded
                ? layout.Field.tolerance : double.PositiveInfinity;
            bool norm = layout.Field.metric == ErrorMetric.Euclidean;
            int stride = sizeof(float);
            if (layout.Scalar == FieldType.Quaternion) stride = layout.Stride;
            else if (norm) stride = layout.Field.type == FieldType.Float32Array ? before.Length : layout.Stride;
            for (int offset = 0; offset < before.Length; offset += stride)
            {
                var a = before.Slice(offset, stride);
                var b = after.Slice(offset, stride);
                double error = 0;
                if (!a.SequenceEqual(b))
                {
                    if (layout.Scalar == FieldType.Quaternion)
                    {
                        var delta = Quaternion.Inverse(MemoryMarshal.Read<Quaternion>(a))
                            * MemoryMarshal.Read<Quaternion>(b);
                        float sin = Mathf.Sqrt(delta.x * delta.x + delta.y * delta.y + delta.z * delta.z);
                        error = 2f * Mathf.Rad2Deg * Mathf.Atan2(sin, Mathf.Abs(delta.w));
                    }
                    else if (norm)
                    {
                        for (int c = 0; c < stride; c += 4)
                        {
                            double delta = (double)MemoryMarshal.Read<float>(a.Slice(c))
                                - MemoryMarshal.Read<float>(b.Slice(c));
                            error += delta * delta;
                        }
                        error = Math.Sqrt(error);
                    }
                    else
                    {
                        double v = MemoryMarshal.Read<float>(a);
                        error = Math.Abs(v - MemoryMarshal.Read<float>(b));
                        if (layout.Field.metric == ErrorMetric.Relative && error > 0)
                            error /= Math.Max(Math.Abs(v), layout.Field.absoluteFloor / (double)layout.Field.tolerance);
                    }
                }
                if (!(error <= limit) || double.IsInfinity(error)) Violations++;
                _sum += error;
                PeakError = Math.Max(PeakError, error);
                Samples++;
            }
        }
    }

    public sealed class ANDCAnalyzer
    {
        private readonly ANDCStream _stream;
        private readonly ANDCFrame _decoded;
        private readonly ANDCFieldMetrics[] _fields;
        private readonly byte[] _buffer;
        private long _encode, _decode;
        private double _min, _max;
        private long _nonempty;
        public long Frames { get; private set; }
        public long Rejected { get; private set; }
        public long SourceBytes { get; private set; }
        public long PacketBytes { get; private set; }
        public int MinPacketBytes { get; private set; }
        public int MaxPacketBytes { get; private set; }
        public double MeanPacketBytes => Frames == 0 ? 0 : (double)PacketBytes / Frames;
        public double MinSavings => _min;
        public double MaxSavings => _max;
        public double Savings => SourceBytes == 0 ? 0 : 1 - (double)PacketBytes / SourceBytes;
        public double EncodeMicroseconds => AverageUs(_encode);
        public double DecodeMicroseconds => AverageUs(_decode);
        public ANDCFieldMetrics this[int field] => _fields[field];

        public ANDCAnalyzer(ANDCSchema schema)
        {
            _stream = new ANDCStream(schema);
            _decoded = new ANDCFrame(schema);
            _buffer = new byte[schema.MaxPacketSize];
            _fields = new ANDCFieldMetrics[schema.Count];
            for (int i = 0; i < _fields.Length; i++) _fields[i] = new ANDCFieldMetrics();
        }

        private double AverageUs(long ticks) => Frames == 0 ? 0 : ticks * 1e6 / Stopwatch.Frequency / Frames;

        public bool Measure(ANDCFrame frame, int budget = 65535)
        {
            long begin = Stopwatch.GetTimestamp();
            if (!_stream.TryEncode(frame, _buffer, 0, Math.Min(budget, _buffer.Length), out int size))
            {
                Rejected++;
                return false;
            }
            long mid = Stopwatch.GetTimestamp();
            if (!_stream.TryDecode(_buffer, size, _decoded))
                throw new InvalidOperationException("The encoder generated an invalid packet.");
            _decode += Stopwatch.GetTimestamp() - mid;
            _encode += mid - begin;

            var schema = frame.Schema;
            int flags = schema.IsCompact ? Wire.MaxPrecision : _buffer[Wire.FlagsOffset];
            int cap = flags & Wire.PrecisionMask;
            byte control = schema.IsBoundedCompact ? _buffer[8] : (byte)0;
            bool raw = (flags & Wire.RawFlag) != 0 || control == BoundedBlock.RawFrame;
            int fixedBits = raw ? schema.RawFixedBits : schema.FixedBits[cap];
            int maskBytes = (flags & Wire.PresenceFlag) == 0 ? 0 : (schema.Count + 7) / 8;
            int directory = Wire.HeaderSize + maskBytes + (fixedBits + 7) / 8;
            int block = directory + schema.Columns * 2;
            int source = 0;
            for (int i = 0; i < schema.Count; i++)
            {
                if (frame.Has(i) != _decoded.Has(i)) throw new InvalidOperationException("Presence mismatch.");
                if (!frame.Has(i)) continue;
                ref readonly var layout = ref schema.Fields[i];
                int bits;
                BlockMode mode;
                if (layout.Variable && schema.IsCompact)
                {
                    mode = control switch
                    {
                        BoundedBlock.Packed => BlockMode.Packed,
                        BoundedBlock.Raw or BoundedBlock.RawFrame => BlockMode.Raw,
                        _ => BlockMode.Neural
                    };
                    bits = (size - 4 - schema.CompactStart - (fixedBits + 7) / 8) * 8;
                }
                else if (layout.Variable)
                {
                    int end = Wire.U16(_buffer, directory + 2 * layout.Column);
                    mode = (BlockMode)_buffer[block];
                    bits = (end - block + 2) * 8;
                    block = end;
                }
                else
                {
                    bits = raw && layout.Scalar != FieldType.Bool ? layout.Size * 8 : layout.ScalarBits(cap);
                    mode = bits == layout.Size * 8 ? BlockMode.Raw : BlockMode.Packed;
                }
                source += frame.Lengths[i];
                _fields[i].Record(layout, frame.Bytes(i), _decoded.Bytes(i), mode, bits);
            }
            if (source > 0)
            {
                double saved = 1 - (double)size / source;
                if (_nonempty == 0 || saved < _min) _min = saved;
                if (_nonempty == 0 || saved > _max) _max = saved;
                _nonempty++;
            }
            if (Frames == 0 || MinPacketBytes > size) MinPacketBytes = size;
            MaxPacketBytes = Math.Max(MaxPacketBytes, size);
            SourceBytes += source;
            PacketBytes += size;
            Frames++;
            return true;
        }

        public override string ToString()
        {
            var b = new StringBuilder();
            b.AppendFormat(CultureInfo.InvariantCulture,
                "frames={0} rejected={1} raw={2}B packet={3}B bytes(min/mean/max)={4}/{5:F2}/{6} " +
                "savings(min/total/max)={7:P2}/{8:P2}/{9:P2} us(encode/decode)={10:F2}/{11:F2}",
                Frames, Rejected, SourceBytes, PacketBytes, MinPacketBytes, MeanPacketBytes, MaxPacketBytes,
                MinSavings, Savings, MaxSavings, EncodeMicroseconds, DecodeMicroseconds);
            for (int i = 0; i < _fields.Length; i++)
            {
                var f = _fields[i];
                b.AppendLine().Append(_decoded.Schema[i].key);
                b.AppendFormat(CultureInfo.InvariantCulture,
                    " present={0} source={1}B encoded={2}bits mean={3:G6} max={4:G6} violations={5}/{6}",
                    f.Present, f.SourceBytes, f.EncodedBits, f.MeanError, f.PeakError, f.Violations,
                    _decoded.Schema.Fields[i].Lossy ? f.Samples : f.Present);
                for (var mode = BlockMode.Raw; mode <= BlockMode.Neural; mode++)
                    if (f.Blocks(mode) != 0) b.Append(' ').Append(mode).Append('=').Append(f.Blocks(mode));
            }
            return b.ToString();
        }
    }
}
