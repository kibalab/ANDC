using System;
using UnityEngine;

namespace K13A.TNMC
{
    internal sealed class VectorPredictor
    {
        private readonly TNMCVectorModel _model;
        private readonly float[] _features;
        private readonly float[] _latent;
        private readonly float _tolerance;

        internal VectorPredictor(TNMCField field)
        {
            _model = field.model;
            _features = new float[_model.Features];
            _latent = new float[2 * _model.LatentSize];
            _tolerance = field.tolerance;
        }

        private static Quaternion Read(byte[] data, int p) => new Quaternion(
            Wire.Float(data, p), Wire.Float(data, p + 4), Wire.Float(data, p + 8), Wire.Float(data, p + 12));

        private Quaternion Rotation(int i)
        {
            int p = i * 3;
            var v = new Vector3(_features[p], _features[p + 1], _features[p + 2]);
            return _model.Reference[i] * TNMCCodec.Unproject(v);
        }

        private bool Project(byte[] data, int start)
        {
            if (_model.Rotations)
            {
                for (int i = 0; i < _model.Reference.Length; i++)
                {
                    Quaternion q = Read(data, start + i * 16);
                    if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < 0.0001f)) return false;
                    Vector3 v = TNMCCodec.Project(Quaternion.Inverse(_model.Reference[i]) * q.normalized);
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
            TNMCCodec.Dense(_latent, _model.Decoder, _features, _features.Length);
            foreach (float v in _features)
                if (!(Math.Abs(v) < float.PositiveInfinity)) return false;
            return true;
        }

        internal int Encode(byte[] data, int start, byte[] packet, int p, int limit)
        {
            int bytes = _model.LatentBytes;
            if (bytes > limit || !Project(data, start)) return 0;
            TNMCCodec.Dense(_features, _model.Encoder, _latent, _model.LatentSize);
            for (int i = 0; i < _model.LatentSize; i++)
                if (!(Math.Abs(_latent[i]) < float.PositiveInfinity)) return 0;
            AdaptiveLatent.Encode(packet, p, bytes, _model.Widths, _latent);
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
                    if (2 * Mathf.Rad2Deg * Mathf.Atan2(sin, Mathf.Abs(delta.w)) <= _tolerance) continue;
                }
                else if (Math.Abs((double)_features[i] - Wire.Float(data, offset)) <= _tolerance) continue;
                if (bytes + 2 + stride > limit) return 0;
                Wire.Put16(packet, p + bytes, i);
                Buffer.BlockCopy(data, offset, packet, p + bytes + 2, stride);
                bytes += 2 + stride;
            }
            return bytes;
        }

        internal bool Decode(byte[] packet, int p, int end, byte[] data, int start)
        {
            int stride = _model.Rotations ? 16 : 4;
            int count = _model.InputBytes / stride;
            int tail = end - p - _model.LatentBytes;
            if (tail < 0 || tail % (2 + stride) != 0 ||
                !AdaptiveLatent.TryDecode(packet, p, _model.Widths, _latent) || !Reconstruct()) return false;
            if (!_model.Rotations) Buffer.BlockCopy(_features, 0, data, start, _model.InputBytes);
            else
            {
                for (int i = 0; i < count; i++)
                {
                    Quaternion q = Rotation(i);
                    if (!(Math.Abs(Quaternion.Dot(q, q) - 1) < 0.0001f)) return false;
                    int at = start + i * 16;
                    Wire.PutFloat(data, at, q.x);
                    Wire.PutFloat(data, at + 4, q.y);
                    Wire.PutFloat(data, at + 8, q.z);
                    Wire.PutFloat(data, at + 12, q.w);
                }
            }
            int last = -1;
            for (p += _model.LatentBytes; p < end; p += 2 + stride)
            {
                int index = Wire.U16(packet, p);
                if (index <= last || index >= count) return false;
                Buffer.BlockCopy(packet, p + 2, data, start + index * stride, stride);
                last = index;
            }
            return true;
        }
    }
}
