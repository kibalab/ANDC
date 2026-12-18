using UnityEngine;

namespace K13A.ANDC
{
    [CreateAssetMenu(menuName = "ANDC/Data Profile", fileName = "ANDC Profile")]
    public sealed class ANDCProfile : ScriptableObject
    {
        [SerializeField] private DecoderTarget target = DecoderTarget.Portable;
        [SerializeField] private bool compact;
        [SerializeField] private bool bounded;
        [SerializeField, Range(0, 8)] private int corrections;
        [SerializeField] private ANDCField[] fields = { new ANDCField("value", FieldType.Float32) };

        public DecoderTarget Target => target;
        public ANDCSchema CreateSchema() => compact && target != DecoderTarget.Portable
            ? bounded ? ANDCSchema.BoundedCompact(target, fields) : ANDCSchema.Compact(target, corrections, fields)
            : new ANDCSchema(target, fields);
    }
}
