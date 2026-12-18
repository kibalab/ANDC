using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("K13A.ANDC.Editor")]

namespace K13A.ANDC
{
    public sealed class ANDCModel : ScriptableObject
    {
        [SerializeField, HideInInspector] private byte[] bones;
        [SerializeField, HideInInspector] private byte[] header;
        [SerializeField, HideInInspector] private Quaternion[] reference;
        [SerializeField, HideInInspector] private float[] encoder;
        [SerializeField, HideInInspector] private float[] decoder;
        [SerializeField, HideInInspector] private Texture2D decoderTexture;
        [SerializeField, HideInInspector] private byte[] widths;
        [SerializeField, HideInInspector] private int baseBytes;
        [SerializeField, HideInInspector] private int correctionSlots;
        [SerializeField, HideInInspector] private ANDCVectorModel vectorModel;

        public int JointCount => bones.Length;
        public int LatentSize => header[3];
        public int FormatVersion => header[2];
        public int BasePacketSize => FormatVersion == 1 ? ANDCCodec.PrefixSize + LatentSize : baseBytes;
        public int MaxCorrections => correctionSlots;
        public int PacketSize => BasePacketSize + 4 * MaxCorrections;
        public Texture2D DecoderTexture => decoderTexture;
        public string Fingerprint => System.BitConverter.ToString(header, 4, 8).Replace("-", "");
        public HumanBodyBones Joint(int index) => (HumanBodyBones)bones[index];
        public ANDCVectorModel VectorModel => vectorModel;
        public Quaternion Reference(int index) => (vectorModel?.Reference ?? reference)[index];

        internal byte[] Header => header;
        internal float[] Encoder => vectorModel?.Encoder ?? encoder;
        internal float[] Decoder => vectorModel?.Decoder ?? decoder;
        internal byte[] Widths => vectorModel?.Widths ?? widths;

        internal void Initialize(byte[] jointIds, byte[] prefix, Quaternion[] rest, float[] encode, float[] decode,
            byte[] bits, int slots, int size, Texture2D texture)
        {
            bones = jointIds;
            header = prefix;
            if (FormatVersion == 2)
            {
                vectorModel = CreateInstance<ANDCVectorModel>();
                vectorModel.Initialize("AND2:" + Fingerprint, 3 * JointCount, size - ANDCCodec.PrefixSize,
                    bits, rest, encode, decode);
            }
            else
            {
                reference = rest;
                encoder = encode;
                decoder = decode;
                widths = bits;
            }
            decoderTexture = texture;
            correctionSlots = slots;
            baseBytes = size;
        }
    }
}
