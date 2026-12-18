using UnityEngine;

namespace K13A.TNMC
{
    [DisallowMultipleComponent, RequireComponent(typeof(Animator))]
    public sealed class TNMCHumanoid : MonoBehaviour
    {
        [SerializeField] private TNMCModel model;
        public bool useCompact;
        [Range(0, 180)] public float correctionThresholdDegrees = TNMCCodec.DefaultCorrectionThreshold;
        private TNMCModel _bound;
        private Animator _animator;
        private Avatar _avatar;
        private TNMCCodec _codec;
        private TNMCStream _stream;
        private TNMCFrame _frame;
        private float _threshold;
        private Transform _hips;
        private Transform[] _bones;
        private Quaternion[] _rotations;

        public TNMCSchema CompactSchema => _frame?.Schema;

        public TNMCModel Model
        {
            get => model;
            set => model = value;
        }

        public bool Bind()
        {
            _bound = null;
            _frame = null;
            _stream = null;
            _codec = null;
            _animator = GetComponent<Animator>();
            if (!model || !_animator || !_animator.isHuman || !_animator.avatar.isValid) return false;
            _hips = _animator.GetBoneTransform(HumanBodyBones.Hips);
            if (!_hips) return false;
            _bones = new Transform[model.JointCount];
            for (int i = 0; i < _bones.Length; i++)
            {
                _bones[i] = _animator.GetBoneTransform(model.Joint(i));
                if (!_bones[i]) return false;
            }
            _avatar = _animator.avatar;
            if (useCompact)
            {
                if (!model.VectorModel || !(correctionThresholdDegrees >= 0 && correctionThresholdDegrees <= 180))
                    return false;
                _threshold = correctionThresholdDegrees;
                var schema = TNMCSchema.CompactPose(model.VectorModel, model.MaxCorrections, _threshold);
                _stream = new TNMCStream(schema);
                _frame = new TNMCFrame(schema);
            }
            else _codec = new TNMCCodec(model);
            _rotations = new Quaternion[_bones.Length];
            _bound = model;
            return true;
        }

        public bool TryEncode(byte[] packet)
            => TryEncode(packet, out _);

        public bool TryEncode(byte[] packet, out int bytesWritten)
        {
            bytesWritten = 0;
            if (!Ready()) return false;
            for (int i = 0; i < _bones.Length; i++) _rotations[i] = _bones[i].localRotation;
            if (useCompact)
                return TNMCCodec.Finite(_hips.localPosition) && _frame.TrySet(0, _hips.localPosition) &&
                    _frame.TrySet(1, _hips.localRotation) &&
                    _frame.TrySetArray(2, _rotations) && _stream.TryEncode(_frame, packet, out bytesWritten);
            _codec.CorrectionThresholdDegrees = correctionThresholdDegrees;
            return _codec.TryEncode(_hips.localPosition, _hips.localRotation, _rotations, packet, out bytesWritten);
        }

        public bool TryApply(byte[] packet) => TryApply(packet, packet?.Length ?? 0);

        public bool TryApply(byte[] packet, int length)
        {
            if (!Ready()) return false;
            Vector3 pos;
            Quaternion rotation;
            if (useCompact)
            {
                if (!_stream.TryDecode(packet, length, _frame) || !_frame.TryGet(0, out pos) || !TNMCCodec.Finite(pos) ||
                    !_frame.TryGet(1, out rotation) || !_frame.TryGetArray<Quaternion>(2, out var values)) return false;
                values.CopyTo(_rotations);
            }
            else if (!_codec.TryDecode(packet, length, _rotations, out pos, out rotation)) return false;
            _hips.localPosition = pos;
            _hips.localRotation = rotation;
            for (int i = 0; i < _bones.Length; i++) _bones[i].localRotation = _rotations[i];
            return true;
        }

        private bool Ready()
        {
            if (!isActiveAndEnabled || !model) return false;
            if (model != _bound || !_animator || _avatar != _animator.avatar || !_hips ||
                useCompact != (_frame != null) || (useCompact && _threshold != correctionThresholdDegrees)) return Bind();
            for (int i = 0; i < _bones.Length; i++)
                if (!_bones[i]) return Bind();
            return true;
        }
    }
}
