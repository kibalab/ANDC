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
        private readonly BlockCodec _blocks;

        public TNMCStream(TNMCSchema schema)
        {
            _schema = schema ?? throw new ArgumentNullException(nameof(schema));
            _scratch = new TNMCFrame(schema);
            _packet = new byte[schema.MaxPacketSize];
            _blocks = new BlockCodec(schema.Target);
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
            if (source?.Schema != _schema || packet == null || offset < 0 || budget < Overhead ||
                offset > packet.Length - budget) return false;
            int length = Encode(source, 24);
            if (length > budget)
            {
                if (!_schema.Adjustable) return false;
                int low = 2, high = 23;
                while (low <= high)
                {
                    int mid = (low + high) / 2;
                    if (Encode(source, mid) <= budget) low = mid + 1;
                    else high = mid - 1;
                }
                if (high < 2) return false;
                length = Encode(source, high);
                if (length > budget) return false;
            }
            Wire.Put16(_packet, 12, length);
            Wire.Put32(_packet, length - 4, Wire.Crc(_packet, 0, length - 4));
            Buffer.BlockCopy(_packet, 0, packet, offset, length);
            written = length;
            return true;
        }

        private int Encode(TNMCFrame source, int cap)
        {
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

        private bool EncodeFixed(TNMCFrame source, int start, int cap, bool raw)
        {
            int bit = start * 8;
            for (int i = 0; i < _schema.Count; i++)
            {
                ref readonly var l = ref _schema.Fields[i];
                if (l.Variable) continue;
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
            if (destination?.Schema != _schema || packet == null || offset < 0 || length < Overhead ||
                length > _schema.MaxPacketSize || offset > packet.Length - length || offset > int.MaxValue / 8 - length)
                return false;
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
