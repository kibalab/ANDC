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

        public TNMCCodec(TNMCModel model)
        {
            if (!model || model.Header == null) throw new ArgumentException("Use an imported TNMC model.", nameof(model));
            _model = model;
            _basis = new float[3 * model.JointCount];
            _latent = new float[2 * model.LatentSize];
            _decoded = new Quaternion[model.JointCount];
        }

        public bool TryEncode(Vector3 hipsPosition, Quaternion hipsRotation, Quaternion[] rotations, byte[] packet)
        {
            if (packet == null || packet.Length != _model.PacketSize ||
                rotations == null || rotations.Length != _model.JointCount ||
                !Finite(hipsPosition) || !Valid(hipsRotation)) return false;

            for (int i = 0; i < rotations.Length; i++)
            {
                if (!Valid(rotations[i])) return false;
                Quaternion delta = Canonical(Quaternion.Inverse(_model.Reference(i)) * rotations[i].normalized);
                float scale = 4f / (1f + delta.w);
                _basis[i * 3] = delta.x * scale;
                _basis[i * 3 + 1] = delta.y * scale;
                _basis[i * 3 + 2] = delta.z * scale;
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
            var weights = _model.Encoder;
            int cursor = 0;
            for (int i = PrefixSize; i < packet.Length; i++)
            {
                float a = weights[cursor++];
                for (int j = 0; j < _basis.Length; j++) a += _basis[j] * weights[cursor++];
                packet[i] = (byte)(128 + Mathf.RoundToInt((float)Math.Tanh(a) * 127f));
            }
            return true;
        }

        public bool TryDecode(byte[] packet, Quaternion[] rotations, out Vector3 hipsPosition, out Quaternion hipsRotation)
        {
            hipsPosition = Vector3.zero;
            hipsRotation = Quaternion.identity;
            if (packet == null || packet.Length != _model.PacketSize ||
                rotations == null || rotations.Length != _model.JointCount) return false;
            byte[] header = _model.Header;
            for (int i = 0; i < header.Length; i++)
                if (packet[i] != header[i]) return false;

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

            int k = _model.LatentSize;
            for (int i = 0; i < k; i++)
            {
                int value = packet[PrefixSize + i];
                if (value == 0) return false;
                float z = (value - 128) / 127f;
                _latent[i] = z;
                _latent[k + i] = z * z;
            }
            var weights = _model.Decoder;
            int cursor = 0;
            for (int i = 0; i < _basis.Length; i++)
            {
                float a = weights[cursor++];
                for (int j = 0; j < _latent.Length; j++) a += _latent[j] * weights[cursor++];
                _basis[i] = a;
            }
            for (int i = 0; i < rotations.Length; i++)
            {
                var v = new Vector3(_basis[i * 3], _basis[i * 3 + 1], _basis[i * 3 + 2]) * 0.25f;
                float s = v.sqrMagnitude;
                float inv = 1f / (1f + s);
                v *= 2f * inv;
                _decoded[i] = _model.Reference(i) * new Quaternion(v.x, v.y, v.z, (1f - s) * inv);
            }

            Array.Copy(_decoded, rotations, rotations.Length);
            hipsPosition = position;
            hipsRotation = root.normalized;
            return true;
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
