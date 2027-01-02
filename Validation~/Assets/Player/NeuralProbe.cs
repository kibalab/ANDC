using System;
using System.Diagnostics;
using K13A.ANDC;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

public sealed class NeuralProbe : IDisposable
{
    private readonly ANDCStream _codec;
    private readonly ANDCFrame _input, _output;
    private readonly ANDCVectorModel _model;
    private readonly bool _compact;
    private readonly Material _material;
    private readonly Texture2D _packet, _layout;
    private readonly RenderTexture _rt;
    private readonly byte[] _buffer;
    private readonly byte[] _first;
    private readonly ANDCFrame _randomAccess;
    private readonly ANDCStream _reader;
    private int _firstSize;
    private readonly float[] _lamps = new float[128];
    private int _min = int.MaxValue, _max, _frames, _inferred, _escapes, _samples;
    private double _sum;
    private float _worst, _gpuWorst;
    private long _bytes, _send, _apply;

    public NeuralProbe(Shader shader, ANDCVectorModel model, int slots = -1, bool bounded = false,
        ANDCSchema receiveSchema = null)
    {
        _model = model;
        _compact = slots >= 0;
        var type = model.Rotations ? FieldType.QuaternionArray : FieldType.Float32Array;
        int count = model.InputBytes / (model.Rotations ? 16 : 4);
        var schema = bounded ? model.Rotations ? ANDCSchema.BoundedPose(model) :
            ANDCSchema.BoundedCompact(DecoderTarget.Gpu, new ANDCField("values", type, count)
                { policy = CompressionPolicy.ErrorBounded, tolerance = .002f, model = model }) :
            _compact ? ANDCSchema.CompactPose(model, slots) :
            new ANDCSchema(DecoderTarget.Gpu, new ANDCField("values", type, count)
        {
            policy = CompressionPolicy.ErrorBounded, tolerance = model.Rotations ? 1.5f : 0.002f, model = model
        });
        _codec = new ANDCStream(schema);
        _input = new ANDCFrame(schema);
        _output = new ANDCFrame(schema);
        _material = new Material(shader);
        _layout = ANDCShaderLayout.Create(receiveSchema ?? schema);
        _material.SetTexture("_ANDCSchema", _layout);
        _buffer = new byte[(schema.MaxPacketSize + 3) & ~3];
        if (_compact)
        {
            _reader = new ANDCStream(schema);
            _randomAccess = new ANDCFrame(schema);
            _first = new byte[_buffer.Length];
        }
        _packet = new Texture2D(_buffer.Length / 4, 1, TextureFormat.RGBA32, false, true);
        _material.SetTexture("_ANDCPacket", _packet);
        _rt = RenderTexture.GetTemporary(count, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
    }

    private Vector4[] Process(bool gpu)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        if (!_codec.TryEncode(_input, _buffer, out int size)) throw new Exception("Neural encode");
        long t1 = Stopwatch.GetTimestamp();
        if (!_codec.TryDecode(_buffer, size, _output)) throw new Exception("Neural decode");
        long t2 = Stopwatch.GetTimestamp();
        if (_frames >= 20)
        {
            if (GC.GetAllocatedBytesForCurrentThread() != before) throw new Exception("Neural allocation");
            _send += t1 - t0;
            _apply += t2 - t1;
        }
        _min = Math.Min(_min, size);
        _max = Math.Max(_max, size);
        _bytes += size;
        _frames++;
        if (_input.Schema.IsBoundedCompact ? (_buffer[8] & 16) == 0 || _buffer[8] == 28 :
            _compact || _buffer[18] == (byte)BlockMode.Neural)
        {
            _inferred++;
            int prefix = _input.Schema.IsBoundedCompact && !_compact ? 13 : _compact ? 31 : 25;
            if (size > prefix + _model.LatentBytes) _escapes++;
        }
        if (!gpu) return null;
        if (_input.Schema.IsBoundedCompact && !_compact)
        {
            _material.SetInteger("_PacketBytes", size);
            _material.SetInteger("_Field", 0);
        }
        if (_compact)
        {
            if (_firstSize == 0)
            {
                _firstSize = size;
                Array.Copy(_buffer, _first, size);
            }
            else CheckRandomAccess(size);
            _material.SetInteger("_PacketBytes", size);
            _material.SetInteger("_Field", -1);
        }
        _packet.LoadRawTextureData(_buffer);
        _packet.Apply(false);
        if (_compact)
        {
            if (Read()[0].x != 1) throw new Exception("Compact GPU CRC");
            _material.SetInteger("_Field", 0);
            if (Read()[0].y != 1.25f) throw new Exception("Compact GPU position");
            _material.SetInteger("_Field", 1);
            if (!_output.TryGet(1, out Quaternion root) ||
                (Read()[0] - new Vector4(root.x, root.y, root.z, root.w)).magnitude > 1e-5f)
                throw new Exception("Compact GPU root");
            _material.SetInteger("_Field", 2);
        }
        return Read();
    }

    private void CheckRandomAccess(int size)
    {
        if (!_reader.TryDecode(_buffer, size, _randomAccess) ||
            !_reader.TryDecode(_first, _firstSize, _randomAccess)) throw new Exception("Reordered compact frames");
        _buffer[27] ^= 1;
        if (_reader.TryDecode(_buffer, size, _randomAccess)) throw new Exception("Damaged neural data");
        _buffer[27] ^= 1;
        for (int n = 0; n < size; n++)
            if (_reader.TryDecode(_buffer, n, _randomAccess)) throw new Exception("Truncated neural data");
        if (!_reader.TryDecode(_buffer, size, _randomAccess)) throw new Exception("Compact recovery");
        for (int i = 0; i < _output.Schema.Count; i++)
            if (!_output.Bytes(i).SequenceEqual(_randomAccess.Bytes(i))) throw new Exception("History dependency");
    }

