using System;

namespace K13A.ANDC
{
    public sealed class ANDCStream
    {
        internal const int Overhead = Wire.HeaderSize + sizeof(uint);
        private readonly ANDCSchema _schema;
        private readonly ANDCFrame _scratch;
        private readonly byte[] _packet;
        private readonly byte[] _full;
        private readonly BlockCodec _blocks;
        private readonly VectorPredictor _compactVector;
        private readonly BoundedBlock _bounded;
        private readonly ANDCStream[] _alternatives;
        private int _preferred, _remaining;
        public int SelectionInterval { get; set; } = 1;
        public int LastCandidate { get; private set; } = -1;
        public PoseSearch Search { get; set; } = PoseSearch.Adaptive;
        public bool QuantizeCorrections { get; set; }

        public ANDCStream(ANDCSchema schema)
        {
            _schema = schema ?? throw new ArgumentNullException(nameof(schema));
            _scratch = new ANDCFrame(schema);
            _packet = new byte[schema.MaxPacketSize];
            if (schema.IsCompact)
            {
                Wire.Put32(_packet, 0, (uint)schema.Fingerprint);
                Wire.Put32(_packet, 4, (uint)(schema.Fingerprint >> 32));
                if (schema.IsBoundedCompact)
                {
                    _bounded = new BoundedBlock(schema);
                    QuantizeCorrections = schema[schema.Count - 1].model.QuantizeCorrections;
                    if (schema.CandidateCount > 1)
                    {
                        _alternatives = new ANDCStream[schema.CandidateCount - 1];
                        for (int i = 0; i < _alternatives.Length; i++)
                            _alternatives[i] = new ANDCStream(schema.Candidate(i + 1));
                    }
                }
                else if (schema.Columns != 0)
                    _compactVector = new VectorPredictor(schema.Fields[schema.Count - 1], true, schema.MaxCorrections);
                return;
            }
            if (schema.Adjustable) _full = new byte[schema.MaxPacketSize];
            _blocks = new BlockCodec(schema);
            Wire.Put32(_packet, 0, Wire.Magic);
            Wire.Put32(_packet, 4, (uint)schema.Fingerprint);
            Wire.Put32(_packet, 8, (uint)(schema.Fingerprint >> 32));
            _packet[Wire.CountOffset] = (byte)(schema.Count - 1);
        }

        public bool TryEncode(ANDCFrame source, byte[] packet, out int written) =>
            TryEncode(source, packet, 0, packet?.Length ?? 0, out written);

        public bool TryEncode(ANDCFrame source, byte[] packet, int offset, int budget, out int written)
        {
            written = 0;
            if (source?.Schema != _schema || packet == null || offset < 0 || budget < _schema.MinPacketSize ||
                offset > packet.Length - budget) return false;
            int selected = 0;
            int length = _alternatives != null ? SelectCompact(source, budget, out selected) :
                _schema.IsCompact ? EncodeCompact(source, budget) : Encode(source);
            if (length == 0) return false;
            if (length > budget)
            {
                if (_schema.IsCompact || !_schema.Adjustable) return false;
                Buffer.BlockCopy(_packet, 0, _full, 0, length);
                length = FitBudget(source, budget);
                if (length == 0) return false;
            }
            if (!_schema.IsCompact) Wire.Put16(_packet, Wire.LengthOffset, length);
            byte[] best = selected == 0 ? _packet : _alternatives[selected - 1]._packet;
            Wire.Put32(best, length - 4, Wire.Crc(best, 0, length - 4));
            Buffer.BlockCopy(best, 0, packet, offset, length);
            LastCandidate = selected;
            written = length;
            return true;
        }

