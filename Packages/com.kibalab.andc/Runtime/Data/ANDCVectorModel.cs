using UnityEngine;

namespace K13A.ANDC
{
    public sealed class ANDCVectorModel : ScriptableObject
    {
        [SerializeField, HideInInspector] private string fingerprint;
        [SerializeField, HideInInspector] private int features;
        [SerializeField, HideInInspector] private int bytes;
        [SerializeField, HideInInspector] private byte[] widths;
        [SerializeField, HideInInspector] private Quaternion[] reference;
        [SerializeField, HideInInspector] private float[] encoder;
        [SerializeField, HideInInspector] private float[] decoder;
        [field: SerializeField, HideInInspector] public bool QuantizeCorrections { get; internal set; }
        private DenseLayer _encodeLayer;
        private DenseLayer _decodeLayer;
        private bool? _linear;
        [System.NonSerialized] private float[] _importance;

        public string Fingerprint => fingerprint;
        public int Features => features;
        public int LatentSize => widths.Length * 4;
        public int LatentBytes => bytes;
        public bool Rotations => reference.Length != 0;
        public int InputBytes => Rotations ? reference.Length * 16 : features * 4;
        public bool IsLinear => _linear ??= CheckLinear();

        internal DenseLayer EncodeLayer => _encodeLayer ??= new DenseLayer(encoder, LatentSize, Features);
        internal DenseLayer DecodeLayer => _decodeLayer ??=
            new DenseLayer(decoder, Features, IsLinear ? LatentSize : 2 * LatentSize);
        internal float[] Importance => _importance ??= ColumnEnergy();

        private float[] ColumnEnergy()
        {
            int k = LatentSize;
            var energy = new float[k];
            for (int row = 0; row < features; row++)
            {
                int offset = row * (2 * k + 1) + 1;
                for (int i = 0; i < k; i++)
                {
                    float w = decoder[offset + i];
                    energy[i] += w * w;
                }
            }
            return energy;
        }

        private bool CheckLinear()
        {
            int k = LatentSize;
            for (int row = 0; row < features; row++)
                for (int i = k + 1; i <= 2 * k; i++)
                    if (decoder[row * (2 * k + 1) + i] != 0) return false;
            return true;
        }

        private void OnDisable()
        {
            _encodeLayer = null;
            _decodeLayer = null;
            _linear = null;
            _importance = null;
        }

        internal float[] Encoder => encoder;
        internal float[] Decoder => decoder;
        internal byte[] Widths => widths;
        internal Quaternion[] Reference => reference;

        internal void Initialize(string id, int featureCount, int size, byte[] layout, Quaternion[] rest,
            float[] encoderWeights, float[] decoderWeights)
        {
            fingerprint = id;
            features = featureCount;
            bytes = size;
            widths = layout;
            reference = rest;
            encoder = encoderWeights;
            decoder = decoderWeights;
        }
    }
}