    public Vector4[] ReadPose(byte[] data, int size) => ReadField(data, size, 2);

    public Vector4[] ReadField(byte[] data, int size, int field)
    {
        Array.Copy(data, _buffer, size);
        _material.SetInteger("_PacketBytes", size);
        _material.SetInteger("_Field", field);
        _packet.LoadRawTextureData(_buffer);
        _packet.Apply(false);
        return Read();
    }

    private Vector4[] Read()
    {
        Graphics.Blit(null, _rt, _material);
        var read = AsyncGPUReadback.Request(_rt, 0);
        read.WaitForCompletion();
        if (read.hasError) throw new Exception("Neural GPU read");
        return read.GetData<Vector4>().ToArray();
    }

    public void Pose(Quaternion[] source)
    {
        int index = _compact ? 2 : 0;
        if (_compact)
        {
            _input.TrySet(0, new Vector3(-1, 1.25f, 3));
            _input.TrySet(1, Quaternion.Euler(28, _frames % 360, 43));
        }
        if (!_input.TrySetArray(index, source)) throw new Exception("Pose layout");
        var gpu = Process(_frames % 41 == 0);
        if (!_output.TryGetArray<Quaternion>(index, out var values)) throw new Exception("Pose output");
        for (int i = 0; i < source.Length; i++)
        {
            var q = values[i];
            var delta = Quaternion.Inverse(source[i]) * q;
            float error = 2f * Mathf.Rad2Deg * Mathf.Atan2(new Vector3(delta.x, delta.y, delta.z).magnitude, Mathf.Abs(delta.w));
            if (!_compact && !(error <= 1.50001f)) throw new Exception("Angular bound " + error);
            if (_input.Schema.IsBoundedCompact && !(error <= .25f)) throw new Exception("Bounded angle " + error);
            Track(error);
            if (gpu != null)
            {
                var v = new Vector4(q.x, q.y, q.z, q.w);
                _gpuWorst = Mathf.Max(_gpuWorst, Mathf.Min((v - gpu[i]).magnitude, (v + gpu[i]).magnitude));
            }
        }
    }

    private void Track(float error)
    {
        _samples++;
        _worst = Mathf.Max(_worst, error);
        _sum += error;
    }

    public void Lights(int overrides = 0, bool quantize = false)
    {
        _codec.QuantizeCorrections = quantize;
        for (int j = 0; j < 1200; j++)
        {
            double time = (4000 + j) / 60.0;
            for (int i = 0; i < 128; i++)
            {
                double x = i * Math.PI / 64;
                _lamps[i] = (float)(0.5 + 0.22 * Math.Sin(x - time) + 0.13 * Math.Cos(x * 3 + 1.7 * time)
                    + 0.07 * Math.Sin(x * 5 - time * 0.6) + 0.05 * Math.Cos(time * 0.4));
            }
            if (j % 25 == 0) _lamps[4] += 0.04f;
            if (j % 100 == 0)
                for (int i = 0; i < 128; i++) _lamps[i] = (float)(0.5 + Math.Sin(i * i + time) * 0.49);
            for (int k = 0; k < overrides; k++)
            {
                int index = (j * 13 + k * 37) % _lamps.Length;
                _lamps[index] = Mathf.Clamp01(_lamps[index] + ((k & 1) == 0 ? .008f : -.008f));
            }
            _input.TrySetArray(0, _lamps);
            var gpu = Process(j % 25 == 0 || j % 71 == 0);
            if (!_output.TryGetArray<float>(0, out var values)) throw new Exception("Lights output");
            for (int i = 0; i < 128; i++)
            {
                float error = Mathf.Abs(values[i] - _lamps[i]);
                if (!(error <= 0.002f)) throw new Exception("Light bound");
                Track(error);
                if (gpu == null) continue;
                if (!(Mathf.Abs(gpu[i].x - _lamps[i]) <= .002f)) throw new Exception("GPU light bound");
                _gpuWorst = Mathf.Max(_gpuWorst, Mathf.Abs(values[i] - gpu[i].x));
            }
        }
        if (overrides == 0 && (_escapes == 0 || _inferred == _frames)) throw new Exception("Neural fallback untested");
    }

    public void Report(bool requireNeural = true)
    {
        double us = 1e6 / ((_frames - 20) * (double)Stopwatch.Frequency);
        Debug.Log($"ANDC DATA neural={_model.name} compact={_compact} frames={_frames} neural={_inferred} corrected={_escapes} bytes={_min}/{(double)_bytes/_frames:F2}/{_max} mean={_sum/_samples:F6} worst={_worst:F6} gpu={_gpuWorst:E3} encodeUs={_send*us:F2} decodeUs={_apply*us:F2}");
        if ((requireNeural && _inferred == 0) || !(_gpuWorst < 0.00001f)) throw new Exception("Neural GPU mismatch");
    }

    public void Dispose()
    {
        Object.DestroyImmediate(_material);
        Object.DestroyImmediate(_layout);
        Object.DestroyImmediate(_packet);
        RenderTexture.ReleaseTemporary(_rt);
    }
}
