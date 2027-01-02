using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using K13A.ANDC;
using UnityEngine;
using Debug = UnityEngine.Debug;

public sealed class PoseBench
{
    private readonly ANDCModel _model;
    private readonly ANDCCodec _legacy;
    private readonly ANDCStream _encoder, _decoder;
    private readonly ANDCFrame _source, _target;
    private readonly byte[] _packet;
    private readonly string _name;
    private readonly Vector3 _position = new Vector3(1.25f, -0.5f, 2);
    private readonly Quaternion _hip = Quaternion.Euler(26, -81, 35);
    private readonly FieldType _type;

    private PoseBench(string name, ANDCModel model, ANDCSchema schema = null, PoseSearch search = PoseSearch.Standard)
    {
        _model = model;
        _name = name;
        _packet = new byte[schema?.MaxPacketSize ?? model.PacketSize];
        if (schema == null)
        {
            _legacy = new ANDCCodec(model);
            return;
        }
        _type = schema[2].type;
        _encoder = new ANDCStream(schema) { Search = search };
        _decoder = new ANDCStream(schema);
        _source = new ANDCFrame(schema);
        _target = new ANDCFrame(schema);
    }

    private int Encode(Quaternion[] pose)
    {
        if (_legacy != null) return _legacy.TryEncode(_position, _hip, pose, _packet, out int n) ? n : 0;
        if (!_source.TrySet(0, _position) || !_source.TrySet(1, _hip)) throw new Exception("Hips");
        var floats = MemoryMarshal.Cast<Quaternion, float>(pose.AsSpan());
        if (_type == FieldType.RawBytes)
        {
            Span<ushort> halves = stackalloc ushort[floats.Length];
            for (int i = 0; i < floats.Length; i++) halves[i] = Mathf.FloatToHalf(floats[i]);
            if (!_source.TrySetBytes(2, MemoryMarshal.AsBytes(halves))) throw new Exception("FP16");
        }
        else if (!_source.TrySetBytes(2, MemoryMarshal.AsBytes(floats))) throw new Exception("Pose input");
        return _encoder.TryEncode(_source, _packet, out int bytes) ? bytes : 0;
    }

    private Quaternion Decode(Quaternion[] pose, int size)
    {
        if (_legacy != null)
        {
            if (!_legacy.TryDecode(_packet, size, pose, out var pos, out var hip) || !_position.Equals(pos))
                throw new Exception("Legacy pose");
            return hip;
        }
        if (!_decoder.TryDecode(_packet, size, _target) || !_target.TryGet(0, out Vector3 p) ||
            !p.Equals(_position) || !_target.TryGet(1, out Quaternion q)) throw new Exception("Pose decode");
        var floats = MemoryMarshal.Cast<Quaternion, float>(pose.AsSpan());
        if (_type == FieldType.RawBytes)
        {
            var halves = MemoryMarshal.Cast<byte, ushort>(_target.Bytes(2));
            for (int i = 0; i < floats.Length; i++) floats[i] = Mathf.HalfToFloat(halves[i]);
        }
        else _target.Bytes(2).CopyTo(MemoryMarshal.AsBytes(floats));
        if (_type != FieldType.QuaternionArray)
            for (int i = 0; i < pose.Length; i++) pose[i] = pose[i].normalized;
        return q;
    }

    private static double Degrees(Quaternion a, Quaternion b)
    {
        Quaternion d = Quaternion.Inverse(a) * b;
        double n = d.x * d.x + d.y * d.y + d.z * d.z;
        return 2 * Math.Atan2(Math.Sqrt(n), Math.Abs(d.w)) * 180 / Math.PI;
    }

    private static double Percentile(double[] sorted, double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];