        private int SelectCompact(ANDCFrame source, int budget, out int selected)
        {
            int best = 0;
            selected = 0;
            bool reuse = _remaining > 0 && SelectionInterval > 1;
            for (int step = reuse ? -1 : 0; step < _schema.CandidateCount; step++)
            {
                if (reuse && step == _preferred) continue;
                int index = step < 0 ? _preferred : step;
                int minimum = _schema.Candidate(index).MinPacketSize;
                if (minimum > budget || best > 0 && minimum >= best) continue;
                var stream = index == 0 ? this : _alternatives[index - 1];
                stream.Search = Search;
                stream.QuantizeCorrections = QuantizeCorrections;
                int size = stream.EncodeCompact(source, budget);
                if (size <= 0 || size > budget || best > 0 && size >= best) continue;
                best = size;
                selected = index;
                if (step < 0)
                {
                    _remaining--;
                    return size;
                }
            }
            if (best > 0)
            {
                _preferred = selected;
                _remaining = Math.Max(1, SelectionInterval) - 1;
            }
            return best;
        }

        private int EncodeCompact(ANDCFrame source, int budget)
        {
            for (int i = 0; i < _schema.Count; i++)
                if (source.Lengths[i] != _schema.Fields[i].Size) return 0;
            if (!EncodeFixed(source, _schema.CompactStart, Wire.MaxPrecision, false))
            {
                if (_bounded == null || !EncodeFixed(source, _schema.CompactStart, Wire.MaxPrecision, true)) return 0;
                int raw = _schema.CompactStart + (_schema.RawFixedBits + 7) / 8;
                return _bounded.WriteRaw(source.Data, _packet, raw, true) ? _schema.MaxPacketSize : 0;
            }
            int cursor = _schema.CompactBody;
            if (_bounded != null)
            {
                int bodySize = _bounded.Encode(source.Data, _packet, cursor, budget - cursor - 4, Search, QuantizeCorrections);
                return bodySize == 0 ? 0 : cursor + bodySize + 4;
            }
            if (_compactVector == null) return cursor + 4;
            int start = _schema.Fields[_schema.Count - 1].Offset;
            int bytes = _compactVector.Encode(source.Data, start, _packet, cursor, _packet.Length - cursor - 4, true);
            return bytes == 0 ? 0 : cursor + bytes + 4;
        }

        private bool DecodeCompact(byte[] packet, int offset, int length)
        {
            if (Wire.U32(packet, offset) != (uint)_schema.Fingerprint ||
                Wire.U32(packet, offset + 4) != (uint)(_schema.Fingerprint >> 32)) return false;
            int end = offset + length - 4;
            if (Wire.Crc(packet, offset, end) != Wire.U32(packet, end)) return false;
            bool raw = _bounded != null && packet[offset + 8] == BoundedBlock.RawFrame;
            if (raw && length != _schema.MaxPacketSize) return false;
            int bit = (offset + _schema.CompactStart) * 8;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var layout = ref _schema.Fields[i];
                if (layout.Variable)
                {
                    if (_bounded != null)
                    {
                        if (!_bounded.Decode(packet, packet[offset + 8], (bit + 7) / 8, end, _scratch.Data))
                            return false;
                    }
                    else if (!_compactVector.Decode(packet, offset + _schema.CompactBody, end,
                        _scratch.Data, layout.Offset, true))
                        return false;
                }
                else if (!Quantization.Decode(layout, raw ? 32 : layout.Bits, packet, ref bit,
                    _scratch.Data, layout.Offset, layout.Size))
                    return false;
                if (_bounded != null && !layout.Variable && !BoundedBlock.Valid(layout, _scratch.Data)) return false;
                _scratch.Lengths[i] = layout.Size;
            }
            return true;
        }

