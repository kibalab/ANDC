using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace K13A.ANDC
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

        private readonly LatentLayout[] _profiles;
        private readonly byte[] _candidate;
        private readonly float[] _input;

        internal BoundedBlock(ANDCSchema schema)
        {
            ref readonly var layout = ref schema.Fields[schema.Count - 1];
            _layout = layout;
            _profiles = schema.Profiles;
            _predictor = new VectorPredictor(layout, true, 0, _profiles?[(int)PoseSearch.Fine].Size ?? 0);
            _packedBytes = (layout.ScalarBits(Wire.MaxPrecision) * layout.Field.capacity + 7) / 8;
            _latentBytes = layout.Field.model.LatentBytes;
            _rotation = layout.Scalar == FieldType.Quaternion;
            if (!_rotation) return;
            _input = new float[layout.Field.model.LatentSize];
            _candidate = new byte[layout.Size];
            _preview = new byte[layout.Size];
            _residual = new PoseResidual(layout.Field.capacity, layout.Field.tolerance);
        }

        internal static bool Valid(in Layout layout, byte[] data)
        {
            if (layout.Scalar < FieldType.Float32 || layout.Scalar > FieldType.Quaternion) return true;
            var bytes = data.AsSpan(layout.Offset, layout.Size);
            if (layout.Scalar == FieldType.Quaternion)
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

        internal bool WriteRaw(byte[] data, byte[] packet, int offset, bool frame)
        {
            if (!Valid(_layout, data)) return false;
            packet[8] = frame ? RawFrame : Raw;
            Buffer.BlockCopy(data, _layout.Offset, packet, offset, _layout.Size);
            return true;
        }

        internal int Encode(byte[] data, byte[] packet, int offset, int budget, PoseSearch search)
        {
            packet[8] = 0;
            int predictedBytes = 0;
            if (_rotation) predictedBytes = EncodePose(data, packet, offset, budget, search);
            else if (_latentBytes <= _layout.Size)
                predictedBytes = _predictor.Encode(data, _layout.Offset, packet, offset, _layout.Size);
            if (predictedBytes > 0 && predictedBytes <= _packedBytes) return predictedBytes;
            if (_packedBytes > budget && _layout.Size > budget) return 0;
            if (!Valid(_layout, data)) return 0;
            int bit = offset * 8;
            if (_layout.Bits != 32 && Quantization.Encode(_layout, _layout.Bits, data, _layout.Offset,
                _layout.Size, packet, ref bit))
            {
                packet[8] = Packed;
                return _packedBytes;
            }
            if (predictedBytes > 0 && !_rotation)
            {
                packet[8] = 0;
                return _predictor.Encode(data, _layout.Offset, packet, offset, _layout.Size);
            }
            return WriteRaw(data, packet, offset, false) ? _layout.Size : 0;
        }

        private PoseSearch Select(int budget)
        {
            var model = _layout.Field.model;
            if (!model.IsLinear) return FittingProfile(PoseSearch.Standard, budget);
            var importance = model.Importance;
            float variance = 0;
            for (int i = 0; i < _input.Length; i += 16)
            {
                float peak = 0, energy = 0;
                int end = Math.Min(i + 16, _input.Length);
                for (int j = i; j < end; j++)
                {
                    int mask = (1 << model.Widths[j / 4]) - 1;
                    peak = Math.Max(peak, 2 * Math.Abs(_input[j]) / mask);
                    energy += importance[j];
                }
                variance += peak * peak * energy;
            }
            float rms = Mathf.Sqrt(variance / (12 * _layout.Field.capacity)) * Mathf.Rad2Deg;
            float relative = rms / _layout.Field.tolerance;
            if (relative > .62f) return FittingProfile(PoseSearch.Fine, budget);
            if (relative < .2f) return PoseSearch.Lean;
            return FittingProfile(relative < .36f ? PoseSearch.Compact : PoseSearch.Standard, budget);
        }

        private PoseSearch FittingProfile(PoseSearch preferred, int budget)
        {
            if (_profiles[(int)preferred].MinimumSize <= budget) return preferred;
            if (preferred == PoseSearch.Fine && _profiles[(int)PoseSearch.Standard].MinimumSize <= budget)
                return PoseSearch.Standard;
            return _profiles[(int)PoseSearch.Compact].MinimumSize <= budget ? PoseSearch.Compact : PoseSearch.Lean;
        }

        private int EncodePose(byte[] data, byte[] packet, int offset, int budget, PoseSearch search)
        {
            bool fit = search == PoseSearch.FitBudget;
            if (!_predictor.ProjectPose(data, _layout.Offset, _input, fit)) return 0;
            if (search == PoseSearch.Adaptive) search = Select(budget);
            bool searchAll = fit || search == PoseSearch.Smallest;
            if (!searchAll && (uint)search >= _profiles.Length) return 0;
            var input = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(_layout.Offset, _layout.Size));
            var decoded = MemoryMarshal.Cast<byte, Quaternion>(_preview.AsSpan());
            int first = searchAll ? 0 : (int)search;
            int end = searchAll ? _profiles.Length : first + 1;
            int limit = Math.Min(_packedBytes, budget);
            int written = 0;
            for (int i = first; i < end; i++)
            {
                var profile = _profiles[i];
                if (profile.Size > _candidate.Length || profile.MinimumSize > limit) continue;
                int bytes = _predictor.Predict(_input, profile, _candidate, 0, _preview);
                if (bytes == 0 || bytes > limit) continue;
                int remaining = limit - bytes;
                int tail = _residual.Write(input, decoded, _candidate, bytes, remaining, out int mode);
                if (tail < 0 && fit && i == (int)PoseSearch.Standard &&
                    _predictor.RefinePose(_input, profile, _candidate, bytes, _preview, remaining))
                    tail = _residual.Write(input, decoded, _candidate, bytes, remaining, out mode);
                if (tail < 0) continue;
                written = bytes + tail;
                packet[8] = (byte)((i << 5) | mode | (profile.Size - bytes));
                Buffer.BlockCopy(_candidate, 0, packet, offset, written);
                if (fit) break;
                limit = written - 1;
            }
            return written;
        }

        internal bool Decode(byte[] packet, byte control, int offset, int end, byte[] data)
        {
            if (control == RawFrame || control == Raw)
            {
                if (end - offset != _layout.Size) return false;
                Buffer.BlockCopy(packet, offset, data, _layout.Offset, _layout.Size);
                return Valid(_layout, data);
            }
            if (control == Packed)
            {
                int bit = offset * 8;
                return _layout.Bits != 32 && end - offset == _packedBytes && Quantization.Decode(_layout,
                    _layout.Bits, packet, ref bit, data, _layout.Offset, _layout.Size) && Valid(_layout, data);
            }
            if (!_rotation)
                return control == 0 && _predictor.Decode(packet, offset, end, data, _layout.Offset)
                    && Valid(_layout, data);
            if ((control & 0x90) != 0) return false;
            var profile = _profiles[control >> 5];
            int start = offset + profile.Size - (control & 3);
            if (start <= offset || start > end ||
                !_predictor.Decode(packet, offset, start, data, _layout.Offset, true, profile)) return false;
            var joints = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(_layout.Offset, _layout.Size));
            return _residual.Read(joints, packet, start, end, control & 12);
        }
    }
}
