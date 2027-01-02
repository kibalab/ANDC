using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

public sealed class PoseReplay : MonoBehaviour
{
    public Shader shader;
    public TextAsset[] fixtures;
    private const int Warmup = 16, Samples = 64;
    private readonly List<double> _gpu = new List<double>(Samples);
    private readonly List<double> _roundTrip = new List<double>(Samples);
    private int _index, _frame;
    private Material _material;
    private Texture2D _layout, _packets, _readback;
    private RenderTexture _target;
    private float[] _reference;
    private CustomSampler _draw;
    private Recorder _recorder;
    private float _worst;

    private void Update()
    {
        try
        {
            if (_frame == 0) Prepare(fixtures[_index]);
            var previous = RenderTexture.active;
            long start = Stopwatch.GetTimestamp();
            try
            {
                _draw?.Begin();
                Graphics.Blit(_packets, _target, _material, 0);
                _draw?.End();
                RenderTexture.active = _target;
                _readback.ReadPixels(new Rect(0, 0, _target.width, _target.height), 0, 0, false);
            }
            finally { RenderTexture.active = previous; }
            long elapsed = Stopwatch.GetTimestamp() - start;
            if (_frame >= Warmup)
            {
                _roundTrip.Add(1e6 * elapsed / Stopwatch.Frequency);
                if (_recorder != null && _recorder.gpuSampleBlockCount == 1 && _recorder.gpuElapsedNanoseconds > 0)
                    _gpu.Add(_recorder.gpuElapsedNanoseconds / 1000d);
            }

            var values = _readback.GetRawTextureData<float>();
            for (int i = 0; i < _reference.Length; i++)
            {
                float delta = Mathf.Abs(values[i] - _reference[i]);
                if (!(delta < 1e-5f)) throw new InvalidDataException($"Component {i}: {values[i]} vs {_reference[i]}");
                _worst = Mathf.Max(_worst, delta);
            }
            if (++_frame < Warmup + Samples) return;
            Debug.Log($"ANDC replay {fixtures[_index].name} rotations={_reference.Length / 4} maxDelta={_worst:E3} " +
                $"gpuUs={Summary(_gpu)} readbackRoundTripUs={Summary(_roundTrip)}");
            Release();
            _frame = 0;
            if (++_index != fixtures.Length) return;
            enabled = false;
            Debug.Log("ANDC REPLAY PASS");
            Application.Quit(0);
        }
        catch (Exception e)
        {
            enabled = false;
            Debug.LogError($"ANDC REPLAY FAIL index={_index} frame={_frame}: {e}");
            Application.Quit(1);
        }
    }

    private static string Summary(List<double> samples)
    {
        if (samples.Count < Samples / 2) return $"unavailable(n={samples.Count})";
        samples.Sort();
        return $"{samples[samples.Count / 2]:F2}/{samples[samples.Count * 95 / 100]:F2}(n={samples.Count})";
    }

    private void Prepare(TextAsset fixture)
    {
        var args = Environment.GetCommandLineArgs();
        var api = SystemInfo.graphicsDeviceType;
        if ((Array.IndexOf(args, "-force-vulkan") >= 0 && api != GraphicsDeviceType.Vulkan) ||
            (Array.IndexOf(args, "-force-d3d11") >= 0 && api != GraphicsDeviceType.Direct3D11) ||
            (Array.IndexOf(args, "-force-gles30") >= 0 && api != GraphicsDeviceType.OpenGLES3))
            throw new InvalidOperationException($"Graphics API fallback to {api}");
        if (!shader || !shader.isSupported || !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat) ||
            !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat))
            throw new NotSupportedException("The replay shader and RGBA float textures are required");
        using var file = new BinaryReader(new MemoryStream(fixture.bytes));
        int width = file.ReadInt32(), height = file.ReadInt32(), joints = file.ReadInt32();
        int rows = file.ReadInt32(), stride = file.ReadInt32();
        if (width < 1 || width > 256 || height < 1 || height > 4096 || joints < 1 || joints > 256 ||
            rows != 256 || stride < 16 || stride > 1024 || stride % 4 != 0)
            throw new InvalidDataException(fixture.name);
        stride += 4;
        if (file.BaseStream.Length != 20 + width * height * 16 + rows * (stride + joints * 16))
            throw new InvalidDataException("Unexpected fixture size");
        _layout = Texture(width, height, TextureFormat.RGBAFloat, file.ReadBytes(width * height * 16));
        var packets = new byte[stride * rows];
        _reference = new float[joints * rows * 4];
        for (int row = 0; row < rows; row++)
        {
            if (file.Read(packets, row * stride, stride) != stride) throw new EndOfStreamException();
            int size = BitConverter.ToInt32(packets, row * stride);
            if (size < 13 || size > stride - 4) throw new InvalidDataException($"Packet {row}: {size}");
            for (int c = 0; c < joints * 4; c++) _reference[row * joints * 4 + c] = file.ReadSingle();
        }
        _packets = Texture(stride / 4, rows, TextureFormat.RGBA32, packets);
        _material = new Material(shader);
        _material.SetTexture("_ANDCSchema", _layout);
        _material.SetTexture("_ANDCPacket", _packets);
        _target = RenderTexture.GetTemporary(joints, rows, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        _readback = new Texture2D(joints, rows, TextureFormat.RGBAFloat, false, true);
        if (SystemInfo.supportsGpuRecorder)
        {
            _draw = CustomSampler.Create("ANDC replay " + fixture.name, true);
            _recorder = _draw?.GetRecorder();
            if (_recorder != null && _recorder.isValid) _recorder.enabled = true;
            else _recorder = null;
        }
        _worst = 0;
        _gpu.Clear();
        _roundTrip.Clear();
        Debug.Log($"ANDC replay device={SystemInfo.deviceModel} gpu={SystemInfo.graphicsDeviceName} " +
            $"api={SystemInfo.graphicsDeviceType} unity={Application.unityVersion} gpuRecorder={SystemInfo.supportsGpuRecorder}");
    }

    private static Texture2D Texture(int width, int height, TextureFormat format, byte[] bytes)
    {
        var texture = new Texture2D(width, height, format, false, true);
        texture.LoadRawTextureData(bytes);
        texture.Apply(false, true);
        return texture;
    }

    private void Release()
    {
        if (_recorder != null) _recorder.enabled = false;
        _recorder = null;
        _draw = null;
        if (_target) RenderTexture.ReleaseTemporary(_target);
        _target = null;
        Destroy(_layout);
        Destroy(_packets);
        Destroy(_material);
        Destroy(_readback);
    }

    private void OnDestroy() => Release();
}
