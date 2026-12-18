using System;
using UnityEngine;

namespace K13A.TNMC
{
    public sealed class TNMCCodec
    {
        public const int PrefixSize = 32;
        private readonly TNMCModel _model;
        private readonly float[] _basis;
        private readonly float[] _latent;
        private readonly Quaternion[] _decoded;
        private readonly float[] _errors;

        public const float DefaultCorrectionThreshold = 1.5f;
        public float CorrectionThresholdDegrees { get; set; } = DefaultCorrectionThreshold;

        public TNMCCodec(TNMCModel model)
        {
            if (!model || model.Header == null) throw new ArgumentException("Use an imported TNMC model.", nameof(model));
            _model = model;
            _basis = new float[3 * model.JointCount];
            _latent = new float[2 * model.LatentSize];
            _decoded = new Quaternion[model.JointCount];
            _errors = new float[model.JointCount];
        }

        public bool TryEncode(Vector3 hipsPosition, Quaternion hipsRotation, Quaternion[] rotations, byte[] packet)
            => TryEncode(hipsPosition, hipsRotation, rotations, packet, out _);

        public bool TryEncode(Vector3 hipsPosition, Quaternion hipsRotation, Quaternion[] rotations, byte[] packet,
            out int bytesWritten)
        {
            bytesWritten = 0;
            if (packet == null || packet.Length != _model.PacketSize ||
                rotations == null || rotations.Length != _model.JointCount ||
                !Finite(hipsPosition) || !Valid(hipsRotation)) return false;

            for (int i = 0; i < rotations.Length; i++)
            {
                if (!Valid(rotations[i])) return false;
                Vector3 v = Project(Quaternion.Inverse(_model.Reference(i)) * rotations[i].normalized);
                _basis[i * 3] = v.x;
                _basis[i * 3 + 1] = v.y;
                _basis[i * 3 + 2] = v.z;
            }

            Buffer.BlockCopy(_model.Header, 0, packet, 0, 12);
            WriteFloat(packet, 12, hipsPosition.x);
            WriteFloat(packet, 16, hipsPosition.y);
            WriteFloat(packet, 20, hipsPosition.z);
            Quaternion root = Canonical(hipsRotation.normalized);
            for (int i = 0; i < 4; i++)
            {
                int component = Mathf.RoundToInt(Mathf.Clamp(root[i], -1, 1) * 32767f);
                packet[24 + i * 2] = (byte)(component & 255);
                packet[25 + i * 2] = (byte)((component >> 8) & 255);
            }
            bool adaptive = _model.FormatVersion == 2;
            int k = _model.LatentSize;
            Dense(_basis, _model.Encoder, _latent, k);
            if (adaptive)
            {
                AdaptiveLatent.Encode(packet, PrefixSize, _model.PacketSize - PrefixSize, _model.Widths, _latent);
                int count = WriteCorrections(rotations, packet);
                packet[3] = (byte)count;
                bytesWritten = _model.BasePacketSize + 4 * count;
            }
            else
            {
                for (int i = 0; i < k; i++)
                    packet[PrefixSize + i] = (byte)(128 + Mathf.RoundToInt((float)Math.Tanh(_latent[i]) * 127f));
                bytesWritten = _model.PacketSize;
            }
            return true;
        }

        public bool TryDecode(byte[] packet, Quaternion[] rotations, out Vector3 hipsPosition, out Quaternion hipsRotation)
            => TryDecode(packet, packet?.Length ?? 0, rotations, out hipsPosition, out hipsRotation);

        public bool TryDecode(byte[] packet, int length, Quaternion[] rotations, out Vector3 hipsPosition, out Quaternion hipsRotation)
        {
            hipsPosition = Vector3.zero;
            hipsRotation = Quaternion.identity;
            if (packet == null || length > packet.Length || length < _model.BasePacketSize || length > _model.PacketSize ||
                rotations == null || rotations.Length != _model.JointCount) return false;
            byte[] header = _model.Header;
            bool adaptive = _model.FormatVersion == 2;
            for (int i = 0; i < header.Length; i++)
                if (packet[i] != header[i] && !(adaptive && i == 3)) return false;

            var position = new Vector3(ReadFloat(packet, 12), ReadFloat(packet, 16), ReadFloat(packet, 20));
            if (!Finite(position)) return false;
            Quaternion root = default;
            for (int i = 0; i < 4; i++)
            {
                int offset = 24 + i * 2;
                int bits = packet[offset] | (packet[offset + 1] << 8);
                root[i] = (bits >= 32768 ? bits - 65536 : bits) / 32767f;
            }
            if (Mathf.Abs(Quaternion.Dot(root, root) - 1f) > 0.001f) return false;

            if (adaptive)
            {
                int end = _model.BasePacketSize + packet[3] * 4;
                if (end > length || (length != end && length != _model.PacketSize)) return false;
                for (int i = end; i < length; i++)
                    if (packet[i] != 0) return false;
                if (!AdaptiveLatent.TryDecode(packet, PrefixSize, _model.Widths, _latent)) return false;
            }
            else
            {
                int k = _model.LatentSize;
                for (int i = 0; i < k; i++)
                {
                    int value = packet[PrefixSize + i];
                    if (value == 0) return false;
                    float z = (value - 128) / 127f;
                    _latent[i] = z;
                    _latent[k + i] = z * z;
                }
            }
            Reconstruct();
            if (adaptive && !ApplyCorrections(packet)) return false;
            Array.Copy(_decoded, rotations, rotations.Length);
            hipsPosition = position;
            hipsRotation = root.normalized;
            return true;
        }

