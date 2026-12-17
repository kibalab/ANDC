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
    public TNMCModel model;
    public Shader shader;

    private void Start()
    {
        try
        {
            Exercise();
            Application.Quit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            Application.Quit(1);
        }
    }

    private void Exercise()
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
        var material = new Material(shader);
        material.SetTexture("_TNMCWeights", model.DecoderTexture);
        var tex = new Texture2D(bytes.Length / 4, 1, TextureFormat.RGBA32, false, true);
        var rt = RenderTexture.GetTemporary(model.JointCount + 2, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var wrist = target.GetBoneTransform(HumanBodyBones.LeftHand);
        Quaternion start = Quaternion.identity;
        float travel = 0;
        for (int frame = 0; frame < 120; frame++)
        {
            motion.SetTime(frame * clip.length / 120.0);
            graph.Evaluate(0f);
            if (!sender.TryEncode(bytes) || !receiver.TryApply(bytes)) throw new Exception("Pose loopback failed");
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
        graph.Destroy();
        RenderTexture.ReleaseTemporary(rt);
        Debug.Log($"TNMC PLAYER PASS: {SystemInfo.graphicsDeviceType} frames=120 gpu=12 bytes={bytes.Length} wrist={travel:F2}");
    }
}
