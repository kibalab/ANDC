using System;
using System.Linq;
using K13A.TNMC;
using K13A.TSMP;
using K13A.TSMP.TNMC;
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
    private TSMPNetworkTNMC _source, _target;
    private TNMCStream _codec;
    private TNMCFrame _send, _read;
    private Material _readback;
    private RenderTexture _rt;
    private double _deadline;
    private int _step;
    private int _index;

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
        _source = new GameObject("sender").AddComponent<TSMPNetworkTNMC>();
        _target = new GameObject("receiver").AddComponent<TSMPNetworkTNMC>();
        _source.receive = false;
        _target.transmit = false;
        go.SetActive(true);
        setup.ApplyNow();
        _encoder.autoEncode = false;
        _decoder.applyEveryFrame = false;
        _decoder.sourceTexture = setup.encoderOutput;
        _decoder.readbackPackMaterial = Resources.Load<Material>("TSMPReadbackPack");
        _decoder.shaderChannelMaterial = Resources.Load<Material>("TSMPShaderChannel");
        _encoder.luma4EncodeMaterial = Resources.Load<Material>("TSMPEncodeLuma4");
        _decoder.shaderChannel = ShaderReceiveChannel.Channel0;
        var field = TransSyncMetadata.GetOrCreate(null, typeof(TSMPNetworkTNMC)).Fields.Single(TransSyncMetadata.CanReceive);
        var schema = new TNMCSchema(DecoderTarget.Gpu,
            new TNMCField("frame", FieldType.Int32), new TNMCField("cue", FieldType.UTF8String, 60),
            new TNMCField("bands", FieldType.Float32Array, 32) { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f });
        _codec = new TNMCStream(schema);
        _send = new TNMCFrame(schema);
        _read = new TNMCFrame(schema);
        _readback = new Material(shader);
        _readback.SetTexture("_TNMCSchema", TNMCShaderLayout.Create(schema));
        _readback.SetInteger("_Hash", unchecked((int)field.VariableHash));
        _rt = new RenderTexture(32, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
    }

    private void Bind()
    {
        _source.networkId = 17;
        _encoder.networkBehaviours = new TSMPNetworkBehaviour[] { _source };
        _encoder.bindingTargets = Array.Empty<Component>();
        var field = TransSyncMetadata.GetOrCreate(null, typeof(TSMPNetworkTNMC)).Fields.Single(TransSyncMetadata.CanReceive);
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
            Debug.Log($"TNMC BRIDGE PASS frames={_target.receivedPackets} packet={_source.outgoing.Length} payload={_encoder.payloadBytes}");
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
