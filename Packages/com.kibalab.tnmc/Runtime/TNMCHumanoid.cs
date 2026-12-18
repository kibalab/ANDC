using UnityEngine;

namespace K13A.TNMC
{
    [DisallowMultipleComponent, RequireComponent(typeof(Animator))]
    public sealed class TNMCHumanoid : MonoBehaviour
    {
        [SerializeField] private TNMCModel model;
        public bool useCompact;
        public bool bounded;
        [Min(.00001f)] public float maxDegrees = .25f;
        public PoseSearch search = PoseSearch.Adaptive;
        [Min(0)] public int byteBudget;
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
        public int LastEncodedBytes { get; private set; }
        public int RejectedFrames { get; private set; }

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
            if (!model || !_animator || !_animator.avatar || !_animator.isHuman || !_animator.avatar.isValid) return false;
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
                _threshold = bounded ? maxDegrees : correctionThresholdDegrees;
                if (!model.VectorModel || !(_threshold >= 0 && _threshold <= 180) || (bounded && _threshold == 0))
                    return false;
                var schema = bounded ? TNMCSchema.BoundedPose(model.VectorModel, _threshold) :
                    TNMCSchema.CompactPose(model.VectorModel, model.MaxCorrections, _threshold);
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
            bool success = Encode(packet, out bytesWritten);
            LastEncodedBytes = success ? bytesWritten : 0;
            if (!success) RejectedFrames++;
            return success;
        }

        private bool Encode(byte[] packet, out int bytesWritten)
        {
            bytesWritten = 0;
            if (!Ready()) return false;
            for (int i = 0; i < _bones.Length; i++) _rotations[i] = _bones[i].localRotation;
            if (useCompact)
            {
                int limit = packet?.Length ?? 0;
                if (bounded && byteBudget > 0) limit = Mathf.Min(limit, byteBudget);
                _stream.Search = search;
                return TNMCCodec.Finite(_hips.localPosition) && _frame.TrySet(0, _hips.localPosition) &&
                    _frame.TrySet(1, _hips.localRotation) &&
                    _frame.TrySetArray(2, _rotations) && _stream.TryEncode(_frame, packet, 0, limit, out bytesWritten);
            }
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
                useCompact != (_frame != null) || (useCompact && (bounded != _frame.Schema.IsBoundedCompact ||
                _threshold != (bounded ? maxDegrees : correctionThresholdDegrees)))) return Bind();
            for (int i = 0; i < _bones.Length; i++)
                if (!_bones[i]) return Bind();
            return true;
        }
    }
}
