using UnityEngine;

namespace K13A.TNMC
{
    [DisallowMultipleComponent, RequireComponent(typeof(Animator))]
    public sealed class TNMCHumanoid : MonoBehaviour
    {
        [SerializeField] private TNMCModel model;
        private TNMCModel _bound;
        private Animator _animator;
        private Avatar _avatar;
        private TNMCCodec _codec;
        private Transform _hips;
        private Transform[] _bones;
        private Quaternion[] _rotations;

        public TNMCModel Model
        {
            get => model;
            set => model = value;
        }

        public bool Bind()
        {
            _bound = null;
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
            _codec = new TNMCCodec(model);
            _rotations = new Quaternion[_bones.Length];
            _bound = model;
            return true;
        }

        public bool TryEncode(byte[] packet)
        {
            if (!Ready()) return false;
            for (int i = 0; i < _bones.Length; i++) _rotations[i] = _bones[i].localRotation;
            return _codec.TryEncode(_hips.localPosition, _hips.localRotation, _rotations, packet);
        }

        public bool TryApply(byte[] packet)
        {
            if (!Ready() || !_codec.TryDecode(packet, _rotations, out var pos, out var rotation)) return false;
            _hips.localPosition = pos;
            _hips.localRotation = rotation;
            for (int i = 0; i < _bones.Length; i++) _bones[i].localRotation = _rotations[i];
            return true;
        }

        private bool Ready()
        {
            if (!isActiveAndEnabled || !model) return false;
            if (model != _bound || !_animator || _avatar != _animator.avatar || !_hips) return Bind();
            for (int i = 0; i < _bones.Length; i++)
                if (!_bones[i]) return Bind();
            return true;
        }
    }
}
