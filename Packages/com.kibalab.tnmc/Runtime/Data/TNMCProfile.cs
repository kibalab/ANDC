using UnityEngine;

namespace K13A.TNMC
{
    [CreateAssetMenu(menuName = "TNMC/Data Profile", fileName = "TNMC Profile")]
    public sealed class TNMCProfile : ScriptableObject
    {
        [SerializeField] private DecoderTarget target = DecoderTarget.Portable;
        [SerializeField] private bool compact;
        [SerializeField] private bool bounded;
        [SerializeField, Range(0, 8)] private int corrections;
        [SerializeField] private TNMCField[] fields = { new TNMCField("value", FieldType.Float32) };

        public DecoderTarget Target => target;
        public TNMCSchema CreateSchema() => compact && target != DecoderTarget.Portable
            ? bounded ? TNMCSchema.BoundedCompact(target, fields) : TNMCSchema.Compact(target, corrections, fields)
            : new TNMCSchema(target, fields);
    }
}
