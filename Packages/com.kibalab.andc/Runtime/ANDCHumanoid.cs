using UnityEngine;

namespace K13A.ANDC
{
    [DisallowMultipleComponent, RequireComponent(typeof(Animator))]
    public sealed class ANDCHumanoid : MonoBehaviour
    {
        [SerializeField] private ANDCModel model;
        public bool useCompact;
        public bool bounded;
        [Min(.00001f)] public float maxDegrees = .25f;
        public PoseSearch search = PoseSearch.Adaptive;
        [Min(0)] public int byteBudget;
        [Range(0, 180)] public float correctionThresholdDegrees = ANDCCodec.DefaultCorrectionThreshold;
        private ANDCModel _bound;
        private Animator _animator;
        private Avatar _avatar;
        private ANDCCodec _codec;
        private ANDCStream _stream;
        private ANDCFrame _frame;
        private ANDCSchema _compactSchema;
        private ANDCModel _schemaModel;
        private float _schemaThreshold;
        private Transform _hips;
        private Transform[] _bones;
        private Quaternion[] _rotations;

        public ANDCSchema CompactSchema
        {
            get
            {
                if (!useCompact || !model || !model.VectorModel) return null;
                float threshold = bounded ? maxDegrees : correctionThresholdDegrees;
                if (!(threshold >= 0 && threshold <= 180) || (bounded && threshold == 0)) return null;
                if (_compactSchema == null || _schemaModel != model ||
                    _compactSchema.IsBoundedCompact != bounded || _schemaThreshold != threshold)
                {
                    _compactSchema = bounded
                        ? ANDCSchema.BoundedPose(model.VectorModel, threshold)
                        : ANDCSchema.CompactPose(model.VectorModel, model.MaxCorrections, threshold);
                    _schemaModel = model;
                    _schemaThreshold = threshold;
                }
                return _compactSchema;
            }
        }

        public int MaxPacketSize
        {
            get
            {
                if (useCompact) return CompactSchema?.MaxPacketSize ?? 0;
                return model ? model.PacketSize : 0;
            }
        }
        public int LastEncodedBytes { get; private set; }
        public int RejectedFrames { get; private set; }

        public ANDCModel Model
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
            if (!model || !_animator || !_animator.avatar || !_animator.isHuman || !_animator.avatar.isValid)
                return false;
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
                var schema = CompactSchema;
                if (schema == null) return false;
                _stream = new ANDCStream(schema);
                _frame = new ANDCFrame(schema);
            }
            else _codec = new ANDCCodec(model);
            _rotations = new Quaternion[_bones.Length];
            _bound = model;
            return true;
        }

        public bool TryEncode(byte[] packet)
        {
            if (!useCompact) return TryEncode(packet, out _);
            LastEncodedBytes = 0;
            RejectedFrames++;
            return false;
        }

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
                return ANDCCodec.Finite(_hips.localPosition) && _frame.TrySet(0, _hips.localPosition) &&
                    _frame.TrySet(1, _hips.localRotation) &&
                    _frame.TrySetArray(2, _rotations) && _stream.TryEncode(_frame, packet, 0, limit, out bytesWritten);
            }
            _codec.CorrectionThresholdDegrees = correctionThresholdDegrees;
            return _codec.TryEncode(_hips.localPosition, _hips.localRotation, _rotations, packet, out bytesWritten);
        }

        public bool TryApply(byte[] packet) => !useCompact && TryApply(packet, packet?.Length ?? 0);

        public bool TryApply(byte[] packet, int length)
        {
            if (!Ready()) return false;
            Vector3 pos;
            Quaternion rotation;
            if (useCompact)
            {
                if (!_stream.TryDecode(packet, length, _frame) || !_frame.TryGet(0, out pos) ||
                    !ANDCCodec.Finite(pos) ||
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
                useCompact != (_frame != null) || _frame?.Schema != CompactSchema) return Bind();
            for (int i = 0; i < _bones.Length; i++)
                if (!_bones[i]) return Bind();
            return true;
        }
    }
}
