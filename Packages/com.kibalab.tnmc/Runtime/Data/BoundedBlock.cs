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
        private readonly PoseResidual _residual;
        private readonly int _packedBytes;
        private readonly int _latentBytes;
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
            _residual = new PoseResidual(layout.Field.capacity, layout.Field.tolerance);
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

        private int EncodePose(byte[] data, byte[] packet, int p)
        {
            int bytes = _predictor.Predict(data, _layout.Offset, packet, p, _preview);
            if (bytes == 0) return 0;
            var input = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(_layout.Offset, _layout.Size));
            var decoded = MemoryMarshal.Cast<byte, Quaternion>(_preview.AsSpan());
            int tail = _residual.Write(input, decoded, packet, p + bytes, _packedBytes - bytes, out int mode);
            if (tail < 0) return 0;
            packet[8] = (byte)(mode | (_latentBytes - bytes));
            return bytes + tail;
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
            int start = p + _latentBytes - (control & 3);
            if (control >= Packed || start <= p || start > end ||
                !_predictor.Decode(packet, p, start, data, _layout.Offset, true)) return false;
            var joints = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(_layout.Offset, _layout.Size));
            return _residual.Read(joints, packet, start, end, control & 12);
        }
    }
}
