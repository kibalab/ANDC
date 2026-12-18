using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using K13A.TNMC;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

public static class ComparePose
{
    private sealed class Errors
    {
        private readonly List<float> _values = new List<float>();
        private double _sum;
        public float Peak { get; private set; }
        public double Mean => _sum / _values.Count;
        private float P95 => _values[(95 * _values.Count - 1) / 100];
        public bool Matches(Errors other, float threshold) =>
            Mean <= other.Mean && P95 <= other.P95 && Peak <= other.Peak &&
            _values.FindAll(v => v > threshold).Count <= other._values.FindAll(v => v > threshold).Count;
        public void Record(float value)
        {
            if (!(value >= 0 && value < float.PositiveInfinity)) throw new InvalidDataException("Non-finite error");
            _values.Add(value);
            _sum += value;
            Peak = Mathf.Max(Peak, value);
        }

        public string Report(float threshold)
        {
            _values.Sort();
            int count = _values.Count;
            return $"{Mean:F6},{P95:F6},{Peak:F6},{100d * _values.FindAll(v => v > threshold).Count / count:F5}";
        }
    }

    private sealed class Measurements
    {
        private readonly Errors _angles = new Errors(), _roots = new Errors(), _reach = new Errors();
        private int _min = int.MaxValue, _max, _count;
        private long _total;
        private float _sum, _peak;

        public void Record(int bytes, Quaternion root, Quaternion decodedRoot, Quaternion[] source,
            ReadOnlySpan<Quaternion> decoded, Transform[] bones, Transform[] tips, Vector3[] positions)
        {
            _min = Math.Min(_min, bytes);
            _max = Math.Max(_max, bytes);
            _total += bytes;
            _count++;
            _roots.Record(Angle(root, decodedRoot));
            _sum = _peak = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                float error = Angle(source[i], decoded[i]);
                _sum += error;
                _peak = Mathf.Max(_peak, error);
                _angles.Record(error);
                bones[i].localRotation = decoded[i];
            }
            for (int i = 0; i < tips.Length; i++)
                _reach.Record(1000 * Vector3.Distance(positions[i], tips[i].position));
        }

        public bool FrameMatches(Measurements other) =>
            _sum <= other._sum + 0.0001f && _peak <= other._peak + 0.00001f;

        public bool Matches(Measurements other) =>
            _count > 0 && _count == other._count && _total < other._total &&
            _min < other._min && _max < other._max && _angles.Matches(other._angles, 1) &&
            _roots.Matches(other._roots, 0.001f) && _reach.Mean <= other._reach.Mean;

        private static float Angle(Quaternion a, Quaternion b)
        {
            Quaternion q = Quaternion.Inverse(a) * b;
            return 2 * Mathf.Rad2Deg * Mathf.Atan2(Mathf.Sqrt(q.x*q.x + q.y*q.y + q.z*q.z), Mathf.Abs(q.w));
        }

