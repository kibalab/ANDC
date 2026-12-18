using K13A.TNMC;
using UnityEngine;

public sealed class TNMCDataLoopback : MonoBehaviour
{
    public Transform source;
    public Transform destination;
    public float[] controls = new float[64];
    [Min(20)] public int byteBudget = 160;
    public int packetBytes;
    public float[] received;
    private TNMCStream _stream;
    private TNMCFrame _from, _to;
    private TNMCAnalyzer _analyzer;
    private byte[] _packet;

    private void Awake()
    {
        var schema = new TNMCSchema(DecoderTarget.Portable,
            new TNMCField("position", FieldType.Vector3)
            {
                policy = CompressionPolicy.ErrorBounded, minimum = -16, maximum = 16, tolerance = 0.001f
            },
            new TNMCField("rotation", FieldType.Quaternion)
            {
                policy = CompressionPolicy.ErrorBounded, tolerance = 0.2f
            },
            new TNMCField("controls", FieldType.Float32Array, 64)
            {
                policy = CompressionPolicy.FixedBudget, bits = 12
            });
        _stream = new TNMCStream(schema);
        _from = new TNMCFrame(schema);
        _to = new TNMCFrame(schema);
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
        if (_from != null) _analyzer = new TNMCAnalyzer(_from.Schema);
    }
}