    private void Measure(string split, Quaternion[] samples, Animator rig, TextWriter log, TextWriter perBone)
    {
        int n = _model.JointCount;
        int count = samples.Length / n;
        var pose = new Quaternion[n];
        var output = new Quaternion[n];
        var bones = Enumerable.Range(0, n).Select(i => rig.GetBoneTransform(_model.Joint(i))).ToArray();
        var ends = new[] { HumanBodyBones.LeftHand, HumanBodyBones.RightHand, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot }
            .Select(rig.GetBoneTransform).ToArray();
        var reference = new Vector3[ends.Length];
        var size = new double[count];
        var enc = new double[count];
        var dec = new double[count];
        var errors = new double[n * count];
        var peaks = new double[n];
        var reach = new double[count * ends.Length];
        var previous = new Quaternion[n];
        double jitter = 0, maxHip = 0;
        long gc = 0;
        double us = 1e6 / Stopwatch.Frequency;
        for (int i = -32; i < count; i++)
        {
            Array.Copy(samples, Math.Max(i, 0) * n, pose, 0, n);
            long initial = GC.GetAllocatedBytesForCurrentThread();
            long a = Stopwatch.GetTimestamp();
            int bytes = Encode(pose);
            long b = Stopwatch.GetTimestamp();
            if (bytes <= 0) throw new Exception($"Rejected {_name} {split}:{i}");
            var hip = Decode(output, bytes);
            long c = Stopwatch.GetTimestamp();
            if (i < 0) continue;
            gc += GC.GetAllocatedBytesForCurrentThread() - initial;
            enc[i] = (b - a) * us;
            dec[i] = (c - b) * us;
            size[i] = bytes;
            maxHip = Math.Max(maxHip, Degrees(hip, _hip));
            var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
            hips.localRotation = _hip;
            for (int j = 0; j < n; j++) bones[j].localRotation = pose[j];
            for (int j = 0; j < ends.Length; j++) reference[j] = ends[j].position;
            hips.localRotation = hip;
            for (int j = 0; j < n; j++)
            {
                double e = Degrees(pose[j], output[j]);
                if (!(e <= 180) || Math.Abs(Quaternion.Dot(output[j], output[j]) - 1) > 0.0001)
                    throw new Exception("Invalid unit quaternion");
                peaks[j] = Math.Max(peaks[j], e);
                errors[i * n + j] = e;
                bones[j].localRotation = output[j];
                if (i > 0 && split == "still") jitter = Math.Max(jitter, Degrees(output[j], previous[j]));
                previous[j] = output[j];
            }
            for (int j = 0; j < ends.Length; j++)
                reach[i * ends.Length + j] = 1000 * Vector3.Distance(reference[j], ends[j].position);
        }
        if (gc != 0) throw new Exception($"GC {_name} {gc}");
        for (int j = 0; j < n; j++) perBone.WriteLine($"{split},{_name},{_model.Joint(j)},{peaks[j]:F7}");
        Array.Sort(enc);
        Array.Sort(dec);
        Array.Sort(errors);
        Array.Sort(size);
        Array.Sort(reach);
        double mean = size.Average();
        int violations = errors.Count(e => e > 0.25);
        if (_source?.Schema.IsBoundedCompact == true &&
            (errors.Last() > _source.Schema[2].tolerance || maxHip > _source.Schema[1].tolerance || jitter > .00001))
            throw new Exception("Bound violation: " + split);
        log.WriteLine(string.Join(",", split, _name, count, size.First(), mean, Percentile(size,.95), Percentile(size,.99),
            size.Last(), 100 * (1 - mean / (28 + n * 16)), size.Count(v => v > 128), errors.Average(),
            Math.Sqrt(errors.Average(e => e * e)), Percentile(errors,.95), Percentile(errors,.99), errors.Last(),
            violations, maxHip, reach.Average(), reach.Last(), jitter, Percentile(enc,.5), Percentile(enc,.95),
            Percentile(enc,.99), enc.Last(), Percentile(dec,.5), Percentile(dec,.95), Percentile(dec,.99), dec.Last(),
            gc, mean * .24, mean * .48, mean * .72, mean * .96));
        log.Flush();
    }

