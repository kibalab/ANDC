using UnityEngine;

namespace K13A.TNMC
{
    [CreateAssetMenu(menuName = "TNMC/Data Profile", fileName = "TNMC Profile")]
    public sealed class TNMCProfile : ScriptableObject
    {
        [SerializeField] private DecoderTarget target = DecoderTarget.Portable;
        [SerializeField] private TNMCField[] fields = { new TNMCField("value", FieldType.Float32) };

        public DecoderTarget Target => target;
        public TNMCSchema CreateSchema() => new TNMCSchema(target, fields);
    }
}
