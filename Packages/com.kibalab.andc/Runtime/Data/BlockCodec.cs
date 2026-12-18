using System;
using System.Runtime.CompilerServices;

namespace K13A.ANDC
{
    public enum BlockMode : byte
    {
        Raw = 0,
        Constant = 1,
        Packed = 2,
        IntegerRange = 3,
        Palette = 4,
        Sparse = 5,
        Runs = 6,
        Delta = 7,
        Lz4 = 8,
        Neural = 9
    }

    internal sealed class BlockCodec
    {
        private readonly DecoderTarget _target;
        private readonly int[] _palette = new int[16];
        private readonly LzBlock _lz;
        private readonly VectorPredictor[] _predictors;

        internal BlockCodec(ANDCSchema schema)
        {
            _target = schema.Target;
            if (_target == DecoderTarget.Cpu) _lz = new LzBlock();
            _predictors = new VectorPredictor[schema.Columns];
            foreach (var layout in schema.Fields)
                if (layout.Field.model) _predictors[layout.Column] = new VectorPredictor(layout);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Same(byte[] data, int p, int q, int stride)
        {
            if (stride == 1) return data[p] == data[q];
            if (Wire.U32(data, p) != Wire.U32(data, q)) return false;
            for (int j = 4; j < stride; j += 4)
                if (Wire.U32(data, p + j) != Wire.U32(data, q + j)) return false;
            return true;
        }

        private static bool Zero(byte[] data, int p, int stride)
        {
            if (stride == 1) return data[p] == 0;
            for (int j = 0; j < stride; j += 4)
                if (Wire.U32(data, p + j) != 0) return false;
            return true;
        }

        private int PaletteIndex(byte[] data, int p, int stride, int size)
        {
            for (int i = 0; i < size; i++)
                if (Same(data, p, _palette[i], stride)) return i;
            return size;
        }

        private static uint ZigZag(int delta) => unchecked((uint)((delta << 1) ^ (delta >> 31)));

        internal int Encode(in Layout l, int cap, byte[] data, int length, byte[] packet, int p)
        {
            int start = l.Offset, stride = l.Stride;
            int end = start + length;
            int tag = p;
            Wire.Put16(packet, p + 1, length);
            p += 3;
            int count = length / stride;
            int best = length;
            BlockMode mode = BlockMode.Raw;
            int bits = l.Precision(cap);
            int packedSize = bits == 32 ? length : (l.ScalarBits(cap) * count + 7) / 8;
            int minimum = int.MaxValue, maximum = int.MinValue;
            int paletteSize = 0, paletteBits = 0, rangeBits = 0, deltaBits = 0;
            bool cpu = _target == DecoderTarget.Cpu;
            if (count > 1)
            {
                int runs = 1, nonzero = 0;
                uint delta = 0;
                int previous = 0;
                for (int i = start; i < end; i += stride)
                {
                    bool changed = i == start || !Same(data, i, i - stride, stride);
                    if (changed && i != start) runs++;
                    if (_target != DecoderTarget.Portable && !Zero(data, i, stride)) nonzero++;
                    if (changed && paletteSize <= 16 && l.Scalar != FieldType.Bool && length >= 8)
                    {
                        int index = PaletteIndex(data, i, stride, paletteSize);
                        if (index == paletteSize)
                        {
                            if (paletteSize < 16) _palette[paletteSize] = i;
                            paletteSize++;
                        }
                    }
                    if (l.Scalar != FieldType.Int32) continue;
                    int value = (int)Wire.U32(data, i);
                    minimum = Math.Min(minimum, value);
                    maximum = Math.Max(maximum, value);
                    if (i != start) delta |= ZigZag(unchecked(value - previous));
                    previous = value;
                }
                if (runs == 1)
                {
                    packet[tag] = (byte)BlockMode.Constant;
                    Buffer.BlockCopy(data, start, packet, p, stride);
                    return p + stride;
                }
                if (l.Scalar == FieldType.Int32)
                {
                    rangeBits = Wire.Width(unchecked((uint)(maximum - minimum)));
                    int rangeSize = 5 + (count * rangeBits + 7) / 8;
                    if (rangeSize < best) { mode = BlockMode.IntegerRange; best = rangeSize; }
                    deltaBits = Wire.Width(delta);
                    int deltaSize = 5 + ((count - 1) * deltaBits + 7) / 8;
                    if (cpu && deltaSize < best) { mode = BlockMode.Delta; best = deltaSize; }
                }
                if (paletteSize >= 2 && paletteSize <= 16)
                {
                    paletteBits = Wire.Width((uint)paletteSize - 1);
                    int size = 1 + paletteSize * stride + (count * paletteBits + 7) / 8;
                    if (size < best) { mode = BlockMode.Palette; best = size; }
                }
                int sparse = nonzero * (stride + 2);
                if (_target != DecoderTarget.Portable && sparse < best) { mode = BlockMode.Sparse; best = sparse; }
                int rle = runs * (stride + 2);
                if (cpu && rle < best) { mode = BlockMode.Runs; best = rle; }
            }
            var predictor = _predictors[l.Column];
            if (predictor != null && length == l.Size)
            {
                int compressed = predictor.Encode(data, start, packet, p, Math.Min(packedSize, best) - 1);
                if (compressed > 0)
                {
                    packet[tag] = (byte)BlockMode.Neural;
                    return p + compressed;
                }
            }
            if (packedSize < best)
            {
                int bit = p * 8;
                if (Quantization.Encode(l, bits, data, start, length, packet, ref bit))
                {
                    packet[tag] = (byte)BlockMode.Packed;
                    return p + packedSize;
                }
            }
            if (cpu && length >= 32 && best > length / 4 && l.Scalar != FieldType.Bool)
            {
                int compressed = _lz.Encode(data, start, length, packet, p, best - 1);
                if (compressed > 0)
                {
                    packet[tag] = (byte)BlockMode.Lz4;
                    return p + compressed;
                }
            }

            packet[tag] = (byte)mode;
            switch (mode)
            {
                case BlockMode.Raw:
                    if (length > 0) Buffer.BlockCopy(data, start, packet, p, length);
                    return p + length;
                case BlockMode.IntegerRange:
                case BlockMode.Delta:
                {
                    bool delta = mode == BlockMode.Delta;
                    int width = delta ? deltaBits : rangeBits;
                    packet[p] = (byte)width;
                    Wire.Put32(packet, p + 1, delta ? Wire.U32(data, start) : (uint)minimum);
                    int bit = (p + 5) * 8;
                    for (int i = delta ? start + 4 : start; i < end; i += 4)
                    {
                        uint value = Wire.U32(data, i);
                        uint code = delta ? ZigZag(unchecked((int)(value - Wire.U32(data, i - 4)))) :
                            unchecked(value - (uint)minimum);
                        Wire.Pack(packet, ref bit, code, width);
                    }
                    return p + best;
                }
                case BlockMode.Palette:
                {
                    packet[p] = (byte)paletteSize;
                    for (int i = 0; i < paletteSize; i++)
                        Buffer.BlockCopy(data, _palette[i], packet, p + 1 + i * stride, stride);
                    int bit = (p + 1 + paletteSize * stride) * 8;
                    for (int i = start; i < end; i += stride)
                        Wire.Pack(packet, ref bit, (uint)PaletteIndex(data, i, stride, paletteSize), paletteBits);
                    return p + best;
                }
                case BlockMode.Sparse:
                    for (int i = start; i < end; i += stride)
                    {
                        if (Zero(data, i, stride)) continue;
                        Wire.Put16(packet, p, (i - start) / stride);
                        Buffer.BlockCopy(data, i, packet, p + 2, stride);
                        p += 2 + stride;
                    }
                    return p;
                default:
                    for (int i = start; i < end;)
                    {
                        int next = i + stride;
                        while (next < end && Same(data, next, i, stride)) next += stride;
                        Wire.Put16(packet, p, (next - i) / stride);
                        Buffer.BlockCopy(data, i, packet, p + 2, stride);
                        p += 2 + stride;
                        i = next;
                    }
                    return p;
            }
        }

        internal bool Decode(in Layout l, int cap, byte[] packet, int p, int end, ANDCFrame frame, int index)
        {
            if (end - p < 3) return false;
            var mode = (BlockMode)packet[p];
            int length = Wire.U16(packet, p + 1);
            p += 3;
            if (length > l.Size || length % l.Stride != 0 || end - p > length) return false;
            if (_target != DecoderTarget.Cpu && mode > BlockMode.Sparse && mode != BlockMode.Neural ||
                _target == DecoderTarget.Portable && mode == BlockMode.Sparse) return false;
            int count = length / l.Stride;
            int start = l.Offset;
            int stride = l.Stride;
            byte[] data = frame.Data;
            switch (mode)
            {
                case BlockMode.Raw:
                    if (end - p != length) return false;
                    if (length > 0) Buffer.BlockCopy(packet, p, data, start, length);
                    break;
                case BlockMode.Constant:
                    if (end - p != stride) return false;
                    Fill(packet, p, data, start, stride, count);
                    break;
                case BlockMode.Packed:
                {
                    int bits = l.Precision(cap);
                    if (bits == 32 || (l.ScalarBits(cap) * count + 7) / 8 != end - p) return false;
                    int bit = 8 * p;
                    if (!Quantization.Decode(l, bits, packet, ref bit, data, start, length)) return false;
                    break;
                }
                case BlockMode.IntegerRange:
                case BlockMode.Delta:
                {
                    if (l.Scalar != FieldType.Int32 || end - p < 5) return false;
                    bool delta = mode == BlockMode.Delta;
                    int width = packet[p];
                    int skip = delta ? 1 : 0;
                    if (width < 1 || width > 32 || end - p != 5 + ((count - skip) * width + 7) / 8) return false;
                    uint previous = Wire.U32(packet, p + 1);
                    int bit = (p + 5) * 8;
                    if (delta) Wire.Put32(data, start, previous);
                    for (int j = skip; j < count; j++)
                    {
                        uint v = Wire.Unpack(packet, ref bit, width);
                        if (delta) previous = unchecked(previous + ((v >> 1) ^ (0u - (v & 1))));
                        Wire.Put32(data, start + 4 * j, delta ? previous : unchecked(previous + v));
                    }
                    break;
                }
                case BlockMode.Palette:
                {
                    if (p == end) return false;
                    int size = packet[p++];
                    if (size < 2 || size > 16) return false;
                    int width = Wire.Width((uint)size - 1);
                    if (size * stride + (count * width + 7) / 8 != end - p) return false;
                    int bit = (p + size * stride) * 8;
                    for (int j = 0; j < count; j++)
                    {
                        int slot = (int)Wire.Unpack(packet, ref bit, width);
                        if (slot >= size) return false;
                        Buffer.BlockCopy(packet, p + slot * stride, data, start + j * stride, stride);
                    }
                    break;
                }
                case BlockMode.Sparse:
                case BlockMode.Runs:
                {
                    if ((end - p) % (stride + 2) != 0) return false;
                    bool sparse = mode == BlockMode.Sparse;
                    if (sparse) Array.Clear(data, start, length);
                    int cursor = 0;
                    for (; p < end; p += stride + 2)
                    {
                        int value = Wire.U16(packet, p);
                        if (sparse)
                        {
                            if (value < cursor || value >= count) return false;
                            Buffer.BlockCopy(packet, p + 2, data, start + value * stride, stride);
                            cursor = value + 1;
                        }
                        else
                        {
                            if (value == 0 || value > count - cursor) return false;
                            Fill(packet, p + 2, data, start + cursor * stride, stride, value);
                            cursor += value;
                        }
                    }
                    if (!sparse && cursor != count) return false;
                    break;
                }
                case BlockMode.Lz4:
                    if (!LzBlock.Decode(packet, p, end, data, start, length)) return false;
                    break;
                case BlockMode.Neural:
                    var predictor = _predictors[l.Column];
                    if (predictor == null || length != l.Size || !predictor.Decode(packet, p, end, data, start))
                        return false;
                    break;
                default: return false;
            }
            if (!ANDCFrame.Valid(l, data.AsSpan(start, length))) return false;
            frame.Lengths[index] = length;
            return true;
        }

        private static void Fill(byte[] packet, int p, byte[] data, int start, int stride, int count)
        {
            if (stride == 1) data.AsSpan(start, count).Fill(packet[p]);
            else
                for (int i = 0; i < count; i++) Buffer.BlockCopy(packet, p, data, start + i * stride, stride);
        }
    }
}
