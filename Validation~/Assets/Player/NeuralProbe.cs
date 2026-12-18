using System;
using System.Diagnostics;
using K13A.TNMC;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

public sealed class NeuralProbe : IDisposable
{
    private readonly TNMCStream _codec;
    private readonly TNMCFrame _input, _output;
    private readonly TNMCVectorModel _model;
    private readonly Material _material;
    private readonly Texture2D _packet, _layout;
    private readonly RenderTexture _rt;
    private readonly byte[] _buffer;
    private readonly float[] _lamps = new float[128];
    private int _min = int.MaxValue, _max, _frames, _inferred, _escapes, _samples;
    private double _sum;
    private float _worst, _gpuWorst;
    private long _bytes, _send, _apply;

    public NeuralProbe(Shader shader, TNMCVectorModel model)
    {
        _model = model;
        var type = model.Rotations ? FieldType.QuaternionArray : FieldType.Float32Array;
        int count = model.InputBytes / (model.Rotations ? 16 : 4);
        var schema = new TNMCSchema(DecoderTarget.Gpu, new TNMCField("values", type, count)
        {
            policy = CompressionPolicy.ErrorBounded, tolerance = model.Rotations ? 1.5f : 0.002f, model = model
        });
        _codec = new TNMCStream(schema);
        _input = new TNMCFrame(schema);
        _output = new TNMCFrame(schema);
        _material = new Material(shader);
        _layout = TNMCShaderLayout.Create(schema);
        _material.SetTexture("_TNMCSchema", _layout);
        _buffer = new byte[(schema.MaxPacketSize + 3) & ~3];
        _packet = new Texture2D(_buffer.Length / 4, 1, TextureFormat.RGBA32, false, true);
        _material.SetTexture("_TNMCPacket", _packet);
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
        if (_buffer[18] == (byte)BlockMode.Neural)
        {
            _inferred++;
            if (size > 25 + _model.LatentBytes) _escapes++;
        }
        if (!gpu) return null;
        _packet.LoadRawTextureData(_buffer);
        _packet.Apply(false);
        Graphics.Blit(null, _rt, _material);
        var read = AsyncGPUReadback.Request(_rt, 0);
        read.WaitForCompletion();
        if (read.hasError) throw new Exception("Neural GPU read");
        return read.GetData<Vector4>().ToArray();
    }

    public void Pose(Quaternion[] source)
    {
        if (!_input.TrySetArray(0, source)) throw new Exception("Pose layout");
        var gpu = Process(_frames % 41 == 0);
        if (!_output.TryGetArray<Quaternion>(0, out var values)) throw new Exception("Pose output");
        for (int i = 0; i < source.Length; i++)
        {
            var q = values[i];
            var delta = Quaternion.Inverse(source[i]) * q;
            float error = 2f * Mathf.Rad2Deg * Mathf.Atan2(new Vector3(delta.x, delta.y, delta.z).magnitude, Mathf.Abs(delta.w));
            if (!(error <= 1.50001f)) throw new Exception("Angular bound " + error);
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

    public void Lights()
    {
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
            _input.TrySetArray(0, _lamps);
            var gpu = Process(j % 25 == 0 || j % 71 == 0);
            if (!_output.TryGetArray<float>(0, out var values)) throw new Exception("Lights output");
            for (int i = 0; i < 128; i++)
            {
                float error = Mathf.Abs(values[i] - _lamps[i]);
                if (!(error <= 0.002f)) throw new Exception("Light bound");
                Track(error);
                if (gpu != null) _gpuWorst = Mathf.Max(_gpuWorst, Mathf.Abs(values[i] - gpu[i].x));
            }
        }
        if (_escapes == 0 || _inferred == _frames) throw new Exception("Neural fallback untested");
    }

    public void Report()
    {
        double us = 1e6 / ((_frames - 20) * (double)Stopwatch.Frequency);
        Debug.Log($"TNMC DATA neural={_model.name} frames={_frames} neural={_inferred} corrected={_escapes} bytes={_min}/{(double)_bytes/_frames:F2}/{_max} mean={_sum/_samples:F6} worst={_worst:F6} gpu={_gpuWorst:E3} encodeUs={_send*us:F2} decodeUs={_apply*us:F2}");
        if (_inferred == 0 || !(_gpuWorst < 0.00001f)) throw new Exception("Neural GPU mismatch");
    }

    public void Dispose()
    {
        Object.DestroyImmediate(_material);
        Object.DestroyImmediate(_layout);
        Object.DestroyImmediate(_packet);
        RenderTexture.ReleaseTemporary(_rt);
    }
}
