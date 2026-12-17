using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("K13A.TNMC.Editor")]

namespace K13A.TNMC
{
    public sealed class TNMCModel : ScriptableObject
    {
        [SerializeField, HideInInspector] private byte[] bones;
        [SerializeField, HideInInspector] private byte[] header;
        [SerializeField, HideInInspector] private Quaternion[] reference;
        [SerializeField, HideInInspector] private float[] encoder;
        [SerializeField, HideInInspector] private float[] decoder;
        [SerializeField, HideInInspector] private Texture2D decoderTexture;

        public int JointCount => bones.Length;
        public int LatentSize => header[3];
        public int PacketSize => TNMCCodec.PrefixSize + LatentSize;
        public Texture2D DecoderTexture => decoderTexture;
        public string Fingerprint => System.BitConverter.ToString(header, 4, 8).Replace("-", "");
        public HumanBodyBones Joint(int index) => (HumanBodyBones)bones[index];
        public Quaternion Reference(int index) => reference[index];

        internal byte[] Header => header;
        internal float[] Encoder => encoder;
        internal float[] Decoder => decoder;

        internal void Initialize(byte[] jointIds, byte[] prefix, Quaternion[] rest, float[] encode, float[] decode, Texture2D texture)
        {
            bones = jointIds;
            header = prefix;
            reference = rest;
            encoder = encode;
            decoder = decode;
            decoderTexture = texture;
        }
    }
}
