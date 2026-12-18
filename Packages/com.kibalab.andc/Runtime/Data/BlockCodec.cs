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
        private const int PaletteLimit = 16;
        private const int BlockHeaderSize = 3;
        private const int IntegerHeaderSize = 5;
        private readonly int[] _palette = new int[PaletteLimit];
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
        private static bool Same(byte[] data, int offset, int other, int stride)
        {
            if (stride == 1) return data[offset] == data[other];
            if (Wire.U32(data, offset) != Wire.U32(data, other)) return false;
            for (int j = 4; j < stride; j += 4)
                if (Wire.U32(data, offset + j) != Wire.U32(data, other + j)) return false;
            return true;
        }

        private static bool Zero(byte[] data, int offset, int stride)
        {
            if (stride == 1) return data[offset] == 0;
            for (int j = 0; j < stride; j += 4)
                if (Wire.U32(data, offset + j) != 0) return false;
            return true;
        }

        private int PaletteIndex(byte[] data, int offset, int stride, int size)
        {
            for (int i = 0; i < size; i++)
                if (Same(data, offset, _palette[i], stride)) return i;
            return size;
        }

        private static uint ZigZag(int delta) => unchecked((uint)((delta << 1) ^ (delta >> 31)));

        private struct BlockPlan
        {
            internal BlockMode Mode;
            internal int Size;
            internal int Width;
            internal int Minimum;
            internal int PaletteSize;

            internal void Consider(BlockMode mode, int size, int width = 0)
            {
                if (size >= Size) return;
                Mode = mode;
                Size = size;
                Width = width;
            }
        }

        private BlockPlan SelectLossless(in Layout layout, byte[] data, int length)
        {
            var plan = new BlockPlan { Mode = BlockMode.Raw, Size = length };
            int stride = layout.Stride;
            int count = length / stride;
            if (count < 2) return plan;

            int start = layout.Offset;
            int end = start + length;
            int runs = 1, nonzero = 0;
            int minimum = int.MaxValue, maximum = int.MinValue;
            uint deltaMask = 0;
            int previous = 0;
            bool tryPalette = layout.Scalar != FieldType.Bool && length >= 8;
            for (int offset = start; offset < end; offset += stride)
            {
                bool changed = offset == start || !Same(data, offset, offset - stride, stride);
                if (changed && offset != start) runs++;
                if (_target != DecoderTarget.Portable && !Zero(data, offset, stride)) nonzero++;
                if (tryPalette && changed && plan.PaletteSize <= PaletteLimit &&
                    PaletteIndex(data, offset, stride, plan.PaletteSize) == plan.PaletteSize)
                {
                    if (plan.PaletteSize < PaletteLimit) _palette[plan.PaletteSize] = offset;
                    plan.PaletteSize++;
                }
                if (layout.Scalar != FieldType.Int32) continue;
                int value = (int)Wire.U32(data, offset);
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
                if (offset != start) deltaMask |= ZigZag(unchecked(value - previous));
                previous = value;
            }

            if (runs == 1) return new BlockPlan { Mode = BlockMode.Constant, Size = stride };
            if (layout.Scalar == FieldType.Int32)
            {
                plan.Minimum = minimum;
                int width = Wire.Width(unchecked((uint)(maximum - minimum)));
                plan.Consider(BlockMode.IntegerRange, IntegerHeaderSize + (count * width + 7) / 8, width);
                if (_target == DecoderTarget.Cpu)
                {
                    width = Wire.Width(deltaMask);
                    plan.Consider(BlockMode.Delta, IntegerHeaderSize + ((count - 1) * width + 7) / 8, width);
                }
            }
            if (plan.PaletteSize >= 2 && plan.PaletteSize <= PaletteLimit)
            {
                int width = Wire.Width((uint)plan.PaletteSize - 1);
                int size = 1 + plan.PaletteSize * stride + (count * width + 7) / 8;
                plan.Consider(BlockMode.Palette, size, width);
            }
            if (_target != DecoderTarget.Portable) plan.Consider(BlockMode.Sparse, nonzero * (stride + 2));
            if (_target == DecoderTarget.Cpu) plan.Consider(BlockMode.Runs, runs * (stride + 2));
            return plan;
        }

        internal int Encode(in Layout layout, int cap, byte[] data, int length, byte[] packet, int tag)
        {
            Wire.Put16(packet, tag + 1, length);
            int body = tag + BlockHeaderSize;
            var plan = SelectLossless(layout, data, length);
            if (plan.Mode == BlockMode.Constant)
            {
                packet[tag] = (byte)BlockMode.Constant;
                Buffer.BlockCopy(data, layout.Offset, packet, body, layout.Stride);
                return body + layout.Stride;
            }

            int bits = layout.Precision(cap);
            int count = length / layout.Stride;
            int packedSize = bits == 32 ? length : (layout.ScalarBits(cap) * count + 7) / 8;
            var predictor = _predictors[layout.Column];
            if (predictor != null && length == layout.Size)
            {
                int limit = Math.Min(packedSize, plan.Size) - 1;
                int compressed = predictor.Encode(data, layout.Offset, packet, body, limit);
                if (compressed > 0)
                {
                    packet[tag] = (byte)BlockMode.Neural;
                    return body + compressed;
                }
            }
            if (packedSize < plan.Size)
            {
                int bit = body * 8;
                if (Quantization.Encode(layout, bits, data, layout.Offset, length, packet, ref bit))
                {
                    packet[tag] = (byte)BlockMode.Packed;
                    return body + packedSize;
                }
            }
            if (_lz != null && length >= 32 && plan.Size > length / 4 && layout.Scalar != FieldType.Bool)
            {
                int compressed = _lz.Encode(data, layout.Offset, length, packet, body, plan.Size - 1);
                if (compressed > 0)
                {
                    packet[tag] = (byte)BlockMode.Lz4;
                    return body + compressed;
                }
            }

            packet[tag] = (byte)plan.Mode;
            WriteLossless(plan, layout, data, length, packet, body);
            return body + plan.Size;
        }

        private void WriteLossless(in BlockPlan plan, in Layout layout, byte[] data, int length,
            byte[] packet, int offset)
        {
            int start = layout.Offset;
            int end = start + length;
            int stride = layout.Stride;
            switch (plan.Mode)
            {
                case BlockMode.Raw:
                    if (length > 0) Buffer.BlockCopy(data, start, packet, offset, length);
                    break;
                case BlockMode.IntegerRange:
                case BlockMode.Delta:
                {
                    bool delta = plan.Mode == BlockMode.Delta;
                    packet[offset] = (byte)plan.Width;
                    Wire.Put32(packet, offset + 1, delta ? Wire.U32(data, start) : (uint)plan.Minimum);
                    int bit = (offset + IntegerHeaderSize) * 8;
                    for (int i = delta ? start + 4 : start; i < end; i += 4)
                    {
                        uint value = Wire.U32(data, i);
                        uint code = delta ? ZigZag(unchecked((int)(value - Wire.U32(data, i - 4)))) :
                            unchecked(value - (uint)plan.Minimum);
                        Wire.Pack(packet, ref bit, code, plan.Width);
                    }
                    break;
                }
                case BlockMode.Palette:
                {
                    packet[offset] = (byte)plan.PaletteSize;
                    for (int i = 0; i < plan.PaletteSize; i++)
                        Buffer.BlockCopy(data, _palette[i], packet, offset + 1 + i * stride, stride);
                    int bit = (offset + 1 + plan.PaletteSize * stride) * 8;
                    for (int i = start; i < end; i += stride)
                    {
                        int slot = PaletteIndex(data, i, stride, plan.PaletteSize);
                        Wire.Pack(packet, ref bit, (uint)slot, plan.Width);
                    }
                    break;
                }
                case BlockMode.Sparse:
                    for (int i = start; i < end; i += stride)
                    {
                        if (Zero(data, i, stride)) continue;
                        Wire.Put16(packet, offset, (i - start) / stride);
                        Buffer.BlockCopy(data, i, packet, offset + 2, stride);
                        offset += 2 + stride;
                    }
                    break;
                case BlockMode.Runs:
                    for (int i = start; i < end;)
                    {
                        int next = i + stride;
                        while (next < end && Same(data, next, i, stride)) next += stride;
                        Wire.Put16(packet, offset, (next - i) / stride);
                        Buffer.BlockCopy(data, i, packet, offset + 2, stride);
                        offset += 2 + stride;
                        i = next;
                    }
                    break;
                default:
                    throw new InvalidOperationException("Unexpected lossless block mode: " + plan.Mode);
            }
        }

        internal bool Decode(in Layout layout, int cap, byte[] packet, int offset, int end, ANDCFrame frame, int index)
        {
            if (end - offset < BlockHeaderSize) return false;
            var mode = (BlockMode)packet[offset];
            int length = Wire.U16(packet, offset + 1);
            offset += BlockHeaderSize;
            if (length > layout.Size || length % layout.Stride != 0 || end - offset > length) return false;
            if (_target != DecoderTarget.Cpu && mode > BlockMode.Sparse && mode != BlockMode.Neural ||
                _target == DecoderTarget.Portable && mode == BlockMode.Sparse) return false;
            int count = length / layout.Stride;
            int start = layout.Offset;
            int stride = layout.Stride;
            byte[] data = frame.Data;
            switch (mode)
            {
                case BlockMode.Raw:
                    if (end - offset != length) return false;
                    if (length > 0) Buffer.BlockCopy(packet, offset, data, start, length);
                    break;
                case BlockMode.Constant:
                    if (end - offset != stride) return false;
                    Fill(packet, offset, data, start, stride, count);
                    break;
                case BlockMode.Packed:
                {
                    int bits = layout.Precision(cap);
                    if (bits == 32 || (layout.ScalarBits(cap) * count + 7) / 8 != end - offset) return false;
                    int bit = 8 * offset;
                    if (!Quantization.Decode(layout, bits, packet, ref bit, data, start, length)) return false;
                    break;
                }
                case BlockMode.IntegerRange:
                case BlockMode.Delta:
                {
                    if (layout.Scalar != FieldType.Int32 || end - offset < IntegerHeaderSize) return false;
                    bool delta = mode == BlockMode.Delta;
                    int width = packet[offset];
                    int skip = delta ? 1 : 0;
                    if (width < 1 || width > 32 || end - offset != IntegerHeaderSize + ((count - skip) * width + 7) / 8)
                        return false;
                    uint previous = Wire.U32(packet, offset + 1);
                    int bit = (offset + IntegerHeaderSize) * 8;
                    if (delta) Wire.Put32(data, start, previous);
                    for (int j = skip; j < count; j++)
                    {
                        uint code = Wire.Unpack(packet, ref bit, width);
                        if (delta) previous = unchecked(previous + ((code >> 1) ^ (0u - (code & 1))));
                        Wire.Put32(data, start + 4 * j, delta ? previous : unchecked(previous + code));
                    }
                    break;
                }
                case BlockMode.Palette:
                {
                    if (offset == end) return false;
                    int size = packet[offset++];
                    if (size < 2 || size > PaletteLimit) return false;
                    int width = Wire.Width((uint)size - 1);
                    if (size * stride + (count * width + 7) / 8 != end - offset) return false;
                    int bit = (offset + size * stride) * 8;
                    for (int j = 0; j < count; j++)
                    {
                        int slot = (int)Wire.Unpack(packet, ref bit, width);
                        if (slot >= size) return false;
                        Buffer.BlockCopy(packet, offset + slot * stride, data, start + j * stride, stride);
                    }
                    break;
                }
                case BlockMode.Sparse:
                case BlockMode.Runs:
                {
                    if ((end - offset) % (stride + 2) != 0) return false;
                    bool sparse = mode == BlockMode.Sparse;
                    if (sparse) Array.Clear(data, start, length);
                    int cursor = 0;
                    for (; offset < end; offset += stride + 2)
                    {
                        int value = Wire.U16(packet, offset);
                        if (sparse)
                        {
                            if (value < cursor || value >= count) return false;
                            Buffer.BlockCopy(packet, offset + 2, data, start + value * stride, stride);
                            cursor = value + 1;
                        }
                        else
                        {
                            if (value == 0 || value > count - cursor) return false;
                            Fill(packet, offset + 2, data, start + cursor * stride, stride, value);
                            cursor += value;
                        }
                    }
                    if (!sparse && cursor != count) return false;
                    break;
                }
                case BlockMode.Lz4:
                    if (!LzBlock.Decode(packet, offset, end, data, start, length)) return false;
                    break;
                case BlockMode.Neural:
                    var predictor = _predictors[layout.Column];
                    if (predictor == null || length != layout.Size ||
                        !predictor.Decode(packet, offset, end, data, start))
                        return false;
                    break;
                default: return false;
            }
            if (!ANDCFrame.Valid(layout, data.AsSpan(start, length))) return false;
            frame.Lengths[index] = length;
            return true;
        }

        private static void Fill(byte[] packet, int offset, byte[] data, int start, int stride, int count)
        {
            if (stride == 1) data.AsSpan(start, count).Fill(packet[offset]);
            else
                for (int i = 0; i < count; i++) Buffer.BlockCopy(packet, offset, data, start + i * stride, stride);
        }
    }
}
