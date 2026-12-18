using System;

namespace K13A.TNMC
{
    public sealed class TNMCStream
    {
        internal const int Overhead = 20;
        private const uint Magic = 0x334d4e54;
        private readonly TNMCSchema _schema;
        private readonly TNMCFrame _scratch;
        private readonly byte[] _packet;
        private readonly byte[] _full;
        private readonly BlockCodec _blocks;
        private readonly VectorPredictor _compactVector;
        private readonly BoundedBlock _bounded;
        public PoseSearch Search { get; set; } = PoseSearch.Adaptive;

        public TNMCStream(TNMCSchema schema)
        {
            _schema = schema ?? throw new ArgumentNullException(nameof(schema));
            _scratch = new TNMCFrame(schema);
            _packet = new byte[schema.MaxPacketSize];
            if (schema.IsCompact)
            {
                Wire.Put32(_packet, 0, (uint)schema.Fingerprint);
                Wire.Put32(_packet, 4, (uint)(schema.Fingerprint >> 32));
                if (schema.IsBoundedCompact) _bounded = new BoundedBlock(schema);
                else if (schema.Columns != 0)
                    _compactVector = new VectorPredictor(schema.Fields[schema.Count - 1], true, schema.MaxCorrections);
                return;
            }
            if (schema.Adjustable) _full = new byte[schema.MaxPacketSize];
            _blocks = new BlockCodec(schema);
            Wire.Put32(_packet, 0, Magic);
            Wire.Put32(_packet, 4, (uint)schema.Fingerprint);
            Wire.Put32(_packet, 8, (uint)(schema.Fingerprint >> 32));
            _packet[15] = (byte)(schema.Count - 1);
        }

        public bool TryEncode(TNMCFrame source, byte[] packet, out int written) =>
            TryEncode(source, packet, 0, packet?.Length ?? 0, out written);

        public bool TryEncode(TNMCFrame source, byte[] packet, int offset, int budget, out int written)
        {
            written = 0;
            if (source?.Schema != _schema || packet == null || offset < 0 || budget < _schema.MinPacketSize ||
                offset > packet.Length - budget) return false;
            int length = _schema.IsCompact ? EncodeCompact(source, budget) : Encode(source);
            if (length == 0) return false;
            if (length > budget)
            {
                if (_schema.IsCompact || !_schema.Adjustable) return false;
                Buffer.BlockCopy(_packet, 0, _full, 0, length);
                length = FitBudget(source, budget);
                if (length == 0) return false;
            }
            if (!_schema.IsCompact) Wire.Put16(_packet, 12, length);
            Wire.Put32(_packet, length - 4, Wire.Crc(_packet, 0, length - 4));
            Buffer.BlockCopy(_packet, 0, packet, offset, length);
            written = length;
            return true;
        }

        private int EncodeCompact(TNMCFrame source, int budget)
        {
            for (int i = 0; i < _schema.Count; i++)
                if (source.Lengths[i] != _schema.Fields[i].Size) return 0;
            if (!EncodeFixed(source, _schema.CompactStart, 24, false))
            {
                if (_bounded == null || !EncodeFixed(source, 9, 24, true)) return 0;
                int raw = 9 + (_schema.RawFixedBits + 7) / 8;
                return _bounded.WriteRaw(source.Data, _packet, raw, true) ? _schema.MaxPacketSize : 0;
            }
            int p = _schema.CompactBody;
            if (_bounded != null)
            {
                int n = _bounded.Encode(source.Data, _packet, p, budget - p - 4, Search);
                return n == 0 ? 0 : p + n + 4;
            }
            if (_compactVector == null) return p + 4;
            int start = _schema.Fields[_schema.Count - 1].Offset;
            int bytes = _compactVector.Encode(source.Data, start, _packet, p, _packet.Length - p - 4, true);
            return bytes == 0 ? 0 : p + bytes + 4;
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
                ref readonly var l = ref _schema.Fields[i];
                if (l.Variable)
                {
                    if (_bounded != null)
                    {
                        if (!_bounded.Decode(packet, packet[offset + 8], (bit + 7) / 8, end, _scratch.Data)) return false;
                    }
                    else if (!_compactVector.Decode(packet, offset + _schema.CompactBody, end, _scratch.Data, l.Offset, true))
                        return false;
                }
                else if (!Quantization.Decode(l, raw ? 32 : l.Bits, packet, ref bit, _scratch.Data, l.Offset, l.Size))
                    return false;
                if (_bounded != null && !l.Variable && !BoundedBlock.Valid(l, _scratch.Data)) return false;
                _scratch.Lengths[i] = l.Size;
            }
            return true;
        }

