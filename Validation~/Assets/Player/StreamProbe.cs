using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using K13A.TNMC;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Debug = UnityEngine.Debug;

public sealed class StreamProbe : MonoBehaviour
{
    private sealed class Rig
    {
        public readonly Transform Hips;
        public readonly Transform[] Joints;
        private readonly Transform[] _markers = new Transform[21];

        public Rig(Animator animator, TNMCModel model)
        {
            animator.Rebind();
            Joints = new Transform[model.JointCount];
            for (int i = 0; i < Joints.Length; i++)
                Joints[i] = animator.GetBoneTransform(model.Joint(i));
            for (int i = 0; i < _markers.Length; i++)
                _markers[i] = animator.GetBoneTransform((HumanBodyBones)i);
            Hips = _markers[0];
        }

        public void WriteMarkers(BinaryWriter writer)
        {
            foreach (var marker in _markers)
            {
                var v = marker.position;
                writer.Write(v.x);
                writer.Write(v.y);
                writer.Write(v.z);
            }
        }
    }

    private readonly Stopwatch _clock = new Stopwatch();
    private readonly MemoryStream _sample = new MemoryStream(2048);
    private BinaryWriter _writer;
    private TcpClient _client;
    private PlayableGraph _graph;
    private AnimationClipPlayable _motion;
    private float _duration;
    private Rig _source, _target;
    private TNMCStream _tx, _rx;
    private TNMCFrame _input, _output;
    private Quaternion[] _pose;
    private byte[] _packet;
    private int _frames;

    public void Begin(TNMCModel model, GameObject prefab, AnimationClip clip, int port, int fps)
    {
        if (!model || !clip || clip.length <= 0) throw new InvalidDataException("Missing Linear128 or motion clip");
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = fps;
        Application.runInBackground = true;
        var src = Instantiate(prefab).GetComponent<Animator>();
        _source = new Rig(src, model);
        _target = new Rig(Instantiate(prefab).GetComponent<Animator>(), model);
        src.applyRootMotion = false;
        src.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        _duration = clip.length;
        _graph = PlayableGraph.Create("Live motion");
        _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        _motion = AnimationClipPlayable.Create(_graph, clip);
        _motion.SetApplyFootIK(false);
        AnimationPlayableOutput.Create(_graph, "Source", src).SetSourcePlayable(_motion);
        _graph.Play();
        var schema = TNMCSchema.BoundedPose(model.VectorModel);
        _pose = new Quaternion[model.JointCount];
        _packet = new byte[schema.MaxPacketSize];
        _tx = new TNMCStream(schema);
        _rx = new TNMCStream(schema);
        _input = new TNMCFrame(schema);
        _output = new TNMCFrame(schema);
        _writer = new BinaryWriter(_sample);
        for (int i = 0; i < 24; i++) Measure(0);
        _client = new TcpClient { NoDelay = true, SendTimeout = 2000 };
        _client.Connect(IPAddress.Loopback, port);
        _clock.Start();
    }

    private static float Angle(Quaternion a, Quaternion b)
    {
        var q = Quaternion.Inverse(a) * b;
        return 2f * Mathf.Rad2Deg * Mathf.Atan2(new Vector3(q.x, q.y, q.z).magnitude, Mathf.Abs(q.w));
    }

    private void Measure(double seconds)
    {
        _motion.SetTime(seconds % _duration);
        _graph.Evaluate(0);
        for (int i = 0; i < _pose.Length; i++) _pose[i] = _source.Joints[i].localRotation;
        var root = _source.Hips.localRotation;
        if (!_input.TrySet(0, _source.Hips.localPosition) || !_input.TrySet(1, root) ||
            !_input.TrySetArray(2, _pose)) throw new InvalidDataException("Source pose");
        long start = Stopwatch.GetTimestamp();
        bool sent = _tx.TryEncode(_input, _packet, out int size);
        long mid = Stopwatch.GetTimestamp();
        bool received = sent && _rx.TryDecode(_packet, size, _output);
        long end = Stopwatch.GetTimestamp();
        float mean = 0, peak = 0;
        if (received)
        {
            if (!_output.TryGet(0, out Vector3 position) || !_output.TryGet(1, out Quaternion rotation) ||
                !_output.TryGetArray<Quaternion>(2, out var joints) || joints.Length != _pose.Length)
                throw new InvalidDataException("Decoded pose");
            _target.Hips.localPosition = position;
            _target.Hips.localRotation = rotation;
            mean = peak = Angle(root, rotation);
            for (int i = 0; i < joints.Length; i++)
            {
                _target.Joints[i].localRotation = joints[i];
                float error = Angle(_pose[i], joints[i]);
                mean += error;
                peak = Mathf.Max(peak, error);
            }
            mean /= joints.Length + 1;
        }
        double us = 1e6 / Stopwatch.Frequency;
        _sample.Position = 0;
        _writer.Write(_frames + 1);
        _writer.Write(seconds);
        _writer.Write((float)((mid - start) * us));
        _writer.Write((float)((end - mid) * us));
        _writer.Write(mean);
        _writer.Write(peak);
        _writer.Write(_input.Schema.RawCapacity);
        _writer.Write(size);
        _writer.Write(received);
        _writer.Write(_packet, 0, size);
        _source.WriteMarkers(_writer);
        _target.WriteMarkers(_writer);
    }

    private void Update()
    {
        if (!_clock.IsRunning) return;
        try
        {
            Measure(_clock.Elapsed.TotalSeconds);
            _client.GetStream().Write(_sample.GetBuffer(), 0, (int)_sample.Position);
            _frames++;
        }
        catch (IOException)
        {
            _clock.Stop();
            Application.Quit(0);
        }
        catch (Exception e)
        {
            _clock.Stop();
            Debug.LogException(e);
            Application.Quit(1);
        }
    }

    private void OnDestroy()
    {
        if (_graph.IsValid()) _graph.Destroy();
        _client?.Dispose();
        _writer?.Dispose();
        Debug.Log("TNMC stream closed: " + _frames + " frames");
    }
}
