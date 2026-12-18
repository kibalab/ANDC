using K13A.ANDC;
using UnityEngine;

public sealed class ANDCDataLoopback : MonoBehaviour
{
    public Transform source;
    public Transform destination;
    public float[] controls = new float[64];
    [Min(20)] public int byteBudget = 160;
    public int packetBytes;
    public float[] received;
    private ANDCStream _stream;
    private ANDCFrame _from, _to;
    private ANDCAnalyzer _analyzer;
    private byte[] _packet;

    private void Awake()
    {
        var schema = new ANDCSchema(DecoderTarget.Portable,
            new ANDCField("position", FieldType.Vector3)
            {
                policy = CompressionPolicy.ErrorBounded, minimum = -16, maximum = 16, tolerance = 0.001f
            },
            new ANDCField("rotation", FieldType.Quaternion)
            {
                policy = CompressionPolicy.ErrorBounded, tolerance = 0.2f
            },
            new ANDCField("controls", FieldType.Float32Array, 64)
            {
                policy = CompressionPolicy.FixedBudget, bits = 12
            });
        _stream = new ANDCStream(schema);
        _from = new ANDCFrame(schema);
        _to = new ANDCFrame(schema);
        _packet = new byte[schema.MaxPacketSize];
    }

    private void LateUpdate()
    {
        if (!source || !destination || source == destination) return;
        if (!_from.TrySet(0, source.localPosition) || !_from.TrySet(1, source.localRotation) ||
            !_from.TrySetArray(2, controls) ||
            !_stream.TryEncode(_from, _packet, 0, Mathf.Min(byteBudget, _packet.Length), out packetBytes) ||
            !_stream.TryDecode(_packet, packetBytes, _to) ||
            !_to.TryGet(0, out Vector3 position) || !_to.TryGet(1, out Quaternion rotation) ||
            !_to.TryGetArray<float>(2, out var values))
        {
            Debug.LogError("Check the byte budget and control count.", this);
            enabled = false;
            return;
        }
        destination.SetLocalPositionAndRotation(position, rotation);
        if (received == null || received.Length != values.Length) received = new float[values.Length];
        values.CopyTo(received);
        if (_analyzer == null) return;
        _analyzer.Measure(_from, byteBudget);
        if (_analyzer.Frames < 300) return;
        Debug.Log(_analyzer.ToString(), this);
        _analyzer = null;
    }

    [ContextMenu("Measure Next 300 Frames")]
    private void Measure()
    {
        if (_from != null) _analyzer = new ANDCAnalyzer(_from.Schema);
    }
}
