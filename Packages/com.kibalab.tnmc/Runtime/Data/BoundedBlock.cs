using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace K13A.TNMC
{
    internal sealed class BoundedBlock
    {
        internal const byte Packed = 16;
        internal const byte Raw = 20;
        internal const byte RawFrame = 24;

        private readonly Layout _layout;
        private readonly VectorPredictor _predictor;
        private readonly byte[] _preview;
        private readonly byte[] _records;
        private readonly int _packedBytes;
        private readonly int _latentBytes;
        private readonly float _limit;
        private readonly bool _rotation;

        internal BoundedBlock(in Layout layout)
        {
            _layout = layout;
            _predictor = new VectorPredictor(layout, true);
            _packedBytes = (layout.ScalarBits(24) * layout.Field.capacity + 7) / 8;
            _latentBytes = layout.Field.model.LatentBytes;
            _rotation = layout.Scalar == FieldType.Quaternion;
            if (!_rotation) return;
            _preview = new byte[layout.Size];
            _records = new byte[layout.Field.capacity * 4];
            double angle = Math.Clamp(layout.Field.tolerance - .00025, 0, 180);
            _limit = (float)Math.Pow(Math.Tan(angle * Math.PI / 360), 2);
        }

        internal static bool Valid(in Layout l, byte[] data)
        {
            if (l.Scalar < FieldType.Float32 || l.Scalar > FieldType.Quaternion) return true;
            var bytes = data.AsSpan(l.Offset, l.Size);
            if (l.Scalar == FieldType.Quaternion)
            {
                foreach (var q in MemoryMarshal.Cast<byte, Quaternion>(bytes))
                    if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < .0001f)) return false;
            }
            else
            {
                foreach (float v in MemoryMarshal.Cast<byte, float>(bytes))
                    if (!(Math.Abs(v) < float.PositiveInfinity)) return false;
            }
            return true;
        }

        internal bool WriteRaw(byte[] data, byte[] packet, int p, bool frame)
        {
            if (!Valid(_layout, data)) return false;
            packet[8] = frame ? RawFrame : Raw;
            Buffer.BlockCopy(data, _layout.Offset, packet, p, _layout.Size);
            return true;
        }

        internal int Encode(byte[] data, byte[] packet, int p)
        {
            packet[8] = 0;
            int n = 0;
            if (_latentBytes <= _layout.Size)
                n = _rotation ? EncodePose(data, packet, p) :
                    _predictor.Encode(data, _layout.Offset, packet, p, _layout.Size);
            if (n > 0 && n <= _packedBytes) return n;
            if (!Valid(_layout, data)) return 0;
            int bit = p * 8;
            if (_layout.Bits != 32 && Quantization.Encode(_layout, _layout.Bits, data, _layout.Offset,
                _layout.Size, packet, ref bit))
            {
                packet[8] = Packed;
                return _packedBytes;
            }
            if (n > 0 && !_rotation)
            {
                packet[8] = 0;
                return _predictor.Encode(data, _layout.Offset, packet, p, _layout.Size);
            }
            return WriteRaw(data, packet, p, false) ? _layout.Size : 0;
        }

        private bool Within(Quaternion q) =>
            q.x * q.x + q.y * q.y + q.z * q.z <= _limit * q.w * q.w;

        private int EncodePose(byte[] data, byte[] packet, int p)
        {
            int bytes = _predictor.Predict(data, _layout.Offset, packet, p, _preview);
            if (bytes == 0) return 0;
            var input = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(_layout.Offset, _layout.Size));
            var decoded = MemoryMarshal.Cast<byte, Quaternion>(_preview.AsSpan());
            int count = 0;
            for (int i = 0; i < input.Length; i++)
            {
                Quaternion delta = Quaternion.Inverse(decoded[i]) * input[i];
                if (Within(delta)) continue;
                if (bytes + 4 * (count + 1) > _packedBytes) return 0;
                if (!RotationCorrections.TryWrite(_records, count * 4, i, TNMCCodec.Project(delta.normalized))) return 0;
                count++;
            }
            if (!RotationCorrections.Apply(decoded, _records, 0, count)) return 0;
            for (int j = 0; j < count; j++)
            {
                int i = _records[4 * j] & 63;
                if (!Within(Quaternion.Inverse(decoded[i]) * input[i])) return 0;
            }
            packet[8] = (byte)(_latentBytes - bytes);
            Buffer.BlockCopy(_records, 0, packet, p + bytes, 4 * count);
            return bytes + 4 * count;
        }

        internal bool Decode(byte[] packet, byte control, int p, int end, byte[] data)
        {
            if (control == RawFrame || control == Raw)
            {
                if (end - p != _layout.Size) return false;
                Buffer.BlockCopy(packet, p, data, _layout.Offset, _layout.Size);
                return Valid(_layout, data);
            }
            if (control == Packed)
            {
                int bit = p * 8;
                return _layout.Bits != 32 && end - p == _packedBytes && Quantization.Decode(_layout,
                    _layout.Bits, packet, ref bit, data, _layout.Offset, _layout.Size) && Valid(_layout, data);
            }
            if (!_rotation)
                return control == 0 && _predictor.Decode(packet, p, end, data, _layout.Offset) && Valid(_layout, data);
            int start = p + _latentBytes - control;
            if (control > 3 || start <= p || start > end || ((end - start) & 3) != 0) return false;
            int previous = -1;
            for (int i = start; i < end; i += 4)
            {
                int joint = packet[i] & 63;
                if (joint <= previous) return false;
                previous = joint;
            }
            return _predictor.Decode(packet, p, end, data, _layout.Offset, true);
        }
    }
}
