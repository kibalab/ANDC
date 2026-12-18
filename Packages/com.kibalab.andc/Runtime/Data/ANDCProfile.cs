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

        public ANDCSchema CreateSchema()
        {
            bool portable = target == DecoderTarget.Portable;
            bool useCompact = compact && !portable;
            var modelPolicy = useCompact && !bounded ? CompressionPolicy.FixedBudget : CompressionPolicy.ErrorBounded;
            var active = fields == null ? System.Array.Empty<ANDCField>() : (ANDCField[])fields.Clone();
            for (int i = 0; i < active.Length; i++)
            {
                ref var field = ref active[i];
                bool numericArray = field.type >= FieldType.Float32Array && field.type <= FieldType.QuaternionArray;
                bool rotation = field.type == FieldType.Quaternion || field.type == FieldType.QuaternionArray;
                if (!numericArray && (field.type < FieldType.Float32 || field.type > FieldType.Quaternion))
                    field.policy = CompressionPolicy.Lossless;
                if (portable || rotation || field.policy != CompressionPolicy.ErrorBounded)
                    field.metric = ErrorMetric.Component;
                if (portable || !numericArray || field.policy != modelPolicy)
                    field.model = null;
            }

            if (!useCompact) return new ANDCSchema(target, active);
            if (bounded) return ANDCSchema.BoundedCompact(target, active);
            return ANDCSchema.Compact(target, corrections, active);
        }
    }
}