        private int Encode(ANDCFrame source)
        {
            const int cap = Wire.MaxPrecision;
            int cursor = Wire.HeaderSize;
            int flags = cap;
            for (int i = 0; i < _schema.Count; i++)
            {
                if (source.Has(i)) continue;
                flags |= Wire.PresenceFlag;
                int maskBytes = (_schema.Count + 7) / 8;
                Array.Clear(_packet, cursor, maskBytes);
                for (int j = 0; j < _schema.Count; j++)
                    if (source.Has(j)) _packet[cursor + (j >> 3)] |= (byte)(1 << (j & 7));
                cursor += maskBytes;
                break;
            }
            int fixedBits = _schema.FixedBits[cap];
            if (!EncodeFixed(source, cursor, cap, false))
            {
                flags |= Wire.RawFlag;
                fixedBits = _schema.RawFixedBits;
                EncodeFixed(source, cursor, cap, true);
            }
            _packet[Wire.FlagsOffset] = (byte)flags;
            cursor += (fixedBits + 7) / 8;
            int directory = cursor;
            cursor += _schema.Columns * 2;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var layout = ref _schema.Fields[i];
                if (!layout.Variable) continue;
                if (source.Has(i))
                    cursor = _blocks.Encode(layout, cap, source.Data, source.Lengths[i], _packet, cursor);
                Wire.Put16(_packet, directory + 2 * layout.Column, cursor);
            }
            return cursor + 4;
        }

        private int FitBudget(ANDCFrame source, int budget)
        {
            int mask = _full[Wire.FlagsOffset] & Wire.PresenceFlag;
            int start = Wire.HeaderSize + (mask == 0 ? 0 : (_schema.Count + 7) / 8);
            int fixedBits = (_full[Wire.FlagsOffset] & Wire.RawFlag) != 0
                ? _schema.RawFixedBits : _schema.FixedBits[Wire.MaxPrecision];
            int directory = start + (fixedBits + 7) / 8;
            int first = directory + 2 * _schema.Columns;
            for (int cap = Wire.MaxPrecision - 1; cap >= Wire.MinPrecision; cap--)
            {
                int outputDirectory = start + (_schema.FixedBits[cap] + 7) / 8;
                int estimated = outputDirectory + 2 * _schema.Columns + 4;
                int block = first;
                foreach (ref readonly var layout in _schema.Fields.AsSpan())
                {
                    if (!layout.Variable) continue;
                    int next = Wire.U16(_full, directory + 2 * layout.Column);
                    int bytes = next - block;
                    if (bytes != 0 && layout.Field.policy == CompressionPolicy.FixedBudget && layout.Bits > cap)
                    {
                        int count = Wire.U16(_full, block + 1) / layout.Stride;
                        bytes = Math.Min(bytes, 3 + (count * layout.ScalarBits(cap) + 7) / 8);
                    }
                    estimated += bytes;
                    block = next;
                }
                if (estimated > budget) continue;
                bool raw = !EncodeFixed(source, start, cap, false);
                if (raw)
                {
                    outputDirectory = start + (_schema.RawFixedBits + 7) / 8;
                    EncodeFixed(source, start, cap, true);
                }
                _packet[Wire.FlagsOffset] = (byte)(mask | cap | (raw ? Wire.RawFlag : 0));
                int end = RepackColumns(source, cap, directory, outputDirectory);
                if (end > 0 && end + 4 <= budget) return end + 4;
            }
            return 0;
        }

        private int RepackColumns(ANDCFrame source, int cap, int directory, int outputDirectory)
        {
            int block = directory + 2 * _schema.Columns;
            int position = outputDirectory + 2 * _schema.Columns;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var layout = ref _schema.Fields[i];
                if (!layout.Variable) continue;
                int next = Wire.U16(_full, directory + 2 * layout.Column);
                int bytes = next - block;
                bool copy = bytes != 0;
                if (copy && layout.Field.policy == CompressionPolicy.FixedBudget && layout.Bits > cap)
                {
                    int length = source.Lengths[i];
                    int packed = 3 + (length / layout.Stride * layout.ScalarBits(cap) + 7) / 8;
                    bool wasPacked = _full[block] == (byte)BlockMode.Packed;
                    if (wasPacked || packed < bytes)
                    {
                        int bit = (position + 3) * 8;
                        if (Quantization.Encode(layout, cap, source.Data, layout.Offset, length, _packet, ref bit))
                        {
                            _packet[position] = (byte)BlockMode.Packed;
                            Wire.Put16(_packet, position + 1, length);
                            bytes = packed;
                            copy = false;
                        }
                        else if (wasPacked) return 0;
                    }
                }
                if (copy) Buffer.BlockCopy(_full, block, _packet, position, bytes);
                position += bytes;
                block = next;
                Wire.Put16(_packet, outputDirectory + 2 * layout.Column, position);
            }
            return position;
        }

        private bool EncodeFixed(ANDCFrame source, int start, int cap, bool raw)
        {
            int bit = start * 8;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var layout = ref _schema.Fields[i];
                if (layout.Variable) continue;
                if (_bounded != null && !BoundedBlock.Valid(layout, source.Data)) return false;
                if (!source.Has(i))
                {
                    int remaining = raw && layout.Scalar != FieldType.Bool ? layout.Size * 8 : layout.ScalarBits(cap);
                    for (; remaining > 0; remaining -= 32) Wire.Pack(_packet, ref bit, 0, Math.Min(remaining, 32));
                }
                else if (!Quantization.Encode(layout, raw ? 32 : layout.Precision(cap), source.Data, layout.Offset,
                    layout.Size, _packet, ref bit)) return false;
            }
            return true;
        }

        public bool TryDecode(byte[] packet, int length, ANDCFrame destination) =>
            TryDecode(packet, 0, length, destination);

        public bool TryDecode(byte[] packet, int offset, int length, ANDCFrame destination)
        {
            if (destination?.Schema != _schema || packet == null || offset < 0 || length < _schema.MinPacketSize ||
                length > _schema.MaxPacketSize || offset > packet.Length - length || offset > int.MaxValue / 8 - length)
                return false;
            if (_schema.IsCompact)
            {
                int selected = 0;
                var reader = this;
                if (_alternatives != null)
                {
                    ulong id = Wire.U32(packet, offset) | ((ulong)Wire.U32(packet, offset + 4) << 32);
                    while (selected < _schema.CandidateCount && _schema.Candidate(selected).Fingerprint != id)
                        selected++;
                    if (selected == _schema.CandidateCount || length < _schema.Candidate(selected).MinPacketSize) return false;
                    if (selected > 0) reader = _alternatives[selected - 1];
                }
                if (!reader.DecodeCompact(packet, offset, length)) return false;
                destination.SwapWith(reader._scratch);
                LastCandidate = selected;
                return true;
            }
            int end = offset + length - 4;
            if (Wire.U32(packet, offset) != Wire.Magic || Wire.U16(packet, offset + Wire.LengthOffset) != length ||
                packet[offset + Wire.CountOffset] + 1 != _schema.Count ||
                Wire.U32(packet, offset + 4) != (uint)_schema.Fingerprint ||
                Wire.U32(packet, offset + 8) != (uint)(_schema.Fingerprint >> 32) ||
                Wire.Crc(packet, offset, end) != Wire.U32(packet, end)) return false;
            int flags = packet[offset + Wire.FlagsOffset];
            int cap = flags & Wire.PrecisionMask;
            if (cap < _schema.MinimumPrecision || cap > Wire.MaxPrecision) return false;
            bool raw = (flags & Wire.RawFlag) != 0;
            bool masked = (flags & Wire.PresenceFlag) != 0;
            int mask = offset + Wire.HeaderSize;
            int start = mask + (masked ? (_schema.Count + 7) / 8 : 0);
            int fixedBits = raw ? _schema.RawFixedBits : _schema.FixedBits[cap];
            int directory = start + (fixedBits + 7) / 8;
            int cursor = directory + _schema.Columns * 2;
            if (cursor > end) return false;
            int bit = start * 8;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var layout = ref _schema.Fields[i];
                bool present = !masked || (packet[mask + (i >> 3)] & (1 << (i & 7))) != 0;
                _scratch.Lengths[i] = -1;
                if (layout.Variable)
                {
                    int next = offset + Wire.U16(packet, directory + layout.Column * 2);
                    if (next > end || next < cursor) return false;
                    if (present)
                    {
                        if (!_blocks.Decode(layout, cap, packet, cursor, next, _scratch, i)) return false;
                    }
                    else if (cursor != next) return false;
                    cursor = next;
                }
                else if (present)
                {
                    if (!Quantization.Decode(layout, raw ? 32 : layout.Precision(cap), packet, ref bit, _scratch.Data,
                        layout.Offset, layout.Size)) return false;
                    _scratch.Lengths[i] = layout.Size;
                }
                else bit += raw && layout.Scalar != FieldType.Bool ? layout.Size * 8 : layout.ScalarBits(cap);
            }
            if (cursor != end) return false;
            destination.SwapWith(_scratch);
            return true;
        }
    }
}