    public static Quaternion[] Read(string root, string split, ANDCModel model)
    {
        using var file = new BinaryReader(File.OpenRead(Path.Combine(root, split + ".andcposes")));
        int n = model.JointCount;
        if (file.ReadUInt32() != 0x50444e41 || file.ReadInt32() != n) throw new Exception("ANDP");
        for (int i = 0; i < n; i++)
            if (file.ReadByte() != (int)model.Joint(i)) throw new Exception("Joint order");
        long length = file.BaseStream.Length - file.BaseStream.Position;
        if (length == 0 || length % (n * 16) != 0) throw new Exception("Truncated pose data");
        return MemoryMarshal.Cast<byte, Quaternion>(file.ReadBytes((int)length).AsSpan()).ToArray();
    }

    private static Quaternion[] Stress(Quaternion[] source, ANDCModel model, string split)
    {
        int n = model.JointCount;
        var samples = new Quaternion[n * 240];
        for (int i = 0; i < 240; i++)
        for (int j = 0; j < n; j++)
        {
            float angle = split switch
            {
                "still" => 0,
                "micro" => .02f * Mathf.Sin(i * .23f + j),
                "fingers" => model.Joint(j) >= HumanBodyBones.LeftThumbProximal &&
                    model.Joint(j) <= HumanBodyBones.RightLittleDistal ? 55 * Mathf.Sin(.25f * i + j) : 0,
                "cut" => (i & 1) == 0 ? 0 : 172 * Mathf.Sin(j * 5.3f),
                _ => throw new ArgumentException(split)
            };
            samples[i * n + j] = source[j] * Quaternion.AngleAxis(angle, Vector3.forward);
        }
        return samples;
    }

    private static void CompareCalibration(ANDCModel[] models, Animator rig, string root,
        TextWriter log, TextWriter perBone)
    {
        var baseline = models[0];
        foreach (var candidate in models)
        {
            if (baseline.JointCount != candidate.JointCount || baseline.PacketSize != candidate.PacketSize ||
                !candidate.VectorModel.IsLinear || candidate.LatentSize != baseline.LatentSize)
                throw new InvalidDataException("Calibration needs matching linear model dimensions and packet budgets");
            for (int i = 0; i < baseline.JointCount; i++)
                if (baseline.Joint(i) != candidate.Joint(i)) throw new InvalidDataException("Joint order");
        }

        var cases = from m in models
                    from search in new[] { PoseSearch.Adaptive, PoseSearch.Standard }
                    from limit in new[] { .25f, .20f, .15f }
                    select new PoseBench($"{m.name}-{search}-{limit:F2}", m,
                        ANDCSchema.BoundedPose(m.VectorModel, limit), search);
        var tests = cases.ToArray();
        var challenge = Read(root, "challenge", baseline);
        foreach (var split in new[] { "challenge", "blind", "still", "micro", "fingers", "cut" })
        {
            var samples = split switch
            {
                "challenge" => challenge,
                "blind" => Read(root, split, baseline),
                _ => Stress(challenge, baseline, split)
            };
            foreach (var test in tests) test.Measure(split, samples, rig, log, perBone);
            Debug.Log($"ANDC CALIBRATION {split} frames={samples.Length / baseline.JointCount}");
        }
    }

