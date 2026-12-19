using System;
using K13A.ANDC;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;

public sealed class PlayerProbe : MonoBehaviour
{
    public GameObject rig;
    public AnimationClip clip;
    public ANDCModel[] models;
    public Shader shader;
    public Shader dataShader;
    public ANDCVectorModel lights;

    private void Start()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            int live = Array.IndexOf(args, "-andcStream");
            if (live >= 0)
            {
                int preset = Array.IndexOf(args, "-andcProfile");
                string name = preset < 0 ? "Linear128" : args[preset + 1];
                var search = preset < 0 ? PoseSearch.Adaptive : Enum.Parse<PoseSearch>(args[preset + 2]);
                float limit = preset < 0 ? .25f : float.Parse(args[preset + 3], System.Globalization.CultureInfo.InvariantCulture);
                var model = Array.Find(models, m => m.name == name);
                if (!model) throw new InvalidOperationException($"Missing ANDC model: {name}");
                Debug.Log($"ANDC stream: {name}, {search}, {limit} degrees");
                gameObject.AddComponent<StreamProbe>().Begin(model, rig, clip,
                    int.Parse(args[live + 1]), int.Parse(args[live + 2]), search, limit);
                return;
            }
            int study = Array.IndexOf(args, "-andcStudy");
            if (study >= 0)
            {
                if (args[study + 2] == "budget")
                    BoundedProbe.Budget(models, dataShader, args[study + 1]);
                else PoseBench.Run(models, rig, args[study + 1], args[study + 2]);
                Application.Quit(0);
                return;
            }
            int index = Array.IndexOf(args, "-andcBenchmark");
            if (index >= 0)
            {
                CostProbe.Run(models, args[index + 1]);
                Application.Quit(0);
                return;
            }
            DataProbe.Run();
            RateProbe.Run();
            GpuProbe.Run(dataShader);
            if (lights)
            {
                DataProbe.CompactFloats(lights);
                RateProbe.Budget(lights);
                RateProbe.Sustain(lights);
                using var probe = new NeuralProbe(dataShader, lights);
                probe.Lights();
                probe.Report();
                using var numeric = new NeuralProbe(dataShader, lights, -1, true);
                numeric.Lights();
                numeric.Report();
            }
            foreach (var model in models) Exercise(model);
            Application.Quit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            Application.Quit(1);
        }
    }

    private void Exercise(ANDCModel model)
    {
        var sender = Instantiate(rig).AddComponent<ANDCHumanoid>();
        var receiver = Instantiate(rig).AddComponent<ANDCHumanoid>();
        sender.Model = receiver.Model = model;
        var source = sender.GetComponent<Animator>();
        var target = receiver.GetComponent<Animator>();
        source.applyRootMotion = false;
        source.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        var graph = PlayableGraph.Create("Player Probe");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        var output = AnimationPlayableOutput.Create(graph, "Dance", source);
        var motion = AnimationClipPlayable.Create(graph, clip);
        motion.SetApplyFootIK(false);
        output.SetSourcePlayable(motion);
        graph.Play();
        graph.Evaluate(0f);
        if (!sender.Bind() || !receiver.Bind()) throw new Exception("Failed to bind the rigs");

        if (sender.MaxPacketSize != model.PacketSize) throw new Exception("Legacy buffer size");
        var bytes = new byte[sender.MaxPacketSize];
        var vector = model.VectorModel;
        using var compact = vector ? new NeuralProbe(dataShader, vector, model.MaxCorrections) : null;
        using var bounded = vector ? new NeuralProbe(dataShader, vector, 0, true) : null;
        var rotations = new Quaternion[model.JointCount];
        var material = new Material(shader);
        material.SetTexture("_ANDCWeights", model.DecoderTexture);
        var tex = new Texture2D(bytes.Length / 4, 1, TextureFormat.RGBA32, false, true);
        var rt = RenderTexture.GetTemporary(model.JointCount + 2, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var wrist = target.GetBoneTransform(HumanBodyBones.LeftHand);
        Quaternion start = Quaternion.identity;
        float travel = 0;
        long encodeTicks = 0, decodeTicks = 0, allocated = 0;
        int bytesSent = 0;
        const int warmup = 20;
        for (int frame = 0; frame < 120; frame++)
        {
            motion.SetTime(frame * clip.length / 120.0);
            graph.Evaluate(0f);
            long initial = GC.GetAllocatedBytesForCurrentThread();
            long before = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!sender.TryEncode(bytes, out int length)) throw new Exception("Encode failed");
            long mid = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!receiver.TryApply(bytes, length)) throw new Exception("Apply failed");
            long after = System.Diagnostics.Stopwatch.GetTimestamp();
            if (frame >= warmup)
            {
                encodeTicks += mid - before;
                decodeTicks += after - mid;
                allocated += GC.GetAllocatedBytesForCurrentThread() - initial;
            }
            bytesSent += length;
            if (compact != null)
            {
                for (int i = 0; i < rotations.Length; i++)
                    rotations[i] = source.GetBoneTransform(model.Joint(i)).localRotation;
                compact.Pose(rotations);
                bounded.Pose(rotations);
            }
            if (frame == 0) start = wrist.rotation;
            travel = Mathf.Max(travel, Quaternion.Angle(start, wrist.rotation));
            if (frame % 10 != 0) continue;
            tex.LoadRawTextureData(bytes);
            tex.Apply(false);
            Graphics.Blit(tex, rt, material);
            var request = AsyncGPUReadback.Request(rt, 0);
            request.WaitForCompletion();
            if (request.hasError) throw new Exception("GPU pose readback failed");
            var result = request.GetData<Vector4>();
            if (result[0].w != 1f) throw new Exception("Shader rejected packet");
            for (int i = 0; i < model.JointCount; i++)
            {
                var v = result[i + 2];
                var rotation = new Quaternion(v.x, v.y, v.z, v.w);
                var joint = target.GetBoneTransform(model.Joint(i));
                if (!(Quaternion.Angle(rotation, joint.localRotation) < 0.1f))
                    throw new Exception("Shader mismatch " + model.Joint(i));
            }
        }
        if (travel < 1f) throw new Exception("Wrist did not move");
        compact?.Report();
        bounded?.Report();
        if (vector)
        {
            sender.useCompact = receiver.useCompact = true;
            var compactBytes = new byte[sender.MaxPacketSize];
            if (!sender.TryEncode(compactBytes, out int n) || n > compactBytes.Length ||
                !receiver.TryApply(compactBytes, n) || receiver.CompactSchema.Fingerprint != sender.CompactSchema.Fingerprint)
                throw new Exception("Compact humanoid binding failed");
            sender.bounded = receiver.bounded = true;
            var boundedSchema = sender.CompactSchema;
            var big = new byte[sender.MaxPacketSize];
            if (big.Length <= bytes.Length || boundedSchema != sender.CompactSchema)
                throw new Exception("Bounded buffer or schema reuse");
            sender.byteBudget = 4;
            if (sender.TryEncode(big, out n) || sender.RejectedFrames != 1) throw new Exception("Pose budget");
            sender.byteBudget = 0;
            if (!sender.TryEncode(big, out n) || n != sender.LastEncodedBytes || !receiver.TryApply(big, n))
                throw new Exception("Bounded pose binding");
            if (sender.TryEncode(big) || sender.LastEncodedBytes != 0 || receiver.TryApply(big))
                throw new Exception("Compact requires an explicit length");
            if (model.name == "Linear128")
            {
                int largest = 0;
                for (int frame = 0; frame < 120; frame++)
                {
                    motion.SetTime(frame * clip.length / 120.0);
                    graph.Evaluate(0f);
                    if (!sender.TryEncode(big, out n) || !receiver.TryApply(big, n))
                        throw new Exception("Bounded loopback dropped a frame");
                    largest = Math.Max(largest, n);
                }
                if (largest <= bytes.Length) throw new Exception("Missing over-budget fixture");
                Debug.Log($"ANDC bounded rig PASS: largest={largest} legacy={bytes.Length} capacity={big.Length}");
            }
            sender.useCompact = receiver.useCompact = false;
            if (sender.MaxPacketSize != bytes.Length || !sender.TryEncode(bytes) || !receiver.TryApply(bytes))
                throw new Exception("Legacy humanoid rebinding failed");
        }
        graph.Destroy();
        RenderTexture.ReleaseTemporary(rt);
        Destroy(tex);
        Destroy(material);
        Destroy(sender.gameObject);
        Destroy(receiver.gameObject);
        double us = 1e6 / ((120 - warmup) * (double)System.Diagnostics.Stopwatch.Frequency);
        Debug.Log($"ANDC PLAYER PASS: {model.name} {SystemInfo.graphicsDeviceType} frames=120 gpu=12 avgBytes={bytesSent / 120f:F2} wrist={travel:F2} encodeUs={encodeTicks * us:F2} applyUs={decodeTicks * us:F2} gc={allocated}");
    }
}
