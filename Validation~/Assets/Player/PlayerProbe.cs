using System;
using K13A.TNMC;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;

public sealed class PlayerProbe : MonoBehaviour
{
    public GameObject rig;
    public AnimationClip clip;
    public TNMCModel[] models;
    public Shader shader;
    public Shader dataShader;
    public TNMCVectorModel lights;

    private void Start()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            int live = Array.IndexOf(args, "-tnmcStream");
            if (live >= 0)
            {
                var model = Array.Find(models, m => m.name == "Linear128");
                gameObject.AddComponent<StreamProbe>().Begin(model, rig, clip,
                    int.Parse(args[live + 1]), int.Parse(args[live + 2]));
                return;
            }
            int study = Array.IndexOf(args, "-tnmcStudy");
            if (study >= 0)
            {
                PoseBench.Run(models, rig, args[study + 1], args[study + 2]);
                Application.Quit(0);
                return;
            }
            int index = Array.IndexOf(args, "-tnmcBenchmark");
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

    private void Exercise(TNMCModel model)
    {
        var sender = Instantiate(rig).AddComponent<TNMCHumanoid>();
        var receiver = Instantiate(rig).AddComponent<TNMCHumanoid>();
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

        var bytes = new byte[model.PacketSize];
        var vector = model.VectorModel;
        using var compact = vector ? new NeuralProbe(dataShader, vector, model.MaxCorrections) : null;
        using var bounded = vector ? new NeuralProbe(dataShader, vector, 0, true) : null;
        var rotations = new Quaternion[model.JointCount];
        var material = new Material(shader);
        material.SetTexture("_TNMCWeights", model.DecoderTexture);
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
            if (!sender.TryEncode(bytes, out int n) || n > sender.CompactSchema.MaxPacketSize ||
                !receiver.TryApply(bytes, n) || receiver.CompactSchema.Fingerprint != sender.CompactSchema.Fingerprint)
                throw new Exception("Compact humanoid binding failed");
            sender.bounded = receiver.bounded = true;
            sender.byteBudget = 4;
            if (sender.TryEncode(bytes, out n) || sender.RejectedFrames != 1) throw new Exception("Pose budget");
            sender.byteBudget = 0;
            var big = new byte[sender.CompactSchema.MaxPacketSize];
            if (!sender.TryEncode(big, out n) || n != sender.LastEncodedBytes || !receiver.TryApply(big, n))
                throw new Exception("Bounded pose binding");
            sender.useCompact = receiver.useCompact = false;
            if (!sender.TryEncode(bytes, out n) || !receiver.TryApply(bytes, n))
                throw new Exception("Legacy humanoid rebinding failed");
        }
        graph.Destroy();
        RenderTexture.ReleaseTemporary(rt);
        Destroy(tex);
        Destroy(material);
        Destroy(sender.gameObject);
        Destroy(receiver.gameObject);
        double us = 1e6 / ((120 - warmup) * (double)System.Diagnostics.Stopwatch.Frequency);
        Debug.Log($"TNMC PLAYER PASS: {model.name} {SystemInfo.graphicsDeviceType} frames=120 gpu=12 avgBytes={bytesSent / 120f:F2} wrist={travel:F2} encodeUs={encodeTicks * us:F2} applyUs={decodeTicks * us:F2} gc={allocated}");
    }
}
