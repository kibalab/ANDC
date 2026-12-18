using UnityEngine;

namespace K13A.TNMC
{
    public sealed class TNMCVectorModel : ScriptableObject
    {
        [SerializeField, HideInInspector] private string fingerprint;
        [SerializeField, HideInInspector] private int features;
        [SerializeField, HideInInspector] private int bytes;
        [SerializeField, HideInInspector] private byte[] widths;
        [SerializeField, HideInInspector] private Quaternion[] reference;
        [SerializeField, HideInInspector] private float[] encoder;
        [SerializeField, HideInInspector] private float[] decoder;

        public string Fingerprint => fingerprint;
        public int Features => features;
        public int LatentSize => widths.Length * 4;
        public int LatentBytes => bytes;
        public bool Rotations => reference.Length != 0;
        public int InputBytes => Rotations ? reference.Length * 16 : features * 4;

        internal float[] Encoder => encoder;
        internal float[] Decoder => decoder;
        internal byte[] Widths => widths;
        internal Quaternion[] Reference => reference;

        internal void Initialize(string id, int n, int size, byte[] layout, Quaternion[] rest, float[] enc, float[] dec)
        {
            fingerprint = id;
            features = n;
            bytes = size;
            widths = layout;
            reference = rest;
            encoder = enc;
            decoder = dec;
        }
    }
}
