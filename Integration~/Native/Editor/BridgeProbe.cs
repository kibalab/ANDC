using System;
using System.Linq;
using K13A.TNMC;
using K13A.TSMP;
using K13A.TSMP.TNMC;
using K13A.TSMP.Udon;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class BridgeProbe
{
    private const string Key = "TNMC.Integration";
    private static TSMPEncoder _encoder;
    private static TSMPDecoder _decoder;
    private static TSMPNetworkTNMC _source, _target;
    private static TNMCStream _codec;
    private static TNMCFrame _send, _read;
    private static Material _readback;
    private static RenderTexture _rt;
    private static double _deadline;
    private static int _step;
    private static int _index;

    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        SessionState.SetBool(Key, true);
        Attach();
        EditorApplication.isPlaying = true;
    }

    [InitializeOnLoadMethod]
    private static void Attach()
    {
        if (!SessionState.GetBool(Key, false)) return;
        EditorApplication.playModeStateChanged -= OnState;
        EditorApplication.playModeStateChanged += OnState;
    }

    private static void OnState(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode) return;
        SessionState.SetBool(Key, false);
        EditorApplication.playModeStateChanged -= OnState;
        _deadline = EditorApplication.timeSinceStartup + 45;
        EditorApplication.update += Check;
    }

    private static void Prepare()
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Packages/com.kibalab.tsmp.core/Samples/TSMPController.prefab");
        var go = Object.Instantiate(asset);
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
        _decoder.shaderChannel = ShaderReceiveChannel.Channel0;
        var field = TransSyncMetadata.GetOrCreate(null, typeof(TSMPNetworkTNMC)).Fields.Single(TransSyncMetadata.CanReceive);
        var schema = new TNMCSchema(DecoderTarget.Gpu,
            new TNMCField("frame", FieldType.Int32), new TNMCField("cue", FieldType.UTF8String, 60),
            new TNMCField("bands", FieldType.Float32Array, 32) { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f });
        _codec = new TNMCStream(schema);
        _send = new TNMCFrame(schema);
        _read = new TNMCFrame(schema);
        _readback = new Material(Shader.Find("Hidden/TNMC/Integration"));
        _readback.SetTexture("_TNMCSchema", TNMCShaderLayout.Create(schema));
        _readback.SetInteger("_Hash", unchecked((int)field.VariableHash));
        _rt = new RenderTexture(32, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
    }

    private static void Bind()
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

    private static void Check()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > _deadline)
                throw new TimeoutException("Timeout: " + _step + " " + _decoder.lastError);
            if (_step == 0)
            {
                PortableProbe.Check();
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
            if (++_index < 16) return;
            Debug.Log($"TNMC BRIDGE PASS frames={_target.receivedPackets} packet={_source.outgoing.Length} payload={_encoder.payloadBytes}");
            EditorApplication.update -= Check;
            EditorApplication.Exit(0);
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            EditorApplication.update -= Check;
            EditorApplication.Exit(1);
        }
    }
}