        internal static void Dense(float[] input, float[] weights, float[] output, int rows)
        {
            int cursor = 0;
            int stop = input.Length & ~3;
            for (int i = 0; i < rows; i++)
            {
                float sum = weights[cursor++];
                int j = 0;
                for (; j < stop; j += 4)
                {
                    sum = sum + input[j] * weights[cursor] + input[j + 1] * weights[cursor + 1]
                        + input[j + 2] * weights[cursor + 2] + input[j + 3] * weights[cursor + 3];
                    cursor += 4;
                }
                for (; j < input.Length; j++) sum += input[j] * weights[cursor++];
                output[i] = sum;
            }
        }

        private void Reconstruct()
        {
            Dense(_latent, _model.Decoder, _basis, _basis.Length);
            for (int i = 0; i < _decoded.Length; i++)
            {
                var v = new Vector3(_basis[i * 3], _basis[i * 3 + 1], _basis[i * 3 + 2]);
                _decoded[i] = _model.Reference(i) * Unproject(v);
            }
        }

        private int WriteCorrections(Quaternion[] rotations, byte[] packet)
        {
            if (_model.MaxCorrections == 0 || CorrectionThresholdDegrees >= 180) return 0;
            Reconstruct();
            float limit = Mathf.Sin(Mathf.Max(0, CorrectionThresholdDegrees) * Mathf.Deg2Rad * 0.5f);
            for (int i = 0; i < rotations.Length; i++)
            {
                Quaternion delta = Quaternion.Inverse(_decoded[i]) * rotations[i].normalized;
                _errors[i] = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z;
            }
            int count = 0;
            while (count < _model.MaxCorrections)
            {
                int joint = -1;
                float largest = limit * limit;
                for (int i = 0; i < _errors.Length; i++)
                {
                    if (_errors[i] <= largest) continue;
                    joint = i;
                    largest = _errors[i];
                }
                if (joint < 0) break;
                _errors[joint] = 0;
                Vector3 v = Project(Quaternion.Inverse(_decoded[joint]) * rotations[joint].normalized);
                float peak = Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));
                int band = 0;
                while (band < 3 && peak > Range(band)) band++;
                float scale = 127f / Range(band);
                if (peak * scale <= 0.5f) continue;
                int offset = _model.BasePacketSize + count * 4;
                packet[offset] = (byte)(joint | (band << 6));
                for (int j = 0; j < 3; j++)
                    packet[offset + 1 + j] = (byte)(128 + Mathf.Clamp(Mathf.RoundToInt(v[j] * scale), -127, 127));
                count++;
            }
            return count;
        }

        private bool ApplyCorrections(byte[] packet)
        {
            ulong seen = 0;
            for (int i = 0; i < packet[3]; i++)
            {
                int offset = _model.BasePacketSize + 4 * i;
                int joint = packet[offset] & 63;
                if (joint >= _decoded.Length || (seen & (1UL << joint)) != 0) return false;
                seen |= 1UL << joint;
                if (packet[offset + 1] == 0 || packet[offset + 2] == 0 || packet[offset + 3] == 0) return false;
                var v = new Vector3(packet[offset + 1] - 128, packet[offset + 2] - 128, packet[offset + 3] - 128);
                _decoded[joint] *= Unproject(v * (Range(packet[offset] >> 6) / 127f));
            }
            return true;
        }

        private static float Range(int band) => band == 0 ? 1f / 64 : band == 1 ? 1f / 8 : band == 2 ? 0.5f : 4f;

        internal static Vector3 Project(Quaternion q)
        {
            q = Canonical(q);
            return new Vector3(q.x, q.y, q.z) * (4f / (1f + q.w));
        }

        internal static Quaternion Unproject(Vector3 v)
        {
            v *= 0.25f;
            float s = v.sqrMagnitude;
            float inv = 1f / (1f + s);
            v *= 2f * inv;
            return new Quaternion(v.x, v.y, v.z, (1f - s) * inv);
        }

        private static Quaternion Canonical(Quaternion q)
        {
            float sign = q.w;
            if (sign == 0) sign = q.x;
            if (sign == 0) sign = q.y;
            if (sign == 0) sign = q.z;
            return sign < 0 ? new Quaternion(-q.x, -q.y, -q.z, -q.w) : q;
        }

        private static bool Valid(Quaternion q)
        {
            float norm = Quaternion.Dot(q, q);
            return norm > 1e-10f && norm < float.PositiveInfinity;
        }

        private static bool Finite(Vector3 p) =>
            Mathf.Abs(p.x) < float.PositiveInfinity && Mathf.Abs(p.y) < float.PositiveInfinity &&
            Mathf.Abs(p.z) < float.PositiveInfinity;

        private static void WriteFloat(byte[] packet, int offset, float value)
        {
            int bits = BitConverter.SingleToInt32Bits(value);
            for (int j = 0; j < 4; j++) packet[offset + j] = (byte)((bits >> (8 * j)) & 255);
        }

        private static float ReadFloat(byte[] packet, int offset) =>
            BitConverter.Int32BitsToSingle(packet[offset] | packet[offset + 1] << 8 |
                packet[offset + 2] << 16 | packet[offset + 3] << 24);
    }
}
