using System;
using System.Linq;
using K13A.ANDC;
using K13A.TSMP;
using K13A.TSMP.ANDC;
using K13A.TSMP.Udon;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public sealed class BridgeLoopback : MonoBehaviour
{
    public GameObject controller;
    public Shader shader;
    private TSMPEncoder _encoder;
    private TSMPDecoder _decoder;
    private TSMPNetworkANDC _source, _target;
    private ANDCStream _codec;
    private ANDCFrame _send, _read;
    private Material _readback;
    private RenderTexture _rt;
    private double _deadline;
    private int _step;
    private int _index;

    private static void VerifyWireValues()
    {
        var bindings = TransSyncMetadata.GetOrCreate(null, typeof(TSMPNetworkANDC)).Fields;
        if (bindings.Single(TransSyncMetadata.CanSend).Sync.Key != "andc.data" ||
            bindings.Single(TransSyncMetadata.CanReceive).Sync.Key != "andc.data")
            throw new Exception("Unexpected ANDC field key");
        var schema = new ANDCSchema(DecoderTarget.Portable, Enumerable.Range(1, 15)
            .Select(i => new ANDCField("field" + i, (FieldType)i, 128)).ToArray());
        var frame = new ANDCFrame(schema);
        var decoded = new ANDCFrame(schema);
        var stream = new ANDCStream(schema);
        var text = "a\uD83D\uDC41\uFE0F\uD55C\u65E5";
        var v = new Vector3(-2.125f, 8.75f, 17);
        var q = Quaternion.Euler(15, 12, -43);
        object[] values = { true, -118, 2.25f, Vector2.left, v, q, text, new byte[] { 1, 0, 255 },
            new[] { true, false, true }, new[] { int.MinValue, 37, int.MaxValue }, new[] { 0.5f, -1.125f },
            new[] { Vector2.left, Vector2.up }, new[] { v, -v }, new[] { q, Quaternion.identity },
            new[] { text, "", "!" } };
        var packet = new byte[schema.MaxPacketSize];
        for (int i = 0; i < values.Length; i++)
        {
            if (!NetworkValueCodec.TryGetValueType(values[i].GetType(), out var type) || (int)type != i + 1)
                throw new Exception("TSMP type ID mismatch " + i);
            int end = NetworkValueWriter.WriteObject(packet, 3, (int)type, values[i]);
            if (end < 3 || !frame.TrySetBytes(i, packet.AsSpan(3, end - 3)))
                throw new Exception("TSMP field rejected " + type);
        }
        if (!stream.TryEncode(frame, packet, out int size) || !stream.TryDecode(packet, size, decoded))
            throw new Exception("Wire packet failed");
        if (System.Text.Encoding.ASCII.GetString(packet, 0, 4) != "ANDC")
            throw new Exception("Unexpected ANDC packet signature");
        for (int i = 0; i < schema.Count; i++)
            if (!frame.Bytes(i).SequenceEqual(decoded.Bytes(i))) throw new Exception("Changed bytes " + i);
        if (decoded.GetString(6) != text || !decoded.GetStrings(14).SequenceEqual((string[])values[14]) ||
            !decoded.TryGet(4, out Vector3 pos) || pos != v || !decoded.TryGetArray<Quaternion>(13, out var rotations)
            || rotations[0] != q) throw new Exception("Value mismatch");
        Debug.Log("ANDC BRIDGE TSMP wire types=15 packet=" + size);
    }

    private void Prepare()
    {
        var go = Object.Instantiate(controller);
        go.SetActive(false);
        _encoder = go.GetComponentInChildren<TSMPEncoder>(true);
        _decoder = go.GetComponentInChildren<TSMPDecoder>(true);
        _encoder.autoEncode = false;
        _decoder.applyEveryFrame = false;
        var setup = go.GetComponentInChildren<TSMPSetup>(true);
        setup.applyOnValidate = false;
        setup.driveEncoderInEditor = false;
        setup.encoder = _encoder;
        setup.decoder = _decoder;
        setup.width = 640;
        setup.height = 360;
        setup.blockSize = 8;
        setup.encoderOutput = new RenderTexture(640, 360, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        setup.payloadByteTexture = new RenderTexture(1024, 1, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        _source = new GameObject("sender").AddComponent<TSMPNetworkANDC>();
        _target = new GameObject("receiver").AddComponent<TSMPNetworkANDC>();
        _source.receive = false;
        _target.transmit = false;
        var tiny = ANDCSchema.Compact(DecoderTarget.Gpu, 0, new ANDCField("index", FieldType.Int32));
        var write = new ANDCFrame(tiny);
        var read = new ANDCFrame(tiny);
        var codec = new ANDCStream(tiny);
        _target.SetCompactEnvelope(tiny);
        write.TrySet(0, -123);
        if (!_source.TryPublish(codec, write, 16)) throw new Exception("Compact send failed");
        _target.incoming = _source.outgoing;
        _target.OnTSMPVariableChanged(0);
        if (_target.receivedPackets != 1 || !_target.TryRead(codec, read) ||
            !read.TryGet(0, out int index) || index != -123) throw new Exception("Compact read failed");
        _target.SetCompactEnvelope(null);
        _target.ResetReceiveState();
        Debug.Log("ANDC BRIDGE compact PASS");
        go.SetActive(true);
        setup.ApplyNow();
        _encoder.autoEncode = false;
        _decoder.applyEveryFrame = false;
        _decoder.sourceTexture = setup.encoderOutput;
        _decoder.readbackPackMaterial = Resources.Load<Material>("TSMPReadbackPack");
        _decoder.shaderChannelMaterial = Resources.Load<Material>("TSMPShaderChannel");
        _encoder.luma4EncodeMaterial = Resources.Load<Material>("TSMPEncodeLuma4");
        _decoder.shaderChannel = ShaderReceiveChannel.Channel0;
        var field = TransSyncMetadata.GetOrCreate(null, typeof(TSMPNetworkANDC)).Fields.Single(TransSyncMetadata.CanReceive);
        var schema = new ANDCSchema(DecoderTarget.Gpu,
            new ANDCField("frame", FieldType.Int32), new ANDCField("cue", FieldType.UTF8String, 60),
            new ANDCField("bands", FieldType.Float32Array, 32) { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f });
        _codec = new ANDCStream(schema);
        _send = new ANDCFrame(schema);
        _read = new ANDCFrame(schema);
        _readback = new Material(shader);
        _readback.SetTexture("_ANDCSchema", ANDCShaderLayout.Create(schema));
        _readback.SetInteger("_Hash", unchecked((int)field.VariableHash));
        _rt = new RenderTexture(32, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
    }

    private void Bind()
    {
        _source.networkId = 17;
        _encoder.networkBehaviours = new TSMPNetworkBehaviour[] { _source };
        _encoder.bindingTargets = Array.Empty<Component>();
        var field = TransSyncMetadata.GetOrCreate(null, typeof(TSMPNetworkANDC)).Fields.Single(TransSyncMetadata.CanReceive);
        _decoder.bindingTargets = new Component[] { _target };
        _decoder.bindingNetworkIds = new ushort[] { 17 };
        _decoder.bindingVariableHashes = new[] { field.VariableHash };
        _decoder.bindingValueTypes = new[] { (byte)field.ValueType };
        _decoder.bindingFieldNames = new[] { field.FieldInfo.Name };
        _decoder.bindingDirections = new[] { (int)field.Sync.Direction };
        _decoder.bindingPriorities = new[] { 0 };
    }

    private void Start() => _deadline = Time.realtimeSinceStartupAsDouble + 60;

    private void Update()
    {
        try
        {
            if (Time.realtimeSinceStartupAsDouble > _deadline)
                throw new TimeoutException("Timeout: " + _step + " " + _decoder.lastError);
            if (_step == 0)
            {
                VerifyWireValues();
                Prepare();
                _step++;
                return;
            }
            string cue = "\uD83D\uDC41\uFE0F\uD55C/" + _index;
            if (_step == 1)
            {
                Bind();
                _send.TrySet(0, _index);
                _send.TrySetString(1, cue);
                _send.TrySetArray(2, Enumerable.Range(0, 32).Select(i => ((i + _index) % 32) / 31f).ToArray());
                if (!_source.TryPublish(_codec, _send)) throw new Exception("Publish failed");
                _encoder.EncodeNow();
                if (!string.IsNullOrEmpty(_encoder.lastError)) throw new Exception("Encode: " + _encoder.lastError);
                _step++;
                return;
            }
            if (_step == 2)
            {
                _decoder.DecodeNow();
                _step++;
                return;
            }
            if (_decoder.readbackInFlight) return;
            if (!_decoder.lastFrameValid || !_target.TryRead(_codec, _read) || _read.GetString(1) != cue ||
                !_read.TryGet(0, out int id) || id != _index || !_read.TryGetArray<float>(2, out var bands))
                throw new Exception($"Delivery failed {_index}: {_decoder.lastError} received={_target.receivedPackets} payload={_encoder.payloadBytes}");
            Graphics.Blit(null, _rt, _readback);
            var read = AsyncGPUReadback.Request(_rt, 0);
            read.WaitForCompletion();
            if (read.hasError) throw new Exception("Atlas readback failed");
            var pixels = read.GetData<Vector4>();
            for (int i = 0; i < 32; i++)
                if (pixels[i].w != 1 || Math.Abs(pixels[i].x - bands[i]) > 0.00001)
                    throw new Exception($"Atlas mismatch {pixels[i]} vs {bands[i]} {_decoder.lastError}");
            _step = 1;
            if (++_index < 180) return;
            Debug.Log($"ANDC BRIDGE PASS frames={_target.receivedPackets} packet={_source.outgoing.Length} payload={_encoder.payloadBytes}");
            Exit(0);
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            Exit(1);
        }
    }
    private void Exit(int code)
    {
        enabled = false;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.Exit(code);
#else
        Application.Quit(code);
#endif
    }
}