        private int Encode(TNMCFrame source)
        {
            const int cap = 24;
            int p = 16;
            int flags = cap;
            for (int i = 0; i < _schema.Count; i++)
            {
                if (source.Has(i)) continue;
                flags |= 128;
                int maskBytes = (_schema.Count + 7) / 8;
                Array.Clear(_packet, p, maskBytes);
                for (int j = 0; j < _schema.Count; j++)
                    if (source.Has(j)) _packet[p + (j >> 3)] |= (byte)(1 << (j & 7));
                p += maskBytes;
                break;
            }
            int fixedBits = _schema.FixedBits[cap];
            if (!EncodeFixed(source, p, cap, false))
            {
                flags |= 64;
                fixedBits = _schema.RawFixedBits;
                EncodeFixed(source, p, cap, true);
            }
            _packet[14] = (byte)flags;
            p += (fixedBits + 7) / 8;
            int directory = p;
            p += _schema.Columns * 2;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var l = ref _schema.Fields[i];
                if (!l.Variable) continue;
                if (source.Has(i)) p = _blocks.Encode(l, cap, source.Data, source.Lengths[i], _packet, p);
                Wire.Put16(_packet, directory + 2 * l.Column, p);
            }
            return p + 4;
        }

        private int FitBudget(TNMCFrame source, int budget)
        {
            int mask = _full[14] & 128;
            int start = 16 + (mask == 0 ? 0 : (_schema.Count + 7) / 8);
            int fixedBits = (_full[14] & 64) != 0 ? _schema.RawFixedBits : _schema.FixedBits[24];
            int directory = start + (fixedBits + 7) / 8;
            int first = directory + 2 * _schema.Columns;
            for (int cap = 23; cap >= 2; cap--)
            {
                int dir = start + (_schema.FixedBits[cap] + 7) / 8;
                int estimated = dir + 2 * _schema.Columns + 4;
                int block = first;
                foreach (ref readonly var l in _schema.Fields.AsSpan())
                {
                    if (!l.Variable) continue;
                    int next = Wire.U16(_full, directory + 2 * l.Column);
                    int bytes = next - block;
                    if (bytes != 0 && l.Field.policy == CompressionPolicy.FixedBudget && l.Bits > cap)
                    {
                        int count = Wire.U16(_full, block + 1) / l.Stride;
                        bytes = Math.Min(bytes, 3 + (count * l.ScalarBits(cap) + 7) / 8);
                    }
                    estimated += bytes;
                    block = next;
                }
                if (estimated > budget) continue;
                bool raw = !EncodeFixed(source, start, cap, false);
                if (raw)
                {
                    dir = start + (_schema.RawFixedBits + 7) / 8;
                    EncodeFixed(source, start, cap, true);
                }
                _packet[14] = (byte)(mask | cap | (raw ? 64 : 0));
                int end = RepackColumns(source, cap, directory, dir);
                if (end > 0 && end + 4 <= budget) return end + 4;
            }
            return 0;
        }

        private int RepackColumns(TNMCFrame source, int cap, int directory, int dir)
        {
            int block = directory + 2 * _schema.Columns;
            int pos = dir + 2 * _schema.Columns;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var l = ref _schema.Fields[i];
                if (!l.Variable) continue;
                int next = Wire.U16(_full, directory + 2 * l.Column);
                int bytes = next - block;
                bool copy = bytes != 0;
                if (copy && l.Field.policy == CompressionPolicy.FixedBudget && l.Bits > cap)
                {
                    int length = source.Lengths[i];
                    int packed = 3 + (length / l.Stride * l.ScalarBits(cap) + 7) / 8;
                    bool wasPacked = _full[block] == (byte)BlockMode.Packed;
                    if (wasPacked || packed < bytes)
                    {
                        int bit = (pos + 3) * 8;
                        if (Quantization.Encode(l, cap, source.Data, l.Offset, length, _packet, ref bit))
                        {
                            _packet[pos] = (byte)BlockMode.Packed;
                            Wire.Put16(_packet, pos + 1, length);
                            bytes = packed;
                            copy = false;
                        }
                        else if (wasPacked) return 0;
                    }
                }
                if (copy) Buffer.BlockCopy(_full, block, _packet, pos, bytes);
                pos += bytes;
                block = next;
                Wire.Put16(_packet, dir + 2 * l.Column, pos);
            }
            return pos;
        }

        private bool EncodeFixed(TNMCFrame source, int start, int cap, bool raw)
        {
            int bit = start * 8;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var l = ref _schema.Fields[i];
                if (l.Variable) continue;
                if (_bounded != null && !BoundedBlock.Valid(l, source.Data)) return false;
                if (!source.Has(i))
                {
                    int remaining = raw && l.Scalar != FieldType.Bool ? l.Size * 8 : l.ScalarBits(cap);
                    for (; remaining > 0; remaining -= 32) Wire.Pack(_packet, ref bit, 0, Math.Min(remaining, 32));
                }
                else if (!Quantization.Encode(l, raw ? 32 : l.Precision(cap), source.Data, l.Offset,
                    l.Size, _packet, ref bit)) return false;
            }
            return true;
        }

        public bool TryDecode(byte[] packet, int length, TNMCFrame destination) =>
            TryDecode(packet, 0, length, destination);

        public bool TryDecode(byte[] packet, int offset, int length, TNMCFrame destination)
        {
            if (destination?.Schema != _schema || packet == null || offset < 0 || length < _schema.MinPacketSize ||
                length > _schema.MaxPacketSize || offset > packet.Length - length || offset > int.MaxValue / 8 - length)
                return false;
            if (_schema.IsCompact)
            {
                if (!DecodeCompact(packet, offset, length)) return false;
                destination.SwapWith(_scratch);
                return true;
            }
            int end = offset + length - 4;
            if (Wire.U32(packet, offset) != Magic || Wire.U16(packet, offset + 12) != length ||
                packet[offset + 15] + 1 != _schema.Count ||
                Wire.U32(packet, offset + 4) != (uint)_schema.Fingerprint ||
                Wire.U32(packet, offset + 8) != (uint)(_schema.Fingerprint >> 32) ||
                Wire.Crc(packet, offset, end) != Wire.U32(packet, end)) return false;
            int flags = packet[offset + 14];
            int cap = flags & 63;
            if (cap < 2 || cap > 24 || (cap != 24 && !_schema.Adjustable)) return false;
            bool raw = (flags & 64) != 0;
            bool masked = (flags & 128) != 0;
            int mask = offset + 16;
            int start = mask + (masked ? (_schema.Count + 7) / 8 : 0);
            int fixedBits = raw ? _schema.RawFixedBits : _schema.FixedBits[cap];
            int directory = start + (fixedBits + 7) / 8;
            int p = directory + _schema.Columns * 2;
            if (p > end) return false;
            int bit = start * 8;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var l = ref _schema.Fields[i];
                bool present = !masked || (packet[mask + (i >> 3)] & (1 << (i & 7))) != 0;
                _scratch.Lengths[i] = -1;
                if (l.Variable)
                {
                    int next = offset + Wire.U16(packet, directory + l.Column * 2);
                    if (next > end || next < p) return false;
                    if (present)
                    {
                        if (!_blocks.Decode(l, cap, packet, p, next, _scratch, i)) return false;
                    }
                    else if (p != next) return false;
                    p = next;
                }
                else if (present)
                {
                    if (!Quantization.Decode(l, raw ? 32 : l.Precision(cap), packet, ref bit, _scratch.Data,
                        l.Offset, l.Size)) return false;
                    _scratch.Lengths[i] = l.Size;
                }
                else bit += raw && l.Scalar != FieldType.Bool ? l.Size * 8 : l.ScalarBits(cap);
            }
            if (p != end) return false;
            destination.SwapWith(_scratch);
            return true;
        }
    }
}
