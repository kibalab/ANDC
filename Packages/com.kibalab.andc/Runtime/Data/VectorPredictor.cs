using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace K13A.ANDC
{
    internal sealed class VectorPredictor
    {
        internal const int NumericRecordBytes = sizeof(ushort) + sizeof(float);
        private readonly ANDCVectorModel _model;
        private readonly float[] _features;
        private readonly float[] _latent;
        private readonly Layout _layout;
        private readonly int _record;
        private readonly Quaternion[] _predicted;
        private readonly float[] _errors;
        private readonly byte[] _alternative;
        private readonly float[] _original;
        private readonly byte[] _unpacked;
        private readonly PoseRefinement _refinement;

        internal VectorPredictor(in Layout layout, bool compact = false, int slots = 0, int maxBytes = 0)
        {
            _layout = layout;
            _model = layout.Field.model;
            _features = new float[_model.Features];
            _latent = new float[2 * _model.LatentSize];
            _record = _model.Rotations ? 2 + (layout.ScalarBits(24) + 7) / 8 : NumericRecordBytes;
            if (!compact) return;
            _unpacked = new byte[Math.Max(maxBytes, _model.LatentBytes)];
            if (maxBytes != 0)
            {
                if (_model.Rotations && _model.IsLinear)
                    _refinement = new PoseRefinement(_model, layout.Field.tolerance);
                return;
            }
            if (_model.Rotations)
            {
                if (!_model.IsLinear)
                {
                    _alternative = new byte[_model.LatentBytes + 4 * slots];
                    _original = new float[_model.LatentSize];
                }
                if (slots > 0 || !_model.IsLinear) _predicted = new Quaternion[_model.Reference.Length];
                if (slots > 0) _errors = new float[_predicted.Length];
            }
        }

        private static Quaternion Read(byte[] data, int cursor) => new Quaternion(
            Wire.Float(data, cursor), Wire.Float(data, cursor + 4),
                Wire.Float(data, cursor + 8), Wire.Float(data, cursor + 12));

        private Quaternion Rotation(int i)
        {
            int cursor = i * 3;
            var v = new Vector3(_features[cursor], _features[cursor + 1], _features[cursor + 2]);
            return _model.Reference[i] * ANDCCodec.Unproject(v);
        }

        private bool Project(byte[] data, int start)
        {
            if (_model.Rotations)
            {
                var input = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(start, _model.InputBytes));
                for (int i = 0; i < _model.Reference.Length; i++)
                {
                    Quaternion q = input[i];
                    if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < 0.0001f)) return false;
                    Vector3 v = ANDCCodec.Project(Quaternion.Inverse(_model.Reference[i]) * q.normalized);
                    _features[i * 3] = v.x;
                    _features[i * 3 + 1] = v.y;
                    _features[i * 3 + 2] = v.z;
                }
            }
            else
            {
                Buffer.BlockCopy(data, start, _features, 0, _model.InputBytes);
                foreach (float v in _features)
                    if (!(Math.Abs(v) < float.PositiveInfinity)) return false;
            }
            return true;
        }

        private bool Reconstruct()
        {
            _model.DecodeLayer.Run(_latent, _features);
            foreach (float v in _features)
                if (!(Math.Abs(v) < float.PositiveInfinity)) return false;
            return true;
        }

        internal int Encode(byte[] data, int start, byte[] packet, int cursor, int limit, bool compact = false)
        {
            int bytes = _model.LatentBytes;
            if (bytes > limit || !Project(data, start)) return 0;
            _model.EncodeLayer.Run(_features, _latent);
            for (int i = 0; i < _model.LatentSize; i++)
                if (!(Math.Abs(_latent[i]) < float.PositiveInfinity)) return 0;
            if (compact)
            {
                int slots = (limit - bytes) / 4;
                if (_model.Rotations)
                {
                    var joints = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(start, _model.InputBytes));
                    bytes = EncodeRotations(joints, packet, cursor, slots);
                    if (bytes == 0) return 0;
                }
                else
                {
                    AdaptiveLatent.Encode(packet, cursor, bytes, _model.Widths, _latent, true);
                    if (!Reconstruct()) return 0;
                }
                return CompactScales.Pack(packet, cursor, bytes, (_model.LatentSize + 15) / 16);
            }
            AdaptiveLatent.Encode(packet, cursor, bytes, _model.Widths, _latent);
            if (!Reconstruct()) return 0;
            bool rotations = _model.Rotations;
            int stride = rotations ? 16 : 4;
            int count = _model.InputBytes / stride;
            for (int i = 0; i < count; i++)
            {
                int offset = start + i * stride;
                if (rotations)
                {
                    Quaternion delta = Quaternion.Inverse(Read(data, offset)) * Rotation(i);
                    float sin = Mathf.Sqrt(delta.x * delta.x + delta.y * delta.y + delta.z * delta.z);
                    if (2 * Mathf.Rad2Deg * Mathf.Atan2(sin, Mathf.Abs(delta.w)) <= _layout.Field.tolerance) continue;
                }
                else
                {
                    float value = Wire.Float(data, offset);
                    if (Math.Abs((double)_features[i] - value) <= _layout.MaxComponentError(value)) continue;
                }
                if (bytes + _record > limit) return 0;
                Wire.Put16(packet, cursor + bytes, i);
                if (rotations && _layout.Bits != 32)
                {
                    int bit = (cursor + bytes + 2) * 8;
                    if (!Quantization.Encode(_layout, _layout.Bits, data, offset, 16, packet, ref bit)) return 0;
                }
                else Buffer.BlockCopy(data, offset, packet, cursor + bytes + 2, stride);
                bytes += _record;
            }
            return bytes;
        }

        internal bool ProjectPose(byte[] data, int start, float[] output, bool fit)
        {
            if (!Project(data, start)) return false;
            if (fit && _refinement != null) Array.Copy(_features, _refinement.Target, _features.Length);
            _model.EncodeLayer.Run(_features, output);
            for (int i = 0; i < _model.LatentSize; i++)
                if (!(Math.Abs(output[i]) < float.PositiveInfinity)) return false;
            return true;
        }

        internal bool RefinePose(float[] input, LatentLayout profile, byte[] packet, int bytes, byte[] preview, int remaining)
        {
            if (_refinement == null) return false;
            var scales = bytes == profile.Size ? packet : _unpacked;
            return _refinement.TryAdjust(input, _latent, _features, profile, scales, packet, bytes, remaining)
                && Decode(packet, 0, bytes, preview, 0, true, profile);
        }

        internal int Predict(float[] input, LatentLayout layout, byte[] packet, int cursor, byte[] predicted)
        {
            Array.Copy(input, _latent, input.Length);
            int bytes = layout.Size;
            AdaptiveLatent.Encode(packet, cursor, bytes, layout.Widths, _latent, true,
                _model.IsLinear ? _model.Importance : null);
            bytes = CompactScales.Pack(packet, cursor, bytes, (_model.LatentSize + 15) / 16);
            return Decode(packet, cursor, cursor + bytes, predicted, 0, true, layout) ? bytes : 0;
        }

        private int EncodeRotations(ReadOnlySpan<Quaternion> joints, byte[] packet, int cursor, int slots)
        {
            if (_model.IsLinear)
            {
                int size = _model.LatentBytes;
                AdaptiveLatent.Encode(packet, cursor, size, _model.Widths, _latent, true, _model.Importance);
                if (slots == 0) return size;
                if (!Reconstruct()) return 0;
                return size + 4 * WriteCorrections(joints, packet, cursor + size, slots);
            }
            Array.Copy(_latent, _original, _original.Length);
            int bytes = Candidate(joints, packet, cursor, slots, false, out float peak, out float sum);
            Array.Copy(_original, _latent, _original.Length);
            int refined = Candidate(joints, _alternative, 0, slots, true, out float nextPeak, out float nextSum);
            if (refined == 0 || (bytes > 0 && (refined > bytes || nextPeak > peak || nextSum > sum)))
                return bytes;
            Buffer.BlockCopy(_alternative, 0, packet, cursor, refined);
            return refined;
        }

        private int WriteCorrections(ReadOnlySpan<Quaternion> joints, byte[] packet, int start, int slots)
        {
            for (int i = 0; i < joints.Length; i++) _predicted[i] = Rotation(i);
            return slots == 0 ? 0 : RotationCorrections.Write(joints, _predicted, _errors, packet,
                start, slots, _layout.Field.tolerance);
        }

        private int Candidate(ReadOnlySpan<Quaternion> joints, byte[] packet, int cursor, int slots, bool refine,
            out float peak, out float sum)
        {
            peak = sum = 0;
            int bytes = _model.LatentBytes;
            AdaptiveLatent.Encode(packet, cursor, bytes, _model.Widths, _latent, refine);
            if (!Reconstruct()) return 0;
            int count = WriteCorrections(joints, packet, cursor + bytes, slots);
            if (!RotationCorrections.Apply(_predicted, packet, cursor + bytes, count)) return 0;
            for (int i = 0; i < joints.Length; i++)
            {
                var q = Quaternion.Inverse(joints[i]) * _predicted[i];
                float angle = Mathf.Atan2(Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z), Mathf.Abs(q.w));
                peak = Mathf.Max(peak, angle);
                sum += angle;
            }
            return bytes + 4 * count;
        }

        internal bool Decode(byte[] packet, int cursor, int end, byte[] data, int start, bool compact = false,
            LatentLayout profile = null)
        {
            int size = profile?.Size ?? _model.LatentBytes;
            int saved = compact ? (size - (end - cursor)) & 3 : 0;
            int bytes = size - saved;
            int stride = _model.Rotations ? 16 : 4;
            int count = _model.InputBytes / stride;
            int tail = end - cursor - bytes;
            int record = compact ? 4 : _record;
            if (tail < 0 || tail % record != 0 || tail / record > count) return false;
            if (saved > 0 && !CompactScales.Unpack(packet, cursor, saved,
                (_model.LatentSize + 15) / 16, _unpacked, size))
                return false;
            if (!AdaptiveLatent.TryDecode(saved == 0 ? packet : _unpacked, saved == 0 ? cursor : 0,
                profile?.Widths ?? _model.Widths, _latent) || !Reconstruct()) return false;
            if (!_model.Rotations) Buffer.BlockCopy(_features, 0, data, start, _model.InputBytes);
            else
            {
                var output = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(start, _model.InputBytes));
                for (int i = 0; i < count; i++)
                {
                    Quaternion q = Rotation(i);
                    if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < 0.0001f)) return false;
                    output[i] = q;
                }
            }
            if (compact)
            {
                if (tail == 0) return true;
                var joints = MemoryMarshal.Cast<byte, Quaternion>(data.AsSpan(start, _model.InputBytes));
                return _model.Rotations && RotationCorrections.Apply(joints, packet, end - tail, tail / 4);
            }
            int last = -1;
            for (cursor += _model.LatentBytes; cursor < end; cursor += _record)
            {
                int index = Wire.U16(packet, cursor);
                if (index <= last || index >= count) return false;
                if (_model.Rotations && _layout.Bits != 32)
                {
                    int bit = (cursor + 2) * 8;
                    if (!Quantization.Decode(_layout, _layout.Bits, packet, ref bit, data, start + index * stride, 16))
                        return false;
                }
                else Buffer.BlockCopy(packet, cursor + 2, data, start + index * stride, stride);
                last = index;
            }
            return true;
        }
    }
}