    public static void Run(ANDCModel[] models, GameObject prefab, string root, string label)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var model = models.Single(m => m.name == "Linear128");
        if (label == "limits")
        {
            BoundedProbe.Limits(model, root);
            return;
        }
        using var log = File.CreateText(Path.Combine(root, label + ".csv"));
        using var perBone = File.CreateText(Path.Combine(root, label + "-bones.csv"));
        log.WriteLine("set,model,frames,min,mean,p95,p99,max,saved,above128,mae,rmse,deg95,deg99,peak,above025,rootPeak,mm,mmPeak,staticJitter,enc,enc95,enc99,encPeak,dec,dec95,dec99,decPeak,gc,kbps30,kbps60,kbps90,kbps120");
        perBone.WriteLine("set,model,joint,maxDegrees");
        var rig = UnityEngine.Object.Instantiate(prefab).GetComponent<Animator>();
        rig.Rebind();
        if (label == "generalization")
        {
            try
            {
                foreach (var candidate in models)
                {
                    var samples = Read(root, label, candidate);
                    foreach (var search in new[] { PoseSearch.Adaptive, PoseSearch.Standard })
                    foreach (float degrees in new[] { .25f, .20f })
                    {
                        var test = new PoseBench($"{candidate.name}-{search}-{degrees:F2}", candidate,
                            ANDCSchema.BoundedPose(candidate.VectorModel, degrees), search);
                        test.Measure(label, samples, rig, log, perBone);
                    }
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(rig.gameObject); }
            return;
        }
        if (label == "calibration")
        {
            var candidates = new[] { model, models.Single(m => m.name == "Extended128"),
                models.Single(m => m.name == "Calibrated128") };
            CompareCalibration(candidates, rig, root, log, perBone);
            UnityEngine.Object.Destroy(rig.gameObject);
            return;
        }
        var legacy = models.Single(m => m.name == "Adaptive128");
        int n = model.JointCount;
        ANDCSchema Standard(ANDCField field) => new ANDCSchema(DecoderTarget.Gpu,
            new ANDCField("position", FieldType.Vector3), new ANDCField("rotation", FieldType.Quaternion), field);
        var cases = new[]
        {
            new PoseBench("raw", model, Standard(new ANDCField("pose", FieldType.QuaternionArray, n))),
            new PoseBench("fp16", model, Standard(new ANDCField("pose", FieldType.RawBytes, n * 8))),
            new PoseBench("uniform12", model, Standard(new ANDCField("pose", FieldType.Float32Array, 4*n)
                { policy = CompressionPolicy.FixedBudget, bits = 12, minimum = -1, maximum = 1 })),
            new PoseBench("smallest3", model, Standard(new ANDCField("pose", FieldType.QuaternionArray, n)
                { policy = CompressionPolicy.ErrorBounded, tolerance = .25f })),
            new PoseBench("AND2", legacy),
            new PoseBench("adaptive", legacy, ANDCSchema.CompactPose(legacy.VectorModel)),
            new PoseBench("linear", model, ANDCSchema.CompactPose(model.VectorModel)),
            new PoseBench("bounded", model, ANDCSchema.BoundedPose(model.VectorModel)),
            new PoseBench("compact", model, ANDCSchema.BoundedPose(model.VectorModel), PoseSearch.Compact),
            new PoseBench("lean", model, ANDCSchema.BoundedPose(model.VectorModel), PoseSearch.Lean),
            new PoseBench("fine", model, ANDCSchema.BoundedPose(model.VectorModel), PoseSearch.Fine),
            new PoseBench("smallest", model, ANDCSchema.BoundedPose(model.VectorModel), PoseSearch.Smallest),
            new PoseBench("auto", model, ANDCSchema.BoundedPose(model.VectorModel), PoseSearch.Adaptive)
        };
        if (label == "trial")
            cases = cases.Concat(models.Where(m => m.name.StartsWith("Trial")).Select(m =>
                new PoseBench(m.name, m, ANDCSchema.BoundedPose(m.VectorModel), PoseSearch.Adaptive))).ToArray();
        string[] sets = label == "blind" ? new[] { "blind" } :
            new[] { "holdout", "challenge", "still", "micro", "fingers", "cut" };
        var source = Read(root, sets[0], model);
        BoundedProbe.Run(model.VectorModel, source.Take(n).ToArray());
        foreach (var set in sets)
        {
            var samples = set == sets[0] ? source : set == "challenge" ? Read(root, set, model) : Stress(source, model, set);
            foreach (var test in cases) test.Measure(set, samples, rig, log, perBone);
            Debug.Log($"ANDC HYBRID {set} frames={samples.Length / n} methods={cases.Length}");
        }
        UnityEngine.Object.Destroy(rig.gameObject);
    }
}