        public string Report() =>
            $"{_count},{_min},{(double)_total/_count:F4},{_max},{_angles.Report(1)},{_reach.Report(10)},{_roots.Report(.001f)}";
    }

    public static void Run() => Sweep(false);
    public static void Linear() => Sweep(true);

    private static void Sweep(bool linear)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var instance = Object.Instantiate(Fixture.Rig);
        try
        {
            var rig = instance.GetComponent<Animator>();
            rig.runtimeAnimatorController = null;
            rig.applyRootMotion = false;
            rig.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            rig.enabled = true;
            using var output = File.CreateText(linear ? "Results/linear.csv" : "Results/pose.csv");
            output.WriteLine("model,format,frames,min,mean,max,deg,p95,peak,over1,mm,mm95,mmPeak,over10,root,root95,rootPeak,over001");
            foreach (string name in new[] { "Adaptive64", "Adaptive80", "NoCorrection80", "Adaptive88", "Adaptive96",
                "NoCorrection96", "Multi96", "Adaptive112", "Adaptive128", "Adaptive160" })
                if (!linear || name.StartsWith("Adaptive", StringComparison.Ordinal))
                    Compare(name, rig, output, linear);
        }
        finally { Object.DestroyImmediate(instance); }
        Debug.Log("TNMC POSE complete");
    }

    private static void Compare(string name, Animator rig, StreamWriter output, bool linear)
    {
        var model = AssetDatabase.LoadAssetAtPath<TNMCModel>("Assets/Generated/" + name + ".tnmc");
        var candidate = linear ? AssetDatabase.LoadAssetAtPath<TNMCModel>(
            "Assets/Generated/" + name.Replace("Adaptive", "Linear") + ".tnmc") : model;
        if (candidate.JointCount != model.JointCount || candidate.PacketSize != model.PacketSize ||
            candidate.MaxCorrections != model.MaxCorrections) throw new InvalidDataException("Model mismatch");
        for (int i = 0; i < model.JointCount; i++)
            if (candidate.Joint(i) != model.Joint(i)) throw new InvalidDataException("Bone mismatch");
        var vector = candidate.VectorModel;
        if (linear && !vector.IsLinear) throw new InvalidDataException("Expected a linear model");
        var schema = TNMCSchema.CompactPose(vector, model.MaxCorrections);
        var encoder = new TNMCStream(schema);
        var decoder = new TNMCStream(schema);
        var frame = new TNMCFrame(schema);
        var read = new TNMCFrame(schema);
        var oldCodec = new TNMCCodec(model);
        var packet = new byte[schema.MaxPacketSize];
        var baseline = new byte[model.PacketSize];
        var old = new Measurements();
        var current = new Measurements();
        var bones = new Transform[model.JointCount];
        var rotations = new Quaternion[bones.Length];
        var decoded = new Quaternion[bones.Length];
        rig.Rebind();
        var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        for (int i = 0; i < bones.Length; i++) bones[i] = rig.GetBoneTransform(model.Joint(i));
        var tips = new[] { rig.GetBoneTransform(HumanBodyBones.LeftHand), rig.GetBoneTransform(HumanBodyBones.RightHand),
            rig.GetBoneTransform(HumanBodyBones.LeftFoot), rig.GetBoneTransform(HumanBodyBones.RightFoot) };
        var positions = new Vector3[tips.Length];
        foreach (var clip in Fixture.Clips("Assets/Fixtures/Holdout"))
        {
            var graph = PlayableGraph.Create("TNMC A/B");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var animation = AnimationPlayableOutput.Create(graph, "Motion", rig);
                var motion = AnimationClipPlayable.Create(graph, clip);
                motion.SetApplyFootIK(false);
                animation.SetSourcePlayable(motion);
                graph.Play();
                for (int j = 0; j < Mathf.CeilToInt(clip.length * 30); j++)
                {
                    motion.SetTime(j / 30d);
                    graph.Evaluate(0);
                    Vector3 position = hips.localPosition;
                    Quaternion q = hips.localRotation;
                    for (int i = 0; i < bones.Length; i++) rotations[i] = bones[i].localRotation;
                    for (int i = 0; i < tips.Length; i++) positions[i] = tips[i].position;
                    if (!oldCodec.TryEncode(position, q, rotations, baseline, out int b) ||
                        !oldCodec.TryDecode(baseline, b, decoded, out var p2, out var r2) || !p2.Equals(position) ||
                        !frame.TrySet(0, position) || !frame.TrySet(1, q) || !frame.TrySetArray(2, rotations) ||
                        !encoder.TryEncode(frame, packet, out int n) || !decoder.TryDecode(packet, n, read) ||
                        !read.TryGet(0, out Vector3 p3) || !p3.Equals(position) || !read.TryGet(1, out Quaternion r3) ||
                        !read.TryGetArray<Quaternion>(2, out var jointValues))
                        throw new InvalidDataException($"{name} {clip.name} {j}");
                    if (n >= model.PacketSize || (!linear && n >= b))
                        throw new InvalidDataException($"Packet size regression: {name} {n} vs {b}");
                    hips.localRotation = r2;
                    old.Record(b, q, r2, rotations, decoded, bones, tips, positions);
                    hips.localRotation = r3;
                    current.Record(n, q, r3, rotations, jointValues, bones, tips, positions);
                    if (!linear && !current.FrameMatches(old)) throw new InvalidDataException($"Angular regression: {name} {clip.name} {j}");
                    hips.localRotation = q;
                    for (int i = 0; i < bones.Length; i++) bones[i].localRotation = rotations[i];
                }
            }
            finally { graph.Destroy(); }
        }
        output.WriteLine($"{name},TNM2,{old.Report()}");
        output.WriteLine($"{candidate.name},TNM3,{current.Report()}");
        output.Flush();
        if (!current.Matches(old))
        {
            if (!linear) throw new InvalidDataException($"Rate or distortion regression: {name}");
            Debug.LogWarning("TNMC POSE different-model tradeoff: " + name);
        }
        Debug.Log("TNMC POSE " + name);
    }
}
